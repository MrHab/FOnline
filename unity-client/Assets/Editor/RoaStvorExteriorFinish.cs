#if UNITY_EDITOR
using System;
using System.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Scoped presentation materials; native geometry, UVs, placement and collisions remain authored.
    public static class RoaStvorExteriorFinish
    {
        const string Art = "Assets/Art/Kromka/StvorVisualPilot";
        public const string ShaderName = "Kromka/StvorExteriorPanels";
        public static void Apply(RoaUnityLocationScene location)
        {
            Need(location != null && location.LocationId == "sluiceCity" && !EditorApplication.isPlayingOrWillChangePlaymode,
                "Only the saved Stvor exterior can be polished");
            Shader shader = Shader.Find(ShaderName);
            Need(shader != null && shader.isSupported && !ShaderUtil.ShaderHasError(shader), "Exterior finish shader failed native import");
            var filters = location.GetComponentsInChildren<MeshFilter>(true);
            var meshes = filters.Select(f => f.sharedMesh).ToArray();
            var colliders = location.GetComponentsInChildren<MeshCollider>(true);
            var collisionMeshes = colliders.Select(c => c.sharedMesh).ToArray();
            foreach (string id in new[] { "stvor_townhall", "stvor_clinic" })
            {
                var building = location.GetComponentsInChildren<Transform>(true).Single(t => t.name == id);
                var roofs = building.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "CivicRoof"
                    && r.sharedMaterial != null && (r.sharedMaterial.name == "Standing_seam_roof"
                        || r.sharedMaterial.name == "Roof_seam_edges" || r.sharedMaterial.name.StartsWith("Exterior roof Metal", StringComparison.Ordinal))).ToArray();
                Need(roofs.Length > 0, "No civic metal roof in " + id);
                Bounds bounds = roofs[0].bounds; foreach (var roof in roofs.Skip(1)) bounds.Encapsulate(roof.bounds);
                var original = roofs.First(r => r.sharedMaterial.name == "Standing_seam_roof" || r.sharedMaterial.name.StartsWith("Exterior roof Metal"));
                // Townhall ribs begin at the authored facade, 0.425 m inside the roof edge.
                float firstRib = bounds.min.x + (id == "stvor_clinic" ? .45f : .425f);
                Vector3 origin = new Vector3(firstRib, building.position.y, bounds.min.z);
                var field = Material("Exterior roof Metal " + id, original.sharedMaterial, shader, true, origin, bounds, new Vector2(.9f, 1000));
                var ribs = Material("Exterior roof Metal seams " + id, original.sharedMaterial, shader, true, origin, bounds, new Vector2(.9f, 1000));
                ribs.SetColor("_BaseColor", new Color(.26f, .36f, .37f)); EditorUtility.SetDirty(ribs);
                foreach (var roof in roofs)
                {
                    bool seam = roof.sharedMaterial.name == "Roof_seam_edges" || roof.sharedMaterial.name.Contains("seams");
                    Assign(roof, seam ? ribs : field);
                }
            }
            var entry = location.GetComponentsInChildren<Transform>(true).Single(t => t.name == "stvor_bank_entrance");
            var doors = entry.GetComponentsInChildren<MeshRenderer>(true).Where(r => IsDoorLeaf(r.name)).ToArray();
            var doorMetal = AssetDatabase.LoadAssetAtPath<Material>(Art + "/Finish_Door_frames.mat");
            Need(doors.Length == 2 && doorMetal != null, "Expected both metal door leaves and their authored finish");
            foreach (var door in doors) Assign(door, doorMetal);
            var concrete = entry.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name.StartsWith("SM_Bld_Bunker_", StringComparison.Ordinal)
                && r.name.Contains("Concrete") && !IsDoorLeaf(r.name) && r.sharedMaterial != null).ToArray();
            Need(concrete.Length > 0, "No concrete entry shell");
            var ceiling = concrete.Where(r => r.name.Contains("Ceiling")).ToArray();
            Need(ceiling.Length == 2, "Expected two original canopy slabs");
            Bounds canopy = ceiling[0].bounds; canopy.Encapsulate(ceiling[1].bounds);
            var panelOrigin = new Vector3(canopy.min.x, entry.position.y, canopy.min.z);
            // Four quiet slabs across the existing canopy, two in depth. No added geometry.
            var panelSize = new Vector2(canopy.size.x / 4, canopy.size.z / 2);
            int index = 0;
            foreach (var renderer in concrete.OrderBy(r => r.name, StringComparer.Ordinal)
                .ThenBy(r => r.bounds.center.x).ThenBy(r => r.bounds.center.z))
            {
                var mat = Material("Exterior concrete " + (index++).ToString("D2"), renderer.sharedMaterial, shader,
                    false, panelOrigin, renderer.bounds, panelSize);
                Assign(renderer, mat);
            }
            for (int i = 0; i < filters.Length; i++) Need(filters[i].sharedMesh == meshes[i], "A render mesh changed");
            for (int i = 0; i < colliders.Length; i++) Need(colliders[i].sharedMesh == collisionMeshes[i], "A collision mesh changed");
        }
        // Invoke after ReferenceFinish.Bank, before the bank reflection capture. Existing lights are untouched.
        public static void ApplyBankFloor(RoaUnityLocationScene location)
        {
            Need(location != null && location.LocationId == "stvorBank" && !EditorApplication.isPlayingOrWillChangePlaymode,
                "Only the saved bank floor can be polished");
            var shader = Shader.Find(ShaderName);
            Need(shader != null && shader.isSupported && !ShaderUtil.ShaderHasError(shader), "Floor finish shader failed native import");
            var root = location.GetComponentsInChildren<Transform>(true).Single(t => t.name == "stvor_bank_floor");
            var floors = root.GetComponentsInChildren<MeshRenderer>(true)
                .Where(r => r.name == "SM_Bld_Bunker_Concrete_Floor_01").ToArray();
            Need(floors.Length > 0 && floors.All(r => r.sharedMaterial != null), "Native bank floor tiles missing");
            var meshes = floors.Select(r => r.GetComponent<MeshFilter>().sharedMesh).ToArray();
            Bounds bounds = floors[0].bounds; foreach (var floor in floors.Skip(1)) bounds.Encapsulate(floor.bounds);
            var tile = floors[0].bounds;
            Need(tile.size.x > 1 && tile.size.z > 1, "Bank tile size changed; inspect panel alignment");
            var material = Material("Bank floor panel finish", floors[0].sharedMaterial, shader, false,
                bounds.min, bounds, new Vector2(tile.size.x, tile.size.z));
            material.SetFloat("_FloorMode", 1);
            material.SetColor("_BaseColor", new Color(.42f, .40f, .37f));
            material.SetVector("_FloorFrontFade", new Vector4(-1.5f, 1f, .76f, 0));
            EditorUtility.SetDirty(material);
            for (int i = 0; i < floors.Length; i++)
            {
                Assign(floors[i], material);
                Need(floors[i].GetComponent<MeshFilter>().sharedMesh == meshes[i], "Native bank floor mesh changed");
            }
        }
        static Material Material(string name, Material source, Shader shader, bool roof, Vector3 origin, Bounds bounds, Vector2 size)
        {
            string path = Art + "/" + name.Replace(' ', '_') + ".mat";
            var candidate = new Material(source) { name = name, shader = shader };
            candidate.SetFloat("_RoofMode", roof ? 1 : 0);
            candidate.SetFloat("_FloorMode", 0);
            candidate.SetColor("_BaseColor", roof ? new Color(.21f, .32f, .34f) : new Color(.36f, .36f, .345f));
            candidate.SetFloat("_Metallic", roof ? .22f : 0);
            candidate.SetFloat("_Smoothness", roof ? .31f : .19f);
            candidate.SetFloat("_TextureStrength", roof ? 0 : .75f);
            candidate.SetFloat("_BumpScale", roof ? 0 : .22f);
            candidate.SetVector("_PanelOrigin", origin);
            candidate.SetVector("_PanelSize", new Vector4(size.x, size.y, 0, 0));
            candidate.SetVector("_BoundsMin", bounds.min); candidate.SetVector("_BoundsMax", bounds.max);
            candidate.SetFloat("_Cull", 2); candidate.enableInstancing = true;
            var saved = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (saved == null) { AssetDatabase.CreateAsset(candidate, path); saved = candidate; }
            else { EditorUtility.CopySerialized(candidate, saved); Object.DestroyImmediate(candidate); }
            EditorUtility.SetDirty(saved); return saved;
        }
        static void Assign(MeshRenderer renderer, Material material)
        {
            renderer.sharedMaterial = material; EditorUtility.SetDirty(renderer);
            if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        }
        static bool IsDoorLeaf(string name) => name.EndsWith("Door_L", StringComparison.Ordinal)
            || name.EndsWith("Door_R", StringComparison.Ordinal);
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Stvor exterior: " + message); }
    }
}
#endif
