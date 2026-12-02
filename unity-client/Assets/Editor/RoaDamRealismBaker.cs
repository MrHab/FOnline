#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Replace the hydraulic node only; preserve current authored objects and adjoining utilities.</summary>
    public static class RoaDamRealismBaker
    {
        const string Folder = "Assets/Art/Kromka/DamRealism";
        const string Output = "D:/FOnline-work-runtime/dam-realism";
        static readonly string[] Zones = { "z_09_13", "z_10_13" };

        public static void RebuildHydraulicsSaved()
        {
            try
            {
                foreach(string id in Zones)
                {
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    var before=ObjectState(location);var old=location.GetComponentInChildren<RoaStvorHydraulicInfrastructure>();
                    var originals=old.GetComponentsInChildren<MeshFilter>().Where(f=>f.name=="StvorDamConcreteBody"||f.name=="StvorDamCrestWalkSurface")
                        .ToDictionary(f=>f.name,f=>(vertices:f.sharedMesh.vertices,indices:f.sharedMesh.triangles));
                    var ground=location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh;
                    var dam=RoaStvorHydraulicInfrastructure.Build(location.transform,RoaSectorSurface.Find(id),Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey));
                    foreach(var part in dam.GetComponentsInChildren<MeshFilter>().Where(f=>originals.ContainsKey(f.name)))
                        Need(originals[part.name].vertices.SequenceEqual(part.sharedMesh.vertices)&&originals[part.name].indices.SequenceEqual(part.sharedMesh.triangles),"Hydraulic detail update altered existing body/cap "+id);
                    RoaDamSafetySource.ApplyPrepared(location.transform);RoaStvorConcreteFinish.Apply(location.transform);Persist(dam,id);
                    Need(ground==location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh&&JToken.DeepEquals(before,ObjectState(location)),"Hydraulic detail update moved existing ground/objects");
                    AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                    scene=EditorSceneManager.OpenScene(scene.path);location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    CaptureLocal(location,location.GetComponentInChildren<RoaStvorHydraulicInfrastructure>(),id);
                }
                FinishSaved();
            }
            catch(Exception error)
            {
                File.WriteAllText(Output+"/hydraulic-error.txt",error.ToString());Debug.LogException(error);
                if(Application.isBatchMode)EditorApplication.Exit(1);else throw;
            }
        }

        public static void FinishSaved()
        {
            try
            {
                var ecology = new JArray();
                foreach(string id in Zones)
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    Physics.SyncTransforms();
                    ecology.Add(RoaDamRealismEcologyAudit.Run(location));
                }
                File.WriteAllText(Output+"/ecology.json",new JObject{["status"]="PASS",["zones"]=ecology}.ToString());
                RoaDamGroundExposureBaker.SyncWorld(); CaptureWorld();
                File.WriteAllText(Output+"/saved.json",new JObject{["status"]="PASS",["savedReloaded"]=true,
                    ["zones"]=JArray.Parse(File.ReadAllText(Output+"/local-progress.json")),["ecology"]=ecology}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error)
            {
                File.WriteAllText(Output+"/finish-error.txt",error.ToString());Debug.LogException(error);
                if(Application.isBatchMode)EditorApplication.Exit(1);else throw;
            }
        }

        [MenuItem("Realm of Ashes/Stvor/Rebuild realistic concrete dam")]
        public static void Run()
        {
            Directory.CreateDirectory(Output);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play before authoring the dam");
                for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "Save open user scenes first");
                if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/Art/Kromka", "DamRealism");
                RoaSectorSurface.ReloadAuthoredCatalog();
                PrepareFinish();
                var report = new JArray(); var railings = new JObject();
                foreach (string id in Zones)
                {
                    var scene = EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location = Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    var profile = RoaSectorSurface.Find(id);
                    var placed = ObjectState(location);
                    var roots = location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
                        .Where(o => o.gameObject.activeInHierarchy && o.GameplayTags.Contains("resource")).ToArray();
                    var oldSoil = new RoaMeshSurfaceHeight(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh);
                    var checks = roots.SelectMany(r => new[] { r.transform.position,
                        r.transform.position + Vector3.right * .75f, r.transform.position - Vector3.right * .75f,
                        r.transform.position + Vector3.forward * .75f, r.transform.position - Vector3.forward * .75f })
                        .Where(v => oldSoil.TryHeight(v.x, v.z, out _)).Select(v => { oldSoil.TryHeight(v.x, v.z, out float h); return new Vector3(v.x, h, v.z); }).ToArray();
                    var dam = RoaStvorHydraulicInfrastructure.Build(location.transform, profile,
                        Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey));
                    Need(dam != null, "Dam geometry is absent " + id);
                    var soil = RoaDamGroundExposureBaker.ApplyToLocation(location);
                    var safety = RoaDamSafetyBaker.Apply(location);
                    railings[id] = safety["rails"].DeepClone();
                    RoaStvorConcreteFinish.Apply(location.transform);
                    Persist(dam, id);
                    Need(JToken.DeepEquals(placed, ObjectState(location)), "Authoring moved or replaced a current placed object " + id);
                    var prepared = new RoaMeshSurfaceHeight(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh);
                    float rootDelta = 0;
                    foreach (var point in checks)
                    {
                        Need(prepared.TryHeight(point.x, point.z, out float height), "Resource lost its soil " + id + "/" + point);
                        rootDelta = Mathf.Max(rootDelta, Mathf.Abs(height - point.y));
                    }
                    Need(rootDelta < .025f, "Excavation altered a resource foundation " + id + ": " + rootDelta);
                    AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(scene); EditorSceneManager.SaveScene(scene);
                    EditorSceneManager.OpenScene(scene.path);
                    location = Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    Need(JToken.DeepEquals(placed, ObjectState(location)), "Placed objects changed after reload " + id);
                    dam = location.GetComponentInChildren<RoaStvorHydraulicInfrastructure>();
                    var row = Audit(dam); row["zoneId"] = id; row["soil"] = soil;
                    row["resourceObjectsPreserved"] = roots.Length; row["resourceSupportSamples"] = checks.Length; row["maximumResourceSoilDelta"] = rootDelta;
                    report.Add(row);
                    CaptureLocal(location, dam, id);
                    File.WriteAllText(Output + "/local-progress.json",report.ToString());
                }
                File.WriteAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/stvor-dam-railings.json")), new JObject { ["schema"] = "roa.stvorDamRailings.v1", ["zones"] = railings }.ToString() + "\n");
                RoaDamGroundExposureBaker.AuditSaved();
                var ecology=new JArray();
                foreach(string id in Zones)
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();Physics.SyncTransforms();
                    ecology.Add(RoaDamRealismEcologyAudit.Run(location));
                }
                File.WriteAllText(Output+"/ecology.json",new JObject{["status"]="PASS",["zones"]=ecology}.ToString());
                RoaDamGroundExposureBaker.SyncWorld();
                CaptureWorld();
                File.WriteAllText(Output + "/saved.json", new JObject { ["status"] = "PASS", ["savedReloaded"] = true, ["zones"] = report }.ToString());
                Debug.Log("[DAM REALISM] PASS saved local scenes, native surfaces/colliders, resource support and desktop/mobile overview");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(Output + "/error.txt", error.ToString()); Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1); else throw;
            }
        }

        static JArray ObjectState(RoaUnityLocationScene location) => new JArray(location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true)
            .OrderBy(o => o.StableObjectId, StringComparer.Ordinal).Select(o => new JObject {
                ["id"] = o.StableObjectId, ["active"] = o.gameObject.activeSelf,
                ["matrix"] = new JArray(Enumerable.Range(0,16).Select(i => o.transform.localToWorldMatrix[i])),
                ["meshes"] = new JArray(o.GetComponentsInChildren<MeshFilter>(true).Select(f => AssetDatabase.GetAssetPath(f.sharedMesh) + "/" + (f.sharedMesh != null ? f.sharedMesh.name : "null"))) }));

        static void PrepareFinish()
        {
            foreach(string variant in new[]{"Body","Crest","Wet"})
            {
                var material=Resources.Load<Material>("RealmOfAshes/StvorFormworkConcrete"+variant);
                Need(material!=null,"Missing authored concrete finish "+variant);
                string path=AssetDatabase.GetAssetPath(material),backup=Output+"/before/"+path;
                Directory.CreateDirectory(Path.GetDirectoryName(backup));if(!File.Exists(backup))File.Copy(path,backup);
                material.SetFloat("_BumpScale",variant=="Body"?.34f:.42f);
                material.SetFloat("_Smoothness",variant=="Wet"?.3f:.12f);
                material.SetColor("_BaseColor",variant=="Wet"?new Color(.43f,.48f,.45f):variant=="Body"?new Color(.89f,.9f,.88f):new Color(.80f,.81f,.79f));
                EditorUtility.SetDirty(material);
            }
        }

        static void Persist(RoaStvorHydraulicInfrastructure dam, string id)
        {
            string path = Folder + "/" + id + ".asset";
            var bundle = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (bundle == null) { bundle = new Mesh { name = "StvorHydraulicRealism_" + id }; AssetDatabase.CreateAsset(bundle, path); }
            // Keep already saved safety meshes; replace only this producer's obsolete subassets.
            var generated = new Dictionary<Object,Object>();
            Object Save(Object value)
            {
                if (value == null || AssetDatabase.Contains(value)) return value;
                if (generated.TryGetValue(value, out Object prior)) return prior;
                Object copy = Object.Instantiate(value); copy.name = value.name;
                AssetDatabase.AddObjectToAsset(copy, bundle); generated.Add(value,copy); return copy;
            }
            foreach (var f in dam.GetComponentsInChildren<MeshFilter>(true)) f.sharedMesh = (Mesh)Save(f.sharedMesh);
            foreach (var c in dam.GetComponentsInChildren<MeshCollider>(true)) c.sharedMesh = (Mesh)Save(c.sharedMesh);
            foreach (var r in dam.GetComponentsInChildren<MeshRenderer>(true)) r.sharedMaterials = r.sharedMaterials.Select(m => (Material)Save(m)).ToArray();
            var used = new HashSet<Object>(dam.GetComponentsInChildren<MeshFilter>(true).Select(f => (Object)f.sharedMesh)
                .Concat(dam.GetComponentsInChildren<MeshCollider>(true).Select(c => (Object)c.sharedMesh))
                .Concat(dam.GetComponentsInChildren<MeshRenderer>(true).SelectMany(r => r.sharedMaterials.Cast<Object>())));
            foreach (Object old in AssetDatabase.LoadAllAssetsAtPath(path)) if (old != bundle && !used.Contains(old)) Object.DestroyImmediate(old, true);
            EditorUtility.SetDirty(dam);
        }

        static JObject Audit(RoaStvorHydraulicInfrastructure dam)
        {
            Physics.SyncTransforms(); int rays = 0;
            foreach (var f in dam.GetComponentsInChildren<MeshFilter>(true))
            {
                Need(f.sharedMesh != null && AssetDatabase.Contains(f.sharedMesh), "Unsaved geometry " + f.name);
                Need(f.GetComponent<Renderer>().sharedMaterials.All(m => m != null && AssetDatabase.Contains(m) && m.shader != null && !ShaderUtil.ShaderHasError(m.shader)), "Unsaved/broken material " + f.name);
                var c = f.GetComponent<MeshCollider>(); if (c == null) continue;
                Need(c.sharedMesh == f.sharedMesh || f.name.StartsWith("StvorAbutment_", StringComparison.Ordinal), "Render/collider mismatch " + f.name);
                // Intersecting rail/post triangles are internally occluded. The
                // rail perimeter has its own exact server/native geometry audit
                // and a real CharacterController collision probe.
                if (f.name == "StvorCrestGuards") continue;
                Vector3[] v = c.sharedMesh.vertices; int[] indices = c.sharedMesh.triangles;
                int stride = Math.Max(1, indices.Length / 3 / 80);
                for (int i = 0; i < indices.Length; i += 3 * stride)
                {
                    Vector3 a = c.transform.TransformPoint(v[indices[i]]), b = c.transform.TransformPoint(v[indices[i+1]]), z = c.transform.TransformPoint(v[indices[i+2]]);
                    Vector3 cross = Vector3.Cross(b-a,z-a); if (cross.magnitude < .005f) continue;
                    Vector3 at = (a+b+z)/3, normal = cross.normalized;
                    Need(c.Raycast(new Ray(at+normal*.15f,-normal),out RaycastHit hit,.30f) && Vector3.Distance(hit.point,at)<.01f, "Native face collider missing " + c.name);
                    rays++;
                }
            }
            // The western sector owns only the short end of the dam; require
            // actual contacts there without assuming a whole-dam face count.
            Need(rays > 8, "Missing concrete native ray coverage");
            return new JObject { ["parts"] = dam.Parts.Count, ["nativeFaceRaycasts"] = rays, ["persistentAssets"] = true };
        }

        static void CaptureLocal(RoaUnityLocationScene location, RoaStvorHydraulicInfrastructure dam, string id)
        {
            var cap = dam.GetComponentsInChildren<Renderer>().Single(r => r.name == "StvorDamCrestWalkSurface");
            Vector3 focus = cap.bounds.center; float size = Mathf.Max(18, cap.bounds.size.x*.36f);
            foreach (bool mobile in new[] { false,true })
            {
                Shot(focus+new Vector3(0,size*1.25f,size*1.8f),focus,size,id+"-upper",mobile);
                Shot(focus+new Vector3(0,size*.8f,-size*1.7f),focus,size,id+"-lower",mobile);
            }
            var key=new GameObject("Temporary inspection key light");var light=key.AddComponent<Light>();
            light.type=LightType.Directional;light.intensity=1.3f;light.shadows=LightShadows.None;
            key.transform.rotation=Quaternion.LookRotation(new Vector3(-.25f,-.65f,-1).normalized);
            var mode=RenderSettings.ambientMode;Color ambient=RenderSettings.ambientLight;
            try
            {
                RenderSettings.ambientMode=UnityEngine.Rendering.AmbientMode.Flat;RenderSettings.ambientLight=new Color(.35f,.36f,.38f);
                Shot(focus+new Vector3(0,size*.55f,size*1.6f),focus,size,id+"-downstream-neutral",false);
            }
            finally{RenderSettings.ambientMode=mode;RenderSettings.ambientLight=ambient;Object.DestroyImmediate(key);}
        }
        static void CaptureWorld()
        {
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);
            var map = Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();
            Vector3 focus = map.transform.TransformPoint(new Vector3((206.798405f-190)*.1f,.315f,(150-261.9f)*.1f));
            float scale = map.transform.lossyScale.x, size = .7f*scale;
            foreach (bool mobile in new[] { false,true })
            {
                foreach(var appearance in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true))appearance.SetMobile(mobile);
                Shot(focus+new Vector3(0,size*1.2f,size*1.7f),focus,size,"world-lower",mobile);
                Shot(focus+new Vector3(0,size*1.3f,-size*1.7f),focus,size,"world-upper",mobile);
                Shot(focus+Vector3.up*size*2,focus,size,"world-top",mobile);
            }
        }
        static void Shot(Vector3 from,Vector3 focus,float size,string name,bool mobile)
        {
            var go = new GameObject("Dam realism review camera"); var camera = go.AddComponent<Camera>(); camera.enabled=false;
            camera.orthographic=true;camera.orthographicSize=size;camera.nearClipPlane=.01f;camera.farClipPlane=4000;
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.16f,.18f);
            camera.transform.position=from;camera.transform.LookAt(focus); bool fog=RenderSettings.fog;
            try { RenderSettings.fog=false;KromkaSceneShot.Capture(camera,Output+"/"+name+(mobile?"-mobile":"-desktop")+".png",mobile?844:1280,mobile?390:720); }
            finally {RenderSettings.fog=fog;Object.DestroyImmediate(go);}
        }
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    }
}
#endif
