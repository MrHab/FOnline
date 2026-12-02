using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Capture all six actual saved floors first; then apply each owner. The same
    // common-space tube is clipped into both owners, including its circular cuts.
    // This producer does not publish the returned authoritative pipe overrides.
    public static class RoaCascadeTrunkBurial
    {
        const string RootName="CascadeTrunks_AUTHORED";
        const double Cover=1.2/160, Margin=.025/160, Bin=.05;
        const int Sides=12;
        static readonly string[] Scope={"z_10_02","z_10_03","z_11_10","z_11_11","z_11_12","z_11_13"};
        static readonly Dictionary<string,string[]> Expected=new Dictionary<string,string[]> {
            ["z_10_02"]=new[]{"clanFortZero_zero_treatment_pressure_main_1","clanFortZero_zero_treatment_pressure_main_2","clanFortZero_zero_treatment_pressure_main_3","clanFortZero_zero_treatment_pressure_main_4"},
            ["z_10_03"]=new[]{"clanFortZero_zero_treatment_pressure_main_4"},
            ["z_11_10"]=new[]{"clanHydroNode2_river_penstock_1"},["z_11_11"]=new[]{"clanHydroNode2_river_penstock_1"},
            ["z_11_12"]=new[]{"clanHydroNode2_river_penstock_1"},["z_11_13"]=new[]{"clanHydroNode2_river_penstock_1"}
        };
        sealed class Triangle { public double x0,x1,z0,z1,h; }
        sealed class Floor { public RoaSectorSurface.Profile p; public string stamp; public Dictionary<string,List<Triangle>> bins=new Dictionary<string,List<Triangle>>(); }
        sealed class Node { public Vector2 q; public double h=double.PositiveInfinity; public List<Node> adjacent=new List<Node>(); public Vector3[] ring; }
        sealed class Edge { public Node a,b; public string route; public float radius; }
        static readonly Dictionary<string,Floor> Floors=new Dictionary<string,Floor>();
        static readonly Dictionary<string,Node> Nodes=new Dictionary<string,Node>();
        static readonly List<Edge> Edges=new List<Edge>();
        static readonly Dictionary<string,Vector3> Terminals=new Dictionary<string,Vector3>();
        static bool prepared;
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static string Hash(string s){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s))).Replace("-","").ToLowerInvariant();}
        static Vector2 Common(RoaSectorSurface.Profile p,float x,float z)=>new Vector2((p.mapMinX+(x/p.width+.5f)*p.mapSpan)*.1f,-(p.mapMinY+(.5f-z/p.depth)*p.mapSpan)*.1f);
        static Vector3 Common(RoaSectorSurface.Profile p,RoaSectorSurface.Point q){var at=Common(p,q.x,q.z);return new Vector3(at.x,p.datum+q.h/p.gain,at.y);}
        static Vector3 Local(RoaSectorSurface.Profile p,Vector3 q)=>new Vector3((q.x/.1f-p.mapMinX)/p.mapSpan*p.width-p.width/2,(q.y-p.datum)*p.gain,(p.mapMinY+p.mapSpan/2+q.z/.1f)/p.mapSpan*p.depth);
        static string Key(Vector2 q)=>Math.Round(q.x,6).ToString("F6",System.Globalization.CultureInfo.InvariantCulture)+","+Math.Round(q.y,6).ToString("F6",System.Globalization.CultureInfo.InvariantCulture);
        static string Family(string id)=>id.StartsWith("clanFortZero_",StringComparison.Ordinal)?"pressure":"penstock";
        static float Radius(string id)=>Family(id)=="pressure"?.22f:.32f;
        static string Stamp(MeshCollider c)=>Hash(JsonConvert.SerializeObject(new {v=c.sharedMesh.vertices.Select(v=>new[]{v.x,v.y,v.z}),t=c.sharedMesh.triangles,m=Enumerable.Range(0,16).Select(i=>c.transform.localToWorldMatrix[i])}));
        static MeshCollider Ground(RoaUnityLocationScene location,RoaSectorSurface.Profile p){Need(location!=null&&location.LocationId==p.locationId&&Scope.Contains(p.zoneId),"Wrong trunk owner");var c=location.GroundRenderer?.GetComponent<MeshCollider>();Need(c!=null&&c.enabled&&!c.isTrigger&&c.sharedMesh!=null&&AssetDatabase.Contains(c.sharedMesh),"Actual saved ground collider required "+p.zoneId);Need(p.width==320&&p.depth==320&&p.gain==160&&p.mapSpan==20,"Unknown trunk native frame");return c;}
        public static void Reset(){Floors.Clear();Nodes.Clear();Edges.Clear();Terminals.Clear();prepared=false;}
        public static void CaptureLocation(RoaUnityLocationScene location,RoaSectorSurface.Profile p)
        {
            Need(!prepared&&!Floors.ContainsKey(p.zoneId),"Reset and capture each trunk owner exactly once");var ground=Ground(location,p);var f=new Floor{p=p,stamp=Stamp(ground)};
            var v=ground.sharedMesh.vertices.Select(ground.transform.TransformPoint).ToArray();var ids=ground.sharedMesh.triangles;
            for(int i=0;i<ids.Length;i+=3){var a=v[ids[i]];var b=v[ids[i+1]];var c=v[ids[i+2]];var aa=Common(p,a.x,a.z);var bb=Common(p,b.x,b.z);var cc=Common(p,c.x,c.z);if(Math.Abs((bb.x-aa.x)*(cc.y-aa.y)-(bb.y-aa.y)*(cc.x-aa.x))<1e-13)continue;
                var t=new Triangle{x0=Math.Min(aa.x,Math.Min(bb.x,cc.x)),x1=Math.Max(aa.x,Math.Max(bb.x,cc.x)),z0=Math.Min(aa.y,Math.Min(bb.y,cc.y)),z1=Math.Max(aa.y,Math.Max(bb.y,cc.y)),h=p.datum+Math.Min(a.y,Math.Min(b.y,c.y))/p.gain};
                for(int x=(int)Math.Floor(t.x0/Bin);x<=(int)Math.Floor(t.x1/Bin);x++)for(int z=(int)Math.Floor(t.z0/Bin);z<=(int)Math.Floor(t.z1/Bin);z++){string k=x+","+z;if(!f.bins.TryGetValue(k,out var list))f.bins[k]=list=new List<Triangle>();list.Add(t);}}
            Floors.Add(p.zoneId,f);
        }
        static double Minimum(Node a,Node b,double radius)
        {
            double x0=Math.Min(a.q.x,b.q.x)-radius,x1=Math.Max(a.q.x,b.q.x)+radius,z0=Math.Min(a.q.y,b.q.y)-radius,z1=Math.Max(a.q.y,b.q.y)+radius,low=double.PositiveInfinity;
            foreach(var f in Floors.Values)for(int x=(int)Math.Floor(x0/Bin);x<=(int)Math.Floor(x1/Bin);x++)for(int z=(int)Math.Floor(z0/Bin);z<=(int)Math.Floor(z1/Bin);z++)if(f.bins.TryGetValue(x+","+z,out var list))foreach(var t in list)if(t.x1>=x0&&t.x0<=x1&&t.z1>=z0&&t.z0<=z1)low=Math.Min(low,t.h);
            Need(!double.IsInfinity(low),"Missing actual saved floor beneath trunk");return low;
        }
        static void Prepare()
        {
            Need(Floors.Count==Scope.Length&&Scope.All(Floors.ContainsKey),"Capture all six native trunk floors before applying");var seen=new HashSet<string>();
            Node At(string family,Vector2 q){string key=family+"/"+Key(q);if(!Nodes.TryGetValue(key,out var n)){var parts=Key(q).Split(',');n=new Node{q=new Vector2(float.Parse(parts[0],System.Globalization.CultureInfo.InvariantCulture),float.Parse(parts[1],System.Globalization.CultureInfo.InvariantCulture))};Nodes.Add(key,n);}return n;}
            foreach(var f in Floors.Values)foreach(string id in Expected[f.p.zoneId]){var r=f.p.processPipes.Single(x=>x.id==id);Need(Math.Abs(r.halfWidth-Radius(id))<1e-6&&r.points?.Length>1,"Altered source trunk "+id);string family=Family(id);for(int i=1;i<r.points.Length;i++){var a=At(family,Common(f.p,r.points[i-1].x,r.points[i-1].z));var b=At(family,Common(f.p,r.points[i].x,r.points[i].z));if(a==b)continue;string ka=family+"/"+Key(a.q),kb=family+"/"+Key(b.q);string edge=StringComparer.Ordinal.Compare(ka,kb)<0?ka+"|"+kb:kb+"|"+ka;if(!seen.Add(edge))continue;Edges.Add(new Edge{a=a,b=b,route=id,radius=Radius(id)});if(!a.adjacent.Contains(b))a.adjacent.Add(b);if(!b.adjacent.Contains(a))b.adjacent.Add(a);}}
            foreach(var e in Edges){double h=Minimum(e.a,e.b,e.radius/160)-e.radius/160-Cover-Margin;e.a.h=Math.Min(e.a.h,h);e.b.h=Math.Min(e.b.h,h);}
            // Lower-only grade envelope; no excavation or water modification.
            var queue=new Queue<Node>(Nodes.Values);while(queue.Count>0){var a=queue.Dequeue();foreach(var b in a.adjacent){double upper=a.h+.25*Vector2.Distance(a.q,b.q);if(b.h>upper+1e-10){b.h=upper;queue.Enqueue(b);}}}
            foreach(var n in Nodes.Values){Need(n.adjacent.Count>=1&&n.adjacent.Count<=2,"Ambiguous source trunk junction");var tangent=n.adjacent.Count==2?new Vector3(n.adjacent[1].q.x-n.adjacent[0].q.x,(float)(n.adjacent[1].h-n.adjacent[0].h),n.adjacent[1].q.y-n.adjacent[0].q.y):new Vector3(n.adjacent[0].q.x-n.q.x,(float)(n.adjacent[0].h-n.h),n.adjacent[0].q.y-n.q.y);tangent.Normalize();var side=Vector3.Cross(Vector3.up,tangent).normalized;if(side.sqrMagnitude<.1f)side=Vector3.right;var up=Vector3.Cross(tangent,side).normalized;float radius=Nodes.First(pair=>pair.Value==n).Key.StartsWith("pressure/",StringComparison.Ordinal)?.22f/160:.32f/160;n.ring=Enumerable.Range(0,Sides).Select(i=>new Vector3(n.q.x,(float)n.h,n.q.y)+(side*Mathf.Cos(i*2*Mathf.PI/Sides)+up*Mathf.Sin(i*2*Mathf.PI/Sides))*radius).ToArray();}
            AddTerminal("z_10_02",Expected["z_10_02"][0],true);AddTerminal("z_10_03",Expected["z_10_03"][0],false);AddTerminal("z_11_13",Expected["z_11_13"][0],true);AddTerminal("z_11_10",Expected["z_11_10"][0],false);prepared=true;
        }
        static void AddTerminal(string zone,string id,bool start){var f=Floors[zone];var r=f.p.processPipes.Single(x=>x.id==id);var at=Common(f.p,start?r.points[0]:r.points.Last());string key=Family(id)+"/"+Key(new Vector2(at.x,at.z));Need(Nodes.ContainsKey(key)&&Nodes[key].adjacent.Count==1,"Source terminal is not a unique trunk end "+id);Terminals.Add(key,at);}
        static List<Vector3> Clip(List<Vector3> poly,int axis,float value,bool less){var output=new List<Vector3>();for(int i=0;i<poly.Count;i++){var a=poly[i];var b=poly[(i+1)%poly.Count];bool ia=less?a[axis]<=value:a[axis]>=value,ib=less?b[axis]<=value:b[axis]>=value;if(ia)output.Add(a);if(ia!=ib)output.Add(Vector3.Lerp(a,b,(value-a[axis])/(b[axis]-a[axis])));}return output;}
        static Mesh Tube(RoaSectorSurface.Profile p,IEnumerable<Edge> edges)
        {
            var v=new List<Vector3>();var triangles=new List<int>();void Triangle(Vector3 a,Vector3 b,Vector3 c){var poly=new List<Vector3>{Local(p,a),Local(p,b),Local(p,c)};foreach(var cut in new[]{(0,-p.width/2,false),(0,p.width/2,true),(2,-p.depth/2,false),(2,p.depth/2,true)})poly=Clip(poly,cut.Item1,cut.Item2,cut.Item3);for(int j=1;j<poly.Count-1;j++)foreach(var q in new[]{poly[0],poly[j],poly[j+1]}){triangles.Add(v.Count);v.Add(q);}}
            foreach(var e in edges)for(int i=0;i<Sides;i++){int j=(i+1)%Sides;Triangle(e.a.ring[i],e.b.ring[i],e.a.ring[j]);Triangle(e.a.ring[j],e.b.ring[i],e.b.ring[j]);}Need(v.Count>0,"Empty owned buried trunk");var m=new Mesh{name="BuriedTrunk_"+p.zoneId,indexFormat=IndexFormat.UInt32};m.SetVertices(v);m.SetTriangles(triangles,0);m.RecalculateNormals();m.RecalculateBounds();return m;
        }
        static object Override(RoaSectorSurface.Profile p,RoaSectorSurface.Route r)
        {
            var points=new List<object>();foreach(var q in r.points){var common=Common(p,q.x,q.z);string key=Family(r.id)+"/"+Key(common);var n=Nodes[key];var local=Local(p,new Vector3(n.q.x,(float)n.h,n.q.y));points.Add(new{x=local.x,z=local.z,h=local.y});}
            string first=Family(r.id)+"/"+Key(Common(p,r.points[0].x,r.points[0].z)),last=Family(r.id)+"/"+Key(Common(p,r.points.Last().x,r.points.Last().z));if(Terminals.TryGetValue(first,out var a)){var q=Local(p,a);points.Insert(0,new{x=q.x,z=q.z,h=q.y});}if(Terminals.TryGetValue(last,out var b)){var q=Local(p,b);points.Add(new{x=q.x,z=q.z,h=q.y});}
            return new{id=r.id,style="process",halfWidth=r.halfWidth,points,supports=Array.Empty<object>()};
        }
        public static object ApplyToLocation(RoaUnityLocationScene location,RoaSectorSurface.Profile p)
        {
            if(!prepared)Prepare();var ground=Ground(location,p);Need(Floors[p.zoneId].stamp==Stamp(ground),"Native ground changed after trunk capture");var parent=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="SectorSurface_AUTHORED");Need(parent.position==Vector3.zero&&parent.rotation==Quaternion.identity&&parent.lossyScale==Vector3.one,"Unknown trunk authoring frame");var old=parent.Find(RootName);if(old!=null)Object.DestroyImmediate(old.gameObject);var host=new GameObject(RootName);host.transform.SetParent(parent,false);
            string file="Assets/Art/Kromka/SectorSurfaces/"+p.locationId+"_CascadeTrunks.asset";var bundle=AssetDatabase.LoadAssetAtPath<Mesh>(file);if(bundle==null){bundle=new Mesh{name="CascadeTrunksAssets_"+p.zoneId};AssetDatabase.CreateAsset(bundle,file);}else foreach(var part in AssetDatabase.LoadAllAssetsAtPath(file))if(part!=bundle)Object.DestroyImmediate(part,true);var material=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="CascadeTrunkSteel",color=new Color(.27f,.24f,.19f)};AssetDatabase.AddObjectToAsset(material,bundle);
            var owned=new HashSet<string>(Expected[p.zoneId]);var source=p.processPipes.Where(r=>owned.Contains(r.id)).ToArray();Need(source.Length==owned.Count,"Exact source trunk scope changed");var disabled=new List<string>();
            foreach(var r in source){var renderers=parent.GetComponentsInChildren<MeshRenderer>(true).Where(x=>x.name=="Pipeline_"+r.id&&x.transform.parent==parent).ToArray();Need(renderers.Length==1,"Missing/ambiguous source trunk "+r.id);renderers[0].enabled=false;foreach(var c in renderers[0].GetComponents<Collider>())c.enabled=false;disabled.Add(renderers[0].name);foreach(var stand in parent.GetComponentsInChildren<Transform>(true).Where(t=>t.name=="PipeSupport_"+r.id).ToArray()){foreach(var standRenderer in stand.GetComponents<Renderer>())standRenderer.enabled=false;foreach(var c in stand.GetComponents<Collider>())c.enabled=false;}}
            var mesh=Tube(p,Edges.Where(e=>owned.Contains(e.route)));AssetDatabase.AddObjectToAsset(mesh,bundle);var go=new GameObject("BuriedProcessTrunks");go.transform.SetParent(host.transform,false);go.AddComponent<MeshFilter>().sharedMesh=mesh;var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=false;double minimum=double.PositiveInfinity,maximum=0;int rays=0;
            foreach(var v in mesh.vertices){var bounds=ground.bounds;float x=Mathf.Clamp(v.x,bounds.min.x+.001f,bounds.max.x-.001f),z=Mathf.Clamp(v.z,bounds.min.z+.001f,bounds.max.z-.001f);Need(ground.Raycast(new Ray(new Vector3(x,bounds.max.y+5,z),Vector3.down),out var hit,bounds.size.y+15),"Native ground ray missed buried vertex");double depth=hit.point.y-v.y;Need(depth>=1.1999,"Insufficient actual native cover");minimum=Math.Min(minimum,depth);maximum=Math.Max(maximum,depth);rays++;}Need(maximum<=40,"Trunk burial exceeds 40 m review budget; inspect alignment");
            var terminals=new List<object>();foreach(var entry in Terminals){var n=Nodes[entry.Key];bool belongs=source.Any(r=>new[]{r.points[0],r.points.Last()}.Any(q=>Family(r.id)+"/"+Key(Common(p,q.x,q.z))==entry.Key));if(!belongs)continue;var a=Local(p,new Vector3(n.q.x,(float)n.h,n.q.y));var b=Local(p,entry.Value);Need(b.y>a.y,"Terminal buried below new trunk");float radius=entry.Key.StartsWith("pressure/",StringComparison.Ordinal)?.22f:.32f;var stub=GameObject.CreatePrimitive(PrimitiveType.Cylinder);stub.name="CascadeTerminalRiser_"+entry.Key.Replace('/','_');stub.transform.SetParent(host.transform,false);stub.transform.localPosition=(a+b)*.5f;stub.transform.localScale=new Vector3(radius*2,(b.y-a.y)*.5f,radius*2);stub.GetComponent<Renderer>().sharedMaterial=material;terminals.Add(new{id=entry.Key,lower=new[]{a.x,a.y,a.z},upper=new[]{b.x,b.y,b.z},radius});}
            Need(Stamp(ground)==Floors[p.zoneId].stamp,"Trunk producer modified actual ground");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(location.gameObject.scene);Need(EditorSceneManager.SaveScene(location.gameObject.scene),"Could not save buried trunk scene");Need(AssetDatabase.Contains(mesh),"Buried trunk mesh was not persisted");return new{schema="roa.cascadeTrunkNativeBurial.v1",zoneId=p.zoneId,locationId=p.locationId,asset=file,disabledOriginals=disabled,originalRouteIDs=source.Select(r=>r.id),physicalRadiusPreserved=true,minimumNativeCoverMetres=minimum,maximumNativeCoverMetres=maximum,nativeGroundSHA256=Floors[p.zoneId].stamp,buriedVertices=mesh.vertexCount,nativeGroundRays=rays,undergroundMeshRendererEnabled=renderer.enabled,terminalRisers=terminals,processPipesOverrides=source.Select(r=>Override(p,r)).ToArray(),requiresAuthoritativeOverridePublication=true,sourceCatalogMutated=false,visualAcceptance=false};
        }
    }
}
