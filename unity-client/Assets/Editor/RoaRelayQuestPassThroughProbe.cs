using System;
using System.IO;
using System.Linq;
using Kromka;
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
    /// <summary>Reads the saved exact quest antenna. Never projects, paints, ensures or saves.</summary>
    public static class RoaRelayQuestPassThroughProbe
    {
        public static void Run()
        {
            try
            {
                const string zone="z_13_10",id="relay_outpost_antenna";
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                JObject definition=JObject.Parse(File.ReadAllText(Path.Combine(repo,"data/zones/authored/"+zone+".json")));
                var rows=((JArray)definition["objects"]).OfType<JObject>().Where(r=>r.Value<string>("id")==id).ToArray();
                Require(rows.Length==1,"canonical row count");JObject row=rows[0];
                Require(row.Value<string>("model")=="relayAntenna","archetype");
                Require(row["interactive"]?.Value<string>("kind")=="questObject"
                    && row["interactive"]?.Value<string>("questObjective")=="recover_measurement_block","quest semantics");
                var tags=((JArray)row["tags"]).Select(t=>t.ToString()).ToArray();
                Require(tags.Contains("interactive")&&tags.Contains("quest-object"),"pass-through/quest tags");
                Require(row.Value<string>("collision")=="none"&&(row["collisionParts"] as JArray)?.Count is not >0,"exported movement mask");
                Require(row["vision"]?.Value<bool>("blocks")==true,"sight preserved");
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(zone));
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                Require(location!=null,"saved location");
                var matches=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.StableObjectId==id).ToArray();
                Require(matches.Length==1,"saved marker count");var marker=matches[0];
                Require(marker.ServerArchetypeId==string.Empty&&!marker.ServerAuthoritative&&!marker.BlocksMovement&&marker.BlocksVision,"saved authority flags");
                Require(marker.GameplayTags.SequenceEqual(tags),"saved quest tags unchanged");
                var colliders=marker.GetComponentsInChildren<Collider>(true);
                Require(colliders.Length>0&&colliders.All(c=>!c.enabled),"saved native colliders disabled");
                Require(Vector3.Distance(marker.transform.position,Vector(row["position"]))<.0015f,"native world position");
                Require(Vector3.Distance(marker.transform.lossyScale,Vector(row["scale"]))<.0015f,"native world scale");
                Require(Quaternion.Angle(marker.transform.rotation,Quaternion.Euler(Vector(row["rotation"])))<.05f,"native world rotation");
                var renderers=marker.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).ToArray();
                Require(renderers.Length>0,"visible antenna");
                foreach(var renderer in renderers)
                {
                    var mesh=renderer.GetComponent<MeshFilter>()?.sharedMesh;
                    Require(mesh!=null&&AssetDatabase.Contains(mesh),"saved mesh "+renderer.name);
                    Require(renderer.sharedMaterials.All(m=>m!=null&&AssetDatabase.Contains(m)),"saved materials "+renderer.name);
                }
                Physics.SyncTransforms();
                int casts=0;
                foreach(Vector3 axis in new[]{Vector3.right,Vector3.forward})foreach(float sign in new[]{-1f,1f})
                {
                    Vector3 centre=marker.transform.position+Vector3.up*.85f;
                    var hits=Physics.CapsuleCastAll(centre-axis*sign*2f+Vector3.up*.2f,centre-axis*sign*2f-Vector3.up*.2f,
                        .24f,axis*sign,4f,~0,QueryTriggerInteraction.Ignore);
                    Require(!hits.Any(h=>h.collider.GetComponentInParent<KromkaPlacedObjectAuthoring>()==marker),"actual physics antenna pass-through");casts++;
                }
                string output=Environment.GetEnvironmentVariable("ROA_RELAY_PASS_THROUGH_REPORT")??Path.Combine(repo,"Build/relay-pass-through.json");
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output,JsonConvert.SerializeObject(new {status="PASS",zone,id,savedOnly=true,projectedDuringProbe=false,
                    questObjective="recover_measurement_block",movementFlag=false,blocksVision=true,disabledNativeColliders=colliders.Length,
                    actualBidirectionalCasts=casts,nativePosition=new[]{marker.transform.position.x,marker.transform.position.y,marker.transform.position.z},nativeScale=new[]{marker.transform.lossyScale.x,marker.transform.lossyScale.y,marker.transform.lossyScale.z}},Formatting.Indented));
                Debug.Log("[RELAY QUEST PASS THROUGH] PASS saved exact antenna, quest/sight/native TRS preserved, zero enabled movement colliders.");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static Vector3 Vector(JToken value)=>new Vector3(value.Value<float>("x"),value.Value<float>("y"),value.Value<float>("z"));
        private static void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException("Relay quest pass-through: "+reason);}
    }
}
