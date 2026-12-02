#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaStvorStreetFinish
    {
        const string ScenePath = "Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string Output = "Logs/StvorStreetFinish";
        const string Art = "Assets/Art/Kromka/StvorStreetFinish";
        const string Details = "StreetFacadeContacts";
        static readonly HashSet<string> CivicStone = new HashSet<string> { "MasonryWall", "MasonryCornice", "WindowSill", "GroundedPlinth", "AccessibleEntranceRamp", "MedicalCross" };
        public static void ApplyAndCheck()
        {
            Apply();
            Environment.SetEnvironmentVariable("ROA_STREET_FINISH_REVIEW", "1");
            RoaStvorBank.RunBankBatch();
        }
        public static void Apply()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play before authoring");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Preserve unsaved scenes first");
            Directory.CreateDirectory(Output); Directory.CreateDirectory(Art); AssetDatabase.Refresh();
            string backup = Output + "/before-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"); Directory.CreateDirectory(backup);
            File.Copy(ScenePath, backup + "/sluiceCity.unity");
            foreach (var file in Directory.GetFiles(Art)) File.Copy(file, backup + "/" + Path.GetFileName(file));
            var scene = EditorSceneManager.OpenScene(ScenePath);
            var location = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var physics = typeof(RoaStvorVisualPilot).GetMethod("PhysicalState", BindingFlags.NonPublic | BindingFlags.Static);
            string before = BodyState(location, physics);
            var imported = location.GetComponentsInChildren<MeshFilter>(true).Where(f => AssetDatabase.GetAssetPath(f.sharedMesh).EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(f => f, f => (f.sharedMesh, f.transform.localScale));
            var source = AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/StvorVisualPilot/Formwork_concrete.mat");
            Need(source != null, "Accepted concrete source missing");
            // Unity uses the file stem as the material name on first CreateAsset. Normalize only
            // our own saved derivatives so repeated authoring still selects the original finish.
            foreach(string materialPath in Directory.GetFiles(Art,"*.mat"))
            {
                var material=AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                if(material==null||!material.name.StartsWith("Street_",StringComparison.Ordinal))continue;
                string stem=Path.GetFileNameWithoutExtension(materialPath);
                foreach(var owner in location.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true))
                {
                    string prefix="Street_"+owner.StableObjectId+"_";
                    if(!stem.StartsWith(prefix,StringComparison.Ordinal))continue;
                    string suffix=stem.Substring(prefix.Length);
                    if(suffix.StartsWith("Exterior_roof_Metal_"))suffix=suffix.Replace("Exterior_roof_Metal_seams_","Exterior roof Metal seams ").Replace("Exterior_roof_Metal_","Exterior roof Metal ");
                    else if(suffix.StartsWith("Exterior_concrete_"))suffix=suffix.Replace("Exterior_concrete_","Exterior concrete ");
                    else if(suffix.StartsWith("atlas_"))suffix="atlas "+suffix.Substring(6);
                    material.name="Street "+owner.StableObjectId+" "+suffix;EditorUtility.SetDirty(material);break;
                }
            }
            var rows = new JArray();
            foreach (var item in location.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true))
            {
                string id = item.StableObjectId;
                bool civic = id == "stvor_townhall" || id == "stvor_clinic";
                bool service = id.StartsWith("stvor_infra_checkpoint_", StringComparison.Ordinal) || id == "stvor_infra_powerhouse";
                bool native = id == "stvor_warehouse" || id.StartsWith("home_", StringComparison.Ordinal)
                    || id == "city_detail_control_post" || id == "stvor_dress_shift_trailer";
                if (!civic && !service && !native && id != "stvor_bank_entrance") continue;
                var renderers = item.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.sharedMaterial != null).ToArray();
                int changed = 0;
                foreach (var r in renderers)
                {
                    var original = r.sharedMaterial;
                    bool atlas = native && original.name.Contains("PolygonApocalypse_01_A") && (r.name.StartsWith("SM_Bld_", StringComparison.Ordinal) || r.name == "StvorWarehouseRoof");
                    bool stone = (civic && ((id == "stvor_clinic" && CivicStone.Contains(r.name)) || r.name == "MasonryCornice" || r.name == "WindowSill" || r.name == "GroundedPlinth"
                        || original.name.Contains("StvorCivicPlaster") || original.name=="Street "+id+" concrete"))
                        || (service && (original.name.Contains("Stvor dry block concrete") || original.name=="Street "+id+" concrete"));
                    bool brick = id == "stvor_townhall" && r.name == "MasonryWall";
                    bool entry = id == "stvor_bank_entrance" && original.name.Contains("Exterior concrete");
                    bool roof = civic && original.name.Contains("Exterior roof Metal");
                    if (!atlas && !stone && !brick && !entry && !roof) continue;
                    // Keep atlas and original UVs intact. Separate materials are scoped to one building/finish.
                    string originalName=original.name.StartsWith("Street "+id+" ",StringComparison.Ordinal)?original.name.Substring(("Street "+id+" ").Length):original.name;
                    string kind = atlas ? (originalName.StartsWith("atlas ")?originalName:"atlas " + originalName) : brick ? "brick" : roof ? originalName : entry ? originalName : "concrete";
                    Material m = Saved("Street " + id + " " + kind, stone ? source : original,
                        brick ? "Kromka/CivicBrickFinish" : RoaStvorExteriorFinish.ShaderName);
                    Need(m.shader != null && !ShaderUtil.ShaderHasError(m.shader), "Facade shader import failed");
                    float floor = item.transform.position.y, eaves = floor + (service ? 2.7f : 2.93f);
                    m.SetVector("_AuthoredFrame", new Vector4(0, 0, 0, 1));
                    m.SetVector("_FacadeRange", new Vector4(floor, eaves, 1, .62f));
                    if (brick) { m.SetColor("_BaseColor", new Color(.34f,.195f,.125f)); m.SetColor("_Mortar", new Color(.29f,.245f,.205f)); }
                    else if (stone)
                    {
                        m.SetFloat("_AtlasMode",0);m.SetFloat("_WorldGrain",1);m.SetFloat("_FloorMode",0);m.SetFloat("_RoofMode",0);
                        m.SetColor("_BaseColor",new Color(.43f,.425f,.395f));m.SetFloat("_TextureStrength",.55f);m.SetFloat("_BumpScale",.18f);
                        m.SetFloat("_Smoothness",.19f);m.SetFloat("_Metallic",0);
                        m.SetVector("_PanelOrigin",item.transform.position);m.SetVector("_PanelSize",new Vector4(1.25f,1.25f,0,0));
                        var walls=renderers.Where(x=>x.name=="MasonryWall"||x.sharedMaterial.name.Contains("Stvor dry block concrete")||x.sharedMaterial.name=="Street "+id+" concrete").ToArray();
                        var b=walls.Length>0?walls[0].bounds:r.bounds;foreach(var w in walls.Skip(1))b.Encapsulate(w.bounds);
                        m.SetVector("_BoundsMin",b.min);m.SetVector("_BoundsMax",b.max);
                    }
                    else if (atlas)
                    {
                        m.SetFloat("_AtlasMode",1);m.SetFloat("_FloorMode",0);m.SetFloat("_RoofMode",0);m.SetFloat("_Smoothness",.16f);m.SetFloat("_Metallic",0);
                        string albedo=original.HasProperty("_Albedo_Map")?"_Albedo_Map":"_BaseMap";
                        Need(original.HasProperty(albedo)&&original.GetTexture(albedo)!=null,"Native atlas missing");
                        m.SetTexture("_BaseMap",original.GetTexture(albedo));
                        m.SetTextureScale("_BaseMap",original.GetTextureScale(albedo));m.SetTextureOffset("_BaseMap",original.GetTextureOffset(albedo));
                        float cutout=original.HasProperty("_AtlasCutout")?original.GetFloat("_AtlasCutout"):original.HasProperty("_AlphaClip")?original.GetFloat("_AlphaClip"):0;
                        m.SetFloat("_AtlasCutout",cutout);if(cutout>.5f)m.EnableKeyword("_ALPHATEST_ON");
                        Need(m.GetTexture("_BaseMap")==original.GetTexture(albedo),"Atlas texture changed");
                    }
                    else if (entry) { m.SetFloat("_BumpScale",.26f); m.SetFloat("_TextureStrength",.62f); }
                    EditorUtility.SetDirty(m);r.sharedMaterial=m;Record(r);changed++;
                }
                if(civic) WindowContacts(item.transform);
                rows.Add(new JObject { ["id"]=id,["changedRenderers"]=changed,["nativeAtlasPreserved"]=native });
            }
            Need(rows.Count>=14,"Building coverage changed; inspect inventory");
            foreach(var pair in imported)Need(pair.Key.sharedMesh==pair.Value.Item1 && pair.Key.transform.localScale==pair.Value.Item2,"Imported mesh or authored scale changed");
            Need(BodyState(location,physics)==before,"Gameplay geometry changed");
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"Scene save failed");
            scene=EditorSceneManager.OpenScene(ScenePath);location=scene.GetRootGameObjects().SelectMany(o=>o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            Need(BodyState(location,physics)==before,"Reload changed gameplay geometry");
            File.WriteAllText(Output+"/apply.json",new JObject{["status"]="SAVED_RELOADED_RUNTIME_REVIEW_PENDING",["buildings"]=rows,["gameplayGeometryPreserved"]=true,["importedMeshesAndScalesPreserved"]=true,["backup"]=backup}.ToString());
        }
        static Material Saved(string name,Material source,string shaderName)
        {
            string path=Art+"/"+name.Replace(' ','_')+".mat";
            var shader=Shader.Find(shaderName);Need(shader!=null&&!ShaderUtil.ShaderHasError(shader),"Facade shader unavailable");
            // Create directly with the destination shader: importing a temporary Synty ShaderGraph
            // clone invokes URP's material upgrader before the shader can be replaced.
            var candidate=new Material(shader){name=name};candidate.CopyPropertiesFromMaterial(source);
            candidate.shaderKeywords=Array.Empty<string>();candidate.SetOverrideTag("RenderType","Opaque");candidate.renderQueue=-1;
            var saved=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(saved==null){AssetDatabase.CreateAsset(candidate,path);candidate.name=name;EditorUtility.SetDirty(candidate);return candidate;}
            EditorUtility.CopySerialized(candidate,saved);Object.DestroyImmediate(candidate);return saved;
        }
        static void Record(Object o){EditorUtility.SetDirty(o);if(PrefabUtility.IsPartOfPrefabInstance(o))PrefabUtility.RecordPrefabInstancePropertyModifications(o);}
        static void Need(bool valid,string message){if(!valid)throw new InvalidOperationException("Street finish: "+message);}
        static string BodyState(RoaUnityLocationScene location,MethodInfo physical)
        {
            foreach(var t in location.GetComponentsInChildren<Transform>(true).Where(t=>t.name==Details))
                Need(t.GetComponentsInChildren<Collider>(true).Length==0,"Decorative contact has a collider");
            var rows=JArray.Parse((string)physical.Invoke(null,new object[]{location}));
            return new JArray(rows.Where(r=>!r.Value<string>("path").EndsWith("/"+Details,StringComparison.Ordinal))).ToString();
        }
        static void WindowContacts(Transform building)
        {
            var old=building.Find(Details);if(old!=null)Object.DestroyImmediate(old.gameObject);
            var root=new GameObject(Details);root.transform.SetParent(building,false);
            var vertices=new List<Vector3>();var colors=new List<Color>();var indices=new List<int>();
            void Strip(Vector3 a,Vector3 b,Vector3 outward)
            {
                int k=vertices.Count;vertices.AddRange(new[]{a,b,b+outward,a+outward}.Select(root.transform.InverseTransformPoint));
                colors.AddRange(new[]{new Color(.09f,.08f,.065f,.24f),new Color(.09f,.08f,.065f,.24f),new Color(.09f,.08f,.065f,0),new Color(.09f,.08f,.065f,0)});
                indices.AddRange(new[]{k,k+1,k+2,k,k+2,k+3});
            }
            foreach(var r in building.GetComponentsInChildren<MeshRenderer>().Where(r=>r.name=="WindowFrame"||r.name=="WindowSill"||r.name=="WindowLintel"||r.name=="EntranceJamb"||r.name=="EntranceLintel"))
            {
                Bounds b=r.bounds;Vector3 delta=b.center-building.position;
                bool xFace=Mathf.Abs(delta.x)>(building.name=="stvor_townhall"?6f:3.6f);
                Vector3 normal=xFace?Vector3.right*Mathf.Sign(delta.x):Vector3.forward*Mathf.Sign(delta.z);
                Vector3 u=xFace?Vector3.forward:Vector3.right;
                // The 25 cm wall body ends 12.5 cm from its centre, behind the 36 cm frame.
                Vector3 center=b.center+normal*.128f;
                float half=Vector3.Dot(b.extents,new Vector3(Mathf.Abs(u.x),0,Mathf.Abs(u.z)));
                Vector3 a=center-u*half-Vector3.up*b.extents.y,c=center+u*half+Vector3.up*b.extents.y;
                Strip(a,c-Vector3.up*b.size.y,Vector3.down*.055f);
                Strip(a,c-u*(half*2),-u*.045f);
                Strip(c,a+Vector3.up*b.size.y,Vector3.up*.045f);
                Strip(c,a+u*(half*2),u*.045f);
            }
            var mesh=new Mesh{name=Details+"_"+building.name};mesh.SetVertices(vertices);mesh.SetColors(colors);mesh.SetTriangles(indices,0);mesh.RecalculateBounds();
            string path=Art+"/"+mesh.name+".asset";var prior=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(prior==null)AssetDatabase.CreateAsset(mesh,path);else{EditorUtility.CopySerialized(mesh,prior);Object.DestroyImmediate(mesh);mesh=prior;EditorUtility.SetDirty(mesh);}
            root.AddComponent<MeshFilter>().sharedMesh=mesh;var mr=root.AddComponent<MeshRenderer>();
            mr.sharedMaterial=AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/StvorVisualPilot/StaticContact.mat");
            Need(mr.sharedMaterial!=null,"Accepted contact material missing");mr.shadowCastingMode=ShadowCastingMode.Off;
        }
        public static void Inspect()
        {
            Directory.CreateDirectory(Output);
            var scene = EditorSceneManager.OpenScene(ScenePath);
            var location = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var rows = new JArray();
            foreach (var item in location.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true))
            {
                var renderers = item.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.sharedMaterial != null).ToArray();
                if (renderers.Length == 0) continue;
                var bounds = renderers[0].bounds;
                foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
                if (bounds.size.y < 2 || Mathf.Max(bounds.size.x, bounds.size.z) < 3) continue;
                rows.Add(new JObject { ["id"] = item.StableObjectId, ["name"] = item.name,
                    ["center"] = JsonUtility.ToJson(bounds.center), ["size"] = JsonUtility.ToJson(bounds.size),
                    ["materials"] = new JArray(renderers.Select(r => r.sharedMaterial.name).Distinct()),
                    ["parts"] = new JArray(renderers.Select(r => r.name).Distinct()) });
            }
            File.WriteAllText(Output + "/inventory.json", rows.ToString());
        }
    }
}
#endif
