#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using RealmOfAshes.World;
using Kromka.Authoring;
using Object=UnityEngine.Object;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
namespace RealmOfAshes.EditorTools
{
    public static partial class RoaDryRoadNativePhysicalCapture
    {
        // A placement-only catalogue evolution never retags the immutable native
        // terrain receipt. Every current mesh is still rebuilt and compared by
        // the caller, and every moved object keeps the normal contact/SAT gates.
        private sealed class VerifiedHydraulicGroundEpoch
        {
            public readonly string NativeCatalogSHA;
            public readonly JObject Evidence;
            private readonly HashSet<string> moved;
            private readonly HydraulicCurrentSourceActions currentActions;
            public JObject AssertCurrentActions(RoaSectorSurface.Profile p,RoaUnityLocationScene location)=>currentActions?.AssertProjected(p,location);
            public bool RequiresPlacementContact(string zone,string id)=>zone=="z_10_02"&&moved.Contains(id);
            private VerifiedHydraulicGroundEpoch(string sha,JObject evidence,IEnumerable<string> ids=null,HydraulicCurrentSourceActions actions=null){NativeCatalogSHA=sha;Evidence=evidence;currentActions=actions;moved=new HashSet<string>(ids??Array.Empty<string>(),StringComparer.Ordinal);}
            private static int CompareProfile(JObject before,JObject after,JObject intent,JObject definition)
            {
                Require(before.Value<string>("zoneId")==after.Value<string>("zoneId"),"placement continuation owner order/identity changed");
                string zone=before.Value<string>("zoneId");var rows=((JArray)intent["proposals"]).OfType<JObject>().Where(r=>r.Value<string>("zoneId")==zone).ToArray();
                if(rows.Length==0){Require(JToken.DeepEquals(before,after),"non-target placement continuation profile changed "+zone);return 0;}
                Require(zone=="z_10_02"&&definition.Value<string>("id")==before.Value<string>("locationId"),"unknown optional placement continuation owner");
                var prior=before["placements"] as JArray??new JArray();var next=after["placements"] as JArray;Require(next!=null&&next.Count==prior.Count+rows.Length,"placement continuation lost prior entries");
                var priorIds=new HashSet<string>(StringComparer.Ordinal);foreach(JObject row in prior){Require(priorIds.Add(row.Value<string>("id")),"duplicate prior placement");}
                for(int i=0;i<prior.Count;i++)Require(JToken.DeepEquals(prior[i],next[i]),"placement continuation changed prior/remove entry");
                var canonical=((JArray)definition["objects"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
                var containers=new HashSet<string>(((JArray)definition["containers"]??new JArray()).OfType<JObject>().Select(r=>r.Value<string>("visualObjectId")),StringComparer.Ordinal);
                var seen=new HashSet<string>(StringComparer.Ordinal);
                for(int i=0;i<rows.Length;i++)
                {
                    var row=rows[i];string id=row.Value<string>("id");Require(seen.Add(id)&&!priorIds.Contains(id),"duplicate/existing placement target");Require(canonical.TryGetValue(id,out var source),"unknown placement target");
                    var tags=(source["tags"] as JArray??new JArray()).Values<string>().ToArray();var protectedTags=new[]{"resource","interactive","quest","quest-required","fixed-placement","npc","enemy","container","storage","clan-storage","base-fixed","siege-objective","site","city-kit","city-plot","city-wall","facility-kit","bridge","canal","water","river"};Require((tags.Contains("scatter")||tags.Contains("zone-kit"))&&!tags.Any(t=>protectedTags.Contains(t))&&source["resource"]==null,"protected tag/resource cannot use optional placement continuation");
                    string model=source.Value<string>("model");Require(new[]{"dryBush","perimeterDebris","asphaltSlab"}.Contains(model)&&source.Value<string>("role")=="scenery"&&source.Value<string>("collision")=="none"&&!containers.Contains(id),"protected/unknown object cannot use optional placement continuation");
                    Require((source["entity"]==null||source["entity"].Type==JTokenType.Null)&&source.Value<bool?>("interactive")!=true&&source.Value<bool?>("nativeSupport")!=true&&source["resourceType"]==null&&source["quest"]==null,"functional object cannot use optional placement continuation");
                    Require(JToken.DeepEquals(source,row["sourceObject"])&&row.Value<bool>("canonicalSourceUnchanged"),"canonical source/TRS changed during optional placement continuation");
                    var placement=row["placement"] as JObject;Require(placement!=null&&placement.Value<string>("id")==id,"optional action has no exact canonical ID");
                    bool actionIntent=intent.Value<string>("schema")=="roa.finiteCollectorEcologicalActionProposal.v2";
                    if(actionIntent&&row.Value<string>("action")=="retire")Require(placement.Properties().Select(p=>p.Name).OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(new[]{"id","remove"})&&placement.Value<bool?>("remove")==true,"reviewed optional retirement must be an explicit true removal only");
                    else Require((!actionIntent||row.Value<string>("action")=="relocate")&&placement.Properties().Select(p=>p.Name).OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(new[]{"id","x","z"})&&Finite(placement.Value<float>("x"))&&Finite(placement.Value<float>("z")),"unknown optional action or non-XZ relocation");
                    Require(JToken.DeepEquals(placement,next[prior.Count+i]),"optional action differs from reviewed intent");
                }
                var a=(JObject)before.DeepClone();var b=(JObject)after.DeepClone();a.Remove("placements");b.Remove("placements");Require(JToken.DeepEquals(a,b),"placement continuation changed terrain/frame/code/gameplay source");return rows.Length;
            }
            private static void CompareCatalogues(string beforeFile,string afterFile,JObject intent,JObject definition)
            {
                int count=0,moved=0;var keys=new HashSet<string>(StringComparer.Ordinal);
                using(var aa=File.OpenText(beforeFile))using(var bb=File.OpenText(afterFile))using(var a=new JsonTextReader(aa))using(var b=new JsonTextReader(bb))
                {
                    Require(a.Read()&&b.Read()&&a.TokenType==JsonToken.StartObject&&b.TokenType==JsonToken.StartObject,"invalid continuation catalogue");
                    while(true)
                    {
                        Require(a.Read()&&b.Read(),"continuation catalogue truncated");
                        if(a.TokenType==JsonToken.EndObject&&b.TokenType==JsonToken.PropertyName&&(string)b.Value=="sourceHash")
                        {Require(keys.Add("sourceHash")&&b.Read()&&b.TokenType==JsonToken.String&&((string)b.Value).Length==64&&b.Read()&&b.TokenType==JsonToken.EndObject,"invalid sole appended source digest");break;}
                        Require(a.TokenType==b.TokenType,"continuation catalogue structure changed");if(a.TokenType==JsonToken.EndObject)break;
                        Require(a.TokenType==JsonToken.PropertyName&&(string)a.Value==(string)b.Value&&keys.Add((string)a.Value),"continuation catalogue fields changed/duplicated");string key=(string)a.Value;Require(a.Read()&&b.Read(),"truncated continuation catalogue");
                        if(key=="profiles")
                        {
                            Require(a.TokenType==JsonToken.StartArray&&b.TokenType==JsonToken.StartArray,"continuation profiles missing");
                            while(true){Require(a.Read()&&b.Read()&&a.TokenType==b.TokenType,"continuation profile count changed");if(a.TokenType==JsonToken.EndArray)break;Require(a.TokenType==JsonToken.StartObject,"invalid continuation profile");moved+=CompareProfile(JObject.Load(a),JObject.Load(b),intent,definition);count++;}
                        }
                        else
                        {
                            var x=JToken.ReadFrom(a);var y=JToken.ReadFrom(b);if(key=="sourceHash")Require(x.Type==JTokenType.String&&y.Type==JTokenType.String&&x.Value<string>().Length==64&&y.Value<string>().Length==64,"invalid derived catalogue digest");else Require(JToken.DeepEquals(x,y),"placement continuation changed catalogue metadata/relief "+key);
                        }
                    }
                    Require(!a.Read()&&!b.Read(),"trailing continuation source");
                }
                Require(count==197&&moved==31&&moved==((JArray)intent["proposals"]).Count,"incomplete full197/31 optional placement continuation");
            }
            private static void ValidateDerivedCatalogueDigest(string catalog)
            {
                // stagePlacements appends the digest last to the compact Node
                // JSON payload. Hash those original bytes, never reserialize
                // floating point JSON through a different runtime.
                using(var stream=File.OpenRead(catalog))using(var hash=System.Security.Cryptography.SHA256.Create())
                {
                    Require(stream.Length>100,"truncated placement source digest");int tailSize=(int)Math.Min(128,stream.Length);var tail=new byte[tailSize];stream.Position=stream.Length-tailSize;Require(stream.Read(tail,0,tail.Length)==tail.Length,"truncated placement source tail");string suffix=System.Text.Encoding.ASCII.GetString(tail);int marker=suffix.LastIndexOf(",\"sourceHash\":\"",StringComparison.Ordinal);Require(marker>=0,"placement catalogue digest must be the final producer field");string ending=suffix.Substring(marker);Require(ending.Length==81||ending.Length==82,"unexpected placement digest suffix");Require(ending.EndsWith("\"}\n",StringComparison.Ordinal)||ending.EndsWith("\"}",StringComparison.Ordinal),"invalid placement source digest terminator");string expected=ending.Substring(15,64);Require(expected.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f'),"invalid placement source digest");long prefix=stream.Length-tailSize+marker;stream.Position=0;var buffer=new byte[65536];while(prefix>0){int n=stream.Read(buffer,0,(int)Math.Min(buffer.Length,prefix));Require(n>0,"truncated placement digest body");hash.TransformBlock(buffer,0,n,null,0);prefix-=n;}hash.TransformFinalBlock(new[]{(byte)'}'},0,1);Require(BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant()==expected,"derived catalogue sourceHash differs from original producer bytes");
                }
            }
            private static JObject ReadProfile(string file,string id)
            {
                using(var stream=File.OpenText(file))using(var reader=new JsonTextReader(stream))
                {Require(reader.Read()&&reader.TokenType==JsonToken.StartObject,"fixture catalogue absent");while(reader.Read()&&reader.TokenType!=JsonToken.EndObject){Require(reader.TokenType==JsonToken.PropertyName,"fixture catalogue invalid");string key=(string)reader.Value;Require(reader.Read(),"fixture source truncated");if(key!="profiles"){reader.Skip();continue;}while(reader.Read()&&reader.TokenType!=JsonToken.EndArray){var row=JObject.Load(reader);if(row.Value<string>("zoneId")==id)return row;}}}throw new InvalidOperationException("fixture actual profile absent");
            }
            public static void Fixture(JObject request,string output)
            {
                CheckBindings(request);string catalog=Bound(request,request["catalog"] as JObject);var receipt=JObject.Parse(File.ReadAllText(Bound(request,request["afterNativeCapture"] as JObject)));var proof=Prove(request,receipt,catalog);var spec=(JObject)request["groundContinuation"];string baseline=Bound(request,spec["baselineCatalog"] as JObject);var intent=JObject.Parse(File.ReadAllText(Bound(request,spec["placementIntent"] as JObject)));var owner=((JArray)request["owners"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")=="z_10_02");var definition=JObject.Parse(File.ReadAllText(Bound(request,owner["definition"] as JObject)));var before=ReadProfile(baseline,"z_10_02");var after=ReadProfile(catalog,"z_10_02");var negatives=new JArray();int relocationIndex=((JArray)after["placements"]).Select((row,i)=>new{row,i}).First(v=>v.row.Value<bool?>("remove")!=true).i;
                void Reject(string name,Action act){bool rejected=false;try{act();}catch(InvalidOperationException){rejected=true;}Require(rejected,"placement continuation negative accepted "+name);negatives.Add(name);}
                void ChangedProfile(string name,Action<JObject> mutation){var changed=(JObject)after.DeepClone();mutation(changed);Reject(name,()=>CompareProfile(before,changed,intent,definition));}
                ChangedProfile("ground-code-epoch-changed",p=>p["groundLattice"]["codeHash"]="changed");
                ChangedProfile("actual-terrain-source-changed",p=>p["foundations"][0]["blend"]=99);
                ChangedProfile("target-XZ-changed",p=>p["placements"][relocationIndex]["x"]=p["placements"][relocationIndex].Value<double>("x")+.1);
                ChangedProfile("target-remove-added",p=>p["placements"][relocationIndex]["remove"]=true);
                ChangedProfile("target-Y-added",p=>p["placements"][relocationIndex]["y"]=.01);
                if(intent.Value<string>("schema")=="roa.finiteCollectorEcologicalActionProposal.v2")
                {
                    int retiredIndex=((JArray)after["placements"]).Select((row,i)=>new{row,i}).First(v=>v.row.Value<bool?>("remove")==true).i;
                    ChangedProfile("retired-object-false-remove",p=>p["placements"][retiredIndex]["remove"]=false);
                    var unknown=(JObject)intent.DeepClone();unknown["proposals"][0]["action"]="unknown";Reject("unknown-ecological-action",()=>CompareProfile(before,after,unknown,definition));
                }
                var altered=(JObject)intent.DeepClone();altered["proposals"][0]["sourceObject"]["scale"]["x"]=9;Reject("canonical-model-resized",()=>CompareProfile(before,after,altered,definition));
                var protectedDefinition=(JObject)definition.DeepClone();string id=((JArray)intent["proposals"])[0].Value<string>("id");((JArray)protectedDefinition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id)["entity"]=new JObject{["kind"]="resource"};Reject("functional-object-cannot-relocate",()=>CompareProfile(before,after,intent,protectedDefinition));
                var taggedDefinition=(JObject)definition.DeepClone();var taggedIntent=(JObject)intent.DeepClone();var taggedRow=((JArray)taggedDefinition["objects"]).OfType<JObject>().Single(r=>r.Value<string>("id")==id);((JArray)taggedRow["tags"]).Add("quest-required");taggedIntent["proposals"][0]["sourceObject"]=taggedRow.DeepClone();Reject("tag-only-protected-object",()=>CompareProfile(before,after,taggedIntent,taggedDefinition));
                var priorBefore=(JObject)before.DeepClone();var priorAfter=(JObject)after.DeepClone();priorBefore["placements"]=new JArray(new JObject{["id"]="fixture-existing-remove",["remove"]=true});((JArray)priorAfter["placements"]).Insert(0,new JObject{["id"]="fixture-existing-remove",["remove"]=true});Require(CompareProfile(priorBefore,priorAfter,intent,definition)==31,"existing removal prefix failed to preserve");priorAfter["placements"][0]["remove"]=false;Reject("existing-remove-overwritten",()=>CompareProfile(priorBefore,priorAfter,intent,definition));
                var withoutSpec=(JObject)request.DeepClone();withoutSpec.Remove("groundContinuation");Reject("default-still-rejects-different-catalogue",()=>Prove(withoutSpec,receipt,catalog));
                var retagged=(JObject)receipt.DeepClone();retagged["catalogSHA256"]=FileHash(catalog);Reject("native-receipt-retagged",()=>Prove(request,retagged,catalog));
                CheckBindings(request);WriteNew(output,new JObject{["schema"]="roa.actualHydraulicPlacementGroundContinuationFixture.v319",["status"]="PASS",["actualFull197Compared"]=true,["actual31OptionalActionSource"]=true,["groundCatalogueEpoch"]=proof.Evidence.DeepClone(),["negativeCases"]=negatives,["actualCurrentMeshReplayPending"]=true,["contactGateChanged"]=false,["worldAccepted"]=false});
            }
            public static VerifiedHydraulicGroundEpoch Prove(JObject request,JObject nativeReceipt,string catalog)
            {
                string actual=FileHash(catalog),old=nativeReceipt.Value<string>("catalogSHA256");Require(nativeReceipt.Value<string>("schema")=="roa.actualHydraulicRefinedGroundCapture.v1"&&nativeReceipt.Value<bool>("actualNativeMeshGenerated"),"actual refined AFTER receipt mismatch");
                if(request["groundContinuation"]==null){Require(old==actual,"actual refined AFTER receipt mismatch");if(request.Property("currentOptionalContactPlan")!=null){var actions=HydraulicCurrentSourceActions.Load(request,catalog);return new VerifiedHydraulicGroundEpoch(old,new JObject{["mode"]="same-current-catalogue-with-bound32-actions",["nativeCatalogSHA256"]=old,["currentCatalogSHA256"]=actual,["currentOptionalContactPlan"]=request["currentOptionalContactPlan"].DeepClone(),["mandatoryRelocatedContacts"]=24,["mandatoryRetirementsAbsent"]=8,["nativeReceiptRewritten"]=false,["worldAccepted"]=false},actions.Moved,actions);}return new VerifiedHydraulicGroundEpoch(old,new JObject{["mode"]="same-catalogue",["nativeCatalogSHA256"]=old,["currentCatalogSHA256"]=actual});}
                Require(request.Property("currentOptionalContactPlan")==null,"current optional action plan cannot use historical ground continuation");
                var spec=request["groundContinuation"] as JObject;Require(spec?.Value<string>("schema")=="roa.hydraulicPlacementOnlyGroundContinuation.v1"&&old!=actual,"unknown or unnecessary ground continuation");
                string baseline=Bound(request,spec["baselineCatalog"] as JObject),intentFile=Bound(request,spec["placementIntent"] as JObject);Require(FileHash(baseline)==old,"continuation baseline is not immutable native source");
                var intent=JObject.Parse(File.ReadAllText(intentFile));Require((intent.Value<string>("schema")=="roa.finiteCollectorEcologicalRelocationProposal.v1"&&intent.Value<string>("authoringMode")=="existing-p.placements-XZ-only; canonical source/archive byte immutable")||(intent.Value<string>("schema")=="roa.finiteCollectorEcologicalActionProposal.v2"&&intent.Value<string>("actionEncoding")=="p.placements-XZ-or-remove"),"unknown optional ecological continuation intent");
                var owner=((JArray)request["owners"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")=="z_10_02");string definitionFile=Bound(request,owner["definition"] as JObject);var definition=JObject.Parse(File.ReadAllText(definitionFile));
                var summary=((JArray)intent["summaries"]).OfType<JObject>().Single(r=>r.Value<string>("zoneId")=="z_10_02");Require(Bound(request,summary["source"] as JObject)==definitionFile,"placement intent canonical source binding differs");
                CompareCatalogues(baseline,catalog,intent,definition);
                ValidateDerivedCatalogueDigest(catalog);
                return new VerifiedHydraulicGroundEpoch(old,new JObject{["schema"]="roa.hydraulicPlacementOnlyGroundContinuation.v1",["nativeCatalogSHA256"]=old,["currentCatalogSHA256"]=actual,["baselineCatalog"]=spec["baselineCatalog"].DeepClone(),["placementIntent"]=spec["placementIntent"].DeepClone(),["profilesCompared"]=197,["optionalActions"]=31,["optionalXZPlacements"]=((JArray)intent["proposals"]).OfType<JObject>().Count(row=>row["placement"].Value<bool?>("remove")!=true),["deliberateOptionalRetirements"]=((JArray)intent["proposals"]).OfType<JObject>().Count(row=>row["placement"].Value<bool?>("remove")==true),["allOtherSourceValuesExact"]=true,["nativeReceiptRewritten"]=false,["actualCurrentMeshExactReplayRequired"]=true,["normalContactAndSATRequired"]=true,["worldAccepted"]=false},((JArray)intent["proposals"]).OfType<JObject>().Where(row=>row["placement"].Value<bool?>("remove")!=true).Select(row=>row.Value<string>("id")));
            }
        }
        private static JObject CaptureBearingsWithSourceScope(RoaSectorSurface.Profile p,RoaUnityLocationScene location,JObject definition,Mesh after,JArray sourceProof,RoaNativeBearingSemantics semantics,Func<JObject,Vector3[],bool> requiresContact,Action<JObject> contactDiagnostic)
        {
            var heldContacts=new JArray();
            var rows=(definition["objects"] as JArray??throw new InvalidOperationException("source object inventory absent")).OfType<JObject>().ToArray();Require(rows.Select(r=>r.Value<string>("id")).Distinct().Count()==rows.Length,"duplicate canonical source object");
            var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.gameObject!=location.GroundRenderer.gameObject&&m.transform.parent?.GetComponentInParent<KromkaPlacedObjectAuthoring>()==null).ToArray();Require(markers.Select(m=>m.StableObjectId).Distinct().Count()==markers.Length,"duplicate native source marker");var byId=markers.ToDictionary(m=>m.StableObjectId,StringComparer.Ordinal);var inventory=new JArray();var volumes=new JArray();var terrain=new RoaMeshSurfaceHeight(after);var sourceIds=new HashSet<string>(rows.Select(r=>r.Value<string>("id")),StringComparer.Ordinal);
            Require(markers.All(m=>sourceIds.Contains(m.StableObjectId)),"unaccounted native source root in scene");
            foreach(var row in rows.OrderBy(r=>r.Value<string>("id"),StringComparer.Ordinal))
            {
                string id=row.Value<string>("id"),reason=null;
                if(row["urbanPlacement"]?.Value<bool?>("active")==false)reason="AUTHORED_URBAN_RETIRED";
                else if((p.placements??Array.Empty<RoaSectorSurface.Placement>()).Any(c=>c.id==id&&c.remove))reason="CURRENT_PREFIX_PLACEMENT_REMOVE";
                else if(row["urbanPlacement"]?.Value<bool?>("skipImportedVisual")==true)reason="AUTHORED_PROCEDURAL_VISUAL";
                else if(row["urbanPlacement"]?.Value<string>("heightPolicy")=="runtime-body-origin-on-final-support")reason="AUTHORED_RUNTIME_BODY_NOT_STATIC_BEARING";
                if(reason!=null){inventory.Add(new JObject{["id"]=id,["model"]=row["model"]?.DeepClone(),["status"]=reason});continue;}
                Require(byId.TryGetValue(id,out var marker)&&marker.gameObject.activeInHierarchy,"unknown/missing retained native source model "+id);
                var filters=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();Require(filters.Length>0&&!marker.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(s=>s.enabled&&s.gameObject.activeInHierarchy),"unknown/unaccounted native static geometry "+id);
                var actual=new List<Vector3>();var baseCandidates=new List<Vector3>();var parts=new JArray();foreach(var f in filters)
                {
                    var proof=AssetProof(AssetDatabase.GetAssetPath(f.sharedMesh));parts.Add(proof);sourceProof.Add(proof);
                    var world=Positions(f.sharedMesh).Select(v=>f.transform.TransformPoint(v)).ToArray();Require(world.Length>0,"empty actual native mesh part "+id);actual.AddRange(world);
                    // Select the part's authored base BEFORE the root's world
                    // rotation. A pitched wall/two-foot object can have genuine
                    // base contacts well above its globally lowest world vertex.
                    var authored=world.Select(v=>marker.transform.InverseTransformPoint(v)).ToArray();float nativeBottom=authored.Min(v=>v.y);
                    for(int i=0;i<world.Length;i++)if(authored[i].y<=nativeBottom+.001f)baseCandidates.Add(world[i]);
                }
                Require(actual.Count>0&&actual.All(v=>Finite(v.x)&&Finite(v.y)&&Finite(v.z)),"invalid native support vertex inventory");float bottom=actual.Min(v=>v.y);bool contactRequired=requiresContact==null||requiresContact(row,actual.ToArray());JObject semanticProof=null;Vector3[] band;
                if(contactRequired&&semantics!=null&&semantics.TryFeet(p,row,marker,byId,terrain,Positions,out var typedFeet,out semanticProof))band=typedFeet;
                else if(contactRequired&&row.Value<string>("model")=="scrapWatchTower")
                {
                    band=RoaNativeBearingSemantics.ImportedTowerFeet(marker.transform,Positions);
                    semanticProof=new JObject{{"kind","importedRadioTower"},{"actualReferencePrefab",AssetDatabase.GetAssetPath(RealmOfAshes.Game.RoaApocalypseModels.Environment("scrapWatchTower"))},{"allUpperBaseVerticesSeatedOnActualMainTriangles",true},{"allNativeGeometryStillProtected",true},{"blanketAssemblyExemption",false}};
                }
                else if(contactRequired&&row.Value<string>("model")=="fenceSegment")band=RoaNativeBearingSemantics.ImportedFenceFeet(marker.transform,terrain,Positions,out semanticProof);
                else band=baseCandidates.Concat(actual.Where(v=>v.y<=bottom+.04f)).Distinct().ToArray();
                Require(band.Length>0||semanticProof?.Value<string>("kind")=="bankRoof","native base band absent");float maxGap=float.NegativeInfinity,minGap=float.PositiveInfinity;
                foreach(var v in band)if(contactRequired){Require(terrain.TryHeight(v.x,v.z,out float h),"native bearing leaves actual AFTER indexed ground "+id);maxGap=Mathf.Max(maxGap,v.y-h);minGap=Mathf.Min(minGap,v.y-h);}
                bool minimumSeatedBoundary=semanticProof?.Value<string>("kind")=="urbanBoundaryWall"&&semanticProof.Value<bool>("minimumSoilSeatChecked");
                if(band.Length==0){maxGap=0;minGap=0;}bool contactPassed=!contactRequired||(maxGap<=.04f&&(minimumSeatedBoundary||minGap>=-.04f));
                if(!contactPassed){var held=new JObject{["id"]=id,["minimumGap"]=minGap,["maximumGap"]=maxGap,["status"]="HOLD"};if(contactDiagnostic==null)Require(false,"actual native bearing contact HOLD "+id+" gap["+minGap+","+maxGap+"]");heldContacts.Add(held);}
                // Guard ALL actual native geometry. Higher authored feet and
                // ambiguous bearing patches cannot escape concrete collision
                // exclusion merely because a lower foot contacts the ground.
                // Contact semantics stay conservative: each imported part's
                // authored base must contact soil, otherwise this owner HOLDs.
                var volume=Box(id+"/complete-native-geometry",actual.ToArray(),marker.transform.rotation,.02f);volumes.Add(Volume(volume));
                var inventoryRow=new JObject{["id"]=id,["model"]=row["model"]?.DeepClone(),["status"]="ACTUAL_NATIVE_GEOMETRY_PROTECTED_BASE_CANDIDATES_CONTACT_CHECKED",["position"]=V(marker.transform.position),["rotation"]=Q(marker.transform.rotation),["authoredScale"]=V(marker.transform.localScale),["sourceTRS"]=new JObject{["position"]=(row["surfaceSourcePosition"]??row["position"])?.DeepClone(),["rotation"]=row["rotation"]?.DeepClone(),["scale"]=row["scale"]?.DeepClone()},["nativeParts"]=parts,["knownProducerBearing"]=semanticProof,["nativeVertices"]=actual.Count,["actualBaseVertices"]=new JArray(band.Select(V)),["completeNativeGeometryProtected"]=true,["minimumGap"]=minGap,["maximumGap"]=maxGap};if(!contactPassed)inventoryRow["status"]="ACTUAL_NATIVE_CONTACT_HOLD";if(requiresContact!=null){inventoryRow["nativeContactScopeInputGeometryHash"]=MeshHash(actual.ToArray(),Array.Empty<int>());inventoryRow["finiteConstructionContactRequired"]=contactRequired;if(!contactRequired){inventoryRow["status"]="ACTUAL_COMPLETE_GEOMETRY_OUTSIDE_FINITE_CONTACT_SCOPE";inventoryRow["minimumGap"]=JValue.CreateNull();inventoryRow["maximumGap"]=JValue.CreateNull();inventoryRow["bearingContactAccepted"]=false;}}inventory.Add(inventoryRow);
            }
            Require(inventory.Count==rows.Length,"canonical native inventory closure incomplete");
            if(heldContacts.Count>0){contactDiagnostic?.Invoke(new JObject{["schema"]="roa.actualNativeContactDiagnostic.v1",["zoneId"]=p.zoneId,["status"]="HOLD",["afterMeshSHA256"]=MeshHash(after.vertices,after.triangles),["canonicalObjectCount"]=rows.Length,["accountedObjectCount"]=inventory.Count,["heldContacts"]=heldContacts,["inventory"]=inventory,["physicalCaptureAccepted"]=false,["worldAccepted"]=false});Require(false,"actual native bearing contact HOLD "+heldContacts.Count+" measured objects; see bound diagnostic");}
            return new JObject{["schema"]="roa.nativeProtectedBearingVolumes.v1",["zoneId"]=p.zoneId,["coordinateFrame"]="owner-native",["actualNativeGeometry"]=true,["captureMode"]=Mode,["afterMeshSHA256"]=MeshHash(after.vertices,after.triangles),["sourceGroundHash"]=p.groundLattice.geometryHash,["sourceProfileHash"]=p.groundLattice.profileGeometryHash,["inventory"]=inventory,["canonicalObjectCount"]=rows.Length,["accountedObjectCount"]=inventory.Count,["emptyInventoryProved"]=volumes.Count==0,["completeNativeGeometryProtected"]=true,["intendedBearingPatchSemanticsAccepted"]=false,["guardSemantics"]="Conservative oriented envelope of ALL actual enabled imported geometry with2cm guard skin. Known current producer multipart assemblies require exact geometry/reference topology, measured source/frame binding and all real posts or parent floor contacts; all other models check every part's authored root-frame bottom vertices plus global low band; noncontact/ambiguous bases HOLD. Intended bearing semantics of arbitrary disconnected or unequal authored feet are not inferred; their complete native geometry remains protected from concrete. Not collider-box-bottom inference or engineering certification.",["volumes"]=volumes};
        }
        public static void RunHydraulicPlacementFixtureThenPhysical()
        {
            string output=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_PHYSICAL_OUT");try{string file=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_PHYSICAL_REQUEST");var request=JObject.Parse(File.ReadAllText(file));VerifiedHydraulicGroundEpoch.Fixture(request,request.Value<string>("placementContinuationFixtureOutput"));ExecuteMaintainedHydraulic(output);EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);if(!string.IsNullOrEmpty(output)&&!File.Exists(output))WriteNew(output,new JObject{["schema"]="roa.maintainedHydraulicPhysicalCaptureResult.v1",["status"]="HOLD",["message"]=error.ToString(),["worldAccepted"]=false});EditorApplication.Exit(1);}
        }
    }
}
#endif
