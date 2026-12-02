using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Read-only native mesh outlines and actual terrain contacts for placement authoring.</summary>
    public static class RoaNativePlacementProbe
    {
        public static void Run()
        {
            try
            {
                string input=Environment.GetEnvironmentVariable("ROA_NATIVE_PLACEMENT_OBJECTS");
                string output=Environment.GetEnvironmentVariable("ROA_NATIVE_PLACEMENT_REPORT");
                if(string.IsNullOrEmpty(input)||string.IsNullOrEmpty(output))throw new InvalidOperationException("Set native placement objects and report paths");
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var requests=JArray.Parse(File.ReadAllText(input)).OfType<JObject>();
                var reports=new List<object>();
                foreach(var group in requests.GroupBy(r=>r.Value<string>("locationId")))
                {
                    var profile=RoaSectorSurface.Find(group.Key);
                    if(profile==null||profile.legacyDam)throw new InvalidOperationException("Unsupported native measurement "+group.Key);
                    string file=profile.locationId==profile.zoneId?"data/zones/authored/":"data/locations/";
                    string text=File.ReadAllText(Path.Combine(repo,file+profile.locationId+".json"));
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(profile.locationId));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    new GameObject("NativePlacementMeasurement").AddComponent<RoaLocalTerrain>()
                        .InitializeAuthoredSurface(JsonConvert.DeserializeObject<LocationDefinition>(text),null,location.GroundRenderer);
                    Physics.SyncTransforms();
                    var ground=location.GroundRenderer.GetComponents<Collider>().Single(c=>c.enabled);
                    var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                    foreach(var request in group)
                    {
                        string id=request.Value<string>("id");
                        var marker=markers.Single(m=>m.StableObjectId==id&&m.gameObject.activeInHierarchy);
                        string prefab=request.Value<string>("prefab");
                        GameObject candidate=null;
                        Transform measured=marker.transform;
                        if(!string.IsNullOrEmpty(prefab))
                        {
                            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
                            if(asset==null)throw new InvalidOperationException("Missing native candidate prefab "+prefab);
                            candidate=new GameObject("NativePlacementCandidate");
                            candidate.transform.SetPositionAndRotation(marker.transform.position,marker.transform.rotation);
                            // Preserve the authored placement while compensating its inherited
                            // scale so the imported mesh keeps its native world dimensions.
                            candidate.transform.localScale=marker.transform.lossyScale;
                            var native=(GameObject)PrefabUtility.InstantiatePrefab(asset);
                            native.transform.SetParent(candidate.transform,false);
                            RealmOfAshes.Game.RoaApocalypseVisuals.SetNativeWorldScale(native.transform,asset.transform.localScale);
                            var nativeBounds=RealmOfAshes.Game.RoaApocalypseVisuals.LocalBounds(candidate.transform,native.GetComponentsInChildren<Renderer>(true));
                            native.transform.localPosition=new Vector3(-nativeBounds.center.x,-nativeBounds.min.y,-nativeBounds.center.z);
                            measured=candidate.transform;
                        }
                        var meshes=measured.GetComponentsInChildren<MeshRenderer>(true)
                            .Where(r=>r.enabled&&r.gameObject.activeInHierarchy)
                            .Select(r=>new {renderer=r,vertices=r.GetComponent<MeshFilter>()?.sharedMesh?.vertices
                                .Select(v=>r.transform.TransformPoint(v)).ToArray()})
                            .Where(r=>r.vertices!=null&&r.vertices.Length>0).ToArray();
                        var vertices=meshes.SelectMany(r=>r.vertices).ToArray();
                        if(vertices.Length==0)throw new InvalidOperationException("No actual native mesh "+id);
                        float bottom=vertices.Min(v=>v.y);
                        var footer=Hull(vertices.Where(v=>v.y<=bottom+.08f).Select(v=>new Vector2(v.x,v.z)));
                        if(footer.Length<3)throw new InvalidOperationException("Degenerate native footer "+id);
                        var samples=new List<Vector2>{footer.Aggregate(Vector2.zero,(sum,v)=>sum+v)/footer.Length};
                        for(int i=0;i<footer.Length;i++){samples.Add(footer[i]);samples.Add((footer[i]+footer[(i+1)%footer.Length])*.5f);}
                        var contacts=samples.Select(point=>
                        {
                            if(!ground.Raycast(new Ray(new Vector3(point.x,bottom+1000,point.y),Vector3.down),out var hit,2500))
                                throw new InvalidOperationException("Missing actual terrain contact "+id);
                            return new{x=point.x,z=point.y,bottom,ground=hit.point.y,gap=bottom-hit.point.y};
                        }).ToArray();
                        reports.Add(new {zone=profile.zoneId,locationId=profile.locationId,id,
                            prefab,position=new[]{measured.position.x,measured.position.y,measured.position.z},
                            scale=new[]{measured.lossyScale.x,measured.lossyScale.y,measured.lossyScale.z},
                            bottom,footer=footer.Select(v=>new[]{v.x,v.y}),contacts,
                            meshHulls=meshes.Select(r=>new{name=r.renderer.name,minY=r.vertices.Min(v=>v.y),maxY=r.vertices.Max(v=>v.y),
                                hull=Hull(r.vertices.Select(v=>new Vector2(v.x,v.z))).Select(v=>new[]{v.x,v.y}).ToArray()}).ToArray()});
                        if(candidate!=null)Object.DestroyImmediate(candidate);
                    }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output,JsonConvert.SerializeObject(new{schema="roa.nativePlacementMeasurement.v1",reports},Formatting.Indented)+"\n");
                Debug.Log("[NATIVE PLACEMENT] PASS: "+reports.Count+" actual native outlines and terrain measurements; candidate acceptance remains separate.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static Vector2[] Hull(IEnumerable<Vector2> values)
        {
            var points=values.Distinct().OrderBy(v=>v.x).ThenBy(v=>v.y).ToArray();
            if(points.Length<3)return points;
            float Cross(Vector2 a,Vector2 b,Vector2 c)=>(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
            var lower=new List<Vector2>();var upper=new List<Vector2>();
            foreach(var point in points){while(lower.Count>=2&&Cross(lower[lower.Count-2],lower.Last(),point)<=0)lower.RemoveAt(lower.Count-1);lower.Add(point);}
            foreach(var point in points.Reverse()){while(upper.Count>=2&&Cross(upper[upper.Count-2],upper.Last(),point)<=0)upper.RemoveAt(upper.Count-1);upper.Add(point);}
            return lower.Take(lower.Count-1).Concat(upper.Take(upper.Count-1)).ToArray();
        }
    }
}
