using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>An explicit walkable floor, never inferred from roofs or furniture.</summary>
    public sealed class RoaAuthoredWalkFloor : MonoBehaviour
    {
        static readonly HashSet<RoaAuthoredWalkFloor> ActiveFloors = new HashSet<RoaAuthoredWalkFloor>();
        const float CellSize = 8f;
        static readonly Dictionary<long, List<RoaAuthoredWalkFloor>> Cells = new Dictionary<long, List<RoaAuthoredWalkFloor>>();
        static readonly List<RoaAuthoredWalkFloor> Unindexed = new List<RoaAuthoredWalkFloor>();
        static bool indexDirty = true;
        const int BakedBindingVersion = 1;
        [SerializeField, HideInInspector] TextAsset bakedIndex;
        [SerializeField, HideInInspector] Mesh bakedSourceMesh;
        [SerializeField, HideInInspector] Matrix4x4 bakedLocalToWorld;
        [SerializeField, HideInInspector] Bounds bakedBounds;
        [SerializeField, HideInInspector] string bakedFingerprint;
        [SerializeField, HideInInspector] int bindingVersion;
        // An explicit in-place geometry mutation cannot be detected from the Mesh
        // reference. Invalidate disqualifies this instance's bake until rebaked.
        bool bakedRejected;
        SurfaceSnapshot surface;
        // Saved static floors borrow their build-verified data. Dynamic/unbaked
        // floors retain the exact scalar world-space geometry snapshot fallback.
        sealed class SurfaceSnapshot : System.IDisposable
        {
            readonly Vector3[] vertices;
            readonly int[] indices;
            public readonly Bounds Bounds;
            RoaMeshSurfaceHeight sampler;
            readonly RoaAuthoredWalkFloor owner;
            RoaWorldMapPackedHeightIndex packedReader;
            SurfaceSnapshot fallback;
            public SurfaceSnapshot(RoaAuthoredWalkFloor owner)
            {
                this.owner = owner;
                Bounds = owner.bakedBounds;
            }
            public SurfaceSnapshot(Vector3[] vertices, int[] indices)
            {
                if (vertices.Length == 0) throw new System.ArgumentException("Empty terrain mesh");
                this.vertices = vertices;
                this.indices = indices;
                var bounds = new Bounds(vertices[0], Vector3.zero);
                for (int i = 1; i < vertices.Length; i++) bounds.Encapsulate(vertices[i]);
                Bounds = bounds;
            }
            public bool TryHeight(float x, float z, out float height)
            {
                height = 0;
                if (x < Bounds.min.x - .00001f || x > Bounds.max.x + .00001f ||
                    z < Bounds.min.z - .00001f || z > Bounds.max.z + .00001f) return false;
                if (owner != null)
                {
                    if (fallback != null) return fallback.TryHeight(x, z, out height);
                    try
                    {
                        if (packedReader == null) packedReader = RoaWorldMapPackedHeightIndex.Open(owner.bakedIndex, owner.bakedFingerprint);
                        return packedReader.TryHeight(x, z, out height);
                    }
                    catch (System.Exception ex) when (ex is System.ArgumentException || ex is System.InvalidOperationException)
                    {
                        // A corrupt binding is visible in diagnostics, never a
                        // silent missing walkable floor. Published builds also
                        // verify full source/payload hashes before admission.
                        owner.bakedRejected = true;
                        packedReader?.Dispose(); packedReader = null;
                        Debug.LogError("[ROA] Authored floor bake rejected at " + owner.name + ": " + ex.Message, owner);
                        fallback = owner.CaptureSurface();
                        return fallback.TryHeight(x, z, out height);
                    }
                }
                if (sampler == null) sampler = new RoaMeshSurfaceHeight(vertices, indices);
                return sampler.TryHeight(x, z, out height);
            }
            public void Dispose() { packedReader?.Dispose(); packedReader = null; fallback?.Dispose(); }
        }
        static void InvalidateIndex() { Cells.Clear(); Unindexed.Clear(); indexDirty = true; }
        void ReleaseSurface() { surface?.Dispose(); surface = null; }
        public void Invalidate() { bakedRejected = true; ReleaseSurface(); InvalidateIndex(); }
        void OnEnable() { ActiveFloors.Add(this); InvalidateIndex(); }
        void OnDisable() { ActiveFloors.Remove(this); ReleaseSurface(); InvalidateIndex(); }
        void OnDestroy() { ActiveFloors.Remove(this); ReleaseSurface(); InvalidateIndex(); }
#if UNITY_EDITOR
        void OnValidate() { ReleaseSurface(); InvalidateIndex(); }
        public TextAsset BakedIndex => bakedIndex;
        public Mesh BakedSourceMesh => bakedSourceMesh;
        public Matrix4x4 BakedLocalToWorld => bakedLocalToWorld;
        public Bounds BakedBounds => bakedBounds;
        public string BakedFingerprint => bakedFingerprint;
        public int BindingVersion => bindingVersion;
        public void SetBakedIndex(TextAsset asset, Mesh source, Matrix4x4 matrix, Bounds bounds, string fingerprint)
        {
            ReleaseSurface();
            bakedIndex = asset; bakedSourceMesh = source; bakedLocalToWorld = matrix;
            bakedBounds = bounds; bakedFingerprint = fingerprint; bindingVersion = BakedBindingVersion;
            bakedRejected = false; InvalidateIndex();
        }
#endif
        static long Key(int x, int z) => ((long)x << 32) | (uint)z;
        bool CanUseBake(Mesh mesh)
        {
            if (bakedRejected || bindingVersion != BakedBindingVersion || bakedIndex == null ||
                mesh != bakedSourceMesh || string.IsNullOrEmpty(bakedFingerprint)) return false;
            var matrix = transform.localToWorldMatrix;
            for (int i = 0; i < 16; i++)
                if (System.BitConverter.SingleToInt32Bits(matrix[i]) != System.BitConverter.SingleToInt32Bits(bakedLocalToWorld[i])) return false;
            return true;
        }
        SurfaceSnapshot CaptureSurface()
        {
            var mesh = GetComponent<MeshFilter>().sharedMesh;
            return new SurfaceSnapshot(mesh.vertices.Select(transform.TransformPoint).ToArray(), mesh.triangles);
        }
        bool PrepareSurface()
        {
            if (surface != null) return true;
            var mesh = GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh == null) return false;
            surface = CanUseBake(mesh) ? new SurfaceSnapshot(this) : CaptureSurface();
            return true;
        }
        static void RebuildIndex()
        {
            Cells.Clear(); Unindexed.Clear(); indexDirty = false;
            foreach (var floor in ActiveFloors)
            {
                if (floor == null || !floor.isActiveAndEnabled) continue;
                if (!floor.PrepareSurface()) { Unindexed.Add(floor); continue; }
                Bounds bounds = floor.surface.Bounds;
                int x0 = Mathf.FloorToInt((bounds.min.x - .00001f) / CellSize), x1 = Mathf.FloorToInt((bounds.max.x + .00001f) / CellSize);
                int z0 = Mathf.FloorToInt((bounds.min.z - .00001f) / CellSize), z1 = Mathf.FloorToInt((bounds.max.z + .00001f) / CellSize);
                // Keep unusually large floors out of the grid to bound its memory.
                if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > 4096) { Unindexed.Add(floor); continue; }
                for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++)
                {
                    long key = Key(x, z);
                    if (!Cells.TryGetValue(key, out var bucket)) Cells.Add(key, bucket = new List<RoaAuthoredWalkFloor>());
                    bucket.Add(floor);
                }
            }
        }
        public static float HeightAt(float x, float z, float ground)
        {
            if (indexDirty) RebuildIndex();
            if (Cells.TryGetValue(Key(Mathf.FloorToInt(x / CellSize), Mathf.FloorToInt(z / CellSize)), out var nearby))
                foreach (var floor in nearby)
                    if (floor.surface.TryHeight(x, z, out float height)) ground = Mathf.Max(ground, height);
            foreach (var floor in Unindexed)
            {
                if (floor == null || !floor.isActiveAndEnabled) continue;
                if (floor.surface == null)
                {
                    if (!floor.PrepareSurface()) continue;
                    indexDirty = true; // A mesh assigned after OnEnable becomes indexed on the next query.
                }
                if (floor.surface.TryHeight(x, z, out float height)) ground = Mathf.Max(ground, height);
            }
            return ground;
        }
    }
}
