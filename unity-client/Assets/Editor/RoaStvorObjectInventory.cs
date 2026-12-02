#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Measures the saved city in isolation without saving or replacing open scenes.</summary>
    public static class RoaStvorObjectInventory
    {
        const string ScenePath="Assets/Scenes/Kromka/Locations/sluiceCity.unity";
        const string Output="D:/FOnline-work-runtime/stvor-city-dressing/full-object-audit";
        static string Sha(string p){using var hash=SHA256.Create();return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(p))).Replace("-","").ToLowerInvariant();}
        static JObject V(Vector3 p)=>new JObject{{"x",p.x},{"y",p.y},{"z",p.z}};
        static JObject B(Bounds b)=>new JObject{{"min",V(b.min)},{"max",V(b.max)}};
        static string PathOf(Transform t,Transform root){var names=new List<string>();for(;t!=null&&t!=root;t=t.parent)names.Add(t.name+"["+t.GetSiblingIndex()+"]");names.Reverse();return string.Join("/",names);}

        [MenuItem("Realm of Ashes/Stvor/Inventory every saved object (read only preview)")]
        public static void Run()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Read-only saved inventory needs edit mode");
            Directory.CreateDirectory(Output);
            string before=Sha(ScenePath);var original=EditorSceneManager.GetSceneManagerSetup();
            var report=new JObject{{"status","RUNNING"},{"source","saved-scene-preview"},{"sceneSHA256",before}};
            var scene=EditorSceneManager.OpenPreviewScene(ScenePath);
            try
            {
                var location=scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
                var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                var entries=new JArray();
                foreach(var m in markers.OrderBy(m=>m.StableObjectId,StringComparer.Ordinal))
                {
                    var parts=new JArray();var lights=new JArray();var colliders=new JArray();
                    foreach(var r in m.GetComponentsInChildren<Renderer>(true).Where(r=>r.GetComponentInParent<KromkaPlacedObjectAuthoring>()==m))
                    {
                        var f=r.GetComponent<MeshFilter>();
                        parts.Add(new JObject{{"path",PathOf(r.transform,m.transform)},{"name",r.name},{"active",r.gameObject.activeInHierarchy&&r.enabled},{"worldBounds",B(r.bounds)},
                            {"mesh",f!=null&&f.sharedMesh!=null?AssetDatabase.GetAssetPath(f.sharedMesh):null},{"vertices",f!=null&&f.sharedMesh!=null?f.sharedMesh.vertexCount:0},
                            {"materials",new JArray(r.sharedMaterials.Select(mat=>mat==null?"missing":AssetDatabase.GetAssetPath(mat)))}});
                    }
                    foreach(var light in m.GetComponentsInChildren<Light>(true))lights.Add(new JObject{{"path",PathOf(light.transform,m.transform)},{"position",V(light.transform.position)},{"type",light.type.ToString()},{"enabled",light.enabled},{"intensity",light.intensity},{"range",light.range}});
                    foreach(var collider in m.GetComponentsInChildren<Collider>(true).Where(c=>c.GetComponentInParent<KromkaPlacedObjectAuthoring>()==m))
                        colliders.Add(new JObject{{"path",PathOf(collider.transform,m.transform)},{"type",collider.GetType().Name},{"enabled",collider.enabled&&collider.gameObject.activeInHierarchy},{"trigger",collider.isTrigger},{"worldBounds",B(collider.bounds)}});
                    entries.Add(new JObject{{"id",m.StableObjectId},{"active",m.gameObject.activeInHierarchy},{"position",V(m.transform.position)},{"euler",V(m.transform.eulerAngles)},{"scale",V(m.transform.lossyScale)},{"role",m.Role},{"tags",new JArray(m.GameplayTags)},
                        {"blocksWalking",m.BlocksMovement},{"parts",parts},{"lights",lights},{"colliders",colliders}});
                }
                report["objects"]=entries;
                // AABB overlap alone is insufficient for rotated or hollow
                // geometry. Test the saved primitive collision shapes too.
                var intrusions=new JArray();
                var perimeter=markers.Where(m=>m.StableObjectId.StartsWith("wall_quarantine_",StringComparison.Ordinal)&&m.gameObject.activeInHierarchy)
                    .SelectMany(m=>m.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger).Select(c=>(marker:m,collider:c))).ToArray();
                foreach(var subject in markers.Where(m=>(m.StableObjectId.StartsWith("stvor_infra_powerpole_",StringComparison.Ordinal)||m.StableObjectId.StartsWith("stvor_infra_lamp_",StringComparison.Ordinal)||m.StableObjectId.StartsWith("gate_tower_",StringComparison.Ordinal))&&m.gameObject.activeInHierarchy))
                foreach(var collider in subject.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger))
                foreach(var wall in perimeter)
                {
                    if(!collider.bounds.Intersects(wall.collider.bounds))continue;
                    if(Physics.ComputePenetration(collider,collider.transform.position,collider.transform.rotation,wall.collider,wall.collider.transform.position,wall.collider.transform.rotation,out var direction,out var depth)&&depth>.005f)
                        intrusions.Add(new JObject{{"id",subject.StableObjectId},{"subjectPart",PathOf(collider.transform,subject.transform)},{"wallId",wall.marker.StableObjectId},{"wallPart",PathOf(wall.collider.transform,wall.marker.transform)},{"depth",depth},{"separationDirection",V(direction)}});
                }
                report["perimeterColliderIntrusions"]=intrusions;
                string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                var plan=JObject.Parse(File.ReadAllText(repo+"/data/kromka/stvor-infrastructure-layout.json"));
                var byId=markers.ToDictionary(m=>m.StableObjectId);
                var ground=location.GroundRenderer.GetComponent<MeshFilter>();var height=new RoaMeshSurfaceHeight(ground.sharedMesh);
                var wires=new JArray();
                foreach(var span in plan["cables"].OfType<JObject>())
                {
                    string id="stvor_infra_cable_"+span.Value<string>("id");
                    var wire=byId[id];var a=byId[span.Value<string>("from")];var b=byId[span.Value<string>("to")];
                    var filters=wire.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<Renderer>()!=null&&f.GetComponent<Renderer>().enabled).ToArray();
                    var ends=new JArray();float maximumEndGap=0,minimumGroundClearance=float.PositiveInfinity;
                    for(int line=-1;line<=1;line++)
                    {
                        var from=a.transform.position+new Vector3(line*.65f,6.28f,0);var to=b.transform.position+new Vector3(line*.65f,6.28f,0);
                        foreach(var endpoint in new[]{from,to})
                        {
                            var hit=RoaStvorFixtureMountAudit.Nearest(endpoint,filters);maximumEndGap=Mathf.Max(maximumEndGap,hit.distance);
                            ends.Add(new JObject{{"point",V(endpoint)},{"gapToActualCableMesh",hit.distance}});
                        }
                        for(int step=0;step<=32;step++)
                        {
                            float t=step/32f;var p=Vector3.Lerp(from,to,t);p.y-=Mathf.Sin(t*Mathf.PI)*Mathf.Min(.65f,Vector3.Distance(from,to)*.015f);
                            var local=ground.transform.InverseTransformPoint(p);
                            if(!height.TryHeight(local.x,local.z,out float h))throw new InvalidOperationException("Power span leaves saved ground: "+id);
                            minimumGroundClearance=Mathf.Min(minimumGroundClearance,p.y-ground.transform.TransformPoint(new Vector3(local.x,h,local.z)).y);
                        }
                    }
                    wires.Add(new JObject{{"id",id},{"from",a.StableObjectId},{"to",b.StableObjectId},{"terminalMeshGapMaximum",maximumEndGap},{"threeConductorEnds",ends},{"minimumDesignedGroundClearance",minimumGroundClearance},{"sagSamples",99}});
                }
                report["powerSpans"]=wires;
                report["sceneMarkerCount"]=entries.Count;report["rendererPartCount"]=entries.Sum(e=>e["parts"].Count());
                report["status"]="MEASURED_NOT_SEMANTICALLY_ACCEPTED";
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                if(Sha(ScenePath)!=before)throw new InvalidOperationException("Read-only inventory changed saved scene");
                report["savedSceneUnchanged"]=true;
                report["openScenePathsUnchanged"]=original.Select(s=>s.path).SequenceEqual(EditorSceneManager.GetSceneManagerSetup().Select(s=>s.path));
                File.WriteAllText(Output+"/native-inventory.json",report.ToString());
            }
        }
    }
}
#endif
