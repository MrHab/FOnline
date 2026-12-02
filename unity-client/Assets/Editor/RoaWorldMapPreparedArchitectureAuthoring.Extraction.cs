#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        /// <summary>The current prepared architecture is beside MobileDetail, never inside it.</summary>
        public static MeshRenderer[] CollectArchitectureRenderers(RoaWorldMapSectorAppearance owner)
        {
            Need(owner != null, "missing prepared owner");
            var result = owner.GetComponentsInChildren<MeshRenderer>(true)
                .Where(renderer => renderer.transform.parent == owner.transform
                    && renderer.name.StartsWith("SectorArchitecture_", StringComparison.Ordinal))
                .OrderBy(renderer => renderer.name, StringComparer.Ordinal).ToArray();
            Need(result.Length > 0, "no direct prepared architecture siblings: " + owner.name);
            return result;
        }
        static long RawBytes(Mesh mesh)
        {
            long vertices = 0;
            for (int stream = 0; stream < mesh.vertexBufferCount; stream++) vertices = checked(vertices + (long)mesh.vertexCount * mesh.GetVertexBufferStride(stream));
            using var lease = MeshUtility.AcquireReadOnlyMeshData(mesh);
            long indices = mesh.indexFormat == IndexFormat.UInt16 ? lease[0].GetIndexData<ushort>().Length * 2L : lease[0].GetIndexData<uint>().Length * 4L;
            return checked(vertices + indices);
        }
        public static Matrix4x4 RelativeMapFrame(Transform leaf, Transform root)
        {
            var chain = new Stack<Transform>(); var at = leaf;
            while (at != null && at != root) { chain.Push(at); at = at.parent; }
            Need(at == root, "render leaf is outside the canonical map frame");
            var matrix = Matrix4x4.identity;
            while (chain.Count > 0) { var node = chain.Pop(); matrix *= Matrix4x4.TRS(node.localPosition, node.localRotation, node.localScale); }
            return matrix;
        }
        static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        static bool Same(Vector3 a, Vector3 b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z);
        static bool Same(Quaternion a, Quaternion b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z) && Same(a.w, b.w);
        static void SameMatrix(Matrix4x4 a, Matrix4x4 b)
        { for (int i = 0; i < 16; i++) Need(Same(a[i], b[i]), "exact relative matrix changed"); }
        static Transform CloneChain(Transform source, Transform mapRoot, Transform targetRoot)
        {
            var chain = new Stack<Transform>(); var at = source;
            while (at != null && at != mapRoot) { chain.Push(at); at = at.parent; }
            Need(at == mapRoot, "source parent chain is not rooted in the saved map");
            var target = targetRoot;
            while (chain.Count > 0)
            {
                var node = chain.Pop(); var copy = new GameObject(node.name); copy.layer = node.gameObject.layer;
                copy.transform.SetParent(target, false); copy.transform.localPosition = node.localPosition;
                copy.transform.localRotation = node.localRotation; copy.transform.localScale = node.localScale;
                copy.SetActive(node.gameObject.activeSelf); target = copy.transform;
            }
            var a = source; var b = target;
            while (a != mapRoot)
            {
                Need(b != null && a.name == b.name && a.gameObject.layer == b.gameObject.layer
                    && a.gameObject.activeSelf == b.gameObject.activeSelf && Same(a.localPosition, b.localPosition)
                    && Same(a.localRotation, b.localRotation) && Same(a.localScale, b.localScale), "source hierarchy/TRS/state changed");
                a = a.parent; b = b.parent;
            }
            Need(b == targetRoot, "extra/missing cloned ancestor");
            SameMatrix(RelativeMapFrame(source, mapRoot), RelativeMapFrame(target, targetRoot)); return target;
        }
        struct PreparedPositionExtrema
        {
            public Vector3 Minimum, Maximum;
        }
        struct PreparedBoundsInterval
        {
            public double Low, High;
            public PreparedBoundsInterval(double low, double high) { Low = low; High = high; }
        }
        static bool BoundsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        static double BoundsUp(double value)
        {
            Need(BoundsFinite(value), "nonfinite prepared-bounds arithmetic");
            if (value == 0) return double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(value);
            return BitConverter.Int64BitsToDouble(value > 0 ? bits + 1 : bits - 1);
        }
        static double BoundsDown(double value) => -BoundsUp(-value);
        static float BoundsUpFloat(float value)
        {
            Need(!float.IsNaN(value) && !float.IsInfinity(value) && value >= 0, "nonfinite/negative prepared extent");
            return value == 0 ? float.Epsilon : BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(value) + 1);
        }
        static PreparedBoundsInterval BoundsAdd(PreparedBoundsInterval a, PreparedBoundsInterval b)
            => new PreparedBoundsInterval(BoundsDown(a.Low + b.Low), BoundsUp(a.High + b.High));
        static PreparedBoundsInterval BoundsProduct(float a, float b)
        {
            // Float32 products have at most48 significant bits and fit Float64;
            // still enclose every multiply and subsequent addition outwards.
            double product = (double)a * b;
            return new PreparedBoundsInterval(BoundsDown(product), BoundsUp(product));
        }
        static PreparedPositionExtrema PositionExtrema(Vector3[] positions)
        {
            Need(positions != null && positions.Length > 0, "chunk has no positions");
            var result = new PreparedPositionExtrema { Minimum = positions[0], Maximum = positions[0] };
            foreach (var point in positions)
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    Need(BoundsFinite(point[axis]), "chunk contains a nonfinite position");
                    if (point[axis] < result.Minimum[axis]) result.Minimum[axis] = point[axis];
                    if (point[axis] > result.Maximum[axis]) result.Maximum[axis] = point[axis];
                }
            }
            return result;
        }
        static float[] TightMapBounds(PreparedPositionExtrema local, Matrix4x4 frame, out double[] interval)
        {
            for (int i = 0; i < 16; i++) Need(BoundsFinite(frame[i]), "nonfinite prepared-bounds frame");
            Need(frame.m30 == 0 && frame.m31 == 0 && frame.m32 == 0 && frame.m33 == 1, "prepared-bounds frame is not affine");
            interval = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
                double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
            for (int corner = 0; corner < 8; corner++)
            {
                float x = (corner & 1) == 0 ? local.Minimum.x : local.Maximum.x;
                float y = (corner & 2) == 0 ? local.Minimum.y : local.Maximum.y;
                float z = (corner & 4) == 0 ? local.Minimum.z : local.Maximum.z;
                for (int axis = 0; axis < 3; axis++)
                {
                    var sum = BoundsAdd(BoundsAdd(BoundsProduct(frame[axis, 0], x), BoundsProduct(frame[axis, 1], y)),
                        BoundsProduct(frame[axis, 2], z));
                    sum = BoundsAdd(sum, new PreparedBoundsInterval(frame[axis, 3], frame[axis, 3]));
                    interval[axis] = Math.Min(interval[axis], sum.Low);
                    interval[axis + 3] = Math.Max(interval[axis + 3], sum.High);
                }
            }
            var encoded = new float[6];
            for (int axis = 0; axis < 3; axis++)
            {
                double low = interval[axis], high = interval[axis + 3];
                float center = (float)(low + (high - low) * .5);
                Need(BoundsFinite(center), "prepared-bounds center does not fit Float32");
                double radius = Math.Max(0, Math.Max(BoundsUp((double)center - low), BoundsUp(high - (double)center)));
                float extent = (float)radius;
                Need(BoundsFinite(extent), "prepared-bounds extent does not fit Float32");
                Need(BoundsFinite((float)(2f * extent)), "prepared-bounds size overflows Float32");
                int steps = 0;
                // radius encloses BOTH exact differences C-low and high-C.
                // E >= radius therefore proves the mathematical C +/- E contains
                // the complete interval; rounded C +/- E endpoint tests would be
                // unnecessarily stronger and may never converge on a flat axis.
                while ((double)extent < radius)
                {
                    Need(steps++ < 8, "prepared-bounds outward encoding did not converge");
                    extent = BoundsUpFloat(extent);
                    Need(BoundsFinite(extent) && BoundsFinite((float)(2f * extent)), "prepared-bounds size overflows Float32");
                }
                Need(BoundsFinite(extent) && BoundsFinite((float)(2f * extent)), "prepared-bounds size overflows Float32");
                encoded[axis] = center; encoded[axis + 3] = extent;
            }
            return encoded;
        }
        static float[] TightMapBounds(PreparedPositionExtrema local, Matrix4x4 frame) => TightMapBounds(local, frame, out _);
        internal static float[] PreparedBoundsForProbe(Vector3[] positions, Matrix4x4 frame, out double[] interval)
            => TightMapBounds(PositionExtrema(positions), frame, out interval);
        static string PhysicalPath(string path)
        {
            if (!path.StartsWith("Packages/", StringComparison.Ordinal)) return path;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            Need(package != null && path.StartsWith(package.assetPath + "/", StringComparison.Ordinal), "unresolved shader package");
            return Path.Combine(package.resolvedPath, path.Substring(package.assetPath.Length + 1));
        }
        sealed partial class Job
        {
            readonly Dictionary<Material, Material> _materials = new Dictionary<Material, Material>();
            readonly Dictionary<Material, string> _materialStates = new Dictionary<Material, string>();
            readonly Dictionary<Material, string> _materialRawBefore = new Dictionary<Material, string>();
            readonly JArray _materialBaselineWarmups = new JArray();
            // Staging diagnostics only. These observations never become a guard baseline.
            bool _materialRawOperationDiagnostics;
            readonly JArray _materialRawOperationCheckpoints = new JArray();
            readonly HashSet<string> _materialFirstRawDrift = new HashSet<string>(StringComparer.Ordinal);
            readonly Dictionary<string, string> _materialPreviousRawCheckpoint = new Dictionary<string, string>(StringComparer.Ordinal);
            int _materialRawCheckpointSequence, _materialRawCheckpointsOmitted;
            void MaterialRawCheckpoint(string operation)
            {
                if (!_materialRawOperationDiagnostics) return;
                foreach (var pair in _materialRawBefore)
                {
                    if (_materialRawOperationCheckpoints.Count >= 2048) { _materialRawCheckpointsOmitted++; continue; }
                    var material = pair.Key;
                    if (material == null) { _materialRawOperationCheckpoints.Add(new JObject { ["operation"] = operation, ["missing"] = true }); continue; }
                    string id = material.GetEntityId().ToString(), raw = EditorJsonUtility.ToJson(material);
                    _materialPreviousRawCheckpoint.TryGetValue(id, out string previous);
                    bool changed = raw != pair.Value;
                    var row = new JObject { ["sequence"] = _materialRawCheckpointSequence++, ["operation"] = operation,
                        ["previousCheckpointOperation"] = previous, ["nativeEntityId"] = id,
                        ["path"] = AssetDatabase.GetAssetPath(material), ["rawSHA256"] = Hash(raw),
                        ["initialRawSHA256"] = Hash(pair.Value), ["dirty"] = EditorUtility.IsDirty(material),
                        ["equalsOriginalRawCapture"] = !changed, ["observationOnlyNotBaseline"] = true };
                    if (changed && _materialFirstRawDrift.Add(id))
                    {
                        row["firstObservedDrift"] = true;
                        row["beforeRawJsonLength"] = pair.Value.Length; row["afterRawJsonLength"] = raw.Length;
                        row["rawJsonOmittedForSize"] = pair.Value.Length > 262144 || raw.Length > 262144;
                        if (pair.Value.Length <= 262144 && raw.Length <= 262144)
                        { row["beforeRawJson"] = pair.Value; row["afterRawJson"] = raw; }
                    }
                    _materialRawOperationCheckpoints.Add(row); _materialPreviousRawCheckpoint[id] = operation;
                }
            }
            readonly JArray _materialInitializationPolicyCases = new JArray();
            readonly JArray _genericAlphaInitializationPolicyCases = new JArray(), _triplanarQueueInitializationPolicyCases = new JArray();
            const string GenericAlphaGraphPath = "Assets/Synty/PolygonGeneric/Shaders/Generic_Basic.shadergraph";
            const string GenericAlphaGraphSHA = "43330cdd0b0074ab148f5785dbb3512d176864816c1ad08d2485521a1eab0182";
            const string GenericAlphaDeclarationPath = "Library/PackageCache/com.unity.render-pipelines.universal@73b4c4ff130e/Editor/ShaderGraph/Targets/UniversalLitSubTarget.cs";
            const string GenericAlphaDeclarationSHA = "07f1ede06c67db1e9c70b7f6f64058740f8ea785d7f5a818b6ccafb3b06b10dd";
            readonly List<Material> _selectedMaterialSources = new List<Material>();
            readonly List<string> _materialPaths = new List<string>();
            sealed class SharedPlan
            {
                public string Key, Path, Kind;
                public string[] Assets;
                public long Native;
            }
            readonly Dictionary<string, SharedPlan> _sharedPlans = new Dictionary<string, SharedPlan>(StringComparer.Ordinal);
            readonly JArray _sharedDependencyRows = new JArray();
            readonly JArray _chunkAdmissionRows = new JArray();
            readonly HashSet<Shader> _checkedShaders = new HashSet<Shader>();
            readonly Dictionary<Mesh, PreparedPositionExtrema> _positionBounds = new Dictionary<Mesh, PreparedPositionExtrema>();
            readonly JArray _shaderPolicies = new JArray();
            readonly JArray _shaderInputs = new JArray();
            readonly JArray _materialCopies = new JArray(), _materialCopyDiagnostics = new JArray(), _materialCopyWarmups = new JArray();
            readonly JArray _materialImportArtifacts = new JArray();
            readonly JArray _materialPreflightFailures = new JArray();
            bool _losslessBuildInvoked, _vertexMaskRestored;
            bool _materialPreflightComplete, _materialBaselinesCommitted;
            int _materialPreflightCount;
            int _originalVertexMask;
            void RememberAsset(string path)
            {
                Need(!string.IsNullOrEmpty(path), "untraceable dependency");
                string physical = PhysicalPath(path);
                if (File.Exists(physical)) Remember(physical);
                else Need(path == "Resources/unity_builtin_extra" || path == "Library/unity default resources", "missing dependency " + path);
            }
            static JObject DescribeShaderInput(Object value)
            {
                if (value == null) return new JObject { ["missing"] = true };
                string path = AssetDatabase.GetAssetPath(value), guid = null; long localId = 0;
                bool identity = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out guid, out localId);
                AssetImporter importer = string.IsNullOrEmpty(path) ? null : AssetImporter.GetAtPath(path);
                return new JObject { ["missing"] = false, ["name"] = value.name, ["type"] = value.GetType().FullName,
                    ["path"] = path, ["persistent"] = EditorUtility.IsPersistent(value), ["dirty"] = EditorUtility.IsDirty(value),
                    ["hideFlags"] = value.hideFlags.ToString(), ["savedIdentityAvailable"] = identity, ["guid"] = guid,
                    ["localId"] = identity ? localId.ToString(CultureInfo.InvariantCulture) : null,
                    ["importerType"] = importer == null ? null : importer.GetType().FullName, ["shaderImporter"] = importer is ShaderImporter };
            }
            JObject VerifySyntyStaticGraph(Shader shader, string path)
            {
                bool triplanar = shader.name == "Synty/Triplanar_Basic";
                string reviewedPath = triplanar ? "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph"
                    : "Assets/Synty/PolygonGeneric/Shaders/Generic_Basic.shadergraph";
                string reviewedHash = triplanar ? "d2aaef1e6a3e2ec2b8c49003c584901e5d2de73d6d24f67c070db3baa19795d6"
                    : "43330cdd0b0074ab148f5785dbb3512d176864816c1ad08d2485521a1eab0182";
                string reviewedGuid = triplanar ? "e17f8fe2503580447a3784d34b316d11" : "0730dae39bc73f34796280af9875ce14";
                string guid = null; long localId = 0;
                Need((triplanar || shader.name == "Synty/Generic_Basic") && path == reviewedPath
                    && EditorUtility.IsPersistent(shader) && AssetDatabase.Contains(shader)
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out guid, out localId)
                    && guid == reviewedGuid && AssetDatabase.GUIDToAssetPath(guid) == path
                    && FileHash(path) == reviewedHash, "Synty static-position graph identity/source changed");
                RememberAsset(path);
                var objects = new Dictionary<string, JObject>(StringComparer.Ordinal);
                using (var text = new StringReader(File.ReadAllText(path)))
                using (var reader = new Newtonsoft.Json.JsonTextReader(text) { SupportMultipleContent = true, MaxDepth = 64 })
                    while (reader.Read())
                    {
                        Need(reader.TokenType == Newtonsoft.Json.JsonToken.StartObject && objects.Count < 512, "unexpected graph serialization");
                        var value = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                        string id = value.Value<string>("m_ObjectId"), type = value.Value<string>("m_Type") ?? "";
                        Need(!string.IsNullOrEmpty(id) && !objects.ContainsKey(id), "duplicate/missing graph object identity");
                        Need(!new[] { "CustomFunction", "SubGraph", "VertexID", "PrimitiveID" }
                            .Any(unsafeType => type.IndexOf(unsafeType, StringComparison.OrdinalIgnoreCase) >= 0), "unsafe graph node: " + type);
                        objects.Add(id, value);
                    }
                var graph = objects.Values.Single(value => value.Value<string>("m_Type") == "UnityEditor.ShaderGraph.GraphData");
                var blocks = graph["m_VertexContext"]?["m_Blocks"] as JArray; var edges = graph["m_Edges"] as JArray;
                Need(blocks != null && blocks.Count == 3 && edges != null, "reviewed graph vertex context changed");
                var rows = new JArray(); var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var reference in blocks)
                {
                    var block = objects[reference.Value<string>("m_Id")]; string descriptor = block.Value<string>("m_SerializedDescriptor");
                    string kind = descriptor == "VertexDescription.Position" ? "Position" : descriptor == "VertexDescription.Normal" ? "Normal"
                        : descriptor == "VertexDescription.Tangent" ? "Tangent" : null;
                    Need(kind != null && seen.Add(kind) && block.Value<string>("m_Name") == descriptor
                        && !edges.Any(edge => edge["m_InputSlot"]?["m_Node"]?.Value<string>("m_Id") == block.Value<string>("m_ObjectId")),
                        "reviewed graph vertex block is duplicated, renamed or connected");
                    var slots = block["m_Slots"] as JArray; Need(slots != null && slots.Count == 1, "reviewed vertex slot changed");
                    var slot = objects[slots[0].Value<string>("m_Id")];
                    Need(slot.Value<string>("m_Type") == "UnityEditor.ShaderGraph." + kind + "MaterialSlot"
                        && slot.Value<int>("m_Space") == 0 && slot.Value<int>("m_StageCapability") == 1,
                        "reviewed vertex input is not the original object-space attribute");
                    rows.Add(new JObject { ["descriptor"] = descriptor, ["incomingEdges"] = 0, ["defaultInput"] = "IN.ObjectSpace" + kind });
                }
                if (triplanar)
                {
                    // Source-specific fragment audit: node slots 3/4 consume the native
                    // absolute-world position/world normal, not per-instance object origin.
                    // This establishes the static bounds policy only; actual instanced
                    // shader/probe/alpha pixels and WebGL variants remain unaccepted.
                    var node = objects.Values.Single(value => value.Value<string>("m_Type") == "UnityEditor.ShaderGraph.TriplanarNode");
                    Need(node.Value<int>("m_InputSpace") == 4 && node.Value<int>("m_TextureType") == 0,
                        "reviewed Triplanar fragment coordinate/type changed");
                    var slots = ((JArray)node["m_Slots"]).Select(reference => objects[reference.Value<string>("m_Id")]).ToArray();
                    foreach (int input in new[] { 3, 4 })
                    {
                        var slot = slots.Single(value => value.Value<int>("m_Id") == input);
                        string kind = input == 3 ? "Position" : "Normal";
                        Need(slot.Value<string>("m_Type") == "UnityEditor.ShaderGraph." + kind + "MaterialSlot"
                            && slot.Value<int>("m_Space") == 4
                            && !edges.Any(edge => edge["m_InputSlot"]?["m_Node"]?.Value<string>("m_Id") == node.Value<string>("m_ObjectId")
                                && edge["m_InputSlot"].Value<int>("m_SlotId") == input),
                            "reviewed Triplanar world-space input was connected/changed");
                    }
                    const string supportPath0 = "Packages/com.unity.shadergraph/Editor/Data/Interfaces/NeededCoordinateSpace.cs";
                    Need(FileHash(PhysicalPath(supportPath0)) == "00940951d1ffc6a10cd57a6fbfa86570809bc806722d11ed8fbcd388690a62e4", "reviewed Triplanar graph generator changed");
                    RememberAsset(supportPath0);
                    const string supportPath1 = "Packages/com.unity.shadergraph/Editor/Data/Graphs/PositionMaterialSlot.cs";
                    Need(FileHash(PhysicalPath(supportPath1)) == "57f91e49aba1c69fe98907d5831c23ce26f50ef1a350f379ef7173e19be45120", "reviewed Triplanar graph generator changed");
                    RememberAsset(supportPath1);
                    const string supportPath2 = "Packages/com.unity.shadergraph/Editor/Data/Graphs/NormalMaterialSlot.cs";
                    Need(FileHash(PhysicalPath(supportPath2)) == "ec997372938092fee765de8f1769e0a8f3de5e08a03cabdf90efbeb879ebf710", "reviewed Triplanar graph generator changed");
                    RememberAsset(supportPath2);
                    const string supportPath3 = "Packages/com.unity.shadergraph/Editor/Data/Nodes/UV/TriplanarNode.cs";
                    Need(FileHash(PhysicalPath(supportPath3)) == "7dadfc31eedd26304a3901352648f15b42cbe83f9ef93edcd065eac70c98ce11", "reviewed Triplanar graph generator changed");
                    RememberAsset(supportPath3);
                    const string queueSource0 = "Packages/com.unity.shadergraph/Editor/Generation/Targets/BuiltIn/Editor/ShaderGraph/Targets/BuiltInLitSubTarget.cs";
                    Need(FileHash(PhysicalPath(queueSource0)) == "8ab4b50ea598558b64a87e08456b37262bf87be6671065b5800dbdba3fd6a4ab", "Triplanar queue generator changed");
                    RememberAsset(queueSource0);
                    const string queueSource1 = "Packages/com.unity.shadergraph/Editor/Generation/Targets/BuiltIn/Editor/ShaderGraph/BuiltInProperties.cs";
                    Need(FileHash(PhysicalPath(queueSource1)) == "5e11391d8cd2d6244661a94dd0922ba99d6c8e62e6b9f047bd90efd8e4938c10", "Triplanar queue generator changed");
                    RememberAsset(queueSource1);
                }
                return new JObject { ["path"] = path, ["sha256"] = reviewedHash, ["objects"] = objects.Count,
                    ["fragmentCoordinatePolicy"] = triplanar ? "Triplanar unconnected AbsoluteWorld position/world normal inputs" : null,
                    ["instancedShaderPixelsOrTargetAccepted"] = false,
                    ["vertexInputs"] = rows, ["customFunctionsSubgraphsOrIdNodes"] = false, ["futureGraphChangesRequireReview"] = true };
            }
            JObject VerifyGroundShader(Shader shader, string path)
            {
                const string reviewedPath = "Assets/Resources/RealmOfAshes/KromkaGround.shader";
                const string reviewedHash = "520aac6ce5f60a8a72ab22c0f573a2987ba56a9879994e249cbac930b2c89701";
                string guid = null; long localId = 0;
                Need(shader.name == "Realm of Ashes/Kromka Ground" && path == reviewedPath
                    && EditorUtility.IsPersistent(shader) && AssetDatabase.Contains(shader) && AssetImporter.GetAtPath(path) is ShaderImporter
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out guid, out localId)
                    && guid == "361ea7ab2300ba24cb1c3ac0e3a5c186" && AssetDatabase.GUIDToAssetPath(guid) == path
                    && FileHash(path) == reviewedHash && File.Exists(path + ".meta"), "reviewed Kromka Ground shader identity/source changed");
                RememberAsset(path);
                RememberAsset("Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader");
                return new JObject { ["path"] = path, ["sha256"] = reviewedHash,
                    ["forwardPosition"] = "original POSITION passed directly to GetVertexPositionInputs",
                    ["shadowPosition"] = "original POSITION/NORMAL with standard URP shadow bias",
                    ["depthAndFallback"] = "Universal Render Pipeline/Lit", ["geometryDisplacement"] = false,
                    ["futureShaderChangesRequireReview"] = true };
            }
            JObject VerifyGlobalTerrainShader(Shader shader, string path)
            {
                const string reviewedPath = "Assets/Art/Kromka/Shaders/KromkaGlobalTerrain.shader";
                const string reviewedHash = "3facfcd8565930870a82859ecbad6a54e2d1a5ea826c3e8bb83d74930919753e";
                const string reviewedMetaHash = "86cc5cee6bac9a97ef95c1e7025bd5b80563909ae1ff8a2d76eefa4a0fc6c890";
                string guid = null; long localId = 0;
                Need(shader.name == "Realm of Ashes/Kromka Global Terrain" && path == reviewedPath
                    && EditorUtility.IsPersistent(shader) && AssetDatabase.Contains(shader) && AssetImporter.GetAtPath(path) is ShaderImporter
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out guid, out localId)
                    && guid == "56b585a9e8fb16b4984e235e3bb7826d" && localId == 4800000 && AssetDatabase.GUIDToAssetPath(guid) == path
                    && FileHash(path) == reviewedHash && File.Exists(path + ".meta") && FileHash(path + ".meta") == reviewedMetaHash,
                    "reviewed Kromka Global Terrain shader identity/source/meta changed");
                RememberAsset(path);
                RememberAsset("Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader");
                return new JObject { ["path"] = path, ["sha256"] = reviewedHash, ["metaSHA256"] = reviewedMetaHash,
                    ["forwardPosition"] = "original POSITION passed directly to GetVertexPositionInputs; no vertex-stage textures or displacement",
                    ["forwardNormal"] = "original NORMAL passed directly to GetVertexNormalInputs",
                    ["fragmentPolicy"] = "soil/noise/shore sampling changes fragment colour only",
                    ["shadowAndDepth"] = "Universal Render Pipeline/Lit/ShadowCaster and DepthOnly",
                    ["fallback"] = "Off", ["geometryDisplacement"] = false,
                    ["futureShaderChangesRequireReview"] = true };
            }
            JObject VerifyRailwayBallastShader(Shader shader, string path)
            {
                const string reviewedPath = "Assets/Art/Kromka/Shaders/KromkaRailBallast.shader";
                const string reviewedHash = "86912f86742b160ce43d0e2a2f600fab79eb641ea0e2a0f83e61f85b018a7bae";
                const string reviewedMetaHash = "45ac889f5311ccb9c8f145d3d11018bd2e04f9c5dc869712799aca85a3cdc309";
                string guid = null; long localId = 0;
                Need(shader.name == "Realm of Ashes/Railway Ballast" && path == reviewedPath
                    && EditorUtility.IsPersistent(shader) && AssetDatabase.Contains(shader) && AssetImporter.GetAtPath(path) is ShaderImporter
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out guid, out localId)
                    && guid == "bdd7a2f17a054bad810c8891bdaf24a8" && localId == 4800000 && AssetDatabase.GUIDToAssetPath(guid) == path
                    && FileHash(path) == reviewedHash && File.Exists(path + ".meta") && FileHash(path + ".meta") == reviewedMetaHash,
                    "reviewed Railway Ballast shader identity/source/meta changed");
                RememberAsset(path);
                var support = new[]
                {
                    new[] { "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl", "9614b01872c7afbb732ec1b6958fcdaaa04fc9650107fa6b1121c9f647d40b40" },
                    new[] { "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl", "26ab9a1634466a75ea8926528e882e05f9960fbb60f5021c044decb03d156e38" },
                    new[] { "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ShaderVariablesFunctions.hlsl", "7e94d1ecc249a2da93ffdad4033071b1bf8f52484d390cb18c3b1d921e52e206" },
                    new[] { "Packages/com.unity.render-pipelines.core/ShaderLibrary/SpaceTransforms.hlsl", "bd0c174c2300eec9baf99bddc5b003e34082766950d86e8d3746df7e8693acfa" }
                };
                var code = new JArray();
                foreach (var dependency in support)
                {
                    Need(FileHash(PhysicalPath(dependency[0])) == dependency[1], "reviewed Railway Ballast URP transform/support code changed: " + dependency[0]);
                    RememberAsset(dependency[0]); code.Add(new JObject { ["path"] = dependency[0], ["sha256"] = dependency[1] });
                }
                return new JObject { ["path"] = path, ["sha256"] = reviewedHash, ["metaSHA256"] = reviewedMetaHash,
                    ["forwardPosition"] = "original POSITION passed directly to GetVertexPositionInputs; installed object/world/clip helpers source-pinned",
                    ["forwardNormal"] = "original NORMAL passed to TransformObjectToWorldNormal",
                    ["fragmentPolicy"] = "worldXZ procedural stone pattern, fwidth and URP lighting; material and renderer world frame must stay exact",
                    ["supportCode"] = code, ["geometryDisplacement"] = false, ["vertexTimeTextureOrIdInputs"] = false,
                    ["customDepthOrShadowPassesDeclared"] = false, ["instancingDeclaredInSource"] = false,
                    ["nativeInstancingPixelsOrFarApproximationAccepted"] = false, ["futureShaderOrSupportChangesRequireReview"] = true };
            }
            void CheckShader(Material material)
            {
                Shader shader = material.shader;
                var inputs = new JObject { ["material"] = DescribeShaderInput(material), ["shader"] = DescribeShaderInput(shader) };
                _shaderInputs.Add(inputs);
                Need(shader != null, "material shader is missing; inputs=" + inputs.ToString(Newtonsoft.Json.Formatting.None));
                string path = AssetDatabase.GetAssetPath(shader);
                if (EditorUtility.IsDirty(shader))
                {
                    // Reviewed imported shaders and the source-pinned static graph can
                    // become NotEditable/dirty without source edits. Preserve exact
                    // importer identity and source/meta/import hashes, never reset it.
                    string guid = null; long localId = 0;
                    var importer = AssetImporter.GetAtPath(path);
                    bool reviewedSynty = ((shader.name == "Synty/Generic_Basic"
                            && path == "Assets/Synty/PolygonGeneric/Shaders/Generic_Basic.shadergraph")
                        || (shader.name == "Synty/Triplanar_Basic"
                            && path == "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph"))
                        && importer != null && importer.GetType().FullName == "UnityEditor.ShaderGraph.ShaderGraphImporter";
                    bool importedUrp = path.StartsWith("Packages/com.unity.render-pipelines.universal/", StringComparison.Ordinal)
                        && importer is ShaderImporter;
                    bool reviewedGround = shader.name == "Realm of Ashes/Kromka Ground"
                        && path == "Assets/Resources/RealmOfAshes/KromkaGround.shader" && importer is ShaderImporter;
                    bool reviewedGlobalTerrain = shader.name == "Realm of Ashes/Kromka Global Terrain"
                        && path == "Assets/Art/Kromka/Shaders/KromkaGlobalTerrain.shader" && importer is ShaderImporter;
                    bool reviewedRailwayBallast = shader.name == "Realm of Ashes/Railway Ballast"
                        && path == "Assets/Art/Kromka/Shaders/KromkaRailBallast.shader" && importer is ShaderImporter;
                    Need((importedUrp || reviewedSynty || reviewedGround || reviewedGlobalTerrain || reviewedRailwayBallast) && EditorUtility.IsPersistent(shader) && AssetDatabase.Contains(shader)
                        && (shader.hideFlags & HideFlags.NotEditable) != 0
                        && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out guid, out localId)
                        && AssetDatabase.GUIDToAssetPath(guid) == path && AssetDatabase.LoadAssetAtPath<Shader>(path) == shader,
                        "dirty shader is not an exact reviewed NotEditable imported asset; inputs=" + inputs.ToString(Newtonsoft.Json.Formatting.None));
                    if (reviewedSynty)
                    {
                        VerifySyntyStaticGraph(shader, path);
                        RememberAsset("Packages/com.unity.shadergraph/Editor/Importers/ShaderGraphImporter.cs");
                    }
                    if (reviewedGround) VerifyGroundShader(shader, path);
                    if (reviewedGlobalTerrain) VerifyGlobalTerrainShader(shader, path);
                    if (reviewedRailwayBallast) VerifyRailwayBallastShader(shader, path);
                    string physical = PhysicalPath(path);
                    Need(File.Exists(physical) && File.Exists(physical + ".meta"), "imported shader source/meta is missing: " + path);
                    RememberAsset(path);
                    string dependencyHash = AssetDatabase.GetAssetDependencyHash(path).ToString();
                    if (_dependencies.TryGetValue(path, out string originalHash))
                        Need(originalHash == dependencyHash, "imported shader dependency hash changed: " + path);
                    else _dependencies.Add(path, dependencyHash);
                    inputs["dirtyStatePolicy"] = reviewedSynty
                        ? "source-pinned-static-Synty-graph-importer-identity; source/meta/import-hashes-stable"
                        : reviewedGround ? "source-pinned-static-Kromka-Ground-importer-identity; source/meta/import-hashes-stable"
                        : reviewedGlobalTerrain ? "source-pinned-static-Kromka-Global-Terrain-importer-identity; source/meta/import-hashes-stable"
                        : reviewedRailwayBallast ? "source-pinned-static-Railway-Ballast-importer-identity; source/meta/import-hashes-stable"
                        : "saved-NotEditable-URP-package-identity; source/meta/import-hashes-stable";
                    inputs["sourceSHA256"] = _sources[physical]; inputs["metaSHA256"] = _sources[physical + ".meta"];
                    inputs["dependencyHash"] = dependencyHash;
                }
                else inputs["dirtyStatePolicy"] = "clean-source";
                if (_checkedShaders.Contains(shader))
                {
                    // A clean first success is still an immutable native witness.
                    // Later importer dirtiness may not skip or replace that witness.
                    RememberReviewedStageShader(shader, true); return;
                }
                // These existing shader families preserve vertex position. A new/custom
                // displacement shader must get its own bounds and expanded-stream proof.
                var names = new[] { "Universal Render Pipeline/Lit", "Universal Render Pipeline/Simple Lit", "Universal Render Pipeline/Unlit",
                    "Realm of Ashes/Kromka Global Water", "Realm of Ashes/Kromka Global Terrain" };
                JObject graphPolicy = null, exactSourcePolicy = null;
                if (shader.name == "Synty/Generic_Basic" || shader.name == "Synty/Triplanar_Basic") graphPolicy = VerifySyntyStaticGraph(shader, path);
                else if (shader.name == "Realm of Ashes/Kromka Ground") exactSourcePolicy = VerifyGroundShader(shader, path);
                else if (shader.name == "Realm of Ashes/Kromka Global Terrain") exactSourcePolicy = VerifyGlobalTerrainShader(shader, path);
                else if (shader.name == "Realm of Ashes/Railway Ballast") exactSourcePolicy = VerifyRailwayBallastShader(shader, path);
                else Need(names.Contains(shader.name), "static-position shader policy is not established: " + shader.name);
                RememberAsset(path);
                var code = new JArray();
                foreach (string dependency in AssetDatabase.GetDependencies(path, true))
                {
                    Need(graphPolicy == null || dependency == path || (!dependency.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase)
                        && !dependency.EndsWith(".shadersubgraph", StringComparison.OrdinalIgnoreCase)), "unreviewed graph/subgraph dependency: " + dependency);
                    string physical = PhysicalPath(dependency); if (!File.Exists(physical)) continue;
                    Remember(physical);
                    if (!dependency.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)
                        && !dependency.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase) && !dependency.EndsWith(".cginc", StringComparison.OrdinalIgnoreCase)) continue;
                    Need(!Regex.IsMatch(File.ReadAllText(physical), @"\bSV_(?:VertexID|PrimitiveID)\b", RegexOptions.IgnoreCase),
                        "vertex/primitive-ID dependent shader cannot be partitioned without another proof: " + dependency);
                    code.Add(new JObject { ["path"] = dependency, ["sha256"] = FileHash(physical) });
                }
                _shaderPolicies.Add(new JObject { ["shader"] = shader.name, ["positionPolicy"] = "existing-static-position-family",
                    ["sourceCode"] = code, ["graphPolicy"] = graphPolicy, ["exactSourcePolicy"] = exactSourcePolicy, ["nativeRenderBoundsShrunk"] = false,
                    ["admissionBounds"] = "expanded chunk position bounds plus2e-5 map units" });
                // A failed family must never enter the successful memo: aggregate
                // preflight continues examining independent materials after failures.
                RememberReviewedStageShader(shader);
                _checkedShaders.Add(shader);
            }
            IEnumerator PreflightMaterials(IEnumerable<PreparedOwnerSource> owners)
            {
                _phase = "preflighting-all-selected-renderer-materials"; Progress(true);
                var checkedMaterials = new HashSet<Material>();
                foreach (var owner in owners)
                    foreach (var renderer in SelectedRenderers(owner))
                        foreach (var material in renderer.sharedMaterials)
                        {
                            if (material != null && !checkedMaterials.Add(material)) continue;
                            _materialPreflightCount++;
                            try
                            {
                                Need(material != null && AssetDatabase.Contains(material) && !EditorUtility.IsDirty(material),
                                    "preflight material is missing/transient/dirty: " + renderer.name);
                                RememberAsset(AssetDatabase.GetAssetPath(material)); CheckShader(material);
                                _selectedMaterialSources.Add(material);
                            }
                            catch (Exception error) when (!(error is OutOfMemoryException))
                            {
                                Shader shader = material != null ? material.shader : null;
                                _materialPreflightFailures.Add(new JObject { ["owner"] = owner.name, ["renderer"] = renderer.name,
                                    ["material"] = material != null ? material.name : null,
                                    ["materialPath"] = material != null ? AssetDatabase.GetAssetPath(material) : null,
                                    ["shader"] = shader != null ? shader.name : null,
                                    ["shaderPath"] = shader != null ? AssetDatabase.GetAssetPath(shader) : null,
                                    ["inputs"] = new JObject { ["material"] = DescribeShaderInput(material), ["shader"] = DescribeShaderInput(shader) },
                                    ["error"] = error.ToString() });
                            }
                            yield return null;
                        }
                Need(_materialPreflightFailures.Count == 0, "all-selected material preflight rejected " + _materialPreflightFailures.Count
                    + " source(s); inspect materialPreflightFailures in the preserved report");
                _materialPreflightComplete = true;
            }
            IEnumerator PrepareSelectedSharedMaterials()
            {
                Need(_materialPreflightComplete && _selectedMaterialSources.Count == _materialPreflightCount
                    && _materials.Count == 0 && !_materialBaselinesCommitted, "selected material preparation is incomplete or repeated");
                _phase = "preparing-all-selected-shared-material-baselines"; Progress(true);
                foreach (var material in _selectedMaterialSources)
                {
                    SharedMaterial(material);
                    yield return null;
                }
                Need(_materials.Count == _selectedMaterialSources.Count && _materialRawBefore.Count == _materials.Count,
                    "not every selected material was registered before geometry extraction");
                PrepareMaterialBaselines(); VerifyMaterialBaselines();
            }
            string MaterialAssetPath(Material source)
            {
                string name = source.name;
                Need(!string.IsNullOrEmpty(name) && name.Length <= 128 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                    && Path.GetFileName(name) == name && !name.EndsWith(".", StringComparison.Ordinal) && !name.EndsWith(" ", StringComparison.Ordinal)
                    && !Regex.IsMatch(name, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                    "material name is not a safe exact filename: " + name);
                string folder = AssetsRoot + "/Shared/material_" + _materials.Count.ToString("D4");
                Folder(folder); return folder + "/" + name + ".mat";
            }
            Material SharedMaterial(Material source, string exactEmbeddedOwnedPath = null)
            {
                Need(source != null && AssetDatabase.Contains(source) && !EditorUtility.IsDirty(source), "material is transient/dirty");
                if (_materials.TryGetValue(source, out var existing))
                {
                    if (_materialBaselinesCommitted)
                        Need(existing != null && _materialStates.TryGetValue(existing, out string state)
                            && !EditorUtility.IsDirty(existing) && EditorJsonUtility.ToJson(existing) == state,
                            "prepared shared material changed after its stable baseline: " + source.name);
                    return existing;
                }
                Need(!_materialBaselinesCommitted, "late source material was not prepared before geometry extraction: " + source.name);
                RememberAsset(AssetDatabase.GetAssetPath(source)); CheckShader(source);
                string path = exactEmbeddedOwnedPath ?? MaterialAssetPath(source);
                string sourcePath = AssetDatabase.GetAssetPath(source); Material clone;
                string embeddedSourceRaw = null;
                if (exactEmbeddedOwnedPath != null)
                {
                    Need(AssetDatabase.IsSubAsset(source) && !AssetDatabase.IsMainAsset(source)
                        && path.StartsWith(AssetsRoot + "/Shared/embedded_near_", StringComparison.Ordinal)
                        && path.EndsWith("/" + source.name + ".mat", StringComparison.Ordinal)
                        && !File.Exists(path) && !File.Exists(path + ".meta"), "exact embedded material ownership/path differs");
                    embeddedSourceRaw = EditorJsonUtility.ToJson(source);
                    _stageReleasePaths.Add(path); // Custody precedes CreateAsset and any import failure.
                }
                if (AssetDatabase.IsMainAsset(source) && sourcePath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
                    clone = CopyVersionedMaterial(source, sourcePath, path);
                else
                {
                    clone = new Material(source) { name = source.name };
                    try
                    {
                        Need(EditorJsonUtility.ToJson(source) == EditorJsonUtility.ToJson(clone), "material clone changed serialized properties");
                        AssetDatabase.CreateAsset(clone, path); AssetDatabase.SaveAssetIfDirty(clone);
                    }
                    finally
                    {
                        // Persistent partial output remains in strict staged release custody.
                        // A failure before CreateAsset must not leak its transient native clone.
                        if (exactEmbeddedOwnedPath != null && clone != null && !AssetDatabase.Contains(clone)) Object.DestroyImmediate(clone);
                    }
                }
                if (exactEmbeddedOwnedPath != null)
                {
                    Need(clone != null && AssetDatabase.IsMainAsset(clone) && !EditorUtility.IsDirty(clone)
                        && AssetDatabase.GetAssetPath(clone) == path && !EditorUtility.IsDirty(source)
                        && EditorJsonUtility.ToJson(source) == embeddedSourceRaw && EditorJsonUtility.ToJson(clone) == embeddedSourceRaw,
                        "embedded material save changed source or serialized render properties");
                    Need(!AssetDatabase.GetDependencies(path, true).Contains(sourcePath)
                        && !EditorUtility.CollectDependencies(new Object[] { clone }).OfType<Mesh>().Any(),
                        "extracted material retained its source geometry container");
                }
                _materials.Add(source, clone); RegisterMaterialResources(clone, path);
                return clone;
            }
            void AddSharedPlan(string path, string kind, long native)
            {
                Need(path.StartsWith("Assets/", StringComparison.Ordinal) && File.Exists(path), "shared bundle requires a saved Assets identity: " + path);
                if (_sharedPlans.TryGetValue(path, out var existing))
                {
                    Need(existing.Kind == kind, "shared asset changed kind"); existing.Native = Math.Max(existing.Native, native); return;
                }
                RememberAsset(path);
                _sharedPlans.Add(path, new SharedPlan { Path = path, Kind = kind, Native = native });
            }
            static long TextureReservation(Texture texture)
            {
                Need(texture is Texture2D || texture is Cubemap, "unsupported dynamic/array shared texture dependency");
                // Keep the original conservative RGBA floor. Partitioning never
                // assumes target compression or discards inactive texture properties.
                string format = texture is Texture2D image ? image.format.ToString() : ((Cubemap)texture).format.ToString();
                int pixelBytes = format == "RGBAFloat" || format == "ARGBFloat" ? 16
                    : format == "RGBAHalf" || format == "RGFloat" || format == "RGBA64" ? 8 : 4;
                long pixels = checked((long)texture.width * texture.height * (texture is Cubemap ? 6 : 1));
                return Math.Max(checked(pixels * pixelBytes * 4L / 3L + 65536), Profiler.GetRuntimeMemorySizeLong(texture));
            }
            void RegisterMaterialResources(Material source, string path)
            {
                Need(!_materialBaselinesCommitted, "late shared material registration after stable baseline commit");
                Need(source != null && AssetDatabase.Contains(source) && !EditorUtility.IsDirty(source)
                    && AssetDatabase.GetAssetPath(source) == path, "repacked material is missing, dirty or foreign");
                // Bind saved bytes/import identity and capture raw state BEFORE
                // property APIs can resolve a missing native shader default.
                RememberAsset(path); _materialRawBefore.Add(source, EditorJsonUtility.ToJson(source));
                MaterialRawCheckpoint("Register.afterInitialRawCapture");
                CheckShader(source);
                MaterialRawCheckpoint("Register.afterCheckShader");
                Need(!_materialPaths.Contains(path), "duplicate shared material registration"); _materialPaths.Add(path);
                long materialNative = Math.Max(65536, Profiler.GetRuntimeMemorySizeLong(source));
                MaterialRawCheckpoint("Register.afterProfilerMaterial");
                var perMaterial = new HashSet<Object>();
                string[] registeredTextureNames = DeclaredTexturePropertyNames(source);
                MaterialRawCheckpoint("Register.afterDeclaredShaderTexturePropertyNames");
                foreach (string property in registeredTextureNames)
                {
                    Texture texture = source.GetTexture(property);
                    MaterialRawCheckpoint("Register.afterGetTexture:" + property);
                    if (texture == null || !perMaterial.Add(texture)) continue;
                    Need(!EditorUtility.IsDirty(texture), "shared texture has unsaved state");
                    string texturePath = AssetDatabase.GetAssetPath(texture);
                    if (texturePath.StartsWith("Assets/", StringComparison.Ordinal))
                    {
                        Need(AssetDatabase.IsMainAsset(texture), "texture bundle would copy an unrelated multi-asset container");
                        AddSharedPlan(texturePath, "texture", TextureReservation(texture));
                    }
                    else
                    {
                        // Built-in/package textures cannot be catalog AssetNames.
                        // They stay implicit and are conservatively charged in each
                        // material bundle where Unity may duplicate their object.
                        RememberAsset(texturePath); materialNative = checked(materialNative + TextureReservation(texture));
                    }
                }
                MaterialRawCheckpoint("Register.afterTextureReservations");
                string shaderPath = AssetDatabase.GetAssetPath(source.shader);
                if (shaderPath.StartsWith("Assets/", StringComparison.Ordinal))
                    AddSharedPlan(shaderPath, "shader", Math.Max(65536, Profiler.GetRuntimeMemorySizeLong(source.shader)));
                else materialNative = checked(materialNative + Math.Max(65536, Profiler.GetRuntimeMemorySizeLong(source.shader)));
                MaterialRawCheckpoint("Register.afterShaderReservation");
                // The closure can contain shader default textures in addition to
                // assigned material properties. Explicitly partition those too.
                string[] registeredDependencies = AssetDatabase.GetDependencies(path, true);
                MaterialRawCheckpoint("Register.afterGetDependencies");
                foreach (string dependency in registeredDependencies)
                {
                    Type type = AssetDatabase.GetMainAssetTypeAtPath(dependency);
                    if (dependency.StartsWith("Assets/", StringComparison.Ordinal) && type != null && typeof(Texture).IsAssignableFrom(type))
                    {
                        var texture = AssetDatabase.LoadAssetAtPath<Texture>(dependency);
                        MaterialRawCheckpoint("Register.afterLoadDependencyTexture:" + dependency);
                        Need(texture != null && !EditorUtility.IsDirty(texture) && AssetDatabase.IsMainAsset(texture), "unsafe shader/default texture dependency");
                        AddSharedPlan(dependency, "texture", TextureReservation(texture));
                    }
                }
                AddSharedPlan(path, "material", materialNative);
                MaterialRawCheckpoint("Register.afterAllDependencyReservations");
            }
            static string[] DeclaredTexturePropertyNames(Material material)
            {
                // Query declarations without Material.GetTexturePropertyNames,
                // whose first observed interval changed a borrowed raw property sheet.
                var shader = material.shader; Need(shader != null, "texture declaration shader missing");
                int count = shader.GetPropertyCount(); Need(count >= 0 && count <= 512, "unbounded shader texture declaration table");
                var unique = new HashSet<string>(StringComparer.Ordinal); var names = new List<string>();
                for (int index = 0; index < count; index++)
                {
                    string name = shader.GetPropertyName(index);
                    Need(!string.IsNullOrEmpty(name) && unique.Add(name), "empty/duplicate shader property declaration");
                    if (shader.GetPropertyType(index) == ShaderPropertyType.Texture) names.Add(name);
                }
                return names.ToArray();
            }
            static JArray EffectiveMaterialProperties(Material material)
            {
                // A single material has no mixed-target values. Enumerate the
                // shader directly. Inspector property acquisition is not used;
                // neither reader is assumed to explain a later raw-state change.
                var shader = material.shader; Need(shader != null, "effective material shader missing");
                int count = shader.GetPropertyCount(); Need(count >= 0 && count <= 512, "unbounded material property table");
                var names = new HashSet<string>(StringComparer.Ordinal); var result = new JArray();
                for (int index = 0; index < count; index++)
                {
                    string name = shader.GetPropertyName(index); var type = shader.GetPropertyType(index);
                    Need(names.Add(name), "duplicate material property table name");
                    // Installed6000.5 metadata: legacy .flags and modern
                    // .propertyFlags both return the same full m_Flags field.
                    // Preserve ALL bits, including unnamed legacy flags.
                    var row = new JObject { ["name"] = name, ["type"] = type.ToString(),
                        ["flags"] = (int)shader.GetPropertyFlags(index), ["mixed"] = false };
                    switch (type)
                    {
                        case ShaderPropertyType.Float:
                        case ShaderPropertyType.Range:
                            row["floatBits"] = BitConverter.SingleToInt32Bits(material.GetFloat(name));
                            if (type == ShaderPropertyType.Range)
                            {
                                Vector2 limits = shader.GetPropertyRangeLimits(index);
                                row["rangeBits"] = JArray.FromObject(new[] { BitConverter.SingleToInt32Bits(limits.x), BitConverter.SingleToInt32Bits(limits.y) });
                            }
                            break;
                        case ShaderPropertyType.Int: row["intValue"] = material.GetInteger(name); break;
                        case ShaderPropertyType.Color:
                            Color color = material.GetColor(name);
                            row["bits"] = JArray.FromObject(new[] { BitConverter.SingleToInt32Bits(color.r), BitConverter.SingleToInt32Bits(color.g), BitConverter.SingleToInt32Bits(color.b), BitConverter.SingleToInt32Bits(color.a) });
                            break;
                        case ShaderPropertyType.Vector:
                            Vector4 vector = material.GetVector(name);
                            row["bits"] = JArray.FromObject(new[] { BitConverter.SingleToInt32Bits(vector.x), BitConverter.SingleToInt32Bits(vector.y), BitConverter.SingleToInt32Bits(vector.z), BitConverter.SingleToInt32Bits(vector.w) });
                            break;
                        case ShaderPropertyType.Texture:
                            Texture texture = material.GetTexture(name); Vector2 scale = material.GetTextureScale(name), offset = material.GetTextureOffset(name);
                            row["textureId"] = texture == null ? null : texture.GetEntityId().ToString();
                            row["texturePath"] = texture == null ? null : AssetDatabase.GetAssetPath(texture);
                            row["scaleOffsetBits"] = JArray.FromObject(new[] { BitConverter.SingleToInt32Bits(scale.x), BitConverter.SingleToInt32Bits(scale.y), BitConverter.SingleToInt32Bits(offset.x), BitConverter.SingleToInt32Bits(offset.y) });
                            break;
                        default: Need(false, "unsupported material property type " + type); break;
                    }
                    result.Add(row);
                }
                return result;
            }
            static JArray VerifyReadOnlyWaterInitialization(Material material, string before, string after)
            {
                var additions = new JArray(); if (before == after) return additions;
                // Only the two zero insertions proved by retained actual native
                // observations are accepted. Existing values and all other fields
                // remain exact; no ShaderGUI, property setter or save is called.
                const string path = "Assets/Art/Kromka/Shaders/KromkaGlobalWater.shader";
                Need(material.shader != null && material.shader.name == "Realm of Ashes/Kromka Global Water"
                    && AssetDatabase.GetAssetPath(material.shader) == path
                    && AssetDatabase.AssetPathToGUID(path) == "a0cd61955c2c62748838b234ba8dfc70"
                    && FileHash(path) == "a1a64d53d40009798ded08a001005ba7bf202832cbe17f7af829b74d3b82c48d",
                    "unproved raw material change during read-only preparation: " + material.name);
                Need(before.Length <= 262144 && after.Length <= 262144, "unbounded material JSON");
                var initial = JObject.Parse(before); var current = JObject.Parse(after);
                Need(initial["Material"]?["m_SavedProperties"]?["m_Floats"] is JArray
                    && current["Material"]?["m_SavedProperties"]?["m_Floats"] is JArray, "unexpected material float serialization");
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
                        "water lazy initialization changed its exact declared zero default");
                    additions.Add(new JObject { ["name"] = name, ["shaderDefaultBits"] = 0, ["addedValueBits"] = 0 });
                    inserted[0].Remove();
                }
                Need(additions.Count > 0 && JToken.DeepEquals(initial, current), "read-only initialization changed fields beyond the two proved water defaults");
                return additions;
            }
            // Keep numeric token types and signed floating zero exact in the
            // untouched remainder; JToken.DeepEquals alone can equate +/-zero.
            static bool SameTerrainRawToken(JToken left, JToken right)
            {
                if (left == null || right == null) return left == null && right == null;
                if (left.Type != right.Type) return false;
                if (left is JObject a && right is JObject b)
                {
                    var x = a.Properties().ToArray(); var y = b.Properties().ToArray();
                    return x.Length == y.Length && x.Select((item, i) => item.Name == y[i].Name
                        && SameTerrainRawToken(item.Value, y[i].Value)).All(value => value);
                }
                if (left is JArray p && right is JArray q)
                    return p.Count == q.Count && p.Select((item, i) => SameTerrainRawToken(item, q[i])).All(value => value);
                if (left.Type == JTokenType.Float)
                    return BitConverter.DoubleToInt64Bits(left.Value<double>()) == BitConverter.DoubleToInt64Bits(right.Value<double>());
                return JToken.DeepEquals(left, right);
            }
            static bool TerrainNumber(JToken value, float expected)
            {
                return value != null && value.Type == JTokenType.Float
                    && Same(value.Value<float>(), expected) && value.Value<double>() == (double)expected;
            }
            static bool TerrainObject(JToken token, params string[] keys) => token is JObject value
                && value.Properties().Count() == keys.Length && keys.All(key => value.Property(key) != null);
            static bool TerrainPair(JToken token, float x, float y) => TerrainObject(token, "x", "y")
                && TerrainNumber(token["x"], x) && TerrainNumber(token["y"], y);
            static void VerifyTerrainRawRemainder(string before, string after, JArray additions)
            {
                // Mono's JSON reader can normalize -0.0 to +0.0. Remove only
                // the three exact native fragments from the ORIGINAL text,
                // then preserve every remaining character independently of it.
                string pruned = after;
                foreach (var addition in additions)
                {
                    string fragment;
                    switch (addition.Value<string>("name"))
                    {
                        case "_ShoreOverlayEnabled": fragment = "{\"first\":\"_ShoreOverlayEnabled\",\"second\":0.0}"; break;
                        case "_RegionalUVTransform": fragment = "{\"first\":\"_RegionalUVTransform\",\"second\":{\"r\":1.0,\"g\":1.0,\"b\":0.0,\"a\":0.0}}"; break;
                        case "_ShoreOverlay": fragment = "{\"first\":\"_ShoreOverlay\",\"second\":{\"m_Texture\":{\"instanceID\":0},\"m_Scale\":{\"x\":1.0,\"y\":1.0},\"m_Offset\":{\"x\":0.0,\"y\":0.0}}}"; break;
                        default: throw new InvalidOperationException("unproved terrain initialization raw fragment");
                    }
                    int index = pruned.IndexOf(fragment, StringComparison.Ordinal), end = index + fragment.Length;
                    Need(index > 0 && end < pruned.Length && pruned.IndexOf(fragment, index + 1, StringComparison.Ordinal) < 0
                        && (pruned[index - 1] == '[' || pruned[index - 1] == ',') && (pruned[end] == ']' || pruned[end] == ','),
                        "terrain initialization raw fragment/boundary is not the exact native insertion");
                    if (pruned[index - 1] == ',') pruned = pruned.Remove(index - 1, fragment.Length + 1);
                    else if (pruned[end] == ',') pruned = pruned.Remove(index, fragment.Length + 1);
                    else pruned = pruned.Remove(index, fragment.Length);
                }
                Need(string.Equals(before, pruned, StringComparison.Ordinal), "terrain initialization changed existing raw JSON lexemes");
            }
            static JArray VerifyTerrainDefaultJson(string before, string after)
            {
                Need(before.Length <= 262144 && after.Length <= 262144, "unbounded terrain material JSON");
                var settings = new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error };
                var initial = JObject.Parse(before, settings); var current = JObject.Parse(after, settings);
                var originals = initial["Material"]?["m_SavedProperties"] as JObject;
                var values = current["Material"]?["m_SavedProperties"] as JObject;
                Need(originals != null && values != null, "unexpected terrain saved-property serialization");
                foreach (var table in new[] { originals, values })
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string kind in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" })
                    {
                        Need(table[kind] is JArray, "missing terrain property table " + kind);
                        foreach (var row in (JArray)table[kind])
                            Need(TerrainObject(row, "first", "second") && row["first"].Type == JTokenType.String
                                && !string.IsNullOrEmpty(row.Value<string>("first")) && names.Add(row.Value<string>("first")),
                                "malformed or duplicate terrain property entry");
                    }
                }
                var additions = new JArray();
                foreach (var property in new[] { (Kind: "m_Floats", Name: "_ShoreOverlayEnabled"),
                    (Kind: "m_Colors", Name: "_RegionalUVTransform"), (Kind: "m_TexEnvs", Name: "_ShoreOverlay") })
                {
                    var original = (JArray)originals[property.Kind]; var changed = (JArray)values[property.Kind];
                    if (original.Any(row => row.Value<string>("first") == property.Name)) continue;
                    var inserted = changed.Where(row => row.Value<string>("first") == property.Name).ToArray();
                    if (inserted.Length == 0) continue;
                    Need(inserted.Length == 1, "duplicate terrain initialization slot");
                    JToken value = inserted[0]["second"];
                    if (property.Name == "_ShoreOverlayEnabled")
                        Need(TerrainNumber(value, 0), "terrain enable default is not positive zero");
                    else if (property.Name == "_RegionalUVTransform")
                        Need(TerrainObject(value, "r", "g", "b", "a") && TerrainNumber(value["r"], 1)
                            && TerrainNumber(value["g"], 1) && TerrainNumber(value["b"], 0) && TerrainNumber(value["a"], 0),
                            "terrain UV default bits changed");
                    else
                        Need(TerrainObject(value, "m_Texture", "m_Scale", "m_Offset")
                            && TerrainObject(value["m_Texture"], "instanceID") && value["m_Texture"]["instanceID"].Type == JTokenType.Integer
                            && value["m_Texture"]["instanceID"].Value<long>() == 0
                            && TerrainPair(value["m_Scale"], 1, 1) && TerrainPair(value["m_Offset"], 0, 0),
                            "terrain overlay texture/default transform changed");
                    additions.Add(new JObject { ["table"] = property.Kind, ["name"] = property.Name,
                        ["value"] = value.DeepClone(), ["absentBefore"] = true });
                    inserted[0].Remove();
                }
                Need(SameTerrainRawToken(initial, current), "terrain initialization changed existing or unknown serialized fields");
                VerifyTerrainRawRemainder(before, after, additions);
                return additions;
            }
            static JArray VerifyGenericAlphaDefaultJson(string before, string after)
            {
                Need(before.Length <= 262144 && after.Length <= 262144, "bounded Generic alpha material JSON required");
                var settings = new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error };
                var initial = JObject.Parse(before, settings); var current = JObject.Parse(after, settings);
                Need(initial.Count == 1 && current.Count == 1 && initial["Material"] is JObject && current["Material"] is JObject,
                    "known Generic Material envelope required");
                var originals = initial["Material"]["m_SavedProperties"] as JObject;
                var values = current["Material"]["m_SavedProperties"] as JObject;
                Need(originals != null && values != null, "Generic saved property table required");
                foreach (var table in new[] { originals, values })
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string kind in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" })
                    {
                        Need(table[kind] is JArray, "Generic property table shape");
                        foreach (var row in (JArray)table[kind])
                            Need(TerrainObject(row, "first", "second") && row["first"].Type == JTokenType.String
                                && !string.IsNullOrEmpty(row.Value<string>("first")) && names.Add(row.Value<string>("first")),
                                "duplicate/malformed Generic material property");
                    }
                }
                string inverse = after; var result = new JArray();
                foreach (var property in new[] { (Name: "_SrcBlendAlpha", Value: 1f, Fragment: "{\"first\":\"_SrcBlendAlpha\",\"second\":1.0}"),
                    (Name: "_DstBlendAlpha", Value: 0f, Fragment: "{\"first\":\"_DstBlendAlpha\",\"second\":0.0}") })
                {
                    if (((JArray)originals["m_Floats"]).Any(row => row.Value<string>("first") == property.Name)) continue;
                    var inserted = ((JArray)values["m_Floats"]).Where(row => row.Value<string>("first") == property.Name).ToArray();
                    if (inserted.Length == 0) continue;
                    Need(inserted.Length == 1 && inserted[0]["second"].Type == JTokenType.Float
                        && BitConverter.DoubleToInt64Bits(inserted[0]["second"].Value<double>()) == BitConverter.DoubleToInt64Bits((double)property.Value),
                        "Generic alpha native default token/bits differ");
                    int at = inverse.IndexOf(property.Fragment, StringComparison.Ordinal), end = at + property.Fragment.Length;
                    Need(at > 0 && end < inverse.Length && inverse.IndexOf(property.Fragment, at + 1, StringComparison.Ordinal) < 0
                        && (inverse[at - 1] == '[' || inverse[at - 1] == ',') && (inverse[end] == ']' || inverse[end] == ','),
                        "Generic exact raw insertion not unique/bounded");
                    if (inverse[at - 1] == ',') inverse = inverse.Remove(at - 1, property.Fragment.Length + 1);
                    else if (inverse[end] == ',') inverse = inverse.Remove(at, property.Fragment.Length + 1);
                    else inverse = inverse.Remove(at, property.Fragment.Length);
                    result.Add(new JObject { ["table"] = "m_Floats", ["name"] = property.Name,
                        ["addedValueBits"] = BitConverter.SingleToInt32Bits(property.Value), ["absentBefore"] = true });
                }
                Need(inverse == before, "Generic initialization changed existing/unknown raw bytes");
                return result;
            }
            static JArray VerifyReadOnlyGenericAlphaInitialization(Material material, string before, string after)
            {
                var shader = material.shader;
                Need(shader != null && AssetDatabase.Contains(shader) && AssetDatabase.GetAssetPath(shader) == GenericAlphaGraphPath
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string guid, out long localId)
                    && guid == "0730dae39bc73f34796280af9875ce14" && localId == -6465566751694194690
                    && AssetDatabase.GUIDToAssetPath(guid) == GenericAlphaGraphPath
                    && FileHash(GenericAlphaGraphPath) == GenericAlphaGraphSHA
                    && FileHash(GenericAlphaGraphPath + ".meta") == "9c681f8786e99e3ce8899a097021d52085704474595d5cef5ef28082edaccf17"
                    && FileHash(GenericAlphaDeclarationPath) == GenericAlphaDeclarationSHA, "Generic alpha shader/declaration identity changed");
                JArray additions = VerifyGenericAlphaDefaultJson(before, after);
                foreach (var addition in additions)
                {
                    string name = addition.Value<string>("name"); float expected = name == "_SrcBlendAlpha" ? 1f : 0f;
                    int index = shader.FindPropertyIndex(name);
                    Need(index >= 0 && shader.GetPropertyType(index) == ShaderPropertyType.Float
                        && Same(shader.GetPropertyDefaultFloatValue(index), expected) && Same(material.GetFloat(name), expected),
                        "Generic alpha declaration/effective default differs");
                    addition["shaderDefaultBits"] = BitConverter.SingleToInt32Bits(expected);
                    addition["effectiveValueBits"] = BitConverter.SingleToInt32Bits(material.GetFloat(name));
                }
                Need(additions.Count > 0 && !EditorUtility.IsDirty(material) && EditorJsonUtility.ToJson(material) == after,
                    "Generic initialization changed after exact proof");
                return additions;
            }
            void VerifyGenericAlphaInitializationPolicyCases()
            {
                Need(_genericAlphaInitializationPolicyCases.Count == 0, "Generic alpha initialization cases repeated");
                const string before = "{\"Material\":{\"m_Name\":\"fixture\",\"m_SavedProperties\":{\"m_Floats\":[{\"first\":\"existing\",\"second\":2.5}],\"m_Colors\":[],\"m_TexEnvs\":[],\"m_Ints\":[]}}}";
                const string src = "{\"first\":\"_SrcBlendAlpha\",\"second\":1.0}";
                const string dst = "{\"first\":\"_DstBlendAlpha\",\"second\":0.0}";
                string Changed() => before.Replace("\"second\":2.5}]", "\"second\":2.5}," + src + "," + dst + "]");
                void Case(string name, string original, string changed, bool accepted, int count = 0)
                {
                    bool actual = false; string error = null;
                    try { actual = VerifyGenericAlphaDefaultJson(original, changed).Count == count; }
                    catch (Exception failure) when (failure is InvalidOperationException || failure is Newtonsoft.Json.JsonReaderException) { error = failure.Message; }
                    bool passed = actual == accepted && (accepted || error != null);
                    _genericAlphaInitializationPolicyCases.Add(new JObject { ["name"] = name, ["status"] = passed ? "PASS" : "FAIL",
                        ["expectedAcceptance"] = accepted, ["actualAcceptance"] = actual, ["refusal"] = error });
                    Need(passed, "Generic alpha initialization policy case failed: " + name);
                }
                Case("exact-two-absent-defaults", before, Changed(), true, 2);
                Case("unchanged-valid-state", before, before, true);
                Case("one-already-present-unchanged", Changed().Replace("," + dst, ""), Changed(), true, 1);
                Case("changed-existing-refused", before, Changed().Replace("\"second\":2.5", "\"second\":3.0"), false);
                Case("changed-existing-alpha-refused", Changed().Replace("," + dst, ""), Changed().Replace(src, src.Replace("1.0", "0.0")), false);
                Case("wrong-new-value-refused", before, Changed().Replace(src, src.Replace("1.0", "2.0")), false);
                Case("integer-type-refused", before, Changed().Replace(dst, dst.Replace("0.0", "0")), false);
                Case("negative-zero-refused", before, Changed().Replace(dst, dst.Replace("0.0", "-0.0")), false);
                Case("unknown-new-property-refused", before, Changed().Replace(dst, dst + ",{\"first\":\"unknown\",\"second\":0.0}"), false);
                Case("duplicate-slot-refused", before, Changed().Replace(dst, dst + "," + dst), false);
                Case("duplicate-json-key-refused", before, Changed().Replace("\"m_Name\":\"fixture\"", "\"m_Name\":\"fixture\",\"m_Name\":\"fixture\""), false);
                Case("malformed-row-refused", before, Changed().Replace(dst, "{\"first\":\"_DstBlendAlpha\"}"), false);
                Case("malformed-json-refused", before, Changed().Substring(1), false);
                Case("changed-unknown-field-refused", before, Changed().Replace("\"m_Name\":\"fixture\"", "\"m_Name\":\"different\""), false);
                Case("wrong-table-refused", before, Changed().Replace("," + dst, "").Replace("\"m_Colors\":[]", "\"m_Colors\":[" + dst + "]"), false);
            }
            static JArray VerifyTriplanarQueueDefaultJson(string before, string after)
            {
                Need(before.Length <= 262144 && after.Length <= 262144, "bounded Triplanar queue material JSON required");
                var settings = new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error };
                var initial = JObject.Parse(before, settings); var current = JObject.Parse(after, settings);
                Need(initial.Count == 1 && current.Count == 1 && initial["Material"] is JObject && current["Material"] is JObject,
                    "known Triplanar Material envelope required");
                var originals = initial["Material"]["m_SavedProperties"] as JObject;
                var values = current["Material"]["m_SavedProperties"] as JObject;
                Need(originals != null && values != null, "Triplanar saved property table required");
                foreach (var table in new[] { originals, values })
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string kind in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" })
                    {
                        Need(table[kind] is JArray, "Triplanar property table shape");
                        foreach (var row in (JArray)table[kind])
                            Need(TerrainObject(row, "first", "second") && row["first"].Type == JTokenType.String
                                && !string.IsNullOrEmpty(row.Value<string>("first")) && names.Add(row.Value<string>("first")),
                                "duplicate/malformed Triplanar material property");
                    }
                }
                string inverse = after; var result = new JArray();
                foreach (var property in new[] { (Name: "_BUILTIN_QueueControl", Value: -1f, Fragment: "{\"first\":\"_BUILTIN_QueueControl\",\"second\":-1.0}"),
                    (Name: "_BUILTIN_QueueOffset", Value: 0f, Fragment: "{\"first\":\"_BUILTIN_QueueOffset\",\"second\":0.0}") })
                {
                    if (((JArray)originals["m_Floats"]).Any(row => row.Value<string>("first") == property.Name)) continue;
                    var inserted = ((JArray)values["m_Floats"]).Where(row => row.Value<string>("first") == property.Name).ToArray();
                    if (inserted.Length == 0) continue;
                    Need(inserted.Length == 1 && inserted[0]["second"].Type == JTokenType.Float
                        && BitConverter.DoubleToInt64Bits(inserted[0]["second"].Value<double>()) == BitConverter.DoubleToInt64Bits((double)property.Value),
                        "Triplanar queue native default token/bits differ");
                    int at = inverse.IndexOf(property.Fragment, StringComparison.Ordinal), end = at + property.Fragment.Length;
                    Need(at > 0 && end < inverse.Length && inverse.IndexOf(property.Fragment, at + 1, StringComparison.Ordinal) < 0
                        && (inverse[at - 1] == '[' || inverse[at - 1] == ',') && (inverse[end] == ']' || inverse[end] == ','),
                        "Triplanar exact raw insertion not unique/bounded");
                    if (inverse[at - 1] == ',') inverse = inverse.Remove(at - 1, property.Fragment.Length + 1);
                    else if (inverse[end] == ',') inverse = inverse.Remove(at, property.Fragment.Length + 1);
                    else inverse = inverse.Remove(at, property.Fragment.Length);
                    result.Add(new JObject { ["table"] = "m_Floats", ["name"] = property.Name,
                        ["addedValueBits"] = BitConverter.SingleToInt32Bits(property.Value), ["absentBefore"] = true });
                }
                Need(inverse == before, "Triplanar initialization changed existing/unknown raw bytes");
                return result;
            }
            static JArray VerifyReadOnlyTriplanarQueueInitialization(Material material, string before, string after)
            {
                const string graph = "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph";
                const string declaration = "Library/PackageCache/com.unity.shadergraph@8d7376ec43ee/Editor/Generation/Targets/BuiltIn/Editor/ShaderGraph/Targets/BuiltInLitSubTarget.cs";
                const string names = "Library/PackageCache/com.unity.shadergraph@8d7376ec43ee/Editor/Generation/Targets/BuiltIn/Editor/ShaderGraph/BuiltInProperties.cs";
                var shader = material.shader;
                Need(shader != null && AssetDatabase.Contains(shader) && AssetDatabase.GetAssetPath(shader) == graph
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string guid, out long localId)
                    && guid == "e17f8fe2503580447a3784d34b316d11" && localId == -6465566751694194690
                    && AssetDatabase.GUIDToAssetPath(guid) == graph
                    && FileHash(graph) == "d2aaef1e6a3e2ec2b8c49003c584901e5d2de73d6d24f67c070db3baa19795d6"
                    && FileHash(graph + ".meta") == "4c584a6f42b476b4b64d47bf40e3ff4b6ce218e4037464c73769200d03e5ebac"
                    && FileHash(declaration) == "8ab4b50ea598558b64a87e08456b37262bf87be6671065b5800dbdba3fd6a4ab" && FileHash(names) == "5e11391d8cd2d6244661a94dd0922ba99d6c8e62e6b9f047bd90efd8e4938c10",
                    "Triplanar queue graph/declaration identity changed");
                JArray additions = VerifyTriplanarQueueDefaultJson(before, after);
                foreach (var addition in additions)
                {
                    string name = addition.Value<string>("name"); float expected = name == "_BUILTIN_QueueControl" ? -1f : 0f;
                    int index = shader.FindPropertyIndex(name);
                    Need(index >= 0 && shader.GetPropertyType(index) == ShaderPropertyType.Float
                        && (shader.GetPropertyFlags(index) & ShaderPropertyFlags.HideInInspector) != 0
                        && Same(shader.GetPropertyDefaultFloatValue(index), expected) && Same(material.GetFloat(name), expected),
                        "Triplanar hidden typed declaration/effective queue default differs");
                    addition["shaderDefaultBits"] = BitConverter.SingleToInt32Bits(expected);
                    addition["effectiveValueBits"] = BitConverter.SingleToInt32Bits(material.GetFloat(name));
                }
                Need(additions.Count > 0 && !EditorUtility.IsDirty(material) && EditorJsonUtility.ToJson(material) == after,
                    "Triplanar initialization changed after exact proof");
                return additions;
            }
            void VerifyTriplanarQueueInitializationPolicyCases()
            {
                Need(_triplanarQueueInitializationPolicyCases.Count == 0, "Triplanar queue initialization cases repeated");
                const string before = "{\"Material\":{\"m_Name\":\"fixture\",\"m_SavedProperties\":{\"m_Floats\":[{\"first\":\"existing\",\"second\":2.5}],\"m_Colors\":[],\"m_TexEnvs\":[],\"m_Ints\":[]}}}";
                const string src = "{\"first\":\"_BUILTIN_QueueControl\",\"second\":-1.0}";
                const string dst = "{\"first\":\"_BUILTIN_QueueOffset\",\"second\":0.0}";
                string Changed() => before.Replace("\"second\":2.5}]", "\"second\":2.5}," + src + "," + dst + "]");
                void Case(string name, string original, string changed, bool accepted, int count = 0)
                {
                    bool actual = false; string error = null;
                    try { actual = VerifyTriplanarQueueDefaultJson(original, changed).Count == count; }
                    catch (Exception failure) when (failure is InvalidOperationException || failure is Newtonsoft.Json.JsonReaderException) { error = failure.Message; }
                    bool passed = actual == accepted && (accepted || error != null);
                    _triplanarQueueInitializationPolicyCases.Add(new JObject { ["name"] = name, ["status"] = passed ? "PASS" : "FAIL",
                        ["expectedAcceptance"] = accepted, ["actualAcceptance"] = actual, ["refusal"] = error });
                    Need(passed, "Triplanar queue initialization policy case failed: " + name);
                }
                Case("exact-two-absent-defaults", before, Changed(), true, 2);
                Case("unchanged-valid-state", before, before, true);
                Case("one-already-present-unchanged", Changed().Replace("," + dst, ""), Changed(), true, 1);
                Case("changed-existing-refused", before, Changed().Replace("\"second\":2.5", "\"second\":3.0"), false);
                Case("changed-existing-alpha-refused", Changed().Replace("," + dst, ""), Changed().Replace(src, src.Replace("1.0", "0.0")), false);
                Case("wrong-new-value-refused", before, Changed().Replace(src, src.Replace("1.0", "2.0")), false);
                Case("integer-type-refused", before, Changed().Replace(dst, dst.Replace("0.0", "0")), false);
                Case("negative-zero-refused", before, Changed().Replace(dst, dst.Replace("0.0", "-0.0")), false);
                Case("unknown-new-property-refused", before, Changed().Replace(dst, dst + ",{\"first\":\"unknown\",\"second\":0.0}"), false);
                Case("duplicate-slot-refused", before, Changed().Replace(dst, dst + "," + dst), false);
                Case("duplicate-json-key-refused", before, Changed().Replace("\"m_Name\":\"fixture\"", "\"m_Name\":\"fixture\",\"m_Name\":\"fixture\""), false);
                Case("malformed-row-refused", before, Changed().Replace(dst, "{\"first\":\"_BUILTIN_QueueOffset\"}"), false);
                Case("malformed-json-refused", before, Changed().Substring(1), false);
                Case("changed-unknown-field-refused", before, Changed().Replace("\"m_Name\":\"fixture\"", "\"m_Name\":\"different\""), false);
                Case("wrong-table-refused", before, Changed().Replace("," + dst, "").Replace("\"m_Colors\":[]", "\"m_Colors\":[" + dst + "]"), false);
            }
            static JArray VerifyReadOnlyMaterialInitialization(Material material, string before, string after)
            {
                if (before == after) return new JArray();
                if (material.shader != null && AssetDatabase.GetAssetPath(material.shader) == "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph")
                    return VerifyReadOnlyTriplanarQueueInitialization(material, before, after);
                if (material.shader != null && AssetDatabase.GetAssetPath(material.shader) == GenericAlphaGraphPath)
                    return VerifyReadOnlyGenericAlphaInitialization(material, before, after);
                const string path = "Assets/Art/Kromka/Shaders/KromkaGlobalTerrain.shader";
                if (material.shader == null || AssetDatabase.GetAssetPath(material.shader) != path)
                    return VerifyReadOnlyWaterInitialization(material, before, after);
                var shader = material.shader;
                Need(shader.name == "Realm of Ashes/Kromka Global Terrain" && AssetDatabase.Contains(shader)
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string guid, out long localId)
                    && guid == "56b585a9e8fb16b4984e235e3bb7826d" && localId == 4800000
                    && AssetDatabase.AssetPathToGUID(path) == guid
                    && FileHash(path) == "3facfcd8565930870a82859ecbad6a54e2d1a5ea826c3e8bb83d74930919753e"
                    && FileHash(path + ".meta") == "86cc5cee6bac9a97ef95c1e7025bd5b80563909ae1ff8a2d76eefa4a0fc6c890",
                    "terrain initialization shader identity/source changed");
                int enable = shader.FindPropertyIndex("_ShoreOverlayEnabled"), uv = shader.FindPropertyIndex("_RegionalUVTransform"), overlay = shader.FindPropertyIndex("_ShoreOverlay");
                Need(enable >= 0 && uv >= 0 && overlay >= 0 && shader.GetPropertyType(enable) == ShaderPropertyType.Float
                    && Same(shader.GetPropertyDefaultFloatValue(enable), 0) && Same(material.GetFloat("_ShoreOverlayEnabled"), 0)
                    && shader.GetPropertyType(uv) == ShaderPropertyType.Vector, "terrain typed enable/UV declaration changed");
                Vector4 declared = shader.GetPropertyDefaultVectorValue(uv), effective = material.GetVector("_RegionalUVTransform");
                Need(Same(declared.x, 1) && Same(declared.y, 1) && Same(declared.z, 0) && Same(declared.w, 0)
                    && Same(effective.x, 1) && Same(effective.y, 1) && Same(effective.z, 0) && Same(effective.w, 0)
                    && shader.GetPropertyType(overlay) == ShaderPropertyType.Texture
                    && shader.GetPropertyTextureDimension(overlay) == TextureDimension.Tex2D && shader.GetPropertyTextureDefaultName(overlay) == "black"
                    && material.GetTexture("_ShoreOverlay") == null, "terrain typed UV/texture default changed");
                Vector2 scale = material.GetTextureScale("_ShoreOverlay"), offset = material.GetTextureOffset("_ShoreOverlay");
                Need(Same(scale.x, 1) && Same(scale.y, 1) && Same(offset.x, 0) && Same(offset.y, 0), "terrain effective overlay transform changed");
                JArray additions = VerifyTerrainDefaultJson(before, after);
                Need(additions.Count > 0 && EditorJsonUtility.ToJson(material) == after && !EditorUtility.IsDirty(material),
                    "terrain read-only initialization did not preserve its observed state");
                return additions;
            }
            void VerifyMaterialInitializationPolicyCases()
            {
                Need(_materialInitializationPolicyCases.Count == 0, "material initialization cases repeated");
                const string before = "{\"Material\":{\"m_Name\":\"fixture\",\"m_SavedProperties\":{\"m_Floats\":[{\"first\":\"existing\",\"second\":2.5},{\"first\":\"zero\",\"second\":0.0}],\"m_Colors\":[],\"m_TexEnvs\":[],\"m_Ints\":[]}}}";
                JObject Changed()
                {
                    var value = JObject.Parse(before); var saved = (JObject)value["Material"]["m_SavedProperties"];
                    ((JArray)saved["m_Floats"]).Add(JObject.Parse("{\"first\":\"_ShoreOverlayEnabled\",\"second\":0.0}"));
                    ((JArray)saved["m_Colors"]).Add(JObject.Parse("{\"first\":\"_RegionalUVTransform\",\"second\":{\"r\":1.0,\"g\":1.0,\"b\":0.0,\"a\":0.0}}"));
                    ((JArray)saved["m_TexEnvs"]).Add(JObject.Parse("{\"first\":\"_ShoreOverlay\",\"second\":{\"m_Texture\":{\"instanceID\":0},\"m_Scale\":{\"x\":1.0,\"y\":1.0},\"m_Offset\":{\"x\":0.0,\"y\":0.0}}}"));
                    return value;
                }
                void Case(string name, string original, string changed, bool accepted, int count = 0)
                {
                    bool actual = false; string error = null;
                    try { actual = VerifyTerrainDefaultJson(original, changed).Count == count; }
                    catch (Exception failure) when (failure is InvalidOperationException || failure is Newtonsoft.Json.JsonReaderException) { error = failure.Message; }
                    bool passed = actual == accepted && (accepted || error != null);
                    _materialInitializationPolicyCases.Add(new JObject { ["name"] = name, ["status"] = passed ? "PASS" : "FAIL",
                        ["expectedAcceptance"] = accepted, ["actualAcceptance"] = actual, ["refusal"] = error });
                    Need(passed, "terrain initialization policy case failed: " + name);
                }
                string Json(JObject value) => value.ToString(Newtonsoft.Json.Formatting.None);
                Case("exact-three-proved-default-insertions", before, Json(Changed()), true, 3);
                Case("unchanged-serialized-state", before, before, true);
                var prior = Changed(); ((JArray)prior["Material"]["m_SavedProperties"]["m_Floats"]).Last.Remove();
                Case("one-remaining-absent-default", Json(prior), Json(Changed()), true, 1);
                var wrong = Changed(); wrong["Material"]["unexpected"] = 1; Case("unknown-field-refused", before, Json(wrong), false);
                wrong = Changed(); wrong["Material"]["m_SavedProperties"]["m_Floats"][0]["second"] = 3.0;
                Case("changed-existing-float-refused", before, Json(wrong), false);
                string signedZero = Json(Changed()).Replace("\"first\":\"zero\",\"second\":0.0", "\"first\":\"zero\",\"second\":-0.0");
                Need(signedZero != Json(Changed()), "signed-zero regression mutation was vacuous");
                Case("existing-positive-to-negative-zero-refused", before, signedZero, false);
                wrong = Changed(); wrong["Material"]["m_SavedProperties"]["m_TexEnvs"][0]["second"]["m_Texture"]["instanceID"] = 1;
                Case("nonnull-texture-refused", before, Json(wrong), false);
                wrong = Changed(); wrong["Material"]["m_SavedProperties"]["m_Floats"].Last["second"] = 1.0;
                Case("wrong-enable-bits-refused", before, Json(wrong), false);
                Case("integer-in-place-of-float-refused", before, Json(Changed()).Replace("\"first\":\"_ShoreOverlayEnabled\",\"second\":0.0",
                    "\"first\":\"_ShoreOverlayEnabled\",\"second\":0"), false);
                wrong = Changed(); wrong["Material"]["m_SavedProperties"]["m_Colors"][0]["second"]["g"] = 0.0;
                Case("wrong-vector-bits-refused", before, Json(wrong), false);
                wrong = Changed(); wrong["Material"]["m_SavedProperties"]["m_TexEnvs"][0]["second"]["m_Scale"]["x"] = 2.0;
                Case("wrong-texture-scale-refused", before, Json(wrong), false);
                wrong = Changed(); wrong["Material"]["m_SavedProperties"]["m_TexEnvs"][0]["second"]["extra"] = 0;
                Case("unknown-texture-field-refused", before, Json(wrong), false);
                wrong = Changed(); var floats = (JArray)wrong["Material"]["m_SavedProperties"]["m_Floats"]; floats.Add(floats.Last.DeepClone());
                Case("duplicate-property-slot-refused", before, Json(wrong), false);
                Case("duplicate-json-object-key-refused", before, Json(Changed()).Replace("\"instanceID\":0", "\"instanceID\":0,\"instanceID\":0"), false);
                VerifyGenericAlphaInitializationPolicyCases();
                VerifyTriplanarQueueInitializationPolicyCases();
                Need(_triplanarQueueInitializationPolicyCases.Count == 15 && _triplanarQueueInitializationPolicyCases.All(row => row.Value<string>("status") == "PASS"), "Triplanar queue initialization policy cases failed");
            }
            void PrepareMaterialBaselines()
            {
                Need(_materialInitializationPolicyCases.Count == 14 && _materialInitializationPolicyCases.All(row => row.Value<string>("status") == "PASS"),
                    "early terrain initialization policy cases did not pass");
                Need(!_materialBaselinesCommitted && _materialStates.Count == 0 && _materialRawBefore.Count > 0
                    && _materialRawBefore.Count == _materialPaths.Count, "material baseline was already committed or incomplete");
                Need(_genericAlphaInitializationPolicyCases.Count == 15 && _genericAlphaInitializationPolicyCases.All(row => row.Value<string>("status") == "PASS"),
                    "early Generic alpha initialization policy cases did not pass");
                // Bind the exact declaration bytes through final CheckSources as well as the static proof.
                Remember(GenericAlphaDeclarationPath);
                MaterialRawCheckpoint("Prepare.enter");
                var materials = _materialRawBefore.Keys.OrderBy(item => AssetDatabase.GetAssetPath(item), StringComparer.Ordinal).ToArray();
                // All materials/textures/shaders have been registered before any
                // baseline is committed: a late dependency cannot warm an earlier
                // material behind a supposedly strict snapshot.
                foreach (var material in materials)
                {
                    string[] dependencies = AssetDatabase.GetDependencies(AssetDatabase.GetAssetPath(material), true);
                    MaterialRawCheckpoint("Prepare.afterGetDependencies");
                    foreach (string dependency in dependencies) RememberAsset(dependency);
                    MaterialRawCheckpoint("Prepare.afterRememberDependencies");
                }
                var raw = new Dictionary<Material, string>(); var effective = new Dictionary<Material, string>();
                var rounds = materials.ToDictionary(material => material, material => new JArray());
                var witnesses = new Dictionary<Material, JObject>();
                foreach (var material in materials)
                {
                    string initial = _materialRawBefore[material];
                    var witness = new JObject { ["path"] = AssetDatabase.GetAssetPath(material), ["name"] = material.name,
                        ["inputs"] = new JObject { ["material"] = DescribeShaderInput(material), ["shader"] = DescribeShaderInput(material.shader) },
                        ["rounds"] = rounds[material], ["initialRawSHA256"] = Hash(initial), ["initialRawJson"] = initial,
                        ["baselinePolicyVerified"] = false, ["noSettersSavesOrDirtyClears"] = true };
                    witnesses.Add(material, witness); _materialBaselineWarmups.Add(witness);
                    MaterialRawCheckpoint("Prepare.afterDescribeShaderInputs");
                }
                for (int pass = 0; pass < 3; pass++) foreach (var material in materials)
                {
                    string properties = EffectiveMaterialProperties(material).ToString(Newtonsoft.Json.Formatting.None);
                    MaterialRawCheckpoint("Prepare.afterEffectiveMaterialProperties.pass" + pass);
                    string[] names = DeclaredTexturePropertyNames(material);
                    MaterialRawCheckpoint("Prepare.afterDeclaredShaderTexturePropertyNames.pass" + pass);
                    Need(names.Length <= 512 && names.Distinct(StringComparer.Ordinal).Count() == names.Length, "unbounded/duplicate texture property names");
                    foreach (string name in names)
                    {
                        var texture = material.GetTexture(name);
                        MaterialRawCheckpoint("Prepare.afterGetTexture.pass" + pass + ":" + name);
                        if (texture == null) continue;
                        Need(!EditorUtility.IsDirty(texture), "texture became dirty during read-only baseline preparation");
                        string path = AssetDatabase.GetAssetPath(texture); RememberAsset(path);
                        if (path.StartsWith("Assets/", StringComparison.Ordinal)) Need(_sharedPlans.ContainsKey(path), "warmup exposed an undeclared texture dependency");
                    }
                    MaterialRawCheckpoint("Prepare.afterTextureDependencyChecks.pass" + pass);
                    string json = EditorJsonUtility.ToJson(material);
                    // Persist the actual raw/effective observation before a strict
                    // guard can throw; failed initialization must remain inspectable.
                    var witness = witnesses[material];
                    witness["lastRawSHA256"] = Hash(json); witness["lastRawJson"] = json;
                    witness["effectiveProperties"] = JArray.Parse(properties);
                    rounds[material].Add(new JObject { ["pass"] = pass, ["rawSHA256"] = Hash(json),
                        ["effectiveSHA256"] = Hash(properties), ["dirty"] = EditorUtility.IsDirty(material) });
                    Need(!EditorUtility.IsDirty(material) && json.Length <= 262144, "material became dirty/unbounded during read-only preparation");
                    if (pass > 0) Need(properties == effective[material], "effective material values changed during read-only preparation");
                    if (pass == 2) Need(json == raw[material], "raw material state did not stabilize in bounded whole-set preparation");
                    raw[material] = json; effective[material] = properties;
                }
                foreach (var material in materials)
                {
                    string final = EditorJsonUtility.ToJson(material), initial = _materialRawBefore[material];
                    var witness = witnesses[material];
                    witness["stableRawSHA256"] = Hash(final); witness["stableRawJson"] = final;
                    witness["dirtyBeforeCommit"] = EditorUtility.IsDirty(material);
                    Need(final == raw[material] && !EditorUtility.IsDirty(material), "material changed before stable baseline commit");
                    witness["stableFinalTwoPasses"] = true;
                    JArray additions = VerifyReadOnlyMaterialInitialization(material, initial, final);
                    witness["permittedLazyDefaultAdditions"] = additions; witness["baselinePolicyVerified"] = true;
                }
                // Recheck the whole set AFTER every proof getter, then again
                // after the complete effective-property pass before atomic commit.
                foreach (var material in materials)
                    Need(EditorJsonUtility.ToJson(material) == raw[material] && !EditorUtility.IsDirty(material)
                        && EffectiveMaterialProperties(material).ToString(Newtonsoft.Json.Formatting.None) == effective[material]
                        && EditorJsonUtility.ToJson(material) == raw[material] && !EditorUtility.IsDirty(material),
                        "whole material set changed after initialization proofs");
                foreach (var material in materials)
                {
                    Need(EditorJsonUtility.ToJson(material) == raw[material] && !EditorUtility.IsDirty(material),
                        "whole material set changed after final effective getters");
                    witnesses[material]["wholeSetRecheckedAfterProofGetters"] = true;
                }
                // Shader getters/copy imports may change only the Editor-owned
                // imported dirty flag. Compare against the FIRST successful native
                // shader snapshot after all material proof getters, before commit.
                if (_stageInput != null) foreach (var material in materials) CheckShader(material);
                foreach (var material in materials)
                    Need(EditorJsonUtility.ToJson(material) == raw[material] && !EditorUtility.IsDirty(material),
                        "whole material set changed while rechecking initial shader witnesses");
                // Commit the complete set once. A failed material cannot leave a
                // partially accepted baseline or permit late registrations.
                foreach (var material in materials) _materialStates.Add(material, raw[material]);
                _materialBaselinesCommitted = true;
            }
            void VerifyMaterialBaselines()
            {
                Need(_materialBaselinesCommitted && _materialStates.Count > 0
                    && _materialStates.Count == _materialRawBefore.Count && _materialStates.Count == _materialPaths.Count,
                    "not every registered material has a verified stable baseline");
                foreach (var pair in _materialStates)
                    Need(pair.Key != null && !EditorUtility.IsDirty(pair.Key) && EditorJsonUtility.ToJson(pair.Key) == pair.Value,
                        "shared material live state changed: " + pair.Key?.name);
            }
            JArray MaterialVersions(string path)
            {
                var rows = new JArray();
                foreach (var item in AssetDatabase.LoadAllAssetsAtPath(path).Where(item => item != null)
                    .OrderBy(item => item.GetType().FullName, StringComparer.Ordinal))
                {
                    if (item is Material) continue;
                    string type = item.GetType().FullName;
                    if (item is UnityEditor.AssetImporters.ImportLog importLog)
                    {
                        // This exact Editor-owned importer artifact is not a saved
                        // material version or a render dependency. Unknown objects
                        // still fail below; actual import errors remain fatal.
                        Need(importLog == AssetImporter.GetImportLog(path), "material ImportLog is not the actual importer-owned log");
                        var entries = importLog.logEntries;
                        int errors = entries == null ? 0 : entries.Count(entry => (entry.flags & UnityEditor.AssetImporters.ImportLogFlags.Error) != 0);
                        _materialImportArtifacts.Add(new JObject { ["path"] = path, ["type"] = type,
                            ["name"] = importLog.name, ["hideFlags"] = importLog.hideFlags.ToString(),
                            ["actualImporterLogIdentity"] = true, ["entryCount"] = entries?.Length ?? 0, ["errorCount"] = errors });
                        Need(errors == 0, "material importer reported errors: " + path);
                        continue;
                    }
                    Need(type.EndsWith(".AssetVersion", StringComparison.Ordinal) && !EditorUtility.IsDirty(item),
                        "standalone material has an unsupported/dirty subasset: " + type);
                    using var serialized = new SerializedObject(item); var version = serialized.FindProperty("version");
                    Need(version != null && version.propertyType == SerializedPropertyType.Integer, "material version marker is malformed");
                    rows.Add(new JObject { ["type"] = type, ["version"] = version.intValue, ["serialized"] = EditorJsonUtility.ToJson(item) });
                }
                return rows;
            }
            void MaterialCopyFailureDiagnostic(Material source, Material clone, string sourcePath, string copyPath,
                string expected, string sourceAfter, string copyAfter, bool sourceDirty, bool copyDirty)
            {
                Need(_materialCopyDiagnostics.Count < 4, "material copy diagnostic count exceeded");
                const int limit = 262144;
                JToken Raw(string raw) => raw != null && raw.Length <= limit ? new JValue(raw) : JValue.CreateNull();
                JArray Difference(string left, string right)
                {
                    if (left == null || right == null || left.Length > limit || right.Length > limit) return new JArray();
                    var a = StageMaterialLeaves(JObject.Parse(left)); var b = StageMaterialLeaves(JObject.Parse(right));
                    var rows = new JArray();
                    foreach (string key in a.Keys.Union(b.Keys).OrderBy(value => value, StringComparer.Ordinal))
                    {
                        a.TryGetValue(key, out var before); b.TryGetValue(key, out var after);
                        if (JToken.DeepEquals(before, after)) continue;
                        if (rows.Count == 128) break;
                        string Small(JToken value) { string text = value?.ToString(Newtonsoft.Json.Formatting.None); return text == null || text.Length <= 2048 ? text : text.Substring(0, 2048) + "[truncated]"; }
                        rows.Add(new JObject { ["path"] = key, ["before"] = Small(before), ["after"] = Small(after) });
                    }
                    return rows;
                }
                // Failure predicates/raw snapshots above are captured BEFORE these
                // diagnostic getters. Their observations can never admit/rebase a copy.
                JObject Effective(Material material)
                {
                    if (material == null) return new JObject { ["missing"] = true };
                    var row = new JObject();
                    try { row["properties"] = EffectiveMaterialProperties(material); }
                    catch (Exception error) { row["getterError"] = error.ToString(); }
                    string raw = EditorJsonUtility.ToJson(material);
                    row["nativeRawAfterDiagnosticGetters"] = Raw(raw); row["nativeRawAfterLength"] = raw.Length;
                    row["nativeRawAfterSHA256"] = Hash(raw); row["dirtyAfterDiagnosticGetters"] = EditorUtility.IsDirty(material);
                    return row;
                }
                var witness = new JObject { ["schema"] = "roa.materialCopyFailureDiagnostic.v1", ["sourcePath"] = sourcePath, ["copyPath"] = copyPath,
                    ["sourceNativeId"] = StageId(source), ["copyNativeId"] = clone == null ? null : StageId(clone),
                    ["sourceDirtyBeforeDiagnosticGetters"] = sourceDirty, ["copyDirtyBeforeDiagnosticGetters"] = copyDirty,
                    ["sourceRawEqualsExpectedBeforeGetters"] = sourceAfter == expected, ["copyRawEqualsExpectedBeforeGetters"] = copyAfter == expected,
                    ["expectedNativeRaw"] = Raw(expected), ["sourceNativeRawAfterCopyBeforeGetters"] = Raw(sourceAfter), ["copyNativeRawAfterCopyBeforeGetters"] = Raw(copyAfter),
                    ["expectedRawLength"] = expected.Length, ["sourceRawLength"] = sourceAfter?.Length, ["copyRawLength"] = copyAfter?.Length,
                    ["expectedRawSHA256"] = Hash(expected), ["sourceRawSHA256"] = sourceAfter == null ? null : Hash(sourceAfter), ["copyRawSHA256"] = copyAfter == null ? null : Hash(copyAfter),
                    ["sourceDiffPathsBeforeGetters"] = Difference(expected, sourceAfter), ["copyDiffPathsBeforeGetters"] = Difference(expected, copyAfter),
                    ["nativeRawPerSnapshotCap"] = limit, ["diffPathCountCap"] = 128,
                    ["nativeRawOmittedForCap"] = expected.Length > limit || sourceAfter?.Length > limit || copyAfter?.Length > limit,
                    ["sourceEffectiveDiagnostic"] = Effective(source), ["copyEffectiveDiagnostic"] = Effective(clone), ["policyRelaxed"] = false, ["baselineRebased"] = false };
                byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(witness.ToString() + "\n"); Need(bytes.Length <= 2 * 1024 * 1024, "material copy diagnostic byte cap exceeded");
                string folder = Path.GetDirectoryName(StageReportPath); Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "material-copy-" + Guid.NewGuid().ToString("N") + ".json");
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) stream.Write(bytes, 0, bytes.Length);
                _materialCopyDiagnostics.Add(new JObject { ["path"] = Path.GetFullPath(path), ["sha256"] = FileHash(path), ["bytes"] = bytes.Length,
                    ["sourcePath"] = sourcePath, ["copyPath"] = copyPath, ["sourceDirtyBeforeGetters"] = sourceDirty, ["copyDirtyBeforeGetters"] = copyDirty,
                    ["sourceRawEqualsExpectedBeforeGetters"] = sourceAfter == expected, ["copyRawEqualsExpectedBeforeGetters"] = copyAfter == expected });
            }
            Material CopyVersionedMaterial(Material source, string sourcePath, string path)
            {
                // Preserve saved importer-version subassets. Creating an unversioned
                // ShaderGraph .mat invokes URP InitializeLatest during CreateAsset;
                // the retained native crash shows its incompatible keyword space.
                RememberAsset("Packages/com.unity.render-pipelines.universal/Editor/AssetPostProcessors/MaterialPostprocessor.cs");
                RememberAsset("Packages/com.unity.render-pipelines.universal/Editor/AssetVersion.cs");
                Need(new FileInfo(sourcePath).Length <= 1024 * 1024, "standalone material is not a bounded material/version asset");
                Need(Path.GetFileNameWithoutExtension(path) == source.name, "copied material filename does not preserve its exact source name");
                JArray versions = MaterialVersions(sourcePath);
                if (source.shader.name == "Synty/Generic_Basic" || source.shader.name.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal))
                    Need(versions.Any(row => row.Value<string>("type") == "UnityEditor.Rendering.Universal.AssetVersion"
                        && row.Value<int>("version") == 10), "reviewed URP material must carry its saved current version10 marker");
                string original = EditorJsonUtility.ToJson(source), guid = AssetDatabase.AssetPathToGUID(sourcePath);
                string[] dependencies = AssetDatabase.GetDependencies(sourcePath, true).Where(item => item != sourcePath)
                    .Append(path).OrderBy(item => item, StringComparer.Ordinal).ToArray();
                Need(AssetDatabase.CopyAsset(sourcePath, path), "could not copy saved versioned material");
                var clone = AssetDatabase.LoadAssetAtPath<Material>(path);
                Need(clone != null && clone != source && AssetDatabase.IsMainAsset(clone)
                    && !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)) && AssetDatabase.AssetPathToGUID(path) != guid,
                    "copied material did not acquire an independent asset identity");
                // Matching basename preserves the saved name without a second
                // rename/save import that generates an embedded ImportLog warning.
                bool sourceDirty = EditorUtility.IsDirty(source), copyDirty = EditorUtility.IsDirty(clone);
                string sourceAfter = EditorJsonUtility.ToJson(source), copyAfter = EditorJsonUtility.ToJson(clone);
                bool unchanged = !sourceDirty && sourceAfter == original && !copyDirty && copyAfter == original;
                if (!unchanged && !sourceDirty && sourceAfter == original && !copyDirty
                    && AssetDatabase.GetAssetPath(source.shader) == "Assets/Synty/PolygonGeneric/Shaders/Triplanar_Basic.shadergraph")
                {
                    // Actual R4a proves the clean owned copy lacks only the two
                    // declared queue defaults present in the read-only source.
                    // Warm this owned copy, prove exact insertion only, then keep
                    // the SAME whole raw/dirty/version/dependency equality below.
                    string beforeWarm = copyAfter; JArray additions;
                    try
                    {
                        string effective = EffectiveMaterialProperties(clone).ToString(Newtonsoft.Json.Formatting.None);
                        copyAfter = EditorJsonUtility.ToJson(clone);
                        additions = VerifyReadOnlyTriplanarQueueInitialization(clone, beforeWarm, copyAfter);
                        Need(!EditorUtility.IsDirty(source) && EditorJsonUtility.ToJson(source) == original,
                            "owned copy warmup changed original material");
                        _materialCopyWarmups.Add(new JObject { ["source"] = sourcePath, ["copy"] = path,
                            ["beforeRawSHA256"] = Hash(beforeWarm), ["afterRawSHA256"] = Hash(copyAfter),
                            ["effectiveSHA256"] = Hash(effective), ["provedDeclaredDefaultAdditions"] = additions,
                            ["sourceNativeRawUnchanged"] = true, ["sourceSetterSaveOrDirtyClearCalled"] = false });
                    }
                    catch (Exception)
                    {
                        MaterialCopyFailureDiagnostic(source, clone, sourcePath, path, original,
                            EditorJsonUtility.ToJson(source), EditorJsonUtility.ToJson(clone), EditorUtility.IsDirty(source), EditorUtility.IsDirty(clone));
                        throw;
                    }
                    sourceDirty = EditorUtility.IsDirty(source); copyDirty = EditorUtility.IsDirty(clone);
                    sourceAfter = EditorJsonUtility.ToJson(source); copyAfter = EditorJsonUtility.ToJson(clone);
                    unchanged = !sourceDirty && sourceAfter == original && !copyDirty && copyAfter == original;
                }
                if (!unchanged) MaterialCopyFailureDiagnostic(source, clone, sourcePath, path, original, sourceAfter, copyAfter, sourceDirty, copyDirty);
                Need(unchanged, "saved material copy changed source or serialized render properties; bounded diagnostic retained");
                Need(JToken.DeepEquals(MaterialVersions(path), versions), "copied importer-version subassets changed");
                Need(AssetDatabase.GetDependencies(path, true).OrderBy(item => item, StringComparer.Ordinal).SequenceEqual(dependencies),
                    "copied material dependency closure changed or retained the source container");
                _materialCopies.Add(new JObject { ["source"] = sourcePath, ["sourceSHA256"] = _sources[sourcePath], ["copy"] = path,
                    ["sourceGuid"] = guid, ["copyGuid"] = AssetDatabase.AssetPathToGUID(path), ["versions"] = versions,
                    ["serializedRenderPropertiesEqual"] = true, ["dependencyClosureEqual"] = true });
                return clone;
            }
            PreparedPositionExtrema PositionBounds(Mesh mesh)
            {
                if (_positionBounds.TryGetValue(mesh, out var bounds)) return bounds;
                bounds = PositionExtrema(mesh.vertices);
                _positionBounds.Add(mesh, bounds); return bounds;
            }
            string SaveMesh(RoaWorldMapExactRenderChunkBaker.Chunk part)
            {
                if (_meshPaths.TryGetValue(part.Mesh, out string path)) return path;
                path = AssetsRoot + "/Meshes/mesh_" + _meshPaths.Count.ToString("D5") + ".asset";
                part.Mesh.UploadMeshData(true); Need(!part.Mesh.isReadable, "render chunk retained CPU readability");
                AssetDatabase.CreateAsset(part.Mesh, path); AssetDatabase.SaveAssetIfDirty(part.Mesh); _meshPaths.Add(part.Mesh, path); return path;
            }
            const int MaximumOwnedImportBatch = 8;
            const long MaximumOwnedImportBatchRawBytes = 16L * 1024 * 1024;
            int _ownedImportDepth, _chunkImportBatches, _freshImportBatches, _maximumChunkImportBatch;
            bool _ownedImportStopFailed;
            sealed class PendingChunkSave
            {
                public SavedChunk Chunk;
                public PilotFar Far;
                public Material Material;
                public MeshRenderer Renderer;
            }
            // Synchronous only: never return/yield to EditorApplication while imports are paused.
            void WithOwnedImportBatch(Action action)
            {
                Need(_ownedImportDepth == 0 && !_ownedImportStopFailed, "owned import batch was not balanced");
                AssetDatabase.StartAssetEditing(); _ownedImportDepth = 1;
                try { action(); }
                finally
                {
                    try { AssetDatabase.StopAssetEditing(); }
                    catch { _ownedImportStopFailed = true; throw; }
                    finally { _ownedImportDepth = 0; }
                }
            }
            void SaveChunkBatch(List<PendingChunkSave> batch, Transform mapRoot,
                Func<RoaWorldMapExactRenderChunkBaker.Chunk, string> meshWriter = null)
            {
                Need(batch.Count > 0 && batch.Count <= MaximumOwnedImportBatch
                    && batch.Sum(item => item.Chunk.Specification.RawGeometryBytes) <= MaximumOwnedImportBatchRawBytes,
                    "owned chunk import batch exceeds its fixed count/raw limit");
                // SharedMaterial/CopyAsset and semantic material checks already ran OUTSIDE this batch.
                WithOwnedImportBatch(() =>
                {
                    foreach (var pending in batch)
                    {
                        var saved = pending.Chunk; var renderer = pending.Renderer;
                        // Staging supplies its monotonic writer here, inside
                        // the SAME bounded edit batch as the prefab save.
                        saved.MeshPath = meshWriter == null ? SaveMesh(saved.Part) : meshWriter(saved.Part);
                        var root = new GameObject("PreparedArchitecture_" + saved.Specification.Key); _transient.Add(root);
                        try
                        {
                            SceneManager.MoveGameObjectToScene(root, _working);
                            Need(root.scene == _working, "chunk was created outside the owned construction scene");
                            var target = CloneChain(renderer.transform, mapRoot, root.transform);
                            if (_pilot) ActivatePilotMobileRole(renderer.transform, target, pending.Far.Owner, mapRoot);
                            target.gameObject.AddComponent<MeshFilter>().sharedMesh = saved.Part.Mesh;
                            var copy = target.gameObject.AddComponent<MeshRenderer>(); EditorUtility.CopySerialized(renderer, copy);
                            copy.sharedMaterials = new[] { pending.Material };
                            Need(copy.enabled == renderer.enabled && copy.shadowCastingMode == renderer.shadowCastingMode
                                && copy.receiveShadows == renderer.receiveShadows && copy.sortingLayerID == renderer.sortingLayerID
                                && copy.sortingOrder == renderer.sortingOrder && copy.sharedMaterial == pending.Material,
                                "renderer state/material mapping changed");
                            if (_pilot) VerifyPilotRendererContext(renderer, copy, root.transform, mapRoot);
                            // Unity documents a null returned object during StartAssetEditing even after successful save.
                            // The strict imported object/reference/closure checks follow StopAssetEditing below.
                            PrefabUtility.SaveAsPrefabAsset(root, saved.PrefabPath, out bool success);
                            Need(success, "could not save exact chunk prefab");
                        }
                        finally { Object.DestroyImmediate(root); _transient.Remove(root); }
                    }
                });
                _chunkImportBatches++; _maximumChunkImportBatch = Math.Max(_maximumChunkImportBatch, batch.Count);
                foreach (var pending in batch)
                {
                    var saved = pending.Chunk;
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(saved.PrefabPath);
                    var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(saved.MeshPath);
                    Need(prefab != null && mesh != null && !mesh.isReadable, "batched chunk asset did not import");
                    var filters = prefab.GetComponentsInChildren<MeshFilter>(true);
                    var renderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
                    Need(filters.Length == 1 && renderers.Length == 1 && filters[0].sharedMesh == mesh
                        && renderers[0].sharedMaterials.Length == 1 && renderers[0].sharedMaterial == pending.Material,
                        "batched prefab did not retain its exact owned mesh/material references");
                    string[] closure = AssetDatabase.GetDependencies(saved.PrefabPath, true);
                    Need(closure.Contains(saved.MeshPath) && !closure.Contains(saved.Specification.SourcePath)
                        && !closure.Any(path => path.StartsWith("Assets/Art/Kromka/WorldSectorSurfaces/", StringComparison.Ordinal)),
                        "chunk still depends on an original heavy geometry container");
                    _chunks.Add(saved); if (_pilot) AttachPilotNear(pending.Far, saved);
                }
                batch.Clear();
            }
            IEnumerator VerifyFreshMeshImports()
            {
                var unique = _chunks.Where(saved => !saved.IsFar).GroupBy(saved => saved.MeshPath, StringComparer.Ordinal)
                    .Select(group => group.First()).ToArray();
                for (int offset = 0; offset < unique.Length; offset += MaximumOwnedImportBatch)
                {
                    var batch = unique.Skip(offset).Take(MaximumOwnedImportBatch).ToArray();
                    var copies = batch.Select((saved, index) => AssetsRoot + "/Validation/m_" + (offset + index + 1).ToString("D5") + ".asset").ToArray();
                    var createdCopies = new List<string>(batch.Length);
                    try
                    {
                        WithOwnedImportBatch(() =>
                        {
                            for (int index = 0; index < batch.Length; index++)
                            {
                                Need(!File.Exists(copies[index]) && !File.Exists(copies[index] + ".meta"), "fresh import path already exists");
                                File.Copy(batch[index].MeshPath, copies[index], false); createdCopies.Add(copies[index]);
                                AssetDatabase.ImportAsset(copies[index], ImportAssetOptions.ForceSynchronousImport);
                            }
                        });
                        _freshImportBatches++;
                        // Keep every independent full expanded-stream oracle; no hash-only geometry shortcut.
                        for (int index = 0; index < batch.Length; index++)
                        {
                            var saved = batch[index]; var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(copies[index]);
                            Need(mesh != null && !mesh.isReadable && mesh != AssetDatabase.LoadAssetAtPath<Mesh>(saved.MeshPath)
                                && AssetDatabase.AssetPathToGUID(copies[index]) != AssetDatabase.AssetPathToGUID(saved.MeshPath)
                                && FileHash(copies[index]) == FileHash(saved.MeshPath), "fresh GUID disk import did not preserve owned render bytes");
                            RoaWorldMapExactRenderChunkBaker.VerifyExpanded(saved.Source, mesh, saved.Part.SubMesh, saved.Part.FirstTriangle, saved.Part.TriangleCount);
                        }
                    }
                    finally
                    {
                        WithOwnedImportBatch(() =>
                        {
                            foreach (string copy in createdCopies)
                                if (File.Exists(copy) || File.Exists(copy + ".meta")) Need(AssetDatabase.DeleteAsset(copy), "could not remove owned fresh import copy");
                        });
                        foreach (string copy in createdCopies) Need(!File.Exists(copy) && !File.Exists(copy + ".meta"), "owned fresh import copy remained");
                    }
                    yield return null;
                }
            }
            IEnumerator Extract(PreparedOwnerSource owner, Transform mapRoot, List<RoaWorldMapPreparedRenderCatalog.Zone> zones)
            {
                string id = owner.name.EndsWith("_LocalAppearance", StringComparison.Ordinal)
                    ? owner.name.Substring(0, owner.name.Length - "_LocalAppearance".Length) : throw new InvalidOperationException("Unknown prepared owner name");
                var renderers = SelectedRenderers(owner); long sourceBytes = 0;
                foreach (var renderer in renderers)
                {
                    var filter = renderer.GetComponent<MeshFilter>();
                    Need(filter != null && filter.sharedMesh != null && renderer.additionalVertexStreams == null && !renderer.HasPropertyBlock()
                        && renderer.probeAnchor == null && renderer.lightProbeProxyVolumeOverride == null
                        && (renderer.lightmapIndex < 0 || renderer.lightmapIndex >= 65534) && renderer.GetComponentInParent<LODGroup>() == null,
                        "unsupported renderer streams/lightmap/probes/LOD dependency: " + renderer.name);
                    Mesh source = filter.sharedMesh;
                    string guid = null; long localId = 0;
                    Need(AssetDatabase.Contains(source) && !EditorUtility.IsDirty(source)
                        && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out guid, out localId), "unsaved/unidentified source Mesh");
                    string sourcePath = AssetDatabase.GetAssetPath(source); Remember(sourcePath); sourceBytes = checked(sourceBytes + RawBytes(source));
                    if (!_sourceGeometry.TryGetValue(source, out string fingerprint))
                    { fingerprint = RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source); _sourceGeometry.Add(source, fingerprint); }
                    if (!_parts.TryGetValue(source, out var parts))
                    { _phase = "partitioning-" + id + ":" + source.name; Progress(true); parts = RoaWorldMapExactRenderChunkBaker.Bake(source); _parts.Add(source, parts); }
                    Material[] slots = renderer.sharedMaterials;
                    Need(slots.Length == source.subMeshCount && slots.All(material => material != null), "saved renderer has unsupported material pass mapping");
                    var frame = RelativeMapFrame(renderer.transform, mapRoot);
                    var pendingSaves = new List<PendingChunkSave>(MaximumOwnedImportBatch);
                    foreach (var part in parts)
                    {
                        Material original = slots[part.SubMesh];
                        Need(original.renderQueue <= 2500 || parts.Count(candidate => candidate.SubMesh == part.SubMesh) == 1,
                            "transparent renderer would change draw sorting when partitioned: " + renderer.name);
                        // Read only the bounded transient chunk positions, before UploadMeshData.
                        float[] mapBounds = TightMapBounds(PositionBounds(part.Mesh), frame);
                        Material material = SharedMaterial(original);
                        PilotFar far = _pilot ? CapturePilotPair(owner, renderer, part, frame, material) : null;
                        string key = "c_" + (_chunks.Count + pendingSaves.Count).ToString("D6"), prefabPath = AssetsRoot + "/Chunks/" + key + ".prefab";
                        pendingSaves.Add(new PendingChunkSave { Far = far, Material = material, Renderer = renderer,
                            Chunk = new SavedChunk { Source = source, Part = part, PrefabPath = prefabPath, MaterialPath = AssetDatabase.GetAssetPath(material),
                                Specification = new RoaWorldMapPreparedRenderCatalog.Chunk { Role = _pilot ? "Near" : null, Key = key, ZoneId = id, AssetName = prefabPath.ToLowerInvariant(),
                                    SharedKeys = Array.Empty<string>(), RawGeometryBytes = part.RawBytes, MapBounds = mapBounds,
                                    SourceMeshName = source.name, SourcePath = sourcePath, SourceGuid = guid, SourceLocalId = localId.ToString(CultureInfo.InvariantCulture),
                                    GeometryFingerprint = fingerprint, SubMesh = part.SubMesh, FirstTriangle = part.FirstTriangle, TriangleCount = part.TriangleCount } } });
                        if (pendingSaves.Count == MaximumOwnedImportBatch)
                        { SaveChunkBatch(pendingSaves, mapRoot); yield return null; }
                    }
                    if (pendingSaves.Count > 0) { SaveChunkBatch(pendingSaves, mapRoot); yield return null; }
                    _sourceRows.Add(new JObject { ["zoneId"] = id, ["mesh"] = source.name, ["sourcePath"] = sourcePath,
                        ["sourceGuid"] = guid, ["sourceLocalId"] = localId.ToString(CultureInfo.InvariantCulture), ["rawBytes"] = RawBytes(source),
                        ["geometryFingerprint"] = fingerprint, ["chunks"] = parts.Count, ["directSiblingOfMobileDetail"] = renderer.transform.parent == owner.transform,
                        ["kind"] = renderer.transform.IsChildOf(owner.MobileDetail != null ? owner.MobileDetail.transform : owner.transform) && renderer.transform != owner.transform ? "base" : "architecture" });
                }
                zones.Add(new RoaWorldMapPreparedRenderCatalog.Zone { Id = id,
                    Context = RoaWorldMapHeightCatalog.SectorContext(owner.name, owner.MapMin, owner.MapMax, RoaWorldMapHeightCatalog.MobileRole),
                    MapMin = owner.MapMin, MapMax = owner.MapMax, SourceArchitectureMeshes = renderers.Length, SourceRawGeometryBytes = sourceBytes });
            }
            static string[] SharedBundleAssets(SharedPlan plan) => plan.Assets ?? new[] { plan.Path };
            JArray PrepareRequiredMaterialFeatureCollections(SharedPlan[] plans)
            {
                var result = new JArray();
                // These are already-owned saved variants whose immutable baselines
                // are verified by the caller before and after the bundle build.
                var materials = _materialPaths.Select(path => AssetDatabase.LoadAssetAtPath<Material>(path)).ToArray();
                Need(materials.All(material => material != null), "required-feature material is missing");
                foreach (var group in materials.GroupBy(material => AssetDatabase.GetAssetPath(material.shader), StringComparer.Ordinal))
                {
                    var plan = plans.SingleOrDefault(value => value.Path == group.Key && value.Kind == "shader");
                    // Package/builtin shaders remain in their existing material
                    // dependency; this repair is for explicitly isolated shaders.
                    if (plan == null) continue;
                    var shader = group.First().shader;
                    var sets = new Dictionary<string, string[]>(StringComparer.Ordinal);
                    var materialRows = new JArray(); bool hasMaterialFeatures = false;
                    foreach (var material in group)
                    {
                        string before = EditorJsonUtility.ToJson(material);
                        var enabled = material.enabledKeywords;
                        string[] keywords = enabled.Where(keyword => keyword.isValid).Select(keyword => keyword.name).Where(name => name != "INSTANCING_ON")
                            .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                        hasMaterialFeatures |= keywords.Length > 0;
                        sets[string.Join("\n", keywords)] = keywords;
                        if (material.enableInstancing)
                        {
                            string[] instanced = keywords.Concat(new[] { "INSTANCING_ON" }).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                            sets[string.Join("\n", instanced)] = instanced;
                        }
                        Need(EditorJsonUtility.ToJson(material) == before && !EditorUtility.IsDirty(material), "required-feature read changed material");
                        materialRows.Add(new JObject { ["path"] = AssetDatabase.GetAssetPath(material), ["sha256"] = FileHash(AssetDatabase.GetAssetPath(material)),
                            ["keywords"] = new JArray(keywords), ["enableInstancing"] = material.enableInstancing,
                            ["undeclaredEnabledNamesNotIncluded"] = new JArray(enabled.Where(keyword => !keyword.isValid).Select(keyword => keyword.name)) });
                    }
                    if (!hasMaterialFeatures) continue;
                    var lightMode = new ShaderTagId("LightMode"); var pipeline = new ShaderTagId("RenderPipeline");
                    var modes = new HashSet<string>(StringComparer.Ordinal);
                    for (int sub = 0; sub < shader.subshaderCount; sub++)
                    {
                        if (shader.FindSubshaderTagValue(sub, pipeline).name != "UniversalPipeline") continue;
                        for (int pass = 0; pass < shader.GetPassCountInSubshader(sub); pass++)
                        {
                            string mode = shader.FindPassTagValue(sub, pass, lightMode).name;
                            if (mode == "Meta" || mode == "SceneSelectionPass" || mode == "Picking") continue;
                            modes.Add(mode);
                        }
                    }
                    // URP ShadowCaster/DepthOnly/etc are LightMode selectors,
                    // not legacy Built-in PassType values. The collection uses
                    // the actual SRP type; default-unlit is a separate documented
                    // SRP type only when that LightMode is present in this shader.
                    var passTypes = new List<PassType> { PassType.ScriptableRenderPipeline };
                    if (modes.Contains("") || modes.Contains("SRPDefaultUnlit")) passTypes.Add(PassType.ScriptableRenderPipelineDefaultUnlit);
                    string collectionPath = AssetsRoot + "/Shared/required_material_features_" + plan.Key + ".shadervariants";
                    Need(!File.Exists(collectionPath) && !File.Exists(collectionPath + ".meta"), "required-feature collection path already exists");
                    if (_stageInput != null) _stageReleasePaths.Add(collectionPath); // Includes partial CreateAsset failures.
                    ShaderVariantCollection collection = null;
                    try
                    {
                        collection = new ShaderVariantCollection { name = "required_material_features_" + plan.Key };
                        foreach (var pass in passTypes) foreach (var keywords in sets.Values)
                        {
                            var variant = new ShaderVariantCollection.ShaderVariant(shader, pass, keywords);
                            collection.Add(variant); Need(collection.Contains(variant), "required shader variant was not retained in collection");
                        }
                        int expectedCount = checked(passTypes.Count * sets.Count);
                        Need(collection.variantCount == expectedCount && collection.shaderCount == 1, "required-feature collection has unexpected variants");
                        AssetDatabase.CreateAsset(collection, collectionPath); AssetDatabase.SaveAssetIfDirty(collection);
                        Need(AssetDatabase.IsMainAsset(collection) && AssetDatabase.GetAssetPath(collection) == collectionPath
                            && !EditorUtility.IsDirty(collection) && File.Exists(collectionPath) && File.Exists(collectionPath + ".meta"), "required-feature collection was not saved cleanly");
                        // Its only shader/dependency closure is exactly the closure
                        // already owned by this shader's existing bundle partition.
                        var shaderClosure = new HashSet<string>(AssetDatabase.GetDependencies(plan.Path, true), StringComparer.Ordinal) { plan.Path };
                        Need(AssetDatabase.GetDependencies(collectionPath, true).Where(path => path != collectionPath).All(shaderClosure.Contains),
                            "required-feature collection gained a dependency outside its shader closure");
                        long native = Math.Max(65536, Profiler.GetRuntimeMemorySizeLong(collection));
                        plan.Assets = new[] { plan.Path, collectionPath }; plan.Native = checked(plan.Native + native);
                        RememberAsset(collectionPath); if (_stageInput != null) StageReleasePath(collectionPath);
                        result.Add(new JObject { ["shaderPath"] = plan.Path, ["shaderSHA256"] = FileHash(plan.Path), ["bundleKey"] = plan.Key,
                            ["path"] = collectionPath, ["sha256"] = FileHash(collectionPath), ["metaSHA256"] = FileHash(collectionPath + ".meta"),
                            ["variantCount"] = collection.variantCount, ["nativeAssetReservationBytes"] = native,
                            ["compiledShaderProgramMemoryMeasured"] = false, ["materialSources"] = materialRows,
                            ["runtimeLightModes"] = new JArray(modes.OrderBy(mode => mode, StringComparer.Ordinal)),
                            ["passTypes"] = new JArray(passTypes.Select(pass => pass.ToString())),
                            ["keywordCombinations"] = new JArray(sets.Values.Select(keywords => new JObject { ["keywords"] = new JArray(keywords),
                                ["instancingOn"] = keywords.Contains("INSTANCING_ON") })),
                            ["globalKeywordCartesianExpansion"] = false, ["warmupOrGlobalPreloadRequested"] = false,
                            ["nativeBuildOrPixelAcceptanceClaimed"] = false });
                    }
                    finally
                    {
                        if (collection != null)
                        {
                            if (AssetDatabase.Contains(collection)) { Need(!EditorUtility.IsDirty(collection), "owned feature collection dirty before unload"); Resources.UnloadAsset(collection); }
                            else Object.DestroyImmediate(collection);
                        }
                    }
                }
                VerifyMaterialBaselines(); return result;
            }
            IEnumerator BuildBundles()
            {
                Need(_materialPaths.Count > 0 && _chunks.Count > 0 && !Directory.Exists(BundleRoot), "empty or reused bundle output");
                Need(_sharedPlans.Count > 0 && _sharedPlans.Count <= RoaWorldMapPreparedRenderCatalog.MaximumSharedBundles, "shared dependency partition exceeds catalog capacity");
                Directory.CreateDirectory(BundleRoot);
                var ordered = _sharedPlans.Values.OrderBy(value => value.Path, StringComparer.Ordinal).ToArray();
                for (int i = 0; i < ordered.Length; i++) ordered[i].Key = "s_" + i.ToString("D5");
                bool sharedInstancing = _chunks.Any(chunk => RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk.Specification));
                JArray requiredMaterialFeatures = sharedInstancing ? PrepareRequiredMaterialFeatureCollections(ordered) : null;
                var builds = ordered.Select(value => new AssetBundleBuild { assetBundleName = value.Key + ".bundle", assetNames = SharedBundleAssets(value) }).ToList();
                builds.AddRange(_chunks.Select(chunk => new AssetBundleBuild { assetBundleName = chunk.Specification.Key + ".bundle", assetNames = new[] { chunk.PrefabPath } }));
                AssetBundleManifest manifest;
                _losslessBuildInvoked = true;
                try { manifest = RoaPreparedRenderBundleBuildPolicy.Build(BundleRoot, builds.ToArray(), _target,
                    sharedInstancing, requiredMaterialFeatures); }
                finally
                {
                    _originalVertexMask = RoaPreparedRenderBundleBuildPolicy.LastOriginalMask;
                    _vertexMaskRestored = RoaPreparedRenderBundleBuildPolicy.LastRestored;
                }
                Need(manifest != null, "owned target bundle build failed");
                RoaWorldMapPreparedRenderCatalog.Bundle Specification(string key, string[] assets, long native)
                {
                    string file = key + ".bundle", path = BundleRoot + "/" + file;
                    // This Editor API READS the matching generated manifest sidecar's CRC.
                    // The independent payload SHA below binds the actual bundle bytes.
                    uint crc = 0;
                    Need(File.Exists(path) && File.Exists(path + ".manifest") && BuildPipeline.GetCRCForAssetBundle(path, out crc), "missing generated bundle/CRC sidecar");
                    long bytes = new FileInfo(path).Length;
                    return new RoaWorldMapPreparedRenderCatalog.Bundle { Key = key, File = file, SHA256 = FileHash(path), Crc = crc,
                        Bytes = bytes, AssetNames = assets.Select(value => value.ToLowerInvariant()).ToArray(), NativeReservationBytes = checked(bytes + native) };
                }
                var sharedFiles = new HashSet<string>(ordered.Select(value => value.Key + ".bundle"), StringComparer.Ordinal);
                var graph = manifest.GetAllAssetBundles().ToDictionary(file => file, file => manifest.GetDirectDependencies(file), StringComparer.Ordinal);
                Need(graph.Count == builds.Count && graph.Keys.OrderBy(value => value, StringComparer.Ordinal)
                    .SequenceEqual(builds.Select(value => value.assetBundleName).OrderBy(value => value, StringComparer.Ordinal)), "built bundle set differs from explicit partition");
                foreach (var item in ordered)
                {
                    string file = item.Key + ".bundle";
                    var actual = DependencyFirst(file, graph);
                    Need(actual.All(sharedFiles.Contains), "shared bundle acquired undeclared/chunk dependencies");
                    var expected = AssetDatabase.GetDependencies(item.Path, true).Where(path => path != item.Path && _sharedPlans.ContainsKey(path))
                        .Select(path => _sharedPlans[path].Key + ".bundle").OrderBy(value => value, StringComparer.Ordinal).ToArray();
                    Need(actual.OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(expected), "shared bundle closure differs from explicit saved dependency graph: " + item.Path);
                }
                _document.Shared = ordered.Select(item => Specification(item.Key, SharedBundleAssets(item), item.Native)).ToArray();
                var specifications = _document.Shared.ToDictionary(value => value.Key, StringComparer.Ordinal);
                var usedShared = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in ordered)
                    _sharedDependencyRows.Add(new JObject { ["key"] = item.Key, ["asset"] = item.Path, ["kind"] = item.Kind,
                        ["nativeObjectReservationBytes"] = item.Native, ["bundleBytes"] = specifications[item.Key].Bytes,
                        ["totalReservationBytes"] = specifications[item.Key].NativeReservationBytes,
                        ["dependencyFirstKeys"] = new JArray(DependencyFirst(item.Key + ".bundle", graph).Select(file => file.Substring(0, file.Length - 7))) });
                foreach (var chunk in _chunks)
                {
                    var dependencies = DependencyFirst(chunk.Specification.Key + ".bundle", graph);
                    bool sharedExact = RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk.Specification);
                    if (sharedExact)
                    {
                        // Marker has NO render asset dependencies. Its explicit typed
                        // resource leases are string-bound, dependency-first and loaded by the same cache.
                        Need(dependencies.Length == 0, "empty shared marker gained native bundle dependencies");
                        dependencies = CompactLogicalDependencies(chunk, graph);
                    }
                    Need(dependencies.Length > 0 && dependencies.All(sharedFiles.Contains)
                        && (chunk.MaterialPaths ?? new[] { chunk.MaterialPath }).All(path => dependencies.Contains(_sharedPlans[path].Key + ".bundle")), "chunk has undeclared or missing material/shared dependencies");
                    var expected = AssetDatabase.GetDependencies(chunk.PrefabPath, true).Where(_sharedPlans.ContainsKey)
                        .Select(path => _sharedPlans[path].Key + ".bundle").OrderBy(value => value, StringComparer.Ordinal).ToArray();
                    Need(sharedExact ? expected.Length == 0 : dependencies.OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(expected),
                        "chunk transitive shared ownership is incomplete or includes foreign assets");
                    chunk.Specification.SharedKeys = dependencies.Select(file => file.Substring(0, file.Length - 7)).ToArray();
                    foreach (string key in chunk.Specification.SharedKeys) usedShared.Add(key);
                    var spec = Specification(chunk.Specification.Key, new[] { chunk.PrefabPath }, sharedExact || chunk.IsFar ? 0 : checked(chunk.Specification.RawGeometryBytes * 2 + 131072));
                    chunk.Specification.Bundle = spec;
                    chunk.Specification.NativeReservationBytes = sharedExact
                        ? RoaWorldMapPreparedRenderCatalog.MinimumSharedMarkerReservationBytes(spec.NativeReservationBytes, chunk.Specification.SharedDrawRecords.Length)
                        : chunk.IsFar
                        ? RoaWorldMapPreparedRenderCatalog.MinimumFarReservationBytes(chunk.Specification.RawGeometryBytes, spec.NativeReservationBytes, chunk.Specification.FarLeaves.Length)
                        : checked(spec.NativeReservationBytes + 65536);
                    long minimum = chunk.Specification.NativeReservationBytes;
                    foreach (string key in chunk.Specification.SharedKeys) minimum = checked(minimum + specifications[key].NativeReservationBytes);
                    _chunkAdmissionRows.Add(new JObject { ["chunk"] = chunk.Specification.Key, ["zone"] = chunk.Specification.ZoneId,
                        ["material"] = chunk.MaterialPath, ["minimumReservationBytes"] = minimum,
                        ["fitsUnchanged96MiBCap"] = minimum <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes });
                    yield return null;
                }
                Need(usedShared.Count == ordered.Length, "partition contains an orphan shared bundle");
                File.WriteAllText(BundleRoot + "/shader-position-policy.json", _shaderPolicies.ToString() + "\n");
            }
        }
    }
}
#endif
