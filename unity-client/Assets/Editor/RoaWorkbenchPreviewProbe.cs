#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorkbenchPreviewProbe
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [MenuItem("Realm of Ashes/Probe/Workbench 3D preview")]
        public static void Run()
        {
            Capture(false);
            Capture(true);
            Debug.Log("[ROA PROBE] Workbench: native weapon model, drag, zoom and hidden preview OK.");
        }

        private static void Capture(bool mobile)
        {
            int width = mobile ? 896 : 1280;
            int height = mobile ? 414 : 720;
            GameObject host = new GameObject("WorkbenchPreviewProbe");
            GameObject cameraHost = new GameObject("WorkbenchCaptureCamera");
            RenderTexture target = new RenderTexture(width, height, 24);
            Texture2D pixels = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                var inventory = host.AddComponent<RoaInventory>();
                inventory.enabled = false;
                typeof(RoaInventory).GetMethod("ApplySelf", Private).Invoke(inventory,
                    new object[] { JObject.Parse("{\"inventory\":[{\"id\":\"assaultRifle\",\"qty\":1}],\"weaponInventoryRuntime\":[{\"id\":\"ui_assaultRifle_probe_1\",\"baseId\":\"assaultRifle\",\"qty\":1,\"loaded\":30}],\"weaponModifications\":[{\"id\":\"ui_assaultRifle_probe_1\",\"baseId\":\"assaultRifle\",\"weaponMods\":{\"barrel\":\"barrel_tactical\",\"scope\":\"scope_marksman\",\"magazine\":\"mag_extended\",\"forend\":\"forend_heatshield\"}}]}") });
                Require(inventory.OpenWorkbench("ui_assaultRifle_probe_1"), "could not open a runtime weapon workbench");
                var workbench = host.AddComponent<RoaWorkbenchCanvas>();
                workbench.enabled = false;
                workbench.Inventory = inventory;
                typeof(RoaWorkbenchCanvas).GetMethod("EnsureBuilt", Private).Invoke(workbench, null);
                var root = (GameObject)typeof(RoaWorkbenchCanvas).GetField("_root", Private).GetValue(workbench);
                root.SetActive(true);
                typeof(RoaWorkbenchCanvas).GetMethod("Refresh", Private).Invoke(workbench, null);
                var preview = (RoaWeaponArt)typeof(RoaWorkbenchCanvas).GetField("_weaponArt", Private).GetValue(workbench);
                var art = (RawImage)typeof(RoaWorkbenchCanvas).GetField("_art", Private).GetValue(workbench);
                Require(preview.LivePreview && preview.ArtTexture is RenderTexture && art.enabled,
                    "workbench has no rendered 3D model");
                var model = (GameObject)typeof(RoaWeaponArt).GetField("_model", Private).GetValue(preview);
                var pivot = (Transform)typeof(RoaWeaponArt).GetField("_pivot", Private).GetValue(preview);
                Require(model.GetComponentsInChildren<Renderer>().Length > 0,
                    "weapon model has no renderers");
                Require(model.GetComponentInChildren<RoaWeaponModificationVisual>().Parts.Count == 4,
                    "installed physical parts absent from the workbench");
                Color32[] beforePixels = ReadPreview((RenderTexture)preview.ArtTexture);
                Quaternion before = pivot.localRotation;
                ExecuteEvents.Execute(art.gameObject, new PointerEventData(null) { delta = new Vector2(90f, 25f) },
                    ExecuteEvents.dragHandler);
                Require(Quaternion.Angle(before, pivot.localRotation) > 10f, "drag did not rotate the weapon");
                var previewCamera = (Camera)typeof(RoaWeaponArt).GetField("_camera", Private).GetValue(preview);
                float initialSize = previewCamera.orthographicSize;
                ExecuteEvents.Execute(art.gameObject, new PointerEventData(null) { scrollDelta = Vector2.up },
                    ExecuteEvents.scrollHandler);
                Require(previewCamera.orthographicSize < initialSize, "scroll did not zoom the weapon");
                typeof(RoaWeaponArt).GetMethod("LateUpdate", Private).Invoke(preview, null);
                Color32[] afterPixels = ReadPreview((RenderTexture)preview.ArtTexture);
                int changed = 0;
                for (int i = 0; i < beforePixels.Length; i++)
                    if (!beforePixels[i].Equals(afterPixels[i])) changed++;
                Require(changed > 100, "rotating the weapon did not change its rendered image");
                preview.SetVisible(false);
                Require(!model.activeInHierarchy, "closed preview kept its model visible");
                preview.SetVisible(true);
                typeof(RoaWeaponArt).GetMethod("LateUpdate", Private).Invoke(preview, null);

                Canvas canvas = host.GetComponentInChildren<Canvas>();
                RoaUiScale.Apply(canvas.GetComponent<CanvasScaler>(), mobile);
                var camera = cameraHost.AddComponent<Camera>();
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.12f, 0.15f, 0.12f);
                target.Create();
                camera.targetTexture = target;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 1f;
                Canvas.ForceUpdateCanvases();
                typeof(RoaWorkbenchCanvas).GetMethod("FitShell", Private).Invoke(workbench, null);
                Canvas.ForceUpdateCanvases();
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera,
                        new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target;
                pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                pixels.Apply();
                string directory = Path.GetFullPath("Temp/WorkbenchReview");
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, mobile ? "mobile-landscape.png" : "desktop.png"), pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                if (pixels != null) UnityEngine.Object.DestroyImmediate(pixels);
                UnityEngine.Object.DestroyImmediate(host);
                UnityEngine.Object.DestroyImmediate(cameraHost);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("[ROA WORKBENCH] " + message);
        }

        private static Color32[] ReadPreview(RenderTexture texture)
        {
            RenderTexture previous = RenderTexture.active;
            var pixels = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = texture;
                pixels.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
                pixels.Apply();
                return pixels.GetPixels32();
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(pixels);
            }
        }
    }
}
#endif
