#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GLTFast;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Real imported skins and the runtime enemy player, in Play Mode.</summary>
    [InitializeOnLoad]
    public static class RoaCreatureLocomotionProbe
    {
        const string Pending = "RoaCreatureLocomotionProbe.Pending";
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        static readonly Type EnemyType = typeof(RoaEnemies).GetNestedType("Enemy", BindingFlags.NonPublic);
        static readonly MethodInfo UpdateClip = typeof(RoaEnemies).GetMethod("UpdateClip", Private);
        static readonly MethodInfo PlayClip = typeof(RoaEnemies).GetMethod("PlayClip", BindingFlags.NonPublic | BindingFlags.Static);
        static readonly MethodInfo Emergence = typeof(RoaEnemies).GetMethod("UpdateEmergenceVisual", BindingFlags.NonPublic | BindingFlags.Static);
        static RoaCreatureLocomotionProbe()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Pending, false))
                { SessionState.SetBool(Pending, false); RunAsync(); }
            };
        }

        [MenuItem("Realm of Ashes/Checks/Creature locomotion speed in Play Mode")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play before the locomotion probe.");
            if (Application.isBatchMode) EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetBool(Pending, true); EditorApplication.isPlaying = true;
        }

        static void Require(bool pass, string message) { if (!pass) throw new InvalidOperationException(message); }
        static void Set(object enemy, string name, object value) => EnemyType.GetField(name).SetValue(enemy,value);
        static string Clip(object enemy) => (string)EnemyType.GetField("Clip").GetValue(enemy);
        static void Tick(RoaEnemies controller, object enemy, Vector3 velocity, bool moving = true)
        {
            Set(enemy,"PresentationVelocity",velocity); Set(enemy,"PresentationMoving",moving);
            UpdateClip.Invoke(controller,new[] {enemy});
        }

        static async void RunAsync()
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string output = Path.Combine(root,"unity-client/Library/CreatureLocomotionProbe"); Directory.CreateDirectory(output);
            var report = new JObject { ["status"]="RUNNING", ["startedUtc"]=DateTime.UtcNow.ToString("o"), ["mode"]="PlayMode, GLTFast Legacy and RoaEnemies.UpdateClip", ["models"]=new JArray() };
            File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
            var stage = new GameObject("Creature locomotion probe");
            var imports = new List<GltfImport>(); Material material = null; Texture2D grid = null;
            float beforeCapture = Time.captureDeltaTime;
            try
            {
                var controller = stage.AddComponent<RoaEnemies>(); controller.enabled=false;
                var cameraObject = new GameObject("Camera"); cameraObject.transform.SetParent(stage.transform,false);
                var camera = cameraObject.AddComponent<Camera>(); camera.orthographic=true;camera.nearClipPlane=.01f;camera.farClipPlane=80;
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.14f,.16f);camera.cullingMask=1<<29;
                var lightObject = new GameObject("Light"); lightObject.transform.SetParent(stage.transform,false);
                var light=lightObject.AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.6f;light.cullingMask=1<<29;
                light.transform.rotation=Quaternion.Euler(45,-30,0);
                var ground=GameObject.CreatePrimitive(PrimitiveType.Plane);ground.transform.SetParent(stage.transform,false);ground.layer=29;
                ground.transform.localScale=Vector3.one*10f;
                material=new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                grid=new Texture2D(16,16,TextureFormat.RGB24,false) {wrapMode=TextureWrapMode.Repeat,filterMode=FilterMode.Point};
                for(int x=0;x<16;x++)for(int y=0;y<16;y++)grid.SetPixel(x,y,(x<8)==(y<8)?new Color(.26f,.24f,.2f):new Color(.38f,.35f,.29f));
                grid.Apply();material.SetTexture("_BaseMap",grid);material.SetTextureScale("_BaseMap",new Vector2(50,50));
                ground.GetComponent<Renderer>().sharedMaterial=material;
                JObject metadata=JObject.Parse(File.ReadAllText(Path.Combine(root,"data/kromka/creature-locomotion.json")));
                JArray types=(JArray)JObject.Parse(File.ReadAllText(Path.Combine(root,"data/mutants.json")))["types"];
                foreach(string key in new[] {"enemyGhoul","enemySuperMutant","enemyAshWolf","enemyRadscorpion","enemyMutantAnt","enemyGecko","enemyFireGecko","kromkaRat"})
                {
                    string canonical=RoaEnemyModels.ResolveKey(key,null,null);
                    var old=RoaCreatureLocomotion.For(new JObject {["modelKey"]=key});
                    var current=RoaCreatureLocomotion.For(new JObject {["modelKey"]=canonical});
                    Require(old.WalkSpeed==current.WalkSpeed && old.RunSpeed==current.RunSpeed,"Legacy creature gait mismatch: "+key);
                }
                foreach(JObject type in types)
                {
                    string id=type["id"].ToString(), modelKey=type["modelKey"].ToString();
                    var snapshot=new JObject { ["creatureTypeId"]=id };
                    string url=RoaEnemyModels.Url(modelKey);
                    Require(url==metadata["species"][id]["model"].ToString(),id+": calibrated model differs from live URL");
                    var import=new GltfImport(deferAgent:new UninterruptedDeferAgent());imports.Add(import);
                    Require(await RoaEnemyModels.LoadAuthoredSkin(import,new Uri(Path.Combine(root,"public",url.TrimStart('/'))).AbsoluteUri,
                        new ImportSettings { AnimationMethod=AnimationMethod.Legacy }),id+": import failed");
                    var actor=new GameObject(id);actor.transform.SetParent(stage.transform,false);
                    var visual=new GameObject("Visual");visual.transform.SetParent(actor.transform,false);
                    Require(await import.InstantiateMainSceneAsync(visual.transform),id+": instantiate failed");
                    RoaEnemyModels.RestoreApprovedScale(modelKey,visual.transform);
                    foreach(Transform child in actor.GetComponentsInChildren<Transform>(true)) child.gameObject.layer=29;
                    var animation=actor.GetComponentInChildren<Animation>();Require(animation!=null,id+": no animation");
                    foreach(var skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.updateWhenOffscreen=true;
                    object enemy=Activator.CreateInstance(EnemyType,true);
                    Set(enemy,"Root",actor);Set(enemy,"VisualRoot",visual.transform);Set(enemy,"Animation",animation);Set(enemy,"Snapshot",snapshot);
                    var gait=RoaCreatureLocomotion.For(snapshot);
                    var row=new JObject { ["id"]=id,["model"]=url,["nativeScaleUnchanged"]=visual.transform.localScale==Vector3.one,["gaits"]=new JArray(),["speedCases"]=new JArray() };
                    string Normalize(string name)=>name.Replace(".","").Replace(":","").Replace("/","").Replace("[","").Replace("]","");
                    string[] footNames=metadata["species"][id]["feet"].Values<string>().ToArray();
                    var bones=visual.GetComponentsInChildren<Transform>(true);
                    Transform[] feet=footNames.Select(n=>bones.First(b=>Normalize(b.name)==n)).ToArray();
                    var bend = RoaCreatureLegBend.Bind(modelKey, visual.transform, animation);
                    if (id == "burned" || id == "lantern" || id == "rat") Require(bend != null, id + ": leg rig not found");
                    foreach(string name in new[] {"walk","run"})
                    {
                        var measured=Measure(animation,name,feet,bend,id);
                        float native=measured.Value<float>("speed");
                        Require(Mathf.Abs(native/gait.Speed(name)-1f)<.05f,id+"/"+name+": Unity support foot differs from GLB calibration");
                        measured["clip"]=name;((JArray)row["gaits"]).Add(measured);
                    }
                    foreach(float scale in new[] {.8f,1f,1.3f})
                    {
                        actor.transform.localScale=Vector3.one*scale;
                        foreach(float speed in new[] {gait.WalkSpeed*scale*.6f,gait.WalkSpeed*scale,gait.RunSpeed*scale,type["stats"]["speed"].Value<float>(),5f})
                        {
                            Set(enemy,"Clip",string.Empty);Tick(controller,enemy,Vector3.forward*speed);
                            string clip=Clip(enemy);var state=animation[clip];float tempo=state.speed;
                            Require(RoaCreatureLocomotion.IsGait(clip),id+": no gait at speed "+speed);
                            Require(state.wrapMode==WrapMode.Loop,id+": locomotion does not loop");
                            float independentlyMeasured=((JArray)row["gaits"]).OfType<JObject>().First(r=>r["clip"].ToString()==clip)["speed"].Value<float>();
                            Require(Mathf.Abs(tempo*independentlyMeasured*scale/speed-1f)<.05f,id+": stride does not match visible speed");
                            state.normalizedTime=.37f;
                            Tick(controller,enemy,Vector3.forward*speed*1.01f);
                            Require(Clip(enemy)==clip && Mathf.Abs(state.normalizedTime-.37f)<.001f,id+": speed update restarts cycle");
                            Require(Mathf.Abs(state.speed/tempo-1.01f)<.001f,id+": same-clip tempo did not update");
                            ((JArray)row["speedCases"]).Add(new JObject {["scale"]=scale,["metresPerSecond"]=speed,["clip"]=clip,["tempo"]=tempo});
                        }
                    }
                    actor.transform.localScale=Vector3.one*type["stats"]["scale"].Value<float>();
                    Set(enemy,"Clip",string.Empty);Tick(controller,enemy,Vector3.forward*gait.WalkSpeed);
                    // Explicit gait phases survive switching in both directions.
                    foreach(var pair in new[] {(from:"walk",to:"run"),(from:"run",to:"walk")})
                    {
                        Set(enemy,"Clip",pair.from);animation[pair.from].normalizedTime=2.37f;
                        float speed=pair.to=="run"?gait.RunSpeed*3f:gait.WalkSpeed*.3f;
                        Tick(controller,enemy,Vector3.forward*speed);
                        Require(Clip(enemy)==pair.to && Mathf.Abs(animation[pair.to].normalizedTime-RoaCreatureLocomotion.TransferPhase(gait,pair.from,pair.to,2.37f))<.001f,id+": gait phase jumped");
                    }
                    float boundary=Mathf.Sqrt(gait.WalkSpeed*gait.RunSpeed)*RoaCreatureLocomotion.NativeScale(actor.transform);
                    Set(enemy,"Clip","run");Tick(controller,enemy,Vector3.forward*boundary*.98f);Require(Clip(enemy)=="run",id+": run chatter");
                    Set(enemy,"Clip","walk");Tick(controller,enemy,Vector3.forward*boundary*1.02f);Require(Clip(enemy)=="walk",id+": walk chatter");
                    Tick(controller,enemy,Vector3.zero,false);Require(Clip(enemy)=="idle",id+": stopped actor keeps walking");
                    Require(animation["walk"].speed==0f && animation["run"].speed==0f,id+": outgoing stride moves during idle blend");
                    var frameCases=new JArray();
                    foreach(float dt in new[] {1f/120f,1f/60f,1f/30f,.2f})
                    {
                        Vector3 position=Vector3.zero,smoothing=Vector3.zero;
                        float speed=type["stats"]["speed"].Value<float>();
                        for(int frame=1;frame<=20;frame++)
                        {
                            float time=frame*dt;
                            var motion=RoaNetworkActorMotion.Step(position,Vector3.forward*speed*time,Vector3.forward*speed,true,0,dt,.12f,.22f,4f,ref smoothing);
                            Vector3 visible=RoaCreatureLocomotion.VisibleVelocity(position,motion.Position,motion.VisualVelocity,motion.Snapped,dt);
                            float expected=motion.Snapped?motion.VisualVelocity.z:(motion.Position.z-position.z)/dt;
                            Require(Mathf.Abs(visible.z-expected)<.001f,id+": low-FPS speed uses capped simulation dt");
                            Tick(controller,enemy,visible,visible.magnitude>=RoaNetworkActorMotion.PresentationMoveSpeed);
                            if(RoaCreatureLocomotion.IsGait(Clip(enemy)))
                                Require(Mathf.Abs(animation[Clip(enemy)].speed*gait.Speed(Clip(enemy))*RoaCreatureLocomotion.NativeScale(actor.transform)-visible.magnitude)<.001f,id+": network cadence mismatch");
                            position=motion.Position;
                        }
                        frameCases.Add(dt);
                    }
                    Vector3 snap=RoaCreatureLocomotion.VisibleVelocity(Vector3.zero,Vector3.forward*100f,Vector3.forward*2f,true,1f/60f);
                    Require(snap==Vector3.forward*2f,id+": teleport generated giant stride tempo");row["networkFrameSeconds"]=frameCases;
                    string attack=RoaCreatureAnimationCatalog.RequiredAttacks(id).FirstOrDefault();
                    string attackClip=attack==null?"attack":RoaCreatureAnimationCatalog.Resolve(snapshot,attack).Clip;
                    Set(enemy,"AttackClip",attackClip);Set(enemy,"ActionUntil",Time.time+1f);Set(enemy,"Clip",string.Empty);
                    PlayClip.Invoke(null,new object[] {enemy,attackClip,.8f,-1f});float attackSpeed=animation[attackClip].speed;
                    Tick(controller,enemy,Vector3.forward*5f);
                    Require(Clip(enemy)==attackClip && animation[attackClip].speed==attackSpeed,id+": locomotion retimed attack");
                    Set(enemy,"ReactionUntil",Time.time+1f);Tick(controller,enemy,Vector3.forward*5f);Require(Clip(enemy)=="hurt",id+": reaction lost priority");
                    Set(enemy,"Dead",true);Tick(controller,enemy,Vector3.forward*5f);Require(Clip(enemy)=="death" && animation["death"].wrapMode==WrapMode.ClampForever,id+": death lost priority");
                    Set(enemy,"Dead",false);Set(enemy,"ReactionUntil",0f);Set(enemy,"ActionUntil",0f);
                    snapshot["aiState"]="recover";Tick(controller,enemy,Vector3.forward*5f);Require(!RoaCreatureLocomotion.IsGait(Clip(enemy)),id+": recovery walks");snapshot.Remove("aiState");
                    // The emergence offset is visible travel even while the server root holds still.
                    snapshot["visualAction"]="emerge";snapshot["emergeFromX"]=2f;snapshot["emergeFromZ"]=0f;
                    Set(enemy,"EmergenceStartedAt",Time.time-.5f);Set(enemy,"HadEmergenceOffset",false);Set(enemy,"PresentationVelocity",Vector3.zero);
                    Emergence.Invoke(null,new[] {enemy});await Awaitable.NextFrameAsync();Set(enemy,"PresentationVelocity",Vector3.zero);Emergence.Invoke(null,new[] {enemy});
                    UpdateClip.Invoke(controller,new[] {enemy});Require(RoaCreatureLocomotion.IsGait(Clip(enemy)),id+": visible emergence slides in idle");
                    Set(enemy,"EmergenceStartedAt",Time.time-2f);Emergence.Invoke(null,new[] {enemy});Set(enemy,"PresentationVelocity",Vector3.zero);Emergence.Invoke(null,new[] {enemy});
                    UpdateClip.Invoke(controller,new[] {enemy});Require(Clip(enemy)=="idle",id+": completed emergence walks in place");
                    snapshot.Remove("visualAction");snapshot.Remove("emergeFromX");snapshot.Remove("emergeFromZ");visual.transform.localPosition=Vector3.zero;
                    var skins=actor.GetComponentsInChildren<SkinnedMeshRenderer>();
                    Time.captureDeltaTime=1f/60f;var captures=new JArray();
                    foreach(var display in new[] {(clip:"walk",speed:gait.WalkSpeed*RoaCreatureLocomotion.NativeScale(actor.transform)*.8f),
                        (clip:"run",speed:type["stats"]["speed"].Value<float>())})
                    {
                        Set(enemy,"Clip",string.Empty);actor.transform.position=Vector3.zero;
                        for(int frame=0;frame<=30;frame++)
                        {
                            Tick(controller,enemy,Vector3.forward*display.speed);
                            Require(Clip(enemy)==display.clip,id+": capture gait differs from speed");
                            actor.transform.position+=Vector3.forward*display.speed*Time.deltaTime;
                            await Awaitable.NextFrameAsync();
                            if(frame!=5 && frame!=16 && frame!=29) continue;
                            Bounds bounds=skins[0].bounds;foreach(var skin in skins) bounds.Encapsulate(skin.bounds);
                            camera.transform.position=bounds.center+new Vector3(4f,1.6f,2.8f);camera.transform.LookAt(bounds.center);
                            camera.orthographicSize=Mathf.Max(.3f,bounds.size.magnitude*.6f);
                            foreach(Vector2Int size in new[] {new Vector2Int(1280,720),new Vector2Int(844,390)})
                                Capture(camera,size,Path.Combine(output,id+"-"+display.clip+"-"+frame+"-"+size.x+"x"+size.y+".png"));
                            captures.Add(new JObject {["clip"]=display.clip,["frame"]=frame,["rootZ"]=actor.transform.position.z,["tempo"]=animation[display.clip].speed});
                        }
                    }
                    row["captureFrames"]=captures;
                    row["status"]="PASS";row["combatPriorities"]="PASS";row["emergence"]="PASS";
                    ((JArray)report["models"]).Add(row);File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                    UnityEngine.Object.Destroy(actor);await Awaitable.NextFrameAsync();import.Dispose();imports.Remove(import);
                }
                report["status"]="PASS";Debug.Log("[CREATURE LOCOMOTION] PASS: all 9 species, actual speeds/scales, phase, stop, combat, emergence, desktop/mobile");
            }
            catch(Exception e) {report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                Time.captureDeltaTime=beforeCapture;File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
                UnityEngine.Object.Destroy(stage);if(material!=null)UnityEngine.Object.Destroy(material);if(grid!=null)UnityEngine.Object.Destroy(grid);foreach(var import in imports)import.Dispose();
                EditorApplication.isPlaying=false;
                if(Application.isBatchMode) EditorApplication.Exit(report["status"].ToString()=="PASS"?0:1);
            }
        }

        static JObject Measure(Animation animation,string clip,Transform[] feet,RoaCreatureLegBend bend,string id)
        {
            animation.Stop();foreach(AnimationState s in animation) {s.enabled=false;s.weight=0f;}
            var state=animation[clip];state.enabled=true;state.weight=1f;state.speed=0f;state.wrapMode=WrapMode.ClampForever;
            const int N=600;var poses=new Vector3[N+1][];
            float minBefore = 0, minAfter = 0, maxDrift = 0;
            bool rat = id == "rat";
            var legs = feet.Where(f => id == "burned" || f.name.StartsWith(rat ? "Back" : "Front")).ToArray();
            float Clearance(Transform foot)
            {
                if (rat) return bend.transform.InverseTransformPoint(foot.TransformPoint(0f, .102f, .006f)).y;
                Transform knee = foot.parent, hip = knee.parent;
                Vector3 side = Vector3.ProjectOnPlane(knee.position - hip.position, foot.position - hip.position);
                return Vector3.Dot(side, bend.transform.forward) * (id == "burned" ? 1f : -1f);
            }
            for(int i=0;i<=N;i++)
            {
                state.time=state.length*i/N;animation.Sample();
                if (bend != null && (!rat || clip == "run"))
                {
                    Require(legs.Length == 2, id + ": expected two corrected legs");
                    foreach (var foot in legs) minBefore = Mathf.Min(minBefore, Clearance(foot));
                    Vector3 a = legs[0].position, b = legs[1].position;
                    bend.Apply();
                    maxDrift = Mathf.Max(maxDrift, Vector3.Distance(a, legs[0].position), Vector3.Distance(b, legs[1].position));
                    foreach (var foot in legs) minAfter = Mathf.Min(minAfter, Clearance(foot));
                }
                poses[i]=feet.Select(f=>f.position).ToArray();
            }
            if (bend != null && (!rat || clip == "run"))
            {
                Debug.Log($"[LEG BEND] {id}/{clip}: min {minBefore:F5} -> {minAfter:F5} m, foot drift {maxDrift:F6} m");
                Require(minAfter >= -.001f && maxDrift < .001f, id + "/" + clip + ": invalid joint or foot contact");
            }
            var speeds=new List<float>();float gap=0;
            for(int foot=0;foot<feet.Length;foot++)
            {
                float floor=poses.Min(p=>p[foot].y),lift=poses.Max(p=>p[foot].y)-floor,threshold=floor+Mathf.Max(.003f,lift*.16f);
                gap=Mathf.Max(gap,Vector3.Distance(poses[0][foot],poses[N][foot]));
                for(int i=1;i<=N;i++) if(poses[i-1][foot].y<=threshold && poses[i][foot].y<=threshold)
                {float v=-(poses[i][foot].z-poses[i-1][foot].z)/(state.length/N);if(v>.00001f)speeds.Add(v);}
            }
            Require(speeds.Count>N/5,clip+": no stance samples");speeds.Sort();Require(gap<.006f,clip+": discontinuous loop");
            state.enabled=false;state.weight=0f;
            return new JObject {["speed"]=speeds[speeds.Count/2],["loopGapMetres"]=gap,["supportSamples"]=speeds.Count};
        }

        static void Capture(Camera camera,Vector2Int size,string path)
        {
            RenderTexture previous=RenderTexture.active;var target=new RenderTexture(size.x,size.y,24);var image=new Texture2D(size.x,size.y,TextureFormat.RGB24,false);
            try {camera.targetTexture=target;camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,size.x,size.y),0,0);image.Apply();File.WriteAllBytes(path,image.EncodeToPNG());}
            finally {camera.targetTexture=null;RenderTexture.active=previous;UnityEngine.Object.Destroy(target);UnityEngine.Object.Destroy(image);}
        }
    }
}
#endif
