using System;
using System.Collections.Generic;
using System.IO;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRaidRoomAssets
    {
        private const string Folder = "Assets/Art/Kromka/RaidRoomInfrastructure";
        private static GameObject _root;
        private static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        public static void Run()
        {
            try
            {
                Directory.CreateDirectory(Folder); AssetDatabase.Refresh();
                Build("Kromka_AntCollapsedNest", () => Nest("earth", new Color(.31f, .27f, .19f)));
                Build("Kromka_KarstBurrow", () => Nest("karst", new Color(.58f, .55f, .42f)));
                Build("Kromka_SettlerBurrow", () => Nest("settler", new Color(.43f, .40f, .32f)));
                Build("Kromka_CraterBurrow", () => Nest("crater", new Color(.40f, .33f, .26f)));
                Build("Kromka_RuinedMedicalShell", Medical);
                Build("Kromka_RuinedSampleShell", Samples);
                Build("Kromka_SettlerBrokenWestWall", () => { Wall("BasinWestA", 0, -3.5f, .52f, 5.3f, 1.65f); Wall("BasinWestB", .25f, 3f, .48f, 4f, 1.25f); });
                Build("Kromka_SettlerBrokenCrossWall", () => { Wall("BasinCrossA", -3.4f, 0, 5.1f, .55f, 1.45f); Wall("BasinCrossB", 3.5f, .2f, 4.3f, .48f, .95f); });
                AssetDatabase.SaveAssets();
                Debug.Log("[RAID ROOM ASSETS] PASS: four ground-connected nests, ruined medical rooms and broken settling-basin walls.");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); if (Application.isBatchMode) EditorApplication.Exit(1); else throw; }
        }
        private static Material Mat(string name, Color color, bool metal = false)
        {
            if (Materials.TryGetValue(name, out var cached)) return cached;
            string path = Folder + "/" + name + ".mat";
            var result = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool rubble=name.StartsWith("RaidRubble_",StringComparison.Ordinal);
            Material textured=rubble?RoaGroundTextures.CreateMaterial(name.EndsWith("karst")||name.EndsWith("settler")?"chalk":name.EndsWith("crater")?"zero_soil":"river_loam",name,false):null;
            if(rubble && textured==null)throw new InvalidOperationException("Raid rubble textures unavailable "+name);
            if (result == null) { result = textured!=null?new Material(textured){name=name}:new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name }; AssetDatabase.CreateAsset(result, path); }
            else if(textured!=null){result.shader=textured.shader;result.CopyPropertiesFromMaterial(textured);}
            if(textured!=null){Object.DestroyImmediate(textured);result.SetFloat("_MacroStrength",0);result.SetFloat("_GroundTiling",1.2f);result.SetFloat("_DrySmoothness",.06f);result.SetFloat("_NormalStrength",.8f);color=new Color(.87f,.85f,.8f,1);}
            result.SetColor("_BaseColor", color); result.SetFloat("_Metallic", metal ? .45f : 0); result.SetFloat("_Smoothness", metal ? .18f : .06f);
            EditorUtility.SetDirty(result); Materials.Add(name, result); return result;
        }
        private static void Build(string name, Action body)
        {
            _root = new GameObject(name);
            try { body(); PrefabUtility.SaveAsPrefabAsset(_root, Folder + "/" + name + ".prefab"); }
            finally { Object.DestroyImmediate(_root); }
        }
        private static GameObject Box(string name, Vector3 position, Vector3 size, Material material, bool solid = false)
        {
            var item = GameObject.CreatePrimitive(PrimitiveType.Cube); item.name = name;
            item.transform.SetParent(_root.transform, false); item.transform.localPosition = position; item.transform.localScale = size;
            item.GetComponent<Renderer>().sharedMaterial = material;
            if (!solid) Object.DestroyImmediate(item.GetComponent<Collider>());
            return item;
        }
        private static void Nest(string kind, Color color)
        {
            var shape=_root.AddComponent<RoaRoomEarthworkShape>();
            shape.EntranceHalfX=kind=="karst"?1.55f:kind=="settler"?2.5f:2.2f;
            shape.EntranceHalfZ=kind=="karst"?2.4f:kind=="crater"?2.0f:1.55f;
            shape.EntranceOffset=kind=="earth"?new Vector2(-.35f,.3f):kind=="settler"?new Vector2(.45f,-.15f):new Vector2(.15f,.25f);
            foreach (string name in new[] { "RoomEarthworkSoil", "RoomEarthworkDarkEntrance" })
            {
                var item = new GameObject(name); item.transform.SetParent(_root.transform, false);
                var mesh = new Mesh { name = name + "_AuthoringPlaceholder" };
                mesh.vertices = new[] { new Vector3(-1, 0, -1), new Vector3(-1, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 0, -1) };
                mesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right }; mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 }; mesh.RecalculateNormals();
                string meshPath = Folder + "/" + kind + "_" + name + ".asset";
                var saved = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                if (saved == null) AssetDatabase.CreateAsset(mesh, meshPath);
                else { EditorUtility.CopySerialized(mesh, saved); Object.DestroyImmediate(mesh); mesh = saved; }
                item.AddComponent<MeshFilter>().sharedMesh = mesh;
                item.AddComponent<MeshRenderer>().sharedMaterial = Mat("RaidSoil_" + kind, color);
            }
            for (int i = 0; i < 13; i++)
            {
                // Two irregular collapse fans leave the opposite lip clear.
                // Their coordinates and shapes are deterministic, with no circular necklace.
                int seed=kind=="earth"?17:kind=="karst"?31:kind=="settler"?43:59;
                float Noise(int n)=>Mathf.Repeat(Mathf.Sin((n+seed)*12.9898f)*43758.5453f,1);
                Vector2 fan=i<8?new Vector2(-3.7f,1.7f):new Vector2(2.5f,-3.1f);
                Vector2 at=fan+new Vector2((Noise(i*3)-.5f)*3.4f,(Noise(i*3+1)-.5f)*2.5f);
                var item = new GameObject("EarthworkDebris" + i); item.transform.SetParent(_root.transform, false);
                item.transform.localPosition = new Vector3(at.x, 0, at.y);
                item.transform.localRotation=Quaternion.Euler(0,Noise(i*3+2)*360,0);
                var mesh = new Mesh { name = kind + "_Rubble" + i };
                float w = .22f + Noise(i*7)*.57f, h = .18f + Noise(i*7+1)*.37f;
                mesh.vertices = new[] { new Vector3(-w, 0, -w * .7f), new Vector3(w * .8f, 0, -w), new Vector3(w, 0, w * .7f), new Vector3(-w * .8f, 0, w), new Vector3(.03f, h, -.04f) };
                mesh.triangles = new[] { 0, 4, 1, 1, 4, 2, 2, 4, 3, 3, 4, 0, 0, 1, 2, 0, 2, 3 }; mesh.RecalculateNormals();
                string meshPath = Folder + "/" + kind + "_rubble_" + i + ".asset";
                var saved = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                if (saved == null) AssetDatabase.CreateAsset(mesh, meshPath);
                else { EditorUtility.CopySerialized(mesh, saved); Object.DestroyImmediate(mesh); mesh = saved; }
                item.AddComponent<MeshFilter>().sharedMesh = mesh; item.AddComponent<MeshRenderer>().sharedMaterial = Mat("RaidRubble_" + kind, color);
                if (kind == "earth" && i < 3) Box("EarthworkDebrisCable" + i, new Vector3(at.x, .06f, at.y), new Vector3(.09f, .08f, .8f), Mat("RaidOxide", new Color(.27f, .16f, .09f), true));
            }
        }
        private static void Wall(string name, float x, float z, float width, float depth, float height)
        {
            var item = new GameObject(name); item.transform.SetParent(_root.transform, false); item.transform.localPosition = new Vector3(x, 0, z);
            var mesh = new Mesh { name = name + "_AuthoredMasonry" };
            float w = width / 2, d = depth / 2;
            mesh.vertices = new[] { new Vector3(-w, -.06f, -d), new Vector3(-w, -.06f, d), new Vector3(w, -.06f, d), new Vector3(w, -.06f, -d), new Vector3(-w, height, -d), new Vector3(-w, height, d), new Vector3(w, height, d), new Vector3(w, height, -d) };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 }; mesh.RecalculateNormals();
            string meshPath = Folder + "/" + _root.name + "_" + name + ".asset";
            var saved = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            if (saved == null) AssetDatabase.CreateAsset(mesh, meshPath);
            else { EditorUtility.CopySerialized(mesh, saved); Object.DestroyImmediate(mesh); mesh = saved; }
            item.AddComponent<MeshFilter>().sharedMesh = mesh; item.AddComponent<MeshRenderer>().sharedMaterial = Mat("RaidRuinedConcrete", new Color(.39f, .40f, .34f));
            var collision=item.AddComponent<BoxCollider>();collision.center=mesh.bounds.center;collision.size=mesh.bounds.size;
            item.AddComponent<RoaRoomMasonryFooting>().Height = height;
        }
        private static void Medical()
        {
            Wall("MedicalWest", -5.5f, 0, .45f, 10f, 2.7f); Wall("MedicalRearA", -2.5f, 5, 5.5f, .45f, 2.6f); Wall("MedicalRearB", 3.7f, 5, 3.2f, .45f, 1.5f);
            Wall("MedicalEastBroken", 5.5f, 2, .4f, 5f, 1.7f); Wall("MedicalPartition", -1.5f, 1.2f, .3f, 5.4f, 2.4f);
            var steel = Mat("RaidMedicalSteel", new Color(.26f, .32f, .29f), true);
            for (int i = 0; i < 2; i++)
            {
                Box("TreatmentBed" + i, new Vector3(-3.1f, .64f, -1.8f + i * 3), new Vector3(1.05f, .15f, 2.1f), Mat("RaidMedicalCanvas", new Color(.49f, .55f, .45f)), true);
                foreach (int s in new[] { -1, 1 }) Box("BedLeg" + i + s, new Vector3(-3.1f, .3f, -1.8f + i * 3 + s * .8f), new Vector3(.8f, .6f, .08f), steel);
            }
            Box("MedicalCrossH", new Vector3(-5.24f, 2.1f, -2.5f), new Vector3(.04f, .2f, .85f), Mat("RaidMedicalRed", new Color(.56f, .16f, .1f)));
            Box("MedicalCrossV", new Vector3(-5.23f, 2.1f, -2.5f), new Vector3(.04f, .85f, .2f), Mat("RaidMedicalRed", new Color(.56f, .16f, .1f)));
        }
        private static void Samples()
        {
            Wall("SampleRear", 0, 4.5f, 10f, .4f, 2.4f); Wall("SampleWest", -5, 1.5f, .4f, 6f, 1.8f); Wall("SampleEastBroken", 5, 3, .4f, 3f, 1.25f);
            Wall("SamplePartition", 0, 2, .28f, 4.5f, 2.2f);
            Box("SampleBench", new Vector3(2.8f, .75f, 3.2f), new Vector3(2.6f, .15f, .9f), Mat("RaidMedicalSteel", new Color(.26f, .32f, .29f), true), true);
            for (int i = 0; i < 5; i++) Box("SampleJar" + i, new Vector3(1.9f + i * .4f, .98f, 3.2f), new Vector3(.18f, .3f, .18f), Mat("RaidSampleGlass", new Color(.19f, .3f, .27f)));
        }
    }
}
