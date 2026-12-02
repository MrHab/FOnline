#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Security.Cryptography;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Kromka.Authoring;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
namespace RealmOfAshes.EditorTools
{
    public static partial class RoaDryRoadNativePhysicalCapture
    {
        // Current native terrain is genuinely rebuilt from this exact catalogue.
        // The optional action document grants no bearing/traffic/SAT acceptance.
        private sealed class HydraulicCurrentSourceActions
        {
            private readonly JObject plan;
            public IEnumerable<string> Moved=>((JArray)plan["rows"]).OfType<JObject>().Where(r=>r.Value<string>("action")=="relocate").Select(r=>r.Value<string>("id"));
            private HydraulicCurrentSourceActions(JObject value){plan=(JObject)value.DeepClone();}
            private static void Keys(JObject value,params string[] names){Require(value!=null&&value.Properties().Select(p=>p.Name).OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(names.OrderBy(v=>v,StringComparer.Ordinal)),"unknown/missing current optional contact fields");}
            private static string LiteralHash(string value){using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","").ToLowerInvariant();}
            private static void Validate(JObject value,JObject raw,JObject definition,JObject prior,JObject bush,string catalogSHA,string codeHash)
            {
                Keys(value,"schema","catalog","currentGroundCodeHash","previousReviewedActions","newBushDecision","nativeContactProducer","rows");
                Require(value.Value<string>("schema")=="roa.actualCurrentHydraulicOptionalContactPlan.v1"&&value["catalog"].Value<string>("sha256")==catalogSHA&&value.Value<string>("currentGroundCodeHash")==codeHash,"current optional plan catalogue/code binding differs");
                Require(raw.Value<string>("zoneId")=="z_10_02"&&definition.Value<string>("id")==raw.Value<string>("locationId"),"current optional source frame differs");
                Require(prior.Value<string>("schema")=="roa.finiteCollectorEcologicalActionProposal.v2"&&prior.Value<string>("actionEncoding")=="p.placements-XZ-or-remove","unknown original31 optional decision");
                Require(bush.Value<string>("schema")=="roa.oneLogicalHydraulicBushSourcePose.v417"&&bush.Value<string>("id")=="s43_sc2_0"&&bush.Value<string>("model")=="dryBush"&&bush.Value<bool>("sourceObjectUnchanged")&&bush.Value<bool>("importedScaleAndRotationUnchanged")&&bush.Value<bool>("sourceNonfunctionalRoleConfirmed"),"unknown additional bush decision");
                var previous=prior["proposals"] as JArray;var rows=value["rows"] as JArray;var placements=raw["placements"] as JArray;
                Require(previous?.Count==31&&rows?.Count==32&&placements?.Count==32,"current action inventory is not full32");
                var sourceRows=(definition["objects"] as JArray??throw new InvalidOperationException("canonical optional source absent")).OfType<JObject>().ToArray();Require(sourceRows.Select(r=>r.Value<string>("id")).Distinct().Count()==sourceRows.Length,"duplicate canonical source");var canonical=sourceRows.ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
                var containers=new HashSet<string>((definition["containers"] as JArray??new JArray()).OfType<JObject>().Select(r=>r.Value<string>("visualObjectId")),StringComparer.Ordinal);var ids=new HashSet<string>(StringComparer.Ordinal);int moved=0,retired=0;
                for(int i=0;i<rows.Count;i++)
                {
                    var row=rows[i] as JObject;Keys(row,"zoneId","id","model","action","placement","canonicalObjectJSON","canonicalObjectSHA256");string id=row.Value<string>("id");Require(row.Value<string>("zoneId")=="z_10_02"&&!string.IsNullOrEmpty(id)&&ids.Add(id),"unknown/duplicate current optional ID");Require(canonical.TryGetValue(id,out var actual),"current optional canonical source absent");
                    string literal=row.Value<string>("canonicalObjectJSON");Require(!string.IsNullOrEmpty(literal)&&LiteralHash(literal)==row.Value<string>("canonicalObjectSHA256"),"canonical optional literal digest differs");var parsed=JToken.Parse(literal,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});Require(RoaCanonicalSourceTransforms.SameCanonicalValue(parsed,actual)&&row.Value<string>("model")==actual.Value<string>("model"),"canonical optional model/TRS/identity differs");
                    var tags=(actual["tags"] as JArray??new JArray()).Values<string>().ToArray();Require(tags.Length>0&&tags.All(t=>t=="scatter"||t=="zone-kit")&&new[]{"asphaltSlab","dryBush","perimeterDebris"}.Contains(actual.Value<string>("model"))&&actual.Value<string>("role")=="scenery"&&actual.Value<string>("collision")=="none"&&!containers.Contains(id),"unknown/protected current optional source role");
                    foreach(string key in new[]{"entity","resource","resourceType","quest","urbanPlacement","nativePlacement","foundation","assemblyRoot","container"})Require(actual[key]==null||actual[key].Type==JTokenType.Null,"functional metadata cannot use current optional action "+key);
                    Require(actual.Value<bool?>("interactive")!=true&&actual.Value<bool?>("nativeSupport")!=true&&actual["vision"]?.Value<bool?>("blocks")!=true,"functional/vision optional source rejected");
                    var placement=row["placement"] as JObject;Require(placement?.Value<string>("id")==id&&JToken.DeepEquals(placement,placements[i]),"current catalogue placement differs from exact action");string action=row.Value<string>("action");
                    if(action=="retire"){Keys(placement,"id","remove");Require(placement.Value<bool?>("remove")==true,"retirement is not explicit true removal");retired++;}
                    else{Keys(placement,"id","x","z");Require(action=="relocate"&&placement["x"]!=null&&placement["z"]!=null&&Finite(placement.Value<float>("x"))&&Finite(placement.Value<float>("z")),"unknown/nonfinite optional relocation");moved++;}
                    if(i<31){var decision=(JObject)previous[i];Require(decision.Value<string>("zoneId")=="z_10_02"&&decision.Value<string>("id")==id&&decision.Value<string>("model")==row.Value<string>("model")&&decision.Value<string>("action")==action&&decision.Value<bool>("canonicalSourceUnchanged")&&RoaCanonicalSourceTransforms.SameCanonicalValue(actual,decision["sourceObject"])&&JToken.DeepEquals(placement,decision["placement"]),"original31 decision changed");}
                    else Require(id=="s43_sc2_0"&&action=="relocate"&&JToken.DeepEquals(placement,bush["proposedPlacement"])&&placement.Value<double>("x")==1.5&&placement.Value<double>("z")==7.39,"additional bush decision changed");
                }
                Require(moved==24&&retired==8,"current optional inventory is not24 relocated plus8 retired");
            }
            public static HydraulicCurrentSourceActions Load(JObject request,string catalog)
            {
                var property=request.Property("currentOptionalContactPlan");Require(property!=null&&property.Value is JObject,"explicit null/unknown current optional plan");Require(request.Property("groundContinuation")==null,"current source actions cannot continue historical native terrain");string planFile=Bound(request,(JObject)property.Value);var value=JObject.Parse(File.ReadAllText(planFile));
                string currentCatalog=Bound(request,(JObject)value["catalog"]);Require(currentCatalog==Path.GetFullPath(catalog),"current action source is not actual native catalogue");var owner=((JArray)request["owners"]).OfType<JObject>().Single(o=>o.Value<string>("zoneId")=="z_10_02");string definitionFile=Bound(request,(JObject)owner["definition"]);var definition=JObject.Parse(File.ReadAllText(definitionFile));var prior=JObject.Parse(File.ReadAllText(Bound(request,(JObject)value["previousReviewedActions"])));var bush=JObject.Parse(File.ReadAllText(Bound(request,(JObject)value["newBushDecision"])));
                string producer=Bound(request,(JObject)value["nativeContactProducer"]);Require(producer==Path.GetFullPath(Path.Combine(Application.dataPath,"Editor/RoaDryRoadNativePhysicalCapture.HydraulicCurrentSourceActions.cs")),"current contact producer path differs");var summary=((JArray)prior["summaries"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")=="z_10_02");Require(Bound(request,(JObject)summary["source"])==definitionFile,"original optional decision source differs");var bushSource=((JArray)bush["inputs"]).OfType<JObject>().Single(b=>Path.GetFullPath(b.Value<string>("file"))==definitionFile);Bound(request,bushSource);
                Validate(value,HydraulicPFixtureRawProfile(catalog,"z_10_02"),definition,prior,bush,FileHash(catalog),request.Value<string>("currentGroundCodeHash"));return new HydraulicCurrentSourceActions(value);
            }
            public JObject AssertProjected(RoaSectorSurface.Profile p,RoaUnityLocationScene location)
            {
                if(p.zoneId!="z_10_02")return new JObject{["zoneId"]=p.zoneId,["currentOptionalActionCount"]=0};var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.gameObject!=location.GroundRenderer.gameObject&&m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null).ToArray();Require(markers.Select(m=>m.StableObjectId).Distinct().Count()==markers.Length,"duplicate actual optional marker");var byId=markers.ToDictionary(m=>m.StableObjectId,StringComparer.Ordinal);var evidence=new JArray();
                Transform frame=location.GroundRenderer.transform.parent;Require(frame!=null&&frame.position==Vector3.zero&&frame.rotation==Quaternion.identity&&frame.lossyScale==Vector3.one,"actual indexed terrain owner frame is not identity");
                foreach(JObject row in (JArray)plan["rows"])
                {
                    string id=row.Value<string>("id");bool exists=byId.TryGetValue(id,out var marker);if(row.Value<string>("action")=="retire"){Require(!exists||!marker.gameObject.activeInHierarchy,"retired optional source remains active "+id);Require(!exists||!marker.GetComponentsInChildren<Renderer>(true).Any(r=>r.enabled&&r.gameObject.activeInHierarchy)&&!marker.GetComponentsInChildren<Collider>(true).Any(c=>c.enabled&&c.gameObject.activeInHierarchy),"retired optional has live visual/collider "+id);evidence.Add(new JObject{["id"]=id,["action"]="retire",["actualInactiveOrAbsent"]=true,["actualActiveVisualOrColliderCount"]=0});continue;}
                    Require(exists&&marker.gameObject.activeInHierarchy&&marker.ServerArchetypeId==row.Value<string>("model"),"current relocated optional native identity missing "+id);var local=RoaApocalypseVisuals.ImportedPartMatrix(marker.transform,frame).MultiplyPoint3x4(Vector3.zero);var placement=(JObject)row["placement"];Require(Mathf.Abs(local.x-placement.Value<float>("x"))<=.00001f&&Mathf.Abs(local.z-placement.Value<float>("z"))<=.00001f,"actual optional XZ differs "+id);var source=JObject.Parse(row.Value<string>("canonicalObjectJSON"));var s=source["scale"];var r=source["rotation"];var expectedScale=s==null?Vector3.one:new Vector3(s.Value<float>("x"),s.Value<float>("y"),s.Value<float>("z"));var expectedRotation=r==null?Quaternion.identity:Quaternion.Euler(new Vector3(r.Value<float>("x"),r.Value<float>("y"),r.Value<float>("z"))*Mathf.Rad2Deg);Require((marker.transform.localScale-expectedScale).sqrMagnitude<=1e-12f&&Quaternion.Angle(marker.transform.rotation,expectedRotation)<=.001f,"actual optional scale/rotation changed "+id);Require(marker.GetComponentsInChildren<MeshFilter>(true).Any(m=>m.sharedMesh!=null&&m.GetComponent<Renderer>()?.enabled==true&&m.gameObject.activeInHierarchy),"relocated optional actual native geometry absent "+id);evidence.Add(new JObject{["id"]=id,["action"]="relocate",["actualOwnerLocalRoot"]=V(local),["actualScaleAndRotationPreserved"]=true,["mandatoryNativeContactPending"]=true});
                }
                return new JObject{["schema"]="roa.actualCurrentHydraulicOptionalProjection.v425",["actions"]=32,["relocatedNativeContactRequired"]=24,["retiredInactiveOrAbsent"]=8,["inventory"]=evidence,["nativeContactAccepted"]=false,["worldAccepted"]=false};
            }
            public static JObject Fixture(JObject request,string catalog)
            {
                var actual=Load(request,catalog);var value=actual.plan;var owner=((JArray)request["owners"]).OfType<JObject>().Single(o=>o.Value<string>("zoneId")=="z_10_02");var definition=JObject.Parse(File.ReadAllText(Bound(request,(JObject)owner["definition"])));var prior=JObject.Parse(File.ReadAllText(Bound(request,(JObject)value["previousReviewedActions"])));var bush=JObject.Parse(File.ReadAllText(Bound(request,(JObject)value["newBushDecision"])));var raw=HydraulicPFixtureRawProfile(catalog,"z_10_02");var negatives=new JArray();
                void Reject(string name,Action<JObject,JObject,JObject> change){var v=(JObject)value.DeepClone();var p=(JObject)raw.DeepClone();var d=(JObject)definition.DeepClone();change(v,p,d);bool held=false;try{Validate(v,p,d,prior,bush,FileHash(catalog),request.Value<string>("currentGroundCodeHash"));}catch(InvalidOperationException){held=true;}Require(held,"current optional negative accepted "+name);negatives.Add(name);}
                Reject("wrong-catalogue",(v,p,d)=>v["catalog"]["sha256"]=new string('0',64));Reject("incomplete-actions",(v,p,d)=>((JArray)v["rows"]).RemoveAt(31));Reject("changed-source-scale",(v,p,d)=>((JArray)d["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")=="s43_sc2_0")["scale"]["x"]=9);Reject("changed-source-resource",(v,p,d)=>((JArray)d["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")=="s43_sc2_0")["entity"]=new JObject{["kind"]="resource"});Reject("catalogue-placement-changed",(v,p,d)=>p["placements"][31]["x"]=2);Reject("literal-hash-changed",(v,p,d)=>v["rows"][0]["canonicalObjectSHA256"]=new string('0',64));Reject("unknown-plan-field",(v,p,d)=>v["ignored"]=true);
                return new JObject{["schema"]="roa.current32OptionalSourceGuardFixture.v425",["actualSourcePlanValidated"]=true,["actions"]=32,["relocatedRequiredContact"]=24,["retiredRequiredAbsent"]=8,["negativeCases"]=negatives,["actualNativePoseAccepted"]=false};
            }
        }
    }
}
#endif
