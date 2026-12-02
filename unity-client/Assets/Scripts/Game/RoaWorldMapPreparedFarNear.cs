using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.Game
{
    /// <summary>One existing prepared cache for a complete catalog and atomic visible-source Far/Near working sets.
    /// Only a transient build strip supplies this string-only binding. It is not an asset loader fallback
    /// for the original scene: the build pass must remove the original dependencies before scene loading.</summary>
    [DisallowMultipleComponent]
    public sealed class RoaWorldMapPreparedFarNear : MonoBehaviour, RoaWorldMapPreparedRenderCache.IVisibilityOwner, RoaWorldMapPreparedRenderCache.IVisibilityRetirementFence
    {
        [Serializable] public sealed class Source
        {
            public string Key, DomainKind, DomainId, RendererPath, Guid, LocalId, GeometryFingerprint;
            public string RendererStateSHA256, Disposition; // streamed, shared-exact, or retained-dynamic
            public string SharedNativeGroupProofSHA256;
            public string[] SharedMarkerKeys;
            public long OriginalRawBytes;
            public int[] SubMeshTriangleCounts, WorldMatrixBits, WorldBoundsBits, MeshBoundsBits;
            public string[] NearKeys;
            public Leaf[] FarLeaves;
            // Certified geometric error and conservative texture span, in canonical root units.
            // An unknown/custom sampler requires original Far textures, or Near at every visible view.
            public float MaximumMapDeviation, MaximumMapTexelSpan, MaximumScreenErrorPixels;
            public bool OriginalTextureStateRetained, TextureProjectionQualified, GeometryAndContextVisuallyAccepted;
            public bool CastsShadows, FarShadowContextAccepted;
        }
        [Serializable] public sealed class Leaf { public string ContainerKey, ChildName; }
        [Serializable] public sealed class Binding
        {
            public string ChunkKey, RendererPath, SourceKey;
            public int[] WorldMatrixBits;
        }
        [Serializable] public sealed class Publication
        {
            public int Version = 1, ExpectedSources = 0, ExpectedSectors = 197, ExpectedOutsideSources = 4;
            public string CatalogSHA256, SourceSceneSHA256, CompleteSourceCoverageSHA256;
            public string VisualAcceptanceSHA256, RuntimePayloadAcceptanceSHA256, ContextSHA256;
            // Accepted whole shared subset and actual compact native/context/target draws.
            // Native MeshRenderer publication alone cannot populate these acceptance fields.
            public string SharedNativePublicationSHA256, SharedDrawAcceptanceSHA256, SharedContextAcceptanceSHA256;
            public int[] RootWorldMatrixBits;
            public long LogicalReservationBudgetBytes = RoaWorldMapPreparedRenderCache.DefaultBudgetBytes;
            public Source[] Sources;
            public Binding[] Bindings;
        }
        public sealed class Admission
        {
            internal Publication Publication;
            internal RoaWorldMapPreparedRenderCatalog.Document Catalog;
            internal Dictionary<string, Source> Sources;
            internal Dictionary<string, Binding[]> Bindings;
            internal Dictionary<string, RoaWorldMapPreparedRenderCatalog.Chunk> Chunks;
            internal Dictionary<string, long> Shared;
            internal string[] FarKeys;
            internal float RootStretch;
            internal Dictionary<string, Bounds> Bounds;
            public long FarReservationBytes { get; internal set; }
            public long ReservationBudgetBytes { get; internal set; }
            public long RetainedDynamicRawBytes { get; internal set; }
        }
        [SerializeField] TextAsset _catalog, _publication;
        [SerializeField] string _catalogSHA256, _publicationSHA256, _stripReceiptSHA256;
        Admission _admission;
        RoaWorldMapPreparedRenderCache _cache;
        RoaWorldMapPreparedSharedDraw _sharedDraw;
        readonly Dictionary<string, MeshRenderer> _templates = new Dictionary<string, MeshRenderer>(StringComparer.Ordinal);
        readonly Dictionary<string, Transform> _anchors = new Dictionary<string, Transform>(StringComparer.Ordinal);
        readonly List<Transform> _ownedAnchors = new List<Transform>();
        readonly HashSet<string> _ownedAnchorKeys = new HashSet<string>(StringComparer.Ordinal);
        Scene _bindingScene;
        readonly Dictionary<string, MeshRenderer[]> _near = new Dictionary<string, MeshRenderer[]>(StringComparer.Ordinal);
        readonly Dictionary<string, Transform> _farLeaves = new Dictionary<string, Transform>(StringComparer.Ordinal);
        readonly Dictionary<string, GameObject> _bound = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        readonly HashSet<string> _presented = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _requested = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _planned = new HashSet<string>(StringComparer.Ordinal), _wanted = new HashSet<string>(StringComparer.Ordinal), _sharedScratch = new HashSet<string>(StringComparer.Ordinal);
        readonly Plane[][] _planes = { new Plane[6], new Plane[6] };
        readonly HashSet<string> _presentedSources = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _requestedSources = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _plannedSources = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _presentedChunks = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _requestedChunks = new HashSet<string>(StringComparer.Ordinal);
        bool _presentationPending, _hasPresentation;
        readonly List<string> _selection = new List<string>(), _newSelection = new List<string>();
        readonly List<Camera> _cameras = new List<Camera>(2);
        readonly struct ViewStamp
        { internal readonly Matrix4x4 Clip; internal readonly int Width, Height; internal ViewStamp(Camera c) { Clip = c.cullingMatrix; Width = c.pixelWidth; Height = c.pixelHeight; } }
        readonly Dictionary<Camera, ViewStamp> _lastCulling = new Dictionary<Camera, ViewStamp>();
        Camera _area;
        bool _committing, _closed = true, _baseReady, _sharedRetirementQueued;
        long _generation;
        public long Generation => _generation;
        public string LastIssue { get; private set; }
        // Session readiness only. Actual requested coverage is exposed ONLY by TryPresent(true).
        public bool PresentationReady => BaseReady && _hasPresentation;
        public bool BaseReady => !_closed && _baseReady && _cache != null && !_cache.IsDisposed;
        public bool IsDrained => (_cache == null || _cache.IsDrained) && (_sharedDraw == null || _sharedDraw.IsDisposed);
        public bool HasFailure => LastIssue != null;
        public long AccountedBytes => _cache?.AccountedBytes ?? 0;
        static void Need(bool ok, string why) { if (!ok) throw new InvalidOperationException("Prepared full map: " + why); }
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        public static string SHA(byte[] value)
        { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(value)).Replace("-", "").ToLowerInvariant(); }
        static bool Same(Matrix4x4 actual, int[] expected)
        { if (expected == null || expected.Length != 16) return false; for (int i = 0; i < 16; i++) if (BitConverter.SingleToInt32Bits(actual[i]) != expected[i]) return false; return true; }
        static bool Same(Matrix4x4 a, Matrix4x4 b)
        { for (int i = 0; i < 16; i++) if (BitConverter.SingleToInt32Bits(a[i]) != BitConverter.SingleToInt32Bits(b[i])) return false; return true; }
        static float Read(int bits) { float f = BitConverter.Int32BitsToSingle(bits); Need(Finite(f), "nonfinite native scalar"); return f; }
        static Bounds BoundsOf(int[] bits)
        { Need(bits != null && bits.Length == 6, "native bounds absent"); var b = new Bounds(new Vector3(Read(bits[0]), Read(bits[1]), Read(bits[2])), new Vector3(Read(bits[3]), Read(bits[4]), Read(bits[5])) * 2f); Need(b.extents.x >= 0 && b.extents.y >= 0 && b.extents.z >= 0, "negative bounds"); return b; }
        static string LeafKey(string key, string child) => key + "/" + child;
        static bool ReadyHash(string value) => RoaWorldMapPreparedRenderCatalog.IsHash(value);
        // Reports bind this payload context, avoiding a cycle between report hashes and the
        // final transition JSON that carries those report identities.
        public static string ContextSHA(Publication value)
        {
            var copy = JsonUtility.FromJson<Publication>(JsonUtility.ToJson(value));
            copy.VisualAcceptanceSHA256 = null; copy.RuntimePayloadAcceptanceSHA256 = null; copy.ContextSHA256 = null;
            copy.SharedDrawAcceptanceSHA256 = null; copy.SharedContextAcceptanceSHA256 = null;
            return SHA(System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(copy)));
        }

        // Whole original per-submesh counts are external source authority, not counts inferred
        // from available chunks. A missing final interval or complete submesh is refused here.
        public static Admission Admit(RoaWorldMapPreparedRenderCatalog.Document catalog, Publication publication)
        {
            RoaWorldMapPreparedRenderCatalog.Validate(catalog, true);
            Need((catalog.Version == 3 || catalog.Version == 4) && publication != null && publication.Version == 1
                && publication.ExpectedSources > 0 && publication.ExpectedSources <= 65536 && publication.ExpectedSectors == 197 && publication.ExpectedOutsideSources == 4
                && publication.SourceSceneSHA256 == catalog.SourceSceneSHA256 && ReadyHash(publication.CompleteSourceCoverageSHA256)
                && ReadyHash(publication.VisualAcceptanceSHA256) && ReadyHash(publication.RuntimePayloadAcceptanceSHA256)
                && publication.RootWorldMatrixBits?.Length == 16 && publication.ContextSHA256 == ContextSHA(publication), "complete accepted source/publication authority required");
            Need(publication.Sources?.Length == publication.ExpectedSources && publication.Bindings != null, "complete authenticated source domain required");
            var chunks = catalog.Chunks.ToDictionary(c => c.Key, StringComparer.Ordinal);
            var groups = new Dictionary<string, Source>(StringComparer.Ordinal);
            var allNear = new HashSet<string>(StringComparer.Ordinal); var allFar = new HashSet<string>(StringComparer.Ordinal);
            var allMarkers = new HashSet<string>(StringComparer.Ordinal);
            var leaves = new HashSet<string>(StringComparer.Ordinal); var paths = new HashSet<string>(StringComparer.Ordinal);
            var sectors = new HashSet<string>(StringComparer.Ordinal); int outside = 0; long retained = 0;
            foreach (var source in publication.Sources)
            {
                Need(source != null && !string.IsNullOrEmpty(source.Key) && !groups.ContainsKey(source.Key)
                    && !string.IsNullOrEmpty(source.RendererPath) && paths.Add(source.RendererPath)
                    && ReadyHash(source.GeometryFingerprint) && ReadyHash(source.RendererStateSHA256) && source.OriginalRawBytes > 0,
                    "source identity/path/provenance is incomplete or duplicated");
                BoundsOf(source.WorldBoundsBits); BoundsOf(source.MeshBoundsBits);
                Need(source.WorldMatrixBits?.Length == 16 && source.SubMeshTriangleCounts != null && source.SubMeshTriangleCounts.Length > 0
                    && source.SubMeshTriangleCounts.All(n => n >= 0) && source.SubMeshTriangleCounts.Sum() > 0, "original submesh authority missing");
                if (source.DomainKind == "sector") { Need(catalog.Zones.Any(z => z.Id == source.DomainId), "unknown canonical sector"); sectors.Add(source.DomainId); }
                else { Need(source.DomainKind == "exterior" && catalog.ExteriorDomains.Any(d => d.Id == source.DomainId), "unknown explicit exterior domain"); outside++; }
                groups.Add(source.Key, source);
                if (source.Disposition == "retained-dynamic")
                {
                    Need(source.NearKeys?.Length == 0 && source.FarLeaves?.Length == 0 && (source.SharedMarkerKeys == null || source.SharedMarkerKeys.Length == 0), "retained dynamic source cannot also stream");
                    retained = checked(retained + source.OriginalRawBytes); continue;
                }
                if (source.Disposition == "shared-exact")
                {
                    Need(catalog.Version >= 4 && source.GeometryAndContextVisuallyAccepted && !source.CastsShadows
                        && source.OriginalTextureStateRetained && source.NearKeys?.Length == 0 && source.FarLeaves?.Length == 0
                        && source.SharedMarkerKeys?.Length == 1 && ReadyHash(source.SharedNativeGroupProofSHA256)
                        && ReadyHash(publication.SharedNativePublicationSHA256) && ReadyHash(publication.SharedDrawAcceptanceSHA256)
                        && ReadyHash(publication.SharedContextAcceptanceSHA256), "shared exact source lacks whole native/compact context acceptance");
                    string key = source.SharedMarkerKeys[0]; RoaWorldMapPreparedRenderCatalog.Chunk marker = null;
                    Need(key != null && chunks.TryGetValue(key, out marker) && RoaWorldMapPreparedRenderCatalog.IsSharedExact(marker)
                        && allMarkers.Add(key) && marker.SourceGuid == source.Guid && marker.SourceLocalId == source.LocalId
                        && marker.GeometryFingerprint == source.GeometryFingerprint && marker.SharedNativeGroupProofSHA256 == source.SharedNativeGroupProofSHA256
                        && (source.DomainKind == "sector" ? marker.ZoneId == source.DomainId : marker.ExteriorDomainId == source.DomainId),
                        "shared marker/native source/domain mismatch");
                    ValidateCompleteSharedSource(source.Key, source.SubMeshTriangleCounts, marker, catalog.Shared);
                    allFar.Add(key); continue;
                }
                Need((source.SharedMarkerKeys == null || source.SharedMarkerKeys.Length == 0), "ordinary source cannot own shared markers");
                Need(source.Disposition == "streamed" && source.GeometryAndContextVisuallyAccepted
                    && Finite(source.MaximumMapDeviation) && source.MaximumMapDeviation >= 0
                    && Finite(source.MaximumMapTexelSpan) && source.MaximumMapTexelSpan >= 0
                    && Finite(source.MaximumScreenErrorPixels) && source.MaximumScreenErrorPixels > 0
                    && source.MaximumScreenErrorPixels <= 1 && source.NearKeys?.Length > 0 && source.FarLeaves?.Length > 0,
                    "streamed source has no accepted complete Far/Near contract");
                var near = new List<RoaWorldMapPreparedRenderCatalog.Chunk>();
                foreach (string key in source.NearKeys)
                {
                    Need(key != null && chunks.TryGetValue(key, out _), "unknown Near key"); var part = chunks[key];
                    Need(allNear.Add(key) && !RoaWorldMapPreparedRenderCatalog.IsFarContainer(part)
                        && part.SourceGuid == source.Guid && part.SourceLocalId == source.LocalId && part.GeometryFingerprint == source.GeometryFingerprint
                        && (source.DomainKind == "sector" ? part.ZoneId == source.DomainId : part.ExteriorDomainId == source.DomainId), "Near source/domain mismatch");
                    near.Add(part);
                }
                ValidateCompleteNearPartition(source.SubMeshTriangleCounts, near);
                foreach (var leaf in source.FarLeaves)
                {
                    Need(leaf != null && chunks.TryGetValue(leaf.ContainerKey, out var far) && RoaWorldMapPreparedRenderCatalog.IsFarContainer(far)
                        && far.FarLeaves.Any(l => l.ChildName == leaf.ChildName) && leaves.Add(LeafKey(leaf.ContainerKey, leaf.ChildName))
                        && (source.DomainKind == "sector" ? far.ZoneId == source.DomainId : far.ExteriorDomainId == source.DomainId), "Far source leaf missing/repeated");
                    allFar.Add(leaf.ContainerKey);
                }
            }
            Need(sectors.Count == 197 && outside == 4, "full canonical/exterior accounting differs");
            Need(allMarkers.SetEquals(catalog.Chunks.Where(RoaWorldMapPreparedRenderCatalog.IsSharedExact).Select(c => c.Key))
                && allNear.SetEquals(catalog.Chunks.Where(c => !RoaWorldMapPreparedRenderCatalog.IsFarContainer(c) && !RoaWorldMapPreparedRenderCatalog.IsSharedExact(c)).Select(c => c.Key))
                && leaves.SetEquals(catalog.Chunks.Where(RoaWorldMapPreparedRenderCatalog.IsFarContainer).SelectMany(c => c.FarLeaves.Select(l => LeafKey(c.Key, l.ChildName)))), "unowned catalog geometry");
            var bound = new Dictionary<string, List<Binding>>(StringComparer.Ordinal); var bindingPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in publication.Bindings)
            {
                Need(b != null && chunks.ContainsKey(b.ChunkKey) && groups.ContainsKey(b.SourceKey) && b.WorldMatrixBits?.Length == 16
                    && !string.IsNullOrEmpty(b.RendererPath) && bindingPaths.Add(LeafKey(b.ChunkKey, b.RendererPath)), "payload renderer binding absent/repeated");
                var source = groups[b.SourceKey];
                Need(source.Disposition == "streamed" && (source.NearKeys.Contains(b.ChunkKey)
                    || source.FarLeaves.Any(l => l.ContainerKey == b.ChunkKey && b.RendererPath.StartsWith(l.ChildName + "/", StringComparison.Ordinal))), "payload renderer is not owned by source");
                if (!bound.TryGetValue(b.ChunkKey, out var list)) bound.Add(b.ChunkKey, list = new List<Binding>()); list.Add(b);
            }
            foreach (var c in catalog.Chunks)
                if (RoaWorldMapPreparedRenderCatalog.IsSharedExact(c))
                    Need(!bound.ContainsKey(c.Key), "shared marker must not carry MeshRenderer bindings");
                else Need(bound.TryGetValue(c.Key, out var list) && list.Count == (RoaWorldMapPreparedRenderCatalog.IsFarContainer(c) ? c.FarLeaves.Length : 1), "payload render leaf coverage differs");
            var admitted = new Admission { Publication = publication, Catalog = catalog, Sources = groups,
                Bindings = bound.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal), Chunks = chunks,
                Shared = catalog.Shared.ToDictionary(s => s.Key, s => s.NativeReservationBytes, StringComparer.Ordinal), FarKeys = allFar.OrderBy(k => k, StringComparer.Ordinal).ToArray(), RetainedDynamicRawBytes = retained };
            double norm1 = 0, normInf = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                double column = 0, row = 0;
                for (int i = 0; i < 3; i++) { column += Math.Abs(Read(publication.RootWorldMatrixBits[axis * 4 + i])); row += Math.Abs(Read(publication.RootWorldMatrixBits[i * 4 + axis])); }
                norm1 = Math.Max(norm1, column); normInf = Math.Max(normInf, row);
            }
            admitted.RootStretch = (float)(Math.Sqrt(norm1 * normInf) * 1.000001); Need(Finite(admitted.RootStretch) && admitted.RootStretch > 0, "invalid native root stretch");
            admitted.Bounds = groups.Values.ToDictionary(g => g.Key, g => BoundsOf(g.WorldBoundsBits), StringComparer.Ordinal);
            Need(publication.LogicalReservationBudgetBytes > 0 && publication.LogicalReservationBudgetBytes <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes,
                "requested reservation policy is not supported by the current cache; a larger policy needs target measurement and a scoped cache change");
            admitted.ReservationBudgetBytes = publication.LogicalReservationBudgetBytes;
            admitted.FarReservationBytes = Reservation(admitted, admitted.FarKeys);
            // Complete source/partition coverage was validated above. This is the cost
            // of the whole catalog's Far representation, not the current resident view.
            // The actual old+requested working set is bounded before any selection IO.
            return admitted;
        }
        public static void ValidateCompleteNearPartition(int[] expectedOriginalSubmeshTriangles, IEnumerable<RoaWorldMapPreparedRenderCatalog.Chunk> parts)
        {
            Need(expectedOriginalSubmeshTriangles != null && expectedOriginalSubmeshTriangles.Length > 0
                && expectedOriginalSubmeshTriangles.All(n => n >= 0) && expectedOriginalSubmeshTriangles.Any(n => n > 0), "original submesh count authority absent");
            var near = parts.ToArray();
            Need(near.All(p => p != null && p.SubMesh >= 0 && p.SubMesh < expectedOriginalSubmeshTriangles.Length && p.TriangleCount > 0), "Near has an unknown/empty submesh");
            for (int sub = 0; sub < expectedOriginalSubmeshTriangles.Length; sub++)
            {
                int cursor = 0;
                foreach (var part in near.Where(c => c.SubMesh == sub).OrderBy(c => c.FirstTriangle))
                { Need(part.FirstTriangle == cursor, "Near source partition gap/overlap"); cursor = checked(cursor + part.TriangleCount); }
                Need(cursor == expectedOriginalSubmeshTriangles[sub], "Near final chunk or entire submesh missing");
            }
        }
        public static void ValidateCompleteSharedSource(string sourceKey, int[] expectedOriginalSubmeshTriangles,
            RoaWorldMapPreparedRenderCatalog.Chunk marker, RoaWorldMapPreparedRenderCatalog.Bundle[] shared)
        {
            Need(expectedOriginalSubmeshTriangles != null && expectedOriginalSubmeshTriangles.Length > 0
                && marker?.SharedDrawRecords?.Length > 0 && shared != null, "independent whole shared-source authority is absent");
            var actual = new long[expectedOriginalSubmeshTriangles.Length];
            foreach (var record in marker.SharedDrawRecords)
            {
                Need(record.SourceKey == sourceKey && record.OriginalSubmeshSlot >= 0 && record.OriginalSubmeshSlot < actual.Length,
                    "shared record belongs to a different source/submesh");
                RoaWorldMapPreparedRenderCatalog.SharedMeshResource mesh = null;
                foreach (var bundle in shared) if (bundle.Key == record.MeshSharedKey && bundle.MeshResources != null)
                    foreach (var resource in bundle.MeshResources) if (resource.Key == record.MeshKey) mesh = resource;
                Need(mesh != null && mesh.IndexCount % 3 == 0, "shared source references an unknown view");
                actual[record.OriginalSubmeshSlot] = checked(actual[record.OriginalSubmeshSlot] + mesh.IndexCount / 3);
            }
            for (int i = 0; i < actual.Length; i++) Need(expectedOriginalSubmeshTriangles[i] >= 0
                && actual[i] == expectedOriginalSubmeshTriangles[i], "shared source final contributor or whole submesh is missing/duplicated");
        }
        public static long Reservation(Admission admission, IEnumerable<string> keys)
        {
            long bytes = 0; var dependencies = new HashSet<string>(StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in keys) if (seen.Add(key)) { var c = admission.Chunks[key]; bytes = checked(bytes + c.NativeReservationBytes); foreach (string shared in c.SharedKeys) dependencies.Add(shared); }
            foreach (string shared in dependencies) bytes = checked(bytes + admission.Shared[shared]); return bytes;
        }
        static Transform CreateWorldProbeAnchor(string key, Vector3 expected, Scene ownerScene)
        {
            Need(ownerScene.IsValid() && ownerScene.isLoaded, "probe anchor owner scene is unavailable");
            var anchor = new GameObject("Prepared original probe anchor " + key);
            try
            {
                // Keep exact captured world coordinates out of a scaled parent's
                // inverse/forward TRS roundtrip. Scene ownership remains explicit.
                SceneManager.MoveGameObjectToScene(anchor, ownerScene);
                anchor.transform.SetPositionAndRotation(expected, Quaternion.identity);
                anchor.transform.localScale = Vector3.one;
                Need(anchor.transform.parent == null && anchor.scene == ownerScene, "probe anchor scene/parent differs");
                var actual = anchor.transform.position;
                for (int axis = 0; axis < 3; axis++)
                    Need(BitConverter.SingleToInt32Bits(actual[axis]) == BitConverter.SingleToInt32Bits(expected[axis]), "probe anchor exact world position differs");
                return anchor.transform;
            }
            catch
            {
                if (Application.isPlaying) Destroy(anchor); else DestroyImmediate(anchor);
                throw;
            }
        }
        static void CheckRootFrame(Transform root, Scene ownerScene, int[] expectedBits)
        {
            Need(root != null && ownerScene.IsValid() && ownerScene.isLoaded && root.gameObject.scene == ownerScene
                && Same(root.localToWorldMatrix, expectedBits), "native map root frame/scene changed");
        }
        void CheckNativeRootFrame()
        {
            Need(_admission != null, "native map root admission missing");
            CheckRootFrame(transform, _bindingScene, _admission.Publication.RootWorldMatrixBits);
        }
        Transform ProbeAnchorFor(Source source)
        {
            Need(_anchors.TryGetValue(source.Key, out var anchor) && anchor != null, "source probe anchor was destroyed");
            if (_ownedAnchorKeys.Contains(source.Key))
            {
                Need(anchor.parent == null && anchor.gameObject.scene == _bindingScene, "owned probe anchor parent/scene changed");
                var actual = anchor.position; var expected = BoundsOf(source.WorldBoundsBits).center;
                for (int axis = 0; axis < 3; axis++)
                    Need(BitConverter.SingleToInt32Bits(actual[axis]) == BitConverter.SingleToInt32Bits(expected[axis]), "owned probe anchor exact world position changed");
            }
            return anchor; // Authored nonnull probe anchors remain borrowed, never repositioned.
        }
        void ReadBinding()
        {
            if (_admission != null) return;
            Need(_catalog != null && _publication != null && ReadyHash(_stripReceiptSHA256)
                && SHA(_catalog.bytes) == _catalogSHA256 && SHA(_publication.bytes) == _publicationSHA256, "missing/changed transient strip publication");
            var catalog = RoaWorldMapPreparedRenderCatalog.Parse(_catalog, true);
            var publication = JsonUtility.FromJson<Publication>(_publication.text);
            Need(publication.CatalogSHA256 == _catalogSHA256, "transition/catalog bytes differ");
            var admitted = Admit(catalog, publication);
            Need(Same(transform.localToWorldMatrix, publication.RootWorldMatrixBits), "saved native map root differs");
            var templates = new Dictionary<string, MeshRenderer>(StringComparer.Ordinal);
            var anchors = new Dictionary<string, Transform>(StringComparer.Ordinal); var created = new List<Transform>();
            var ownedKeys = new List<string>(); var ownerScene = gameObject.scene;
            Need(ownerScene.IsValid() && ownerScene.isLoaded, "native map owner scene is unavailable");
            try
            {
                foreach (var source in publication.Sources)
                {
                    var at = transform.Find(source.RendererPath); var r = at != null ? at.GetComponent<MeshRenderer>() : null; var f = at != null ? at.GetComponent<MeshFilter>() : null;
                    Need(r != null && f != null && Same(at.localToWorldMatrix, source.WorldMatrixBits), "original native source marker missing/moved");
                    if (source.Disposition == "retained-dynamic") { Need(f.sharedMesh != null, "dynamic cut source lost its native mesh"); continue; }
                    Need(f.sharedMesh == null && !r.enabled && r.sharedMaterials.Length == 0, "original render assets are still directly embedded");
                    templates.Add(source.Key, r);
                    if (r.probeAnchor != null) anchors.Add(source.Key, r.probeAnchor);
                    else
                    {
                        var anchor = CreateWorldProbeAnchor(source.Key, BoundsOf(source.WorldBoundsBits).center, ownerScene);
                        created.Add(anchor); ownedKeys.Add(source.Key); anchors.Add(source.Key, anchor);
                    }
                }
                foreach (var pair in templates) _templates.Add(pair.Key, pair.Value);
                foreach (var pair in anchors) _anchors.Add(pair.Key, pair.Value);
                _ownedAnchors.AddRange(created); foreach (string key in ownedKeys) _ownedAnchorKeys.Add(key);
                _bindingScene = ownerScene; _admission = admitted;
            }
            catch
            {
                foreach (var anchor in created) if (anchor != null) { if (Application.isPlaying) Destroy(anchor.gameObject); else DestroyImmediate(anchor.gameObject); }
                _templates.Clear(); _anchors.Clear(); _ownedAnchors.Clear(); _ownedAnchorKeys.Clear();
                _bindingScene = default; _admission = null; throw;
            }
        }
        static void CheckCrispProjectionState()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            Need(QualitySettings.globalTextureMipmapLimit == 0 && !QualitySettings.streamingMipmapsActive
                && ScalableBufferManager.widthScaleFactor == 1f && ScalableBufferManager.heightScaleFactor == 1f
                && pipeline != null && pipeline.renderScale == 1f,
                "Far image projection admission requires original full mips, non-streaming textures and actual100% URP rendering; no quality scalar is changed");
        }
        public void Begin()
        {
            if (!_closed) return;
            Need(IsDrained, "old map session/shared submissions must drain before reopening");
            try
            {
                CheckCrispProjectionState(); ReadBinding(); CheckNativeRootFrame();
                Need(RoaWorldMapPreparedRenderCache.GlobalAccountedBytes <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes, "other live/retiring owners exceed current policy");
                _generation++; LastIssue = null; _closed = false; _baseReady = false;
                if (_admission.Sources.Values.Any(source => source.Disposition == "shared-exact"))
                    _sharedDraw = new RoaWorldMapPreparedSharedDraw(transform, _admission.Publication.RootWorldMatrixBits);
                _sharedRetirementQueued = false;
                _cache = new RoaWorldMapPreparedRenderCache(); _cache.Configure(_admission.Catalog, transform, budgetBytes: _admission.ReservationBudgetBytes, visibilityOwner: this);
                _cache.SetSelection(Array.Empty<string>(), Array.Empty<string>());
                _hasPresentation = false; _baseReady = true;
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            {
                // Configure/selection may have started native work. Close and hand it
                // to the existing retirement pump before exposing the failure.
                Fail(error.Message); throw;
            }
        }
        bool AnyReady(string key) => _cache.TryGetInstance(key, out _) || _cache.TryGetPrepared(key, out _, out _);
        public void Pump()
        {
            if (_cache == null) return;
            try
            {
                if (!_closed) { CheckNativeRootFrame(); CheckCrispProjectionState(); }
                _cache.Pump(); if (_closed) return;
                CheckNativeRootFrame();
                if (_cache.TryGetFailure(out string failedKey, out string failure)) Need(false, failedKey + ": " + failure);

            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Fail(e.Message); }
        }
        void Commit(string key)
        { if (!_cache.TryGetInstance(key, out _)) { Need(_cache.TryGetPrepared(key, out _, out long token) && token == _generation && _cache.CommitVisibility(key, token), "inactive complete-group commit failed: " + key); } }
        public void SetAreaRequest(Camera camera) { Need(camera == null || camera.orthographic && !camera.enabled, "area request must be an explicit disabled orthographic camera"); _area = camera; }
        public void ReleaseAreaRequest() { if (_area != null) _sharedDraw?.ReleaseCamera(_area); _area = null; _lastCulling.Clear(); }
                // Supported actual Map3D projections only. Unknown projection/sampler needs original Near.
        static bool RequiresNear(Source source, Bounds b, Camera camera, Plane[] planes, bool alreadyNear, float rootStretch)
        {
            if (source.CastsShadows && !source.FarShadowContextAccepted) return true;
            if (!GeometryUtility.TestPlanesAABB(planes, b)) return false;
            if (!source.OriginalTextureStateRetained && !source.TextureProjectionQualified) return true;
            float error = Mathf.Max(source.MaximumMapDeviation, source.OriginalTextureStateRetained ? 0 : source.MaximumMapTexelSpan) * rootStretch;
            float limit = source.MaximumScreenErrorPixels * (alreadyNear ? .8f : 1f);
            var p = camera.projectionMatrix;
            if (!Finite(p.m00) || !Finite(p.m11) || p.m01 != 0 || p.m10 != 0 || p.m20 != 0 || p.m21 != 0) return true;
            double density;
            if (camera.orthographic) density = Math.Max(Math.Abs(p.m00) * camera.pixelWidth, Math.Abs(p.m11) * camera.pixelHeight) * .5;
            else
            {
                var delta = b.center - camera.transform.position; var f = camera.transform.forward; var e = b.extents;
                double nearest = Vector3.Dot(delta, f) - (Math.Abs(f.x) * e.x + Math.Abs(f.y) * e.y + Math.Abs(f.z) * e.z);
                if (nearest <= camera.nearClipPlane) return true;
                density = Math.Max(Math.Abs(p.m00) * camera.pixelWidth, Math.Abs(p.m11) * camera.pixelHeight) * .5 / nearest;
            }
            return double.IsNaN(density) || double.IsInfinity(density) || error * density > limit;
        }
        // Caller applies a requested camera pose, calls this once, then restores its last accepted
        // pose if false. Old complete presentation stays resident and visible until this call commits.
        long WantedReservation()
        {
            long bytes = 0; _sharedScratch.Clear();
            foreach (string key in _wanted) { var part = _admission.Chunks[key]; bytes = checked(bytes + part.NativeReservationBytes); foreach (string dependency in part.SharedKeys) _sharedScratch.Add(dependency); }
            foreach (string dependency in _sharedScratch) bytes = checked(bytes + _admission.Shared[dependency]); return bytes;
        }
        static void CopyKeys(HashSet<string> from, HashSet<string> to)
        { to.Clear(); foreach (string key in from) to.Add(key); }
        void ViewChunks(HashSet<string> sources, HashSet<string> near, HashSet<string> chunks)
        {
            chunks.Clear();
            foreach (string key in sources)
            {
                var source = _admission.Sources[key];
                if (source.Disposition == "shared-exact") foreach (string marker in source.SharedMarkerKeys) chunks.Add(marker);
                else if (near.Contains(key)) foreach (string part in source.NearKeys) chunks.Add(part);
                else foreach (var leaf in source.FarLeaves) chunks.Add(leaf.ContainerKey);
            }
        }
        void SelectRequestedAndRetainPresented()
        {
            // Cache pressure may evict lower-priority visible entries. Every
            // committed chunk must rank BEFORE every new requested chunk.
            _selection.Clear(); foreach (string key in _presentedChunks) _selection.Add(key); _selection.Sort(StringComparer.Ordinal);
            _newSelection.Clear(); foreach (string key in _requestedChunks) if (!_presentedChunks.Contains(key)) _newSelection.Add(key);
            _newSelection.Sort(StringComparer.Ordinal); _selection.AddRange(_newSelection);
            _cache.SetSelection(_selection, _selection);
        }
        public bool TryPresent(Camera primary)
        {
            if (!BaseReady || primary == null || HasFailure) return false;
            try
            {
                CheckNativeRootFrame(); CheckCrispProjectionState();
                _cameras.Clear(); _cameras.Add(primary); if (_area != null && _area != primary) _cameras.Add(_area);
                // A recorded instanced submission cannot be withdrawn in the same frame.
                if (_hasPresentation && _sharedDraw != null) foreach (var camera in _cameras) if (!_sharedDraw.CanSubmit(camera)) return false;
                bool changed = _cameras.Count != _lastCulling.Count;
                foreach (var camera in _cameras) changed |= !_lastCulling.TryGetValue(camera, out var old)
                    || !Same(old.Clip, camera.cullingMatrix) || old.Width != camera.pixelWidth || old.Height != camera.pixelHeight;
                if (!changed && !_presentationPending) { SubmitSharedCameras(); return _hasPresentation; }
                if (changed)
                {
                    for (int camera = 0; camera < _cameras.Count; camera++)
                    {
                        for (int element = 0; element < 16; element++) Need(Finite(_cameras[camera].cullingMatrix[element]), "nonfinite requested culling matrix");
                        GeometryUtility.CalculateFrustumPlanes(_cameras[camera], _planes[camera]);
                    }
                    _planned.Clear(); _plannedSources.Clear();
                    foreach (var source in _admission.Sources.Values)
                    {
                        if (source.Disposition == "retained-dynamic") continue;
                        var bounds = _admission.Bounds[source.Key];
                        // Retain ALL authored shadow casters until a tighter directional
                        // caster/receiver closure is independently established. Current
                        // saved flat-map shadow-off sources need only the actual frusta.
                        bool visible = source.CastsShadows;
                        for (int camera = 0; camera < _cameras.Count && !visible; camera++)
                            visible = GeometryUtility.TestPlanesAABB(_planes[camera], bounds);
                        if (!visible) continue;
                        _plannedSources.Add(source.Key);
                        if (source.Disposition == "streamed")
                            for (int camera = 0; camera < _cameras.Count; camera++)
                                if (RequiresNear(source, bounds, _cameras[camera], _planes[camera], _presented.Contains(source.Key), _admission.RootStretch))
                                { _planned.Add(source.Key); break; }
                    }
                    _lastCulling.Clear(); foreach (var camera in _cameras) _lastCulling.Add(camera, new ViewStamp(camera));
                    if (_hasPresentation && _plannedSources.SetEquals(_presentedSources) && _planned.SetEquals(_presented))
                    {
                        CopyKeys(_presentedSources, _requestedSources); CopyKeys(_presented, _requested);
                        CopyKeys(_presentedChunks, _requestedChunks);
                        if (_presentationPending) SelectRequestedAndRetainPresented();
                        _presentationPending = false; SubmitSharedCameras(); return true;
                    }
                    if (!_presentationPending || !_plannedSources.SetEquals(_requestedSources) || !_planned.SetEquals(_requested))
                    {
                        ViewChunks(_plannedSources, _planned, _requestedChunks);
                        CopyKeys(_requestedChunks, _wanted); foreach (string key in _presentedChunks) _wanted.Add(key);
                        long foreign = RoaWorldMapPreparedRenderCache.GlobalAccountedBytes - _cache.AccountedBytes;
                        long requestedBytes = WantedReservation();
                        Need(requestedBytes <= _admission.ReservationBudgetBytes
                            && requestedBytes <= RoaWorldMapPreparedRenderCache.DefaultBudgetBytes - foreign,
                            "complete old/requested visible-source transition exceeds current policy; smaller qualified payloads are required");
                        CopyKeys(_plannedSources, _requestedSources); CopyKeys(_planned, _requested);
                        SelectRequestedAndRetainPresented(); _presentationPending = true;
                    }
                }
                foreach (string key in _requestedChunks) if (!AnyReady(key)) return false;
                if (_sharedDraw != null && _sharedDraw.LastSubmittedFrame >= Time.frameCount) return false;
                // Inactive newly loaded shared groups can be appended while the old
                // view draws. Packet storage changes ONLY before a later-frame commit.
                _sharedDraw?.SealSources();
                _committing = true;
                try
                {
                    foreach (string key in _requestedChunks) Commit(key);
                    foreach (var source in _admission.Sources.Values)
                    {
                        bool selected = _requestedSources.Contains(source.Key), near = _requested.Contains(source.Key);
                        if (source.Disposition == "streamed")
                        {
                            foreach (var leaf in source.FarLeaves)
                            {
                                bool exists = _farLeaves.TryGetValue(LeafKey(leaf.ContainerKey, leaf.ChildName), out var at);
                                Need(!selected || near || exists, "requested whole Far source has a missing bound leaf");
                                if (exists && at.gameObject.activeSelf != (selected && !near)) at.gameObject.SetActive(selected && !near);
                            }
                            foreach (string key in source.NearKeys) if (_near.TryGetValue(key, out var renderers))
                                foreach (var renderer in renderers) if (renderer.enabled != (selected && near)) renderer.enabled = selected && near;
                        }
                        else if (source.Disposition == "shared-exact")
                            foreach (string marker in source.SharedMarkerKeys) if (_bound.ContainsKey(marker)) _sharedDraw.SetSourceVisible(source.Key, selected);
                    }
                    CopyKeys(_requestedSources, _presentedSources); CopyKeys(_requested, _presented);
                    CopyKeys(_requestedChunks, _presentedChunks);
                    _selection.Clear(); foreach (string key in _presentedChunks) _selection.Add(key); _selection.Sort(StringComparer.Ordinal);
                    _cache.SetSelection(_selection, _selection); _presentationPending = false; _hasPresentation = true;
                }
                finally { _committing = false; }
                SubmitSharedCameras(); return true;
            }
            catch (Exception error) when (!(error is OutOfMemoryException))
            { if (primary != null) primary.enabled = false; Fail(error.Message); return false; }
        }
        void SubmitSharedCameras()
        { if (_sharedDraw != null) foreach (var camera in _cameras) _sharedDraw.Submit(camera); }
        // Called after the Map3D pending path restores an already accepted pose/output.
        // Otherwise a fresh frame would retain ordinary Far renderers but omit its shared groups.
        public bool TrySubmitRetainedShared(Camera camera)
        {
            if (_sharedDraw == null) return _hasPresentation && !HasFailure;
            if (!BaseReady || !_hasPresentation || camera == null || HasFailure || !_sharedDraw.CanSubmit(camera)) return false;
            try { CheckNativeRootFrame(); CheckCrispProjectionState(); _sharedDraw.Submit(camera); return true; }
            catch (Exception error) when (!(error is OutOfMemoryException)) { camera.enabled = false; Fail(error.Message); return false; }
        }
        public void PrepareInactive(string key, GameObject candidate, long generation)
        {
            Need(!_closed && generation == _generation && !candidate.activeInHierarchy && !candidate.activeSelf, "stale/active payload binding");
            CheckNativeRootFrame();
            foreach (Transform at in candidate.GetComponentsInChildren<Transform>(true)) at.gameObject.layer = RoaWorldMap3D.MapLayer;
            var chunk = _admission.Chunks[key];
            if (RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk))
            {
                Need(_sharedDraw != null && candidate.transform.childCount == 0 && candidate.GetComponents<Component>().Length == 1,
                    "shared marker contains a component/child or lacks the compact draw owner");
                string sourceKey = chunk.SharedDrawRecords[0].SourceKey; var source = _admission.Sources[sourceKey];
                _sharedDraw.AddSource(sourceKey, _templates[sourceKey], ProbeAnchorFor(source), _admission.Bounds[sourceKey], chunk.SharedDrawRecords,
                    (bundle, resource) => { Need(_cache.TryGetSharedMesh(key, bundle, resource, out var mesh), "shared mesh lease is unavailable"); return mesh; },
                    (bundle, resource) => { Need(_cache.TryGetSharedMaterial(key, bundle, resource, out var material), "shared material lease is unavailable"); return material; });
                _bound[key] = candidate; return;
            }
            var specs = _admission.Bindings[key]; var renderers = candidate.GetComponentsInChildren<MeshRenderer>(true);
            Need(renderers.Length == specs.Length, "payload renderer count differs");
            foreach (var binding in specs)
            {
                var at = candidate.transform.Find(binding.RendererPath); var r = at != null ? at.GetComponent<MeshRenderer>() : null;
                Need(r != null && renderers.Contains(r) && !r.HasPropertyBlock() && Same(at.localToWorldMatrix, binding.WorldMatrixBits), "native payload renderer frame/identity differs");
                var source = _admission.Sources[binding.SourceKey]; var template = _templates[source.Key];
                r.shadowCastingMode = template.shadowCastingMode; r.receiveShadows = template.receiveShadows;
                r.lightProbeUsage = template.lightProbeUsage; r.reflectionProbeUsage = template.reflectionProbeUsage;
                r.probeAnchor = ProbeAnchorFor(source); r.renderingLayerMask = template.renderingLayerMask;
                r.lightmapIndex = template.lightmapIndex; r.lightmapScaleOffset = template.lightmapScaleOffset;
                r.realtimeLightmapIndex = template.realtimeLightmapIndex; r.realtimeLightmapScaleOffset = template.realtimeLightmapScaleOffset;
                r.motionVectorGenerationMode = template.motionVectorGenerationMode; r.allowOcclusionWhenDynamic = template.allowOcclusionWhenDynamic;
                r.sortingLayerID = template.sortingLayerID; r.sortingOrder = template.sortingOrder; r.bounds = BoundsOf(source.WorldBoundsBits);
                r.enabled = true;
            }
            if (RoaWorldMapPreparedRenderCatalog.IsFarContainer(_admission.Chunks[key]))
                foreach (var leaf in _admission.Chunks[key].FarLeaves) { var child = candidate.transform.Find(leaf.ChildName); Need(child != null, "Far child absent"); _farLeaves[LeafKey(key, leaf.ChildName)] = child; }
            else _near[key] = renderers;
            _bound[key] = candidate;
        }
        public void CommitVisible(string key, GameObject candidate, long generation)
        {
            Need(_committing && !_closed && generation == _generation && _bound.TryGetValue(key, out var bound) && bound == candidate, "payload visibility escaped complete presentation fence");
            CheckNativeRootFrame();
            if (RoaWorldMapPreparedRenderCatalog.IsSharedExact(_admission.Chunks[key]))
            {
                var source = _admission.Sources[_admission.Chunks[key].SharedDrawRecords[0].SourceKey]; ProbeAnchorFor(source);
                _sharedDraw.SetSourceVisible(source.Key, true); return;
            }
            foreach (var binding in _admission.Bindings[key]) ProbeAnchorFor(_admission.Sources[binding.SourceKey]);
        }
        public bool CanRetire(string key, GameObject instance, long generation)
        {
            Need(_closed || !_presentedChunks.Contains(key), "committed complete view cannot retire before replacement coverage is ready");
            var chunk = _admission.Chunks[key];
            return !RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk) || _sharedDraw == null
                || _sharedDraw.CanRetireSource(chunk.SharedDrawRecords[0].SourceKey);
        }
        public void BeforeRetire(string key, GameObject visible, long generation)
        {
            Need(_closed || !_presentedChunks.Contains(key), "committed complete view cannot retire before replacement coverage is ready");
            var chunk = _admission.Chunks[key];
            if (RoaWorldMapPreparedRenderCatalog.IsSharedExact(chunk))
                Need(_sharedDraw == null || _sharedDraw.RetireSource(chunk.SharedDrawRecords[0].SourceKey),
                    "shared draws must retire on a later Unity frame before releasing borrowed resources");
            if (RoaWorldMapPreparedRenderCatalog.IsFarContainer(chunk))
                foreach (var leaf in chunk.FarLeaves) _farLeaves.Remove(LeafKey(key, leaf.ChildName));
            _bound.Remove(key); _near.Remove(key);
        }
        void Fail(string issue) { LastIssue = issue; StopForClose(); }
        public void StopForClose()
        {
            foreach (var camera in _cameras) if (camera != null) camera.enabled = false;
            _closed = true; _baseReady = false; _generation++; _area = null; _lastCulling.Clear();
            _presented.Clear(); _requested.Clear(); _presentedSources.Clear(); _requestedSources.Clear();
            _plannedSources.Clear(); _presentedChunks.Clear(); _requestedChunks.Clear();
            _presentationPending = false; _hasPresentation = false;
            var draw = _sharedDraw;
            draw?.StopSubmitting(); // Must precede cache BeforeRetire and any shared resource release.
            _cache?.Dispose();
            if (draw != null && !_sharedRetirementQueued) { _sharedRetirementQueued = true; RoaWorldMapPreparedRenderCache.QueueCompanionRetirement(() => {
                if (!draw.TryDisposeAfterCacheDrain()) return false;
                if (ReferenceEquals(_sharedDraw, draw)) _sharedDraw = null; return true;
            }); }
            _bound.Clear(); _near.Clear(); _farLeaves.Clear();
        }
        void Update() => Pump();
        void OnDisable() => StopForClose();
        void OnDestroy()
        {
            StopForClose();
            foreach (var anchor in _ownedAnchors) if (anchor != null) { if (Application.isPlaying) Destroy(anchor.gameObject); else DestroyImmediate(anchor.gameObject); }
            _ownedAnchors.Clear(); _ownedAnchorKeys.Clear(); _anchors.Clear(); _templates.Clear(); _bindingScene = default;
        }
#if UNITY_EDITOR
        public void ConfigureTransientBuild(TextAsset catalog, TextAsset publication, string stripReceiptSHA256)
        {
            Need(!Application.isPlaying && !UnityEditor.EditorUtility.IsPersistent(this) && _cache == null
                && (UnityEditor.BuildPipeline.isBuildingPlayer || UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(gameObject.scene)), "only transient build/owned preview binding");
            _catalog = catalog; _publication = publication; _catalogSHA256 = SHA(catalog.bytes); _publicationSHA256 = SHA(publication.bytes);
            _stripReceiptSHA256 = stripReceiptSHA256;
        }
#endif
    }

    public sealed partial class RoaWorldMap3D
    {
        RoaWorldMapPreparedFarNear _preparedFarNear;
        int _preparedViewRevision;
        bool _hasPresentedPreparedPose;
        Vector3 _presentedCameraPosition;
        Quaternion _presentedCameraRotation;
        float _presentedCameraFov, _presentedCameraNear, _presentedCameraFar;
        Matrix4x4 _presentedPreparedProjection, _presentedPreparedCulling;
        Rect _presentedPreparedPixelRect;
        RenderTexture _presentedPreparedTarget;
        int _presentedPreparedWidth, _presentedPreparedHeight, _presentedPreparedDisplay;
        bool _preparedOwnsCameraSuppression, _preparedCameraWasEnabledBeforeSuppression;
        static bool SamePreparedProjectionScalar(float a, float b)
            => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        static bool SamePreparedProjectionMatrix(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 16; i++) if (!SamePreparedProjectionScalar(a[i], b[i])) return false;
            return true;
        }
        void RememberAcceptedPreparedDestination()
        {
            _presentedPreparedProjection = _camera.projectionMatrix;
            _presentedPreparedCulling = _camera.cullingMatrix;
            _presentedPreparedPixelRect = _camera.pixelRect;
            _presentedPreparedTarget = _camera.targetTexture;
            _presentedPreparedWidth = _camera.pixelWidth; _presentedPreparedHeight = _camera.pixelHeight;
            _presentedPreparedDisplay = _camera.targetDisplay;
        }
        bool AcceptedPreparedDestinationStillMatches()
        {
            var rect = _camera.pixelRect;
            return _camera.pixelWidth == _presentedPreparedWidth && _camera.pixelHeight == _presentedPreparedHeight
                && _camera.targetDisplay == _presentedPreparedDisplay
                && ReferenceEquals(_camera.targetTexture, _presentedPreparedTarget)
                && SamePreparedProjectionScalar(rect.x, _presentedPreparedPixelRect.x)
                && SamePreparedProjectionScalar(rect.y, _presentedPreparedPixelRect.y)
                && SamePreparedProjectionScalar(rect.width, _presentedPreparedPixelRect.width)
                && SamePreparedProjectionScalar(rect.height, _presentedPreparedPixelRect.height)
                && SamePreparedProjectionMatrix(_camera.projectionMatrix, _presentedPreparedProjection)
                && SamePreparedProjectionMatrix(_camera.cullingMatrix, _presentedPreparedCulling);
        }
        void SuppressUnacceptedPreparedCamera()
        {
            if (!_preparedOwnsCameraSuppression)
            {
                _preparedCameraWasEnabledBeforeSuppression = _camera.enabled;
                _preparedOwnsCameraSuppression = true;
            }
            _camera.enabled = false;
        }
        void ReleasePreparedCameraSuppression(bool accepted)
        {
            bool enable = accepted && _preparedOwnsCameraSuppression
                && _preparedCameraWasEnabledBeforeSuppression && IsOpen;
            _preparedOwnsCameraSuppression = false; _preparedCameraWasEnabledBeforeSuppression = false;
            if (enable) _camera.enabled = true;
        }
        public string PreparedRenderIssue => _preparedFarNear != null && _preparedFarNear.HasFailure ? _preparedFarNear.LastIssue : null;
        bool TryPreparedCameraPresentation()
        {
            if (_preparedFarNear == null) return true;
            if (_preparedFarNear.TryPresent(_camera))
            {
                _presentedCameraPosition = _camera.transform.position; _presentedCameraRotation = _camera.transform.rotation;
                _presentedCameraFov = _camera.fieldOfView; _presentedCameraNear = _camera.nearClipPlane; _presentedCameraFar = _camera.farClipPlane;
                RememberAcceptedPreparedDestination();
                _hasPresentedPreparedPose = true;
                ReleasePreparedCameraSuppression(true);
                return true;
            }
            if (_preparedFarNear.HasFailure)
            {
                FailReason = _preparedFarNear.LastIssue;
                ReleasePreparedCameraSuppression(false);
                // Restore local camera/fog even when the owner failed between input
                // and presentation. Keep packed-height preparation/lease intact.
                Close(); return false;
            }
            // Current complete presentation stays visible while new Near is staged.
            // Reusing already-resident coverage commits immediately in this same call.
            if (_hasPresentedPreparedPose)
            {
                _camera.transform.SetPositionAndRotation(_presentedCameraPosition, _presentedCameraRotation);
                _camera.fieldOfView = _presentedCameraFov; _camera.nearClipPlane = _presentedCameraNear; _camera.farClipPlane = _presentedCameraFar;
                // An old pose is safe only at its accepted actual projection and output.
                // Resizing/rotation/another RenderTexture cannot inherit old Far coverage.
                // Never resize a user destination to manufacture that equivalence.
                if (!AcceptedPreparedDestinationStillMatches() || !_preparedFarNear.TrySubmitRetainedShared(_camera))
                    SuppressUnacceptedPreparedCamera();
                else
                    ReleasePreparedCameraSuppression(true);
            }
            else SuppressUnacceptedPreparedCamera();
            return false;
        }
        bool ApplyCameraWithPreparedCoverage()
        { ApplyCamera(); return TryPreparedCameraPresentation(); }
        /// <summary>Existing overview opening coroutine owns the cancellation/deadline.
        /// This waits for complete Far and the actual requested view, never a partial image.</summary>
        public System.Collections.IEnumerator PrepareRenderView()
        {
            if (_preparedFarNear == null) yield break;
            int revision = _preparedViewRevision; double deadline = Time.realtimeSinceStartupAsDouble + 120;
            _camera.enabled = false;
            while (!_preparedFarNear.IsDrained && !_preparedFarNear.BaseReady)
            { if (revision != _preparedViewRevision) yield break; if (Time.realtimeSinceStartupAsDouble >= deadline) { FailReason = "РџСЂРµРґС‹РґСѓС‰Р°СЏ Р·Р°РіСЂСѓР·РєР° РіРµРѕРјРµС‚СЂРёРё РєР°СЂС‚С‹ РЅРµ Р·Р°РІРµСЂС€РёР»Р°СЃСЊ."; yield break; } yield return null; }
            Exception issue = null;
            try { _preparedFarNear.Begin(); } catch (Exception error) when (!(error is OutOfMemoryException)) { issue = error; }
            if (issue != null) { FailReason = issue.Message; Close(); yield break; }
            while (revision == _preparedViewRevision)
            {
                ApplyCamera();
                if (TryPreparedCameraPresentation()) yield break;
                if (_preparedFarNear.HasFailure) { FailReason = _preparedFarNear.LastIssue; yield break; }
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                { FailReason = "РќРµ СѓРґР°Р»РѕСЃСЊ Р·Р°РіСЂСѓР·РёС‚СЊ РїРѕР»РЅСѓСЋ РіРµРѕРјРµС‚СЂРёСЋ Р·Р°РїСЂРѕС€РµРЅРЅРѕРіРѕ РІРёРґР° РєР°СЂС‚С‹."; _preparedFarNear.StopForClose(); yield break; }
                yield return null;
            }
        }
    }
}
