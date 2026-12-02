#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Kromka;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static class RoaDamSafetyBaker
    {
        const string Folder="Assets/Art/Kromka/DamSafety";
        const string Output="D:/FOnline-work-runtime/dam-safety";
        internal static readonly string[] Zones={"z_09_13","z_10_13"};
        struct Edge {public Vector2 a,b;}
        static Vector2 XZ(Vector3 p)=>new Vector2(p.x,p.z);
        static float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;
        static bool Inside(Vector2 p,Vector2[] t)
        {
            float a=Cross(t[1]-t[0],p-t[0]),b=Cross(t[2]-t[1],p-t[1]),c=Cross(t[0]-t[2],p-t[2]);
            return a>=-.00001f&&b>=-.00001f&&c>=-.00001f||a<=.00001f&&b<=.00001f&&c<=.00001f;
        }
        static Mesh Store(Mesh mesh,string path)
        {
            var saved=AssetDatabase.LoadAssetAtPath<Mesh>(path);if(saved==mesh)return saved;
            if(saved==null){saved=Object.Instantiate(mesh);AssetDatabase.CreateAsset(saved,path);}
            else{EditorUtility.CopySerialized(mesh,saved);EditorUtility.SetDirty(saved);}return saved;
        }
        static Mesh Filter(Mesh mesh,Func<Vector3,Vector3,Vector3,bool> keep)
        {
            var result=Object.Instantiate(mesh);var v=mesh.vertices;var ids=mesh.triangles;var list=new List<int>();
            for(int i=0;i<ids.Length;i+=3)if(keep(v[ids[i]],v[ids[i+1]],v[ids[i+2]]))list.AddRange(new[]{ids[i],ids[i+1],ids[i+2]});
            result.triangles=list.ToArray();return result;
        }
        static bool Top(Vector3 a,Vector3 b,Vector3 c)=>Mathf.Abs(a.y-b.y)<.002f&&Mathf.Abs(a.y-c.y)<.002f&&Mathf.Abs(Cross(XZ(b-a),XZ(c-a)))>.00001f;
        [MenuItem("Realm of Ashes/Stvor/Repair dam railings and concrete overlap")]
        public static void Run()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before saving dam");
            var setup=EditorSceneManager.GetSceneManagerSetup();
            if(setup.Any(s=>s.isLoaded)&&Enumerable.Range(0,UnityEngine.SceneManagement.SceneManager.sceneCount).Any(i=>UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty))throw new InvalidOperationException("Save user scene changes first");
            Directory.CreateDirectory(Output);if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","DamSafety");
            var rows=new JArray();var blockers=new JObject();
            try
            {
                foreach(string id in Zones)
                {
                    string path=KromkaLocationSceneCatalog.ScenePath(id);File.Copy(path,Output+"/"+id+"-before.unity",true);
                    var scene=EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    JObject row=Apply(location);rows.Add(row);blockers[id]=row["rails"].DeepClone();
                    AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                    scene=EditorSceneManager.OpenScene(path);location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    var cap=location.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.name=="StvorDamCrestWalkSurface");
                    foreach(bool mobile in new[]{false,true})RoaDamGroundExposureBaker.Capture(scene,cap.bounds,id+"-safety"+(mobile?"-mobile":"-desktop")+".png",mobile);
                }
                File.WriteAllText(Output+"/applied.json",new JObject{["status"]="PASS_SAVED",["zones"]=rows}.ToString());
                File.WriteAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/stvor-dam-railings.json")),new JObject{["schema"]="roa.stvorDamRailings.v1",["zones"]=blockers}.ToString()+"\n");
            }
            finally{if(setup.Any(s=>s.isActive))EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }
        public static void SyncMapsAndCheckChat()
        {
            RoaStvorBank.AcceptCompletedBankBatch();
            RoaChatCanvasProbe.Run();RoaChatCanvasProbe.RunMobile();
            RoaDamGroundExposureBaker.SyncWorld();RoaDamGroundExposureBaker.RefreshMaps();
        }
        internal static JObject Apply(RoaUnityLocationScene location)
        {
            if(!Zones.Contains(location.LocationId))return null;
            var p=RoaSectorSurface.Find(location.LocationId);var root=location.transform.Find(RoaStvorHydraulicInfrastructure.RootName);
            if(root==null)return null;
            var stamp=location.GetComponent<RoaDamSafetySource>()??location.gameObject.AddComponent<RoaDamSafetySource>();
            var previous=root.GetComponent<RoaDamSafetySource>();
            if(previous!=null){EditorUtility.CopySerialized(previous,stamp);Object.DestroyImmediate(previous);}
            var cap=root.GetComponentsInChildren<MeshFilter>().Single(f=>f.name=="StvorDamCrestWalkSurface");
            var guard=root.GetComponentsInChildren<MeshFilter>().Single(f=>f.name=="StvorCrestGuards");
            stamp.OriginalCap=Store(cap.sharedMesh,Folder+"/"+p.zoneId+"-cap-source.asset");
            stamp.ZoneId=p.zoneId;stamp.HydraulicSource=root.GetComponent<RoaStvorHydraulicInfrastructure>().SourceFingerprint;
            stamp.AuthoredAccess=RoaDamSafetySource.AccessSignature(p);
            var runtime=RoaFiniteRoadFormation.DecodeProfile(File.ReadAllText("Assets/Resources/RealmOfAshes/RuntimeSectors/"+p.zoneId+".json"));
            stamp.RuntimeAccess=RoaDamSafetySource.AccessSignature(runtime);
            var banks=root.GetComponentsInChildren<MeshFilter>().Where(f=>f.name.StartsWith("StvorAbutment_")).OrderBy(f=>f.name).ToArray();
            stamp.OriginalGuards=Store(guard.sharedMesh==stamp.PreparedGuards&&stamp.OriginalGuards!=null?stamp.OriginalGuards:guard.sharedMesh,Folder+"/"+p.zoneId+"-guards-source.asset");
            var old=stamp.OriginalAbutments;stamp.OriginalAbutments=new Mesh[banks.Length];stamp.PreparedAbutments=new Mesh[banks.Length];
            var tops=new List<Mesh>();tops.Add(cap.sharedMesh);
            var cuts=RoaWorldSurfaceMeshClip.WaterFootprints(new[]{(cap.sharedMesh,cap.transform)},root);
            int removed=0;
            for(int i=0;i<banks.Length;i++)
            {
                // The native collider continues to reference the full prism source.
                var source=banks[i].GetComponent<MeshCollider>().sharedMesh;
                stamp.OriginalAbutments[i]=Store(source,Folder+"/"+p.zoneId+"-abutment-"+i+"-source.asset");
                Mesh top=Filter(source,Top),sides=Filter(source,(a,b,c)=>!Top(a,b,c));tops.Add(top);
                var clipped=RoaWorldSurfaceMeshClip.SubtractWater(top,banks[i].transform,root,cuts);
                var combined=new Mesh{indexFormat=IndexFormat.UInt32};combined.CombineMeshes(new[]{new CombineInstance{mesh=sides,transform=Matrix4x4.identity},new CombineInstance{mesh=clipped,transform=Matrix4x4.identity}},true,false);
                combined.name="StvorAbutmentSingleConcreteSurface";stamp.PreparedAbutments[i]=Store(combined,Folder+"/"+p.zoneId+"-abutment-"+i+".asset");
                banks[i].sharedMesh=stamp.PreparedAbutments[i];removed+=top.triangles.Length/3;
                Object.DestroyImmediate(sides);Object.DestroyImmediate(clipped);Object.DestroyImmediate(combined);
            }
            var polygons=new List<Vector2[]>();
            foreach(var top in tops){var v=top.vertices;var ids=top.triangles;for(int i=0;i<ids.Length;i+=3)if(Top(v[ids[i]],v[ids[i+1]],v[ids[i+2]]))polygons.Add(new[]{XZ(v[ids[i]]),XZ(v[ids[i+1]]),XZ(v[ids[i+2]])});}
            bool Covered(Vector2 point)=>polygons.Any(t=>Inside(point,t));
            var edges=polygons.SelectMany(t=>Enumerable.Range(0,3).Select(i=>new Edge{a=t[i],b=t[(i+1)%3]})).ToArray();
            var unique=new HashSet<string>();var rails=new List<Edge>();float floor=cap.sharedMesh.vertices.Max(v=>v.y);
            var ground=new RoaMeshSurfaceHeight(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh);
            var routes=(p.roads??Array.Empty<RoaSectorSurface.Route>()).Where(r=>!r.blocked&&(r.type=="road"||r.type=="track")).ToArray();
            bool Opening(Vector2 point,Vector2 normal)
            {
                foreach(var route in routes)
                {
                    var points=route.points!=null&&route.points.Length>1?route.points:new[]{route.a,route.b};
                    for(int j=1;j<points.Length;j++)
                    {
                        Vector2 a=new Vector2(points[j-1].x,points[j-1].z),b=new Vector2(points[j].x,points[j].z),d=b-a;
                        float dot=Vector2.Dot(d.normalized,normal);if(Mathf.Abs(dot)<.001f)continue;
                        float t=Vector2.Dot(point-a,normal)/Vector2.Dot(d,normal);if(t<0||t>1)continue;
                        Vector2 hit=a+d*t;
                        if(Vector2.Distance(point,hit)>route.halfWidth/Mathf.Abs(dot)+.12f)continue;
                        Vector2 outside=hit+normal*.8f;
                        if(ground.TryHeight(outside.x,outside.y,out float h)&&h>=floor-.5f)return true;
                    }
                }
                return false;
            }
            foreach(var edge in edges)
            {
                Vector2 delta=edge.b-edge.a;float length=delta.magnitude;if(length<.02f)continue;
                var ts=new List<float>{0,1};
                foreach(var other in edges)
                {
                    Vector2 d=other.b-other.a;float den=Cross(delta,d);
                    if(Mathf.Abs(den)>.000001f){float t=Cross(other.a-edge.a,d)/den,u=Cross(other.a-edge.a,delta)/den;if(t>0&&t<1&&u>=0&&u<=1)ts.Add(t);}
                    else if(Mathf.Abs(Cross(delta,other.a-edge.a))<.001f){foreach(var q in new[]{other.a,other.b}){float t=Vector2.Dot(q-edge.a,delta)/delta.sqrMagnitude;if(t>0&&t<1)ts.Add(t);}}
                }
                ts=ts.OrderBy(t=>t).ToList();
                for(int k=1;k<ts.Count;k++)
                {
                    Vector2 a=edge.a+delta*ts[k-1],b=edge.a+delta*ts[k];if(Vector2.Distance(a,b)<.02f)continue;
                    Vector2 mid=(a+b)*.5f,n=new Vector2(-delta.y,delta.x).normalized;
                    bool left=Covered(mid+n*.03f),right=Covered(mid-n*.03f);if(left==right)continue;if(left)n=-n;
                    // A sector cut is not a physical cliff. Never fence its continuation.
                    if(Mathf.Abs(Mathf.Abs(mid.x)-p.width*.5f)<.002f||Mathf.Abs(Mathf.Abs(mid.y)-p.depth*.5f)<.002f)continue;
                    string key=string.Join(",",new[]{a.x,a.y,b.x,b.y}.Select(v=>Mathf.RoundToInt(v*1000)));string reverse=string.Join(",",new[]{b.x,b.y,a.x,a.y}.Select(v=>Mathf.RoundToInt(v*1000)));if(unique.Contains(key)||unique.Contains(reverse))continue;unique.Add(key);
                    int steps=Mathf.CeilToInt(Vector2.Distance(a,b)/.4f);Vector2? start=null;bool dangerous=false;for(int s=0;s<=steps;s++){Vector2 outside=Vector2.Lerp(a,b,(float)s/steps)+n*2f;if(!ground.TryHeight(outside.x,outside.y,out float h)||h<floor-.65f)dangerous=true;}
                    for(int j=0;j<=steps;j++)
                    {
                        float t=(j+.5f)/steps;Vector2 q=Vector2.Lerp(a,b,Mathf.Min(t,1));
                        bool drop=dangerous;
                        bool needed=j<steps&&drop&&!Opening(q,n);
                        Vector2 at=Vector2.Lerp(a,b,(float)j/steps)-n*.18f;at.x=Mathf.Clamp(at.x,-p.width*.5f+.06f,p.width*.5f-.06f);at.y=Mathf.Clamp(at.y,-p.depth*.5f+.06f,p.depth*.5f-.06f);
                        if(needed&&!start.HasValue)start=at;
                        if(!needed&&start.HasValue){if(Vector2.Distance(start.Value,at)>.15f)rails.Add(new Edge{a=start.Value,b=at});start=null;}
                        
                    }
                }
            }
            var low=Filter(stamp.OriginalGuards,(a,b,c)=>Mathf.Max(a.y,b.y,c.y)<floor-.15f);
            var verts=new List<Vector3>();var indices=new List<int>();
            void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d){int i=verts.Count;verts.AddRange(new[]{a,b,c,d});indices.AddRange(new[]{i,i+1,i+2,i,i+2,i+3});}
            void Beam(Vector3 a,Vector3 b,float width,float height)
            {
                Vector3 along=(b-a).normalized,side=Vector3.Cross(along,Vector3.up);if(side.sqrMagnitude<.1f)side=Vector3.right;side=side.normalized*width*.5f;Vector3 up=Vector3.Cross(side.normalized,along).normalized*height*.5f;
                var aa=new[]{a-side-up,a+side-up,a+side+up,a-side+up};var bb=new[]{b-side-up,b+side-up,b+side+up,b-side+up};
                for(int k=0;k<4;k++)Quad(aa[k],bb[k],bb[(k+1)%4],aa[(k+1)%4]);Quad(aa[3],aa[2],aa[1],aa[0]);Quad(bb[0],bb[1],bb[2],bb[3]);
            }
            var list=new JArray();
            foreach(var rail in rails)
            {
                Vector3 a=new Vector3(rail.a.x,floor,rail.a.y),b=new Vector3(rail.b.x,floor,rail.b.y);
                Beam(a+Vector3.up*1.05f,b+Vector3.up*1.05f,.12f,.1f);Beam(a+Vector3.up*.52f,b+Vector3.up*.52f,.08f,.07f);
                int count=Mathf.CeilToInt(Vector3.Distance(a,b)/3f);for(int i=0;i<=count;i++){var q=Vector3.Lerp(a,b,(float)i/count);Beam(q,q+Vector3.up*1.12f,.12f,.12f);}
                list.Add(new JObject{["ax"]=rail.a.x,["az"]=rail.a.y,["bx"]=rail.b.x,["bz"]=rail.b.y});
            }
            var mesh=new Mesh{indexFormat=IndexFormat.UInt32};mesh.SetVertices(verts);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();
            var finished=new Mesh{indexFormat=IndexFormat.UInt32,name="StvorExteriorSafetyRails"};finished.CombineMeshes(new[]{new CombineInstance{mesh=low,transform=Matrix4x4.identity},new CombineInstance{mesh=mesh,transform=Matrix4x4.identity}},true,false);
            stamp.PreparedGuards=Store(finished,Folder+"/"+p.zoneId+"-guards.asset");stamp.Revision=2;guard.sharedMesh=stamp.PreparedGuards;guard.GetComponent<MeshCollider>().sharedMesh=stamp.PreparedGuards;
            EditorUtility.SetDirty(stamp);foreach(var top in tops.Skip(1))Object.DestroyImmediate(top);Object.DestroyImmediate(low);Object.DestroyImmediate(mesh);Object.DestroyImmediate(finished);
            return new JObject{["zoneId"]=p.zoneId,["capHeight"]=floor,["rails"]=list,["topSourceTriangles"]=removed,["abutmentCollidersPreserved"]=true};
        }
    }
}
#endif






