using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaRoomSurfaceBaker
    {
        private const string Folder="Assets/Art/Kromka/RoomSurfaces";
        private static readonly Dictionary<Object,Object> Saved=new Dictionary<Object,Object>();
        private static Mesh _bundle;
        private static string _id;
        private static int _part;
        public static void Run()
        {
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var requested=(Environment.GetEnvironmentVariable("ROA_ROOM_IDS")??"").Split(',');
                JObject catalog=JObject.Parse(File.ReadAllText(Path.Combine(repository,"data/kromka/room-surfaces.json")));
                Directory.CreateDirectory(Path.Combine(Application.dataPath,"Art/Kromka/RoomSurfaces"));AssetDatabase.Refresh();
                foreach(JObject row in ((JArray)catalog["profiles"]).OfType<JObject>())
                {
                    _id=row.Value<string>("locationId");if(requested[0]!="" && !requested.Contains(_id))continue;
                    Saved.Clear();_part=0;
                    string file=Path.Combine(repository,"data/locations/"+_id+".json");JObject definition=JObject.Parse(File.ReadAllText(file));
                    Scene scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(_id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();RoaAuthoredIdentity.Configure(location,definition);RoaRoomSurface.RestoreSource(location.GroundRenderer);
                    var sourceRows=((JArray)definition["objects"]).OfType<JObject>().Where(o=>o["position"]!=null).ToDictionary(o=>o.Value<string>("id"),o=>o["roomSourcePosition"]?.DeepClone()??o["position"].DeepClone());
                    if(!RoaRoomSurface.Project(_id,location.GroundRenderer))throw new InvalidOperationException("Natural room projection missing "+_id);
                    var painterObject=new GameObject("RoomSurfaceBakePainter");SceneManager.MoveGameObjectToScene(painterObject,scene);
                    painterObject.AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(JsonConvert.DeserializeObject<LocationDefinition>(definition.ToString()),null,location.GroundRenderer);
                    string assetPath=Folder+"/"+_id+".asset";_bundle=AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
                    if(_bundle==null){_bundle=new Mesh{name="RoomSurfaceAssets_"+_id};AssetDatabase.CreateAsset(_bundle,assetPath);}
                    else foreach(Object part in AssetDatabase.LoadAllAssetsAtPath(assetPath))if(part!=_bundle)Object.DestroyImmediate(part,true);
                    foreach(MeshFilter filter in location.GetComponentsInChildren<MeshFilter>(true))if(filter.sharedMesh!=null && !AssetDatabase.Contains(filter.sharedMesh))filter.sharedMesh=SaveMesh(filter.sharedMesh);
                    foreach(MeshCollider collider in location.GetComponentsInChildren<MeshCollider>(true))if(collider.sharedMesh!=null && !AssetDatabase.Contains(collider.sharedMesh))collider.sharedMesh=SaveMesh(collider.sharedMesh);
                    foreach(Renderer renderer in location.GetComponentsInChildren<Renderer>(true))renderer.sharedMaterials=renderer.sharedMaterials.Select(SaveMaterial).ToArray();
                    Object.DestroyImmediate(painterObject);AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                    KromkaWorldSceneExporter.ExportLocationScene(scene);
                    definition=JObject.Parse(File.ReadAllText(file));definition["roomSurfaceTheme"]=row["theme"].DeepClone();
                    foreach(JObject o in ((JArray)definition["objects"]).OfType<JObject>())if(sourceRows.TryGetValue(o.Value<string>("id"),out JToken source))o["roomSourcePosition"]=source;
                    File.WriteAllText(file,definition.ToString(Formatting.Indented)+"\n");
                    EditorSceneManager.OpenScene(scene.path);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    RoaRoomSurface.Project(_id,location.GroundRenderer);Physics.SyncTransforms();
                    if(location.GroundRenderer.GetComponent<RoaRoomSurface>()==null || location.GroundRenderer.GetComponent<MeshCollider>()?.sharedMesh==null)throw new InvalidOperationException("Natural room persistence missing "+_id);
                    for(int z=-30;z<=30;z+=10)for(int x=-30;x<=30;x+=10)
                    {
                        if(!location.GroundRenderer.GetComponent<MeshCollider>().Raycast(new Ray(new Vector3(x,100,z),Vector3.down),out RaycastHit hit,200))throw new InvalidOperationException("Natural room has a ground hole "+_id);
                        if(Mathf.Abs(RoaZoneReliefProjection.GroundHeightAt(x,z)-hit.point.y-.05f)>.0003f)throw new InvalidOperationException("Room height and collision disagree "+_id+" at "+x+","+z+" provider="+RoaZoneReliefProjection.GroundHeightAt(x,z)+" collider="+hit.point.y);
                    }
                    Debug.Log("[ROOM SURFACE BAKE] Saved and reloaded "+_id);
                }
                Debug.Log("[ROOM SURFACE BAKE] PASS: persistent natural geometry and matching playable collision.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static Mesh SaveMesh(Mesh source)
        {
            if(Saved.TryGetValue(source,out Object old))return (Mesh)old;
            Mesh copy=Object.Instantiate(source);copy.name=source.name+"_"+(++_part);AssetDatabase.AddObjectToAsset(copy,_bundle);Saved.Add(source,copy);return copy;
        }
        private static Material SaveMaterial(Material source)
        {
            if(source==null || AssetDatabase.Contains(source))return source;
            if(Saved.TryGetValue(source,out Object old))return (Material)old;
            Material copy=Object.Instantiate(source);copy.name=source.name+"_"+(++_part);
            foreach(string property in copy.GetTexturePropertyNames())if(copy.GetTexture(property) is Texture2D texture && !AssetDatabase.Contains(texture))
            {
                string path=Folder+"/"+_id+"_"+(++_part)+".png";File.WriteAllBytes(path,texture.EncodeToPNG());AssetDatabase.ImportAsset(path);
                var importer=(TextureImporter)AssetImporter.GetAtPath(path);importer.sRGBTexture=texture.isDataSRGB;importer.mipmapEnabled=true;importer.wrapMode=texture.wrapMode;importer.textureCompression=TextureImporterCompression.Compressed;importer.maxTextureSize=Mathf.Max(texture.width,texture.height);importer.SaveAndReimport();copy.SetTexture(property,AssetDatabase.LoadAssetAtPath<Texture2D>(path));
            }
            AssetDatabase.AddObjectToAsset(copy,_bundle);Saved.Add(source,copy);return copy;
        }
    }
}
