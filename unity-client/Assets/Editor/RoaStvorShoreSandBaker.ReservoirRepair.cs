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
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorShoreSandBaker
    {
        internal const string RepairOutput="D:/FOnline-work-runtime/reservoir-boundary-fix";
        static readonly string[] SoilRepairZones={"z_09_13","z_10_13","z_10_14"};
        internal static void RefreshJunctionShoreOverlay(RoaWorldMapSectorAppearance a,Material local)
        {
            var p=RoaSectorSurface.Find(a.name.Replace("_LocalAppearance",""));
            foreach(bool mobile in new[]{false,true})
            {
                string lod=mobile?"mobile":"desktop";var mesh=mobile?a.MobileGround:a.DesktopGround;var group=mobile?a.MobileDetail:a.DesktopDetail;var f=group.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.sharedMesh==mesh);
                f.GetComponent<MeshRenderer>().sharedMaterial=SaveAsset(RegionalReservoirSoil(p,local,OverviewUV(mesh,p),p.zoneId+"-world-"+lod,new JObject()),Folder+"/"+p.zoneId+"-world-"+lod+".mat");
            }
        }
        static Material RegionalReservoirSoil(RoaSectorSurface.Profile p,Material local,Vector4 st,string name,JObject report)
        {
            const string path="Assets/Art/Kromka/Materials/Kromka_GlobalTerrain_MEP.mat";
            var source=AssetDatabase.LoadAssetAtPath<Material>(path);Need(source!=null&&source.shader.name=="Realm of Ashes/Kromka Global Terrain","canonical regional soil absent");
            var material=new Material(source){name=p.zoneId+" regional soil with reservoir bank"};
            var overlay=BakePreservingOverview(p,local,source,st,name,true,report);
            material.SetTexture("_ShoreOverlay",overlay);material.SetTextureScale("_ShoreOverlay",new Vector2(st.x,st.y));material.SetTextureOffset("_ShoreOverlay",new Vector2(st.z,st.w));material.SetFloat("_ShoreOverlayEnabled",1);material.EnableKeyword("_KROMKA_RESERVOIR_SHORE");
            material.SetVector("_RegionalUVTransform",new Vector4(st.x*p.mapSpan/380,-st.y*p.mapSpan/300,(p.mapMinX+st.z*p.mapSpan)/380,(p.mapMinY+(1-st.w)*p.mapSpan)/300));
            report["canonicalRegionalReference"]=path;report["replacesHistoricalSectorWideSoil"]=true;report["shoreMaskAndNativeGeometryUnchanged"]=true;return material;
        }
        [MenuItem("Realm of Ashes/Stvor/Repair reservoir regional soil")]
        public static void RepairReservoirSoil()
        {
            Directory.CreateDirectory(RepairOutput);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"requires Edit mode");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)Need(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty,"save user scene first");
                RoaSectorSurface.ReloadAuthoredCatalog();string path=KromkaLocationSceneCatalog.WorldMapScenePath;
                if(!File.Exists(RepairOutput+"/before-global.unity"))File.Copy(path,RepairOutput+"/before-global.unity");var scene=EditorSceneManager.OpenScene(path);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var rows=new JArray();var before=new System.Collections.Generic.Dictionary<string,JObject>();
                foreach(var a in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Where(a=>SoilRepairZones.Contains(a.name.Replace("_LocalAppearance",""))))
                {
                    string id=a.name.Replace("_LocalAppearance","");before[id]=JObject.Parse(Geometry(a.transform).ToString());var p=RoaSectorSurface.Find(id);var local=AssetDatabase.LoadAssetAtPath<Material>(Folder+"/"+id+".mat");
                    foreach(bool mobile in new[]{false,true})
                    {
                        string lod=mobile?"mobile":"desktop";var group=mobile?a.MobileDetail:a.DesktopDetail;var mesh=mobile?a.MobileGround:a.DesktopGround;var f=group.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.sharedMesh==mesh);var row=new JObject{["zoneId"]=id,["lod"]=lod};
                        var material=RegionalReservoirSoil(p,local,OverviewUV(f.sharedMesh,p),id+"-world-"+lod,row);Need(!ShaderUtil.ShaderHasError(material.shader),"regional shader error");f.GetComponent<MeshRenderer>().sharedMaterial=SaveAsset(material,Folder+"/"+id+"-world-"+lod+".mat");rows.Add(row);
                    }
                    Need(SameSavedGeometry(before[id],Geometry(a.transform)),"soil repair changed native geometry "+id);
                }
                Need(rows.Count==6,"three sectors / two LODs expected");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"global soil save failed");EditorSceneManager.OpenScene(path);
                foreach(var a in Object.FindAnyObjectByType<RoaUnityGlobalMapScene>().GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Where(a=>before.ContainsKey(a.name.Replace("_LocalAppearance",""))))Need(SameSavedGeometry(before[a.name.Replace("_LocalAppearance","")],Geometry(a.transform)),"saved native geometry changed");
                CaptureWorld();foreach(string file in Directory.GetFiles(Output,"world-reservoir-*.png"))File.Copy(file,RepairOutput+"/"+Path.GetFileName(file),true);
                File.WriteAllText(RepairOutput+"/soil-repaired.json",new JObject{["status"]="PASS",["rows"]=rows,["savedReloaded"]=true,["physicalGeometryAndLocalShoreMasksUnchanged"]=true}.ToString());
                Debug.Log("[RESERVOIR REPAIR] PASS regional soil, preserved sandy shore, saved/reloaded global PC/mobile");
            }
            catch(Exception e){File.WriteAllText(RepairOutput+"/soil-error.txt",e.ToString());Debug.LogException(e);}
        }
        [MenuItem("Realm of Ashes/Stvor/Inspect reservoir soil and boundary")]
        public static void InspectReservoirRepair()
        {
            Directory.CreateDirectory(RepairOutput);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"inspect in Edit mode");RoaSectorSurface.ReloadAuthoredCatalog();
                var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();Need(map!=null,"open the saved global map first");var rows=new JArray();
                foreach(string id in Zones())
                {
                    var local=AssetDatabase.LoadAssetAtPath<Material>(Folder+"/"+id+".mat");var a=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(s=>s.name==id+"_LocalAppearance");var mask=Read(local.GetTexture("_RiverBankMask"),true);var pixels=mask.GetPixels32();
                    var row=new JObject{["zoneId"]=id,["local"]=MaterialEvidence(local),["shorePixels"]=pixels.Count(p=>p.b>0),["maskPixels"]=pixels.Length,["shoreMaskSHA256"]=SHA(mask.GetRawTextureData()),["world"]=new JArray()};Object.DestroyImmediate(mask);
                    foreach(bool mobile in new[]{false,true})
                    {
                        var group=mobile?a.MobileDetail:a.DesktopDetail;var mesh=mobile?a.MobileGround:a.DesktopGround;var r=group.GetComponentsInChildren<MeshFilter>(true).Single(f=>f.sharedMesh==mesh).GetComponent<MeshRenderer>();var m=MaterialEvidence(r.sharedMaterial);m["mobile"]=mobile;((JArray)row["world"]).Add(m);
                    }
                    rows.Add(row);
                }
                File.WriteAllText(RepairOutput+"/soil-before.json",new JObject{["status"]="DIAGNOSTIC",["scenesDirty"]=UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty,["rows"]=rows}.ToString());
                Debug.Log("[RESERVOIR REPAIR] Read-only soil evidence saved");
            }
            catch(Exception e){File.WriteAllText(RepairOutput+"/inspect-error.txt",e.ToString());Debug.LogException(e);}
        }
        static JObject MaterialEvidence(Material m)
        {
            var result=new JObject{["name"]=m.name,["path"]=AssetDatabase.GetAssetPath(m),["shader"]=m.shader.name};
            foreach(string key in new[]{"_BaseMap","_GroundAlbedo","_RiverBankMask","_ShoreOverviewAlbedo","_ShoreOverlay","_MacroAlbedo","_MainTex"})if(m.HasProperty(key))result[key]=AssetDatabase.GetAssetPath(m.GetTexture(key));
            foreach(string key in new[]{"_BaseColor","_GroundTint","_MacroMean"})if(m.HasProperty(key)){var c=m.GetColor(key);result[key]=new JArray(c.r,c.g,c.b,c.a);}
            foreach(string key in new[]{"_MacroStrength","_ShoreOverviewReady","_ShoreOverlayEnabled"})if(m.HasProperty(key))result[key]=m.GetFloat(key);return result;
        }
    }
}
#endif
