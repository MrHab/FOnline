#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorGateDefences
    {
        internal const string Work = "D:/FOnline-work-runtime/stvor-gate-defences";
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string Assets = "Assets/Synty/PolygonApocalypse/Prefabs/Props/";
        const string Prefix = "stvor_gate_defence_";
        static string Repository => Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
        static void Need(bool value,string message) { if (!value) throw new InvalidOperationException(message); }
        static JObject V(Vector3 p) => new JObject { ["x"]=p.x,["y"]=p.y,["z"]=p.z };
        static JObject B(Bounds b) => new JObject { ["min"]=V(b.min),["max"]=V(b.max),["size"]=V(b.size) };
        static Bounds BoundsOf(GameObject root)
        {
            var points = root.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy)
                .SelectMany(r=>r.GetComponent<MeshFilter>().sharedMesh.vertices.Select(r.transform.TransformPoint)).ToArray();
            Need(points.Length>0,"No rendered native gate equipment"); var b = new Bounds(points[0],Vector3.zero); foreach(var p in points) b.Encapsulate(p); return b;
        }
        static Vector3 Inward(string direction) => direction == "north" ? Vector3.back : direction == "south" ? Vector3.forward : direction == "east" ? Vector3.left : Vector3.right;
        static Vector3 Center(JObject gate) => new Vector3(gate["center"].Value<float>("x"),0,gate["center"].Value<float>("z"));
        static JObject Layout() => JObject.Parse(File.ReadAllText(Repository+"/data/kromka/stvor-infrastructure-layout.json"));
        [MenuItem("Realm of Ashes/Stvor/Measure gate defence assets (read only)")]
        public static void Measure()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first"); Directory.CreateDirectory(Work);
            var scene = SceneManager.GetActiveScene(); Need(scene.path==ScenePath,"Open saved Stvor");
            var location = scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var filter=location.GroundRenderer.GetComponent<MeshFilter>(); var ground = new RoaMeshSurfaceHeight(filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray(),filter.sharedMesh.triangles);
            var preview=EditorSceneManager.NewPreviewScene(); var assets=new JArray();
            try {
                foreach(string name in new[]{"SM_Prop_Sandbag_Wall_01","SM_Prop_Sandbag_Wall_02","SM_Prop_Sandbag_Wall_03"}) {
                    var native=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Assets+name+".prefab"),preview);
                    assets.Add(new JObject { ["prefab"]=name,["bounds"]=B(BoundsOf(native)),["scale"]=V(native.transform.localScale) }); Object.DestroyImmediate(native);
                }
            } finally { EditorSceneManager.ClosePreviewScene(preview); }
            var gates = new JArray();
            foreach(var gate in Layout()["gates"].OfType<JObject>()) {
                string direction=gate.Value<string>("direction"); var inward=Inward(direction); var tangent=Vector3.Cross(Vector3.up,inward); var c=Center(gate); var samples=new JArray();
                foreach(float side in new[]{-1f,1f}) foreach(float along in new[]{-2f,0,2f,4f,7f}) {
                    var p=c+tangent*side*(gate.Value<float>("clearWidth")/2+1.8f)+inward*along;
                    Need(ground.TryHeight(p.x,p.z,out float h),"No gate soil"); samples.Add(new JObject{["side"]=side,["along"]=along,["position"]=V(new Vector3(p.x,h,p.z))});
                }
                gates.Add(new JObject{["direction"]=direction,["samples"]=samples});
            }
            File.WriteAllText(Work+"/measurement.json",new JObject{["assets"]=assets,["gates"]=gates}.ToString());
            Debug.Log("[STVOR GATES] Native sandbag bounds and actual gate soils measured without scene edits");
        }
    }
}
#endif
