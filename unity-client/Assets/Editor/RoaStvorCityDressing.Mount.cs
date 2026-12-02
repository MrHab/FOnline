#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorCityDressing
    {
        static JObject VerifyMount(DressingBuild build, GameObject root, GameObject native, JObject spec)
        {
            string hostId = spec.Value<string>("hostId");
            var host = build.instances.TryGetValue(hostId, out var proposed) ? proposed : build.location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).SingleOrDefault(m => m.StableObjectId == hostId)?.gameObject;
            Need(host != null, "Explicit mounting host does not exist: " + hostId);
            var vertices = RenderedVertices(native);
            float minY = root.transform.position.y + (spec.Value<float?>("mountContactMinY") ?? 0), maxY = root.transform.position.y + (spec.Value<float?>("mountContactMaxY") ?? vertices.Max(v => v.y) - root.transform.position.y);
            var band = vertices.Where(v => v.y >= minY - .001f && v.y <= maxY + .001f).ToArray();
            Need(band.Length > 0, "No actual native backface vertices in explicit mountContactMinY/MaxY band");
            var directions = new List<(string face, Vector3 normal)>();
            if (spec["mountNormal"] != null)
            {
                var token = spec["mountNormal"]; Vector3 normal;
                if (token.Type == JTokenType.String)
                {
                    string text = token.Value<string>().ToUpperInvariant();
                    normal = text == "+Z" ? Vector3.forward : text == "-Z" ? Vector3.back : text == "+X" ? Vector3.right : text == "-X" ? Vector3.left : throw new InvalidOperationException("mountNormal must be +X/-X/+Z/-Z");
                }
                else normal = new Vector3(token.Value<float>("x"), 0, token.Value<float>("z")).normalized;
                Need(normal.sqrMagnitude > .99f, "Mount normal is not a horizontal unit direction");
                directions.Add((spec.Value<string>("mountBackFace") ?? "explicit-world-normal", normal));
            }
            else
            {
                foreach (var face in new[] { "z-", "z+", "x-", "x+" })
                {
                    if (spec["mountBackFace"] != null && spec.Value<string>("mountBackFace") != face) continue;
                    Vector3 towardHost = face == "z-" ? Vector3.back : face == "z+" ? Vector3.forward : face == "x-" ? Vector3.left : Vector3.right;
                    directions.Add((face, -(root.transform.rotation * towardHost)));
                }
            }
            Need(directions.Count > 0, "mountBackFace must be z-/z+/x-/x+");
            var candidates = new List<JObject>();
            foreach (var direction in directions)
            {
                float extreme = band.Min(v => Vector3.Dot(v, direction.normal));
                var samples = band.Where(v => Vector3.Dot(v, direction.normal) <= extreme + .012f)
                    .GroupBy(v => Mathf.RoundToInt(v.x * 1000) + ":" + Mathf.RoundToInt(v.y * 1000) + ":" + Mathf.RoundToInt(v.z * 1000)).Select(g => g.First()).ToArray();
                var tangent = Vector3.Cross(Vector3.up, direction.normal); var contacts = new JArray();
                int misses = 0, penetrations = 0; float minimumGap = float.PositiveInfinity, maximumGap = 0;
                var contacting = new List<Vector3>();
                foreach (var p in samples)
                {
                    bool hit = HorizontalHostHit(host, p, -direction.normal, .5f, out float gap, out Vector3 hitPoint);
                    bool behind = HorizontalHostHit(host, p + direction.normal * .001f, direction.normal, .025f, out float penetration, out _);
                    var contact = new JObject { ["nativeBackVertex"] = V(p), ["hit"] = hit, ["penetratesHost"] = behind };
                    if (hit) { minimumGap = Mathf.Min(minimumGap, gap); maximumGap = Mathf.Max(maximumGap, gap); contact["gap"] = gap; contact["actualHostPoint"] = V(hitPoint); contacting.Add(p); } else misses++;
                    if (behind) { penetrations++; contact["hostSurfaceAhead"] = penetration; }
                    contacts.Add(contact);
                }
                var columns = new List<float>();
                foreach (float offset in contacting.Select(v => Vector3.Dot(v, tangent)).OrderBy(x => x)) if (columns.Count == 0 || offset - columns[columns.Count - 1] > .18f) columns.Add(offset);
                float verticalSpan = contacting.Count == 0 ? 0 : contacting.Max(v => v.y) - contacting.Min(v => v.y);
                int requiredColumns = spec.Value<int?>("mountMinimumColumns") ?? (spec.Value<string>("prefab").Contains("Pipes_Valves") ? 3 : 2);
                float requiredVerticalSpan = spec.Value<float?>("mountMinimumVerticalSpan") ?? .3f;
                bool valid = samples.Length >= 3 && misses == 0 && penetrations == 0 && maximumGap <= .0201f && columns.Count >= requiredColumns && verticalSpan >= requiredVerticalSpan;
                string failure = valid ? null : "Face " + direction.face + ": " + misses + " missing horizontal rays, " + penetrations + " native back vertices inside host, max gap " + maximumGap.ToString("0.####") + "m, " + columns.Count + "/" + requiredColumns + " distinct native columns, vertical contact span " + verticalSpan.ToString("0.###") + "m";
                candidates.Add(new JObject { ["face"] = direction.face, ["normalFromHost"] = V(direction.normal), ["valid"] = valid, ["failure"] = failure, ["sampleCount"] = samples.Length, ["missingHorizontalRays"] = misses, ["penetratingBackfaceSamples"] = penetrations, ["minimumGap"] = float.IsPositiveInfinity(minimumGap) ? null : (JToken)minimumGap, ["maximumGap"] = maximumGap, ["distinctNativeColumns"] = columns.Count, ["requiredNativeColumns"] = requiredColumns, ["verticalContactSpan"] = verticalSpan, ["requiredVerticalContactSpan"] = requiredVerticalSpan, ["suggestedTranslationTowardsHost"] = misses == 0 && penetrations == 0 ? V(-direction.normal * Mathf.Max(0, (minimumGap + maximumGap) / 2 - .005f)) : null, ["contacts"] = contacts });
            }
            var best = candidates.OrderByDescending(c => c.Value<bool>("valid")).ThenBy(c => c.Value<int>("missingHorizontalRays")).ThenBy(c => c.Value<int>("penetratingBackfaceSamples")).ThenBy(c => c.Value<float>("maximumGap")).First();
            return new JObject { ["hostId"] = hostId, ["type"] = "ground-supported-native-equipment-backface-to-actual-host-triangles", ["valid"] = best.Value<bool>("valid"), ["failure"] = best["failure"]?.DeepClone(), ["contactMinimumY"] = minY, ["contactMaximumY"] = maxY, ["maximumAllowedGap"] = .02, ["bestFace"] = best.DeepClone(), ["faces"] = new JArray(candidates), ["hostClearanceExemptOnlyForThisHost"] = true, ["coordinatesSnapped"] = false };
        }

        static bool HorizontalHostHit(GameObject host, Vector3 origin, Vector3 direction, float maximumDistance, out float distance, out Vector3 point)
        {
            distance = float.PositiveInfinity; point = Vector3.zero;
            foreach (var r in host.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy && r.name != FoundationName))
            {
                var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                var vertices = f.sharedMesh.vertices; var indices = f.sharedMesh.triangles;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector3 a = f.transform.TransformPoint(vertices[indices[i]]), b = f.transform.TransformPoint(vertices[indices[i + 1]]), c = f.transform.TransformPoint(vertices[indices[i + 2]]);
                    var ab = b - a; var ac = c - a; var cross = Vector3.Cross(direction, ac); float determinant = Vector3.Dot(ab, cross);
                    if (Mathf.Abs(determinant) < 1e-8f) continue;
                    float inverse = 1 / determinant; var delta = origin - a; float u = Vector3.Dot(delta, cross) * inverse;
                    if (u < -.00001f || u > 1.00001f) continue;
                    var q = Vector3.Cross(delta, ab); float v = Vector3.Dot(direction, q) * inverse;
                    if (v < -.00001f || u + v > 1.00001f) continue;
                    float t = Vector3.Dot(ac, q) * inverse;
                    if (t < -.0001f || t > maximumDistance || t >= distance) continue;
                    distance = Mathf.Max(0, t); point = origin + direction * distance;
                }
            }
            return !float.IsPositiveInfinity(distance);
        }
    }
}
#endif
