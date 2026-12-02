#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaLocationTransitionPerformanceProbe
    {
        const string Key="Roa.LocationTransitionPerformance";
        static string Work=>Environment.GetEnvironmentVariable("ROA_TRANSITION_PROBE_OUT")??"D:/FOnline-work-runtime/location-performance/baseline";
        static IEnumerator routine;static JObject report;
        static RoaLocationTransitionPerformanceProbe()
        {
            if(AssetDatabase.IsAssetImportWorkerProcess())return;
            EditorApplication.playModeStateChanged+=state=>{
                if(!SessionState.GetBool(Key,false))return;
                if(state==PlayModeStateChange.EnteredPlayMode){routine=Audit();EditorApplication.update+=Tick;}
                if(state==PlayModeStateChange.EnteredEditMode){SessionState.SetBool(Key,false);EditorSceneManager.playModeStartScene=AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key+".start",""));if(Application.isBatchMode)EditorApplication.Exit(SessionState.GetInt(Key+".exit",1));}
            };
        }
        public static void Run()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");
            Directory.CreateDirectory(Work);SessionState.SetBool(Key,true);SessionState.SetInt(Key+".exit",1);SessionState.SetString(Key+".start",AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            EditorSceneManager.playModeStartScene=null;EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorApplication.isPlaying=true;
        }
        static void Tick(){try{if(!routine.MoveNext())Finish(null);}catch(Exception e){Finish(e);}}
        static void Finish(Exception e)
        {
            EditorApplication.update-=Tick;routine=null;if(report==null)report=new JObject();report["status"]=e==null?"PASS":"FAIL";report["error"]=e?.ToString();File.WriteAllText(Work+"/report.json",report.ToString(Formatting.Indented));
            if(e!=null)Debug.LogException(e);else Debug.Log("[LOCATION TRANSITION PERFORMANCE] PASS "+Work);SessionState.SetInt(Key+".exit",e==null?0:1);EditorApplication.isPlaying=false;
        }
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
        static IEnumerator Audit()
        {
            report=new JObject{["scope"]="Real additive Unity scenes in Play Mode, loader + fog + cutaway; excludes HTTP/server travel and one-time catalog decode",["cases"]=new JArray()};
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            var profileInput=JObject.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("ROA_TRANSITION_PROBE_INPUT")??"D:/FOnline-work-runtime/location-performance/profiles.json"));
            var profiles=((JArray)profileInput["profiles"]).OfType<JObject>().Select(p=>RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p=>p.locationId);
            typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,profiles);
            var definitions=new Dictionary<string,LocationDefinition>();foreach(string id in new[]{"sluiceCity","z_10_13"})definitions[id]=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repo,id.StartsWith("z_")?"data/zones/authored/"+id+".json":"data/locations/"+id+".json")));
            var host=new GameObject("LocationTransitionProbe");var loader=host.AddComponent<RoaLocationLoader>();typeof(RoaLocationLoader).GetField("_locations",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(loader,definitions);
            var fog=host.AddComponent<RoaFogOfWar>();fog.Loader=loader;var roof=host.AddComponent<RoaRoofCutaway>();
            foreach(string id in new[]{"sluiceCity","z_10_13","sluiceCity","z_10_13","sluiceCity"})
            {
                roof.Clear();bool done=false,ok=false;string error=null;var timer=System.Diagnostics.Stopwatch.StartNew();
                loader.StartCoroutine(loader.LoadLocation(id,null,(pass,summary)=>{done=true;ok=pass;error=summary;}));
                double longestTick=0;float before=Time.realtimeSinceStartup;while(!done){Need(timer.Elapsed.TotalSeconds<120,"Location timed out "+id);yield return null;float now=Time.realtimeSinceStartup;longestTick=Math.Max(longestTick,(now-before)*1000);before=now;}
                Need(ok,error);Need(loader.Current?.Id==id&&loader.CurrentGroundRenderer!=null,"Wrong scene/ground "+id);
                var ground=loader.CurrentGroundRenderer.GetComponent<MeshCollider>();Need(ground!=null&&ground.sharedMesh!=null,"No native ground collider");
                var phase=System.Diagnostics.Stopwatch.StartNew();fog.Build(definitions[id]);roof.Build(definitions[id],loader);double presentation=phase.Elapsed.TotalMilliseconds;
                Vector3 focus=Vector3.zero;Need(ground.Raycast(new Ray(new Vector3(0,1000,0),Vector3.down),out var hit,2000),"Native ground ray failed");focus=hit.point;
                float sampled=loader.SurfaceOverlay.HeightAt(focus.x,focus.z);Need(Mathf.Abs(sampled-focus.y)<.12f,"Sampler differs from ground");fog.Rebuild(focus,false);
                var row=new JObject{["id"]=id,["loadMs"]=loader.LastLoadMilliseconds,["sceneMs"]=loader.LastSceneMilliseconds,["groundMs"]=loader.LastGroundMilliseconds,["objectsMs"]=loader.LastObjectsMilliseconds,["surfaceMs"]=loader.LastSurfaceMilliseconds,["fogAndRoofMs"]=presentation,["largestObservedTickMs"]=longestTick,["nativeGroundHeight"]=hit.point.y,["sampledGroundHeight"]=sampled,["sceneCount"]=SceneManager.sceneCount,["activeNativeLocations"]=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Length};
                ((JArray)report["cases"]).Add(row);File.WriteAllText(Work+"/progress.json",report.ToString(Formatting.Indented));
                row["preparedTextures"]=loader.CurrentTerrain.UsesPreparedSurface;row["reusedSurfaceIndex"]=loader.SurfaceOverlay.ReusedPreparedGeometry;row["cachedGroundCount"]=RoaSurfaceOverlaySampler.PreparedGeometryCount;
                Need(row.Value<int>("activeNativeLocations")==1,"Inactive previous scene leaks active geometry");
                if(loader.CurrentTerrain.UsesPreparedSurface){
                    var terrain=loader.CurrentTerrain;var texture=loader.CurrentGroundRenderer.sharedMaterial.GetTexture("_BaseMap");var mask=terrain.SurfaceMaskTexture;
                    Need(mask!=null&&mask.isReadable,"Prepared mask lost puddle/footprint access");
                    var map=new JArray();for(int z=0;z<definitions[id].TileDepth;z++){var mapRow=new JArray();for(int x=0;x<definitions[id].TileWidth;x++)mapRow.Add(0);map.Add(mapRow);}map[0][0]=5;
                    Need(loader.ApplyWorldMap(map)&&!loader.ApplyWorldMap(map),"Authoritative map update/signature ignored");
                    Need(terrain.AuthoritativeMapWidth==definitions[id].TileWidth&&terrain.AuthoritativeMapDepth==definitions[id].TileDepth,"Prepared map dimensions stale");
                    Need(terrain.SurfaceMaskTexture==mask&&loader.CurrentGroundRenderer.sharedMaterial.GetTexture("_BaseMap")==texture,"Sector map update replaced immutable saved geography");
                    row["mapUpdatesPreservePreparedTextures"]=true;
                }
                if(((JArray)report["cases"]).Count==5)Capture(loader,definitions[id],focus);
                yield return null;
            }
            CheckPreparedMask();CheckGeometryCache();roof.Clear();loader.ClearLocation();yield return null;Need(loader.Current==null&&!loader.IsLoading&&RoaSurfaceOverlaySampler.PreparedGeometryCount==0,"Logout did not clear location/cache");Object.Destroy(host);
        }
        static void CheckPreparedMask()
        {
            var source=new Texture2D(16,16,TextureFormat.RGBA32,false,true);var expected=new Color32[256];for(int y=0;y<16;y++)for(int x=0;x<16;x++)expected[y*16+x]=new Color32((byte)(x<8?64:192),(byte)(y<8?32:160),96,255);source.SetPixels32(expected);source.Apply(false,true);
            var mask=(Texture2D)typeof(RoaLocalTerrain).GetMethod("ReadableMask",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{source});
            try{Need(mask!=null&&mask.isReadable,"Non-readable prepared mask did not become readable");foreach(int y in new[]{2,12})foreach(int x in new[]{2,12}){Color actual=mask.GetPixel(x,y);Color reference=expected[y*16+x];Need(Mathf.Abs(actual.r-reference.r)<.01f&&Mathf.Abs(actual.g-reference.g)<.01f&&Mathf.Abs(actual.b-reference.b)<.01f,"Prepared mask changed linear values or orientation");}report["preparedMaskReadback"]="PASS: non-readable source, linear RGB, orientation, CPU access";}finally{Object.Destroy(source);Object.Destroy(mask);}
        }
        static void CheckGeometryCache()
        {
            RoaSurfaceOverlaySampler.ClearPreparedCache();var fixtures=new List<GameObject>();var meshes=new List<Mesh>();
            try{
                for(int i=0;i<3;i++){var go=new GameObject("ImmutableGroundFixture"+i);fixtures.Add(go);var mesh=new Mesh{vertices=new[]{new Vector3(-2,i,-2),new Vector3(2,i,-2),new Vector3(-2,i,2),new Vector3(2,i,2)},triangles=new[]{0,2,1,1,2,3}};meshes.Add(mesh);go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>();}
                var a=fixtures[0].GetComponent<Renderer>();Need(!new RoaSurfaceOverlaySampler(a,true).ReusedPreparedGeometry,"First index was not built");Need(new RoaSurfaceOverlaySampler(a,true).ReusedPreparedGeometry,"Prepared index was not reused");
                new RoaSurfaceOverlaySampler(fixtures[1].GetComponent<Renderer>(),true);new RoaSurfaceOverlaySampler(fixtures[2].GetComponent<Renderer>(),true);Need(RoaSurfaceOverlaySampler.PreparedGeometryCount==2,"Cache exceeds two grounds");Need(!new RoaSurfaceOverlaySampler(a,true).ReusedPreparedGeometry,"Oldest ground was not evicted");
                fixtures[0].transform.position=Vector3.up*3;var moved=new RoaSurfaceOverlaySampler(a,true);Need(!moved.ReusedPreparedGeometry&&Mathf.Abs(moved.HeightAt(0,0)-3)<.001f,"Transformed ground reused stale heights");
                var vertices=meshes[0].vertices;for(int i=0;i<vertices.Length;i++)vertices[i].y=2;meshes[0].vertices=vertices;var mutable=new RoaSurfaceOverlaySampler(a);Need(!mutable.ReusedPreparedGeometry&&Mathf.Abs(mutable.HeightAt(0,0)-5)<.001f,"Mutable ground used prepared cache");
                RoaSurfaceOverlaySampler.ClearPreparedCache();Need(RoaSurfaceOverlaySampler.PreparedGeometryCount==0,"Memory-pressure cache release failed");report["cacheBehavior"]="PASS: reuse, two-ground bound, eviction, transformed/mutable grounds, release";
            }finally{RoaSurfaceOverlaySampler.ClearPreparedCache();foreach(var go in fixtures)Object.Destroy(go);foreach(var mesh in meshes)Object.Destroy(mesh);}
        }
        static void Capture(RoaLocationLoader loader,LocationDefinition definition,Vector3 focus)
        {
            var host=new GameObject("TransitionEvidenceCamera");var camera=host.AddComponent<Camera>();camera.orthographic=true;camera.orthographicSize=22;camera.farClipPlane=2000;camera.transform.rotation=Quaternion.Euler(55,0,0);camera.transform.position=focus-camera.transform.forward*150;
            var lighting=host.AddComponent<RoaWorldLighting>();lighting.FollowServerWorldHour=false;lighting.FixedWorldHour=RoaWorldLighting.WebFixedWorldHour;lighting.SetLocation(definition,loader.CurrentGroundRenderer);lighting.SetLocalWorldActive(true);
            var materials=Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None).SelectMany(r=>r.sharedMaterials).Where(m=>m!=null&&m.shader!=null&&m.shader.name==RoaGroundTextures.ShaderName).Distinct().ToArray();
            foreach(bool mobile in new[]{false,true}){int w=mobile?1280:1920,h=mobile?720:1080;var rt=new RenderTexture(w,h,24);var image=new Texture2D(w,h,TextureFormat.RGB24,false);var previous=RenderTexture.active;var keywords=materials.ToDictionary(m=>m,m=>m.IsKeywordEnabled(RoaGroundTextures.LiteKeyword));try{foreach(var m in materials)if(mobile)m.EnableKeyword(RoaGroundTextures.LiteKeyword);else m.DisableKeyword(RoaGroundTextures.LiteKeyword);camera.aspect=w/(float)h;camera.targetTexture=rt;rt.Create();camera.Render();camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,w,h),0,0);image.Apply();File.WriteAllBytes(Work+"/"+(mobile?"mobile":"desktop")+".png",image.EncodeToPNG());}finally{foreach(var pair in keywords)if(pair.Value)pair.Key.EnableKeyword(RoaGroundTextures.LiteKeyword);else pair.Key.DisableKeyword(RoaGroundTextures.LiteKeyword);camera.targetTexture=null;RenderTexture.active=previous;rt.Release();Object.Destroy(rt);Object.Destroy(image);}}Object.Destroy(host);
        }
    }
}
#endif
