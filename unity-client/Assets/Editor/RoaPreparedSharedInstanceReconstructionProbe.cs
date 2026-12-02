#if UNITY_EDITOR
// Editor-only reconstruction diagnostic derived from the independently reviewed draft.
// Run only in an owned idle Editor. No canonical scene/source saves occur.
// Future invocation after explicit compilation/coordination:
//   RealmOfAshes.EditorTools.RoaPreparedSharedInstanceReconstructionProbe.Run
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPreparedSharedInstanceReconstructionProbe
    {
        public static string CurrentReportPath { get; private set; }
        const string Generator = "Assets/Editor/RoaWorldSurfaceBaker.cs";
        const string GeneratorSHA = "3d94a9495260a1fb33f487da596369253fd20898bc013c2cc6d1efc6c82520fc";
        const string MapSHA = "bcb948e9b4cf8618bac787fb6285602503c205099d3f4f4946c19e009a510ade";
        const string GeometryReader = "Assets/Editor/RoaWorldMapWebGlSceneBudget.cs";
        const string GeometryReaderSHA = "ae95e924611e9bced7fcee846e841523cd39c4b62f0a1ecf37dcf933bc3316cc";
        const string SceneCatalog = "Assets/Scripts/Kromka/KromkaLocationSceneCatalog.cs";
        const string SceneCatalogSHA = "7f5d43d32f77a5398097c600c1bebc89c02f8dbf866b85e687c5bae54a4b0abd";
        const string RuntimeCatalog = "Assets/Scripts/World/RoaRuntimeSectorCatalog.cs";
        const string RuntimeCatalogSHA = "6dbf49c6372031aaff3683b453a9061e0630083de69d63a8f6a2eb8c47bfacb0";
        const string HeaderIndex = "Assets/Resources/RealmOfAshes/RuntimeSectors/index.json";
        const string HeaderIndexSHA = "8ae33ee06e2bf9a3bd23d6dd6ecece4220dbf6cb16ab99127ba92289f16afed2";
        const string HeaderIndexMetaSHA = "6c3eefc35c0bde75249dd6270f4ff5f70fcc808deaf9dae0b698f961471e7257";
        const string FullAuthoringCatalog = "Assets/Resources/RealmOfAshes/SectorSurfaces.json";
        static readonly string[] Zones = { "z_10_07", "z_15_10" };
        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Shared-instance reconstruction: " + message); }
        static string Hash(string path)
        {
            Need(File.Exists(path), "missing protected file " + path);
            using var sha = SHA256.Create(); using var input = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
        static string TextHash(string text)
        {
            if (text == null) return null;
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }
        static IEnumerable<Transform> Parents(Transform node)
        { for (; node != null; node = node.parent) yield return node; }
        static float[] MatrixBitsSource(Matrix4x4 value)
        { var result = new float[16]; for (int i = 0; i < 16; i++) result[i] = value[i]; return result; }
        static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        static bool Same(Vector3 a, Vector3 b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z);
        static bool Same(Quaternion a, Quaternion b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z) && Same(a.w, b.w);
        static bool Same(Bounds a, Bounds b) => Same(a.center, b.center) && Same(a.extents, b.extents);
        static bool Same(Matrix4x4 a, Matrix4x4 b)
        { for (int i = 0; i < 16; i++) if (!Same(a[i], b[i])) return false; return true; }
        static string RendererState(MeshRenderer renderer)
        {
            var value = JObject.Parse(EditorJsonUtility.ToJson(renderer));
            // Only component ownership/prefab identity and the deliberately separate
            // complete material-pass array are excluded. Unknown render fields remain.
            foreach (string key in new[] { "m_GameObject", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset", "m_Materials" }) value.Remove(key);
            value["actualEnabled"] = renderer.enabled; value["actualForceRenderingOff"] = renderer.forceRenderingOff;
            value["actualLayer"] = renderer.gameObject.layer; value["actualActiveSelf"] = renderer.gameObject.activeSelf;
            value["actualStaticFlags"] = (int)GameObjectUtility.GetStaticEditorFlags(renderer.gameObject);
            value["actualShadowCastingMode"] = (int)renderer.shadowCastingMode; value["actualReceiveShadows"] = renderer.receiveShadows;
            value["actualSortingLayerID"] = renderer.sortingLayerID; value["actualSortingOrder"] = renderer.sortingOrder;
            value["actualLightProbeUsage"] = (int)renderer.lightProbeUsage; value["actualReflectionProbeUsage"] = (int)renderer.reflectionProbeUsage;
            value["actualLightmapIndex"] = renderer.lightmapIndex; value["actualRealtimeLightmapIndex"] = renderer.realtimeLightmapIndex;
            return value.ToString(Newtonsoft.Json.Formatting.None);
        }
        static string UnsupportedRenderer(MeshRenderer renderer, RoaWorldMapSectorAppearance owner, Mesh mesh)
        {
            if (renderer.gameObject.scene != owner.gameObject.scene || renderer.transform.parent != owner.transform)
                return "saved renderer is outside its exact owned overview parent/scene";
            if (!Same(renderer.transform.localPosition, Vector3.zero) || !Same(renderer.transform.localRotation, Quaternion.identity)
                || !Same(renderer.transform.localScale, Vector3.one) || !Same(renderer.transform.localToWorldMatrix, owner.transform.localToWorldMatrix))
                return "saved combined renderer has nonidentity local TRS or a different world frame";
            if (renderer.gameObject.layer != owner.gameObject.layer || renderer.gameObject.layer != RoaWorldMap3D.MapLayer)
                return "saved renderer layer differs from exact overview layer";
            if (renderer.additionalVertexStreams != null || renderer.HasPropertyBlock()) return "additional vertex streams or property block";
            if (renderer.isPartOfStaticBatch) return "static batching requires a separate native reconstruction proof";
            if (renderer.probeAnchor != null || renderer.lightProbeProxyVolumeOverride != null
                || renderer.lightProbeUsage != LightProbeUsage.Off || renderer.reflectionProbeUsage != ReflectionProbeUsage.Off)
                return "spatial light/reflection probe dependency needs a separate per-instance proof";
            if (renderer.lightmapIndex >= 0 && renderer.lightmapIndex < 65534
                || renderer.realtimeLightmapIndex >= 0 && renderer.realtimeLightmapIndex < 65534)
                return "baked/realtime lightmap assignment needs a separate per-instance UV proof";
            if (renderer.GetComponentInParent<SortingGroup>() != null) return "sorting-group dependency";
            if (!Same(renderer.localBounds, mesh.bounds)) return "custom renderer local bounds";
            return null;
        }
        static long Raw(Mesh mesh)
        {
            long result = 0;
            for (int stream = 0; stream < mesh.vertexBufferCount; stream++)
                result = checked(result + (long)mesh.vertexCount * mesh.GetVertexBufferStride(stream));
            using var data = MeshUtility.AcquireReadOnlyMeshData(mesh);
            return checked(result + (mesh.indexFormat == IndexFormat.UInt16
                ? data[0].GetIndexData<ushort>().Length * 2L : data[0].GetIndexData<uint>().Length * 4L));
        }
        sealed class NativeRow
        {
            public MeshRenderer Source, Candidate; public Mesh Mesh; public Material[] Materials;
            public Vector3 Position, Scale; public Quaternion Rotation; public Matrix4x4 CombineFrame;
            public string Identity; public bool NativeReusable;
        }
        sealed class Group
        {
            public Material Material; public MeshRenderer Accepted;
            public readonly List<CombineInstance> Parts = new List<CombineInstance>();
            public readonly HashSet<NativeRow> Rows = new HashSet<NativeRow>();
            public bool OracleEqual, Selected; public string Reason, State, StateIssue;
            public double OracleMilliseconds;
        }
        sealed class MaterialSnapshot
        {
            public Material Source; public string Path, Name, EntityId, Json, EffectiveProperties;
            public JObject Input;
        }
        // Exactly the scalar header contract published in RuntimeSectors/index.
        // This independent DTO cannot decode terrain arrays or invoke the full
        // RoaSectorSurface editor catalog. Header values are checked against the
        // saved canonical owner before any local-source selection/oracle.
        sealed class Header
        {
            public string zoneId, locationId;
            public float width, depth, mapMinX, mapMinY, mapSpan, gain, datum;
        }
        static Header[] ReadHeaders()
        {
            Need(new FileInfo(HeaderIndex).Length > 0 && new FileInfo(HeaderIndex).Length <= 65536,
                "runtime scalar index exceeds the reviewed64KiB bound");
            using var input = File.OpenText(HeaderIndex);
            using var reader = new Newtonsoft.Json.JsonTextReader(input) { MaxDepth = 8 };
            var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Need(!reader.Read(), "trailing runtime index root content");
            Need(root.Properties().Count() == 1 && root["profiles"] is JArray, "unexpected runtime index root");
            var rows = (JArray)root["profiles"]; Need(rows.Count == 197, "runtime scalar index does not cover197 canonical owners");
            var keys = new HashSet<string>(new[] { "zoneId", "locationId", "width", "depth", "mapMinX", "mapMinY", "mapSpan", "gain", "datum" }, StringComparer.Ordinal);
            var zones = new HashSet<string>(StringComparer.Ordinal); var locations = new HashSet<string>(StringComparer.Ordinal);
            float Number(JObject row, string key)
            {
                var value = row[key]; Need(value != null && (value.Type == JTokenType.Integer || value.Type == JTokenType.Float), "non-numeric scalar header " + key);
                float result = value.Value<float>(); Need(!float.IsNaN(result) && !float.IsInfinity(result), "nonfinite scalar header " + key); return result;
            }
            var result = new List<Header>(rows.Count);
            foreach (var token in rows)
            {
                var row = token as JObject;
                Need(row != null && row.Properties().Count() == keys.Count && row.Properties().All(item => keys.Contains(item.Name)), "unexpected runtime header shape");
                Need(row["zoneId"].Type == JTokenType.String && row["locationId"].Type == JTokenType.String, "missing runtime header identity");
                string zone = row.Value<string>("zoneId"), location = row.Value<string>("locationId");
                Need(!string.IsNullOrEmpty(zone) && !string.IsNullOrEmpty(location) && zones.Add(zone) && locations.Add(location), "duplicate/empty runtime header identity");
                var item = new Header { zoneId = zone, locationId = location, width = Number(row, "width"), depth = Number(row, "depth"),
                    mapMinX = Number(row, "mapMinX"), mapMinY = Number(row, "mapMinY"), mapSpan = Number(row, "mapSpan"), gain = Number(row, "gain"), datum = Number(row, "datum") };
                Need(item.width > 0 && item.depth > 0 && item.gain > 0 && Same(item.mapSpan, 20f), "invalid reviewed overview scalar dimensions");
                result.Add(item);
            }
            return result.ToArray();
        }
        static void ValidateHeaderOwner(Header header, RoaWorldMapSectorAppearance owner)
        {
            Need(owner != null && owner.name == header.zoneId + "_LocalAppearance"
                && Same(owner.MapMin.x, header.mapMinX) && Same(owner.MapMin.y, header.mapMinY)
                && Same(owner.MapMax.x, header.mapMinX + 20f) && Same(owner.MapMax.y, header.mapMinY + 20f), "runtime scalar header/canonical map bounds mismatch");
            var expected = new Vector3((header.mapMinX + 10 - 190) * .1f, header.datum, (150 - header.mapMinY - 10) * .1f);
            Need(Same(owner.transform.localPosition, expected) && Same(owner.transform.localRotation, Quaternion.identity)
                && Same(owner.transform.localScale, Vector3.one / header.gain), "runtime scalar header/canonical exact local TRS mismatch");
            Need(Same(header.width, header.gain * 2f) && Same(header.depth, header.gain * 2f),
                "runtime scalar dimensions do not match the reviewed two-unit overview footprint");
        }
        sealed class Job : IDisposable
        {
            readonly SceneSetup[] _setup = EditorSceneManager.GetSceneManagerSetup();
            readonly Object[] _selection = Selection.objects;
            readonly int[] _dirty = EditorSceneManager.GetSceneManagerSetup()
                .Select(item => SceneManager.GetSceneByPath(item.path)).Where(scene => scene.IsValid())
                .Select(scene => scene.isDirty ? 1 : 0).ToArray();
            readonly Dictionary<string, string> _files = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, string> _imports = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<Mesh, string> _geometry = new Dictionary<Mesh, string>();
            readonly Dictionary<Material, MaterialSnapshot> _materials = new Dictionary<Material, MaterialSnapshot>();
            readonly List<Scene> _previews = new List<Scene>();
            readonly List<Object> _owned = new List<Object>();
            readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
            readonly int _initialBorrowedLeases = RoaBorrowedSurfaceHeight.LiveGeometryLeases;
            readonly long _initialBorrowedBytes = RoaBorrowedSurfaceHeight.LiveOwnedNativeBytes;
            string _phase; double _phaseStarted;
            readonly JObject _report = new JObject
            {
                ["schema"] = "roa.sharedNativeOverviewReconstructionProbe.v1", ["status"] = "RUNNING",
                ["utc"] = DateTime.UtcNow.ToString("o"), ["zones"] = new JArray(),
                ["production197Verified"] = false, ["productionClosureVerified"] = false,
                ["visualAcceptance"] = false, ["heapOrFpsAcceptance"] = false,
                ["canonicalSceneSaved"] = false, ["sourceAssetSaved"] = false, ["progress"] = new JArray(),
                ["sourceFileInputs"] = new JArray(), ["sourceImportInputs"] = new JObject(),
                ["sourceMeshInputs"] = new JArray(), ["sourceMaterialInputs"] = new JArray(),
                ["materialBoundaryFailures"] = new JArray(), ["materialBaselineWarmups"] = new JArray(),
                ["sourceSelections"] = new JArray(), ["oracleReadableCopies"] = new JArray(), ["failures"] = new JArray()
            };
            public readonly string Path = "Logs/game-quality-goal/shared-instance-reconstruction-" + Guid.NewGuid().ToString("N") + ".json";
            void Remember(string path)
            {
                if (string.IsNullOrEmpty(path) || path == "Resources/unity_builtin_extra" || path == "Library/unity default resources") return;
                Need(!path.StartsWith("Packages/", StringComparison.Ordinal), "unresolved package path must be handled explicitly: " + path);
                if (_files.ContainsKey(path)) return;
                _files.Add(path, Hash(path));
                ((JArray)_report["sourceFileInputs"]).Add(new JObject { ["path"] = path, ["sha256"] = _files[path], ["bytes"] = new FileInfo(path).Length });
                if (File.Exists(path + ".meta"))
                {
                    _files[path + ".meta"] = Hash(path + ".meta");
                    ((JArray)_report["sourceFileInputs"]).Add(new JObject { ["path"] = path + ".meta", ["sha256"] = _files[path + ".meta"] });
                }
                _report["boundFiles"] = JArray.FromObject(_files.Select(item => new { path = item.Key, sha256 = item.Value }));
                Save();
            }
            void ProtectAsset(string path)
            {
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal)) return;
                Remember(path); string current = AssetDatabase.GetAssetDependencyHash(path).ToString();
                if (_imports.TryGetValue(path, out string before)) Need(before == current, "protected import/dependency hash changed before repeated use: " + path);
                else _imports.Add(path, current);
                ((JObject)_report["sourceImportInputs"])[path] = _imports[path]; Save();
            }
            string Geometry(Mesh mesh)
            {
                Need(mesh != null && !EditorUtility.IsDirty(mesh), "missing or dirty source mesh");
                if (_geometry.TryGetValue(mesh, out string value)) return value;
                ProtectAsset(AssetDatabase.GetAssetPath(mesh));
                value = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh); _geometry.Add(mesh, value);
                ((JArray)_report["sourceMeshInputs"]).Add(new JObject { ["path"] = AssetDatabase.GetAssetPath(mesh),
                    ["name"] = mesh.name, ["entityId"] = mesh.GetEntityId().ToString(), ["isReadable"] = mesh.isReadable,
                    ["vertexCount"] = mesh.vertexCount, ["subMeshCount"] = mesh.subMeshCount,
                    ["rawBytes"] = Raw(mesh), ["geometrySHA256"] = value, ["dirtyBefore"] = EditorUtility.IsDirty(mesh) });
                Save(); return value;
            }
            bool TryReadableOracleCopy(Mesh source, List<Mesh> copies, out Mesh copy, out string issue)
            {
                copy = null; issue = null;
                var row = new JObject { ["sourceName"] = source.name, ["sourcePath"] = AssetDatabase.GetAssetPath(source),
                    ["sourceEntityId"] = source.GetEntityId().ToString(), ["sourceIsReadable"] = source.isReadable,
                    ["phase"] = _phase, ["status"] = "COPYING_OWNED_ORACLE_ONLY", ["nativeCandidateKeepsOriginalSource"] = true };
                ((JArray)_report["oracleReadableCopies"]).Add(row); Save();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    if (source.blendShapeCount != 0 || source.bindposes.Length != 0
                        || source.HasVertexAttribute(VertexAttribute.BlendWeight) || source.HasVertexAttribute(VertexAttribute.BlendIndices))
                    { issue = "unreadable source has unproved blend/bindpose metadata"; row["status"] = "FALLBACK_UNSUPPORTED_DEFORMATION"; return false; }
                    // These are borrowed read-only views of source Mesh storage
                    // (Allocator.None), not allocations owned by this diagnostic.
                    // Inspect lengths synchronously; never dispose or retain them.
                    var counts = source.GetBonesPerVertex(); var weights = source.GetAllBoneWeights();
                    row["bonesPerVertexLength"] = counts.Length; row["allBoneWeightsLength"] = weights.Length;
                    row["skinArrayOwnership"] = "borrowed-source-Mesh-views-never-disposed";
                    if (counts.Length != 0 || weights.Length != 0)
                    { issue = "unreadable source has unproved variable skin-weight arrays"; row["status"] = "FALLBACK_UNSUPPORTED_DEFORMATION"; return false; }
                    string expected = Geometry(source); row["sourceGeometrySHA256"] = expected;
                    var attributes = source.GetVertexAttributes();
                    using var lease = MeshUtility.AcquireReadOnlyMeshData(source); var input = lease[0];
                    copy = new Mesh { name = source.name }; copies.Add(copy); _owned.Add(copy);
                    Mesh target = copy;
                    copy.SetVertexBufferParams(source.vertexCount, attributes);
                    var flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
                    if (copy.vertexBufferCount != source.vertexBufferCount || !copy.GetVertexAttributes().SequenceEqual(attributes))
                    { issue = "SetVertexBufferParams normalized the original attribute declaration/stream count"; row["status"] = "FALLBACK_UNKNOWN_LAYOUT"; return false; }
                    for (int stream = 0; stream < source.vertexBufferCount; stream++)
                    {
                        if (copy.GetVertexBufferStride(stream) != source.GetVertexBufferStride(stream)
                            || attributes.Where(attribute => attribute.stream == stream)
                                .Any(attribute => target.GetVertexAttributeOffset(attribute.attribute) != source.GetVertexAttributeOffset(attribute.attribute)))
                        { issue = "SetVertexBufferParams normalized original stream stride/padding/offsets"; row["status"] = "FALLBACK_UNKNOWN_LAYOUT"; return false; }
                        var bytes = input.GetVertexData<byte>(stream);
                        if (bytes.Length != checked(copy.vertexCount * copy.GetVertexBufferStride(stream)))
                        { issue = "original raw vertex buffer length includes unsupported padding/slots"; row["status"] = "FALLBACK_UNKNOWN_LAYOUT"; return false; }
                        copy.SetVertexBufferData(bytes, 0, 0, bytes.Length, stream, flags);
                    }
                    if (source.indexFormat == IndexFormat.UInt16)
                    {
                        var indices = input.GetIndexData<ushort>(); copy.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
                        copy.SetIndexBufferData(indices, 0, 0, indices.Length, flags);
                    }
                    else if (source.indexFormat == IndexFormat.UInt32)
                    {
                        var indices = input.GetIndexData<uint>(); copy.SetIndexBufferParams(indices.Length, IndexFormat.UInt32);
                        copy.SetIndexBufferData(indices, 0, 0, indices.Length, flags);
                    }
                    else { issue = "unknown index format"; row["status"] = "FALLBACK_UNKNOWN_LAYOUT"; return false; }
                    copy.subMeshCount = source.subMeshCount;
                    for (int sub = 0; sub < source.subMeshCount; sub++) copy.SetSubMesh(sub, source.GetSubMesh(sub), flags);
                    copy.bounds = source.bounds;
                    string actual = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(copy);
                    row["copyGeometrySHA256"] = actual; row["copyIsReadable"] = copy.isReadable;
                    row["copyRawBytes"] = Raw(copy);
                    if (!copy.isReadable || actual != expected)
                    { issue = "owned readable copy did not preserve exact raw mesh fingerprint"; row["status"] = "FALLBACK_RAW_COPY_NOT_EXACT"; return false; }
                    row["status"] = "EXACT_READABLE_ORACLE_COPY_ONLY"; row["sourceUnchanged"] = !EditorUtility.IsDirty(source)
                        && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source) == expected;
                    if (!row.Value<bool>("sourceUnchanged"))
                    { row["status"] = "FAIL_SOURCE_CHANGED"; Save(); Need(false, "source was changed while copying its raw buffers: " + source.name + "; path=" + AssetDatabase.GetAssetPath(source)); }
                    return true;
                }
                catch (Exception error) when (!(error is OutOfMemoryException))
                {
                    if (row.Value<string>("status") == "FAIL_SOURCE_CHANGED") throw;
                    issue = "owned raw copy failed: " + error.Message; row["status"] = "FALLBACK_ORACLE_COPY_EXCEPTION"; row["error"] = error.ToString(); return false;
                }
                finally { row["issue"] = issue; row["elapsedMs"] = timer.Elapsed.TotalMilliseconds; Save(); }
            }
            static JObject MaterialDescription(Material material)
            {
                bool missing = material == null;
                var result = new JObject { ["unityNull"] = missing };
                if (missing) return result;
                try
                {
                    result["name"] = material.name; result["path"] = AssetDatabase.GetAssetPath(material);
                    result["entityId"] = material.GetEntityId().ToString(); result["contains"] = AssetDatabase.Contains(material);
                    result["persistent"] = EditorUtility.IsPersistent(material); result["dirty"] = EditorUtility.IsDirty(material);
                    result["json"] = EditorJsonUtility.ToJson(material);
                }
                catch (Exception error) { result["descriptionError"] = error.ToString(); }
                return result;
            }
            static JArray EffectiveMaterialProperties(Material material)
            {
                // Inspector-native read APIs resolve missing saved entries to the
                // shader defaults. Never invoke a ShaderGUI or any property setter.
                MaterialProperty[] properties = MaterialEditor.GetMaterialProperties(new Object[] { material });
                Need(properties.Length <= 512 && properties.Select(item => item.name).Distinct(StringComparer.Ordinal).Count() == properties.Length,
                    "unbounded or duplicate shader property table: " + material.name);
                var result = new JArray();
                foreach (var property in properties)
                {
                    var row = new JObject { ["name"] = property.name, ["displayName"] = property.displayName,
                        ["type"] = property.propertyType.ToString(), ["flags"] = (int)property.propertyFlags, ["mixed"] = property.hasMixedValue };
                    switch (property.propertyType)
                    {
                        case ShaderPropertyType.Float:
                        case ShaderPropertyType.Range:
                            row["floatBits"] = BitConverter.SingleToInt32Bits(property.floatValue);
                            if (property.propertyType == ShaderPropertyType.Range)
                                row["rangeBits"] = JArray.FromObject(new[] { BitConverter.SingleToInt32Bits(property.rangeLimits.x), BitConverter.SingleToInt32Bits(property.rangeLimits.y) });
                            break;
                        case ShaderPropertyType.Int: row["intValue"] = property.intValue; break;
                        case ShaderPropertyType.Color:
                            Color color = property.colorValue;
                            row["colorBits"] = JArray.FromObject(new[] { BitConverter.SingleToInt32Bits(color.r), BitConverter.SingleToInt32Bits(color.g), BitConverter.SingleToInt32Bits(color.b), BitConverter.SingleToInt32Bits(color.a) });
                            break;
                        case ShaderPropertyType.Vector:
                            Vector4 vector = property.vectorValue;
                            row["vectorBits"] = JArray.FromObject(new[] { BitConverter.SingleToInt32Bits(vector.x), BitConverter.SingleToInt32Bits(vector.y), BitConverter.SingleToInt32Bits(vector.z), BitConverter.SingleToInt32Bits(vector.w) });
                            break;
                        case ShaderPropertyType.Texture:
                            Texture texture = property.textureValue; Vector2 scale = material.GetTextureScale(property.name), offset = material.GetTextureOffset(property.name);
                            row["textureEntityId"] = texture == null ? null : texture.GetEntityId().ToString();
                            row["texturePath"] = texture == null ? null : AssetDatabase.GetAssetPath(texture);
                            row["scaleOffsetBits"] = JArray.FromObject(new[] { BitConverter.SingleToInt32Bits(scale.x), BitConverter.SingleToInt32Bits(scale.y), BitConverter.SingleToInt32Bits(offset.x), BitConverter.SingleToInt32Bits(offset.y) });
                            break;
                        default: Need(false, "unsupported shader property type: " + property.propertyType); break;
                    }
                    result.Add(row);
                }
                return result;
            }
            static JArray VerifyReadOnlyInitialization(Material material, string before, string after)
            {
                var additions = new JArray();
                if (before == after) return additions;
                // The retained actual failure proves just this one lazy native
                // default-fill case. Do not turn preparation into an allowance for
                // arbitrary imported-material changes, keyword upgrades or setters.
                const string shaderPath = "Assets/Art/Kromka/Shaders/KromkaGlobalWater.shader";
                Need(material.shader != null && AssetDatabase.GetAssetPath(material.shader) == shaderPath
                    && AssetDatabase.AssetPathToGUID(shaderPath) == "a0cd61955c2c62748838b234ba8dfc70",
                    "unproved material JSON change during read-only baseline preparation: " + material.name);
                var initial = JObject.Parse(before); var current = JObject.Parse(after);
                Need(initial["Material"]?["m_SavedProperties"]?["m_Floats"] is JArray
                    && current["Material"]?["m_SavedProperties"]?["m_Floats"] is JArray,
                    "unexpected material serialization for proved water default initialization");
                var original = (JArray)initial["Material"]["m_SavedProperties"]["m_Floats"];
                var values = (JArray)current["Material"]["m_SavedProperties"]["m_Floats"];
                foreach (string name in new[] { "_LocalRiverFlow", "_ShoreBothSides" })
                {
                    if (original.Any(item => item.Value<string>("first") == name)) continue;
                    var inserted = values.Where(item => item.Value<string>("first") == name).ToArray();
                    if (inserted.Length == 0) continue;
                    int index = material.shader.FindPropertyIndex(name);
                    Need(inserted.Length == 1 && index >= 0 && material.shader.GetPropertyType(index) == ShaderPropertyType.Range
                        && BitConverter.SingleToInt32Bits(material.shader.GetPropertyDefaultFloatValue(index)) == 0
                        && inserted[0] is JObject entry && entry.Properties().Count() == 2
                        && BitConverter.SingleToInt32Bits(inserted[0].Value<float>("second")) == 0,
                        "water initialization differs from its exact declared zero default: " + name);
                    additions.Add(new JObject { ["name"] = name, ["shaderDefaultBits"] = 0, ["addedValueBits"] = 0 });
                    inserted[0].Remove();
                }
                Need(additions.Count > 0 && JToken.DeepEquals(initial, current),
                    "read-only preparation changed fields beyond the two proved water zero-default insertions: " + material.name);
                return additions;
            }
            void PrimeMaterialReferences(IEnumerable<Material> references, string stage)
            {
                Material[] materials = references.Where(item => item != null && AssetDatabase.Contains(item)).Distinct().ToArray();
                var pending = materials.Where(item => !_materials.ContainsKey(item)).ToArray();
                if (pending.Length == 0) { CheckMaterials("repeat-material-preflight:" + stage); return; }
                var warmups = new Dictionary<Material, JObject>();
                // Bind the complete saved source closure before asking the inspector
                // to resolve properties. Loading another material/shader must finish
                // before ANY new strict in-memory baseline is committed.
                foreach (var material in pending)
                {
                    JObject before = MaterialDescription(material);
                    var warmup = new JObject { ["stage"] = stage, ["path"] = AssetDatabase.GetAssetPath(material),
                        ["entityId"] = material.GetEntityId().ToString(), ["beforeRead"] = before, ["rounds"] = new JArray(),
                        ["noSourceSettersOrSaves"] = true };
                    warmups.Add(material, warmup); ((JArray)_report["materialBaselineWarmups"]).Add(warmup); Save();
                    Need(!before.Value<bool>("unityNull") && !before.Value<bool>("dirty") && before["descriptionError"] == null,
                        "missing/dirty material before read-only baseline preparation: " + material.name);
                    string path = AssetDatabase.GetAssetPath(material); ProtectAsset(path);
                    foreach (string dependency in AssetDatabase.GetDependencies(path, true)) ProtectAsset(dependency);
                }
                var previousJson = new Dictionary<Material, string>(); var previousProperties = new Dictionary<Material, string>();
                // Bounded whole-set passes, rather than one material at a time:
                // late shared shader/dependency reads may initialize earlier inputs.
                for (int pass = 0; pass < 3; pass++)
                    foreach (var material in pending)
                    {
                        JArray properties = EffectiveMaterialProperties(material);
                        foreach (string name in material.GetTexturePropertyNames())
                        {
                            Texture texture = material.GetTexture(name); if (texture == null) continue;
                            Need(!EditorUtility.IsDirty(texture), "dirty source texture during baseline preparation"); ProtectAsset(AssetDatabase.GetAssetPath(texture));
                        }
                        JObject after = MaterialDescription(material); string json = after.Value<string>("json");
                        string effective = properties.ToString(Newtonsoft.Json.Formatting.None);
                        var round = new JObject { ["pass"] = pass, ["dirty"] = after["dirty"]?.DeepClone(),
                            ["jsonSHA256"] = TextHash(json), ["effectivePropertiesSHA256"] = TextHash(effective) };
                        bool invalid = after.Value<bool>("unityNull") || after.Value<bool>("dirty") || after["descriptionError"] != null || json == null;
                        bool valuesChanged = pass > 0 && previousProperties[material] != effective;
                        bool rawUnstable = pass == 2 && previousJson[material] != json;
                        if (pass == 2 || invalid || valuesChanged || rawUnstable)
                        { round["afterRead"] = after; round["properties"] = properties; }
                        ((JArray)warmups[material]["rounds"]).Add(round); Save();
                        Need(!invalid,
                            "read-only material preparation produced missing/dirty input: " + material.name);
                        Need(!valuesChanged,
                            "effective shader values changed during read-only baseline preparation: " + material.name);
                        Need(!rawUnstable,
                            "material raw/effective properties did not stabilize in bounded read-only preflight: " + material.name);
                        previousJson[material] = json; previousProperties[material] = effective;
                    }
                foreach (var material in pending)
                {
                    JObject warmup = warmups[material]; JObject before = MaterialDescription(material);
                    var snapshot = new MaterialSnapshot { Source = material, Path = before.Value<string>("path"), Name = before.Value<string>("name"),
                        EntityId = before.Value<string>("entityId"), Json = before.Value<string>("json"), EffectiveProperties = previousProperties[material] };
                    Need(snapshot.Json == previousJson[material], "material changed before baseline commit: " + snapshot.Name);
                    warmup["rawChangedDuringReadOnlyPreparation"] = warmup["beforeRead"].Value<string>("json") != snapshot.Json;
                    warmup["permittedLazyDefaultAdditions"] = VerifyReadOnlyInitialization(material, warmup["beforeRead"].Value<string>("json"), snapshot.Json);
                    warmup["stableFinalTwoPasses"] = true; warmup["finalJsonSHA256"] = TextHash(snapshot.Json);
                    snapshot.Input = new JObject { ["path"] = snapshot.Path, ["name"] = snapshot.Name, ["entityId"] = snapshot.EntityId,
                        ["registeredPhase"] = _phase, ["registeredElapsedMs"] = _clock.Elapsed.TotalMilliseconds, ["baselinePreparationStage"] = stage,
                        ["before"] = before, ["beforeJson"] = snapshot.Json, ["effectiveProperties"] = JArray.Parse(snapshot.EffectiveProperties) };
                    _materials.Add(material, snapshot); ((JArray)_report["sourceMaterialInputs"]).Add(snapshot.Input); Save();
                }
                CheckMaterials("after-material-baseline-preflight:" + stage);
            }
            string CheckMaterial(MaterialSnapshot snapshot, string stage)
            {
                string effective = null, propertyError = null;
                if (snapshot.Source != null)
                    try { effective = EffectiveMaterialProperties(snapshot.Source).ToString(Newtonsoft.Json.Formatting.None); }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { propertyError = error.ToString(); }
                JObject after = MaterialDescription(snapshot.Source);
                snapshot.Input["lastCheckedStage"] = stage;
                snapshot.Input["lastCheckedElapsedMs"] = _clock.Elapsed.TotalMilliseconds;
                bool missing = after.Value<bool>("unityNull"), dirty = after.Value<bool?>("dirty") ?? false;
                bool same = snapshot.Json != null && !missing && !dirty && after["descriptionError"] == null && after.Value<string>("json") == snapshot.Json
                    && propertyError == null && snapshot.EffectiveProperties == effective;
                if (same) return null;
                var witness = new JObject { ["stage"] = stage, ["elapsedMs"] = _clock.Elapsed.TotalMilliseconds,
                    ["sourceName"] = snapshot.Name, ["sourcePath"] = snapshot.Path, ["sourceEntityId"] = snapshot.EntityId,
                    ["before"] = snapshot.Input["before"].DeepClone(), ["after"] = after,
                    ["beforeJson"] = snapshot.Json, ["afterJson"] = after.Value<string>("json"), ["jsonEqual"] = after.Value<string>("json") == snapshot.Json,
                    ["beforeJsonSHA256"] = TextHash(snapshot.Json), ["afterJsonSHA256"] = TextHash(after.Value<string>("json")),
                    ["effectivePropertiesEqual"] = snapshot.EffectiveProperties == effective,
                    ["effectivePropertyReadError"] = propertyError,
                    ["beforeEffectiveProperties"] = JArray.Parse(snapshot.EffectiveProperties),
                    ["afterEffectiveProperties"] = effective == null ? null : JArray.Parse(effective),
                    ["unityNullAfter"] = missing, ["dirtyAfter"] = dirty };
                ((JArray)_report["materialBoundaryFailures"]).Add(witness);
                return "source material changed at " + stage + ": name=" + snapshot.Name + "; path=" + snapshot.Path
                    + "; entityId=" + snapshot.EntityId + "; unityNull=" + missing + "; dirty=" + dirty
                    + "; jsonEqual=" + (after.Value<string>("json") == snapshot.Json);
            }
            void CheckMaterials(string stage)
            {
                // A failed material still has its original identity/JSON preserved.
                // Save ALL complete witnesses in one cheap pass before throwing; never clear dirty,
                // reload, save, restore or mutate a source to make the check pass.
                var failures = new List<string>();
                foreach (var snapshot in _materials.Values)
                { string failure = CheckMaterial(snapshot, stage); if (failure != null) failures.Add(failure); }
                _report["lastMaterialCheck"] = new JObject { ["stage"] = stage, ["materials"] = _materials.Count,
                    ["failures"] = failures.Count, ["elapsedMs"] = _clock.Elapsed.TotalMilliseconds };
                Save(); Need(failures.Count == 0, string.Join("\n", failures));
            }
            void ProtectMaterial(Material material)
            {
                if (material == null || !AssetDatabase.Contains(material)) return;
                if (_materials.ContainsKey(material)) { CheckMaterials("repeat-source-registration:" + _phase); return; }
                PrimeMaterialReferences(new[] { material }, "late-material-reference:" + _phase);
            }
            static JObject Counters() => new JObject
            {
                ["borrowedLiveGeometryLeases"] = RoaBorrowedSurfaceHeight.LiveGeometryLeases,
                ["borrowedLiveOwnedNativeBytes"] = RoaBorrowedSurfaceHeight.LiveOwnedNativeBytes,
                ["heightRetainedBytes"] = RoaWorldMapPackedHeightCache.RetainedBytes,
                ["heightRetiringBytes"] = RoaWorldMapPackedHeightCache.RetiringBytes,
                ["heightReservedBytes"] = RoaWorldMapPackedHeightCache.ReservedBytes,
                ["heightAccountedBytes"] = RoaWorldMapPackedHeightCache.AccountedBytes,
                ["heightPendingLoads"] = RoaWorldMapPackedHeightCache.PendingLoads,
                ["heightPendingUnloads"] = RoaWorldMapPackedHeightCache.PendingUnloads,
                ["heightResidentOwners"] = RoaWorldMapPackedHeightCache.ResidentOwnerCount
                ,["legacyHeightCount"] = RoaWorldMapHeightCache.Count
                ,["legacyHeightRetainedBytes"] = RoaWorldMapHeightCache.RetainedBytes
                ,["legacyHeightReservedPrefetchBytes"] = RoaWorldMapHeightCache.ReservedPrefetchBytes
                ,["legacyHeightIndexedCount"] = RoaWorldMapHeightCache.IndexedCount
            };
            void Progress(string phase)
            {
                double now = _clock.Elapsed.TotalMilliseconds;
                var item = new JObject { ["phase"] = phase, ["elapsedMs"] = now,
                    ["previousPhase"] = _phase, ["previousPhaseMs"] = now - _phaseStarted, ["counters"] = Counters() };
                ((JArray)_report["progress"]).Add(item); _phase = phase; _phaseStarted = now;
                _report["phase"] = phase; _report["elapsedMs"] = now; _report["currentCounters"] = Counters(); Save();
                Debug.Log("[SHARED INSTANCE ORACLE] " + phase + "; elapsedMs=" + now.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                    + "; borrowedLeases=" + RoaBorrowedSurfaceHeight.LiveGeometryLeases + "; borrowedBytes=" + RoaBorrowedSurfaceHeight.LiveOwnedNativeBytes);
            }
            Scene Open(string path)
            {
                Progress("before-open-preview:" + path); ProtectAsset(path);
                var scene = EditorSceneManager.OpenPreviewScene(path); _previews.Add(scene); Progress("after-open-preview:" + path); return scene;
            }
            void Close(Scene scene, string label)
            {
                Exception failure = null;
                Progress("before-close-preview:" + label);
                try { CheckMaterials("before-preview-close:" + label); } catch (Exception error) { failure = error; }
                // A diagnostic material mismatch must not prevent closing our scene.
                try
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                    Need(!scene.IsValid() || !scene.isLoaded, "owned preview remained loaded after close: " + label);
                    _previews.Remove(scene);
                }
                catch (Exception error) { failure = failure == null ? error : new AggregateException(failure, error); }
                try { CheckMaterials("after-preview-close:" + label); } catch (Exception error) { failure = failure == null ? error : new AggregateException(failure, error); }
                Progress("after-close-preview:" + label);
                if (failure != null) throw failure;
            }
            void Save()
            { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)); File.WriteAllText(Path, _report.ToString() + "\n"); }
            void CheckBoundary()
            {
                _report["fullSourceBoundaryVerified"] = false;
                // Identity/dirty/JSON witnesses must survive a proven mismatch;
                // do not hash gigabytes of meshes before this inexpensive gate.
                CheckMaterials("before-full-source-boundary:" + _phase);
                foreach (var file in _files) Need(Hash(file.Key) == file.Value, "protected bytes changed: " + file.Key);
                foreach (var import in _imports) Need(AssetDatabase.GetAssetDependencyHash(import.Key).ToString() == import.Value,
                    "protected import/dependency hash changed: " + import.Key);
                foreach (var item in _geometry) Need(item.Key != null && !EditorUtility.IsDirty(item.Key)
                    && RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(item.Key) == item.Value, "source mesh changed");
                var current = EditorSceneManager.GetSceneManagerSetup();
                Need(current.Length == _setup.Length && current.Select((item, i) => item.path == _setup[i].path
                    && item.isLoaded == _setup[i].isLoaded && item.isActive == _setup[i].isActive).All(value => value), "authored scene setup changed");
                Need(Selection.objects.SequenceEqual(_selection), "selection changed");
                var dirty = current.Select(item => SceneManager.GetSceneByPath(item.path)).Where(scene => scene.IsValid())
                    .Select(scene => scene.isDirty ? 1 : 0).ToArray();
                Need(dirty.SequenceEqual(_dirty), "original scene dirty state changed");
                _report["fullSourceBoundaryVerified"] = true; Save();
            }
            public void Execute()
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling
                    && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer, "idle owned Edit-mode execution required");
                Need(Hash(Generator) == GeneratorSHA && Hash(KromkaLocationSceneCatalog.WorldMapScenePath) == MapSHA
                    && Hash(GeometryReader) == GeometryReaderSHA && Hash(SceneCatalog) == SceneCatalogSHA
                    && Hash(RuntimeCatalog) == RuntimeCatalogSHA && Hash(HeaderIndex) == HeaderIndexSHA
                    && Hash(HeaderIndex + ".meta") == HeaderIndexMetaSHA, "draft source/header contract is stale");
                Progress("before-source-boundary-snapshot");
                foreach (string path in new[] { Generator, GeometryReader, SceneCatalog, RuntimeCatalog }) Remember(path);
                Remember("../data/kromka/sector-surfaces.json");
                // Stream hash the full authoring file; never create its Unity
                // TextAsset/string/decoded DTOs for this scalar-only diagnostic.
                Remember(FullAuthoringCatalog); ProtectAsset(HeaderIndex);
                Progress("before-bounded-runtime-header-read"); var headers = ReadHeaders();
                _report["scalarHeaders"] = new JObject { ["path"] = HeaderIndex, ["sha256"] = HeaderIndexSHA,
                    ["metaSHA256"] = HeaderIndexMetaSHA, ["bytes"] = new FileInfo(HeaderIndex).Length, ["rows"] = headers.Length,
                    ["runtimeCatalogCode"] = RuntimeCatalog, ["runtimeCatalogSHA256"] = RuntimeCatalogSHA,
                    ["fullAuthoringCatalog"] = FullAuthoringCatalog, ["fullAuthoringCatalogSHA256"] = _files[FullAuthoringCatalog],
                    ["fullCatalogUnityTextAssetLoaded"] = false, ["fullProfileDecoded"] = false };
                Progress("after-bounded-runtime-header-read");
                foreach (string path in Directory.GetFiles("ProjectSettings", "*", SearchOption.AllDirectories)) Remember(path);
                _report["generatorSHA256"] = GeneratorSHA; _report["canonicalSceneSHA256"] = MapSHA;
                var mapScene = Open(KromkaLocationSceneCatalog.WorldMapScenePath);
                var map = mapScene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
                Need(map.SectorAppearances.Length == 197, "full current197 source owners missing");
                foreach (string zone in Zones)
                {
                    var profile = headers.Single(item => item.zoneId == zone);
                    var owner = map.SectorAppearances.Single(item => item.name == zone + "_LocalAppearance");
                    ValidateHeaderOwner(profile, owner);
                    var sourceScene = Open(KromkaLocationSceneCatalog.ScenePath(profile.locationId));
                    var location = sourceScene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                    string repository = Directory.GetParent(Application.dataPath).Parent.FullName;
                    string definition = System.IO.Path.Combine(repository, profile.locationId == profile.zoneId
                        ? "data/zones/authored/" + profile.zoneId + ".json" : "data/locations/" + profile.locationId + ".json");
                    Need(new FileInfo(definition).Length > 0 && new FileInfo(definition).Length <= 2 * 1024 * 1024,
                        "selected actual location definition exceeds reviewed2MiB bound");
                    Remember(definition); var city = JObject.Parse(File.ReadAllText(definition));
                    Need(location.LocationId == profile.locationId && city.Value<string>("id") == profile.locationId
                        && city["map"] is JObject dimensions && dimensions["width"] != null && dimensions["depth"] != null
                        && Same(dimensions.Value<float>("width"), profile.width) && Same(dimensions.Value<float>("depth"), profile.depth),
                        "runtime scalar header/local authored identity or dimensions mismatch");
                    // Use the exact existing municipal-workshop preview helper on an owned
                    // local preview. Do not call Bake, paint, Save or private MergeArchitecture.
                    Progress("before-workshop-preview:" + zone);
                    var helper = typeof(RoaWorldSurfaceBaker).GetMethod("AddPublicWorkshopPreview", BindingFlags.NonPublic | BindingFlags.Static);
                    Need(helper != null, "pinned workshop selector helper missing"); helper.Invoke(null, new object[] { location, city });
                    var row = Zone(profile, owner, location, sourceScene); ((JArray)_report["zones"]).Add(row); Save();
                    Close(sourceScene, zone);
                }
                Progress("before-final-source-boundary-check");
                CheckBoundary();
                int reconstructed = ((JArray)_report["zones"]).Sum(row => row.Value<int>("replacedGroups"));
                _report["status"] = reconstructed > 0 ? "PASS_ACCOUNTING_AND_EXACT_RECONSTRUCTION_SUBSET_ONLY" : "ACCOUNTING_COMPLETE_NO_NATIVE_RECONSTRUCTION_ADMITTED";
                _report["nativeReconstructionAdmitted"] = reconstructed > 0;
                _report["boundFiles"] = JArray.FromObject(_files.Select(item => new { path = item.Key, sha256 = item.Value }));
                _report["limits"] = JArray.FromObject(new[] {
                    "Only actual two-heavy source zones. Unmatched saved groups remain complete original fallback; no geometry omitted.",
                    "Exact native CombineMeshes equality is an oracle for vertex/index/layout/bounds/TRS/material grouping, not a GPU image proof.",
                    "Native shared references plus instance transforms do not prove primitive-ID/vertex-ID/object-space shader equivalence, culling or draw-call budget. Unsupported probes/lightmaps/state retain fallback.",
                    "Unique source raw bytes are arithmetic, not process/WASM/GPU heap measurements. Actual bundle/dependency residency remains required.",
                    "Procedural merged bridges and transient/material-mismatched groups remain fallback; no claim of reverse factorization into cubes.",
                    "No production publisher/runtime/base closure/WebGL/FPS acceptance." }); Save();
            }
            List<MeshRenderer> SelectSources(Header profile, RoaUnityLocationScene location, Scene local)
            {
                var result = new List<MeshRenderer>(); var significant = new Dictionary<KromkaPlacedObjectAuthoring, bool>();
                // Exact selector from pinned RoaWorldSurfaceBaker443–473. Last authored
                // LOD is reused without any new approximation or transform resizing.
                // First find the exact renderer closure without material-property
                // reads. Unselected decoration must not be initialized merely to
                // decide whether it contributes to the accepted overview.
                foreach (var source in local.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MeshRenderer>(true)))
                {
                    if (source == location.GroundRenderer || source == location.GroundRenderer.GetComponent<RoaBridgeGroundCut>()?.VisualRenderer
                        || !source.enabled || !source.gameObject.activeInHierarchy
                        || Parents(source.transform).Any(at => (at.gameObject.hideFlags & HideFlags.DontSaveInEditor) != 0)) continue;
                    var filter = source.GetComponent<MeshFilter>(); if (filter == null || filter.sharedMesh == null) continue;
                    bool infrastructure = source.GetComponentInParent<RoaSectorSurface>() != null
                        || Parents(source.transform).Any(at => at.name == "SectorSurface_AUTHORED")
                        || source.GetComponentInParent<RoaDamRoadWaterProjection>() != null || source.GetComponentInParent<RoaDamRoadRailProjection>() != null
                        || source.GetComponentInParent<RoaSectorRailInfrastructure>() != null || source.GetComponentInParent<RoaOilExtraction>() != null
                        || source.GetComponentInParent<RoaWaterCistern>() != null || source.GetComponentInParent<RoaStvorHydraulicInfrastructure>() != null;
                    infrastructure |= source.name == "SectorWater_DamFaceJoin"
                        && location.GroundRenderer.GetComponent<RoaDamExcavationSource>()?.WaterJoin == filter.sharedMesh;
                    var placed = source.GetComponentInParent<KromkaPlacedObjectAuthoring>(); bool landmark = false;
                    if (placed != null && !placed.GameplayTags.Contains("scatter"))
                    {
                        if (!significant.TryGetValue(placed, out landmark))
                        {
                            var renderers = placed.GetComponentsInChildren<MeshRenderer>(true);
                            Bounds bounds = renderers.Length > 0 ? renderers[0].bounds : new Bounds();
                            foreach (var part in renderers) bounds.Encapsulate(part.bounds);
                            landmark = placed.Role == "landmark" || placed.Role == "roof" || placed.GameplayTags.Contains("solar")
                                || RoaOilExtraction.IsOilController(placed) || Mathf.Max(bounds.size.x, bounds.size.z) > 4 && bounds.size.y > 2;
                            significant.Add(placed, landmark);
                        }
                    }
                    if (!infrastructure && !landmark) continue;
                    var lod = source.GetComponentInParent<LODGroup>();
                    if (lod != null && lod.GetLODs().Length > 0 && !lod.GetLODs().Last().renderers.Contains(source)) continue;
                    if (Parents(source.transform).Any(at => at.name.Contains("Boundary") || at.name.Contains("EdgeFrame"))) continue;
                    if (source.bounds.max.x < -profile.width / 2 || source.bounds.min.x > profile.width / 2
                        || source.bounds.max.z < -profile.depth / 2 || source.bounds.min.z > profile.depth / 2) continue;
                    result.Add(source);
                }
                return result;
            }
            List<NativeRow> ReadSelectedSources(IReadOnlyList<MeshRenderer> selected)
            {
                var result = new List<NativeRow>();
                foreach (var source in selected)
                {
                    Mesh mesh = source.GetComponent<MeshFilter>().sharedMesh; Material[] materials = source.sharedMaterials;
                    bool special = source.name.StartsWith("TesmaRiver", StringComparison.Ordinal) || source.name.StartsWith("SectorWater", StringComparison.Ordinal)
                        || source.name == RoaSectorRailInfrastructure.CoverName;
                    bool identity = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long id)
                        && !string.IsNullOrEmpty(guid) && AssetDatabase.Contains(mesh);
                    if (identity) Geometry(mesh);
                    foreach (var material in materials) ProtectMaterial(material);
                    bool reusable = identity && !special && materials.Length == mesh.subMeshCount
                        && materials.All(material => material != null && AssetDatabase.Contains(material) && material.renderQueue <= 2500)
                        && mesh.blendShapeCount == 0 && mesh.bindposes.Length == 0
                        && !mesh.HasVertexAttribute(VertexAttribute.BlendWeight) && !mesh.HasVertexAttribute(VertexAttribute.BlendIndices)
                        && source.additionalVertexStreams == null && !source.HasPropertyBlock();
                    result.Add(new NativeRow { Source = source, Mesh = mesh, Materials = materials, NativeReusable = reusable,
                        Identity = identity ? guid + ":" + id : null, Position = source.transform.position,
                        Rotation = source.transform.rotation, Scale = source.transform.lossyScale });
                }
                return result;
            }
            JObject Zone(Header profile, RoaWorldMapSectorAppearance owner, RoaUnityLocationScene location, Scene local)
            {
                Progress("before-selector:" + profile.zoneId);
                var map = owner.GetComponentInParent<RoaUnityGlobalMapScene>(true);
                Need(map != null && owner.transform.parent != null && owner.gameObject.scene == map.gameObject.scene
                    && owner.transform.IsChildOf(map.transform) && _previews.Contains(owner.gameObject.scene), "overview owner is outside the owned map preview");
                var accepted = owner.GetComponentsInChildren<MeshRenderer>(true)
                    .Where(item => item.transform.parent == owner.transform && item.name.StartsWith("SectorArchitecture_", StringComparison.Ordinal)).ToArray();
                Need(accepted.Length > 0, "missing saved architecture");
                var selected = SelectSources(profile, location, local);
                // All material refs used by either the oracle or the retained
                // saved fallback are prepared and guarded. This is an exact
                // selector boundary, never a material-name/dirty-state exclusion.
                var required = accepted.SelectMany(item => item.sharedMaterials)
                    .Concat(selected.SelectMany(item => item.sharedMaterials)).Where(item => item != null).Distinct().ToArray();
                var persistent = required.Where(AssetDatabase.Contains).ToArray();
                var selection = new JObject { ["zone"] = profile.zoneId,
                    ["selectedSourceRenderers"] = selected.Count, ["acceptedSavedRenderers"] = accepted.Length,
                    ["requiredUniqueMaterials"] = required.Length, ["requiredPersistentMaterials"] = persistent.Length,
                    ["transientMaterialsRetainUnsupportedReusePolicy"] = required.Length - persistent.Length,
                    ["selectorBeforeMaterialPropertyReads"] = true, ["allRequiredPersistentMaterialRefsGuarded"] = false,
                    ["selectedRenderers"] = new JArray(selected.Select(item => new JObject { ["name"] = item.name,
                        ["entityId"] = item.GetEntityId().ToString(), ["meshPath"] = AssetDatabase.GetAssetPath(item.GetComponent<MeshFilter>().sharedMesh) })),
                    ["requiredMaterials"] = new JArray(persistent.Select(item => new JObject { ["name"] = item.name,
                        ["path"] = AssetDatabase.GetAssetPath(item), ["entityId"] = item.GetEntityId().ToString() })) };
                ((JArray)_report["sourceSelections"]).Add(selection);
                Save(); Progress("after-renderer-selection:" + profile.zoneId);
                Progress("before-material-baseline-preflight:" + profile.zoneId);
                PrimeMaterialReferences(persistent, profile.zoneId);
                selection["allRequiredPersistentMaterialRefsGuarded"] = persistent.All(_materials.ContainsKey); Save();
                Need(selection.Value<bool>("allRequiredPersistentMaterialRefsGuarded"), "required material closure is not fully guarded");
                Progress("after-material-baseline-preflight:" + profile.zoneId);
                var rows = ReadSelectedSources(selected); var groups = new Dictionary<Material, Group>();
                Progress("after-selector:" + profile.zoneId);
                CheckMaterials("after-selector:" + profile.zoneId);
                // Copy only the current overview owner's local TRS under its actual
                // parent, to reproduce the native matrix operations in MergeArchitecture.
                var host = new GameObject("OwnedSharedInstanceOracle"); _owned.Add(host); SceneManager.MoveGameObjectToScene(host, owner.gameObject.scene);
                host.transform.SetParent(owner.transform.parent, false); host.transform.localPosition = owner.transform.localPosition;
                host.transform.localRotation = owner.transform.localRotation; host.transform.localScale = owner.transform.localScale;
                host.layer = owner.gameObject.layer; host.SetActive(owner.gameObject.activeSelf);
                Need(host.scene == owner.gameObject.scene && host.transform.parent == owner.transform.parent
                    && Same(host.transform.localPosition, owner.transform.localPosition) && Same(host.transform.localRotation, owner.transform.localRotation)
                    && Same(host.transform.localScale, owner.transform.localScale) && Same(host.transform.localToWorldMatrix, owner.transform.localToWorldMatrix)
                    && host.activeInHierarchy == owner.gameObject.activeInHierarchy, "owned oracle root changed exact overview frame/activation");
                foreach (var row in rows)
                {
                    var child = new GameObject(row.Source.name); child.transform.SetParent(host.transform, false);
                    child.transform.localPosition = row.Position; child.transform.localRotation = row.Rotation; child.transform.localScale = row.Scale;
                    child.layer = owner.gameObject.layer;
                    child.AddComponent<MeshFilter>().sharedMesh = row.Mesh;
                    var nativeRenderer = child.AddComponent<MeshRenderer>(); row.Candidate = nativeRenderer; nativeRenderer.sharedMaterials = row.Materials;
                    nativeRenderer.shadowCastingMode = ShadowCastingMode.Off;
                    Need(child.GetComponent<MeshFilter>().sharedMesh == row.Mesh && nativeRenderer.sharedMaterials.SequenceEqual(row.Materials),
                        "native shared mesh/material references changed");
                    row.CombineFrame = host.transform.worldToLocalMatrix * child.transform.localToWorldMatrix;
                    if (row.Materials.Length == 0) { row.NativeReusable = false; continue; }
                    for (int sub = 0; sub < row.Mesh.subMeshCount; sub++)
                    {
                        var material = row.Materials[Mathf.Min(sub, row.Materials.Length - 1)]; if (material == null) continue;
                        if (!groups.TryGetValue(material, out var group)) groups.Add(material, group = new Group { Material = material });
                        group.Parts.Add(new CombineInstance { mesh = row.Mesh, subMeshIndex = sub, transform = row.CombineFrame }); group.Rows.Add(row);
                    }
                }
                var details = new JArray(); var consumed = new HashSet<MeshRenderer>();
                foreach (var group in groups.Values)
                {
                    var matches = accepted.Where(item => item.sharedMaterials.Length == 1 && item.sharedMaterial == group.Material).ToArray();
                    if (matches.Length != 1) { group.Reason = "no unique exact persistent material match"; continue; }
                    group.Accepted = matches[0]; Need(consumed.Add(group.Accepted), "saved group consumed twice");
                    Mesh saved = group.Accepted.GetComponent<MeshFilter>().sharedMesh; string original = Geometry(saved);
                    group.State = RendererState(group.Accepted); group.StateIssue = UnsupportedRenderer(group.Accepted, owner, saved);
                    Progress("before-oracle:" + profile.zoneId + ":" + group.Accepted.name);
                    CheckMaterials("before-oracle:" + profile.zoneId + ":" + group.Accepted.name);
                    var oracleTimer = System.Diagnostics.Stopwatch.StartNew();
                    var copies = new List<Mesh>(); var copied = new Dictionary<Mesh, Mesh>(); Mesh oracle = null;
                    try
                    {
                        var parts = group.Parts.ToArray(); bool prepared = true;
                        for (int i = 0; i < parts.Length; i++)
                        {
                            Mesh originalSource = parts[i].mesh; if (originalSource.isReadable) continue;
                            if (!copied.TryGetValue(originalSource, out Mesh readable))
                            {
                                if (!TryReadableOracleCopy(originalSource, copies, out readable, out string issue))
                                { prepared = false; group.Reason = "complete saved fallback: " + issue + "; source=" + originalSource.name; break; }
                                copied.Add(originalSource, readable);
                            }
                            parts[i].mesh = readable;
                        }
                        if (!prepared) continue;
                        oracle = new Mesh { name = saved.name, indexFormat = IndexFormat.UInt32 }; _owned.Add(oracle);
                        oracle.CombineMeshes(parts, true, true);
                        group.OracleEqual = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(oracle) == original;
                        group.Selected = group.OracleEqual && group.StateIssue == null && group.Rows.All(row => row.NativeReusable);
                        group.Reason = group.Selected ? "exact native reconstruction" : group.OracleEqual
                            ? group.StateIssue ?? "exact reconstruction but transient/special/unsupported native reuse" : "full raw oracle differs";
                    }
                    finally
                    {
                        if (oracle != null) { Object.DestroyImmediate(oracle); _owned.Remove(oracle); }
                        foreach (var copy in copies.AsEnumerable().Reverse())
                        { if (copy != null) Object.DestroyImmediate(copy); _owned.Remove(copy); }
                        group.OracleMilliseconds = oracleTimer.Elapsed.TotalMilliseconds;
                        Progress("after-oracle:" + profile.zoneId + ":" + group.Accepted.name);
                        CheckMaterials("after-oracle:" + profile.zoneId + ":" + group.Accepted.name);
                    }
                }
                // A source renderer has all submeshes/material passes. Admit it only
                // when every contributing saved group is replaced, to avoid duplicates
                // or dropping a material pass. Propagate until this closure is stable.
                bool changed;
                do
                {
                    changed = false;
                    foreach (var group in groups.Values.Where(item => item.Selected))
                        if (group.Rows.Any(row => groups.Values.Any(other => other.Rows.Contains(row) && !other.Selected)))
                        { group.Selected = false; group.Reason = "multi-material native renderer crosses retained fallback"; changed = true; }
                    foreach (var row in rows)
                    {
                        var passes = groups.Values.Where(group => group.Rows.Contains(row)).ToArray();
                        if (!passes.Any(group => group.Selected)) continue;
                        if (passes.Select(group => group.State).Distinct(StringComparer.Ordinal).Count() != 1)
                            foreach (var pass in passes.Where(group => group.Selected))
                            { pass.Selected = false; pass.Reason = "one native renderer cannot reproduce differing saved pass renderer states"; changed = true; }
                    }
                } while (changed);
                // Only owned candidate renderers are modified. Preserve all serialized
                // non-material fields plus explicit runtime state, and recheck identity.
                // Any unsupported state/copy result demotes whole contributing groups.
                foreach (var row in rows)
                {
                    var passes = groups.Values.Where(group => group.Selected && group.Rows.Contains(row)).ToArray(); if (passes.Length == 0) continue;
                    var template = passes[0].Accepted;
                    EditorUtility.CopySerialized(template, row.Candidate); row.Candidate.sharedMaterials = row.Materials;
                    row.Candidate.gameObject.SetActive(template.gameObject.activeSelf); row.Candidate.gameObject.layer = template.gameObject.layer;
                    GameObjectUtility.SetStaticEditorFlags(row.Candidate.gameObject, GameObjectUtility.GetStaticEditorFlags(template.gameObject));
                    row.Candidate.enabled = template.enabled; row.Candidate.forceRenderingOff = template.forceRenderingOff;
                    bool equal = RendererState(row.Candidate) == passes[0].State
                        && row.Candidate.GetComponent<MeshFilter>().sharedMesh == row.Mesh
                        && row.Candidate.sharedMaterials.SequenceEqual(row.Materials)
                        && Same(row.Candidate.transform.localPosition, row.Position) && Same(row.Candidate.transform.localRotation, row.Rotation)
                        && Same(row.Candidate.transform.localScale, row.Scale)
                        && Same(host.transform.worldToLocalMatrix * row.Candidate.transform.localToWorldMatrix, row.CombineFrame)
                        && Same(row.Candidate.localBounds, row.Mesh.bounds);
                    if (!equal) foreach (var pass in passes) { pass.Selected = false; pass.Reason = "owned native renderer/TRS/state copy did not verify exactly"; }
                }
                do
                {
                    changed = false;
                    foreach (var group in groups.Values.Where(item => item.Selected))
                        if (group.Rows.Any(row => groups.Values.Any(other => other.Rows.Contains(row) && !other.Selected)))
                        { group.Selected = false; group.Reason = "state-copy fallback propagated through multi-material closure"; changed = true; }
                } while (changed);
                var replaced = new HashSet<MeshRenderer>(groups.Values.Where(item => item.Selected).Select(item => item.Accepted));
                var instances = rows.Where(row => groups.Values.Any(group => group.Selected && group.Rows.Contains(row))).ToArray();
                Need(instances.All(row => row.NativeReusable), "unsupported native row admitted");
                var unique = instances.Select(row => row.Mesh).Distinct().ToArray();
                foreach (var renderer in accepted)
                {
                    Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh; Geometry(mesh);
                    foreach (var material in renderer.sharedMaterials) ProtectMaterial(material);
                    var group = groups.Values.SingleOrDefault(item => item.Accepted == renderer);
                    details.Add(new JObject { ["savedRenderer"] = renderer.name, ["savedMesh"] = mesh.name, ["savedRawBytes"] = Raw(mesh),
                        ["disposition"] = replaced.Contains(renderer) ? "exact-native-instance-reconstruction" : "retain-original-combined-fallback",
                        ["reason"] = group?.Reason ?? "no native source group (cover/generated road/water/transient material may require current saved fallback)",
                        ["oracleFullRawEqual"] = group?.OracleEqual ?? false, ["sourceRows"] = group?.Rows.Count ?? 0,
                        ["oracleElapsedMs"] = group?.OracleMilliseconds ?? 0, ["rendererStateIssue"] = group?.StateIssue,
                        ["rendererState"] = group?.State == null ? null : JObject.Parse(group.State) });
                }
                Need(details.Count == accepted.Length && details.Select(item => item.Value<string>("savedRenderer")).Distinct().Count() == accepted.Length,
                    "saved group accounting is not complete and unique");
                var instanceDetails = new JArray();
                foreach (var row in instances)
                    instanceDetails.Add(new JObject { ["sourceRenderer"] = row.Source.name, ["sourceIdentity"] = row.Identity,
                        ["sourcePath"] = AssetDatabase.GetAssetPath(row.Mesh), ["sourceMesh"] = row.Mesh.name,
                        ["sourceGeometrySHA256"] = Geometry(row.Mesh), ["localPosition"] = JArray.FromObject(new[] { row.Position.x, row.Position.y, row.Position.z }),
                        ["localRotation"] = JArray.FromObject(new[] { row.Rotation.x, row.Rotation.y, row.Rotation.z, row.Rotation.w }),
                        ["localScale"] = JArray.FromObject(new[] { row.Scale.x, row.Scale.y, row.Scale.z }),
                        ["nativeCombineMatrix"] = JArray.FromObject(MatrixBitsSource(row.CombineFrame)),
                        ["materialPaths"] = JArray.FromObject(row.Materials.Select(AssetDatabase.GetAssetPath)),
                        ["candidateRendererState"] = JObject.Parse(RendererState(row.Candidate)),
                        ["candidateActiveInHierarchy"] = row.Candidate.gameObject.activeInHierarchy,
                        ["existingAuthoredOverviewLodOnly"] = true });
                long before = accepted.Sum(item => Raw(item.GetComponent<MeshFilter>().sharedMesh));
                long fallback = accepted.Where(item => !replaced.Contains(item)).Sum(item => Raw(item.GetComponent<MeshFilter>().sharedMesh));
                long shared = unique.Sum(Raw);
                Object.DestroyImmediate(host); _owned.Remove(host);
                return new JObject { ["zone"] = profile.zoneId, ["selectedNativeSourceRenderers"] = rows.Count,
                    ["savedGroupCount"] = accepted.Length, ["replacedGroups"] = replaced.Count, ["fallbackGroups"] = accepted.Length - replaced.Count,
                    ["oracleExactGroups"] = groups.Values.Count(group => group.OracleEqual),
                    ["oracleExactSavedRawBytes"] = groups.Values.Where(group => group.OracleEqual).Sum(group => Raw(group.Accepted.GetComponent<MeshFilter>().sharedMesh)),
                    ["allSavedGroupsAccountedOnce"] = true, ["nativeInstanceCount"] = instances.Length, ["uniqueNativeMeshes"] = unique.Length,
                    ["savedCombinedRawBytes"] = before, ["retainedFallbackRawBytes"] = fallback,
                    ["uniqueNativeRawBytes"] = shared, ["candidateRawBytesIgnoringBundleDependencyClosure"] = checked(fallback + shared),
                    ["candidateRawSavingIgnoringDependencyClosure"] = checked(before - fallback - shared), ["groups"] = details, ["instances"] = instanceDetails };
            }
            public void Dispose()
            {
                Exception failure = null;
                try { Progress("before-cleanup-owned-objects"); } catch (Exception error) { failure = error; }
                foreach (var item in _owned.AsEnumerable().Reverse()) try { if (item != null) Object.DestroyImmediate(item); } catch (Exception error) { failure ??= error; }
                _owned.Clear();
                foreach (var scene in _previews.ToArray().Reverse()) try { if (scene.IsValid()) Close(scene, scene.path); } catch (Exception error) { failure ??= error; }
                _previews.Clear();
                try { CheckBoundary(); } catch (Exception error) { failure ??= error; }
                _report["cleanupComplete"] = failure == null; _report["cleanupError"] = failure?.ToString(); Save();
                _report["finalCounters"] = Counters();
                _report["borrowedLeaseDelta"] = RoaBorrowedSurfaceHeight.LiveGeometryLeases - _initialBorrowedLeases;
                _report["borrowedOwnedNativeByteDelta"] = RoaBorrowedSurfaceHeight.LiveOwnedNativeBytes - _initialBorrowedBytes;
                Progress("after-cleanup");
                if (failure != null) throw failure;
            }
            public void Fail(Exception error)
            {
                _report["status"] = "FAIL";
                if (_report["error"] == null) _report["error"] = error.ToString();
                _report["lastError"] = error.ToString();
                ((JArray)_report["failures"]).Add(new JObject { ["phase"] = _phase, ["elapsedMs"] = _clock.Elapsed.TotalMilliseconds, ["error"] = error.ToString() }); Save();
            }
        }
        public static string Execute()
        {
            // The initial version is intentionally synchronous and bounded to two
            // sectors. A future run must own enough Editor memory for one oracle.
            var job = new Job(); CurrentReportPath = job.Path; Exception failure = null;
            try { job.Execute(); } catch (Exception error) { failure = error; job.Fail(error); }
            finally { try { job.Dispose(); } catch (Exception error) { failure ??= error; job.Fail(error); } }
            if (failure != null) throw failure;
            return job.Path;
        }
        public static void Run()
        {
            try
            {
                string path = Execute(); Debug.Log("[SHARED INSTANCE RECONSTRUCTION] SCOPED ACCOUNTING COMPLETE " + path);
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error)
            { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }
    }
}
#endif
