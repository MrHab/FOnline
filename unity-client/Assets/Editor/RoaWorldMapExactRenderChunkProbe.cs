#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Independent synthetic record oracle, fresh-GUID disk import of saved non-readable meshes and exact source hierarchy proof.</summary>
    public static class RoaWorldMapExactRenderChunkProbe
    {
        static Job _job;
        public static bool IsRunning => _job != null;
        public static string CurrentReportPath { get; private set; }
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

        [MenuItem("Realm of Ashes/Native two-heavy slice/Check exact render chunks (synthetic fresh disk import)")]
        public static void Run()
        {
            Need(_job == null && !EditorApplication.isPlayingOrWillChangePlaymode, "Exact render proof requires idle Edit mode.");
            _job = new Job();
            CurrentReportPath = _job.Report;
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Abort;
            EditorApplication.quitting += Abort; EditorApplication.playModeStateChanged += Play;
        }
        static void Play(PlayModeStateChange state) { if (state == PlayModeStateChange.ExitingEditMode) Abort(); }
        static void Abort() { if (_job != null) { _job.Fail(new OperationCanceledException("Editor state change interrupted the exact render proof.")); Finish(); } }
        static void Tick()
        {
            var job = _job; if (job == null) return;
            try { if (!job.Step()) Finish(); }
            catch (Exception error) { job.Fail(error); Finish(); Debug.LogException(error); }
        }
        static void Finish()
        {
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Abort;
            EditorApplication.quitting -= Abort; EditorApplication.playModeStateChanged -= Play;
            var job = _job; _job = null; job?.Dispose();
        }
        static void SameVector(Vector3 a, Vector3 b, string message)
        { Need(Bits(a.x) == Bits(b.x) && Bits(a.y) == Bits(b.y) && Bits(a.z) == Bits(b.z), message); }
        static void SameRotation(Quaternion a, Quaternion b, string message)
        { Need(Bits(a.x) == Bits(b.x) && Bits(a.y) == Bits(b.y) && Bits(a.z) == Bits(b.z) && Bits(a.w) == Bits(b.w), message); }
        static void SameBounds(Bounds a, Bounds b)
        { SameVector(a.center, b.center, "Source conservative bound center changed."); SameVector(a.extents, b.extents, "Source conservative bound extents changed."); }
        static void SameMatrix(Matrix4x4 a, Matrix4x4 b, string message)
        { for (int i = 0; i < 16; i++) Need(Bits(a[i]) == Bits(b[i]), message + " component " + i); }
        static void FloatWord(byte[] bytes, int offset, float value)
        { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, offset, 4); }
        static string BytesHash(byte[] bytes)
        { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static string SourceStamp(Mesh mesh)
        {
            using var buffer = new MemoryStream(); using var writer = new BinaryWriter(buffer);
            writer.Write(mesh.vertexCount); writer.Write((int)mesh.indexFormat);
            var attributes = mesh.GetVertexAttributes(); writer.Write(attributes.Length);
            foreach (var attribute in attributes)
            { writer.Write((int)attribute.attribute); writer.Write((int)attribute.format); writer.Write(attribute.dimension); writer.Write(attribute.stream); }
            using var leases = MeshUtility.AcquireReadOnlyMeshData(mesh); var data = leases[0];
            writer.Write(mesh.vertexBufferCount);
            for (int stream = 0; stream < mesh.vertexBufferCount; stream++)
            { writer.Write(mesh.GetVertexBufferStride(stream)); var bytes = data.GetVertexData<byte>(stream).ToArray(); writer.Write(bytes.Length); writer.Write(bytes); }
            var indices = data.GetIndexData<byte>().ToArray(); writer.Write(indices.Length); writer.Write(indices);
            writer.Write(mesh.subMeshCount);
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                var descriptor = mesh.GetSubMesh(sub); writer.Write(descriptor.indexStart); writer.Write(descriptor.indexCount);
                writer.Write((int)descriptor.topology); writer.Write(descriptor.baseVertex); writer.Write(descriptor.firstVertex); writer.Write(descriptor.vertexCount);
                for (int axis = 0; axis < 3; axis++) { writer.Write(Bits(descriptor.bounds.center[axis])); writer.Write(Bits(descriptor.bounds.extents[axis])); }
            }
            for (int axis = 0; axis < 3; axis++) { writer.Write(Bits(mesh.bounds.center[axis])); writer.Write(Bits(mesh.bounds.extents[axis])); }
            writer.Flush(); using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(buffer.ToArray()));
        }

        static Mesh Fixture()
        {
            // Stream 0 is raw UNorm8 color + Float32 normal + Float32 tangent;
            // stream 1 is xyz + uv. Position is deliberately not in stream 0.
            const int vertices = 70010, triangles = 9001, corners = triangles * 3;
            var mesh = new Mesh { name = "OwnedExactRenderMultiStreamUInt32BaseVertex" };
            try
            {
                mesh.SetVertexBufferParams(vertices,
                    new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 1),
                    new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0),
                    new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 0),
                    new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4, 0),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 1));
                Need(mesh.vertexBufferCount == 2, "Fixture did not create independent vertex streams.");
                for (int stream = 0; stream < 2; stream++)
                {
                    int stride = mesh.GetVertexBufferStride(stream); var bytes = new byte[vertices * stride];
                    for (int v = 0; v < vertices; v++)
                    {
                        int start = v * stride;
                        for (int k = 0; k < stride; k++) bytes[start + k] = (byte)((v * 17 + k * 29 + stream * 67) & 255);
                        foreach (var attr in mesh.GetVertexAttributes())
                        {
                            if (attr.stream != stream || attr.format != VertexAttributeFormat.Float32) continue;
                            int offset = start + mesh.GetVertexAttributeOffset(attr.attribute);
                            for (int k = 0; k < attr.dimension; k++)
                                FloatWord(bytes, offset + k * 4, (v % 997 - 498) * 0.015625f + k * 0.125f + (int)attr.attribute);
                        }
                    }
                    mesh.SetVertexBufferData(bytes, 0, 0, bytes.Length, stream, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                }
                // Sentinels in index-buffer gaps must never be interpreted as faces.
                const int firstStart = 3, secondStart = firstStart + corners + 6;
                var indices = Enumerable.Repeat(uint.MaxValue, secondStart + corners + 3).ToArray();
                for (int i = 0; i < corners; i++) { indices[firstStart + i] = (uint)i; indices[secondStart + i] = (uint)i; }
                mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt32);
                mesh.SetIndexBufferData(indices, 0, 0, indices.Length, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                mesh.subMeshCount = 3;
                var bounds = new Bounds(new Vector3(-0f, 1.25f, -2.5f), new Vector3(600, 700, 800));
                mesh.SetSubMesh(0, new SubMeshDescriptor(firstStart, corners, MeshTopology.Triangles)
                { baseVertex = 2, firstVertex = 2, vertexCount = corners, bounds = bounds }, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                mesh.SetSubMesh(1, new SubMeshDescriptor(secondStart, corners, MeshTopology.Triangles)
                { baseVertex = 42000, firstVertex = 42000, vertexCount = corners, bounds = bounds }, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                mesh.SetSubMesh(2, new SubMeshDescriptor(indices.Length, 0, MeshTopology.Triangles)
                { baseVertex = 0, firstVertex = 0, vertexCount = 0, bounds = bounds }, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                mesh.bounds = bounds;
                Need(mesh.GetSubMesh(1).baseVertex + corners - 1 > ushort.MaxValue, "Fixture did not exercise absolute UInt32 indices.");
                return mesh;
            }
            catch { Object.DestroyImmediate(mesh); throw; }
        }

        // The oracle reads source and target raw streams itself. It never calls
        // the production VerifyExpanded helper or reproduces its vertex remap.
        static long Compare(Mesh source, Mesh target, int submesh, int firstTriangle, int triangleCount, long expectedRawBytes)
        {
            Need(target != null && target.subMeshCount == 1, "Chunk is missing or has extra submeshes.");
            var declaration = source.GetVertexAttributes();
            Need(declaration.SequenceEqual(target.GetVertexAttributes()) && source.vertexBufferCount == target.vertexBufferCount,
                "A saved chunk changed vertex declarations.");
            foreach (var attribute in declaration)
                Need(source.GetVertexAttributeOffset(attribute.attribute) == target.GetVertexAttributeOffset(attribute.attribute), "A saved chunk changed an attribute offset.");
            SameBounds(source.bounds, target.bounds);
            using var leases = MeshUtility.AcquireReadOnlyMeshData(new[] { source, target });
            var input = leases[0]; var output = leases[1];
            var a = source.GetSubMesh(submesh); var b = target.GetSubMesh(0);
            Need(b.topology == MeshTopology.Triangles && b.indexCount == checked(triangleCount * 3), "Saved chunk primitive count changed.");
            SameBounds(source.bounds, b.bounds);
            var a32 = input.GetIndexData<uint>();
            var b16 = target.indexFormat == IndexFormat.UInt16 ? output.GetIndexData<ushort>() : default;
            var b32 = target.indexFormat == IndexFormat.UInt32 ? output.GetIndexData<uint>() : default;
            long compared = 0;
            for (int stream = 0; stream < source.vertexBufferCount; stream++)
            {
                int stride = source.GetVertexBufferStride(stream);
                Need(stride == target.GetVertexBufferStride(stream), "Chunk stream stride changed.");
                var from = input.GetVertexData<byte>(stream); var to = output.GetVertexData<byte>(stream);
                for (int face = 0; face < triangleCount; face++) for (int corner = 0; corner < 3; corner++)
                {
                    int sourceSlot = checked(a.indexStart + (firstTriangle + face) * 3 + corner);
                    int targetSlot = checked(b.indexStart + face * 3 + corner);
                    long sourceVertex = (long)a32[sourceSlot] + a.baseVertex;
                    long targetVertex = (target.indexFormat == IndexFormat.UInt16 ? b16[targetSlot] : b32[targetSlot]) + (long)b.baseVertex;
                    Need(sourceVertex >= 0 && sourceVertex < source.vertexCount && targetVertex >= 0 && targetVertex < target.vertexCount, "Chunk has an invalid absolute index.");
                    int fromByte = checked((int)(sourceVertex * stride)), toByte = checked((int)(targetVertex * stride));
                    for (int k = 0; k < stride; k++)
                        if (from[fromByte + k] != to[toByte + k])
                            throw new InvalidOperationException("Expanded raw record mismatch: submesh=" + submesh + ", face=" + (firstTriangle + face) + ", stream=" + stream + ", corner=" + corner + ", byte=" + k);
                    compared += stride;
                }
            }
            long sumStride = 0; for (int stream = 0; stream < target.vertexBufferCount; stream++) sumStride += target.GetVertexBufferStride(stream);
            long raw = target.vertexCount * sumStride + (target.indexFormat == IndexFormat.UInt16 ? 2L : 4L) * b.indexCount;
            Need(raw == expectedRawBytes && raw > 0 && raw <= RoaWorldMapExactRenderChunkBaker.MaximumChunkRawBytes, "Chunk raw-byte accounting/admission changed.");
            return compared;
        }

        static void Coverage(Mesh source, List<RoaWorldMapExactRenderChunkBaker.Chunk> chunks)
        {
            Need(chunks.Count > source.subMeshCount, "Fixture did not force multiple chunks per nonempty submesh.");
            int previousSub = -1, next = 0;
            foreach (var part in chunks)
            {
                Need(part.SubMesh >= previousSub && part.SubMesh < source.subMeshCount && part.TriangleCount > 0, "Chunk ordering is invalid.");
                if (part.SubMesh != previousSub)
                {
                    if (previousSub >= 0) Need(next == source.GetSubMesh(previousSub).indexCount / 3, "Previous submesh coverage has a gap.");
                    for (int sub = previousSub + 1; sub < part.SubMesh; sub++) Need(source.GetSubMesh(sub).indexCount == 0, "Nonempty source submesh was omitted.");
                    previousSub = part.SubMesh; next = 0;
                }
                Need(part.FirstTriangle == next, "Chunk faces have a gap, duplication or reordering."); next = checked(next + part.TriangleCount);
            }
            Need(previousSub >= 0 && next == source.GetSubMesh(previousSub).indexCount / 3, "Final submesh coverage has a gap.");
            for (int sub = previousSub + 1; sub < source.subMeshCount; sub++) Need(source.GetSubMesh(sub).indexCount == 0, "Trailing nonempty submesh was omitted.");
            for (int sub = 0; sub < 2; sub++) Need(chunks.Count(part => part.SubMesh == sub) > 1, "A heavy synthetic submesh did not split.");
        }

        sealed class Job : IDisposable
        {
            const string Parent = "Assets";
            readonly string _run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff") + "_" + Guid.NewGuid().ToString("N");
            readonly Scene _previous = SceneManager.GetActiveScene();
            readonly Object[] _selection = Selection.objects;
            readonly List<(Scene scene, bool dirty)> _scenes = new List<(Scene, bool)>();
            readonly List<GameObject> _roots = new List<GameObject>();
            readonly double _deadline = EditorApplication.timeSinceStartup + 180;
            readonly JObject _report = new JObject { ["status"] = "RUNNING", ["scope"] = "Independent synthetic raw render records, unchanged TRS and fresh-GUID disk import of saved non-readable meshes only",
                ["playerBundleLoadVerified"] = false, ["actualTwoSectorVisualsVerified"] = false, ["webGlVerified"] = false, ["timingsOrSavingsMeasured"] = false,
                ["forcedNativeUnloadVerified"] = false, ["processMemoryMeasured"] = false };
            readonly JArray _diskImports = new JArray();
            readonly IEnumerator _iterator;
            string _ownedGuid; Scene _scene; Mesh _source;
            List<RoaWorldMapExactRenderChunkBaker.Chunk> _chunks;
            string Root => Parent + "/__RoaExactRenderProbe_" + _run;
            public string Report => Path.Combine("Library", "NativeExactRenderProof", _run, "report.json");
            public Job()
            {
                for (int i = 0; i < SceneManager.sceneCount; i++) { var scene = SceneManager.GetSceneAt(i); _scenes.Add((scene, scene.isDirty)); }
                _iterator = Execute();
            }
            public bool Step()
            { Need(!EditorApplication.isPlayingOrWillChangePlaymode && EditorApplication.timeSinceStartup < _deadline, "Exact render proof exceeded its Edit-mode deadline."); return _iterator.MoveNext(); }
            public void Fail(Exception error) { _report["status"] = error is OperationCanceledException ? "ABORTED" : "FAIL"; _report["error"] = error.ToString(); }
            GameObject NewRoot(string name)
            {
                var root = new GameObject(name); _roots.Add(root);
                SceneManager.MoveGameObjectToScene(root, _scene);
                Need(root.scene == _scene, "Owned object was created outside the owned preview scene."); return root;
            }
            void Hierarchy()
            {
                var original = NewRoot("OwnedOriginalFrame"); var copy = NewRoot("OwnedCopiedFrame");
                original.transform.localPosition = new Vector3(13.5f, -2.25f, 8.125f);
                original.transform.localRotation = Quaternion.Euler(17, -31, 9); original.transform.localScale = new Vector3(1.25f, 0.75f, -2);
                copy.transform.localPosition = original.transform.localPosition; copy.transform.localRotation = original.transform.localRotation; copy.transform.localScale = original.transform.localScale;
                Transform source = original.transform;
                for (int i = 0; i < 3; i++)
                {
                    var child = new GameObject("ExactAncestor_" + i); child.layer = i + 1; child.transform.SetParent(source, false);
                    child.transform.localPosition = new Vector3(i * 0.125f, -i * 1.75f, i + 0.5f);
                    child.transform.localRotation = Quaternion.Euler(i * 7, i * -19, i * 3);
                    child.transform.localScale = new Vector3(1 + i * 0.25f, 1 - i * 0.125f, 1 + i * 0.375f); source = child.transform;
                }
                source.gameObject.SetActive(false);
                var before = source.localToWorldMatrix;
                var jobType = typeof(RoaWorldMapNativeSliceAuthoring).GetNestedType("Job", BindingFlags.NonPublic);
                var method = jobType?.GetMethod("CloneChain", BindingFlags.Static | BindingFlags.NonPublic);
                Need(method != null, "Native authoring CloneChain API is unavailable for the hierarchy proof.");
                var target = method.Invoke(null, new object[] { source, original.transform, copy.transform }) as Transform;
                Need(target != null, "Native authoring did not return the cloned leaf.");
                SameMatrix(before, source.localToWorldMatrix, "Source hierarchy was mutated."); SameMatrix(before, target.localToWorldMatrix, "Cloned world matrix changed.");
                var a = source; var b = target;
                while (a != original.transform)
                {
                    Need(b != null && a.name == b.name && a.gameObject.layer == b.gameObject.layer && a.gameObject.activeSelf == b.gameObject.activeSelf, "Cloned hierarchy identity/layer/activity changed.");
                    SameVector(a.localPosition, b.localPosition, "Cloned local position changed."); SameRotation(a.localRotation, b.localRotation, "Cloned local rotation changed."); SameVector(a.localScale, b.localScale, "Cloned local scale changed.");
                    a = a.parent; b = b.parent;
                }
                Need(b == copy.transform, "Cloned hierarchy has an extra or missing ancestor.");
                _report["exactLocalAndWorldTransforms"] = true;
            }
            IEnumerator Execute()
            {
                Need(!AssetDatabase.IsValidFolder(Root) && !Directory.Exists(Path.GetFullPath(Root)), "Owned output unexpectedly exists.");
                Need(AssetDatabase.IsValidFolder(Parent), "Project Assets folder is unavailable.");
                _ownedGuid = AssetDatabase.CreateFolder(Parent, "__RoaExactRenderProbe_" + _run); Need(!string.IsNullOrEmpty(_ownedGuid), "Could not create the new owned asset folder.");
                _scene = EditorSceneManager.NewPreviewScene();
                Need(_scene.IsValid() && _scene.isLoaded && EditorSceneManager.IsPreviewScene(_scene), "Could not create the owned proof preview scene.");
                Hierarchy(); _source = Fixture(); string sourceStamp = SourceStamp(_source);
                _chunks = RoaWorldMapExactRenderChunkBaker.Bake(_source); Coverage(_source, _chunks);
                Need(SourceStamp(_source) == sourceStamp, "Baking mutated original source geometry or metadata.");
                long beforeBytes = 0, afterBytes = 0; int imported = 0;
                foreach (var part in _chunks)
                {
                    beforeBytes += Compare(_source, part.Mesh, part.SubMesh, part.FirstTriangle, part.TriangleCount, part.RawBytes);
                    string ordinal = imported.ToString("D3"), path = Root + "/chunk_" + ordinal + ".asset";
                    part.Mesh.UploadMeshData(true); Need(!part.Mesh.isReadable, "UploadMeshData did not remove the readable CPU copy.");
                    AssetDatabase.CreateAsset(part.Mesh, path); AssetDatabase.SaveAssetIfDirty(part.Mesh);
                    var saved = part.Mesh;
                    bool savedIdentity = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(saved, out string savedGuid, out long savedLocalId);
                    Need(savedIdentity && AssetDatabase.Contains(saved) && AssetDatabase.GetAssetPath(saved) == path
                        && savedGuid.Length == 32 && savedGuid == AssetDatabase.AssetPathToGUID(path), "Owned saved mesh identity is unavailable.");
                    byte[] serialized = File.ReadAllBytes(path); Need(serialized.Length > 0, "Owned saved mesh file is empty.");
                    // A new asset path with no copied .meta receives its own GUID.
                    // It cannot be the cached saved Mesh; no native unload or RSS
                    // conclusion is inferred from this persistence proof.
                    string freshPath = Root + "/fresh_" + ordinal + ".asset";
                    Need(!File.Exists(freshPath) && !File.Exists(freshPath + ".meta")
                        && string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(freshPath)), "Fresh disk-import path unexpectedly exists.");
                    File.WriteAllBytes(freshPath, serialized);
                    AssetDatabase.ImportAsset(freshPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                    var loaded = AssetDatabase.LoadAssetAtPath<Mesh>(freshPath);
                    Need(loaded != null && !loaded.isReadable && AssetDatabase.Contains(loaded) && AssetDatabase.GetAssetPath(loaded) == freshPath
                        && loaded != saved && !loaded.GetEntityId().Equals(saved.GetEntityId()), "Fresh disk import did not create a distinct persistent non-readable Mesh.");
                    Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(loaded, out string freshGuid, out long freshLocalId)
                        && freshGuid.Length == 32 && freshGuid != savedGuid && freshGuid == AssetDatabase.AssetPathToGUID(freshPath), "Fresh disk import did not receive a distinct asset GUID.");
                    Need(File.ReadAllBytes(path).SequenceEqual(serialized) && File.ReadAllBytes(freshPath).SequenceEqual(serialized),
                        "Saving or importing changed the exact serialized mesh file bytes.");
                    afterBytes += Compare(_source, loaded, part.SubMesh, part.FirstTriangle, part.TriangleCount, part.RawBytes);
                    _diskImports.Add(new JObject { ["savedPath"] = path, ["freshPath"] = freshPath,
                        ["serializedBytes"] = serialized.Length, ["savedFileSHA256"] = BytesHash(serialized), ["freshFileSHA256"] = BytesHash(File.ReadAllBytes(freshPath)),
                        ["savedGuid"] = savedGuid, ["freshGuid"] = freshGuid, ["savedLocalId"] = savedLocalId, ["freshLocalId"] = freshLocalId,
                        ["savedMeshEntityId"] = saved.GetEntityId().ToString(), ["freshMeshEntityId"] = loaded.GetEntityId().ToString(),
                        ["distinctPersistentMeshIdentity"] = true, ["runtimeCpuReadable"] = loaded.isReadable });
                    imported++; yield return null;
                }
                Need(beforeBytes > 0 && beforeBytes == afterBytes && imported == _chunks.Count && _diskImports.Count == imported, "Saved mesh verification coverage changed.");
                Need(SourceStamp(_source) == sourceStamp, "Fresh disk import mutated the original source geometry or metadata.");
                _report["status"] = "PASS"; _report["chunks"] = imported; _report["expandedRawBytesComparedBeforeSave"] = beforeBytes;
                _report["expandedRawBytesComparedAfterFreshDiskImport"] = afterBytes; _report["diskImports"] = _diskImports;
                _report["allStreamsAndAttributesExact"] = true; _report["trianglePriorityAndSubmeshCoverageExact"] = true;
                _report["uint32AbsoluteIndicesAndBaseVertex"] = true; _report["savedNonReadableMeshFreshDiskImportVerified"] = true;
                _report["byteIdenticalSerializedFileCopies"] = true; _report["distinctImportedGuidAndMeshIdentity"] = true;
                _report["sourceGeometryAndMetadataUnchanged"] = true;
            }
            public void Dispose()
            {
                try
                {
                    (_iterator as IDisposable)?.Dispose();
                    foreach (var root in _roots) if (root != null) Object.DestroyImmediate(root); _roots.Clear();
                    if (_source != null) Object.DestroyImmediate(_source); _source = null;
                    if (_chunks != null) foreach (var part in _chunks)
                        if (part.Mesh != null && !AssetDatabase.Contains(part.Mesh)) Object.DestroyImmediate(part.Mesh);
                    if (_previous.IsValid() && _previous.isLoaded && SceneManager.GetActiveScene() != _previous) SceneManager.SetActiveScene(_previous);
                    if (_scene.IsValid() && _scene.isLoaded) EditorSceneManager.ClosePreviewScene(_scene);
                    Need(!_scene.IsValid() || !_scene.isLoaded, "Could not close the owned proof preview scene.");
                    if (!string.IsNullOrEmpty(_ownedGuid))
                    {
                        string absolute = Path.GetFullPath(Root), parent = Path.GetFullPath(Parent) + Path.DirectorySeparatorChar;
                        Need(absolute.StartsWith(parent, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(absolute) == Path.GetFullPath(Parent)
                            && AssetDatabase.AssetPathToGUID(Root) == _ownedGuid, "Owned-folder cleanup identity/boundary guard failed.");
                        Need(AssetDatabase.DeleteAsset(Root), "Could not delete the uniquely owned proof folder.");
                    }
                }
                catch (Exception error) { _report["status"] = "FAIL"; _report["cleanupError"] = error.ToString(); Debug.LogException(error); }
                finally
                {
                    Selection.objects = _selection;
                    foreach (var before in _scenes)
                        if (!before.scene.IsValid() || !before.scene.isLoaded || before.scene.isDirty != before.dirty)
                        { _report["status"] = "FAIL"; _report["sceneRestorationError"] = "A pre-existing scene or its dirty state changed."; }
                    if (_previous.IsValid() && SceneManager.GetActiveScene() != _previous)
                    { _report["status"] = "FAIL"; _report["activeSceneRestorationError"] = true; }
                    _report["ownedAssetFolderRemoved"] = !AssetDatabase.IsValidFolder(Root);
                    _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                    Directory.CreateDirectory(Path.GetDirectoryName(Report)); File.WriteAllText(Report, _report.ToString() + "\n");
                    Debug.Log("[EXACT RENDER CHUNKS] " + _report["status"] + "; " + Report);
                }
            }
        }
    }
}
#endif
