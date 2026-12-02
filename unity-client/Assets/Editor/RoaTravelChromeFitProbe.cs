#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Call synchronously inside an existing guide-map capture, after its actual
    /// Canvas/cameras have settled at the desired fixed viewport. Uses live UI
    /// objects; changes only their warning/banner presentation for this fixture.
    /// No network action, new scene, runtime terrain rebuild or button click.
    /// </summary>
    public static class RoaTravelChromeFitProbe
    {
        [UnityEditor.MenuItem("Realm of Ashes/Checks/Guide capture camera composition")]
        public static void VerifyCameraComposition()
        {
            var routine = CameraCompositionCases();
            UnityEditor.EditorApplication.update += Tick;
            void Tick()
            {
                try { if (routine.MoveNext()) return; }
                catch (Exception error) { Debug.LogException(error); }
                UnityEditor.EditorApplication.update -= Tick;
                (routine as IDisposable)?.Dispose();
            }
        }

        static IEnumerator CameraCompositionCases()
        {
            var before = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            Need(!UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode && !before.isDirty, "composition proof requires clean Edit mode");
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Additive);
            var rows = new JArray();
            string output = "Logs/game-quality-goal/guide-camera-composition-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ");
            System.IO.Directory.CreateDirectory(output);
            var target = new RenderTexture(256, 128, 24);
            var pixels = new Texture2D(256, 128, TextureFormat.RGB24, false);
            var priorTarget = RenderTexture.active;
            try
            {
                target.Create();
                var world = new GameObject("Owned composition world camera").AddComponent<Camera>();
                world.transform.position = new Vector3(0, 0, -10);
                world.cullingMask = 1 << 30;
                world.clearFlags = CameraClearFlags.SolidColor;
                world.backgroundColor = Color.blue;
                world.targetTexture = target;
                var data = world.gameObject.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
                var ui = new GameObject("Owned composition UI camera").AddComponent<Camera>();
                ui.transform.position = new Vector3(0, 0, -10);
                ui.cullingMask = 1 << 31;
                ui.targetTexture = target;
                ui.orthographicSize = 1;
                ui.nearClipPlane = .1f; ui.farClipPlane = 100;
                var overlay = ui.gameObject.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
                overlay.renderType = UnityEngine.Rendering.Universal.CameraRenderType.Overlay;
                data.cameraStack.Add(ui);
                var canvas = new GameObject("Owned composition canvas", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
                canvas.gameObject.layer = 31;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = ui; canvas.planeDistance = 1;
                var image = new GameObject("Owned magenta UI sample", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                image.gameObject.layer = 31; image.transform.SetParent(canvas.transform, false);
                image.rectTransform.sizeDelta = new Vector2(64, 32); image.color = Color.magenta;
                foreach (bool orthographic in new[] { true, false })
                foreach (bool baseAdmitsUi in new[] { false, true })
                {
                    ui.orthographic = orthographic;
                    world.cullingMask = (1 << 30) | (baseAdmitsUi ? 1 << 31 : 0);
                    yield return null;
                    yield return null;
                    Canvas.ForceUpdateCanvases();
                    for (int render = 0; render < 3; render++)
                        RenderPipeline.SubmitRenderRequest(world, new RenderPipeline.StandardRequest { destination = target });
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, 256, 128), 0, 0); pixels.Apply();
                    Color center = pixels.GetPixel(128, 64);
                    bool visible = center.r > .7f && center.b > .7f && center.g < .3f;
                    string name = (orthographic ? "ortho" : "perspective") + (baseAdmitsUi ? "-base31" : "-base30");
                    System.IO.File.WriteAllBytes(output + "/" + name + ".png", pixels.EncodeToPNG());
                    rows.Add(new JObject { ["case"] = name, ["uiVisible"] = visible,
                        ["centerRGB"] = new JArray(center.r, center.g, center.b),
                        ["graphicDepth"] = image.depth, ["uiCameraEnabled"] = ui.isActiveAndEnabled,
                        ["canvasWidth"] = ((RectTransform)canvas.transform).rect.width,
                        ["canvasHeight"] = ((RectTransform)canvas.transform).rect.height,
                        ["imageCulled"] = image.canvasRenderer.cull,
                        ["baseRenderer"] = data.scriptableRenderer.GetType().FullName,
                        ["overlayRenderer"] = overlay.scriptableRenderer.GetType().FullName });
                }
            }
            finally
            {
                RenderTexture.active = priorTarget;
                UnityEngine.Object.DestroyImmediate(pixels); target.Release(); UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.SceneManagement.SceneManager.SetActiveScene(before);
                UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                System.IO.File.WriteAllText(output + "/report.json", new JObject { ["cases"] = rows,
                    ["sceneRestored"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene() == before && !before.isDirty }.ToString());
            }
            Debug.Log("[GUIDE COMPOSITION] Actual camera composition cases saved: " + output);
        }

        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static void Need(bool value, string why)
        { if (!value) throw new InvalidOperationException("Travel chrome fit: " + why); }
        static object Get(object owner, string name)
        {
            var field = owner.GetType().GetField(name, Hidden);
            Need(field != null, "probe field unavailable: " + name);
            return field.GetValue(owner);
        }
        static void Set(object owner, string name, object value)
        { owner.GetType().GetField(name, Hidden).SetValue(owner, value); }
        static Rect Bounds(Canvas canvas, RectTransform item)
        {
            var root = (RectTransform)canvas.transform;
            var corners = new Vector3[4]; item.GetWorldCorners(corners);
            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (var corner in corners)
            {
                var local = root.InverseTransformPoint(corner);
                min = Vector2.Min(min, new Vector2(local.x, local.y));
                max = Vector2.Max(max, new Vector2(local.x, local.y));
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
        static JObject JsonRect(Rect value) => new JObject {
            ["left"] = value.xMin, ["bottom"] = value.yMin,
            ["right"] = value.xMax, ["top"] = value.yMax };
        static bool Inside(Rect outer, Rect inner) => inner.xMin >= outer.xMin - .1f
            && inner.yMin >= outer.yMin - .1f && inner.xMax <= outer.xMax + .1f
            && inner.yMax <= outer.yMax + .1f;

        /// <summary>Requires the actual server-populated TravelMode and current capture target.</summary>
        public static JObject Run(RoaWorldOverviewCanvas overview, RoaKromkaShiftAndDetector source,
            string captureLabel, JArray evidence)
        {
            var result = new JObject { ["capture"] = captureLabel, ["status"] = "RUNNING",
                ["scope"] = "Actual widgets and moving guide camera; independent geometry/event camera for synthetic warning/banner fixtures; no fixture-pixel or hardware-click claim",
                ["scenarios"] = new JArray() };
            evidence.Add(result); // A failed case survives in the caller's normal failure report.
            Need(overview != null && overview.TravelMode && overview.Uses3D, "actual guide map is not open");
            Need(source != null, "actual shift warning source is absent");
            var canvas = overview.GetComponentsInChildren<Canvas>(true).Single(c => c.name == "WorldOverviewCanvas");
            var root = (RectTransform)canvas.transform;
            Need(canvas.GetComponent<GraphicRaycaster>() != null && EventSystem.current != null, "live UI raycaster/EventSystem missing");
            var view = canvas.transform.Find("WorldOverview/View3D");
            Need(view != null && view.gameObject.activeInHierarchy, "actual map View3D absent");
            var sourcePanel = (Image)Get(source, "_shiftPanel");
            var sourceText = (Text)Get(source, "_shiftText");
            var bannerText = (Text)Get(overview, "_travelBannerText");
            var targets = (IDictionary)Get(overview, "_travelTargets");
            Need(sourcePanel != null && sourceText != null && bannerText != null, "warning/banner widgets absent");
            Need(targets.Count > 0, "actual guide response has no destinations");
            var map = overview.Map3D;
            var camera = map.MapCamera;
            Need(camera != null, "actual map camera missing");
            // Snapshot before the first layout call: even an initially stale
            // fit frame/camera must be restored, rather than adopted as baseline.
            var frame = new Vector2Int(camera.pixelWidth, camera.pixelHeight);
            float scale = canvas.scaleFactor;
            bool panelActive = sourcePanel.gameObject.activeSelf;
            string warningText = sourceText.text, originalBanner = bannerText.text;
            var sourceCanvas = (Canvas)Get(source, "_canvas");
            Need(sourceCanvas != null, "actual shift warning canvas absent");
            bool sourceCanvasEnabled = sourceCanvas.enabled;
            object priorShiftSource = Get(overview, "_shiftSource");
            object anchor = Get(map, "_anchor"), distance = Get(map, "_distance");
            object fitFrame = Get(overview, "_travelFitFrame");
            var cameraPosition = camera.transform.position;
            var cameraRotation = camera.transform.rotation;
            float cameraFieldOfView = camera.fieldOfView;
            result["pixelWidth"] = frame.x; result["pixelHeight"] = frame.y;
            result["expectedDestinations"] = targets.Count;
            try
            {
                Set(overview, "_shiftSource", source);
                sourcePanel.gameObject.SetActive(false);
                // The baseline is the same actual server-populated guide view,
                // with warning presentation hidden for a deterministic transition.
                JObject baseline = Observe("warning-hidden");
                Vector3 beforeWarning = camera.transform.position;
                float beforeWarningFov = camera.fieldOfView;
                float oldBottom = baseline.Value<float>("bottomChromeTop");
                sourceText.text = "ОПАСНОСТЬ ЗА СТЕНОЙ\nНайдите укрытие до начала сдвига.";
                sourcePanel.gameObject.SetActive(true);
                JObject warning = Observe("warning-two-lines");
                Need(warning.Value<float>("bottomChromeTop") > oldBottom + .5f,
                    "warning fixture did not increase the actual occupied footer height");
                Need(Vector3.Distance(beforeWarning, camera.transform.position) > .00001f
                    || Mathf.Abs(beforeWarningFov - camera.fieldOfView) > .0001f,
                    "camera did not refit after warning appeared at the same pixel frame");
                warning["cameraRefittedAtSamePixelFrame"] = true;
                warning["previousFieldOfView"] = beforeWarningFov;

                // Change only the real banner Text. OpenForTravel would also
                // explicitly fit on open and would mask the stale-frame defect.
                Vector3 beforeBanner = camera.transform.position;
                float beforeBannerFov = camera.fieldOfView;
                float oldTop = warning.Value<float>("topChromeBottom");
                bannerText.text = originalBanner + "\nОставьте экипировку в хранилище города.";
                JObject banner = Observe("banner-one-extra-line");
                Need(banner.Value<float>("topChromeBottom") < oldTop - .5f,
                    "banner fixture did not increase the actual occupied header height");
                Need(Vector3.Distance(beforeBanner, camera.transform.position) > .00001f
                    || Mathf.Abs(beforeBannerFov - camera.fieldOfView) > .0001f,
                    "camera did not refit after banner grew at the same pixel frame");
                banner["cameraRefittedAtSamePixelFrame"] = true;
                banner["previousFieldOfView"] = beforeBannerFov;
                result["status"] = "PASS";
            }
            catch (Exception error)
            { result["status"] = "FAIL"; result["error"] = error.ToString(); throw; }
            finally
            {
                sourceText.text = warningText;
                sourcePanel.gameObject.SetActive(panelActive);
                bannerText.text = originalBanner;
                Set(overview, "_shiftSource", priorShiftSource);
                sourceCanvas.enabled = sourceCanvasEnabled;
                // Restore chrome and exact original camera, then lay out its
                // buttons while temporarily marking this pixel frame fitted.
                // Finally restore the original fit-frame validity too.
                typeof(RoaWorldOverviewCanvas).GetMethod("RefreshViewChrome", Hidden).Invoke(overview, null);
                // Restore pooled card dimensions before marking the original
                // viewport fitted. Otherwise the compact height change from
                // the last fixture invalidates that frame during teardown.
                typeof(RoaWorldOverviewCanvas).GetMethod("RefreshTravelButtonScale", Hidden).Invoke(overview, null);
                Set(map, "_anchor", anchor); Set(map, "_distance", distance);
                camera.fieldOfView = cameraFieldOfView;
                Set(overview, "_travelFitFrame", frame);
                typeof(RoaWorldMap3D).GetMethod("ApplyCamera", Hidden).Invoke(map, null);
                overview.LayoutTravelForProbe(); Canvas.ForceUpdateCanvases();
                Set(overview, "_travelFitFrame", fitFrame);
                bool restored = sourceCanvas.enabled == sourceCanvasEnabled && sourceText.text == warningText && sourcePanel.gameObject.activeSelf == panelActive
                    && bannerText.text == originalBanner && camera.pixelWidth == frame.x && camera.pixelHeight == frame.y
                    && Vector3.Distance(camera.transform.position, cameraPosition) < .00001f
                    && Quaternion.Angle(camera.transform.rotation, cameraRotation) < .0001f
                    && Mathf.Abs(camera.fieldOfView - cameraFieldOfView) < .0001f;
                restored = restored && Equals(Get(overview, "_travelFitFrame"), fitFrame)
                    && ReferenceEquals(Get(overview, "_shiftSource"), priorShiftSource);
                result["restorationDetails"] = new JObject {
                    ["position"] = Vector3.Distance(camera.transform.position, cameraPosition) < .00001f,
                    ["rotation"] = Quaternion.Angle(camera.transform.rotation, cameraRotation) < .0001f,
                    ["fieldOfView"] = Mathf.Abs(camera.fieldOfView - cameraFieldOfView) < .0001f,
                    ["fitFrame"] = Equals(Get(overview, "_travelFitFrame"), fitFrame),
                    ["warning"] = sourceText.text == warningText && sourcePanel.gameObject.activeSelf == panelActive,
                    ["banner"] = bannerText.text == originalBanner,
                    ["sourceCanvas"] = sourceCanvas.enabled == sourceCanvasEnabled };
                result["presentationAndCameraRestored"] = restored;
                if (!restored) result["status"] = "FAIL";
                Need(restored, "presentation/camera restoration failed");
            }
            return result;

            JObject Observe(string name)
            {
                overview.LayoutTravelForProbe(); Canvas.ForceUpdateCanvases();
                // Apply exactly the production presentation policy without
                // running detector/audio/hazard Update from a synchronous UI fixture.
                sourceCanvas.enabled = !overview.PresentsShiftWarning;
                var row = new JObject { ["name"] = name, ["buttons"] = new JArray() };
                ((JArray)result["scenarios"]).Add(row);
                Need(camera.pixelWidth == frame.x && camera.pixelHeight == frame.y
                    && Mathf.Abs(canvas.scaleFactor - scale) < .00001f,
                    "viewport/canvas scale changed during same-frame fixture");
                var buttons = overview.GetComponentsInChildren<Button>(false)
                    .Where(b => b.name.StartsWith("Travel:", StringComparison.Ordinal)).ToArray();
                row["activeDestinationCount"] = buttons.Length;
                row["activeDestinationIds"] = new JArray(buttons.Select(button => button.name));
                Need(buttons.Length == targets.Count, "not every actual destination has a visible button");
                row["beforeRenderRaycast"] = RaycastDiagnostic(buttons[0]);
                // A synchronous fit moved the camera. Render the unchanged
                // viewport so native Canvas pose/depth reaches the rendered frame
                // before testing the same global topmost event-delivery oracle.
                Need(camera.targetTexture != null, "guide capture render target is missing");
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = camera.targetTexture });
                else camera.Render();
                Canvas.ForceUpdateCanvases();
                row["afterRenderRaycast"] = RaycastDiagnostic(buttons[0]);
                // Captures temporarily put the production overlay on this
                // moving camera. Its native Canvas pose settles during render;
                // lay out against that settled pose using the ordinary path.
                // This second layout must not refit an already fitted camera.
                Vector3 fittedPosition = camera.transform.position;
                Quaternion fittedRotation = camera.transform.rotation;
                float fittedFov = camera.fieldOfView;
                overview.LayoutTravelForProbe(); Canvas.ForceUpdateCanvases();
                Need(Vector3.Distance(fittedPosition, camera.transform.position) < .00001f
                    && Quaternion.Angle(fittedRotation, camera.transform.rotation) < .0001f
                    && Mathf.Abs(fittedFov - camera.fieldOfView) < .0001f,
                    "settled capture layout unexpectedly moved the fitted camera");
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = camera.targetTexture });
                else camera.Render();
                Canvas.ForceUpdateCanvases();
                row["afterSettledLayoutRaycast"] = RaycastDiagnostic(buttons[0]);
                row["settledLayoutPreservedCamera"] = true;
                var obstacles = new List<(string name, Rect rect)>();
                foreach (string path in new[] { "Top", "TravelBanner", "Bottom", "ShiftWarning", "Compass" })
                {
                    var element = view.Find(path) as RectTransform;
                    if (element != null && element.gameObject.activeInHierarchy)
                        obstacles.Add((path, Bounds(canvas, element)));
                }
                var header = obstacles.Where(p => p.name == "Top" || p.name == "TravelBanner").ToArray();
                var footer = obstacles.Where(p => p.name == "Bottom" || p.name == "ShiftWarning").ToArray();
                Need(header.Length == 2 && footer.Length > 0, "actual guide chrome is incomplete");
                row["topChromeBottom"] = header.Min(p => p.rect.yMin);
                row["bottomChromeTop"] = footer.Max(p => p.rect.yMax);
                row["cameraPosition"] = new JArray(camera.transform.position.x, camera.transform.position.y, camera.transform.position.z);
                row["fieldOfView"] = camera.fieldOfView;
                var seen = new List<Rect>();
                foreach (var button in buttons)
                {
                    Rect rect = Bounds(canvas, (RectTransform)button.transform);
                    var detail = new JObject { ["name"] = button.name, ["rect"] = JsonRect(rect) };
                    ((JArray)row["buttons"]).Add(detail);
                    Need(button.isActiveAndEnabled && button.interactable, "destination unavailable: " + button.name);
                    detail["physicalWidth"] = rect.width * scale;
                    detail["physicalHeight"] = rect.height * scale;
                    Need(rect.width * scale >= 44f && rect.height * scale >= 44f,
                        "destination touch target is below 44 physical pixels: " + button.name);
                    var nameText = button.transform.Find("Name").GetComponent<Text>();
                    var distanceText = button.transform.Find("Distance").GetComponent<Text>();
                    detail["physicalNameFont"] = nameText.fontSize * scale;
                    detail["physicalDistanceFont"] = distanceText.fontSize * scale;
                    Need(nameText.fontSize * scale >= 14f && distanceText.fontSize * scale >= 12f,
                        "destination text is below physical readability minimum: " + button.name);
                    detail["namePreferredHeight"] = nameText.preferredHeight;
                    detail["nameAvailableHeight"] = nameText.rectTransform.rect.height;
                    detail["distancePreferredHeight"] = distanceText.preferredHeight;
                    detail["distanceAvailableHeight"] = distanceText.rectTransform.rect.height;
                    Need(nameText.preferredHeight <= nameText.rectTransform.rect.height + .1f
                        && distanceText.preferredHeight <= distanceText.rectTransform.rect.height + .1f,
                        "destination text is clipped at the actual fixture size: " + button.name);
                    Need(Inside(root.rect, rect), "destination outside actual canvas: " + button.name);
                    foreach (var obstacle in obstacles)
                        Need(!rect.Overlaps(obstacle.rect), "destination overlaps actual " + obstacle.name + ": " + button.name);
                    foreach (var other in seen)
                        Need(!rect.Overlaps(other), "destination buttons overlap: " + button.name);
                    seen.Add(rect);
                    var buttonRect = (RectTransform)button.transform;
                    var pointer = new PointerEventData(EventSystem.current) {
                        position = RectTransformUtility.WorldToScreenPoint(canvas.worldCamera,
                            buttonRect.TransformPoint(buttonRect.rect.center)) };
                    var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(pointer, hits);
                    bool hit = hits.Count > 0 && hits[0].gameObject.GetComponentInParent<Button>() == button;
                    detail["buttonReceivesGlobalEventSystemRaycast"] = hit;
                    detail["topGlobalRaycastObject"] = hits.Count > 0 ? hits[0].gameObject.name : "";
                    Need(hit, "actual button centre is blocked in EventSystem.RaycastAll: " + button.name);
                }
                row["status"] = "PASS";
                return row;
            }

            JObject RaycastDiagnostic(Button button)
            {
                var rect = (RectTransform)button.transform;
                var eventCamera = canvas.GetComponent<GraphicRaycaster>().eventCamera;
                Vector2 position = RectTransformUtility.WorldToScreenPoint(eventCamera, rect.TransformPoint(rect.rect.center));
                var pointer = new PointerEventData(EventSystem.current) { position = position };
                var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(pointer, hits);
                var graphic = button.targetGraphic;
                Vector3 viewport = eventCamera != null ? eventCamera.ScreenToViewportPoint(position) : Vector3.zero;
                var diagnostic = new JObject { ["button"] = button.name, ["hits"] = hits.Count,
                    ["topObject"] = hits.Count > 0 ? hits[0].gameObject.name : "",
                    ["topIsButton"] = hits.Count > 0 && hits[0].gameObject.GetComponentInParent<Button>() == button,
                    ["pointer"] = new JArray(position.x, position.y), ["viewport"] = new JArray(viewport.x, viewport.y),
                    ["graphicDepth"] = graphic.depth, ["culled"] = graphic.canvasRenderer.cull,
                    ["raycastTarget"] = graphic.raycastTarget, ["graphicActive"] = graphic.isActiveAndEnabled,
                    ["containsPoint"] = RectTransformUtility.RectangleContainsScreenPoint(rect, position, eventCamera),
                    ["graphicRaycast"] = graphic.Raycast(position, eventCamera),
                    ["eventCamera"] = eventCamera != null ? eventCamera.name : "",
                    ["eventCameraPixels"] = eventCamera != null ? JsonRect(eventCamera.pixelRect) : null,
                    ["registeredGraphics"] = GraphicRegistry.GetGraphicsForCanvas(canvas).Count,
                    ["raycasterActive"] = canvas.GetComponent<GraphicRaycaster>().isActiveAndEnabled,
                    ["targetDisplay"] = eventCamera != null ? eventCamera.targetDisplay : -1,
                    ["canvasPlaneDistance"] = canvas.planeDistance };
                try
                {
                    var utility = typeof(GraphicRaycaster).Assembly.GetType("UnityEngine.UI.MultipleDisplayUtilities");
                    var relative = utility?.GetMethod("GetRelativeMousePositionForRaycast", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (relative != null && relative.Invoke(null, new object[] { pointer }) is Vector3 adjusted)
                    {
                        diagnostic["relativePointer"] = new JArray(adjusted.x, adjusted.y, adjusted.z);
                        diagnostic["relativePointerDisplayMatches"] = eventCamera == null
                            || (int)adjusted.z == eventCamera.targetDisplay;
                    }
                }
                catch (Exception error) { diagnostic["relativePointerDiagnosticError"] = error.ToString(); }
                return diagnostic;
            }
        }
    }
}
#endif
