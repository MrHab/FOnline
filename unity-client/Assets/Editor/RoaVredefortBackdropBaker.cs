#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaVredefortBackdropBaker
    {
        internal const string Output="D:/FOnline-work-runtime/vredefort-backdrop";
        static string PathOf(Transform t,Transform stop)
        {
            string name=t.name;while(t.parent!=null&&t.parent!=stop){t=t.parent;name=t.name+"/"+name;}return name;
        }
        public static void Inspect()
        {
            Directory.CreateDirectory(Output);
            File.Copy(KromkaLocationSceneCatalog.WorldMapScenePath,Output+"/before-global-map.unity",true);
            var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var authored=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();
            var renderers=new JArray();
            foreach(var r in authored.GetComponentsInChildren<MeshRenderer>(true))
            {
                if(r.GetComponentInParent<RoaWorldMapSectorAppearance>()!=null)continue;
                var m=r.GetComponent<MeshFilter>()?.sharedMesh;
                Vector3 a=authored.transform.InverseTransformPoint(r.bounds.min),b=authored.transform.InverseTransformPoint(r.bounds.max);
                renderers.Add(new JObject{["name"]=r.name,["path"]=PathOf(r.transform,authored.transform),["enabled"]=r.enabled,["active"]=r.gameObject.activeInHierarchy,
                    ["mesh"]=m!=null?AssetDatabase.GetAssetPath(m):null,["vertices"]=m!=null?m.vertexCount:0,["min"]=new JArray(a.x,a.y,a.z),["max"]=new JArray(b.x,b.y,b.z),
                    ["materials"]=new JArray(r.sharedMaterials.Select(v=>v!=null?v.name:"MISSING"))});
            }
            File.WriteAllText(Output+"/before-inventory.json",new JObject{["outsidePreparedRenderers"]=renderers,["preparedSectors"]=authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Length}.ToString());
            var map=new GameObject("Backdrop inspection camera").AddComponent<RoaWorldMap3D>();
            map.SetWorldSize(380,300);map.AttachForProbe(scene,authored,false);
            map.FocusOn(new Vector2(190,150),48);map.SetView(0,70);
            map.CaptureTo(Output+"/before-desktop.png",1600,1000);
            map.SetView(-20,40);map.CaptureTo(Output+"/before-oblique.png",1600,1000);
            Debug.Log("[VREDEFORT] Baseline inventory and actual map captures saved.");
        }
    }
}
#endif
