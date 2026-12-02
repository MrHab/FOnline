#if UNITY_EDITOR
using System;
using System.Linq;
using System.IO;
using Newtonsoft.Json.Linq;
using Kromka.Authoring;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaCivicReleasePreparation
    {
        public static void Run()
        {
            try
            {
                RoaStvorCivicBaker.Run();
                ChecksAndTutorial();
                EditorApplication.Exit(0);
            }
            catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
        public static void RunGameplayBatch()
        {
            try { RoaStvorCivicBaker.Run(); RoaStvorPopulationProbe.RunBatch(); }
            catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
        public static void RunSavedGameplayBatch() => RoaStvorPopulationProbe.RunBatch();
        public static void RunRemainingBatch()
        {
            try { RoaStvorCivicBaker.Run(); RoaStvorPopulationProbe.RunRemainingBatch(); }
            catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
        public static void RunSavedRemainingBatch() => RoaStvorPopulationProbe.RunRemainingBatch();
        public static void RunAcceptedPhotosBatch()
        {
            try { RoaStvorCivicBaker.Run(); RoaStvorPopulationProbe.RunPhotosBatch(); }
            catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
        public static void RunFinalHousingBatch()
        {
            try
            {
                var scene=EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/sluiceCity.unity");
                foreach(var text in scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<TextMesh>(true)))
                    if(text.font!=null&&!text.font.dynamic&&text.fontSize!=0)text.fontSize=0;
                EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                RoaStvorPopulationProbe.RunFinalHousingBatch();
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
        public static void RunMapViewsBatch()
        {
            try
            {
                var scene=EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/settlement.unity");
                var city=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/locations/settlement.json"))));
                var retired=((JArray)city["objects"]).OfType<JObject>().Where(o=>o["urbanPlacement"]?.Value<bool?>("active")==false).ToDictionary(o=>o.Value<string>("id"));int corrected=0;
                foreach(var marker in scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)))
                {
                    if(!retired.TryGetValue(marker.StableObjectId,out var row)||!marker.BlocksMovement&&!marker.BlocksVision)continue;
                    if(marker.gameObject.activeInHierarchy||row["entity"]!=null||row["interactive"]!=null)throw new InvalidOperationException("Refusing to change an active gameplay marker");
                    marker.Configure(marker.StableObjectId,marker.ServerArchetypeId,marker.Role,marker.GameplayTags.ToArray(),false,false,false,false);corrected++;
                }
                EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                Debug.Log("[RETIRED CITY MARKERS] corrected "+corrected+" inactive markers without changing visible geometry or gameplay collision");
                RoaZoneMapRefreshProbe.Run();
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void ChecksAndTutorial()
        {
                RoaPlotWindowCaptureProbe.Run();
                // Keep the tutorial's stable quest object ID while retiring its
                // old station type in the editable native scene as well.
                var tutorial = EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/tutorialCaravanYard.unity");
                var marker = tutorial.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                    .Single(m => m.StableObjectId == "yard_repair_bench");
                var tags = marker.GameplayTags.Select(t => t == "repair_bench" ? "tool_bench" : t).ToArray();
                marker.Configure(marker.StableObjectId, "craftStationTools", marker.Role, tags,
                    marker.ServerAuthoritative, marker.BlocksMovement, marker.BlocksVision, marker.ProvidesLowCover);
                EditorSceneManager.MarkSceneDirty(tutorial); EditorSceneManager.SaveScene(tutorial);
                Debug.Log("[CIVIC RELEASE] Saved civic city/tutorial and passed crafting/plot UI probes");
        }
    }
}
#endif
