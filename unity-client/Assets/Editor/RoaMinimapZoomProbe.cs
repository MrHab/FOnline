#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Приближение миникарты. Проверяет и расчёт окна (ярусы, следование за игроком,
    /// упор в края карты), и саму панель: кнопки «+»/«−» стоят в рамке карты, ловят
    /// луч и двигают ярус, слой карты растёт вместе с ярусом, а значок игрока и
    /// маркеры гасят масштаб, чтобы не расплываться.
    /// </summary>
    [InitializeOnLoad]
    public static class RoaMinimapZoomProbe
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const float Frame = 164f;
        private static readonly string Request = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
            "Library", "MinimapZoom.request");
        private static readonly string Result = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
            "Library", "MinimapZoom.result.txt");

        static RoaMinimapZoomProbe() { EditorApplication.update += PollRequest; }

        private static void PollRequest()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling
                || EditorApplication.isUpdating || !File.Exists(Request)) return;
            File.Delete(Request);
            List<string> failures = CheckAll();
            File.WriteAllText(Result, failures.Count == 0 ? "OK" : string.Join("\n", failures));
            if (failures.Count == 0) Debug.Log("[MinimapZoom] OK: миникарта и карта по M");
            else Debug.LogError("[MinimapZoom] FAIL\n" + string.Join("\n", failures));
        }

        [MenuItem("Realm of Ashes/Probe/Minimap zoom")]
        public static void Run()
        {
            List<string> failures = CheckAll();
            if (failures.Count == 0)
            {
                Debug.Log("[MinimapZoom] OK: центрирование игрока, масштаб карты по M, кнопки HUD.");
                if (Application.isBatchMode) EditorApplication.Exit(0);
                return;
            }
            Debug.LogError("[MinimapZoom] FAIL\n" + string.Join("\n", failures));
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }

        private static List<string> CheckAll()
        {
            var failures = new List<string>();
            try
            {
                CheckViewport(failures);
                CheckPanel(failures);
                CheckLocationMap(failures);
            }
            catch (Exception error)
            {
                failures.Add("проба упала: " + error);
            }
            return failures;
        }

        /// <summary>Расчёт окна: масштаб по ярусу, следование за игроком и упор в края.</summary>
        private static void CheckViewport(List<string> failures)
        {
            RoaMinimap.Viewport(1f, new Vector2(0.1f, 0.9f), Frame, out float scale, out Vector2 offset);
            if (Mathf.Abs(scale - RoaMinimap.CameraAlignScale) > 0.001f)
                failures.Add("ярус 1 меняет масштаб слоя карты: " + scale);
            if (offset.sqrMagnitude > 0.01f)
                failures.Add("на ярусе 1 карта уезжает из центра: " + offset);

            RoaMinimap.Viewport(4f, new Vector2(0.5f, 0.5f), Frame, out float farScale, out Vector2 centred);
            if (Mathf.Abs(farScale - RoaMinimap.CameraAlignScale * 4f) > 0.001f)
                failures.Add("ярус 4 не растягивает слой карты вчетверо: " + farScale);
            if (centred.sqrMagnitude > 0.01f)
                failures.Add("игрок в центре карты, а окно смещено: " + centred);

            // Игрок сместился на четверть карты — окно идёт за ним.
            RoaMinimap.Viewport(4f, new Vector2(0.75f, 0.5f), Frame, out _, out Vector2 followed);
            if (followed.sqrMagnitude < 1f) failures.Add("окно не пошло за игроком: " + followed);

            // У самого края окно упирается: дальше открылась бы пустота за картой.
            RoaMinimap.Viewport(4f, new Vector2(1f, 1f), Frame, out _, out Vector2 corner);
            float limit = Frame * 0.5f * RoaMinimap.CameraAlignScale * 4f - Frame * 0.70710678f;
            if (corner.magnitude > limit * Mathf.Sqrt(2f) + 0.5f)
                failures.Add("в углу карты окно уехало за её край: " + corner);

            // The HUD must keep the player at the centre even at map edges.
            foreach (float zoom in new[] { 1f, 4f })
            {
                Vector2 focus = new Vector2(0.98f, 0.08f);
                RoaMinimap.Viewport(zoom, focus, Frame, false, out float hudScale, out Vector2 hudOffset);
                Vector2 playerFromCentre = (focus - new Vector2(0.5f, 0.5f)) * Frame * hudScale;
                Vector2 screenPosition = (Vector2)(Quaternion.Euler(0f, 0f, RoaMinimap.CameraAlignDeg)
                    * (Vector3)playerFromCentre) + hudOffset;
                if (screenPosition.magnitude > 0.01f)
                    failures.Add("игрок у края миникарты ушёл из центра на ярусе " + zoom + ": " + screenPosition);
            }

            // Ярусы целые и держатся в пределах.
            GameObject host = new GameObject("MinimapZoomState");
            try
            {
                RoaMinimap minimap = host.AddComponent<RoaMinimap>();
                minimap.SetZoom(RoaMinimap.MaxZoom + 5f);
                if (!Mathf.Approximately(minimap.Zoom, RoaMinimap.MaxZoom))
                    failures.Add("ярус ушёл выше предела: " + minimap.Zoom);
                minimap.ZoomBy(-10);
                if (!Mathf.Approximately(minimap.Zoom, RoaMinimap.MinZoom))
                    failures.Add("ярус ушёл ниже единицы: " + minimap.Zoom);
                minimap.ZoomBy(1);
                if (!Mathf.Approximately(minimap.Zoom, 2f))
                    failures.Add("шаг приближения не целый: " + minimap.Zoom);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        /// <summary>Панель: кнопки на месте, ловят луч и двигают ярус, маркеры не пухнут.</summary>
        private static void CheckPanel(List<string> failures)
        {
            GameObject host = null;
            try
            {
                string path = Path.GetFullPath(Path.Combine(Application.dataPath,
                                                            "../../data/locations/settlement.json"));
                LocationDefinition location = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(path));
                host = new GameObject("MinimapZoomProbe");
                RoaMinimap minimap = host.AddComponent<RoaMinimap>();
                minimap.enabled = false;
                minimap.SetLocation(location);
                LoadBakedSettlement(minimap, location, failures);
                minimap.SetZoom(RoaMinimap.MinZoom);
                float halfMetre = minimap.WorldToMapContinuousNormalized(new Vector3(0.5f, 0f, 0f)).x
                    - minimap.WorldToMapContinuousNormalized(Vector3.zero).x;
                if (Mathf.Abs(halfMetre - 0.5f / (minimap.MapWidth * RoaCoords.Tile)) > 0.0001f)
                    failures.Add("слежение миникарты округляет перемещение внутри тайла");

                var owner = host.AddComponent<RoaHudCanvas>();
                owner.enabled = false;
                owner.Configure(null, null, minimap, null, null);
                Canvas canvas = host.GetComponentInChildren<Canvas>(true);
                if (canvas == null) { failures.Add("канва HUD не собралась"); return; }
                Call(owner, "Update");
                Canvas.ForceUpdateCanvases();
                RawImage hudImage = typeof(RoaHudCanvas).GetField("_mapImage", Private)
                    ?.GetValue(owner) as RawImage;
                if (hudImage == null || hudImage.texture != minimap.MapTexture || !minimap.HasSnapshot)
                    failures.Add("миникарта HUD не использует запечённый снимок зоны");

                // The decorative HUD prefab also has an inactive child named Map.
                // Measure the live map frame, not that sample element.
                RectTransform frame = typeof(RoaHudCanvas).GetField("_mapFrame", Private)
                    ?.GetValue(owner) as RectTransform;
                RectTransform rotor = Find(canvas, "Rotor");
                Button zoomIn = FindButton(canvas, "MinimapZoomIn");
                Button zoomOut = FindButton(canvas, "MinimapZoomOut");
                if (frame == null || rotor == null || zoomIn == null || zoomOut == null)
                {
                    failures.Add("в панели миникарты нет рамки, слоя карты или кнопок приближения");
                    return;
                }

                // Контроль: по заведомо рабочей кнопке «КАРТА МИРА» луч обязан пройти.
                // Без этого «луч не прошёл» у кнопок приближения ничего не доказывает:
                // в edit mode канва раздаёт глубину только после отрисовки.
                Button world = FindButton(canvas, "WorldMap");
                bool raycastWorks = world != null
                    && RaycastHits(canvas, ScreenCentre(world.image.rectTransform, canvas), world.gameObject, out _);

                RectTransform panel = Find(canvas, "Minimap");
                RectTransform title = Find(canvas, "Title");
                // Кнопки стоят в панели миникарты, но не поверх самой карты и не под
                // заголовком: иначе их не найти или они закрывают то, ради чего пришли.
                foreach (Button button in new[] { zoomIn, zoomOut })
                {
                    Vector2 centre = ScreenCentre(button.image.rectTransform, canvas);
                    if (panel == null || !RectTransformUtility.RectangleContainsScreenPoint(panel, centre, canvas.worldCamera))
                        failures.Add(button.name + ": кнопка вне панели миникарты, точка " + centre);
                    if (RectTransformUtility.RectangleContainsScreenPoint(frame, centre, canvas.worldCamera))
                        failures.Add(button.name + ": кнопка закрывает саму карту (кнопка " + centre
                            + ", рамка " + ScreenCentre(frame, canvas) + ", размер " + frame.rect.size + ")");
                    if (title != null && RectTransformUtility.RectangleContainsScreenPoint(title, centre, canvas.worldCamera))
                        failures.Add(button.name + ": кнопка попала под заголовок панели");
                    if (world != null && RectTransformUtility.RectangleContainsScreenPoint(
                            world.image.rectTransform, centre, canvas.worldCamera))
                        failures.Add(button.name + ": кнопка налезает на «КАРТА МИРА»");
                    if (raycastWorks && !RaycastHits(canvas, centre, button.gameObject, out string hits))
                        failures.Add(button.name + ": по кнопке не проходит луч — нажатие до неё не дойдёт"
                            + " (точка " + centre + ", луч поймал: " + hits + ")");
                }

                // Нажатие двигает ярус, и слой карты следом растёт.
                float before = minimap.Zoom;
                zoomIn.onClick.Invoke();
                if (!Mathf.Approximately(minimap.Zoom, before + 1f))
                    failures.Add("кнопка «+» не приблизила карту: " + minimap.Zoom);
                Call(owner, "Update");
                Canvas.ForceUpdateCanvases();
                float scaled = rotor.localScale.x;
                if (Mathf.Abs(scaled - RoaMinimap.CameraAlignScale * minimap.Zoom) > 0.01f)
                    failures.Add("слой карты не вырос под ярус: " + scaled);

                RectTransform arrow = Find(canvas, "Player");
                if (arrow == null) failures.Add("значок игрока не найден");
                else if (Mathf.Abs(arrow.localScale.x - 1f / minimap.Zoom) > 0.01f)
                    failures.Add("значок игрока растёт вместе с картой: " + arrow.localScale.x);

                zoomOut.onClick.Invoke();
                if (!Mathf.Approximately(minimap.Zoom, before))
                    failures.Add("кнопка «−» не вернула ярус: " + minimap.Zoom);
                if (!raycastWorks)
                    Debug.Log("[MinimapZoom] луч канвы в edit mode молчит даже на «КАРТА МИРА» —"
                        + " проверка нажимаемости пропущена, геометрия кнопок проверена рамкой.");
                CaptureLocationMap(canvas, 1280, 720, "minimap-desktop.png");
                CaptureLocationMap(canvas, 844, 390, "minimap-mobile-landscape.png");
            }
            finally
            {
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static Vector2 ScreenCentre(RectTransform rect, Canvas canvas)
        {
            return RectTransformUtility.WorldToScreenPoint(canvas.worldCamera, rect.TransformPoint(rect.rect.center));
        }

        private static void CheckLocationMap(List<string> failures)
        {
            GameObject host = null;
            try
            {
                string path = Path.GetFullPath(Path.Combine(Application.dataPath,
                    "../../data/locations/settlement.json"));
                LocationDefinition location = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(path));
                host = new GameObject("LocationMapZoomProbe");
                RoaMinimap minimap = host.AddComponent<RoaMinimap>();
                minimap.enabled = false;
                minimap.SetLocation(location);
                LoadBakedSettlement(minimap, location, failures);
                RoaMapWindowCanvas window = host.AddComponent<RoaMapWindowCanvas>();
                window.enabled = false;
                window.Minimap = minimap;
                window.Open();
                CheckMovementGate(window, host, failures);
                if (!minimap.HasSnapshot || minimap.MapTexture.width < 1024)
                    failures.Add("карта по M не использует запечённое изображение высокого разрешения");

                Canvas canvas = host.GetComponentsInChildren<Canvas>(true)
                    .FirstOrDefault(candidate => candidate.name == "MapWindowCanvas");
                if (canvas == null) { failures.Add("канва карты по M не собралась"); return; }
                Button zoomIn = FindButton(canvas, "MapZoomIn");
                Button zoomOut = FindButton(canvas, "MapZoomOut");
                RectTransform map = Find(canvas, "Map");
                RectTransform rotor = Find(canvas, "Rotor");
                RectTransform arrow = Find(canvas, "Player");
                if (zoomIn == null || zoomOut == null || map == null || rotor == null || arrow == null)
                {
                    failures.Add("карта по M: отсутствует карта, игрок или кнопки масштаба");
                    return;
                }
                foreach (Button button in new[] { zoomIn, zoomOut })
                {
                    Vector2 centre = ScreenCentre(button.image.rectTransform, canvas);
                    if (RectTransformUtility.RectangleContainsScreenPoint(map, centre, canvas.worldCamera))
                        failures.Add("кнопка " + button.name + " закрывает карту");
                }
                zoomIn.onClick.Invoke();
                if (Mathf.Abs(rotor.localScale.x - RoaMinimap.CameraAlignScale * 2f) > 0.01f
                    || Mathf.Abs(arrow.localScale.x - 0.5f) > 0.01f)
                    failures.Add("кнопка + не приблизила карту по M с постоянным размером значка");
                GameObject player = new GameObject("MapProbePlayer", typeof(CharacterController),
                    typeof(RoaPlayerController));
                player.transform.SetParent(host.transform, false);
                minimap.SetPlayer(player.GetComponent<RoaPlayerController>());
                Vector2 offsetBeforeMove = rotor.anchoredPosition;
                Vector2 markerBeforeMove = arrow.anchoredPosition;
                player.transform.position = new Vector3(10f, 0f, 10f);
                Call(window, "Refresh");
                if ((rotor.anchoredPosition - offsetBeforeMove).sqrMagnitude > 0.01f
                    || (arrow.anchoredPosition - markerBeforeMove).sqrMagnitude < 0.01f)
                    failures.Add("карта по M следует за игроком вместо свободного обзора");
                window.ZoomBy(2);
                typeof(RoaMapWindowCanvas).GetMethod("PanByScreenDelta", Private)
                    .Invoke(window, new object[] { new Vector2(80f, 0f) });
                Call(window, "Refresh");
                if (rotor.anchoredPosition.x < 10f)
                    failures.Add("карту по M нельзя перетащить независимо от игрока");
                var mapMarkers = (List<RoaMinimap.Marker>)typeof(RoaMinimap)
                    .GetField("_markers", Private).GetValue(minimap);
                mapMarkers.Insert(0, new RoaMinimap.Marker(RoaMinimap.MarkerKind.Death,
                    new Vector3(12f, 0f, 8f)));
                Call(window, "Refresh");
                if (!canvas.GetComponentsInChildren<Image>(true).Any(image => image.gameObject.activeInHierarchy
                    && image.sprite == RoaDeathMapMarker.Sprite))
                    failures.Add("белый череп не появился на карте по M");
                CaptureLocationMap(canvas, 1280, 720, "desktop.png");
                CaptureLocationMap(canvas, 844, 390, "mobile-landscape.png");
                window.ZoomBy(-2);
                zoomOut.onClick.Invoke();
                if (Mathf.Abs(rotor.localScale.x - RoaMinimap.CameraAlignScale) > 0.01f)
                    failures.Add("кнопка − не вернула карту по M к исходному масштабу");
            }
            finally
            {
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static void CheckMovementGate(RoaMapWindowCanvas window, GameObject host,
            List<string> failures)
        {
            // Keep Awake from starting the game: only the panel policy is under test.
            GameObject bootstrapHost = new GameObject("MapMovementGateProbe");
            bootstrapHost.SetActive(false);
            bootstrapHost.transform.SetParent(host.transform, false);
            RoaGameBootstrap bootstrap = bootstrapHost.AddComponent<RoaGameBootstrap>();
            bootstrap.MapWindow = window;
            PropertyInfo active = typeof(RoaGameBootstrap).GetProperty("Active",
                BindingFlags.Static | BindingFlags.Public);
            object previous = active.GetValue(null);
            try
            {
                active.GetSetMethod(true).Invoke(null, new object[] { bootstrap });
                if (!RoaGameBootstrap.BlocksWorldHud || RoaGameBootstrap.BlocksPlayerMovement)
                    failures.Add("карта по M должна блокировать действия в мире, но оставлять движение");
                RoaPersonalBaseCanvas shelter = host.AddComponent<RoaPersonalBaseCanvas>();
                bootstrap.PersonalBaseCanvas = shelter;
                shelter.Open();
                if (window.IsOpen || !shelter.IsOpen || !RoaGameBootstrap.BlocksWorldHud || !RoaGameBootstrap.BlocksPlayerMovement)
                    failures.Add("управление убежищем должно закрывать карту и останавливать действия персонажа");
                window.Open();
                if (shelter.IsOpen || !window.IsOpen || !RoaGameBootstrap.BlocksWorldHud || RoaGameBootstrap.BlocksPlayerMovement)
                    failures.Add("повторное открытие карты должно закрывать убежище и возвращать движение");
                typeof(RoaGameBootstrap).GetField("_gameMenuOpen", Private).SetValue(bootstrap, true);
                if (!RoaGameBootstrap.BlocksPlayerMovement)
                    failures.Add("игровое меню поверх карты перестало останавливать движение");
            }
            finally
            {
                active.GetSetMethod(true).Invoke(null, new[] { previous });
            }
        }

        private static void CaptureLocationMap(Canvas canvas, int width, int height, string fileName)
        {
            const int layer = 29;
            var camera = new GameObject("MapZoomCaptureCamera").AddComponent<Camera>();
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                camera.enabled = false;
                camera.cullingMask = 1 << layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.07f, 0.07f, 0.06f, 1f);
                camera.targetTexture = target;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 10f;
                foreach (Transform node in canvas.GetComponentsInChildren<Transform>(true))
                    node.gameObject.layer = layer;
                Canvas.ForceUpdateCanvases();
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                image.Apply();
                string directory = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                    "Library", "AgentCaptures", "MapZoom");
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, fileName), image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = null;
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.worldCamera = null;
                camera.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(image);
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(camera.gameObject);
            }
        }

        private static void LoadBakedSettlement(RoaMinimap minimap, LocationDefinition location,
            List<string> failures)
        {
            string bakedPath = Path.GetFullPath(Path.Combine(Application.dataPath,
                "../../public/assets/zone-maps/settlement.jpg"));
            if (!File.Exists(bakedPath))
            {
                failures.Add("нет запечённой карты поселения");
                return;
            }
            var baked = new Texture2D(2, 2);
            if (!ImageConversion.LoadImage(baked, File.ReadAllBytes(bakedPath), true)
                || baked.width < 1024 || baked.height < 1024)
                failures.Add("локальная карта не получила запечённое изображение 1024×1024");
            minimap.SetBakedMapForProbe(location.Id, baked);
        }

        private static bool RaycastHits(Canvas canvas, Vector2 screenPoint, GameObject target, out string report)
        {
            report = "нет райкастера";
            GraphicRaycaster raycaster = canvas.GetComponent<GraphicRaycaster>();
            if (raycaster == null) return false;
            if (EventSystem.current == null)
            {
                var events = new GameObject("MinimapZoomProbeEvents", typeof(EventSystem), typeof(StandaloneInputModule));
                events.hideFlags = HideFlags.HideAndDontSave;
            }
            var data = new PointerEventData(EventSystem.current) { position = screenPoint };
            var hits = new List<RaycastResult>();
            raycaster.Raycast(data, hits);
            report = hits.Count == 0 ? "пусто" : string.Join(", ", hits.Take(4).Select(hit => hit.gameObject.name));
            return hits.Any(hit => hit.gameObject == target || hit.gameObject.transform.IsChildOf(target.transform));
        }

        private static RectTransform Find(Canvas canvas, string name)
        {
            return canvas.GetComponentsInChildren<RectTransform>(true).FirstOrDefault(rect => rect.name == name);
        }

        private static Button FindButton(Canvas canvas, string name)
        {
            return canvas.GetComponentsInChildren<Button>(true).FirstOrDefault(button => button.name == name);
        }

        private static void Call(object target, string method)
        {
            target.GetType().GetMethod(method, Private)?.Invoke(target, Array.Empty<object>());
        }
    }
}
#endif
