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
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Actual native adjacent scenes selected through PrefetchNear, before the old 24m window.</summary>
    [InitializeOnLoad]
    public static class RoaAutomaticTransitionApproachProbe
    {
        const string Key="Roa.AutomaticTransitionApproach",Work="D:/FOnline-work-runtime/seamless-transitions/automatic-approach";
        static IEnumerator routine;static JObject report;
        static RoaAutomaticTransitionApproachProbe()
        {
            if(AssetDatabase.IsAssetImportWorkerProcess())return;
            EditorApplication.playModeStateChanged+=state=>
            {
                if(!SessionState.GetBool(Key,false))return;
                if(state==PlayModeStateChange.EnteredPlayMode){routine=Audit();EditorApplication.update+=Tick;}
                if(state==PlayModeStateChange.EnteredEditMode){SessionState.SetBool(Key,false);if(Application.isBatchMode)EditorApplication.Exit(SessionState.GetInt(Key+".exit",1));}
            };
        }
        public static void RunBatch()
        {
            if(!Application.isBatchMode||EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Own clean batch Unity required");
            Directory.CreateDirectory(Work);SessionState.SetBool(Key,true);SessionState.SetInt(Key+".exit",1);
            EditorSceneManager.playModeStartScene=null;EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorApplication.isPlaying=true;
        }
        static void Tick(){try{if(!routine.MoveNext())Finish(null);}catch(Exception e){Finish(e);}}
        static void Finish(Exception e)
        {
            EditorApplication.update-=Tick;report=report??new JObject();report["status"]=e==null?"PASS":"FAIL";report["error"]=e?.ToString();
            File.WriteAllText(Work+"/report.json",report.ToString());SessionState.SetInt(Key+".exit",e==null?0:1);if(e!=null)Debug.LogException(e);EditorApplication.isPlaying=false;
        }
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static IEnumerator Audit()
        {
            report=new JObject{{"scope","Actual saved adjacent scenes and automatic approach; no server/network acknowledgement is simulated or claimed"}};
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            var source=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repo,"data/zones/authored/z_10_13.json")));
            var gate=source.Transitions.Single(t=>t.Direction=="west");
            var target=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repo,"data/zones/authored/"+gate.To+".json")));
            var host=new GameObject("AutomaticApproachFixture");var loader=host.AddComponent<RoaLocationLoader>();
            typeof(RoaLocationLoader).GetField("_locations",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(loader,new Dictionary<string,LocationDefinition>{{source.Id,source},{target.Id,target}});
            bool loaded=false;string failure=null;loader.StartCoroutine(loader.LoadLocation(source.Id,(ok,error)=>{loaded=true;if(!ok)failure=error;}));
            float deadline=Time.realtimeSinceStartup+90;while(!loaded){Need(Time.realtimeSinceStartup<deadline,"Actual origin scene timed out");yield return null;}Need(failure==null,failure);
            var origin=loader.CurrentGroundRenderer;float gateX=(gate.Tx-source.TileWidth*.5f+.5f)*2,gateZ=(gate.Tz-source.TileDepth*.5f+.5f)*2;
            float originalHeight=RoaZoneReliefProjection.GroundHeightAt(gateX+51.5f,gateZ);
            loader.PrefetchNear(new Vector3(gateX+54,originalHeight,gateZ));
            Need(loader.PreparedLocationId==null,"Origin appeared prepared before the approach");
            float wait=Time.realtimeSinceStartup+.31f;while(Time.realtimeSinceStartup<wait)yield return null;
            var timer=System.Diagnostics.Stopwatch.StartNew();loader.PrefetchNear(new Vector3(gateX+51.5f,originalHeight,gateZ));
            int frames=0;deadline=Time.realtimeSinceStartup+90;
            while(!loader.HasPreparedLocation(target.Id))
            {
                Need(Time.realtimeSinceStartup<deadline,"Automatic prefetch never selected the actual neighbour at 51.5m");
                Need(loader.Current.Id==source.Id&&loader.CurrentGroundRenderer==origin,"Automatic warmup entered destination without authority");
                Need(Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Length==1,"Automatic prefetch exposed neighbour physics/objects");
                Need(Mathf.Abs(RoaZoneReliefProjection.GroundHeightAt(gateX+51.5f,gateZ)-originalHeight)<.001f,"Automatic warmup replaced source height provider");
                frames++;yield return null;
            }
            var neighbour=SceneManager.GetSceneByName(target.Id);Need(neighbour.IsValid()&&neighbour.GetRootGameObjects().All(r=>!r.activeInHierarchy),"Automatic neighbour is not completely hidden");
            report["origin"]=source.Id;report["target"]=target.Id;report["preparedAtDistanceMetres"]=51.5;report["automaticPrepareMilliseconds"]=timer.Elapsed.TotalMilliseconds;report["backgroundFrames"]=frames;report["sourceRoomUnchanged"]=true;report["neighbourRootsHidden"]=true;
            loader.CancelPreparedTransition();Need(loader.PreparedLocationId==null,"Automatic standby did not release on cancellation");loader.ClearLocation();yield return null;Object.Destroy(host);
        }
    }
}
#endif
