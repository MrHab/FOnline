#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Runs the real prewarm policy iterator only up to its load boundary; never requests or simulates a scene load.</summary>
    public static class RoaWorldMapPrewarmPolicyProbe
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static string FileHash(string path)
        { using var sha = SHA256.Create(); using var input = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant(); }
        static bool Flag(RoaWorldOverviewCanvas owner) => (bool)typeof(RoaWorldOverviewCanvas).GetField("_prewarming3D", Private).GetValue(owner);
        static void SetRoot(RoaWorldOverviewCanvas owner, GameObject root) => typeof(RoaWorldOverviewCanvas).GetField("_root", Private).SetValue(owner, root);
        static IEnumerator Policy(RoaWorldOverviewCanvas owner, RuntimePlatform platform)
        {
            var method = typeof(RoaWorldOverviewCanvas).GetMethod("Prewarm3DForPlatform", Private, null, new[] { typeof(RuntimePlatform) }, null);
            Need(method != null && method.ReturnType == typeof(IEnumerator), "The actual platform-specific prewarm iterator is unavailable.");
            return (IEnumerator)method.Invoke(owner, new object[] { platform });
        }
        static void Dispose(IEnumerator routine) => (routine as IDisposable)?.Dispose();
        static void NoMap(RoaWorldOverviewCanvas owner, Scene scene, int expectedSceneCount)
        {
            Need(scene.IsValid() && scene.isLoaded && owner.gameObject.scene == scene, "The owned preview fixture is not loaded or does not contain its owner.");
            Need(owner.Map3D == null, "Policy unexpectedly created the map component or reached Start/Prepare.");
            Need(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaWorldMap3D>(true)).Count() == 0,
                "The owned fixture acquired a map component.");
            Need(SceneManager.sceneCount == expectedSceneCount, "Policy unexpectedly started or completed a scene load.");
        }
        static void FirstOpenYield(IEnumerator routine, RoaWorldOverviewCanvas owner)
        {
            Need(owner.IsOpen && routine.MoveNext() && routine.Current == null && Flag(owner), "Explicit open did not enter the real initial grace yield.");
        }
        static void OpenWait(IEnumerator routine)
        {
            Need(routine.MoveNext() && routine.Current is WaitForSecondsRealtime wait && Mathf.Abs(wait.waitTime - .25f) < .000001f,
                "Explicit open did not reach the actual quarter-second preparation grace wait.");
            // Do not move again with the root open: that next move would intentionally request Prepare.
        }
        static void SameSetup(SceneSetup[] expected, SceneSetup[] actual)
        {
            Need(expected.Length == actual.Length, "Owned fixture cleanup changed the original scene setup count.");
            for (int i = 0; i < expected.Length; i++) Need(expected[i].path == actual[i].path && expected[i].isLoaded == actual[i].isLoaded
                && expected[i].isActive == actual[i].isActive, "Owned fixture cleanup changed the original scene setup.");
        }

        [MenuItem("Realm of Ashes/Check WebGL closed map prewarm policy")]
        public static void Run()
        {
            try { Verify(); if (Application.isBatchMode) EditorApplication.Exit(0); }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1); else throw;
            }
        }
        /// <summary>Synchronous, fully cleaned policy check for a combined Editor probe; never exits the Editor.</summary>
        public static JObject Verify()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer, "Prewarm policy probe requires idle Edit mode.");
            string directory = "Library/WorldMapPrewarmPolicyProbe/run_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(directory);
            var cases = new JArray();
            var report = new JObject { ["status"] = "RUNNING", ["scope"] = "Real synchronous Editor policy iterator; explicit platform argument; no scene load boundary crossed",
                ["runtimeSourceSHA256"] = FileHash("Assets/Scripts/Game/RoaWorldOverviewCanvas.cs"),
                ["probeSourceSHA256"] = FileHash("Assets/Editor/RoaWorldMapPrewarmPolicyProbe.cs"),
                ["browserOrNativeMemoryAcceptance"] = false, ["mapOpenReadinessAcceptance"] = false, ["cases"] = cases };
            var setup = EditorSceneManager.GetSceneManagerSetup(); var active = SceneManager.GetActiveScene();
            bool activeValid = active.IsValid(), activeLoaded = active.IsValid() && active.isLoaded;
            Object[] selection = Selection.objects; Object activeSelection = Selection.activeObject;
            var original = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
            var dirty = original.ToDictionary(scene => scene.handle, scene => scene.isDirty);
            var loaded = original.ToDictionary(scene => scene.handle, scene => scene.isLoaded);
            report["originalSceneCount"] = original.Length;
            report["originalActiveScene"] = new JObject { ["valid"] = activeValid, ["loaded"] = activeLoaded,
                ["handle"] = active.handle.ToString(), ["path"] = activeValid ? active.path : null, ["name"] = activeValid ? active.name : null };
            report["originalScenes"] = new JArray(original.Select(scene => new JObject { ["valid"] = scene.IsValid(), ["loaded"] = scene.isLoaded,
                ["handle"] = scene.handle.ToString(), ["path"] = scene.path, ["name"] = scene.name, ["dirty"] = scene.isDirty }));
            report["fixtureMode"] = "Owned preview scene; excluded from ordinary scene setup/count; no original scene is reopened or saved.";
            var pending = new List<IEnumerator>(); Scene fixture = default; GameObject host = null; Exception failure = null;
            int meshCount = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            try
            {
                fixture = EditorSceneManager.NewPreviewScene();
                Need(fixture.IsValid() && fixture.isLoaded, "Owned preview scene did not open.");
                host = new GameObject("OwnedWorldMapPrewarmPolicy"); host.hideFlags = HideFlags.HideAndDontSave;
                host.SetActive(false); SceneManager.MoveGameObjectToScene(host, fixture);
                host.AddComponent<Canvas>(); var owner = host.AddComponent<RoaWorldOverviewCanvas>(); owner.enabled = false;
                var root = new GameObject("OwnedMapWindowRoot"); root.transform.SetParent(host.transform, false); root.SetActive(false); SetRoot(owner, root);
                int expectedScenes = original.Length;
                IEnumerator Next(RuntimePlatform platform) { var routine = Policy(owner, platform); pending.Add(routine); return routine; }
                void Complete(IEnumerator routine) { Dispose(routine); pending.Remove(routine); }
                void Case(string name) { NoMap(owner, fixture, expectedScenes); cases.Add(new JObject { ["name"] = name, ["status"] = "PASS", ["prewarming"] = Flag(owner), ["windowOpen"] = owner.IsOpen }); }

                var closed = Next(RuntimePlatform.WebGLPlayer);
                Need(!closed.MoveNext() && !Flag(owner) && !owner.IsOpen, "Closed WebGL prewarm was not rejected before its first yield.");
                Complete(closed); Case("closed_webgl_terminal_before_flag_or_map_creation");

                var native = Next(RuntimePlatform.WindowsPlayer);
                Need(native.MoveNext() && native.Current == null && Flag(owner), "Native closed background prewarm lost its existing first yield.");
                NoMap(owner, fixture, expectedScenes); Complete(native); Need(!Flag(owner), "Native iterator Dispose did not execute the real finally.");
                Case("native_closed_first_yield_preserved_and_dispose_resets_flag");

                root.SetActive(true); var cancelInitial = Next(RuntimePlatform.WebGLPlayer); FirstOpenYield(cancelInitial, owner);
                owner.Close(); Need(!cancelInitial.MoveNext() && !Flag(owner), "Close during the initial grace frame did not cancel before preparation.");
                Complete(cancelInitial); Case("webgl_actual_close_during_initial_yield_cancels");

                root.SetActive(true); var cancelWait = Next(RuntimePlatform.WebGLPlayer); FirstOpenYield(cancelWait, owner); OpenWait(cancelWait);
                owner.Close(); Need(!cancelWait.MoveNext() && !Flag(owner) && !owner.IsOpen, "Close during the quarter-second grace wait reached preparation or retained the flag.");
                Complete(cancelWait); Case("webgl_actual_close_during_quarter_second_wait_cancels");

                root.SetActive(true); var retry = Next(RuntimePlatform.WebGLPlayer); FirstOpenYield(retry, owner); OpenWait(retry);
                var duplicate = Next(RuntimePlatform.WebGLPlayer);
                Need(!duplicate.MoveNext() && Flag(owner), "Duplicate prewarm was not rejected while preserving the active iterator's flag.");
                Complete(duplicate); Case("reopen_retries_and_duplicate_request_does_not_replace_owner");
                Complete(retry); Need(!Flag(owner), "Disposing the reopened iterator did not clear its prewarm flag.");
                Case("dispose_after_open_wait_executes_finally_without_prepare");

                var afterDispose = Next(RuntimePlatform.WebGLPlayer); FirstOpenYield(afterDispose, owner); Complete(afterDispose);
                Need(!Flag(owner), "Explicit open could not retry after disposal."); Case("explicit_open_policy_retries_after_disposal");
                owner.Close(); var finalClosed = Next(RuntimePlatform.WebGLPlayer);
                Need(!finalClosed.MoveNext() && !Flag(owner), "Final closed WebGL request retained preparation state."); Complete(finalClosed);
                Case("closed_webgl_remains_terminal_after_open_cancel_retry_cycle");
                Need(Resources.FindObjectsOfTypeAll<Mesh>().Length == meshCount, "Policy fixture unexpectedly created or loaded mesh geometry.");
                report["status"] = "PASS_POLICY_ONLY"; report["caseCount"] = cases.Count; report["meshCountUnchanged"] = true;
                report["nativeSceneLoadsRequested"] = 0; report["prepareBoundaryCrossed"] = false;
            }
            catch (Exception error) { failure = error; report["status"] = "FAIL"; report["error"] = error.ToString(); }
            finally
            {
                try
                {
                    foreach (var routine in pending) Dispose(routine); pending.Clear();
                    if (host != null) Object.DestroyImmediate(host);
                    if (activeValid && activeLoaded)
                    {
                        Need(active.IsValid() && active.isLoaded, "The original active scene disappeared during the preview fixture.");
                        if (SceneManager.GetActiveScene() != active) Need(SceneManager.SetActiveScene(active), "Could not restore the original active scene.");
                    }
                    if (fixture.IsValid()) EditorSceneManager.ClosePreviewScene(fixture);
                    Need(!fixture.IsValid() || !fixture.isLoaded, "Owned preview fixture did not close.");
                    var restoredActive = SceneManager.GetActiveScene();
                    Need(restoredActive.IsValid() == activeValid && (!activeValid || restoredActive == active && restoredActive.isLoaded == activeLoaded),
                        "Original active-scene validity/load state did not restore.");
                    Selection.objects = selection; Selection.activeObject = activeSelection;
                    SameSetup(setup, EditorSceneManager.GetSceneManagerSetup());
                    foreach (var scene in original) Need(scene.IsValid() && scene.isLoaded == loaded[scene.handle] && scene.isDirty == dirty[scene.handle], "An original scene's load/dirty state changed.");
                    Need(Selection.objects.SequenceEqual(selection) && Selection.activeObject == activeSelection, "Editor selection did not restore.");
                    report["originalSceneSetupRestored"] = true; report["originalDirtyStatesUnchanged"] = true; report["selectionRestored"] = true; report["fixtureRemoved"] = true;
                }
                catch (Exception error) { failure ??= error; report["status"] = "FAIL_CLEANUP"; report["cleanupError"] = error.ToString(); }
                report["finishedUtc"] = DateTime.UtcNow.ToString("o"); File.WriteAllText(directory + "/report.json", report.ToString() + "\n");
            }
            if (failure != null) throw new InvalidOperationException("World-map prewarm policy probe failed; see " + directory + "/report.json", failure);
            Debug.Log("[WORLD MAP PREWARM POLICY] " + report["status"] + "; " + directory + "/report.json");
            return report;
        }
    }
}
#endif
