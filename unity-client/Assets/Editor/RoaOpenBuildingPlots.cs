#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Kromka.Authoring;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaOpenBuildingPlots
    {
        const string Work="D:/FOnline-work-runtime/open-building-plots";
        static readonly string[] Cities={"settlement","caravanCamp","scrapTown","relayStation","sluiceCity","secondHaven"};
        static void Need(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        [MenuItem("Realm of Ashes/Cities/Open building plots (save six scenes)")]
        public static void Apply()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");
            var setup=EditorSceneManager.GetSceneManagerSetup();Need(setup.All(s=>!UnityEngine.SceneManagement.SceneManager.GetSceneByPath(s.path).isDirty),"Save editor changes first");
            Directory.CreateDirectory(Work+"/before-scenes");var result=new JArray();
            try{
                foreach(string id in Cities){
                    string path="Assets/Scenes/Kromka/Locations/"+id+".unity",dataPath="../data/locations/"+id+".json";
                    if(!File.Exists(Work+"/before-scenes/"+id+".unity"))File.Copy(path,Work+"/before-scenes/"+id+".unity");
                    var data=JObject.Parse(File.ReadAllText(dataPath));Need(!data["objects"].Any(o=>Regex.IsMatch(o.Value<string>("id"),@"^plot_\d+_(edge|fence|post)")),"Authored fence cleanup must be applied first");
                    var scene=EditorSceneManager.OpenScene(path);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                    var removed=new JArray();foreach(var m in markers.Where(m=>Regex.IsMatch(m.StableObjectId,@"^plot_\d+_(edge|fence|post)"))){removed.Add(m.StableObjectId);Object.DestroyImmediate(m.gameObject);}
                    var filter=location.GroundRenderer.GetComponent<MeshFilter>();var ground=new RoaMeshSurfaceHeight(filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray(),filter.sharedMesh.triangles);var moved=new JArray();
                    foreach(var row in data["objects"].OfType<JObject>().Where(o=>o["interactive"]?.Value<string>("kind")=="plotBoard")){
                        string board=row.Value<string>("id");var m=markers.Single(p=>p!=null&&p.StableObjectId==board);var p=row["position"];var previous=m.transform.position;var placement=m.GetComponent<RoaTerrainPlacement>();float originOffset=previous.y-(placement?.GroundOffset??0);
                        var rotation=row["rotation"];m.transform.rotation=Quaternion.Euler(rotation.Value<float>("x")*Mathf.Rad2Deg,rotation.Value<float>("y")*Mathf.Rad2Deg,rotation.Value<float>("z")*Mathf.Rad2Deg);
                        float x=p.Value<float>("x"),z=p.Value<float>("z");Need(ground.TryHeight(x,z,out float y),"Board outside saved ground: "+id+"/"+board);m.transform.position=new Vector3(x,y,z);if(placement!=null)placement.GroundOffset=y-originOffset;row["position"]["y"]=y;
                        Physics.SyncTransforms();var bounds=m.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&!(r is ParticleSystemRenderer)).Select(r=>r.bounds).Concat(m.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger).Select(c=>c.bounds)).ToArray();Need(bounds.Length>0,"Board is invisible");var b=bounds[0];foreach(var item in bounds.Skip(1))b.Encapsulate(item);
                        string plot=row["interactive"].Value<string>("plotId");var floor=data["objects"].Single(o=>o.Value<string>("id")==plot+"_ground");var fp=floor["position"];float hx=floor["footprint"].Value<float>("x")*.5f,hz=floor["footprint"].Value<float>("z")*.5f;
                        Need(b.min.x>=fp.Value<float>("x")-hx-.02f&&b.max.x<=fp.Value<float>("x")+hx+.02f&&b.min.z>=fp.Value<float>("z")-hz-.02f&&b.max.z<=fp.Value<float>("z")+hz+.02f,"Native board crosses plot boundary: "+id+"/"+board);
                        moved.Add(new JObject{["id"]=board,["x"]=x,["y"]=y,["z"]=z,["width"]=b.size.x,["depth"]=b.size.z});
                    }
                    Need(moved.Count==32,"Missing plot boards: "+id);location.RebuildIndex();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"Could not save city: "+id);File.WriteAllText(dataPath,data.ToString()+"\n");
                    EditorSceneManager.OpenScene(path);Need(!Object.FindFirstObjectByType<RoaUnityLocationScene>().GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Any(m=>Regex.IsMatch(m.StableObjectId,@"^plot_\d+_(edge|fence|post)")),"Fence survived saved reopen");
                    result.Add(new JObject{["city"]=id,["removed"]=removed,["boards"]=moved,["savedReopened"]=true});File.WriteAllText(Work+"/native-scenes.json",new JObject{["status"]="RUNNING",["cities"]=result}.ToString());
                }
                File.WriteAllText(Work+"/native-scenes.json",new JObject{["status"]="PASS",["cities"]=result}.ToString());
            }finally{EditorSceneManager.RestoreSceneManagerSetup(setup);GC.Collect();}
        }
    }
}
#endif
