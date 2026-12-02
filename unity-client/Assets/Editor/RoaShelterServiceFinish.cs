using System;
using System.Collections.Generic;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // Finish the private yard's scene instances. Shared site kits keep their own finishes.
    public static class RoaShelterServiceFinish
    {
        const string Folder = "Assets/Art/Kromka/ShelterService/";
        static readonly string[] Surfaces = { "PaintedIron", "GateMarker", "Plinth", "PackingCase",
            "GalvanizedRoof", "EquipmentPanel", "Worktop", "Apron" };

        public static void Apply(RoaUnityLocationScene location)
        {
            if (location == null || location.LocationId != "personalBase") return;
            var atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "ServiceFinish.png");
            if (atlas == null) throw new InvalidOperationException("Missing private yard finish atlas");
            var supplies = AssetDatabase.LoadAssetAtPath<Material>(
                "Assets/Resources/RealmOfAshes/PersonalBase/ShelterYardSupplies.mat");
            if (!supplies) throw new InvalidOperationException("Missing private yard supplies material");
            var materials = new Material[Surfaces.Length];
            foreach (var marker in location.GetComponentsInChildren<RoaUnityLocationObject>(true))
            {
                foreach (var renderer in marker.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (renderer.name == "ShelterGateHardware" || renderer.name == "ShelterServiceInterior") continue;
                    // The original solid boxes still describe the shelf collision envelope.
                    if (marker.ObjectId == "room_personalBase_shelter_shell"
                        && (renderer.name.StartsWith("StorageFrame", StringComparison.Ordinal)
                            || renderer.name.StartsWith("SealedGoods", StringComparison.Ordinal)))
                    {
                        renderer.enabled = false;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                        continue;
                    }
                    int tile = Surface(marker.ObjectId, renderer.name);
                    if (tile == -1) continue;
                    var slots = renderer.sharedMaterials;
                    if (tile == -2)
                    {
                        for (int i = 0; i < slots.Length; i++) slots[i] = WeatheredProp(slots[i]);
                    }
                    else
                    {
                        if (!materials[tile]) materials[tile] = LoadMaterial(tile, atlas);
                        for (int i = 0; i < slots.Length; i++) slots[i] = materials[tile];
                    }
                    renderer.sharedMaterials = slots;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                    if (tile != 4 && tile != 7) continue;
                    var filter = renderer.GetComponent<MeshFilter>();
                    if (filter == null || filter.sharedMesh == null) continue;
                    filter.sharedMesh = tile == 4 ? RoofSheet() : FloorWithPlanarUV(filter.sharedMesh);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                }
                if (marker.ObjectId == "base_exit") BindDressing(marker.transform, "ShelterGateHardware", supplies);
                if (marker.ObjectId == "room_personalBase_shelter_shell") BindDressing(marker.transform, "ShelterServiceInterior", supplies);
            }
        }

        static void BindDressing(Transform parent, string name, Material material)
        {
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(Folder + name + ".asset");
            if (!mesh) throw new InvalidOperationException("Missing private yard mesh: " + name);
            var child = parent.Find(name);
            if (!child)
            {
                child = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer)).transform;
                child.SetParent(parent, false);
            }
            child.GetComponent<MeshFilter>().sharedMesh = mesh;
            child.GetComponent<MeshRenderer>().sharedMaterial = material;
        }

        static int Surface(string id, string part)
        {
            switch (id)
            {
                case "base_exit":
                    if (part.StartsWith("SignalPlate", StringComparison.Ordinal)) return 1;
                    return part.StartsWith("Foot", StringComparison.Ordinal) ? 2 : 0;
                case "base_terminal":
                    if (part.StartsWith("Lamp", StringComparison.Ordinal) && !part.StartsWith("LampHood", StringComparison.Ordinal)) return -1;
                    if (part == "Foundation") return 2;
                    return part == "SwitchBox" ? 5 : 0;
                case "base_service_shelter":
                case "room_personalBase_shelter_shell":
                    if (part.StartsWith("SealedGoods", StringComparison.Ordinal)) return 3;
                    if (part == "DispatchDesk") return 6;
                    return part == "BackWall" ? 5 : 0;
                case "room_personalBase_shelter_roof":
                    return part == "ServiceRoof" ? 4 : -1;
                case "room_personalBase_service_power":
                case "room_personalBase_departure_store":
                case "room_personalBase_bay_battery_stand":
                case "room_personalBase_bay_spare_tires":
                case "room_personalBase_bay_workbench":
                case "room_personalBase_gate_shoulder":
                case "room_personalBase_gate_road_sign":
                    return -2;
                default:
                    return id != null && id.StartsWith("room_personalBase_terminal_approach_", StringComparison.Ordinal) ? 7 : -1;
            }
        }

        static Material WeatheredProp(Material source)
        {
            if (!source || AssetDatabase.GetAssetPath(source).StartsWith(Folder, StringComparison.Ordinal)) return source;
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string guid, out long localId)) return source;
            string path = Folder + "Field_" + guid + "_" + localId + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material) return material;
            material = new Material(source) { name = "Field " + source.name };
            string tint = material.HasProperty("_BaseColor") ? "_BaseColor" : "_Color";
            if (material.HasProperty(tint))
                material.SetColor(tint, source.GetColor(tint) * new Color(.88f,.85f,.81f,1));
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", .18f);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        static Material LoadMaterial(int index, Texture2D atlas)
        {
            string path = Folder + Surfaces[index] + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Simple Lit");
                if (!shader) throw new InvalidOperationException("URP Simple Lit is unavailable");
                material = new Material(shader) { name = Surfaces[index] };
                AssetDatabase.CreateAsset(material, path);
            }
            material.SetTexture("_BaseMap", atlas);
            material.SetColor("_BaseColor", Color.white);
            material.SetColor("_SpecColor", new Color(.10f, .095f, .085f));
            material.SetFloat("_Smoothness", index == 4 ? .26f : .13f);
            const float inset = 4;
            material.SetTextureScale("_BaseMap", new Vector2((256 - 2 * inset) / 1024, (256 - 2 * inset) / 512));
            material.SetTextureOffset("_BaseMap", new Vector2((256 * (index % 4) + inset) / 1024,
                (256 * (1 - index / 4) + inset) / 512));
            EditorUtility.SetDirty(material);
            return material;
        }

        // Only the sheet changes. Its crest, underside and eaves stay within the original unit box.
        static Mesh RoofSheet()
        {
            const string path = Folder + "CorrugatedRoof.asset";
            var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            var points = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float lo, float hi)
            {
                int start = points.Count;
                points.AddRange(new[] { a,b,c,d });
                uv.AddRange(new[] { new Vector2(lo,0), new Vector2(lo,1), new Vector2(hi,1), new Vector2(hi,0) });
                triangles.AddRange(new[] { start,start+1,start+2,start,start+2,start+3 });
            }
            const int folds = 32;
            for (int i = 0; i < folds; i++)
            {
                float u = (float)i / folds, v = (float)(i+1) / folds;
                float a = u-.5f, b = v-.5f;
                float y = i % 2 == 0 ? .5f : .37f, next = .87f-y;
                Quad(new Vector3(a,y,-.5f),new Vector3(a,y,.5f),new Vector3(b,next,.5f),new Vector3(b,next,-.5f),u,v);
                Quad(new Vector3(a,-.5f,-.5f),new Vector3(a,y,-.5f),new Vector3(b,next,-.5f),new Vector3(b,-.5f,-.5f),u,v);
                Quad(new Vector3(b,-.5f,.5f),new Vector3(b,next,.5f),new Vector3(a,y,.5f),new Vector3(a,-.5f,.5f),u,v);
            }
            Quad(new Vector3(-.5f,-.5f,-.5f),new Vector3(.5f,-.5f,-.5f),new Vector3(.5f,-.5f,.5f),new Vector3(-.5f,-.5f,.5f),0,1);
            for (int side = -1; side <= 1; side += 2)
            {
                float x = side * .5f, z = -.5f * side;
                Quad(new Vector3(x,-.5f,z),new Vector3(x,.5f,z),new Vector3(x,.5f,-z),new Vector3(x,-.5f,-z),0,1);
            }
            var mesh = saved ? saved : new Mesh { name = "CorrugatedRoof" };
            mesh.Clear();
            mesh.SetVertices(points); mesh.SetUVs(0, uv); mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
            if (saved) EditorUtility.SetDirty(mesh);
            else AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        static Mesh FloorWithPlanarUV(Mesh source)
        {
            const string prefix = "ApronUV_";
            if (source.name.StartsWith(prefix, StringComparison.Ordinal)) return source;
            string path = Folder + prefix + source.name.Replace('/', '_') + ".asset";
            var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (saved) return saved;
            var mesh = UnityEngine.Object.Instantiate(source);
            mesh.name = prefix + source.name;
            Bounds bounds = source.bounds;
            var uv = new Vector2[mesh.vertexCount];
            using (var data = MeshUtility.AcquireReadOnlyMeshData(source))
            using (var vertices = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
            {
                data[0].GetVertices(vertices);
                for (int i=0; i<uv.Length; i++)
                    uv[i] = new Vector2(Mathf.InverseLerp(bounds.min.x, bounds.max.x, vertices[i].x),
                        Mathf.InverseLerp(bounds.min.z, bounds.max.z, vertices[i].z));
            }
            mesh.uv = uv;
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }
    }
}
