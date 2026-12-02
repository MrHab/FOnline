#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Changes only road paint on the installed surface. No RestoreSource, terrain
    // projection, source pose export, asset deletion or collider replacement.
    public static class RoaRoadNetworkBaker
    {
        const string Work="D:/FOnline-work-runtime/road-network-oct25",Folder="Assets/Art/Kromka/RoadNetwork";
        static readonly string[] Ids={"z_04_12","z_08_08","z_09_11","z_15_02"};
        static readonly Dictionary<Object,Object> Saved=new Dictionary<Object,Object>();
        static Mesh bundle;static int part;static string owner;
        static string Sha(byte[] bytes){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static string Geometry(RoaUnityLocationScene scene)
        {
            using(var stream=new MemoryStream())using(var w=new BinaryWriter(stream))
            {
                foreach(var t in scene.GetComponentsInChildren<Transform>(true)){w.Write(t.name);w.Write(t.gameObject.activeSelf);foreach(float f in new[]{t.localPosition.x,t.localPosition.y,t.localPosition.z,t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w,t.localScale.x,t.localScale.y,t.localScale.z})w.Write(f);}
                foreach(var c in scene.GetComponentsInChildren<Collider>(true)){w.Write(c.name);w.Write(c.GetType().Name);w.Write(c.enabled);w.Write(c.isTrigger);w.Write(c.gameObject.layer);if(c is MeshCollider mc)Mesh(mc.sharedMesh);else if(c is BoxCollider bc){V(bc.center);V(bc.size);}else if(c is SphereCollider sc){V(sc.center);w.Write(sc.radius);}else if(c is CapsuleCollider cc){V(cc.center);w.Write(cc.radius);w.Write(cc.height);w.Write(cc.direction);}}
                foreach(var f in scene.GetComponentsInChildren<MeshFilter>(true)){w.Write(f.name);Mesh(f.sharedMesh);}
                void V(Vector3 v){w.Write(v.x);w.Write(v.y);w.Write(v.z);}
                void Mesh(Mesh m){w.Write(m!=null);if(m==null)return;if(!m.isReadable){w.Write(AssetDatabase.GetAssetPath(m));w.Write(m.vertexCount);return;}foreach(var v in m.vertices)V(v);foreach(var i in m.triangles)w.Write(i);}
                w.Flush();return Sha(stream.ToArray());
            }
        }
        static void VerifyGround(RoaUnityLocationScene location,JObject packet)
        {
            var r=location.GroundRenderer;var mesh=r.GetComponent<MeshCollider>()?.sharedMesh??r.GetComponent<MeshFilter>().sharedMesh;
            var vertices=mesh.vertices;var expected=(JArray)packet["vertices"];if(vertices.Length!=expected.Count)throw new InvalidOperationException("Surveyed native vertex count changed");
            for(int i=0;i<vertices.Length;i++){var v=location.transform.InverseTransformPoint(r.transform.TransformPoint(vertices[i]));var a=(JArray)expected[i];if(v.x!=a[0].Value<float>()||v.y!=a[1].Value<float>()||v.z!=a[2].Value<float>())throw new InvalidOperationException("Surveyed native ground changed "+location.LocationId+" vertex "+i);}
            if(!mesh.triangles.SequenceEqual(((JArray)packet["indices"]).Values<int>()))throw new InvalidOperationException("Surveyed collider topology changed");
        }
        static Object Persist(Object source)
        {
            if(source==null||AssetDatabase.Contains(source))return source;if(Saved.TryGetValue(source,out var old))return old;
            if(source is Texture2D texture){string path=Folder+"/"+owner+"_"+(++part)+".png";File.WriteAllBytes(path,texture.EncodeToPNG());AssetDatabase.ImportAsset(path);var importer=(TextureImporter)AssetImporter.GetAtPath(path);importer.sRGBTexture=texture.isDataSRGB;importer.mipmapEnabled=true;importer.wrapMode=texture.wrapMode;importer.maxTextureSize=Mathf.Max(texture.width,texture.height);importer.textureCompression=TextureImporterCompression.Compressed;importer.SaveAndReimport();var saved=AssetDatabase.LoadAssetAtPath<Texture2D>(path);Saved.Add(source,saved);return saved;}
            var copy=Object.Instantiate(source);copy.name=source.name+"_"+(++part);Saved.Add(source,copy);
            if(copy is Material material)foreach(string key in material.GetTexturePropertyNames())if(material.GetTexture(key) is Texture2D t)material.SetTexture(key,(Texture)Persist(t));
            AssetDatabase.AddObjectToAsset(copy,bundle);return copy;
        }
        public static void RunGoldenOverview()
        {
            var field=typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic);object original=field.GetValue(null);
            string selection=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS");
            try
            {
                if(EditorApplication.isPlaying)throw new InvalidOperationException("Exit Play before Golden overview bake");
                if(Environment.GetEnvironmentVariable("ROA_GOLDEN_SKIP_CAPTURE")!="1")RoaRoadNetworkMovementProbe.CaptureGoldenRuntime();
                var input=JObject.Parse(File.ReadAllText(Work+"/golden-overview-input.json"));
                if(input.Value<string>("selectedZone")!="z_10_10")throw new InvalidOperationException("Unexpected selected road cell");
                var raw=((JArray)input["profiles"]).OfType<JObject>().ToArray();
                var profiles=raw.Select(p=>p["roads"]!=null?RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None)):JsonUtility.FromJson<RoaSectorSurface.Profile>(p.ToString(Formatting.None))).ToDictionary(p=>p.locationId,StringComparer.Ordinal);
                if(profiles.Count!=197||profiles.Values.Count(p=>p.legacyDam)!=1)throw new InvalidOperationException("Incomplete Golden overview frames");
                var golden=profiles.Values.Single(p=>p.legacyDam);if(profiles.Values.Any(p=>Mathf.Abs(p.mapMinX-golden.mapMinX)<=golden.mapSpan&&Mathf.Abs(p.mapMinY-golden.mapMinY)<=golden.mapSpan&&p.roads==null))throw new InvalidOperationException("Boundary-height owner must have its complete canonical profile");
                var definition=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/zones/authored/z_10_10.json"))));
                if(definition.Value<string>("sectorSurfaceVersion")!=input.Value<string>("sourceHash"))throw new InvalidOperationException("Golden overview source epoch changed");
                field.SetValue(null,profiles);Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS","z_10_10");
                RoaWorldSurfaceBaker.Run(false);
                Debug.Log("[GOLDEN ROAD OVERVIEW] PASS one cell rebuilt, 196 saved roots retained");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally{field.SetValue(null,original);Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",selection);}
        }
        public static void Run()
        {
            try
            {
                if(EditorApplication.isPlaying)throw new InvalidOperationException("Exit Play before road painting");
                if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")))throw new InvalidOperationException("Road-only bake may not use preview reprojection");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var input=JObject.Parse(File.ReadAllText(Work+"/movement-profiles.json"));
                var profiles=((JArray)input["profiles"]).OfType<JObject>().Select(p=>RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p=>p.locationId,StringComparer.Ordinal);
                typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,profiles);
                var packets=File.ReadLines(Work+"/connection-ground.jsonl").Select(JObject.Parse).ToDictionary(p=>p.Value<string>("zoneId"));
                Directory.CreateDirectory(Path.Combine(Application.dataPath,"Art/Kromka/RoadNetwork"));AssetDatabase.Refresh();var report=new JArray();
                foreach(string id in Ids)
                {
                    owner=id;Saved.Clear();part=0;string scenePath=KromkaLocationSceneCatalog.ScenePath(id);
                    var previous=File.Exists(Work+"/paint-progress.json")?JArray.Parse(File.ReadAllText(Work+"/paint-progress.json")):new JArray();
                    if(previous.OfType<JObject>().Any(r=>r.Value<string>("zoneId")==id&&r.Value<string>("sourceHash")==input.Value<string>("sourceHash"))){report.Add(previous.OfType<JObject>().Single(r=>r.Value<string>("zoneId")==id));continue;}
                    var scene=EditorSceneManager.OpenScene(scenePath);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    VerifyGround(location,packets[id]);string geometry=Geometry(location);
                    if(location.GroundRenderer.GetComponent<RoaSectorSurface>()==null)throw new InvalidOperationException("Saved surface binding missing "+id);
                    string path=Folder+"/"+id+".asset";bundle=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    if(bundle==null){bundle=new Mesh{name="RoadPaintAssets_"+id};AssetDatabase.CreateAsset(bundle,path);}else part=AssetDatabase.LoadAllAssetsAtPath(path).Length;
                    var painterObject=new GameObject("RoadNetworkPainter");var painter=painterObject.AddComponent<RoaLocalTerrain>();
                    string defText=File.ReadAllText(Path.Combine(repository,"data/zones/authored/"+id+".json"));
                    if(JObject.Parse(defText).Value<string>("sectorSurfaceVersion")!=input.Value<string>("sourceHash"))throw new InvalidOperationException("Paint request source is stale");
                    painter.InitializeAuthoredSurface(JsonConvert.DeserializeObject<LocationDefinition>(defText),null,location.GroundRenderer);
                    if(Geometry(location)!=geometry)throw new InvalidOperationException("Road paint modified native geometry/poses "+id);
                    foreach(var f in location.GetComponentsInChildren<MeshFilter>(true))if(f.sharedMesh!=null&&!AssetDatabase.Contains(f.sharedMesh))f.sharedMesh=(Mesh)Persist(f.sharedMesh);
                    foreach(var c in location.GetComponentsInChildren<MeshCollider>(true))if(c.sharedMesh!=null&&!AssetDatabase.Contains(c.sharedMesh))c.sharedMesh=(Mesh)Persist(c.sharedMesh);
                    foreach(var r in location.GetComponentsInChildren<Renderer>(true))r.sharedMaterials=r.sharedMaterials.Select(m=>(Material)Persist(m)).ToArray();
                    Object.DestroyImmediate(painterObject);AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                    EditorSceneManager.OpenScene(scenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();VerifyGround(location,packets[id]);
                    if(Geometry(location)!=geometry)throw new InvalidOperationException("Saved road-only scene changed physical geometry "+id);
                    if(!AssetDatabase.Contains(location.GroundRenderer.sharedMaterial))throw new InvalidOperationException("Road material was not persisted");
                    report.Add(new JObject{["zoneId"]=id,["unchangedPhysicalGeometrySHA256"]=geometry,["sourceHash"]=input.Value<string>("sourceHash"),["savedAndReloaded"]=true});
                    File.WriteAllText(Work+"/paint-progress.json",report.ToString(Formatting.Indented));
                    Debug.Log("[ROAD ONLY BAKE] Saved and reloaded "+id+"; native meshes, colliders and all poses unchanged");EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();
                }
                File.WriteAllText(Work+"/paint-report.json",report.ToString(Formatting.Indented));
                Debug.Log("[ROAD ONLY BAKE] PASS");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
