#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>One saved material copy diagnostic; never opens a map or changes production guards.</summary>
    public static class RoaPreparedMaterialCopyDiagnostic
    {
        const string Source = "Assets/Art/Kromka/BunkerInteriors/BunkerWarmConcrete.mat";
        const string Parent = "Assets/Art/Kromka/PreparedArchitecture";
        public static string CurrentReportPath { get; private set; }
        public static bool LastSucceeded { get; private set; }
        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Material copy diagnostic: " + message); }
        static string Hash(byte[] value)
        { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(value)).Replace("-", "").ToLowerInvariant(); }
        static string Hash(string value) => Hash(Encoding.UTF8.GetBytes(value));
        static string FileHash(string path) => Hash(File.ReadAllBytes(path));
        static string Bounded(string value, int cap) => value == null || value.Length <= cap ? value : value.Substring(0, cap);
        static JObject Describe(Object value)
        {
            if (value == null) return new JObject { ["null"] = true };
            string guid = null; long localId = 0;
            bool identified = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out guid, out localId);
            string serialized = EditorJsonUtility.ToJson(value);
            return new JObject { ["null"] = false, ["type"] = value.GetType().FullName,
                ["assembly"] = value.GetType().Assembly.GetName().Name, ["entityId"] = value.GetEntityId().ToString(),
                ["name"] = value.name, ["path"] = AssetDatabase.GetAssetPath(value), ["guid"] = guid,
                ["localId"] = identified ? localId.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
                ["identified"] = identified, ["persistent"] = EditorUtility.IsPersistent(value),
                ["hideFlags"] = value.hideFlags.ToString(), ["dirty"] = EditorUtility.IsDirty(value),
                ["serializedSHA256"] = Hash(serialized), ["serializedChars"] = serialized.Length,
                ["serialized"] = Bounded(serialized, 16384), ["serializedTruncated"] = serialized.Length > 16384 };
        }
        static JObject LogDescription(ImportLog log)
        {
            var result = Describe(log); if (log == null) return result;
            var entries = log.logEntries;
            var normalized = new JArray();
            if (entries != null)
                foreach (var entry in entries)
                    normalized.Add(new JObject { ["flags"] = (int)entry.flags, ["message"] = entry.message,
                        ["file"] = entry.file, ["line"] = entry.line });
            result["entryCount"] = normalized.Count;
            result["errorCount"] = entries == null ? 0 : entries.Count(entry => (entry.flags & ImportLogFlags.Error) != 0);
            result["contentSHA256"] = Hash(normalized.ToString(Newtonsoft.Json.Formatting.None));
            result["entries"] = new JArray(normalized.Take(16).Select(entry => new JObject {
                ["flags"] = entry["flags"], ["file"] = entry["file"], ["line"] = entry["line"],
                ["message"] = Bounded(entry.Value<string>("message"), 2048),
                ["messageTruncated"] = (entry.Value<string>("message")?.Length ?? 0) > 2048 }));
            result["entriesTruncated"] = normalized.Count > 16;
            return result;
        }
        static JArray Versions(string path)
        {
            var rows = new JArray();
            foreach (var item in AssetDatabase.LoadAllAssetsAtPath(path).Where(item => item != null)
                .OrderBy(item => item.GetType().FullName, StringComparer.Ordinal))
                if (item.GetType().FullName.EndsWith(".AssetVersion", StringComparison.Ordinal))
                    rows.Add(new JObject { ["type"] = item.GetType().FullName, ["serialized"] = EditorJsonUtility.ToJson(item) });
            return rows;
        }
        static JObject Observe(string path, string stage)
        {
            var canonical = AssetImporter.GetImportLog(path);
            var canonicalDescription = LogDescription(canonical);
            var assets = AssetDatabase.LoadAllAssetsAtPath(path);
            var enumerated = new JArray(); var other = new JArray();
            foreach (var item in assets)
            {
                if (item == null) continue;
                if (item is ImportLog log)
                {
                    var row = LogDescription(log);
                    row["unityReferenceEqualsCanonical"] = log == canonical;
                    row["managedReferenceEqualsCanonical"] = ReferenceEquals(log, canonical);
                    row["sameContentAsCanonical"] = canonical != null
                        && JToken.DeepEquals(row["contentSHA256"], canonicalDescription["contentSHA256"]);
                    row["sameSerializedAsCanonical"] = canonical != null
                        && JToken.DeepEquals(row["serializedSHA256"], canonicalDescription["serializedSHA256"]);
                    enumerated.Add(row);
                }
                else other.Add(Describe(item));
            }
            // Observe the reverse order too: LoadAllAssetsAtPath can expose an
            // artifact which GetImportLog does not return as the same Object.
            var canonicalAfterEnumeration = AssetImporter.GetImportLog(path);
            return new JObject { ["stage"] = stage, ["path"] = path, ["canonicalBeforeEnumeration"] = canonicalDescription,
                ["canonicalAfterEnumeration"] = LogDescription(canonicalAfterEnumeration),
                ["canonicalReferenceStableAcrossEnumeration"] = canonical == canonicalAfterEnumeration,
                ["enumeratedImportLogs"] = enumerated, ["otherAssets"] = other,
                ["referenceIdentityIsDiagnosticOnly"] = true };
        }
        [MenuItem("Realm of Ashes/Prepared architecture/Diagnose one saved material copy")]
        public static void Run() => Debug.Log("[MATERIAL COPY DIAGNOSTIC] " + Execute());
        public static string Execute()
        {
            Need(!AssetDatabase.IsAssetImportWorkerProcess() && !BuildPipeline.isBuildingPlayer
                && !EditorApplication.isCompiling && !EditorApplication.isUpdating
                && !EditorApplication.isPlayingOrWillChangePlaymode, "requires idle main Edit-mode Editor");
            string id = Guid.NewGuid().ToString("N"), owned = Parent + "/MaterialCopyProbe_" + id;
            string copy = owned + "/" + Path.GetFileName(Source), rootGuid = null;
            CurrentReportPath = "Logs/game-quality-goal/prepared-material-copy-diagnostic-" + id + ".json";
            LastSucceeded = false;
            var active = SceneManager.GetActiveScene(); var selection = Selection.objects;
            var scenes = new List<(Scene scene, bool loaded, bool dirty)>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            { var scene = SceneManager.GetSceneAt(i); scenes.Add((scene, scene.isLoaded, scene.isDirty)); }
            var stages = new JArray(); var report = new JObject { ["schema"] = "roa.preparedMaterialCopyDiagnostic.v1",
                ["atUtc"] = DateTime.UtcNow.ToString("o"), ["source"] = Source, ["ownedAssetsRoot"] = owned,
                ["stages"] = stages, ["worldMapOpenedByDiagnostic"] = false,
                ["variation"] = "matching-original-filename-without-owned-material-rename-or-save",
                ["ownedMaterialRenameOrSaveInvoked"] = false,
                ["productionIdentityGuardChanged"] = false, ["sourceMaterialSavedOrReimported"] = false };
            Exception failure = null; string sourceHash = null, metaHash = null, materialJson = null, dependencyHash = null;
            Material source = null; JArray versions = null;
            try
            {
                Need(File.Exists(Source) && File.Exists(Source + ".meta") && AssetDatabase.IsValidFolder(Parent), "saved source/parent missing");
                source = AssetDatabase.LoadAssetAtPath<Material>(Source);
                Need(source != null && AssetDatabase.IsMainAsset(source) && !EditorUtility.IsDirty(source), "source material is missing/dirty");
                sourceHash = FileHash(Source); metaHash = FileHash(Source + ".meta");
                materialJson = EditorJsonUtility.ToJson(source); versions = Versions(Source);
                dependencyHash = AssetDatabase.GetAssetDependencyHash(Source).ToString();
                report["sourceSHA256"] = sourceHash; report["sourceMetaSHA256"] = metaHash;
                report["sourceDependencyHash"] = dependencyHash; report["sourceVersions"] = versions;
                stages.Add(Observe(Source, "source-before-copy"));
                Need(!Directory.Exists(owned) && !AssetDatabase.IsValidFolder(owned), "owned destination already exists");
                rootGuid = AssetDatabase.CreateFolder(Parent, "MaterialCopyProbe_" + id);
                Need(!string.IsNullOrEmpty(rootGuid) && AssetDatabase.CopyAsset(Source, copy), "could not create independent saved material copy");
                stages.Add(Observe(copy, "copy-immediately-after-CopyAsset"));
                var clone = AssetDatabase.LoadAssetAtPath<Material>(copy);
                Need(clone != null && clone != source && AssetDatabase.AssetPathToGUID(copy) != AssetDatabase.AssetPathToGUID(Source), "copy identity is not independent");
                Need(Path.GetFileNameWithoutExtension(copy) == source.name && clone.name == source.name, "copy filename/name mismatch");
                stages.Add(Observe(copy, "copy-with-exact-filename-no-owned-rename-or-save"));
                Need(EditorJsonUtility.ToJson(clone) == materialJson && !EditorUtility.IsDirty(clone), "copy render properties changed");
                Need(JToken.DeepEquals(Versions(copy), versions), "copy version markers changed");
                report["copyMaterialAndVersionsEqual"] = true;
                stages.Add(Observe(Source, "source-after-copy-observations"));
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try
                {
                    if (!string.IsNullOrEmpty(rootGuid) && AssetDatabase.IsValidFolder(owned))
                    {
                        Need(owned == Parent + "/MaterialCopyProbe_" + id && AssetDatabase.AssetPathToGUID(owned) == rootGuid,
                            "owned derivative cleanup identity changed");
                        Need(AssetDatabase.DeleteAsset(owned), "owned derivative cleanup failed");
                    }
                    Need(!Directory.Exists(owned) && !File.Exists(owned + ".meta") && !AssetDatabase.IsValidFolder(owned), "owned derivative remains");
                    if (sourceHash != null)
                        Need(FileHash(Source) == sourceHash && FileHash(Source + ".meta") == metaHash && source != null
                            && !EditorUtility.IsDirty(source) && EditorJsonUtility.ToJson(source) == materialJson
                            && JToken.DeepEquals(Versions(Source), versions)
                            && AssetDatabase.GetAssetDependencyHash(Source).ToString() == dependencyHash, "source bytes/import/material/version state changed");
                    Need(SceneManager.sceneCount == scenes.Count && SceneManager.GetActiveScene() == active
                        && scenes.All(before => before.scene.IsValid() && before.scene.isLoaded == before.loaded && before.scene.isDirty == before.dirty)
                        && Selection.objects.SequenceEqual(selection), "original Editor scene/selection state changed");
                    report["ownedDerivativeRemoved"] = true; report["sourceAndEditorStateUnchanged"] = true;
                }
                catch (Exception cleanup) { failure = failure == null ? cleanup : new AggregateException(failure, cleanup); }
                report["status"] = failure == null ? "DIAGNOSTIC_COMPLETE_NOT_PRODUCT_ACCEPTANCE" : "FAIL_DIAGNOSTIC";
                report["error"] = failure?.ToString(); report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                Directory.CreateDirectory(Path.GetDirectoryName(CurrentReportPath));
                Need(!File.Exists(CurrentReportPath), "report already exists");
                File.WriteAllText(CurrentReportPath, report.ToString() + "\n", new UTF8Encoding(false));
                LastSucceeded = failure == null;
            }
            return CurrentReportPath;
        }
    }
}
#endif
