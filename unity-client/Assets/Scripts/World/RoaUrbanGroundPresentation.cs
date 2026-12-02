using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Owned municipal paving geometry. Imported meshes and authored root scales are never deformed.</summary>
    [DisallowMultipleComponent]
    public sealed class RoaUrbanGroundPresentation : MonoBehaviour
    {
        public const float SampleSpacing = .5f;
        public const float SurfaceLift = .015f;
        [SerializeField] private Vector2 _footprint;
        [NonSerialized] private Mesh _generated;
        public Vector2 Footprint => _footprint;

        public void Configure(Vector2 footprint)
        {
            ValidateFootprint(footprint);
            _footprint = footprint;
        }

        // Called only after the actual sector mesh and the canonical marker poses are ready.
        // The callback samples that mesh, without choosing a bridge or tunnel walking layer.
        public static int ConformCityStreets(Transform root, Func<float, float, float> groundHeight)
        {
            if (root == null || groundHeight == null) throw new ArgumentNullException();
            int count = 0;
            foreach (var street in root.GetComponentsInChildren<RoaUrbanGroundPresentation>(true))
            {
                if (!street.gameObject.activeInHierarchy) continue;
                var filter = street.GetComponent<MeshFilter>();
                if (filter == null) throw new InvalidOperationException("Missing city street MeshFilter: " + street.name);
                Mesh next = CreateFootprintMesh(street.transform, street._footprint, groundHeight);
                next.name = street.name + "_ConformingStreet";
                filter.sharedMesh = next;
                street.ReleaseGenerated(); street._generated = next; count++;
            }
            return count;
        }

        /// <summary>The current sector terrain already renders the road network.
        /// Remove only the obsolete street graphics; plot floors and bank foundations remain.</summary>
        public static int RetireLegacyStreetOverlays(Transform root)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            int changed = 0;
            foreach (var marker in root.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true))
            {
                if (marker.ServerArchetypeId != "roadTile" || !marker.GameplayTags.Contains("city-street")) continue;
                foreach (var renderer in marker.GetComponentsInChildren<Renderer>(true))
                {
                    renderer.enabled = false; RemoveOverlayComponent(renderer); changed++;
                }
                foreach (var filter in marker.GetComponentsInChildren<MeshFilter>(true)) RemoveOverlayComponent(filter);
                foreach (var street in marker.GetComponentsInChildren<RoaUrbanGroundPresentation>(true)) RemoveOverlayComponent(street);
            }
            return changed;
        }

        private static void RemoveOverlayComponent(Component component)
        {
            if (Application.isPlaying) Destroy(component);
            else DestroyImmediate(component);
        }

        private void OnDestroy() { ReleaseGenerated(); }
        private void ReleaseGenerated()
        {
            if (_generated == null) return;
#if UNITY_EDITOR
            if (UnityEditor.AssetDatabase.Contains(_generated)) { _generated = null; return; }
#endif
            if (Application.isPlaying) Destroy(_generated);
            else DestroyImmediate(_generated);
            _generated = null;
        }

        /// <summary>Null sampler creates a source footprint for native bounds; a sampler produces <=.5m cells.</summary>
        public static Mesh CreateFootprintMesh(Transform frame, Vector2 size, Func<float, float, float> groundHeight = null)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            ValidateFootprint(size);
            if ((frame.lossyScale - Vector3.one).sqrMagnitude > 1e-8f)
                throw new InvalidOperationException("Municipal procedural paving requires authored unit scale: " + frame.name);
            int nx = groundHeight == null ? 1 : Mathf.CeilToInt(size.x / SampleSpacing);
            int nz = groundHeight == null ? 1 : Mathf.CeilToInt(size.y / SampleSpacing);
            var vertices = new Vector3[(nx + 1) * (nz + 1)];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[nx * nz * 6];
            for (int z = 0; z <= nz; z++) for (int x = 0; x <= nx; x++)
            {
                int i = z * (nx + 1) + x;
                Vector3 local = new Vector3((float)x / nx * size.x - size.x / 2, 0, (float)z / nz * size.y - size.y / 2);
                if (groundHeight == null) local.y = SurfaceLift;
                else
                {
                    Vector3 world = frame.TransformPoint(local);
                    float height = groundHeight(world.x, world.z);
                    if (float.IsNaN(height) || float.IsInfinity(height)) throw new InvalidOperationException("No actual ground under municipal paving: " + frame.name);
                    world.y = height + SurfaceLift;
                    local = frame.InverseTransformPoint(world);
                }
                vertices[i] = local;
                uv[i] = new Vector2((float)x / nx * size.x / 4, (float)z / nz * size.y / 4);
            }
            int k = 0;
            for (int z = 0; z < nz; z++) for (int x = 0; x < nx; x++)
            {
                int a = z * (nx + 1) + x, b = a + 1, c = a + nx + 1, d = c + 1;
                triangles[k++] = a; triangles[k++] = c; triangles[k++] = b;
                triangles[k++] = b; triangles[k++] = c; triangles[k++] = d;
            }
            var mesh = new Mesh { name = frame.name + "_CanonicalFootprint", vertices = vertices, triangles = triangles, uv = uv };
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
            return mesh;
        }

        private static void ValidateFootprint(Vector2 size)
        {
            if (!(size.x > 0 && size.y > 0) || float.IsInfinity(size.x) || float.IsInfinity(size.y) || size.x > 64 || size.y > 64)
                throw new InvalidOperationException("Missing or invalid authored municipal footprint");
        }

        /// <summary>Prepared once per cover build. Only maintained cores and real road envelopes exclude cover.</summary>
        public sealed class MaintainedMask
        {
            private sealed class Area { public Vector2[] points; public Rect bounds; }
            private struct Segment { public Vector2 a, b; public float radius; }
            private readonly List<Area> _areas = new List<Area>();
            private readonly List<Segment> _roads = new List<Segment>();

            public void AddPolygon(Vector2[] points)
            {
                if (points == null || points.Length < 3) throw new InvalidOperationException("Missing maintained footprint polygon");
                Vector2 min = points[0], max = points[0];
                foreach (Vector2 point in points) { min = Vector2.Min(min, point); max = Vector2.Max(max, point); }
                _areas.Add(new Area { points = points, bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y) });
            }
            public void AddRoad(Vector2 a, Vector2 b, float halfWidth)
            {
                if (!(halfWidth > 0) || float.IsInfinity(halfWidth)) throw new InvalidOperationException("Invalid actual road width");
                _roads.Add(new Segment { a = a, b = b, radius = halfWidth });
            }
            public bool Contains(Vector2 point, float coverRadius)
            {
                float margin = Mathf.Max(0, coverRadius) + .2f;
                foreach (Area area in _areas)
                {
                    if (point.x < area.bounds.xMin - margin || point.x > area.bounds.xMax + margin || point.y < area.bounds.yMin - margin || point.y > area.bounds.yMax + margin) continue;
                    bool inside = false;
                    for (int i = 0, j = area.points.Length - 1; i < area.points.Length; j = i++)
                    {
                        Vector2 a = area.points[i], b = area.points[j];
                        if (DistanceSquared(point, a, b) <= margin * margin) return true;
                        if ((a.y > point.y) != (b.y > point.y) && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
                    }
                    if (inside) return true;
                }
                foreach (Segment road in _roads)
                    if (DistanceSquared(point, road.a, road.b) <= (road.radius + margin) * (road.radius + margin)) return true;
                return false;
            }
            private static float DistanceSquared(Vector2 p, Vector2 a, Vector2 b)
            {
                Vector2 delta = b - a;
                return (p - (a + delta * Mathf.Clamp01(Vector2.Dot(p - a, delta) / Mathf.Max(delta.sqrMagnitude, 1e-12f)))).sqrMagnitude;
            }
        }

        public static MaintainedMask CreateMaintainedMask(LocationDefinition zone, RoaSectorSurface.Profile profile)
        {
            var mask = new MaintainedMask();
            if (profile?.foundations != null) foreach (var support in profile.foundations)
            {
                if (!support.urbanSupport) continue;
                if (support.points == null || support.points.Length < 3) throw new InvalidOperationException("Missing urban support core: " + support.id);
                var points = new Vector2[support.points.Length];
                for (int i = 0; i < points.Length; i++) points[i] = new Vector2(support.points[i].x, support.points[i].z);
                mask.AddPolygon(points);
            }
            if (zone?.Objects != null) foreach (var row in zone.Objects)
            {
                if (row.Model != "roadTile" || row.Tags == null || !(row.Tags.Contains("city-street") || row.Tags.Contains("city-plot") || row.Tags.Contains("bank"))) continue;
                if (row.Position == null || row.Footprint == null) throw new InvalidOperationException("Missing maintained native floor: " + row.Id);
                Vector2 size = new Vector2(row.Footprint.X, row.Footprint.Z); ValidateFootprint(size);
                Vec3 r = row.Rotation, s = row.Scale;
                Matrix4x4 frame = Matrix4x4.TRS(new Vector3(row.Position.X, row.Position.Y, row.Position.Z),
                    r == null ? Quaternion.identity : RoaCoords.AuthoredRotation(r.X, r.Y, r.Z),
                    s == null ? Vector3.one : new Vector3(s.X, s.Y, s.Z));
                Vector3[] corners = { new Vector3(-size.x/2,0,-size.y/2), new Vector3(-size.x/2,0,size.y/2), new Vector3(size.x/2,0,size.y/2), new Vector3(size.x/2,0,-size.y/2) };
                var points = new Vector2[4];
                for (int i = 0; i < 4; i++) { Vector3 p = frame.MultiplyPoint3x4(corners[i]); points[i] = new Vector2(p.x, p.z); }
                mask.AddPolygon(points);
            }
            if (profile?.roads != null) foreach (var road in profile.roads) AddRoute(mask, road);
            if (profile?.bridges != null) foreach (var bridge in profile.bridges) AddRoute(mask, bridge);
            return mask;
        }

        private static void AddRoute(MaintainedMask mask, RoaSectorSurface.Route road)
        {
            if (road.type == "pipeline") return;
            var points = road.points;
            if (points == null || points.Length < 2)
            {
                if (road.a == null || road.b == null) throw new InvalidOperationException("Missing actual road footprint: " + road.id);
                points = new[] { road.a, road.b };
            }
            for (int i = 1; i < points.Length; i++) mask.AddRoad(new Vector2(points[i-1].x, points[i-1].z), new Vector2(points[i].x, points[i].z), road.halfWidth);
        }
    }
}
