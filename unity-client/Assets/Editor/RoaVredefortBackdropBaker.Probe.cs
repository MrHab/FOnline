#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaVredefortBackdropBaker
    {
        public static void Probe()
        {
            try{ProbeSaved();if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static void ProbeSaved()
        {
            var report=new JArray();
            var config=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/world-exterior-landscape.json"))));
            foreach(bool mobile in new[]{false,true})
            {
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                EditorSceneManager.OpenScene(RoaWorldMapSceneSplitBaker.DetailPath,OpenSceneMode.Additive);
                var authored=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();
                var owners=authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
                Need(owners.Length==197,"Saved sector count changed");
                var surface=authored.GetComponentInChildren<RoaWorldExteriorSurface>(true);
                Need(surface!=null,"Missing saved exterior surface");
                var landscape=new Landscape(config,owners,mobile);
                var map=new GameObject("VredefortSavedProbe").AddComponent<RoaWorldMap3D>();
                map.SetWorldSize(380,300);map.AttachForProbe(scene,authored,mobile);
                Need(surface.DesktopDetail.activeSelf!=mobile&&surface.MobileDetail.activeSelf==mobile,"Exterior LOD mismatch");
                Need(owners.All(o=>o.DesktopDetail.activeSelf!=mobile&&o.MobileDetail.activeSelf==mobile),"Prepared LOD mismatch");
                Need(surface.GetComponentsInChildren<Collider>(true).Length==0,"Exterior gameplay colliders");
                Need(surface.GetComponentsInChildren<Animator>(true).Length==0,"Exterior simulation components");
                Need(!surface.TryHeight(new Vector2(190,150),out _),"Exterior filled a playable hole");
                float seamMax=0;int seams=0;
                foreach(var edge in landscape.edges)
                {
                    var saved=landscape.boundaries[edge.owner];
                    foreach(var p in saved.Points(edge).Concat(Enumerable.Range(1,39).Select(i=>Vector2.Lerp(edge.a,edge.b,i/40f))))
                    {
                        Need(surface.TryHeight(p,out float h),"Exterior seam hole at "+p);
                        float delta=Mathf.Abs(h-saved.Height(p));seamMax=Mathf.Max(seamMax,delta);seams++;
                    }
                }
                Need(seamMax<.001f,"Exterior seam height error: "+seamMax);
                var active=mobile?surface.MobileDetail:surface.DesktopDetail;
                var mesh=mobile?surface.MobileMesh:surface.DesktopMesh;
                var ground=new RoaMeshSurfaceHeight(mesh);
                var road=active.transform.Find("Two accepted tract continuations").GetComponent<MeshFilter>().sharedMesh;
                float roadMax=0;int roadSamples=0;
                void Contact(Vector3 p)
                {
                    Need(ground.TryHeight(p.x,p.z,out float h),"Road over exterior hole");
                    roadMax=Mathf.Max(roadMax,Mathf.Abs(p.y-h-.002f));roadSamples++;
                }
                var rv=road.vertices;foreach(var p in rv)Contact(p);
                var rt=road.triangles;for(int i=0;i<rt.Length;i+=3)Contact((rv[rt[i]]+rv[rt[i+1]]+rv[rt[i+2]])/3);
                Need(roadMax<.0002f,"Road/LOD ground contact error: "+roadMax);
                var water=surface.transform.Find("Rivers through eroded ridge gaps").GetComponent<MeshFilter>().sharedMesh;
                var wv=water.vertices;var wt=water.triangles;int wetSamples=0;float dryIntrusion=0;
                for(int i=0;i<wt.Length;i+=3)
                {
                    Vector3 p=(wv[wt[i]]+wv[wt[i+1]]+wv[wt[i+2]])/3;
                    Need(ground.TryHeight(p.x,p.z,out float h),"Water over exterior ground hole");
                    dryIntrusion=Mathf.Max(dryIntrusion,h-p.y);wetSamples++;
                }
                Need(dryIntrusion<.003f,"Dry terrain intrudes through exterior river: "+dryIntrusion);
                int triangles=0;
                foreach(var filter in surface.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&(f.sharedMesh.name.StartsWith("Exterior")||f.sharedMesh==mesh)))
                {
                    var built=filter.sharedMesh;Need(AssetDatabase.Contains(built),"Transient exterior mesh");
                    var vertices=built.vertices;var indices=built.triangles;
                    for(int i=0;i<indices.Length;i+=3)
                    {
                        var centre=(vertices[indices[i]]+vertices[indices[i+1]]+vertices[indices[i+2]])/3;
                        Vector2 point=new Vector2(centre.x*10+190,150-centre.z*10);
                        // A centroid strictly inside a protected cell means overlapping surfaces.
                        if(landscape.Inside(point))
                        {
                            float x=point.x/20,y=point.y/20;
                            Need(Mathf.Abs(x-Mathf.Round(x))<.0001f||Mathf.Abs(y-Mathf.Round(y))<.0001f,"Exterior triangle inside prepared sector at "+point);
                        }
                        triangles++;
                    }
                }
                foreach(var renderer in surface.GetComponentsInChildren<MeshRenderer>(false))
                    foreach(var material in renderer.sharedMaterials)
                        Need(material!=null&&AssetDatabase.Contains(material)&&material.shader!=null&&!ShaderUtil.ShaderHasError(material.shader),"Broken exterior material: "+renderer.name);
                int plants=active.transform.Find("Native habitat groups").childCount;
                Need(plants==(int)config["ecology"][mobile?"mobileBudget":"desktopBudget"],"Habitat LOD budget mismatch");
                foreach(Transform item in active.transform.Find("Native habitat groups"))
                {
                    var prefab=PrefabUtility.GetCorrespondingObjectFromSource(item.gameObject);
                    Need(prefab!=null&&item.localScale==prefab.transform.localScale,"Native habitat scale changed");
                }
                string suffix=mobile?"mobile":"desktop";int width=mobile?844:1600,height=mobile?390:900;
                void Capture(string name,Vector2 focus,float distance,float yaw,float pitch)
                {
                    map.FocusOn(focus,distance);map.SetView(yaw,pitch);map.CaptureTo(Output+"/after-"+name+"-"+suffix+".png",width,height);
                }
                Capture("overview",new Vector2(190,150),42,0,72);
                Capture("oblique",new Vector2(190,150),42,-20,40);
                Capture("northwest-ridges",new Vector2(35,45),16,-20,50);
                Capture("north-river",new Vector2(258,15),8,0,68);
                Capture("west-road",new Vector2(20,155),6,0,62);
                Capture("east-road",new Vector2(360,91),6,0,62);
                Capture("south-river",new Vector2(227,287),8,0,68);
                float originalFov=map.MapCamera.fieldOfView;
                map.MapCamera.fieldOfView=80;
                Capture("geology-plan",new Vector2(190,150),42,0,82);
                map.MapCamera.fieldOfView=originalFov;
                int pickingChecks=0;
                foreach(var point in new[]{new Vector2(10,120),new Vector2(190,150)})
                {
                    map.FocusOn(point,6);map.SetView(0,84);
                    Vector3 pixel=map.MapCamera.ViewportToScreenPoint(new Vector3(.5f,.5f,0));
                    Need(map.ScreenToPoint(pixel,out Vector2 picked)&&Vector2.Distance(picked,point)<.15f,"Actual map picking mismatch at "+point+": "+picked);
                    pickingChecks++;
                }
                report.Add(new JObject{["mobile"]=mobile,["preparedSectors"]=owners.Length,["seamSamples"]=seams,["maxSeamError"]=seamMax,["roadSamples"]=roadSamples,["maxRoadContactError"]=roadMax,["waterSamples"]=wetSamples,["dryTerrainIntrusion"]=dryIntrusion,["checkedExteriorTriangles"]=triangles,["nativeProps"]=plants,["vertices"]=mesh.vertexCount,["actualCameraPickingChecks"]=pickingChecks});
                Object.DestroyImmediate(map.gameObject);
            }
            File.WriteAllText(Output+"/probe.json",new JObject{["status"]="PASS",["savedSceneReloaded"]=true,["modes"]=report}.ToString());
            Debug.Log("[VREDEFORT] PASS saved geometry, LOD, seam/contact, materials and actual PC/mobile captures.");
        }
    }
}
#endif
