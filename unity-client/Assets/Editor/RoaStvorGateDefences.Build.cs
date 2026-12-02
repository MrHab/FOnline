#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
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
    public static partial class RoaStvorGateDefences
    {
        const string Art = "Assets/Art/Kromka/StvorGateDefences";
        static Mesh bundle; static int part;
        static void Save(Object asset) { asset.name="GateDefence_"+(part++)+"_"+asset.name; AssetDatabase.AddObjectToAsset(asset,bundle); }
        static RoaMeshSurfaceHeight ground;
        static float Soil(float x,float z) { Need(ground.TryHeight(x,z,out float h),"No saved gate soil at "+x+","+z); return h; }
        static void Range(Bounds bounds,out float low,out float high) { Need(ground.TryHeightRange(bounds.min.x,bounds.max.x,bounds.min.z,bounds.max.z,out low,out high),"Gate support outside saved terrain"); }
        static GameObject Holder(Transform parent,string id,Vector3 position) { var o=new GameObject(id); o.transform.SetParent(parent,false); o.transform.position=position; return o; }
        static Bounds ColumnAt(RoaUnityLocationScene location,Vector3 point)
        {
            var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId.StartsWith("wall_quarantine_column_",StringComparison.Ordinal))
                .OrderBy(m=>Vector2.Distance(new Vector2(m.transform.position.x,m.transform.position.z),new Vector2(point.x,point.z))).First();
            Need(Vector2.Distance(new Vector2(marker.transform.position.x,marker.transform.position.z),new Vector2(point.x,point.z))<.1f,"Native gate end column missing");
            return BoundsOf(marker.transform.Find("Native wall body").gameObject);
        }
        static JObject Finish(GameObject root,string native=null)
        {
            var marker=root.AddComponent<KromkaPlacedObjectAuthoring>(); string[] tags={"city-kit","stvor-gate-defence"};
            marker.Configure(root.name,"cargoStack","structure",tags,false,true,true);
            root.AddComponent<RoaUnityLocationObject>().Configure(root.name); root.AddComponent<RoaTerrainPlacement>().GroundOffset=root.transform.position.y;
            var row=new JObject{["id"]=root.name,["name"]=native==null?"Открытые ворота КПП":"Мешки с песком КПП",["model"]="cargoStack",["unityAuthored"]=true,["tags"]=new JArray(tags),["position"]=V(root.transform.position),["surfaceSourcePosition"]=V(new Vector3(root.transform.position.x,0,root.transform.position.z)),["rotation"]=V(root.transform.eulerAngles*Mathf.Deg2Rad),["scale"]=V(root.transform.localScale),["collision"]="solid",["vision"]=new JObject{["blocks"]=true}};
            if(native!=null)row["nativePrefab"]=native;
            foreach(var p in KromkaWorldSceneExporter.ExportedCollision(marker,row).Properties())row[p.Name]=p.Value.DeepClone(); return row;
        }
        [MenuItem("Realm of Ashes/Stvor/Build gate defences (save)")]
        public static void Build() => BuildCore(false);
        [MenuItem("Realm of Ashes/Stvor/Adjust gate leaves only (save)")]
        public static void AdjustLeaves() => BuildCore(true);
        static void BuildCore(bool leavesOnly)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first"); var scene=SceneManager.GetActiveScene();
            Need(scene.path==ScenePath && !scene.isDirty,"Open clean saved Stvor scene first"); Directory.CreateDirectory(Work);
            string snapshot=Work+"/before-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"); Directory.CreateDirectory(snapshot);
            Need(EditorSceneManager.SaveScene(scene,snapshot+"/live.unity",true),"Cannot preserve open scene");
            File.Copy(ScenePath,snapshot+"/city.unity"); string file=Repository+"/data/locations/sluiceCity.json"; File.Copy(file,snapshot+"/city.json");
            var city=JObject.Parse(File.ReadAllText(file)); var plan=JObject.Parse(File.ReadAllText(Repository+"/data/kromka/stvor-gate-defences.json"));
            var relocated=plan["sandbags"]["repositionForGateSweep"].Values<string>().ToHashSet(StringComparer.Ordinal);
            bool Replaced(string id)=>id.StartsWith(Prefix,StringComparison.Ordinal)&&(!leavesOnly||id.EndsWith("_gate",StringComparison.Ordinal)||relocated.Contains(id));
            string Protected(JObject d)=>new JArray(d["objects"].OfType<JObject>().Where(r=>!Replaced(r.Value<string>("id"))).OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal)).ToString();
            string unchanged=Protected(city); var location=scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var filter=location.GroundRenderer.GetComponent<MeshFilter>(); var terrain=filter.sharedMesh; ground=new RoaMeshSurfaceHeight(terrain.vertices.Select(filter.transform.TransformPoint).ToArray(),terrain.triangles);
            var existing=location.transform.Find("StvorGateDefences");
            if(existing!=null) { if(leavesOnly) { foreach(var child in existing.Cast<Transform>().Where(t=>t.name.EndsWith("_gate",StringComparison.Ordinal)).ToArray())Object.DestroyImmediate(child.gameObject); } else { Object.DestroyImmediate(existing.gameObject); existing=null; } }
            var owner=existing!=null?existing.gameObject:Holder(location.transform,"StvorGateDefences",Vector3.zero);
            if(!AssetDatabase.IsValidFolder(Art))AssetDatabase.CreateFolder("Assets/Art/Kromka","StvorGateDefences");
            string assetPath=Art+"/Geometry.asset"; bundle=AssetDatabase.LoadAssetAtPath<Mesh>(assetPath); part=0;
            if(bundle==null){bundle=new Mesh{name="StvorGateDefences"};AssetDatabase.CreateAsset(bundle,assetPath);}
            else if(!leavesOnly) foreach(var asset in AssetDatabase.LoadAllAssetsAtPath(assetPath).Where(a=>a!=bundle))Object.DestroyImmediate(asset,true);
            part=AssetDatabase.LoadAllAssetsAtPath(assetPath).Length;
            var mats=location.GetComponentsInChildren<Renderer>(true).SelectMany(r=>r.sharedMaterials).Where(m=>m!=null).Distinct().ToArray();
            Material Mat(string name)=>mats.First(m=>m.name.Contains(name));
            var metal=Mat("Uprava blue steel"); var concrete=Mat("Stvor dry block concrete"); var zinc=Mat("Galvanized steel");
            Material dirt=mats.FirstOrDefault(m=>m.name=="Compacted checkpoint earth"); if(!leavesOnly||dirt==null){dirt=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="Compacted checkpoint earth",color=new Color(.46f,.36f,.24f)};dirt.SetFloat("_Smoothness",.03f);Save(dirt);}
            var rows=city["objects"].OfType<JObject>().Where(r=>!r.Value<string>("id").StartsWith(Prefix,StringComparison.Ordinal)||leavesOnly&&!r.Value<string>("id").EndsWith("_gate",StringComparison.Ordinal)).ToDictionary(r=>r.Value<string>("id")); var evidence=new JArray();
            foreach(var spec in Layout()["gates"].OfType<JObject>())
            {
                string direction=spec.Value<string>("direction"); var inward=Inward(direction); var tangent=Vector3.Cross(Vector3.up,inward); var center=Center(spec); float half=spec.Value<float>("clearWidth")/2;
                var perimeter=Layout()["quarantinePerimeter"]; var opening=perimeter["openings"].OfType<JObject>().Single(o=>o.Value<string>("direction")==direction);
                float span=(opening.Value<float>("to")-opening.Value<float>("from"))/2,mid=(opening.Value<float>("to")+opening.Value<float>("from"))/2,edge=perimeter.Value<float>("halfExtent");
                var frame=inward.x==0?new Vector3(mid,0,-inward.z*edge):new Vector3(-inward.x*edge,0,mid);
                Bounds Column(float side)=>ColumnAt(location,frame+tangent*side*span);
                float Degrees(float side)=>plan["gate"]["leafAngles"]?[direction]?.Value<float>(side<0?"a":"b")??plan["gate"].Value<float>("openedDegrees");
                Vector3 Along(float side){float degrees=Degrees(side);Need(degrees>=60&&degrees<=90,"Unsupported partly open gate pose");return -tangent*side*Mathf.Cos(degrees*Mathf.Deg2Rad)+inward*Mathf.Sin(degrees*Mathf.Deg2Rad);}
                Vector3 Hinge(float side){var c=Column(side);return new Vector3(c.center.x,0,c.center.z)+inward*((Mathf.Abs(inward.x)*c.extents.x+Mathf.Abs(inward.z)*c.extents.z)+plan["gate"].Value<float>("insideOffsetFromColumnFace"));}
                float length=span-.1f,height=plan["gate"].Value<float>("leafHeight"),highest=float.NegativeInfinity;
                foreach(float side in new[]{-1f,1f})for(int i=0;i<=40;i++){var p=Hinge(side)+Along(side)*(length*i/40);highest=Mathf.Max(highest,Soil(p.x,p.z));}
                // Each gate's ground reference belongs to its leaf support strip,
                // not the lower road center between the two hinge columns.
                var gate=Holder(owner.transform,Prefix+direction+"_gate",new Vector3(center.x,highest,center.z));
                var b=new RoaStvorInfrastructureGeometry.Builder(gate,Save); var gates=new JArray(); var bagReports=new JArray();
                foreach(float side in new[]{-1f,1f})
                {
                    var along=Along(side);var column=Column(side);var hinge=Hinge(side);var start=hinge;var end=start+along*length;
                    float Bottom(Vector3 p)=>Soil(p.x,p.z)+plan["gate"].Value<float>("hingeClearance");
                    float baseY=Bottom(start),endBase=Bottom(end);
                    // A rigid leaf is supported by three real hinges and an end catch.
                    Need(baseY+height-.17f<column.max.y,"Gate upper hinge exceeds native pillar");
                    foreach(float y in new[]{baseY+.32f,baseY+height*.5f,baseY+height-.32f}) {
                        b.WorldBox("Steel hinge bracket",new Vector3(hinge.x,y,hinge.z)-inward*.08f,new Vector3(.3f,.3f,.18f),tangent*side,zinc,false,.01f);
                        b.WorldBox("Steel hinge pin",new Vector3(start.x,y,start.z),new Vector3(.15f,.34f,.15f),along,zinc,false,.01f);
                    }
                    // Fabricated raked leaves follow their actual support strip.
                    // Both leaves keep their own hinge height on sloping ground.
                    for(float at=0;at<length-.001f;at+=.36f){var a=start+along*at;var c=start+along*Mathf.Min(length,at+.36f);float low=Bottom(a),high=Bottom(c);
                        foreach(float y in new[]{.08f,height-.08f,1.15f})b.WorldBeam(new Vector3(a.x,low+y,a.z),new Vector3(c.x,high+y,c.z),.075f,metal);
                        b.WorldBox("Gate reinforced lower sheet",new Vector3((a.x+c.x)/2,(low+high)/2+.55f,(a.z+c.z)/2),new Vector3(Vector3.Distance(a,c)+.008f,.65f,.045f),along,metal,false,.008f);}
                    for(float at=0;at<=length+.001f;at+=.36f) {
                        var p=start+along*Mathf.Min(length,at); b.WorldBox("Gate steel grille",new Vector3(p.x,Bottom(p)+height/2,p.z),new Vector3(.055f,height-.25f,.065f),along,metal,false,.003f);
                    }
                    b.WorldBox("Gate closing stile",new Vector3(end.x,endBase+height/2,end.z),new Vector3(.15f,height,.16f),along,metal,false,.01f);
                    b.WorldBeam(new Vector3(start.x,baseY+.2f,start.z),new Vector3(end.x,endBase+height-.2f,end.z),.055f,zinc);
                    for(float at=0;at<length-.001f;at+=1.1f){float stop=Mathf.Min(length,at+1.1f),low=float.PositiveInfinity,high=float.NegativeInfinity;for(int i=0;i<=8;i++){var p=start+along*Mathf.Lerp(at,stop,i/8f);float bottom=Bottom(p);low=Mathf.Min(low,bottom);high=Mathf.Max(high,bottom+height);}var centerPart=start+along*((at+stop)/2);b.WorldCollider("Ground fitted gate leaf collision",new Vector3(centerPart.x,(low+high)/2,centerPart.z),new Vector3(stop-at+.006f,high-low,.18f),along);}
                    float endSoil=Soil(end.x,end.z); b.WorldBox("Gate open-position catch",new Vector3(end.x,(endSoil+endBase+.5f)/2,end.z),new Vector3(.18f,endBase+.5f-endSoil,.22f),along,zinc,true,.008f);
                    b.WorldBox("Catch ground shoe",new Vector3(end.x,endSoil+.015f,end.z),new Vector3(.5f,.16f,.5f),Vector3.right,concrete,true,.015f);
                    var groundSamples=new JArray();for(int i=0;i<=40;i++){var p=start+along*(length*i/40);groundSamples.Add(new JObject{["x"]=p.x,["z"]=p.z,["soilY"]=Soil(p.x,p.z),["bottomFrameCenterY"]=Bottom(p)+.08f});}
                    gates.Add(new JObject{["side"]=side,["nativeHingeColumn"]=B(column),["hinge"]=V(hinge),["leafStart"]=V(new Vector3(start.x,baseY,start.z)),["leafEnd"]=V(new Vector3(end.x,endBase,end.z)),["leafLength"]=length,["openedDegrees"]=Degrees(side),["groundProfile"]=groundSamples});
                    if(!leavesOnly){var shoulder=tangent*side;var bagCenter=center+shoulder*(half+plan["sandbags"].Value<float>("sideOffsetBeyondClearWidth")); bagCenter=inward.x==0?new Vector3(bagCenter.x,0,frame.z):new Vector3(frame.x,0,bagCenter.z);bagCenter+=inward*plan["sandbags"].Value<float>("inwardOffsetFromWall");
                    var bag=BuildBag(owner,scene,plan,bagCenter,(-inward-shoulder).normalized,inward,spec["corridor"],Prefix+direction+"_sandbags_"+(side<0?"a":"b"),dirt,out JObject bagReport);
                    rows[bag.name]=Finish(bag,plan["sandbags"].Value<string>("nativePrefab")); bagReports.Add(bagReport);}
                }
                b.Flush(); rows[gate.name]=Finish(gate);
                evidence.Add(new JObject{["direction"]=direction,["center"]=V(center),["actualWallFrame"]=V(frame),["wallOpeningWidth"]=span*2,["clearWidth"]=half*2,["leaves"]=gates,["sandbags"]=bagReports});
            }
            var movedBags=new JArray();
            foreach(string id in relocated){var prior=owner.transform.Find(id);Need(prior!=null,"Retained sandbag post missing");var placement=plan["sandbags"]["gateSweepPlacement"][id];var at=new Vector3(placement.Value<float>("x"),0,placement.Value<float>("z"));var facing=Quaternion.Euler(0,placement.Value<float>("yawRadians")*Mathf.Rad2Deg,0)*Vector3.forward;string direction=id.Substring(Prefix.Length).Split('_')[0];var spec=Layout()["gates"].OfType<JObject>().Single(g=>g.Value<string>("direction")==direction);var inward=Inward(direction);Object.DestroyImmediate(prior.gameObject);
                var bag=BuildBag(owner,scene,plan,at,facing,inward,spec["corridor"],id,dirt,out JObject details);rows[id]=Finish(bag,plan["sandbags"].Value<string>("nativePrefab"));movedBags.Add(details);}
            city["objects"]=new JArray(rows.Values.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal)); Need(Protected(city)==unchanged,"Unrelated city rows changed"); Need(filter.sharedMesh==terrain,"Gate build changed saved terrain");
            location.RebuildIndex(); AssetDatabase.SaveAssets(); Physics.SyncTransforms();
            File.WriteAllText(file,city.ToString(Newtonsoft.Json.Formatting.Indented)+"\n"); EditorSceneManager.MarkSceneDirty(scene); Need(EditorSceneManager.SaveScene(scene),"Could not save gate scene");
            File.WriteAllText(Work+"/saved.json",new JObject{["status"]="SAVED_NOT_RUNTIME_ACCEPTED",["gates"]=evidence,["relocatedSandbags"]=movedBags,["backup"]=snapshot,["unrelatedCityRowsPreserved"]=true,["terrainPreserved"]=true,["objectsAdded"]=leavesOnly?0:12}.ToString());
            Debug.Log("[STVOR GATES] Saved four double gates and eight native sandbag positions");
        }
        static GameObject BuildBag(GameObject owner,Scene scene,JObject plan,Vector3 at,Vector3 facing,Vector3 inward,JToken corridor,string id,Material dirt,out JObject report)
        {
            var root=Holder(owner.transform,id,new Vector3(at.x,0,at.z)); root.transform.rotation=Quaternion.LookRotation(facing,Vector3.up);
            var native=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Assets+plan["sandbags"].Value<string>("nativePrefab")+".prefab"),scene); native.transform.SetParent(root.transform,false);
            var scale=native.transform.localScale; var bounds=BoundsOf(native); var localCenter=root.transform.InverseTransformPoint(bounds.center); native.transform.localPosition-=new Vector3(localCenter.x,bounds.min.y,localCenter.z);
            var nativePoints=native.GetComponentsInChildren<MeshFilter>(true).SelectMany(f=>f.sharedMesh.vertices.Select(v=>root.transform.InverseTransformPoint(f.transform.TransformPoint(v)))).ToArray();
            var localBounds=new Bounds(nativePoints[0],Vector3.zero);foreach(var v in nativePoints)localBounds.Encapsulate(v);
            Bounds CandidateBounds(){var result=new Bounds(root.transform.TransformPoint(localBounds.center+localBounds.extents),Vector3.zero);for(int i=0;i<8;i++)result.Encapsulate(root.transform.TransformPoint(localBounds.center+Vector3.Scale(localBounds.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1))));return result;}
            Physics.SyncTransforms();
            var obstacles=owner.transform.parent.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger&&c.gameObject.activeInHierarchy&&!c.transform.IsChildOf(root.transform)&&c.GetComponentInParent<KromkaPlacedObjectAuthoring>()?.BlocksMovement==true).Select(c=>c.bounds).ToArray();
            var across=Vector3.Cross(Vector3.up,inward); float best=float.PositiveInfinity;var chosen=at;var rotation=root.transform.rotation;Bounds support=default;float low=0,high=0;
            var adjustments=new[]{0f,.25f,-.25f,.5f,-.5f,.75f,-.75f,1f,-1f,1.5f,-1.5f,2f,-2f,2.5f,-2.5f,3f,-3f,3.5f,-3.5f,4f,-4f};
            foreach(float along in adjustments)foreach(float side in adjustments)foreach(float blend in new[]{1f,.66f,.33f,0f}) {
                if(along*along+side*side>Mathf.Min(best,16f))continue;
                root.transform.position=at+inward*along+across*side;root.transform.rotation=Quaternion.LookRotation(Vector3.Slerp(-inward,facing,blend),Vector3.up);
                bounds=CandidateBounds();var candidate=new Bounds(bounds.center,new Vector3(bounds.size.x+.14f,0,bounds.size.z+.14f));
                if(candidate.min.x<=-80||candidate.max.x>=80||candidate.min.z<=-80||candidate.max.z>=80)continue;
                if(candidate.min.x<corridor.Value<float>("maxX")&&candidate.max.x>corridor.Value<float>("minX")&&candidate.min.z<corridor.Value<float>("maxZ")&&candidate.max.z>corridor.Value<float>("minZ"))continue;
                if(obstacles.Any(o=>candidate.min.x<o.max.x+.1f&&candidate.max.x>o.min.x-.1f&&candidate.min.z<o.max.z+.1f&&candidate.max.z>o.min.z-.1f))continue;
                var firing=root.transform.position-root.transform.forward*1.2f;
                if(Mathf.Abs(firing.x)>75.3f||Mathf.Abs(firing.z)>75.3f)continue;
                if(obstacles.Any(o=>{float dx=Mathf.Max(o.min.x-firing.x,0,firing.x-o.max.x),dz=Mathf.Max(o.min.z-firing.z,0,firing.z-o.max.z);return dx*dx+dz*dz<.55f*.55f;}))continue;
                Range(candidate,out float bottom,out float candidateTop);if(candidateTop-bottom>.32f)continue;
                float score=along*along+side*side+(1-blend)*.12f+(candidateTop-bottom)*.1f;
                if(score>=best)continue;best=score;chosen=root.transform.position;rotation=root.transform.rotation;support=candidate;low=bottom;high=candidateTop;
            }
            Need(!float.IsPositiveInfinity(best),"No supported clear shoulder for "+id);root.transform.SetPositionAndRotation(chosen+Vector3.up*(high+.015f),rotation);
            var pad=new RoaStvorInfrastructureGeometry.Builder(root,Save); float top=high+.015f;
            for(float x=support.min.x;x<support.max.x-.001f;x+=.2f)for(float z=support.min.z;z<support.max.z-.001f;z+=.2f) {
                float right=Mathf.Min(support.max.x,x+.2f),north=Mathf.Min(support.max.z,z+.2f);
                pad.WorldQuad(new Vector3(x,top,z),new Vector3(right,top,z),new Vector3(right,top,north),new Vector3(x,top,north),dirt);
            }
            var corners=new[]{new Vector3(support.min.x,0,support.min.z),new Vector3(support.max.x,0,support.min.z),new Vector3(support.max.x,0,support.max.z),new Vector3(support.min.x,0,support.max.z)};
            for(int i=0;i<4;i++){var a=corners[i];var c=corners[(i+1)%4];pad.WorldQuad(new Vector3(a.x,Soil(a.x,a.z)-.02f,a.z),new Vector3(c.x,Soil(c.x,c.z)-.02f,c.z),new Vector3(c.x,top,c.z),new Vector3(a.x,top,a.z),dirt);}
            foreach(var mesh in pad.Flush())mesh.AddComponent<RoaAuthoredWalkFloor>();
            // This imported prefab carries a convex collider wider/deeper than
            // its visible bags. Fit the replacement to actual native vertices.
            foreach(var c in native.GetComponentsInChildren<Collider>(true)){c.enabled=false;PrefabUtility.RecordPrefabInstancePropertyModifications(c);}
            var fitted=root.AddComponent<BoxCollider>();fitted.center=localBounds.center;fitted.size=localBounds.size;
            Need(native.transform.localScale==scale,"Native sandbags resized"); bounds=BoundsOf(native);
            Need(Mathf.Abs(bounds.min.x)<80&&Mathf.Abs(bounds.max.x)<80&&Mathf.Abs(bounds.min.z)<80&&Mathf.Abs(bounds.max.z)<80,"Sandbag outside location");
            report=new JObject{["id"]=id,["bounds"]=B(bounds),["nativeScale"]=V(scale),["facingYaw"]=root.transform.eulerAngles.y,["firingPosition"]=V(root.transform.position-root.transform.forward*1.2f),["foundationMinSoil"]=low,["foundationMaxSoil"]=high,["nativeBaseY"]=bounds.min.y,["collisionPolicy"]="box fitted to unchanged native mesh vertices"}; return root;
        }
    }
}
#endif
