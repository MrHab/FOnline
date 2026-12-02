#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorCityDressing
    {
        static JObject NativeBearingSupport(GameObject parent, GameObject root, GameObject native, bool applyLift, bool walkFloorOnly = false)
        {
            var soles = BottomTriangles(native); Need(soles.Count > 0, "Native child has no measurable actual sole triangles");
            var tops = new List<Vector3[]>();
            foreach (var r in parent.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy && r.name != FoundationName
                && (!walkFloorOnly || r.GetComponent<RealmOfAshes.World.RoaAuthoredWalkFloor>() != null)))
            {
                var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                var vertices = f.sharedMesh.vertices; var indices = f.sharedMesh.triangles;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var p = new[] { f.transform.TransformPoint(vertices[indices[i]]), f.transform.TransformPoint(vertices[indices[i + 1]]), f.transform.TransformPoint(vertices[indices[i + 2]]) };
                    if (Vector3.Cross(p[1] - p[0], p[2] - p[0]).normalized.y >= .95f) tops.Add(p);
                }
            }
            var candidates = new List<(Vector3 onHost, float lift)>();
            foreach (var sole in soles) foreach (var top in tops)
            {
                var a = sole.Select(v => new Vector2(v.x, v.z)).ToArray(); var b = top.Select(v => new Vector2(v.x, v.z)).ToArray();
                if (!Near(PolygonBounds(a), PolygonBounds(b), .0001f)) continue;
                var overlap = IntersectConvex(a, b); if (overlap.Count < 3 || PolygonArea(overlap) < 1e-8f) continue;
                foreach (var q in overlap)
                {
                    float hostHeight = PlaneHeight(top, q.x, q.y), childHeight = PlaneHeight(sole, q.x, q.y);
                    candidates.Add((new Vector3(q.x, hostHeight, q.y), hostHeight - childHeight));
                }
            }
            Need(candidates.Count >= 3, "No nonzero actual native sole/top-face overlap on explicit support " + parent.name);
            float seatLift = candidates.Max(c => c.lift);
            if (applyLift) root.transform.position += Vector3.up * seatLift;
            else Need(Mathf.Abs(seatLift) <= .003f, "Saved native load is above or penetrates the actual bearing surface: " + parent.name + " by " + seatLift.ToString("0.####") + "m");
            var contacts = candidates.Where(c => c.lift >= seatLift - .005f).ToArray();
            var hull = ConvexHull(contacts.Select(c => c.onHost));
            Need(hull.Length >= 3 && PolygonArea(hull) > .0001f, "Actual supporting contacts are collinear or only touch one uneven lid edge: " + parent.name);
            Vector3 centre = NativeMassCentre(native, out string centreSource);
            Need(Contains(hull, new Vector2(centre.x, centre.z)), "Actual support contact hull does not contain the native load centre of mass: " + parent.name);
            var unique = contacts.GroupBy(c => Mathf.RoundToInt(c.onHost.x * 1000) + ":" + Mathf.RoundToInt(c.onHost.z * 1000)).Select(g => g.First()).ToArray();
            Need(unique.Length >= 3, "Fewer than three noncollinear actual native support contacts");
            return new JObject { ["type"] = "explicit-native-bearing-contact", ["supportHeight"] = RenderedVertices(native).Min(v => v.y), ["actualBearingPointCount"] = unique.Length, ["actualContactHullXZ"] = PolygonJson(hull), ["contactHullArea"] = PolygonArea(hull), ["centreOfMass"] = V(centre), ["centreOfMassSource"] = centreSource, ["centreOfMassInsideActualContactHull"] = true, ["nativeRootRemainsRigid"] = true, ["maximumBearingGap"] = contacts.Max(c => seatLift - c.lift), ["nativeLiftApplied"] = applyLift ? seatLift : 0, ["actualBearingContacts"] = new JArray(unique.Select(c => new JObject { ["onHostMesh"] = V(c.onHost), ["gap"] = seatLift - c.lift })) };
        }

        static Vector3 NativeMassCentre(GameObject native, out string source)
        {
            var body = native.GetComponentInChildren<Rigidbody>();
            if (body != null) { source = "authored-native-Rigidbody-worldCenterOfMass"; return body.worldCenterOfMass; }
            var bounds = BoundsOf(RenderedVertices(native)); var origin = bounds.center;
            double volume = 0, x = 0, y = 0, z = 0;
            foreach (var r in native.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy))
            {
                var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                var vertices = f.sharedMesh.vertices; var indices = f.sharedMesh.triangles;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = f.transform.TransformPoint(vertices[indices[i]]) - origin; var b = f.transform.TransformPoint(vertices[indices[i + 1]]) - origin; var c = f.transform.TransformPoint(vertices[indices[i + 2]]) - origin;
                    double v = Vector3.Dot(a, Vector3.Cross(b, c)) / 6d; var centre = (a + b + c) / 4;
                    volume += v; x += centre.x * v; y += centre.y * v; z += centre.z * v;
                }
            }
            if (Math.Abs(volume) > .000001)
            {
                var result = origin + new Vector3((float)(x / volume), (float)(y / volume), (float)(z / volume));
                if (bounds.Contains(result)) { source = "uniform-density-native-mesh-signed-volume-estimate"; return result; }
            }
            source = "rendered-bounds-centre-proxy-no-authored-mass-properties"; return bounds.center;
        }
        static float PolygonArea(IReadOnlyList<Vector2> points)
        {
            double area = 0; for (int i = 0; i < points.Count; i++) { var a = points[i]; var b = points[(i + 1) % points.Count]; area += (double)a.x * b.y - (double)b.x * a.y; } return (float)Math.Abs(area / 2);
        }
        static List<Vector2> IntersectConvex(IReadOnlyList<Vector2> a, IReadOnlyList<Vector2> b)
        {
            var output = a.ToList(); double signed = 0; for (int i = 0; i < b.Count; i++) signed += (double)b[i].x * b[(i + 1) % b.Count].y - (double)b[(i + 1) % b.Count].x * b[i].y;
            float sign = Math.Sign(signed);
            for (int edge = 0; edge < b.Count && output.Count > 0; edge++)
            {
                Vector2 start = b[edge], end = b[(edge + 1) % b.Count];
                var input = output; output = new List<Vector2>(); Vector2 previous = input[input.Count - 1]; float pd = sign * Cross(start, end, previous);
                foreach (var current in input)
                {
                    float cd = sign * Cross(start, end, current);
                    if ((pd >= 0) != (cd >= 0)) output.Add(Vector2.LerpUnclamped(previous, current, pd / (pd - cd)));
                    if (cd >= 0) output.Add(current); previous = current; pd = cd;
                }
            }
            return output;
        }
    }
}
#endif
