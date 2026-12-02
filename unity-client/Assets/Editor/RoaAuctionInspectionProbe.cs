#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaAuctionInspectionProbe
    {
        const string Key="Roa.AuctionInspectionProbe",Output="D:/FOnline-work-runtime/auction-review";
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static RoaAuctionInspectionProbe(){if(AssetDatabase.IsAssetImportWorkerProcess())return;EditorApplication.playModeStateChanged+=Changed;}
        static object Get(object o,string field)=>o.GetType().GetField(field,Private).GetValue(o);
        static void Set(object o,string field,object value)=>o.GetType().GetField(field,Private).SetValue(o,value);
        static object Call(object o,string method,params object[] args)=>o.GetType().GetMethod(method,Private).Invoke(o,args);
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        [MenuItem("Realm of Ashes/Probe/Auction icons and rotating item cards")]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Save user scene changes first");
            string old=Environment.GetEnvironmentVariable("ROA_ITEM_BAKE_IDS");
            try{var missing=new[]{"radioprotector","sorbent","strongAntirad"}.Where(id=>!File.Exists("Assets/Resources/RealmUi/items/item_"+id+".png")).ToArray();if(missing.Length>0){Environment.SetEnvironmentVariable("ROA_ITEM_BAKE_IDS",string.Join(",",missing));RoaItemRenderBaker.RunSelected();}}finally{Environment.SetEnvironmentVariable("ROA_ITEM_BAKE_IDS",old);}
            SessionState.SetString(Key+".scene",UnityEngine.SceneManagement.SceneManager.GetActiveScene().path);SessionState.SetBool(Key,true);SessionState.SetInt(Key+".code",1);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorApplication.isPlaying=true;
        }
        static void Changed(PlayModeStateChange state)
        {
            if(!SessionState.GetBool(Key,false))return;
            if(state==PlayModeStateChange.EnteredPlayMode)RunRuntime();
            if(state==PlayModeStateChange.EnteredEditMode){SessionState.SetBool(Key,false);EditorApplication.delayCall+=()=>{string path=SessionState.GetString(Key+".scene","");if(!string.IsNullOrEmpty(path))EditorSceneManager.OpenScene(path);if(Application.isBatchMode)EditorApplication.Exit(SessionState.GetInt(Key+".code",1));};}
        }
        static async Task Wait(Func<bool> ready,string reason,float seconds=60){float stop=Time.realtimeSinceStartup+seconds;while(!ready()){if(Time.realtimeSinceStartup>stop)throw new TimeoutException(reason);await Task.Yield();}}
        static async void RunRuntime()
        {
            GameObject host=null;var report=new JObject{["status"]="STARTING"};File.WriteAllText(Output+"/unity.json",report.ToString());
            string origin=RoaGameBootstrap.ActiveBaseUrl;
            try
            {
                var catalogue=JObject.Parse(File.ReadAllText(Output+"/item-catalogue.json"));Need(RoaItemData.ApplyCatalog(catalogue,out string error),error);
                typeof(RoaGameBootstrap).GetProperty("ActiveBaseUrl").SetValue(null,new Uri(Path.GetFullPath(Path.Combine(Application.dataPath,"../../public"))).AbsoluteUri);
                host=new GameObject("Auction item inspection runtime probe");var es=new GameObject("AuctionProbeEventSystem",typeof(EventSystem),typeof(StandaloneInputModule));es.transform.SetParent(host.transform,false);
                var market=JObject.Parse(File.ReadAllText(Output+"/live-state-sluiceCity.json"));
                var screen=host.AddComponent<RoaAuctionCanvas>();screen.enabled=false;Call(screen,"EnsureBuilt");Set(screen,"_state",market);Set(screen,"_snapshotAt",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                ((GameObject)Get(screen,"_root")).SetActive(true);Call(screen,"Rebuild");
                var hidden=new GameObject("Catalogue coverage",typeof(RectTransform)).GetComponent<RectTransform>();hidden.SetParent(host.transform,false);hidden.gameObject.SetActive(false);
                int icons=0,models=0;var visualKeys=new System.Collections.Generic.HashSet<string>();var failures=new JArray();
                bool captureOnly=Environment.GetEnvironmentVariable("ROA_AUCTION_CAPTURE_ONLY")=="1";
                if(captureOnly){var accepted=JObject.Parse(File.ReadAllText(Output+"/accepted-coverage.json"));Need(accepted.Value<string>("status")=="PASS","Prior catalogue/model coverage is not accepted");icons=accepted.Value<int>("icons");models=accepted.Value<int>("uniqueModels");report["icons"]=icons;report["uniqueModels"]=models;report["coverageReused"]=true;}
                foreach(JObject row in captureOnly?new JArray():(JArray)market["items"])
                {
                    string id=row.Value<string>("itemId");var tile=(GameObject)Call(screen,"AddItemTile",hidden,id,0f,0f,47f,null);
                    Need(tile.GetComponent<Button>()!=null&&tile.transform.Find("ItemIcon").GetComponent<Image>().sprite!=null,"Missing actual auction icon: "+id);icons++;
                    if(string.IsNullOrWhiteSpace(RoaItemData.Description(id))&&string.IsNullOrWhiteSpace(RoaItemInfo.Desc(id)))failures.Add(new JObject{["id"]=id,["error"]="Missing description"});
                    string key=RoaItemData.VisualId(id);if(string.IsNullOrEmpty(key))key=id;
                    var prefab=RoaApocalypseModels.Weapon(id)??RoaApocalypseModels.Vehicle(id)??RoaApocalypseModels.Item(id);if(prefab!=null)key="prefab:"+prefab.GetEntityId();
                    if(visualKeys.Add(key))
                    {
                        GameObject instance=null;try{instance=await RoaGroundItems.InstantiateInspectionModel(RoaGameBootstrap.ActiveBaseUrl,id,host.transform);Need(instance!=null&&instance.GetComponentsInChildren<Renderer>(true).Any(r=>r.enabled),"No model: "+id);if(prefab!=null)Need(instance.transform.localScale==prefab.transform.localScale,"Authored scale altered: "+id);models++;}
                        catch(Exception e){failures.Add(new JObject{["id"]=id,["error"]=e.Message});}
                        finally{if(instance!=null)Object.DestroyImmediate(instance);}
                    }
                    Object.DestroyImmediate(tile);
                    report["icons"]=icons;report["uniqueModels"]=models;report["modelFailures"]=failures;File.WriteAllText(Output+"/unity.json",report.ToString());
                }
                Need(failures.Count==0,"Missing catalogue models: "+failures.ToString());
                Object.DestroyImmediate(hidden.gameObject);
                var photos=new JArray();report["photos"]=photos;
                foreach(bool mobile in new[]{false,true})
                {
                    await Capture(host,"auction-list"+(mobile?"-mobile":"-desktop"),mobile);
                    foreach(string id in new[]{"rifle","radioprotector","artifactSpring","ballisticVest"})
                    {
                        string oldItem=(string)Get(screen,"_itemId"),oldOrder=(string)Get(screen,"_orderId");
                        var tile=(GameObject)Call(screen,"AddItemTile",((RectTransform)Get(screen,"_list")),id,0f,0f,47f,null);tile.GetComponent<Button>().onClick.Invoke();
                        var card=RoaItemInspectionCanvas.Instance;await Wait(()=>card.ModelReady,"Actual item card did not load: "+id);
                        Need(card.ItemId==id&&oldItem==(string)Get(screen,"_itemId")&&oldOrder==(string)Get(screen,"_orderId"),"Icon click changed trading selection");
                        var viewport=card.transform.Find("ItemInspectionCanvas/ItemCard/ModelViewport").gameObject;Quaternion before=card.ModelRotation;
                        ExecuteEvents.Execute<IDragHandler>(viewport,new PointerEventData(EventSystem.current){delta=new Vector2(100,25)},(handler,data)=>handler.OnDrag((PointerEventData)data));
                        Need(Quaternion.Angle(before,card.ModelRotation)>20,"Pointer drag did not rotate native model");
                        await Capture(host,"item-"+id+(mobile?"-mobile":"-desktop"),mobile);photos.Add(new JObject{["itemId"]=id,["mobile"]=mobile,["rotationChanged"]=true});
                        card.transform.Find("ItemInspectionCanvas/ItemCard/Close").GetComponent<Button>().onClick.Invoke();Need(!RoaItemInspectionCanvas.IsOpen&&((GameObject)Get(screen,"_root")).activeSelf,"Closing item card closed market");Object.DestroyImmediate(tile);
                    }
                }
                RoaItemInspectionCanvas.Show(host,"artifactSpring");var switched=RoaItemInspectionCanvas.Show(host,"rifle");await Wait(()=>switched.ModelReady&&switched.ItemId=="rifle","Rapid item switch kept the old model");
                await Task.Delay(250);Need(switched.ItemId=="rifle"&&switched.ModelReady,"A stale import replaced the selected item");switched.Close();report["rapidSwitch"]=true;
                report["status"]="PASS";SessionState.SetInt(Key+".code",0);Debug.Log("[AUCTION INSPECTION] PASS "+icons+" icons; "+models+" native visual models; pointer rotation; desktop/mobile cards");
            }
            catch(Exception e){report["status"]="FAIL";report["error"]=e.ToString();Debug.LogException(e);}
            finally{typeof(RoaGameBootstrap).GetProperty("ActiveBaseUrl").SetValue(null,origin);File.WriteAllText(Output+"/unity.json",report.ToString());if(host!=null)Object.DestroyImmediate(host);EditorApplication.isPlaying=false;}
        }
        static async Task Capture(GameObject host,string name,bool mobile)
        {
            int width=mobile?844:1440,height=mobile?390:810;var go=new GameObject("Auction card capture camera");var camera=go.AddComponent<Camera>();camera.enabled=false;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1;
            var canvases=host.GetComponentsInChildren<Canvas>().Where(c=>c.isRootCanvas).ToArray();var target=new RenderTexture(width,height,24);var old=RenderTexture.active;Texture2D image=null;
            try
            {
                target.Create();camera.targetTexture=target;foreach(var canvas in canvases){RoaUiScale.Apply(canvas.GetComponent<CanvasScaler>(),mobile);canvas.renderMode=RenderMode.ScreenSpaceCamera;canvas.worldCamera=camera;canvas.planeDistance=1;}
                for(int i=0;i<4;i++)await Task.Yield();Canvas.ForceUpdateCanvases();
                if(GraphicsSettings.currentRenderPipeline!=null)RenderPipeline.SubmitRenderRequest(camera,new RenderPipeline.StandardRequest{destination=target});else camera.Render();
                RenderTexture.active=target;image=new Texture2D(width,height,TextureFormat.RGBA32,false);image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(Output+"/"+name+".png",image.EncodeToPNG());
                if(RoaItemInspectionCanvas.IsOpen){var panel=host.transform.Find("ItemInspectionCanvas/ItemCard") as RectTransform;var corners=new Vector3[4];panel.GetWorldCorners(corners);Need(corners.All(c=>{var p=camera.WorldToViewportPoint(c);return p.x>=0&&p.x<=1&&p.y>=0&&p.y<=1;}),"Item card outside target viewport");}
            }
            finally{foreach(var canvas in canvases){canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.worldCamera=null;}RenderTexture.active=old;if(image!=null)Object.DestroyImmediate(image);target.Release();Object.DestroyImmediate(target);Object.DestroyImmediate(go);}
        }
    }
}
#endif




