#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.EditorTools
{
    public static class RoaFrameBudgetProbe
    {
        const string LowAsset="Assets/Settings/RoaLowUniversalRP.asset";
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        public static void Build()
        {
            if(Environment.GetEnvironmentVariable("ROA_CROWD_BAKE_MESHES")=="1")RoaMeshDetailBake.BakeCrowdTier();
            VerifyViewCulling();VerifyPresentationBudget();VerifyGcBudget();VerifyCrowdLabels();ConfigureLowPipeline();VerifyQuality();RoaFpsUiStateProbe.Run();
            if(Environment.GetEnvironmentVariable("ROA_CROWD_GROUND_PROBE")=="1")RoaGroundTexturesProbe.Run();
            if(Environment.GetEnvironmentVariable("ROA_CROWD_BAKE_ONLY")=="1")return;
            RoaCrowdPlayerProbeBuild.Build();
            string second=Environment.GetEnvironmentVariable("ROA_CROWD_SECOND_OUTPUT");
            if(!string.IsNullOrEmpty(second))
            {
                string output=Environment.GetEnvironmentVariable("ROA_CROWD_PLAYER_OUTPUT"),timing=Environment.GetEnvironmentVariable("ROA_CROWD_FRAME_TIMING_BUILD");
                try{Environment.SetEnvironmentVariable("ROA_CROWD_PLAYER_OUTPUT",second);Environment.SetEnvironmentVariable("ROA_CROWD_FRAME_TIMING_BUILD","0");RoaCrowdPlayerProbeBuild.Build();}
                finally{Environment.SetEnvironmentVariable("ROA_CROWD_PLAYER_OUTPUT",output);Environment.SetEnvironmentVariable("ROA_CROWD_FRAME_TIMING_BUILD",timing);}
            }
        }
        static void VerifyViewCulling()
        {
            var go=new GameObject("View boundary probe");
            try
            {
                var camera=go.AddComponent<Camera>();camera.orthographic=true;camera.orthographicSize=5;camera.aspect=2;
                camera.transform.position=new Vector3(0,2,-10);var planes=GeometryUtility.CalculateFrustumPlanes(camera);
                Need(RoaActorPresentationLod.IntersectsView(planes,Vector3.zero,false),"Visible actor lost its pose");
                Need(RoaActorPresentationLod.IntersectsView(planes,new Vector3(11,0,0),false),"View-edge weapon margin missing");
                Need(!RoaActorPresentationLod.IntersectsView(planes,new Vector3(14,0,0),false),"Offscreen actor retained pose work");
                Need(RoaActorPresentationLod.IntersectsView(planes,new Vector3(14,0,0),true),"Vehicle view margin missing");
                Need(!RoaActorPresentationLod.IntersectsView(planes,new Vector3(0,0,-30),false),"Actor behind camera retained pose work");
            }
            finally{UnityEngine.Object.DestroyImmediate(go);}
            var actor=new GameObject("Visible animation reentry probe");var clip=new AnimationClip{legacy=true,wrapMode=WrapMode.Loop};
            try
            {
                clip.SetCurve("",typeof(Transform),"localPosition.x",AnimationCurve.Linear(0,0,1,1));
                var animation=actor.AddComponent<Animation>();animation.AddClip(clip,"walk");animation.Play("walk");
                var clock=new RoaNativeAnimationClock(animation,7);clock.SetManual(true,"walk",0);
                Need(clock.Sample(0,.125f,false),"First visible pose was not sampled");
                int before=clock.Samples;Need(!clock.Sample(10,.125f,true)&&clock.Samples==before,"Hidden actor sampled its bones");
                Need(clock.Sample(10.05,.125f,false),"Reappearing actor waited for a future cadence slot");
                Need(Mathf.Abs(actor.transform.localPosition.x-.05f)<.001f,"Reappearing actor retained an obsolete animation phase");
            }
            finally{UnityEngine.Object.DestroyImmediate(actor);UnityEngine.Object.DestroyImmediate(clip);}
            Debug.Log("[FRAME BUDGET] PASS: camera bounds, edge and vehicle margins, hidden animation and immediate phase-correct reentry");
        }
        static void VerifyPresentationBudget()
        {
            Need(RoaActorPresentationLod.UseCrowdMesh(true,false,70),"Small crowd mesh was not selected");
            Need(RoaActorPresentationLod.UseCrowdMesh(true,true,80)&&!RoaActorPresentationLod.UseCrowdMesh(true,false,80),"Mesh hysteresis missing");
            Need(!RoaActorPresentationLod.UseCrowdMesh(true,true,90)&&!RoaActorPresentationLod.UseCrowdMesh(false,true,40),"Large actor or high quality lost mesh detail");
            var catalog=Resources.Load<RoaMeshDetailCatalog>(RoaMeshDetailCatalog.ResourcePath);int crowdMeshes=0;
            foreach(var entry in catalog.Entries)if(entry.Crowd!=null)
            {
                crowdMeshes++;
                Need(entry.Crowd.bounds==entry.Source.bounds&&entry.Crowd.bindposes.Length==entry.Source.bindposes.Length,"Crowd mesh changed authored bounds or bind poses");
                Need(RoaMeshDetailCatalog.Detail(entry.Crowd,false)==entry.Source&&RoaMeshDetailCatalog.Detail(entry.Crowd,true)==entry.Far
                    &&RoaMeshDetailCatalog.Detail(entry.Source,true,true)==entry.Crowd,"Crowd mesh did not restore original/far detail");
            }
            if(Environment.GetEnvironmentVariable("ROA_CROWD_BAKE_MESHES")=="1")Need(crowdMeshes>0,"No crowd meshes passed visual validation");
            var budget=new RoaPresentationWorkBudget();var seen=new HashSet<int>();
            for(int frame=0;frame<4;frame++)
            {
                budget.Begin(200,64);int applied=0;
                while(budget.Next(out int index)){seen.Add(index);budget.Applied();applied++;}
                Need(applied==64,"Distant animation work exceeded or underused its budget");
            }
            Need(seen.Count==200,"Distant actors were starved by synchronized transitions");
            budget.Begin(200,2);int due=0;
            while(budget.Next(out int index))if(index%100==0){budget.Applied();due++;}
            Need(due==2,"Cadence-skipped actors consumed the work budget");
            budget.Begin(3,64);int visited=0;while(budget.Next(out int index)){Need(index<3,"Removal left an invalid work index");visited++;}
            Need(visited==3,"Small crowd did not retain immediate updates");
            budget.Begin(0,64);Need(!budget.Next(out _),"Empty crowd produced work");
            Debug.Log("[FRAME BUDGET] PASS: bounded distant transitions, fair traversal, cadence skips, actor removal and small crowds");
        }
        static void VerifyGcBudget()
        {
            ulong value=3000000;
            using(var lease=new RoaIncrementalGcLease(()=>value,v=>value=v,()=>true))
            {
                lease.SetActive(true);Need(value==500000,"Foreground GC slice was not capped");
                lease.SetActive(true);lease.SetActive(false);Need(value==3000000,"Original GC slice was not restored");
                lease.SetActive(true);value=1000000;
            }
            Need(value==1000000,"GC lease overwrote another owner's setting");
            value=200000;
            using(var lease=new RoaIncrementalGcLease(()=>value,v=>value=v,()=>true))lease.SetActive(true);
            Need(value==200000,"GC lease increased an existing smaller budget");
            value=3000000;
            using(var lease=new RoaIncrementalGcLease(()=>value,v=>value=v,()=>false))lease.SetActive(true);
            Need(value==3000000,"Unsupported collector was changed");
            Debug.Log("[FRAME BUDGET] PASS: GC slice cap, restoration, external ownership and unsupported collectors");
        }
        public static void ConfigureLowPipeline()
        {
            var source=GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
            Need(source!=null,"Authored URP pipeline missing");
            var low=AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(LowAsset);
            if(low==null){low=UnityEngine.Object.Instantiate(source);low.name="RoaLowUniversalRP";AssetDatabase.CreateAsset(low,LowAsset);}
            var serialized=new SerializedObject(low);
            serialized.FindProperty("m_AdditionalLightsRenderingMode").intValue=(int)LightRenderingMode.PerVertex;
            foreach(string field in new[]{"m_MainLightShadowsSupported","m_AdditionalLightShadowsSupported","m_SoftShadowsSupported","m_AnyShadowsSupported"})
                serialized.FindProperty(field).boolValue=false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            low.renderScale=1f;low.supportsHDR=false;low.msaaSampleCount=1;low.shadowDistance=0;
            EditorUtility.SetDirty(low);
            int previous=QualitySettings.GetQualityLevel();
            try{for(int i=0;i<=1;i++){QualitySettings.SetQualityLevel(i,false);QualitySettings.renderPipeline=low;}}
            finally{QualitySettings.SetQualityLevel(previous,false);}
            // Keep the vertex-light shader variant in native and WebGL builds.
            // A runtime-only clone of the pixel-light asset can be stripped.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64,false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
                new[]{GraphicsDeviceType.Direct3D11,GraphicsDeviceType.Direct3D12});
            AssetDatabase.SaveAssets();
        }
        static void VerifyQuality()
        {
            int previous=QualitySettings.GetQualityLevel();
            var original=GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
            var low=AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(LowAsset);
            var authored=new RenderPipelineAsset[QualitySettings.names.Length];
            for(int i=0;i<authored.Length;i++)
            {
                QualitySettings.SetQualityLevel(i,false);authored[i]=QualitySettings.renderPipeline;
            }
            float originalScale=original.renderScale;var originalLights=original.additionalLightsRenderingMode;
            try
            {
                for(int quality=0;quality<QualitySettings.names.Length;quality++)
                {
                    RoaGraphicsQuality.Apply(quality);
                    var actual=QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
                    Need(actual!=null&&actual!=original&&actual!=low&&actual!=authored[quality],"Quality profile mutated an authored asset");
                    Need(Mathf.Approximately(actual.renderScale,1f),"Quality preset reduced native resolution");
                    // Reusing the cached profile must restore native resolution too.
                    actual.renderScale=.5f;RoaGraphicsQuality.Apply((quality+1)%authored.Length);
                    RoaGraphicsQuality.Apply(quality);
                    Need(Mathf.Approximately(actual.renderScale,1f),"Cached quality profile retained reduced resolution");
                    if(quality<=1)Need(actual.additionalLightsRenderingMode==LightRenderingMode.PerVertex
                        && !actual.supportsMainLightShadows&&!actual.supportsAdditionalLightShadows
                        && !actual.supportsSoftShadows&&!actual.supportsHDR&&actual.msaaSampleCount==1,"Low renderer retained expensive features");
                }
                Need(RoaGraphicsQuality.RecommendedIndex(false,16384,2048,8,2)==0,"2GB GPU did not receive Very Low fallback");
                Need(RoaGraphicsQuality.RecommendedIndex(false,16384,8192,8,2)==2,"Existing higher-end default changed");
                Need(original.renderScale==originalScale&&original.additionalLightsRenderingMode==originalLights,"Original renderer changed");
            }
            finally
            {
                for(int i=0;i<authored.Length;i++){QualitySettings.SetQualityLevel(i,false);QualitySettings.renderPipeline=authored[i];}
                QualitySettings.SetQualityLevel(previous,false);AssetDatabase.SaveAssets();
            }
            Debug.Log("[FRAME BUDGET] PASS: actual URP lighting, shadows, resolution, shader-variant asset and authored profile isolation");
        }
        static void VerifyCrowdLabels()
        {
            var entries=new List<RoaActorNameplates.Entry>();
            for(int i=0;i<200;i++)entries.Add(new RoaActorNameplates.Entry{Key="player:"+i,IsPlayer=true,World=new Vector3(i,0,0)});
            entries.Add(new RoaActorNameplates.Entry{Key="self",IsPlayer=true,IsSelf=true});
            entries.Add(new RoaActorNameplates.Entry{Key="npc:medic"});
            var layout=new RoaNameplateCrowdLayout();var rect=new Rect(0,0,190,88);
            layout.Begin(entries,Vector3.zero,"199",true);
            Need(entries[entries.Count-1].Key=="player:199"&&entries[entries.Count-2].IsSelf,"Pointer/self labels did not render after overlapping NPC labels");
            var shown=new HashSet<string>();foreach(var entry in entries)if(layout.Place(entry,rect))shown.Add(entry.Key);
            Need(shown.Contains("self")&&shown.Contains("player:199")&&shown.Contains("npc:medic"),"Crowd hid self, pointer target or service NPC");
            Need(shown.Count==3&&layout.Suppressed==199,"Crowd did not suppress unreadable overlapping player labels");
            layout.Begin(entries,Vector3.zero,null,true);int placed=0;
            foreach(var entry in entries)if(layout.Place(entry,new Rect(placed++*200,0,190,88))){}
            Need(layout.Shown==entries.Count,"Separated actors lost their labels");
            layout.Begin(entries,Vector3.zero,null,false);foreach(var entry in entries)Need(layout.Place(entry,rect),"Higher quality unexpectedly suppressed a label");
            entries.RemoveRange(0,entries.Count-5);layout.Begin(entries,Vector3.zero,null,true);
            foreach(var entry in entries)Need(layout.Place(entry,rect),"Small groups were decluttered");
            Debug.Log("[FRAME BUDGET] PASS: dense crowd, hover/self/NPC priority, separated actors, small groups and quality restoration");
        }
    }
}
#endif
