#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorSceneryClearance
    {
        // Only roots move. Existing native meshes, mounted lenses and the circuit's references survive intact.
        static readonly (string id,float x,float z)[] LampMoves={
            ("stvor_infra_lamp_0",-14,42),("stvor_infra_lamp_1",-12,30.7f),
            ("stvor_infra_lamp_2",25,46.5f),("stvor_infra_lamp_7",48.9f,12.3f),
            ("stvor_infra_lamp_8",36.4f,19),("stvor_infra_lamp_9",23.5f,31.3f),
            ("stvor_infra_lamp_12",-18.6f,18),("stvor_infra_lamp_13",-40.6f,11),
            ("stvor_infra_lamp_18",-14.3f,-45)};
        static string LampContents(KromkaPlacedObjectAuthoring marker)
        {
            var result=new JArray();foreach(var t in marker.GetComponentsInChildren<Transform>(true))
            {
                var row=new JObject{{"path",Relative(t,marker.transform)},{"scale",V(t.localScale)},{"rotation",new JArray(t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w)},{"active",t.gameObject.activeSelf}};
                if(t!=marker.transform)row["localPosition"]=V(t.localPosition);
                row["components"]=new JArray(t.GetComponents<Component>().Where(c=>c!=null&&!(c is Transform)&&!(c is RoaTerrainPlacement)).Select(c=>new JObject{{"type",c.GetType().FullName},{"serialized",EditorJsonUtility.ToJson(c)}}));result.Add(row);
            }
            return result.ToString(Formatting.None);
        }
        static string LampPersistentContents(KromkaPlacedObjectAuthoring marker)
        {
            var rows=new JArray();foreach(var t in marker.GetComponentsInChildren<Transform>(true))
            {
                var row=new JObject{{"path",Relative(t,marker.transform)},{"rotation",new JArray(t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w)},{"scale",V(t.localScale)},{"active",t.gameObject.activeSelf}};
                if(t!=marker.transform)row["position"]=V(t.localPosition);var f=t.GetComponent<MeshFilter>();if(f!=null&&f.sharedMesh!=null)row["mesh"]=GlobalObjectId.GetGlobalObjectIdSlow(f.sharedMesh).ToString()+":"+MeshDigest(f.sharedMesh);rows.Add(row);
            }
            return rows.ToString(Formatting.None);
        }
        static string LampCircuitReferences(RoaStvorInfrastructureLighting circuit)
        {
            var serialized=new SerializedObject(circuit);var refs=new JArray();foreach(string key in new[]{"fixtures","bulbs"}){var values=serialized.FindProperty(key);for(int i=0;i<values.arraySize;i++)refs.Add(GlobalObjectId.GetGlobalObjectIdSlow(values.GetArrayElementAtIndex(i).objectReferenceValue).ToString());}return refs.ToString(Formatting.None);
        }
        static Vector2[] LampBase(KromkaPlacedObjectAuthoring marker)
        {
            var points=new List<Vector3>();float top=marker.transform.position.y+1.75f;
            foreach(var renderer in marker.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy))
            {
                var filter=renderer.GetComponent<MeshFilter>();if(filter==null||filter.sharedMesh==null)continue;
                var data=RoaStvorFixtureMountAudit.Read(filter.sharedMesh);var world=data.vertices.Select(filter.transform.TransformPoint).ToArray();
                for(int i=0;i<data.indices.Length;i+=3)for(int edge=0;edge<3;edge++)
                {
                    var a=world[data.indices[i+edge]];var b=world[data.indices[i+(edge+1)%3]];if(a.y<=top)points.Add(a);
                    if((a.y<top)!=(b.y<top))points.Add(Vector3.LerpUnclamped(a,b,(top-a.y)/(b.y-a.y)));
                }
            }
            if(points.Count<3)throw new InvalidOperationException("Native pole has no measured body: "+marker.StableObjectId);
            return Polygon(Hull(points));
        }
        static float LampClearance(Vector2[] shape,IEnumerable<Vector2[]> polygons)
        {
            float minimum=float.PositiveInfinity;var extent=Extent(shape);
            foreach(var polygon in polygons)
            {
                var b=Extent(polygon);float dx=Mathf.Max(0,extent.xMin-b.xMax,b.xMin-extent.xMax),dz=Mathf.Max(0,extent.yMin-b.yMax,b.yMin-extent.yMax);
                if(dx*dx+dz*dz>=minimum*minimum)continue;minimum=Mathf.Min(minimum,Separation(shape,polygon));
            }
            return minimum;
        }
        static JObject VerifyLampClearance(RoaUnityLocationScene location,JObject blueprint,IEnumerable<string> ids)
        {
            var texture=new Texture2D(2,2,TextureFormat.RGBA32,false,true);var roads=new List<Vector2[]>();float margin;
            string path=AssetDatabase.GetAssetPath(location.GroundRenderer.sharedMaterial.GetTexture("_SurfaceMask"));
            try
            {
                if(!texture.LoadImage(File.ReadAllBytes(path),false)||texture.width!=texture.height)throw new InvalidOperationException("Missing native road mask");
                int size=texture.width;float pixel=160f/(size-1);margin=.25f+pixel/2;var pixels=texture.GetPixels32();
                for(int z=0;z<size;z++)for(int x=0;x<size;x++)if(pixels[z*size+x].r>1)roads.Add(Rectangle(Rect.MinMaxRect(Mathf.Max(-80,(x-.5f)*pixel-80),Mathf.Max(-80,(z-.5f)*pixel-80),Mathf.Min(80,(x+.5f)*pixel-80),Mathf.Min(80,(z+.5f)*pixel-80))));
            }
            finally{Object.DestroyImmediate(texture);}
            var floors=new List<Vector2[]>();foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.gameObject.activeInHierarchy&&(m.StableObjectId.Contains("_walk_")||m.StableObjectId.Contains("_apron_"))))foreach(var floor in marker.GetComponentsInChildren<RoaAuthoredWalkFloor>(true))
            {
                var f=floor.GetComponent<MeshFilter>();if(f==null||f.sharedMesh==null)continue;var mesh=RoaStvorFixtureMountAudit.Read(f.sharedMesh);var world=mesh.vertices.Select(f.transform.TransformPoint).ToArray();
                for(int i=0;i<mesh.indices.Length;i+=3){var a=world[mesh.indices[i]];var b=world[mesh.indices[i+1]];var c=world[mesh.indices[i+2]];if(Vector3.Cross(b-a,c-a).y>1e-6f)floors.Add(new[]{new Vector2(a.x,a.z),new Vector2(b.x,b.z),new Vector2(c.x,c.z)});}
            }
            var protectedAreas=new List<Vector2[]>();foreach(var p in blueprint["protected"]["plots"]){float x=p["center"].Value<float>("x"),z=p["center"].Value<float>("z"),hx=p.Value<float>("halfX"),hz=p.Value<float>("halfZ");protectedAreas.Add(Rectangle(Rect.MinMaxRect(x-hx,z-hz,x+hx,z+hz)));}
            foreach(var gate in blueprint["gates"]){var c=gate["corridor"];protectedAreas.Add(Rectangle(Rect.MinMaxRect(c.Value<float>("minX"),c.Value<float>("minZ"),c.Value<float>("maxX"),c.Value<float>("maxZ"))));}
            var turn=blueprint["protected"]["truckTurningCandidate"];var center=new Vector2(turn.Value<float>("x"),turn.Value<float>("z"));float radius=turn.Value<float>("radius");
            var measured=new JArray();foreach(string id in ids)
            {
                var marker=Marker(location,id);var shape=LampBase(marker);float road=LampClearance(shape,roads),paving=LampClearance(shape,floors),protectedDistance=LampClearance(shape,protectedAreas);float turning=Contains(shape,center)?0:Enumerable.Range(0,shape.Length).Min(i=>EdgeDistance(center,shape[i],shape[(i+1)%shape.Length]));
                if(road<margin-.001f||paving<.249f||protectedDistance<.001f||turning<radius)throw new InvalidOperationException("Pole infringes reserved surface: "+id+" road="+road+" paving="+paving+" protected="+protectedDistance+" turning="+turning);
                foreach(var npc in location.GetComponentsInChildren<KromkaNpcAuthoring>(true).Where(n=>n.gameObject.activeInHierarchy))if(LampClearance(shape,new[]{Rectangle(Rect.MinMaxRect(npc.transform.position.x-.75f,npc.transform.position.z-.75f,npc.transform.position.x+.75f,npc.transform.position.z+.75f))})<.001f)throw new InvalidOperationException("Pole occupies NPC approach: "+id+" / "+npc.NpcId);
                measured.Add(new JObject{{"id",id},{"position",V(marker.transform.position)},{"bodyFootprintXZ",new JArray(shape.Select(p=>new JObject{{"x",p.x},{"z",p.y}}))},{"roadClearance",road},{"requiredRoadClearance",margin},{"pavementClearance",paving},{"protectedClearance",protectedDistance},{"turningCenterClearance",turning}});
            }
            return new JObject{{"roadMaskSHA256",Sha(path)},{"poles",measured}};
        }
        [MenuItem("Realm of Ashes/Stvor/Move roadside fixtures (keep editor open)")]
        public static void MoveLampsMenu()
        {
            string folder=Work+"/lamp-relocation";Directory.CreateDirectory(folder);bool saved=false,started=false;
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before authoring");for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("User has unsaved scene edits");
                var scene=EditorSceneManager.OpenScene(ScenePath);started=true;var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var owned=new HashSet<string>(LampMoves.Select(m=>m.id));
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../..")),dataPath=repository+"/data/locations/sluiceCity.json",blueprintPath=repository+"/data/kromka/stvor-infrastructure-layout.json";
                string originalData=File.ReadAllText(dataPath),originalBlueprint=File.ReadAllText(blueprintPath);var city=JObject.Parse(originalData);var blueprint=JObject.Parse(originalBlueprint);var rows=city["objects"].OfType<JObject>().ToDictionary(r=>r.Value<string>("id"));var protectedCity=ProtectedCity(city,owned);string protectedNative=ProtectedNative(location,owned);
                var circuit=location.GetComponentInChildren<RoaStvorInfrastructureLighting>(true);if(circuit==null)throw new InvalidOperationException("Missing infrastructure circuit");string circuitBefore=EditorJsonUtility.ToJson(circuit);
                var serialized=new SerializedObject(circuit);foreach(string key in new[]{"fixtures","bulbs"}){var values=serialized.FindProperty(key);if(values==null||values.arraySize!=40)throw new InvalidOperationException("Expected 40 mounted fixture refs");for(int i=0;i<40;i++)if(values.GetArrayElementAtIndex(i).objectReferenceValue==null)throw new InvalidOperationException("Missing existing mounted fixture");}
                var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).ToDictionary(m=>m.StableObjectId);var contents=LampMoves.ToDictionary(m=>m.id,m=>LampContents(markers[m.id]));var persistentContents=LampMoves.ToDictionary(m=>m.id,m=>LampPersistentContents(markers[m.id]));string persistentCircuit=LampCircuitReferences(circuit);var meshes=location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null).Select(f=>f.sharedMesh).Distinct().ToDictionary(m=>m,MeshDigest);
                var ground=location.GroundRenderer.GetComponent<MeshFilter>();var soil=new RoaStvorConformingPavement(ground.sharedMesh,ground.transform);var profile=RoaSectorSurface.Find("sluiceCity");if(profile==null)throw new InvalidOperationException("Missing authoritative water profile");
                File.Copy(ScenePath,folder+"/before.unity",true);File.WriteAllText(folder+"/before.json",originalData);File.WriteAllText(folder+"/blueprint-before.json",originalBlueprint);var seating=new JArray();
                foreach(var move in LampMoves)
                {
                    var marker=markers[move.id];var old=marker.transform.position;var local=LampBase(marker).Select(p=>p-new Vector2(old.x,old.z)).ToArray();var outline=local.Select(p=>p+new Vector2(move.x,move.z)).ToArray();float low=float.PositiveInfinity,high=float.NegativeInfinity;
                    soil.Clip(outline,0,(a,b,c)=>{low=Mathf.Min(low,a.y,b.y,c.y);high=Mathf.Max(high,a.y,b.y,c.y);});if(!float.IsFinite(low)||high-low>.14f)throw new InvalidOperationException("Pole requires a different seat: "+move.id+" spread="+(high-low));
                    foreach(var p in outline)if(RoaSectorSurface.IsWaterAt(profile,p.x,p.y,.02f))throw new InvalidOperationException("Pole base enters water: "+move.id);
                    var next=new Vector3(move.x,low-.005f,move.z);marker.transform.position=next;var placement=marker.GetComponent<RoaTerrainPlacement>()??throw new InvalidOperationException("Missing pole original ground offset");placement.GroundOffset+=next.y-old.y;
                    var row=rows[move.id];row["position"]=V(next);var source=row["surfaceSourcePosition"] as JObject;row["surfaceSourcePosition"]=V(new Vector3(next.x,source?.Value<float?>("y")??0,next.z));foreach(var p in KromkaWorldSceneExporter.ExportedCollision(marker,row).Properties())row[p.Name]=p.Value.DeepClone();
                    var spec=blueprint["artifacts"].OfType<JObject>().Single(a=>a.Value<string>("id")==move.id);spec["x"]=move.x;spec["z"]=move.z;
                    seating.Add(new JObject{{"id",move.id},{"before",V(old)},{"after",V(next)},{"savedGroundMinimum",low},{"savedGroundMaximum",high},{"maximumSoilEmbed",high-next.y},{"baseFloats",false},{"localFixtureTRSAndReferencesPreserved",LampContents(marker)==contents[move.id]}});
                }
                Physics.SyncTransforms();RoaStvorFixtureMountAudit.worldCache.Clear();var volumes=new JArray();foreach(var marker in markers.Values.Where(m=>m.gameObject.activeInHierarchy&&m.StableObjectId.StartsWith("stvor_infra_lamp_",StringComparison.Ordinal)))
                {
                    var native=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.gameObject.activeInHierarchy&&!AssetDatabase.GetAssetPath(f.sharedMesh).Contains("StvorInfrastructure")&&f.GetComponent<Renderer>() is Renderer r&&r.enabled).ToArray();var result=RoaStvorFixtureMountAudit.PoleVolumes(location,marker,native,Vector3.zero);result["id"]=marker.StableObjectId;volumes.Add(result);if(!result.Value<bool>("clear"))throw new InvalidOperationException("Pole intersects another body/roof: "+marker.StableObjectId+" "+result.ToString(Formatting.None));
                }
                if(volumes.Count!=27)throw new InvalidOperationException("Expected 27 native street poles");var clearance=VerifyLampClearance(location,blueprint,owned);
                foreach(var move in LampMoves)if(LampContents(markers[move.id])!=contents[move.id])throw new InvalidOperationException("Move changed fixture child/component: "+move.id);
                if(circuitBefore!=EditorJsonUtility.ToJson(circuit)||protectedNative!=ProtectedNative(location,owned)||!JToken.DeepEquals(protectedCity,ProtectedCity(city,owned))||meshes.Any(p=>MeshDigest(p.Key)!=p.Value))throw new InvalidOperationException("Move changed an unrelated row, mesh, transform, collider or circuit reference");
                File.WriteAllText(dataPath,city.ToString(Formatting.Indented)+"\n");File.WriteAllText(blueprintPath,blueprint.ToString(Formatting.Indented)+"\n");location.RebuildIndex();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene)){File.WriteAllText(dataPath,originalData);File.WriteAllText(blueprintPath,originalBlueprint);throw new InvalidOperationException("Could not save pole root moves");}saved=true;
                EditorSceneManager.OpenScene(ScenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();if(protectedNative!=ProtectedNative(location,owned)||persistentCircuit!=LampCircuitReferences(location.GetComponentInChildren<RoaStvorInfrastructureLighting>(true))||LampMoves.Any(m=>LampPersistentContents(Marker(location,m.id))!=persistentContents[m.id]))throw new InvalidOperationException("Saved/reopened fixture poses, meshes, references or unrelated native geometry changed");RoaStvorInfrastructureEvidence.Write(ScenePath,dataPath,blueprintPath,location);
                File.WriteAllText(folder+"/result.json",new JObject{{"status","PASS"},{"movedPoles",9},{"nativePoleVolumesChecked",27},{"fixtureReferencesPreserved",40},{"allMeshesUnchanged",true},{"savedReopenedLocalTrsAndFixtureReferencesUnchanged",true},{"unrelatedRowsAndNativeGeometryUnchanged",true},{"seating",seating},{"clearance",clearance},{"poleVolumes",volumes}}.ToString());Debug.Log("[STVOR LAMP RELOCATION] PASS: nine roots moved; all mounted fixtures and unrelated geometry retained");
            }
            catch(Exception error){if(started&&!saved&&!EditorApplication.isPlayingOrWillChangePlaymode)EditorSceneManager.OpenScene(ScenePath);File.WriteAllText(folder+"/result.json",new JObject{{"status","FAIL"},{"error",error.ToString()}}.ToString());Debug.LogException(error);}
        }
    }
}
#endif
