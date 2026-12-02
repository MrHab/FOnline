#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaSeamlessTransitionProbe
    {
        const string ConfiguredKey = Key + ".configuredCamera";
        const string PrefsKey = Key + ".configuredCameraPrefs";
        static bool ConfiguredCamera => SessionState.GetBool(ConfiguredKey, false);
        static Camera configuredView;
        static RenderTexture configuredTarget;
        static readonly string[] ZoomKeys = { "roa.cameraDistance.v4", "roa.cameraDistance.v3", "roa.cameraDistance.v2" };

        [MenuItem("Realm of Ashes/Checks/Seamless transitions configured camera (Play Mode)")]
        public static void RunConfiguredCamera() => RunScenario(true);

        public static void RunConfiguredCameraBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch entry point only");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Batch scene is dirty");
            EditorSceneManager.OpenScene("Assets/Scenes/Wasteland.unity", OpenSceneMode.Single);
            RunScenario(true);
        }

        static void PreserveConfiguredPrefs()
        {
            Need(string.IsNullOrEmpty(SessionState.GetString(PrefsKey, "")), "Configured camera prefs snapshot already exists");
            var rows = new JArray(ZoomKeys.Select(key => new JObject {
                ["key"] = key, ["exists"] = PlayerPrefs.HasKey(key), ["value"] = PlayerPrefs.GetFloat(key, 0f) }));
            SessionState.SetString(PrefsKey, rows.ToString(Formatting.None));
        }

        // External lifecycle interruption must stop the iterator before destroying
        // resources it could otherwise recreate on the next Editor update.
        static void StopOwnedProbeForExit()
        {
            EditorApplication.update -= Tick;
            IEnumerator pending = routine;
            routine = null;
            try { (pending as IDisposable)?.Dispose(); }
            finally
            {
                RoaTransitionPhaseTrace.Stop();
                CleanupConfiguredCamera();
            }
        }

        static void CleanupConfiguredCamera()
        {
            if (configuredView != null) { configuredView.enabled = false; configuredView.targetTexture = null; }
            if (configuredTarget != null) { configuredTarget.Release(); Object.Destroy(configuredTarget); }
            configuredTarget = null; configuredView = null;
            string saved = SessionState.GetString(PrefsKey, "");
            if (string.IsNullOrEmpty(saved)) return;
            foreach (JObject row in JArray.Parse(saved))
            {
                string key = row.Value<string>("key");
                if (row.Value<bool>("exists")) PlayerPrefs.SetFloat(key, row.Value<float>("value"));
                else PlayerPrefs.DeleteKey(key);
            }
            PlayerPrefs.Save();
            SessionState.EraseString(PrefsKey);
        }

        static void ConfigureGameplayView(RoaGameBootstrap bootstrap, GameObject cameraHost, RoaPlayerController controller)
        {
            var rig = bootstrap.CameraRig;
            configuredView = cameraHost.GetComponent<Camera>();
            configuredTarget = new RenderTexture(1920, 1080, 24) { name = "Owned configured transition view" };
            Need(configuredTarget.Create(), "Configured gameplay render target failed");
            configuredView.targetTexture = configuredTarget;
            configuredView.aspect = 1920f / 1080f;
            configuredView.orthographic = false;
            configuredView.nearClipPlane = .1f; configuredView.farClipPlane = 2000f;
            configuredView.cullingMask = ~0; configuredView.enabled = true;
            cameraHost.SetActive(true); // Real Awake; prefs were preserved before AddComponent.
            rig.ZoomPersistenceEnabled = false; rig.YawDeg = 37; rig.Distance = 14;
            rig.PitchDeg = 55; rig.SetFieldOfView(RoaCameraRig.GameplayFieldOfView);
            controller.Camera = rig;
            controller.TeleportToSafeSpawn(RoaCoords.ToUnity(0, 0)); // Initial source setup, before trace.Begin.
            rig.Target = controller.transform; rig.SnapToTarget();
            bootstrap.Fog.Observer = controller;
            bootstrap.Fog.Build(bootstrap.Loader.Current);
            bootstrap.RoofCutaway.Configure(bootstrap.Fog, rig, bootstrap.Combat);
            bootstrap.RoofCutaway.Build(bootstrap.Loader.Current, bootstrap.Loader);
            bootstrap.RoofCutaway.SetPlayer(controller);
        }

        static JObject ConfiguredState(RoaGameBootstrap bootstrap, RoaPlayerController controller)
        {
            var rig = bootstrap.CameraRig; var roof = bootstrap.RoofCutaway;
            Need(configuredView != null && configuredView.enabled && configuredView.gameObject.activeInHierarchy
                && configuredView.cullingMask != 0 && rig.enabled && rig.Target == controller.transform,
                "Gameplay camera is not active and following the real controller");
            Need(ReferenceEquals(Read(roof, "_cameraRig"), rig) && ReferenceEquals(Read(roof, "_player"), controller)
                && ReferenceEquals(bootstrap.Fog.Observer, controller), "Configured roof/fog bindings lost");
            Need(rig.YawDeg == 37 && rig.Distance == 14 && rig.PitchDeg == 55
                && configuredView.fieldOfView == RoaCameraRig.GameplayFieldOfView, "Configured camera pose settings changed");
            return new JObject { ["frame"] = Time.frameCount, ["location"] = bootstrap.Loader.Current.Id,
                ["cameraActive"] = true, ["configuredRoof"] = true, ["fogObserverBound"] = true,
                ["roofGroups"] = roof.RoofCount, ["fadedGroups"] = roof.FadedCount,
                ["player"] = JArray.FromObject(new[] { controller.transform.position.x, controller.transform.position.y, controller.transform.position.z }),
                ["camera"] = JArray.FromObject(new[] { rig.transform.position.x, rig.transform.position.y, rig.transform.position.z }),
                ["yaw"] = rig.YawDeg, ["pitch"] = rig.PitchDeg, ["distance"] = rig.Distance,
                ["fieldOfView"] = configuredView.fieldOfView,
                ["scope"] = "Real configured stationary player cutaway; movement/actor visuals, selected-target occlusion and network excluded." };
        }

        static IEnumerator WaitForConfiguredUpdate(RoaGameBootstrap bootstrap, RoaPlayerController controller, string target)
        {
            int adoptedFrame = Time.frameCount, checkedFrame = adoptedFrame;
            float deadline = Time.realtimeSinceStartup + 30;
            while (true)
            {
                Need(Time.realtimeSinceStartup < deadline, "No real configured first LateUpdate after adoption");
                if (Time.frameCount > checkedFrame)
                {
                    checkedFrame = Time.frameCount;
                    var trace = RoaTransitionPhaseTrace.Snapshot();
                    var roof = (JObject)trace["roofAttribution"];
                    Need(roof.Value<int>("droppedBuilds") == 0, "Roof trace dropped Build records");
                    var rows = (JArray)roof["rows"];
                    var build = rows.OfType<JObject>().LastOrDefault(row => row.Value<string>("location") == target && row.Value<string>("pass") == "Build");
                    var update = rows.OfType<JObject>().LastOrDefault(row => row.Value<string>("location") == target && row.Value<string>("pass") == "FirstLateUpdate");
                    Need(build != null && build.Value<bool>("completed"), "Configured Build did not complete");
                    if (update != null && update.Value<bool>("completed"))
                    {
                        var counts = (JObject)update["counters"];
                        Need(counts.Value<int>("UnfocusedUpdates") == 0 && counts.Value<int>("Refreshes") == 1,
                            "First real configured LateUpdate did not refresh player cutaway");
                        if (report["configuredTransitions"] == null) report["configuredTransitions"] = new JArray();
                        var state = ConfiguredState(bootstrap, controller);
                        state["adoptedFrame"] = adoptedFrame; state["firstLateUpdate"] = update.DeepClone();
                        ((JArray)report["configuredTransitions"]).Add(state);
                        yield break;
                    }
                }
                yield return null; // Natural PlayerLoop only; never invoke LateUpdate manually.
            }
        }

        static void CaptureConfiguredView(string id)
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Need(pipeline != null && pipeline.renderScale == 1f, "Configured captures require 100% render scale");
            Camera camera = configuredView;
            foreach (bool mobile in new[] { false, true })
            {
                int width = mobile ? 1280 : 1920, height = mobile ? 720 : 1080;
                var rt = new RenderTexture(width, height, 24);
                var image = new Texture2D(width, height, TextureFormat.RGB24, false);
                var previousTarget = camera.targetTexture; var previousActive = RenderTexture.active;
                float previousAspect = camera.aspect;
                try
                {
                    Need(rt.Create(), "Configured capture target failed");
                    camera.targetTexture = rt; camera.aspect = width / (float)height;
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = rt });
                    RenderTexture.active = rt;
                    image.ReadPixels(new Rect(0, 0, width, height), 0, 0); image.Apply();
                    string path = Work + "/" + id + (mobile ? "-gameplay-mobile.png" : "-gameplay-desktop.png");
                    File.WriteAllBytes(path, image.EncodeToPNG());
                    if (report["configuredCaptures"] == null) report["configuredCaptures"] = new JArray();
                    ((JArray)report["configuredCaptures"]).Add(new JObject { ["location"] = id, ["path"] = path,
                        ["width"] = width, ["height"] = height, ["renderScale"] = pipeline.renderScale,
                        ["scope"] = "Same active perspective gameplay camera after natural cutaway LateUpdate; same quality, landscape dimensions only; no HUD/device/FPS claim." });
                }
                finally
                {
                    camera.targetTexture = previousTarget; camera.aspect = previousAspect; RenderTexture.active = previousActive;
                    rt.Release(); Object.Destroy(rt); Object.Destroy(image);
                }
            }
        }
    }
}
#endif
