#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Deterministic ownership/opacity regression, not a workload/performance fixture.
    // Actual natural first-update timing remains the configured transition probe.
    public static class RoaDeferredRoofMaterialsProbe
    {
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static object Read(object o,string name) => o.GetType().GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).GetValue(o);
        static void Put(object o,string name,object value) => o.GetType().GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).SetValue(o,value);
        static void Need(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        static void Call(object o,string method,params object[] args) => o.GetType().GetMethod(method,Private).Invoke(o,args);
        static string Output => Environment.GetEnvironmentVariable("ROA_DEFERRED_ROOF_OUTPUT") ?? Path.GetFullPath(Path.Combine(Application.dataPath,"../Logs/CisternPrewarm/deferred-roof-proof"));
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Edit batch only");
            for(int i=0;i<SceneManager.sceneCount;i++) Need(!SceneManager.GetSceneAt(i).isDirty,"Do not discard user edits");
            var setup=EditorSceneManager.GetSceneManagerSetup();
            var owned=new List<Object>(); var results=new JArray(); Exception failure=null;
            RoaWetSurfaces wet=null; RoaRoofCutaway cutaway=null; string cleanupError=null;
            try
            {
                Directory.CreateDirectory(Output);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                Shader lit=Shader.Find("Universal Render Pipeline/Lit"); Need(lit!=null,"Missing URP Lit");
                var source=new Material(lit){name="DeferredRoofProbe shared original"};owned.Add(source);
                source.SetColor("_BaseColor",new Color(.65f,.55f,.38f,1));source.SetFloat("_Smoothness",.35f);
                string drySource=EditorJsonUtility.ToJson(source);
                var root=new GameObject("Representative two-part enclosure");
                var renderers=new List<Renderer>();
                for(int i=0;i<2;i++)
                {
                    var slab=GameObject.CreatePrimitive(PrimitiveType.Cube);slab.name="Ceiling "+i;slab.transform.SetParent(root.transform);
                    slab.transform.position=new Vector3(i==0?-1:1,2.7f,0);slab.transform.localScale=new Vector3(2,.25f,4);
                    if(i==0)
                    {
                        // A null slot must not repeat the last nonempty submesh over the faded roof.
                        var filter=slab.GetComponent<MeshFilter>();var mesh=Object.Instantiate(filter.sharedMesh);
                        mesh.name="Ceiling null-slot fixture (empty submesh 1)";owned.Add(mesh);
                        mesh.subMeshCount=2;mesh.SetIndices(Array.Empty<int>(),MeshTopology.Triangles,1,false);
                        filter.sharedMesh=mesh;
                        Need(mesh.GetIndexCount(0)>0 && mesh.GetIndexCount(1)==0,"Null slot fixture has visible geometry");
                    }
                    var renderer=slab.GetComponent<Renderer>();renderer.sharedMaterials=i==0?new[]{source,null}:new[]{source};renderers.Add(renderer);
                }
                var untouched=GameObject.CreatePrimitive(PrimitiveType.Cube);untouched.name="Never-faded roof";untouched.transform.position=new Vector3(20,3,0);
                var untouchedRenderer=untouched.GetComponent<Renderer>();untouchedRenderer.sharedMaterial=source;
                var player=GameObject.CreatePrimitive(PrimitiveType.Capsule);player.name="Player silhouette";player.transform.position=Vector3.up;
                var playerMaterial=new Material(lit);owned.Add(playerMaterial);playerMaterial.SetColor("_BaseColor",Color.red);player.GetComponent<Renderer>().sharedMaterial=playerMaterial;
                var floor=GameObject.CreatePrimitive(PrimitiveType.Plane);floor.name="Supporting ground";floor.transform.localScale=Vector3.one;
                var floorMaterial=new Material(lit);owned.Add(floorMaterial);floorMaterial.SetColor("_BaseColor",new Color(.25f,.3f,.28f));floor.GetComponent<Renderer>().sharedMaterial=floorMaterial;
                var camera=new GameObject("Actual fixture view").AddComponent<Camera>();camera.transform.position=new Vector3(7,9,-9);camera.transform.LookAt(Vector3.up);camera.fieldOfView=52;camera.nearClipPlane=.1f;camera.farClipPlane=100;
                var sun=new GameObject("Fixture sunlight").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=2;sun.transform.rotation=Quaternion.Euler(50,-30,0);
                var host=new GameObject("DeferredRoofOwner");cutaway=host.AddComponent<RoaRoofCutaway>();wet=host.AddComponent<RoaWetSurfaces>();
                wet.SetLocalWorldActive(true);
                for(int cycle=0;cycle<2;cycle++)
                {
                    wet.RestoreAll();wet.SetWetness(cycle);
                    // Register only owned fixture material, never scan/mutate other scenes/assets.
                    Call(wet,"Register",source);wet.ApplyNow();
                    string originalBefore=EditorJsonUtility.ToJson(source);
                    Call(cutaway,"AddRoof","enclosure",root,renderers,null);
                    Call(cutaway,"AddRoof","untouched",untouched,new List<Renderer>{untouchedRenderer},null);
                    var groups=(IList)Read(cutaway,"_roofs");object group=groups[0],unseen=groups[1];
                    Need((bool)Read(group,"MaterialsPrepared")==false && ((IList)Read(group,"Materials")).Count==0,"Build eagerly allocated owned materials");
                    Need(renderers[0].sharedMaterials[0]==source && renderers[0].sharedMaterials[1]==null,"Registration changed source slots");
                    Capture(camera,"cycle"+cycle+"-opaque");
                    Put(group,"Faded",true);Call(cutaway,"UpdateOpacity",.3f);
                    var materialStates=(IList)Read(group,"Materials"); Need((bool)Read(group,"MaterialsPrepared") && materialStates.Count==2,"First fade did not prepare entire enclosure exactly once");
                    var created=materialStates.Cast<object>().SelectMany(s=>new[]{(Material)Read(s,"Material"),(Material)Read(s,"CutawayFallback")}).ToArray();
                    Need(created.All(m=>m!=null && m!=source) && created.Distinct().Count()==4,"Material ownership alias or missing fallback");
                    foreach(Material m in created.Where(m=>m.name.EndsWith("(roof cutaway)")))
                    {
                        Need(wet.TryGetDry(m,out Color capturedDry,out float capturedSmoothness)
                            && capturedDry==new Color(.65f,.55f,.38f,1) && capturedSmoothness==.35f,
                            "Owned copy was not registered with exact dry baseline");
                        Need(m.GetColor("_BaseColor")==source.GetColor("_BaseColor")
                            && m.GetFloat("_Smoothness")==source.GetFloat("_Smoothness"),
                            "Owned opaque copy did not immediately inherit currently applied wetness");
                    }
                    Need(renderers.All(r=>r.sharedMaterial!=source && r.shadowCastingMode==ShadowCastingMode.Off),"Enclosure did not switch all renderers");
                    Need(renderers.All(r=>r.GetComponent<Collider>().enabled),"Cutaway disabled collision");
                    Need(EditorJsonUtility.ToJson(source)==originalBefore,"Cutaway modified shared source material");
                    Capture(camera,"cycle"+cycle+"-faded");
                    Put(group,"Faded",false);Call(cutaway,"UpdateOpacity",.4f);
                    foreach(Renderer renderer in renderers)
                    {
                        Need(renderer.sharedMaterial!=source && renderer.sharedMaterial.renderQueue<2600 && renderer.shadowCastingMode==ShadowCastingMode.On,"Opaque owned pass was not restored");
                        Need(renderer.sharedMaterial.GetColor("_BaseColor")==source.GetColor("_BaseColor")
                            && renderer.sharedMaterial.GetFloat("_Smoothness")==source.GetFloat("_Smoothness"),
                            "Quick reverse became dry before natural wet rescan");
                    }
                    // No manual Register/ApplyNow: this is the previously missing quick-reverse contract.
                    Need(wet.TryGetDry(renderers[0].sharedMaterial,out Color restoredDry,out _) && restoredDry==new Color(.65f,.55f,.38f,1),"Opaque copy accumulated wet darkening");
                    Put(group,"Faded",true);Call(cutaway,"UpdateOpacity",.3f);
                    Need(materialStates.Count==2 && materialStates.Cast<object>().SelectMany(state=>new[]{(Material)Read(state,"Material"),(Material)Read(state,"CutawayFallback")}).SequenceEqual(created),"Repeated fade reallocated/lost materials");
                    Call(cutaway,"OnDisable");Need(cutaway.FadedCount==0 && (float)Read(group,"Opacity")==1f,"Disable did not restore opacity");
                    Need(!(bool)Read(unseen,"MaterialsPrepared") && ((IList)Read(unseen,"Materials")).Count==0,"Untouched roof allocated during disable");
                    cutaway.Clear();cutaway.Clear();
                    Need(created.All(m=>m==null),"Clear leaked owned native materials");
                    Need(renderers.All(r=>r.sharedMaterial==source) && renderers[0].sharedMaterials[1]==null && untouchedRenderer.sharedMaterial==source,"Clear failed exact original slots");
                    Need(EditorJsonUtility.ToJson(source)==originalBefore,"Clear modified shared source");
                    wet.RestoreAll();Need(EditorJsonUtility.ToJson(source)==drySource,"Wet restore lost original dry material");
                    results.Add(new JObject{["cycle"]=cycle,["wetness"]=cycle,["status"]="PASS",["ownedCopies"]=2,["fallbacks"]=2,["untouchedCopies"]=0,["clearDestroyedAll"]=true});
                }
                // A renderer can be pooled/destroyed between registration and first fade.
                var doomed=GameObject.CreatePrimitive(PrimitiveType.Cube);var doomedRenderer=doomed.GetComponent<Renderer>();doomedRenderer.sharedMaterial=source;
                Call(cutaway,"AddRoof","destroyed-member",root,new List<Renderer>{renderers[0],doomedRenderer},null);
                Object.DestroyImmediate(doomed);
                object survivorGroup=((IList)Read(cutaway,"_roofs"))[0];Put(survivorGroup,"Faded",true);Call(cutaway,"UpdateOpacity",.3f);
                var survivorStates=(IList)Read(survivorGroup,"Materials");Need(survivorStates.Count==1,"Destroyed renderer created owned materials");
                var survivorOwned=survivorStates.Cast<object>().SelectMany(state=>new[]{(Material)Read(state,"Material"),(Material)Read(state,"CutawayFallback")}).ToArray();
                Object.DestroyImmediate(renderers[0]);cutaway.Clear();cutaway.Clear();
                Need(survivorOwned.All(m=>m==null),"Destroyed renderer leaked owned material pair");
                results.Add(new JObject{["case"]="destroyed renderer before first fade and before clear",["status"]="PASS"});
            }
            catch(Exception e){failure=e;}
            finally
            {
                try
                {
                    if(cutaway!=null)cutaway.Clear();if(wet!=null)wet.RestoreAll();
                    foreach(Object o in owned)if(o!=null)Object.DestroyImmediate(o);
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                    if(setup.Length>0 && setup.All(item=>!string.IsNullOrEmpty(item.path)
                        && AssetDatabase.LoadAssetAtPath<SceneAsset>(item.path)!=null))
                        EditorSceneManager.RestoreSceneManagerSetup(setup);
                }
                catch(Exception error) { failure ??= error; cleanupError=error.ToString(); }
                Directory.CreateDirectory(Output);
                File.WriteAllText(Path.Combine(Output,"report.json"),new JObject{["status"]=failure==null?"PASS":"FAIL",["error"]=failure?.ToString(),["cleanupError"]=cleanupError,["cycles"]=results,["scope"]="Deterministic native material ownership/opacity regression with a lit two-part enclosure; private state setup is not a real gameplay transition or timing sample. Natural configured transition probe remains separate."}.ToString());
            }
            if(failure!=null)throw failure;
        }
        static void Capture(Camera camera,string name)
        {
            var pipeline=GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            Need(pipeline!=null && pipeline.renderScale==1f,"Fixture capture requires 100% render scale");
            bool previousAsyncCompilation=ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation=false;
                // Fixture-only visual readiness, outside all timing measurements; no extra rendered frames.
                var materials=camera.gameObject.scene.GetRootGameObjects()
                    .SelectMany(root=>root.GetComponentsInChildren<Renderer>())
                    .SelectMany(renderer=>renderer.sharedMaterials).Where(material=>material!=null).Distinct();
                foreach(Material material in materials)
                    for(int pass=0;pass<material.passCount;pass++)
                    {
                        ShaderUtil.CompilePass(material,pass,true);
                        Need(ShaderUtil.IsPassCompiled(material,pass),"Fixture shader pass is not ready: "+material.name+" / "+pass);
                    }
            foreach(bool mobile in new[]{false,true})
            {
                int w=mobile?1280:1920,h=mobile?720:1080;
                var target=new RenderTexture(w,h,24);var image=new Texture2D(w,h,TextureFormat.RGB24,false);
                var previous=RenderTexture.active;var previousTarget=camera.targetTexture;float aspect=camera.aspect;
                try
                {
                    Need(target.Create(),"Capture target failed");camera.targetTexture=target;camera.aspect=w/(float)h;
                    RenderPipeline.SubmitRenderRequest(camera,new RenderPipeline.StandardRequest{destination=target});
                    RenderTexture.active=target;image.ReadPixels(new Rect(0,0,w,h),0,0);image.Apply();
                    File.WriteAllBytes(Path.Combine(Output,name+(mobile?"-mobile.png":"-desktop.png")),image.EncodeToPNG());
                }
                finally{camera.targetTexture=previousTarget;camera.aspect=aspect;RenderTexture.active=previous;target.Release();Object.DestroyImmediate(target);Object.DestroyImmediate(image);}
            }
            }
            finally { ShaderUtil.allowAsyncCompilation=previousAsyncCompilation; }
        }
    }
}
#endif
