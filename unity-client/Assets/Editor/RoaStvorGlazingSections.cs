#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Keep cutaway local to a real opening. A material batch spanning several buildings
    // has an enormous empty AABB and incorrectly fades every window when the player crosses it.
    public static class RoaStvorGlazingSections
    {
        const string Art = "Assets/Art/Kromka/StvorVisualPilot";
        const string GroupName = "GlazingSections";
        public const string GlassShaderName = "Kromka/StvorSoftGlazing";
        static readonly string[] BatchNames = { "Infrastructure Blue_grey_glass", "Infrastructure Glass_sky_reflection" };

        // Call immediately after the Entrance builder's Flush/PersistBuilder(root).
        public static JObject Apply(GameObject root)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Cannot author glazing in Play");
            Need(root != null && root.name == RoaStvorReferenceFinish.RootName
                && root.GetComponentInParent<RoaUnityLocationScene>()?.LocationId == "sluiceCity", "Unexpected visual finish root");
            var batches = root.GetComponentsInChildren<MeshRenderer>(true)
                .Where(r => BatchNames.Contains(r.name) && r.transform.parent == root.transform).ToArray();
            Need(batches.Length == 2, "Expected one glass and one reflection batch");
            var previous = root.transform.Find(GroupName);
            if (previous != null) Object.DestroyImmediate(previous.gameObject);
            var group = new GameObject(GroupName); group.transform.SetParent(root.transform, false);
            var glassMaterial = GlassMaterial();
            var paneBounds = new List<Bounds>();
            var report = new JArray();
            foreach (var batch in batches.OrderBy(b => b.name == BatchNames[0] ? 0 : 1))
            {
                var source = batch.GetComponent<MeshFilter>().sharedMesh;
                Need(source != null && source.isReadable && source.subMeshCount == 1
                    && source.GetTopology(0) == MeshTopology.Triangles, "Unexpected glazing mesh");
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string guid, out long localId), "Glazing source must be persisted first");
                var v = source.vertices; var n = source.normals; var uv = source.uv; var triangles = source.triangles;
                Need(n.Length == v.Length && uv.Length == v.Length && source.colors.Length == 0
                    && source.tangents.Length == 0 && source.bindposes.Length == 0 && source.blendShapeCount == 0,
                    "Glazing vertex layout changed; preserve new channels explicitly before splitting");
                for (int channel = 1; channel < 8; channel++)
                { var extra = new List<Vector4>(); source.GetUVs(channel, extra); Need(extra.Count == 0, "Unexpected extra UV channel"); }
                var parent = Enumerable.Range(0, v.Length).ToArray();
                int Find(int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }
                void Join(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[b] = a; }
                var positions = new Dictionary<(int, int, int), int>();
                for (int i = 0; i < v.Length; i++)
                {
                    var key = (BitConverter.SingleToInt32Bits(v[i].x), BitConverter.SingleToInt32Bits(v[i].y), BitConverter.SingleToInt32Bits(v[i].z));
                    if (positions.TryGetValue(key, out int first)) Join(first, i); else positions.Add(key, i);
                }
                for (int t = 0; t < triangles.Length; t += 3)
                { Join(triangles[t], triangles[t + 1]); Join(triangles[t], triangles[t + 2]); }
                var components = new Dictionary<int, List<int>>();
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    int key = Find(triangles[t]);
                    if (!components.TryGetValue(key, out var list)) components[key] = list = new List<int>();
                    list.Add(t);
                }
                Need(components.Count > 2, "Expected multiple independent openings in the merged glazing");
                int section = 0, copiedIndices = 0;
                var bounds = new JArray();
                foreach (var component in components.Values.OrderBy(c => c[0]))
                {
                    var lookup = new Dictionary<int, int>(); var sourceIndices = new List<int>(); var targetIndices = new List<int>();
                    foreach (int t in component) for (int k = 0; k < 3; k++)
                    {
                        int old = triangles[t + k];
                        if (!lookup.TryGetValue(old, out int index)) { index = sourceIndices.Count; lookup.Add(old, index); sourceIndices.Add(old); }
                        targetIndices.Add(index);
                    }
                    var mesh = new Mesh { name = "GlazingSection_" + source.name + "_" + section };
                    mesh.vertices = sourceIndices.Select(i => v[i]).ToArray();
                    mesh.normals = sourceIndices.Select(i => n[i]).ToArray();
                    mesh.uv = sourceIndices.Select(i => uv[i]).ToArray();
                    mesh.SetTriangles(targetIndices, 0); mesh.RecalculateBounds();
                    Bounds pane = mesh.bounds;
                    bool reflection = batch.name == BatchNames[1];
                    if (reflection)
                    {
                        Need(paneBounds.Count > 0, "Base panes must precede reflection sections");
                        pane = paneBounds.OrderBy(b => (b.center - mesh.bounds.center).sqrMagnitude).First();
                        Need(Vector3.Distance(pane.center, mesh.bounds.center) < .2f, "Reflection has no matching glass opening");
                    }
                    else paneBounds.Add(pane);
                    // UV0 remains authored. UV2 is a new, normalized coordinate field on the derivative only.
                    // A reflection triangle uses its base pane's complete bounds, including the lower door edge.
                    var expectedUV2 = mesh.vertices.Select(p => PaneUV(p, pane)).ToArray();
                    mesh.uv2 = expectedUV2;
                    Need(ValidPaneUV(mesh), "Normalized pane UV2 is invalid");
                    // No winding fixes or normal regeneration: the original triangles already face outside.
                    var mv = mesh.vertices; var mn = mesh.normals; var mu = mesh.uv;
                    int cursor = 0;
                    foreach (int t in component) for (int k = 0; k < 3; k++)
                    {
                        int old = triangles[t + k], next = targetIndices[cursor++];
                        Need(mv[next].Equals(v[old]) && mn[next].Equals(n[old]) && mu[next].Equals(uv[old]), "A glazing triangle changed");
                    }
                    Need(ValidNormals(mesh), "Glazing winding and normals disagree");
                    Need(Mathf.Max(mesh.bounds.size.x, mesh.bounds.size.y, mesh.bounds.size.z) < 3.2f,
                        "Section is larger than an individual window or door; audit connectivity");
                    string path = Art + "/GlazingSection_" + guid + "_" + section.ToString("D2") + ".asset";
                    var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    if (saved == null) { AssetDatabase.CreateAsset(mesh, path); saved = mesh; }
                    else { EditorUtility.CopySerialized(mesh, saved); Object.DestroyImmediate(mesh); EditorUtility.SetDirty(saved); }
                    AssetDatabase.SaveAssetIfDirty(saved);
                    Need(saved.uv2.SequenceEqual(expectedUV2) && ValidPaneUV(saved), "Persisted pane UV2 changed");
                    var go = new GameObject(saved.name); go.transform.SetParent(group.transform, false);
                    go.transform.localPosition = batch.transform.localPosition;
                    go.transform.localRotation = batch.transform.localRotation;
                    go.transform.localScale = batch.transform.localScale;
                    go.AddComponent<MeshFilter>().sharedMesh = saved;
                    // Both layers evaluate the same continuous field. The old triangle silhouette therefore
                    // cannot make a hard colour boundary, while its exact geometry is retained for audit.
                    var renderer = go.AddComponent<MeshRenderer>(); renderer.sharedMaterial = glassMaterial;
                    renderer.shadowCastingMode = batch.shadowCastingMode; renderer.receiveShadows = batch.receiveShadows;
                    renderer.lightProbeUsage = batch.lightProbeUsage; renderer.reflectionProbeUsage = batch.reflectionProbeUsage;
                    renderer.renderingLayerMask = batch.renderingLayerMask;
                    bounds.Add(new JObject { ["name"] = renderer.name, ["center"] = V(renderer.bounds.center), ["size"] = V(renderer.bounds.size),
                        ["shader"] = glassMaterial.shader.name, ["normalizedPaneUV2"] = true });
                    copiedIndices += targetIndices.Count; section++;
                }
                Need(copiedIndices == triangles.Length, "Some glazing triangles were lost");
                Need(source.vertices.SequenceEqual(v) && source.normals.SequenceEqual(n) && source.triangles.SequenceEqual(triangles)
                    && source.uv.SequenceEqual(uv), "Original merged mesh changed");
                batch.enabled = false; EditorUtility.SetDirty(batch);
                report.Add(new JObject { ["batch"] = batch.name, ["sourceGuid"] = guid, ["sourceLocalId"] = localId,
                    ["originalWorldBounds"] = new JObject { ["center"] = V(batch.bounds.center), ["size"] = V(batch.bounds.size) },
                    ["sectionCount"] = section, ["indicesPreserved"] = copiedIndices, ["sections"] = bounds });
            }
            return new JObject { ["status"] = "AUTHORED_REQUIRES_RUNTIME_CHECK", ["batches"] = report,
                ["cutawayExemptionAdded"] = false, ["collidersAdded"] = false, ["sourceTrianglesAndNormalsPreserved"] = true,
                ["sourceUV0Preserved"] = true, ["derivativeUV2Added"] = true, ["shader"] = glassMaterial.shader.name };
        }

        // Call after >=0.6 s of settled camera/player pose, before the runtime screenshot.
        // This records actual active materials, not just authored mesh geometry.
        public static JObject InspectRuntime(GameObject finishRoot, Camera camera, Vector3 feet)
        {
            Need(Application.isPlaying && finishRoot != null && camera != null, "Runtime inspection requires the live client");
            var group = finishRoot.transform.Find(GroupName); Need(group != null, "Split glazing is absent in runtime");
            var rows = new JArray(); int clear = 0, opaqueClear = 0;
            foreach (var renderer in group.GetComponentsInChildren<MeshRenderer>(true))
            {
                bool predicted = RoaRoofCutaway.CameraOccludesPlayer(renderer.bounds, feet + Vector3.up * 1.12f, camera.transform.position);
                var m = renderer.sharedMaterial; float alpha = m != null && m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").a : 1;
                bool active = renderer.enabled && renderer.gameObject.activeInHierarchy;
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                Need(active && ValidNormals(mesh), "Glazing renderer is inactive or has invalid normals");
                Need(ValidPaneUV(mesh), "Runtime normalized pane UV2 is missing or invalid");
                Need(m != null && m.shader != null && m.shader.isSupported, "Runtime glazing shader is missing or unsupported");
                if (!predicted && alpha >= .99f) Need(m.shader.name == GlassShaderName, "Unoccluded glass is not using the approved gradient shader");
                if (!predicted) { clear++; if (alpha >= .99f) opaqueClear++; }
                rows.Add(new JObject { ["name"] = renderer.name, ["enabled"] = active, ["worldCenter"] = V(renderer.bounds.center),
                    ["worldSize"] = V(renderer.bounds.size), ["cameraBodyOcclusion"] = predicted,
                    ["material"] = m != null ? m.name : "missing", ["shader"] = m != null ? m.shader.name : "missing", ["alpha"] = alpha,
                    ["shaderSupported"] = m.shader.isSupported, ["normalizedPaneUV2"] = true });
            }
            return new JObject { ["camera"] = V(camera.transform.position), ["playerFeet"] = V(feet), ["sections"] = rows,
                ["unoccludedSections"] = clear, ["opaqueUnoccludedSections"] = opaqueClear,
                ["status"] = clear > 0 && clear == opaqueClear ? "PASS" : "FAIL_UNOCCLUDED_GLAZING_FADED" };
        }
        // Material-only refresh for narrow iterations: no mesh, UV, hierarchy or collider work.
        public static Material RefreshMaterial()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Cannot author glazing material in Play");
            return GlassMaterial();
        }
        static Material GlassMaterial()
        {
            var shader = Shader.Find(GlassShaderName);
            Need(shader != null && shader.isSupported, "Soft glazing shader unavailable");
            Need(!ShaderUtil.ShaderHasError(shader), "Soft glazing shader has compilation errors");
            const string path = Art + "/Finish_SoftGlazing.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null) { material = new Material(shader); AssetDatabase.CreateAsset(material, path); }
            material.shader = shader; material.name = "Stvor soft reflected glass";
            material.SetColor("_BaseColor", new Color(.17f, .25f, .27f, 1));
            material.SetColor("_SkyTint", new Color(.50f, .58f, .60f, 1));
            material.SetFloat("_Metallic", .12f); material.SetFloat("_Smoothness", .66f);
            material.SetFloat("_ReflectionStrength", .82f); material.enableInstancing = true;
            EditorUtility.SetDirty(material); AssetDatabase.SaveAssetIfDirty(material); return material;
        }
        static Vector2 PaneUV(Vector3 p, Bounds bounds)
        {
            bool alongX = bounds.size.x >= bounds.size.z;
            return new Vector2((alongX ? p.x - bounds.min.x : p.z - bounds.min.z)
                / Mathf.Max(.0001f, alongX ? bounds.size.x : bounds.size.z),
                (p.y - bounds.min.y) / Mathf.Max(.0001f, bounds.size.y));
        }
        static bool ValidPaneUV(Mesh mesh)
        {
            var uv = mesh.uv2;
            return uv.Length == mesh.vertexCount && uv.All(p => !float.IsNaN(p.x) && !float.IsNaN(p.y)
                && p.x >= -.001f && p.x <= 1.001f && p.y >= -.001f && p.y <= 1.001f);
        }
        static bool ValidNormals(Mesh mesh)
        {
            var v = mesh.vertices; var n = mesh.normals; var t = mesh.triangles;
            if (n.Length != v.Length) return false;
            for (int i = 0; i < t.Length; i += 3)
            {
                var cross = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).normalized;
                for (int k = 0; k < 3; k++) if (Vector3.Dot(cross, n[t[i + k]].normalized) < .999f) return false;
            }
            return true;
        }
        static JObject V(Vector3 p) => new JObject { ["x"] = p.x, ["y"] = p.y, ["z"] = p.z };
        static void Need(bool pass, string message) { if (!pass) throw new InvalidOperationException("Stvor glazing: " + message); }
    }
}
#endif
