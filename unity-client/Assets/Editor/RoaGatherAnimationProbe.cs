using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Real legacy animation playback, session renewal and cancellation on the game rig.</summary>
    public static class RoaGatherAnimationProbe
    {
        static readonly string Work = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/GatherAnimationProbe"));
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static bool previousOptions;
        static EnterPlayModeOptions previousMode;
        static bool capturesOnly;

        public static void RunCapturesBatch()
        {
            capturesOnly = true;
            RunBatch();
        }

        public static void RunBatch()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Use a separate batch editor for this probe");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("Save scenes before the probe");
            previousOptions = EditorSettings.enterPlayModeOptionsEnabled;
            previousMode = EditorSettings.enterPlayModeOptions;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.playModeStateChanged += OnPlay;
            EditorApplication.EnterPlaymode();
        }

        static void Put(object target, string field, object value) => target.GetType().GetField(field, Private).SetValue(target, value);
        static void Call(object target, string method, params object[] args) => target.GetType().GetMethod(method, Private).Invoke(target, args);
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static async void OnPlay(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            EditorApplication.playModeStateChanged -= OnPlay;
            var report = new JObject();
            int code = 1;
            try { await Audit(report); report["status"] = "PASS"; code = 0; Debug.Log("[GATHER ANIMATION] PASS " + Work); }
            catch (Exception e) { report["status"] = "FAIL"; report["error"] = e.ToString(); Debug.LogException(e); }
            finally
            {
                Directory.CreateDirectory(Work);
                File.WriteAllText(Path.Combine(Work, "report.json"), report.ToString());
                EditorSettings.enterPlayModeOptionsEnabled = previousOptions;
                EditorSettings.enterPlayModeOptions = previousMode;
                EditorApplication.Exit(code);
            }
        }

        static async Task Audit(JObject report)
        {
            var host = new GameObject("GatherAnimationProbe");
            var preview = host.AddComponent<RoaCharacterPreview>();
            string localAssets = new Uri(Path.GetFullPath(Path.Combine(Application.dataPath, "../../public")) + "/").AbsoluteUri.TrimEnd('/');
            preview.Show(localAssets, new CharacterAppearance { Sex = "male", HairId = "short_crop", HairColorId = "hair_08" }, 640, 360);
            float deadline = Time.realtimeSinceStartup + 90;
            while (!preview.IsReady && Time.realtimeSinceStartup < deadline) await Task.Yield();
            Need(preview.IsReady, "Native player rig failed to load");
            preview.enabled = false;
            var view = host.GetComponentInChildren<RoaCharacterView>(true);
            var anim = view.GetComponentInChildren<Animation>(true);
            var camera = host.GetComponentInChildren<Camera>(true);
            if (capturesOnly)
            {
                Need(RoaInteraction.PlayGatherClip(view, "ore", 2f), "Capture gather failed to start");
                float ready = Time.time + 0.4f;
                while (Time.time < ready) { view.UpdateLocomotion(Vector3.zero, 0, false, false); await Task.Yield(); }
                Capture(camera, 1920, 1080, "desktop.png");
                Capture(camera, 1280, 720, "mobile-landscape.png");
                report["scope"] = "Desktop and mobile landscape frames of the running native gather loop";
                return;
            }
            var player = view.gameObject.AddComponent<RoaPlayerController>();
            player.enabled = false; player.View = view;
            var interaction = host.AddComponent<RoaInteraction>();
            interaction.enabled = false; interaction.Player = player;
            var cases = new JArray(); report["cases"] = cases;
            foreach (string type in new[] { "wood", "ore", "fiber", "hide", "oil" })
            {
                view.UpdateLocomotion(Vector3.zero, 0, false, false);
                Put(interaction, "_gatherId", "probe-node"); Put(interaction, "_gatherType", type);
                Put(interaction, "_gatherAnchor", player.transform.position);
                Put(interaction, "_gatherCycleSeconds", 0.2f);
                Put(interaction, "_gatherAwaiting", true);
                Need(RoaInteraction.PlayGatherClip(view, type, 0.2f), type + " failed to start");
                AnimationState clip = anim[view.CurrentClip];
                Need(clip.wrapMode == WrapMode.Loop, type + " is not a loop for short server cycles");
                float start = Time.time;
                float duration = clip.length / clip.speed * 2.2f;
                int frames = 0; bool advanced = false;
                while (Time.time - start < duration)
                {
                    view.UpdateLocomotion(Vector3.zero, 0, false, false);
                    // A slow harvest ack and an early retry must keep animating.
                    Put(interaction, "_gatherAwaiting", frames % 2 == 0);
                    Put(interaction, "_gatherRetryAt", Time.time + 1);
                    float before = clip.time;
                    Call(interaction, "UpdateGathering");
                    Need(Mathf.Abs(clip.time - before) < 0.00001f, type + " restarted while waiting/retrying");
                    // Remote snapshots / next-cycle acknowledgements use this same path.
                    Need(RoaInteraction.PlayGatherClip(view, type, 0.2f), "Renewal rejected");
                    Need(Mathf.Abs(clip.time - before) < 0.00001f, type + " restarted on renewal");
                    Need(view.ActionActive && clip.enabled && view.CurrentClip == clip.name, type + " dropped to idle");
                    if (Time.time - start > 0.1f && clip.time > 0.05f) advanced = true;
                    frames++; await Task.Yield();
                }
                Need(advanced && frames > 3, "Animation did not advance");
                // Evaluate the authored seam on the actual bound skeleton, not source strings.
                var bones = anim.GetComponentsInChildren<Transform>(true);
                var rotations = new Quaternion[bones.Length]; var positions = new Vector3[bones.Length];
                clip.time = clip.length - 0.0001f; anim.Sample();
                for (int i = 0; i < bones.Length; i++) { rotations[i] = bones[i].localRotation; positions[i] = bones[i].localPosition; }
                clip.time = 0.0001f; anim.Sample();
                float maxAngle = 0, maxDistance = 0;
                for (int i = 0; i < bones.Length; i++)
                {
                    maxAngle = Mathf.Max(maxAngle, Quaternion.Angle(rotations[i], bones[i].localRotation));
                    maxDistance = Mathf.Max(maxDistance, Vector3.Distance(positions[i], bones[i].localPosition));
                }
                Need(maxAngle < 2f && maxDistance < 0.01f, type + " authored seam jumps");
                if (type == "ore")
                {
                    Capture(camera, 1920, 1080, "desktop.png");
                    Capture(camera, 1280, 720, "mobile-landscape.png");
                }
                Call(interaction, "EndGather", new object[] { null });
                Need(!view.ActionActive, "Exhaustion/cancellation left the gather action active");
                view.UpdateLocomotion(Vector3.zero, 0, false, false);
                Need(view.CurrentClip != clip.name, "Stopped gather never returned to locomotion");
                cases.Add(new JObject { ["resource"] = type, ["frames"] = frames, ["seconds"] = duration,
                    ["maxSeamDegrees"] = maxAngle, ["maxSeamMetres"] = maxDistance });
            }
            Need(view.PlayAction("consume", 1f), "One-shot action failed");
            view.StopGatherAction(); Need(view.ActionActive, "Stopping gathering cancelled a different action");
            Need(!RoaInteraction.PlayGatherClip(view, "ore", 1), "Gathering replaced an unrelated active action");
            Put(view, "_actionUntil", 0f);
            Need(RoaInteraction.PlayGatherClip(view, "ore", 1), "Gather restart failed");
            view.UpdateLocomotion(Vector3.forward, 0, true, false);
            Need(!view.ActionActive, "Movement did not interrupt gathering");
            view.UpdateLocomotion(Vector3.zero, 0, false, false);
            Need(RoaInteraction.PlayGatherClip(view, "ore", 1), "Gather restart before death failed");
            view.SetDead(true); Need(!view.ActionActive, "Death left gathering active");
            report["cancellation"] = "end session, movement, death; unrelated actions retained";
        }

        static void Capture(Camera camera, int width, int height, string name)
        {
            Directory.CreateDirectory(Work);
            var old = camera.targetTexture; var active = RenderTexture.active; float aspect = camera.aspect;
            var rt = new RenderTexture(width, height, 24); var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            try { camera.targetTexture = rt; camera.aspect = width / (float)height; rt.Create(); camera.Render();
                RenderTexture.active = rt; tex.ReadPixels(new Rect(0, 0, width, height), 0, 0); tex.Apply();
                File.WriteAllBytes(Path.Combine(Work, name), tex.EncodeToPNG()); }
            finally { camera.targetTexture = old; camera.aspect = aspect; RenderTexture.active = active;
                rt.Release(); UnityEngine.Object.Destroy(rt); UnityEngine.Object.Destroy(tex); }
        }
    }
}
