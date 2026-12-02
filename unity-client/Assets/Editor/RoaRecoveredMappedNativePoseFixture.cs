#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static class RoaRecoveredMappedNativePoseFixture
    {
        static void Need(bool ok,string s){if(!ok)throw new InvalidOperationException(s);}
        static string Hash(string f){using(var s=SHA256.Create())return BitConverter.ToString(s.ComputeHash(File.ReadAllBytes(f))).Replace("-","").ToLowerInvariant();}
        static void Reject(Action a,string name){bool threw=false;try{a();}catch(InvalidOperationException){threw=true;}Need(threw,"Counterexample accepted: "+name);}
        static Bounds Visible(Transform root){var rs=root.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy&&!r.forceRenderingOff).ToArray();Need(rs.Length>0,"actual imported renderers absent");Bounds b=rs[0].bounds;foreach(var r in rs)b.Encapsulate(r.bounds);return b;}
        public static void RunThenGeometry()
        {
            GameObject holder=null;RoaZoneAssembler assembler=null;
            try
            {
                string requestFile=Environment.GetEnvironmentVariable("ROA_URBAN_BEARING_GEOMETRY_REQUEST");var request=JObject.Parse(File.ReadAllText(requestFile));
                foreach(JObject b in (JArray)request["bindings"])Need(Hash(b.Value<string>("file"))==b.Value<string>("sha256"),"fixture source binding changed");
                string output=request.Value<string>("productionPoseFixtureOutput");Need(!string.IsNullOrEmpty(output)&&!File.Exists(output),"new external producer fixture output required");
                var owners=((JArray)request["owners"]).OfType<JObject>().Where(o=>o.Property("restoreArchivedObjectIds",StringComparison.Ordinal)!=null).ToArray();Need(owners.Length==1,"exact one restored fixture owner required");var owner=owners[0];string source=owner.Value<string>("sourceFile");Need(Hash(source)==owner.Value<string>("sourceSHA256"),"source file changed");var doc=JObject.Parse(File.ReadAllText(source));
                var archive=((JArray)doc["surfaceSource"]["removedObjects"]).OfType<JObject>().ToArray();var ids=((JArray)owner["restoreArchivedObjectIds"]).Values<string>().ToArray();Need(ids.Length==3,"exact three-object producer fixture required");
                holder=new GameObject("BoundRecoveredMappedProductionFixture");assembler=holder.AddComponent<RoaZoneAssembler>();var rows=new JArray();
                foreach(string id in ids)
                {
                    JObject row=archive.Single(r=>r.Value<string>("id")==id);var entry=JsonConvert.DeserializeObject<LocationObject>(row.ToString());var kit=RoaZoneKitCatalog.Instance;Need(kit!=null,"actual zone kit missing");
                    GameObject raw=Object.Instantiate(kit.Find(entry.Prefab),holder.transform);Need(raw!=null,"actual recovered source prefab missing");raw.transform.position=new Vector3(row["position"].Value<float>("x"),row["position"].Value<float>("y"),row["position"].Value<float>("z"));raw.transform.rotation=Quaternion.Euler(new Vector3(row["rotation"].Value<float>("x"),row["rotation"].Value<float>("y"),row["rotation"].Value<float>("z"))*Mathf.Rad2Deg);raw.transform.localScale=new Vector3(row["scale"].Value<float>("x"),row["scale"].Value<float>("y"),row["scale"].Value<float>("z"));Bounds originalVisual=Visible(raw.transform.Find(RoaApocalypseVisuals.ChildName));Matrix4x4 originalRoot=raw.transform.localToWorldMatrix;Object.DestroyImmediate(raw);GameObject instance=assembler.Place(kit,entry,holder.transform);Need(instance!=null,"actual ZoneAssembler.Place omitted "+id);Transform visual=instance.transform.Find(RoaApocalypseVisuals.ChildName);Need(visual!=null,"missing actual imported child "+id);
                    var mapped=RoaApocalypseModels.EnvironmentForSource(entry.Prefab,entry.Model);Need(mapped!=null,"missing current mapped prefab");Need(Vector3.Distance(visual.lossyScale,mapped.transform.localScale)<.00001f,"actual native imported dimensions changed "+id);
                    Vector3 scale=instance.transform.localScale,pos=instance.transform.position;Quaternion rot=instance.transform.rotation;
                    Vector3 expected=new Vector3(row["scale"].Value<float>("x"),row["scale"].Value<float>("y"),row["scale"].Value<float>("z"));Need((scale-expected).sqrMagnitude<1e-10f,"authored root scale changed");
                    Bounds before=Visible(visual);Need(Mathf.Abs(before.min.y-originalVisual.min.y)<.00002f&&Mathf.Abs(before.center.x-originalVisual.center.x)<.00002f&&Mathf.Abs(before.center.z-originalVisual.center.z)<.00002f,"native-size repair changed original source ground/centre");for(int c=0;c<16;c++)Need(Mathf.Abs(instance.transform.localToWorldMatrix[c]-originalRoot[c])<.00002f,"actual source root TRS differs");Vector3 local=visual.localPosition;instance.SetActive(false);Need(!RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(instance.transform,entry.Model,entry.Prefab),"correct source changed on second call");Need(visual.localPosition==local,"idempotent inactive imported pose shifted");instance.SetActive(true);
                    var part=visual.GetComponentsInChildren<MeshFilter>(true).First();var extra=new GameObject("UnexpectedImportedChild");extra.transform.SetParent(visual,false);extra.AddComponent<MeshFilter>().sharedMesh=part.sharedMesh;Reject(()=>RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(instance.transform,entry.Model,entry.Prefab),"changed current imported child inventory");Object.DestroyImmediate(extra);
                    Mesh oldMesh=part.sharedMesh;var wrong=GameObject.CreatePrimitive(PrimitiveType.Cube);part.sharedMesh=wrong.GetComponent<MeshFilter>().sharedMesh;Reject(()=>RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(instance.transform,entry.Model,entry.Prefab),"changed current imported mesh");part.sharedMesh=oldMesh;Object.DestroyImmediate(wrong);
                    Need(instance.transform.localScale==scale&&instance.transform.position==pos&&instance.transform.rotation==rot,"producer modified source root TRS");Need((Visible(visual).min-before.min).sqrMagnitude<1e-10f,"negative checks changed valid geometry");
                    rows.Add(new JObject{{"id",id},{"actualProducer","RoaZoneAssembler.Place"},{"model",entry.Model},{"sourceRootTRSRetained",true},{"nativeImportedWorldScale",JToken.FromObject(new{x=visual.lossyScale.x,y=visual.lossyScale.y,z=visual.lossyScale.z})},{"partAndMeshNegativesRejected",true},{"idempotent",true}});
                }
                var absent=new GameObject("AbsentImportedChildFixture");absent.transform.SetParent(holder.transform);absent.transform.localScale=new Vector3(1.4f,1.25f,1.4f);Matrix4x4 m=absent.transform.localToWorldMatrix;Need(!RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(absent.transform,"storageLeanTo")&&absent.transform.localToWorldMatrix==m,"missing visual default changed");Need(!RoaApocalypseVisuals.EnsureRecoveredMappedNativePose(absent.transform,"unrelated_source_model"),"unrelated model default changed");
                var result=new JObject{{"schema","roa.recoveredMappedNativeProductionPoseFixture.v276"},{"rows",rows},{"actualCurrentMappedPrefabs",true},{"missingAndUnrelatedDefaultsUnchanged",true},{"nativeContactAccepted",false},{"sourceAccepted",false},{"savedSceneChanged",false}};File.WriteAllText(output,result.ToString(Formatting.None)+"\n",new System.Text.UTF8Encoding(false));
                assembler.ReleaseAll();Object.DestroyImmediate(holder);holder=null;
                RoaUrbanNativeBearingGeometryProbe.Run();
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally{if(holder!=null)Object.DestroyImmediate(holder);}
        }
    }
}
#endif