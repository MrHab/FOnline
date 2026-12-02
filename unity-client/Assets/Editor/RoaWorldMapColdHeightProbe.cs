using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldMapColdHeightProbe
    {
        private static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        public static void Run()
        {
            try{Verify();if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void RunAndBuildScripts()
        {
            Verify();
            RoaWorldMapLabelAnchorProbe.Verify();
            RoaWebGlStagingBuild.BuildScriptsOnly();
        }
        public static void RunLabelsAndBuildScripts()
        {
            RoaWorldMapLabelAnchorProbe.Verify();
            RoaWebGlStagingBuild.BuildScriptsOnly();
        }
        public static void Verify()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Cold height probe requires Edit mode.");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Preserve unsaved scenes before probe.");
            EditorSceneManager.OpenScene("Assets/Scenes/Kromka/KromkaGlobalMap.unity",OpenSceneMode.Single);
            try
            {
                var authored=Object.FindFirstObjectByType<RoaUnityGlobalMapScene>();
                var sectors=authored.SectorAppearances.Where(a=>a!=null).OrderBy(a=>a.name,StringComparer.Ordinal).ToArray();
                Need(sectors.Length==197,"Expected all 197 saved sectors.");
                foreach(var sector in sectors)sector.SetMobile(true);
                RoaWorldMapHeightCache.Clear();GC.Collect();
                long baseline=GC.GetTotalMemory(false),peak=baseline;
                long builds=RoaWorldMapHeightCache.SamplerBuildCount,bytes=RoaWorldMapHeightCache.TotalConstructedBytes;
                int collections=RoaWorldMapHeightCache.PressureCollectionCount;
                var expected=new Dictionary<RoaWorldMapSectorAppearance,float>();
                int queries=0;
                // No yield and no manual GC here: reproduces the original
                // 197 cold label anchors in one WebGL main-loop invocation.
                foreach(var sector in sectors)
                {
                    Need(sector.TryHeight((sector.MapMin+sector.MapMax)*.5f,out float height),"Missing saved centre: "+sector.name);
                    expected.Add(sector,height);queries++;
                    peak=Math.Max(peak,GC.GetTotalMemory(false));
                    Need(RoaWorldMapHeightCache.RetainedBytes<=RoaWorldMapHeightCache.BudgetBytes,"Live sampler budget exceeded.");
                }
                Need(RoaWorldMapHeightCache.PressureCollectionCount>collections,"Cold sweep did not exercise pressure collection.");
                Need(peak-baseline<=256L*1024*1024,"Cold sweep accumulated more than 256 MiB managed storage.");
                long warmBuilds=RoaWorldMapHeightCache.SamplerBuildCount;
                int warmCollections=RoaWorldMapHeightCache.PressureCollectionCount;
                var last=sectors[sectors.Length-1];
                for(int i=0;i<1000;i++)
                    Need(last.TryHeight((last.MapMin+last.MapMax)*.5f,out float h)&&h==expected[last],"Warm height changed.");
                Need(RoaWorldMapHeightCache.SamplerBuildCount==warmBuilds,"Warm cache rebuilt samplers.");
                Need(RoaWorldMapHeightCache.PressureCollectionCount==warmCollections,"Warm cache forced GC.");
                foreach(var sector in sectors.Reverse())
                {
                    Need(sector.TryHeight((sector.MapMin+sector.MapMax)*.5f,out float h)&&h==expected[sector],"Eviction changed exact centre height.");
                    queries++;peak=Math.Max(peak,GC.GetTotalMemory(false));
                }
                Need(peak-baseline<=256L*1024*1024,"Reverse sweep accumulated more than 256 MiB managed storage.");
                var report=new JObject{
                    ["status"]="PASS",["sectors"]=sectors.Length,["coldQueriesInOneSynchronousCall"]=197,
                    ["totalColdAndReverseQueries"]=queries,["warmQueries"]=1000,["warmSamplerBuilds"]=0,
                    ["samplerBuilds"]=RoaWorldMapHeightCache.SamplerBuildCount-builds,
                    ["estimatedBytesConstructed"]=RoaWorldMapHeightCache.TotalConstructedBytes-bytes,
                    ["pressureCollections"]=RoaWorldMapHeightCache.PressureCollectionCount-collections,
                    ["peakManagedDelta"]=peak-baseline,["managedDeltaLimit"]=256L*1024*1024,
                    ["maximumHeightError"]=0,["scope"]="Actual saved meshes; no between-query yields or external GC in cold sweeps"
                };
                Directory.CreateDirectory("Logs");File.WriteAllText("Logs/world-map-cold-height-probe.json",report.ToString());
                Debug.Log("[ROA] Cold world-map height pressure PASS: "+queries+" exact saved queries; peak managed delta "+(peak-baseline));
            }
            finally{RoaWorldMapHeightCache.Clear();EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);}
        }
    }
}
