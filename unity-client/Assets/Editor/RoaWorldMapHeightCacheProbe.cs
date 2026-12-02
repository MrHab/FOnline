using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldMapHeightCacheProbe
    {
        private static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        public static void Run()
        {
            try{Verify();if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static float Reference(RoaWorldMapSectorAppearance a,Mesh mesh,RoaMeshSurfaceHeight ground,RoaMeshSurfaceHeight[] covers,Vector2 point)
        {
            Bounds b=mesh.bounds;
            float x=Mathf.Lerp(b.min.x,b.max.x,(point.x-a.MapMin.x)/(a.MapMax.x-a.MapMin.x));
            float z=Mathf.Lerp(b.max.z,b.min.z,(point.y-a.MapMin.y)/(a.MapMax.y-a.MapMin.y));
            if(!ground.TryHeight(x,z,out float value))return float.NaN;
            foreach(var cover in covers)
            {
                if(cover.TryHeight(x,z,out float above))value=Mathf.Max(value,above);
            }
            return a.transform.localPosition.y+value*a.transform.localScale.y;
        }
        public static void Verify()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Height cache probe requires Edit mode.");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Preserve unsaved scenes before the probe.");
            var scene=EditorSceneManager.OpenScene("Assets/Scenes/Kromka/KromkaGlobalMap.unity",OpenSceneMode.Single);
            var authored=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
            var appearances=authored.SectorAppearances.Where(a=>a!=null).OrderBy(a=>a.name,StringComparer.Ordinal).ToArray();
            Need(appearances.Length>=197,"Saved global map is incomplete.");
            RoaWorldMapHeightCache.Clear();GC.Collect();GC.WaitForPendingFinalizers();
            long before=GC.GetTotalMemory(true),peak=0;int samples=0,repeated=0;float maxError=0;
            var rows=new JArray();var expected=new Dictionary<string,float>();
            float[] fractions={0f,.5f,1f};
            for(int lod=0;lod<2;lod++)
            {
                foreach(var a in appearances)
                {
                    a.SetMobile(lod==1);Mesh mesh=lod==1?a.MobileGround:a.DesktopGround;
                    Need(mesh!=null,"Missing saved map ground: "+a.name);
                    var reference=new RoaMeshSurfaceHeight(mesh);
                    var covers=(a.SurfaceCovers??Array.Empty<Mesh>()).Where(m=>m!=null).Select(m=>new RoaMeshSurfaceHeight(m)).ToArray();
                    foreach(float u in fractions)foreach(float v in fractions)
                    {
                        var point=new Vector2(Mathf.Lerp(a.MapMin.x,a.MapMax.x,u),Mathf.Lerp(a.MapMin.y,a.MapMax.y,v));
                        float wanted=Reference(a,mesh,reference,covers,point);
                        bool hit=a.TryHeight(point,out float height);
                        Need(hit==!float.IsNaN(wanted),"Height coverage differs: "+a.name);
                        if(hit){float error=Mathf.Abs(height-wanted);maxError=Mathf.Max(maxError,error);Need(error<=.00001f,"Saved mesh height changed: "+a.name);}
                        expected[lod+"/"+a.name+"/"+u+"/"+v]=hit?height:float.NaN;samples++;
                        peak=Math.Max(peak,RoaWorldMapHeightCache.RetainedBytes);
                        Need(RoaWorldMapHeightCache.Count<=RoaWorldMapHeightCache.MaximumEntries&&RoaWorldMapHeightCache.RetainedBytes<=RoaWorldMapHeightCache.BudgetBytes,"Unbounded height cache.");
                    }
                    rows.Add(new JObject{["sector"]=a.name,["mobile"]=lod==1,["samplerBytes"]=reference.EstimatedStorageBytes});
                }
                // Reverse order revisits evicted neighbours and shared borders.
                foreach(var a in appearances.Reverse())foreach(float u in fractions)foreach(float v in fractions)
                {
                    var point=new Vector2(Mathf.Lerp(a.MapMin.x,a.MapMax.x,u),Mathf.Lerp(a.MapMin.y,a.MapMax.y,v));
                    float wanted=expected[lod+"/"+a.name+"/"+u+"/"+v];
                    bool hit=a.TryHeight(point,out float height);Need(hit==!float.IsNaN(wanted)&&(!hit||Mathf.Abs(height-wanted)<=.00001f),"Eviction changed a height: "+a.name);repeated++;
                    peak=Math.Max(peak,RoaWorldMapHeightCache.RetainedBytes);
                    Need(RoaWorldMapHeightCache.Count<=RoaWorldMapHeightCache.MaximumEntries&&RoaWorldMapHeightCache.RetainedBytes<=RoaWorldMapHeightCache.BudgetBytes,"Repeated sweep exceeded the cache budget.");
                }
                RoaWorldMapHeightCache.Clear();Need(RoaWorldMapHeightCache.Count==0&&RoaWorldMapHeightCache.RetainedBytes==0,"Cache release failed.");
            }
            // Exercise the actual background overlay coroutine which exhausted
            // the WebGL heap, including its completion/release path.
            var host=new GameObject("WorldMapHeightCacheProbe");var map=host.AddComponent<RoaWorldMap3D>();
            map.AttachForProbe(scene,authored,true);
            var zones=new List<JObject>();
            for(int y=0;y<16;y++)for(int x=0;x<16;x++)zones.Add(new JObject{["id"]="probe_"+x+"_"+y,["col"]=x,["row"]=y,["mode"]="peace"});
            var build=map.BuildZonesIncrementally(zones,20f,_=>Color.gray);int yields=0;
            while(build.MoveNext()){yields++;Need(RoaWorldMapHeightCache.RetainedBytes<=RoaWorldMapHeightCache.BudgetBytes,"Overlay exceeded height cache budget.");}
            Need(!map.IsBuildingZones&&RoaWorldMapHeightCache.Count==0,"Overlay completion retained samplers.");
            map.ReliefAt(new Vector2(290,190));map.Close();Need(RoaWorldMapHeightCache.Count==0,"Map close retained samplers.");
            Object.DestroyImmediate(host);long after=GC.GetTotalMemory(true);
            var report=new JObject{["status"]="PASS",["sectors"]=appearances.Length,["samples"]=samples,["repeatedSamples"]=repeated,["maxHeightError"]=maxError,["peakSamplerBytes"]=peak,["budgetBytes"]=RoaWorldMapHeightCache.BudgetBytes,["retainedManagedDelta"]=after-before,["backgroundOverlayZones"]=zones.Count,["overlayYields"]=yields,["meshes"]=rows};
            Directory.CreateDirectory("Logs");File.WriteAllText("Logs/world-map-height-cache-probe.json",report.ToString());
            Debug.Log("[ROA] World map height cache PASS: "+samples+" exact saved-mesh samples, "+repeated+" repeats, peak "+peak+" bytes.");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        }
    }
}
