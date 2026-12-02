using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaSiteRoofProbe
    {
        public static void Run()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string output=Environment.GetEnvironmentVariable("ROA_SITE_ROOF_OUT")??Path.Combine(repository,"Build/SiteRoofProbe");
                Directory.CreateDirectory(output);
                var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(Path.Combine(repository,"data/zones/authored/z_13_10.json")));
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("z_13_10"));
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var terrain=new GameObject("ProbeTerrain").AddComponent<RoaLocalTerrain>();terrain.InitializeAuthoredSurface(definition,null,location.GroundRenderer);
                var host=new GameObject("ProbeRoofRuntime");var loader=host.AddComponent<RoaLocationLoader>();
                var roots=(Dictionary<string,GameObject>)typeof(RoaLocationLoader).GetField("_objectRoots",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(loader);
                foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))roots[marker.StableObjectId]=marker.gameObject;
                var gallery=roots["relayOutpost_decontamination_gallery"];
                var walls=gallery.GetComponentsInChildren<Renderer>(true);
                var wallShadow=walls.ToDictionary(r=>r,r=>r.shadowCastingMode);
                var roof=roots["relayOutpost_decontamination_roof"];
                if(roof.GetComponentsInChildren<Renderer>(true).Length!=11)throw new InvalidOperationException("Expected only eleven independent roof panels");
                var playerObject=new GameObject("ActualPlayerController");var body=playerObject.AddComponent<CharacterController>();
                body.height=RoaGameBootstrap.PlayerHeight;body.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(body);
                var player=playerObject.AddComponent<RoaPlayerController>();player.enabled=false;
                Vector3 from=gallery.transform.position+gallery.transform.forward*-12;
                playerObject.transform.position=new Vector3(from.x,RoaSectorSurface.GroundHeightAt(from.x,from.z)+body.height/2,from.z);
                var visual=Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Models/characters/base/character_male_medium.prefab"),playerObject.transform,false);
                visual.transform.localPosition=Vector3.down*body.height/2;
                foreach(var collider in visual.GetComponentsInChildren<Collider>())collider.enabled=false;
                Physics.SyncTransforms();
                // Walk through the actual portal to the wash bay rather than
                // placing a character directly inside a closed enclosure.
                Vector3 target=gallery.transform.position+gallery.transform.forward*-2;
                for(int i=0;i<300;i++)
                {
                    Vector3 delta=target-playerObject.transform.position;delta.y=0;if(delta.magnitude<.1f)break;
                    Vector3 step=delta.normalized*Mathf.Min(.1f,delta.magnitude);step.y=-.04f;body.Move(step);
                }
                Vector3 remaining=target-playerObject.transform.position;remaining.y=0;
                if(remaining.magnitude>.3f)throw new InvalidOperationException("Gallery portal blocks the real player controller: "+remaining.magnitude);
                foreach(var light in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))light.enabled=false;
                RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=new Color(.38f,.37f,.34f);
                var ambient=new SphericalHarmonicsL2();ambient.AddAmbientLight(RenderSettings.ambientLight);RenderSettings.ambientProbe=ambient;
                var sun=new GameObject("ProbeSun").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=1.05f;sun.shadows=LightShadows.Soft;sun.transform.rotation=Quaternion.Euler(52,-35,0);
                var cameraObject=new GameObject("ActualPlayerCamera");var camera=cameraObject.AddComponent<Camera>();var rig=cameraObject.AddComponent<RoaCameraRig>();rig.enabled=false;
                camera.fieldOfView=50;camera.farClipPlane=1500;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.35f,.37f,.36f);
                cameraObject.transform.rotation=Quaternion.Euler(58,-32,0);cameraObject.transform.position=playerObject.transform.position-cameraObject.transform.forward*18;
                var cutaway=host.AddComponent<RoaRoofCutaway>();cutaway.Configure(null,rig);cutaway.SetPlayer(player);cutaway.Build(definition,loader);
                typeof(RoaRoofCutaway).GetMethod("LateUpdate",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(cutaway,null);
                if(cutaway.FadedCount<1)throw new InvalidOperationException("Roof still hides the player in the wash bay");
                foreach(var renderer in walls)
                    if(renderer.shadowCastingMode!=wallShadow[renderer]||renderer.sharedMaterials.Any(m=>m.HasProperty("_BaseColor")&&m.GetColor("_BaseColor").a<.99f))throw new InvalidOperationException("Roof cutaway changed a permanent gallery wall/fitting");
                KromkaSceneShot.Capture(camera,Path.Combine(output,"gallery-player-desktop.png"),1280,720);
                KromkaSceneShot.Capture(camera,Path.Combine(output,"gallery-player-mobile.png"),844,390);
                cutaway.Clear();
                Debug.Log("[SITE ROOF PROBE] PASS: real player walked through the gallery portal, independent roof faded, permanent walls/fittings kept opacity and shadows; desktop/mobile captured.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
