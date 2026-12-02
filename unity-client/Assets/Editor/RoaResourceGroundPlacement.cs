#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    public static class RoaResourceGroundPlacement
    {
        const string Work="D:/FOnline-work-runtime/resource-ground-oct25";
        static string DefinitionPath=>Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/zones/authored/z_10_13.json"));
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static JObject Approach(RoaSectorSurface.Profile p,Vector3 root,RoaMeshSurfaceHeight ground)
        {
            Physics.SyncTransforms();foreach(float distance in new[]{1.8f,2.1f,2.3f})for(int i=0;i<24;i++)
            {
                float angle=i*Mathf.PI/12,x=root.x+Mathf.Cos(angle)*distance,z=root.z+Mathf.Sin(angle)*distance;
                if(!ground.TryHeight(x,z,out float h)||!ground.TryHeight(root.x,root.z,out float rh)||Mathf.Sqrt(distance*distance+(h-rh)*(h-rh))>2.5f)continue;
                var water=RoaSectorSurface.WaterAt(p,x,z);if(water.Inside&&h<water.Height+.15f)continue;
                if(Physics.CheckCapsule(new Vector3(x,h+.38f,z),new Vector3(x,h+1.5f,z),.3f,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))continue;
                return new JObject{["x"]=x,["z"]=z,["y"]=h,["actualNativeSupport"]=true,["clearOriginalPlayerBody"]=true};
            }
            return null;
        }
        static Dictionary<string,RoaSectorSurface.Profile> LoadProfiles()
        {
            var input=JObject.Parse(File.ReadAllText(Work+"/profiles.json"));
            var profiles=((JArray)input["profiles"]).OfType<JObject>().Select(p=>RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p=>p.locationId);
            typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,profiles);return profiles;
        }
        static Dictionary<string,RoaSectorSurface.Profile> LoadOverview()
        {
            var input=JObject.Parse(File.ReadAllText(Work+"/overview-input.json"));
            var profiles=((JArray)input["profiles"]).OfType<JObject>().Select(p=>RoaFiniteRoadFormation.DecodeProfile(p.ToString(Formatting.None))).ToDictionary(p=>p.locationId);
            typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,profiles);return profiles;
        }
        static string Key(Transform t)=>t.parent==null?t.GetSiblingIndex().ToString():Key(t.parent)+"/"+t.GetSiblingIndex();
        static string MeshKey(Transform t,bool collider){Mesh mesh=null;if(collider){var c=t.GetComponent<MeshCollider>();if(c!=null)mesh=c.sharedMesh;}else{var f=t.GetComponent<MeshFilter>();if(f!=null)mesh=f.sharedMesh;}return mesh!=null?mesh.GetEntityId().ToString():null;}
        static float[] V(Vector3 v)=>new[]{v.x,v.y,v.z};
        static Dictionary<string,string> SceneState(RoaUnityLocationScene location,HashSet<Transform> moved)
        {
            return location.GetComponentsInChildren<Transform>(true).ToDictionary(Key,t=>JsonConvert.SerializeObject(new {
                position=V(moved.Contains(t)?Vector3.zero:t.localPosition),rotation=new[]{t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w},scale=V(t.localScale),active=t.gameObject.activeSelf,
                mesh=MeshKey(t,false),collider=MeshKey(t,true)
            }));
        }
        static void Capture(RoaUnityLocationScene location,RoaSectorSurface.Profile p,JArray rows,bool north=false)
        {
            var cameraHost=new GameObject("ResourceGroundEvidenceCamera");var lightHost=new GameObject("ResourceGroundEvidenceLight");
            try
            {
                var lighting=lightHost.AddComponent<RoaWorldLighting>();lighting.FollowServerWorldHour=false;lighting.FixedWorldHour=RoaWorldLighting.WebFixedWorldHour;
                lighting.SetLocation(JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(DefinitionPath)),location.GroundRenderer);lighting.SetLocalWorldActive(true);
                var camera=cameraHost.AddComponent<Camera>();camera.orthographic=true;camera.nearClipPlane=.1f;camera.farClipPlane=2000;
                var materials=location.GetComponentsInChildren<MeshRenderer>(true).SelectMany(r=>r.sharedMaterials).Where(m=>m!=null&&m.shader!=null&&m.shader.name==RoaGroundTextures.ShaderName).Distinct().ToArray();
                var views=rows.OfType<JObject>().Select(r=>(id:r.Value<string>("id"),focus:new Vector3(r.Value<float>("x"),r.Value<float>("y"),r.Value<float>("z")),size:12f)).ToList();
                if(!north)views.Add(("dam-soil-overview",new Vector3(0,10,90),110f));var report=new JArray();
                foreach(var view in views)foreach(bool mobile in new[]{false,true})
                {
                    camera.orthographicSize=north?6:view.size;camera.transform.rotation=Quaternion.Euler(north?35:55,north?180:0,0);camera.transform.position=view.focus-camera.transform.forward*180;
                    int width=mobile?1280:1920,height=mobile?720:1080;var rt=new RenderTexture(width,height,24);var texture=new Texture2D(width,height,TextureFormat.RGB24,false);var previous=RenderTexture.active;
                    var keywords=materials.ToDictionary(m=>m,m=>m.IsKeywordEnabled(RoaGroundTextures.LiteKeyword));
                    try{
                        foreach(var m in materials)if(mobile)m.EnableKeyword(RoaGroundTextures.LiteKeyword);else m.DisableKeyword(RoaGroundTextures.LiteKeyword);
                        camera.aspect=width/(float)height;camera.targetTexture=rt;rt.Create();camera.Render();camera.Render();RenderTexture.active=rt;texture.ReadPixels(new Rect(0,0,width,height),0,0);texture.Apply();
                        string file=Work+"/"+view.id+(north?"-north":"")+"-"+(mobile?"mobile":"desktop")+".png";File.WriteAllBytes(file,texture.EncodeToPNG());report.Add(new JObject{["path"]=file,["width"]=width,["height"]=height,["actualSavedScene"]=true,["mobileGroundShader"]=mobile});
                    }finally{foreach(var pair in keywords)if(pair.Value)pair.Key.EnableKeyword(RoaGroundTextures.LiteKeyword);else pair.Key.DisableKeyword(RoaGroundTextures.LiteKeyword);camera.targetTexture=null;RenderTexture.active=previous;Object.DestroyImmediate(texture);rt.Release();Object.DestroyImmediate(rt);}
                }
                File.WriteAllText(Work+(north?"/s06-captures.json":"/captures.json"),report.ToString(Formatting.Indented));
            }finally{Object.DestroyImmediate(lightHost);Object.DestroyImmediate(cameraHost);}
        }
        public static void CaptureS06Soil()
        {
            try{var p=LoadProfiles()["z_10_13"];EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("z_10_13"));var rows=(JArray)JObject.Parse(File.ReadAllText(Work+"/native-plan.json"))["rows"];Capture(Object.FindFirstObjectByType<RoaUnityLocationScene>(),p,new JArray(rows.OfType<JObject>().Where(r=>r.Value<string>("id")=="s06_sc2_0").Select(r=>r.DeepClone())),true);Debug.Log("[RESOURCE GROUND WITNESS] s06 original native tree from exposed-soil side");if(Application.isBatchMode)EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void ApplyAndCapture()
        {
            try{
                Need(!EditorApplication.isPlaying,"Exit Play before resource placement");var profiles=LoadProfiles();var plan=JObject.Parse(File.ReadAllText(Work+"/native-plan.json"));var rows=(JArray)plan["rows"];
                string scenePath=KromkaLocationSceneCatalog.ScenePath("z_10_13"),before=AssetDatabase.GetAssetDependencyHash(scenePath).ToString();
                Need(rows.OfType<JObject>().All(r=>r.Value<string>("sceneDependencyHash")==before),"Saved scene changed after native resource plan");
                string backup=Work+"/before/"+scenePath;Directory.CreateDirectory(Path.GetDirectoryName(backup));if(File.Exists(backup))Need(File.ReadAllBytes(backup).SequenceEqual(File.ReadAllBytes(scenePath)),"Saved scene differs from retained backup");else File.Copy(scenePath,backup);
                var scene=EditorSceneManager.OpenScene(scenePath);var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                var moved=rows.OfType<JObject>().Select(r=>markers.Single(m=>m.StableObjectId==r.Value<string>("id")).transform).ToHashSet();var snapshot=SceneState(location,moved);
                var definition=JObject.Parse(File.ReadAllText(DefinitionPath));var surface=location.GroundRenderer.GetComponent<RoaSectorSurface>();Need(surface!=null,"Missing saved surface source poses");
                var serialized=new SerializedObject(surface);var poses=serialized.FindProperty("_sourcePoses");int updated=0;
                foreach(JObject row in rows){var marker=markers.Single(m=>m.StableObjectId==row.Value<string>("id"));marker.transform.position=new Vector3(row.Value<float>("x"),row.Value<float>("y"),row.Value<float>("z"));
                    var source=((JArray)definition["objects"]).OfType<JObject>().Single(o=>o.Value<string>("id")==row.Value<string>("id"))["surfaceSourcePosition"];
                    for(int i=0;i<poses.arraySize;i++){var pose=poses.GetArrayElementAtIndex(i);if(pose.FindPropertyRelative("transform").objectReferenceValue!=marker.transform)continue;pose.FindPropertyRelative("position").vector3Value=new Vector3(source.Value<float>("x"),source.Value<float>("y"),source.Value<float>("z"));updated++;}
                    PrefabUtility.RecordPrefabInstancePropertyModifications(marker.transform);
                }
                Need(updated==4,"Expected four canonical source poses");serialized.ApplyModifiedPropertiesWithoutUndo();
                Need(snapshot.OrderBy(k=>k.Key).SequenceEqual(SceneState(location,moved).OrderBy(k=>k.Key)),"Resource patch changed foreign scene state");
                EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"Scene save failed");scene=EditorSceneManager.OpenScene(scenePath);location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                var mesh=location.GroundRenderer.GetComponent<MeshCollider>().sharedMesh;var ground=new RoaMeshSurfaceHeight(mesh.vertices.Select(v=>location.GroundRenderer.transform.TransformPoint(v)).ToArray(),mesh.triangles);
                foreach(JObject row in rows){var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId==row.Value<string>("id"));Need(Vector3.Distance(marker.transform.position,new Vector3(row.Value<float>("x"),row.Value<float>("y"),row.Value<float>("z")))<.0001f,"Saved resource pose mismatch");Need(Approach(profiles["z_10_13"],marker.transform.position,ground)!=null,"Saved resource lost its native approach");}
                Capture(location,profiles["z_10_13"],rows);
                LoadOverview();Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS","z_10_13");RoaWorldSurfaceBaker.Run(false);
                File.WriteAllText(Work+"/unity-publication.json",new JObject{["localSavedAndReloaded"]=true,["sourcePoses"]=updated,["foreignSceneStatePreserved"]=true,["nativeApproaches"]=true,["globalSectorRebaked"]="z_10_13"}.ToString(Formatting.Indented));
                Debug.Log("[RESOURCE GROUND APPLY] PASS: four saved native roots, source poses, approaches, desktop/mobile captures and world sector");if(Application.isBatchMode)EditorApplication.Exit(0);
            }catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void RunPlan()
        {
            try
            {
                Need(!EditorApplication.isPlaying,"Exit Play before resource placement");var profiles=LoadProfiles();var input=JObject.Parse(File.ReadAllText(Work+"/requests.json"));var output=new JArray();
                var previous=File.Exists(Work+"/native-plan.json")?JObject.Parse(File.ReadAllText(Work+"/native-plan.json")):null;
                foreach(var group in ((JArray)input["requests"]).OfType<JObject>().GroupBy(r=>r.Value<string>("locationId")))
                {
                    var p=profiles[group.Key];string scenePath=KromkaLocationSceneCatalog.ScenePath(group.Key),before=AssetDatabase.GetAssetDependencyHash(scenePath).ToString();EditorSceneManager.OpenScene(scenePath);
                    var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();var mesh=location.GroundRenderer.GetComponent<MeshCollider>().sharedMesh;Need(mesh!=null&&AssetDatabase.Contains(mesh),"Missing saved ground");
                    var ground=new RoaMeshSurfaceHeight(mesh.vertices.Select(v=>location.GroundRenderer.transform.TransformPoint(v)).ToArray(),mesh.triangles);var chosen=new List<(Vector2 at,float radius)>();
                    foreach(var request in group)
                    {
                        string id=request.Value<string>("id");var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId==id&&m.gameObject.activeInHierarchy);
                        Vector3 original=marker.transform.position,scale=marker.transform.localScale;Quaternion rotation=marker.transform.rotation;float radius=request.Value<float>("radius");bool accepted=false;int tried=0;JObject proof=null;
                        var retained=(previous?["rows"] as JArray??new JArray()).OfType<JObject>().SingleOrDefault(r=>r.Value<string>("id")==id&&r.Value<string>("sceneDependencyHash")==before&&r.Value<string>("definitionSHA256")==request.Value<string>("definitionSHA256")&&r.Value<string>("profileSHA256")==request.Value<string>("profileSHA256")&&r.Value<bool>("scalePreserved")&&r.Value<bool>("rotationPreserved")&&(r.Value<bool?>("nativeRootFit")==true||r.Value<float?>("maximumFootGap")<=.02f));
                        if(retained!=null&&((JArray)request["candidates"]).OfType<JObject>().Any(q=>q.Value<float>("x")==retained.Value<float>("x")&&q.Value<float>("z")==retained.Value<float>("z"))){var row=(JObject)retained.DeepClone();marker.transform.position=new Vector3(row.Value<float>("x"),row.Value<float>("y"),row.Value<float>("z"));var approach=Approach(p,marker.transform.position,ground);Need(approach!=null,"No native resource approach "+id);row["approach"]=approach;marker.transform.position=original;row["reusedEvidence"]=true;output.Add(row);chosen.Add((new Vector2(row.Value<float>("x"),row.Value<float>("z")),radius));continue;}
                        var vertices=marker.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).SelectMany(r=>r.GetComponent<MeshFilter>()?.sharedMesh?.vertices.Select(v=>r.transform.TransformPoint(v))??Array.Empty<Vector3>()).ToArray();Need(vertices.Length>0,"Missing native resource mesh "+id);
                        float bottom=vertices.Min(v=>v.y);var footer=vertices.Where(v=>v.y<=bottom+.025f).Distinct().ToArray();
                        foreach(JObject candidate in (JArray)request["candidates"])
                        {
                            tried++;var at=new Vector2(candidate.Value<float>("x"),candidate.Value<float>("z"));if(chosen.Any(q=>Vector2.Distance(q.at,at)<q.radius+radius+.5f)||!ground.TryHeight(at.x,at.y,out float nominal))continue;
                            bool dry=true;for(int i=0;i<16;i++){float angle=i*Mathf.PI/8,x=at.x+radius*Mathf.Cos(angle),z=at.y+radius*Mathf.Sin(angle);var water=RoaSectorSurface.WaterAt(p,x,z);if(!ground.TryHeight(x,z,out float h)||water.Inside&&h<water.Height+.15f){dry=false;break;}}if(!dry)continue;
                            marker.transform.position=new Vector3(at.x,nominal,at.y);float rootY=nominal,maxGap=0;
                            if(marker.ServerArchetypeId=="deadwood")
                            {
                                if(!RoaSectorSurface.TryNativeDeadwoodRootPoints(marker,RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture,out var tip,out var ring)||!ground.TryHeight(tip.x,tip.z,out float soil)
                                    ||!ground.TryHeightRange(ring.Min(v=>v.x),ring.Max(v=>v.x),ring.Min(v=>v.z),ring.Max(v=>v.z),out float lowGround,out float highGround))continue;
                                float low=highGround-ring.Min(v=>v.y)+.001f,high=soil-tip.y-.001f;if(low>high)continue;marker.transform.position+=Vector3.up*Mathf.Clamp(0,low,high);
                                if(!RoaSectorSurface.TryNativeDeadwoodRootPoints(marker,RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture,out tip,out ring)||!RoaSectorSurface.TryNativeDeadwoodRootFit(tip,ring,ground,out _))continue;
                                rootY=marker.transform.position.y;proof=new JObject{["nativeRootFit"]=true,["rootTip"]=new JArray(tip.x,tip.y,tip.z),["ringPoints"]=ring.Length};
                            }
                            else
                            {
                                var feet=footer.Select(v=>new Vector3(at.x+v.x-original.x,v.y-original.y,at.y+v.z-original.z)).ToArray();float required=float.NegativeInfinity;bool supported=true;
                                foreach(var f in feet){if(!ground.TryHeight(f.x,f.z,out float h)){supported=false;break;}required=Mathf.Max(required,h-f.y);}
                                if(!supported)continue;rootY=required+.005f;
                                foreach(var f in feet){ground.TryHeight(f.x,f.z,out float h);maxGap=Mathf.Max(maxGap,rootY+f.y-h);}
                                if(maxGap>.02f)continue;marker.transform.position=new Vector3(at.x,rootY,at.y);proof=new JObject{["nativeFooterPoints"]=feet.Length,["maximumFootGap"]=maxGap,["maximumAllowedFootGap"]=.02f};
                            }
                            float offset=marker.ServerArchetypeId=="deadwood"?nominal:RoaSectorSurface.Height(p,RoaSectorSurface.ReliefFor(p,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey)),at.x,at.y,true);
                            proof["zoneId"]=p.zoneId;proof["id"]=id;proof["x"]=at.x;proof["y"]=rootY;proof["z"]=at.y;proof["sourceY"]=rootY-offset;proof["radius"]=radius;proof["tried"]=tried;proof["sceneDependencyHash"]=before;proof["profileSHA256"]=request["profileSHA256"];proof["definitionSHA256"]=request["definitionSHA256"];proof["scalePreserved"]=marker.transform.localScale==scale;proof["rotationPreserved"]=marker.transform.rotation==rotation;
                            var approach=Approach(p,marker.transform.position,ground);if(approach==null)continue;proof["approach"]=approach;chosen.Add((at,radius));accepted=true;break;
                        }
                        marker.transform.SetPositionAndRotation(original,rotation);Need(accepted,"No native-supported soil site "+id+" after "+tried+" candidates");output.Add(proof);
                    }
                    Need(before==AssetDatabase.GetAssetDependencyHash(scenePath).ToString(),"Planning changed saved scene");
                }
                File.WriteAllText(Work+"/native-plan.json",new JObject{["sourceHash"]=input["sourceHash"],["accepted"]=true,["rows"]=output}.ToString(Formatting.Indented));Debug.Log("[RESOURCE GROUND PLAN] PASS "+output.Count+" actual native roots");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
