#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Read-only replay of the native public AccessGrid contract, with measured cut and floor ownership.</summary>
    public static class RoaStvorAccessConnectivityDiagnostic
    {
        const string Work="D:/FOnline-work-runtime/stvor-infrastructure/access-connectivity";
        const int Side=161;const float Half=80;const float Slope=50;
        sealed class Floor {public string id,path;public RoaMeshSurfaceHeight mesh;}
        static JObject P(Vector2 p)=>new JObject{{"x",p.x},{"z",p.y}};
        static Vector2 At(int i)=>new Vector2(i%Side-Half,i/Side-Half);
        static IEnumerable<int> Adjacent(int i){int x=i%Side,z=i/Side;for(int dz=-1;dz<=1;dz++)for(int dx=-1;dx<=1;dx++){int xx=x+dx,zz=z+dz;if(dx==0&&dz==0||xx<0||zz<0||xx>=Side||zz>=Side)continue;yield return zz*Side+xx;}}
        static string Owner(Collider c){var marker=c.GetComponentInParent<KromkaPlacedObjectAuthoring>();return marker!=null?marker.StableObjectId:c.transform.root.name+"/"+c.name;}
        [MenuItem("Realm of Ashes/Stvor/Diagnose access connectivity (read only)")]
        public static void Run()
        {
            Directory.CreateDirectory(Work);try
            {
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                if(!EditorApplication.isPlaying && (location==null||!location.gameObject.scene.path.EndsWith("/sluiceCity.unity",StringComparison.Ordinal)))
                {
                    for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                        if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes before inspecting Stvor");
                    UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/sluiceCity.unity");
                    location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                }
                if(location==null||!location.gameObject.scene.path.EndsWith("/sluiceCity.unity",StringComparison.Ordinal))throw new InvalidOperationException("Load Stvor before its connectivity diagnostic");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));var city=JObject.Parse(File.ReadAllText(repository+"/data/locations/sluiceCity.json"));var blueprint=JObject.Parse(File.ReadAllText(repository+"/data/kromka/stvor-infrastructure-layout.json"));
                var groundFilter=location.GroundRenderer.GetComponent<MeshFilter>();var source=RoaStvorFixtureMountAudit.Read(groundFilter.sharedMesh);var ground=new RoaMeshSurfaceHeight(source.vertices.Select(groundFilter.transform.TransformPoint).ToArray(),source.indices);
                var floors=new List<Floor>();foreach(var floor in location.GetComponentsInChildren<RoaAuthoredWalkFloor>(true).Where(f=>f.isActiveAndEnabled))
                {
                    var filter=floor.GetComponent<MeshFilter>();if(filter==null||filter.sharedMesh==null)throw new InvalidOperationException("Native authored floor mesh missing");var data=RoaStvorFixtureMountAudit.Read(filter.sharedMesh);var marker=floor.GetComponentInParent<KromkaPlacedObjectAuthoring>();
                    floors.Add(new Floor{id=marker==null?floor.name:marker.StableObjectId,path=floor.name,mesh=new RoaMeshSurfaceHeight(data.vertices.Select(filter.transform.TransformPoint).ToArray(),data.indices)});
                }
                var profile=new RoaRuntimeSectorCatalog().Find("sluiceCity");float radius=RoaPlayerController.AuthoritativeCollisionRadius;float limit=Mathf.Tan(Slope*Mathf.Deg2Rad);
                (float ground,float height,string floor) Height(Vector2 p)
                {
                    if(!ground.TryHeight(p.x,p.y,out float g))throw new InvalidOperationException("No actual native ground at "+p);float h=g;string owner="saved-ground";foreach(var f in floors)if(f.mesh.TryHeight(p.x,p.y,out float y)&&y>h){h=y;owner=f.id+"/"+f.path;}return(g,h,owner);
                }
                Collider[] Blockers(Vector2 p,float height)=>Physics.OverlapCapsule(new Vector3(p.x,height+radius+.08f,p.y),new Vector3(p.x,height+RoaGameBootstrap.PlayerHeight-radius,p.y),radius,~0,QueryTriggerInteraction.Ignore).Where(c=>c.GetComponentInParent<RoaPlayerController>()==null&&c.name!="CityPublicActualController").ToArray();
                bool Open(Vector2 p){if(Mathf.Abs(p.x)>80.001f||Mathf.Abs(p.y)>80.001f||RoaSectorSurface.IsWaterAt(profile,p.x,p.y,radius))return false;var h=Height(p);return Blockers(p,h.height).Length==0;}
                bool Segment(Vector2 a,Vector2 b){int n=Mathf.Max(1,Mathf.CeilToInt(Vector2.Distance(a,b)/.2f));float last=Height(a).height;for(int k=1;k<=n;k++){var q=Vector2.Lerp(a,b,k/(float)n);if(!Open(q))return false;float h=Height(q).height;if(Mathf.Abs(h-last)>limit*Vector2.Distance(a,b)/n+.02f)return false;last=h;}return true;}
                var open=new bool[Side*Side];var heights=new float[open.Length];var owners=new string[open.Length];var components=Enumerable.Repeat(-1,open.Length).ToArray();Physics.SyncTransforms();
                for(int i=0;i<open.Length;i++){var p=At(i);var h=Height(p);heights[i]=h.height;owners[i]=h.floor;open[i]=Open(p);}
                var counts=new List<int>();for(int first=0;first<open.Length;first++)if(open[first]&&components[first]<0)
                {
                    int component=counts.Count,count=0;var queue=new Queue<int>();queue.Enqueue(first);components[first]=component;
                    while(queue.Count>0){int i=queue.Dequeue();count++;foreach(int next in Adjacent(i)){if(!open[next]||components[next]>=0)continue;int dx=next%Side-i%Side,dz=next/Side-i/Side;if(dx!=0&&dz!=0&&(!open[i/Side*Side+next%Side]||!open[next/Side*Side+i%Side]))continue;if(Mathf.Abs(heights[next]-heights[i])>limit*Mathf.Sqrt(dx*dx+dz*dz))continue;components[next]=component;queue.Enqueue(next);}}counts.Add(count);
                }
                var spawn=new Vector2(city["spawn"].Value<float>("x"),city["spawn"].Value<float>("z"));int start=Enumerable.Range(0,open.Length).Where(i=>open[i]&&Vector2.Distance(At(i),spawn)<=2&&Segment(spawn,At(i))).OrderBy(i=>(At(i)-spawn).sqrMagnitude).DefaultIfEmpty(-1).First();int spawnComponent=start<0?-1:components[start];
                var services=new JArray();var targetComponents=new HashSet<int>();foreach(string id in new[]{"marina_velskaya","faction_registrar","auctioneer","repairman"})
                {
                    var row=city["objects"].OfType<JObject>().Single(r=>r.Value<string>("id")==id);var target=new Vector2(row["position"].Value<float>("x"),row["position"].Value<float>("z"));var samples=new JArray();
                    for(int k=0;k<24;k++){var p=target+new Vector2(Mathf.Cos(k*Mathf.PI/12),Mathf.Sin(k*Mathf.PI/12))*1.2f;var h=Height(p);var cells=Enumerable.Range(0,open.Length).Where(i=>open[i]&&Vector2.Distance(At(i),p)<=1.5f&&Segment(At(i),p)).Select(i=>components[i]).Distinct().ToArray();foreach(int c in cells)targetComponents.Add(c);samples.Add(new JObject{{"point",P(p)},{"ground",h.ground},{"height",h.height},{"floorOwner",h.floor},{"open",Open(p)},{"blockers",new JArray(Blockers(p,h.height).Select(Owner))},{"connectedComponents",new JArray(cells)}});}
                    services.Add(new JObject{{"id",id},{"target",P(target)},{"annulusSamples",samples}});
                }
                var cut=new JArray();foreach(int i in Enumerable.Range(0,open.Length).Where(i=>components[i]==spawnComponent))foreach(int next in Adjacent(i))
                {
                    if(components[next]==spawnComponent)continue;float distance=Vector2.Distance(At(i),At(next));var h=Height(At(next));
                    cut.Add(new JObject{{"from",P(At(i))},{"to",P(At(next))},{"toComponent",components[next]},{"fromHeight",heights[i]},{"toHeight",heights[next]},{"heightDifference",Mathf.Abs(heights[next]-heights[i])},{"permittedRise",limit*distance},{"fromFloor",owners[i]},{"toFloor",owners[next]},{"toGround",h.ground},{"toOpen",open[next]},{"blockers",new JArray(Blockers(At(next),heights[next]).Select(Owner))}});
                }
                var crossings=new JArray();foreach(var route in blueprint["pedestrianRoutes"].OfType<JObject>())foreach(var link in (route["crossingLinks"] as JArray??new JArray()).OfType<JObject>())
                {
                    var points=link["points"].OfType<JObject>().Select(p=>new Vector2(p.Value<float>("x"),p.Value<float>("z"))).ToArray();var samples=new JArray();Vector2? last=null;float previous=0;
                    for(int i=1;i<points.Length;i++){int steps=Mathf.CeilToInt(Vector2.Distance(points[i-1],points[i])/.1f);for(int j=i==1?0:1;j<=steps;j++){var p=Vector2.Lerp(points[i-1],points[i],j/(float)steps);var h=Height(p);samples.Add(new JObject{{"point",P(p)},{"ground",h.ground},{"height",h.height},{"floorOwner",h.floor},{"open",Open(p)},{"riseFromPrevious",last.HasValue?Mathf.Abs(h.height-previous):0},{"allowedRise",last.HasValue?limit*Vector2.Distance(last.Value,p)+.02f:0},{"blockers",new JArray(Blockers(p,h.height).Select(Owner))}});last=p;previous=h.height;}}
                    crossings.Add(new JObject{{"id",link["id"].DeepClone()},{"surface",link["surface"].DeepClone()},{"samples",samples}});
                }
                var report=new JObject{{"status","MEASURED_READ_ONLY_NOT_MOVEMENT_ACCEPTED"},{"playing",EditorApplication.isPlaying},{"heightSource","Actual saved native ground plus maximum actual explicit floor, same policy as public AccessGrid"},{"ignoredBodies","Only the live player controller; the acceptance probe disables that body before AccessGrid"},{"spawn",P(spawn)},{"spawnOpen",Open(spawn)},{"spawnComponent",spawnComponent},{"componentSizes",new JArray(counts)},{"services",services},{"spawnFrontier",cut},{"crossingLinks",crossings},{"grid",new JArray(Enumerable.Range(0,open.Length).Select(i=>new JObject{{"x",At(i).x},{"z",At(i).y},{"open",open[i]},{"component",components[i]},{"height",heights[i]},{"floor",owners[i]}}))}};
                File.WriteAllText(Work+"/diagnostic.json",report.ToString());Debug.Log("[STVOR ACCESS DIAGNOSTIC] Read-only component/cut/actual-floor report ready; spawn component "+spawnComponent+", "+counts.Count+" components");
            }
            catch(Exception error){File.WriteAllText(Work+"/diagnostic-error.json",new JObject{{"status","FAIL"},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
        }
    }
}
#endif
