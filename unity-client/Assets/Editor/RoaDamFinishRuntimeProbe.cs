#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Kromka.EditorTools;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaDamFinishRuntimeProbe
    {
        const string Work="D:/FOnline-work-runtime/dam-finish";
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("Dam runtime: "+why);}
        public static void Run()
        {
            try
            {
                RoaWorldMapOverviewBaker.BakeSaved();
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                Environment.SetEnvironmentVariable("ROA_VERIFY_DAM_FINISH","1");
                var only=Environment.GetEnvironmentVariable("ROA_DAM_FINISH_ONLY");RoaZoneMapBaker.RefreshLocationsFromFixture(Path.GetFullPath("Library/StvorPopulationProbe/server.json"),string.IsNullOrEmpty(only)?new[]{"z_09_13","z_10_13"}:only.Split(','));
            }
            catch(Exception e){File.WriteAllText(Work+"/runtime-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void Capture(RoaLocationLoader loader,string id)
        {
            if(id!="z_09_13"&&id!="z_10_13")return;
            Need(Application.isPlaying&&!loader.IsLoading&&loader.Current?.Id==id&&loader.CurrentTerrain.UsesPreparedSurface,"prepared runtime admission failed");
            var ground=loader.CurrentGroundRenderer;var location=ground.GetComponentInParent<RoaUnityLocationScene>();var p=RoaSectorSurface.Find(id);var cap=location.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.name=="StvorDamCrestWalkSurface");
            var capSurface=new RoaMeshSurfaceHeight(cap.sharedMesh.vertices.Select(cap.transform.TransformPoint).ToArray(),cap.sharedMesh.triangles);var soil=new RoaMeshSurfaceHeight(ground.GetComponent<MeshFilter>().sharedMesh);
            var stamp=ground.GetComponent<RoaDamExcavationSource>();Need(stamp.Revision==RoaDamGroundExcavation.Revision&&stamp.PreparedGround==ground.GetComponent<MeshCollider>().sharedMesh,"runtime collider revision differs");
            var hydro=JObject.Parse(File.ReadAllText("../data/kromka/stvor-hydrology.json"));var up=(JArray)hydro["dam"]["upstreamFace"];var down=(JArray)hydro["dam"]["downstreamFace"];
            Vector2 At(JToken q)=>new Vector2(((q.Value<float>("x")-p.mapMinX)/p.mapSpan-.5f)*p.width,(.5f-(q.Value<float>("y")-p.mapMinY)/p.mapSpan)*p.depth);
            var centre=up.Select((q,i)=>(At(q)+At(down[i]))*.5f).ToArray();var line=new List<Vector2>();
            for(int i=1;i<centre.Length;i++)
            {
                var a=centre[i-1];var b=centre[i];float lo=Mathf.Max(Mathf.Min(a.x,b.x),-p.width*.5f+1,capSurface.Bounds.min.x+1),hi=Mathf.Min(Mathf.Max(a.x,b.x),p.width*.5f-1,capSurface.Bounds.max.x-1);if(hi<=lo)continue;
                Vector2 L(float x)=>Vector2.Lerp(a,b,(x-a.x)/(b.x-a.x));if(line.Count==0)line.Add(L(lo));line.Add(L(hi));
            }
            Need(line.Count>=2,"no native crest passage");var walks=new JArray();
            foreach(float offset in new[]{-2f,0,2f})foreach(bool reverse in new[]{false,true})
            {
                var lane=line.Select(q=>q+Vector2.up*offset).ToList();if(reverse)lane.Reverse();Need(capSurface.TryHeight(lane[0].x,lane[0].y,out float y),"crest start has no concrete");
                var go=new GameObject("Dam final actual player capsule");go.transform.position=new Vector3(lane[0].x,y+1,lane[0].y);var cc=go.AddComponent<CharacterController>();cc.height=1.8f;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);Physics.SyncTransforms();int moves=0;
                try
                {
                    foreach(var target in lane.Skip(1))
                    {
                        int budget=Mathf.CeilToInt(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),target)/.12f)*3+80;
                        while(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),target)>.15f&&budget-->0){var d=Vector2.ClampMagnitude(target-new Vector2(go.transform.position.x,go.transform.position.z),.12f);cc.Move(new Vector3(d.x,-.12f,d.y));moves++;}
                        Need(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),target)<.35f,"capsule blocked on crest offset="+offset+" reverse="+reverse+" at="+go.transform.position);
                        Need(capSurface.TryHeight(go.transform.position.x,go.transform.position.z,out float floor)&&Mathf.Abs(go.transform.position.y-cc.height*.5f-floor)<.2f,"capsule left concrete support");
                    }
                    walks.Add(new JObject{["offset"]=offset,["reverse"]=reverse,["moves"]=moves,["complete"]=true});
                }
                finally{Object.DestroyImmediate(go);}
            }
            var wet=new JArray();if(id=="z_10_13")foreach(var q in new[]{new Vector2(10,118.09465f),new Vector2(10,117.19465f),new Vector2(45,122.34949f),new Vector2(45,121.44949f)})
            {var w=RoaSectorSurface.WaterAt(p,q.x,q.y);Need(w.Inside,"witness left authored water");Need(soil.TryHeight(q.x,q.y,out float h)&&h<=w.Height-.5f,"soil still emerges before upstream face");bool blocked=RoaSectorSurface.IsWaterAt(p,q.x,q.y);Need(blocked,"removed soil became walkable water");wet.Add(new JObject{["x"]=q.x,["z"]=q.y,["soilHeight"]=h,["waterHeight"]=w.Height,["unityWaterBlocked"]=blocked});}
            var cameraObject=new GameObject("Dam final runtime camera");var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.nearClipPlane=.01f;camera.farClipPlane=1500;
            try
            {
                var b=cap.GetComponent<Renderer>().bounds;camera.orthographicSize=Mathf.Max(12,b.size.x*.36f);camera.transform.position=b.center+new Vector3(0,65,-150);camera.transform.LookAt(b.center);
                foreach(bool mobile in new[]{false,true})KromkaSceneShot.Capture(camera,Work+"/runtime-"+id+"-upstream-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);
                if(id=="z_10_13")foreach(float side in new[]{-1f,1f})
                {var focus=new Vector3(-64.46f,-5.8f,137.83f);camera.orthographicSize=9;camera.transform.position=focus+new Vector3(side*4.48f-4.47f,12,side*8.94f+2.24f);camera.transform.LookAt(focus);foreach(bool mobile in new[]{false,true})KromkaSceneShot.Capture(camera,Work+"/runtime-outlet-"+side+"-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);}
                if(id=="z_10_13")foreach(bool overhead in new[]{false,true})
                {var focus=new Vector3(-12,6,117);camera.orthographicSize=12;camera.transform.position=focus+(overhead?new Vector3(0,27,-.01f):new Vector3(-10,16,-20));camera.transform.LookAt(focus);foreach(bool mobile in new[]{false,true})KromkaSceneShot.Capture(camera,Work+"/runtime-arrival-"+(overhead?"top":"face")+"-"+(mobile?"mobile":"desktop")+".png",mobile?844:1280,mobile?390:720);}
            }
            finally{Object.DestroyImmediate(cameraObject);}
            File.WriteAllText(Work+"/runtime-"+id+".json",new JObject{["status"]="PASS",["preparedRuntimeLoaded"]=true,["walks"]=walks,["wetWitnesses"]=wet,["savedColliderMatchesRender"]=true}.ToString());
        }
    }
}
#endif
