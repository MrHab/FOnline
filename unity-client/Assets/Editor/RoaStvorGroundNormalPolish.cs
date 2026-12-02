#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Presentation-only derivative. Never regrades terrain or replaces a collision mesh.
    public static class RoaStvorGroundNormalPolish
    {
        const string SourcePath = "Assets/Art/Kromka/StvorStreetProfiles/Geometry.asset";
        const string SourceGuid = "5eaaeb2d470c350439949399fdcfdf40";
        const long SourceLocalId = -7643491988249754887L;
        const string Art = "Assets/Art/Kromka/StvorVisualPilot";
        const string DerivedPath = Art + "/GroundNormals_" + SourceGuid + "_n7643491988249754887.asset";
        const float MaxAngle = 30f;

        // Caller owns scene saving and visual acceptance; this method only marks its target dirty.
        public static JObject Apply(RoaUnityLocationScene location)
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before polishing ground normals");
            Require(location != null && location.LocationId == "sluiceCity", "Only sluiceCity is allowed");
            var ground = location.GroundRenderer;
            Require(ground != null && ground.name == "Ground_EDITABLE", "Expected Ground_EDITABLE renderer");
            var filter = ground.GetComponent<MeshFilter>();
            Require(filter != null && filter.sharedMesh != null, "Ground mesh missing");
            Require(AssetDatabase.AssetPathToGUID(SourcePath) == SourceGuid, "Source ground GUID changed; re-audit first");
            var source = AssetDatabase.LoadAllAssetsAtPath(SourcePath).OfType<Mesh>().SingleOrDefault(m =>
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string guid, out long localId)
                && guid == SourceGuid && localId == SourceLocalId);
            Require(source != null && source.name == "Engineered_0" && source.isReadable, "Expected readable Engineered_0 source");
            Require(source.blendShapeCount == 0 && source.bindposes.Length == 0 && source.boneWeights.Length == 0,
                "Animated ground is outside this helper's scope");
            var saved = AssetDatabase.LoadAssetAtPath<Mesh>(DerivedPath);
            Require(filter.sharedMesh == source || (saved != null && filter.sharedMesh == saved),
                "Ground uses another mesh; preserve it and re-audit first");
            Require(!File.Exists(DerivedPath) || saved != null, "Derived path belongs to a non-mesh asset");
            var colliders = location.GetComponentsInChildren<MeshCollider>(true);
            var colliderSources = colliders.Select(c => c.sharedMesh).ToArray();
            var groundColliders = ground.GetComponents<MeshCollider>();
            Require(groundColliders.Length > 0 && groundColliders.All(c => c.sharedMesh == source),
                "Ground collider must retain the authored Engineered_0 source");
            string sourceFileBefore = FileHash(SourcePath), sourceMetaBefore = FileHash(SourcePath + ".meta");
            string geometryBefore = GeometryHash(source), originalNormals = NormalHash(source.normals);
            if (saved != null) Require(GeometryHash(saved) == geometryBefore,
                "Existing derivative has different geometry; do not overwrite it automatically");

            Mesh candidate = Object.Instantiate(source);
            try
            {
                candidate.name = "StvorGroundNormals_" + SourceGuid + "_Engineered_0";
                var vertices = source.vertices;
                var normals = source.normals;
                Require(normals.Length == vertices.Length, "Source normals are incomplete");
                var result = (Vector3[])normals.Clone();
                var groups = new Dictionary<(int, int, int), List<int>>();
                var weights = new double[vertices.Length];
                for (int s = 0; s < source.subMeshCount; s++)
                {
                    Require(source.GetTopology(s) == MeshTopology.Triangles, "Only triangle terrain is supported");
                    var indices = source.GetIndices(s);
                    for (int t = 0; t < indices.Length; t += 3)
                    {
                        int a = indices[t], b = indices[t + 1], c = indices[t + 2];
                        double area = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]).magnitude;
                        weights[a] += area; weights[b] += area; weights[c] += area;
                    }
                }
                for (int i = 0; i < vertices.Length; i++)
                {
                    var p = vertices[i];
                    var key = (BitConverter.SingleToInt32Bits(p.x), BitConverter.SingleToInt32Bits(p.y), BitConverter.SingleToInt32Bits(p.z));
                    if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<int>(4);
                    list.Add(i);
                }
                float cosine = Mathf.Cos(MaxAngle * Mathf.Deg2Rad);
                int smoothedGroups = 0, hardGroups = 0, changedVertices = 0;
                float largestChange = 0;
                foreach (var group in groups.Values)
                {
                    if (group.Count < 2) continue;
                    bool smooth = true, differs = false;
                    for (int a = 0; a < group.Count && smooth; a++)
                    {
                        var na = normals[group[a]];
                        if (!Finite(na) || na.sqrMagnitude < .99f) { smooth = false; break; }
                        for (int b = a + 1; b < group.Count; b++)
                        {
                            var nb = normals[group[b]];
                            differs |= !na.Equals(nb);
                            if (!Finite(nb) || nb.sqrMagnitude < .99f || Vector3.Dot(na.normalized, nb.normalized) < cosine)
                            { smooth = false; break; }
                        }
                    }
                    // No transitive clustering: a group containing a genuine >30 degree edge is untouched.
                    if (!smooth) { hardGroups++; continue; }
                    if (!differs) continue;
                    double x = 0, y = 0, z = 0, total = 0;
                    foreach (int i in group)
                    {
                        var n = normals[i].normalized; double w = weights[i];
                        x += n.x * w; y += n.y * w; z += n.z * w; total += w;
                    }
                    if (total <= 0) continue;
                    var mean = new Vector3((float)(x / total), (float)(y / total), (float)(z / total)).normalized;
                    Require(Finite(mean) && mean.sqrMagnitude > .99f, "Invalid smooth normal");
                    foreach (int i in group)
                    {
                        float angle = Vector3.Angle(normals[i], mean);
                        Require(angle <= MaxAngle + .001f, "Smoothing exceeded the normal angle limit");
                        largestChange = Mathf.Max(largestChange, angle);
                        if (!normals[i].Equals(mean)) changedVertices++;
                        result[i] = mean;
                    }
                    smoothedGroups++;
                }
                candidate.normals = result;
                Require(GeometryHash(candidate) == geometryBefore,
                    "Normal polish changed positions, indices, UVs, colors, tangents, layout or bounds");
                string resultNormals = NormalHash(result);
                bool assetWritten = saved == null || NormalHash(saved.normals) != resultNormals;
                if (saved == null)
                {
                    Require(AssetDatabase.IsValidFolder(Art), "Visual pilot art folder must exist first");
                    AssetDatabase.CreateAsset(candidate, DerivedPath);
                    saved = candidate; candidate = null;
                }
                else if (assetWritten)
                {
                    EditorUtility.CopySerialized(candidate, saved);
                    EditorUtility.SetDirty(saved);
                }
                if (assetWritten) AssetDatabase.SaveAssetIfDirty(saved);
                Require(GeometryHash(saved) == geometryBefore && NormalHash(saved.normals) == resultNormals,
                    "Persisted derivative differs from validated mesh");
                Require(GeometryHash(source) == geometryBefore && NormalHash(source.normals) == originalNormals
                    && FileHash(SourcePath) == sourceFileBefore && FileHash(SourcePath + ".meta") == sourceMetaBefore,
                    "Source mesh or asset changed unexpectedly");
                bool rebound = filter.sharedMesh != saved;
                if (rebound)
                {
                    Undo.RecordObject(filter, "Polish Stvor ground render normals");
                    filter.sharedMesh = saved;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                    EditorUtility.SetDirty(filter);
                    EditorSceneManager.MarkSceneDirty(location.gameObject.scene);
                }
                for (int i = 0; i < colliders.Length; i++)
                    Require(colliders[i].sharedMesh == colliderSources[i], "A collider source changed unexpectedly");
                return new JObject
                {
                    ["sourceGuid"] = SourceGuid, ["sourceLocalId"] = SourceLocalId, ["sourceAssetSHA256"] = sourceFileBefore,
                    ["derivedAsset"] = DerivedPath, ["maxAngleDegrees"] = MaxAngle,
                    ["vertices"] = source.vertexCount, ["smoothedPositionGroups"] = smoothedGroups,
                    ["hardPositionGroupsPreserved"] = hardGroups, ["changedNormals"] = changedVertices,
                    ["largestNormalChangeDegrees"] = largestChange, ["geometrySHA256"] = geometryBefore,
                    ["originalNormalsSHA256"] = originalNormals, ["derivedNormalsSHA256"] = resultNormals,
                    ["sourceUnchanged"] = true, ["geometryChannelsPreserved"] = true,
                    ["colliderSourcesUnchanged"] = true, ["assetWritten"] = assetWritten, ["rendererRebound"] = rebound
                };
            }
            finally { if (candidate != null) Object.DestroyImmediate(candidate); }
        }

        // Read-only authentication for consumers of the accepted render-only derivative.
        internal static JObject VerifySavedDerivative(Mesh visible, Mesh collision)
        {
            Require(visible != null && collision != null && visible != collision, "Expected distinct render and collision meshes");
            Require(AssetDatabase.GetAssetPath(visible) == DerivedPath && AssetDatabase.LoadAssetAtPath<Mesh>(DerivedPath) == visible,
                "Render mesh is not the scoped saved normal derivative");
            Require(AssetDatabase.GetAssetPath(collision) == SourcePath
                && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(collision, out string guid, out long localId)
                && guid == SourceGuid && localId == SourceLocalId && collision.name == "Engineered_0",
                "Collision is not the unchanged authored ground source");
            Require(EditorUtility.IsPersistent(visible) && EditorUtility.IsPersistent(collision)
                && !EditorUtility.IsDirty(visible) && !EditorUtility.IsDirty(collision), "Dirty/nonpersistent ground input");
            Require(visible.blendShapeCount == 0 && collision.blendShapeCount == 0
                && visible.bindposes.Length == 0 && collision.bindposes.Length == 0
                && visible.boneWeights.Length == 0 && collision.boneWeights.Length == 0, "Animated derivative is unsupported");
            string geometry = GeometryHash(collision);
            Require(GeometryHash(visible) == geometry, "Derivative changed geometry or another vertex channel");
            var a = collision.normals; var b = visible.normals;
            Require(a.Length == collision.vertexCount && b.Length == a.Length, "Incomplete derivative normals");
            float largest = 0; int unchanged = 0;
            for (int i = 0; i < a.Length; i++)
            {
                // Apply deliberately retains degenerate/hard source normals. An exact
                // byte-preserved source value is authenticated by the full source replay.
                if (BitConverter.SingleToInt32Bits(a[i].x) == BitConverter.SingleToInt32Bits(b[i].x)
                    && BitConverter.SingleToInt32Bits(a[i].y) == BitConverter.SingleToInt32Bits(b[i].y)
                    && BitConverter.SingleToInt32Bits(a[i].z) == BitConverter.SingleToInt32Bits(b[i].z))
                { unchanged++; continue; }
                Require(Finite(a[i]) && Finite(b[i]) && Mathf.Abs(b[i].sqrMagnitude - 1) < .002f,
                    "Invalid derivative normal at vertex " + i);
                float angle = Vector3.Angle(a[i], b[i]); largest = Mathf.Max(largest, angle);
                Require(angle <= MaxAngle + .001f, "Derivative normal exceeded accepted angle");
            }
            return new JObject { ["sourceGuid"] = SourceGuid, ["sourceLocalId"] = SourceLocalId,
                ["derivedAsset"] = DerivedPath, ["geometrySHA256"] = geometry,
                ["largestNormalChangeDegrees"] = largest, ["exactUnchangedNormals"] = unchanged,
                ["collisionSourceUnchanged"] = true,
                ["exactGeometryChannelsExceptNormals"] = true };
        }

        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Stvor ground normal polish: " + message); }
        static bool Finite(Vector3 v) => !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z)
            && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
        static string FileHash(string path)
        { using (var sha = SHA256.Create()) using (var stream = File.OpenRead(path)) return Hex(sha.ComputeHash(stream)); }
        static string Hex(byte[] hash) => BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        static string NormalHash(Vector3[] normals) => Hash(w => { w.Write(normals.Length); foreach (var n in normals) Write(w, n); });
        static string Hash(Action<BinaryWriter> write)
        {
            using (var bytes = new MemoryStream()) using (var writer = new BinaryWriter(bytes))
            using (var sha = SHA256.Create()) { write(writer); writer.Flush(); bytes.Position = 0; return Hex(sha.ComputeHash(bytes)); }
        }
        static void Write(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        static void Write(BinaryWriter w, Vector4 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); w.Write(v.w); }
        static void Write(BinaryWriter w, Bounds b) { Write(w, b.center); Write(w, b.extents); }

        // Excludes only normal values. Exact float bytes, channel layout and every submesh are retained.
        static string GeometryHash(Mesh mesh) => Hash(w =>
        {
            w.Write(mesh.vertexCount); w.Write((int)mesh.indexFormat); Write(w, mesh.bounds);
            foreach (var a in mesh.GetVertexAttributes())
            { w.Write((int)a.attribute); w.Write((int)a.format); w.Write(a.dimension); w.Write(a.stream); }
            foreach (var p in mesh.vertices) Write(w, p);
            var tangents = mesh.tangents; w.Write(tangents.Length); foreach (var t in tangents) Write(w, t);
            var colors = mesh.colors; w.Write(colors.Length);
            foreach (var c in colors) { w.Write(c.r); w.Write(c.g); w.Write(c.b); w.Write(c.a); }
            var uv = new List<Vector4>();
            for (int channel = 0; channel < 8; channel++)
            { mesh.GetUVs(channel, uv); w.Write(uv.Count); foreach (var p in uv) Write(w, p); }
            w.Write(mesh.subMeshCount);
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var sub = mesh.GetSubMesh(s);
                w.Write((int)sub.topology); w.Write(sub.indexStart); w.Write(sub.indexCount);
                w.Write(sub.baseVertex); w.Write(sub.firstVertex); w.Write(sub.vertexCount); Write(w, sub.bounds);
                var indices = mesh.GetIndices(s, false); w.Write(indices.Length); foreach (int i in indices) w.Write(i);
            }
        });
    }
}
#endif
