#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Real skins, animation players and post-retarget contact in Play Mode.</summary>
    [InitializeOnLoad]
    public static class RoaCorpseGroundingProbe
    {
        const string Key = "Roa.CorpseGroundingProbe";
        static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
        static string Output => Path.Combine(Root, "art/reviews/corpse-grounding");
        static readonly List<GltfImport> Imports = new List<GltfImport>();
        static RoaCorpseGroundingProbe()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Key, false)) RunPlay();
            };
        }

        [MenuItem("Realm of Ashes/Checks/Corpse ground contact and captures")]
        public static void RunBatch()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play Mode first");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("Save your scene before running the probe");
            // This probe deliberately uses a transient scene; authored scenes are never saved.
            Directory.CreateDirectory(Output);
            SessionState.SetBool(Key, true);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.playModeStartScene = null;
            EditorApplication.EnterPlaymode();
        }

        static void Require(bool valid, string message)
        { if (!valid) throw new InvalidOperationException(message); }

        static async void RunPlay()
        {
            SessionState.SetBool(Key, false);
            var report = new JObject { ["status"] = "RUNNING", ["mode"] = "Unity Play Mode, native camera renders", ["models"] = new JArray() };
            try
            {
                RoaRemoteDeathProbe.Run();
                var camera = new GameObject("Corpse audit camera").AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.18f, .21f, .23f);
                camera.nearClipPlane = .03f; camera.farClipPlane = 100;
                camera.fieldOfView = 40;
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional; sun.intensity = 1.35f;
                sun.shadows = LightShadows.Soft;
                QualitySettings.shadows = ShadowQuality.All;
                QualitySettings.shadowDistance = 80;
                sun.transform.rotation = Quaternion.Euler(52, -30, 0);
                RenderSettings.ambientLight = new Color(.65f, .65f, .65f);
                Box("Ground", new Vector3(0, -.2f, 3), new Vector3(60, .4f, 60), new Color(.32f,.30f,.25f));
                Box("Raised floor", new Vector3(4,.55f,0), new Vector3(3.5f,1.1f,4), new Color(.4f,.4f,.38f));
                var slope = Box("Slope", new Vector3(-5,.2f,8), new Vector3(4,.4f,4), new Color(.38f,.34f,.26f));
                slope.transform.rotation = Quaternion.Euler(0, 0, 12);
                Physics.SyncTransforms();

                var humans = new List<RoaCharacterView>();
                string baseUrl = new Uri(Path.Combine(Root,"public") + Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');
                foreach (var spec in new[] { ("Player male","male",-4f,0f), ("Player female","female",0f,0f), ("NPC","male",4f,1.1f) })
                {
                    var actor = new GameObject(spec.Item1); actor.transform.position = new Vector3(spec.Item3,spec.Item4,0);
                    var viewObject = new GameObject("View"); viewObject.transform.SetParent(actor.transform,false);
                    var view = viewObject.AddComponent<RoaCharacterView>();
                    await view.Load(baseUrl, new JObject { ["sex"] = spec.Item2, ["skinToneId"] = "skin_03", ["hairId"] = "short_crop" });
                    Require(view.Ready, spec.Item1 + " did not load"); humans.Add(view);
                }
                var creatures = new List<(GameObject root,GameObject model, Animation animation, object enemy)>();
                Type enemyType = typeof(RoaEnemies).GetNestedType("Enemy",BindingFlags.NonPublic);
                MethodInfo play = typeof(RoaEnemies).GetMethod("PlayClip",BindingFlags.Static|BindingFlags.NonPublic);
                MethodInfo emergence = typeof(RoaEnemies).GetMethod("UpdateEmergenceVisual",BindingFlags.Static|BindingFlags.NonPublic);
                int index = 0;
                foreach (string species in new[] { "gari","listener","rykhlyak","fold","lantern","burned","mourner","dustling","rat" })
                {
                    string key = "kromka" + char.ToUpperInvariant(species[0]) + species.Substring(1);
                    var import = new GltfImport(deferAgent:new UninterruptedDeferAgent()); Imports.Add(import);
                    string file = Path.Combine(Root,"public",RoaEnemyModels.Url(key).TrimStart('/'));
                    Require(await RoaEnemyModels.LoadAuthoredSkin(import,new Uri(file).AbsoluteUri,
                        new ImportSettings { AnimationMethod = AnimationMethod.Legacy }), "Failed " + species);
                    var actor = new GameObject(species);
                    float x = -5 + index%3*5, z = 8+index/3*5;
                    actor.transform.position = new Vector3(x,index==0?.4f:0,z);
                    var model = new GameObject("Model"); model.transform.SetParent(actor.transform,false);
                    Require(await import.InstantiateMainSceneAsync(model.transform),"Instantiate " + species);
                    RoaEnemyModels.RestoreApprovedScale(key,model.transform);
                    Animation animation = model.GetComponentInChildren<Animation>();
                    Require(animation!=null && animation.GetClip("death")!=null,"Missing death " + species);
                    foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>())skin.updateWhenOffscreen=true;
                    var grounding = model.AddComponent<RoaCorpseGrounding>();
                    object enemy = Activator.CreateInstance(enemyType,true);
                    enemyType.GetField("Root").SetValue(enemy,actor);
                    enemyType.GetField("VisualRoot").SetValue(enemy,model.transform);
                    enemyType.GetField("VisualBaseLocalPosition").SetValue(enemy,Vector3.zero);
                    enemyType.GetField("Animation").SetValue(enemy,animation);
                    enemyType.GetField("CorpseGrounding").SetValue(enemy,grounding);
                    enemyType.GetField("Snapshot").SetValue(enemy,new JObject { ["creatureTypeId"]=species });
                    enemyType.GetField("Dead").SetValue(enemy,true);
                    creatures.Add((actor,model,animation,enemy)); index++;
                }
                foreach(var view in humans)view.SetDead(true);
                foreach(var creature in creatures)
                {
                    emergence.Invoke(null,new[] {creature.enemy});
                    play.Invoke(null,new object[] {creature.enemy,"death",0f,-1f});
                }
                // Run through the real animation lifecycle, repeatedly exercising
                // emergence placement, which previously overwrote corpse offsets.
                for(int frame=0;frame<150;frame++)
                {
                    if(frame==3)creatures[0].root.SetActive(false);
                    if(frame==8)creatures[0].root.SetActive(true);
                    foreach(var creature in creatures)emergence.Invoke(null,new[] {creature.enemy});
                    await Task.Delay(25);
                }
                foreach(var view in humans)
                {
                    float gap=MinimumGap(view.gameObject);
                    ((JArray)report["models"]).Add(new JObject { ["id"]=view.transform.parent.name,["groundGapMetres"]=gap,["offset"]=view.DeathGroundOffsetY });
                    Require(gap>-.04f && gap<.055f,view.transform.parent.name+" floats/penetrates: "+gap);
                }
                foreach(var creature in creatures)
                {
                    float gap=MinimumGap(creature.model);
                    ((JArray)report["models"]).Add(new JObject { ["id"]=creature.root.name,["groundGapMetres"]=gap,["offset"]=creature.model.GetComponent<RoaCorpseGrounding>().Offset });
                    Require(gap>-.04f && gap<.055f,creature.root.name+" floats/penetrates: "+gap);
                }
                // The preview's explicit floor must override an unrelated world
                // collider, and the next normal frame must return to world contact.
                var previewView = humans[0];
                previewView.ApplyDeathSettleForDiagnostics(100f);
                previewView.GroundDeathForDiagnostics(.8f);
                float previewOffset = previewView.DeathGroundOffsetY;
                Require(Mathf.Abs(MinimumGap(previewView.gameObject)-.815f)<.01f,"Explicit preview floor was ignored");
                previewView.ApplyDeathSettleForDiagnostics(100f);
                previewView.GroundDeathForDiagnostics(.8f);
                Require(Mathf.Abs(previewView.DeathGroundOffsetY-previewOffset)<.001f,"Repeated preview grounding drifted");
                await Task.Delay(1200);
                Require(Mathf.Abs(MinimumGap(previewView.gameObject))<.055f,"Preview floor leaked into world contact cache");
                foreach(var creature in creatures)creature.root.SetActive(false);
                Frame(camera,new Vector3(0,.4f,0),new Vector3(5,4,-9));
                await Task.Delay(250);
                Capture(camera,"players-and-npc-desktop.png",1600,900);
                Capture(camera,"players-and-npc-mobile.png",844,390);
                foreach(var creature in creatures)creature.root.SetActive(true);
                foreach(var view in humans)view.transform.parent.gameObject.SetActive(false);
                Frame(camera,new Vector3(0,.1f,13),new Vector3(9,11,-14));
                await Task.Delay(250);
                foreach(var creature in creatures)
                {
                    Require(!creature.animation.IsPlaying("idle"),creature.root.name+" resumed idle after death");
                    Require(Mathf.Abs(MinimumGap(creature.model))<.055f,creature.root.name+" lost contact after reactivation");
                }
                Capture(camera,"monsters-desktop.png",1600,900);
                Capture(camera,"monsters-mobile.png",844,390);
                Frame(camera,new Vector3(-3,.3f,8),new Vector3(4,2.4f,-5));
                await Task.Delay(200);
                Capture(camera,"ground-contact-closeup.png",1600,900);
                foreach(var view in humans)view.transform.parent.gameObject.SetActive(true);

                // Regression: >45 cm unsupported corpse, no teleport and no drift.
                var falling=creatures[1];
                float before=falling.model.transform.position.y;
                falling.root.transform.position+=Vector3.up*2;
                await Task.Delay(25);
                Require(falling.model.transform.position.y>before+1,"Unsupported corpse teleported instead of falling");
                await Task.Delay(1800);
                Require(Mathf.Abs(MinimumGap(falling.model))<.055f,"Gravity was clamped before floor contact");
                Vector3 held=falling.model.transform.position;
                await Task.Delay(350);
                Require(Vector3.Distance(held,falling.model.transform.position)<.001f,"Corpse drifted after settlement");
                humans[0].SetDead(false);
                await Task.Delay(100);
                Require(humans[0].transform.localPosition.sqrMagnitude<.0001f,"Revival retained corpse offset");
                report["status"]="PASS";
                report["checks"]="Male/female/NPC; all nine monster skins; flat/slope/raised floor; real clip completion; emergence reset; mid-fall and completed corpse reactivation; >45cm gravity; stability; revival; remote death lifecycle; desktop/mobile native captures";
                Debug.Log("[CorpseGroundingProbe] PASS");
            }
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                report["at"]=DateTime.UtcNow.ToString("o");
                File.WriteAllText(Path.Combine(Output,"report.json"),report.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(report["status"].ToString()=="PASS"?0:1);
                else EditorApplication.ExitPlaymode();
            }
        }

        static float MinimumGap(GameObject model)
        {
            float gap=float.PositiveInfinity;
            var mesh=new Mesh();
            foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if(!skin.enabled)continue;
                skin.BakeMesh(mesh);
                foreach(Vector3 local in mesh.vertices)
                {
                    Vector3 point=skin.transform.TransformPoint(local);
                    if(Physics.Raycast(new Vector3(point.x,4,point.z),Vector3.down,out RaycastHit hit,20,~0,QueryTriggerInteraction.Ignore))
                        gap=Mathf.Min(gap,point.y-hit.point.y);
                }
            }
            Object.Destroy(mesh); return gap;
        }
        static GameObject Box(string name,Vector3 position,Vector3 scale,Color color)
        {
            var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;go.transform.position=position;go.transform.localScale=scale;
            var mat=new Material(Shader.Find("Universal Render Pipeline/Lit"));mat.SetColor("_BaseColor",color);go.GetComponent<Renderer>().sharedMaterial=mat;return go;
        }
        static void Frame(Camera camera,Vector3 target,Vector3 offset){camera.transform.position=target+offset;camera.transform.LookAt(target);}
        static void Capture(Camera camera,string name,int width,int height)
        {
            var rt=RenderTexture.GetTemporary(width,height,24);var previous=camera.targetTexture;var active=RenderTexture.active;
            try
            {
                camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;
                var image=new Texture2D(width,height,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();
                File.WriteAllBytes(Path.Combine(Output,name),image.EncodeToPNG());Object.Destroy(image);
            }
            finally{camera.targetTexture=previous;RenderTexture.active=active;RenderTexture.ReleaseTemporary(rt);}
        }
    }
}
#endif
