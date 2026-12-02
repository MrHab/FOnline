#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Saved-only contact dispatch. This partial is a normal compiled and bound
    // editor source; it never changes terrain, scene objects or model geometry.
    public static partial class RoaDryRoadNativePhysicalCapture
    {
        private static bool IsSavedSolidId(string id)=>id=="s03_sc2_0"||id=="s12_sc0_1"||id=="s24_sc0_3"||id=="s24_sc0_4"||id=="s35_sc0_2"||id=="s50_sc2_0"||id=="s64_sc0_2"||id=="s64_sc0_3";
        internal static JObject CaptureSavedContactWithNaturalSolids(RoaSectorSurface.Profile p,RoaUnityLocationScene location,JObject definition,JObject request,JObject owner)
        {
            if(p.zoneId!="z_14_10")return CaptureSavedContact(p,location,definition,request,owner);
            Require(request.Value<bool?>("finalSavedContactOnly")==true&&request.Value<bool?>("bearingDiagnosticOnly")!=true,"solid contact requires explicit final Saved mode");
            CheckBindings(request);string definitionFile=Bound(request,(JObject)owner["definition"]);
            Require(JToken.DeepEquals(JObject.Parse(File.ReadAllText(definitionFile)),definition),"saved solid canonical source differs");
            string sceneFile=Bound(request,(JObject)owner["scene"]);Require(location?.GroundRenderer!=null&&Path.GetFullPath(location.gameObject.scene.path)==sceneFile,"saved solid actual scene differs");
            var filter=location.GroundRenderer.GetComponent<MeshFilter>();Require(filter?.sharedMesh!=null&&AssetDatabase.Contains(filter.sharedMesh),"saved solid ground is not persisted");
            var mesh=filter.sharedMesh;Require(location.GroundRenderer.GetComponents<MeshCollider>().Count(c=>c.enabled&&c.gameObject.activeInHierarchy&&!c.isTrigger&&c.sharedMesh==mesh)==1,"saved solid ground collider differs");
            var groundVertices=Positions(mesh).Select(filter.transform.TransformPoint).ToArray();var groundIndices=SavedSolidIndices(mesh);Require(groundVertices.Length>0&&groundIndices.Length>0&&groundVertices.All(SavedSolidFinite)&&groundIndices.All(i=>i>=0&&i<groundVertices.Length),"saved solid world ground buffers invalid");
            var sources=new JArray{AssetProof(AssetDatabase.GetAssetPath(mesh))};Mesh world=null;
            try
            {
                world=new Mesh{name="ReadOnlySavedSolidGroundProxy",indexFormat=groundVertices.Length>65535?IndexFormat.UInt32:IndexFormat.UInt16};world.vertices=groundVertices;world.triangles=groundIndices;world.RecalculateBounds();
                RoaNativeBearingSemantics semantics=null;if(owner["bearingSemantics"]!=null)semantics=new RoaNativeBearingSemantics((JObject)owner["bearingSemantics"],r=>Bound(request,r),definitionFile,p.zoneId,p.locationId);
                // ALL canonical IDs and full native volumes still pass the SAME
                // shared inventory. Only the contact law of eight IDs is delegated.
                var raw=CaptureBearingsInScope(p,location,definition,world,sources,semantics,(id,v)=>!IsSavedSolidId(id),false);
                raw["savedGenericContactSubsetOnly"]=true;raw["fullSavedContactEvaluated"]=false;raw["contactDispatch"]="EXACT_EIGHT_IDS_DELEGATED_TO_ACTUAL_SOLID_CONTACT";
                var inventory=((JArray)raw["inventory"]).OfType<JObject>().ToArray();var delegated=inventory.Where(r=>(r.Value<string>("status")??"")=="ACTUAL_COMPLETE_GEOMETRY_OUTSIDE_FINITE_CONTACT_SCOPE").ToArray();
                Require(delegated.All(r=>IsSavedSolidId(r.Value<string>("id"))&&r.Value<bool?>("bearingContactAccepted")==false),"unexpected generic contact delegation");
                var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.gameObject!=location.GroundRenderer.gameObject&&m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null).ToDictionary(m=>m.StableObjectId,StringComparer.Ordinal);
                var canonical=((JArray)definition["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);var typed=new Dictionary<string,JObject>(StringComparer.Ordinal);
                var ground=new SavedSolidGroundIndex(groundVertices,groundIndices);var sampler=new RoaMeshSurfaceHeight(world);
                foreach(var row in delegated)
                {
                    string id=row.Value<string>("id");Require(canonical.TryGetValue(id,out var source),"delegated canonical solid absent");Require(markers.TryGetValue(id,out var marker),"delegated actual solid absent");
                    JObject proof;try{proof=SavedSolidContact(p,source,marker,ground,sampler);Require(proof.Value<string>("actualFullNativeGeometryHash")==row.Value<string>("nativeContactScopeInputGeometryHash"),"solid contact and protected native body differ");}catch(Exception error){proof=new JObject{["id"]=id,["model"]=source["model"]?.DeepClone(),["bearingContactAccepted"]=false,["failure"]=error.ToString()};}
                    typed.Add(id,proof);
                }
                Require(typed.Count==delegated.Length,"solid contact ID join incomplete");
                var result=(JObject)raw.DeepClone();var finalInventory=new JArray();
                foreach(var original in inventory)
                {
                    var row=(JObject)original.DeepClone();string id=row.Value<string>("id");
                    if(typed.TryGetValue(id,out var proof))
                    {
                        bool accepted=proof.Value<bool?>("bearingContactAccepted")==true;row["status"]=accepted?"ACTUAL_SAVED_NATIVE_SOLID_FINITE_SURFACE_CONTACT_CHECKED":"HOLD_SAVED_NATIVE_SOLID_CONTACT";row["bearingContactAccepted"]=accepted;row["finalSavedContactRequired"]=true;row.Remove("finiteConstructionContactRequired");
                        row["knownProducerBearing"]=proof;row["actualBaseVertices"]=proof["actualContactPoints"]?.DeepClone()??new JArray();row["minimumGap"]=proof["minimumContactGap"]?.DeepClone()??JValue.CreateNull();row["maximumGap"]=proof["maximumContactGap"]?.DeepClone()??JValue.CreateNull();
                    }
                    Require(!(row.Value<string>("status")??"").Contains("OUTSIDE_FINITE")&&(row.Value<bool?>("bearingContactAccepted")!=false||typed.ContainsKey(id)),"unexpected unaccepted object in full Saved contact join");finalInventory.Add(row);
                }
                Require(finalInventory.Count==canonical.Count&&finalInventory.OfType<JObject>().Select(r=>r.Value<string>("id")).Distinct(StringComparer.Ordinal).Count()==canonical.Count,"full Saved solid ID closure differs");
                result["inventory"]=finalInventory;result["rawGenericContactSubpass"]=raw;result["typedSolidContactResults"]=new JArray(typed.Values);result["fullSavedContactEvaluated"]=true;result["finiteConstructionScopeApplied"]=false;result["exactDisjointContactJoinVerified"]=true;result["allRetainedContactsAccepted"]=finalInventory.OfType<JObject>().All(q=>q.Value<bool?>("bearingContactAccepted")!=false);
                result["actualSavedGroundAsset"]=AssetDatabase.GetAssetPath(mesh);result["actualSavedGroundWorldMeshSHA256"]=MeshHash(groundVertices,groundIndices);result["actualSavedGroundEnabledMatchingMeshColliderVerified"]=true;result["savedGroundNativeParts"]=sources;
                var matrix=new JArray();for(int i=0;i<16;i++)matrix.Add(filter.transform.localToWorldMatrix[i]);result["actualSavedGroundLocalToWorld"]=matrix;
                Require(JToken.DeepEquals(result["volumes"],raw["volumes"]),"solid contact changed complete protected native volumes");VerifyDiscovered(result);CheckBindings(request);return result;
            }
            finally{if(world!=null)Object.DestroyImmediate(world);}
        }
        private static bool SavedSolidFinite(Vector3 v)=>float.IsFinite(v.x)&&float.IsFinite(v.y)&&float.IsFinite(v.z);
        private static bool SavedSolidAuthoredActive(Transform t,Transform root){for(;;){if(t==null||!t.gameObject.activeSelf)return false;if(t==root)return true;t=t.parent;}}
        private static string SavedSolidKey(Transform t,Transform root){var a=new List<string>();while(t!=root){Require(t!=null,"solid part outside reference root");a.Add(t.name+"#"+t.GetSiblingIndex());t=t.parent;}a.Reverse();return string.Join("/",a);}
        private static int[] SavedSolidIndices(Mesh mesh)
        {
            var result=new List<int>();using(var data=Mesh.AcquireReadOnlyMeshData(mesh))for(int s=0;s<mesh.subMeshCount;s++){var sub=data[0].GetSubMesh(s);Require(sub.topology==MeshTopology.Triangles&&sub.indexCount%3==0,"solid/ground topology is not triangles");for(int i=0;i<sub.indexCount;i++){int q=sub.indexStart+i;result.Add((mesh.indexFormat==IndexFormat.UInt16?data[0].GetIndexData<ushort>()[q]:(int)data[0].GetIndexData<uint>()[q])+sub.baseVertex);}}return result.ToArray();
        }
        private static JObject SavedSolidContact(RoaSectorSurface.Profile profile,JObject source,KromkaPlacedObjectAuthoring marker,SavedSolidGroundIndex ground,RoaMeshSurfaceHeight sampler)
        {
            string id=source.Value<string>("id"),model=source.Value<string>("model"),prefabKey=model=="rubbleRock"?"rubble_rock":model=="tireStack"?"tire_stack":null;
            Require(IsSavedSolidId(id)&&prefabKey!=null&&source.Value<string>("prefab")==prefabKey&&source.Value<string>("role")=="cover"&&source.Value<string>("collision")=="solid","unknown Saved native solid source");
            Require(marker.StableObjectId==id&&marker.ServerArchetypeId==model&&marker.ServerAuthoritative&&marker.BlocksMovement&&marker.gameObject.activeInHierarchy,"Saved solid marker/source identity differs");
            var pos=source["surfaceSourcePosition"]??source["position"];var rot=source["rotation"];var scale=source["scale"];var s=new Vector3(scale.Value<float>("x"),scale.Value<float>("y"),scale.Value<float>("z"));var r=new Vector3(rot.Value<float>("x"),rot.Value<float>("y"),rot.Value<float>("z"));
            Require(s.x>0&&s.x==s.y&&s.x==s.z&&r.x==0&&r.z==0,"unsupported Saved solid authored frame");var changes=(profile.placements??Array.Empty<RoaSectorSurface.Placement>()).Where(q=>q.id==id).ToArray();Require(changes.Length<=1&&!changes.Any(q=>q.remove),"ambiguous Saved solid placement");float x=changes.Length==1?changes[0].x:pos.Value<float>("x"),z=changes.Length==1?changes[0].z:pos.Value<float>("z");
            Require(Mathf.Abs(marker.transform.position.x-x)<.0001f&&Mathf.Abs(marker.transform.position.z-z)<.0001f&&Quaternion.Angle(marker.transform.rotation,Quaternion.Euler(r*Mathf.Rad2Deg))<.001f&&(marker.transform.localScale-s).sqrMagnitude<1e-8f,"Saved solid actual source frame differs");
            var prefab=RoaApocalypseModels.EnvironmentForSource(prefabKey,model);Require(prefab!=null,"Saved solid exact source prefab absent");var visual=marker.transform.Find(RoaApocalypseVisuals.ChildName);Require(visual!=null&&Quaternion.Angle(visual.localRotation,prefab.transform.localRotation)<.001f,"Saved solid visual frame differs");
            var actual=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();var reference=prefab.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&SavedSolidAuthoredActive(f.transform,prefab.transform)).ToArray();
            Require(actual.Length==1&&reference.Length==1&&!marker.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(q=>q.enabled&&q.gameObject.activeInHierarchy),"Saved solid complete native inventory differs");var a=actual[0];var b=reference[0];string file=model=="rubbleRock"?"SM_Env_Rock_02.fbx":"SM_Prop_Tire_Pile_01.fbx";
            Require(a.sharedMesh==b.sharedMesh&&AssetDatabase.GetAssetPath(a.sharedMesh)=="Assets/Synty/PolygonApocalypse/Models/"+file&&SavedSolidKey(a.transform,visual)==SavedSolidKey(b.transform,prefab.transform),"Saved solid actual reference mesh/hierarchy differs");var am=RoaApocalypseVisuals.ImportedPartMatrix(a.transform,visual);var bm=RoaApocalypseVisuals.ImportedPartMatrix(b.transform,prefab.transform);for(int i=0;i<16;i++)Require(Mathf.Abs(am[i]-bm[i])<=.00002f,"Saved solid native child matrix differs");Require((a.transform.lossyScale-b.transform.lossyScale).sqrMagnitude<=1e-8f,"Saved solid native size differs");
            var local=Positions(a.sharedMesh);var indices=SavedSolidIndices(a.sharedMesh);Require(local.Length==(model=="rubbleRock"?294:1728)&&indices.Length==(model=="rubbleRock"?342:2880),"Saved solid native buffer inventory differs");var vertices=local.Select(a.transform.TransformPoint).ToArray();Require(vertices.All(SavedSolidFinite),"Saved solid nonfinite vertex");var components=SavedSolidComponents(vertices,indices,model);var evaluated=SavedSolidEvaluate(vertices,indices,components,ground,sampler,true);
            // Counterexamples use copies only; no scene Transform or Mesh changes.
            float low=ground.Vertices.Min(q=>q.y),high=ground.Vertices.Max(q=>q.y);var above=vertices.Select(q=>q+Vector3.up*(high-vertices.Min(v=>v.y)+1)).ToArray();var buried=vertices.Select(q=>q+Vector3.up*(low-vertices.Max(v=>v.y)-1)).ToArray();var air=SavedSolidEvaluate(above,indices,components,ground,sampler,false);var under=SavedSolidEvaluate(buried,indices,components,ground,sampler,false);Require(!air.Accepted&&!under.Accepted,"Saved solid above/buried counterexample falsely accepted");
            if(evaluated.Accepted)RoaNativeBearingSemantics.Contact(evaluated.Contacts,sampler,id);return new JObject{["id"]=id,["supportedComponents"]=evaluated.Supported,["exposedComponents"]=evaluated.Exposed,["kind"]="savedKnownNonPlanarNativeSolid",["model"]=model,["sourcePrefab"]=prefabKey,["actualReferencePrefab"]=AssetProof(AssetDatabase.GetAssetPath(prefab)),["actualReferenceMesh"]=AssetProof(AssetDatabase.GetAssetPath(a.sharedMesh)),["actualFullNativeGeometryHash"]=MeshHash(vertices,Array.Empty<int>()),["actualNativeTriangleHash"]=MeshHash(vertices,indices),["closedOrientedComponents"]=components.Count,["allComponentsHaveFiniteNativeLowerFaceSoilContact"]=evaluated.Supported==components.Count,["allComponentsHaveExposedUpperSurface"]=evaluated.Exposed==components.Count,["actualComponentPatches"]=evaluated.Details,["actualContactPoints"]=new JArray(evaluated.Contacts.Select(V)),["minimumContactGap"]=double.IsFinite(evaluated.Minimum)?new JValue(evaluated.Minimum):JValue.CreateNull(),["maximumContactGap"]=double.IsFinite(evaluated.Maximum)?new JValue(evaluated.Maximum):JValue.CreateNull(),["existingFourCentimetreContactBandUnchanged"]=true,["allNativeGeometryStillProtected"]=true,["virtualAboveGroundRejected"]=!air.Accepted,["virtualWhollyBuriedRejected"]=!under.Accepted,["realSceneMovedForCounterexamples"]=false,["sourceHeightQueries"]=0,["bearingContactAccepted"]=evaluated.Accepted};
        }
        private static List<int[]> SavedSolidComponents(Vector3[] vertices,int[] indices,string model)
        {
            var weld=new Dictionary<Vector3,int>();var unique=new List<Vector3>();var map=new int[vertices.Length];for(int i=0;i<vertices.Length;i++){if(!weld.TryGetValue(vertices[i],out int n)){n=unique.Count;weld.Add(vertices[i],n);unique.Add(vertices[i]);}map[i]=n;}
            int[] parent=Enumerable.Range(0,unique.Count).ToArray();int Find(int n){while(parent[n]!=n){parent[n]=parent[parent[n]];n=parent[n];}return n;}void Union(int a,int b){parent[Find(a)]=Find(b);}
            var edges=new Dictionary<(int,int),(int count,int balance)>();for(int i=0;i<indices.Length;i+=3){int a=map[indices[i]],b=map[indices[i+1]],c=map[indices[i+2]];Require(a!=b&&b!=c&&c!=a,"Saved solid degenerate welded face");Union(a,b);Union(b,c);foreach(var e in new[]{(a,b),(b,c),(c,a)}){var key=(Math.Min(e.Item1,e.Item2),Math.Max(e.Item1,e.Item2));edges.TryGetValue(key,out var old);edges[key]=(old.count+1,old.balance+(e.Item1<e.Item2?1:-1));}}
            Require(edges.Values.All(e=>e.count==2&&e.balance==0),"Saved solid shell is not closed/oppositely oriented");var groups=new Dictionary<int,List<int>>();for(int i=0;i<indices.Length;i+=3){int root=Find(map[indices[i]]);if(!groups.TryGetValue(root,out var f))groups[root]=f=new List<int>();f.Add(i);}Require(groups.Count==(model=="rubbleRock"?1:4),"Saved solid component topology differs");
            foreach(var g in groups.Values){var ids=g.SelectMany(i=>new[]{map[indices[i]],map[indices[i+1]],map[indices[i+2]]}).Distinct().ToArray();Require(ids.Length==(model=="rubbleRock"?59:120)&&g.Count==(model=="rubbleRock"?114:240),"Saved solid complete component topology differs");var origin=new SavedSolidPoint(unique[ids[0]]);double volume=0;foreach(int i in g){var a=new SavedSolidPoint(vertices[indices[i]])-origin;var b=new SavedSolidPoint(vertices[indices[i+1]])-origin;var c=new SavedSolidPoint(vertices[indices[i+2]])-origin;volume+=a.X*(b.Y*c.Z-b.Z*c.Y)-a.Y*(b.X*c.Z-b.Z*c.X)+a.Z*(b.X*c.Y-b.Y*c.X);}Require(double.IsFinite(volume)&&volume>0,"Saved solid component orientation/volume invalid");}return groups.Values.Select(g=>g.ToArray()).ToList();
        }
        private readonly struct SavedSolidPoint
        {
            public readonly double X,Y,Z;public SavedSolidPoint(double x,double y,double z){X=x;Y=y;Z=z;}public SavedSolidPoint(Vector3 v):this(v.x,v.y,v.z){}public Vector3 Vector=>new Vector3((float)X,(float)Y,(float)Z);
            public static SavedSolidPoint operator +(SavedSolidPoint a,SavedSolidPoint b)=>new SavedSolidPoint(a.X+b.X,a.Y+b.Y,a.Z+b.Z);public static SavedSolidPoint operator -(SavedSolidPoint a,SavedSolidPoint b)=>new SavedSolidPoint(a.X-b.X,a.Y-b.Y,a.Z-b.Z);public static SavedSolidPoint operator *(SavedSolidPoint a,double f)=>new SavedSolidPoint(a.X*f,a.Y*f,a.Z*f);
        }
        private static List<SavedSolidPoint> SavedSolidClip(List<SavedSolidPoint> polygon,Func<SavedSolidPoint,double> distance)
        {
            var result=new List<SavedSolidPoint>();if(polygon.Count==0)return result;var a=polygon[polygon.Count-1];double da=distance(a);foreach(var b in polygon){double db=distance(b);if((da>=0)!=(db>=0)){double t=da/(da-db);result.Add(a+(b-a)*t);}if(db>=0)result.Add(b);a=b;da=db;}return result;
        }
        private static double SavedSolidArea(IReadOnlyList<SavedSolidPoint> p){if(p.Count<3)return 0;double s=0;var a=p[0];for(int i=1;i+1<p.Count;i++){var b=p[i]-a;var c=p[i+1]-a;s+=b.X*c.Z-b.Z*c.X;}return Math.Abs(s)*.5;}
        private sealed class SavedSolidGroundIndex
        {
            public readonly Vector3[] Vertices;public readonly int[] Indices;private readonly Bounds bounds;private readonly Dictionary<int,List<int>> buckets=new Dictionary<int,List<int>>();
            public SavedSolidGroundIndex(Vector3[] v,int[] ids){Vertices=v;Indices=ids;var box=new Bounds(v[0],Vector3.zero);foreach(var p in v)box.Encapsulate(p);bounds=box;Require(bounds.size.x>0&&bounds.size.z>0,"saved solid ground extent invalid");for(int i=0;i<ids.Length;i+=3){var a=v[ids[i]];var b=v[ids[i+1]];var c=v[ids[i+2]];for(int z=Z(Mathf.Min(a.z,b.z,c.z));z<=Z(Mathf.Max(a.z,b.z,c.z));z++)for(int x=X(Mathf.Min(a.x,b.x,c.x));x<=X(Mathf.Max(a.x,b.x,c.x));x++){int key=z*32+x;if(!buckets.TryGetValue(key,out var list))buckets[key]=list=new List<int>();list.Add(i);}}}
            private int X(float x)=>Mathf.Clamp(Mathf.FloorToInt((x-bounds.min.x)/bounds.size.x*32),0,31);private int Z(float z)=>Mathf.Clamp(Mathf.FloorToInt((z-bounds.min.z)/bounds.size.z*32),0,31);
            public IEnumerable<int> Near(Vector3 a,Vector3 b,Vector3 c){float minX=Mathf.Min(a.x,b.x,c.x),maxX=Mathf.Max(a.x,b.x,c.x),minZ=Mathf.Min(a.z,b.z,c.z),maxZ=Mathf.Max(a.z,b.z,c.z);var seen=new HashSet<int>();for(int z=Z(minZ);z<=Z(maxZ);z++)for(int x=X(minX);x<=X(maxX);x++)if(buckets.TryGetValue(z*32+x,out var list))foreach(int i in list)if(seen.Add(i)){var p=Vertices[Indices[i]];var q=Vertices[Indices[i+1]];var r=Vertices[Indices[i+2]];if(Mathf.Max(p.x,q.x,r.x)<minX||Mathf.Min(p.x,q.x,r.x)>maxX||Mathf.Max(p.z,q.z,r.z)<minZ||Mathf.Min(p.z,q.z,r.z)>maxZ)continue;yield return i;}}
        }
        private sealed class SavedSolidEvaluation
        {
            public int Supported,Exposed;public bool Accepted;public double Minimum=double.PositiveInfinity,Maximum=double.NegativeInfinity;public readonly List<Vector3> Contacts=new List<Vector3>();public readonly JArray Details=new JArray();
        }
        private static SavedSolidEvaluation SavedSolidEvaluate(Vector3[] v,int[] ids,List<int[]> components,SavedSolidGroundIndex ground,RoaMeshSurfaceHeight sampler,bool record)
        {
            var result=new SavedSolidEvaluation();int componentIndex=0;foreach(var faces in components)
            {
                bool support=false,exposed=false;double contactArea=0;JObject supportEvidence=null;
                foreach(int i in faces)
                {
                    Vector3 av=v[ids[i]],bv=v[ids[i+1]],cv=v[ids[i+2]];double normalY=((double)bv.z-av.z)*((double)cv.x-av.x)-((double)bv.x-av.x)*((double)cv.z-av.z);if(normalY==0)continue;
                    foreach(int j in ground.Near(av,bv,cv))
                    {
                        Vector3 ga=ground.Vertices[ground.Indices[j]],gb=ground.Vertices[ground.Indices[j+1]],gc=ground.Vertices[ground.Indices[j+2]];double den=((double)gb.z-gc.z)*((double)ga.x-gc.x)+((double)gc.x-gb.x)*((double)ga.z-gc.z);if(Math.Abs(den)<1e-7)continue;
                        double Height(SavedSolidPoint q){double u=(((double)gb.z-gc.z)*(q.X-gc.x)+((double)gc.x-gb.x)*(q.Z-gc.z))/den,w=(((double)gc.z-ga.z)*(q.X-gc.x)+((double)ga.x-gc.x)*(q.Z-gc.z))/den;return u*ga.y+w*gb.y+(1-u-w)*gc.y;}
                        var polygon=new List<SavedSolidPoint>{new SavedSolidPoint(av),new SavedSolidPoint(bv),new SavedSolidPoint(cv)};var corners=new[]{ga,gb,gc};double orientation=((double)gb.x-ga.x)*((double)gc.z-ga.z)-((double)gb.z-ga.z)*((double)gc.x-ga.x);if(orientation==0)continue;
                        for(int k=0;k<3&&polygon.Count>0;k++){var a=corners[k];var b=corners[(k+1)%3];double sign=orientation>0?1:-1;polygon=SavedSolidClip(polygon,q=>sign*(((double)b.x-a.x)*(q.Z-a.z)-((double)b.z-a.z)*(q.X-a.x)));}
                        if(SavedSolidArea(polygon)<=0)continue;
                        if(normalY>0&&!exposed){var top=SavedSolidClip(polygon,q=>q.Y-Height(q));if(SavedSolidArea(top)>0&&SavedSolidSamples(top,sampler,false,out var unused,out var unusedMin,out var unusedMax))exposed=true;}
                        if(normalY<0&&!support){double band=.04f;var patch=SavedSolidClip(polygon,q=>q.Y-Height(q)+band);patch=SavedSolidClip(patch,q=>band-(q.Y-Height(q)));double area=SavedSolidArea(patch);if(area>0&&SavedSolidSamples(patch,sampler,true,out var points,out var minimum,out var maximum)){support=true;contactArea=area;result.Minimum=Math.Min(result.Minimum,minimum);result.Maximum=Math.Max(result.Maximum,maximum);result.Contacts.AddRange(points);if(record)supportEvidence=new JObject{["nativeFaceIndex"]=i/3,["actualGroundFaceIndex"]=j/3,["projectedContactArea"]=area,["nativeBarycentricContactPoints"]=new JArray(points.Select(V)),["minimumGap"]=minimum,["maximumGap"]=maximum};}}
                        if(support&&exposed)break;
                    }
                    if(support&&exposed)break;
                }
                if(support)result.Supported++;if(exposed)result.Exposed++;if(record)result.Details.Add(new JObject{["component"]=componentIndex,["triangles"]=faces.Length,["finiteLowerNativeSoilPatchVerified"]=support,["actualUpperExternalSurfaceExposed"]=exposed,["contactArea"]=contactArea,["support"]=supportEvidence});componentIndex++;
            }
            result.Accepted=result.Supported==components.Count&&result.Exposed==components.Count;return result;
        }
        private static bool SavedSolidSamples(IReadOnlyList<SavedSolidPoint> polygon,RoaMeshSurfaceHeight sampler,bool contact,out Vector3[] samples,out double minimum,out double maximum)
        {
            samples=null;minimum=double.PositiveInfinity;maximum=double.NegativeInfinity;for(int i=1;i+1<polygon.Count;i++)
            {
                var a=polygon[0];var b=polygon[i];var c=polygon[i+1];if(SavedSolidArea(new[]{a,b,c})<=0)continue;
                // Three strictly interior barycentric samples of a genuine finite
                // native face patch avoid Float32 conversion of band boundaries.
                var points=new[]{(a*.5+b*.25+c*.25).Vector,(a*.25+b*.5+c*.25).Vector,(a*.25+b*.25+c*.5).Vector};double area=SavedSolidArea(points.Select(q=>new SavedSolidPoint(q)).ToArray());if(area<=0)continue;double lo=double.PositiveInfinity,hi=double.NegativeInfinity;bool ok=true;foreach(var q in points){if(!sampler.TryHeight(q.x,q.z,out float h)){ok=false;break;}float gap=q.y-h;if(!float.IsFinite(gap)||(contact?Mathf.Abs(gap)>.04f:gap<=0)){ok=false;break;}lo=Math.Min(lo,gap);hi=Math.Max(hi,gap);}if(ok){samples=points;minimum=lo;maximum=hi;return true;}
            }
            return false;
        }
    }
}
#endif
