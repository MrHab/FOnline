#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Destroy a storm before its already-scheduled callback in the same Editor update.</summary>
    public static class RoaBoundaryStormLifecycleProbe
    {
        static GameObject _node;
        static RoaBoundaryStorm _storm;
        static Scene _owned, _previous;
        static readonly List<(Scene scene, bool dirty)> PreviousScenes = new List<(Scene, bool)>();
        static int _checks, _errors;
        static EditorApplication.CallbackFunction _capturedStormTick;
        static bool _capturedInvoked;
        static string _output;
        static double _deadline;
        static bool _running;
        [MenuItem("Realm of Ashes/Checks/Boundary storm same-update destruction")]
        public static void Run()
        {
            if (_running || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Boundary storm lifecycle probe requires idle Edit mode.");
            _running = true; _checks = _errors = 0; _capturedInvoked = false; PreviousScenes.Clear();
            _output = "Library/BoundaryStormLifecycle/" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "/report.json";
            _previous = SceneManager.GetActiveScene();
            for (int i = 0; i < SceneManager.sceneCount; i++) { var scene = SceneManager.GetSceneAt(i); PreviousScenes.Add((scene, scene.isDirty)); }
            _deadline = EditorApplication.timeSinceStartup + 20;
            Application.logMessageReceived += Observe;
            try
            {
                _owned = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                if (SceneManager.GetActiveScene() != _owned) SceneManager.SetActiveScene(_owned);
                if (!_owned.IsValid() || !_owned.isLoaded || SceneManager.GetActiveScene() != _owned)
                    throw new InvalidOperationException("Could not activate the owned lifecycle scene.");
                _node = new GameObject("Owned storm same-update destruction fixture"); _node.SetActive(false);
                _storm = _node.AddComponent<RoaBoundaryStorm>();
                EditorApplication.update += DestroyFirst;
                _node.SetActive(true); // OnEnable schedules EditorTick AFTER DestroyFirst.
                _capturedStormTick = (EditorApplication.CallbackFunction)EditorApplication.update.GetInvocationList()
                    .Single(callback => ReferenceEquals(callback.Target, _storm));
                EditorApplication.update += CheckLast;
                AssemblyReloadEvents.beforeAssemblyReload += Abort;
                EditorApplication.QueuePlayerLoopUpdate();
            }
            catch (Exception error) { Finish(error); }
        }
        static void Observe(string message, string stack, LogType type)
        {
            if ((type == LogType.Exception || type == LogType.Error)
                && (message.Contains("RoaBoundaryStorm") || stack.Contains("RoaBoundaryStorm"))) _errors++;
        }
        static void DestroyFirst()
        {
            EditorApplication.update -= DestroyFirst;
            if (_node != null) Object.DestroyImmediate(_node);
            // Invoke the real delegate retained by an update invocation list;
            // do not rely on how this Editor version enumerates its callbacks.
            _capturedStormTick(); _capturedInvoked = true;
        }
        static void CheckLast()
        {
            try
            {
                if (EditorApplication.timeSinceStartup > _deadline) throw new InvalidOperationException("Lifecycle probe deadline exceeded.");
                EditorApplication.QueuePlayerLoopUpdate();
                if (++_checks < 2) return;
                int callbacks = EditorApplication.update?.GetInvocationList().Count(callback => ReferenceEquals(callback.Target, _storm)) ?? 0;
                if (_node != null || _storm != null || !_capturedInvoked || _errors != 0 || callbacks != 0)
                    throw new InvalidOperationException("Storm destruction left a native object, callback or logged exception: " + callbacks + "/" + _errors);
                Finish(null);
            }
            catch (Exception error) { Finish(error); }
        }
        static void Abort() => Finish(new OperationCanceledException("Lifecycle probe interrupted by assembly reload."));
        static void Finish(Exception error)
        {
            if (!_running) return; _running = false;
            EditorApplication.update -= DestroyFirst; EditorApplication.update -= CheckLast;
            Application.logMessageReceived -= Observe; AssemblyReloadEvents.beforeAssemblyReload -= Abort;
            var report = new JObject { ["status"] = error == null ? "PASS" : "FAIL", ["scope"] = "Same Editor update destroys an enabled storm before its captured EditorTick delegate; then observe another update",
                ["checks"] = _checks, ["stormErrors"] = _errors, ["capturedCallbackInvokedAfterDestroy"] = _capturedInvoked,
                ["destroyedObjectGone"] = _node == null && _storm == null };
            try
            {
                if (_node != null) Object.DestroyImmediate(_node);
                if (_previous.IsValid() && _previous.isLoaded && SceneManager.GetActiveScene() != _previous) SceneManager.SetActiveScene(_previous);
                if (_owned.IsValid() && _owned.isLoaded) EditorSceneManager.CloseScene(_owned, true);
                bool restored = SceneManager.GetActiveScene() == _previous
                    && PreviousScenes.All(before => before.scene.IsValid() && before.scene.isLoaded && before.scene.isDirty == before.dirty);
                report["sceneAndDirtyRestored"] = restored;
                if (!restored) throw new InvalidOperationException("Lifecycle fixture did not restore existing scene state.");
            }
            catch (Exception restoreError) { error = error ?? restoreError; }
            if (error != null) { report["status"] = "FAIL"; report["error"] = error.ToString(); }
            report["atUtc"] = DateTime.UtcNow.ToString("o");
            Directory.CreateDirectory(Path.GetDirectoryName(_output)); File.WriteAllText(_output, report.ToString() + "\n");
            _node = null; _storm = null; _capturedStormTick = null;
            Debug.Log("[BOUNDARY STORM LIFECYCLE] " + report["status"] + "; " + _output);
        }
    }
}
#endif
