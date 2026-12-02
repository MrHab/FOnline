using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Separates the two visual sides of a saved parapet mesh for camera cutaway.</summary>
    public sealed class RoaBridgeParapetVisuals : MonoBehaviour
    {
        public const string Prefix = "BridgeWaterParapets_";
        private MeshRenderer _source;
        private readonly Mesh[] _meshes = new Mesh[2];
        private readonly GameObject[] _parts = new GameObject[2];

        public static bool TrySplit(MeshRenderer source, RoaSectorSurface.Route route)
        {
            if (source == null || route == null || !source.enabled
                || !source.TryGetComponent(out MeshFilter filter)
                || source.GetComponent<RoaBridgeParapetVisuals>() != null) return false;

            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !mesh.isReadable || mesh.subMeshCount != 1) return false;
            var path = route.points?.Length > 1 ? route.points : new[] { route.a, route.b };
            var vertices = mesh.vertices;
            var indices = mesh.GetTriangles(0);
            var lower = new List<int>();
            var upper = new List<int>();
            var frame = source.localToWorldMatrix;
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 midpoint = (vertices[indices[i]] + vertices[indices[i + 1]] + vertices[indices[i + 2]]) / 3f;
                float side = SideOfRoute(frame.MultiplyPoint3x4(midpoint), path);
                if (Mathf.Abs(side) < .0001f) return false;
                var target = side < 0f ? lower : upper;
                target.Add(indices[i]);
                target.Add(indices[i + 1]);
                target.Add(indices[i + 2]);
            }
            if (lower.Count == 0 || upper.Count == 0) return false;

            var visual = source.gameObject.AddComponent<RoaBridgeParapetVisuals>();
            visual._source = source;
            var properties = new MaterialPropertyBlock();
            source.GetPropertyBlock(properties);
            visual.CreatePart(mesh, vertices, lower, 0, "_Left", properties);
            visual.CreatePart(mesh, vertices, upper, 1, "_Right", properties);
            // The original filter and the collider keep the authored combined mesh.
            source.enabled = false;
            return true;
        }

        private static float SideOfRoute(Vector3 point, RoaSectorSurface.Point[] path)
        {
            float closest = float.PositiveInfinity, side = 0f;
            for (int i = 1; i < path.Length; ++i)
            {
                var a = path[i - 1];
                var b = path[i];
                if (a == null || b == null) continue;
                float dx = b.x - a.x, dz = b.z - a.z;
                float lengthSquared = dx * dx + dz * dz;
                if (lengthSquared <= .00001f) continue;
                float px = point.x - a.x, pz = point.z - a.z;
                float fraction = Mathf.Clamp01((px * dx + pz * dz) / lengthSquared);
                float x = px - dx * fraction, z = pz - dz * fraction;
                float distance = x * x + z * z;
                if (distance >= closest) continue;
                closest = distance;
                side = dx * pz - dz * px;
            }
            return side;
        }

        private void CreatePart(Mesh sourceMesh, Vector3[] vertices, List<int> indices,
            int index, string suffix, MaterialPropertyBlock properties)
        {
            string name = _source.name + suffix;
            var mesh = Instantiate(sourceMesh);
            _meshes[index] = mesh;
            mesh.name = name;
            mesh.SetTriangles(indices, 0, false);
            var bounds = new Bounds(vertices[indices[0]], Vector3.zero);
            foreach (int vertex in indices) bounds.Encapsulate(vertices[vertex]);
            mesh.bounds = bounds;

            var part = new GameObject(name) { layer = _source.gameObject.layer };
            _parts[index] = part;
            part.transform.SetParent(_source.transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = _source.sharedMaterials;
            renderer.renderingLayerMask = _source.renderingLayerMask;
            renderer.lightProbeUsage = _source.lightProbeUsage;
            renderer.reflectionProbeUsage = _source.reflectionProbeUsage;
            renderer.probeAnchor = _source.probeAnchor;
            renderer.shadowCastingMode = _source.shadowCastingMode;
            renderer.receiveShadows = _source.receiveShadows;
            renderer.lightmapIndex = _source.lightmapIndex;
            renderer.lightmapScaleOffset = _source.lightmapScaleOffset;
            if (!properties.isEmpty) renderer.SetPropertyBlock(properties);
        }

        private void OnDestroy()
        {
            if (_source != null) _source.enabled = true;
            foreach (GameObject part in _parts)
                if (part != null) Release(part);
            foreach (Mesh mesh in _meshes)
                if (mesh != null) Release(mesh);
        }

        private static void Release(UnityEngine.Object value)
        {
            if (Application.isPlaying) Destroy(value);
            else DestroyImmediate(value);
        }
    }
}
