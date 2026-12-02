using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// 3D-карта мира. Авторская сцена KromkaGlobalMap — рельеф, реки, дороги и города —
    /// грузится поверх текущей зоны и рисуется своей камерой в своём слое: локальный мир
    /// в это время не рисуется, но живёт. Поверх рельефа лежит сетка зон: цвет опасности,
    /// границы с проёмами открытых ворот и путь до выбранной цели; флажок — где стоит
    /// игрок. Камера: сдвиг, масштаб и поворот мышью, клавишами и жестами.
    ///
    /// Координаты: точка карты — километры от северо-западного угла мира (ось y — на юг),
    /// в сцене это ×0,1 от центра карты, север — к +z, высота — запечённый рельеф.
    /// Сцена стоит в начале координат, как и локальный мир, поэтому её коллайдеры
    /// выключаются, а выбор точки считается по рельефу, без физики.
    /// </summary>
    public sealed partial class RoaWorldMap3D : MonoBehaviour
    {
        public const int MapLayer = 30;
        public const float WorldScale = 0.1f;
        public const float MinDistance = 2.5f;
        public const float MaxDistance = 42f;
        public const float MinPitch = 30f;
        public const float MaxPitch = 86f;

        private const float FillLift = 0.035f;
        private const float LineLift = 0.05f;
        private const float RouteLift = 0.07f;
        private const int FillSteps = 5;
        private const float TapPixels = 9f;
        private const float TapSeconds = 0.6f;

        private static readonly Color FillTint = new Color(1f, 1f, 1f, 0.2f);
        private static readonly Color LineColor = new Color(0.03f, 0.03f, 0.02f, 0.62f);
        private static readonly Color RouteColor = new Color(1f, 0.78f, 0.25f, 0.95f);
        private static readonly Color RouteFill = new Color(1f, 0.78f, 0.25f, 0.24f);
        private static readonly Color HighlightColor = new Color(1f, 0.88f, 0.4f, 0.95f);
        private static readonly Color HighlightFill = new Color(1f, 0.86f, 0.35f, 0.32f);
        private static readonly Color PlayerColor = new Color(0.96f, 0.27f, 0.2f, 1f);
        private static readonly Color SelectionColor = new Color(1f, 0.9f, 0.55f, 1f);

        public bool IsOpen { get; private set; }
        public bool IsLoading { get; private set; }
        public bool Ready => _prepared && _root != null && (!_packedHeightsRequired
            || _packedHeightLease != null && _packedCatalogRevision == RoaWorldMapPackedHeightCatalog.Revision
                && _packedSourceRevision == RoaWorldMapHeightCatalog.Revision && RoaWorldMapPackedHeightCache.IsPublicationReady);
        public string FailReason { get; private set; } = string.Empty;
        public Camera MapCamera { get { return _camera; } }
        public float Distance { get { return _distance; } }
        public float Pitch { get { return _pitch; } }
        public bool InputEnabled = true;
        public bool HasZones { get { return _zonesView != null; } }
        public bool IsBuildingZones { get; private set; }
        private int _zonesBuildGeneration;
        public float PreparationProgress { get; private set; }
        public string PreparationStage { get; private set; } = string.Empty;
        public float SceneLoadMilliseconds { get; private set; }
        public float SceneActivationMilliseconds { get; private set; }
        public bool SceneReachedActivation { get; private set; }
        public float IsolationMilliseconds { get; private set; }
        public float SetupMilliseconds { get; private set; }

        /// <summary>Клик (или касание) по карте: точка карты в километрах.</summary>
        public event Action<Vector2> PointPicked;

        private Scene _scene;
        private Scene _detailsScene;
        private bool _detailsRequested;
        private bool _foreignLightsInitialized;
        private Transform _root;
        private RoaGlobalMapRelief _relief;
        private RoaWorldMapSectorAppearance[] _sectorAppearances;
        private Dictionary<long, List<RoaWorldMapSectorAppearance>> _sectorIndex;
        private RoaWorldExteriorSurface _exteriorSurface;
        private bool _prepared, _packedHeightsRequired;
        private IDisposable _packedHeightLease;
        private int _packedCatalogRevision = -1, _packedSourceRevision = -1;
        private Camera _camera;
        private Camera _previewCamera;
        private Camera _hiddenMain;
        private int _hiddenMainMask;
        private bool _savedFog;
        private AmbientMode _savedAmbientMode;
        private Color _savedAmbient;
        private bool _mobile;
        private float _widthKm = 380f;
        private float _heightKm = 300f;
        private GameObject _zonesView;
        private GameObject _routeView;
        private GameObject _highlightView;
        private string _routeSignature;
        private string _highlightSignature;
        private Transform _playerMarker;
        private Transform _selectionMarker;
        private Material _overlayMaterial;
        private Material _markerMaterial;
        private readonly List<Mesh> _meshes = new List<Mesh>();
        private readonly List<Material> _materials = new List<Material>();
        private Vector2 _lastMouse;

        private Vector3 _anchor;
        private float _yaw;
        private float _pitch = 56f;
        private float _distance = 14f;
        private Vector2 _pressAt;
        private float _pressTime;
        private bool _pressOverUi;
        private bool _dragging;
        private int _mapFogDepth;
        private float _sceneFogDensity, _sceneFogStart, _sceneFogEnd;
        private float _pinchDistance;
        private float _pinchAngle;
        private Vector2 _pinchCentre;

        // --- открыть и закрыть --------------------------------------------------------------------------

        /// <summary>Загрузить сцену (один раз) и показать карту. mobile — упрощённая детализация.</summary>
        public IEnumerator Open(bool mobile)
        {
            if (IsOpen) yield break;
            int revision = _preparedViewRevision;
            if (!Ready) yield return Prepare(mobile);
            if (revision != _preparedViewRevision) yield break;
            yield return PrepareRenderView();
            if (revision != _preparedViewRevision) yield break;
            OpenPrepared();
        }

        /// <summary>Already prepared maps open without a coroutine frame or allocation.</summary>
        public bool OpenPrepared()
        {
            if (IsOpen) return true;
            if (!Ready || IsLoading) return false;
            EnsureCamera();
            // Another map controller may have seen this camera during a render
            // callback while the additive scene was loading. Restore its layer
            // before the first visible frame as well as on subsequent opens.
            _camera.cullingMask = 1 << MapLayer;
            ApplyCamera();
            if (!TryPreparedCameraPresentation()) return false;
            // Главная камера остаётся включённой (на неё смотрят подписи и туман войны), но
            // ничего не рисует: мир под картой не тратит кадр.
            _hiddenMain = Camera.main != _camera ? Camera.main : null;
            if (_hiddenMain != null)
            {
                _hiddenMainMask = _hiddenMain.cullingMask;
                _hiddenMain.cullingMask = 0;
            }
            _camera.enabled = true;
            if (!_foreignLightsInitialized) ExcludeForeignLights();
            _savedFog = RenderSettings.fog;
            _savedAmbientMode = RenderSettings.ambientMode;
            _savedAmbient = RenderSettings.ambientLight;
            RenderSettings.fog = false;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.5f, 0.49f, 0.45f, 1f);
            IsOpen = true;
            ApplyCameraWithPreparedCoverage();
            if (Application.isPlaying) StartStreamedModels();
            if (!_detailsRequested && Application.isPlaying) StartCoroutine(LoadDetailsDeferred());
            return true;
        }

        /// <summary>Prepare once while gameplay continues; never changes the local camera or lighting.</summary>
        public IEnumerator Prepare(bool mobile)
        {
            while (IsLoading) yield return null;
            if (Ready) yield break;
            // WebGL ships one overview LOD: retaining both terrain copies can
            // exhaust the browser's heap while the local scene is still loaded.
            _mobile = mobile || Application.platform == RuntimePlatform.WebGLPlayer;
            FailReason = string.Empty;
            _prepared = false;
            IsLoading = true;
            SceneLoadMilliseconds = SceneActivationMilliseconds = IsolationMilliseconds = SetupMilliseconds = 0f;
            SceneReachedActivation = false;
            SetPreparation(0f, "Загрузка сцены");
            var preparation = new RoaWorldMapPreparationRoutine(PrepareCore(), PreparationFailed);
            try
            {
                while (preparation.MoveNext()) yield return preparation.Current;
            }
            finally
            {
                try { preparation.Dispose(); }
                finally
                {
                    IsLoading = false;
                    if (Ready) SetPreparation(1f, "Готово");
                    else ResetFailedPreparation();
                }
            }
        }

        // Drive nested managed iterators here so their exceptions reach the normal error UI.
        private IEnumerator PrepareCore()
        {
            EnsureCamera();
            if (_root == null) yield return LoadScene();
            if (_root == null) yield break;
            yield return PreparePackedHeights();
            if (_packedHeightsRequired && (_packedHeightLease == null || !RoaWorldMapPackedHeightCache.IsPublicationReady)) yield break;
            SetPreparation(0.98f, "Маркеры карты");
            if (_playerMarker == null) _playerMarker = Marker("WorldMapPlayer", PlayerColor, 0.22f);
            if (_selectionMarker == null)
            {
                _selectionMarker = Marker("WorldMapSelection", SelectionColor, 0.16f);
                _selectionMarker.gameObject.SetActive(false);
            }
            _prepared = true;
        }

        private void PreparationFailed(Exception error)
        {
            FailReason = "Закройте карту и откройте её ещё раз.";
            UnityEngine.Debug.LogException(error, this);
        }

        private void ResetFailedPreparation()
        {
            _prepared = false;
            try { _packedHeightLease?.Dispose(); }
            finally
            {
                _packedHeightLease = null;
                _packedCatalogRevision = _packedSourceRevision = -1;
                _preparedFarNear?.StopForClose();
                _preparedFarNear = null;
                // Keep the already loaded additive scene; retry must rebind its partial setup.
                _root = null; _relief = null; _sectorAppearances = null; _sectorIndex = null;
                _exteriorSurface = null; _packedHeightsRequired = false;
            }
        }

        private IEnumerator PreparePackedHeights()
        {
            if (!_packedHeightsRequired) yield break;
            RoaWorldMapPackedHeightCatalog.Entry[] publication = null;
            try
            {
                var sources = new List<RoaWorldMapPackedHeightCatalog.Entry>();
                foreach (var sector in _sectorAppearances) if (sector != null) sector.CollectPackedHeightEntries(sources);
                if (_exteriorSurface == null) throw new InvalidOperationException("Packed world-map exterior is absent.");
                _exteriorSurface.CollectPackedHeightEntries(sources);
                publication = RoaWorldMapPackedHeightCatalog.GetEntries();
                var contexts = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in sources)
                    if (!contexts.Add(entry.Context)) throw new InvalidOperationException("Duplicate packed world-map source context.");
                if (contexts.Count != publication.Length) throw new InvalidOperationException("Packed height publication does not cover this complete map.");
                foreach (var entry in publication)
                    if (!contexts.Contains(entry.Context)) throw new InvalidOperationException("Packed height publication contains a foreign source.");
                if (_packedHeightLease != null && (_packedCatalogRevision != RoaWorldMapPackedHeightCatalog.Revision
                    || _packedSourceRevision != RoaWorldMapHeightCatalog.Revision))
                { _packedHeightLease.Dispose(); _packedHeightLease = null; }
                if (_packedHeightLease == null) _packedHeightLease = RoaWorldMapPackedHeightCache.RetainPublication(publication);
                _packedCatalogRevision = RoaWorldMapPackedHeightCatalog.Revision;
                _packedSourceRevision = RoaWorldMapHeightCatalog.Revision;
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                FailReason = "Данные высот карты недоступны: " + error.Message;
                yield break;
            }
            int generation = RoaWorldMapPackedHeightCache.ResidentGeneration;
            for (int i = 0; i < publication.Length; i++)
            {
                SetPreparation(0.82f + 0.15f * i / publication.Length, "Загрузка готовых высот");
                yield return RoaWorldMapPackedHeightCache.Prefetch(publication[i]);
                Bounds bounds = publication[i].SourceBounds;
                if (generation != RoaWorldMapPackedHeightCache.ResidentGeneration
                    || _packedCatalogRevision != RoaWorldMapPackedHeightCatalog.Revision
                    || _packedSourceRevision != RoaWorldMapHeightCatalog.Revision
                    || !RoaWorldMapPackedHeightCache.TryQuery(publication[i], bounds.center.x, bounds.center.z, out _, out _))
                {
                    FailReason = "Не удалось загрузить готовые высоты карты: " + (RoaWorldMapPackedHeightCache.LastIssue ?? publication[i].Context);
                    yield break;
                }
            }
        }

        private void SetPreparation(float progress, string stage)
        {
            PreparationProgress = Mathf.Clamp01(progress);
            PreparationStage = stage;
        }

        public void Close()
        {
            _preparedViewRevision++; _hasPresentedPreparedPose = false;
            if (_camera != null) _camera.enabled = false;
            if (_previewCamera != null) _previewCamera.enabled = false;
            _preparedFarNear?.StopForClose();
            if (!IsOpen) return;
            IsOpen = false;
            _zonesBuildGeneration++;
            RoaWorldMapHeightCache.Clear();
            _dragging = false;
            if (_camera != null) _camera.enabled = false;
            if (_hiddenMain != null) _hiddenMain.cullingMask = _hiddenMainMask & ~(1 << MapLayer);
            _hiddenMain = null;
            RenderSettings.fog = _savedFog;
            RenderSettings.ambientMode = _savedAmbientMode;
            RenderSettings.ambientLight = _savedAmbient;
            // The authored scene is static and isolated on MapLayer. Keeping it active
            // avoids thousands of OnEnable/OnDisable calls on every map toggle; the
            // disabled map camera makes it invisible and the colliders were disabled
            // by Isolate when the scene was loaded.
        }

        /// <summary>Пробы редактора: подключить уже открытую сцену карты без загрузки и открыть вид.</summary>
        public void AttachForProbe(Scene scene, RoaUnityGlobalMapScene authored, bool mobile)
        {
            _mobile = mobile || Application.platform == RuntimePlatform.WebGLPlayer;
            _scene = scene;
            _root = authored.transform;
            _preparedFarNear = _root.GetComponent<RoaWorldMapPreparedFarNear>();
            _relief = Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            _sectorAppearances = null;
            _sectorIndex = null;
            _exteriorSurface = null;
            if (!authored.RuntimeIsolationBaked) Isolate(scene);
            BuildSectorIndex();
            if (_mobile) ReduceDetail();
            if (_packedHeightsRequired)
            {
                if (!RoaWorldMapPackedHeightCache.IsPublicationReady)
                    throw new InvalidOperationException("Packed map probe requires its complete resident publication first.");
                _packedHeightLease = RoaWorldMapPackedHeightCache.RetainPublication(RoaWorldMapPackedHeightCatalog.GetEntries());
                _packedCatalogRevision = RoaWorldMapPackedHeightCatalog.Revision;
                _packedSourceRevision = RoaWorldMapHeightCatalog.Revision;
            }
            _prepared = true;
            _playerMarker = Marker("WorldMapPlayer", PlayerColor, 0.22f);
            _playerMarker.gameObject.SetActive(false); // A scene probe has no actual player position.
            _selectionMarker = Marker("WorldMapSelection", SelectionColor, 0.16f);
            _selectionMarker.gameObject.SetActive(false);
            EnsureCamera();
            IsOpen = true;
            ApplyCameraWithPreparedCoverage();
#if UNITY_EDITOR
            LoadEditorTilesForProbe();
#endif
        }

        /// <summary>Снять кадр камеры карты в PNG (пробы).</summary>
        /// <summary>Stable requested pose/dimensions must be retried by the caller until true or its deadline/cancellation.
        /// False writes no file and releases the capture target; a concurrent gameplay view may supersede the request.</summary>
        public bool TryCaptureTo(string file, int width, int height)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException("capture dimensions");
            RenderTexture previousTarget = _camera.targetTexture, previousActive = RenderTexture.active;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32); Texture2D image = null;
            try
            {
                // Actual destination resolution/aspect must precede Far density admission.
                _camera.targetTexture = target;
                if (!ApplyCameraWithPreparedCoverage()) return false;
                BeginMapFog(default, _camera);
                try { _camera.Render(); } finally { EndMapFog(default, _camera); }
                RenderTexture.active = target; image = new Texture2D(width, height, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0); image.Apply();
                System.IO.File.WriteAllBytes(file, image.EncodeToPNG()); return true;
            }
            finally
            {
                _camera.targetTexture = previousTarget; RenderTexture.active = previousActive;
                DestroyImmediate(target); if (image != null) DestroyImmediate(image);
            }
        }
        public void CaptureTo(string file, int width, int height)
        {
            if (!TryCaptureTo(file, width, height))
                throw new InvalidOperationException("Prepared map capture is pending complete geometry at the requested destination size; retry with caller deadline/cancellation.");
        }

        public void SetView(float yaw, float pitch)
        {
            _yaw = yaw;
            _pitch = Mathf.Clamp(pitch, MinPitch, MaxPitch);
            ApplyCameraWithPreparedCoverage();
        }

        private IEnumerator LoadScene()
        {
            string name = KromkaLocationSceneCatalog.WorldMapSceneName;
            Scene scene = SceneManager.GetSceneByName(name);
            if (!scene.IsValid() || !scene.isLoaded)
            {
                SetPreparation(0.02f, "Загрузка сцены");
                long sceneStarted = Stopwatch.GetTimestamp();
                long activationStarted = 0;
                AsyncOperation load = SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
                if (load == null)
                {
                    FailReason = "Сцена карты мира не входит в сборку.";
                    yield break;
                }
                while (!load.isDone)
                {
                    if (activationStarted == 0 && load.progress >= 0.9f)
                    {
                        activationStarted = Stopwatch.GetTimestamp();
                        SceneReachedActivation = true;
                        SceneLoadMilliseconds = Milliseconds(sceneStarted, activationStarted);
                    }
                    SetPreparation(0.02f + Mathf.Clamp01(load.progress / 0.9f) * 0.78f,
                        "Загрузка сцены");
                    yield return null;
                }
                long sceneFinished = Stopwatch.GetTimestamp();
                if (activationStarted == 0) SceneLoadMilliseconds = Milliseconds(sceneStarted, sceneFinished);
                else SceneActivationMilliseconds = Milliseconds(activationStarted, sceneFinished);
                scene = SceneManager.GetSceneByName(name);
            }
            SetPreparation(0.8f, "Подготовка объектов");
            RoaUnityGlobalMapScene authored = null;
            foreach (GameObject top in scene.GetRootGameObjects())
            {
                authored = top.GetComponentInChildren<RoaUnityGlobalMapScene>(true);
                if (authored != null) break;
            }
            if (authored == null)
            {
                FailReason = "В сцене карты мира нет RoaUnityGlobalMapScene.";
                SceneManager.UnloadSceneAsync(scene);
                yield break;
            }
            _scene = scene;
            _root = authored.transform;
            _preparedFarNear = _root.GetComponent<RoaWorldMapPreparedFarNear>();
            _relief = Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            _sectorAppearances = null;
            _sectorIndex = null;
            _exteriorSurface = null;
            long isolationStarted = Stopwatch.GetTimestamp();
            if (!authored.RuntimeIsolationBaked) yield return IsolateIncrementally(scene);
            IsolationMilliseconds = Milliseconds(isolationStarted, Stopwatch.GetTimestamp());
            long setupStarted = Stopwatch.GetTimestamp();
            BuildSectorIndex();
            SetPreparation(0.96f, "Настройка карты");
            yield return null;
            if (_mobile) ReduceDetail();
            SetupMilliseconds = Milliseconds(setupStarted, Stopwatch.GetTimestamp());
        }

        private static float Milliseconds(long start, long end) =>
            (float)((end - start) * 1000.0 / Stopwatch.Frequency);

        // The detail scene is intentionally requested after the first usable base-map frame.
        private IEnumerator LoadDetailsDeferred()
        {
            _detailsRequested = true;
            yield return null;
            string name = KromkaLocationSceneCatalog.WorldMapDetailsSceneName;
            Scene existing = SceneManager.GetSceneByName(name);
            if (existing.IsValid() && existing.isLoaded) { _detailsScene = existing; yield break; }
            if (!Application.CanStreamedLevelBeLoaded(name)) yield break;
            AsyncOperation load = SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
            if (load == null) yield break;
            while (!load.isDone) yield return null;
            _detailsScene = SceneManager.GetSceneByName(name);
            if (_mobile) ReduceSceneRendering(_detailsScene);
        }

        private IEnumerator IsolateIncrementally(Scene scene)
        {
            GameObject[] roots = scene.GetRootGameObjects();
            var transforms = new List<Transform[]>();
            int total = 0;
            foreach (GameObject root in roots)
            {
                // Disable simulation and scene cameras before spreading visual
                // layer changes across frames. The opaque UI hides partial work.
                foreach (Collider collider in root.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                foreach (Camera camera in root.GetComponentsInChildren<Camera>(true)) camera.enabled = false;
                foreach (AudioListener listener in root.GetComponentsInChildren<AudioListener>(true)) listener.enabled = false;
                foreach (Light light in root.GetComponentsInChildren<Light>(true)) light.cullingMask = 1 << MapLayer;
                Transform[] nodes = root.GetComponentsInChildren<Transform>(true);
                transforms.Add(nodes);
                total += nodes.Length;
            }
            int processed = 0;
            foreach (Transform[] nodes in transforms)
            {
                foreach (Transform node in nodes)
                {
                    GameObject item = node.gameObject;
                    item.layer = MapLayer;
                    processed++;
                    if ((processed & 127) != 0) continue;
                    SetPreparation(0.8f + 0.16f * processed / Mathf.Max(1, total),
                        "Подготовка объектов");
                    yield return null;
                }
            }
        }

        /// <summary>
        /// Сцена карты стоит там же, где локальный мир: её объекты уходят в свой слой, свет
        /// светит только ему, коллайдеры и камеры сцены выключены — местный мир их не заметит.
        /// </summary>
        private static void Isolate(Scene scene)
        {
            foreach (GameObject top in scene.GetRootGameObjects())
            {
                foreach (Transform node in top.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = MapLayer;
                foreach (Light light in top.GetComponentsInChildren<Light>(true)) light.cullingMask = 1 << MapLayer;
                foreach (Collider collider in top.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                foreach (Camera camera in top.GetComponentsInChildren<Camera>(true)) camera.enabled = false;
                foreach (AudioListener listener in top.GetComponentsInChildren<AudioListener>(true)) listener.enabled = false;
            }
        }

        /// <summary>Свет локального мира не должен светить на карту (и наоборот — см. Isolate).</summary>
        private void ExcludeForeignLights()
        {
            foreach (Light light in FindObjectsByType<Light>(FindObjectsInactive.Include))
            {
                if (light == null || light.gameObject.scene == _scene || light.gameObject.scene == _detailsScene) continue;
                light.cullingMask &= ~(1 << MapLayer);
            }
            _foreignLightsInitialized = true;
        }

        private void OnSceneLoadedForLighting(Scene scene, LoadSceneMode mode)
        {
            if (!_foreignLightsInitialized || scene == _scene || scene == _detailsScene ||
                scene.name == KromkaLocationSceneCatalog.WorldMapDetailsSceneName) return;
            foreach (GameObject root in scene.GetRootGameObjects())
                foreach (Light light in root.GetComponentsInChildren<Light>(true))
                    light.cullingMask &= ~(1 << MapLayer);
        }

        /// <summary>Телефон: без края мира, частиц и теней — рельеф, реки, дороги и города остаются.</summary>
        private void ReduceDetail()
        {
            if (_sectorAppearances == null) BuildSectorIndex();
            foreach (var appearance in _sectorAppearances) if (appearance != null) appearance.SetMobile(true);
            if (_exteriorSurface != null) _exteriorSurface.SetMobile(true);
            foreach(var storm in _root.GetComponentsInChildren<RoaBoundaryStorm>(true))storm.SetMobile(true);
            Transform edge = FindDeep(_root, "WorldEdge_AUTHORED");
            if (edge != null) edge.gameObject.SetActive(false);
            ReduceSceneRendering(_scene);
        }

        private static void ReduceSceneRendering(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (ParticleSystem particles in root.GetComponentsInChildren<ParticleSystem>(true)) particles.gameObject.SetActive(false);
                foreach (Light light in root.GetComponentsInChildren<Light>(true)) light.shadows = LightShadows.None;
                foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true)) renderer.shadowCastingMode = ShadowCastingMode.Off;
            }
        }

        private void EnsureCamera()
        {
            if (_camera != null) return;
            var go = new GameObject("WorldMap3DCamera");
            go.transform.SetParent(transform, false);
            _camera = go.AddComponent<Camera>();
            _camera.cullingMask = 1 << MapLayer;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.035f, 0.04f, 0.035f, 1f);
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 400f;
            _camera.fieldOfView = 40f;
            _camera.depth = 40f;
            _camera.enabled = false;
            RenderPipelineManager.beginCameraRendering += BeginMapFog;
            RenderPipelineManager.endCameraRendering += EndMapFog;
            SceneManager.sceneLoaded += OnSceneLoadedForLighting;
        }

        // Fog distances are authored in map units; its presentation root is enlarged.
        // Scope the compensation to map cameras, restoring the local game's settings after rendering.
        private void BeginMapFog(ScriptableRenderContext context, Camera camera)
        {
            if (camera != _camera && camera != _previewCamera)
            {
                // The map stays active between openings. New gameplay cameras must
                // never render its isolated layer, including after a location load.
                // Other map controllers can also receive this render callback;
                // stripping their camera's only layer makes the map go black.
                if (camera != null && camera.cameraType == CameraType.Game &&
                    camera.GetComponentInParent<RoaWorldMap3D>() == null)
                    camera.cullingMask &= ~(1 << MapLayer);
                return;
            }
            if (_root == null) return;
            if (_mapFogDepth++ != 0) return;
            _sceneFogDensity = RenderSettings.fogDensity;
            _sceneFogStart = RenderSettings.fogStartDistance;
            _sceneFogEnd = RenderSettings.fogEndDistance;
            float scale = Mathf.Max(1f, _root.lossyScale.x);
            RenderSettings.fogDensity = _sceneFogDensity / scale;
            RenderSettings.fogStartDistance = _sceneFogStart * scale;
            RenderSettings.fogEndDistance = _sceneFogEnd * scale;
        }

        private void EndMapFog(ScriptableRenderContext context, Camera camera)
        {
            if ((camera != _camera && camera != _previewCamera) || _mapFogDepth == 0) return;
            if (--_mapFogDepth != 0) return;
            RenderSettings.fogDensity = _sceneFogDensity;
            RenderSettings.fogStartDistance = _sceneFogStart;
            RenderSettings.fogEndDistance = _sceneFogEnd;
        }

        // --- координаты ---------------------------------------------------------------------------------

        public void SetWorldSize(float widthKm, float heightKm)
        {
            _widthKm = Mathf.Max(1f, widthKm);
            _heightKm = Mathf.Max(1f, heightKm);
        }

        public float ReliefAt(Vector2 point)
        {
            if (_sectorIndex == null && _root != null) BuildSectorIndex();
            if (_sectorIndex != null && _sectorIndex.TryGetValue(SectorKey(point), out var candidates))
                foreach (var appearance in candidates)
                    if (appearance != null && appearance.TryHeight(point, out float height)) return height;
            if (_exteriorSurface != null && _exteriorSurface.TryHeight(point, out float exteriorHeight))
                return exteriorHeight;
            return _relief != null && _relief.Ready ? _relief.HeightAt(point.x, point.y) : 0f;
        }

        private static long SectorKey(Vector2 point) => SectorKey(
            Mathf.FloorToInt(point.x / 20f), Mathf.FloorToInt(point.y / 20f));

        private static long SectorKey(int col, int row) => ((long)col << 32) | (uint)row;

        private void BuildSectorIndex()
        {
            var authored = _root.GetComponent<RoaUnityGlobalMapScene>();
            _sectorAppearances = authored != null && authored.SectorAppearances != null && authored.SectorAppearances.Length > 0
                ? authored.SectorAppearances : _root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
            _exteriorSurface = _root.GetComponentInChildren<RoaWorldExteriorSurface>(true);
            _packedHeightsRequired = _exteriorSurface != null && _exteriorSurface.PackedHeights;
            foreach (var appearance in _sectorAppearances) if (appearance != null && appearance.PackedHeights) _packedHeightsRequired = true;
            if (_exteriorSurface != null) _exteriorSurface.SetMobile(_mobile);
            foreach(var storm in _root.GetComponentsInChildren<RoaBoundaryStorm>(true))storm.SetMobile(_mobile);
            _sectorIndex = new Dictionary<long, List<RoaWorldMapSectorAppearance>>();
            foreach (var appearance in _sectorAppearances)
            {
                if (appearance == null) continue;
                appearance.SetMobile(_mobile);
                int minCol = Mathf.FloorToInt(appearance.MapMin.x / 20f);
                int maxCol = Mathf.FloorToInt(appearance.MapMax.x / 20f);
                int minRow = Mathf.FloorToInt(appearance.MapMin.y / 20f);
                int maxRow = Mathf.FloorToInt(appearance.MapMax.y / 20f);
                for (int col = minCol; col <= maxCol; col++)
                    for (int row = minRow; row <= maxRow; row++)
                    {
                        long key = SectorKey(col, row);
                        if (!_sectorIndex.TryGetValue(key, out var bucket))
                            _sectorIndex[key] = bucket = new List<RoaWorldMapSectorAppearance>(2);
                        bucket.Add(appearance);
                    }
            }
            CaptureStaticOverlaySources();
        }

        /// <summary>Точка карты (км) в локальных координатах сцены с подъёмом над рельефом.</summary>
        public Vector3 PointToLocal(Vector2 point, float lift)
        {
            return new Vector3((point.x - _widthKm * 0.5f) * WorldScale, ReliefAt(point) + lift,
                (_heightKm * 0.5f - point.y) * WorldScale);
        }

        public Vector2 LocalToPoint(Vector3 local)
        {
            return new Vector2(local.x / WorldScale + _widthKm * 0.5f, _heightKm * 0.5f - local.z / WorldScale);
        }

        public Vector3 PointToWorld(Vector2 point, float lift)
        {
            Vector3 local = PointToLocal(point, lift);
            return _root != null ? _root.TransformPoint(local) : local;
        }

        /// <summary>Экранная точка карты; false — за камерой или карта закрыта.</summary>
        public bool PointToScreen(Vector2 point, float lift, out Vector2 screen)
        {
            screen = Vector2.zero;
            if (!IsOpen || _camera == null || _root == null) return false;
            Vector3 at = _camera.WorldToScreenPoint(PointToWorld(point, lift));
            if (at.z <= 0f) return false;
            screen = new Vector2(at.x, at.y);
            // Кадр камеры, а не экран: снимок проб рисует карту в свою текстуру другого размера.
            return at.x >= -40f && at.y >= -40f && at.x <= _camera.pixelWidth + 40f && at.y <= _camera.pixelHeight + 40f;
        }

        /// <summary>Точка карты под экранной точкой: луч идёт шагами до рельефа.</summary>
        public bool ScreenToPoint(Vector2 screen, out Vector2 point)
        {
            point = Vector2.zero;
            if (_camera == null || _root == null) return false;
            Ray ray = _camera.ScreenPointToRay(screen);
            Vector3 origin = _root.InverseTransformPoint(ray.origin);
            Vector3 direction = _root.InverseTransformDirection(ray.direction).normalized;
            if (direction.y >= -0.001f) return false;
            float step = 0.04f;
            Vector3 previous = origin;
            for (int i = 0; i < 4000; i++)
            {
                Vector3 at = origin + direction * (step * i);
                Vector2 candidate = LocalToPoint(at);
                float ground = ReliefAt(candidate);
                if (at.y <= ground)
                {
                    // Уточнение между двумя шагами: точка пересечения луча с рельефом.
                    Vector3 hit = Vector3.Lerp(previous, at, 0.5f);
                    point = LocalToPoint(hit);
                    return point.x >= 0f && point.y >= 0f && point.x <= _widthKm && point.y <= _heightKm;
                }
                previous = at;
            }
            return false;
        }

        // --- слои карты: зоны, путь, маркеры --------------------------------------------------------------

        /// <summary>Сетка зон на рельефе: заливка цветом опасности и границы с проёмами открытых ворот.</summary>
        public void ShowZones(ICollection<JObject> zones, float zoneKm, Func<string, Color> colorOf)
        {
            if (_root == null || zones == null) return;
            if (_zonesView != null) Discard(_zonesView);
            _zonesView = new GameObject("WorldMapZones");
            _zonesView.layer = MapLayer;
            _zonesView.transform.SetParent(_root, false);
            Dictionary<int, JObject> cells = RoaWorldMapRoute.CellIndex(zones);

            var fill = new MeshBuilder();
            var lines = new MeshBuilder();
            foreach (JObject zone in zones)
            {
                int col = RoaWorldMapRoute.Col(zone), row = RoaWorldMapRoute.Row(zone);
                Color color = colorOf(zone["mode"]?.ToString());
                AddDrapedCell(fill, new Vector2(col * zoneKm, row * zoneKm), zoneKm, new Color(color.r, color.g, color.b, FillTint.a), FillLift);
                // Каждую общую границу рисует одна зона: северную и западную; внешние края — свои.
                AddEdge(lines, zone, cells, col, row, 'n', zoneKm);
                AddEdge(lines, zone, cells, col, row, 'w', zoneKm);
                if (!cells.ContainsKey((col + 1) * 1000 + row)) AddEdge(lines, zone, cells, col, row, 'e', zoneKm);
                if (!cells.ContainsKey(col * 1000 + row + 1)) AddEdge(lines, zone, cells, col, row, 's', zoneKm);
            }
            AddMesh(_zonesView.transform, "Fill", fill, 3001);
            AddMesh(_zonesView.transform, "Borders", lines, 3002);
        }

        /// <summary>Render the base 3D map first, then build zone overlays over several frames.</summary>
        public IEnumerator BuildZonesIncrementally(ICollection<JObject> zones, float zoneKm, Func<string, Color> colorOf)
        {
            if (_root == null || zones == null || _zonesView != null || IsBuildingZones) yield break;
            yield return BuildZoneOverlay(zones, zoneKm, colorOf);
        }

        private IEnumerator BuildZoneOverlay(ICollection<JObject> zones, float zoneKm, Func<string, Color> colorOf)
        {
            if (_root == null || zones == null || IsBuildingZones) yield break;
            IsBuildingZones = true;
            try
            {
                Dictionary<int, JObject> cells = RoaWorldMapRoute.CellIndex(zones);
                var fill = new MeshBuilder();
                var lines = new MeshBuilder();
                var budget = new OverlayBuildBudget(this, _zonesBuildGeneration);
                yield return LoadStaticOverlay(budget);
                if (budget.Cancelled) yield break;
                if (StaticOverlayReady(zones, zoneKm))
                {
                    foreach (JObject zone in zones)
                    {
                        if (budget.Cancelled) yield break;
                        AppendStaticCell(zone, cells, zoneKm, colorOf, fill, lines);
                        if (!budget.Expired) continue;
                        yield return null; budget.Restart();
                    }
                    if (budget.Cancelled) yield break;
                    PublishZoneOverlay(fill, lines);
                    _zoneOverlaySignature = ZoneOverlaySignature(zones, zoneKm, colorOf);
                    StaticOverlayBuildCount++;
                    yield break;
                }
                var sample = new RoaWorldMapHeightCache.HeightSample();
                foreach (JObject zone in zones)
                {
                    if (budget.Cancelled) yield break;
                    int col = RoaWorldMapRoute.Col(zone), row = RoaWorldMapRoute.Row(zone);
                    Color color = colorOf(zone["mode"]?.ToString());
                    // The async sampler prefetches each actual ground/cover source
                    // before the first height query. A whole-zone warmup could
                    // evict earlier sources when its neighbours exceed 64 MiB.
                    yield return AddDrapedCellIncrementally(fill, new Vector2(col * zoneKm, row * zoneKm), zoneKm,
                        new Color(color.r, color.g, color.b, FillTint.a), FillLift, budget, sample);
                    if (sample.Cancelled || _root == null) yield break;
                    yield return AddEdgeIncrementally(lines, zone, cells, col, row, 'n', zoneKm, budget, sample);
                    if (sample.Cancelled || _root == null) yield break;
                    yield return AddEdgeIncrementally(lines, zone, cells, col, row, 'w', zoneKm, budget, sample);
                    if (sample.Cancelled || _root == null) yield break;
                    if (!cells.ContainsKey((col + 1) * 1000 + row))
                    {
                        yield return AddEdgeIncrementally(lines, zone, cells, col, row, 'e', zoneKm, budget, sample);
                        if (sample.Cancelled || _root == null) yield break;
                    }
                    if (!cells.ContainsKey(col * 1000 + row + 1))
                    {
                        yield return AddEdgeIncrementally(lines, zone, cells, col, row, 's', zoneKm, budget, sample);
                        if (sample.Cancelled || _root == null) yield break;
                    }
                    if (!budget.Expired) continue;
                    yield return null; budget.Restart();
                }
                if (budget.Cancelled) yield break;
                PublishZoneOverlay(fill, lines);
                _zoneOverlaySignature = ZoneOverlaySignature(zones, zoneKm, colorOf);
            }
            finally { IsBuildingZones = false; RoaWorldMapHeightCache.Clear(); }
        }

        private static string ZoneListSignature(IReadOnlyList<JObject> zones, float zoneKm)
        {
            if (zones == null || zones.Count == 0) return string.Empty;
            var key = new System.Text.StringBuilder(zoneKm.ToString("R", CultureInfo.InvariantCulture));
            foreach (JObject zone in zones) key.Append('|').Append(RoaWorldMapRoute.Id(zone));
            return key.ToString();
        }

        /// <summary>Путь по зонам: золотая заливка зон пути и линия через их центры.</summary>
        public void ShowRoute(IReadOnlyList<JObject> path, float zoneKm)
        {
            string signature = ZoneListSignature(path, zoneKm);
            if (signature == _routeSignature && (_routeView != null) == !string.IsNullOrEmpty(signature)) return;
            if (_routeView != null) Discard(_routeView);
            _routeView = null;
            _routeSignature = signature;
            if (_root == null || path == null || path.Count == 0) return;
            _routeView = new GameObject("WorldMapRoute");
            _routeView.layer = MapLayer;
            _routeView.transform.SetParent(_root, false);
            var fill = new MeshBuilder();
            var line = new MeshBuilder();
            Vector2 previous = Vector2.zero;
            for (int i = 0; i < path.Count; i++)
            {
                int col = RoaWorldMapRoute.Col(path[i]), row = RoaWorldMapRoute.Row(path[i]);
                AddDrapedCell(fill, new Vector2(col * zoneKm, row * zoneKm), zoneKm, RouteFill, RouteLift - 0.01f);
                Vector2 centre = new Vector2((col + 0.5f) * zoneKm, (row + 0.5f) * zoneKm);
                if (i > 0) AddDrapedRibbon(line, previous, centre, 1.4f, RouteColor, RouteLift);
                previous = centre;
            }
            AddMesh(_routeView.transform, "RouteFill", fill, 3003);
            AddMesh(_routeView.transform, "RouteLine", line, 3004);
        }

        /// <summary>
        /// Подсвеченные зоны — города, куда ведёт проводник: светлая заливка сектора и
        /// яркая рамка чуть внутри его границы, чтобы её не закрыла граница соседа.
        /// Пустой список гасит подсветку.
        /// </summary>
        public void ShowHighlights(IReadOnlyList<JObject> zones, float zoneKm)
        {
            string signature = ZoneListSignature(zones, zoneKm);
            if (signature == _highlightSignature && (_highlightView != null) == !string.IsNullOrEmpty(signature)) return;
            if (_highlightView != null) Discard(_highlightView);
            _highlightView = null;
            _highlightSignature = signature;
            if (_root == null || zones == null || zones.Count == 0) return;
            _highlightView = new GameObject("WorldMapHighlights");
            _highlightView.layer = MapLayer;
            _highlightView.transform.SetParent(_root, false);
            var fill = new MeshBuilder();
            var frame = new MeshBuilder();
            const float width = 0.9f;
            foreach (JObject zone in zones)
            {
                Vector2 corner = new Vector2(RoaWorldMapRoute.Col(zone) * zoneKm, RoaWorldMapRoute.Row(zone) * zoneKm);
                AddDrapedCell(fill, corner, zoneKm, HighlightFill, RouteLift - 0.01f);
                // Стороны рамки заходят друг на друга на полширины: углы без щелей.
                float inset = width * 0.5f, far = zoneKm - width * 0.5f;
                AddDrapedRibbon(frame, corner + new Vector2(0f, inset), corner + new Vector2(zoneKm, inset), width, HighlightColor, RouteLift);
                AddDrapedRibbon(frame, corner + new Vector2(0f, far), corner + new Vector2(zoneKm, far), width, HighlightColor, RouteLift);
                AddDrapedRibbon(frame, corner + new Vector2(inset, 0f), corner + new Vector2(inset, zoneKm), width, HighlightColor, RouteLift);
                AddDrapedRibbon(frame, corner + new Vector2(far, 0f), corner + new Vector2(far, zoneKm), width, HighlightColor, RouteLift);
            }
            AddMesh(_highlightView.transform, "HighlightFill", fill, 3003);
            AddMesh(_highlightView.transform, "HighlightFrame", frame, 3004);
        }

        public void SetPlayer(Vector2? point)
        {
            if (_playerMarker == null) return;
            _playerMarker.gameObject.SetActive(point.HasValue);
            if (point.HasValue) _playerMarker.localPosition = PointToLocal(point.Value, 0f);
        }

        public void SetSelection(Vector2? point)
        {
            if (_selectionMarker == null) return;
            _selectionMarker.gameObject.SetActive(point.HasValue);
            if (point.HasValue) _selectionMarker.localPosition = PointToLocal(point.Value, 0f);
        }

        /// <summary>
        /// Куда на экране смотрит север карты: градусы по часовой стрелке от «вверх».
        /// Компас окна поворачивается на этот угол вместе с камерой.
        /// </summary>
        public float NorthScreenAngle()
        {
            if (_camera == null || _root == null) return 0f;
            Vector3 north = _root.forward;
            float x = Vector3.Dot(north, _camera.transform.right);
            float y = Vector3.Dot(north, _camera.transform.up);
            return Mathf.Abs(x) + Mathf.Abs(y) < 1e-5f ? 0f : Mathf.Atan2(x, y) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// Снять квадрат карты сверху, север вверху: окно зоны показывает её местность.
        /// corner — северо-западный угол квадрата (км). Флажки игрока и выбора в кадр не попадают.
        /// </summary>
        public bool RenderArea(Vector2 corner, float sizeKm, RenderTexture target)
        {
            if (!IsOpen || _root == null || target == null) return false;
            if (_previewCamera == null)
            {
                var go = new GameObject("WorldMapAreaCamera");
                go.transform.SetParent(transform, false);
                _previewCamera = go.AddComponent<Camera>();
                _previewCamera.cullingMask = 1 << MapLayer;
                _previewCamera.clearFlags = CameraClearFlags.SolidColor;
                _previewCamera.backgroundColor = new Color(0.035f, 0.04f, 0.035f, 1f);
                _previewCamera.orthographic = true;
                _previewCamera.enabled = false;
            }
            float scale = Mathf.Max(1e-4f, _root.lossyScale.x);
            Vector3 centre = PointToWorld(corner + Vector2.one * (sizeKm * 0.5f), 0f);
            _previewCamera.orthographicSize = sizeKm * 0.5f * WorldScale * scale;
            _previewCamera.nearClipPlane = 0.05f;
            _previewCamera.farClipPlane = 120f * scale;
            _previewCamera.transform.SetPositionAndRotation(centre + _root.up * (50f * scale), _root.rotation * Quaternion.Euler(90f, 0f, 0f));
            if (_preparedFarNear != null)
            {
                _previewCamera.targetTexture = target;
                _preparedFarNear.SetAreaRequest(_previewCamera);
                // Main input pose remains authoritative while the previously
                // accepted pose is retained for presentation during Near I/O.
                if (!ApplyCameraWithPreparedCoverage()) return false;
            }
            bool player = _playerMarker != null && _playerMarker.gameObject.activeSelf;
            bool selection = _selectionMarker != null && _selectionMarker.gameObject.activeSelf;
            // Буря в кадр местности не попадает: окно зоны кладёт её своим слоем.
            bool storm = _stormView != null && _stormView.activeSelf;
            if (player) _playerMarker.gameObject.SetActive(false);
            if (selection) _selectionMarker.gameObject.SetActive(false);
            if (storm) _stormView.SetActive(false);
            // В URP прямой Camera.Render() не поддержан: сперва запрос рендера конвейера.
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            if (RenderPipeline.SupportsRenderRequest(_previewCamera, request))
            {
                RenderPipeline.SubmitRenderRequest(_previewCamera, request);
            }
            else
            {
                _previewCamera.targetTexture = target;
                _previewCamera.Render();
                _previewCamera.targetTexture = null;
            }
            if (player) _playerMarker.gameObject.SetActive(true);
            if (selection) _selectionMarker.gameObject.SetActive(true);
            if (storm) _stormView.SetActive(true);
            _preparedFarNear?.ReleaseAreaRequest();
            if (_preparedFarNear != null) _previewCamera.targetTexture = null;
            return true;
        }

        public void CancelPreparedAreaView()
        { _preparedFarNear?.ReleaseAreaRequest(); if (_previewCamera != null && _preparedFarNear != null) _previewCamera.targetTexture = null; }

        /// <summary>Навести камеру на точку карты.</summary>
        public void FocusOn(Vector2 point, float distance = -1f)
        {
            _anchor = PointToLocal(point, 0f);
            if (distance > 0f) _distance = Mathf.Clamp(distance, MinDistance, MaxDistance);
            ApplyCameraWithPreparedCoverage();
        }

        // --- камера и ввод --------------------------------------------------------------------------------

        private void LateUpdate()
        {
            if (!IsOpen || _camera == null || _root == null) return;
            if (InputEnabled)
            {
                if (Input.touchSupported && Input.touchCount > 0) UpdateTouch();
                else UpdateMouse();
                UpdateKeys();
            }
            ApplyCameraWithPreparedCoverage();
        }

        private void UpdateMouse()
        {
            Vector2 mouse = Input.mousePosition;
            Vector2 delta = mouse - _lastMouse;
            _lastMouse = mouse;
            if (Input.GetMouseButtonDown(0))
            {
                _pressAt = mouse;
                _pressTime = Time.unscaledTime;
                _pressOverUi = OverUi(-1);
                _dragging = false;
            }
            if (Input.GetMouseButton(0) && !_pressOverUi)
            {
                if (!_dragging && (mouse - _pressAt).magnitude > TapPixels) _dragging = true;
                if (_dragging) Pan(delta);
            }
            if (Input.GetMouseButtonUp(0) && !_pressOverUi && !_dragging && Time.unscaledTime - _pressTime <= TapSeconds)
                Pick(mouse);
            if ((Input.GetMouseButton(1) || Input.GetMouseButton(2)) && !OverUi(-1))
            {
                _yaw += delta.x * 0.3f;
                _pitch = Mathf.Clamp(_pitch - delta.y * 0.2f, MinPitch, MaxPitch);
            }
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f && !OverUi(-1)) Zoom(Mathf.Pow(0.88f, scroll));
        }

        private void UpdateTouch()
        {
            if (Input.touchCount == 1)
            {
                Touch touch = Input.GetTouch(0);
                if (touch.phase == TouchPhase.Began)
                {
                    _pressAt = touch.position;
                    _pressTime = Time.unscaledTime;
                    _pressOverUi = OverUi(touch.fingerId);
                    _dragging = false;
                }
                else if (!_pressOverUi && touch.phase == TouchPhase.Moved)
                {
                    if (!_dragging && (touch.position - _pressAt).magnitude > TapPixels * 1.6f) _dragging = true;
                    if (_dragging) Pan(touch.deltaPosition);
                }
                else if (!_pressOverUi && touch.phase == TouchPhase.Ended && !_dragging && Time.unscaledTime - _pressTime <= TapSeconds)
                {
                    Pick(touch.position);
                }
                _pinchDistance = 0f;
                return;
            }
            if (Input.touchCount < 2) return;
            // Два пальца: щипок — масштаб, поворот пальцев — поворот карты, сдвиг вверх-вниз — наклон.
            Touch a = Input.GetTouch(0), b = Input.GetTouch(1);
            _dragging = true;
            float distance = (a.position - b.position).magnitude;
            float angle = Mathf.Atan2(b.position.y - a.position.y, b.position.x - a.position.x) * Mathf.Rad2Deg;
            Vector2 centre = (a.position + b.position) * 0.5f;
            if (_pinchDistance > 1f && a.phase != TouchPhase.Began && b.phase != TouchPhase.Began)
            {
                Zoom(_pinchDistance / Mathf.Max(1f, distance));
                _yaw -= Mathf.DeltaAngle(_pinchAngle, angle);
                _pitch = Mathf.Clamp(_pitch - (centre.y - _pinchCentre.y) * 0.15f, MinPitch, MaxPitch);
            }
            _pinchDistance = distance;
            _pinchAngle = angle;
            _pinchCentre = centre;
        }

        private void UpdateKeys()
        {
            float x = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1f : 0f)
                - (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
            float z = (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1f : 0f)
                - (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
            if (Mathf.Abs(x) + Mathf.Abs(z) < 0.01f) return;
            float speed = Mathf.Max(1.5f, _distance * 0.9f) * Time.unscaledDeltaTime;
            Quaternion yaw = Quaternion.Euler(0f, _yaw, 0f);
            _anchor += yaw * new Vector3(x, 0f, z).normalized * speed;
            ClampAnchor();
        }

        /// <summary>Сдвиг карты за пальцем или мышью: экранные пиксели в единицы сцены у земли.</summary>
        private void Pan(Vector2 pixels)
        {
            float unitsPerPixel = 2f * _distance * Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
            Quaternion yaw = Quaternion.Euler(0f, _yaw, 0f);
            float pitchStretch = 1f / Mathf.Max(0.35f, Mathf.Sin(_pitch * Mathf.Deg2Rad));
            _anchor -= yaw * new Vector3(pixels.x * unitsPerPixel, 0f, pixels.y * unitsPerPixel * pitchStretch);
            ClampAnchor();
        }

        private void Zoom(float factor)
        {
            _distance = Mathf.Clamp(_distance * factor, MinDistance, MaxDistance);
        }

        private void ClampAnchor()
        {
            float halfW = _widthKm * 0.5f * WorldScale, halfH = _heightKm * 0.5f * WorldScale;
            _anchor.x = Mathf.Clamp(_anchor.x, -halfW, halfW);
            _anchor.z = Mathf.Clamp(_anchor.z, -halfH, halfH);
            _anchor.y = ReliefAt(LocalToPoint(_anchor));
        }

        private void ApplyCamera()
        {
            if (_camera == null || _root == null) return;
            Quaternion rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 target = _root.TransformPoint(_anchor);
            // The map presentation can be expanded so full-size pack models fit
            // between landmarks. Keep zoom expressed in authored map units.
            float displayScale = Mathf.Max(1f, _root.lossyScale.x);
            _camera.farClipPlane = 400f * displayScale;
            _camera.transform.SetPositionAndRotation(
                target - rotation * Vector3.forward * (_distance * displayScale), rotation);
        }

        private void Pick(Vector2 screen)
        {
            if (ScreenToPoint(screen, out Vector2 point)) PointPicked?.Invoke(point);
        }

        private static bool OverUi(int pointerId)
        {
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject(pointerId);
        }

        // --- сетка --------------------------------------------------------------------------------------

        // Bound cooperative work after each sampled fill vertex / ribbon pair,
        // rather than after an entire zone. A single index open/query remains an
        // atomic operation; its actual maximum is measured by the runtime probes.
        private sealed class OverlayBuildBudget
        {
            private readonly RoaWorldMap3D _owner;
            private readonly int _generation;
            private double _started = Time.realtimeSinceStartupAsDouble;
            public OverlayBuildBudget(RoaWorldMap3D owner, int generation) { _owner = owner; _generation = generation; }
            public bool Cancelled => _owner == null || _owner._root == null || _owner._zonesBuildGeneration != _generation;
            public bool Expired => Time.realtimeSinceStartupAsDouble - _started >= .004d;
            public void Restart() => _started = Time.realtimeSinceStartupAsDouble;
        }

        private IEnumerator SampleReliefIncrementally(Vector2 point, RoaWorldMapHeightCache.HeightSample result)
        {
            result.Reset();
            if (_sectorIndex == null && _root != null) BuildSectorIndex();
            if (_sectorIndex != null && _sectorIndex.TryGetValue(SectorKey(point), out var candidates))
                foreach (var appearance in candidates)
                {
                    if (appearance == null) continue;
                    yield return appearance.SampleHeight(point, result);
                    if (result.Cancelled || result.Found) yield break;
                }
            if (_exteriorSurface != null)
            {
                yield return _exteriorSurface.SampleHeight(point, result);
                if (result.Cancelled || result.Found) yield break;
            }
            result.Found = true;
            result.Height = _relief != null && _relief.Ready ? _relief.HeightAt(point.x, point.y) : 0f;
        }

        private Vector3 SampledPointToLocal(Vector2 point, float lift, float height) =>
            new Vector3((point.x - _widthKm * .5f) * WorldScale, height + lift, (_heightKm * .5f - point.y) * WorldScale);

        private static void AddOverlayTriangle(MeshBuilder mesh, int a, int b, int c)
        { mesh.Triangles.Add(a); mesh.Triangles.Add(b); mesh.Triangles.Add(c); }

        private IEnumerator AddDrapedCellIncrementally(MeshBuilder mesh, Vector2 corner, float size, Color color, float lift,
            OverlayBuildBudget budget, RoaWorldMapHeightCache.HeightSample sample)
        {
            int first = mesh.Vertices.Count;
            for (int j = 0; j <= FillSteps; j++) for (int i = 0; i <= FillSteps; i++)
            {
                if (budget.Cancelled) { sample.Cancelled = true; yield break; }
                Vector2 point = corner + new Vector2(size * i / FillSteps, size * j / FillSteps);
                yield return SampleReliefIncrementally(point, sample);
                if (sample.Cancelled || _root == null) yield break;
                mesh.Vertices.Add(SampledPointToLocal(point, lift, sample.Height)); mesh.Colors.Add(color);
                if (!budget.Expired) continue;
                yield return null; budget.Restart();
            }
            int stride = FillSteps + 1;
            for (int j = 0; j < FillSteps; j++) for (int i = 0; i < FillSteps; i++)
            {
                int a = first + j * stride + i;
                AddOverlayTriangle(mesh, a, a + stride, a + 1);
                AddOverlayTriangle(mesh, a + 1, a + stride, a + stride + 1);
            }
        }

        private IEnumerator AddEdgeIncrementally(MeshBuilder mesh, JObject zone, Dictionary<int, JObject> cells,
            int col, int row, char side, float size, OverlayBuildBudget budget, RoaWorldMapHeightCache.HeightSample sample)
        {
            if (budget.Cancelled) { sample.Cancelled = true; yield break; }
            Vector2 a, b;
            switch (side)
            {
                case 'n': a = new Vector2(col * size, row * size); b = new Vector2((col + 1) * size, row * size); break;
                case 's': a = new Vector2(col * size, (row + 1) * size); b = new Vector2((col + 1) * size, (row + 1) * size); break;
                case 'w': a = new Vector2(col * size, row * size); b = new Vector2(col * size, (row + 1) * size); break;
                default: a = new Vector2((col + 1) * size, row * size); b = new Vector2((col + 1) * size, (row + 1) * size); break;
            }
            RoaWorldMapRoute.Step(col, row, side, out int nc, out int nr);
            bool open = RoaWorldMapRoute.IsOpen(zone, side) && cells.ContainsKey(nc * 1000 + nr);
            if (!open)
            {
                yield return AddDrapedRibbonIncrementally(mesh, a, b, .35f, LineColor, LineLift, budget, sample); yield break;
            }
            yield return AddDrapedRibbonIncrementally(mesh, a, Vector2.Lerp(a, b, .36f), .35f, LineColor, LineLift, budget, sample);
            if (sample.Cancelled || _root == null) yield break;
            yield return AddDrapedRibbonIncrementally(mesh, Vector2.Lerp(a, b, .64f), b, .35f, LineColor, LineLift, budget, sample);
        }

        private IEnumerator AddDrapedRibbonIncrementally(MeshBuilder mesh, Vector2 from, Vector2 to, float widthKm, Color color, float lift,
            OverlayBuildBudget budget, RoaWorldMapHeightCache.HeightSample sample)
        {
            Vector2 along = to - from; float length = along.magnitude;
            if (length < .01f) yield break;
            Vector2 side = new Vector2(-along.y, along.x) / length * (widthKm * .5f);
            int steps = Mathf.Max(1, Mathf.CeilToInt(length / 2.5f)); int first = mesh.Vertices.Count;
            for (int i = 0; i <= steps; i++)
            {
                if (budget.Cancelled) { sample.Cancelled = true; yield break; }
                Vector2 at = Vector2.Lerp(from, to, (float)i / steps), left = at - side, right = at + side;
                yield return SampleReliefIncrementally(left, sample);
                if (sample.Cancelled || _root == null) yield break;
                mesh.Vertices.Add(SampledPointToLocal(left, lift, sample.Height)); mesh.Colors.Add(color);
                yield return SampleReliefIncrementally(right, sample);
                if (sample.Cancelled || _root == null) yield break;
                mesh.Vertices.Add(SampledPointToLocal(right, lift, sample.Height)); mesh.Colors.Add(color);
                if (!budget.Expired) continue;
                yield return null; budget.Restart();
            }
            for (int i = 0; i < steps; i++)
            {
                int a = first + i * 2;
                AddOverlayTriangle(mesh, a, a + 2, a + 1); AddOverlayTriangle(mesh, a + 1, a + 2, a + 3);
            }
        }

        /// <summary>Клетка зоны, лежащая на рельефе: сетка FillSteps×FillSteps с высотой в каждом узле.</summary>
        private void AddDrapedCell(MeshBuilder mesh, Vector2 corner, float size, Color color, float lift)
        {
            int first = mesh.Vertices.Count;
            for (int j = 0; j <= FillSteps; j++)
            {
                for (int i = 0; i <= FillSteps; i++)
                {
                    Vector2 point = corner + new Vector2(size * i / FillSteps, size * j / FillSteps);
                    mesh.Vertices.Add(PointToLocal(point, lift));
                    mesh.Colors.Add(color);
                }
            }
            int stride = FillSteps + 1;
            for (int j = 0; j < FillSteps; j++)
            {
                for (int i = 0; i < FillSteps; i++)
                {
                    int a = first + j * stride + i;
                    mesh.Triangles.AddRange(new[] { a, a + stride, a + 1, a + 1, a + stride, a + stride + 1 });
                }
            }
        }

        /// <summary>Граница зоны по стороне: сплошная, у открытых ворот — с проёмом посередине.</summary>
        private void AddEdge(MeshBuilder mesh, JObject zone, Dictionary<int, JObject> cells, int col, int row, char side, float size)
        {
            Vector2 a, b;
            switch (side)
            {
                case 'n': a = new Vector2(col * size, row * size); b = new Vector2((col + 1) * size, row * size); break;
                case 's': a = new Vector2(col * size, (row + 1) * size); b = new Vector2((col + 1) * size, (row + 1) * size); break;
                case 'w': a = new Vector2(col * size, row * size); b = new Vector2(col * size, (row + 1) * size); break;
                default: a = new Vector2((col + 1) * size, row * size); b = new Vector2((col + 1) * size, (row + 1) * size); break;
            }
            RoaWorldMapRoute.Step(col, row, side, out int nc, out int nr);
            bool open = RoaWorldMapRoute.IsOpen(zone, side) && cells.ContainsKey(nc * 1000 + nr);
            if (!open)
            {
                AddDrapedRibbon(mesh, a, b, 0.35f, LineColor, LineLift);
                return;
            }
            // Проём ворот — треть стороны посередине.
            AddDrapedRibbon(mesh, a, Vector2.Lerp(a, b, 0.36f), 0.35f, LineColor, LineLift);
            AddDrapedRibbon(mesh, Vector2.Lerp(a, b, 0.64f), b, 0.35f, LineColor, LineLift);
        }

        /// <summary>Лента по рельефу между двумя точками карты; ширина — в километрах.</summary>
        private void AddDrapedRibbon(MeshBuilder mesh, Vector2 from, Vector2 to, float widthKm, Color color, float lift)
        {
            Vector2 along = to - from;
            float length = along.magnitude;
            if (length < 0.01f) return;
            Vector2 side = new Vector2(-along.y, along.x) / length * (widthKm * 0.5f);
            int steps = Mathf.Max(1, Mathf.CeilToInt(length / 2.5f));
            int first = mesh.Vertices.Count;
            for (int i = 0; i <= steps; i++)
            {
                Vector2 at = Vector2.Lerp(from, to, (float)i / steps);
                mesh.Vertices.Add(PointToLocal(at - side, lift));
                mesh.Vertices.Add(PointToLocal(at + side, lift));
                mesh.Colors.Add(color);
                mesh.Colors.Add(color);
            }
            for (int i = 0; i < steps; i++)
            {
                int a = first + i * 2;
                mesh.Triangles.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
            }
        }

        private void AddMesh(Transform parent, string name, MeshBuilder data, int queue)
        {
            if (data.Vertices.Count == 0) return;
            var mesh = new Mesh { name = "WorldMap" + name };
            if (data.Vertices.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(data.Vertices);
            mesh.SetColors(data.Colors);
            mesh.SetTriangles(data.Triangles, 0);
            mesh.RecalculateBounds();
            _meshes.Add(mesh);
            var go = new GameObject(name);
            go.layer = MapLayer;
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = OverlayMaterial(queue);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        private Material OverlayMaterial(int queue)
        {
            if (_overlayMaterial == null) _overlayMaterial = TransparentMaterial("WorldMapOverlay");
            var material = new Material(_overlayMaterial) { renderQueue = queue };
            _materials.Add(material);
            return material;
        }

        private Transform Marker(string name, Color color, float size)
        {
            var root = new GameObject(name);
            root.layer = MapLayer;
            root.transform.SetParent(_root, false);
            if (_markerMaterial == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
                _markerMaterial = new Material(shader) { name = "WorldMapMarker" };
            }
            var material = new Material(_markerMaterial) { color = color };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            // Флажок: древко и шар над ним — видно при любом масштабе камеры.
            GameObject pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pole.name = "Pole";
            Discard(pole.GetComponent<Collider>());
            pole.layer = MapLayer;
            pole.transform.SetParent(root.transform, false);
            pole.transform.localScale = new Vector3(size * 0.12f, size * 1.6f, size * 0.12f);
            pole.transform.localPosition = new Vector3(0f, size * 1.6f, 0f);
            pole.GetComponent<Renderer>().sharedMaterial = material;
            GameObject head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            head.name = "Head";
            Discard(head.GetComponent<Collider>());
            head.layer = MapLayer;
            head.transform.SetParent(root.transform, false);
            head.transform.localScale = Vector3.one * size;
            head.transform.localPosition = new Vector3(0f, size * 3.3f, 0f);
            head.GetComponent<Renderer>().sharedMaterial = material;
            return root.transform;
        }

        private static Material TransparentMaterial(string name)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Transparent");
            var material = new Material(shader) { name = name };
            if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_Blend")) material.SetFloat("_Blend", 0f);
            if (material.HasProperty("_SrcBlend")) material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend")) material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
            if (material.HasProperty("_Cull")) material.SetFloat("_Cull", (float)CullMode.Off);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
            if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
            if (material.HasProperty("_ColorMode")) material.SetFloat("_ColorMode", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.EnableKeyword("_ALPHABLEND_ON");
            material.DisableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            return material;
        }

        /// <summary>Удаление и в игре, и в пробах редактора (там Destroy запрещён).</summary>
        private static void Discard(UnityEngine.Object target)
        {
            if (target == null) return;
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }

        private static Transform FindDeep(Transform root, string name)
        {
            foreach (Transform node in root.GetComponentsInChildren<Transform>(true))
                if (node.name == name) return node;
            return null;
        }

        private void ReleaseOverlays()
        {
            ReleaseStorm();
            ReleaseHunting();
            if (_zonesView != null) Destroy(_zonesView);
            if (_routeView != null) Destroy(_routeView);
            if (_highlightView != null) Destroy(_highlightView);
            _zonesView = _routeView = _highlightView = null;
            _routeSignature = _highlightSignature = null;
            foreach (Mesh mesh in _meshes) if (mesh != null) Destroy(mesh);
            _meshes.Clear();
            foreach (Material material in _materials) if (material != null) Destroy(material);
            _materials.Clear();
        }

        private void OnDestroy()
        {
            _preparedViewRevision++; _preparedFarNear?.StopForClose();
            _zonesBuildGeneration++;
            _prepared = false;
            _packedHeightLease?.Dispose(); _packedHeightLease = null;
            RoaWorldMapHeightCache.Clear();
            Close();
            ReleaseStreamedModels();
            SceneManager.sceneLoaded -= OnSceneLoadedForLighting;
            if (Application.isPlaying && _detailsScene.IsValid() && _detailsScene.isLoaded) SceneManager.UnloadSceneAsync(_detailsScene);
            if (Application.isPlaying && _scene.IsValid() && _scene.isLoaded) SceneManager.UnloadSceneAsync(_scene);
            RenderPipelineManager.beginCameraRendering -= BeginMapFog;
            RenderPipelineManager.endCameraRendering -= EndMapFog;
            while (_mapFogDepth > 0) EndMapFog(default, _camera);
            ReleaseOverlays();
            if (_overlayMaterial != null) Destroy(_overlayMaterial);
            if (_markerMaterial != null) Destroy(_markerMaterial);
        }

        private sealed class MeshBuilder
        {
            public readonly List<Vector3> Vertices = new List<Vector3>();
            public readonly List<Color> Colors = new List<Color>();
            public readonly List<int> Triangles = new List<int>();
        }
    }

    /// <summary>One preparation attempt; native yield objects still belong to Unity.</summary>
    internal sealed class RoaWorldMapPreparationRoutine : IEnumerator, IDisposable
    {
        private readonly Stack<IEnumerator> _pending = new Stack<IEnumerator>();
        private readonly Action<Exception> _failed;
        private object _current;
        private bool _disposed;

        public RoaWorldMapPreparationRoutine(IEnumerator routine, Action<Exception> failed)
        {
            _pending.Push(routine ?? throw new ArgumentNullException(nameof(routine)));
            _failed = failed ?? throw new ArgumentNullException(nameof(failed));
        }

        public object Current => _current;

        public bool MoveNext()
        {
            if (_disposed) return false;
            try
            {
                while (_pending.Count != 0)
                {
                    IEnumerator next = _pending.Peek();
                    if (!next.MoveNext())
                    {
                        _pending.Pop();
                        (next as IDisposable)?.Dispose();
                        continue;
                    }
                    object value = next.Current;
                    if (value is IEnumerator nested) { _pending.Push(nested); continue; }
                    _current = value;
                    return true;
                }
                _disposed = true;
                _current = null;
                return false;
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                Finish(error);
                return false;
            }
        }

        public void Dispose() => Finish(null);

        private void Finish(Exception error)
        {
            if (_disposed) return;
            _disposed = true;
            _current = null;
            while (_pending.Count != 0)
            {
                IEnumerator next = _pending.Pop();
                try { (next as IDisposable)?.Dispose(); }
                catch (Exception cleanup) when (!(cleanup is OutOfMemoryException))
                {
                    error = error == null ? cleanup : new AggregateException(error, cleanup);
                }
            }
            if (error != null) _failed(error);
        }

        public void Reset() => throw new NotSupportedException();
    }
}
