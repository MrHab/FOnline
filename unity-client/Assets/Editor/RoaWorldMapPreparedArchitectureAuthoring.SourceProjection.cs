#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        // Opt-in geometry authoring only. No production or legacy caller selects this path.
        public static void BeginTwoHeavyExactNearFromProjectedSource() => Begin(false, null, null, true, 0, null, true, true);

        // Hash-bound coverage is checked against EVERY saved mobile/non-desktop MR,
        // rather than accepting a self-consistent caller-supplied source count.
        public static int ValidateSavedSourceCoverage(JObject coverage)
        {
            byte[] bytes = File.ReadAllBytes(RoaWorldMapBuildSceneProjection.AuthorityPath(KromkaLocationSceneCatalog.WorldMapScenePath));
            string sha = RoaWorldMapPreparedFarNear.SHA(bytes);
            Need((string)coverage?["sceneSHA256"] == sha, "saved source coverage scene hash changed");
            return Job.ValidateSavedSourceCoverage(new UTF8Encoding(false, true).GetString(bytes), sha, coverage);
        }

        sealed partial class Job
        {
            static string[] InventoryVectorLexemes(string raw, string field, int count)
            {
                var pattern = @"^\{" + string.Join(", ", "xyzw".Take(count).Select(c => c + @": ([^,}]+)")) + @"\}$";
                var match = Regex.Match(ProjectionScalar(raw, field), pattern);
                Need(match.Success, "unknown saved inventory vector: " + field);
                var values = Enumerable.Range(1, count).Select(i => match.Groups[i].Value).ToArray();
                foreach (string value in values) ProjectionFloat(value);
                return values;
            }
            public static int ValidateSavedSourceCoverage(string sourceYaml, string sourceSHA, JObject coverage)
                => ValidateSavedSourceInventory(sourceYaml, sourceSHA, coverage, null, null);

            public static int ValidateFullSourceInventory(JObject original, JObject coverage, JObject input)
            {
                byte[] bytes = File.ReadAllBytes(KromkaLocationSceneCatalog.WorldMapScenePath);
                string sha = RoaWorldMapPreparedFarNear.SHA(bytes);
                Need(Path.GetFullPath((string)input["sceneAuthority"]["path"]) == Path.GetFullPath(KromkaLocationSceneCatalog.WorldMapScenePath)
                    && (string)input["sceneAuthority"]["sha256"] == sha, "inventory does not bind the current canonical saved scene");
                return ValidateSavedSourceInventory(new UTF8Encoding(false, true).GetString(bytes), sha, coverage, original, input);
            }
            static int ValidateSavedSourceInventory(string sourceYaml, string sourceSHA, JObject coverage, JObject original, JObject input)
            {
                Need(coverage != null && (string)coverage["sceneSHA256"] == sourceSHA
                    && coverage["renderers"] is JArray && coverage["zones"] is JArray
                    && coverage["outsideZoneRendererIds"] is JArray && coverage["blockers"] is JArray && !coverage["blockers"].Any(),
                    "saved source coverage is absent, stale or blocked");
                // Historical coverage normalizes CRLF and retains the newline
                // after each YAML header. Preserve that exact document contract.
                string yaml = sourceYaml.TrimStart('\ufeff').Replace("\r\n", "\n");
                var headers = ProjectionHeaders.Matches(yaml);
                Need(headers.Count > 0 && headers.Count <= 200000, "empty/unbounded saved inventory documents");
                var docs = new Dictionary<long, ProjectionDoc>();
                for (int i = 0; i < headers.Count; i++)
                {
                    var h = headers[i]; long id = long.Parse(h.Groups[2].Value, CultureInfo.InvariantCulture);
                    int start = h.Index + h.Length, end = i + 1 == headers.Count ? yaml.Length : headers[i + 1].Index;
                    Need(!docs.ContainsKey(id), "duplicate saved inventory document ID");
                    docs.Add(id, new ProjectionDoc { Id = id, Type = int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture),
                        Stripped = h.Groups[3].Success, Raw = yaml.Substring(start, end - start) });
                }
                ProjectionDoc Doc(long id, int type)
                { Need(docs.TryGetValue(id, out var d) && d.Type == type && !d.Stripped, "missing/foreign saved inventory document " + id); return d; }
                var nodes = new Dictionary<long, ProjectionNode>(); var transforms = new Dictionary<long, ProjectionNode>();
                foreach (var d in docs.Values.Where(d => d.Type == 4 && !d.Stripped))
                {
                    long go = ProjectionRef(ProjectionScalar(d.Raw, "m_GameObject")); var gd = Doc(go, 1);
                    var node = new ProjectionNode { Go = go, Transform = d.Id, Father = ProjectionRef(ProjectionScalar(d.Raw, "m_Father")),
                        Name = ProjectionName(gd.Raw), Components = ProjectionArray(gd.Raw, "m_Component", true), TransformDoc = d, GameObjectDoc = gd };
                    Need(!nodes.ContainsKey(go), "duplicate saved inventory Transform owner"); nodes.Add(go, node); transforms.Add(d.Id, node);
                }
                const string mapScript = "62c91fe3f0d74f2ca1ec1b4bf7de9cf4", sectorScript = "25893da305852ae4c90c81f11f7a80cf", exteriorScript = "df74b9e128b6a89438b8f612a0596386";
                var maps = docs.Values.Where(d => d.Type == 114 && d.Raw.Contains("guid: " + mapScript)).ToArray();
                Need(maps.Length == 1, "ambiguous canonical map inventory owner"); var mapDoc = Doc(maps[0].Id, 114);
                var map = nodes[ProjectionRef(ProjectionScalar(mapDoc.Raw, "m_GameObject"))];
                Need(map.Father == 0 && map.Transform == 1982829277 && map.Components.Contains(mapDoc.Id), "canonical saved map root changed");
                ProjectionNode[] Chain(ProjectionNode leaf)
                {
                    var chain = new List<ProjectionNode>(); var seen = new HashSet<long>(); var at = leaf;
                    while (true)
                    {
                        Need(chain.Count < 64 && seen.Add(at.Transform), "cyclic/unbounded saved inventory ancestry"); chain.Add(at);
                        if (at == map) return chain.ToArray();
                        if (at.Father == 0) return Array.Empty<ProjectionNode>();
                        Need(transforms.TryGetValue(at.Father, out at), "unknown saved inventory parent");
                    }
                }
                long[] ownerIds = ProjectionArray(mapDoc.Raw, "_sectorAppearances");
                Need(ownerIds.Length == 197, "complete canonical 197 owner membership required");
                var owners = new Dictionary<long, string>(); var desktop = new HashSet<long>();
                var zoneRows = ((JArray)coverage["zones"]).OfType<JObject>().ToArray();
                Need(zoneRows.Length == 197 && coverage["zones"].Count() == 197 && zoneRows.Select(z => (string)z["id"]).Distinct(StringComparer.Ordinal).Count() == 197, "canonical coverage sector set differs");
                foreach (long id in ownerIds)
                {
                    var d = Doc(id, 114); long go = ProjectionRef(ProjectionScalar(d.Raw, "m_GameObject")); var node = nodes[go];
                    Need(d.Raw.Contains("guid: " + sectorScript) && node.Components.Contains(id) && Chain(node).Length > 1
                        && Regex.IsMatch(node.Name, @"^z_\d\d_\d\d_LocalAppearance$"), "foreign saved canonical sector owner");
                    string zone = node.Name.Substring(0, node.Name.Length - "_LocalAppearance".Length);
                    Need(!owners.ContainsKey(go) && !owners.Values.Contains(zone), "duplicate saved sector owner"); owners.Add(go, zone);
                    desktop.Add(ProjectionRef(ProjectionScalar(d.Raw, "DesktopDetail")));
                    var matches = zoneRows.Where(z => (string)z["id"] == zone).ToArray();
                    Need(matches.Length == 1 && (string)matches[0]["componentId"] == id.ToString(CultureInfo.InvariantCulture)
                        && (string)matches[0]["gameObjectId"] == go.ToString(CultureInfo.InvariantCulture), "coverage sector owner identity differs");
                    foreach (string field in new[] { "MapMin", "MapMax" })
                        Need(((JArray)matches[0][field]).Values<double>().SequenceEqual(InventoryVectorLexemes(d.Raw, field, 2).Select(v => double.Parse(v, CultureInfo.InvariantCulture))), "saved sector bounds differ");
                }
                foreach (var d in docs.Values.Where(d => d.Type == 114 && d.Raw.Contains("guid: " + exteriorScript)))
                    desktop.Add(ProjectionRef(ProjectionScalar(d.Raw, "DesktopDetail")));
                var coveredRows = ((JArray)coverage["renderers"]).OfType<JObject>().ToArray();
                Need(coveredRows.Length > 0 && coveredRows.Length <= 65536 && coveredRows.Length == coverage["renderers"].Count(), "empty/unbounded saved source domain");
                Need(coveredRows.Select(r => (string)r["rendererId"]).Distinct(StringComparer.Ordinal).Count() == coveredRows.Length, "duplicate coverage renderer");
                var claimed = coveredRows.ToDictionary(r => (string)r["rendererId"], StringComparer.Ordinal);
                Need(claimed.Count == coveredRows.Length, "duplicate coverage renderer");
                var actualFilters = new HashSet<long>();
                var actual = new HashSet<string>(StringComparer.Ordinal); var paths = new HashSet<string>(StringComparer.Ordinal);
                var sectors = new HashSet<string>(StringComparer.Ordinal); var outside = new HashSet<string>(StringComparer.Ordinal);
                foreach (var mr in docs.Values.Where(d => d.Type == 23))
                {
                    long go = ProjectionRef(ProjectionScalar(mr.Raw, "m_GameObject")); Need(nodes.ContainsKey(go), "renderer has no saved Transform");
                    var leaf = nodes[go]; var chain = Chain(leaf);
                    if (chain.Length == 0 || chain.Any(n => desktop.Contains(n.Go))) continue;
                    ProjectionNotPrefab(mr); Need(leaf.Components.Count(id => id == mr.Id) == 1, "saved renderer component ownership differs");
                    var filters = leaf.Components.Where(id => docs.ContainsKey(id) && docs[id].Type == 33).ToArray();
                    Need(filters.Length == 1 && leaf.Components.Count(id => docs.ContainsKey(id) && docs[id].Type == 23) == 1, "missing/ambiguous saved render source components");
                    var mf = Doc(filters[0], 33); ProjectionNotPrefab(mf); Need(actualFilters.Add(mf.Id), "saved filter reused by multiple renderers");
                    Need(ProjectionRef(ProjectionScalar(mf.Raw, "m_GameObject")) == go, "saved filter owner differs");
                    string rendererId = mr.Id.ToString(CultureInfo.InvariantCulture);
                    Need(claimed.TryGetValue(rendererId, out var row) && actual.Add(rendererId), "saved renderer omitted from coverage");
                    string path = string.Join("/", chain.Reverse().Select(n => n.Name));
                    string zone = chain.Where(n => owners.ContainsKey(n.Go)).Select(n => owners[n.Go]).FirstOrDefault() ?? "__exterior_or_perimeter";
                    string identity = ProjectionExternal(ProjectionScalar(mf.Raw, "m_Mesh"));
                    Need(paths.Add(path) && (string)row["path"] == path && (string)row["zone"] == zone
                        && (string)row["filterId"] == mf.Id.ToString(CultureInfo.InvariantCulture)
                        && (string)row["meshGuid"] + ":" + (string)row["meshLocalId"] == identity, "saved renderer path/domain/Mesh identity differs");
                    Need((string)row["rendererSavedDocument"] == mr.Raw
                        && (string)row["rendererSavedDocumentSHA256"] == RoaWorldMapPreparedFarNear.SHA(Encoding.UTF8.GetBytes(mr.Raw)), "saved renderer raw state differs");
                    var materialBlock = Regex.Match(mr.Raw, @"^  m_Materials:\n((?:  - [^\n]+\n)*)", RegexOptions.Multiline);
                    Need(materialBlock.Success, "unsupported saved material array");
                    string[] materials = materialBlock.Groups[1].Value.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(line => ProjectionExternal(line.Substring(4))).ToArray();
                    Need(materials.Length > 0 && row["materials"] is JArray && materials.SequenceEqual(((JArray)row["materials"]).Select(m => (string)m["guid"] + ":" + (string)m["localId"])), "saved material identity/pass order differs");
                    if (zone == "__exterior_or_perimeter") outside.Add(rendererId); else sectors.Add(zone);
                }
                foreach (var mf in docs.Values.Where(d => d.Type == 33))
                {
                    long go = ProjectionRef(ProjectionScalar(mf.Raw, "m_GameObject")); Need(nodes.ContainsKey(go), "filter has no saved Transform");
                    var chain = Chain(nodes[go]);
                    if (chain.Length == 0 || chain.Any(n => desktop.Contains(n.Go))) continue;
                    Need(actualFilters.Contains(mf.Id), "saved mobile MeshFilter has no covered renderer");
                }
                Need(actual.SetEquals(claimed.Keys) && sectors.SetEquals(owners.Values) && outside.Count == 4
                    && outside.SetEquals(((JArray)coverage["outsideZoneRendererIds"]).Values<string>()), "full saved source/197 sector/4 exterior closure differs");
                if (original == null && input == null) return actual.Count;
                Need(original != null && input != null && (bool?)original["all197GeometrySourcesAccounted"] == true
                    && (int?)original["sourceCount"] == actual.Count && (int?)input["fullSourceCount"] == actual.Count
                    && (int?)input["canonicalSectorCount"] == 197 && (int?)input["exteriorSourceCount"] == 4
                    && original["rows"] is JArray && original["rows"].Count() == actual.Count && input["placements"] is JArray && input["placements"].Count() == actual.Count, "source inventory count is not the current saved closure");
                var sources = ((JArray)original["rows"]).OfType<JObject>().ToDictionary(r => (string)r["key"], StringComparer.Ordinal);
                var placements = ((JArray)input["placements"]).OfType<JObject>().ToDictionary(r => (string)r["key"], StringComparer.Ordinal);
                Need(sources.Count == actual.Count && placements.Count == actual.Count && sources.Keys.All(placements.ContainsKey), "source/placement key closure differs");
                var sourceRenderers = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pair in sources)
                {
                    var row = pair.Value; var p = placements[pair.Key]; string rid = (string)p["rendererId"]; JObject saved = null;
                    Need(rid != null && sourceRenderers.Add(rid) && claimed.TryGetValue(rid, out saved)
                        && row["renderers"]?.Count() == 1 && (string)row["renderers"][0] == rid
                        && (string)row["sourceGuid"] == (string)saved["meshGuid"] && (string)row["sourceLocalId"] == (string)saved["meshLocalId"], "source-to-renderer identity is missing/duplicated/foreign");
                    Need(AssetDatabase.GUIDToAssetPath((string)row["sourceGuid"]) == (string)row["sourcePath"]
                        && RoaWorldMapPreparedRenderCatalog.IsHash((string)row["sourceSHA256"]) && RoaWorldMapPreparedRenderCatalog.IsHash((string)row["sourceMetaSHA256"]), "source file identity/provenance differs");
                    foreach (string field in new[] { "materials", "rendererSavedDocument", "rendererSavedDocumentSHA256" }) Need(JToken.DeepEquals(p[field], saved[field]), "placement saved state differs");
                    string kind = outside.Contains(rid) ? "exterior" : "sector";
                    string domain = kind == "sector" ? (string)saved["zone"] : ((string)saved["path"]).Contains("WorldPerimeterWall_AUTHORED") ? "world-perimeter" : "world-exterior";
                    Need((string)p["domain"]?["kind"] == kind && (string)p["domain"]?["id"] == domain && (string)p["domain"]?["authoredPath"] == (string)saved["path"], "placement domain differs");
                    var chain = Chain(nodes[ProjectionRef(ProjectionScalar(Doc(long.Parse(rid, CultureInfo.InvariantCulture), 23).Raw, "m_GameObject"))]).Reverse().ToArray();
                    Need(p["nativeFrameInput"] is JArray && p["nativeFrameInput"].Count() == chain.Length, "placement ancestry incomplete");
                    for (int i = 0; i < chain.Length; i++)
                    {
                        var n = chain[i]; var frame = p["nativeFrameInput"][i];
                        Need((string)frame["transformId"] == n.Transform.ToString(CultureInfo.InvariantCulture) && (string)frame["parentId"] == n.Father.ToString(CultureInfo.InvariantCulture)
                            && (string)frame["name"] == n.Name, "saved placement ancestor identity differs");
                        foreach (var field in new[] { new[] { "m_LocalPosition", "positionLexemes", "3" }, new[] { "m_LocalRotation", "rotationLexemes", "4" }, new[] { "m_LocalScale", "scaleLexemes", "3" } })
                            Need(frame[field[1]] is JArray && ((JArray)frame[field[1]]).Values<string>().SequenceEqual(InventoryVectorLexemes(n.TransformDoc.Raw, field[0], int.Parse(field[2], CultureInfo.InvariantCulture))), "saved placement TRS lexemes differ");
                    }
                }
                Need(sourceRenderers.SetEquals(actual), "source inventory omitted a saved renderer"); return actual.Count;
            }
        }

        sealed class PreparedOwnerSource
        {
            public RoaWorldMapSectorAppearance Legacy;
            public Transform transform;
            public string name => transform.name;
            public Vector2 MapMin, MapMax;
            public GameObject MobileDetail;
            public MeshRenderer[] ProjectedRenderers;
            public static PreparedOwnerSource FromLegacy(RoaWorldMapSectorAppearance owner) => new PreparedOwnerSource
            { Legacy = owner, transform = owner.transform, MapMin = owner.MapMin, MapMax = owner.MapMax, MobileDetail = owner.MobileDetail };
        }
        sealed class ProjectionDoc
        {
            public long Id; public int Type; public bool Stripped; public string Raw;
        }
        sealed class ProjectionNode
        {
            public long Go, Transform, Father; public long[] Children, Components;
            public string Name; public ProjectionDoc GameObjectDoc, TransformDoc;
        }
        sealed class ProjectionOwner
        {
            public ProjectionNode Node; public long Mobile;
            public Vector2 Minimum, Maximum; public long[] Renderers;
        }
        sealed partial class Job
        {
            readonly bool _projectedSource;
            string _projectionPath, _projectionGuid, _projectionFileHash;
            JObject _sourceProjectionReport;
            static readonly Regex ProjectionHeaders = new Regex(@"^--- !u!(\d+) &(-?\d+)( stripped)?\r?$", RegexOptions.Multiline);
            static readonly Regex ProjectionPPtrs = new Regex(@"\{fileID:\s*(-?\d+)(?:,\s*guid:\s*([a-f0-9]{32}),\s*type:\s*(\d+))?\}");
            static string ProjectionScalar(string raw, string field)
            {
                var matches = Regex.Matches(raw, @"^  " + Regex.Escape(field) + @":[ \t]*([^\r\n]*)", RegexOptions.Multiline);
                Need(matches.Count == 1, "missing/duplicate projected saved field: " + field);
                return matches[0].Groups[1].Value.Trim();
            }
            static long ProjectionRef(string value)
            {
                var match = Regex.Match(value, @"^\{fileID: (-?\d+)\}$");
                Need(match.Success, "unsupported projected local PPtr: " + value);
                return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            static float ProjectionFloat(string value)
            {
                float result = float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
                Need(!float.IsNaN(result) && !float.IsInfinity(result), "nonfinite projected source field"); return result;
            }
            static float[] ProjectionVector(string raw, string field, int count)
            {
                string value = ProjectionScalar(raw, field);
                string pattern = count == 2 ? @"^\{x: ([^,}]+), y: ([^,}]+)\}$" : count == 3
                    ? @"^\{x: ([^,}]+), y: ([^,}]+), z: ([^,}]+)\}$" : @"^\{x: ([^,}]+), y: ([^,}]+), z: ([^,}]+), w: ([^,}]+)\}$";
                var match = Regex.Match(value, pattern); Need(match.Success, "unsupported projected saved vector: " + field);
                return Enumerable.Range(1, count).Select(i => ProjectionFloat(match.Groups[i].Value)).ToArray();
            }
            static long[] ProjectionArray(string raw, string field, bool components = false)
            {
                string declaration = ProjectionScalar(raw, field);
                if (declaration == "[]") return Array.Empty<long>();
                Need(declaration == "", "unsupported projected saved array: " + field);
                string row = components ? @"  - component: \{fileID: -?\d+\}\r?\n" : @"  - \{fileID: -?\d+\}\r?\n";
                var match = Regex.Match(raw, @"^  " + Regex.Escape(field) + @":\r?\n((?:" + row + @")*)", RegexOptions.Multiline);
                Need(match.Success && match.Groups[1].Length > 0, "missing/unsupported projected array rows: " + field);
                var ids = ProjectionPPtrs.Matches(match.Groups[1].Value).Cast<Match>()
                    .Select(m => long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
                Need(ids.All(id => id != 0) && ids.Distinct().Count() == ids.Length, "null/duplicate projected array member: " + field);
                return ids;
            }
            static string RewriteProjectionArray(string raw, string field, long[] ids, bool components = false)
            {
                ProjectionArray(raw, field, components);
                string row = components ? @"  - component: \{fileID: -?\d+\}\r?\n" : @"  - \{fileID: -?\d+\}\r?\n";
                string pattern = @"^  " + Regex.Escape(field) + @":(?: \[\])?\r?\n(?:" + row + @")*";
                Need(Regex.Matches(raw, pattern, RegexOptions.Multiline).Count == 1, "ambiguous projection rewrite: " + field);
                string newline = raw.Contains("\r\n") ? "\r\n" : "\n";
                string value = "  " + field + ":" + (ids.Length == 0 ? " []" : "") + newline;
                foreach (long id in ids) value += (components ? "  - component: " : "  - ") + "{fileID: " + id.ToString(CultureInfo.InvariantCulture) + "}" + newline;
                return Regex.Replace(raw, pattern, _ => value, RegexOptions.Multiline);
            }
            static string ProjectionName(string raw)
            {
                string value = ProjectionScalar(raw, "m_Name");
                if (value.StartsWith("\"", StringComparison.Ordinal)) value = JsonConvert.DeserializeObject<string>(value);
                Need(!string.IsNullOrEmpty(value) && !value.StartsWith("'", StringComparison.Ordinal), "unsupported saved name"); return value;
            }
            static void ProjectionNotPrefab(ProjectionDoc doc)
            {
                Need(!doc.Stripped, "selected projected document is stripped/prefab-derived");
                foreach (string field in new[] { "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset" })
                    Need(ProjectionRef(ProjectionScalar(doc.Raw, field)) == 0, "selected projected source has prefab provenance: " + field);
            }
            static string ProjectionExternal(string reference)
            {
                var match = Regex.Match(reference, @"^\{fileID: (-?\d+), guid: ([a-f0-9]{32}), type: 2\}$");
                Need(match.Success && long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) != 0, "unsupported projected external asset PPtr");
                return match.Groups[2].Value + ":" + match.Groups[1].Value;
            }
            void ProjectionRememberExternal(string reference)
            {
                string key = ProjectionExternal(reference), guid = key.Substring(0, 32), path = AssetDatabase.GUIDToAssetPath(guid);
                Need(!string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.Ordinal) && !path.Contains("..")
                    && !path.Contains('\\') && AssetDatabase.AssetPathToGUID(path) == guid, "unresolved projected asset identity");
                Remember(path);
            }
            PreparedOwnerSource[] OpenProjectedSources(out Transform mapRoot)
            {
                Need(_pilot && _pilotNearOnly && !_all && _reuseManifest == null, "projected source scope escaped exact-near pilot");
                _phase = "discovering-selected-saved-source-documents"; Progress(true);
                Remember("Assets/Editor/RoaWorldMapHeightCatalogAuthoring.cs");
                var beforeMeshes = Resources.FindObjectsOfTypeAll<Mesh>().Select(m => m.GetEntityId().ToString()).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                var discovery = RoaWorldMapHeightCatalogAuthoring.DiscoverSources();
                Need(discovery.SourceSceneFingerprint == _sources[KromkaLocationSceneCatalog.WorldMapScenePath] && discovery.SectorCount == 197,
                    "saved projection discovery does not bind the complete canonical197 scene");
                Need(beforeMeshes.SequenceEqual(Resources.FindObjectsOfTypeAll<Mesh>().Select(m => m.GetEntityId().ToString()).OrderBy(id => id, StringComparer.Ordinal)),
                    "saved-reference discovery unexpectedly loaded native Mesh objects");
                string yaml = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(KromkaLocationSceneCatalog.WorldMapScenePath));
                Need(FileHash(KromkaLocationSceneCatalog.WorldMapScenePath) == discovery.SourceSceneFingerprint, "canonical scene changed during saved discovery");
                var headers = ProjectionHeaders.Matches(yaml); Need(headers.Count > 0 && headers.Count <= 200000, "unbounded/empty source document table");
                var docs = new Dictionary<long, ProjectionDoc>();
                for (int i = 0; i < headers.Count; i++)
                {
                    var header = headers[i]; long id = long.Parse(header.Groups[2].Value, CultureInfo.InvariantCulture);
                    Need(!docs.ContainsKey(id), "duplicate canonical projection document ID");
                    int end = i + 1 < headers.Count ? headers[i + 1].Index : yaml.Length;
                    docs.Add(id, new ProjectionDoc { Id = id, Type = int.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture),
                        Stripped = header.Groups[3].Success, Raw = yaml.Substring(header.Index, end - header.Index) });
                }
                ProjectionDoc Doc(long id, int type)
                { Need(docs.TryGetValue(id, out var result) && result.Type == type && !result.Stripped, "missing/foreign projected document type: " + id); return result; }
                var transforms = new Dictionary<long, ProjectionNode>(); var nodes = new Dictionary<long, ProjectionNode>();
                foreach (var doc in docs.Values.Where(d => d.Type == 4 && !d.Stripped))
                {
                    long go = ProjectionRef(ProjectionScalar(doc.Raw, "m_GameObject")); var goDoc = Doc(go, 1);
                    var node = new ProjectionNode { Go = go, Transform = doc.Id, Father = ProjectionRef(ProjectionScalar(doc.Raw, "m_Father")),
                        Name = ProjectionName(goDoc.Raw), Children = ProjectionArray(doc.Raw, "m_Children"),
                        Components = ProjectionArray(goDoc.Raw, "m_Component", true), GameObjectDoc = goDoc, TransformDoc = doc };
                    Need(!nodes.ContainsKey(go), "multiple canonical Transforms for one projected GO");
                    transforms.Add(doc.Id, node); nodes.Add(go, node);
                }
                const string mapScript = "62c91fe3f0d74f2ca1ec1b4bf7de9cf4";
                var maps = docs.Values.Where(d => d.Type == 114 && !d.Stripped && Regex.IsMatch(d.Raw,
                    @"^  m_Script: \{fileID: 11500000, guid: " + mapScript + @", type: 3\}", RegexOptions.Multiline)).ToArray();
                Need(maps.Length == 1, "ambiguous saved map component");
                long mapGo = ProjectionRef(ProjectionScalar(maps[0].Raw, "m_GameObject"));
                Need(nodes.TryGetValue(mapGo, out var rootNode) && rootNode.Father == 0, "saved map root is not independent");
                long[] sectorIds = ProjectionArray(maps[0].Raw, "_sectorAppearances");
                var sectors = discovery.Sources.Where(s => s.Role == RoaWorldMapHeightCatalog.MobileRole && s.OwnerName.EndsWith("_LocalAppearance", StringComparison.Ordinal)).ToArray();
                Need(sectorIds.Length == 197 && sectors.Length == 197 && sectors.Select(s => s.OwnerName).Distinct(StringComparer.Ordinal).Count() == 197
                    && sectorIds.OrderBy(id => id).SequenceEqual(sectors.Select(s => s.ComponentId).OrderBy(id => id)), "saved map197 owner membership differs from saved height discovery");
                var owners = new List<ProjectionOwner>(); var kept = new HashSet<long>(); var rendererIds = new HashSet<long>();
                var meshKeys = new HashSet<string>(StringComparer.Ordinal); var materialKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (string zone in HeavyZones.OrderBy(id => id, StringComparer.Ordinal))
                {
                    var sector = sectors.Single(s => s.OwnerName == zone + "_LocalAppearance"); var ownerDoc = Doc(sector.ComponentId, 114);
                    Need(nodes.TryGetValue(sector.GameObjectId, out var owner) && owner.Name == sector.OwnerName, "saved selected owner GO is missing");
                    long mobile = ProjectionRef(ProjectionScalar(ownerDoc.Raw, "MobileDetail"));
                    Need(mobile != 0 && mobile != ProjectionRef(ProjectionScalar(ownerDoc.Raw, "DesktopDetail")) && nodes.ContainsKey(mobile)
                        && nodes[mobile].Father == owner.Transform && nodes[mobile].Name == "MobileDetail"
                        && ProjectionScalar(nodes[mobile].GameObjectDoc.Raw, "m_IsActive") == "0", "saved mobile variant is missing/ambiguous or changed activation");
                    var selected = new List<ProjectionNode>();
                    foreach (long child in owner.Children)
                    {
                        Need(transforms.TryGetValue(child, out var node) && node.Father == owner.Transform, "selected owner has an unknown prefab/cross-scene direct child");
                        if (node.Name.StartsWith("SectorArchitecture_", StringComparison.Ordinal)) selected.Add(node);
                    }
                    var mobileNodes = new List<ProjectionNode>(); var pending = new Stack<long>(); pending.Push(nodes[mobile].Transform);
                    while (pending.Count > 0)
                    {
                        long id = pending.Pop(); Need(transforms.TryGetValue(id, out var node), "selected mobile subtree contains a stripped/prefab Transform");
                        Need(mobileNodes.Count < 64 && !mobileNodes.Contains(node), "unbounded/cyclic/repeated selected mobile Transform"); mobileNodes.Add(node);
                        if (node.Components.Any(c => docs[c].Type == 23)) selected.Add(node);
                        foreach (long child in node.Children) { Need(transforms.TryGetValue(child, out var n) && n.Father == id, "mobile child has inconsistent ancestry"); pending.Push(child); }
                    }
                    Need(selected.Count == (zone == "z_15_10" ? 10 : 23) && mobileNodes.Count(n => n.Components.Any(c => docs[c].Type == 23)) == 2,
                        "selected projected33 source set changed");
                    foreach (var leaf in selected)
                    {
                        Need(leaf.Children.Length == 0 && leaf.Components.Length == 3 && leaf.Components.Select(c => docs[c].Type).OrderBy(t => t).SequenceEqual(new[] { 4, 23, 33 }), "selected render leaf has unsupported components/children");
                        long renderer = leaf.Components.Single(c => docs[c].Type == 23), filter = leaf.Components.Single(c => docs[c].Type == 33);
                        Need(rendererIds.Add(renderer), "duplicate projected renderer");
                        var mr = Doc(renderer, 23); var mf = Doc(filter, 33); ProjectionNotPrefab(mr); ProjectionNotPrefab(mf);
                        Need(ProjectionRef(ProjectionScalar(mr.Raw, "m_GameObject")) == leaf.Go
                            && ProjectionRef(ProjectionScalar(mf.Raw, "m_GameObject")) == leaf.Go, "saved selected renderer/filter ownership differs from GO component membership");
                        Need(ProjectionScalar(mr.Raw, "m_Enabled") == "1" && ProjectionScalar(leaf.GameObjectDoc.Raw, "m_IsActive") == "1", "selected renderer is disabled");
                        foreach (string field in new[] { "m_ProbeAnchor", "m_LightProbeVolumeOverride", "m_StaticBatchRoot", "m_AdditionalVertexStreams" })
                            Need(ProjectionRef(ProjectionScalar(mr.Raw, field)) == 0, "unsupported projected native renderer reference: " + field);
                        string meshRef = ProjectionScalar(mf.Raw, "m_Mesh"); Need(meshKeys.Add(ProjectionExternal(meshRef)), "selected meshes alias unexpectedly"); ProjectionRememberExternal(meshRef);
                        var refs = Regex.Match(mr.Raw, @"^  m_Materials:\r?\n((?:  - \{fileID:[^\r\n]+\}\r?\n)+)", RegexOptions.Multiline);
                        Need(refs.Success, "unsupported/empty projected material slots");
                        foreach (Match reference in ProjectionPPtrs.Matches(refs.Groups[1].Value)) { materialKeys.Add(ProjectionExternal(reference.Value)); ProjectionRememberExternal(reference.Value); }
                        var ancestry = new HashSet<long>();
                        for (var node = leaf; ; node = transforms[node.Father])
                        {
                            Need(ancestry.Add(node.Go) && ancestry.Count <= 64, "cyclic/unbounded projected leaf ancestry"); kept.Add(node.Go);
                            if (node.Go == mapGo) break;
                            Need(node.Father != 0 && transforms.ContainsKey(node.Father), "selected ancestry leaves canonical map root");
                        }
                    }
                    var min = ProjectionVector(ownerDoc.Raw, "MapMin", 2); var max = ProjectionVector(ownerDoc.Raw, "MapMax", 2);
                    Need(max[0] > min[0] && max[1] > min[1], "invalid projected MapRect");
                    owners.Add(new ProjectionOwner { Node = owner, Mobile = mobile, Minimum = new Vector2(min[0], min[1]), Maximum = new Vector2(max[0], max[1]),
                        Renderers = selected.OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => n.Components.Single(c => docs[c].Type == 23)).ToArray() });
                }
                Need(kept.Count == 40 && rendererIds.Count == 33 && meshKeys.Count == 33 && materialKeys.Count == 27, "projected exact40/33/27 source closure changed");
                var allowedExternal = new HashSet<string>(meshKeys, StringComparer.Ordinal); allowedExternal.UnionWith(materialKeys);
                var projected = new Dictionary<long, string>(); var rewritten = new JArray(); var originals = new JArray();
                foreach (long go in kept.OrderBy(id => id))
                {
                    var node = nodes[go]; ProjectionNotPrefab(node.GameObjectDoc); ProjectionNotPrefab(node.TransformDoc);
                    Need(node.Name.IndexOfAny(new[] { '/', '\\', '\r', '\n' }) < 0, "unsupported selected projected path name");
                    Need(node.Components.Contains(node.Transform), "GO/Transform saved membership is inconsistent");
                    long[] components = node.Components.Where(c => docs[c].Type == 4 || rendererIds.Contains(c) || docs[c].Type == 33).ToArray();
                    foreach (long c in node.Components.Except(components))
                    {
                        var omitted = Doc(c, 114); string script = ProjectionScalar(omitted.Raw, "m_Script");
                        Need(go == mapGo && (script == "{fileID: 11500000, guid: " + mapScript + ", type: 3}"
                            || script == "{fileID: 11500000, guid: 9ff48eceb5834254b9efb56c26454bd4, type: 3}")
                            || owners.Any(o => o.Node.Go == go) && script == "{fileID: 11500000, guid: 25893da305852ae4c90c81f11f7a80cf, type: 3}", "unknown selected ancestor behavior cannot be projected");
                    }
                    Need(components.Length == (rendererIds.Any(r => ProjectionRef(ProjectionScalar(docs[r].Raw, "m_GameObject")) == go) ? 3 : 1), "extra selected ancestor native components");
                    long[] children = node.Children.Where(c => transforms.ContainsKey(c) && kept.Contains(transforms[c].Go)).ToArray();
                    string goRaw = RewriteProjectionArray(node.GameObjectDoc.Raw, "m_Component", components, true), trRaw = RewriteProjectionArray(node.TransformDoc.Raw, "m_Children", children);
                    projected.Add(go, goRaw); projected.Add(node.Transform, trRaw);
                    rewritten.Add(new JObject { ["id"] = go, ["field"] = "m_Component", ["before"] = JArray.FromObject(node.Components), ["after"] = JArray.FromObject(components) });
                    rewritten.Add(new JObject { ["id"] = node.Transform, ["field"] = "m_Children", ["before"] = JArray.FromObject(node.Children), ["after"] = JArray.FromObject(children) });
                    foreach (long c in components.Where(c => c != node.Transform)) projected.Add(c, docs[c].Raw);
                    foreach (long id in new[] { go }.Concat(node.Components)) originals.Add(new JObject { ["id"] = id, ["type"] = docs[id].Type, ["originalDocumentSHA256"] = Hash(docs[id].Raw) });
                }
                Need(projected.Count == 146, "projected component document count changed");
                foreach (string raw in projected.Values)
                {
                    var refs = ProjectionPPtrs.Matches(raw);
                    Need(refs.Count == Regex.Matches(raw, @"\{fileID:").Count, "unknown projected reference serialization");
                    foreach (Match reference in refs)
                        Need(reference.Groups[2].Success ? allowedExternal.Contains(ProjectionExternal(reference.Value))
                            : reference.Groups[1].Value == "0" || projected.ContainsKey(long.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture)), "unresolved projected cross reference");
                }
                string preamble = yaml.Substring(0, headers[0].Index);
                Need(preamble.Replace("\r\n", "\n") == "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n", "unknown scene serialization preamble");
                string roots = "--- !u!1660057539 &9223372036854775807\nSceneRoots:\n  m_ObjectHideFlags: 0\n  m_Roots:\n  - {fileID: " + rootNode.Transform.ToString(CultureInfo.InvariantCulture) + "}\n";
                string projection = preamble + string.Concat(projected.OrderBy(p => p.Key).Select(p => p.Value)) + roots;
                _projectionPath = AssetsRoot + "/SourceProjection.unity"; Need(!File.Exists(_projectionPath) && !File.Exists(_projectionPath + ".meta"), "projection path is not fresh");
                _sourceProjectionReport = new JObject { ["requested"] = true, ["sourceSceneSHA256"] = discovery.SourceSceneFingerprint,
                    ["sectorIdsInCanonicalOrder"] = JArray.FromObject(sectorIds), ["sectorsDiscoveredWithoutSceneOrMeshes"] = 197,
                    ["savedDiscoveryNativeMeshSetUnchanged"] = true, ["originalDocuments"] = originals, ["structuralRewrites"] = rewritten,
                    ["projectedDocuments"] = 146, ["gameObjects"] = 40, ["sourceMeshes"] = 33, ["sourceMaterialIdentities"] = 27,
                    ["geometryOnly"] = true, ["canonicalFullSceneOpened"] = false, ["fullLightingOrPixelsAccepted"] = false,
                    ["nativeObjectsBeforeProjection"] = beforeMeshes.Length, ["allocatedBeforeProjectionBytes"] = Profiler.GetTotalAllocatedMemoryLong(),
                    ["ownedProjectionPath"] = _projectionPath, ["projectionSHA256"] = Hash(projection), ["nativeProjectionVerified"] = false,
                    ["importerSiblingAssetLoadsNotAssumedAbsent"] = true, ["ownedProjectionDeleted"] = false };
                File.WriteAllText(ReportPath + ".source-projection.json", _sourceProjectionReport.ToString() + "\n");
                CheckSources(); File.WriteAllText(_projectionPath, projection, new UTF8Encoding(false)); _projectionFileHash = FileHash(_projectionPath);
                Need(_projectionFileHash == Hash(projection), "projected bytes changed on disk");
                _phase = "opening-owned-script-free-source-projection"; Progress(true);
                AssetDatabase.ImportAsset(_projectionPath, ImportAssetOptions.ForceSynchronousImport); _projectionGuid = AssetDatabase.AssetPathToGUID(_projectionPath);
                Need(!string.IsNullOrEmpty(_projectionGuid), "owned source projection did not import");
                _preview = EditorSceneManager.OpenPreviewScene(_projectionPath);
                Need(_preview.IsValid() && _preview.isLoaded, "owned source projection did not open");
                var nativeRoots = _preview.GetRootGameObjects(); Need(nativeRoots.Length == 1 && nativeRoots[0].name == rootNode.Name, "projected root changed");
                mapRoot = nativeRoots[0].transform;
                var nativeNodes = mapRoot.GetComponentsInChildren<Transform>(true); Need(nativeNodes.Length == 40 && nativeNodes.All(n => n.GetComponents<Component>().All(c => c is Transform || c is MeshFilter || c is MeshRenderer)), "projection has extra native objects/behavior");
                var resolved = new Dictionary<long, Transform>(); resolved.Add(mapGo, mapRoot);
                Transform Resolve(ProjectionNode node)
                {
                    if (resolved.TryGetValue(node.Go, out var t)) return t;
                    Transform parent = Resolve(transforms[node.Father]); var matches = parent.Cast<Transform>().Where(c => c.name == node.Name).ToArray();
                    Need(matches.Length == 1, "projected native path is ambiguous"); resolved.Add(node.Go, matches[0]); return matches[0];
                }
                foreach (long go in kept)
                {
                    var node = nodes[go]; Transform native = Resolve(node);
                    float[] p = ProjectionVector(node.TransformDoc.Raw, "m_LocalPosition", 3), r = ProjectionVector(node.TransformDoc.Raw, "m_LocalRotation", 4), scale = ProjectionVector(node.TransformDoc.Raw, "m_LocalScale", 3);
                    Need(Same(native.localPosition, new Vector3(p[0], p[1], p[2])) && Same(native.localRotation, new Quaternion(r[0], r[1], r[2], r[3]))
                        && Same(native.localScale, new Vector3(scale[0], scale[1], scale[2])) && native.gameObject.layer == int.Parse(ProjectionScalar(node.GameObjectDoc.Raw, "m_Layer"), CultureInfo.InvariantCulture)
                        && native.gameObject.activeSelf == (ProjectionScalar(node.GameObjectDoc.Raw, "m_IsActive") == "1"), "native projected TRS/layer/active differs from source scalar bits");
                }
                var answer = owners.Select(o => new PreparedOwnerSource { transform = Resolve(o.Node), MapMin = o.Minimum, MapMax = o.Maximum,
                    MobileDetail = Resolve(nodes[o.Mobile]).gameObject, ProjectedRenderers = o.Renderers.Select(id => Resolve(nodes[ProjectionRef(ProjectionScalar(docs[id].Raw, "m_GameObject"))]).GetComponent<MeshRenderer>()).ToArray() }).ToArray();
                var nativeRenderers = answer.SelectMany(o => o.ProjectedRenderers).ToArray();
                Need(nativeRenderers.Length == 33 && nativeRenderers.All(r => r != null) && nativeRenderers.Distinct().Count() == 33,
                    "projected native renderers are missing/duplicated despite saved component IDs");
                long bytes = 0;
                foreach (var renderer in nativeRenderers)
                {
                    var filter = renderer.GetComponent<MeshFilter>(); Need(filter != null && filter.sharedMesh != null, "projected native Mesh missing");
                    string Identity(UnityEngine.Object value)
                    { Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long id), "projected native asset identity missing"); return guid + ":" + id.ToString(CultureInfo.InvariantCulture); }
                    long go = resolved.Single(pair => pair.Value == renderer.transform).Key; var node = nodes[go];
                    var mr = docs[node.Components.Single(c => docs[c].Type == 23)]; var mf = docs[node.Components.Single(c => docs[c].Type == 33)];
                    var savedMaterials = Regex.Match(mr.Raw, @"^  m_Materials:\r?\n((?:  - \{fileID:[^\r\n]+\}\r?\n)+)", RegexOptions.Multiline);
                    var expectedMaterials = ProjectionPPtrs.Matches(savedMaterials.Groups[1].Value).Cast<Match>().Select(m => ProjectionExternal(m.Value)).ToArray();
                    Need(ProjectionExternal(ProjectionScalar(mf.Raw, "m_Mesh")) == Identity(filter.sharedMesh)
                        && renderer.sharedMaterials.All(m => m != null) && renderer.sharedMaterials.Select(Identity).SequenceEqual(expectedMaterials), "native projected per-leaf mesh/material ordering differs");
                    Need(renderer.enabled && (int)renderer.shadowCastingMode == int.Parse(ProjectionScalar(mr.Raw, "m_CastShadows"), CultureInfo.InvariantCulture)
                        && renderer.receiveShadows == (ProjectionScalar(mr.Raw, "m_ReceiveShadows") == "1")
                        && (int)renderer.lightProbeUsage == int.Parse(ProjectionScalar(mr.Raw, "m_LightProbeUsage"), CultureInfo.InvariantCulture)
                        && (int)renderer.reflectionProbeUsage == int.Parse(ProjectionScalar(mr.Raw, "m_ReflectionProbeUsage"), CultureInfo.InvariantCulture)
                        && renderer.renderingLayerMask == uint.Parse(ProjectionScalar(mr.Raw, "m_RenderingLayerMask"), CultureInfo.InvariantCulture)
                        && renderer.sortingLayerID == int.Parse(ProjectionScalar(mr.Raw, "m_SortingLayerID"), CultureInfo.InvariantCulture)
                        && renderer.sortingOrder == int.Parse(ProjectionScalar(mr.Raw, "m_SortingOrder"), CultureInfo.InvariantCulture), "native projected renderer fields differ from saved source");
                    bytes = checked(bytes + RawBytes(filter.sharedMesh));
                }
                Need(bytes == 218788420L, "projected native source byte coverage changed");
                _sourceProjectionReport["nativeProjectionVerified"] = true; _sourceProjectionReport["sourceRawBytes"] = bytes;
                _sourceProjectionReport["allocatedAfterProjectionBytes"] = Profiler.GetTotalAllocatedMemoryLong();
                _sourceProjectionReport["nativeMeshObjectsAfterProjection"] = Resources.FindObjectsOfTypeAll<Mesh>().Length;
                _sourceProjectionReport["nativeSourceComparedWithFullScene"] = false;
                File.WriteAllText(ReportPath + ".source-projection.json", _sourceProjectionReport.ToString() + "\n"); CheckSources(); return answer;
            }
            void CleanupSourceProjection()
            {
                if (_projectionPath == null || !File.Exists(_projectionPath) && _projectionFileHash == null) return;
                Need(_projectionPath == AssetsRoot + "/SourceProjection.unity" && File.Exists(_projectionPath) && FileHash(_projectionPath) == _projectionFileHash
                    && AssetDatabase.AssetPathToGUID(_projectionPath) == _projectionGuid, "owned projection identity changed before deletion");
                Need(AssetDatabase.DeleteAsset(_projectionPath) && !File.Exists(_projectionPath) && !File.Exists(_projectionPath + ".meta"), "owned projection source scene remained");
                _sourceProjectionReport["ownedProjectionDeleted"] = true;
                File.WriteAllText(ReportPath + ".source-projection.json", _sourceProjectionReport.ToString() + "\n");
            }
        }
    }
}
#endif
