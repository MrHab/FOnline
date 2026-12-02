#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Compare the actual bank floor against the same render with its substrate hidden.
    public static class RoaBankMinimapDepthProbe
    {
        const string Output = "Logs/StvorVisualPilot/minimap-depth";
        static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        public static void Run()
        {
            Directory.CreateDirectory(Output);
            var report = new JObject(); int code = 1;
            try
            {
                Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode, "Idle batch editor required");
                for (int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                    Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"Save existing scene edits first");
                const string path="Assets/Scenes/Kromka/Locations/stvorBank.unity";
                byte[] before=File.ReadAllBytes(path);
                var scene=EditorSceneManager.OpenScene(path);
                var location=scene.GetRootGameObjects().SelectMany(o=>o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                var source=JObject.Parse(File.ReadAllText(Path.Combine(Application.dataPath,"../../data/locations/stvorBank.json")));
                var definition=new JObject{["id"]=source["id"].DeepClone(),["kind"]=source["kind"].DeepClone(),
                    ["map"]=source["map"].DeepClone(),["objects"]=source["objects"].DeepClone()}.ToObject<LocationDefinition>();
                var ground=location.GroundRenderer;
                var tiles=location.GetComponentsInChildren<MeshRenderer>(true)
                    .Where(r=>r.name=="SM_Bld_Bunker_Concrete_Floor_01").ToArray();
                Need(ground!=null && ground.enabled && tiles.Length==48,"Expected authored substrate and 48 floor tiles");
                Need(tiles.All(r=>r.sharedMaterial.shader.name=="Kromka/StvorExteriorPanels"),"Floor finish differs");
                float clearance=tiles.Min(t=>t.bounds.max.y)-ground.bounds.max.y;
                Need(clearance>.004f && clearance<.006f,"Re-audit changed floor clearance");
                // Hiding the substrate must not also change its contribution to lighting.
                ground.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                report["substrateShadowsDisabledForBothControls"]=true;
                var host=new GameObject("BankMinimapDepthProbe");
                var snapshot=host.AddComponent<RoaMinimapSnapshot>();
                Color background=new Color(.1f,.12f,.13f);
                Need(snapshot.Capture(definition,background,1024),"Warm-up capture failed");
                Need(snapshot.Capture(definition,background,1024),"Second warm-up capture failed");
                Need(snapshot.Capture(definition,background,1024),"Initial capture failed");
                var full=Pixels(snapshot.Texture,"depth24.png");
                var production=snapshot.Texture;
                report["actualDepthFormat"]=production.depthStencilFormat.ToString();
                Color32[] reference;
                ground.enabled=false;
                try { Need(snapshot.Capture(definition,background,1024),"Reference capture failed"); reference=Pixels(snapshot.Texture,"depth24-without-substrate.png"); }
                finally { ground.enabled=true; }
                // A controlled old-depth render through the same production camera/capture path.
                var low=new RenderTexture(1024,1024,16,RenderTextureFormat.ARGB32){antiAliasing=1};low.Create();
                Color32[] old;
                var textureProperty=typeof(RoaMinimapSnapshot).GetProperty(nameof(RoaMinimapSnapshot.Texture));
                try
                {
                    textureProperty.SetValue(snapshot,low);
                    Need(snapshot.Capture(definition,background,1024),"D16 control capture failed");
                    old=Pixels(snapshot.Texture,"depth16.png");
                    report["controlDepthFormat"]=low.depthStencilFormat.ToString();
                }
                finally { textureProperty.SetValue(snapshot,production);low.Release();Object.DestroyImmediate(low); }
                int corrected=Difference(full,reference),control=Difference(old,reference);
                report["clearanceMetres"]=clearance;report["d24DifferentPixels"]=corrected;report["d16DifferentPixels"]=control;
                Need(corrected==0,"Production minimap differs from its unobstructed floor reference: "+corrected);
                Need(before.SequenceEqual(File.ReadAllBytes(path)),"Probe changed saved scene");
                report["status"]="PASS";code=0;
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            File.WriteAllText(Output+"/report.json",report.ToString());
            Debug.Log("[BANK MINIMAP DEPTH] "+report);EditorApplication.Exit(code);
        }
        static Color32[] Pixels(RenderTexture target,string name)
        {
            var previous=RenderTexture.active;var image=new Texture2D(target.width,target.height,TextureFormat.RGB24,false);
            try { RenderTexture.active=target;image.ReadPixels(new Rect(0,0,target.width,target.height),0,0);image.Apply();
                File.WriteAllBytes(Output+"/"+name,image.EncodeToPNG());return image.GetPixels32(); }
            finally { RenderTexture.active=previous;Object.DestroyImmediate(image); }
        }
        static int Difference(Color32[] a,Color32[] b)
        {
            // Interior floor: exclude walls and image borders, retain furniture/contact areas.
            int count=0;for(int y=239;y<785;y++)for(int x=290;x<734;x++) {
                int i=y*1024+x;
                if(Math.Abs(a[i].r-b[i].r)>1 || Math.Abs(a[i].g-b[i].g)>1 || Math.Abs(a[i].b-b[i].b)>1)count++;
            }return count;
        }
    }
}
#endif
