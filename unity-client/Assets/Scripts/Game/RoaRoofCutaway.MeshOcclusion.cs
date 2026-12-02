using System;
using System.Collections.Generic;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaRoofCutaway
    {
        private const int IndicesPerChunk = 72;
        private static readonly int CullId = Shader.PropertyToID("_Cull");

        private sealed class CutawaySubmesh
        {
            public readonly int[] Triangles;
            public readonly Bounds[] Chunks;

            public CutawaySubmesh(Vector3[] positions, int[] triangles)
            {
                Triangles = triangles;
                Chunks = new Bounds[(triangles.Length + IndicesPerChunk - 1) / IndicesPerChunk];
                for (int chunk = 0; chunk < Chunks.Length; ++chunk)
                {
                    int start = chunk * IndicesPerChunk;
                    int end = Math.Min(start + IndicesPerChunk, triangles.Length);
                    var bounds = new Bounds(positions[triangles[start]], Vector3.zero);
                    for (int index = start + 1; index < end; ++index)
                        bounds.Encapsulate(positions[triangles[index]]);
                    Chunks[chunk] = bounds;
                }
            }
        }

        private sealed class CutawayMesh
        {
            public readonly Vector3[] Vertices;
            public readonly CutawaySubmesh[] Submeshes;
            private Vector2[] _uv;

            public CutawayMesh(Mesh mesh)
            {
                Vertices = mesh.vertices;
                Submeshes = new CutawaySubmesh[mesh.subMeshCount];
                for (int i = 0; i < Submeshes.Length; ++i)
                    if (mesh.GetTopology(i) == MeshTopology.Triangles)
                        Submeshes[i] = new CutawaySubmesh(Vertices, mesh.GetTriangles(i));
            }

            public CutawayMesh(Vector3[] vertices, int[][] triangles, Vector2[] uv)
            {
                Vertices = vertices;
                _uv = uv ?? Array.Empty<Vector2>();
                Submeshes = new CutawaySubmesh[triangles.Length];
                for (int i = 0; i < triangles.Length; ++i)
                    if (triangles[i] != null) Submeshes[i] = new CutawaySubmesh(Vertices, triangles[i]);
            }

            public Vector2[] UV(Mesh mesh)
                => _uv ??= mesh.isReadable ? mesh.uv : Array.Empty<Vector2>();
        }

        private bool _localPlayerFocusOnly;
        private CharacterController _playerBody;
        private readonly Dictionary<Mesh, CutawayMesh> _cutawayMeshes = new Dictionary<Mesh, CutawayMesh>();
        private readonly List<Material> _cutawayMaterialBuffer = new List<Material>();

        private bool CoversFocus(Renderer geometry, Bounds bounds, Vector3 feet, Plane[] bodyVolume,
            Vector3 camera, IReadOnlyList<Material> materials = null, Renderer orientedPart = null)
        {
            if (!CoversBody(bounds, bodyVolume, feet, orientedPart)) return false;
            if (!(geometry is MeshRenderer renderer) || !geometry.TryGetComponent(out MeshFilter filter)) return true;

            Mesh mesh = filter.sharedMesh;
            // Unity can replace a filter's mesh with batch-space geometry.
            bool batched = renderer.isPartOfStaticBatch;
            if (batched && !RoaCityRenderBatches.TryGetCutawaySource(renderer, out mesh)) return true;
            if (mesh == null) return true;
            if (!_cutawayMeshes.TryGetValue(mesh, out CutawayMesh data))
            {
                if (mesh.isReadable) data = new CutawayMesh(mesh);
                else if (RoaCutawayGeometryCatalog.TryRead(mesh, out Vector3[] importedVertices,
                             out int[][] importedTriangles, out Vector2[] importedUV))
                    data = new CutawayMesh(importedVertices, importedTriangles, importedUV);
                _cutawayMeshes.Add(mesh, data);
            }
            if (data == null) return true;

            if (materials == null)
            {
                geometry.GetSharedMaterials(_cutawayMaterialBuffer);
                materials = _cutawayMaterialBuffer;
            }

            Matrix4x4 localToWorld = batched ? renderer.transform.localToWorldMatrix : renderer.localToWorldMatrix;
            Span<Vector4> localPlanes = stackalloc Vector4[bodyVolume.Length];
            Matrix4x4 transpose = localToWorld.transpose;
            for (int i = 0; i < localPlanes.Length; i++)
            {
                Vector3 n = bodyVolume[i].normal;
                localPlanes[i] = transpose * new Vector4(n.x, n.y, n.z, bodyVolume[i].distance);
            }
            Vector3 localCamera = (batched ? renderer.transform.worldToLocalMatrix : renderer.worldToLocalMatrix).MultiplyPoint3x4(camera);
            Vector3[] vertices = data.Vertices;
            for (int i = 0; i < data.Submeshes.Length; ++i)
            {
                CutawaySubmesh submesh = data.Submeshes[i];
                if (submesh == null) continue;
                Material material = materials.Count > 0 ? materials[Math.Min(i, materials.Count - 1)] : null;
                CullMode cull = material != null && material.HasProperty(CullId)
                    ? (CullMode)material.GetFloat(CullId) : CullMode.Off;
                CutawayAlpha alpha = GetCutawayAlpha(material);
                Vector2[] uv = alpha.Mask == null ? null : data.UV(mesh);
                if (uv != null && uv.Length != vertices.Length) uv = null;
                for (int chunk = 0; chunk < submesh.Chunks.Length; ++chunk)
                {
                    if (!Intersects(submesh.Chunks[chunk], localPlanes)) continue;
                    int start = chunk * IndicesPerChunk;
                    int end = Math.Min(start + IndicesPerChunk, submesh.Triangles.Length);
                    if (TrianglesCoverFocus(vertices, submesh.Triangles, start, end, localPlanes, localCamera, cull, uv, alpha))
                        return true;
                }
            }
            return false;
        }

        private static bool Intersects(Bounds bounds, ReadOnlySpan<Vector4> planes)
        {
            Vector3 c = bounds.center, e = bounds.extents;
            foreach (Vector4 p in planes)
            {
                float reach = Mathf.Abs(p.x) * e.x + Mathf.Abs(p.y) * e.y + Mathf.Abs(p.z) * e.z;
                if (PlaneSide(p, c) < -reach) return false;
            }
            return true;
        }

        // Clip each triangle to the camera-to-body volume. Clipping detects thin
        // edges even between rays, while open space inside a mesh's bounds stays clear.
        private static bool TrianglesCoverFocus(Vector3[] vertices, int[] triangles, int start, int end,
            ReadOnlySpan<Vector4> localPlanes, Vector3 camera, CullMode cull, Vector2[] uv, CutawayAlpha alpha)
        {
            // Each clipping plane can add at most one vertex to the polygon.
            int vertexLimit = 3 + localPlanes.Length;
            Span<Vector3> polygon = stackalloc Vector3[vertexLimit];
            Span<Vector3> clipped = stackalloc Vector3[vertexLimit];
            Span<Vector2> projected = stackalloc Vector2[vertexLimit];
            for (int i = start; i < end; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                Vector3 ab = b - a, ac = c - a;
                Vector3 normal = Vector3.Cross(ab, ac);
                float facing = Vector3.Dot(normal, camera - a);
                if (facing == 0f || cull == CullMode.Back && facing < 0f || cull == CullMode.Front && facing > 0f)
                    continue;
                polygon[0] = a;
                polygon[1] = b;
                polygon[2] = c;
                int count = 3;
                foreach (Vector4 plane in localPlanes)
                {
                    int kept = 0;
                    Vector3 previous = polygon[count - 1];
                    float previousSide = PlaneSide(plane, previous);
                    for (int vertex = 0; vertex < count; ++vertex)
                    {
                        Vector3 current = polygon[vertex];
                        float currentSide = PlaneSide(plane, current);
                        if ((previousSide < 0f && currentSide > 0f) || (previousSide > 0f && currentSide < 0f))
                            clipped[kept++] = previous + (current - previous) * (previousSide / (previousSide - currentSide));
                        if (currentSide >= 0f) clipped[kept++] = current;
                        previous = current;
                        previousSide = currentSide;
                    }
                    if (kept < 3)
                    {
                        count = 0;
                        break;
                    }
                    count = kept;
                    Span<Vector3> swap = polygon;
                    polygon = clipped;
                    clipped = swap;
                }
                if (count == 0) continue;
                if (uv == null) return true;
                Vector2 uvA = uv[triangles[i]], uvB = uv[triangles[i + 1]] - uvA, uvC = uv[triangles[i + 2]] - uvA;
                float area = normal.sqrMagnitude;
                if (area <= 0f) return true;
                for (int vertex = 0; vertex < count; ++vertex)
                {
                    Vector3 point = polygon[vertex] - a;
                    float u = Vector3.Dot(Vector3.Cross(point, ac), normal) / area;
                    float v = Vector3.Dot(Vector3.Cross(ab, point), normal) / area;
                    projected[vertex] = alpha.Transform(uvA + u * uvB + v * uvC);
                }
                if (alpha.Mask.Overlaps(projected.Slice(0, count), alpha.Cutoff, alpha.WrapU, alpha.WrapV)) return true;
            }
            return false;
        }

        private static float PlaneSide(Vector4 plane, Vector3 point)
            => plane.x * point.x + plane.y * point.y + plane.z * point.z + plane.w;
    }
}
