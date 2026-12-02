#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaGroundSeamProbe
    {
        const string Key="RoaGroundSeamProbe";
        static IEnumerator routine; static JObject report;
        static string Output=>Environment.GetEnvironmentVariable("ROA_OVERLAY_PROBE_OUT");
        static RoaGroundSeamProbe()
        {
            if(AssetDatabase.IsAssetImportWorkerProcess())return;
            EditorApplication.playModeStateChanged+=s=>{
                if(!SessionState.GetBool(Key,false))return;
                if(s==PlayModeStateChange.EnteredPlayMode){routine=Audit();EditorApplication.update+=Tick;}
                if(s==PlayModeStateChange.EnteredEditMode){SessionState.SetBool(Key,false);if(Application.isBatchMode)EditorApplication.Exit(SessionState.GetInt(Key+".exit",1));}
            };
        }
        public static void Run()
        {
            Directory.CreateDirectory(Output);EditorSceneManager.playModeStartScene=null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Key,true);SessionState.SetInt(Key+".exit",1);EditorApplication.isPlaying=true;
        }
        static void Tick(){try{if(!routine.MoveNext())Finish(null);}catch(Exception e){Finish(e);}}
        static void Finish(Exception e)
        {
            routine=null;EditorApplication.update-=Tick;report["status"]=e==null?"PASS":"FAIL";report["error"]=e?.ToString();
            File.WriteAllText(Path.Combine(Output,"report.json"),report.ToString());if(e!=null)Debug.LogException(e);
            SessionState.SetInt(Key+".exit",e==null?0:1);EditorApplication.isPlaying=false;
        }
        static object Fixture(string method,params object[] args)=>typeof(RoaSurfaceOverlayProjectionProbe)
            .GetMethod(method,BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,args);
        static IEnumerator Audit()
        {
            if(Environment.GetEnvironmentVariable("ROA_TUNNEL_SEAM_ONLY")=="1")
            {var audit=TunnelAudit();while(audit.MoveNext())yield return audit.Current;yield break;}
            report=new JObject();var cases=new JArray();report["cases"]=cases;
            foreach(string id in new[]{"z_02_11"})
            {
                string path=Kromka.KromkaLocationSceneCatalog.ScenePath(id);
                var op=SceneManager.LoadSceneAsync(path,LoadSceneMode.Additive);while(!op.isDone)yield return null;
                Scene scene=SceneManager.GetSceneByPath(path);
                var marker=scene.GetRootGameObjects().SelectMany(x=>x.GetComponentsInChildren<RoaUnityLocationScene>(true)).First(x=>x.LocationId==id);
                var ground=marker.GroundRenderer;
                var host=new GameObject("SeamDiagnostic");var loader=host.AddComponent<RoaLocationLoader>();
                var referenceNode=new GameObject("IndependentGroundReference");referenceNode.transform.SetParent(host.transform,false);
                var location=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/zones/authored/"+id+".json"))));
                typeof(RoaLocationLoader).GetMethod("AdoptAuthoredEnvironment",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(loader,new object[]{scene});
                host.AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(location,null,ground);
                var source=ground.GetComponent<MeshFilter>().sharedMesh;
                var referenceMesh=new Mesh{indexFormat=UnityEngine.Rendering.IndexFormat.UInt32,
                    vertices=source.vertices.Select(ground.transform.TransformPoint).ToArray(),triangles=source.triangles};
                var reference=referenceNode.AddComponent<MeshCollider>();reference.sharedMesh=referenceMesh;Physics.SyncTransforms();
                var references=new System.Collections.Generic.List<MeshCollider>{reference};
                var meshes=new System.Collections.Generic.List<Mesh>{referenceMesh};
                foreach(var filter in ground.transform.root.GetComponentsInChildren<MeshFilter>())
                    if(filter.name==RoaSectorRailInfrastructure.CoverName || filter.name=="FreightFormationCollider" || filter.name.StartsWith("SectorBridge_",StringComparison.Ordinal))
                    {
                        var original=filter.sharedMesh;if(original==null||!original.isReadable)continue;
                        var m=new Mesh{indexFormat=UnityEngine.Rendering.IndexFormat.UInt32,vertices=original.vertices.Select(filter.transform.TransformPoint).ToArray(),triangles=original.triangles};
                        var node=new GameObject("PhysicalDeckReference");node.transform.SetParent(host.transform,false);
                        var collider=node.AddComponent<MeshCollider>();collider.sharedMesh=m;references.Add(collider);meshes.Add(m);
                    }
                Physics.SyncTransforms();
                Fixture("BindLoader",loader,ground,location);
                var fog=host.AddComponent<RoaFogOfWar>();fog.Loader=loader;fog.Build(location);
                var points=new System.Collections.Generic.List<Vector2>{new Vector2(0,-70),new Vector2(70,-85),new Vector2(-12,-110),new Vector2(32,-76)};
                var profile=RoaSectorSurface.Find(id);
                if(profile.bridges?.Length>0){var v=(Vector3)Fixture("BridgeMidpoint",profile.bridges[0]);points.Add(new Vector2(v.x,v.z));}
                int index=0;
                foreach(var p in points)
                {
                    bool hasGround=reference.Raycast(new Ray(new Vector3(p.x,2000,p.y),Vector3.down),out var hit,4000);
                    var focus=new Vector3(p.x,hasGround?hit.point.y:loader.SurfaceOverlay.HeightAt(p.x,p.y),p.y);
                    var sw=System.Diagnostics.Stopwatch.StartNew();fog.Rebuild(focus,false);sw.Stop();
                    double initial=sw.Elapsed.TotalMilliseconds;
                    int oldBuilds=fog.VisualTileBuilds; double max=0,sum=0;
                    for(int i=1;i<=32;i++){sw.Restart();fog.Rebuild(focus+Vector3.up*i*.26f,false);sw.Stop();max=Math.Max(max,sw.Elapsed.TotalMilliseconds);sum+=sw.Elapsed.TotalMilliseconds;}
                    fog.Rebuild(focus,false);
                    int heightBuilds=fog.VisualTileBuilds-oldBuilds;
                    if(heightBuilds!=0)throw new Exception("Physical floors rebuilt for observer height only");
                    var mesh=fog.GetComponentsInChildren<MeshFilter>().First(x=>x.sharedMesh.name=="VisibilityTileShadingMesh").sharedMesh;
                    var vertices=mesh.vertices.Select(fog.transform.TransformPoint).ToArray();var triangles=mesh.triangles;
                    double error=0;Vector3 worst=Vector3.zero;int curtains=0;
                    for(int j=0;j<triangles.Length;j+=3){var q=(vertices[triangles[j]]+vertices[triangles[j+1]]+vertices[triangles[j+2]])/3;
                        double diff=double.PositiveInfinity;
                        foreach(var physical in references)if(physical.Raycast(new Ray(new Vector3(q.x,2000,q.z),Vector3.down),out var physicalHit,4000))
                            diff=Math.Min(diff,Math.Abs(q.y-.16-physicalHit.point.y));
                        if(diff>error){error=diff;worst=q;}if(diff>.2)curtains++;}
                    if(error>.045 || curtains!=0)throw new Exception("Shade bridges separate surfaces: "+error);
                    // Actual horizontal travel, not just changing the reference height.
                    double walkSum=0,walkMax=0;int walkBuilds=fog.VisualTileBuilds;
                    for(int step=0;step<24;step++)
                    {
                        float x=focus.x-6+step*.5f;
                        bool onGround=reference.Raycast(new Ray(new Vector3(x,2000,focus.z),Vector3.down),out var walkHit,4000);
                        float y=onGround?walkHit.point.y:loader.SurfaceOverlay.HeightAt(x,focus.z,focus.y);
                        sw.Restart();fog.Rebuild(new Vector3(x,y,focus.z),false);sw.Stop();walkSum+=sw.Elapsed.TotalMilliseconds;walkMax=Math.Max(walkMax,sw.Elapsed.TotalMilliseconds);
                    }
                    int walkRebuilds=fog.VisualTileBuilds-walkBuilds;
                    fog.Rebuild(focus,false);
                    cases.Add(new JObject{["id"]=id,["x"]=focus.x,["y"]=focus.y,["z"]=focus.z,["groundRayHit"]=hasGround,["initialMs"]=initial,
                        ["maxInteriorError"]=error,["curtainTriangles"]=curtains,["worstX"]=worst.x,["worstZ"]=worst.z,
                        ["walkMeanMs"]=walkSum/24,["walkMaxMs"]=walkMax,["walkRebuiltTiles"]=walkRebuilds,
                        ["heightUpdatesMeanMs"]=sum/32,["heightUpdatesMaxMs"]=max,["rebuiltTiles"]=heightBuilds,["vertices"]=mesh.vertexCount,["triangles"]=mesh.triangles.Length/3});
                    Fixture("Capture",host,ground,focus,id+"-"+index+"-fog");
                    fog.enabled=false;Fixture("Capture",host,ground,focus,id+"-"+index+"-no-fog");fog.enabled=true;
                    var original=ground.sharedMaterials;
                    var unlit=new Material(Shader.Find("Universal Render Pipeline/Unlit"));unlit.color=new Color(.45f,.38f,.3f);
                    ground.sharedMaterials=original.Select(x=>unlit).ToArray();fog.enabled=false;
                    Fixture("Capture",host,ground,focus,id+"-"+index+"-flat-unlit");fog.enabled=true;
                    ground.sharedMaterials=original;Object.DestroyImmediate(unlit);
                    index++;
                }
                Object.DestroyImmediate(host);foreach(var mesh in meshes)Object.DestroyImmediate(mesh);var unload=SceneManager.UnloadSceneAsync(scene);while(!unload.isDone)yield return null;
            }
        }
        static IEnumerator TunnelAudit()
        {
            report=new JObject();string id="z_02_11",path=Kromka.KromkaLocationSceneCatalog.ScenePath(id);
            var op=SceneManager.LoadSceneAsync(path,LoadSceneMode.Additive);while(!op.isDone)yield return null;
            var scene=SceneManager.GetSceneByPath(path);
            var marker=scene.GetRootGameObjects().SelectMany(x=>x.GetComponentsInChildren<RoaUnityLocationScene>(true)).First(x=>x.LocationId==id);
            var ground=marker.GroundRenderer;var host=new GameObject("TunnelSeamDiagnostic");
            var loader=host.AddComponent<RoaLocationLoader>();
            var location=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/zones/authored/"+id+".json"))));
            typeof(RoaLocationLoader).GetMethod("AdoptAuthoredEnvironment",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(loader,new object[]{scene});
            var originalGround=ground.GetComponent<MeshFilter>().sharedMesh;
            var originalCover=ground.transform.root.GetComponentsInChildren<MeshFilter>().First(x=>x.name==RoaSectorRailInfrastructure.CoverName).sharedMesh;
            host.AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(location,null,ground);
            var cover=ground.transform.root.GetComponentsInChildren<MeshFilter>().First(x=>x.name==RoaSectorRailInfrastructure.CoverName);
            var mesh=cover.sharedMesh;var vertices=mesh.vertices;var normals=mesh.normals;
            var groups=Enumerable.Range(0,vertices.Length).GroupBy(i=>Vector3Int.RoundToInt(cover.transform.TransformPoint(vertices[i])*1024));
            float split=0;int splits=0;
            foreach(var group in groups){int first=group.First();float angle=group.Max(i=>Vector3.Angle(normals[first],normals[i]));split=Mathf.Max(split,angle);if(angle>.1f)splits++;}
            report["splitNormalPositions"]=splits;report["maxSplitNormalDegrees"]=split;
            var gm=ground.GetComponent<MeshFilter>().sharedMesh;var gv=gm.vertices;var gn=gm.normals;
            var used=new System.Collections.Generic.HashSet<int>(gm.triangles);
            var lookup=used.GroupBy(i=>Vector2Int.RoundToInt(new Vector2(ground.transform.TransformPoint(gv[i]).x,ground.transform.TransformPoint(gv[i]).z)*1024)).ToDictionary(g=>g.Key,g=>g.First());
            float gap=0,seamAngle=0;int joins=0;
            foreach(var group in groups){int i=group.First();var p=cover.transform.TransformPoint(vertices[i]);var key=Vector2Int.RoundToInt(new Vector2(p.x,p.z)*1024);
                if(!lookup.TryGetValue(key,out int gi))continue;var g=ground.transform.TransformPoint(gv[gi]);if(Mathf.Abs(p.y-g.y)>.1f)continue;
                joins++;gap=Mathf.Max(gap,Mathf.Abs(p.y-g.y));seamAngle=Mathf.Max(seamAngle,Vector3.Angle(cover.transform.worldToLocalMatrix.transpose.MultiplyVector(normals[i]),ground.transform.worldToLocalMatrix.transpose.MultiplyVector(gn[gi])));}
            report["joinedVertices"]=joins;report["maxJoinHeightGap"]=gap;report["maxJoinNormalDegrees"]=seamAngle;
            report["coverVertices"]=vertices.Length;report["coverTriangles"]=mesh.triangles.Length/3;
            bool unchanged=originalGround.vertices.SequenceEqual(gv)&&originalGround.triangles.SequenceEqual(gm.triangles)
                &&originalCover.vertices.SequenceEqual(vertices)&&originalCover.triangles.SequenceEqual(mesh.triangles);
            report["physicalGeometryUnchanged"]=unchanged;
            if(Environment.GetEnvironmentVariable("ROA_TUNNEL_SEAM_ACCEPT")=="1" && (!unchanged||splits!=0||seamAngle>.1f||joins==0))
                throw new Exception("Tunnel soil seam still has discontinuous normals or changed physical geometry");
            var focus=new Vector3(0,27.2847767f,-70);
            Fixture("Capture",host,ground,focus,"tunnel-lit");
            Fixture("Capture",host,ground,new Vector3(32,24.21253f,-76),"foundry-lit");
            var renderer=cover.GetComponent<MeshRenderer>();renderer.enabled=false;
            Fixture("Capture",host,ground,focus,"tunnel-cover-hidden");renderer.enabled=true;
            var previous=ground.sharedMaterials;var previousCover=renderer.sharedMaterials;
            var unlit=new Material(Shader.Find("Universal Render Pipeline/Unlit"));unlit.color=new Color(.45f,.38f,.3f);
            ground.sharedMaterials=previous.Select(x=>unlit).ToArray();renderer.sharedMaterials=previousCover.Select(x=>unlit).ToArray();
            Fixture("Capture",host,ground,focus,"tunnel-both-unlit");ground.sharedMaterials=previous;renderer.sharedMaterials=previousCover;Object.DestroyImmediate(unlit);
            Object.DestroyImmediate(host);var unload=SceneManager.UnloadSceneAsync(scene);while(!unload.isDone)yield return null;
        }
    }
}
#endif
