#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Runs in the already open editor; never stops Play or starts another editor.
    [InitializeOnLoad]
    public static class RoaShandorRepairProbe
    {
        static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/ShandorRepair"));
        static double next;
        static RoaShandorRepairProbe() { EditorApplication.update += Poll; }
        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < next) return;
            next = EditorApplication.timeSinceStartup + 1;
            string trees = Folder + "/trees.request";
            if (File.Exists(trees) && !EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode)
            { File.Delete(trees); SurveyTrees(); return; }
            string finish = Folder + "/finish.request";
            if (File.Exists(finish) && !EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode)
            { File.Delete(finish); Finish(); return; }
            string walk = Folder + "/walk.request";
            if (File.Exists(walk) && !EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorApplication.isPlayingOrWillChangePlaymode)
            { File.Delete(walk); Walk(); return; }
            string request = Folder + "/survey.request";
            if (!File.Exists(request) || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
            File.Delete(request);
            Survey();
        }
        public static void Walk()
        {
            var setup = EditorSceneManager.GetSceneManagerSetup();
            var report = new JObject(); var results = new JArray();
            try
            {
                for (int i=0;i<SceneManager.sceneCount;i++) if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save user scene changes first");
                string input = File.ReadAllText(Folder + "/routes.json");
                report["inputSHA256"] = Hash(Encoding.UTF8.GetBytes(input));
                foreach (JObject row in (JArray)JObject.Parse(input)["routes"])
                {
                    string id = row.Value<string>("zoneId");
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var points = ((JArray)row["points"]).OfType<JObject>().Select(q=>new Vector2(q.Value<float>("x"),q.Value<float>("z"))).ToList();
                    var p = RoaSectorSurface.Find(id);
                    Physics.SyncTransforms();
                    foreach (float lane in new[] { -.6f, 0f, .6f }) foreach (bool reverse in new[] { false, true })
                    {
                        var path = reverse ? points.AsEnumerable().Reverse().ToList() : points;
                        RoaSectorWalkProbe.Walk(p, "restored_dam_gate", path, lane);
                        results.Add(new JObject { ["zoneId"] = id, ["lane"] = lane, ["reverse"] = reverse, ["passed"] = true });
                    }
                }
                report["passed"] = true;
            }
            catch (Exception error) { report["passed"] = false; report["error"] = error.ToString(); Debug.LogException(error); }
            finally { report["routes"] = results; File.WriteAllText(Folder + "/walk-result.json",report.ToString()); EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }
        static string Hash(byte[] bytes) { using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        public static void SurveyTrees()
        {
            var setup=EditorSceneManager.GetSceneManagerSetup();var report=new JObject();
            try
            {
                for(int i=0;i<SceneManager.sceneCount;i++) if(SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save user scene changes first");
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("z_10_13"));
                var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var ground=new RoaMeshSurfaceHeight(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh);
                var concrete=location.GetComponentsInChildren<MeshCollider>(true).Where(m=>m.enabled&&m.sharedMesh!=null&&m.GetComponentInParent<RoaStvorHydraulicInfrastructure>()!=null&&m.name.Contains("Concrete")||m.enabled&&m.sharedMesh!=null&&m.name=="StvorDamCrestWalkSurface")
                    .Select(m=>(collider:m,height:new RoaMeshSurfaceHeight(m.sharedMesh.vertices.Select(v=>location.transform.InverseTransformPoint(m.transform.TransformPoint(v))).ToArray(),m.sharedMesh.triangles))).ToArray();
                var rows=new JArray();int covered=0;
                foreach(var marker in location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Where(m=>m.ServerArchetypeId.IndexOf("tree",StringComparison.OrdinalIgnoreCase)>=0||m.ServerArchetypeId=="deadwood"))
                {
                    Vector3 root=location.transform.InverseTransformPoint(marker.transform.position);
                    if(marker.ServerArchetypeId=="deadwood"&&RoaSectorSurface.TryNativeDeadwoodRootPoints(marker,RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture,out var tip,out var ring))root=location.transform.InverseTransformPoint(tip);
                    bool hasGround=ground.TryHeight(root.x,root.z,out float floor);var covers=new JArray();
                    foreach(var part in concrete) if(part.height.TryHeight(root.x,root.z,out float h)&&h>root.y+.15f)covers.Add(new JObject{["part"]=part.collider.name,["height"]=h});
                    if(covers.Count>0)covered++;
                    var bounds=new JArray(marker.GetComponentsInChildren<Renderer>(true).Select(r=>new JObject{["path"]=r.name,["enabled"]=r.enabled,["center"]=new JArray(r.bounds.center.x,r.bounds.center.y,r.bounds.center.z),["size"]=new JArray(r.bounds.size.x,r.bounds.size.y,r.bounds.size.z)}));
                    rows.Add(new JObject{["id"]=marker.StableObjectId,["model"]=marker.ServerArchetypeId,["root"]=new JArray(root.x,root.y,root.z),["ground"]=hasGround?(JToken)floor:JValue.CreateNull(),["coveringConcrete"]=covers,["renderers"]=bounds});
                }
                // Repeated renders settle native LOD selection; accept the last frame.
                for(int frame=0;frame<3;frame++) Capture(new Vector3(-70,7,125),true);
                report["passed"]=covered==0;report["coveredRoots"]=covered;report["trees"]=rows;
            }
            catch(Exception error){report["passed"]=false;report["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                File.WriteAllText(Folder+"/tree-support.json",report.ToString());
                EditorSceneManager.RestoreSceneManagerSetup(setup);
                // Return the editor to normal split-profile Play loading after
                // authoring probes; do not retain the entire world in memory.
                RoaSectorSurface.ReloadAuthoredCatalog();
                EditorUtility.UnloadUnusedAssetsImmediate();
                GC.Collect();
            }
        }
        static string GroundHash(RoaUnityLocationScene location)
        {
            var mesh = location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh;
            using(var memory=new MemoryStream()) using(var writer=new BinaryWriter(memory))
            { foreach(var v in mesh.vertices) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); } foreach(int i in mesh.triangles) writer.Write(i); writer.Flush(); return Hash(memory.ToArray()); }
        }
        public static void Finish()
        {
            var setup=EditorSceneManager.GetSceneManagerSetup(); var report=new JObject();
            string previous=Environment.GetEnvironmentVariable("ROA_SECTOR_IDS"),world=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS");
            try
            {
                if(EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
                for(int i=0;i<SceneManager.sceneCount;i++) if(SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save user scene changes first");
                var proof=JObject.Parse(File.ReadAllText(Folder+"/walk-result.json"));
                if(proof.Value<bool?>("passed")!=true || proof.Value<string>("inputSHA256")!=Hash(File.ReadAllBytes(Folder+"/routes.json"))) throw new InvalidOperationException("Current native walking proof required");
                RoaSectorSurface.ReloadAuthoredCatalog();
                var before=new Dictionary<string,string>();
                foreach(string id in new[]{"z_09_13","z_10_13"})
                {
                    if(!RoaSectorSurface.Find(id).gates.Any(g=>g.side==(id=="z_09_13"?"east":"west")&&Mathf.Abs(g.along-.90625f)<.000001f)) throw new InvalidOperationException("Publish paired gate first");
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id)); before[id]=GroundHash(Object.FindFirstObjectByType<RoaUnityLocationScene>());
                }
                Environment.SetEnvironmentVariable("ROA_SECTOR_IDS","z_09_13,z_10_13");
                RoaSectorSurfaceBaker.Run(false);
                foreach(string id in new[]{"z_09_13","z_10_13","z_10_14"})
                {
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if(before.TryGetValue(id,out string hash)&&GroundHash(location)!=hash) throw new InvalidOperationException("Gate changed saved ground "+id);
                    RoaStvorConcreteFinish.Apply(location.transform);
                    EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
                    if(id=="z_10_13") foreach(bool mobile in new[]{false,true}) Capture(new Vector3(-70,7,125),mobile);
                }
                Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS","z_09_13,z_10_13,z_10_14");
                RoaWorldSurfaceBaker.Run(false);
                report["passed"]=true;report["groundUnchanged"]=true;report["savedLocalAndOverview"]=true;
            }
            catch(Exception error) { report["passed"]=false;report["error"]=error.ToString();Debug.LogException(error); }
            finally { Environment.SetEnvironmentVariable("ROA_SECTOR_IDS",previous);Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",world);File.WriteAllText(Folder+"/finish-result.json",report.ToString());EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }
        static void Capture(Vector3 focus,bool mobile)
        {
            var go=new GameObject("Shandor finish camera");var camera=go.AddComponent<Camera>();
            camera.enabled=false;camera.transform.position=focus+new Vector3(30,40,-50);camera.transform.LookAt(focus);camera.orthographic=true;camera.orthographicSize=35;camera.nearClipPlane=.1f;camera.farClipPlane=1000;
            int width=mobile?1280:1920,height=mobile?720:1080;var rt=RenderTexture.GetTemporary(width,height,24);var active=RenderTexture.active;var image=new Texture2D(width,height,TextureFormat.RGB24,false);
            try { camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();File.WriteAllBytes(Folder+(mobile?"/dam-mobile.png":"/dam-desktop.png"),image.EncodeToPNG()); }
            finally { RenderTexture.active=active;camera.targetTexture=null;RenderTexture.ReleaseTemporary(rt);Object.DestroyImmediate(image);Object.DestroyImmediate(go); }
        }
        [MenuItem("Realm of Ashes/Stvor/Survey Shandor repair")]
        public static void Survey()
        {
            var setup = EditorSceneManager.GetSceneManagerSetup();
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Exit Play first");
                for (int i=0;i<SceneManager.sceneCount;i++) if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save user scene changes first");
                Directory.CreateDirectory(Folder);
                foreach (string id in new[] { "z_09_13", "z_10_13" })
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if (location?.GroundRenderer == null) throw new InvalidOperationException("Missing ground " + id);
                    var meshes = new JArray();
                    foreach (var filter in location.GetComponentsInChildren<MeshFilter>(true).Where(f => f.gameObject == location.GroundRenderer.gameObject || f.name == "StvorDamCrestWalkSurface" || f.name.StartsWith("SectorWater", StringComparison.Ordinal)))
                    {
                        var mesh = filter.sharedMesh;
                        if (mesh == null || !mesh.isReadable) throw new InvalidOperationException("Unreadable mesh " + filter.name);
                        meshes.Add(new JObject { ["name"] = filter.name, ["vertices"] = new JArray(mesh.vertices.Select(v => { var p=location.transform.InverseTransformPoint(filter.transform.TransformPoint(v)); return new JArray(p.x,p.y,p.z); })), ["indices"] = new JArray(mesh.triangles) });
                    }
                    File.WriteAllText(Folder + "/" + id + ".json", new JObject { ["zoneId"] = id, ["meshes"] = meshes }.ToString(Newtonsoft.Json.Formatting.None));
                }
                File.WriteAllText(Folder + "/survey-result.json", new JObject { ["passed"] = true, ["at"] = DateTime.UtcNow.ToString("O") }.ToString());
                Debug.Log("[SHANDOR REPAIR] Native saved ground and concrete surveyed");
            }
            catch (Exception error) { Directory.CreateDirectory(Folder); File.WriteAllText(Folder + "/survey-result.json", new JObject { ["passed"] = false, ["error"] = error.ToString() }.ToString()); Debug.LogException(error); }
            finally { EditorSceneManager.RestoreSceneManagerSetup(setup); }
        }
    }
}
#endif
