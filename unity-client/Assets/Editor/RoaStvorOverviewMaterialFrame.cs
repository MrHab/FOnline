#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Invoked after exact source copying and merging. Only generated overview materials change.
    public static class RoaStvorOverviewMaterialFrame
    {
        const string Property = "_AuthoredFrame", Prefix = "StvorOverviewFrame_";
        static readonly Vector4 Identity = new Vector4(0, 0, 0, 1);
        public static JObject LastProof { get; private set; }
        static bool Supported(Material m) => m != null && m.shader != null
            && (m.shader.name == "Kromka/StvorExteriorPanels" || m.shader.name == "Kromka/CivicBrickFinish");
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Stvor overview frame: " + message); }
        static Vector4 Frame(Transform root)
        {
            Matrix4x4 matrix = root.localToWorldMatrix;
            float scale = matrix.MultiplyVector(Vector3.right).magnitude;
            Need(scale > 0 && !float.IsNaN(scale) && !float.IsInfinity(scale), "positive finite frame required");
            foreach (var axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
                Need((matrix.MultiplyVector(axis) / scale - axis).sqrMagnitude < 1e-10f,
                    "rotated, reflected or nonuniform map frame requires a separate authoring policy");
            Vector3 origin = matrix.MultiplyPoint3x4(Vector3.zero);
            return new Vector4(origin.x, origin.y, origin.z, 1 / scale);
        }
        static string SourceName(Material source)
        {
            Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string guid, out long id), "persistent source identity required");
            return Prefix + guid + "_" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        static void SameMaterialExceptFrame(Material source, Material copy)
        {
            Need(source != copy && source.HasProperty(Property) && copy.HasProperty(Property), "distinct source/copy frame properties required");
            Need(source.GetVector(Property) == Identity, "local material must retain the identity frame");
            var a = new Material(source); var b = new Material(copy);
            try
            {
                a.name = b.name = "FrameComparison";
                a.SetVector(Property, Identity);
                b.SetVector(Property, Identity);
                Need(EditorJsonUtility.ToJson(a) == EditorJsonUtility.ToJson(b), "a property other than name/frame changed");
            }
            finally { Object.DestroyImmediate(a); Object.DestroyImmediate(b); }
        }
        static float VerifyMeshFrame(MeshRenderer renderer, Transform root, Vector4 frame)
        {
            var mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
            Need(mesh != null && renderer.transform.IsChildOf(root)
                && renderer.GetComponentInParent<RoaWorldMapSectorAppearance>()?.transform == root,
                "expected merged architecture owned by this sector");
            Matrix4x4 local = root.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
            float maxError = 0;
            foreach (Vector3 vertex in mesh.vertices)
            {
                Vector3 world = renderer.transform.TransformPoint(vertex);
                Vector3 recovered = (world - new Vector3(frame.x, frame.y, frame.z)) * frame.w;
                float error = Vector3.Distance(recovered, local.MultiplyPoint3x4(vertex));
                maxError = Mathf.Max(maxError, error);
                Need(error <= .0005f, "authored point mapping differs by more than 0.5 mm");
            }
            Matrix4x4 worldNormal = renderer.localToWorldMatrix.inverse.transpose;
            Matrix4x4 authoredNormal = local.inverse.transpose;
            foreach (var normal in mesh.normals)
                if (normal.sqrMagnitude > .001f)
                    Need(Vector3.Dot(worldNormal.MultiplyVector(normal).normalized,
                        authoredNormal.MultiplyVector(normal).normalized) > .99999f,
                        "normal direction changed in map frame");
            return maxError;
        }
        public static void Apply(RoaSectorSurface.Profile profile, Transform root, Action<Object> save)
        {
            if (profile.locationId != "sluiceCity") return;
            Need(profile.zoneId == "z_08_13" && root != null && save != null, "saved Stvor overview only");
            Vector4 frame = Frame(root);
            var selected = root.GetComponentsInChildren<MeshRenderer>(true)
                .Where(r => r.sharedMaterials.Any(Supported)).ToArray();
            Need(selected.Length > 0, "no supported Stvor architecture materials");
            var meshes = selected.Select(r => r.GetComponent<MeshFilter>().sharedMesh).Distinct().ToArray();
            var before = meshes.ToDictionary(m => m, RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint);
            var sources = selected.SelectMany(r => r.sharedMaterials).Where(Supported).Distinct().ToArray();
            var sourceState = sources.ToDictionary(m => m, m => EditorJsonUtility.ToJson(m));
            var copies = new Dictionary<Material, Material>();
            float maxError = 0;
            foreach (var source in sources)
            {
                Need(EditorUtility.IsPersistent(source) && !EditorUtility.IsDirty(source), "clean saved local material required");
                var copy = new Material(source) { name = SourceName(source) };
                try
                {
                    copy.SetVector(Property, frame); SameMaterialExceptFrame(source, copy);
                    save(copy); copies.Add(source, copy);
                }
                catch { if (!EditorUtility.IsPersistent(copy)) Object.DestroyImmediate(copy); throw; }
            }
            foreach (var renderer in selected)
            {
                maxError = Mathf.Max(maxError, VerifyMeshFrame(renderer, root, frame));
                renderer.sharedMaterials = renderer.sharedMaterials.Select(m => copies.TryGetValue(m, out var copy) ? copy : m).ToArray();
            }
            foreach (var mesh in meshes)
                Need(before[mesh] == RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh), "mesh records, indices or UVs changed");
            foreach (var source in sources)
                Need(sourceState[source] == EditorJsonUtility.ToJson(source), "borrowed local material changed");
            LastProof = new JObject { ["status"] = "PASS", ["materials"] = copies.Count,
                ["renderers"] = selected.Length, ["maxAuthoredMappingErrorMetres"] = maxError,
                ["originalMaterialsAndAllMeshRecordsPreserved"] = true };
            Debug.Log("[STVOR OVERVIEW FRAME] " + LastProof.ToString(Newtonsoft.Json.Formatting.None));
        }
        public static void RefreshAndVerifySavedStvorOverviewInEditor()
        {
            RoaCivicWorldOverviewRefresh.RefreshStvorInEditor();
            VerifySavedStvorOverviewInEditor();
        }
        // Call with the saved global map already open after the ordinary civic refresh.
        public static void VerifySavedStvorOverviewInEditor()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Edit mode required");
            var roots = Object.FindObjectsByType<RoaWorldMapSectorAppearance>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(a => a.name == "z_08_13_LocalAppearance").ToArray();
            Need(roots.Length == 1, "open exactly one saved Stvor global overview");
            var root = roots[0].transform; Vector4 frame = Frame(root); int checkedMaterials = 0; float maxError = 0;
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.sharedMaterials.Any(Supported)))
            {
                maxError = Mathf.Max(maxError, VerifyMeshFrame(renderer, root, frame));
                foreach (var copy in renderer.sharedMaterials.Where(Supported))
                {
                    Need(EditorUtility.IsPersistent(copy) && !EditorUtility.IsDirty(copy) && copy.name.StartsWith(Prefix, StringComparison.Ordinal), "saved scoped material missing");
                    string[] identity = copy.name.Substring(Prefix.Length).Split('_');
                    // The ordinary world-surface Save appends its positive part ordinal.
                    Need(identity.Length == 3 && Guid.TryParseExact(identity[0], "N", out _)
                        && long.TryParse(identity[1], out _) && int.TryParse(identity[2], out int part) && part > 0,
                        "invalid original material identity/producer ordinal");
                    long id = long.Parse(identity[1], System.Globalization.CultureInfo.InvariantCulture);
                    var source = AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(identity[0])).OfType<Material>()
                        .Single(m => { AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string _, out long localId); return localId == id; });
                    Need((copy.GetVector(Property) - frame).sqrMagnitude < 1e-8f, "saved frame differs");
                    SameMaterialExceptFrame(source, copy); checkedMaterials++;
                }
            }
            Need(checkedMaterials > 0, "no saved scoped materials checked");
            LastProof = new JObject { ["status"] = "PASS_SAVED_RELOADED", ["materialBindings"] = checkedMaterials,
                ["maxAuthoredMappingErrorMetres"] = maxError, ["localMaterialFrameIdentity"] = true };
            Directory.CreateDirectory("Logs/StvorVisualPilot");
            File.WriteAllText("Logs/StvorVisualPilot/overview-authored-frame.json", LastProof.ToString());
            Debug.Log("[STVOR OVERVIEW FRAME] saved/reloaded PASS");
        }
    }
}
#endif
