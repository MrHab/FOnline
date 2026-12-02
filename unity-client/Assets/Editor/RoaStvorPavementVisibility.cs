#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaStvorPavementVisibility
    {
        [MenuItem("Realm of Ashes/Stvor/Keep pavements visible")]
        public static void Apply()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before saving pavement visibility");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
            const string scenePath="Assets/Scenes/Kromka/Locations/sluiceCity.unity";
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repo+"/data/locations/sluiceCity.json";
            var city=JObject.Parse(File.ReadAllText(dataPath));var scene=EditorSceneManager.OpenScene(scenePath);
            var location=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);
            var changed=new JArray();
            foreach(var row in city["objects"].OfType<JObject>().Where(r=>r.Value<string>("infrastructureKind")=="sidewalk"||r.Value<string>("infrastructureKind")=="apron"))
            {
                var marker=markers[row.Value<string>("id")];var tags=(row["tags"]?.Values<string>()??Enumerable.Empty<string>()).Concat(new[]{"keep-visible-surface"}).Distinct().ToArray();
                row["tags"]=new JArray(tags);marker.Configure(marker.StableObjectId,marker.ServerArchetypeId,marker.Role,tags,marker.ServerAuthoritative,marker.BlocksMovement,marker.BlocksVision,marker.ProvidesLowCover);
                EditorUtility.SetDirty(marker);changed.Add(marker.StableObjectId);
            }
            File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");EditorSceneManager.MarkSceneDirty(scene);
            if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save pavement visibility");
            EditorSceneManager.OpenScene(scenePath);location=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();int renderers=0;
            foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>changed.Values<string>().Contains(m.StableObjectId)))
                foreach(var r in marker.GetComponentsInChildren<MeshRenderer>(true))
                {if(RoaRoofCutaway.IsEnvironmentCandidate(r,location.GroundRenderer))throw new InvalidOperationException("Pavement can still fade: "+marker.StableObjectId);renderers++;}
            RoaStvorInfrastructureEvidence.Write(scenePath,dataPath,repo+"/data/kromka/stvor-infrastructure-layout.json",location);
            Directory.CreateDirectory("D:/FOnline-work-runtime/stvor-infrastructure/pavement-visibility");
            File.WriteAllText("D:/FOnline-work-runtime/stvor-infrastructure/pavement-visibility/result.json",new JObject{{"status","PASS_SAVED_CLASSIFICATION"},{"roots",changed},{"protectedRenderers",renderers},{"collisionUnchanged",true}}.ToString());
        }
    }
}
#endif
