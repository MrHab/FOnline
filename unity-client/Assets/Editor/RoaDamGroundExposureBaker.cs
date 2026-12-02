#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine.Rendering;
using Newtonsoft.Json.Linq;
using Kromka;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaDamGroundExposureBaker
    {
        internal const string Output = "D:/FOnline-work-runtime/dam-ground-exposure";
        internal static readonly string[] Zones = { "z_09_13", "z_10_13" };
        [MenuItem("Realm of Ashes/Stvor/Sync exposed dam to global map")]
        public static void SyncWorld()
        {
            string selected=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS"), required=Environment.GetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES");
            var setup=EditorSceneManager.GetSceneManagerSetup();
            if(Application.isBatchMode&&!setup.Any(row=>row.isActive))
            { EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("sluiceCity"));setup=EditorSceneManager.GetSceneManagerSetup(); }
            try { Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",Zones)); Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES","1"); RoaWorldSurfaceBaker.Run(false); }
            finally { Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",selected); Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES",required); EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }
        [MenuItem("Realm of Ashes/Stvor/Refresh exposed dam local maps")]
        public static void RefreshMaps()
        {
            SessionState.SetString("Roa.ZoneMapBaker.fixtureIds",string.Join(",",Zones));
            try { RoaZoneMapBaker.RefreshStvorFromFixture(); }
            catch { SessionState.EraseString("Roa.ZoneMapBaker.fixtureIds"); throw; }
        }
        static int RemoveWaterSlivers(Mesh mesh)
        {
            var vertices=mesh.vertices;var kept=new List<int>();int[] ids=mesh.triangles;
            for(int i=0;i<ids.Length;i+=3)
            {
                Vector3 a=vertices[ids[i]],b=vertices[ids[i+1]],c=vertices[ids[i+2]];
                double area=Math.Abs(((double)b.x-a.x)*(c.z-(double)a.z)-((double)b.z-a.z)*(c.x-(double)a.x))*.5;
                if(area<=.000001)continue;
                kept.Add(ids[i]);kept.Add(ids[i+1]);kept.Add(ids[i+2]);
            }
            mesh.SetTriangles(kept,0);return(ids.Length-kept.Count)/3;
        }
        [MenuItem("Realm of Ashes/Stvor/Clean dam water clipping slivers")]
        public static void CleanWaterSlivers()
        {
            var rows=new JArray();
            foreach(string id in Zones)
            {
                var mesh=AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Art/Kromka/DamGroundExposure/"+id+"-water.asset");
                rows.Add(new JObject{["zoneId"]=id,["removedMicroscopicTriangles"]=RemoveWaterSlivers(mesh)});EditorUtility.SetDirty(mesh);
            }
            AssetDatabase.SaveAssets();File.WriteAllText(Output+"/water-cleanup.json",rows.ToString());
        }
        [MenuItem("Realm of Ashes/Stvor/Audit saved dam excavation")]
        public static void AuditSaved()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
            for(int i=0;i<SceneManager.sceneCount;i++)if(SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
            var setup=EditorSceneManager.GetSceneManagerSetup();var rows=new JArray();
            try
            {
                foreach(string id in Zones)
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();var p=RoaSectorSurface.Find(id);
                    var stamp=location.GroundRenderer.GetComponent<RoaDamExcavationSource>();
                    if(stamp==null||stamp.Revision!=RoaDamGroundExcavation.Revision||stamp.PreparedGround!=location.GroundRenderer.GetComponent<MeshCollider>().sharedMesh||stamp.PreparedGround!=location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh)throw new InvalidOperationException("Saved mesh/collider contract failed: "+id);
                    var source=new RoaMeshSurfaceHeight(stamp.OriginalGround);float maxError=0;int checkedVertices=0;
                    foreach(var v in stamp.PreparedGround.vertices)
                    {
                        if(!source.TryHeight(v.x,v.z,out float old))continue;
                        float expected=RoaDamGroundExcavation.Apply(p,v.x,v.z,old);maxError=Mathf.Max(maxError,Mathf.Abs(v.y-expected));checkedVertices++;
                    }
                    if(maxError>.005f)throw new InvalidOperationException("Saved dam soil differs from authoritative excavation: "+id+" "+maxError);
                    var waterV=stamp.WaterJoin.vertices;int[] ids=stamp.WaterJoin.triangles;float waterError=0;int wetTriangles=0;
                    for(int i=0;i<ids.Length;i+=3)
                    {
                        Vector3 point=(waterV[ids[i]]+waterV[ids[i+1]]+waterV[ids[i+2]])/3;
                        var water=RoaSectorSurface.WaterAt(p,point.x,point.z);
                        if(!water.Inside)throw new InvalidOperationException("Water join outside authored water: "+id+" point="+point.ToString("F7")+" area="+(Vector3.Cross(waterV[ids[i+1]]-waterV[ids[i]],waterV[ids[i+2]]-waterV[ids[i]]).magnitude*.5f).ToString("G9")+" distance="+water.Distance);
                        waterError=Mathf.Max(waterError,Mathf.Abs(point.y-water.Height));wetTriangles++;
                    }
                    if(waterError>.01f)throw new InvalidOperationException("Water join plane mismatch: "+id+" "+waterError);
                    var flow=new List<Vector3>();stamp.WaterJoin.GetUVs(1,flow);
                    if(flow.Count!=waterV.Length||flow.Any(v=>float.IsNaN(v.x)||float.IsNaN(v.y)||float.IsNaN(v.z)))throw new InvalidOperationException("Water flow attributes lost");
                    rows.Add(new JObject{["zoneId"]=id,["groundVertices"]=checkedVertices,["maxGroundError"]=maxError,["waterTriangles"]=wetTriangles,["maxWaterPlaneError"]=waterError,["renderColliderSameMesh"]=true});
                }
                File.WriteAllText(Output+"/audit.json",new JObject{["status"]="PASS",["zones"]=rows}.ToString());
            }
            finally{EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }
        [MenuItem("Realm of Ashes/Stvor/Survey dam soil exposure")]
        public static void Survey()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play before saved-ground survey");
            for (int i = 0; i < SceneManager.sceneCount; i++) if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save open scene changes first");
            Directory.CreateDirectory(Output);
            var setup = EditorSceneManager.GetSceneManagerSetup();
            var rows = new JArray();
            try
            {
                foreach (string id in Zones)
                {
                    var scene = EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location = Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    var ground = location.GroundRenderer.GetComponent<MeshFilter>();
                    var soil = new RoaMeshSurfaceHeight(ground.sharedMesh.vertices.Select(v => location.transform.InverseTransformPoint(ground.transform.TransformPoint(v))).ToArray(), ground.sharedMesh.triangles);
                    var cap = location.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "StvorDamCrestWalkSurface");
                    var vertices = cap.sharedMesh.vertices.Select(v => location.transform.InverseTransformPoint(cap.transform.TransformPoint(v))).ToArray();
                    int[] indices = cap.sharedMesh.triangles;
                    float max = float.NegativeInfinity, min = float.PositiveInfinity; int count = 0, above = 0; var worst = Vector3.zero;
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        Vector3 a = vertices[indices[i]], b = vertices[indices[i + 1]], c = vertices[indices[i + 2]];
                        int n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(Vector3.Distance(a,b), Vector3.Distance(a,c), Vector3.Distance(b,c)) / .5f));
                        for (int u = 0; u <= n; u++) for (int v = 0; v <= n-u; v++)
                        {
                            var point = a + (b-a)*(u/(float)n) + (c-a)*(v/(float)n);
                            if (!soil.TryHeight(point.x,point.z,out float height)) continue;
                            float delta = height-point.y; count++; if(delta>.005f) above++;
                            if(delta>max){max=delta;worst=point;} min=Mathf.Min(min,delta);
                        }
                    }
                    rows.Add(new JObject { ["zoneId"]=id,["samples"]=count,["soilAboveCap"]=above,["minSoilMinusCap"]=min,["maxSoilMinusCap"]=max,
                        ["worstCapPoint"]=new JArray(worst.x,worst.y,worst.z),["groundMesh"]=AssetDatabase.GetAssetPath(ground.sharedMesh),["capMesh"]=AssetDatabase.GetAssetPath(cap.sharedMesh) });
                    Bounds bounds = cap.GetComponent<Renderer>().bounds;
                    foreach(bool mobile in new[]{false,true}) Capture(scene,bounds,id+"-before"+(mobile?"-mobile":"-desktop")+".png",mobile);
                }
                File.WriteAllText(Output+"/survey.json",new JObject{["status"]="PASS_SURVEY",["zones"]=rows}.ToString());
            }
            finally { EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }

        [MenuItem("Realm of Ashes/Stvor/Expose concrete dam from soil")]
        public static void ApplySaved()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before saving dam soil");
            for(int i=0;i<SceneManager.sceneCount;i++)if(SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
            Directory.CreateDirectory(Output);var setup=EditorSceneManager.GetSceneManagerSetup();var report=new JArray();
            try
            {
                foreach(string id in Zones)
                {
                    string path=KromkaLocationSceneCatalog.ScenePath(id),backup=Output+"/"+id+"-before.unity";
                    if(!File.Exists(backup))File.Copy(path,backup);
                    var scene=EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    report.Add(ApplyToLocation(location));AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                    scene=EditorSceneManager.OpenScene(path);location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    var stamp=location.GroundRenderer.GetComponent<RoaDamExcavationSource>();
                    if(stamp.PreparedGround!=location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh||stamp.PreparedGround!=location.GroundRenderer.GetComponent<MeshCollider>().sharedMesh)throw new InvalidOperationException("Saved soil/render/collider mismatch");
                    var cap=location.GetComponentsInChildren<Renderer>(true).Single(r=>r.name=="StvorDamCrestWalkSurface");
                    foreach(bool mobile in new[]{false,true})Capture(scene,cap.bounds,id+"-after"+(mobile?"-mobile":"-desktop")+".png",mobile);
                }
                File.WriteAllText(Output+"/applied.json",new JObject{["status"]="PASS_SAVED",["zones"]=report}.ToString());
            }
            finally{EditorSceneManager.RestoreSceneManagerSetup(setup);}
        }

        internal static JObject ApplyToLocation(RoaUnityLocationScene location)
        {
            var p=RoaSectorSurface.Find(location.LocationId);
            if(!RoaDamGroundExcavation.Active(p))return null;
            var ground=location.GroundRenderer;var filter=ground.GetComponent<MeshFilter>();
            if(location.transform.localToWorldMatrix!=Matrix4x4.identity||ground.transform.localToWorldMatrix!=Matrix4x4.identity)throw new InvalidOperationException("Dam soil authoring requires the saved identity sector frame");
            var cap=location.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name=="StvorDamCrestWalkSurface");
            var stamp=ground.GetComponent<RoaDamExcavationSource>()??ground.gameObject.AddComponent<RoaDamExcavationSource>();
            string folder="Assets/Art/Kromka/DamGroundExposure";
            if(!AssetDatabase.IsValidFolder(folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","DamGroundExposure");
            Mesh source=filter.sharedMesh==stamp.PreparedGround&&stamp.OriginalGround!=null?stamp.OriginalGround:filter.sharedMesh;
            stamp.OriginalGround=Store(source,folder+"/"+p.zoneId+"-source.asset");source=stamp.OriginalGround;
            // Soil inside the new battered concrete body is enclosed structure,
            // not an exterior bank: cut its exact footprint as well as the cap.
            var body=location.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name=="StvorDamConcreteBody");
            Vector2[][] cuts=RoaWorldSurfaceMeshClip.WaterFootprints(new[]{(cap.sharedMesh,cap.transform),(body.sharedMesh,body.transform)},ground.transform);
            Mesh outside=RoaWorldSurfaceMeshClip.SubtractWater(source,ground.transform,ground.transform,cuts);
            var vertices=outside.vertices;var normals=outside.normals;var uv=outside.uv;var colors=outside.colors;var tangents=outside.tangents;
            var result=new List<Vector3>();var ns=new List<Vector3>();var us=new List<Vector2>();var cs=new List<Color>();var ts=new List<Vector4>();var triangles=new List<int>();
            var unique=new Dictionary<Vertex,int>();
            int Add(Vertex v) { if(unique.TryGetValue(v,out int index))return index; index=result.Count;unique.Add(v,index);result.Add(v.p);ns.Add(v.n);us.Add(v.uv);cs.Add(v.color);ts.Add(v.tangent);return index; }
            var waterV=new List<Vector3>();var waterI=new List<int>();int modified=0;
            var region=cap.GetComponent<Renderer>().bounds;region.Expand(new Vector3(20,200,20));
            bool Near(Vector3 a,Vector3 b,Vector3 c)=>Mathf.Min(a.x,b.x,c.x)<=region.max.x&&Mathf.Max(a.x,b.x,c.x)>=region.min.x&&Mathf.Min(a.z,b.z,c.z)<=region.max.z&&Mathf.Max(a.z,b.z,c.z)>=region.min.z;
            Vertex V(int i)=>new Vertex{p=vertices[i],n=normals.Length==vertices.Length?normals[i]:Vector3.up,uv=uv.Length==vertices.Length?uv[i]:Vector2.zero,color=colors.Length==vertices.Length?colors[i]:Color.white,tangent=tangents.Length==vertices.Length?tangents[i]:new Vector4(1,0,0,1)};
            void Emit(Vertex a,Vertex b,Vertex c,int depth)
            {
                float ab=(a.p-b.p).sqrMagnitude,bc=(b.p-c.p).sqrMagnitude,ca=(c.p-a.p).sqrMagnitude;
                if(depth<16&&Near(a.p,b.p,c.p)&&Mathf.Max(ab,bc,ca)>.5f*.5f)
                {
                    if(ab>=bc&&ab>=ca){var m=Mid(a,b);Emit(a,m,c,depth+1);Emit(m,b,c,depth+1);}
                    else if(bc>=ca){var m=Mid(b,c);Emit(a,b,m,depth+1);Emit(a,m,c,depth+1);}
                    else{var m=Mid(c,a);Emit(a,b,m,depth+1);Emit(m,b,c,depth+1);}return;
                }
                var row=new[]{a,b,c};var old=new[]{a.p.y,b.p.y,c.p.y};bool changed=false;
                for(int j=0;j<3;j++){row[j].p.y=RoaDamGroundExcavation.Apply(p,row[j].p.x,row[j].p.z,row[j].p.y);changed|=row[j].p.y<old[j]-.0001f;}
                foreach(var v in row)triangles.Add(Add(v));
                if(changed){modified++;foreach(var v in row){waterI.Add(waterV.Count);waterV.Add(v.p);}}
            }
            int[] ids=outside.triangles;
            for(int i=0;i<ids.Length;i+=3)Emit(V(ids[i]),V(ids[i+1]),V(ids[i+2]),0);
            var prepared=new Mesh{name="ExposedDamSoil_"+p.zoneId,indexFormat=IndexFormat.UInt32};prepared.SetVertices(result);prepared.SetNormals(ns);prepared.SetUVs(0,us);prepared.SetColors(cs);prepared.SetTangents(ts);prepared.SetTriangles(triangles,0);prepared.RecalculateBounds();
            stamp.PreparedGround=Store(prepared,folder+"/"+p.zoneId+"-soil.asset");filter.sharedMesh=stamp.PreparedGround;ground.GetComponent<MeshCollider>().sharedMesh=stamp.PreparedGround;
            var originalWater=location.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.name=="SectorWater").ToArray();
            // Run the ordinary exact producer against only changed soil faces.
            // It clips concave source water and uses each original water plane.
            var patch=RoaSectorWaterMesh.Build(p,waterV.ToArray(),128,waterI.ToArray());
            var existing=RoaWorldSurfaceMeshClip.WaterFootprints(originalWater.Select(r=>(r.GetComponent<MeshFilter>().sharedMesh,r.transform)),ground.transform);
            var joined=RoaWorldSurfaceMeshClip.SubtractWater(patch,ground.transform,ground.transform,existing);
            // The generic clipper carries UV1 as Vector2. Restore the water
            // producer's third flow/foam coordinate on the final cut vertices.
            var soilHeights=new RoaMeshSurfaceHeight(prepared);var flow=new List<Vector3>();
            foreach(var point in joined.vertices){var water=RoaSectorSurface.WaterAt(p,point.x,point.z);float distance=water.Distance;if(soilHeights.TryHeight(point.x,point.z,out float floor)&&point.y-floor<.003f)distance=0;var map=RoaSectorSurface.MapPoint(p,point.x,point.z);flow.Add(new Vector3(map.x*16,-map.y*16,float.IsInfinity(distance)?100:distance));}
            joined.SetUVs(1,flow);
            RemoveWaterSlivers(joined);
            stamp.WaterJoin=Store(joined,folder+"/"+p.zoneId+"-water.asset");stamp.Revision=RoaDamGroundExcavation.Revision;
            Transform previous=location.transform.Find("SectorWater_DamFaceJoin");if(previous!=null)Object.DestroyImmediate(previous.gameObject);
            var child=new GameObject("SectorWater_DamFaceJoin",typeof(MeshFilter),typeof(MeshRenderer));child.transform.SetParent(location.transform,false);
            child.GetComponent<MeshFilter>().sharedMesh=stamp.WaterJoin;child.GetComponent<MeshRenderer>().sharedMaterial=originalWater[0].sharedMaterial;child.GetComponent<MeshRenderer>().shadowCastingMode=ShadowCastingMode.Off;
            Object.DestroyImmediate(outside);Object.DestroyImmediate(prepared);Object.DestroyImmediate(patch);Object.DestroyImmediate(joined);
            return new JObject{["zoneId"]=p.zoneId,["modifiedTriangles"]=modified,["groundTriangles"]=triangles.Count/3,["waterJoinTriangles"]=stamp.WaterJoin.triangles.Length/3,["bodyAndAbutmentHeightsPreserved"]=true};
        }
        struct Vertex {public Vector3 p,n;public Vector2 uv;public Color color;public Vector4 tangent;}
        static Vertex Mid(Vertex a,Vertex b)=>new Vertex{p=(a.p+b.p)*.5f,n=(a.n+b.n)*.5f,uv=(a.uv+b.uv)*.5f,color=(a.color+b.color)*.5f,tangent=(a.tangent+b.tangent)*.5f};
        static Mesh Store(Mesh source,string path)
        {
            var saved=AssetDatabase.LoadAssetAtPath<Mesh>(path);if(saved==source)return saved;
            if(saved==null){saved=Object.Instantiate(source);saved.name=source.name;AssetDatabase.CreateAsset(saved,path);}
            else{EditorUtility.CopySerialized(source,saved);EditorUtility.SetDirty(saved);}return saved;
        }

        internal static void Capture(Scene scene, Bounds bounds, string file, bool mobile)
        {
            var go = new GameObject("Dam soil exposure evidence"); SceneManager.MoveGameObjectToScene(go,scene);
            var camera = go.AddComponent<Camera>(); camera.enabled=false;
            var focus=bounds.center;float size=Mathf.Max(bounds.size.x*.55f,bounds.size.z)*.7f;
            camera.transform.position=focus+new Vector3(size*.6f,size*1.5f,-size*1.6f);camera.transform.LookAt(focus);
            camera.orthographic=true;camera.orthographicSize=Mathf.Max(10,size);camera.nearClipPlane=.01f;camera.farClipPlane=2000;
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.16f,.18f);
            int width=mobile?915:1920,height=mobile?412:1080;
            var rt=RenderTexture.GetTemporary(width,height,24);var old=RenderTexture.active;var image=new Texture2D(width,height,TextureFormat.RGB24,false);bool fog=RenderSettings.fog;
            try { RenderSettings.fog=false;camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(Output+"/"+file,image.EncodeToPNG()); }
            finally { RenderSettings.fog=fog;RenderTexture.active=old;camera.targetTexture=null;RenderTexture.ReleaseTemporary(rt);Object.DestroyImmediate(image);Object.DestroyImmediate(go); }
        }
    }
}
#endif
