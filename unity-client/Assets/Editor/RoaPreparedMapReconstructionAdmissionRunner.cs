#if UNITY_EDITOR
using System;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Runs the material diagnostic and exact native instance oracle in one owned batch.</summary>
    public static class RoaPreparedMapReconstructionAdmissionRunner
    {
        static string Hash(string path)
        {
            using var sha = SHA256.Create(); using var stream = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        public static void Run()
        {
            string path = "Logs/game-quality-goal/prepared-map-reconstruction-admission-" + Guid.NewGuid().ToString("N") + ".json";
            var report = new JObject { ["schema"] = "roa.preparedMapReconstructionAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["steps"] = new JArray(),
                ["productionMapAccepted"] = false, ["browserOrMobileAccepted"] = false, ["actualFpsMeasured"] = false };
            void Save() { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, report.ToString() + "\n"); }
            Exception failure = null;
            try
            {
                if (!Application.isBatchMode || EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64
                    || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating
                    || BuildPipeline.isBuildingPlayer) throw new InvalidOperationException("Owned idle Win64 batch required.");
                var sources = new JObject();
                foreach (string source in new[] { "Assets/Editor/RoaPreparedMapReconstructionAdmissionRunner.cs",
                    "Assets/Editor/RoaPreparedMaterialCopyDiagnostic.cs", "Assets/Editor/RoaPreparedSharedInstanceReconstructionProbe.cs",
                    "Assets/Editor/RoaWorldMapWebGlSceneBudget.cs", "Assets/Editor/RoaWorldSurfaceBaker.cs" }) sources[source] = Hash(source);
                report["sourceHashes"] = sources; Save();
                Action<string, Func<string>, string[], string> step = (name, execute, acceptedStatuses, cleanupField) =>
                {
                    report["phase"] = name; Save();
                    try
                    {
                        string child = execute(); var actual = JObject.Parse(File.ReadAllText(child));
                        ((JArray)report["steps"]).Add(new JObject { ["step"] = name, ["path"] = child,
                            ["sha256"] = Hash(child), ["status"] = actual.Value<string>("status") });
                        if (Array.IndexOf(acceptedStatuses, actual.Value<string>("status")) < 0 || !actual.Value<bool>(cleanupField))
                            throw new InvalidOperationException(name + " did not finish its scoped diagnostic with verified cleanup; inspect preserved child report.");
                    }
                    catch (Exception error)
                    {
                        failure ??= error;
                        ((JArray)report["steps"]).Add(new JObject { ["step"] = name, ["error"] = error.ToString() });
                    }
                    Save();
                };
                step("one-material-native-import-observation", RoaPreparedMaterialCopyDiagnostic.Execute,
                    new[] { "DIAGNOSTIC_COMPLETE_NOT_PRODUCT_ACCEPTANCE" }, "sourceAndEditorStateUnchanged");
                step("two-heavy-exact-shared-instance-reconstruction", RoaPreparedSharedInstanceReconstructionProbe.Execute,
                    new[] { "PASS_ACCOUNTING_AND_EXACT_RECONSTRUCTION_SUBSET_ONLY", "ACCOUNTING_COMPLETE_NO_NATIVE_RECONSTRUCTION_ADMITTED" }, "cleanupComplete");
                foreach (var source in sources.Properties())
                    if (Hash(source.Name) != (string)source.Value) throw new InvalidOperationException("Source changed during diagnostic: " + source.Name);
                report["sourceFilesUnchanged"] = true;
                report["status"] = failure == null ? "PASS_SCOPED_DIAGNOSTICS_ONLY" : "FAIL";
            }
            catch (Exception error) { failure ??= error; report["status"] = "FAIL"; }
            report["error"] = failure?.ToString(); report["finishedUtc"] = DateTime.UtcNow.ToString("o"); Save();
            Debug.Log("[PREPARED RECONSTRUCTION] " + report.Value<string>("status") + " " + path);
            if (failure != null) Debug.LogException(failure);
            if (Application.isBatchMode) EditorApplication.Exit(failure == null ? 0 : 1);
        }
    }
}
#endif
