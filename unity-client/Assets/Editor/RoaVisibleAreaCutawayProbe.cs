#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaVisibleAreaCutawayProbe
    {
        const string Key="Roa.VisibleAreaCutawayProbe";
        static string Output => Path.GetFullPath(Path.Combine(Application.dataPath,"../Library/VisibleAreaCutawayProbe"));
        static RoaVisibleAreaCutawayProbe()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state==PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Key,false)) RunPlay();
                if (state==PlayModeStateChange.EnteredEditMode)
                {
                    string setup = SessionState.GetString(Key+".sceneSetup", "");
                    if (!string.IsNullOrEmpty(setup))
                    {
                        SessionState.EraseString(Key+".sceneSetup");
                        EditorSceneManager.RestoreSceneManagerSetup(JsonConvert.DeserializeObject<SceneSetup[]>(setup));
                    }
                }
            };
        }
        [MenuItem("Realm of Ashes/Checks/Focused environment cutaway")]
        public static void RunBatch()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit play mode first");
            foreach (Scene s in LoadedScenes()) if (s.isDirty) throw new InvalidOperationException("Save open scene first");
            Directory.CreateDirectory(Output);
            SessionState.SetString(Key+".sceneSetup", JsonConvert.SerializeObject(EditorSceneManager.GetSceneManagerSetup()));
            SessionState.SetBool(Key,true);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            EditorSceneManager.playModeStartScene=null;
            EditorApplication.EnterPlaymode();
        }

        [MenuItem("Realm of Ashes/Checks/Camera depth and ceiling sections")]
        public static void RunCameraGeometry()
        {
            var host = new GameObject("CameraDepthCutawayProbe");
            try
            {
                var cutaway = host.AddComponent<RoaRoofCutaway>();
                var loader = host.AddComponent<RoaLocationLoader>();
                var camera = host.AddComponent<Camera>();
                camera.transform.position = new Vector3(0f, 4f, -5f);
                camera.transform.LookAt(Vector3.up * .94f);
                camera.nearClipPlane = .4f;
                camera.farClipPlane = .8f;
                var ceiling = new GameObject("Authored ceiling");
                ceiling.transform.SetParent(host.transform);
                var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                block.transform.SetParent(ceiling.transform);
                block.transform.localScale = Vector3.one * .06f;
                var detail = GameObject.CreatePrimitive(PrimitiveType.Cube);
                detail.transform.SetParent(ceiling.transform);
                detail.transform.position = new Vector3(12f, 5f, 8f);
                var renderer = block.GetComponent<Renderer>();
                var flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic;
                var fill = typeof(RoaRoofCutaway).GetMethod("FillBodyVolume", flags);
                var clip = typeof(RoaRoofCutaway).GetMethod("SetCameraClipPlanes", flags);
                var covers = typeof(RoaRoofCutaway).GetMethod("CoversFocus", flags);
                var cameraPosition = camera.transform.position;
                var raw = new Plane[5];
                var rendered = new Plane[7];
                foreach (var volume in new[] { raw, rendered })
                    Require((bool)fill.Invoke(null, new object[] { volume, Vector3.zero, cameraPosition, 1.7f }), "No body volume");
                clip.Invoke(null, new object[] { rendered, camera });
                for (int index = 0; index < 3; ++index)
                {
                    block.transform.position = cameraPosition + camera.transform.forward * (.15f + index * .45f);
                    var bounds = renderer.bounds;
                    Require((bool)covers.Invoke(cutaway, new object[] { renderer, bounds, Vector3.zero, raw, cameraPosition, null, null }), "Fixture misses the body volume");
                    bool overlap = (bool)covers.Invoke(cutaway, new object[] { renderer, bounds, Vector3.zero, rendered, cameraPosition, null, null });
                    Require(overlap == (index == 1), "Only the visible part of the depth interval should cover the player");
                }

                var roots = (Dictionary<string, GameObject>)typeof(RoaLocationLoader)
                    .GetField("_objectRoots", flags).GetValue(loader);
                roots.Add("ceiling", ceiling);
                var location = new LocationDefinition { Id = "cutaway-depth-probe" };
                location.Objects.Add(new LocationObject { Id = "ceiling", Tags = new List<string> { "roof-cutaway", "interior-ceiling" } });
                cutaway.Build(location, loader);
                Require(cutaway.RoofCount == 2, "Ceiling renderers must receive separate opacity states");
                Debug.Log("[ROA PROBE] Camera clip depth and independent ceiling sections passed.");
            }
            finally { Object.DestroyImmediate(host); }
        }

        static IEnumerable<Scene> LoadedScenes(){for(int i=0;i<SceneManager.sceneCount;i++)yield return SceneManager.GetSceneAt(i);}
        static void Require(bool v,string message){if(!v)throw new InvalidOperationException(message);}
        static async void RunPlay()
        {
            SessionState.SetBool(Key,false);
            try
            {
                Vector3 cameraPoint=new Vector3(0,12,-12);
                Require(Mathf.Abs(RoaRoofCutaway.StepOpacity(1,true,.1f)-.62f)<.001f,"Fade is not gradual");
                Require(Mathf.Approximately(RoaRoofCutaway.StepOpacity(1,true,.2f),RoaRoofCutaway.CutawayOpacity),"Obstruction lost its silhouette");
                Require(Mathf.Approximately(RoaRoofCutaway.StepOpacity(RoaRoofCutaway.CutawayOpacity,false,.3f),1),"Restore does not finish in .3 seconds");
                Require(!RoaRoofCutaway.CameraOccludesPlayer(new Bounds(new Vector3(0,0,-2),new Vector3(30,.2f,30)),Vector3.up*1.12f,cameraPoint),"Supporting surface faded");
                Require(!RoaRoofCutaway.CameraOccludesPlayer(new Bounds(new Vector3(0,1,6),Vector3.one),Vector3.up*1.12f,cameraPoint),"Geometry behind the player faded");

                var host=new GameObject("VisibleAreaClient");
                var loader=host.AddComponent<RoaLocationLoader>();
                var fog=host.AddComponent<RoaFogOfWar>(); fog.Loader=loader;
                var cutaway=host.AddComponent<RoaRoofCutaway>();
                var combat=host.AddComponent<RoaCombat>(); combat.enabled=false; combat.Fog=fog;
                var cameraObject=new GameObject("GameplayCamera"); var camera=cameraObject.AddComponent<Camera>();
                camera.transform.position=cameraPoint; camera.transform.LookAt(Vector3.zero); camera.fieldOfView=52;
                var rig=cameraObject.AddComponent<RoaCameraRig>(); rig.enabled=false;
                var light=new GameObject("Light").AddComponent<Light>();light.type=LightType.Directional;light.transform.rotation=Quaternion.Euler(45,-25,0);
                var player=GameObject.CreatePrimitive(PrimitiveType.Capsule);player.name="Player";player.transform.position=Vector3.up;
                var controller=player.AddComponent<RoaPlayerController>();controller.enabled=false;
                var capsule=player.GetComponent<CharacterController>();
                capsule.height=RoaGameBootstrap.PlayerHeight;
                capsule.center=Vector3.zero;
                player.transform.position=Vector3.up*(capsule.height*.5f);
                var environment=new GameObject("Environment");
                var ground=GameObject.CreatePrimitive(PrimitiveType.Plane);ground.name="Ground";ground.transform.localScale=new Vector3(5,1,5);ground.transform.SetParent(environment.transform);
                typeof(RoaLocationLoader).GetField("_currentRoot",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(loader,environment);
                typeof(RoaLocationLoader).GetProperty("CurrentGroundRenderer").SetValue(loader,ground.GetComponent<Renderer>());
                var central=Box(environment.transform,"Foreground wall",new Vector3(0,3,-3),new Vector3(2,4,.5f),new Color(.35f,.4f,.5f));
                var distant=Box(environment.transform,"Target obstruction",new Vector3(4,6,-4),new Vector3(2,4,.5f),new Color(.6f,.4f,.2f));
                var road=Box(environment.transform,"Road",new Vector3(0,0,-3),new Vector3(20,.2f,20),Color.gray);
                var closed=Box(environment.transform,"Outside current visibility",new Vector3(20,3,-2),Vector3.one,new Color(.3f,.6f,.3f));
                distant.sharedMaterial.EnableKeyword("_ALPHATEST_ON");
                if(distant.sharedMaterial.HasProperty("_AlphaClip"))distant.sharedMaterial.SetFloat("_AlphaClip",1);
                Material authored=distant.sharedMaterial;
                GameObject treeAsset=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Kromka/RecoveredEnvironment/dead_tree_a.prefab");
                Require(treeAsset!=null,"Authored tree prefab missing");
                var tree=(GameObject)PrefabUtility.InstantiatePrefab(treeAsset);
                tree.transform.SetParent(environment.transform,false);tree.transform.position=new Vector3(-3,0,-1);
                Renderer treeRenderer=null;
                foreach(Renderer r in tree.GetComponentsInChildren<Renderer>())
                    if(r.enabled && r.gameObject.activeInHierarchy && RoaRoofCutaway.IsEnvironmentCandidate(r,ground.GetComponent<Renderer>())){treeRenderer=r;break;}
                Require(treeRenderer!=null,"Tree has no active presentation renderer");
                var location=new LocationDefinition{Id="cutaway-probe",Map=new MapDefinition{Width=76,Depth=76}};
                fog.Build(location); fog.Rebuild(Vector3.zero,false);
                var triangles=new List<Vector3>();fog.CopyVisibleGroundTriangles(triangles);
                Require(triangles.Count>0 && triangles.Count%3==0,"Current visibility has no continuous floor");
                int version=fog.Version, visible=fog.VisibleCount;
                cutaway.Configure(fog,rig,combat);cutaway.Build(location,loader);cutaway.SetPlayer(controller);
                Capture(camera,"before-desktop.png",1600,900);Capture(camera,"before-mobile.png",844,390);
                await Task.Delay(900);
                Require(Mathf.Abs(Alpha(central)-RoaRoofCutaway.CutawayOpacity)<.001f,"Player obstruction did not retain its silhouette");
                Require(Alpha(distant)>.99f && Alpha(treeRenderer)>.99f && Alpha(road)>.99f,"Unrelated scenery or road faded");
                typeof(RoaCombat).GetField("_hoverTarget",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(combat,new JObject{["id"]="probe-target"});
                typeof(RoaCombat).GetField("_hoverPosition",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(combat,new Vector3(8,0,4));
                Require(combat.TryGetCutawayFocus(out _),"Visible target was not accepted");
                await Task.Delay(700);
                Require(Mathf.Abs(Alpha(distant)-RoaRoofCutaway.CutawayOpacity)<.001f,"Selected target obstruction was not softened");
                Require(!distant.sharedMaterial.IsKeywordEnabled("_ALPHATEST_ON"),"Cutout prevented smooth transparency");
                Require(Alpha(closed)>.99f,"Object outside current visibility faded");
                Require(fog.Version==version && fog.VisibleCount==visible,"Presentation changed gameplay visibility");
                Require(central.GetComponent<Collider>().enabled && distant.GetComponent<Collider>().enabled,"Fading disabled colliders");
                Capture(camera,"hidden-desktop.png",1600,900);Capture(camera,"hidden-mobile.png",844,390);
                typeof(RoaCombat).GetField("_hoverPosition",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(combat,new Vector3(1000,0,1000));
                Require(!combat.TryGetCutawayFocus(out _),"Fog-hidden target was exposed");
                await Task.Delay(900);
                Require(Alpha(distant)>.99f,"Hidden target left an obstruction transparent");
                // Moving a pooled object out of the view volume restores its owned material.
                distant.transform.position=new Vector3(-20,3,-2);await Task.Delay(1000);
                Require(Alpha(distant)>.99f,"Obstruction did not restore after leaving visible area");
                central.transform.position=new Vector3(15,3,-3); await Task.Delay(900);
                Require(Alpha(central)>.99f,"Player obstruction did not restore after movement");
                central.transform.position=new Vector3(0,3,-3); await Task.Delay(700);
                cutaway.SetPlayer(null); await Task.Delay(500);
                Require(Alpha(central)>.99f,"Removing player left invisible scenery");
                cutaway.Clear();
                Require(distant.sharedMaterial==authored && Alpha(central)>.99f,"Location change did not restore original materials");
                Require(authored.IsKeywordEnabled("_ALPHATEST_ON"),"Original cutout keyword was not restored");
                // Adjacent contracts: material fallback, original alpha, queue and cutout restoration.
                typeof(RoaRoofCutawayProbe).GetMethod("VerifyMaterialTransition",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
                VerifyImportedFadePixels();
                string report="PASS: player/selected-visible-target obstruction only; scenery/roads retained; 24% silhouette; hidden target rejected; .2/.3s interpolation; colliders; gameplay visibility; pooled/player removal restoration; location cleanup; original materials; GPU pixel coverage for zero-alpha tint, RGB texture with zero alpha, cutout and native Synty material; desktop/mobile play captures";
                File.WriteAllText(Path.Combine(Output,"result.txt"),report);Debug.Log(report);
                if(Application.isBatchMode)EditorApplication.Exit(0);else EditorApplication.ExitPlaymode();
            }
            catch(Exception e){File.WriteAllText(Path.Combine(Output,"result.txt"),"FAIL: "+e);Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else EditorApplication.ExitPlaymode();}
        }
        static Renderer Box(Transform parent,string name,Vector3 at,Vector3 size,Color color)
        {
            var g=GameObject.CreatePrimitive(PrimitiveType.Cube);g.name=name;g.transform.SetParent(parent);g.transform.position=at;g.transform.localScale=size;
            var r=g.GetComponent<Renderer>();r.sharedMaterial=new Material(Shader.Find("Universal Render Pipeline/Lit"));r.sharedMaterial.SetColor("_BaseColor",color);return r;
        }
        static float Alpha(Renderer r)=>r.sharedMaterial.GetColor("_BaseColor").a;
        static void VerifyImportedFadePixels()
        {
            var cameraObject=new GameObject("Imported material pixel camera");
            var camera=cameraObject.AddComponent<Camera>(); camera.enabled=false;
            camera.transform.position=new Vector3(200,3,200);camera.transform.rotation=Quaternion.identity;
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;
            camera.cullingMask=1<<30;camera.fieldOfView=40;
            var lamp=new GameObject("Imported material pixel light").AddComponent<Light>();
            lamp.type=LightType.Directional;lamp.intensity=3;lamp.cullingMask=1<<30;
            var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);cube.layer=30;
            cube.transform.position=new Vector3(200,3,205);cube.transform.localScale=Vector3.one*2;
            var renderer=cube.GetComponent<Renderer>();
            var owner=cube.AddComponent<RoaRoofCutaway>();owner.enabled=false;
            Shader lit=Shader.Find("Universal Render Pipeline/Lit");
            var tintZero=new Material(lit);tintZero.SetColor("_BaseColor",new Color(1,.8f,.4f,0));
            var rgbAlphaZero=new Material(lit);
            var texture=new Texture2D(2,2);texture.SetPixels(new[]{new Color(1,.8f,.4f,0),new Color(1,.8f,.4f,0),new Color(1,.8f,.4f,0),new Color(1,.8f,.4f,0)});texture.Apply();
            rgbAlphaZero.SetTexture("_BaseMap",texture);
            var cutout=new Material(lit);cutout.EnableKeyword("_ALPHATEST_ON");cutout.SetFloat("_AlphaClip",1);cutout.SetFloat("_AlphaToMask",1);
            var mask=new Texture2D(2,2){filterMode=FilterMode.Point};mask.SetPixels(new[]{Color.clear,Color.white,Color.clear,Color.white});mask.Apply();cutout.SetTexture("_BaseMap",mask);
            Material native=AssetDatabase.LoadAssetAtPath<Material>("Assets/Synty/PolygonGeneric/Materials/Alts/Generic_04_C.mat");
            Require(native!=null && native.GetColor("_BaseColor").a==0,"Native opaque zero-alpha regression material missing");
            var add=typeof(RoaRoofCutaway).GetMethod("AddRoof",BindingFlags.Instance|BindingFlags.NonPublic);
            var states=typeof(RoaRoofCutaway).GetField("_roofs",BindingFlags.Instance|BindingFlags.NonPublic);
            var apply=typeof(RoaRoofCutaway).GetMethod("ApplyOpacity",BindingFlags.Static|BindingFlags.NonPublic);
            try
            {
                int index=0;
                foreach(Material source in new[]{tintZero,rgbAlphaZero,cutout,native})
                {
                    renderer.sharedMaterial=source;
                    int before=PixelCoverage(camera);Require(before>100,"Original material has no visible pixels: "+source.name);
                    add.Invoke(owner,new object[]{"pixels",cube,new List<Renderer>{renderer},null});
                    object state=((IList)states.GetValue(owner))[0];
                    apply.Invoke(null,new object[]{state,RoaRoofCutaway.CutawayOpacity});
                    int faded=PixelCoverage(camera);
                    Require(faded>before*.8f,"Fade discarded the silhouette: "+source.name+", before="+before+", faded="+faded);
                    Require(renderer.GetComponent<Collider>().enabled,"Material fade changed collision");
                    if(source==native){Capture(camera,"imported-fade-desktop.png",1600,900);Capture(camera,"imported-fade-mobile.png",844,390);}
                    owner.Clear();
                    Require(renderer.sharedMaterial==source && PixelCoverage(camera)==before,"Original material or pixels not restored: "+source.name);
                    Debug.Log("[CUTAWAY PIXELS] "+index++ +": "+source.name+", opaque="+before+", faded="+faded);
                }
                Require(native.GetColor("_BaseColor").a==0 && native.GetFloat("_AlphaClip")==1,"Imported asset was modified");
                cube.GetComponent<Renderer>().enabled=false;
                GameObject fencePrefab=RoaApocalypseModels.EnvironmentForSource("fence_segment","fenceSegment");
                Require(fencePrefab!=null,"Mapped wooden fence prefab missing");
                var fence=Object.Instantiate(fencePrefab);fence.transform.position=new Vector3(200,0,205);
                try
                {
                    foreach(Transform part in fence.GetComponentsInChildren<Transform>(true))part.gameObject.layer=30;
                    var parts=new List<Renderer>();var originals=new List<Material[]>();Bounds bounds=default;
                    foreach(Renderer part in fence.GetComponentsInChildren<Renderer>(true))
                        if(part.enabled && part.gameObject.activeInHierarchy)
                        {if(parts.Count==0)bounds=part.bounds;else bounds.Encapsulate(part.bounds);parts.Add(part);originals.Add(part.sharedMaterials);}
                    Require(parts.Count>0,"Mapped fence has no active geometry");
                    camera.transform.position=bounds.center+new Vector3(1,.6f,-1).normalized*Mathf.Max(3,bounds.size.magnitude*1.7f);
                    camera.transform.LookAt(bounds.center);
                    int before=PixelCoverage(camera);Require(before>100,"Mapped fence has no visible pixels");
                    foreach(Renderer part in parts)add.Invoke(owner,new object[]{"wooden-fence",fence,new List<Renderer>{part},null});
                    foreach(object state in (IList)states.GetValue(owner))apply.Invoke(null,new object[]{state,RoaRoofCutaway.CutawayOpacity});
                    int faded=PixelCoverage(camera);Require(faded>before*.8f,"Wooden fence disappeared at 24% opacity");
                    Capture(camera,"fence-faded-desktop.png",1600,900);Capture(camera,"fence-faded-mobile.png",844,390);
                    owner.Clear();
                    for(int i=0;i<parts.Count;i++)
                        for(int m=0;m<originals[i].Length;m++)Require(parts[i].sharedMaterials[m]==originals[i][m],"Fence material did not restore");
                    Require(PixelCoverage(camera)==before,"Wooden fence silhouette did not restore");
                    Debug.Log("[CUTAWAY PIXELS] mapped wooden fence: opaque="+before+", faded="+faded);
                }
                finally{owner.Clear();Object.Destroy(fence);}
            }
            finally
            {
                owner.Clear();Object.Destroy(cube);Object.Destroy(cameraObject);Object.Destroy(lamp.gameObject);
                Object.Destroy(tintZero);Object.Destroy(rgbAlphaZero);Object.Destroy(cutout);Object.Destroy(texture);Object.Destroy(mask);
            }
        }
        static int PixelCoverage(Camera camera)
        {
            var rt=RenderTexture.GetTemporary(256,256,24);var old=camera.targetTexture;var active=RenderTexture.active;
            var pixels=new Texture2D(256,256,TextureFormat.RGB24,false);
            try
            {
                camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;
                pixels.ReadPixels(new Rect(0,0,256,256),0,0);pixels.Apply();int count=0;
                foreach(Color color in pixels.GetPixels())if(Mathf.Max(color.r,Mathf.Max(color.g,color.b))>.01f)count++;
                return count;
            }
            finally{camera.targetTexture=old;RenderTexture.active=active;RenderTexture.ReleaseTemporary(rt);Object.Destroy(pixels);}
        }
        static void Capture(Camera camera,string file,int width,int height)
        {
            var rt=RenderTexture.GetTemporary(width,height,24);var old=camera.targetTexture;var active=RenderTexture.active;
            try{camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;var image=new Texture2D(width,height,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(Path.Combine(Output,file),image.EncodeToPNG());Object.Destroy(image);}
            finally{camera.targetTexture=old;RenderTexture.active=active;RenderTexture.ReleaseTemporary(rt);}
        }
    }
}
#endif
