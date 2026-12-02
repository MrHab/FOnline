#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorBank
    {
        const string Work="D:/FOnline-work-runtime/stvor-bank";
        const string NativeRoot="Assets/Synty/PolygonApocalypse/Prefabs/";
        const string CityScene="Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string BankScene="Assets/Scenes/Kromka/Locations/stvorBank.unity";
        static string Repository=>Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static JObject V(Vector3 v)=>new JObject{["x"]=v.x,["y"]=v.y,["z"]=v.z};
        static Bounds BoundsOf(GameObject root){var points=root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null).SelectMany(f=>f.sharedMesh.vertices.Select(f.transform.TransformPoint)).ToArray();Need(points.Length>0,"No native mesh vertices "+root.name);var b=new Bounds(points[0],Vector3.zero);foreach(var p in points)b.Encapsulate(p);return b;}
        [MenuItem("Realm of Ashes/Stvor/Measure bank assets (read only)")]
        public static void Measure()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");Directory.CreateDirectory(Work);
            var preview=EditorSceneManager.NewPreviewScene();var report=new JArray();
            try{
                foreach(var path in AssetDatabase.FindAssets("t:Prefab",new[]{NativeRoot}).Select(AssetDatabase.GUIDToAssetPath).Where(p=>p.Contains("Bunker")||p.Contains("Safe")||p.Contains("Vault")||p.Contains("Shelv")||p.Contains("Light_Wall"))){
                    var o=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path),preview);var b=BoundsOf(o);
                    report.Add(new JObject{["path"]=path,["min"]=V(b.min),["max"]=V(b.max),["size"]=V(b.size),["children"]=new JArray(o.GetComponentsInChildren<MeshFilter>(true).Select(f=>f.name))});
                    if(path.Contains("Entrance")||path.Contains("Hatch_Round"))PhotoAsset(o,preview,b,Path.GetFileNameWithoutExtension(path));Object.DestroyImmediate(o);
                }
                File.WriteAllText(Work+"/assets.json",report.ToString());
            }finally{EditorSceneManager.ClosePreviewScene(preview);}
            Debug.Log("[STVOR BANK] Native bunker assets measured and rendered");
        }
        static void PhotoAsset(GameObject target,Scene preview,Bounds bounds,string name)
        {
            var camObject=new GameObject("Bank asset review camera");SceneManager.MoveGameObjectToScene(camObject,preview);var camera=camObject.AddComponent<Camera>();camera.cameraType=CameraType.Preview;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.19f,.23f,.27f);camera.orthographic=true;camera.orthographicSize=Mathf.Max(bounds.size.x,bounds.size.y,bounds.size.z)*.8f;camera.transform.position=bounds.center+new Vector3(1,.7f,-1).normalized*bounds.size.magnitude*2;camera.transform.LookAt(bounds.center);camera.farClipPlane=500;
            camera.scene=preview;
            var lamp=new GameObject("Bank asset review light");SceneManager.MoveGameObjectToScene(lamp,preview);var light=lamp.AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.5f;lamp.transform.rotation=Quaternion.Euler(45,-30,0);
            var rt=new RenderTexture(900,700,24);var image=new Texture2D(900,700,TextureFormat.RGB24,false);var old=RenderTexture.active;
            try{rt.Create();camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,900,700),0,0);image.Apply();File.WriteAllBytes(Work+"/"+name+".png",image.EncodeToPNG());}
            finally{RenderTexture.active=old;camera.targetTexture=null;rt.Release();Object.DestroyImmediate(rt);Object.DestroyImmediate(image);Object.DestroyImmediate(camObject);Object.DestroyImmediate(lamp);}
        }
    }
}
#endif
