#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Imported resources, gameplay placement, blockers and live GPU views.</summary>
    [InitializeOnLoad]
    public static class RoaLairIntegrationProbe
    {
        const string Pending="RoaLairIntegrationProbe.Pending";
        static bool running;
        static RoaLairIntegrationProbe(){EditorApplication.playModeStateChanged+=state=>{if(state==PlayModeStateChange.EnteredPlayMode&&SessionState.GetBool(Pending,false)){SessionState.SetBool(Pending,false);RunAsync();}};}
        [MenuItem("Realm of Ashes/Checks/Imported lairs in Play Mode")]
        public static void Run()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode||running)throw new InvalidOperationException("Use an idle editor");
            // This editor process is owned by the batch audit; no user scene is saved.
            if(Application.isBatchMode)EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Pending,true);EditorApplication.isPlaying=true;
        }
        static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static async void RunAsync()
        {
            running=true;
            string output=Path.GetFullPath("Library/LairIntegrationProbe");Directory.CreateDirectory(output);
            string selection=Path.GetFullPath("Library/lair-integration-selection.json");
            string[] chosen=File.Exists(selection)?JArray.Parse(File.ReadAllText(selection)).Values<string>().ToArray():null;
            JObject previous=File.Exists(Path.Combine(output,"report.json"))?JObject.Parse(File.ReadAllText(Path.Combine(output,"report.json"))):null;
            var report=new JObject{["status"]="RUNNING",["mode"]="Unity Play Mode, imported Resources and runtime RoaZoneLairDressing",["lairs"]=new JArray()};
            if(chosen!=null&&previous?["status"]?.ToString()=="PASS")
                foreach(JObject old in previous["lairs"])
                    if(!chosen.Contains(old["id"].Value<string>())&&((JArray)RoaLairModels.Source["lairs"]).OfType<JObject>().Any(s=>s["id"]?.ToString()==old["id"]?.ToString()&&s["sha256"]?.ToString()==old["sha256"]?.ToString()))((JArray)report["lairs"]).Add(old.DeepClone());
            File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());
            Scene scene=SceneManager.CreateScene("LairIntegrationAudit");
            var stage=new GameObject("LairIntegrationAudit");SceneManager.MoveGameObjectToScene(stage,scene);
            Material material=null;
            try
            {
                var cameraObject=new GameObject("Audit camera");cameraObject.transform.SetParent(stage.transform,false);
                var camera=cameraObject.AddComponent<Camera>();camera.orthographic=true;camera.nearClipPlane=.02f;camera.farClipPlane=200;
                camera.cullingMask=1<<29;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.19f,.21f,.20f);
                foreach(var direction in new[]{new Vector3(-3,5,4),new Vector3(4,3,-2)})
                {
                    var lightObject=new GameObject("Audit light");lightObject.transform.SetParent(stage.transform,false);
                    var light=lightObject.AddComponent<Light>();light.type=LightType.Directional;light.intensity=direction.x<0?1.35f:.55f;light.cullingMask=1<<29;
                    light.transform.position=direction;light.transform.LookAt(Vector3.zero);
                }
                var ground=new GameObject("Audit terrain");ground.transform.SetParent(stage.transform,false);ground.layer=29;
                var mesh=new Mesh{name="Audit ground"};const int n=100;var v=new Vector3[(n+1)*(n+1)];var indices=new int[n*n*6];
                for(int z=0;z<=n;z++)for(int x=0;x<=n;x++)v[x+z*(n+1)]=new Vector3((x-n/2f)*.6f,0,(z-n/2f)*.6f);
                int at=0;for(int z=0;z<n;z++)for(int x=0;x<n;x++){int a=x+z*(n+1),b=a+1,c=a+n+1,d=c+1;foreach(int index in new[]{a,c,b,b,c,d})indices[at++]=index;}
                mesh.vertices=v;mesh.triangles=indices;mesh.RecalculateNormals();mesh.RecalculateBounds();ground.AddComponent<MeshFilter>().sharedMesh=mesh;
                material=new Material(Shader.Find("Universal Render Pipeline/Lit"));material.SetColor("_BaseColor",new Color(.28f,.26f,.21f));ground.AddComponent<MeshRenderer>().sharedMaterial=material;
                var cuts=ground.AddComponent<RoaLairGroundCut>();
                var ui=new GameObject("Cow icon review");ui.transform.SetParent(stage.transform,false);ui.layer=29;
                var canvas=ui.AddComponent<Canvas>();canvas.renderMode=RenderMode.ScreenSpaceCamera;canvas.worldCamera=camera;canvas.planeDistance=1;
                var iconObject=new GameObject("Published map icon",typeof(RectTransform),typeof(Image));iconObject.transform.SetParent(ui.transform,false);iconObject.layer=29;
                var rect=iconObject.GetComponent<RectTransform>();rect.anchorMin=rect.anchorMax=new Vector2(1,1);rect.pivot=Vector2.one;rect.anchoredPosition=new Vector2(-24,-24);rect.sizeDelta=new Vector2(60,60);
                var image=iconObject.GetComponent<Image>();image.sprite=RoaLairIconCatalog.Sprite("lantern_herd");image.preserveAspect=true;
                Require(image.sprite!=null&&image.sprite.texture.width>64,"Cow icon is missing");
                foreach(JObject spec in RoaLairModels.Source["lairs"])
                {
                    string id=spec["id"].Value<string>(),species=spec["speciesId"].Value<string>(),site="integration_"+id;
                    if(chosen!=null&&!chosen.Contains(id))continue;
                    var host=new GameObject("Lair "+id);host.transform.SetParent(stage.transform,false);
                    var definition=new JObject{["id"]="probe",["map"]=new JObject{["width"]=320,["depth"]=320},["grid"]=new JObject{["step"]=2},["zone"]=new JObject{["lairs"]=new JArray(new JObject{["id"]=site,["speciesId"]=species,["tx"]=80,["tz"]=80})}}.ToObject<LocationDefinition>();
                    Require(RoaZoneLairDressing.Build(definition,host.transform)==1,"Lair did not build: "+id);
                    var state=host.GetComponentInChildren<RoaLairModelState>();Require(state!=null,"Legacy dressing used: "+id);
                    Transform pose=state.transform;pose.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                    var model=pose.Find("NativeLair_"+id);Require(model!=null&&model.localScale==Vector3.one,"Missing native-size instance: "+id);
                    Require(host.GetComponentsInChildren<RoaLairCreatureRemains>().Length==0,"Old lair remains overlaid: "+id);
                    Renderer[] renderers=model.GetComponentsInChildren<Renderer>();Require(renderers.Length>0,"Invisible lair: "+id);
                    Bounds bounds=renderers[0].bounds;foreach(var r in renderers.Skip(1))bounds.Encapsulate(r.bounds);
                    Vector3 expected=new Vector3(spec["bounds"]["max"][0].Value<float>()-spec["bounds"]["min"][0].Value<float>(),spec["bounds"]["max"][1].Value<float>()-spec["bounds"]["min"][1].Value<float>(),spec["bounds"]["max"][2].Value<float>()-spec["bounds"]["min"][2].Value<float>());
                    Require((bounds.size-expected).magnitude<.03f,"Import dimensions changed: "+id+" "+bounds.size+" vs "+expected);
                    var blockers=host.GetComponentsInChildren<BoxCollider>();Require(blockers.Length==((JArray)spec["collisionParts"]).Count,"Blocker count mismatch: "+id);
                    foreach(float yaw in new[]{0f,90f,180f,270f})
                    {
                        pose.rotation=Quaternion.Euler(0,yaw,0);
                        for(int i=0;i<blockers.Length;i++)
                        {
                            JObject part=(JObject)spec["collisionParts"][i];Vector3 local=new Vector3(part["x"].Value<float>(),part["height"].Value<float>()/2,part["z"].Value<float>());
                            Require(Vector3.Distance(blockers[i].transform.position,pose.TransformPoint(local))<.002f,"Rotated blocker mismatch: "+id);
                        }
                    }
                    pose.rotation=Quaternion.identity;
                    if(spec["terrainCut"] is JObject cut){cuts.Add(site,pose,cut);Require(cuts.RemovedTriangles>0,"Pond is hidden by uncut terrain");}
                    RoaLairModelState.ApplySites(new JArray(new JObject{["id"]=site,["active"]=false}));Require(!state.Active,"Cleared state ignored: "+id);
                    RoaLairModelState.ApplySites(new JArray(new JObject{["id"]=site,["active"]=true}));Require(state.Active,"Respawn state ignored: "+id);
                    float waterSpread=0;
                    if(id=="mourner")
                    {
                        var water=model.GetComponentsInChildren<MeshFilter>().Single(f=>f.name=="Pond_Water_Independent");
                        float[] heights=water.sharedMesh.vertices.Select(p=>water.transform.TransformPoint(p).y).ToArray();waterSpread=heights.Max()-heights.Min();Require(waterSpread<.0001f,"Pond water tilted");
                    }
                    foreach(Transform child in host.GetComponentsInChildren<Transform>(true))child.gameObject.layer=29;
                    camera.transform.position=bounds.center+new Vector3(1,1.1f,1.3f).normalized*65;camera.transform.LookAt(bounds.center);
                    foreach(var size in new[]{new Vector2Int(1280,720),new Vector2Int(896,414)})
                    {
                        camera.aspect=(float)size.x/size.y;camera.orthographicSize=Mathf.Max(bounds.size.y,bounds.size.x+ bounds.size.z)*.44f;
                        await Awaitable.NextFrameAsync();Capture(camera,size,Path.Combine(output,id+"-"+size.x+"x"+size.y+".png"));
                    }
                    ((JArray)report["lairs"]).Add(new JObject{["id"]=id,["sha256"]=spec["sha256"],["status"]="PASS",["dimensions"]=new JArray(bounds.size.x,bounds.size.y,bounds.size.z),["blockers"]=blockers.Length,["waterSpread"]=waterSpread,["clearedAndRespawn"]=true});
                    cuts.Remove(site);UnityEngine.Object.Destroy(host);await Awaitable.NextFrameAsync();
                }
                report["status"]="PASS";Debug.Log("[LAIR INTEGRATION] PASS: "+(chosen==null?"seven imported lairs":string.Join(",",chosen))+", four orientations, pond opening, active/cleared and desktop/mobile");
                UnityEngine.Object.Destroy(mesh);
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                File.WriteAllText(Path.Combine(output,"report.json"),report.ToString());UnityEngine.Object.Destroy(stage);if(material!=null)UnityEngine.Object.Destroy(material);
                await SceneManager.UnloadSceneAsync(scene);running=false;EditorApplication.isPlaying=false;
            }
        }
        static void Capture(Camera camera,Vector2Int size,string file)
        {
            var target=new RenderTexture(size.x,size.y,24);var pixels=new Texture2D(size.x,size.y,TextureFormat.RGB24,false);var previous=RenderTexture.active;
            try{camera.targetTexture=target;camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,size.x,size.y),0,0);pixels.Apply();File.WriteAllBytes(file,pixels.EncodeToPNG());}
            finally{camera.targetTexture=null;RenderTexture.active=previous;UnityEngine.Object.Destroy(target);UnityEngine.Object.Destroy(pixels);}
        }
    }
}
#endif
