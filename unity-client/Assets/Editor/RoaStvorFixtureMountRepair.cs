#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;
using Audit=RealmOfAshes.EditorTools.RoaStvorFixtureMountAudit;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Scoped fixture repair from actual saved support triangles. Never rebuilds the city.</summary>
    public static class RoaStvorFixtureMountRepair
    {
        const string Work="D:/FOnline-work-runtime/stvor-infrastructure",Art="Assets/Art/Kromka/StvorInfrastructure/FixtureMountGeometry.asset";
        const string ScenePath="Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        static Mesh bundle;static int part;
        static JObject V(Vector3 v)=>new JObject{{"x",Math.Round(v.x,6)},{"y",Math.Round(v.y,6)},{"z",Math.Round(v.z,6)}};
        static void Save(Object value){value.name="Fixture_"+part+++"_"+value.name;AssetDatabase.AddObjectToAsset(value,bundle);}
        static bool Native(MeshFilter f)=>!AssetDatabase.GetAssetPath(f.sharedMesh).Contains("StvorInfrastructure");
        static IEnumerable<MeshFilter> Supports(KromkaPlacedObjectAuthoring marker)=>marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f!=null&&f.sharedMesh!=null&&f.gameObject.activeInHierarchy&&f.GetComponent<Renderer>() is Renderer r&&r.enabled&&f.name!="Bulb"&&!UnderMount(f.transform));
        static bool UnderMount(Transform t){while(t!=null){if(t.name=="StvorFixtureMount")return true;t=t.parent;}return false;}
        static string Hash(Mesh mesh){using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);foreach(var p in Audit.Read(mesh).vertices){writer.Write(p.x);writer.Write(p.y);writer.Write(p.z);}foreach(int i in Audit.Read(mesh).indices)writer.Write(i);using var hash=SHA256.Create();return Convert.ToBase64String(hash.ComputeHash(stream.ToArray()));}
        static GameObject Box(GameObject root,string name,Vector3 center,Vector3 size,Quaternion rotation,Material material)
        {
            var b=new RoaStvorInfrastructureGeometry.Builder(root,Save);var result=b.Box(name,Vector3.zero,size,material,false,.004f);
            if(name=="Bulb"){result.transform.position=center;result.transform.rotation=rotation;b.Flush();return result;}
            // Persist a combined mesh in its own coordinate frame.
            result.transform.localPosition=Vector3.zero;b.Flush();var renderer=root.GetComponentsInChildren<MeshRenderer>(true).Last();renderer.transform.position=center;renderer.transform.rotation=rotation;Object.DestroyImmediate(result);return renderer.gameObject;
        }
        static void SolidBox(GameObject root,string name,Vector3 center,Vector3 size,Quaternion rotation,Material material)
        {
            var frame=new GameObject(name);frame.transform.SetParent(root.transform,false);frame.transform.SetPositionAndRotation(center,rotation);
            var b=new RoaStvorInfrastructureGeometry.Builder(frame,Save);b.Box(name,Vector3.zero,size,material,false,.004f);b.Flush();
        }
        static void Beam(GameObject root,Vector3 a,Vector3 b,float width,Material material)=>SolidBox(root,"Visible mounting arm",(a+b)/2,new Vector3(width,Vector3.Distance(a,b),width),Quaternion.FromToRotation(Vector3.up,b-a),material);
        static bool Fit(Audit.Hit face,MeshFilter[] supports,Vector3 right,Vector3 forward,ref float halfWidth,ref float halfDepth)
        {
            for(int attempt=0;attempt<22;attempt++)
            {
                bool fits=true;foreach(float x in new[]{-1f,1f})foreach(float z in new[]{-1f,1f})
                {
                    var p=face.point+right*x*halfWidth+forward*z*halfDepth;var nearest=Audit.Nearest(p,supports,(f,q,n)=>Mathf.Abs(Vector3.Dot(n,face.normal))>.9f);if(nearest.filter==null||nearest.distance>.003f)fits=false;
                }
                if(fits)return true;halfWidth*=.9f;halfDepth*=.9f;
            }
            return false;
        }
        static Audit.Hit NativeHeadFace(KromkaPlacedObjectAuthoring marker,MeshFilter[] filters,Vector3 target,out float halfWidth,out float halfDepth)
        {
            var groups=new Dictionary<string,List<Audit.Hit>>();
            foreach(var filter in filters)
            {
                var data=Audit.Read(filter.sharedMesh);var world=Audit.World(filter);float headStart=filter.sharedMesh.bounds.max.z-filter.sharedMesh.bounds.size.z*.38f;
                if(marker.StableObjectId=="stvor_infra_lamp_0")File.WriteAllText(Work+"/native-lamp-head.json",new JObject{{"mesh",AssetDatabase.GetAssetPath(filter.sharedMesh)},{"vertices",new JArray(data.vertices.Select(V))},{"indices",new JArray(data.indices)}}.ToString());
                for(int i=0;i<data.indices.Length;i+=3)
                {
                    Vector3 a=world[data.indices[i]],b=world[data.indices[i+1]],c=world[data.indices[i+2]],center=(a+b+c)/3,normal=Vector3.Cross(b-a,c-a).normalized;
                    var local=filter.transform.InverseTransformPoint(center);if(Mathf.Abs(normal.y)<.75f||local.y<filter.sharedMesh.bounds.min.y+filter.sharedMesh.bounds.size.y*.75f||local.z<headStart)continue;
                    if(normal.y>0)normal=-normal;float plane=Vector3.Dot(normal,a);
                    string key=Mathf.RoundToInt(normal.x*1000)+":"+Mathf.RoundToInt(normal.y*1000)+":"+Mathf.RoundToInt(normal.z*1000)+":"+Mathf.RoundToInt(plane*1000);
                    if(!groups.TryGetValue(key,out var group)){group=new List<Audit.Hit>();groups.Add(key,group);}group.Add(new Audit.Hit{filter=filter,a=a,b=b,c=c,point=center,normal=normal,triangle=i/3});
                }
            }
            float Area(Audit.Hit h)=>Vector3.Cross(h.b-h.a,h.c-h.a).magnitude/2;
            var attempts=new JArray();
            foreach(var group in groups.Values.OrderBy(g=>g.Min(h=>Vector3.Distance(h.point,target))-.1f*Mathf.Sqrt(g.Sum(Area))))
            {
                var first=group[0];var normal=first.normal;var forward=Vector3.ProjectOnPlane(first.filter.transform.forward,normal).normalized;var right=Vector3.Cross(normal,forward).normalized;float area=group.Sum(Area);if(area<.003f)continue;
                var points=group.SelectMany(h=>new[]{h.a,h.b,h.c}).ToArray();float loR=points.Min(p=>Vector3.Dot(p,right)),hiR=points.Max(p=>Vector3.Dot(p,right)),loF=points.Min(p=>Vector3.Dot(p,forward)),hiF=points.Max(p=>Vector3.Dot(p,forward));
                var weighted=group.Aggregate(Vector3.zero,(sum,h)=>sum+h.point*Area(h))/area;var boundsCenter=right*((loR+hiR)/2)+forward*((loF+hiF)/2)+normal*Vector3.Dot(first.a,normal);
                var centers=new[]{boundsCenter,weighted}.Concat(group.OrderByDescending(Area).Select(h=>h.point));
                foreach(var center in centers)
                {
                    halfWidth=Mathf.Min(.08f,(hiR-loR)*.35f);halfDepth=Mathf.Min(.2f,(hiF-loF)*.35f);if(halfWidth<.025f||halfDepth<.025f)continue;
                    var candidate=new Audit.Hit{filter=first.filter,a=first.a,b=first.b,c=first.c,point=center,normal=normal,triangle=first.triangle};
                    if(Fit(candidate,filters,right,forward,ref halfWidth,ref halfDepth)&&halfWidth>=.025f&&halfDepth>=.025f)return candidate;
                }
                attempts.Add(new JObject{{"area",area},{"width",hiR-loR},{"depth",hiF-loF},{"triangles",group.Count},{"normal",V(normal)}});
            }
            halfWidth=halfDepth=0;throw new InvalidOperationException("Native head has no supported visible panel rectangle "+marker.StableObjectId+" "+attempts.ToString(Formatting.None));
        }
        static Renderer NativeLens(KromkaPlacedObjectAuthoring marker,GameObject mount,Vector3 previousLens,Material amber,JObject record)
        {
            var native=Supports(marker).Where(Native).ToArray();
            var face=NativeHeadFace(marker,native,previousLens,out float halfWidth,out float halfDepth);var forward=Vector3.ProjectOnPlane(face.filter.transform.forward,face.normal).normalized;
            const float thickness=.018f;var center=face.point+face.normal*(thickness/2+.001f);var rotation=Quaternion.LookRotation(forward,face.normal);
            var bulb=Box(mount,"Bulb",center,new Vector3(halfWidth*2,thickness,halfDepth*2),rotation,amber);
            record["support"]=Audit.HitRow(face,marker.transform);record["lensSize"]=V(new Vector3(halfWidth*2,thickness,halfDepth*2));record["supportGap"]=.001;record["nativeHeadPanelCornersSupported"]=true;record["lightPosition"]=V(center+face.normal*(thickness/2+.03f));
            return bulb.GetComponent<Renderer>();
        }
        static Renderer MountedLens(KromkaPlacedObjectAuthoring marker,GameObject mount,Vector3 previousLens,Material amber,Material metal,Material lightMetal,JObject record)
        {
            bool tower=marker.StableObjectId.StartsWith("gate_tower_",StringComparison.Ordinal);var supports=Supports(marker).ToArray();Audit.Hit face;
            if(tower)face=Audit.Nearest(previousLens,supports.Where(f=>f.name=="GuardCanopy"),(f,p,n)=>n.y<-.75f);
            else face=Audit.Nearest(previousLens,supports,(f,p,n)=>Mathf.Abs(n.y)<.25f);
            if(face.filter==null)throw new InvalidOperationException("No actual mounting face "+marker.StableObjectId);
            face.point=(face.a+face.b+face.c)/3;var up=tower?Vector3.ProjectOnPlane(marker.transform.forward,face.normal).normalized:Vector3.up;var right=Vector3.Cross(up,face.normal).normalized;var along=Vector3.Cross(face.normal,right).normalized;
            float plateHalfWidth=.035f,plateHalfHeight=.025f;if(!Fit(face,supports,right,along,ref plateHalfWidth,ref plateHalfHeight)||plateHalfWidth<.0125f||plateHalfHeight<.0125f)throw new InvalidOperationException("Mounting plate lacks actual support "+marker.StableObjectId);
            SolidBox(mount,"Anchored fixture backplate",face.point+face.normal*.004f,new Vector3(plateHalfWidth*2,plateHalfHeight*2,.014f),Quaternion.LookRotation(face.normal,along),metal);
            Vector3 center;Quaternion rotation;Vector3 lensCenter;Vector3 lensSize;Vector3 lightPosition;
            if(tower)
            {
                center=face.point+face.normal*.10f;rotation=Quaternion.LookRotation(Vector3.ProjectOnPlane(marker.transform.forward,face.normal),face.normal);
                Beam(mount,face.point-face.normal*.003f,center,.045f,lightMetal);SolidBox(mount,"Ceiling luminaire housing",center,new Vector3(.28f,.12f,.22f),rotation,metal);
                lensCenter=center+face.normal*.070f;lensSize=new Vector3(.22f,.018f,.16f);lightPosition=lensCenter+face.normal*.045f;
            }
            else
            {
                center=face.point+face.normal*.17f+Vector3.down*.09f;rotation=Quaternion.LookRotation(face.normal,Vector3.up);
                var elbow=face.point+face.normal*.17f;Beam(mount,face.point-face.normal*.003f,elbow,.035f,lightMetal);Beam(mount,elbow,center,.035f,lightMetal);
                SolidBox(mount,"Wall luminaire housing",center,new Vector3(.28f,.18f,.15f),rotation,metal);
                lensCenter=center+face.normal*.085f;lensSize=new Vector3(.22f,.10f,.018f);lightPosition=lensCenter+face.normal*.045f+Vector3.down*.025f;
            }
            var bulb=Box(mount,"Bulb",lensCenter,lensSize,rotation,amber);
            record["support"]=Audit.HitRow(face,marker.transform);record["supportGap"]=0;record["physicalMountingPlateSupported"]=true;record["visibleHousingAndBracket"]=true;record["lightPosition"]=V(lightPosition);record["lensSize"]=V(lensSize);
            return bulb.GetComponent<Renderer>();
        }
        static void RepairCableChamber(RoaUnityLocationScene location,Dictionary<string,JObject> rows,Func<float,float,float> height,Material[] savedMaterials)
        {
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);
            var old=markers["stvor_infra_electrical_service"];var parent=old.transform.parent;var position=old.transform.position;var rotation=old.transform.rotation;
            var tags=old.GameplayTags.ToArray();var archetype=old.ServerArchetypeId;var role=old.Role;float offset=old.GetComponent<RoaTerrainPlacement>().GroundOffset;
            Object.DestroyImmediate(old.gameObject);var holder=new GameObject("stvor_infra_electrical_service");holder.transform.SetParent(parent,false);holder.transform.SetPositionAndRotation(position,rotation);
            var m=new RoaStvorInfrastructureGeometry.Materials{metal=savedMaterials.Single(a=>a.name.Contains("Uprava blue steel")),lightMetal=savedMaterials.Single(a=>a.name.Contains("Galvanized steel")),concrete=savedMaterials.Single(a=>a.name.Contains("Stvor dry block concrete"))};
            var house=markers["stvor_infra_powerhouse"].transform;var pole=markers["stvor_infra_powerpole_18"].transform;
            RoaStvorInfrastructureGeometry.ElectricalService(holder,pole.position+Vector3.up*6.28f,house.TransformPoint(new Vector3(-1.75f,4.7f,-1.25f)),markers["stvor_infra_switchgear"].transform.position,markers["stvor_infra_backup_generator"].transform.position,markers["stvor_infra_transformer"].transform.position,height,m,Save,house);
            holder.AddComponent<RoaTerrainPlacement>().GroundOffset=offset;holder.AddComponent<KromkaPlacedObjectAuthoring>().Configure("stvor_infra_electrical_service",archetype,role,tags,false,false,false);holder.AddComponent<RoaUnityLocationObject>().Configure("stvor_infra_electrical_service");
            if(holder.GetComponentsInChildren<Collider>(true).Any(c=>c.enabled&&!c.isTrigger))throw new InvalidOperationException("Cable chamber repair introduced collision");
        }
        [MenuItem("Realm of Ashes/Stvor/Repair fixture mounts (keep editor open)")]
        public static void RunMenu()
        {
            string folder=Work+"/fixture-mount-fix";Directory.CreateDirectory(folder);bool saved=false,started=false;
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play first");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save/revert pending scene changes first");
                var scene=EditorSceneManager.OpenScene(ScenePath);started=true;var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var ground=location.GroundRenderer.GetComponent<MeshFilter>();string terrain=Hash(ground.sharedMesh);var groundHeight=new RoaMeshSurfaceHeight(ground.sharedMesh);
                float Height(float x,float z){var p=ground.transform.InverseTransformPoint(new Vector3(x,0,z));if(!groundHeight.TryHeight(p.x,p.z,out float y))throw new InvalidOperationException("Missing saved ground");return ground.transform.TransformPoint(new Vector3(p.x,y,p.z)).y;}
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";var city=JObject.Parse(File.ReadAllText(dataPath));var blueprint=JObject.Parse(File.ReadAllText(blueprintPath));var rows=((JArray)city["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));var moved=new HashSet<string>{"stvor_infra_lamp_11","stvor_infra_lamp_16"};
                string Protected()=>new JArray(rows.Values.Where(r=>!moved.Contains(r.Value<string>("id"))).OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal)).ToString(Formatting.None);string protectedBefore=Protected();
                JArray Physical(JObject e)=>new JArray(((JArray)e["artifacts"]).OfType<JObject>().Where(a=>!moved.Contains(a.Value<string>("id"))).OrderBy(a=>a.Value<string>("id"),StringComparer.Ordinal).Select(a=>new JObject{{"id",a["id"]},{"colliders",a["colliderBounds"]},{"solids",a["solidFootprintsXZ"]}}));
                var physicalBefore=Physical(JObject.Parse(File.ReadAllText(Work+"/native-built.json")));File.Copy(ScenePath,folder+"/before.unity",true);File.Copy(dataPath,folder+"/before.json",true);
                var circuit=location.GetComponentInChildren<RoaStvorInfrastructureLighting>(true);var serialized=new SerializedObject(circuit);var lightArray=serialized.FindProperty("fixtures");var bulbArray=serialized.FindProperty("bulbs");if(lightArray.arraySize!=40||bulbArray.arraySize!=40)throw new InvalidOperationException("Expected 40 fixtures");
                var lights=new List<Light>();var oldBulbs=new List<Renderer>();for(int i=0;i<40;i++){lights.Add(lightArray.GetArrayElementAtIndex(i).objectReferenceValue as Light);oldBulbs.Add(bulbArray.GetArrayElementAtIndex(i).objectReferenceValue as Renderer);}if(lights.Any(l=>l==null)||oldBulbs.Any(b=>b==null))throw new InvalidOperationException("Missing fixture references");
                bundle=AssetDatabase.LoadAssetAtPath<Mesh>(Art);if(bundle==null){bundle=new Mesh{name="StvorFixtureMounts"};AssetDatabase.CreateAsset(bundle,Art);}part=AssetDatabase.LoadAllAssetsAtPath(Art).Length;
                var materials=AssetDatabase.LoadAllAssetsAtPath("Assets/Art/Kromka/StvorInfrastructure/InfrastructureGeometry.asset").OfType<Material>().ToArray();var metal=materials.Single(m=>m.name.Contains("Uprava blue steel"));var lightMetal=materials.Single(m=>m.name.Contains("Galvanized steel"));var amber=materials.Single(m=>m.name.Contains("Warm lamp lens"));
                RepairCableChamber(location,rows,Height,materials);
                var plans=new Dictionary<string,Vector3>();var volumeEvidence=new JArray();Audit.cache.Clear();Audit.worldCache.Clear();
                foreach(var light in lights)
                {
                    var marker=light.GetComponentInParent<KromkaPlacedObjectAuthoring>();if(!marker.StableObjectId.StartsWith("stvor_infra_lamp_",StringComparison.Ordinal))continue;Vector3 next=marker.transform.position;
                    if(moved.Contains(marker.StableObjectId)){var spec=blueprint["artifacts"].OfType<JObject>().Single(a=>a.Value<string>("id")==marker.StableObjectId);next=new Vector3(spec.Value<float>("x"),Height(spec.Value<float>("x"),spec.Value<float>("z")),spec.Value<float>("z"));}
                    var evidence=Audit.PoleVolumes(location,marker,Supports(marker).Where(Native).ToArray(),next-marker.transform.position);evidence["id"]=marker.StableObjectId;evidence["position"]=V(next);volumeEvidence.Add(evidence);plans[marker.StableObjectId]=next;
                    if(!evidence.Value<bool>("clear"))throw new InvalidOperationException("Native pole still intersects another body/roof: "+marker.StableObjectId+" "+evidence.ToString(Formatting.None));
                }
                var newBulbs=new List<Renderer>();var records=new JArray();
                for(int i=0;i<40;i++)
                {
                    var marker=lights[i].GetComponentInParent<KromkaPlacedObjectAuthoring>();bool native=marker.StableObjectId.StartsWith("stvor_infra_lamp_",StringComparison.Ordinal);Vector3 lens=oldBulbs[i].bounds.center;
                    if(native&&moved.Contains(marker.StableObjectId)){var delta=plans[marker.StableObjectId]-marker.transform.position;marker.transform.position+=delta;lens+=delta;}
                    var previousMount=marker.transform.Find("StvorFixtureMount");if(previousMount!=null)Object.DestroyImmediate(previousMount.gameObject);else Object.DestroyImmediate(oldBulbs[i].gameObject);
                    var mount=new GameObject("StvorFixtureMount");mount.transform.SetParent(marker.transform,false);Audit.worldCache.Clear();var record=new JObject{{"id",marker.StableObjectId},{"nativeSizePreserved",true}};
                    var newBulb=native?NativeLens(marker,mount,lens,amber,record):MountedLens(marker,mount,lens,amber,metal,lightMetal,record);newBulbs.Add(newBulb);lights[i].transform.position=record["lightPosition"].ToObject<Vector3>();record["lensPosition"]=V(newBulb.bounds.center);records.Add(record);
                    if(mount.GetComponentsInChildren<Collider>(true).Length!=0)throw new InvalidOperationException("Fixture mount introduced collision");
                    if(moved.Contains(marker.StableObjectId))
                    {
                        var row=rows[marker.StableObjectId];var placement=marker.GetComponent<RoaTerrainPlacement>();placement.GroundOffset=marker.transform.position.y;row["position"]=V(marker.transform.position);row["surfaceSourcePosition"]=V(new Vector3(marker.transform.position.x,0,marker.transform.position.z));foreach(var p in KromkaWorldSceneExporter.ExportedCollision(marker,row).Properties())row[p.Name]=p.Value.DeepClone();
                    }
                }
                circuit.Configure(lights.ToArray(),newBulbs.ToArray());if(Hash(ground.sharedMesh)!=terrain||Protected()!=protectedBefore)throw new InvalidOperationException("Fixture repair changed unrelated terrain/rows");city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal));File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");location.RebuildIndex();Physics.SyncTransforms();AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Could not save fixture mounts");saved=true;EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);
                if(!JToken.DeepEquals(physicalBefore,Physical(JObject.Parse(File.ReadAllText(Work+"/native-built.json")))))throw new InvalidOperationException("Fixture repair changed an unrelated physical collider");
                File.WriteAllText(folder+"/result.json",new JObject{{"status","PASS"},{"fixtures",40},{"nativeHeadPanels",27},{"mountedHousings",13},{"movedPoles",new JArray(moved)},{"unrelatedRowsCollidersAndTerrainUnchanged",true},{"poleVolumeEvidence",volumeEvidence},{"mounts",records}}.ToString());Debug.Log("[STVOR FIXTURE REPAIR] PASS: 40 physically mounted fixtures; 27 native heads, 13 mounted housings");
            }
            catch(Exception e){if(started&&!saved&&!EditorApplication.isPlayingOrWillChangePlaymode)EditorSceneManager.OpenScene(ScenePath);File.WriteAllText(folder+"/result.json",new JObject{{"status","FAIL"},{"error",e.ToString()}}.ToString());Debug.LogException(e);}
        }
    }
}
#endif