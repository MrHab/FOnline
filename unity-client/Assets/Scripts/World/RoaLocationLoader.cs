using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using Kromka;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Строит локацию из авторского JSON. Для запасной загрузки GLB сохраняет
    /// игровые размеры и коллайдеры, а видимую модель заменяет PolygonApocalypse.
    ///
    /// Загружается только статическая геометрия. Живые сущности (NPC, враги) есть
    /// в objects, но их авторитетные позиции приходят в enemySnapshot — если создать
    /// их ещё и отсюда, в сцене будут дубли.
    /// </summary>
    public sealed partial class RoaLocationLoader : MonoBehaviour
    {
#if UNITY_EDITOR
        public new Coroutine StartCoroutine(IEnumerator routine) => base.StartCoroutine(RoaStartupCoroutineObserver.WrapIfOwned(this, routine));
#endif

        [Tooltip("Origin игрового сервера, например http://127.0.0.1:3000")]
        public string BaseUrl = "http://127.0.0.1:3000";

        [Tooltip("Кешировать загруженные GLB между локациями. 215 моделей проекта весят 146 МБ — на PC-сборке кеш оправдан.")]
        public bool CacheModels = true;

        private readonly Dictionary<string, GltfImport> _modelCache = new Dictionary<string, GltfImport>();
        private readonly Dictionary<string, GameObject> _objectRoots = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, LocationObject> _objectEntries = new Dictionary<string, LocationObject>();
        private readonly List<Renderer> _authoredRendererBuffer = new List<Renderer>();
        private readonly HashSet<Renderer> _environmentRendererSet = new HashSet<Renderer>();
        private Dictionary<string, LocationDefinition> _locations;
        private GameObject _currentRoot;
        private RoaLocalTerrain _groundSurface;
        private Scene _unityLocationScene;
        private GameObject _unityLocationRoot;
        private AsyncOperation _unitySceneUnload;
        private RoaSceneEnvironment _bootstrapEnvironment;
        private bool _bootstrapEnvironmentCaptured;
        private RoaZoneAssembler _zoneAssembler;

        public LocationDefinition Current { get; private set; }

        /// <summary>Объект локации по его id: по нему подсказка узнаёт, на что смотрит курсор.</summary>
        public LocationObject ObjectEntry(string id)
        {
            LocationObject entry;
            return !string.IsNullOrEmpty(id) && _objectEntries.TryGetValue(id, out entry) ? entry : null;
        }
        public RoaSurfaceOverlaySampler SurfaceOverlay { get; private set; }
        public Renderer CurrentGroundRenderer { get; private set; }
        /// <summary>Земля текущей локации (маска троп и воды для луж под ногами); null — нет.</summary>
        public RoaLocalTerrain CurrentTerrain { get { return _groundSurface; } }
        public bool IsLoading { get; private set; }
        public double LastLoadMilliseconds { get; private set; }
        public double LastSceneMilliseconds { get; private set; }
        public double LastGroundMilliseconds { get; private set; }
        public double LastObjectsMilliseconds { get; private set; }
        public double LastSurfaceMilliseconds { get; private set; }

        /// <summary>Only location presentation; actors, HUD and global map have other roots.</summary>
        public void CollectEnvironmentRenderers(List<Renderer> destination)
        {
            destination.Clear();
            if (_currentRoot != null) _currentRoot.GetComponentsInChildren(true, destination);
            if (_unityLocationRoot != null && _unityLocationRoot != _currentRoot)
            {
                _unityLocationRoot.GetComponentsInChildren(true, _authoredRendererBuffer);
                _environmentRendererSet.Clear();
                foreach (Renderer renderer in destination) _environmentRendererSet.Add(renderer);
                foreach (Renderer renderer in _authoredRendererBuffer) if (_environmentRendererSet.Add(renderer)) destination.Add(renderer);
            }
        }
        /// <summary>Доля собранных объектов 0..1 и текущий шаг — для экрана загрузки (setLocationLoadingProgress web).</summary>
        public float Progress { get; private set; }
        public string StepText { get; private set; } = string.Empty;

        /// <summary>
        /// GET /api/locations — забирает авторские определения и материализованные
        /// сервером world-site instances одним каталогом. JSON не содержит геометрию,
        /// поэтому безопасно кешируется на сеанс и обновляется при следующем входе.
        /// </summary>
        public IEnumerator FetchLocationCatalog(Action<bool, string> onDone)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(BaseUrl.TrimEnd('/') + "/api/locations"))
            {
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    onDone?.Invoke(false, "Не удалось получить список локаций: " + request.error);
                    yield break;
                }

                try
                {
                    JObject payload = JObject.Parse(request.downloadHandler.text);
                    JToken locations = payload["locations"];
                    if (locations == null)
                    {
                        onDone?.Invoke(false, "В ответе /api/locations нет поля locations.");
                        yield break;
                    }

                    _locations = locations.ToObject<Dictionary<string, LocationDefinition>>();
                    onDone?.Invoke(true, null);
                }
                catch (JsonException error)
                {
                    onDone?.Invoke(false, "Некорректный JSON локаций: " + error.Message);
                }
            }
        }

        public LocationDefinition GetDefinition(string locationId)
        {
            if (_locations == null || string.IsNullOrEmpty(locationId)) return null;
            return _locations.TryGetValue(locationId, out LocationDefinition definition) ? definition : null;
        }

        /// <summary>
        /// GET /api/locations/:id — одна локация. Так приходят зоны мира: их почти две
        /// сотни, и в общий каталог они не входят. Ответ кладётся в тот же кеш.
        /// </summary>
        private IEnumerator FetchDefinitionRequest(string locationId, Action<bool, string> onDone)
        {
            if (string.IsNullOrEmpty(locationId))
            {
                onDone?.Invoke(false, "Не указана локация.");
                yield break;
            }
            string url = BaseUrl.TrimEnd('/') + "/api/locations/" + UnityWebRequest.EscapeURL(locationId);
            using (UnityWebRequest request = UnityWebRequest.Get(url))
            {
                request.timeout = 20;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    onDone?.Invoke(false, "Не удалось получить локацию " + locationId + ": " + request.error);
                    yield break;
                }
                try
                {
                    JObject payload = JObject.Parse(request.downloadHandler.text);
                    LocationDefinition definition = payload["location"]?.ToObject<LocationDefinition>();
                    if (definition == null || string.IsNullOrEmpty(definition.Id))
                    {
                        onDone?.Invoke(false, "В ответе нет локации " + locationId + ".");
                        yield break;
                    }
                    if (_locations == null) _locations = new Dictionary<string, LocationDefinition>();
                    _locations[definition.Id] = definition;
                    onDone?.Invoke(true, null);
                }
                catch (JsonException error)
                {
                    onDone?.Invoke(false, "Некорректный JSON локации: " + error.Message);
                }
            }
        }

        private RoaZoneAssembler ZoneAssembler
        {
            get
            {
                if (_zoneAssembler == null)
                {
                    _zoneAssembler = GetComponent<RoaZoneAssembler>();
                    if (_zoneAssembler == null) _zoneAssembler = gameObject.AddComponent<RoaZoneAssembler>();
                }
                return _zoneAssembler;
            }
        }

        /// <summary>
        /// Убрать локальную геометрию при выходе к экрану персонажей. Каталог и
        /// GLB-кеш сохраняются, поэтому обратный вход не требует повторной загрузки
        /// уже виденных моделей.
        /// </summary>
        public void ClearLocation()
        {
            CancelPreparedTransition();
            _zoneAssembler?.ReleaseAll();
            if (_currentRoot != null)
            {
                _currentRoot.SetActive(false);
                Destroy(_currentRoot);
            }
            _currentRoot = null;
            ReleaseUnityLocationScene();
            _groundSurface = null;
            CurrentGroundRenderer = null;
            SurfaceOverlay = null;
            RoaSurfaceOverlaySampler.ClearPreparedCache();
            _objectRoots.Clear();
            _objectEntries.Clear();
            Current = null;
            Progress = 1f;
            StepText = "Собираю карту, персонажа и окружение...";
            IsLoading = false;
        }

        /// <summary>Совместимый вход без сетевого снимка; поверхность обновится с первым worldState.</summary>
        public IEnumerator LoadLocation(string locationId, Action<bool, string> onDone)
        {
            return LoadLocation(locationId, null, onDone);
        }

        /// <summary>Строит сцену локации. Предыдущая сцена уничтожается целиком.</summary>
        public IEnumerator LoadLocation(string locationId, JArray authoritativeMap, Action<bool, string> onDone)
        {
            if (IsLoading)
            {
                onDone?.Invoke(false, "Загрузка локации уже идёт.");
                yield break;
            }

            LocationDefinition definition = GetDefinition(locationId);
            if (definition == null)
            {
                onDone?.Invoke(false, "Локация не найдена в каталоге: " + locationId);
                yield break;
            }

            if (definition.Map != null && definition.Map.Origin != "center")
            {
                // Весь перевод координат построен на origin = center. Другое значение
                // означает иную разметку — молча строить сцену нельзя.
                onDone?.Invoke(false, "Неподдерживаемый map.origin: " + definition.Map.Origin);
                yield break;
            }

            IsLoading = true;
            Progress = 0f;
            var totalTimer = System.Diagnostics.Stopwatch.StartNew();
            var phaseTimer = System.Diagnostics.Stopwatch.StartNew();
            LastLoadMilliseconds = 0;
            LastSceneMilliseconds = LastGroundMilliseconds = LastObjectsMilliseconds = LastSurfaceMilliseconds = 0;

            // A transition never tears down its current scene while its warmup
            // is still running. The server snapshot is applied only at adoption.
            while (_transitionWarmup != null)
            {
                if (_transitionWarmup.LocationId != locationId) _transitionWarmup.Cancelled = true;
                yield return null;
            }
            PreparedTransition prepared = TakePreparedTransition(locationId, definition);
            LastLoadUsedPreparedScene = prepared != null;

            if (prepared == null)
                while (_unitySceneUnload != null && !_unitySceneUnload.isDone) yield return null;
            _unitySceneUnload = null;
            ReleaseUnityLocationScene();
            if (prepared == null)
            {
                while (_unitySceneUnload != null && !_unitySceneUnload.isDone) yield return null;
                _unitySceneUnload = null;
            }
            StepText = "Подготавливаю графику и модели мира...";

            // Объекты зоны возвращаются в пулы до уничтожения корня, иначе умрут вместе с ним.
            _zoneAssembler?.ReleaseAll();
            if (_currentRoot != null) { _currentRoot.SetActive(false); Destroy(_currentRoot); }
            _objectRoots.Clear();
            _objectEntries.Clear();
            _groundSurface = null;
            CurrentGroundRenderer = null;
            SurfaceOverlay = null;
            _currentRoot = prepared != null ? prepared.RuntimeRoot : new GameObject("Location:" + definition.Id);
            if (prepared == null) RoaSectorSurface.ReleaseRuntimeProfiles();
            Current = definition;

            RoaUnityLocationScene unityScene = null;
            // Сектор, который ещё собирает конструктор, своей сцены не грузит:
            // иначе поверх сборки лёг бы второй комплект объектов.
            string unitySceneName = definition.Generated ? string.Empty : UnitySceneName(definition.Id);
            if (prepared != null)
            {
                _unityLocationScene = prepared.Scene;
                unityScene = prepared.Marker;
                prepared.Activate();
                _unityLocationRoot = unityScene.gameObject;
                CurrentGroundRenderer = unityScene.GroundRenderer;
#if UNITY_EDITOR
                using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.AdoptEnvironment", "prepared"))
#endif
                AdoptAuthoredEnvironment(_unityLocationScene);
                _groundSurface = prepared.Terrain;
                SurfaceOverlay = prepared.Sampler;
                _groundSurface.ApplyMap(authoritativeMap);
                LastSceneMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
            }
            else if (!string.IsNullOrEmpty(unitySceneName))
            {
                AsyncOperation load = SceneManager.LoadSceneAsync(unitySceneName, LoadSceneMode.Additive);
                if (load != null)
                {
                    while (!load.isDone) yield return null;
                    _unityLocationScene = SceneManager.GetSceneByName(unitySceneName);
                    unityScene = FindUnityLocationScene(_unityLocationScene, definition.Id);
                    if (unityScene != null)
                    {
                        _unityLocationRoot = unityScene.gameObject;
                        RoaCoreZoneSceneFilter.HideRetired(unityScene);
#if UNITY_EDITOR
                        using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.RebuildIndex"))
#endif
                        unityScene.RebuildIndex();
                        CurrentGroundRenderer = unityScene.GroundRenderer;
#if UNITY_EDITOR
                        using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.AdoptEnvironment", "native"))
#endif
                        AdoptAuthoredEnvironment(_unityLocationScene);
                        LastSceneMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
                        phaseTimer.Restart();
#if UNITY_EDITOR
                        using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.PaintAuthoredGround"))
#endif
                        PaintAuthoredGround(definition, authoritativeMap, unityScene.GroundRenderer);
                        LastGroundMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
                    }
                    else
                    {
                        Debug.LogError("[ROA] Unity location scene '" + unitySceneName
                            + "' has no matching RoaUnityLocationScene for " + definition.Id + ".");
                    }
                }
            }

            if (unityScene != null && (definition.Id == "personalBase" || RoaWorldLighting.IsCircuitHall(definition)))
            {
                // The standalone shelter scene has a preview sun. In play, its daylight
                // and shadows come from RoaWorldLighting, including time and weather.
                Transform previewSun = unityScene.transform.Find("Sun_AUTHORED");
                if (previewSun != null && previewSun.TryGetComponent(out Light previewLight))
                    previewLight.enabled = false;
            }

            if (unityScene == null)
            {
                LastSceneMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
                phaseTimer.Restart();
#if UNITY_EDITOR
                using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.FallbackBuildGround"))
#endif
                BuildGround(definition, authoritativeMap, _currentRoot.transform);
                LastGroundMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
            }

            // Сектор, разложенный в свою сцену, всё равно сектор: мелкий покров
            // земли между объектами кладётся и здесь, иначе авторская зона
            // выглядела бы голее сгенерированной.
            // Native cover is built after the actual object-root index is complete.
            // Белая черта безопасных островков мест, стоящих прямо в зоне (сервер: zone-sites.js).
#if UNITY_EDITOR
            using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.SiteAndLairBoundaries"))
#endif
            {
                RoaZoneSites.BuildBoundaries(definition.Sites, _currentRoot.transform);
                RoaZoneLairDressing.Build(definition, _currentRoot.transform);
            }

            // Сектор без сцены в этой сборке клиента собирается из того же
            // определения набором префабов: его строки и так пишет сцена, так что
            // мир выходит тот же — а вот пустой сектор был бы дырой в мире.
            bool assembleSector = definition.Generated || (definition.Zone != null && unityScene == null);
            if (assembleSector)
            {
                if (!definition.Generated)
                    Debug.LogWarning("[ROA] Сцены сектора " + definition.Id
                        + " нет в сборке — собираю его из определения.");
                StepText = "Собираю зону...";
                RoaZoneAssembler assembler = ZoneAssembler;
                phaseTimer.Restart();
                yield return StartCoroutine(assembler.Build(definition, _currentRoot.transform, _objectRoots, _objectEntries,
                    share => Progress = share));
                LastObjectsMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
                phaseTimer.Restart();
                RoaZoneGroundCover cover;
#if UNITY_EDITOR
                using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.GroundCover", "assembled"))
#endif
                cover = BuildZoneGroundCover(definition);
#if UNITY_EDITOR
                using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.ShowPlotPads", "assembled"))
#endif
                ShowPlotPads(definition, false);
#if UNITY_EDITOR
                using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.BuildExitBoundary", "assembled"))
#endif
                BuildExitBoundary(definition);
                LastSurfaceMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
                LastLoadMilliseconds = totalTimer.Elapsed.TotalMilliseconds;
                IsLoading = false;
                string zoneSummary = "Зона " + definition.Id + ": объектов " + assembler.ActiveCount
                    + ", создано новых " + assembler.CreatedCount + ", без префаба " + assembler.MissingPrefabs
                    + ", покров " + cover.InstanceCount;
                Debug.Log("[ROA] " + zoneSummary);
                onDone?.Invoke(true, zoneSummary);
                yield break;
            }

            int built = 0;
            phaseTimer.Restart();
            int skipped = 0;
            var failures = new List<string>();

            int total = definition.Objects != null ? definition.Objects.Count : 0;
            int done = 0;
            foreach (LocationObject entry in definition.Objects)
            {
                done++;
                Progress = total > 0 ? done / (float)total : 1f;
                StepText = "Загружаю ассеты " + done + "/" + total + "...";
                if (entry == null) { skipped++; continue; }

                // Живые сущности приходят от сервера — здесь не создаём.
                if (entry.IsLiveEntity()) { skipped++; continue; }

                if (unityScene != null && unityScene.TryGetObject(entry.Id, out GameObject sceneObject))
                {
#if UNITY_EDITOR
                    using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.NativeObjectLoop", entry.Id))
#endif
                    {
                    if (prepared == null) RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(sceneObject.transform, entry.Model, entry.Prefab, entry);
                    _objectRoots[entry.Id] = sceneObject;
                    _objectEntries[entry.Id] = entry;
                    built++;
                    }
                    continue;
                }

                if (definition.Id == "personalBase" && !string.IsNullOrEmpty(entry.Id)
                    && entry.Tags?.Contains("personal-build-socket") == true)
                {
                    var anchor = new GameObject(entry.Id);
                    anchor.transform.SetParent(_currentRoot.transform, false);
                    ApplyTransform(anchor.transform, entry);
                    _objectRoots[entry.Id] = anchor;
                    _objectEntries[entry.Id] = entry;
                    built++;
                    continue;
                }

                // Постройка игрока на участке города: в сцене её нет, она — состояние
                // торгов, и ставится из набора префабов, как в собранной зоне.
                if (IsPlotBuilding(entry))
                {
                    if (PlacePlotBuilding(entry)) built++;
                    else failures.Add(entry.Id + " (" + entry.Prefab + "): нет префаба в наборе");
                    continue;
                }

                // A Kromka scene may deliberately replace the legacy static JSON
                // composition. Missing static ids are then absent by design: spawning
                // their old GLB fallbacks would put the retired layout on top of the
                // editable Unity scene and create invisible server/client mismatches.
                if (unityScene != null && unityScene.ReplaceServerStaticGeometry)
                {
                    skipped++;
                    continue;
                }

                if (string.IsNullOrEmpty(entry.Url)) { skipped++; continue; }

                Task<GameObject> task = InstantiateModel(entry, _currentRoot.transform);
                while (!task.IsCompleted) yield return null;

                if (task.IsFaulted || task.Result == null)
                {
                    string reason = task.Exception?.GetBaseException().Message ?? "модель не создана";
                    failures.Add(entry.Id + " (" + entry.Url + "): " + reason);
                    continue;
                }

                if (!string.IsNullOrEmpty(entry.Id))
                {
                    _objectRoots[entry.Id] = task.Result;
                    _objectEntries[entry.Id] = entry;
                }
                built++;
            }

            LastObjectsMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
            phaseTimer.Restart();
#if UNITY_EDITOR
            using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.GroundCover", "native"))
#endif
            { if (RoaSectorSurface.Find(definition.Id) != null) BuildZoneGroundCover(definition); }
#if UNITY_EDITOR
            using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.ShowPlotPads", "native"))
#endif
            ShowPlotPads(definition, false);
            if (prepared == null)
            {
#if UNITY_EDITOR
                using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "LoadLocation.BuildExitBoundary", "native"))
#endif
                BuildExitBoundary(definition);
            }
            LastSurfaceMilliseconds = phaseTimer.Elapsed.TotalMilliseconds;
            LastLoadMilliseconds = totalTimer.Elapsed.TotalMilliseconds;
            IsLoading = false;

            string summary = "Локация " + definition.Id + ": построено " + built
                + ", пропущено " + skipped + ", ошибок " + failures.Count;

            if (failures.Count > 0)
            {
                // Локация с дырами всё ещё играбельна, но молчать об этом нельзя.
                Debug.LogWarning("[ROA] " + summary + "\n" + string.Join("\n", failures));
            }
            else
            {
                Debug.Log("[ROA] " + summary);
            }

            onDone?.Invoke(true, summary);
        }

        private void BuildExitBoundary(LocationDefinition definition)
        {
            if (SurfaceOverlay == null)
#if UNITY_EDITOR
                using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "ExitBoundary.CreateSurfaceSampler"))
#endif
                SurfaceOverlay = new RoaSurfaceOverlaySampler(CurrentGroundRenderer, _groundSurface != null && _groundSurface.UsesPreparedSurface);
#if UNITY_EDITOR
            using (RoaStartupCoroutineObserver.PhaseIfOwned(this, "ExitBoundary.BuildAndConfigure"))
#endif
            BuildExitBoundary(definition, _currentRoot, CurrentGroundRenderer, SurfaceOverlay);
        }

        private static void BuildExitBoundary(LocationDefinition definition, GameObject root, Renderer ground, RoaSurfaceOverlaySampler surface)
        {
            // A sealed authored interior exits through its doors. Its physical
            // walls already enclose the room; world-edge arrows do not belong here.
            if (definition.Kind == "interior" || RoaWorldLighting.IsCircuitHall(definition)) return;
            // Зона: сторона, открытая в соседнюю зону, — сплошная полоса перехода,
            // прочие закрыты (в город ведёт портал). Город: край закрыт целиком, выход —
            // порталы у ворот. Место: край выводит в его зону, а закрытое сюжетом
            // место получает непроходимый пунктир.
            if (definition.Zone != null || definition.CityZone)
            {
                var sides = new[] { "north", "east", "south", "west" };
                var open = new bool[4];
                var labels = new string[4];
                for (int side = 0; side < 4; side++)
                {
                    LocationTransition strip = definition.CityZone ? null : definition.EdgeStrip(sides[side]);
                    open[side] = strip != null;
                    labels[side] = strip?.Label ?? string.Empty;
                }
                var exitBoundary = root.AddComponent<RoaWorldExitBoundary>();
                exitBoundary.SetGround(ground, surface);
                exitBoundary.ConfigureSides(definition.TileWidth, definition.TileDepth, open, labels,
                    definition.CityZone ? "ГРАНИЦА ГОРОДА" : "КРАЙ ЗОНЫ",
                    definition.CityZone ? "Выход из города — порталы у ворот" : "Здесь прохода нет");
            }
            else if (definition.ExitZone != null || !definition.CanExitAtEdge)
            {
                var exitBoundary = root.AddComponent<RoaWorldExitBoundary>();
                exitBoundary.SetGround(ground, surface);
                exitBoundary.Configure(definition.TileWidth, definition.TileDepth);
            }

        }

        /// <summary>Мастерская на участке города: её ставит сервер, когда участок застроен.</summary>
        public static bool IsPlotBuilding(LocationObject entry)
        {
            return entry != null && !string.IsNullOrEmpty(entry.Id) && !string.IsNullOrEmpty(entry.Prefab)
                && entry.Tags != null && entry.Tags.Contains("city-station");
        }

        /// <summary>
        /// Обстановка свободного участка: площадка (`plot_N_ground`) и четыре
        /// пролёта ограды (`plot_N_edge…`). На застроенном участке её место занимает
        /// мастерская со своим основанием, и прежняя обстановка прячется.
        /// </summary>
        private static IEnumerable<string> PlotFixtureIds(LocationObject entry)
        {
            string plotId = entry?.Interactive?["plotId"]?.ToString();
            if (string.IsNullOrEmpty(plotId)) yield break;
            yield return plotId + "_ground";
            foreach (string side in new[] { "0-1", "01", "-10", "10" }) yield return plotId + "_edge" + side;
        }

        private void ShowPlotPads(LocationDefinition definition, bool visible)
        {
            foreach (LocationObject entry in definition?.Objects ?? new List<LocationObject>())
                if (IsPlotBuilding(entry)) ShowPlotFixtures(entry, visible);
        }

        /// <summary>
        /// Пролётов застроенного участка сервер в определении не держит, а в сцене
        /// города они лежат по-прежнему: их находим и в сцене по id.
        /// </summary>
        private void ShowPlotFixtures(LocationObject entry, bool visible)
        {
            RoaUnityLocationScene scene = _unityLocationRoot != null ? _unityLocationRoot.GetComponent<RoaUnityLocationScene>() : null;
            foreach (string id in PlotFixtureIds(entry))
            {
                if (SetObjectVisible(id, visible)) continue;
                if (scene != null && scene.TryGetObject(id, out GameObject sceneObject) && sceneObject.activeSelf != visible)
                    sceneObject.SetActive(visible);
            }
        }

        private bool PlacePlotBuilding(LocationObject entry)
        {
            GameObject instance = ZoneAssembler.Place(RoaZoneKitCatalog.Instance, entry, _currentRoot.transform);
            if (instance == null) return false;
            _objectRoots[entry.Id] = instance;
            _objectEntries[entry.Id] = entry;
            return true;
        }

        /// <summary>
        /// Участок застроили или снесли, пока игрок в городе: локация перечитывается
        /// с сервера, и меняются только мастерские на участках — остальная сцена
        /// не трогается. onChanged получает свежее определение.
        /// </summary>
        public IEnumerator RefreshPlotBuildings(string locationId, string revision, Action<LocationDefinition> onChanged)
        {
            if (Current == null || _currentRoot == null || IsLoading) yield break;
            if (!string.Equals(Current.Id, locationId, StringComparison.Ordinal)) yield break;
            if (string.Equals(Current.Revision, revision, StringComparison.Ordinal)) yield break;
            bool ok = false;
            yield return FetchDefinition(locationId, (success, error) =>
            {
                ok = success;
                if (!success) Debug.LogWarning("[ROA] " + error);
            }, forceRefresh: true);
            LocationDefinition fresh = ok ? GetDefinition(locationId) : null;
            if (fresh == null || Current == null || _currentRoot == null || !string.Equals(Current.Id, locationId, StringComparison.Ordinal))
                yield break;

            var wanted = new Dictionary<string, LocationObject>(StringComparer.Ordinal);
            foreach (LocationObject entry in fresh.Objects ?? new List<LocationObject>())
                if (IsPlotBuilding(entry)) wanted[entry.Id] = entry;
            foreach (LocationObject entry in Current.Objects ?? new List<LocationObject>())
            {
                if (!IsPlotBuilding(entry)) continue;
                // Та же постройка остаётся; снесённая или перестроенная уходит в пул.
                if (wanted.TryGetValue(entry.Id, out LocationObject same) && same.Prefab == entry.Prefab)
                {
                    wanted.Remove(entry.Id);
                    continue;
                }
                if (_objectRoots.TryGetValue(entry.Id, out GameObject old)) ZoneAssembler.Release(old);
                _objectRoots.Remove(entry.Id);
                _objectEntries.Remove(entry.Id);
                ShowPlotFixtures(entry, true);
            }
            foreach (LocationObject entry in wanted.Values) PlacePlotBuilding(entry);
            // Город без своей сцены собирается из набора: вернувшиеся пролёты
            // снесённого участка надо поставить, их ещё нет.
            foreach (LocationObject entry in fresh.Objects ?? new List<LocationObject>())
                if (_unityLocationRoot == null && entry != null && !string.IsNullOrEmpty(entry.Prefab)
                    && entry.Id != null && entry.Id.Contains("_edge") && !_objectRoots.ContainsKey(entry.Id))
                    PlacePlotBuilding(entry);
            ShowPlotPads(fresh, false);
            Current = fresh;
            onChanged?.Invoke(fresh);
        }

        private static string UnitySceneName(string locationId)
        {
            return KromkaLocationSceneCatalog.SceneName(locationId);
        }

        private static RoaUnityLocationScene FindUnityLocationScene(Scene scene, string locationId)
        {
            if (!scene.IsValid() || !scene.isLoaded) return null;
            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                RoaUnityLocationScene marker = roots[i].GetComponentInChildren<RoaUnityLocationScene>(true);
                if (marker != null && string.Equals(marker.LocationId, locationId, StringComparison.Ordinal))
                    return marker;
            }
            return null;
        }

        /// <summary>
        /// Красит землю авторской сцены запечённым альбедо.
        ///
        /// Авторская земля — куб размером с карту с плоским цветом региона: из 660
        /// материалов, на которые ссылаются 57 локаций, текстура была ровно у
        /// одного. При этом генератор поверхности в проекте написан и проверен, но
        /// вызывался только там, где авторской сцены нет, — то есть ни в одной
        /// боевой локации. Здесь он получает авторскую землю как холст и пишет по
        /// ней тропы, воду, руду и рельеф по той же карте, что видит сервер.
        ///
        /// Геометрия, коллизии и обстановка остаются авторскими: трогается только
        /// материал того рендерера, который сцена сама объявила землёй.
        /// </summary>
        private void PaintAuthoredGround(LocationDefinition definition, JArray authoritativeMap, Renderer groundRenderer)
        {
            if (groundRenderer == null)
            {
                Debug.LogWarning("[ROA] Авторская сцена '" + (definition?.Id ?? "?")
                    + "' не объявила землю (GroundRenderer пуст) — покрасить нечего.");
                return;
            }
            // The sealed hall has a finished concrete slab with its own surface detail.
            if (RoaWorldLighting.IsCircuitHall(definition)) return;
            var surface = new GameObject("AuthoredGroundPainter");
            surface.transform.SetParent(_currentRoot.transform, false);
            _groundSurface = surface.AddComponent<RoaLocalTerrain>();
            _groundSurface.InitializeAuthoredSurface(definition, authoritativeMap, groundRenderer);
            Debug.Log("[ROA] Земля локации: "
                + (_groundSurface.UsesPreparedSurface ? "готовые текстуры; сетка " : "текстуры рассчитаны при загрузке; сетка ")
                + _groundSurface.AuthoritativeMapWidth + "x" + _groundSurface.AuthoritativeMapDepth
                + ", альбедо " + _groundSurface.AlbedoTextureSize + " px, пресет '"
                + (definition.Ground?.Preset ?? string.Empty) + "'");
        }

        /// <summary>
        /// Переносит освещение авторской сцены на активную.
        ///
        /// Локации грузятся аддитивно, а Unity при аддитивной загрузке берёт
        /// окружение активной сцены, а не загруженной. Поэтому туман и ambient,
        /// прописанные в каждой из 57 локаций, до игрока не доходили: весь мир
        /// освещался холодным градиентом сцены-бутстрапа, из-за чего земля
        /// уходила в синеву (градиент светит цветом неба вверх-смотрящим
        /// поверхностям), а авторский пыльный туман не включался нигде.
        ///
        /// RenderSettings читает и пишет настройки ТЕКУЩЕЙ активной сцены, так что
        /// авторские значения снимаются коротким переключением активной сцены и
        /// тут же применяются к бутстрапу. Активной локация не остаётся: иначе в
        /// неё начали бы попадать создаваемые в рантайме объекты и умирать вместе
        /// с ней при переходе.
        /// </summary>
        private void AdoptAuthoredEnvironment(Scene authored)
        {
            if (!authored.IsValid() || !authored.isLoaded) return;
            Scene active = SceneManager.GetActiveScene();
            if (!active.IsValid() || active == authored) return;

            if (!_bootstrapEnvironmentCaptured)
            {
                _bootstrapEnvironment = RoaSceneEnvironment.Capture();
                _bootstrapEnvironmentCaptured = true;
            }

            RoaSceneEnvironment authoredEnvironment;
            if (!SceneManager.SetActiveScene(authored)) return;
            try
            {
                authoredEnvironment = RoaSceneEnvironment.Capture();
            }
            finally
            {
                SceneManager.SetActiveScene(active);
            }

            authoredEnvironment.Apply();
            Debug.Log("[ROA] Окружение локации: туман " + (authoredEnvironment.FogEnabled ? "включён" : "выключен")
                + ", ambient " + authoredEnvironment.AmbientMode
                + ", небо " + ColorUtility.ToHtmlStringRGB(authoredEnvironment.AmbientSky));
        }

        /// <summary>Возвращает освещение бутстрапа, когда авторская сцена уходит.</summary>
        private void RestoreBootstrapEnvironment()
        {
            if (!_bootstrapEnvironmentCaptured) return;
            _bootstrapEnvironment.Apply();
        }

        private void ReleaseUnityLocationScene()
        {
            if (_unityLocationRoot != null) RestoreBootstrapEnvironment();
            if (_unityLocationScene.IsValid() && _unityLocationScene.isLoaded)
                foreach (GameObject root in _unityLocationScene.GetRootGameObjects()) root.SetActive(false);
            _unityLocationRoot = null;
            if (_unityLocationScene.IsValid() && _unityLocationScene.isLoaded)
                _unitySceneUnload = SceneManager.UnloadSceneAsync(_unityLocationScene);
            _unityLocationScene = default;
        }

        /// <summary>
        /// Включает или скрывает уже загруженный авторский объект. Это используется для
        /// серверных ресурсных узлов: истощённая руда/растение исчезает без пересборки локации.
        /// </summary>
        public bool SetObjectVisible(string objectId, bool visible)
        {
            if (string.IsNullOrEmpty(objectId)) return false;
            GameObject root;
            if (!_objectRoots.TryGetValue(objectId, out root) || root == null) return false;
            if (root.activeSelf != visible) root.SetActive(visible);
            return true;
        }

        /// <summary>
        /// Returns the instantiated root of an authored static object. Runtime
        /// presentation systems (roof cutaway, resource depletion) use the same
        /// stable authored id instead of searching scene names.
        /// </summary>
        public bool TryGetObjectRoot(string objectId, out GameObject root)
        {
            root = null;
            if (string.IsNullOrEmpty(objectId)) return false;
            return _objectRoots.TryGetValue(objectId, out root) && root != null;
        }

        /// <summary>
        /// Применяет полную сетку, которую сервер присылает в worldState.map.
        /// Локальный клиент не генерирует проходимость и ресурсы самостоятельно.
        /// </summary>
        public bool ApplyWorldMap(JArray authoritativeMap)
        {
            if (_groundSurface != null) return _groundSurface.ApplyMap(authoritativeMap);
            return _unityLocationScene.IsValid() && _unityLocationScene.isLoaded;
        }

        /// <summary>
        /// Земля локации. map.width/depth заданы в метрах, а техническая сетка
        /// приходит отдельно от Node-сервера. RoaLocalTerrain повторяет непрерывную
        /// backplate-композицию браузера и держит плоский физический коллайдер.
        /// </summary>
        /// <summary>Мелкий покров земли между объектами — инстансингом, без GameObject на экземпляр.</summary>
        private RoaZoneGroundCover BuildZoneGroundCover(LocationDefinition definition)
        {
            var cover = new GameObject("ZoneGroundCover").AddComponent<RoaZoneGroundCover>();
            cover.transform.SetParent(_currentRoot.transform, false);
            cover.Build(definition, Application.isMobilePlatform, _objectRoots);
            return cover;
        }

        private void BuildGround(LocationDefinition definition, JArray authoritativeMap, Transform parent)
        {
            var ground = new GameObject("Ground");
            ground.transform.SetParent(parent, false);
            _groundSurface = ground.AddComponent<RoaLocalTerrain>();
            _groundSurface.Initialize(definition, authoritativeMap);
            CurrentGroundRenderer = _groundSurface.GroundRenderer;

            Debug.Log("[ROA] Земля: " + definition.WorldWidth + "x" + definition.WorldDepth
                + " м, сетка " + _groundSurface.AuthoritativeMapWidth + "x"
                + _groundSurface.AuthoritativeMapDepth + ", пресет '"
                + (definition.Ground?.Preset ?? string.Empty) + "'");
        }

        private async Task<GameObject> InstantiateModel(LocationObject entry, Transform parent)
        {
            GltfImport import = await LoadGltf(entry.Url);
            if (import == null) return null;

            var holder = new GameObject(string.IsNullOrEmpty(entry.Id) ? entry.Model : entry.Id);
            holder.transform.SetParent(parent, false);

            ApplyTransform(holder.transform, entry);

            bool ok = await import.InstantiateMainSceneAsync(holder.transform);
            if (!ok)
            {
                Destroy(holder);
                return null;
            }

            GameObject apocalypse = RoaApocalypseModels.Environment(entry.Model);
            if (apocalypse != null) RoaApocalypseVisuals.AttachStatic(holder.transform, apocalypse);

            return holder;
        }

        internal static void ApplyTransform(Transform target, LocationObject entry)
        {
            Vector3 position = entry.Position != null
                ? RoaCoords.ToUnity(entry.Position.X, entry.Position.Y, entry.Position.Z)
                : Vector3.zero;

            target.localPosition = position;

            if (entry.Rotation != null)
            {
                target.localRotation = RoaCoords.AuthoredRotation(
                    entry.Rotation.X, entry.Rotation.Y, entry.Rotation.Z);
            }

            if (entry.Scale != null)
            {
                target.localScale = new Vector3(
                    entry.Scale.X == 0f ? 1f : entry.Scale.X,
                    entry.Scale.Y == 0f ? 1f : entry.Scale.Y,
                    entry.Scale.Z == 0f ? 1f : entry.Scale.Z);
            }
        }

        private async Task<GltfImport> LoadGltf(string url)
        {
            string absolute = url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? url
                : BaseUrl.TrimEnd('/') + url;

            if (CacheModels && _modelCache.TryGetValue(absolute, out GltfImport cached)) return cached;

            var import = new GltfImport();
            bool ok = await import.Load(RoaModelUrl.Lite(absolute));
            if (!ok)
            {
                import.Dispose();
                return null;
            }

            if (CacheModels) _modelCache[absolute] = import;
            return import;
        }

        private void OnDestroy()
        {
            CancelPreparedTransition();
            RoaSurfaceOverlaySampler.ClearPreparedCache();
            foreach (GltfImport import in _modelCache.Values) import?.Dispose();
            _modelCache.Clear();
        }
    }
}
