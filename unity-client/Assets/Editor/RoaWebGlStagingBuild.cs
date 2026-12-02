using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Explicit, ignored review output. The regular WebGL build continues to
    /// own public/unity; use ROA_UNITY_REVIEW_BUILD_DIR on an isolated server.
    /// </summary>
    public static class RoaWebGlStagingBuild
    {
        public static string OutputDirectory
        {
            get
            {
                string requested=Environment.GetEnvironmentVariable("ROA_WEBGL_STAGING_OUTPUT");
                if(!string.IsNullOrWhiteSpace(requested))
                {
                    string target=Path.GetFullPath(requested),assets=Path.GetFullPath(Application.dataPath)+Path.DirectorySeparatorChar;
                    if(target.StartsWith(assets,StringComparison.OrdinalIgnoreCase)||target==Path.GetFullPath(Application.dataPath))
                        throw new InvalidOperationException("Staged WebGL output must be outside Assets.");
                    return target;
                }
                string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                return Path.Combine(project, "Builds", "WebGlReview");
            }
        }

        [MenuItem("Realm of Ashes/Build staged WebGL review")]
        public static void Build()=>RoaSkinningBuildPolicy.WithMode(RoaSkinningBuildPolicy.ForTarget(BuildTarget.WebGL),()=>BuildPlayer(false));

        [MenuItem("Realm of Ashes/Build staged WebGL scripts only")]
        public static void BuildScriptsOnly()=>RoaSkinningBuildPolicy.WithMode(RoaSkinningBuildPolicy.ForTarget(BuildTarget.WebGL),()=>BuildPlayer(true));

        private static string FileHash(string path)
        {
            using(var stream=File.OpenRead(path))
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
        }

        // Managed estimate and Unity tracked allocators only; not OS RSS/private or tree memory.
        internal static void LogBuildMemoryBoundary(string phase, int verified = 0,
            int? callbackOrder = null, string scenePath = null, ulong? sceneHandle = null)
        {
            var memory = new JObject {
                ["utc"] = DateTime.UtcNow.ToString("O"), ["phase"] = phase, ["verified"] = verified,
                ["managedReportedBytes"] = GC.GetTotalMemory(false),
                ["unityAllocatedBytes"] = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong(),
                ["unityReservedBytes"] = UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong(),
                ["unityUnusedReservedBytes"] = UnityEngine.Profiling.Profiler.GetTotalUnusedReservedMemoryLong()
            };
            if (callbackOrder.HasValue) memory["callbackOrder"] = callbackOrder.Value;
            if (scenePath != null) memory["scenePath"] = scenePath;
            if (sceneHandle.HasValue) memory["sceneHandle"] = sceneHandle.Value;
            Debug.Log("[ROA BUILD MEMORY] " + memory.ToString(Newtonsoft.Json.Formatting.None));
        }

        internal static void LogStagedBuildCallbackBoundary(string phase, int callbackOrder,
            BuildReport report, string scenePath = null, ulong? sceneHandle = null)
        {
            if (!BuildPipeline.isBuildingPlayer || report == null) return;
            var summary = report.summary;
            string requested = Environment.GetEnvironmentVariable("ROA_WEBGL_STAGING_OUTPUT");
            if (summary.platform != BuildTarget.WebGL || string.IsNullOrWhiteSpace(requested)
                || string.IsNullOrWhiteSpace(summary.outputPath) || !SameDirectory(summary.outputPath, requested)) return;
            LogBuildMemoryBoundary(phase, callbackOrder: callbackOrder, scenePath: scenePath, sceneHandle: sceneHandle);
        }

        // Unity 6000.5 persists UTC build ticks with Kind=Unspecified.
        private static DateTime ReportUtc(DateTime value)=>value.Kind==DateTimeKind.Unspecified
            ?DateTime.SpecifyKind(value,DateTimeKind.Utc):value.ToUniversalTime();

        private static bool SameDirectory(string a,string b)=>string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar),StringComparison.OrdinalIgnoreCase);

        private static void VerifyReportTarget(BuildReport report,JObject receipt)
        {
            if(report==null||report.summary.platform!=BuildTarget.WebGL||
                !SameDirectory(report.summary.outputPath,(string)receipt["output"])||
                !SameDirectory((string)receipt["output"],OutputDirectory))
                throw new BuildFailedException("BuildReport does not match the configured WebGL staging output.");
        }

        private static void BuildPlayer(bool scriptsOnly)
        {
            RoaWorldMapBuildSceneProjection.RecoverBeforeUse();
            if (EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer)
                throw new InvalidOperationException("Build requires idle Edit mode.");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("Save edited scenes before building.");

            using var preopenProjection = RoaWorldMapBuildSceneProjection.BeginIfRequested(scriptsOnly);
            string output = OutputDirectory;
            Directory.CreateDirectory(output);
            string receiptPath = Path.GetFullPath("Logs/staged-webgl-review-build.json");
            Directory.CreateDirectory(Path.GetDirectoryName(receiptPath));
            string dataPath=null,dataHash=null;JArray dataEntries=null;
            if(scriptsOnly)
            {
                if(!File.Exists(receiptPath))throw new InvalidOperationException("Scripts-only build requires a successful full staging build.");
                var previous=JObject.Parse(File.ReadAllText(receiptPath));
                if((string)previous["result"]!="Succeeded"||Path.GetFullPath((string)previous["output"])!=Path.GetFullPath(output))
                    throw new InvalidOperationException("Scripts-only output must match the successful staging build.");
                dataPath=Directory.GetFiles(Path.Combine(output,"Build"),"*.data.unityweb").Single();
                dataHash=FileHash(dataPath);
                dataEntries=RoaWebGlPlayerData.Entries(dataPath);
            }
            var receipt = new JObject {
                ["startedAt"] = DateTime.UtcNow.ToString("O"),
                ["result"] = "RUNNING",
                ["output"] = output,
                ["compression"] = "Gzip",
                ["scriptsOnly"] = scriptsOnly,
                ["playerDataSHA256Before"] = dataHash,
                ["playerDataEntriesBefore"] = dataEntries,
                ["clientSourceHash"] = RoaWebGlBuild.ClientSourceFingerprint(),
                ["textureBudget"] = RoaWebGlTextureBudget.MaxTextureSize,
                ["texturesOverBudget"] = RoaWebGlTextureBudget.OverBudgetCount(),
                ["items"] = RoaItemModelCatalog.CatalogVersion,
                ["equipment"] = RoaEquipmentModelCatalog.CatalogVersion,
                ["suits"] = RoaSuitModelCatalog.CatalogVersion,
                ["utilities"] = RoaWornUtilityCatalog.CatalogVersion,
                ["weapons"] = RoaModelUrl.WeaponCatalogVersion
            };
            if (preopenProjection != null) receipt["preopenSceneProjection"] = preopenProjection.Describe();
            File.WriteAllText(receiptPath, receipt.ToString());

            var previousCompression = PlayerSettings.WebGL.compressionFormat;
            bool previousHashes = PlayerSettings.WebGL.nameFilesAsHashes;
            var previousSymbols = PlayerSettings.WebGL.debugSymbolMode;
            try
            {
                PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
                PlayerSettings.WebGL.decompressionFallback = true;
                PlayerSettings.WebGL.debugSymbolMode = WebGLDebugSymbolMode.External;
                PlayerSettings.WebGL.dataCaching = true;
                PlayerSettings.WebGL.exceptionSupport = WebGLExceptionSupport.ExplicitlyThrownExceptionsOnly;
                PlayerSettings.WebGL.threadsSupport = false;
                PlayerSettings.WebGL.initialMemorySize = 256;
                PlayerSettings.WebGL.maximumMemorySize = 2048;
                PlayerSettings.WebGL.memoryGrowthMode = WebGLMemoryGrowthMode.Geometric;
                PlayerSettings.runInBackground = true;
                PlayerSettings.stripEngineCode = true;
                PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.WebGL, ManagedStrippingLevel.Medium);
                PlayerSettings.SplashScreen.show = false;
                // Unity 6000.5 batch builds may loop in Bee with hashed names.
                PlayerSettings.WebGL.nameFilesAsHashes = !Application.isBatchMode;
                PlayerSettings.WebGL.template = "PROJECT:RealmOfAshes";
                PlayerSettings.productName = "Кромка";
                PlayerSettings.companyName = "Kromka Studio";

                var options = new BuildPlayerOptions {
                    scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
                    locationPathName = output,
                    target = BuildTarget.WebGL,
                    options = scriptsOnly?BuildOptions.BuildScriptsOnly:BuildOptions.None
                };
                BuildReport report;
                RoaWorldMapStreamedModelsBaker.TilePublication mapTiles = null;
                if(scriptsOnly)report=BuildPipeline.BuildPlayer(options);
                else
                {
                    mapTiles = RoaWorldMapStreamedModelsBaker.PrepareWebBundles();
                    LogBuildMemoryBoundary("bundles-returned-before-cleanup");
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    EditorUtility.UnloadUnusedAssetsImmediate();
                    GC.Collect();
                    LogBuildMemoryBoundary("bundles-cleaned-before-catalog");
                    using (var sectors = new RoaRuntimeSectorCatalogBuild((phase, id, verified) =>
                    {
                        if (id == null) LogBuildMemoryBoundary("catalog-" + phase, verified);
                    }))
                    {
                        LogBuildMemoryBoundary("catalog-constructor-returned");
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        EditorUtility.UnloadUnusedAssetsImmediate();
                        LogBuildMemoryBoundary("player-build-call-before");
                        report = BuildPipeline.BuildPlayer(options);
                    }
                }
                if (report == null)
                {
                    receipt["result"] = "Failed";
                    receipt["finishedAt"] = DateTime.UtcNow.ToString("O");
                    File.WriteAllText(receiptPath, receipt.ToString());
                    throw new BuildFailedException("Staged WebGL build did not return a report; inspect the Unity log.");
                }
                BuildSummary summary = report.summary;
                receipt["result"] = summary.result.ToString();
                receipt["finishedAt"] = DateTime.UtcNow.ToString("O");
                receipt["seconds"] = summary.totalTime.TotalSeconds;
                receipt["bytes"] = summary.totalSize;
                receipt["errors"] = summary.totalErrors;
                receipt["errorSummary"] = report.SummarizeErrors();
                receipt["warnings"] = summary.totalWarnings;
                receipt["buildTarget"] = summary.platform.ToString();
                receipt["buildReportTargetVerified"] = summary.platform==BuildTarget.WebGL&&SameDirectory(summary.outputPath,output);
                receipt["scenes"] = new JArray(options.scenes);
                receipt["clientSourceHashAtFinish"] = RoaWebGlBuild.ClientSourceFingerprint();
                if (summary.result == BuildResult.Succeeded && summary.totalErrors == 0)
                {
                    if(!(bool)receipt["buildReportTargetVerified"])throw new BuildFailedException("Unexpected staging build target or output.");
                    if(scriptsOnly)
                    {
                        string after=FileHash(dataPath);
                        receipt["playerDataSHA256After"]=after;
                        var entries=RoaWebGlPlayerData.Entries(dataPath);
                        receipt["playerDataEntriesAfter"]=entries;
                        receipt["changedScriptMetadata"]=RoaWebGlPlayerData.VerifyScriptsOnly(dataEntries,entries);
                        receipt["verification"]="Frozen player entries unchanged; only explicitly allowed script bootstrap metadata differs.";
                    }
                    receipt["contentVersions"] = RoaWebGlContentVersions.Stamp(output);
                    mapTiles?.Publish();
                }
                File.WriteAllText(receiptPath, receipt.ToString());
                Debug.Log("[ROA] Staged WebGL build " + summary.result + ": "
                    + summary.totalSize / (1024 * 1024) + " MB, " + summary.totalTime + " → " + output);
                if (summary.result != BuildResult.Succeeded || summary.totalErrors != 0)
                    throw new BuildFailedException("Staged WebGL build failed: " + summary.totalErrors
                        + " error(s); receipt: " + receiptPath);
            }
            finally
            {
                PlayerSettings.WebGL.nameFilesAsHashes = previousHashes;
                PlayerSettings.WebGL.compressionFormat = previousCompression;
                PlayerSettings.WebGL.debugSymbolMode = previousSymbols;
            }
        }

        public static void AcceptCompletedScriptsOnly()
        {
            string receiptPath=Path.GetFullPath("Logs/staged-webgl-review-build.json");
            var receipt=JObject.Parse(File.ReadAllText(receiptPath));
            var report=BuildReport.GetLatestReport();
            VerifyReportTarget(report,receipt);
            if(report!=null)Debug.Log("[ROA] Scripts-only acceptance evidence: "+new JObject{
                ["result"]=report.summary.result.ToString(),["errors"]=report.summary.totalErrors,["options"]=report.summary.options.ToString(),
                ["started"]=report.summary.buildStartedAt.ToString("O"),["startedKind"]=report.summary.buildStartedAt.Kind.ToString(),
                ["expectedStarted"]=((DateTime)receipt["startedAt"]).ToString("O"),
                ["output"]=report.summary.outputPath,["expectedOutput"]=receipt["output"],
                ["sourceHash"]=RoaWebGlBuild.ClientSourceFingerprint(),["expectedSourceHash"]=receipt["clientSourceHash"]});
            if(report==null||report.summary.result!=BuildResult.Succeeded||report.summary.totalErrors!=0||
                (report.summary.options&BuildOptions.BuildScriptsOnly)==0||!(bool)receipt["scriptsOnly"]||
                ReportUtc(report.summary.buildStartedAt)<((DateTime)receipt["startedAt"]).ToUniversalTime().AddSeconds(-1)||
                ReportUtc(report.summary.buildStartedAt)>((DateTime)receipt["startedAt"]).ToUniversalTime().AddSeconds(60)||
                RoaWebGlBuild.ClientSourceFingerprint()!=(string)receipt["clientSourceHash"])
                throw new BuildFailedException("No matching successful unchanged scripts-only BuildReport.");
            string baseline=Environment.GetEnvironmentVariable("ROA_WEBGL_SCRIPTS_BASELINE");
            RoaWebGlPlayerData.VerifyGuardBehavior();
            if(string.IsNullOrWhiteSpace(baseline)||FileHash(baseline)!=(string)receipt["playerDataSHA256Before"])
                throw new BuildFailedException("Preserved full player data does not match the build baseline.");
            string current=Directory.GetFiles(Path.Combine((string)receipt["output"],"Build"),"*.data.unityweb").Single();
            var before=RoaWebGlPlayerData.Entries(baseline);var after=RoaWebGlPlayerData.Entries(current);
            receipt["changedScriptMetadata"]=RoaWebGlPlayerData.VerifyScriptsOnly(before,after);
            receipt["playerDataEntriesBefore"]=before;receipt["playerDataEntriesAfter"]=after;
            receipt["playerDataSHA256After"]=FileHash(current);
            receipt["result"]=report.summary.result.ToString();receipt["errors"]=report.summary.totalErrors;
            receipt["warnings"]=report.summary.totalWarnings;receipt["seconds"]=report.summary.totalTime.TotalSeconds;
            receipt["bytes"]=report.summary.totalSize;receipt["finishedAt"]=ReportUtc(report.summary.buildEndedAt).ToString("O");
            receipt["clientSourceHashAtFinish"]=RoaWebGlBuild.ClientSourceFingerprint();
            receipt["contentVersions"]=RoaWebGlContentVersions.Stamp((string)receipt["output"]);
            receipt["verification"]="Frozen player entries unchanged; only explicitly allowed script bootstrap metadata differs.";
            receipt["buildReportTargetVerified"]=true;
            File.WriteAllText(receiptPath,receipt.ToString());Debug.Log("[ROA] Completed scripts-only player accepted from matching successful Unity BuildReport; frozen scenes and resources unchanged.");
        }

        public static void VerifyAcceptedReportTarget()
        {
            string path=Path.GetFullPath("Logs/staged-webgl-review-build.json");
            var receipt=JObject.Parse(File.ReadAllText(path));var report=BuildReport.GetLatestReport();
            VerifyReportTarget(report,receipt);
            if((string)receipt["result"]!="Succeeded"||report.summary.result!=BuildResult.Succeeded||report.summary.totalErrors!=0||
                RoaWebGlBuild.ClientSourceFingerprint()!=(string)receipt["clientSourceHashAtFinish"])
                throw new BuildFailedException("Accepted player no longer matches the successful WebGL build.");
            receipt["buildReportTargetVerified"]=true;File.WriteAllText(path,receipt.ToString());
            Debug.Log("[ROA] Accepted WebGL BuildReport target, configured output and runtime source verified.");
        }
    }

    public sealed class RoaStagingBuildMemoryBegin : IPreprocessBuildWithReport, IProcessSceneWithReport
    {
        public RoaStagingBuildMemoryBegin() { }
        public int callbackOrder => int.MinValue;
        public void OnPreprocessBuild(BuildReport report) =>
            RoaWebGlStagingBuild.LogStagedBuildCallbackBoundary("player-preprocess-begin", callbackOrder, report);
        public void OnProcessScene(UnityEngine.SceneManagement.Scene scene, BuildReport report) =>
            RoaWebGlStagingBuild.LogStagedBuildCallbackBoundary("player-scene-begin", callbackOrder, report, scene.path, scene.handle.GetRawData());
    }

    public sealed class RoaStagingBuildMemoryEnd : IPreprocessBuildWithReport, IProcessSceneWithReport
    {
        public RoaStagingBuildMemoryEnd() { }
        public int callbackOrder => int.MaxValue;
        public void OnPreprocessBuild(BuildReport report) =>
            RoaWebGlStagingBuild.LogStagedBuildCallbackBoundary("player-preprocess-end", callbackOrder, report);
        public void OnProcessScene(UnityEngine.SceneManagement.Scene scene, BuildReport report) =>
            RoaWebGlStagingBuild.LogStagedBuildCallbackBoundary("player-scene-end", callbackOrder, report, scene.path, scene.handle.GetRawData());
    }
}
