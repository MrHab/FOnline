#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Kromka.Authoring;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorStreetProfiles
    {
        internal const string Work="D:/FOnline-work-runtime/stvor-street-profiles";
        const string CityScene="Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        static JObject V(Vector3 v)=>new JObject{["x"]=v.x,["y"]=v.y,["z"]=v.z};
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
        [MenuItem("Realm of Ashes/Stvor/Release unused street authoring buffers")]
        public static void ReleaseBuffers(){GC.Collect();EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();}
        public static void ApplyFromSavedScene(){EditorSceneManager.OpenScene(CityScene);Apply();}
        [MenuItem("Realm of Ashes/Stvor/Measure street crossfalls (read only)")]
        public static void Measure()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");Directory.CreateDirectory(Work);
            if(!File.Exists(Work+"/before.unity")){File.Copy(CityScene,Work+"/before.unity");File.Copy("../data/locations/sluiceCity.json",Work+"/before-city.json");File.Copy("../data/kromka/stvor-infrastructure-layout.json",Work+"/before-layout.json");}
            var scene=EditorSceneManager.OpenPreviewScene(CityScene);
            try{
                var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();var f=location.GroundRenderer.GetComponent<MeshFilter>();var vs=f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray();var ids=f.sharedMesh.triangles;
                var ground=new RoaMeshSurfaceHeight(vs,ids);var rows=new JArray();
                var profiles=JObject.Parse(File.ReadAllText("../data/kromka/sector-surfaces.json"));var roads=(JArray)profiles["profiles"].Single(p=>p.Value<string>("locationId")=="sluiceCity")["roads"];var layout=JObject.Parse(File.ReadAllText("../data/kromka/stvor-infrastructure-layout.json"));
                void Route(string id,JArray points,float width,string kind){var samples=new JArray();for(int i=1;i<points.Count;i++){var a=points[i-1];var b=points[i];var start=new Vector2(a.Value<float>("x"),a.Value<float>("z"));var end=new Vector2(b.Value<float>("x"),b.Value<float>("z"));var d=end-start;float length=d.magnitude;if(length<.001f)continue;var n=new Vector2(-d.y,d.x)/length;int count=Mathf.Max(1,Mathf.CeilToInt(length));for(int k=0;k<count;k++){var p=Vector2.Lerp(start,end,k/(float)count);var left=p+n*width/2;var right=p-n*width/2;if(ground.TryHeight(p.x,p.y,out float h)&&ground.TryHeight(left.x,left.y,out float l)&&ground.TryHeight(right.x,right.y,out float r))samples.Add(new JObject{["x"]=p.x,["z"]=p.y,["y"]=h,["nx"]=n.x,["nz"]=n.y,["leftY"]=l,["rightY"]=r,["crossfall"]=Mathf.Abs(l-r)/width});}}rows.Add(new JObject{["id"]=id,["kind"]=kind,["width"]=width,["samples"]=samples});}
                foreach(var r in roads.OfType<JObject>())Route(r.Value<string>("id"),(JArray)r["points"],r.Value<float>("halfWidth")*2,"road");
                foreach(var r in layout["pedestrianRoutes"].OfType<JObject>().Where(r=>r.Value<string>("surface")!="existing-ground")){var segments=r["segments"] as JArray;if(segments!=null)foreach(var s in segments.OfType<JObject>())Route(r.Value<string>("id"),(JArray)s["points"],s.Value<float?>("width")??r.Value<float>("width"),"walk");else Route(r.Value<string>("id"),(JArray)r["points"],r.Value<float>("width"),"walk");}
                File.WriteAllText(Work+"/measurement.json",new JObject{["routes"]=rows,["groundAsset"]=AssetDatabase.GetAssetPath(f.sharedMesh),["sceneDirty"]=UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty}.ToString());
                File.WriteAllText(Work+"/ground.json",new JObject{["vertices"]=new JArray(vs.Select(V)),["indices"]=new JArray(ids)}.ToString(Formatting.None));
                var objects=new JArray(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.gameObject.activeInHierarchy).Select(m=>new JObject{["id"]=m.StableObjectId,["position"]=V(m.transform.position),["bounds"]=new JArray(m.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger).Select(c=>new JObject{["min"]=V(c.bounds.min),["max"]=V(c.bounds.max)}))}));File.WriteAllText(Work+"/objects.json",objects.ToString(Formatting.None));
            }finally{EditorSceneManager.ClosePreviewScene(scene);}
        }
    }
}
#endif
