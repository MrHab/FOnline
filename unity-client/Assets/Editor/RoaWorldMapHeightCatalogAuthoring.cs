#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Saved-reference discovery and bounded, sequential height-index authoring. Never opens or saves a scene.</summary>
    public sealed class RoaWorldMapHeightCatalogAuthoring : IPreprocessBuildWithReport, IProcessSceneWithReport
    {
        const string SectorScript = "25893da305852ae4c90c81f11f7a80cf";
        const string ExteriorScript = "df74b9e128b6a89438b8f612a0596386";
        const string ReportFolder = "Logs/game-quality-goal/world-map-height-catalog";
        const string PublicationReceiptPath = "Assets/Art/Kromka/WorldMapHeightIndices/catalog-receipt.json";
        // Unity serializes these components as ordinary YAML documents. Unknown
        // or ambiguous references fail authoring instead of guessing a mesh name.
        static readonly Regex Documents = new Regex(@"^--- !u!(\d+) &(-?\d+)(?: stripped)?\r?$", RegexOptions.Multiline);
        static Job _job;

        public sealed class Source
        {
            public string Context, Guid, Path, Role, OwnerName;
            public long LocalId, ComponentId, GameObjectId;
        }
        public sealed class Discovery
        {
            public string ScenePath, SourceSceneFingerprint;
            public int SectorCount, ExteriorCount, NullCoverSlots;
            public Source[] Sources;
        }
        sealed class Group
        {
            public string Path, Guid, FileFingerprint, MetaFingerprint, DependencyHash;
            public Source[] Sources;
        }
        static void Need(bool valid, string message)
        { if (!valid) throw new InvalidOperationException(message); }
        static string Hash(byte[] bytes)
        { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static string FileHash(string path)
        { using var sha = SHA256.Create(); using var stream = File.OpenRead(RoaWorldMapBuildSceneProjection.AuthorityPath(path)); return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static string Scalar(string document, string field)
        {
            Match match = Regex.Match(document, @"^  " + Regex.Escape(field) + @":[ \t]*([^\r\n]*)", RegexOptions.Multiline);
            Need(match.Success, "Missing saved field: " + field);
            return match.Groups[1].Value.Trim();
        }
        static long ReferenceId(string value)
        {
            Match match = Regex.Match(value, @"^\{fileID:\s*(-?\d+)\}$");
            Need(match.Success, "Invalid saved object reference: " + value);
            return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        static Vector2 Vector(string value)
        {
            Match match = Regex.Match(value, @"^\{x:\s*([^,]+),\s*y:\s*([^}]+)\}$");
            Need(match.Success, "Invalid saved map rectangle: " + value);
            var vector = new Vector2(float.Parse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture),
                float.Parse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture));
            Need(RoaWorldMapMeshHeightIndex.Finite(vector.x) && RoaWorldMapMeshHeightIndex.Finite(vector.y), "Nonfinite saved map rectangle.");
            return vector;
        }
        static string Name(string value)
        {
            if (value.StartsWith("\"", StringComparison.Ordinal)) return JsonConvert.DeserializeObject<string>(value);
            Need(!value.StartsWith("'", StringComparison.Ordinal), "Unsupported quoted saved object name.");
            return value;
        }

        public static Discovery DiscoverSources()
        {
            byte[] bytes = File.ReadAllBytes(RoaWorldMapBuildSceneProjection.AuthorityPath(KromkaLocationSceneCatalog.WorldMapScenePath));
            return ParseSavedReferences(Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'), Hash(bytes), AssetDatabase.GUIDToAssetPath);
        }

        static Discovery ParseSavedReferences(string yaml, string fingerprint, Func<string, string> sourcePath)
        {
            MatchCollection documents = Documents.Matches(yaml);
            var names = new Dictionary<long, string>();
            var components = new List<(long id, string document, bool sector)>();
            for (int i = 0; i < documents.Count; i++)
            {
                Match header = documents[i];
                int start = header.Index + header.Length, end = i + 1 < documents.Count ? documents[i + 1].Index : yaml.Length;
                string kind = header.Groups[1].Value;
                if (kind != "1" && kind != "114") continue;
                string document = yaml.Substring(start, end - start);
                long id = long.Parse(header.Groups[2].Value, CultureInfo.InvariantCulture);
                if (kind == "1")
                {
                    // Unrelated stripped prefab objects have no local name.
                    // A height component pointing at one still fails below.
                    if (!Regex.IsMatch(document, @"^  m_Name:", RegexOptions.Multiline)) continue;
                    Need(!names.ContainsKey(id), "Duplicate saved GameObject fileID.");
                    names.Add(id, Name(Scalar(document, "m_Name")));
                    continue;
                }
                Match script = Regex.Match(document, @"^  m_Script:\s*\{fileID:\s*11500000,\s*guid:\s*([a-f0-9]{32}),\s*type:\s*3\}", RegexOptions.Multiline);
                if (script.Success && (script.Groups[1].Value == SectorScript || script.Groups[1].Value == ExteriorScript))
                    components.Add((id, document, script.Groups[1].Value == SectorScript));
            }
            var result = new Discovery { ScenePath = KromkaLocationSceneCatalog.WorldMapScenePath, SourceSceneFingerprint = fingerprint };
            var sources = new List<Source>(); var contexts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var component in components)
            {
                long ownerId = ReferenceId(Scalar(component.document, "m_GameObject"));
                Need(names.TryGetValue(ownerId, out string owner) && !string.IsNullOrEmpty(owner), "Height component has no unambiguous saved GameObject: " + component.id);
                Vector2 minimum = default, maximum = default;
                if (component.sector)
                {
                    result.SectorCount++;
                    minimum = Vector(Scalar(component.document, "MapMin")); maximum = Vector(Scalar(component.document, "MapMax"));
                    Need(maximum.x > minimum.x && maximum.y > minimum.y, "Invalid saved sector rectangle: " + owner);
                }
                else result.ExteriorCount++;
                void Add(string role, string reference, bool required)
                {
                    if (reference == "{fileID: 0}") { Need(!required, "Missing saved ground mesh: " + owner + "/" + role); return; }
                    Match match = Regex.Match(reference, @"^\{fileID:\s*(-?\d+),\s*guid:\s*([a-f0-9]{32}),\s*type:\s*2\}$");
                    Need(match.Success, "Unsupported saved height mesh reference: " + owner + "/" + role);
                    long localId = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    Need(localId != 0, "Zero saved height mesh fileID.");
                    string guid = match.Groups[2].Value, path = sourcePath(guid);
                    Need(!string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.Ordinal)
                        && !path.Contains("..") && !path.Contains('\\'), "Unresolved or unsafe saved height source: " + guid);
                    string context = component.sector ? RoaWorldMapHeightCatalog.SectorContext(owner, minimum, maximum, role)
                        : RoaWorldMapHeightCatalog.ExteriorContext(owner, role);
                    Need(contexts.Add(context), "Duplicate saved height context: " + context);
                    sources.Add(new Source { Context = context, Guid = guid, LocalId = localId, Path = path, Role = role,
                        OwnerName = owner, ComponentId = component.id, GameObjectId = ownerId });
                }
                Add(RoaWorldMapHeightCatalog.DesktopRole, Scalar(component.document, component.sector ? "DesktopGround" : "DesktopMesh"), true);
                Add(RoaWorldMapHeightCatalog.MobileRole, Scalar(component.document, component.sector ? "MobileGround" : "MobileMesh"), true);
                if (component.sector)
                {
                    string declaration = Scalar(component.document, "SurfaceCovers");
                    if (declaration == "[]") continue;
                    Need(declaration.Length == 0, "Unsupported saved cover array: " + owner);
                    Match array = Regex.Match(component.document, @"^  SurfaceCovers:[ \t]*\r?\n((?:  -[^\r\n]*\r?\n)*)", RegexOptions.Multiline);
                    Need(array.Success, "Invalid saved cover array: " + owner);
                    MatchCollection rows = Regex.Matches(array.Groups[1].Value, @"^  -\s*([^\r\n]+)", RegexOptions.Multiline);
                    for (int i = 0; i < rows.Count; i++)
                    {
                        string reference = rows[i].Groups[1].Value.Trim();
                        if (reference == "{fileID: 0}") result.NullCoverSlots++;
                        Add(RoaWorldMapHeightCatalog.CoverRole(i), reference, false);
                    }
                }
            }
            Need(result.SectorCount > 0 && result.ExteriorCount == 1 && sources.Count > 0, "Saved global map has incomplete sector/exterior coverage.");
            result.Sources = sources.OrderBy(source => source.Context, StringComparer.Ordinal).ToArray();
            return result;
        }

        public static Mesh LoadSourceMesh(Source source)
        {
            Need(source != null && AssetDatabase.GUIDToAssetPath(source.Guid) == source.Path, "Saved height source moved or lost its GUID.");
            var matches = AssetDatabase.LoadAllAssetsAtPath(source.Path).OfType<Mesh>().Where(mesh =>
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long id) && guid == source.Guid && id == source.LocalId).ToArray();
            Need(matches.Length == 1, "Saved height mesh localID is missing/ambiguous: " + source.Path + ":" + source.LocalId);
            Need(!EditorUtility.IsDirty(matches[0]), "Height source has unsaved in-memory geometry: " + source.Path + ":" + source.LocalId);
            return matches[0];
        }

        static Group[] Groups(Discovery discovery) => discovery.Sources.GroupBy(source => source.Guid, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => {
                Source[] sources = group.ToArray(); string path = sources[0].Path;
                Need(sources.All(source => source.Path == path) && File.Exists(path), "Height source asset is missing or ambiguous: " + path);
                return new Group { Guid = group.Key, Path = path, FileFingerprint = FileHash(path),
                    MetaFingerprint = FileHash(path + ".meta"), DependencyHash = AssetDatabase.GetAssetDependencyHash(path).ToString(), Sources = sources };
            }).ToArray();
        static string IndexPath(Source source) => RoaWorldMapHeightCatalog.IndexAssetFolder + source.Guid + "_" + source.LocalId.ToString(CultureInfo.InvariantCulture) + ".bytes";
        static void SourceUnchanged(Discovery discovery, IEnumerable<Group> groups)
        {
            Need(FileHash(discovery.ScenePath) == discovery.SourceSceneFingerprint, "Saved global-map YAML changed during height authoring/validation.");
            foreach (Group group in groups)
                Need(AssetDatabase.GUIDToAssetPath(group.Guid) == group.Path && FileHash(group.Path) == group.FileFingerprint
                    && FileHash(group.Path + ".meta") == group.MetaFingerprint
                    && AssetDatabase.GetAssetDependencyHash(group.Path).ToString() == group.DependencyHash,
                    "Saved height geometry asset changed during authoring/validation: " + group.Path);
        }
        public static string ProducerFingerprint()
        {
            // Algorithm changes invalidate prior bytes even when mesh layout and
            // format remain compatible. No source-code hashing runs in the player.
            string[] paths = { "Assets/Scripts/World/RoaWorldMapMeshHeightIndex.cs",
                "Assets/Scripts/World/RoaMeshSurfaceHeight.cs", "Assets/Editor/RoaWorldMapMeshHeightIndexBaker.cs",
                "Assets/Editor/RoaWorldMapHeightCatalogAuthoring.cs" };
            return Hash(Encoding.UTF8.GetBytes(string.Join("\n", paths.Select(path => path + ":" + FileHash(path)))));
        }
        static void SourceSceneSaved()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                Need(scene.path != KromkaLocationSceneCatalog.WorldMapScenePath || !scene.isDirty,
                    "The source global-map scene has unsaved changes; preserve/save them before publishing its saved height catalog.");
            }
        }
        static void CleanupWorkingAssets()
        {
            // No source asset is explicitly unloaded. Unity preserves all scene
            // and managed roots, including unrelated dirty user scenes.
            GC.Collect(); EditorUtility.UnloadUnusedAssetsImmediate();
        }
        static void WriteChanged(string path, byte[] bytes)
        {
            if (File.Exists(path) && new FileInfo(path).Length == bytes.LongLength && FileHash(path) == Hash(bytes)) return;
            Need(path.StartsWith(RoaWorldMapHeightCatalog.IndexAssetFolder, StringComparison.Ordinal)
                || path == RoaWorldMapHeightCatalog.CatalogAssetPath || path == PublicationReceiptPath,
                "Refusing a height output outside the owned generated paths.");
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            string stageFolder = "Library/WorldMapHeightCatalogStage"; Directory.CreateDirectory(stageFolder);
            string temporary = Path.Combine(stageFolder, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(temporary, bytes);
            bool retainFailedCandidate = false;
            try
            {
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            catch (IOException error)
            {
                int lastNativeError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                retainFailedCandidate = true; // Never discard the only generated candidate after a failed atomic publish.
                try { RecordPublicationFailure(path, temporary, bytes, error, lastNativeError); }
                catch (Exception diagnosticError) { Debug.LogWarning("Height publication diagnostics failed: " + diagnosticError); }
                throw; // Preserve the original failure; no retry, overwrite or freshness bypass.
            }
            finally { if (!retainFailedCandidate && File.Exists(temporary)) File.Delete(temporary); }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share,
            IntPtr security, uint creation, uint flags, IntPtr template);
        static JObject PublicationFileState(string path)
        {
            var row = new JObject { ["path"] = Path.GetFullPath(path) };
            try
            {
                row["exists"] = File.Exists(path);
                if (File.Exists(path)) { row["attributes"] = File.GetAttributes(path).ToString(); row["bytes"] = new FileInfo(path).Length; row["sha256"] = FileHash(path); }
            }
            catch (Exception error) { row["inspectionError"] = error.ToString(); }
            return row;
        }
        static void RecordPublicationFailure(string path, string temporary, byte[] bytes, IOException error, int lastNativeError)
        {
            // DELETE access is queried only. OPEN_EXISTING, no DELETE_ON_CLOSE and no delete/write call.
            var access = new JObject { ["attempted"] = false };
            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                try
                {
                    using var handle = CreateFileW(Path.GetFullPath(path), 0x00010000, 0x00000007, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    int code = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    access["attempted"] = true; access["granted"] = !handle.IsInvalid;
                    access["win32Error"] = handle.IsInvalid ? code : 0;
                }
                catch (Exception queryError) { access["queryError"] = queryError.ToString(); }
            }
            var receipt = new JObject { ["schema"] = "roa.heightAtomicPublicationFailure.v1", ["utc"] = DateTime.UtcNow.ToString("o"),
                ["error"] = error.ToString(), ["hresult"] = error.HResult, ["hresultHex"] = "0x" + error.HResult.ToString("X8"),
                ["lastNativeErrorSnapshotUnverified"] = lastNativeError, ["deleteAccess"] = access,
                ["target"] = PublicationFileState(path), ["retainedCandidate"] = PublicationFileState(temporary),
                ["intendedBytes"] = bytes.LongLength, ["intendedSHA256"] = Hash(bytes),
                ["candidateIsNotPublishedOrReusableWithoutNormalGates"] = true, ["atomicReplacementRetried"] = false };
            string name = "publish-failure-" + Path.GetFileNameWithoutExtension(temporary);
            WriteReport(name, receipt);
            Debug.LogError("Height atomic publication failed; preserved candidate path: " + temporary + "; diagnostic: " + ReportFolder + "/" + name + ".json");
        }
        static void EnsureFolder(string path)
        {
            string parent = "Assets";
            foreach (string part in path.Split('/').Skip(1))
            {
                string child = parent + "/" + part;
                if (!AssetDatabase.IsValidFolder(child))
                {
                    if (Directory.Exists(child)) AssetDatabase.ImportAsset(child, ImportAssetOptions.ForceSynchronousImport);
                    else Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, part)), "Could not create generated height folder: " + child);
                    Need(AssetDatabase.IsValidFolder(child), "Generated height folder import failed: " + child);
                }
                parent = child;
            }
        }

        static IEnumerable<RoaWorldMapHeightCatalog.Entry> BakeGroup(Group group, bool allowReuse, ref int baked, ref int reused)
        {
            var result = new List<RoaWorldMapHeightCatalog.Entry>();
            foreach (var pair in group.Sources.GroupBy(source => source.LocalId).OrderBy(pair => pair.Key))
            {
                Source source = pair.First(); Mesh mesh = LoadSourceMesh(source);
                string path = IndexPath(source), fingerprint = RoaWorldMapMeshHeightIndexBaker.GeometryFingerprint(mesh);
                TextAsset asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                bool current = false;
                if (allowReuse && asset != null)
                {
                    try { RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, asset, fingerprint); current = true; }
                    catch (InvalidOperationException) { }
                }
                if (current) reused++;
                else
                {
                    var bake = RoaWorldMapMeshHeightIndexBaker.Bake(mesh);
                    Need(bake.GeometryFingerprint == fingerprint, "Source height geometry changed while baking: " + source.Path);
                    // Dispose all shared height readers before reimporting one
                    // of their borrowed TextAsset native buffers in the Editor.
                    RoaWorldMapHeightCache.Clear();
                    WriteChanged(path, bake.Bytes);
                    asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                    Need(asset != null, "Failed to import generated height index: " + path);
                    RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, asset, fingerprint); baked++;
                }
                long bytes = asset.GetData<byte>().Length;
                foreach (Source context in pair)
                    result.Add(RoaWorldMapHeightCatalog.DescribeEntry(mesh, context.Context, context.Guid, context.LocalId, context.Path,
                        fingerprint, RoaWorldMapHeightCatalog.IndexResourceKey(context.Guid, context.LocalId), bytes));
            }
            return result;
        }

        static void Coverage(Discovery discovery, RoaWorldMapHeightCatalog.Document document)
        {
            RoaWorldMapHeightCatalog.Validate(document);
            Need(document.ProducerFingerprint == ProducerFingerprint(), "Height index producer changed; regenerate the catalog and index bytes.");
            Need(document.ScenePath == discovery.ScenePath && document.SourceSceneFingerprint == discovery.SourceSceneFingerprint,
                "Published height catalog was generated from a different saved global-map YAML.");
            Need(document.Entries.Length == discovery.Sources.Length, "Published height catalog does not cover exactly the current saved references.");
            var entries = document.Entries.ToDictionary(entry => entry.Context, StringComparer.Ordinal);
            foreach (Source source in discovery.Sources)
                Need(entries.TryGetValue(source.Context, out var entry) && entry.SourceGuid == source.Guid && entry.SourceLocalId == source.LocalId
                    && entry.SourcePath == source.Path, "Published height context has a different original source: " + source.Context);
        }
        static void ValidateGroup(Group group, IDictionary<string, RoaWorldMapHeightCatalog.Entry> entries)
        {
            foreach (var pair in group.Sources.GroupBy(source => source.LocalId))
            {
                Source source = pair.First(); Mesh mesh = LoadSourceMesh(source);
                TextAsset asset = AssetDatabase.LoadAssetAtPath<TextAsset>(IndexPath(source));
                Need(asset != null, "Published height index is missing: " + IndexPath(source));
                RoaWorldMapHeightCatalog.Entry entry = entries[source.Context];
                Need(asset.GetData<byte>().Length == entry.IndexBytes, "Published height index byte count changed: " + source.Context);
                RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, asset, entry.GeometryFingerprint);
                foreach (Source context in pair)
                {
                    var expected = RoaWorldMapHeightCatalog.DescribeEntry(mesh, context.Context, context.Guid, context.LocalId, context.Path,
                        entry.GeometryFingerprint, RoaWorldMapHeightCatalog.IndexResourceKey(context.Guid, context.LocalId), entry.IndexBytes);
                    Need(JsonUtility.ToJson(expected) == JsonUtility.ToJson(entries[context.Context]), "Published height metadata differs from actual saved mesh: " + context.Context);
                }
            }
        }

        [MenuItem("Realm of Ashes/Check world map height catalog sources")]
        public static void CheckSources()
        {
            VerifyDiscoveryBehavior();
            Discovery discovery = DiscoverSources();
            var report = new JObject { ["status"] = "PASS_SAVED_REFERENCE_DISCOVERY", ["scene"] = discovery.ScenePath,
                ["sourceSceneSHA256"] = discovery.SourceSceneFingerprint, ["sectors"] = discovery.SectorCount,
                ["exteriors"] = discovery.ExteriorCount, ["contexts"] = discovery.Sources.Length,
                ["uniqueSourceAssets"] = discovery.Sources.Select(source => source.Guid).Distinct().Count(),
                ["uniqueMeshPairs"] = discovery.Sources.Select(source => source.Guid + ":" + source.LocalId).Distinct().Count(),
                ["nullCoverSlots"] = discovery.NullCoverSlots, ["sourceMeshAssetsLoaded"] = 0, ["scenesOpenedOrSaved"] = 0,
                ["parserBehaviorFixtures"] = "PASS: quoted owner, out-of-order documents, exact signed localIDs, null cover slot numbering; duplicate contexts/missing grounds rejected",
                ["memoryPlan"] = "Sequential source-asset groups; one mesh bake at a time; native mesh leases disposed by baker; only compact metadata retained. Editor unused-asset/managed cleanup between groups; no explicit unload of shared source assets.",
                ["sources"] = JArray.FromObject(discovery.Sources) };
            WriteReport("sources", report);
            Debug.Log("[WORLD MAP HEIGHT CATALOG] Saved reference discovery PASS: " + discovery.Sources.Length + " contexts; no scene or mesh load.");
        }

        static void VerifyDiscoveryBehavior()
        {
            const string guid = "11111111111111111111111111111111";
            string Ref(long id) => "{fileID: " + id.ToString(CultureInfo.InvariantCulture) + ", guid: " + guid + ", type: 2}";
            string sector = "--- !u!114 &101\nMonoBehaviour:\n  m_GameObject: {fileID: 1}\n  m_Script: {fileID: 11500000, guid: " + SectorScript + ", type: 3}\n"
                + "  MapMin: {x: 20.5, y: -4}\n  MapMax: {x: 40.5, y: 16}\n  DesktopGround: " + Ref(-11) + "\n  MobileGround: " + Ref(12)
                + "\n  SurfaceCovers:\n  - {fileID: 0}\n  - " + Ref(13) + "\n";
            string yaml = sector + "--- !u!1 &1\nGameObject:\n  m_Name: \"Проверка: сектор\"\n"
                + "--- !u!114 &102\nMonoBehaviour:\n  m_GameObject: {fileID: 2}\n  m_Script: {fileID: 11500000, guid: " + ExteriorScript + ", type: 3}\n"
                + "  DesktopMesh: " + Ref(21) + "\n  MobileMesh: " + Ref(22) + "\n--- !u!1 &2\nGameObject:\n  m_Name: Exterior\n";
            var parsed = ParseSavedReferences(yaml, new string('a', 64), _ => "Assets/Synthetic.asset");
            Need(parsed.SectorCount == 1 && parsed.ExteriorCount == 1 && parsed.NullCoverSlots == 1 && parsed.Sources.Length == 5,
                "Saved-reference parser lost a source or null cover slot.");
            Need(parsed.Sources.Single(source => source.Role == "cover:1").LocalId == 13
                && parsed.Sources.Any(source => source.LocalId == -11 && source.OwnerName == "Проверка: сектор")
                && parsed.Sources.All(source => source.Guid == guid), "Saved-reference parser changed signed mesh identity or owner context.");
            void Reject(string input)
            {
                bool rejected = false;
                try { ParseSavedReferences(input, new string('a', 64), _ => "Assets/Synthetic.asset"); }
                catch (InvalidOperationException) { rejected = true; }
                Need(rejected, "Ambiguous or missing saved height binding was accepted.");
            }
            Reject(yaml + sector.Replace("&101", "&103"));
            Reject(yaml.Replace("  DesktopGround: " + Ref(-11), "  DesktopGround: {fileID: 0}"));
        }

        [MenuItem("Realm of Ashes/Bake world map height catalog (sequential)")]
        public static void BakeSequential()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !BuildPipeline.isBuildingPlayer, "Height authoring requires Edit mode outside a player build.");
            Need(_job == null, "A world-map height catalog bake is already running.");
            SourceSceneSaved();
            var discovery = DiscoverSources();
            _job = new Job(discovery, Groups(discovery));
            EditorApplication.update += _job.Tick;
            AssemblyReloadEvents.beforeAssemblyReload += CancelJob;
            EditorApplication.quitting += CancelJob;
            Debug.Log("[WORLD MAP HEIGHT CATALOG] Sequential bake started; completion is reported in " + ReportFolder + "/bake.json");
        }
        static void CancelJob() { _job?.Finish("CANCELLED", "Editor reload/quit cancelled catalog publication."); }
        sealed class Job
        {
            readonly Discovery _discovery; readonly Group[] _groups;
            readonly string _producerFingerprint;
            readonly bool _allowReuse;
            readonly List<RoaWorldMapHeightCatalog.Entry> _entries = new List<RoaWorldMapHeightCatalog.Entry>();
            readonly JObject _report;
            int _at, _baked, _reused; bool _validation, _finished;
            Dictionary<string, RoaWorldMapHeightCatalog.Entry> _byContext;
            public Job(Discovery discovery, Group[] groups)
            {
                _discovery = discovery; _groups = groups;
                _producerFingerprint = ProducerFingerprint();
                if (File.Exists(RoaWorldMapHeightCatalog.CatalogAssetPath))
                {
                    try { _allowReuse = RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath)).ProducerFingerprint == _producerFingerprint; }
                    catch (Exception) { _allowReuse = false; }
                }
                _report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                    ["sourceSceneSHA256"] = discovery.SourceSceneFingerprint, ["sourceAssets"] = groups.Length,
                    ["contexts"] = discovery.Sources.Length, ["scenesOpenedOrSaved"] = 0, ["sourceAssetsWritten"] = 0,
                    ["catalogPublished"] = false, ["producerFingerprint"] = _producerFingerprint, ["priorProducerAllowsReuse"] = _allowReuse };
                WriteReport("bake", _report);
            }
            public void Tick()
            {
                if (_finished) return;
                try
                {
                    Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Entering Play mode cancelled height authoring.");
                    if (_at < _groups.Length)
                    {
                        Group group = _groups[_at];
                        if (EditorUtility.DisplayCancelableProgressBar("World-map height catalog", (_validation ? "Validate " : "Bake ") + group.Path,
                            (_at + (_validation ? _groups.Length : 0)) / (float)(_groups.Length * 2)))
                        { Finish("CANCELLED", "User cancelled before catalog publication."); return; }
                        Need(FileHash(group.Path) == group.FileFingerprint, "Source asset changed during the job: " + group.Path);
                        if (_validation) ValidateGroup(group, _byContext);
                        else _entries.AddRange(BakeGroup(group, _allowReuse, ref _baked, ref _reused));
                        _at++; CleanupWorkingAssets();
                        _report["phase"] = _validation ? "validate" : "bake"; _report["completedSourceAssetsInPhase"] = _at;
                        _report["bakedMeshPairs"] = _baked; _report["reusedMeshPairs"] = _reused; WriteReport("bake", _report);
                        return;
                    }
                    var document = new RoaWorldMapHeightCatalog.Document { ScenePath = _discovery.ScenePath,
                        SourceSceneFingerprint = _discovery.SourceSceneFingerprint, ProducerFingerprint = _producerFingerprint, Entries = _entries.ToArray() };
                    Coverage(_discovery, document);
                    if (!_validation)
                    {
                        SourceUnchanged(_discovery, _groups);
                        _byContext = _entries.ToDictionary(entry => entry.Context, StringComparer.Ordinal);
                        _validation = true; _at = 0; return;
                    }
                    SourceSceneSaved(); SourceUnchanged(_discovery, _groups);
                    string json = RoaWorldMapHeightCatalog.Serialize(document);
                    WriteChanged(RoaWorldMapHeightCatalog.CatalogAssetPath, new UTF8Encoding(false).GetBytes(json));
                    WritePublicationReceipt(document);
                    ValidateOutputReceipt(document);
                    RoaWorldMapHeightCatalog.Reload();
                    _report["catalogPublished"] = true; _report["catalogSHA256"] = FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath);
                    _report["fullGeometryAndPayloadGate"] = true; Finish("PASS_PUBLISHED", null);
                }
                catch (Exception error) { Finish("FAIL", error.ToString()); Debug.LogException(error); }
            }
            public void Finish(string status, string error)
            {
                if (_finished) return; _finished = true;
                EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= CancelJob; EditorApplication.quitting -= CancelJob;
                EditorUtility.ClearProgressBar();
                _report["status"] = status; _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                if (error != null) _report["error"] = error;
                _job = null; WriteReport("bake", _report);
                Debug.Log("[WORLD MAP HEIGHT CATALOG] " + status);
            }
        }

        [MenuItem("Realm of Ashes/Check published world map height catalog")]
        public static void CheckPublished()
        {
            ValidatePublished();
            Debug.Log("[WORLD MAP HEIGHT CATALOG] Published catalog, original sources and full geometry/payload gates PASS.");
        }
        public static void ValidatePublished()
        {
            Need(_job == null, "Cannot validate/build while the world-map height catalog is being authored.");
            SourceSceneSaved();
            Discovery discovery = DiscoverSources(); Group[] groups = Groups(discovery);
            Need(File.Exists(RoaWorldMapHeightCatalog.CatalogAssetPath), "World-map height catalog is missing; run the explicit sequential bake menu.");
            var document = RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
            Coverage(discovery, document);
            var entries = document.Entries.ToDictionary(entry => entry.Context, StringComparer.Ordinal);
            foreach (Group group in groups) { ValidateGroup(group, entries); CleanupWorkingAssets(); }
            SourceUnchanged(discovery, groups);
            ValidateOutputReceipt(document);
            WriteReport("validation", new JObject { ["status"] = "PASS", ["sourceSceneSHA256"] = discovery.SourceSceneFingerprint,
                ["catalogSHA256"] = FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath), ["sourceAssets"] = groups.Length,
                ["contexts"] = discovery.Sources.Length, ["fullGeometryAndPayloadGate"] = true,
                ["scenesOpenedOrSaved"] = 0, ["sourceAssetsWritten"] = 0 });
        }
        /// <summary>Fast Play freshness: saved references and import dependencies, without loading all 412 source meshes.</summary>
        public static void ValidatePlayInputs()
        {
            Need(_job == null, "Cannot enter Play during world-map height authoring."); SourceSceneSaved();
            Discovery discovery = DiscoverSources();
            Need(File.Exists(RoaWorldMapHeightCatalog.CatalogAssetPath), "World-map height catalog is missing; bake it before Play.");
            var document = RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath)); Coverage(discovery, document);
            ValidateOutputReceipt(document);
            foreach (var group in document.Entries.GroupBy(entry => entry.SourcePath))
            {
                string dependency = AssetDatabase.GetAssetDependencyHash(group.Key).ToString();
                Need(group.All(entry => entry.SourceDependencyHash == dependency
                    && AssetDatabase.GUIDToAssetPath(entry.SourceGuid) == entry.SourcePath), "Saved height source/import settings changed: " + group.Key);
            }
        }
        static string OutputPath(RoaWorldMapHeightCatalog.Entry entry) => RoaWorldMapHeightCatalog.IndexAssetFolder
            + entry.SourceGuid + "_" + entry.SourceLocalId.ToString(CultureInfo.InvariantCulture) + ".bytes";
        static JObject OutputState(RoaWorldMapHeightCatalog.Entry entry)
        {
            string path = OutputPath(entry);
            Need(File.Exists(path) && new FileInfo(path).Length == entry.IndexBytes, "Missing or truncated published height index: " + path);
            return new JObject { ["path"] = path, ["bytes"] = entry.IndexBytes,
                ["guid"] = AssetDatabase.AssetPathToGUID(path), ["dependencyHash"] = AssetDatabase.GetAssetDependencyHash(path).ToString() };
        }
        static void WritePublicationReceipt(RoaWorldMapHeightCatalog.Document document)
        {
            var outputs = new JArray(document.Entries.GroupBy(entry => entry.ResourceKey).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => OutputState(group.First())));
            var receipt = new JObject { ["schema"] = "roa.worldMapHeightPublication.v1", ["producerFingerprint"] = document.ProducerFingerprint,
                ["catalogSHA256"] = FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath), ["outputs"] = outputs };
            WriteChanged(PublicationReceiptPath, Encoding.UTF8.GetBytes(receipt.ToString(Formatting.Indented) + "\n"));
        }
        static void ValidateOutputReceipt(RoaWorldMapHeightCatalog.Document document)
        {
            Need(File.Exists(PublicationReceiptPath) && new FileInfo(PublicationReceiptPath).Length < 1024 * 1024, "Missing or oversized height output receipt.");
            var receipt = JObject.Parse(File.ReadAllText(PublicationReceiptPath));
            Need((string)receipt["schema"] == "roa.worldMapHeightPublication.v1"
                && (string)receipt["producerFingerprint"] == document.ProducerFingerprint
                && (string)receipt["catalogSHA256"] == FileHash(RoaWorldMapHeightCatalog.CatalogAssetPath), "Height output receipt belongs to another publication.");
            var expected = new JArray(document.Entries.GroupBy(entry => entry.ResourceKey).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => OutputState(group.First())));
            Need(JToken.DeepEquals(receipt["outputs"], expected), "Height output bytes/import identity changed since full bake validation.");
        }
        [MenuItem("Realm of Ashes/Check world map height authoring rejection guards")]
        public static void CheckAuthoringGuards()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && _job == null, "Height guard audit requires idle Edit mode.");
            string folder = "Assets/Editor/HeightAudit_" + Guid.NewGuid().ToString("N");
            string absolute = Path.GetFullPath(folder);
            Need(absolute.StartsWith(Path.GetFullPath("Assets/Editor") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Unsafe fixture path.");
            var report = new JObject { ["status"] = "RUNNING", ["tests"] = new JArray(), ["fixtureOnly"] = true };
            Mesh mesh = null; TextAsset index = null;
            void Reject(Action action, string name)
            {
                bool rejected = false;
                try { action(); } catch (InvalidOperationException) { rejected = true; }
                Need(rejected, "Height freshness guard accepted " + name); ((JArray)report["tests"]).Add(name);
            }
            try
            {
                EnsureFolder(folder);
                string path = folder + "/Source.asset";
                mesh = new Mesh { name = "Height freshness fixture", vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 1, 0),
                    new Vector3(1, 0, 1), new Vector3(0, 0, 1), new Vector3(.5f, .1f, .5f) },
                    triangles = new[] { 0, 4, 1, 1, 4, 2, 2, 4, 3, 3, 4, 0 } };
                mesh.RecalculateBounds(); AssetDatabase.CreateAsset(mesh, path);
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long id), "Fixture identity missing.");
                var source = new Source { Guid = guid, Path = path, LocalId = id, Context = "fixture" };
                Need(LoadSourceMesh(source) == mesh, "Saved fixture did not resolve.");
                EditorUtility.SetDirty(mesh);
                Reject(() => LoadSourceMesh(source), "dirty saved mesh rejected");
                AssetDatabase.SaveAssetIfDirty(mesh);
                var discovery = new Discovery { ScenePath = KromkaLocationSceneCatalog.WorldMapScenePath,
                    SourceSceneFingerprint = FileHash(KromkaLocationSceneCatalog.WorldMapScenePath), Sources = new[] { source } };
                Group[] groups = Groups(discovery); SourceUnchanged(discovery, groups);
                byte[] meta = File.ReadAllBytes(path + ".meta");
                try
                {
                    File.AppendAllText(path + ".meta", "\n# isolated height import mutation\n");
                    Reject(() => SourceUnchanged(discovery, groups), "import metadata changed between phases rejected");
                }
                finally { File.WriteAllBytes(path + ".meta", meta); }
                SourceUnchanged(discovery, groups);
                var baked = RoaWorldMapMeshHeightIndexBaker.Bake(mesh);
                index = new TextAsset(new ReadOnlySpan<byte>(baked.Bytes)) { hideFlags = HideFlags.DontSave };
                Vector3[] vertices = mesh.vertices; vertices[4].y = .2f; mesh.vertices = vertices;
                Reject(() => RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, index, baked.GeometryFingerprint), "same bounds and counts with changed interior vertex rejected");
                vertices[4].y = .1f; mesh.vertices = vertices;
                int[] triangles = mesh.triangles; int swap = triangles[0]; triangles[0] = triangles[1]; triangles[1] = swap; mesh.triangles = triangles;
                Reject(() => RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(mesh, index, baked.GeometryFingerprint), "same counts with reordered triangle indices rejected");
                Need(File.Exists(RoaWorldMapHeightCatalog.CatalogAssetPath), "Publish the catalog before coverage rejection cases.");
                Discovery actual = DiscoverSources(); string json = File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath);
                var changed = RoaWorldMapHeightCatalog.Parse(json); Coverage(actual, changed);
                changed.ProducerFingerprint = new string('f', 64);
                Reject(() => Coverage(actual, changed), "producer algorithm fingerprint changed rejected");
                changed = RoaWorldMapHeightCatalog.Parse(json); changed.Entries = changed.Entries.Skip(1).ToArray();
                Reject(() => Coverage(actual, changed), "missing saved context rejected");
                changed = RoaWorldMapHeightCatalog.Parse(json);
                var cover = changed.Entries.First(entry => entry.Context.EndsWith("/cover:0", StringComparison.Ordinal));
                cover.SourceLocalId++;
                cover.ResourceKey = RoaWorldMapHeightCatalog.IndexResourceKey(cover.SourceGuid, cover.SourceLocalId);
                RoaWorldMapHeightCatalog.Validate(changed);
                Reject(() => Coverage(actual, changed), "replaced cover identity rejected");
                Reject(() => OutputState(new RoaWorldMapHeightCatalog.Entry { SourceGuid = guid, SourceLocalId = id, IndexBytes = 40 }),
                    "missing index output rejected");
                report["status"] = "PASS";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); throw; }
            finally
            {
                if (index != null) UnityEngine.Object.DestroyImmediate(index);
                // The only recursive removal is this newly created, boundary-checked fixture directory.
                bool removed = !AssetDatabase.IsValidFolder(folder) || AssetDatabase.DeleteAsset(folder);
                report["fixtureRemoved"] = removed; report["leasesAfter"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
                if (!removed || RoaWorldMapMeshHeightIndex.LiveGeometryLeases != 0) report["status"] = "FAIL_CLEANUP";
                WriteReport("authoring-rejection-guards", report);
            }
        }
        public int callbackOrder => 90;
        public void OnPreprocessBuild(BuildReport report)
        {
            if (report == null) return;
            try { ValidatePublished(); }
            catch (Exception error) { throw new BuildFailedException("World-map height publication gate: " + error.Message); }
        }
        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (!BuildPipeline.isBuildingPlayer || report == null || scene.path != KromkaLocationSceneCatalog.WorldMapScenePath) return;
            var discovery = DiscoverSources();
            var document = RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
            Coverage(discovery, document);
            var entries = document.Entries.ToDictionary(entry => entry.Context, StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var omittedDesktop = RoaWorldMapBuildSceneProjection.OmittedDesktopContexts(scene, discovery);
            void Pair(string context, Mesh mesh)
            {
                Need(mesh != null && seen.Add(context), "Build scene has a missing/duplicate height binding: " + context);
                Need(entries.TryGetValue(context, out var entry), "Build scene has an unpublished height context: " + context);
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long id)
                    && guid == entry.SourceGuid && id == entry.SourceLocalId && AssetDatabase.GetAssetPath(mesh) == entry.SourcePath,
                    "Build scene changed an original saved height reference: " + context);
            }
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (var sector in root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))
                {
                    if (omittedDesktop.Count == 0)
                        Pair(RoaWorldMapHeightCatalog.SectorContext(sector.name, sector.MapMin, sector.MapMax, RoaWorldMapHeightCatalog.DesktopRole), sector.DesktopGround);
                    else Need(sector.DesktopDetail == null && sector.DesktopGround == null,
                        "Preopen projection retained an unexpected desktop sector binding: " + sector.name);
                    Pair(RoaWorldMapHeightCatalog.SectorContext(sector.name, sector.MapMin, sector.MapMax, RoaWorldMapHeightCatalog.MobileRole), sector.MobileGround);
                    if (sector.SurfaceCovers != null) for (int i = 0; i < sector.SurfaceCovers.Length; i++)
                        if (sector.SurfaceCovers[i] != null) Pair(RoaWorldMapHeightCatalog.SectorContext(sector.name, sector.MapMin, sector.MapMax, RoaWorldMapHeightCatalog.CoverRole(i)), sector.SurfaceCovers[i]);
                }
                foreach (var exterior in root.GetComponentsInChildren<RoaWorldExteriorSurface>(true))
                {
                    if (omittedDesktop.Count == 0)
                        Pair(RoaWorldMapHeightCatalog.ExteriorContext(exterior.name, RoaWorldMapHeightCatalog.DesktopRole), exterior.DesktopMesh);
                    else Need(exterior.DesktopDetail == null && exterior.DesktopMesh == null,
                        "Preopen projection retained an unexpected desktop exterior binding.");
                    Pair(RoaWorldMapHeightCatalog.ExteriorContext(exterior.name, RoaWorldMapHeightCatalog.MobileRole), exterior.MobileMesh);
                }
            }
            Need(seen.Count + omittedDesktop.Count == entries.Count
                && entries.Keys.All(context => seen.Contains(context) ^ omittedDesktop.Contains(context)),
                "Build scene no longer maps every published original height binding.");
            if (omittedDesktop.Count != 0)
                Debug.Log("[WORLD MAP PREOPEN HEIGHT] Original412 = live" + seen.Count + " + exactDesktop" + omittedDesktop.Count + ".");
        }
        static void WriteReport(string name, JObject report)
        {
            Directory.CreateDirectory(ReportFolder);
            File.WriteAllText(Path.Combine(ReportFolder, name + ".json"), report.ToString(Formatting.Indented));
        }
    }
}
#endif
