#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GLTFast;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaActorHoverProbe
    {
        const string Pending="RoaActorHoverProbe.Pending";
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static readonly Type Enemy=typeof(RoaEnemies).GetNestedType("Enemy",BindingFlags.NonPublic);
        static readonly MethodInfo Hover=typeof(RoaCombat).GetMethod("UpdateHoverTargetAtScreenPoint",Private);
        static readonly MethodInfo Feedback=typeof(RoaCombat).GetMethod("UpdateTargetingFeedback",Private);
        static RoaActorHoverProbe()
        {
            EditorApplication.playModeStateChanged+=state=>
            {if(state==PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Pending,false)) {SessionState.SetBool(Pending,false);RunAsync();}};
        }
        [MenuItem("Realm of Ashes/Checks/Actor hover and target ring in Play Mode")]
        public static void Run()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Start outside Play Mode");
            if(Application.isBatchMode)EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Pending,true);EditorApplication.isPlaying=true;
        }
        static void Require(bool value,string message) {if(!value)throw new InvalidOperationException(message);}
        static void Set(object enemy,string field,object value)=>Enemy.GetField(field).SetValue(enemy,value);
        static JObject Target(RoaCombat combat)=>(JObject)typeof(RoaCombat).GetField("_hoverTarget",Private).GetValue(combat);
        static void Point(RoaCombat combat,Vector2 point,bool enabled=true)
        {Hover.Invoke(combat,new object[]{enabled,point});Feedback.Invoke(combat,new object[]{enabled});}

        static async void RunAsync()
        {
            string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string output=Path.Combine(root,"unity-client/Library/ActorHoverProbe");Directory.CreateDirectory(output);
            var report=new JObject {["status"]="RUNNING",["startedUtc"]=DateTime.UtcNow.ToString("o"),["models"]=new JArray()};
            File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
            var stage=new GameObject("Actor hover probe");var imports=new List<GltfImport>();Material groundMaterial=null;
            RenderTexture screen=null;GameObject playerObject=null;
            try
            {
                RoaCombatFlowProbe.Run();
                var cameraObject=new GameObject("Hover camera");cameraObject.transform.SetParent(stage.transform,false);cameraObject.tag="MainCamera";
                Camera camera=cameraObject.AddComponent<Camera>();camera.orthographic=true;camera.nearClipPlane=.01f;camera.farClipPlane=100;
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.1f,.13f,.16f);
                var lightObject=new GameObject("Light");lightObject.transform.SetParent(stage.transform,false);var light=lightObject.AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.5f;light.transform.rotation=Quaternion.Euler(50,-25,0);
                var ground=GameObject.CreatePrimitive(PrimitiveType.Plane);ground.transform.SetParent(stage.transform,false);
                groundMaterial=new Material(Shader.Find("Universal Render Pipeline/Lit"));groundMaterial.SetColor("_BaseColor",new Color(.24f,.22f,.18f));ground.GetComponent<Renderer>().sharedMaterial=groundMaterial;
                Require(RoaRoomSurface.Project("antHive",ground.GetComponent<Renderer>()),"Actual room relief missing");
                var combat=stage.AddComponent<RoaCombat>();combat.enabled=false;
                var enemies=stage.AddComponent<RoaEnemies>();enemies.enabled=false;combat.Enemies=enemies;
                var socket=stage.AddComponent<RoaSocketClient>();socket.enabled=false;combat.Socket=socket;
                typeof(RoaSocketClient).GetProperty("Session").SetValue(socket,new JoinAck {Id="hover-probe",Self=new JObject {["equipment"]=new JObject {["weapon"]="assaultRifle"}},Combat=new JObject {["weapon"]="assaultRifle"}});
                playerObject=new GameObject("Player");playerObject.transform.SetParent(stage.transform,false);playerObject.AddComponent<CharacterController>();
                var player=playerObject.AddComponent<RoaPlayerController>();player.enabled=false;combat.Player=player;
                player.transform.position=new Vector3(-15,RoaRoomSurface.GroundHeightAt(-15,4),4);
                var actors=(IDictionary)typeof(RoaEnemies).GetField("_enemies",Private).GetValue(enemies);
                var models=new List<(string id,string key,GameObject prefab)>();
                foreach(JObject type in (JArray)JObject.Parse(File.ReadAllText(Path.Combine(root,"data/mutants.json")))["types"])
                    models.Add((type["id"].ToString(),type["modelKey"].ToString(),null));
                foreach(string gender in new[] {"male","female"})
                {
                    GameObject prefab=RoaApocalypseModels.CharacterOutfit(gender=="female","soldier");
                    Require(prefab!=null,"Native NPC prefab missing: "+gender);models.Add(("npc-"+gender,"",prefab));
                }
                foreach(var model in models)
                {
                    var actor=new GameObject(model.id);actor.transform.SetParent(stage.transform,false);
                    actor.transform.position=new Vector3(-10,RoaRoomSurface.GroundHeightAt(-10,4),4);
                    if(model.prefab!=null)UnityEngine.Object.Instantiate(model.prefab,actor.transform,false);
                    else
                    {
                        var import=new GltfImport(deferAgent:new UninterruptedDeferAgent());imports.Add(import);
                        Require(await RoaEnemyModels.LoadAuthoredSkin(import,new Uri(Path.Combine(root,"public",RoaEnemyModels.Url(model.key).TrimStart('/'))).AbsoluteUri,new ImportSettings {AnimationMethod=AnimationMethod.Legacy}),model.id+": import failed");
                        Require(await import.InstantiateMainSceneAsync(actor.transform),model.id+": instantiate failed");
                        RoaEnemyModels.RestoreApprovedScale(model.key,actor.transform);
                    }
                    object enemy=Activator.CreateInstance(Enemy,true);
                    var snapshot=new JObject {["id"]=model.id,["name"]=model.id,["hp"]=100,["maxHp"]=100,["scale"]=1f,["dead"]=false,["hostileToPlayer"]=model.prefab==null};
                    Set(enemy,"Root",actor);Set(enemy,"Snapshot",snapshot);actors.Add(model.id,enemy);
                    var gate=actor.AddComponent<RoaVisibilityGate>();Set(enemy,"Gate",gate);
                    var row=new JObject {["id"]=model.id,["samples"]=0,["screenSizes"]=new JArray()};
                    var animation=actor.GetComponentInChildren<Animation>();
                    var poses=animation==null?new[]{"idle"}:new[]{"idle","walk","run","attack"};
                    foreach(Vector2Int size in new[]{new Vector2Int(1280,720),new Vector2Int(844,390)})
                    {
                        if(screen!=null){camera.targetTexture=null;screen.Release();UnityEngine.Object.Destroy(screen);}
                        screen=new RenderTexture(size.x,size.y,24);camera.targetTexture=screen;camera.aspect=(float)size.x/size.y;
                        foreach(string pose in poses)
                        {
                            if(animation!=null && animation.GetClip(pose)!=null)
                            {
                                animation.Stop();foreach(AnimationState state in animation){state.enabled=false;state.weight=0;}
                                var active=animation[pose];active.enabled=true;active.weight=1;active.speed=0;active.wrapMode=WrapMode.ClampForever;active.time=active.length*.53f;animation.Sample();
                            }
                            Bounds bounds=BoundsOf(actor);camera.orthographicSize=Mathf.Max(1.7f,bounds.size.magnitude*.7f);
                            camera.transform.position=bounds.center+new Vector3(4,5,6);camera.transform.LookAt(bounds.center);
                            await Awaitable.NextFrameAsync();camera.Render();
                            foreach(var renderer in actor.GetComponentsInChildren<Renderer>())
                            {
                                if(!renderer.enabled)continue;
                                Vector3[] points;
                                if(renderer is SkinnedMeshRenderer skin)
                                {
                                    var mesh=new Mesh();SkinWeights quality=QualitySettings.skinWeights;QualitySettings.skinWeights=SkinWeights.FourBones;
                                    try{skin.BakeMesh(mesh);}finally{QualitySettings.skinWeights=quality;}var vertices=mesh.vertices;
                                    points=vertices.Where((v,i)=>i%Mathf.Max(1,vertices.Length/24)==0).Select(renderer.transform.TransformPoint).ToArray();UnityEngine.Object.Destroy(mesh);
                                }
                                else if(renderer is MeshRenderer && renderer.GetComponent<MeshFilter>()!=null)
                                    points=new[]{renderer.bounds.center};
                                else continue;
                                foreach(Vector3 point in points)
                                {
                                    Vector3 pixel=camera.WorldToScreenPoint(point);if(pixel.z<=0 || pixel.x<0 || pixel.x>=size.x || pixel.y<0 || pixel.y>=size.y)continue;
                                    Require(RoaEnemies.RayHitsModel(actor,camera.ScreenPointToRay(pixel),out _),model.id+"/"+pose+": visible mesh missed");
                                    Point(combat,pixel);Require(Target(combat)?["id"]?.ToString()==model.id,model.id+"/"+pose+": pointer target missing");
                                    row["samples"]=row["samples"].Value<int>()+1;
                                }
                            }
                        }
                        Vector2 center=camera.WorldToScreenPoint(BoundsOf(actor).center);Point(combat,center);
                        var ring=stage.GetComponentsInChildren<LineRenderer>().First(r=>r.name=="TargetRing");
                        Require(ring.enabled,"Ring absent: "+model.id);
                        var ys=new List<float>();for(int i=0;i<ring.positionCount;i++)
                        {
                            Vector3 p=ring.GetPosition(i);ys.Add(p.y);
                            Require(Mathf.Abs(p.y-RoaZoneReliefProjection.GroundHeightAt(p.x,p.z,actor.transform.position.y)-.07f)<.001f,"Ring buried in relief");
                        }
                        Require(ys.Max()-ys.Min()>.1f,"Probe did not exercise a slope");
                        Color32[] on=Read(camera,screen);ring.enabled=false;Color32[] off=Read(camera,screen);ring.enabled=true;
                        int changed=on.Where((p,i)=>Math.Abs(p.r-off[i].r)+Math.Abs(p.g-off[i].g)+Math.Abs(p.b-off[i].b)>20).Count();
                        Require(changed>12,model.id+": enabled ring not visible in actual render");
                        Write(screen,on,Path.Combine(output,model.id+"-"+size.x+"x"+size.y+".png"));
                        ((JArray)row["screenSizes"]).Add(new JObject {["width"]=size.x,["height"]=size.y,["ringPixels"]=changed});
                    }
                    Set(enemy,"Dead",true);Point(combat,camera.WorldToScreenPoint(BoundsOf(actor).center));Require(Target(combat)==null,"Dead actor hovered");Set(enemy,"Dead",false);
                    gate.SetVisible(false);Point(combat,camera.WorldToScreenPoint(actor.transform.position+Vector3.up*.5f));Require(Target(combat)==null,"Hidden actor hovered");gate.SetVisible(true);
                    Set(enemy,"Root",actor);row["status"]="PASS";((JArray)report["models"]).Add(row);actors.Remove(model.id);
                    UnityEngine.Object.Destroy(actor);await Awaitable.NextFrameAsync();File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                }
                // Offset parts, fake VFX, consecutive pointer frames and real UI.
                var offset=new GameObject("Offset actor");offset.transform.SetParent(stage.transform,false);offset.transform.position=new Vector3(-10,1,4);
                var body=GameObject.CreatePrimitive(PrimitiveType.Cube);body.transform.SetParent(offset.transform,false);body.transform.localPosition=new Vector3(2,1,0);
                object offsetEnemy=Activator.CreateInstance(Enemy,true);Set(offsetEnemy,"Root",offset);Set(offsetEnemy,"Snapshot",new JObject {["id"]="offset",["hp"]=100});actors.Add("offset",offsetEnemy);
                Vector2 over=camera.WorldToScreenPoint(body.transform.position);Point(combat,over);Require(Target(combat)?["id"]?.ToString()=="offset","Offset visible body not hovered");
                var cursorArgs=new object[]{over,Vector3.zero};typeof(RoaCombat).GetMethod("TryScreenPointToWorld",Private).Invoke(combat,cursorArgs);
                Vector3 aim=(Vector3)cursorArgs[1]-player.transform.position;aim.y=0;
                var decoy=new GameObject("Firing line actor");decoy.transform.SetParent(stage.transform,false);decoy.transform.position=player.transform.position+aim.normalized*2f;
                var decoyBody=GameObject.CreatePrimitive(PrimitiveType.Cube);decoyBody.transform.SetParent(decoy.transform,false);decoyBody.transform.localPosition=Vector3.up*.5f;decoyBody.transform.localScale=Vector3.one*.15f;
                object decoyEnemy=Activator.CreateInstance(Enemy,true);Set(decoyEnemy,"Root",decoy);Set(decoyEnemy,"Snapshot",new JObject {["id"]="decoy",["hp"]=100});actors.Add("decoy",decoyEnemy);
                Require(!RoaEnemies.RayHitsModel(decoy,camera.ScreenPointToRay(over),out _),"Decoy fixture covers pointer");
                Point(combat,over);Require(Target(combat)?["id"]?.ToString()=="offset","Firing line actor stole hover");
                object[] resolveArgs={(Vector3)cursorArgs[1],null,Vector3.zero,null,Vector3.zero,(Ray?)camera.ScreenPointToRay(over)};
                Require((bool)typeof(RoaCombat).GetMethod("TryResolvePrimaryTarget",Private).Invoke(combat,resolveArgs) && (string)resolveArgs[1]=="decoy","Hover change bypassed actual firing-line selection");
                actors.Remove("decoy");UnityEngine.Object.Destroy(decoy);
                // Move the cursor off and back in the same frame. No hover timer.
                Point(combat,new Vector2(-10000,-10000));Require(Target(combat)==null,"Stale target after cursor left");Point(combat,over);Require(Target(combat)?["id"]?.ToString()=="offset","Immediate re-entry failed");
                body.GetComponent<Renderer>().enabled=false;Require(!RoaEnemies.RayHitsModel(offset,camera.ScreenPointToRay(over),out _),"Disabled mesh hovered");body.GetComponent<Renderer>().enabled=true;
                var fake=new GameObject("Threat trail");fake.transform.SetParent(offset.transform,false);var trail=fake.AddComponent<LineRenderer>();trail.positionCount=2;trail.SetPosition(0,new Vector3(-5,2,4));trail.SetPosition(1,new Vector3(-5,2,10));trail.widthMultiplier=1;
                Require(!RoaEnemies.RayHitsModel(offset,new Ray(new Vector3(-5,20,8),Vector3.down),out _),"VFX selected as body");
                var ui=new GameObject("Pointer UI");ui.transform.SetParent(stage.transform,false);ui.AddComponent<EventSystem>();
                var canvasObject=new GameObject("Canvas",typeof(Canvas),typeof(GraphicRaycaster));canvasObject.transform.SetParent(ui.transform,false);var canvas=canvasObject.GetComponent<Canvas>();canvas.renderMode=RenderMode.ScreenSpaceOverlay;
                var buttonObject=new GameObject("Button",typeof(RectTransform),typeof(Image),typeof(Button));buttonObject.transform.SetParent(canvasObject.transform,false);var rect=buttonObject.GetComponent<RectTransform>();rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.offsetMin=rect.offsetMax=Vector2.zero;Canvas.ForceUpdateCanvases();
                await Awaitable.NextFrameAsync();Canvas.ForceUpdateCanvases();
                Require(combat.PointerOverInteractiveUi(over),"UI fixture did not cover screen point");
                Point(combat,over);Require(Target(combat)==null,"World target stayed under interactive UI");UnityEngine.Object.Destroy(ui);await Awaitable.NextFrameAsync();
                var inventory=stage.AddComponent<RoaInventory>();inventory.enabled=false;combat.Inventory=inventory;
                typeof(RoaInventory).GetField("_artifactAimRecord",Private).SetValue(inventory,new JObject());
                Require((bool)typeof(RoaCombat).GetMethod("WorldPointerAllowed",Private).Invoke(combat,null),"Artifact aim hides hover");
                Require(!(bool)typeof(RoaCombat).GetMethod("InputAllowed",Private).Invoke(combat,null),"Artifact aim fires weapon");Point(combat,over);Require(Target(combat)!=null,"Artifact aim lost ring");
                Point(combat,over,false);Require(Target(combat)==null && stage.GetComponent<RoaTargetingFeedback>().ActiveRendererCount==0,"Blocked world input retains ring");
                report["status"]="PASS";report["offsetAndImmediatePointer"]="PASS";report["uiAndArtifactAim"]="PASS";
                Debug.Log("[ACTOR HOVER] PASS: 9 creatures, native male/female NPCs, visible poses, relief, desktop/mobile, UI and artifact aim");
            }
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                if(screen!=null){screen.Release();UnityEngine.Object.Destroy(screen);}UnityEngine.Object.Destroy(stage);if(groundMaterial!=null)UnityEngine.Object.Destroy(groundMaterial);
                foreach(var import in imports)import.Dispose();EditorApplication.isPlaying=false;if(Application.isBatchMode)EditorApplication.Exit(report["status"].ToString()=="PASS"?0:1);
            }
        }
        static Bounds BoundsOf(GameObject actor)
        {
            var renderers=actor.GetComponentsInChildren<Renderer>().Where(r=>r.enabled).ToArray();Require(renderers.Length>0,"No visible model");Bounds result=renderers[0].bounds;foreach(var r in renderers)result.Encapsulate(r.bounds);return result;
        }
        static Color32[] Read(Camera camera,RenderTexture target)
        {
            camera.Render();var before=RenderTexture.active;RenderTexture.active=target;var image=new Texture2D(target.width,target.height,TextureFormat.RGB24,false);
            try{image.ReadPixels(new Rect(0,0,target.width,target.height),0,0);image.Apply();return image.GetPixels32();}finally{RenderTexture.active=before;UnityEngine.Object.Destroy(image);}
        }
        static void Write(RenderTexture target,Color32[] pixels,string path)
        {
            var image=new Texture2D(target.width,target.height,TextureFormat.RGB24,false);try{image.SetPixels32(pixels);image.Apply();File.WriteAllBytes(path,image.EncodeToPNG());}finally{UnityEngine.Object.Destroy(image);}
        }
    }
}
#endif
