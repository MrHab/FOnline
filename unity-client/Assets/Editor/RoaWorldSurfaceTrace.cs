#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]public static class RoaWorldSurfaceTrace
    {
        const string Work="D:/FOnline-work-runtime/grounded-rail";
        static RoaWorldSurfaceTrace(){if(!AssetDatabase.IsAssetImportWorkerProcess())EditorApplication.update+=Poll;}
        static void Poll(){const string file="Library/WorldSurfaceTrace.request";if(EditorApplication.isCompiling||EditorApplication.isUpdating||!File.Exists(file))return;File.Delete(file);var setup=EditorSceneManager.GetSceneManagerSetup();try{Run();}catch(Exception e){File.WriteAllText(Work+"/trace-error.txt",e.ToString());Debug.LogException(e);}finally{EditorSceneManager.RestoreSceneManagerSetup(setup);}}
        static string PathOf(Transform t){var path=t.name;while(t.parent!=null){t=t.parent;path=t.name+"/"+path;}return path;}
        static void Run()
        {
            typeof(RoaGroundedWesternRail).GetMethod("LoadSaved",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
            var ids=((JArray)JObject.Parse(File.ReadAllText(Work+"/selection.json"))["zoneIds"]).Values<string>().ToArray();var rows=new JArray();
            foreach(string id in ids){var p=RoaSectorSurface.AllProfiles.Single(p=>p.zoneId==id);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));var local=Object.FindFirstObjectByType<RoaUnityLocationScene>();bool matches=(bool)typeof(RoaWorldSurfaceBaker).GetMethod("SavedGeometryMatchesCurrent",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{p,local.GroundRenderer});rows.Add(new JObject{["id"]=id,["groundMatchesCurrent"]=matches,["expectedOwnedRails"]=new JArray((p.railInfrastructure??Array.Empty<RoaSectorSurface.RailInfrastructure>()).Where(r=>!r.foreign&&r.id.Contains("_ore_grounded_west_")).Select(r=>r.id)),["savedRailRoots"]=new JArray(local.GetComponentsInChildren<RoaDamRoadRailProjection>(true).Select(r=>r.name))});}
            File.WriteAllText(Work+"/native-geometry-audit.json",rows.ToString());
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
            foreach(bool cascade in new[]{false,true})
            {
                var selected=cascade?new[]{"z_10_12","z_10_13","z_11_12","z_11_13"}:ids;var views=appearances.Where(a=>selected.Contains(a.name.Replace("_LocalAppearance",""))).ToArray();foreach(var a in views)a.SetMobile(false);
                var rs=views.SelectMany(a=>a.GetComponentsInChildren<Renderer>(true)).Where(r=>r.name.StartsWith("WorldSectorGround_")).ToArray();Bounds b=rs.First().bounds;foreach(var r in rs)b.Encapsulate(r.bounds);
                var owner=new GameObject("Actual screenshot ray trace");var cam=owner.AddComponent<Camera>();cam.orthographic=true;cam.orthographicSize=cascade?Mathf.Max(b.size.z*.65f,b.size.x*.35f):Mathf.Max(b.size.z*.62f,b.size.x*.36f);cam.nearClipPlane=.001f;cam.farClipPlane=3000;cam.enabled=false;float size=cam.orthographicSize;cam.transform.position=b.center+(cascade?new Vector3(size*.25f,size*2.5f,-size*.8f):new Vector3(0,50,-15));cam.transform.LookAt(b.center);var rt=new RenderTexture(1280,720,24);cam.targetTexture=rt;cam.aspect=1280f/720;
                var samples=cascade?new[]{new Vector2(555,607),new Vector2(650,635),new Vector2(760,664)}:new[]{new Vector2(445,344),new Vector2(540,300),new Vector2(636,256)};var hits=new JArray();
                foreach(var point in samples){var ray=cam.ScreenPointToRay(new Vector3(point.x,720-point.y,0));var found=new List<(float distance,MeshRenderer renderer,Vector3 at)>();foreach(var r in map.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy)){if(!r.bounds.IntersectRay(ray))continue;var f=r.GetComponent<MeshFilter>();if(f?.sharedMesh==null||!f.sharedMesh.isReadable)continue;var v=f.sharedMesh.vertices;var t=f.sharedMesh.triangles;float nearest=float.PositiveInfinity;for(int i=0;i<t.Length;i+=3){var a=f.transform.TransformPoint(v[t[i]]);var edge1=f.transform.TransformPoint(v[t[i+1]])-a;var edge2=f.transform.TransformPoint(v[t[i+2]])-a;var cross=Vector3.Cross(ray.direction,edge2);float d=Vector3.Dot(edge1,cross);if(Mathf.Abs(d)<1e-10f)continue;var s=ray.origin-a;float u=Vector3.Dot(s,cross)/d;if(u<0||u>1)continue;var q=Vector3.Cross(s,edge1);float w=Vector3.Dot(ray.direction,q)/d;if(w<0||u+w>1)continue;float distance=Vector3.Dot(edge2,q)/d;if(distance>=0)nearest=Mathf.Min(nearest,distance);}if(!float.IsInfinity(nearest))found.Add((nearest,r,ray.GetPoint(nearest)));}
                    hits.Add(new JObject{["pixel"]=new JArray(point.x,point.y),["hits"]=new JArray(found.OrderBy(x=>x.distance).Take(6).Select(x=>new JObject{["path"]=PathOf(x.renderer.transform),["mesh"]=AssetDatabase.GetAssetPath(x.renderer.GetComponent<MeshFilter>().sharedMesh),["distance"]=x.distance,["at"]=new JArray(x.at.x,x.at.y,x.at.z)}))});}
                File.WriteAllText(Work+(cascade?"/trace-cascade.json":"/trace-rail.json"),hits.ToString());Object.DestroyImmediate(owner);Object.DestroyImmediate(rt);
            }
        }
    }
}
#endif
