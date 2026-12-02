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
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldPerimeterWallBaker
    {
        static void LightProbe()
        {
            RenderSettings.fog=false;RenderSettings.ambientMode=UnityEngine.Rendering.AmbientMode.Flat;RenderSettings.ambientLight=new Color(.58f,.57f,.54f);
            if(!Object.FindObjectsByType<Light>(FindObjectsSortMode.None).Any(l=>l.enabled&&l.type==LightType.Directional))
            {var sun=new GameObject("PerimeterProbeSun").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=1.4f;sun.transform.rotation=Quaternion.Euler(48,-25,0);}
        }
        static void CaptureLocal(string id,Vector3 focus,Vector3 outward)
        {
            LightProbe();var camera=new GameObject("PerimeterProbeCamera").AddComponent<Camera>();camera.backgroundColor=new Color(.31f,.36f,.40f);camera.clearFlags=CameraClearFlags.SolidColor;camera.fieldOfView=48;camera.nearClipPlane=.05f;camera.farClipPlane=1500;
            // View the inner face from the player's side, with enough ground to
            // inspect the foundation and its native-size construction joints.
            camera.transform.position=focus-outward*19+Vector3.up*15+Vector3.Cross(Vector3.up,outward)*10;camera.transform.LookAt(focus+Vector3.up*2);
            foreach(bool mobile in new[]{false,true})
            {
                int width=mobile?844:1600,height=mobile?390:900;var target=new RenderTexture(width,height,24);camera.targetTexture=target;camera.Render();RenderTexture.active=target;
                var image=new Texture2D(width,height,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(Output+"/local-"+id+"-"+(mobile?"mobile":"desktop")+".png",image.EncodeToPNG());
                RenderTexture.active=null;camera.targetTexture=null;Object.DestroyImmediate(image);Object.DestroyImmediate(target);
            }
            Object.DestroyImmediate(camera.gameObject);
        }
        static bool WalkIntoWall(JObject owner,JObject section,Ground ground,Transform wall)
        {
            var line=plan["lines"].OfType<JObject>().Single(l=>l.Value<string>("id")==section.Value<string>("edgeId"));Vector3 outward=Outward(line.Value<string>("side"));
            var at=new Vector3(section.Value<float>("x"),0,section.Value<float>("z"));var start=at-outward*3;
            if(Mathf.Abs(start.x)>owner.Value<float>("width")/2-.7f||Mathf.Abs(start.z)>owner.Value<float>("depth")/2-.7f)return false;
            if(!ground.sampler.TryHeight(start.x,start.z,out float y)||RoaSectorSurface.IsWaterAt(ground.profile,start.x,start.z))return false;
            var walker=new GameObject("OriginalCollisionWallWalker");walker.transform.position=start+Vector3.up*(y+1.05f);var body=walker.AddComponent<CharacterController>();body.height=1.8f;body.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(body);Physics.SyncTransforms();
            for(int i=0;i<70;i++)body.Move(outward*.1f-Vector3.up*.04f);
            Vector3 end=walker.transform.position;float across=Vector3.Dot(end-at,outward);
            float contact=wall.GetComponentsInChildren<BoxCollider>(true).Where(c=>c.enabled).Min(c=>Vector3.Distance(c.ClosestPoint(end),end));Object.DestroyImmediate(walker);
            Need(across<-.4f,"Game capsule crossed the concrete wall: "+owner["locationId"]+" "+section["edgeId"]+" "+end);
            Need(contact<.7f&&Vector2.Distance(new Vector2(start.x,start.z),new Vector2(end.x,end.z))>1,"Capsule did not actually contact the wall: "+owner["locationId"]+" "+contact);return true;
        }
        static void ProbeOverview()
        {
            var global=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var authored=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var root=authored.transform.Find(RootName);
            Need(root!=null&&root.GetComponentsInChildren<Collider>(true).Length==0,"Overview perimeter missing or has gameplay collision");
            var filters=root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.GetComponentInParent<RoaBoundaryStorm>()==null).ToArray();Need(filters.Length==1&&AssetDatabase.Contains(filters[0].sharedMesh),"Overview must have one persistent compact mesh");
            var vertices=filters[0].sharedMesh.vertices.Select(filters[0].transform.TransformPoint).Select(authored.transform.InverseTransformPoint).ToArray();
            Need(vertices.Length<150000,"Overview exceeded vertex budget");
            string Key(Vector3 p)=>Mathf.RoundToInt(p.x*100000)+","+Mathf.RoundToInt(p.y*100000)+","+Mathf.RoundToInt(p.z*100000);
            var actual=new System.Collections.Generic.HashSet<string>(vertices.Select(Key));int solids=0,corners=0;
            foreach(var owner in plan["owners"].OfType<JObject>())
            {
                var local=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(owner.Value<string>("locationId")),OpenSceneMode.Additive);
                var location=local.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();var wall=location.transform.Find(RootName);
                var frame=Matrix4x4.TRS(new Vector3((owner.Value<float>("mapMinX")+10-190)*.1f,owner.Value<float>("datum"),(150-owner.Value<float>("mapMinY")-10)*.1f),Quaternion.identity,Vector3.one/owner.Value<float>("gain"));
                foreach(var box in wall.GetComponentsInChildren<BoxCollider>(true).Where(c=>c.enabled&&!c.isTrigger))
                {
                    if(box.GetComponent<RoaWorldPerimeterWaterStop>()!=null)continue;
                    var matrix=frame*location.transform.worldToLocalMatrix*box.transform.localToWorldMatrix;
                    foreach(int x in new[]{-1,1})foreach(int y in new[]{-1,1})foreach(int z in new[]{-1,1})
                    {var expected=matrix.MultiplyPoint3x4(box.center+Vector3.Scale(box.size/2,new Vector3(x,y,z)));
                        if(!actual.Contains(Key(expected)))Need(vertices.Any(v=>(v-expected).sqrMagnitude<.0000000004f),"Saved solid corner missing from global geometry: "+owner["locationId"]+" at "+expected+" nearest "+vertices.Min(v=>Vector3.Distance(v,expected)));
                        corners++;}
                    solids++;
                }
                EditorSceneManager.CloseScene(local,true);
            }
            Need(vertices.Length==solids*24,"Overview concrete segment count differs from local solids");SceneManager.SetActiveScene(global);
            var map=new GameObject("WorldPerimeterCompactMapProbe").AddComponent<RoaWorldMap3D>();map.SetWorldSize(380,300);LightProbe();
            foreach(bool mobile in new[]{false,true})
            {
                map.AttachForProbe(global,authored,mobile);
                foreach(var sample in new[]{("overview",new Vector2(190,150),42f),("west-road",new Vector2(20,155),3f),("north-water",new Vector2(258,20),3f),("south-water",new Vector2(226,280),3f),("stvor-corner",new Vector2(160,280),3f)})
                {map.FocusOn(sample.Item2,sample.Item3);map.SetView(-20,58);map.CaptureTo(Output+"/global-"+sample.Item1+"-"+(mobile?"mobile":"desktop")+".png",mobile?844:1600,mobile?390:900);}
            }
            Object.DestroyImmediate(map.gameObject);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            File.WriteAllText(Output+"/overview-geometry.json",new JObject{["status"]="PASS",["savedSolids"]=solids,["actualSavedCorners"]=corners,["overviewVertices"]=vertices.Length,["overviewNoPhysics"]=true,["desktopMobileCaptures"]=10}.ToString());
            Debug.Log("[WORLD PERIMETER] PASS compact overview, actual saved solid corners and PC/mobile renders");
        }
        [MenuItem("Realm of Ashes/World map/Check saved concrete world perimeter")]
        public static void ProbeSaved()
        {
            try
            {
                Initialize();Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Probe requires Edit mode");var rows=new JArray();int samples=0,panels=0,walks=0;
                foreach(var owner in plan["owners"].OfType<JObject>())
                {
                    string id=owner.Value<string>("locationId");var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();var walls=location.GetComponentsInChildren<RoaWorldPerimeterWall>(true);
                    Need(walls.Length==1&&walls[0].SourceHash==plan.Value<string>("contentSHA256"),"Missing, stale or duplicate saved perimeter: "+id);var wall=walls[0];var ground=new Ground(location);
                    var colliders=wall.GetComponentsInChildren<BoxCollider>(true).Where(c=>c.enabled&&!c.isTrigger).ToArray();Need(colliders.Length>0,"Perimeter has no actual solid colliders");Physics.SyncTransforms();
                    foreach(var native in wall.GetComponentsInChildren<Transform>(true).Where(t=>PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)))
                    {var source=PrefabUtility.GetCorrespondingObjectFromSource(native.gameObject);Need(source!=null&&native.localScale==source.transform.localScale,"Resized imported wall module: "+id);}
                    foreach(var section in owner["sections"].OfType<JObject>())
                    {
                        float x=section.Value<float>("x"),z=section.Value<float>("z"),hx=section.Value<float>("halfX"),hz=section.Value<float>("halfZ");bool alongX=hx>hz;float half=alongX?hx:hz,cross=alongX?hz:hx;int count=Mathf.Max(1,Mathf.CeilToInt(half*4));
                        for(int i=0;i<=count;i++)foreach(float lane in new[]{-.8f,0,.8f})
                        {
                            float along=Mathf.Lerp(-half+.002f,half-.002f,i/(float)count);var p=new Vector3(x+(alongX?along:lane*cross),0,z+(alongX?lane*cross:along));
                            Need(ground.sampler.TryHeight(p.x,p.z,out float floor),"Wall sample has no saved floor: "+id);p.y=floor+1;
                            Need(colliders.Any(c=>c.bounds.Contains(p)&&(c.ClosestPoint(p)-p).sqrMagnitude<.000001f),"Actual collider gap: "+id+" "+section["edgeId"]+" "+p);samples++;
                        }
                    }
                    panels+=wall.NativePanels;
                    var representative=owner["sections"].OfType<JObject>().First(s=>s.Value<bool>("nativeOwner")==owner["sections"].Any(t=>t.Value<bool>("nativeOwner")));
                    string side=plan["lines"].OfType<JObject>().Single(l=>l.Value<string>("id")==representative.Value<string>("edgeId")).Value<string>("side");
                    if(new[]{"z_01_07","z_17_04","z_10_00","z_09_14","z_10_01","sluiceCity","z_12_01","z_13_01","z_11_13","z_10_14","z_02_11"}.Contains(id))
                    {
                        void CaptureAt(string name,float x,float z,Vector3 outward){var focus=new Vector3(x,0,z);Need(ground.sampler.TryHeight(x,z,out float h),"Capture floor missing");focus.y=h;CaptureLocal(name,focus,outward);}
                        if(id=="z_01_07")CaptureAt("west-road",-156.40705f,-80,Vector3.left);
                        else if(id=="z_17_04")CaptureAt("east-road",156.40705f,-14.11765f,Vector3.right);
                        else if(id=="z_12_01")CaptureAt("north-water-a",131.7585f,156.40705f,Vector3.forward);
                        else if(id=="z_13_01")CaptureAt("north-water-b",-155.2f,156.40705f,Vector3.forward);
                        else if(id=="z_11_13")CaptureAt("south-water",10.33998f,-156.40705f,Vector3.back);
                        else if(id=="z_10_14"){CaptureAt("east-water",156.40705f,84.15858f,Vector3.right);CaptureAt("pipeline",156.40705f,-32,Vector3.right);}
                        else if(id=="z_02_11")CaptureAt("rail",-156.40705f,-151.2727f,Vector3.left);
                        else if(id=="sluiceCity")CaptureAt("stvor-corner",-78.2f,-78.2f,new Vector3(-1,0,-1).normalized);
                        else CaptureAt(id,representative.Value<float>("x"),representative.Value<float>("z"),Outward(side));
                        if(representative.Value<bool>("nativeOwner")&&WalkIntoWall(owner,representative,ground,wall.transform))walks++;
                    }
                    rows.Add(new JObject{["locationId"]=id,["sections"]=wall.SectionIds.Length,["panels"]=wall.NativePanels,["colliders"]=colliders.Length});
                }
                var global=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var authored=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var root=authored.transform.Find(RootName);Need(root!=null&&root.GetComponentsInChildren<Collider>(true).Length==0,"Overview perimeter missing or has gameplay collision");
                foreach(var f in root.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.GetComponentInParent<RoaBoundaryStorm>()==null))Need(f.sharedMesh!=null&&AssetDatabase.Contains(f.sharedMesh),"Transient world wall mesh");
                var map=new GameObject("WorldPerimeterMapProbe").AddComponent<RoaWorldMap3D>();map.SetWorldSize(380,300);LightProbe();
                foreach(bool mobile in new[]{false,true})
                {
                    map.AttachForProbe(global,authored,mobile);int w=mobile?844:1600,h=mobile?390:900;
                    foreach(var sample in new[]{("overview",new Vector2(190,150),42f),("west-road",new Vector2(20,155),3f),("north-water",new Vector2(258,20),3f),("south-water",new Vector2(226,280),3f),("stvor-corner",new Vector2(160,280),3f)})
                    {map.FocusOn(sample.Item2,sample.Item3);map.SetView(-20,58);map.CaptureTo(Output+"/global-"+sample.Item1+"-"+(mobile?"mobile":"desktop")+".png",w,h);}
                }
                Object.DestroyImmediate(map.gameObject);EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
                File.WriteAllText(Output+"/geometry.json",new JObject{["status"]="PASS",["savedLocations"]=rows,["nativePanels"]=panels,["actualColliderSamples"]=samples,["originalCapsuleWalks"]=walks,["overviewNoPhysics"]=true}.ToString());Debug.Log("[WORLD PERIMETER] PASS actual saved geometry and collision, native scales, local/global desktop/mobile renders");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Output+"/geometry.json",new JObject{["status"]="FAIL",["error"]=e.ToString()}.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
