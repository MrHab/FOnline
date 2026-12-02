#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
#if !ROA_PROJECTION_DATA_ONLY
using Kromka;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;
#endif

namespace RealmOfAshes.EditorTools
{
    // The IO/graph implementation has no Unity calls. Its actual methods can be
    // exercised on an output-owned filesystem without loading an Editor.
    public sealed class RoaWorldMapProjectionFiles : IDisposable
    {
        public const string CanonicalScene = "Assets/Scenes/Kromka/KromkaGlobalMap.unity";
        public const string OriginalSHA = "2155618f0f7c4fb4c2e44b7623132d5bf0e6550f805d0e480b87b68094089ef7";
        public const string DerivedSHA = "d4579514ad38e9a1044600d1aac556bddcbaafd5d2f9d09ad7fc83f7aeae4b8e";
        public const string MetaSHA = "d26e9d45a57f1c943b66690d907da9654144b0260350fd7253ff90b40d3aad9a";
        public const string EditProofSHA = "d38850c95a3ea416709bda763139b78e5e42344cdc4f3d6b0ecf06a9f1fb7872";
        public const string JournalRelative = "Library/RoaWorldMapPreopenProjection.active.json";
        public const string Acceptance = "D:/FOnline/output/acceptance";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly Regex Header = new Regex(@"^--- !u!(\d+) &(-?\d+)(?: stripped)?\r?$", RegexOptions.Multiline);
        static readonly Regex Reference = new Regex(@"\{fileID:\s*(-?\d+)([^}]*)\}");
        const string Sector = "25893da305852ae4c90c81f11f7a80cf", Exterior = "df74b9e128b6a89438b8f612a0596386";
        readonly string project, scene, authority, journal, run;
        FileStream authorityRead, sceneRead, metaRead;
        bool disposed;
        public string AuthorityPath => authority;

        public static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Preopen projection: " + message); }
        public static string SHA(byte[] bytes)
        { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        public static string HashFile(string path)
        { using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant(); }
        public static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('/','\\'), Path.GetFullPath(b).TrimEnd('/','\\'), StringComparison.OrdinalIgnoreCase);
        static string Full(string root, string path) => Path.GetFullPath(Path.Combine(root, path));
        static bool Inside(string root, string path) => Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd('/','\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        static void RegularPath(string path)
        {
            for (string at = Path.GetFullPath(path); !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
                if (File.Exists(at) || Directory.Exists(at))
                    Need((File.GetAttributes(at) & FileAttributes.ReparsePoint) == 0, "reparse point refused: " + at);
        }
        static void NewJson(string path, JObject value)
        {
            byte[] bytes = Utf8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.Indented) + "\n");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(bytes, 0, bytes.Length); file.Flush(true);
        }
        static Dictionary<long, string> Documents(string text)
        {
            var headers = Header.Matches(text); var result = new Dictionary<long, string>();
            Need(headers.Count > 0, "missing YAML documents");
            for (int i = 0; i < headers.Count; i++)
            {
                long id = long.Parse(headers[i].Groups[2].Value, CultureInfo.InvariantCulture);
                int end = i + 1 < headers.Count ? headers[i + 1].Index : text.Length;
                Need(!result.ContainsKey(id), "duplicate document fileID");
                result.Add(id, text.Substring(headers[i].Index, end - headers[i].Index));
            }
            return result;
        }
        static string Field(string doc, string field)
        {
            var matches = Regex.Matches(doc, @"^  " + Regex.Escape(field) + @":[ \t]*([^\r\n]*)", RegexOptions.Multiline);
            Need(matches.Count == 1, "missing/duplicate field " + field); return matches[0].Groups[1].Value.Trim();
        }
        static long Local(string value)
        {
            var match = Regex.Match(value, @"^\{fileID: (-?\d+)\}$"); Need(match.Success, "not a local pointer");
            return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        public static JObject VerifyGraph(byte[] original, byte[] derived, byte[] proofBytes)
        {
            Need(SHA(original) == OriginalSHA && SHA(derived) == DerivedSHA && SHA(proofBytes) == EditProofSHA, "unreviewed source/derivative/proof bytes");
            var proof = JObject.Parse(Utf8.GetString(proofBytes));
            Need((string)proof["sourceSHA256"] == OriginalSHA && (string)proof["candidateSHA256"] == DerivedSHA, "proof tuple");
            string a = Utf8.GetString(original), b = Utf8.GetString(derived);
            var before = Documents(a); var after = Documents(b);
            var removed = new HashSet<long>(((JArray)proof["removedDocumentIDs"]).Select(v => long.Parse((string)v, CultureInfo.InvariantCulture)));
            var edits = ((JArray)proof["editedDocuments"]).OfType<JObject>().ToArray();
            Need(before.Count == 13717 && after.Count == 11240 && removed.Count == 2477 && edits.Length == 594, "exact document coverage");
            Need(removed.All(before.ContainsKey) && new HashSet<long>(before.Keys.Except(removed)).SetEquals(after.Keys), "document subtraction");
            var changed = edits.ToDictionary(v => long.Parse((string)v["fileID"], CultureInfo.InvariantCulture));
            Need(!changed.Keys.Any(removed.Contains), "removed/edit overlap");
            var owners = before.Where(p => p.Value.StartsWith("--- !u!114 ", StringComparison.Ordinal)
                && (p.Value.Contains("guid: " + Sector + ",") || p.Value.Contains("guid: " + Exterior + ","))).ToArray();
            Need(owners.Length == 198 && owners.Count(p => p.Value.Contains("guid: " + Sector + ",")) == 197, "197+one owner inventory");
            var mobile = new HashSet<long>(owners.Select(p => Local(Field(p.Value, "MobileDetail"))));
            var desktop = new HashSet<long>(owners.Select(p => Local(Field(p.Value, "DesktopDetail"))));
            Need(mobile.Count == 198 && desktop.Count == 198 && !mobile.Contains(0) && !desktop.Contains(0) && !mobile.Overlaps(desktop), "distinct branch roots");
            var ownerIDs = new HashSet<long>(owners.Select(p => p.Key)); int heightSlots = 0;
            foreach (var pair in after)
            {
                string expected = before[pair.Key];
                if (ownerIDs.Contains(pair.Key))
                {
                    bool sector = expected.Contains("guid: " + Sector + ",");
                    foreach (string field in new[] { "DesktopDetail", sector ? "DesktopGround" : "DesktopMesh" })
                    {
                        Need(Field(expected, field) != "{fileID: 0}", "original desktop authority absent");
                        expected = Regex.Replace(expected, @"(^  " + field + @": )\{fileID:[^\r\n]*\}", "${1}{fileID: 0}", RegexOptions.Multiline);
                    }
                    Need(Field(expected, "PackedHeights") == "0", "original packed flag");
                    expected = Regex.Replace(expected, @"(^  PackedHeights: )0\r?$", "${1}1", RegexOptions.Multiline);
                    string ground = sector ? "MobileGround" : "MobileMesh";
                    Need(Field(pair.Value, ground) == Field(before[pair.Key], ground), "retained mobile pointer");
                    heightSlots++;
                    if (sector)
                    {
                        var covers = Regex.Match(pair.Value, @"^  SurfaceCovers:[ \t]*\r?\n((?:  -[^\r\n]*\r?\n)*)", RegexOptions.Multiline);
                        heightSlots += Regex.Matches(covers.Groups[1].Value, @"^  - \{fileID: -?\d+, guid: [a-f0-9]{32}, type: 2\}", RegexOptions.Multiline).Count;
                    }
                }
                if (expected.StartsWith("--- !u!4 ", StringComparison.Ordinal) || expected.StartsWith("--- !u!224 ", StringComparison.Ordinal))
                {
                    expected = Regex.Replace(expected, @"^  - \{fileID: (-?\d+)\}\r?\n", m => removed.Contains(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) ? "" : m.Value, RegexOptions.Multiline);
                    expected = Regex.Replace(expected, @"(^  m_Children:)\r?\n(?=  m_Father:)", "${1} []\n", RegexOptions.Multiline);
                }
                if (mobile.Contains(pair.Key))
                    expected = Regex.Replace(expected, @"(^  m_IsActive: )[01]\r?$", "${1}1", RegexOptions.Multiline);
                Need(expected == pair.Value, "unpermitted surviving document mutation: " + pair.Key);
                if (changed.TryGetValue(pair.Key, out var edit))
                    Need(SHA(Utf8.GetBytes(before[pair.Key])) == (string)edit["beforeSHA256"] && SHA(Utf8.GetBytes(pair.Value)) == (string)edit["afterSHA256"], "changed document hashes");
                else Need(before[pair.Key] == pair.Value, "unlisted changed document");
                foreach (Match reference in Reference.Matches(pair.Value))
                    if (!reference.Groups[2].Value.Contains("guid:"))
                    { long id = long.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture); Need(id == 0 || after.ContainsKey(id), "dangling retained local reference"); }
            }
            Need(heightSlots == 214 && desktop.All(id => !after.ContainsKey(id)) && mobile.All(after.ContainsKey), "214 retained/198 removed branch roots");
            return new JObject { ["originalDocuments"] = before.Count, ["derivedDocuments"] = after.Count,
                ["removedDocuments"] = removed.Count, ["retainedHeightSlots"] = heightSlots, ["removedDesktopOwners"] = desktop.Count,
                ["allSurvivingDocumentEditsRecomputed"] = true, ["retainedLocalReferencesClosed"] = true };
        }
        public static JObject VerifyInputs(string project, string derived, string proof)
        {
            string scene = Full(project, CanonicalScene);
            foreach (string p in new[] { scene, scene + ".meta", derived, proof }) RegularPath(p);
            Need(HashFile(scene + ".meta") == MetaSHA, "scene meta changed");
            return VerifyGraph(File.ReadAllBytes(scene), File.ReadAllBytes(derived), File.ReadAllBytes(proof));
        }
        public RoaWorldMapProjectionFiles(string projectRoot, string derived, string proof, string runDirectory)
        {
            project = Path.GetFullPath(projectRoot); scene = Full(project, CanonicalScene);
            run = Path.GetFullPath(runDirectory); authority = Full(run, "authoring-scene.unity"); journal = Full(project, JournalRelative);
            Need(Inside(Acceptance, run) && !Inside(project, run) && !Directory.Exists(run) && !File.Exists(run), "fresh outside-project acceptance directory required");
            RegularPath(run); RegularPath(journal); Need(!File.Exists(journal), "unresolved previous journal");
            var graph = VerifyInputs(project, derived, proof);
            long ticks = File.GetLastWriteTimeUtc(scene).Ticks; int attributes = (int)File.GetAttributes(scene);
            Directory.CreateDirectory(run); Directory.CreateDirectory(Path.GetDirectoryName(journal));
            var plan = new JObject { ["schema"] = "roa.worldMapPreopenSceneJournal.v1", ["projectRoot"] = project,
                ["scene"] = scene, ["authority"] = authority, ["runDirectory"] = run,
                ["originalSHA256"] = OriginalSHA, ["derivedSHA256"] = DerivedSHA, ["metaSHA256"] = MetaSHA,
                ["originalLastWriteUtcTicks"] = ticks.ToString(CultureInfo.InvariantCulture), ["originalAttributes"] = attributes,
                ["graph"] = graph, ["utc"] = DateTime.UtcNow.ToString("O") };
            NewJson(Full(run, "plan.json"), plan);
            string staged = Full(run, "load-scene.tmp");
            using (var input = new FileStream(derived, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { input.CopyTo(output); output.Flush(true); }
            Need(HashFile(staged) == DerivedSHA && HashFile(scene) == OriginalSHA, "source changed before stage");
            string pending = journal + "." + Guid.NewGuid().ToString("N") + ".tmp";
            NewJson(pending, plan); File.Move(pending, journal); // Complete record published before mutation.
            try
            {
                File.Replace(staged, scene, authority);
                Need(HashFile(authority) == OriginalSHA && HashFile(scene) == DerivedSHA, "atomic stage hashes");
                authorityRead = new FileStream(authority, FileMode.Open, FileAccess.Read, FileShare.Read);
                sceneRead = new FileStream(scene, FileMode.Open, FileAccess.Read, FileShare.Read);
                metaRead = new FileStream(scene + ".meta", FileMode.Open, FileAccess.Read, FileShare.Read);
                NewJson(Full(run, "staged.json"), new JObject { ["utc"] = DateTime.UtcNow.ToString("O"), ["originalSHA256"] = OriginalSHA, ["loadedSceneSHA256"] = DerivedSHA });
            }
            catch { CloseReads(); Recover(project); throw; }
        }
        public void VerifyHeld()
        {
            Need(!disposed && authorityRead != null && sceneRead != null && metaRead != null, "projection is not held");
            Need(HashFile(authority) == OriginalSHA && HashFile(scene) == DerivedSHA && HashFile(scene + ".meta") == MetaSHA, "held tuple changed");
        }
        void CloseReads() { metaRead?.Dispose(); metaRead = null; sceneRead?.Dispose(); sceneRead = null; authorityRead?.Dispose(); authorityRead = null; }
        public static bool Recover(string projectRoot)
        {
            string project = Path.GetFullPath(projectRoot), journal = Full(project, JournalRelative);
            if (!File.Exists(journal)) return false;
            RegularPath(journal); Need(new FileInfo(journal).Length <= 65536, "oversized journal");
            var j = JObject.Parse(File.ReadAllText(journal, Utf8));
            Need(j.Count == 12 && (string)j["schema"] == "roa.worldMapPreopenSceneJournal.v1" && SamePath((string)j["projectRoot"], project), "journal project/schema");
            string scene = Full(project, CanonicalScene), run = (string)j["runDirectory"], authority = Full(run, "authoring-scene.unity");
            Need(Inside(Acceptance, run) && !Inside(project, run) && SamePath((string)j["scene"], scene) && SamePath((string)j["authority"], authority), "journal path binding");
            foreach (string p in new[] { scene, scene + ".meta", authority, run }) RegularPath(p);
            Need(HashFile(journal) == HashFile(Full(run, "plan.json")), "journal differs from independently preserved plan");
            Need((string)j["originalSHA256"] == OriginalSHA && (string)j["derivedSHA256"] == DerivedSHA && (string)j["metaSHA256"] == MetaSHA, "journal exact source tuple");
            long originalTicks = long.Parse((string)j["originalLastWriteUtcTicks"], CultureInfo.InvariantCulture);
            Need(originalTicks >= DateTime.MinValue.Ticks && originalTicks <= DateTime.MaxValue.Ticks
                && j["originalAttributes"]?.Type == JTokenType.Integer
                && ((FileAttributes)(int)j["originalAttributes"] & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0, "journal original metadata");
            Need(HashFile(scene + ".meta") == MetaSHA, "unknown meta preserved, recovery refused");
            string current = HashFile(scene); bool restored = false;
            if (current == DerivedSHA)
            {
                Need(File.Exists(authority) && HashFile(authority) == OriginalSHA, "original authority unavailable; preserve current");
                string retained = Full(run, "retained-derived-" + Guid.NewGuid().ToString("N") + ".unity");
                // This same function is used on normal Dispose and after Editor restart.
                // Unknown current bytes are never replaced, deleted or renamed.
                File.Replace(authority, scene, retained);
                Need(HashFile(retained) == DerivedSHA && HashFile(scene) == OriginalSHA, "restoration byte proof");
                File.SetLastWriteTimeUtc(scene, new DateTime(originalTicks, DateTimeKind.Utc));
                File.SetAttributes(scene, (FileAttributes)(int)j["originalAttributes"]); restored = true;
            }
            else Need(current == OriginalSHA, "unknown scene edits preserved, recovery refused");
            Need(HashFile(scene) == OriginalSHA && HashFile(scene + ".meta") == MetaSHA, "final original closure");
            NewJson(Full(run, "restored-" + Guid.NewGuid().ToString("N") + ".json"), new JObject {
                ["status"] = restored ? "RESTORED_EXACT_ORIGINAL_SCENE" : "ALREADY_EXACT_ORIGINAL_NOOP", ["utc"] = DateTime.UtcNow.ToString("O"),
                ["sceneSHA256"] = OriginalSHA, ["metaSHA256"] = MetaSHA, ["nativeBuildSuccessInferred"] = false });
            File.Move(journal, Full(run, "closed-journal-" + Guid.NewGuid().ToString("N") + ".json"));
            return restored;
        }
        public JObject Describe() => new JObject { ["schema"] = "roa.worldMapPreopenBuildProjection.v1",
            ["sourceAuthoritySHA256"] = OriginalSHA, ["loadedSceneSHA256"] = DerivedSHA,
            ["canonicalScene"] = CanonicalScene, ["unchangedSceneMetaSHA256"] = MetaSHA,
            ["retainedHeightContexts"] = 214, ["omittedDesktopContexts"] = 198, ["runDirectory"] = run,
            ["sceneCountAndRuntimePathsChanged"] = false, ["memorySavingsMeasured"] = false };
        public void Dispose() { if (disposed) return; CloseReads(); Recover(project); disposed = true; }
    }

#if !ROA_PROJECTION_DATA_ONLY
    [InitializeOnLoad]
    public sealed class RoaWorldMapBuildSceneProjection : IPreprocessBuildWithReport, IDisposable
    {
        const string RequestEnvironment = "ROA_WEBGL_PREOPEN_PROJECTION_REQUEST", HashEnvironment = "ROA_WEBGL_PREOPEN_PROJECTION_REQUEST_SHA256";
        static RoaWorldMapBuildSceneProjection active;
        static bool recoveredBeforeAssetImport;
        RoaWorldMapProjectionFiles files;
        public int callbackOrder => int.MinValue;
        public RoaWorldMapBuildSceneProjection() { }
        static string Project => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        static RoaWorldMapBuildSceneProjection()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            // File-only recovery is synchronous: do not defer known authoring
            // bytes until after an unattended executeMethod. Native reimport is
            // delayed until the asset database is available, and repeated by
            // the entry/preprocess/Play guard before those operations proceed.
            try { recoveredBeforeAssetImport = RoaWorldMapProjectionFiles.Recover(Project); }
            catch (Exception error) { Debug.LogError("[WORLD MAP PREOPEN] Recovery refused; Play/build remain guarded: " + error.Message); }
            EditorApplication.delayCall += RecoverBeforeUse;
            EditorApplication.playModeStateChanged += state => {
                if (state != PlayModeStateChange.ExitingEditMode) return;
                try { RoaWorldMapProjectionFiles.Need(active == null, "finish the owned projection before Play"); RecoverBeforeUse(); }
                catch (Exception error) { EditorApplication.isPlaying = false; Debug.LogException(error); }
            };
        }
        public static void RecoverBeforeUse()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            if (active != null) return;
            if (RoaWorldMapProjectionFiles.Recover(Project) || recoveredBeforeAssetImport)
            {
                AssetDatabase.ImportAsset(RoaWorldMapProjectionFiles.CanonicalScene, ImportAssetOptions.ForceSynchronousImport);
                recoveredBeforeAssetImport = false;
            }
        }
        public void OnPreprocessBuild(BuildReport report)
        {
            if (active == null) RecoverBeforeUse();
            else { RoaWorldMapProjectionFiles.Need(report != null && report.summary.platform == BuildTarget.WebGL, "projection is WebGL-only"); active.files.VerifyHeld(); }
        }
        public static string AuthorityPath(string path)
        {
            if (active == null || !RoaWorldMapProjectionFiles.SamePath(path, RoaWorldMapProjectionFiles.CanonicalScene)) return path;
            return active.files.AuthorityPath;
        }
        public static RoaWorldMapBuildSceneProjection BeginIfRequested(bool scriptsOnly)
        {
            RecoverBeforeUse(); string input = Environment.GetEnvironmentVariable(RequestEnvironment), hash = Environment.GetEnvironmentVariable(HashEnvironment);
            if (string.IsNullOrEmpty(input) && string.IsNullOrEmpty(hash)) return null;
            RoaWorldMapProjectionFiles.Need(!AssetDatabase.IsAssetImportWorkerProcess() && !scriptsOnly && active == null && Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer,
                "explicit full batch build in idle editor required");
            RoaWorldMapProjectionFiles.Need(EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL, "select WebGL before staging, no target-switch reload during projection");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                RoaWorldMapProjectionFiles.Need(SceneManager.GetSceneAt(i).rootCount == 0 && !SceneManager.GetSceneAt(i).isDirty, "close authored scenes before staging");
            RoaWorldMapProjectionFiles.Need(Path.IsPathRooted(input) && RoaWorldMapProjectionFiles.HashFile(input) == hash, "request SHA");
            byte[] bytes = File.ReadAllBytes(input); RoaWorldMapProjectionFiles.Need(RoaWorldMapProjectionFiles.SHA(bytes) == hash, "request changed during read");
            var r = JObject.Parse(new UTF8Encoding(false, true).GetString(bytes));
            string[] keys = { "schema", "projectRoot", "authoritySHA256", "derivedScenePath", "derivedSHA256", "sceneMetaSHA256", "graphProofPath", "graphProofSHA256", "runDirectory", "buildSettingsSHA256" };
            RoaWorldMapProjectionFiles.Need(r.Count == keys.Length && keys.All(k => r[k]?.Type == JTokenType.String), "strict ten request keys");
            RoaWorldMapProjectionFiles.Need((string)r["schema"] == "roa.worldMapPreopenProjectionRequest.v1" && RoaWorldMapProjectionFiles.SamePath((string)r["projectRoot"], Project)
                && (string)r["authoritySHA256"] == RoaWorldMapProjectionFiles.OriginalSHA && (string)r["derivedSHA256"] == RoaWorldMapProjectionFiles.DerivedSHA
                && (string)r["sceneMetaSHA256"] == RoaWorldMapProjectionFiles.MetaSHA && (string)r["graphProofSHA256"] == RoaWorldMapProjectionFiles.EditProofSHA,
                "unreviewed projection tuple");
            RoaWorldMapProjectionFiles.Need(EditorBuildSettings.scenes.Count(v => v.enabled) == 235
                && EditorBuildSettings.scenes.Count(v => v.enabled && v.path == RoaWorldMapProjectionFiles.CanonicalScene) == 1
                && RoaWorldMapProjectionFiles.HashFile("ProjectSettings/EditorBuildSettings.asset") == (string)r["buildSettingsSHA256"], "all235 exact saved scenes required");
            var owner = new RoaWorldMapBuildSceneProjection();
            try {
                owner.files = new RoaWorldMapProjectionFiles(Project, (string)r["derivedScenePath"], (string)r["graphProofPath"], (string)r["runDirectory"]);
                active = owner;
                AssetDatabase.ImportAsset(RoaWorldMapProjectionFiles.CanonicalScene, ImportAssetOptions.ForceSynchronousImport);
                owner.files.VerifyHeld(); Debug.Log("[WORLD MAP PREOPEN] " + owner.files.Describe().ToString(Newtonsoft.Json.Formatting.None));
                return owner;
            }
            catch { owner.Dispose(); throw; }
        }
        public static HashSet<string> OmittedDesktopContexts(Scene scene, RoaWorldMapHeightCatalogAuthoring.Discovery discovery)
        {
            if (active == null) return new HashSet<string>(StringComparer.Ordinal);
            RoaWorldMapProjectionFiles.Need(BuildPipeline.isBuildingPlayer && scene.path == RoaWorldMapProjectionFiles.CanonicalScene, "canonical live build scene required");
            active.files.VerifyHeld();
            var contexts = discovery.Sources.Where(s => s.Role == RealmOfAshes.World.RoaWorldMapHeightCatalog.DesktopRole).Select(s => s.Context).ToArray();
            RoaWorldMapProjectionFiles.Need(discovery.SourceSceneFingerprint == RoaWorldMapProjectionFiles.OriginalSHA && discovery.SectorCount == 197
                && discovery.ExteriorCount == 1 && discovery.Sources.Length == 412 && contexts.Length == 198 && contexts.Distinct(StringComparer.Ordinal).Count() == 198,
                "exact original412 minus198 required");
            return new HashSet<string>(contexts, StringComparer.Ordinal);
        }
        public JObject Describe() => files.Describe();
        public void Dispose()
        {
            if (files == null) return;
            try { files.Dispose(); }
            finally { active = null; }
            AssetDatabase.ImportAsset(RoaWorldMapProjectionFiles.CanonicalScene, ImportAssetOptions.ForceSynchronousImport);
            files = null;
        }
    }
#endif
}
#endif
