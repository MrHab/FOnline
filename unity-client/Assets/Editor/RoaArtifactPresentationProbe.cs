#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.EditorTools
{
    public static class RoaArtifactPresentationProbe
    {
        private const string Key = "Roa.ArtifactPresentationProbe";
        [InitializeOnLoadMethod]
        private static void Install()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Key,false)) return;
                SessionState.SetBool(Key,false); EditorApplication.delayCall += Run;
            };
        }
        public static void RunPlay()
        {
            string folder="Assets/Prefabs/Models/items/artifacts-rodin";
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            JObject definitions=JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/artifact-presentation.json")));
            foreach(JObject row in (JArray)definitions["artifacts"])
            {
                string id=(string)row["itemId"];
                string sourcePath="Packages/com.realmofashes.models/items/artifacts-rodin/item_"+id+".glb";
                AssetDatabase.ImportAsset(sourcePath,ImportAssetOptions.ForceSynchronousImport);
                GameObject source=AssetDatabase.LoadAssetAtPath<GameObject>(sourcePath);
                Require(source!=null,"New artifact GLB did not import: "+id);
                GameObject instance=(GameObject)PrefabUtility.InstantiatePrefab(source);
                try { Require(PrefabUtility.SaveAsPrefabAsset(instance,folder+"/item_"+id+".prefab")!=null,"Cannot create native artifact prefab: "+id); }
                finally { UnityEngine.Object.DestroyImmediate(instance); }
            }
            AssetDatabase.SaveAssets();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetBool(Key,true); EditorApplication.EnterPlaymode();
        }
        public static void Run()
        {
            try
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                JObject items = JObject.Parse(File.ReadAllText(Path.Combine(root,"data/kromka/items.json")));
                if (!RoaItemData.ApplyCatalog(items,out string error)) throw new Exception(error);
                JObject catalog = JObject.Parse(File.ReadAllText(Path.Combine(root,"data/artifact-presentation.json")));
                JArray rows = (JArray)catalog["artifacts"];
                var hashes = new HashSet<Hash128>();
                foreach(JObject row in rows)
                {
                    string id = (string)row["itemId"];
                    Sprite icon = RoaApocalypseItemIcons.Untinted(id);
                    Require(icon != null && hashes.Add(icon.texture.imageContentsHash),"Missing or repeated runtime icon: "+id);
                    Require(icon.texture.width==256 && icon.texture.height==256,"Incorrect icon resolution: "+id);
                    Require(RoaItemInfo.Desc(id)==(string)row["description"],"The real tooltip discarded the artifact description: "+id);
                    Require(RoaItemModelCatalog.ModelPath(id).StartsWith("/assets/models/items/artifacts-rodin/",StringComparison.Ordinal),"Legacy artifact path remained active: "+id);
                    string prefabPath = "Assets/Prefabs/Models/items/artifacts-rodin/item_"+id+".prefab";
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                    Require(prefab != null && prefab.GetComponentsInChildren<MeshFilter>(true).Any(m=>m.sharedMesh!=null),"Missing native 3D prefab: "+id);
                    Require(RoaItemModelCatalog.ArtifactItemId((string)row["id"])==id,"Incorrect artifact model lookup: "+id);
                }
                var host = new GameObject("Artifact presentation review");
                var camera = new GameObject("Artifact review camera").AddComponent<Camera>();
                camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=new Color(.035f,.05f,.065f);
                camera.nearClipPlane=.1f;camera.farClipPlane=100f;camera.allowHDR=false;
                camera.gameObject.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing=false;
                var popups = host.AddComponent<RoaItemPopups>();
                var canvasObject = new GameObject("Artifact icons",typeof(RectTransform),typeof(Canvas));
                canvasObject.transform.SetParent(host.transform,false);
                Canvas atlas = canvasObject.GetComponent<Canvas>();atlas.renderMode=RenderMode.ScreenSpaceCamera;atlas.worldCamera=camera;atlas.planeDistance=1f;
                string output=Path.Combine(Path.GetTempPath(),"roa-artifact-presentation");Directory.CreateDirectory(output);
                foreach(bool mobile in new[]{false,true})
                {
                    QualitySettings.SetQualityLevel(mobile?0:Mathf.Min(2,QualitySettings.names.Length-1),false);
                    int width=mobile?896:1280,height=mobile?414:720;
                    var target = new RenderTexture(width,height,24);target.Create();camera.targetTexture=target;
                    Canvas.ForceUpdateCanvases();
                    int columns=mobile?4:5;float tile=mobile?82:112;
                    var tiles = new List<GameObject>();
                    for(int i=0;i<rows.Count;i++)
                    {
                        string id=(string)rows[i]["itemId"];
                        var tileObject=new GameObject(id,typeof(RectTransform),typeof(Image));tiles.Add(tileObject);
                        RectTransform rect=(RectTransform)tileObject.transform;rect.SetParent(atlas.transform,false);
                        rect.anchorMin=rect.anchorMax=new Vector2(0,1);rect.pivot=new Vector2(0,1);
                        rect.anchoredPosition=new Vector2(20+(i%columns)*tile,-24-(i/columns)*tile);rect.sizeDelta=Vector2.one*(mobile?60:82);
                        Image image=tileObject.GetComponent<Image>();image.sprite=RoaApocalypseItemIcons.For(id);image.preserveAspect=true;
                        var label=new GameObject("Name",typeof(RectTransform),typeof(Text));label.transform.SetParent(rect,false);
                        Text text=label.GetComponent<Text>();text.font=RoaUiFont.Default;text.text=RoaItemData.Name(id).Replace("Артефакт «","").Replace("»","");text.fontSize=mobile?11:14;text.alignment=TextAnchor.MiddleCenter;text.color=Color.white;
                        text.rectTransform.anchorMin=new Vector2(0,0);text.rectTransform.anchorMax=new Vector2(1,0);text.rectTransform.pivot=new Vector2(.5f,1);text.rectTransform.sizeDelta=new Vector2(12,20);text.rectTransform.anchoredPosition=Vector2.zero;
                    }
                    foreach(JObject row in rows)
                    {
                        CaptureNativeModel((string)row["itemId"],(string)row["id"],mobile,output);
                        popups.ShowItemForTap((string)row["itemId"]);
                        Canvas tipCanvas=host.transform.Find("ItemPopupsCanvas").GetComponent<Canvas>();tipCanvas.renderMode=RenderMode.ScreenSpaceCamera;tipCanvas.worldCamera=camera;tipCanvas.planeDistance=.7f;
                        Canvas.ForceUpdateCanvases();
                        RectTransform tip=tipCanvas.transform.Find("Tooltip") as RectTransform;
                        RectTransform parent=(RectTransform)tipCanvas.transform;
                        tip.anchoredPosition=new Vector2(parent.rect.width*.5f-tip.rect.width-18,parent.rect.height*.5f-26);
                        LayoutRebuilder.ForceRebuildLayoutImmediate(tip);Canvas.ForceUpdateCanvases();
                        Require(popups.GetComponentsInChildren<Text>().Any(t=>t.text==(string)row["description"]),"Description not shown in actual popup");
                        Require(tip.rect.height<parent.rect.height-32,"Artifact tooltip overflows landscape viewport");
                        camera.Render();camera.Render();
                        RenderTexture.active=target;var image=new Texture2D(width,height,TextureFormat.RGB24,false);
                        image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();
                        File.WriteAllBytes(Path.Combine(output,(mobile?"mobile-":"desktop-")+(string)row["id"]+".png"),image.EncodeToPNG());
                        UnityEngine.Object.DestroyImmediate(image);
                    }
                    foreach(GameObject tileObject in tiles)UnityEngine.Object.DestroyImmediate(tileObject);
                    camera.targetTexture=null;RenderTexture.active=null;target.Release();UnityEngine.Object.DestroyImmediate(target);
                }
                UnityEngine.Object.DestroyImmediate(host);UnityEngine.Object.DestroyImmediate(camera.gameObject);
                Debug.Log("[ARTIFACT PRESENTATION] PASS: 13 unique runtime icons, native model prefabs, actual tooltip descriptions and 52 model/UI desktop/mobile Play Mode frames: "+output);
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogError("[ARTIFACT PRESENTATION] FAIL "+e);if(Application.isBatchMode)EditorApplication.Exit(1);}
        }
        private static void CaptureNativeModel(string itemId,string typeId,bool mobile,string output)
        {
            GameObject prefab=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Models/items/artifacts-rodin/item_"+itemId+".prefab");
            GameObject instance=(GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                Require(instance.transform.localScale==prefab.transform.localScale,"Native artifact scale changed during import");
                Renderer[] renderers=instance.GetComponentsInChildren<Renderer>(true);
                Bounds bounds=renderers[0].bounds;foreach(Renderer r in renderers)bounds.Encapsulate(r.bounds);
                Require(bounds.size.magnitude>.03f && bounds.size.magnitude<.6f,"Artifact native size is outside its authored range");
                var camera=new GameObject("Native artifact camera").AddComponent<Camera>();
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.045f,.055f,.065f);camera.fieldOfView=34;camera.nearClipPlane=.005f;camera.farClipPlane=10;
                // Rodin's presentation face is +Z. Show the mineral core and eye,
                // rather than the closed reverse side of Warmer and Memory.
                camera.transform.position=bounds.center+new Vector3(-.65f,.42f,1f).normalized*bounds.size.magnitude*2;
                camera.transform.LookAt(bounds.center);
                var light=new GameObject("Native artifact key").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.8f;light.transform.rotation=Quaternion.Euler(40,145,0);
                RenderSettings.ambientMode=UnityEngine.Rendering.AmbientMode.Flat;RenderSettings.ambientLight=new Color(.3f,.3f,.32f);
                int width=mobile?896:960,height=mobile?414:720;
                var target=new RenderTexture(width,height,24);target.Create();camera.targetTexture=target;
                camera.Render();camera.Render();RenderTexture.active=target;
                var image=new Texture2D(width,height,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();
                File.WriteAllBytes(Path.Combine(output,"model-"+(mobile?"mobile-":"desktop-")+typeId+".png"),image.EncodeToPNG());
                camera.targetTexture=null;RenderTexture.active=null;target.Release();
                UnityEngine.Object.DestroyImmediate(image);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(light.gameObject);UnityEngine.Object.DestroyImmediate(camera.gameObject);
            }
            finally{UnityEngine.Object.DestroyImmediate(instance);}
        }
        private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    }
}
#endif
