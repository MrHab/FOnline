#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Actual runtime importer, Legacy player and cameras in Play Mode.</summary>
    [InitializeOnLoad]
    public static class RoaCreatureCombatAnimationProbe
    {
        const string Pending = "RoaCreatureCombatAnimationProbe.Pending";
        static bool running;
        static RoaCreatureCombatAnimationProbe()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Pending, false))
                { SessionState.SetBool(Pending, false); RunAsync(); }
            };
        }

        [MenuItem("Realm of Ashes/Checks/Creature combat animations in Play Mode")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || running)
                throw new InvalidOperationException("Start the combat animation audit in an idle editor.");
            SessionState.SetBool(Pending, true); EditorApplication.isPlaying = true;
        }

        static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

        static async void RunAsync()
        {
            if (running) return; running = true;
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string output = Path.Combine(root, "unity-client/Library/CreatureCombatAnimationProbe"); Directory.CreateDirectory(output);
            var report = new JObject { ["status"] = "RUNNING", ["mode"] = "PlayMode, runtime GLTFast and RoaEnemies.PlayClip", ["models"] = new JArray() };
            File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
            Scene scene = SceneManager.CreateScene("CreatureCombatAnimationAudit");
            var stage = new GameObject("CreatureCombatAnimationAudit"); SceneManager.MoveGameObjectToScene(stage, scene);
            var imports = new List<GltfImport>();
            Material groundMaterial = null;
            try
            {
                var cameraObject = new GameObject("Audit camera"); cameraObject.transform.SetParent(stage.transform, false);
                Camera camera = cameraObject.AddComponent<Camera>(); camera.orthographic = true; camera.nearClipPlane = .01f; camera.farClipPlane = 60;
                camera.cullingMask = 1 << 29; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.11f,.13f,.14f);
                foreach (Vector3 position in new[] { new Vector3(-3,5,4), new Vector3(3,3,-2) })
                {
                    var lightObject = new GameObject("Audit light"); lightObject.transform.SetParent(stage.transform, false); lightObject.transform.position = position;
                    Light light = lightObject.AddComponent<Light>(); light.type = LightType.Directional; light.intensity = position.x < 0 ? 1.2f : .45f;
                    light.cullingMask = 1 << 29; light.transform.LookAt(Vector3.zero);
                }
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane); ground.transform.SetParent(stage.transform, false); ground.layer = 29;
                groundMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")); groundMaterial.SetColor("_BaseColor", new Color(.24f,.22f,.18f));
                ground.GetComponent<Renderer>().sharedMaterial = groundMaterial;
                Type enemyType = typeof(RoaEnemies).GetNestedType("Enemy", BindingFlags.NonPublic);
                MethodInfo play = typeof(RoaEnemies).GetMethod("PlayClip", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo emergence=typeof(RoaEnemies).GetMethod("UpdateEmergenceVisual",BindingFlags.NonPublic|BindingFlags.Static);
                Require(enemyType != null && play != null, "Runtime enemy animation player missing");
                var models = new List<(string id,string species,string file)>();
                foreach (string species in new[] { "listener","mourner","fold","gari","rykhlyak","dustling","lantern","burned","rat" })
                {
                    string key = "kromka" + char.ToUpperInvariant(species[0]) + species.Substring(1);
                    models.Add((species, species, Path.Combine(root, "public", RoaEnemyModels.Url(key).TrimStart('/'))));
                }
                foreach (string candidate in new[] { "fold-reference","lantern-cow","burned-bare" })
                {
                    string dir = Path.Combine(root,"art/models",candidate); JObject meta = JObject.Parse(File.ReadAllText(Path.Combine(dir,"technical-report.json")));
                    models.Add((candidate,meta["species"].ToString(),Path.Combine(dir,meta["file"].ToString())));
                }
                string selectionFile=Path.Combine(root,"unity-client/Library/creature-animation-selection.json");
                if(File.Exists(selectionFile))
                {
                    var selected=JArray.Parse(File.ReadAllText(selectionFile)).Values<string>().ToArray();
                    Require(selected.All(id=>models.Any(m=>m.id==id)),"Unknown animation audit selection");
                    models=models.Where(m=>selected.Contains(m.id)).ToList();
                }
                var groundIssues=new JArray();report["groundIssues"]=groundIssues;
                foreach (var model in models)
                {
                    var import = new GltfImport(deferAgent: new UninterruptedDeferAgent()); imports.Add(import);
                    SkinWeights qualityBefore=QualitySettings.skinWeights;
                    Require(await RoaEnemyModels.LoadAuthoredSkin(import,new Uri(model.file).AbsoluteUri,
                        new ImportSettings { AnimationMethod = AnimationMethod.Legacy }), "Cannot load " + model.id);
                    Require(QualitySettings.skinWeights==qualityBefore,"Import did not restore quality setting");
                    var actor = new GameObject(model.id); actor.transform.SetParent(stage.transform, false);
                    Require(await import.InstantiateMainSceneAsync(actor.transform), "Cannot instantiate " + model.id);
                    RoaEnemyModels.RestoreApprovedScale("kromka"+char.ToUpperInvariant(model.species[0])+model.species.Substring(1),actor.transform);
                    foreach (Transform child in actor.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 29;
                    Animation animation = actor.GetComponentInChildren<Animation>(); Require(animation != null, model.id + " has no player");
                    var skins = actor.GetComponentsInChildren<SkinnedMeshRenderer>(); Require(skins.Length > 0, model.id + " has no skin");
                    foreach (var skin in skins) { skin.updateWhenOffscreen = true; Require(skin.quality==SkinQuality.Bone4,"Authored skin weight count truncated"); }
                    var snapshot = new JObject { ["creatureTypeId"] = model.species };
                    object enemy = Activator.CreateInstance(enemyType, true);
                    enemyType.GetField("Root").SetValue(enemy, actor); enemyType.GetField("Animation").SetValue(enemy, animation); enemyType.GetField("Snapshot").SetValue(enemy,snapshot);
                    enemyType.GetField("VisualRoot").SetValue(enemy,actor.transform);
                    string hash;using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(model.file))).Replace("-","").ToLowerInvariant();
                    var row = new JObject { ["id"] = model.id, ["species"] = model.species, ["sha256"]=hash, ["status"]="PASS", ["clips"] = new JArray(), ["attacks"] = new JArray() };
                    row["importedMaxInfluences"]=skins.Max(s=>s.sharedMesh.boneWeights.Max(w=>(w.weight0>0?1:0)+(w.weight1>0?1:0)+(w.weight2>0?1:0)+(w.weight3>0?1:0)));
                    var actions = new List<string> { "idle","walk","run","attack","hurt","death" };
                    foreach (string attack in RoaCreatureAnimationCatalog.RequiredAttacks(model.species))
                    {
                        var cue = RoaCreatureAnimationCatalog.Resolve(snapshot,attack); actions.Add(cue.Clip);
                        Require(RoaEnemies.CreatureAttackClip(snapshot,attack) == cue.Clip, "Wrong attack route: " + model.id+"/"+attack);
                        AnimationClip clip = animation.GetClip(cue.Clip); Require(clip != null, model.id + " lacks " + cue.Clip);
                        foreach (float remaining in new[] { .8f,.4f,.05f })
                        {
                            enemyType.GetField("Clip").SetValue(enemy,string.Empty);
                            play.Invoke(null,new object[] { enemy,cue.Clip,.8f,remaining });
                            AnimationState state = animation[cue.Clip];
                            Require(state.wrapMode == WrapMode.Once, "Attack loops: " + cue.Clip);
                            Require(Mathf.Abs(state.time + state.speed * remaining - clip.length*cue.Impact01) < .002f, "Contact desync/late packet: " + cue.Clip);
                        }
                        ((JArray)row["attacks"]).Add(new JObject { ["id"] = attack, ["clip"] = cue.Clip, ["impact01"] = cue.Impact01 });
                    }
                    if (model.species == "rykhlyak") actions.Add("recover");
                    foreach (string action in actions.Distinct())
                    {
                        enemyType.GetField("Clip").SetValue(enemy,action);emergence.Invoke(null,new[] {enemy});
                        AnimationClip clip = animation.GetClip(action); Require(clip != null && clip.length > .3f, model.id+" lacks "+action);
                        var bones = skins.SelectMany(s=>s.bones).Distinct().ToArray(); Vector3[] first = null; Quaternion[] rotations = null; bool moved = false;
                        foreach (float fraction in new[] { 0f,.125f,.25f,.375f,.5f,.65f,.75f,.875f,.99f })
                        {
                            Sample(animation,action,clip.length*fraction);
                            if (first == null) { first=bones.Select(b=>b.localPosition).ToArray(); rotations=bones.Select(b=>b.localRotation).ToArray(); }
                            else moved |= bones.Where((b,i)=>Vector3.Distance(first[i],b.localPosition)>.0001f || Quaternion.Angle(rotations[i],b.localRotation)>.05f).Any();
                            Bounds bounds = SkinBounds(skins);
                            Require(bounds.size.sqrMagnitude > .001f && bounds.size.y < 5f,
                                model.id+"/"+action+" invalid ground/deformation: "+bounds.min.y);
                            if(bounds.min.y < -.006f)
                            {
                                row["status"]="FAIL";
                                SkinWeights before=QualitySettings.skinWeights;QualitySettings.skinWeights=SkinWeights.FourBones;
                                Bounds four=SkinBounds(skins);QualitySettings.skinWeights=before;
                                groundIssues.Add(new JObject { ["model"]=model.id,["clip"]=action,["fraction"]=fraction,["minY"]=bounds.min.y,["fourBoneCpuMinY"]=four.min.y });
                            }
                        }
                        Require(moved,model.id+"/"+action+" frozen"); ((JArray)row["clips"]).Add(action);
                        bool capture = RoaCreatureAnimationCatalog.IsAttack(action) && action != "attack" || action == "recover" || action == "run" || action == "death";
                        if (!capture) continue;
                        foreach (float fraction in new[] { .25f,.65f,.9f })
                        {
                            Sample(animation,action,clip.length*fraction);
                            // GPU skin buffers update per player frame. Rendering
                            // multiple sampled poses synchronously reused one pose.
                            await Awaitable.NextFrameAsync();
                            Bounds bounds=SkinBounds(skins);
                            camera.transform.position=bounds.center+new Vector3(2.8f,1.8f,4f);camera.transform.LookAt(bounds.center);
                            camera.orthographicSize=Mathf.Max(.5f,bounds.size.magnitude*.55f);
                            foreach (Vector2Int size in new[] { new Vector2Int(1280,720),new Vector2Int(896,414) })
                                Capture(camera,size,Path.Combine(output,model.id+"-"+action+"-"+Mathf.RoundToInt(fraction*100)+"-"+size.x+"x"+size.y+".png"));
                        }
                    }
                    enemyType.GetField("Clip").SetValue(enemy,string.Empty);enemyType.GetField("Dead").SetValue(enemy,true);
                    play.Invoke(null,new object[] { enemy,"death",0f,-1f }); Require(animation["death"].wrapMode == WrapMode.ClampForever,"Death loops");
                    ((JArray)report["models"]).Add(row); actor.SetActive(false);
                    File.WriteAllText(Path.Combine(output,model.id+"-report.json"),row.ToString());
                    File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                }
                report["status"]=groundIssues.Count==0?"PASS":"FAIL";
                Debug.Log("[CREATURE COMBAT ANIMATIONS] "+report["status"]+": "+models.Count+" models; runtime clips, late-packet timing and desktop/mobile PlayMode captures");
            }
            catch (Exception e) { report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e); }
            finally
            {
                File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                UnityEngine.Object.Destroy(stage); if(groundMaterial!=null)UnityEngine.Object.Destroy(groundMaterial);
                await SceneManager.UnloadSceneAsync(scene);foreach(var import in imports)import.Dispose();running=false;EditorApplication.isPlaying=false;
            }
        }

        static void Sample(Animation animation,string clip,float time)
        {
            animation.Stop();foreach(AnimationState state in animation) { state.enabled=false;state.weight=0; }
            AnimationState active=animation[clip];active.enabled=true;active.weight=1;active.wrapMode=WrapMode.ClampForever;active.time=time;active.speed=0f;
            animation.Sample();
        }

        static Bounds SkinBounds(SkinnedMeshRenderer[] skins)
        {
            // BakeMesh uses the global CPU weight limit even when the renderer
            // explicitly renders Bone4. Match the runtime renderer for this bake.
            SkinWeights before=QualitySettings.skinWeights;QualitySettings.skinWeights=SkinWeights.FourBones;
            try
            {
            bool first=true;Bounds result=default;
            foreach(var skin in skins)
            {
                var mesh=new Mesh();skin.BakeMesh(mesh);
                foreach(Vector3 v in mesh.vertices)
                {
                    Vector3 world=skin.transform.TransformPoint(v);Require(float.IsFinite(world.x+world.y+world.z),"Non-finite skin");
                    if(first) {result=new Bounds(world,Vector3.zero);first=false;} else result.Encapsulate(world);
                }
                UnityEngine.Object.Destroy(mesh);
            }
            return result;
            }
            finally {QualitySettings.skinWeights=before;}
        }

        static void Capture(Camera camera,Vector2Int size,string path)
        {
            RenderTexture previous=RenderTexture.active;var target=new RenderTexture(size.x,size.y,24);var image=new Texture2D(size.x,size.y,TextureFormat.RGB24,false);
            try { camera.targetTexture=target;camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,size.x,size.y),0,0);image.Apply();File.WriteAllBytes(path,image.EncodeToPNG()); }
            finally { camera.targetTexture=null;RenderTexture.active=previous;UnityEngine.Object.Destroy(target);UnityEngine.Object.Destroy(image); }
        }
    }
}
#endif
