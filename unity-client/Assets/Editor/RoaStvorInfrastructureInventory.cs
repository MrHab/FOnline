#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    /// <summary>Read-only native candidate measurement; never saves a location scene.</summary>
    public static class RoaStvorInfrastructureInventory
    {
        const string Work="D:/FOnline-work-runtime/stvor-infrastructure";
        static JObject V(Vector3 v)=>new JObject{{"x",v.x},{"y",v.y},{"z",v.z}};
        public static void RunBatch()
        {
            try
            {
                Directory.CreateDirectory(Work);var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                var light=new GameObject("Inspection light").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.3f;light.transform.rotation=Quaternion.Euler(45,-35,0);
                RenderSettings.ambientLight=new Color(.65f,.65f,.65f);var camera=new GameObject("Inspection camera").AddComponent<Camera>();camera.orthographic=true;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.16f,.19f,.21f);
                var names=new[]{"SM_Prop_Barrier_Concrete_01","SM_Prop_Barrier_Concrete_02","SM_Prop_Barrier_Concrete_Bare_01","SM_Prop_Barricade_Concrete_01","SM_Bld_Bunker_Wall_Concrete_x1_01","SM_Bld_Bunker_Wall_Concrete_x2_01","SM_Prop_Generator_01","SM_Prop_PowerBoxes_01","SM_Prop_PowerBoxes_02","SM_Prop_Powerpole_Single_01","SM_Prop_Powerpole_01","SM_Prop_LightPole_01","SM_Prop_LightPole_Base_01","SM_Prop_SearchLight_01","SM_Prop_Light_Industrial_Wall_01","SM_Env_Sidewalk_Panel_01","SM_Env_Sidewalk_Straight_01","SM_Bld_Bunker_Ladder_01","scrap_watch_tower","watch_post"};
                var rows=new JArray();
                foreach(string name in names)
                {
                    string path=AssetDatabase.FindAssets(name+" t:Prefab",new[]{"Assets/Synty/PolygonApocalypse/Prefabs","Assets/Prefabs/Kromka/RecoveredEnvironment"}).Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p=>Path.GetFileNameWithoutExtension(p)==name);
                    if(path==null){rows.Add(new JObject{{"name",name},{"missing",true}});continue;}
                    var instance=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path),scene);instance.transform.position=Vector3.zero;
                    var renderers=instance.GetComponentsInChildren<Renderer>(true);if(renderers.Length==0)throw new InvalidOperationException("No rendered geometry "+name);
                    Bounds b=renderers[0].bounds;foreach(var r in renderers.Skip(1))b.Encapsulate(r.bounds);
                    rows.Add(new JObject{{"name",name},{"path",path},{"min",V(b.min)},{"max",V(b.max)},{"size",V(b.size)},{"rootScale",V(instance.transform.localScale)},{"colliders",instance.GetComponentsInChildren<Collider>(true).Length}});
                    camera.orthographicSize=Mathf.Max(b.size.x,b.size.y,b.size.z)*.7f;camera.transform.position=b.center+new Vector3(1,1,-1)*Mathf.Max(b.size.magnitude,10);camera.transform.LookAt(b.center);
                    Shot(camera,Work+"/asset-"+name+".png");Object.DestroyImmediate(instance);
                }
                File.WriteAllText(Work+"/native-assets.json",rows.ToString());Debug.Log("[STVOR INFRASTRUCTURE INVENTORY] PASS; no location scene saved");EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/native-assets-error.txt",e.ToString());Debug.LogException(e);EditorApplication.Exit(1);}
        }
        static void Shot(Camera camera,string path)
        {
            var rt=new RenderTexture(900,700,24);var texture=new Texture2D(900,700,TextureFormat.RGB24,false);var prior=RenderTexture.active;
            try{camera.aspect=900f/700;camera.targetTexture=rt;rt.Create();camera.Render();RenderTexture.active=rt;texture.ReadPixels(new Rect(0,0,900,700),0,0);texture.Apply();File.WriteAllBytes(path,texture.EncodeToPNG());}
            finally{camera.targetTexture=null;RenderTexture.active=prior;rt.Release();Object.DestroyImmediate(rt);Object.DestroyImmediate(texture);}
        }
    }
}
#endif
