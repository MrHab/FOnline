#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Owned diagnostic admission only. Never changes runtime texture reservations.</summary>
    public static class RoaPreparedCombinedTextureAdmissionRunner
    {
        static JObject _report;
        static string _path, _child;
        static double _deadline;
        static Exception _failure;
        static bool _aborted;
        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Combined native texture admission: " + message); }
        static string Hash(string path)
        {
            using var sha = SHA256.Create(); using var file = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
        }
        public static void Run()
        {
            Need(Application.isBatchMode && _report == null && !RoaPreparedTargetTextureMeasurementProbe.IsRunning
                && !EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode
                && !BuildPipeline.isBuildingPlayer && EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64
                && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11,
                "requires an idle owned Win64 D3D11 batch Editor");
            _path = "Logs/game-quality-goal/prepared-combined-texture-admission-" + Guid.NewGuid().ToString("N") + ".json";
            _report = new JObject { ["schema"] = "roa.combinedNativeTextureAdmission.v1", ["status"] = "RUNNING",
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["admitted"] = false,
                ["runtimeBudgetPolicyChanged"] = false, ["wholeMapAccepted"] = false, ["webGlAccepted"] = false,
                ["scope"] = "Fourteen SHA-identical historical Win64 textures held simultaneously and drained;192MiB observed diagnostic ceiling only" };
            _deadline = EditorApplication.timeSinceStartup + 660;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)); Write(); EditorApplication.update += Poll;
            try
            {
                RoaPreparedTargetTextureMeasurementProbe.BeginCombinedHistoric5524();
                _child = RoaPreparedTargetTextureMeasurementProbe.CurrentReportPath;
                _report["report"] = _child; Write();
            }
            catch (Exception error) { Stop(error); }
        }
        static void Stop(Exception error)
        {
            if (_failure == null) _failure = error;
            if (RoaPreparedTargetTextureMeasurementProbe.IsRunning)
            {
                if (!_aborted) { _aborted = true; RoaPreparedTargetTextureMeasurementProbe.Abort(); }
                _report["awaitingActualNativeDrain"] = true; _report["error"] = _failure.ToString(); Write();
            }
            else Finish(_failure);
        }
        static void Poll()
        {
            try
            {
                if (_failure != null) { Stop(_failure); return; }
                if (EditorApplication.timeSinceStartup > _deadline) { Stop(new TimeoutException("Native combined14 diagnostic timed out; drain required before exit.")); return; }
                if (RoaPreparedTargetTextureMeasurementProbe.IsRunning) return;
                Need(!string.IsNullOrEmpty(_child) && File.Exists(_child), "child report missing");
                var child = JObject.Parse(File.ReadAllText(_child)); var full = child["combinedResidency"];
                _report["childSHA256"] = Hash(_child); _report["childStatus"] = child["status"]?.DeepClone();
                Need(RoaPreparedTargetTextureMeasurementProbe.LastSucceeded
                    && (string)child["status"] == "PASS_NATIVE_COMBINED14_TEXTURE_RESIDENCY_ONLY"
                    && (string)child["device"]?["graphicsDeviceType"] == "Direct3D11"
                    && (int?)child["device"]?["globalTextureMipmapLimit"] == 0
                    && (bool?)child["historicalTargetBuiltTextureAndMetaBytesUnchanged"] == true,
                    "historical combined14 source/device/child proof did not pass");
                Need((bool?)full?["all14NativeTexturesAliveTogether"] == true && (bool?)full?["all14NativeBundlesAliveTogether"] == true
                    && (int?)full?["textureCount"] == 14 && (int?)full?["nativeRequestsPending"] == 0
                    && (int?)full?["heldUpdateFrames"] >= 3 && (double?)full?["heldSeconds"] >= .25
                    && (long?)full?["processSamplesDuringFullSet"] > 0 && (long?)full?["profilerTextureBytesSum"] > 0
                    && (bool?)full?["gpuCompletionFenceMeasured"] == false,
                    "the complete native set was not held and sampled together");
                foreach (string kind in new[] { "nativeTextureIds", "nativeBundleIds" })
                {
                    var ids = full[kind] as JArray;
                    Need(ids != null && ids.Count == 14 && ids.All(value => value.Type == JTokenType.String && !string.IsNullOrEmpty((string)value))
                        && ids.Select(value => (string)value).Distinct(StringComparer.Ordinal).Count() == 14,
                        "full set has missing or repeated native identities: " + kind);
                }
                var sampled = child["sampledProcessHighwater"];
                Need((bool?)sampled?["observationsAvailable"] == true && (bool?)sampled?["stopped"] == true
                    && (string)sampled?["error"] == null && (long?)sampled?["samples"] > 0
                    && (long?)sampled?["baselinePrivateBytes"] > 0 && (long?)sampled?["baselineWorkingSetBytes"] > 0
                    && (long?)sampled?["peakPrivateBytes"] >= (long?)sampled?["baselinePrivateBytes"]
                    && (long?)sampled?["peakWorkingSetBytes"] >= (long?)sampled?["baselineWorkingSetBytes"]
                    && (long?)sampled?["peakPrivateDeltaBytes"] >= 0 && (long?)sampled?["peakPrivateDeltaBytes"] <= 201326592L
                    && (long?)sampled?["peakWorkingSetDeltaBytes"] >= 0 && (long?)sampled?["peakWorkingSetDeltaBytes"] <= 201326592L,
                    "own-process sampling was unavailable, not drained, or exceeded the observed diagnostic ceiling");
                var rows = child["rows"] as JArray; var cleanup = child["cleanup"];
                Need(rows != null && rows.Count == 14 && rows.All(row => (bool?)row["aliveInCombined14Set"] == true
                    && (bool?)row["historicalTargetMetadataExactlyEqual"] == true && (bool?)row["actualUnloadCompleted"] == true
                    && (bool?)row["nativeTextureDestroyed"] == true)
                    && (int?)child["maximumNativeTexturesHeldTogether"] == 14 && (int?)child["maximumConcurrentNativeOperations"] == 1
                    && (int?)child["actualUnloadCallbacks"] == 14 && (bool?)child["pendingNativeOperation"] == false
                    && (bool?)cleanup?["allOwnedNativeRequestsDrained"] == true
                    && (bool?)cleanup?["baselineBundleIdentitiesInputsSettingsScenesVerified"] == true
                    && cleanup?["actualLoadedTextureBundleNames"] is JArray leftover && leftover.Count == 0,
                    "all fourteen actual unload callbacks and original state restoration were not proved");
                Need((long?)child["diagnosticCeilingBytes"] == 201326592L
                    && (bool?)child["runtimeBudgetPolicyChanged"] == false && (bool?)child["webGlFormatOrFallbackVerified"] == false
                    && (bool?)child["productionMapAccepted"] == false && (bool?)child["historicalProducerFreshnessAsserted"] == false
                    && (bool?)child["sequential5524Repeated"] == false,
                    "diagnostic scope or reservation policy changed");
                _report["admitted"] = true; _report["combinedResidency"] = full.DeepClone(); Finish(null);
            }
            catch (Exception error) { Stop(error); }
        }
        static void Write() => File.WriteAllText(_path, _report.ToString() + "\n");
        static void Finish(Exception error)
        {
            EditorApplication.update -= Poll;
            _report["admitted"] = error == null;
            _report["status"] = error == null ? "PASS_COMBINED14_NATIVE_ADMISSION_ONLY" : "FAIL";
            _report["completedUtc"] = DateTime.UtcNow.ToString("o"); _report["error"] = error?.ToString();
            Write(); EditorApplication.Exit(error == null ? 0 : 2);
        }
    }
}
#endif
