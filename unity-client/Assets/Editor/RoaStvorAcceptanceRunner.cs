using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace RealmOfAshes.EditorTools
{
    /// <summary>One editor process, four existing acceptance scenarios, one final exit.</summary>
    public static class RoaStvorAcceptanceRunner
    {
        public static void RunAcceptance()
        {
            string output = Environment.GetEnvironmentVariable("ROA_STVOR_ACCEPTANCE_OUT")
                ?? Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/stvor-reference/acceptance"));
            Directory.CreateDirectory(output);
            var stages = new List<object>();
            var originalEnvironment = new Dictionary<string, string>();
            string[] selection = null;
            bool passed = false;
            string failure = null;
            try
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")))
                    throw new InvalidOperationException("Acceptance requires saved canonical surfaces, without ROA_SURFACE_PREVIEW_INPUT");
                TextAsset source = Resources.Load<TextAsset>(RoaStvorHydraulicInfrastructure.ResourceKey);
                if (source == null) throw new InvalidOperationException("Missing saved Stvor hydrology resource");
                JObject hydrology = JObject.Parse(source.text);
                string requested = Environment.GetEnvironmentVariable("ROA_SECTOR_IDS");
                selection = string.IsNullOrWhiteSpace(requested)
                    ? ((JArray)hydrology["affectedSectors"]).Select(row => row.Value<string>("locationId")).ToArray()
                    : requested.Split(',').Select(id => id.Trim()).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
                if (selection.Length == 0 || selection.Any(id => RoaSectorSurface.Find(id) == null))
                    throw new InvalidOperationException("Acceptance selection must contain existing location IDs");
                string interactionPaths = Environment.GetEnvironmentVariable("ROA_INTERACTION_PATHS");
                if (string.IsNullOrWhiteSpace(interactionPaths) || !File.Exists(interactionPaths))
                    throw new InvalidOperationException("Set ROA_INTERACTION_PATHS to the final generated interaction-paths JSON");
                Set("ROA_SECTOR_IDS", string.Join(",", selection), originalEnvironment);
                Set("ROA_STVOR_PROBE_OUT", Path.Combine(output, "native"), originalEnvironment);
                Set("ROA_WALK_REPORT", Path.Combine(output, "walking.json"), originalEnvironment);
                Set("ROA_VEHICLE_REPORT", Path.Combine(output, "vehicle.json"), originalEnvironment);
                Set("ROA_INTERACTION_REPORT", Path.Combine(output, "interaction.json"), originalEnvironment);
                Set("ROA_WALK_COLLECT_FAILURES", "1", originalEnvironment);
                Set("ROA_VEHICLE_COLLECT_FAILURES", "1", originalEnvironment);
                Set("ROA_INTERACTION_COLLECT_FAILURES", "1", originalEnvironment);
                // Full public-route acceptance, rather than the optional rail-only subset.
                Set("ROA_WALK_RAIL_ONLY", null, originalEnvironment);
                Stage("saved-stvor-native", RoaStvorHydraulicProbe.RunForAcceptance, Path.Combine(output, "native/report.json"), stages);
                Stage("walking", RoaSectorWalkProbe.RunForAcceptance, Path.Combine(output, "walking.json"), stages);
                Stage("vehicle", RoaSectorVehicleProbe.RunForAcceptance, Path.Combine(output, "vehicle.json"), stages);
                Stage("interaction", RoaSectorInteractionProbe.RunForAcceptance, Path.Combine(output, "interaction.json"), stages);
                passed = stages.Count == 4 && stages.All(row => JObject.FromObject(row).Value<bool>("passed"));
            }
            catch (Exception error) { failure = error.ToString(); Debug.LogException(error); }
            finally
            {
                foreach (var pair in originalEnvironment) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
            File.WriteAllText(Path.Combine(output, "report.json"), JsonConvert.SerializeObject(new {
                schema = "roa.stvorAcceptance.v1", passed, failure, unityProcesses = 1,
                selectedMovementLocationIds = selection, nativeScope = "all affectedSectors in saved hydrology source",
                scenesSaved = false, stages }, Formatting.Indented));
            Debug.Log("[STVOR ACCEPTANCE] " + (passed ? "PASS" : "FAIL") + "; four existing scenarios in one Unity process; " + output);
            if (Application.isBatchMode) EditorApplication.Exit(passed ? 0 : 1);
            else if (!passed) throw new InvalidOperationException(failure ?? "One or more acceptance stages failed; see report.json");
        }

        private static void Stage(string name, Action run, string report, List<object> stages)
        {
            var watch = Stopwatch.StartNew();
            string failure = null;
            bool passed = false;
            JObject evidence = null;
            try
            {
                Debug.Log("[STVOR ACCEPTANCE] Starting " + name);
                run();
                if (!File.Exists(report)) throw new InvalidOperationException("Probe did not write its evidence: " + report);
                evidence = JObject.Parse(File.ReadAllText(report));
                if (evidence["passed"] != null && evidence.Value<bool>("passed") == false)
                    throw new InvalidOperationException("Native evidence reports a failure");
                if (evidence["failures"] is JArray failures && failures.Count > 0)
                    throw new InvalidOperationException("Probe evidence contains failures");
                passed = true;
            }
            catch (Exception error) { failure = error.ToString(); Debug.LogException(error); }
            stages.Add(new { name, passed, failure, elapsedSeconds = watch.Elapsed.TotalSeconds, report, evidence });
        }

        private static void Set(string name, string value, Dictionary<string, string> original)
        {
            original.Add(name, Environment.GetEnvironmentVariable(name));
            Environment.SetEnvironmentVariable(name, value);
        }
    }
}
