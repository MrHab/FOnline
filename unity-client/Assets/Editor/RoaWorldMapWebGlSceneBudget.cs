#if UNITY_EDITOR
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exact render-only copies in the transient canonical WebGL overview. Authored assets are never modified.</summary>
    [BuildCallbackVersion(4)]
    public sealed partial class RoaWorldMapWebGlSceneBudget : IProcessSceneWithReport
    {
        public int callbackOrder => 100;
        static void Need(bool condition, string message) { if (!condition) throw new BuildFailedException(message); }
        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (!BuildPipeline.isBuildingPlayer || report == null) return;
            var result = ApplyBuildPolicyForProbe(scene, report.summary.platform);
            if (result != null)
                Debug.Log("[WORLD MAP WEBGL] Exact packed picking for " + result.PackedBindings + " sources; retained " + result.Surfaces
                    + " compact surfaces; cloned " + result.Copies.Count + " direct readable meshes; rewired " + result.RewrittenReferences
                    + " serialized refs; saved " + result.IndexBytesSaved + " render index bytes; indirect readable dependencies remain: " + result.IndirectReadableMeshes.Length + ".");
            // The transient build scene now owns its referenced Mesh copies.
            // Disposing them here would invalidate the player serialization.
        }

        public sealed class MeshReference
        {
            public Component Owner;
            public string Property;
            public Mesh Mesh;
        }
        sealed class TransformState
        {
            public Transform Owner, Parent; public string Name;
            public Vector3 Position, Scale; public Quaternion Rotation;
            public bool Active; public int Layer;
        }
        sealed class RendererState { public Renderer Owner; public Material[] Materials; public bool Enabled; }
        public sealed class RewriteResult : IDisposable
        {
            public readonly Dictionary<Mesh, Mesh> Copies = new Dictionary<Mesh, Mesh>();
            public readonly Dictionary<Mesh, string> SourceFingerprints = new Dictionary<Mesh, string>();
            public MeshReference[] BeforeReferences;
            public Mesh[] IndirectReadableMeshes = Array.Empty<Mesh>();
            public int RewrittenReferences, PackedBindings, Surfaces;
            public int NarrowedIndexBuffers;
            public long IndexBytesSaved;
            public MetadataStripResult Metadata;
            public JObject Describe() => new JObject { ["directReferences"] = BeforeReferences.Length, ["clonedReadableMeshes"] = Copies.Count,
                ["rewrittenReferences"] = RewrittenReferences, ["packedBindings"] = PackedBindings, ["compactSurfaces"] = Surfaces,
                ["allDirectReferencesRechecked"] = true, ["rawVertexIndexAndDescriptorIdentity"] = NarrowedIndexBuffers == 0,
                ["vertexBytesIndexValuesAndSubmeshesExact"] = true, ["narrowedIndexBuffers"] = NarrowedIndexBuffers, ["indexBytesSaved"] = IndexBytesSaved,
                ["transformsMaterialsAndRendererStateUnchangedAfterLodPrune"] = true,
                ["indirectReadableDependencyCount"] = IndirectReadableMeshes.Length,
                ["smallGlobalMapIndirectMeshes"] = new JArray(IndirectReadableMeshes.Where(mesh => AssetDatabase.GetAssetPath(mesh).StartsWith("Assets/Art/GlobalMap/", StringComparison.Ordinal))
                    .Select(mesh => new JObject { ["name"] = mesh.name, ["path"] = AssetDatabase.GetAssetPath(mesh), ["vertices"] = mesh.vertexCount })),
                ["heightOnlyReferencesRemoved"] = Metadata?.RemovedReferences ?? 0,
                ["heightOnlyUniqueMeshesRemoved"] = Metadata?.RemovedUniqueMeshes ?? 0,
                ["heightOnlyRawVertexIndexBytesRemoved"] = Metadata?.RemovedRawVertexIndexBytes ?? 0,
                ["heightOnlyMetadataOwners"] = Metadata==null ? 0 : Metadata.Owners.Count+Metadata.ExteriorOwners.Count,
                ["heightOnlyExteriorMetadataOwners"] = Metadata?.ExteriorOwners.Count ?? 0,
                ["allDependencyCpuMeshesRemoved"] = false, ["nativeBrowserMemoryMeasured"] = false };
            public void Dispose()
            {
                foreach (var mesh in Copies.Values) if (mesh != null) Object.DestroyImmediate(mesh);
                Copies.Clear();
            }
        }
        public static MeshReference[] DirectMeshReferences(Scene scene)
        {
            var result = new List<MeshReference>();
            foreach (var root in scene.GetRootGameObjects())
                foreach (var component in root.GetComponentsInChildren<Component>(true))
                {
                    if (component == null) continue;
                    Need(component.gameObject.scene == scene && !EditorUtility.IsPersistent(component), "Refusing to inspect a shared component as a build-scene owner.");
                    using var serialized = new SerializedObject(component);
                    var property = serialized.GetIterator();
                    while (property.Next(true))
                        if (property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue is Mesh mesh)
                            result.Add(new MeshReference { Owner = component, Property = property.propertyPath, Mesh = mesh });
                }
            return result.ToArray();
        }
        static void Vector(BinaryWriter writer, Vector3 value)
        { writer.Write(BitConverter.SingleToInt32Bits(value.x)); writer.Write(BitConverter.SingleToInt32Bits(value.y)); writer.Write(BitConverter.SingleToInt32Bits(value.z)); }
        static void WriteBounds(BinaryWriter writer, Bounds value) { Vector(writer, value.center); Vector(writer, value.extents); }
        static void Bytes(BinaryWriter writer, NativeArray<byte> bytes, byte[] scratch)
        {
            writer.Write(bytes.Length);
            for (int at = 0; at < bytes.Length; at += scratch.Length)
            { int count = Math.Min(scratch.Length, bytes.Length - at); NativeArray<byte>.Copy(bytes, at, scratch, 0, count); writer.Write(scratch, 0, count); }
        }
        /// <summary>All raw vertex/index streams and exact mesh layout/name/bounds/submeshes. Editor-only reading also works after UploadMeshData.</summary>
        public static string ExactGeometryFingerprint(Mesh mesh) => GeometryFingerprint(mesh, false);

        // For a narrowed copy, hash the original UInt32 representation. All other bytes and descriptors remain exact.
        static string GeometryFingerprint(Mesh mesh, bool widenIndices)
        {
            Need(mesh != null, "Missing mesh for exact render verification.");
            using var sha = SHA256.Create(); using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                writer.Write("roa.exactMapRenderMesh.v1"); writer.Write(mesh.name); writer.Write(mesh.vertexCount);
                writer.Write((int)(widenIndices ? IndexFormat.UInt32 : mesh.indexFormat));
                WriteBounds(writer, mesh.bounds); var attributes = mesh.GetVertexAttributes(); writer.Write(attributes.Length);
                foreach (var attribute in attributes)
                {
                    writer.Write((int)attribute.attribute); writer.Write((int)attribute.format); writer.Write(attribute.dimension); writer.Write(attribute.stream);
                    writer.Write(mesh.GetVertexAttributeOffset(attribute.attribute));
                }
                writer.Write(mesh.vertexBufferCount); writer.Write(mesh.subMeshCount);
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    var sub = mesh.GetSubMesh(i); writer.Write(sub.indexStart); writer.Write(sub.indexCount); writer.Write((int)sub.topology);
                    writer.Write(sub.baseVertex); writer.Write(sub.firstVertex); writer.Write(sub.vertexCount); WriteBounds(writer, sub.bounds);
                }
                var bindposes = mesh.bindposes; writer.Write(bindposes.Length);
                foreach (var matrix in bindposes) for (int i = 0; i < 16; i++) writer.Write(BitConverter.SingleToInt32Bits(matrix[i]));
                // Raw stream equality is not a deformed animation proof.
                writer.Write(mesh.blendShapeCount);
                for (int shape = 0; shape < mesh.blendShapeCount; shape++)
                {
                    writer.Write(mesh.GetBlendShapeName(shape)); int frames = mesh.GetBlendShapeFrameCount(shape); writer.Write(frames);
                    for (int frame = 0; frame < frames; frame++) writer.Write(BitConverter.SingleToInt32Bits(mesh.GetBlendShapeFrameWeight(shape, frame)));
                }
                using var lease = MeshUtility.AcquireReadOnlyMeshData(mesh); var data = lease[0];
                byte[] scratch = ArrayPool<byte>.Shared.Rent(64 * 1024);
                try
                {
                    for (int i = 0; i < mesh.vertexBufferCount; i++)
                    {
                        writer.Write(mesh.GetVertexBufferStride(i));
                        Bytes(writer, data.GetVertexData<byte>(i), scratch);
                    }
                    if (widenIndices)
                    {
                        Need(mesh.indexFormat == IndexFormat.UInt16, "Expected a 16-bit render index buffer.");
                        var indices = data.GetIndexData<ushort>();
                        writer.Write(checked(indices.Length * 4));
                        int used = 0;
                        int blockBytes = scratch.Length & ~3;
                        foreach (ushort index in indices)
                        {
                            scratch[used++] = (byte)index;
                            scratch[used++] = (byte)(index >> 8);
                            scratch[used++] = 0;
                            scratch[used++] = 0;
                            if (used == blockBytes) { writer.Write(scratch, 0, used); used = 0; }
                        }
                        if (used > 0) writer.Write(scratch, 0, used);
                    }
                    else if (mesh.indexFormat == IndexFormat.UInt16) Bytes(writer, data.GetIndexData<ushort>().Reinterpret<byte>(2), scratch);
                    else Bytes(writer, data.GetIndexData<uint>().Reinterpret<byte>(4), scratch);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(scratch);
                }
                writer.Flush();
            }
            stream.FlushFinalBlock(); return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
        }
        public static void VerifyExactGeometry(Mesh source, Mesh candidate)
        { Need(ExactGeometryFingerprint(source) == ExactGeometryFingerprint(candidate), "Render mesh name, bytes or layout changed: " + source.name); }

        static long NarrowRenderIndices(Mesh source, Mesh copy)
        {
            if (source.indexFormat != IndexFormat.UInt32 || source.vertexCount > ushort.MaxValue ||
                source.blendShapeCount != 0 || source.bindposeCount != 0) return 0;
            for (int sub = 0; sub < source.subMeshCount; sub++)
                if (source.GetTopology(sub) != MeshTopology.Triangles) return 0;

            using var lease = MeshUtility.AcquireReadOnlyMeshData(source);
            var original = lease[0].GetIndexData<uint>();
            if (original.Length == 0) return 0;
            // Check the entire buffer, including slots not covered by a submesh.
            // 0xffff is a primitive restart value on some renderers.
            for (int i = 0; i < original.Length; i++)
                if (original[i] >= ushort.MaxValue) return 0;

            var compact = new NativeArray<ushort>(original.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                for (int i = 0; i < compact.Length; i++) compact[i] = (ushort)original[i];
                copy.SetIndexBufferParams(compact.Length, IndexFormat.UInt16);
                copy.SetIndexBufferData(compact, 0, 0, compact.Length);
            }
            finally { compact.Dispose(); }
            copy.subMeshCount = source.subMeshCount;
            for (int sub = 0; sub < source.subMeshCount; sub++)
                copy.SetSubMesh(sub, source.GetSubMesh(sub), MeshUpdateFlags.DontRecalculateBounds);
            copy.bounds = source.bounds;
            return 2L * original.Length;
        }
        static TransformState[] Transforms(Scene scene) => scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
            .Select(t => new TransformState { Owner = t, Parent = t.parent, Name = t.name, Position = t.localPosition, Rotation = t.localRotation,
                Scale = t.localScale, Active = t.gameObject.activeSelf, Layer = t.gameObject.layer }).ToArray();
        static RendererState[] Renderers(Scene scene) => scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Renderer>(true))
            .Select(r => new RendererState { Owner = r, Materials = r.sharedMaterials, Enabled = r.enabled }).ToArray();
        static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        static bool Same(Vector3 a, Vector3 b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z);
        static bool Same(Quaternion a, Quaternion b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z) && Same(a.w, b.w);
        static void VerifySceneState(Scene scene, TransformState[] transforms, RendererState[] renderers)
        {
            Need(Transforms(scene).Length == transforms.Length && Renderers(scene).Length == renderers.Length, "Render-only rewriting changed hierarchy/renderer counts.");
            foreach (var before in transforms)
                Need(before.Owner != null && before.Owner.parent == before.Parent && before.Owner.name == before.Name && Same(before.Owner.localPosition, before.Position)
                    && Same(before.Owner.localRotation, before.Rotation) && Same(before.Owner.localScale, before.Scale)
                    && before.Owner.gameObject.activeSelf == before.Active && before.Owner.gameObject.layer == before.Layer, "Render-only rewriting changed an authored transform/state.");
            foreach (var before in renderers)
                Need(before.Owner != null && before.Owner.enabled == before.Enabled && before.Owner.sharedMaterials.SequenceEqual(before.Materials), "Render-only rewriting changed renderer materials/state.");
        }
        public static RewriteResult RewriteDirectSceneMeshesForProbe(Scene scene) => RewriteSceneMeshes(scene, false);

        internal static RewriteResult RewriteSceneMeshes(Scene scene, bool compactRenderIndices)
        {
            Need(scene.IsValid() && scene.isLoaded, "Render-only rewriting needs an owned loaded scene.");
            var result = new RewriteResult { BeforeReferences = DirectMeshReferences(scene) };
            var eligible = compactRenderIndices
                ? new HashSet<Mesh>(result.BeforeReferences.GroupBy(reference => reference.Mesh)
                    .Where(group => group.All(reference => reference.Owner is MeshFilter && reference.Property == "m_Mesh"))
                    .Select(group => group.Key))
                : new HashSet<Mesh>();
            var transforms = Transforms(scene); var renderers = Renderers(scene);
            try
            {
                foreach (var group in result.BeforeReferences.GroupBy(reference => reference.Owner))
                {
                    using var serialized = new SerializedObject(group.Key); bool changed = false;
                    foreach (var reference in group)
                    {
                        Mesh source = reference.Mesh; if (!source.isReadable) continue;
                        if (!result.Copies.TryGetValue(source, out var copy))
                        {
                            string fingerprint = ExactGeometryFingerprint(source);
                            copy = Object.Instantiate(source); copy.name = source.name;
                            result.Copies.Add(source, copy); result.SourceFingerprints.Add(source, fingerprint);
                            Need(ExactGeometryFingerprint(copy) == fingerprint, "Cloning changed raw render geometry: " + source.name);
                            long saved = eligible.Contains(source) ? NarrowRenderIndices(source, copy) : 0;
                            copy.UploadMeshData(true);
                            Need(!copy.isReadable && GeometryFingerprint(copy, saved > 0) == fingerprint, "Uploading changed render geometry: " + source.name);
                            if (saved > 0) { result.NarrowedIndexBuffers++; result.IndexBytesSaved += saved; }
                        }
                        var property = serialized.FindProperty(reference.Property);
                        Need(property != null && property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue == source, "A direct mesh binding changed during rewriting.");
                        property.objectReferenceValue = copy; result.RewrittenReferences++; changed = true;
                    }
                    if (changed) serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                foreach (var reference in result.BeforeReferences)
                {
                    using var serialized = new SerializedObject(reference.Owner); var property = serialized.FindProperty(reference.Property);
                    Mesh expected = result.Copies.TryGetValue(reference.Mesh, out var copy) ? copy : reference.Mesh;
                    Need(property != null && property.objectReferenceValue == expected && expected != null && !expected.isReadable,
                        "Readable original retained, or shared clone identity lost: " + reference.Owner.name + "/" + reference.Property);
                }
                Need(DirectMeshReferences(scene).Length == result.BeforeReferences.Length, "Direct serialized mesh coverage changed.");
                foreach (var source in result.SourceFingerprints)
                    Need(source.Key.isReadable && ExactGeometryFingerprint(source.Key) == source.Value, "Shared source asset modified while making a render copy.");
                VerifySceneState(scene, transforms, renderers);
                var direct = new HashSet<Mesh>(DirectMeshReferences(scene).Select(reference => reference.Mesh));
                result.IndirectReadableMeshes = EditorUtility.CollectDependencies(scene.GetRootGameObjects()).OfType<Mesh>()
                    .Where(mesh => mesh != null && mesh.isReadable && !direct.Contains(mesh)).Distinct().ToArray();
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        static IEnumerable<(string Context, Mesh Mesh)> HeightSources(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var sector in root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))
                {
                    if (sector.PackedMetadata != null) continue;
                    yield return (RoaWorldMapHeightCatalog.SectorContext(sector.name, sector.MapMin, sector.MapMax, RoaWorldMapHeightCatalog.MobileRole), sector.MobileGround);
                    if (sector.SurfaceCovers != null) for (int i = 0; i < sector.SurfaceCovers.Length; i++) if (sector.SurfaceCovers[i] != null)
                        yield return (RoaWorldMapHeightCatalog.SectorContext(sector.name, sector.MapMin, sector.MapMax, RoaWorldMapHeightCatalog.CoverRole(i)), sector.SurfaceCovers[i]);
                }
                foreach (var exterior in root.GetComponentsInChildren<RoaWorldExteriorSurface>(true))
                {
                    if (exterior.PackedMetadata != null) continue;
                    yield return (RoaWorldMapHeightCatalog.ExteriorContext(exterior.name, RoaWorldMapHeightCatalog.MobileRole), exterior.MobileMesh);
                }
            }
        }
        static int StripDesktopAndEnablePacked(Scene scene)
        {
            int count = 0;
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var sector in root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))
                {
                    Need(sector.MobileDetail != null && sector.MobileGround != null, "Missing compact overview: " + sector.name);
                    Need(sector.DesktopDetail != sector.MobileDetail, "Desktop and compact detail unexpectedly share a root.");
                    sector.PackedHeights = true;
                    if (sector.DesktopDetail != null) Object.DestroyImmediate(sector.DesktopDetail);
                    sector.DesktopDetail = null; sector.DesktopGround = null; sector.SetMobile(true); count++;
                }
                foreach (var exterior in root.GetComponentsInChildren<RoaWorldExteriorSurface>(true))
                {
                    Need(exterior.MobileDetail != null && exterior.MobileMesh != null, "Missing compact exterior.");
                    Need(exterior.DesktopDetail != exterior.MobileDetail, "Desktop and compact exterior unexpectedly share a root.");
                    exterior.PackedHeights = true;
                    if (exterior.DesktopDetail != null) Object.DestroyImmediate(exterior.DesktopDetail);
                    exterior.DesktopDetail = null; exterior.DesktopMesh = null; exterior.SetMobile(true); count++;
                }
            }
            return count;
        }
        /// <summary>Same production branch on an owned preview. Other scenes/targets return untouched without requiring a publication.</summary>
        public static RewriteResult ApplyBuildPolicyForProbe(Scene scene, BuildTarget target)
        {
            if (target != BuildTarget.WebGL || scene.path != KromkaLocationSceneCatalog.WorldMapScenePath) return null;
            RoaWorldMapPackedHeightAuthoring.ValidatePublished(target);
            var old = RoaWorldMapHeightCatalog.Parse(File.ReadAllText(RoaWorldMapHeightCatalog.CatalogAssetPath));
            var packed = RoaWorldMapPackedHeightCatalog.Parse(File.ReadAllText(RoaWorldMapPackedHeightCatalog.CatalogAssetPath));
            var oldEntries = old.Entries.ToDictionary(entry => entry.Context, StringComparer.Ordinal);
            var entries = packed.Entries.ToDictionary(entry => entry.Context, StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
            var sources = HeightSources(scene).ToArray();
            Need(sources.Length == entries.Count, "Transient map source count differs from the complete packed publication.");
            foreach (var pair in sources)
            {
                Need(pair.Mesh != null && seen.Add(pair.Context) && entries.ContainsKey(pair.Context) && oldEntries.ContainsKey(pair.Context),
                    "Missing or duplicate transient packed source: " + pair.Context);
                var current = oldEntries[pair.Context]; var specification = entries[pair.Context];
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(pair.Mesh, out string guid, out long id) && guid == current.SourceGuid && id == current.SourceLocalId
                    && AssetDatabase.GetAssetPath(pair.Mesh) == current.SourcePath && !EditorUtility.IsDirty(pair.Mesh)
                    && AssetDatabase.GetAssetDependencyHash(current.SourcePath).ToString() == current.SourceDependencyHash,
                    "Transient height source no longer has its saved identity: " + pair.Context);
                Need(RoaWorldMapMeshHeightIndexBaker.GeometryFingerprint(pair.Mesh) == current.GeometryFingerprint
                    && current.GeometryFingerprint == specification.GeometryFingerprint, "Transient height geometry differs from its verified packed payload: " + pair.Context);
            }
            int surfaces = StripDesktopAndEnablePacked(scene); Need(surfaces == 198, "Expected all 197 sectors and one exterior.");
            var preparedRender = RoaWorldMapPreparedFarNearBuildPolicy.ApplyIfConfigured(scene);
            var metadata = StripHeightOnlyMeshReferencesForProbe(scene, old, packed);
            var result = RewriteSceneMeshes(scene, true); result.PackedBindings = sources.Length; result.Surfaces = surfaces; result.Metadata = metadata;
            try
            {
                var final = HeightSources(scene).ToDictionary(pair => pair.Context, StringComparer.Ordinal);
                Need(final.Count + metadata.Sources.Count == sources.Length, "Packed height source slots changed during the build pass.");
                metadata.Verify(old, packed, oldEntries, entries);
                foreach (var source in sources)
                {
                    if (metadata.Sources.TryGetValue(source.Context, out var cleared))
                        Need(cleared == source.Mesh && !final.ContainsKey(source.Context) && !result.Copies.ContainsKey(source.Mesh), "Cleared height-only source unexpectedly retained/copied.");
                    else
                        Need(final.TryGetValue(source.Context, out var retained) && result.Copies.TryGetValue(source.Mesh, out var expected)
                            && retained.Mesh == expected && !expected.isReadable, "Original height geometry is still directly retained by a source slot.");
                }
                var dependencies = new HashSet<Object>(EditorUtility.CollectDependencies(scene.GetRootGameObjects()));
                Need(!sources.Any(pair => dependencies.Contains(pair.Mesh)), "Original height mesh still retained indirectly by transient scene.");
                preparedRender?.VerifyAfterHeightMetadata();
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        public static void Probe() => RoaWorldMapWebGlSceneBudgetProbe.Run();
    }
}
#endif
