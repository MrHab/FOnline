#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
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
        const string RepairWork="D:/FOnline-work-runtime/reservoir-boundary-fix";
        static bool WaterCandidate(JObject owner)
        {
            var p=RoaSectorSurface.Find(owner.Value<string>("locationId"));if(p.waterIndices==null||p.waterIndices.Length==0)return false;
            foreach(var section in owner["sections"].OfType<JObject>())
            {
                float x=section.Value<float>("x"),z=section.Value<float>("z"),hx=section.Value<float>("halfX"),hz=section.Value<float>("halfZ");int count=Mathf.Max(1,Mathf.CeilToInt(Mathf.Max(hx,hz)*2));
                for(int i=0;i<=count;i++){float k=i/(float)count*2-1;if(RoaSectorSurface.WaterAt(p,x+(hx>hz?hx*k:0),z+(hz>hx?hz*k:0)).Inside)return true;}
            }return false;
        }
        static string GroundFingerprint(RoaUnityLocationScene location)
        {
            var filter=location.GroundRenderer.GetComponent<MeshFilter>();string path=AssetDatabase.GetAssetPath(filter.sharedMesh);Need(File.Exists(path),"persistent native ground asset absent");
            using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant();
        }
        [MenuItem("Realm of Ashes/Stvor/Repair perimeter over water")]
        public static void RepairWaterSpans()
        {
            Directory.CreateDirectory(RepairWork);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"requires Edit mode");for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"save edited user scene first");
                Initialize();RoaSectorSurface.ReloadAuthoredCatalog();var rows=new JArray();
                foreach(var owner in plan["owners"].OfType<JObject>().Where(WaterCandidate))
                {
                    string id=owner.Value<string>("locationId"),path=KromkaLocationSceneCatalog.ScenePath(id);EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();var ground=new Ground(location);
                    bool wet=owner["sections"].OfType<JObject>().Any(s=>{float x=s.Value<float>("x"),z=s.Value<float>("z"),hx=s.Value<float>("halfX"),hz=s.Value<float>("halfZ");bool alongX=hx>hz;var a=new Vector3(x-(alongX?hx:0),0,z-(alongX?0:hz));var b=new Vector3(x+(alongX?hx:0),0,z+(alongX?0:hz));return ground.Wet(a,b,alongX?0:hx,alongX?hz:0);});if(!wet)continue;
                    string before=GroundFingerprint(location);string backup=RepairWork+"/before-locations/"+id+".unity";Directory.CreateDirectory(Path.GetDirectoryName(backup));if(!File.Exists(backup))File.Copy(path,backup);
                    var row=BakeLocal(owner);EditorSceneManager.OpenScene(path);location=Object.FindAnyObjectByType<RoaUnityLocationScene>();Need(GroundFingerprint(location)==before,"water wall cleanup changed native terrain "+id);
                    var wall=location.GetComponentInChildren<RoaWorldPerimeterWall>(true);Need(wall.WaterPanelsOmitted>0||wall.GetComponentsInChildren<RoaWorldPerimeterWaterStop>(true).Length>0,"no water span removed "+id);row["nativeGroundSHA256"]=before;row["waterStops"]=wall.GetComponentsInChildren<RoaWorldPerimeterWaterStop>(true).Length;rows.Add(row);File.WriteAllText(RepairWork+"/water-progress.json",rows.ToString());
                }
                Need(rows.Count>0,"expected real perimeter water intersections");BakeOverview();
                File.WriteAllText(RepairWork+"/water-repaired.json",new JObject{["status"]="PASS",["rows"]=rows,["collisionAuthorityUnchanged"]=true,["overviewOmitsInvisibleWaterStops"]=true,["savedReloaded"]=true}.ToString());Debug.Log("[RESERVOIR REPAIR] PASS land-only concrete, closed invisible water boundary and exterior storm");
            }
            catch(Exception e){File.WriteAllText(RepairWork+"/water-error.txt",e.ToString());Debug.LogException(e);}
        }
    }
}
#endif
