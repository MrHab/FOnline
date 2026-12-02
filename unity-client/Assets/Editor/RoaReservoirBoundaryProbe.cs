#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Kromka;
using Kromka.EditorTools;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static class RoaReservoirBoundaryProbe
    {
        const string Work="D:/FOnline-work-runtime/reservoir-boundary-fix";
        static readonly string[] Soil={"z_09_13","z_10_13","z_10_14"};
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("Reservoir boundary: "+message);}
        static string Hash(byte[] bytes){using(var s=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(s.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static void Fresh(string file,DateTime start){Need(File.Exists(file)&&File.GetLastWriteTimeUtc(file)>=start&&JObject.Parse(File.ReadAllText(file)).Value<string>("status")=="PASS","fresh authoring proof absent "+file);}
        [MenuItem("Realm of Ashes/Stvor/Repair reservoir ground water and boundary")]
        public static void RepairAll()
        {
            Directory.CreateDirectory(Work);
            try
            {
                var start=DateTime.UtcNow;RoaStvorShoreSandBaker.RepairReservoirSoil();Fresh(Work+"/soil-repaired.json",start);
                start=DateTime.UtcNow;RoaWorldPerimeterWallBaker.RepairWaterSpans();Fresh(Work+"/water-repaired.json",start);
                VerifySaved();if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/repair-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void VerifySaved()
        {
            try
            {
                Need(!Application.isPlaying,"saved audit requires Edit mode");RoaSectorSurface.ReloadAuthoredCatalog();EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var soil=new JArray();
                foreach(string id in Soil)
                {
                    var p=RoaSectorSurface.Find(id);var a=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(a=>a.name==id+"_LocalAppearance");
                    foreach(bool mobile in new[]{false,true})
                    {
                        var group=mobile?a.MobileDetail:a.DesktopDetail;var mesh=mobile?a.MobileGround:a.DesktopGround;var renderer=group.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.sharedMesh==mesh).GetComponent<MeshRenderer>();var m=renderer.sharedMaterial;
                        Need(m.shader.name=="Realm of Ashes/Kromka Global Terrain"&&m.GetFloat("_ShoreOverlayEnabled")>0,"regional material or shore overlay missing "+id);var t=m.GetVector("_RegionalUVTransform");var uv=mesh.uv;var v=mesh.vertices;double maximum=0;
                        for(int i=0;i<v.Length;i++){var actual=new Vector2(uv[i].x*t.x+t.z,uv[i].y*t.y+t.w);var expected=new Vector2((p.mapMinX+(v[i].x/p.width+.5f)*p.mapSpan)/380,(p.mapMinY+(.5f-v[i].z/p.depth)*p.mapSpan)/300);maximum=Math.Max(maximum,Vector2.Distance(actual,expected));}
                        Need(maximum<.000001,"regional coordinates do not match the continuous world atlas "+id);soil.Add(new JObject{["zoneId"]=id,["mobile"]=mobile,["nativeVerticesVerified"]=v.Length,["maximumRegionalUVError"]=maximum,["preservedShoreOverlay"]=AssetDatabase.GetAssetPath(m.GetTexture("_ShoreOverlay"))});
                    }
                }
                var storm=map.GetComponentInChildren<RoaBoundaryStorm>(true);Need(storm!=null,"saved exterior storm absent");storm.Rebuild();var hazard=StormEvidence(storm,Time.realtimeSinceStartupAsDouble);CaptureWorld(map,storm);
                File.WriteAllText(Work+"/saved-probe.json",new JObject{["status"]="PASS",["regionalSoil"]=soil,["globalHazard"]=hazard,["savedSceneReloaded"]=true}.ToString());EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                RoaWorldMapOverviewBaker.BakeSaved();EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            }
            catch(Exception e){File.WriteAllText(Work+"/saved-probe-error.txt",e.ToString());Debug.LogException(e);throw;}
        }
        public static void VerifySavedBatch()
        {
            try{VerifySaved();EditorApplication.Exit(0);}catch{EditorApplication.Exit(1);}
        }
        public static void VerifySavedAndRuntimeBatch()
        {
            try{VerifySaved();RoaZoneMapBaker.RunBatch();}catch{EditorApplication.Exit(1);}
        }
        static JObject StormEvidence(RoaBoundaryStorm storm,double now)
        {
            var graph=JObject.Parse(File.ReadAllText(Path.GetFullPath(Application.dataPath+"/../../data/kromka/zone-graph.json")));var cells=new HashSet<(int,int)>(graph["zones"].Select(z=>(z.Value<int>("col"),z.Value<int>("row"))));int vertices=0;
            foreach(var filter in storm.GetComponentsInChildren<MeshFilter>(true))foreach(var v in filter.sharedMesh.vertices)
            {
                var point=storm.MapPoint(storm.transform.InverseTransformPoint(filter.transform.TransformPoint(v)));Need(!cells.Contains((Mathf.FloorToInt(point.x/20),Mathf.FloorToInt(point.y/20))),"fog vertex intrudes into a playable cell");vertices++;
            }
            Need(storm.MobileVertices>0&&storm.MobileVertices<=25000&&storm.DesktopVertices<=130000,"atmosphere exceeded fixed vertex budget");Need(storm.GetComponentsInChildren<Light>(true).Length==0,"boundary effect must not replace world lighting");
            storm.Advance(now);int before=storm.LightningCount;storm.Advance(now+12);Need(storm.LightningCount>before,"autonomous lightning did not fire");var line=storm.GetComponentsInChildren<LineRenderer>(true).First(l=>l.enabled);var first=new Vector3[line.positionCount];line.GetPositions(first);storm.Advance(now+12.07);var second=new Vector3[line.positionCount];line.GetPositions(second);Need(first.Where((p,i)=>(p-second[i]).sqrMagnitude>0.0000000001f).Any(),"lightning geometry did not animate");
            foreach(var p in second){var map=storm.MapPoint(p);Need(!cells.Contains((Mathf.FloorToInt(map.x/20),Mathf.FloorToInt(map.y/20))),"lightning intrudes into playable cell");}
            Need(!ShaderUtil.ShaderHasError(Resources.Load<Shader>("RealmOfAshes/BoundaryStormFog"))&&!ShaderUtil.ShaderHasError(Resources.Load<Shader>("RealmOfAshes/BoundaryStormArc")),"atmosphere shader error");
            var report=new JObject{["actualMeshVerticesOutsidePlayableCells"]=vertices,["desktopVertices"]=storm.DesktopVertices,["mobileVertices"]=storm.MobileVertices,["autonomousLightning"]=true,["twoPhasesHaveDifferentNativeLinePositions"]=true,["lightsAndGameplayWeatherUnchanged"]=true};storm.Rebuild();return report;
        }
        static void Shot(Camera camera,string name,bool mobile){KromkaSceneShot.Capture(camera,Work+"/"+name+(mobile?"-mobile":"-desktop")+".png",mobile?844:1280,mobile?390:720);}
        static void CaptureWorld(RoaUnityGlobalMapScene authored,RoaBoundaryStorm storm)
        {
            var view=new GameObject("Boundary actual global probe").AddComponent<RoaWorldMap3D>();view.SetWorldSize(380,300);
            try
            {
                foreach(bool mobile in new[]{false,true})
                {
                    view.AttachForProbe(authored.gameObject.scene,authored,mobile);storm.SetMobile(mobile);double now=Time.realtimeSinceStartupAsDouble;storm.PreviewStrikeNear(new Vector2(224,280),now);view.FocusOn(new Vector2(210,279),5);view.SetView(-8,64);KromkaSceneShot.Capture(view.MapCamera,Work+"/reservoir-world-oblique-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);
                    view.SetView(0,90);KromkaSceneShot.Capture(view.MapCamera,Work+"/reservoir-world-top-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);view.FocusOn(new Vector2(224,280),2.1f);view.SetView(-20,48);
                    storm.PreviewStrikeNear(new Vector2(224,280),now);KromkaSceneShot.Capture(view.MapCamera,Work+"/boundary-world-lightning-a-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);storm.Advance(now+.11);KromkaSceneShot.Capture(view.MapCamera,Work+"/boundary-world-lightning-b-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);
                }
            }
            finally{Object.DestroyImmediate(view.gameObject);}
        }
        public static void CaptureRuntime(RoaLocationLoader loader,string id)
        {
            Need(Application.isPlaying&&loader.Current?.Id==id&&!loader.IsLoading,"actual location loader is not ready");var location=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Single(l=>l.LocationId==id);var material=loader.CurrentGroundRenderer.sharedMaterial;var report=new JObject{["status"]="PASS",["zoneId"]=id,["actualRuntimeLoader"]=true};
            if(Soil.Contains(id))
            {
                Need(material.GetTexture("_GroundAlbedo")==Resources.Load<Texture2D>(RoaGroundTextures.ResourceFolder+"dirt_albedo"),"native local soil changed away from authored loam "+id);Need(material.GetFloat("_ShoreSandEnabled")>.5f,"preserved sandy shoreline missing");report["nativeLoamAndSandyBankPreserved"]=true;
            }
            if(material.HasProperty("_ShoreSandEnabled")&&material.GetFloat("_ShoreSandEnabled")>.5f){RoaStvorShoreSandBaker.CaptureRuntime(loader,id);report["preparedSurfaceAndActualDesktopMobileShoreRendered"]=true;}
            var wall=location.GetComponentInChildren<RoaWorldPerimeterWall>(true);if(wall!=null)
            {
                var storm=RoaBoundaryStorm.Ensure(wall);storm.Rebuild();report["hazard"]=StormEvidence(storm,Time.unscaledTimeAsDouble);var stops=wall.GetComponentsInChildren<RoaWorldPerimeterWaterStop>(true);report["waterStops"]=stops.Length;
                if(stops.Length>0){report["wetVisualSamples"]=VerifyWaterGap(wall,stops,location);report["waterBoundaryCapsuleBlocked"]=WalkWaterStop(stops[stops.Length/2],RoaSectorSurface.Find(id));CaptureLocal(storm,stops[stops.Length/2].GetComponent<BoxCollider>(),id);}
            }
            File.WriteAllText(Work+"/runtime-"+id+".json",report.ToString());
        }
        static int VerifyWaterGap(RoaWorldPerimeterWall wall,RoaWorldPerimeterWaterStop[] stops,RoaUnityLocationScene location)
        {
            var vertices=new List<Vector3>();var indices=new List<int>();
            foreach(var f in wall.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.GetComponentInParent<RoaBoundaryStorm>()==null&&f.GetComponent<MeshRenderer>()?.enabled==true))
            {int offset=vertices.Count;vertices.AddRange(f.sharedMesh.vertices.Select(f.transform.TransformPoint));indices.AddRange(f.sharedMesh.triangles.Select(i=>i+offset));}
            var visible=vertices.Count>0?new RoaMeshSurfaceHeight(vertices.ToArray(),indices.ToArray()):null;var g=location.GroundRenderer.GetComponent<MeshFilter>();var ground=new RoaMeshSurfaceHeight(g.sharedMesh.vertices.Select(g.transform.TransformPoint).ToArray(),g.sharedMesh.triangles);var p=RoaSectorSurface.Find(location.LocationId);int samples=0;
            foreach(var stop in stops)
            {
                var box=stop.GetComponent<BoxCollider>();bool alongX=box.size.x>box.size.z;
                for(int i=1;i<5;i++)
                {
                    var point=box.transform.TransformPoint(box.center+new Vector3(alongX?box.size.x*(i/5f-.5f):0,0,alongX?0:box.size.z*(i/5f-.5f)));var water=RoaSectorSurface.WaterAt(p,point.x,point.z);
                    if(!water.Inside||!ground.TryHeight(point.x,point.z,out float bed)||bed>=water.Height+.02f)continue;samples++;
                    Need(visible==null||!visible.TryHeight(point.x,point.z,out float top)||top<=water.Height+.1f,"visible concrete remains above water in "+p.zoneId);
                }
            }
            Need(samples>0,"no independent native wet-gap samples");return samples;
        }
        static Vector3 Normal(RoaSectorSurface.Profile p,Vector3 centre,bool? alongX=null)
        {
            var map=RoaSectorSurface.MapPoint(p,centre.x,centre.z);var plan=JObject.Parse(Resources.Load<TextAsset>("RealmOfAshes/WorldPerimeterWall").text);float best=float.PositiveInfinity;Vector3 normal=Vector3.zero;
            foreach(var row in plan["lines"])
            {
                var a=new Vector2(row["originalA"][0].Value<float>(),row["originalA"][1].Value<float>());var b=new Vector2(row["originalB"][0].Value<float>(),row["originalB"][1].Value<float>());var d=b-a;if(alongX.HasValue&&alongX.Value!=(Mathf.Abs(d.y)>Mathf.Abs(d.x)))continue;float t=Mathf.Clamp01(Vector2.Dot(map-a,d)/d.sqrMagnitude),dist=(map-a-d*t).sqrMagnitude;if(dist>=best)continue;best=dist;var outside=new Vector2(d.y,-d.x).normalized;normal=new Vector3(outside.x,0,-outside.y);
            }return normal;
        }
        static bool WalkWaterStop(RoaWorldPerimeterWaterStop stop,RoaSectorSurface.Profile p)
        {
            var box=stop.GetComponent<BoxCollider>();var centre=box.bounds.center;var normal=Normal(p,centre,box.size.z>box.size.x);var water=RoaSectorSurface.WaterAt(p,centre.x,centre.z);Need(water.Inside,"water stop sample is not over real water");var start=centre-normal*3;start.y=water.Height+1.05f;var walker=new GameObject("Actual wet-boundary capsule");walker.transform.position=start;var cc=walker.AddComponent<CharacterController>();cc.height=1.8f;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);Physics.SyncTransforms();
            try{for(int i=0;i<70;i++)cc.Move(normal*.1f);var end=walker.transform.position;File.WriteAllText(Work+"/capsule-"+p.zoneId+".json",new JObject{["start"]=JToken.FromObject(start.ToString("F4")),["end"]=JToken.FromObject(end.ToString("F4")),["normal"]=normal.ToString(),["signedEndDistance"]=Vector3.Dot(end-centre,normal),["contactDistance"]=Vector3.Distance(box.ClosestPoint(end),end),["travel"]=Vector3.Distance(start,end)}.ToString());Need(Vector3.Dot(end-centre,normal)<-.4f&&Vector3.Distance(box.ClosestPoint(end),end)<.7f&&Vector3.Distance(start,end)>1,"real capsule crossed or failed to contact invisible water boundary");return true;}
            finally{Object.DestroyImmediate(walker);}
        }
        static void CaptureLocal(RoaBoundaryStorm storm,BoxCollider stop,string id)
        {
            var p=RoaSectorSurface.Find(id);var focus=stop.bounds.center;var water=RoaSectorSurface.WaterAt(p,focus.x,focus.z);focus.y=water.Height;var normal=Normal(p,focus);var go=new GameObject("Actual reservoir boundary camera");var camera=go.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=48;camera.nearClipPlane=.05f;camera.farClipPlane=2000;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.18f,.22f,.21f);camera.transform.position=focus-normal*72+Vector3.up*66+Vector3.Cross(Vector3.up,normal)*24;camera.transform.LookAt(focus+normal*15+Vector3.up*4);
            try{foreach(bool mobile in new[]{false,true}){storm.SetMobile(mobile);double now=Time.unscaledTimeAsDouble;storm.PreviewStrikeNear(RoaSectorSurface.MapPoint(p,focus.x,focus.z),now);Shot(camera,"runtime-"+id+"-boundary-a",mobile);storm.Advance(now+.11);Shot(camera,"runtime-"+id+"-boundary-b",mobile);}}
            finally{Object.DestroyImmediate(go);storm.Rebuild();}
        }
    }
}
#endif
