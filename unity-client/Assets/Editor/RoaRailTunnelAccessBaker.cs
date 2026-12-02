#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public sealed class RoaRailTunnelContactRecorder : MonoBehaviour
    {
        public readonly List<JObject> Contacts=new List<JObject>();
        public readonly HashSet<Collider> Colliders=new HashSet<Collider>();
        void OnControllerColliderHit(ControllerColliderHit hit)
        {
            Colliders.Add(hit.collider);
            string path=hit.collider.name;for(var p=hit.collider.transform.parent;p!=null;p=p.parent)path=p.name+"/"+path;
            Contacts.Add(new JObject{["collider"]=path,["instanceId"]=hit.collider.GetEntityId().ToString(),["type"]=hit.collider.GetType().Name,["mesh"]=(hit.collider as MeshCollider)?.sharedMesh?.name,["point"]=new JArray(hit.point.x,hit.point.y,hit.point.z),["normal"]=new JArray(hit.normal.x,hit.normal.y,hit.normal.z),["moveDirection"]=new JArray(hit.moveDirection.x,hit.moveDirection.y,hit.moveDirection.z),["moveLength"]=hit.moveLength});
            if(Contacts.Count>256)Contacts.RemoveAt(0);
        }
    }
    /// <summary>Bounded freight-root authoring and actual native tunnel clearance tests.</summary>
    public static class RoaRailTunnelAccessBaker
    {
        const string Output="D:/FOnline-work-runtime/rail-tunnel-access";
        const string Folder="Assets/Art/Kromka/RailTunnelAccess";
        const string RootName="FreightEngineering_AUTHORED";
        static readonly string[] GateNames={"FreightLockedServiceGates","FreightServiceWarningPlates","FreightServiceWarningStripes"};
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static Dictionary<string,RoaSectorSurface.Profile> BeforeProfiles;
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("Rail tunnel: "+message);}
        static string Hash(byte[] bytes){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static JArray V(Vector3 p)=>new JArray(p.x,p.y,p.z);
        static string Key(Transform t,Transform root)=>t==root?".":Key(t.parent,root)+"/"+t.name+"#"+t.GetSiblingIndex();
        static string MeshHash(Mesh mesh)
        {
            if(mesh==null)return "null";
            using(var bytes=new MemoryStream())using(var writer=new BinaryWriter(bytes))using(var data=Mesh.AcquireReadOnlyMeshData(mesh))
            {
                writer.Write(mesh.vertexCount);writer.Write(mesh.subMeshCount);writer.Write(mesh.vertexBufferCount);
                for(int s=0;s<mesh.vertexBufferCount;s++){var stream=data[0].GetVertexData<byte>(s);writer.Write(stream.Length);for(int i=0;i<stream.Length;i++)writer.Write(stream[i]);}
                var ids=data[0].GetIndexData<byte>();writer.Write(ids.Length);for(int i=0;i<ids.Length;i++)writer.Write(ids[i]);
                for(int s=0;s<mesh.subMeshCount;s++){var sub=data[0].GetSubMesh(s);writer.Write(sub.indexStart);writer.Write(sub.indexCount);writer.Write(sub.baseVertex);writer.Write((int)sub.topology);}
                return Hash(bytes.ToArray());
            }
        }
        static JObject OutsideState(RoaUnityLocationScene location,Transform freight,bool allowGroundTopology)
        {
            var rows=new JArray();var ground=location.GroundRenderer.transform;MeshCollider changedCollider=allowGroundTopology?GroundCollider(location.GroundRenderer):null;
            foreach(var t in location.GetComponentsInChildren<Transform>(true))
            {
                if(t==freight||t.IsChildOf(freight))continue;
                // Sibling indices after the changed root are not physical placement.
                var row=new JObject{["path"]=Key(t,location.transform),["position"]=V(t.localPosition),["rotation"]=new JArray(t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w),["scale"]=V(t.localScale),["active"]=t.gameObject.activeSelf};
                var filter=t.GetComponent<MeshFilter>();if(filter!=null&&!(allowGroundTopology&&t==ground))row["mesh"]=MeshHash(filter.sharedMesh);
                var renderer=t.GetComponent<Renderer>();if(renderer!=null)row["materials"]=new JArray(renderer.sharedMaterials.Select(m=>m==null?"null":AssetDatabase.GetAssetPath(m)+"/"+m.name));
                var colliders=new JArray();foreach(var c in t.GetComponents<Collider>())
                {
                    var r=new JObject{["type"]=c.GetType().FullName,["enabled"]=c.enabled,["trigger"]=c.isTrigger};
                    if(c is MeshCollider mc&&mc!=changedCollider)r["mesh"]=MeshHash(mc.sharedMesh);
                    if(c is BoxCollider b){r["center"]=V(b.center);r["size"]=V(b.size);}
                    if(c is SphereCollider s){r["center"]=V(s.center);r["radius"]=s.radius;}
                    if(c is CapsuleCollider cap){r["center"]=V(cap.center);r["height"]=cap.height;r["radius"]=cap.radius;r["direction"]=cap.direction;}
                    colliders.Add(r);
                }
                row["colliders"]=colliders;rows.Add(row);
            }
            return new JObject{["items"]=rows};
        }
        static MeshCollider GroundCollider(Renderer ground)
        {
            var mesh=ground.GetComponent<MeshFilter>().sharedMesh;var surface=ground.GetComponent<RoaSectorSurface>();
            MeshCollider selected;
            if(surface!=null)
            {
                selected=(MeshCollider)typeof(RoaSectorSurface).GetField("_surfaceCollider",Private).GetValue(surface);
                Need(selected!=null&&selected.gameObject==ground.gameObject&&selected.enabled&&!selected.isTrigger&&!selected.convex,"serialized native surface collider is absent or invalid");
            }
            else
            {
                var matches=ground.GetComponents<MeshCollider>().Where(c=>c.enabled&&!c.isTrigger&&!c.convex&&c.sharedMesh==mesh).ToArray();Need(matches.Length==1,"actual native ground render/collider pair is ambiguous");selected=matches[0];
            }
            var physical=selected.sharedMesh;Need(mesh!=null&&physical!=null,"actual native ground mesh absent");
            // Joining lighting normals creates a renderer-owned mesh copy.
            // Physical vertices and every submesh index must still match exactly.
            if(mesh!=physical)
            {
                var visibleVertices=mesh.vertices;var physicalVertices=physical.vertices;
                Need(visibleVertices.Length==physicalVertices.Length&&visibleVertices.Zip(physicalVertices,(a,b)=>Exact(a,b)).All(equal=>equal)&&mesh.subMeshCount==physical.subMeshCount,"native saved render/collider vertex geometry differs");
                for(int i=0;i<mesh.subMeshCount;i++)Need(mesh.GetTopology(i)==physical.GetTopology(i)&&mesh.GetIndices(i).SequenceEqual(physical.GetIndices(i)),"native saved render/collider topology differs");
            }
            return selected;
        }
        static bool Same(JToken a,JObject b)=>JToken.DeepEquals(a,JObject.Parse(b.ToString()));
        static void Bind(RoaUnityLocationScene location,string id)
        {
            var surface=location.GroundRenderer.GetComponent<RoaSectorSurface>();if(surface==null)return;
            var bind=typeof(RoaSectorSurface).GetMethod("Bind",Private);Need(bind!=null,"native surface Bind absent");bind.Invoke(surface,new object[]{id});
        }
        static JObject Plan()
        {
            var plan=JObject.Parse(File.ReadAllText(Output+"/native-plan.json"));Need(plan.Value<string>("schema")=="roa.railTunnelNativePlan.v1","explicit native plan required");
            Need(plan["zones"] is JArray zones&&zones.Count>0,"native plan has no affected scenes");return plan;
        }

        public static void ExportCandidate()=>CandidateProof(true);
        public static void ProofCandidateOnly()=>CandidateProof(false);
        public static void FreshExportCurrentOnly()=>FreshNativeExport(false);
        public static void ExportReleaseGroundSeams()=>FreshNativeExport(true);

        public static void ExportScopedReleaseGround()
        {
            string input=Environment.GetEnvironmentVariable("ROA_GROUND_LATTICE_INPUT");
            Need(!string.IsNullOrEmpty(input),"scoped ground export requires a prepared request");
            var metadata=RoaSectorGroundLatticeExport.ReadMetadata(input);
            LoadFilteredProfiles(input,((JArray)metadata["zoneIds"]).Values<string>().ToArray());
            RoaSectorGroundLatticeExport.Export();
        }

        static void FreshNativeExport(bool compareSavedOwners)
        {
            if(!compareSavedOwners)Directory.CreateDirectory(Output);
            string input=Environment.GetEnvironmentVariable("ROA_GROUND_LATTICE_INPUT"),output=Environment.GetEnvironmentVariable("ROA_GROUND_LATTICE_OUT");
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"exit Play before current native export");
                Need(!string.IsNullOrEmpty(input)&&!string.IsNullOrEmpty(output),"current native export request and destination required");
                string requestSha=RoaSectorGroundLatticeExport.Digest(input);
                var metadata=RoaSectorGroundLatticeExport.ReadMetadata(input);
                var ids=((JArray)metadata["zoneIds"]).Values<string>().ToArray();LoadFilteredProfiles(input,ids);
                RoaSectorGroundLatticeExport.Export();
                var result=JObject.Parse(File.ReadAllText(output));foreach(string key in new[]{"inputSha256","geometryHash","codeHash"})Need(result.Value<string>(key)==metadata.Value<string>(key),"current native export provenance differs "+key);
                Need(((JArray)result["zones"]).OfType<JObject>().Select(row=>row.Value<string>("zoneId")).SequenceEqual(ids),"current native export selection differs");bool actualGolden=false;
                var savedOwners=new JArray();
                foreach(string id in ids)
                {
                    var p=RoaSectorSurface.AllProfiles.Single(profile=>profile.zoneId==id);
                    if(!p.legacyDam&&!compareSavedOwners)continue;
                    string path=KromkaLocationSceneCatalog.ScenePath(p.locationId),sha=RoaSectorGroundLatticeExport.Digest(path);
                    EditorSceneManager.OpenScene(path);
                    var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==p.locationId,"current native scene identity differs "+id);
                    if(!p.legacyDam)
                    {
                        savedOwners.Add(CompareSavedGround(location,p,path,sha));
                        Need(RoaSectorGroundLatticeExport.Digest(path)==sha,"current native export modified source scene "+id);
                        continue;
                    }
                    var meshes=GoldenProducer(location,p);
                    try
                    {
                        var evidence=new JObject();CanonicalGoldenExport(location,p,result,evidence,path,meshes[0]);int index=0;var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                        foreach(var v in meshes[0].vertices)
                        {
                            Vector3 native=location.GroundRenderer.transform.TransformPoint(v),imported=RoaSectorSurface.GridVertex(p,relief,index%(p.groundLattice.segments+1),index/(p.groundLattice.segments+1),p.groundLattice.segments);
                            for(int c=0;c<3;c++)Need(BitConverter.SingleToInt32Bits(native[c])==BitConverter.SingleToInt32Bits(imported[c]),"fresh Golden import differs at "+index);index++;
                        }
                        actualGolden=true;
                    }
                    finally{foreach(var mesh in meshes)Object.DestroyImmediate(mesh);}
                    Need(RoaSectorGroundLatticeExport.Digest(path)==sha,"current native export modified Golden raw scene");
                }
                Need(actualGolden,"current actual Golden producer was not exercised");File.WriteAllText(output,result.ToString(Newtonsoft.Json.Formatting.None));
                Need(RoaSectorGroundLatticeExport.Digest(input)==requestSha,"current native request changed after reading profiles");
                var proof=new JObject{["status"]="PASS",["inputSha256"]=metadata["inputSha256"],["geometryHash"]=metadata["geometryHash"],["codeHash"]=metadata["codeHash"],["requestSHA256"]=requestSha,["exportSHA256"]=RoaSectorGroundLatticeExport.Digest(output),["goldenActualLegacyProducerCanonicalExport"]=actualGolden,["zoneIds"]=new JArray(ids)};
                if(compareSavedOwners)
                {
                    proof["savedOwners"]=savedOwners;
                    proof["proofProducerSHA256"]=RoaSectorGroundLatticeExport.Digest("Assets/Editor/RoaRailTunnelAccessBaker.cs");
                }
                File.WriteAllText(compareSavedOwners?output+".proof.json":Output+"/mouth-native-export-proof.json",proof.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){if(!compareSavedOwners)File.WriteAllText(Output+"/mouth-native-export-error.txt",error.ToString());Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        static JObject CompareSavedGround(RoaUnityLocationScene location,RoaSectorSurface.Profile profile,string scenePath,string sceneSha)
        {
            var report=new JObject{["zoneId"]=profile.zoneId,["locationId"]=profile.locationId,["scenePath"]=scenePath,["sceneSHA256"]=sceneSha,["matches"]=false};
            var temporary=new GameObject("Temporary saved ground comparison");
            try
            {
                var collider=GroundCollider(location.GroundRenderer);
                var saved=collider.sharedMesh;
                var component=temporary.AddComponent<RoaSectorSurface>();
                var build=typeof(RoaSectorSurface).GetMethod("BuildGround",Private);Need(build!=null,"native ground builder absent");
                var frame=collider.transform;
                var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                var candidate=(Mesh)build.Invoke(component,new object[]{frame,profile,relief,RoaSectorRailInfrastructure.TerrainSegments(profile)});
                string assetPath=AssetDatabase.GetAssetPath(saved);
                Need(assetPath.StartsWith("Assets/",StringComparison.Ordinal),"saved collider is missing an authored mesh asset");
                report["savedAssetPath"]=assetPath;
                report["savedAssetSHA256"]=RoaSectorGroundLatticeExport.Digest(assetPath);
                report["savedMeshSHA256"]=MeshHash(saved);
                report["savedVertexCount"]=saved.vertexCount;
                report["candidateVertexCount"]=candidate.vertexCount;
                bool topology=saved.subMeshCount==candidate.subMeshCount;
                for(int i=0;topology&&i<saved.subMeshCount;i++)
                    topology=saved.GetTopology(i)==candidate.GetTopology(i)&&saved.GetIndices(i).SequenceEqual(candidate.GetIndices(i));
                report["sameIndexTopology"]=topology;
                var expected=saved.vertices;var actual=candidate.vertices;
                if(expected.Length!=actual.Length)return report;
                int exact=0;
                float maximum=0;
                for(int i=0;i<expected.Length;i++)
                {
                    Vector3 a=frame.TransformPoint(expected[i]),b=frame.TransformPoint(actual[i]);
                    if(Exact(a,b))exact++;
                    maximum=Mathf.Max(maximum,Mathf.Abs(a.x-b.x),Mathf.Abs(a.y-b.y),Mathf.Abs(a.z-b.z));
                }
                report["exactWorldVertices"]=exact;
                report["maximumWorldComponentDeltaMetres"]=maximum;
                // Allow only Float32 scene-transform roundoff at 320 m scale.
                report["matches"]=topology&&maximum<=.00002f;
                return report;
            }
            finally{Object.DestroyImmediate(temporary);}
        }
        public static void RepairPortalApproachesOnly()
        {
            Directory.CreateDirectory(Output);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"exit Play before portal approach repair");for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"save user scene first");
                RoaSectorSurface.ReloadAuthoredCatalog();var rows=new JArray();
                foreach(string id in new[]{"z_05_10","z_09_10","z_10_10","z_14_10"})
                {
                    string path=KromkaLocationSceneCatalog.ScenePath(id),beforeSHA=Hash(File.ReadAllBytes(path));var scene=EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==id,"mouth repair identity differs");var p=RoaSectorSurface.Find(id);
                    if(p.legacyDam){rows.Add(new JObject{["zoneId"]=id,["sceneSHA256"]=beforeSHA,["rawGoldenUnchanged"]=true,["runtimeGeneratedPending"]=true});continue;}
                    Directory.CreateDirectory(Output+"/mouth-before");string backup=Output+"/mouth-before/"+id+".unity";if(!File.Exists(backup))File.Copy(path,backup);
                    var freight=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name==RootName);var before=JObject.Parse(OutsideState(location,freight,true).ToString());File.WriteAllText(Output+"/mouth-before/"+id+"-outside-before.json",before.ToString());var renderer=location.GroundRenderer;var old=Object.Instantiate(renderer.GetComponent<MeshFilter>().sharedMesh);var collider=GroundCollider(renderer);GameObject owner=null;
                    foreach(var portal in Portals(p))CapturePortal(portal,"mouth-before-");
                    try
                    {
                        owner=new GameObject("Current accepted full native source replay");var component=owner.AddComponent<RoaSectorSurface>();var method=typeof(RoaSectorSurface).GetMethod("BuildGround",Private);
                        Mesh full=(Mesh)method.Invoke(component,new object[]{renderer.transform,p,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),RoaSectorRailInfrastructure.TerrainSegments(p)});
                        var fullV=full.vertices;var fullUv=full.uv;var oldV=old.vertices;var oldUv=old.uv;Need(oldV.Length>=fullV.Length,"accepted native source prefix absent");
                        for(int i=0;i<fullV.Length;i++)Need(Exact(fullV[i],oldV[i])&&fullUv[i].x.Equals(oldUv[i].x)&&fullUv[i].y.Equals(oldUv[i].y),"current native source changed before mouth postclip "+id+" / "+i);
                        Mesh visible=RoaSectorRailInfrastructure.VisibleTerrain(full,p,renderer.transform);Need(visible!=full,"mouth clip absent");
                        var originalCore=OriginalMouthCore(renderer,id,out JObject coreSource);var guard=MouthOutsideTriangles(old,originalCore,visible,p,renderer.transform,fullV.Length);guard["immutablePreApronSource"]=coreSource;string asset=Folder+"/"+id+"-mouth-visible-ground.asset";var saved=AssetDatabase.LoadAssetAtPath<Mesh>(asset);
                        if(saved==null){saved=Object.Instantiate(visible);AssetDatabase.CreateAsset(saved,asset);}else{EditorUtility.CopySerialized(visible,saved);EditorUtility.SetDirty(saved);}Object.DestroyImmediate(visible);
                        renderer.GetComponent<MeshFilter>().sharedMesh=saved;collider.sharedMesh=saved;
                        var parent=freight.parent;int sibling=freight.GetSiblingIndex();Vector3 position=freight.localPosition,scale=freight.localScale;Quaternion rotation=freight.localRotation;Object.DestroyImmediate(freight.gameObject);
                        RoaSectorRailInfrastructure.Build(parent,p,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),full,renderer.transform);freight=parent.GetComponentsInChildren<Transform>(true).Single(t=>t.parent==parent&&t.name==RootName);freight.localPosition=position;freight.localRotation=rotation;freight.localScale=scale;freight.SetSiblingIndex(sibling);Persist(freight,id);
                        AssertMouthOutside(before,OutsideState(location,freight,true),id,"before-save");AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"mouth scene save failed "+id);
                        EditorSceneManager.OpenScene(path);location=Object.FindAnyObjectByType<RoaUnityLocationScene>();freight=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name==RootName);AssertMouthOutside(before,OutsideState(location,freight,true),id,"after-reload");GroundCollider(location.GroundRenderer);
                        Need(MeshHash(saved)==MeshHash(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh),"mouth saved render mesh differs after reload");
                        foreach(var portal in Portals(p))CapturePortal(portal,"mouth-after-");rows.Add(new JObject{["zoneId"]=id,["sceneSHA256"]=Hash(File.ReadAllBytes(path)),["rawGoldenUnchanged"]=false,["revision"]=RoaRailTunnelMouthAccess.Revision,["nativeFullPrefixExact"]=true,["outsideUnchanged"]=true,["groundRenderColliderSameMesh"]=true,["outsideTriangles"]=guard,["runtimeValidationPending"]=true});
                    }
                    finally{Object.DestroyImmediate(old);if(owner!=null)Object.DestroyImmediate(owner);}
                    File.WriteAllText(Output+"/mouth-saved-progress.json",rows.ToString());
                }
                File.WriteAllText(Output+"/mouth-saved.json",new JObject{["status"]="PASS",["revision"]=RoaRailTunnelMouthAccess.Revision,["zones"]=rows}.ToString());if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Output+"/mouth-saved-error.txt",error.ToString());Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static void AssertMouthOutside(JObject before,JObject after,string id,string phase)
        {
            after=JObject.Parse(after.ToString());File.WriteAllText(Output+"/mouth-before/"+id+"-outside-"+phase+".json",after.ToString());
            if(JToken.DeepEquals(before,after))return;
            var differences=new JArray();
            void Visit(JToken a,JToken b,string path)
            {
                if(differences.Count>=2||JToken.DeepEquals(a,b))return;
                if(a is JObject ao&&b is JObject bo)
                {
                    foreach(string key in ao.Properties().Select(p=>p.Name).Union(bo.Properties().Select(p=>p.Name),StringComparer.Ordinal))Visit(ao[key],bo[key],path+"."+key);return;
                }
                if(a is JArray aa&&b is JArray ba&&aa.Count==ba.Count){for(int i=0;i<aa.Count;i++)Visit(aa[i],ba[i],path+"["+i+"]");return;}
                string Preview(JToken token){string value=token?.ToString(Newtonsoft.Json.Formatting.None)??"<missing>";return value.Length<=240?value:value.Substring(0,240);}
                differences.Add(new JObject{["path"]=path,["before"]=Preview(a),["after"]=Preview(b)});
            }
            Visit(before,after,"$");File.WriteAllText(Output+"/mouth-before/"+id+"-outside-"+phase+"-differences.json",differences.ToString());
            Need(false,"mouth repair changed unrelated native state "+id+" "+phase+": "+differences.ToString(Newtonsoft.Json.Formatting.None));
        }
        static Mesh OriginalMouthCore(Renderer ground,string id,out JObject source)
        {
            string backup=Output+"/mouth-before/"+id+".unity";Need(File.Exists(backup),"immutable pre-apron native scene backup absent "+id);string yaml=File.ReadAllText(backup);
            long filterId=unchecked((long)GlobalObjectId.GetGlobalObjectIdSlow(ground.GetComponent<MeshFilter>()).targetObjectId);
            var block=System.Text.RegularExpressions.Regex.Match(yaml,@"(?ms)^--- !u!33 &"+filterId+@"\r?\n.*?(?=^--- !u!|\z)");Need(block.Success,"actual pre-apron ground MeshFilter identity absent "+id);
            var reference=System.Text.RegularExpressions.Regex.Match(block.Value,@"m_Mesh:\s*\{fileID:\s*(-?\d+),\s*guid:\s*([0-9a-f]+),");Need(reference.Success,"pre-apron native ground mesh asset reference absent "+id);
            long localId=long.Parse(reference.Groups[1].Value);string guid=reference.Groups[2].Value,path=AssetDatabase.GUIDToAssetPath(guid);Need(!string.IsNullOrEmpty(path),"pre-apron native mesh GUID no longer resolves "+id);
            var matches=AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Where(mesh=>AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh,out string actualGuid,out long actualId)&&actualGuid==guid&&actualId==localId).ToArray();Need(matches.Length==1,"pre-apron native mesh fileID is ambiguous "+id);
            source=new JObject{["sceneBackup"]=backup,["sceneSHA256"]=Hash(File.ReadAllBytes(backup)),["meshFilterSceneFileID"]=filterId,["meshGUID"]=guid,["meshLocalFileID"]=localId,["assetPath"]=path,["meshSHA256"]=MeshHash(matches[0])};return matches[0];
        }
        static JObject MouthOutsideTriangles(Mesh before,Mesh originalCore,Mesh after,RoaSectorSurface.Profile p,Transform frame,int rawFullCount)
        {
            var touches=RoaRailTunnelMouthAccess.TriangleTouchesApproach(p);var oldV=before.vertices;var oldUv=before.uv;var newV=after.vertices;var newUv=after.uv;Need(oldV.Length>=rawFullCount&&newV.Length>=rawFullCount,"mouth postclip lost actual full native prefix vertices");
            for(int i=0;i<rawFullCount;i++)Need(Exact(oldV[i],newV[i])&&oldUv[i].x.Equals(newUv[i].x)&&oldUv[i].y.Equals(newUv[i].y),"mouth postclip changed raw full source prefix "+i);
            string Vertex(Vector3 v,Vector2 uv)=>BitConverter.SingleToInt32Bits(v.x)+"/"+BitConverter.SingleToInt32Bits(v.y)+"/"+BitConverter.SingleToInt32Bits(v.z)+"/"+BitConverter.SingleToInt32Bits(uv.x)+"/"+BitConverter.SingleToInt32Bits(uv.y);
            string Triangle(Vector3[] v,Vector2[] uv,int[] ix,int at)=>Vertex(v[ix[at]],uv[ix[at]])+";"+Vertex(v[ix[at+1]],uv[ix[at+1]])+";"+Vertex(v[ix[at+2]],uv[ix[at+2]]);
            var available=new Dictionary<string,int>(StringComparer.Ordinal);var indices=after.triangles;for(int i=0;i<indices.Length;i+=3){string key=Triangle(newV,newUv,indices,i);available[key]=available.TryGetValue(key,out int n)?n+1:1;}
            var diagnosticAvailable=new Dictionary<string,int>(available,StringComparer.Ordinal);var diagnosticPlanes=MouthDiagnosticPlanes(p);indices=before.triangles;bool previousBoundaryRetessellated=false;
            for(int i=0;i<indices.Length;i+=3)
            {
                if(touches(frame.TransformPoint(oldV[indices[i]]),frame.TransformPoint(oldV[indices[i+1]]),frame.TransformPoint(oldV[indices[i+2]])))continue;
                string key=Triangle(oldV,oldUv,indices,i);if(diagnosticAvailable.TryGetValue(key,out int n)&&n>0){diagnosticAvailable[key]=n-1;continue;}
                DumpMissingTriangle(before,after,p,frame,oldV,oldUv,indices,i,diagnosticPlanes,"previous-apron");previousBoundaryRetessellated=true;break;
            }
            oldV=originalCore.vertices;oldUv=originalCore.uv;Need(oldV.Length>=rawFullCount,"immutable pre-apron full native prefix absent");
            for(int i=0;i<rawFullCount;i++)Need(Exact(oldV[i],newV[i])&&oldUv[i].x.Equals(newUv[i].x)&&oldUv[i].y.Equals(newUv[i].y),"immutable pre-apron raw full source prefix changed "+i);
            var quantizedFaces=RoaRailTunnelMouthAccess.QuantizationHeightfieldFaces(p);var removedQuantizationFaces=new JArray();int unchanged=0,affected=0;indices=originalCore.triangles;for(int i=0;i<indices.Length;i+=3)
            {
                var a=frame.TransformPoint(oldV[indices[i]]);var b=frame.TransformPoint(oldV[indices[i+1]]);var c=frame.TransformPoint(oldV[indices[i+2]]);
                if(quantizedFaces(a,b,c,oldUv[indices[i]],oldUv[indices[i+1]],oldUv[indices[i+2]]))
                {
                    string removedKey=Triangle(oldV,oldUv,indices,i);Need(!available.TryGetValue(removedKey,out int remaining)||remaining==0,"duplicate-UV zero-normal heightfield face survived cleanup");
                    removedQuantizationFaces.Add(new JObject{["nativeCoreTriangleIndex"]=i/3,["nativeCoreIndices"]=new JArray(indices[i],indices[i+1],indices[i+2]),["nativeWorldXYZ"]=new JArray(V(a),V(b),V(c)),["nativeUV"]=new JArray(new JArray(oldUv[indices[i]].x,oldUv[indices[i]].y),new JArray(oldUv[indices[i+1]].x,oldUv[indices[i+1]].y),new JArray(oldUv[indices[i+2]].x,oldUv[indices[i+2]].y)),["exactDuplicateUV"]=true,["unityNormalizedFaceNormalZero"]=true,["nativeCrossMagnitude"]=Vector3.Cross(b-a,c-a).magnitude,["membershipA"]=MouthDiagnosticPoint(diagnosticPlanes,a),["membershipB"]=MouthDiagnosticPoint(diagnosticPlanes,b),["membershipC"]=MouthDiagnosticPoint(diagnosticPlanes,c),["reason"]="quantization-degenerate native heightfield face near portal"});continue;
                }
                if(touches(frame.TransformPoint(oldV[indices[i]]),frame.TransformPoint(oldV[indices[i+1]]),frame.TransformPoint(oldV[indices[i+2]]))){affected++;continue;}
                string key=Triangle(oldV,oldUv,indices,i);if(!available.TryGetValue(key,out int n)||n<=0){DumpMissingTriangle(originalCore,after,p,frame,oldV,oldUv,indices,i,diagnosticPlanes,"immutable-native-core");Need(false,"immutable native-core triangle outside twelve-metre approach changed");}available[key]=n-1;unchanged++;
            }
            return new JObject{["outsideTrianglesExact"]=unchanged,["outsideReference"]="immutable pre-apron native source mesh",["previousApronBoundaryRetessellated"]=previousBoundaryRetessellated,["insideCorridorSourceTriangles"]=affected,["removedNativeQuantizationFaces"]=removedQuantizationFaces,["rawFullSourcePrefixVerticesExact"]=rawFullCount,["corridorLength"]=RoaRailTunnelMouthAccess.Length};
        }
        static void DumpMissingTriangle(Mesh before,Mesh after,RoaSectorSurface.Profile p,Transform frame,Vector3[] vertices,Vector2[] uv,int[] indices,int at,List<MouthProbePlane[]> planes,string reference)
        {
            var a=frame.TransformPoint(vertices[indices[at]]);var b=frame.TransformPoint(vertices[indices[at+1]]);var c=frame.TransformPoint(vertices[indices[at+2]]);var cross=Vector3.Cross(b-a,c-a);
            File.WriteAllText(Output+"/mouth-missing-"+p.locationId+"-"+reference+".json",new JObject{["reference"]=reference,["triangleIndex"]=at/3,["indices"]=new JArray(indices[at],indices[at+1],indices[at+2]),["nativeXYZ"]=new JArray(V(a),V(b),V(c)),["nativeUV"]=new JArray(new JArray(uv[indices[at]].x,uv[indices[at]].y),new JArray(uv[indices[at+1]].x,uv[indices[at+1]].y),new JArray(uv[indices[at+2]].x,uv[indices[at+2]].y)),["crossMagnitude"]=cross.magnitude,["signedXZTwiceArea"]=((double)b.z-c.z)*((double)a.x-c.x)+((double)c.x-b.x)*((double)a.z-c.z),["membershipA"]=MouthDiagnosticPoint(planes,a),["membershipB"]=MouthDiagnosticPoint(planes,b),["membershipC"]=MouthDiagnosticPoint(planes,c),["membershipCentroid"]=MouthDiagnosticPoint(planes,(a+b+c)/3),["referenceMeshSHA256"]=MeshHash(before),["candidateMeshSHA256"]=MeshHash(after)}.ToString());
        }
        static void CandidateProof(bool runExport)
        {
            Directory.CreateDirectory(Output);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"exit Play before native lattice proof");
                string input=Environment.GetEnvironmentVariable("ROA_GROUND_LATTICE_INPUT");Need(!string.IsNullOrEmpty(input),"candidate request absent");
                var metadata=new JObject();using(var stream=File.OpenText(input))using(var reader=new Newtonsoft.Json.JsonTextReader(stream))
                {
                    Need(reader.Read()&&reader.TokenType==Newtonsoft.Json.JsonToken.StartObject,"candidate request object absent");
                    while(reader.Read()&&reader.TokenType!=Newtonsoft.Json.JsonToken.EndObject)
                    {
                        Need(reader.TokenType==Newtonsoft.Json.JsonToken.PropertyName,"malformed native request");string name=(string)reader.Value;Need(reader.Read(),"truncated native request");
                        if(name=="inputSha256"||name=="geometryHash"||name=="codeHash"||name=="zoneIds"||name=="zones")metadata[name]=JToken.ReadFrom(reader);else reader.Skip();
                    }
                }
                var plan=Plan();LoadFilteredProfiles(input,((JArray)plan["initialZoneIds"]).Values<string>().ToArray());BeforeProfiles=null;
                if(runExport)
                {
                    var export=typeof(RoaSectorGroundLatticeExport).GetMethod("Export",BindingFlags.NonPublic|BindingFlags.Static);Need(export!=null,"real native ground exporter absent");
                    // Public Run exits the batch editor; invoke its exact export
                    // producer so the same process can examine the imported bits.
                    export.Invoke(null,null);
                }
                string exportPath=Environment.GetEnvironmentVariable("ROA_GROUND_LATTICE_OUT");var nativeExport=JObject.Parse(File.ReadAllText(exportPath));
                foreach(string key in new[]{"inputSha256","geometryHash","codeHash"})Need(nativeExport.Value<string>(key)==metadata.Value<string>(key),"existing native export provenance differs: "+key);
                var exportRows=((JArray)nativeExport["zones"]).OfType<JObject>().ToArray();Need(exportRows.Select(r=>r.Value<string>("zoneId")).SequenceEqual(((JArray)metadata["zoneIds"]).Values<string>()),"existing native export selection/order differs");
                foreach(var row in exportRows)
                {
                    string id=row.Value<string>("zoneId");var p=RoaSectorSurface.Find(id);var expected=((JArray)metadata["zones"]).OfType<JObject>().Single(z=>z.Value<string>("zoneId")==id);int segments=row.Value<int>("segments");
                    Need(segments==expected.Value<int>("segments")&&row.Value<string>("profileGeometryHash")==expected.Value<string>("profileGeometryHash"),"existing native export profile metadata differs "+id);
                    var bits=row["vertexBits"].Values<long>().ToArray();Need(bits.Length==3*(segments+1)*(segments+1),"native exported point inventory differs "+id);
                    var cache=new RoaSectorSurface.GroundLattice{schema="roa.groundLattice.v1",zoneId=id,segments=segments,profileGeometryHash=row.Value<string>("profileGeometryHash"),geometryHash=metadata.Value<string>("geometryHash"),codeHash=metadata.Value<string>("codeHash"),vertexBits=bits};
                    p.groundLattice=JsonUtility.FromJson<RoaSectorSurface.GroundLattice>(JsonUtility.ToJson(cache));p.hasGroundLattice=true;
                }
                var results=new JArray();
                Need(plan["initialZoneIds"] is JArray initial&&initial.Count>0,"initial native proof scene inventory absent");
                foreach(string id in ((JArray)plan["initialZoneIds"]).Values<string>())
                {
                    var action=((JArray)plan["zones"]).OfType<JObject>().Single(z=>z.Value<string>("zoneId")==id);string path=KromkaLocationSceneCatalog.ScenePath(id);string beforeHash=Hash(File.ReadAllBytes(path));
                    EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==id,"native proof scene identity differs");var p=RoaSectorSurface.Find(id);
                    var row=new JObject{["zoneId"]=id};GameObject owner=null;Mesh full=null;Mesh[] golden=null;
                    try{if(p.legacyDam){golden=GoldenProducerPair(location,p);CanonicalGoldenExport(location,p,nativeExport,row,path,golden[2]);}full=FullGround(location,p,action,row,out owner,golden);}
                    finally{if(golden!=null)foreach(var mesh in golden)if(mesh!=null)Object.DestroyImmediate(mesh);if(owner!=null)Object.DestroyImmediate(owner);}
                    Need(beforeHash==Hash(File.ReadAllBytes(path)),"candidate export modified saved scene "+id);row["savedPrefixMatches"]=true;row["outsideInfluenceUnchanged"]=true;row["savedSceneUnmodified"]=true;row["bindings"]=new JObject{["sceneSHA256"]=beforeHash,["beforeProfileSHA256"]=Hash(File.ReadAllBytes(Output+"/before-profiles/"+id+".json"))};results.Add(row);
                    File.WriteAllText(Output+"/candidate-proof-progress.json",new JObject{["inputSha256"]=metadata["inputSha256"],["codeHash"]=metadata["codeHash"],["zones"]=results}.ToString());
                }
                File.WriteAllText(exportPath,nativeExport.ToString(Newtonsoft.Json.Formatting.None));
                var receipt=new JObject{["status"]="PASS",["inputSha256"]=metadata["inputSha256"],["codeHash"]=metadata["codeHash"],["forceNativeExportRepeated"]=runExport,["exportSHA256"]=Hash(File.ReadAllBytes(exportPath)),["zones"]=results};
                Need(results.Count==((JArray)plan["initialZoneIds"]).Count,"final proof omitted a required native scene");File.WriteAllText(Output+"/curves-native-ground-proof.json",receipt.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Output+"/candidate-proof-error.txt",error.ToString());Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        static void LoadFilteredProfiles(string input,string[] selected)
        {
            string source=File.ReadAllText(input);var headers=RoaSectorProfileSplit.Documents(source).Select(document=>JsonUtility.FromJson<RoaSectorSurface.Profile>(RoaSectorProfileSplit.Header(document).ToString(Newtonsoft.Json.Formatting.None))).ToArray();
            var targets=selected.Select(id=>headers.SingleOrDefault(p=>p.locationId==id||p.zoneId==id)).ToArray();Need(targets.All(p=>p!=null)&&targets.Distinct().Count()==selected.Length,"native proof profile headers missing or duplicated");
            var closure=new HashSet<string>(headers.Where(p=>targets.Any(t=>Mathf.Abs(t.mapMinX-p.mapMinX)<=t.mapSpan&&Mathf.Abs(t.mapMinY-p.mapMinY)<=t.mapSpan)).Select(p=>p.locationId));var profiles=new Dictionary<string,RoaSectorSurface.Profile>(StringComparer.Ordinal);
            foreach(string document in RoaSectorProfileSplit.Documents(source)){string id=RoaSectorProfileSplit.Header(document).Value<string>("locationId");if(closure.Contains(id))profiles.Add(id,RoaFiniteRoadFormation.DecodeProfile(document));}
            RoaSectorSurface.ReloadAuthoredCatalog();typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,profiles);source=null;GC.Collect();
        }
        static T BeforeEpoch<T>(Func<T> build)
        {
            if(BeforeProfiles==null)BeforeProfiles=Directory.GetFiles(Output+"/before-profiles","*.json").Select(file=>RoaFiniteRoadFormation.DecodeProfile(File.ReadAllText(file))).ToDictionary(p=>p.locationId,StringComparer.Ordinal);
            var field=typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic);var neighbours=(System.Collections.IDictionary)typeof(RoaSectorSurface).GetField("BoundaryNeighbours",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);object candidate=field.GetValue(null);
            try{field.SetValue(null,BeforeProfiles);neighbours.Clear();return build();}
            finally{field.SetValue(null,candidate);neighbours.Clear();}
        }
        static void CanonicalGoldenExport(RoaUnityLocationScene location,RoaSectorSurface.Profile p,JObject export,JObject report,string scenePath,Mesh full)
        {
            var saved=location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh;
                var row=((JArray)export["zones"]).OfType<JObject>().Single(z=>z.Value<string>("zoneId")==p.zoneId);var prior=row["vertexBits"].Values<long>().ToArray();var vertices=full.vertices;Need(prior.Length==vertices.Length*3,"golden export/native prefix inventory differs");var bits=new long[prior.Length];int mismatches=0;
                for(int i=0;i<vertices.Length;i++)
                {
                    Vector3 world=location.GroundRenderer.transform.TransformPoint(vertices[i]);for(int c=0;c<3;c++){long value=unchecked((uint)BitConverter.SingleToInt32Bits(world[c]));bits[i*3+c]=value;if(value!=prior[i*3+c])mismatches++;}
                }
                var frame=location.GroundRenderer.transform.localToWorldMatrix;
                var source=new JObject{["kind"]="actualLegacyProducerFromSavedAuthoredSource",["scenePath"]=scenePath,["sceneSHA256"]=Hash(File.ReadAllBytes(scenePath)),["savedAuthoredGroundMeshSHA256"]=MeshHash(saved),["actualFullNativeProducerMeshSHA256"]=MeshHash(full),["worldFrame"]=new JArray(Enumerable.Range(0,16).Select(i=>frame[i])),["vertices"]=vertices.Length,["analyticMismatchCount"]=mismatches};
                // Standard export metadata is untouched. Only the generated
                // golden bits are sourced from the actual authored native mesh.
                row["vertexBits"]=JArray.FromObject(bits);row["nativePrefixSource"]=source;
                var cache=JsonUtility.FromJson<RoaSectorSurface.GroundLattice>(JsonUtility.ToJson(p.groundLattice));cache.vertexBits=bits;p.groundLattice=JsonUtility.FromJson<RoaSectorSurface.GroundLattice>(JsonUtility.ToJson(cache));p.hasGroundLattice=true;
                report["goldenNativePrefixSource"]=source.DeepClone();report["actualLegacyNativeProducerCanonicalExport"]=true;
        }
        static Mesh[] GoldenProducerPair(RoaUnityLocationScene location,RoaSectorSurface.Profile p)
        {
            Mesh[] before=BeforeEpoch(()=>GoldenProducer(location,p)),after=GoldenProducer(location,p);return new[]{before[0],before[1],after[0],after[1]};
        }
        static Mesh[] GoldenProducer(RoaUnityLocationScene location,RoaSectorSurface.Profile p)
        {
            var source=location.GroundRenderer;var host=new GameObject("Temporary actual Golden geometry producer");var parent=source.transform.parent;
            host.transform.SetPositionAndRotation(parent.position,parent.rotation);host.transform.localScale=parent.lossyScale;
            try
            {
                var clone=Object.Instantiate(source.gameObject,host.transform,false);clone.transform.localPosition=source.transform.localPosition;clone.transform.localRotation=source.transform.localRotation;clone.transform.localScale=source.transform.localScale;var ground=clone.GetComponent<Renderer>();
                for(int i=0;i<16;i++)Need(ground.transform.localToWorldMatrix[i].Equals(source.transform.localToWorldMatrix[i]),"Golden source clone changed actual authored frame");
                Need(ground.GetComponent<RoaZoneReliefProjection>()==null,"Golden source is already projected; refuse double projection");
                // Exactly the geometry producer called first by
                // RoaLocalTerrain.InitializeAuthoredSurface for this location.
                RoaZoneReliefProjection.Project(ground,p.width,p.depth);var projection=ground.GetComponent<RoaZoneReliefProjection>();Need(projection!=null,"actual Golden projection producer absent");
                var full=(Mesh)typeof(RoaZoneReliefProjection).GetField("_mesh",Private).GetValue(projection);Need(full!=null,"actual Golden full native source absent");var visible=ground.GetComponent<MeshFilter>().sharedMesh;
                var physical=GroundCollider(ground).sharedMesh;Need(physical==visible,"actual Golden native visible/physical pair differs");
                return new[]{Object.Instantiate(full),Object.Instantiate(visible)};
            }
            finally{Object.DestroyImmediate(host);}
        }

        [MenuItem("Realm of Ashes/Rail/Save tunnel access changes")]
        public static void ApplySaved()
        {
            Directory.CreateDirectory(Output);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"exit Play before saved authoring");
                for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"save user scene changes first");
                var plan=Plan();RoaSectorSurface.ReloadAuthoredCatalog();var results=new JArray();
                if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","RailTunnelAccess");
                foreach(JObject action in (JArray)plan["zones"])
                {
                    string id=action.Value<string>("zoneId"),path=KromkaLocationSceneCatalog.ScenePath(id);Need(File.Exists(path),"saved scene absent "+id);
                    string backup=Output+"/before/"+id+".unity";Directory.CreateDirectory(Path.GetDirectoryName(backup));if(!File.Exists(backup))File.Copy(path,backup);
                    var scene=EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();Need(location!=null&&location.LocationId==id,"saved identity differs "+id);
                    var p=RoaSectorSurface.Find(id);Need(p!=null,"profile absent "+id);
                    if(p.legacyDam){results.Add(new JObject{["zoneId"]=id,["savedSourceSceneUnchanged"]=true,["savedSceneSHA256"]=Hash(File.ReadAllBytes(path)),["runtimeGeneratedPending"]=true,["runtimeValidationPending"]=true});continue;}
                    var freight=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name==RootName);
                    bool recut=action.Value<bool?>("recutGround")??false,rebuild=action.Value<bool?>("rebuildFreightRoot")??false;
                    Need(!recut||rebuild,"terrain cut requires a paired freight cover rebuild");
                    var before=JObject.Parse(OutsideState(location,freight,recut).ToString());File.WriteAllText(Output+"/before/"+id+"-outside.json",before.ToString());
                    var report=new JObject{["zoneId"]=id,["freightRebuilt"]=rebuild,["pairedTerrainCutChanged"]=recut};
                    if(rebuild)Rebuild(location,p,freight,action,report);else ReplaceGates(location,p,freight,report);
                    freight=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name==RootName);
                    Need(Same(before,OutsideState(location,freight,recut)),"unrelated terrain/water/placed object changed "+id);
                    Persist(freight,id);AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"scene save failed "+id);
                    EditorSceneManager.OpenScene(path);location=Object.FindAnyObjectByType<RoaUnityLocationScene>();freight=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name==RootName);
                    Need(Same(before,OutsideState(location,freight,recut)),"unrelated saved geometry differs after reload "+id);Bind(location,id);Physics.SyncTransforms();
                    report["savedReloaded"]=true;report["unrelatedGeometryAndPlacementUnchanged"]=true;
                    report["runtimeValidationPending"]=true;
                    if(Environment.GetEnvironmentVariable("ROA_RAIL_SAVED_EXTRA_PROBES")=="1")
                    {
                        var portals=Portals(p);report["portalWalks"]=new JArray(portals.Select(portal=>WalkPortal(portal)));foreach(var portal in portals)CapturePortal(portal,"saved-");report["rollingStock"]=Envelope(location,p,action);
                    }
                    results.Add(report);File.WriteAllText(Output+"/saved-progress.json",results.ToString());
                }
                File.WriteAllText(Output+"/saved.json",new JObject{["status"]="PASS",["planSHA256"]=Hash(File.ReadAllBytes(Output+"/native-plan.json")),["zones"]=results}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Output+"/saved-error.txt",error.ToString());Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        static void ReplaceGates(RoaUnityLocationScene location,RoaSectorSurface.Profile p,Transform freight,JObject report)
        {
            bool tunnels=(p.railBarriers??Array.Empty<RoaSectorSurface.RailStructure>()).Any(g=>g.kind=="tunnel");Need(tunnels,"gate-only action has no tunnel barrier "+p.locationId);
            bool mixed=p.railBarriers.Any(g=>g.kind!="tunnel");
            foreach(var name in GateNames)foreach(var t in freight.GetComponentsInChildren<Transform>(true).Where(t=>t.name==name).ToArray())Object.DestroyImmediate(t.gameObject);
            if(mixed)
            {
                var temp=new GameObject("Temporary viaduct service gates");temp.transform.SetParent(location.transform,false);var builder=temp.AddComponent<RoaSectorRailInfrastructure>();
                try
                {
                    var method=typeof(RoaSectorRailInfrastructure).GetMethod("BuildServiceGates",Private);Need(method!=null,"service gate builder absent");method.Invoke(builder,new object[]{p,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey)});
                    foreach(var child in temp.GetComponentsInChildren<Transform>(true).Where(t=>t.parent==temp.transform).ToArray())child.SetParent(freight,false);
                    Persist(freight,p.locationId); // retain copies before the temporary builder disposes its buffers
                }
                finally{Object.DestroyImmediate(temp);}
            }
            report["onlyThreeGateMeshFamiliesReplaced"]=true;report["retainedViaductRestrictions"]=mixed;
        }
        static Mesh FullGround(RoaUnityLocationScene location,RoaSectorSurface.Profile p,JObject action,JObject report,out GameObject owner,Mesh[] golden=null)
        {
            owner=new GameObject("Temporary before/after full native soil replay");var component=owner.AddComponent<RoaSectorSurface>();
            var saved=location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh;Mesh before,after;
            if(p.legacyDam)
            {
                Need(golden!=null&&golden.Length==4,"real Golden before/after producer pair required");before=golden[0];after=golden[2];saved=golden[1];
                report["fullGroundSource"]="real legacy native producer before/after from exact saved authored ground and frame";report["savedAuthoredPrimitiveNotMisrepresentedAsNativeTerrain"]=true;
                var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);Need(p.hasGroundLattice&&p.groundLattice?.vertexBits?.Length==after.vertexCount*3,"Golden actual native lattice absent");int index=0;
                foreach(var vertex in after.vertices)
                {
                    Vector3 actual=location.GroundRenderer.transform.TransformPoint(vertex);Vector3 imported=RoaSectorSurface.GridVertex(p,relief,index%(p.groundLattice.segments+1),index/(p.groundLattice.segments+1),p.groundLattice.segments);
                    for(int c=0;c<3;c++)Need(BitConverter.SingleToInt32Bits(actual[c])==BitConverter.SingleToInt32Bits(imported[c]),"golden exported lattice differs from actual saved native source at "+index+" axis "+c);index++;
                }
                report["exportedGoldenLatticeMatchesActualNativePoints"]=index;
            }
            else
            {
                string file=Output+"/before-profiles/"+p.locationId+".json";Need(File.Exists(file),"before profile is required before publishing a new lattice "+p.locationId);
                var old=RoaFiniteRoadFormation.DecodeProfile(File.ReadAllText(file));Need(old.locationId==p.locationId,"before native profile identity differs");
                var build=typeof(RoaSectorSurface).GetMethod("BuildGround",Private);Need(build!=null,"native ground builder absent");var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                before=BeforeEpoch(()=>(Mesh)build.Invoke(component,new object[]{location.GroundRenderer.transform,old,relief,RoaSectorRailInfrastructure.TerrainSegments(old)}));
                after=(Mesh)build.Invoke(component,new object[]{location.GroundRenderer.transform,p,relief,RoaSectorRailInfrastructure.TerrainSegments(p)});report["fullGroundSource"]="exact before/after native BuildGround replay";
            }
            var oldV=before.vertices;var savedV=saved.vertices;var oldUv=before.uv;var savedUv=saved.uv;
            Need(savedV.Length>=oldV.Length&&savedUv.Length>=oldUv.Length,"saved clipped terrain no longer retains full native prefix "+p.locationId);
            if(Enumerable.Range(0,oldV.Length).Any(i=>!Exact(oldV[i],savedV[i])||oldUv[i].x!=savedUv[i].x||oldUv[i].y!=savedUv[i].y))DumpPrefixDifference(location,p,action,before,after,saved);
            for(int i=0;i<oldV.Length;i++)Need(Exact(oldV[i],savedV[i])&&oldUv[i].x.Equals(savedUv[i].x)&&oldUv[i].y.Equals(savedUv[i].y),"before full native source differs from actual saved prefix at "+i+" in "+p.locationId);
            var newV=after.vertices;var newUv=after.uv;Need(newV.Length==oldV.Length&&newUv.Length==oldUv.Length,"native ground topology inventory changed "+p.locationId);
            var bounds=(action["groundInfluence"] as JArray)?.OfType<JObject>().ToArray()??Array.Empty<JObject>();int changed=0;float maximum=0;
            for(int i=0;i<newV.Length;i++)
            {
                Need(newV[i].x.Equals(oldV[i].x)&&newV[i].z.Equals(oldV[i].z)&&newUv[i].x.Equals(oldUv[i].x)&&newUv[i].y.Equals(oldUv[i].y),"native soil XZ/UV changed "+p.locationId+" / "+i);
                if(newV[i].y.Equals(oldV[i].y))continue;
                Vector3 point=location.GroundRenderer.transform.TransformPoint(newV[i]);Need(bounds.Any(b=>point.x>=b.Value<float>("minX")&&point.x<=b.Value<float>("maxX")&&point.z>=b.Value<float>("minZ")&&point.z<=b.Value<float>("maxZ")),"native soil height changed outside explicit influence "+p.locationId+" / "+point);
                maximum=Mathf.Max(maximum,Mathf.Abs(newV[i].y-oldV[i].y));changed++;
            }
            Need(before.triangles.SequenceEqual(after.triangles),"full native source connectivity changed");
            report["beforeNativePrefixVerticesAndUVVerified"]=oldV.Length;report["outsideExplicitInfluenceExactlyUnchanged"]=true;report["changedNativeSoilVertices"]=changed;report["maximumNativeSoilHeightDelta"]=maximum;return after;
        }
        static void DumpPrefixDifference(RoaUnityLocationScene location,RoaSectorSurface.Profile p,JObject action,Mesh before,Mesh candidate,Mesh saved)
        {
            var old=before.vertices;var current=saved.vertices;var next=candidate.vertices;var u=before.uv;var actualUv=saved.uv;var diffs=new JArray();float maximum=0;int side=RoaSectorRailInfrastructure.TerrainSegments(p)+1,outside=0;bool allBoundary=true;var bounds=((JArray)action["groundInfluence"]).OfType<JObject>().ToArray();
            for(int i=0;i<old.Length;i++)if(!Exact(old[i],current[i])||u[i]!=actualUv[i])
            {
                Vector3 world=location.GroundRenderer.transform.TransformPoint(current[i]);bool inBounds=bounds.Any(b=>world.x>=b.Value<float>("minX")&&world.x<=b.Value<float>("maxX")&&world.z>=b.Value<float>("minZ")&&world.z<=b.Value<float>("maxZ"));bool edge=i<side*side&&(i%side==0||i%side==side-1||i/side==0||i/side==side-1);allBoundary&=edge;if(!inBounds)outside++;maximum=Mathf.Max(maximum,Vector3.Distance(old[i],current[i]));
                diffs.Add(new JObject{["index"]=i,["gridColumn"]=i%side,["gridRow"]=i/side,["regularBoundary"]=edge,["outsideInfluence"]=!inBounds,["expectedBeforeLocal"]=V(old[i]),["actualSavedLocal"]=V(current[i]),["candidateLocal"]=i<next.Length?V(next[i]):null,["expectedUV"]=new JArray(u[i].x,u[i].y),["actualUV"]=new JArray(actualUv[i].x,actualUv[i].y)});
            }
            var frame=location.GroundRenderer.transform.localToWorldMatrix;File.WriteAllText(Output+"/"+p.locationId+"-prefix-diagnostic.json",new JObject{["zoneId"]=p.locationId,["beforeNeighbourEpoch"]="exact before-profiles dictionary",["worldFrame"]=new JArray(Enumerable.Range(0,16).Select(i=>frame[i])),["mismatchCount"]=diffs.Count,["outsideInfluenceCount"]=outside,["allMismatchesOnRegularBoundary"]=allBoundary,["maximumLocalPositionDelta"]=maximum,["differences"]=diffs}.ToString());
        }
        static bool Exact(Vector3 a,Vector3 b)=>a.x.Equals(b.x)&&a.y.Equals(b.y)&&a.z.Equals(b.z);
        static Mesh GoldenFullPrefix(Mesh saved,RoaSectorSurface.Profile p,Transform frame)
        {
            int segments=RoaSectorRailInfrastructure.TerrainSegments(p),count=(segments+1)*(segments+1);var vertices=saved.vertices;var uv=saved.uv;Need(vertices.Length>=count&&uv.Length>=count,"golden original prefix absent");
            var ids=new List<int>();var allowed=new HashSet<string>();string Tri(int a,int b,int c){var x=new[]{a,b,c};Array.Sort(x);return string.Join(",",x);}
            for(int z=0;z<segments;z++)for(int x=0;x<segments;x++)
            {
                int a=z*(segments+1)+x,b=a+1,c=a+segments+1,d=c+1;
                foreach(var triangle in new[]{new[]{a,c,b},new[]{b,c,d}}){Need(Vector3.Cross(frame.TransformPoint(vertices[triangle[1]])-frame.TransformPoint(vertices[triangle[0]]),frame.TransformPoint(vertices[triangle[2]])-frame.TransformPoint(vertices[triangle[0]])).y>0,"golden native source frame/winding differs");ids.AddRange(triangle);allowed.Add(Tri(triangle[0],triangle[1],triangle[2]));}
            }
            int verified=0;var old=saved.triangles;for(int i=0;i<old.Length;i+=3)if(old[i]<count&&old[i+1]<count&&old[i+2]<count){Need(allowed.Contains(Tri(old[i],old[i+1],old[i+2])),"golden saved native source has nonregular unclipped triangles");verified++;}
            Need(verified>100,"no actual unclipped golden source topology proof");return new Mesh{name="GoldenFullNativeSource_"+p.locationId,indexFormat=UnityEngine.Rendering.IndexFormat.UInt32,vertices=vertices.Take(count).ToArray(),uv=uv.Take(count).ToArray(),triangles=ids.ToArray()};
        }
        static void Rebuild(RoaUnityLocationScene location,RoaSectorSurface.Profile p,Transform freight,JObject action,JObject report)
        {
            GameObject owner=null;Mesh full=null;int sibling=freight.GetSiblingIndex();var parent=freight.parent;Vector3 position=freight.localPosition,scale=freight.localScale;Quaternion rotation=freight.localRotation;
            try
            {
                full=FullGround(location,p,action,report,out owner);
                // A source is reconstructed once from the native lattice. The
                // already clipped render/collision mesh is never clipped again.
                if(action.Value<bool?>("recutGround")==true)
                {
                    Mesh visible=RoaSectorRailInfrastructure.VisibleTerrain(full,p,location.GroundRenderer.transform);Need(visible!=full,"paired cut unexpectedly absent");
                    string asset=Folder+"/"+p.locationId+"-visible-ground.asset";var old=AssetDatabase.LoadAssetAtPath<Mesh>(asset);if(old==null){old=Object.Instantiate(visible);AssetDatabase.CreateAsset(old,asset);}else{EditorUtility.CopySerialized(visible,old);EditorUtility.SetDirty(old);}
                    var collider=GroundCollider(location.GroundRenderer);location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh=old;collider.sharedMesh=old;
                    report["groundRenderColliderSameMesh"]=true;report["nativeGroundXZAndOutsideInfluenceHeightUnchanged"]=true;if(visible!=full)Object.DestroyImmediate(visible);
                }
                Object.DestroyImmediate(freight.gameObject);RoaSectorRailInfrastructure.Build(parent,p,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey),full,location.GroundRenderer.transform);
                var next=parent.GetComponentsInChildren<Transform>(true).Single(t=>t.parent==parent&&t.name==RootName);next.localPosition=position;next.localRotation=rotation;next.localScale=scale;next.SetSiblingIndex(sibling);Persist(next,p.locationId);
            }
            finally{if(p.legacyDam&&full!=null)Object.DestroyImmediate(full);if(owner!=null)Object.DestroyImmediate(owner);}
        }
        static void Persist(Transform freight,string id)
        {
            string path=Folder+"/"+id+".asset";var bundle=AssetDatabase.LoadAssetAtPath<Mesh>(path);if(bundle==null){bundle=new Mesh{name="FreightTunnelAccess_"+id};AssetDatabase.CreateAsset(bundle,path);}
            var copies=new Dictionary<Object,Object>();Object Save(Object value)
            {if(value==null||AssetDatabase.Contains(value))return value;if(copies.TryGetValue(value,out Object prior))return prior;var copy=Object.Instantiate(value);copy.name=value.name;AssetDatabase.AddObjectToAsset(copy,bundle);copies.Add(value,copy);return copy;}
            foreach(var f in freight.GetComponentsInChildren<MeshFilter>(true))f.sharedMesh=(Mesh)Save(f.sharedMesh);
            foreach(var c in freight.GetComponentsInChildren<MeshCollider>(true))c.sharedMesh=(Mesh)Save(c.sharedMesh);
            foreach(var r in freight.GetComponentsInChildren<Renderer>(true))r.sharedMaterials=r.sharedMaterials.Select(m=>(Material)Save(m)).ToArray();EditorUtility.SetDirty(freight.gameObject);
        }

        sealed class Portal
        {
            public string id;public RoaSectorSurface.Profile profile;public RoaSectorSurface.RailInfrastructure route;public float station;public int into;
        }
        static List<Portal> Portals(RoaSectorSurface.Profile p)
        {
            var result=new List<Portal>();
            foreach(var gate in (p.railBarriers??Array.Empty<RoaSectorSurface.RailStructure>()).Where(g=>g.kind=="tunnel"))
            {
                var matches=new List<(RoaSectorSurface.RailInfrastructure route,int index,int into,float distance)>();
                foreach(var route in p.railInfrastructure)foreach(var span in route.spans??Array.Empty<RoaSectorSurface.RailSpan>())
                {
                    if(span.kind!="tunnel")continue;if(span.portalStart)Add(span.fromIndex,1);if(span.portalEnd)Add(span.toIndex,-1);
                    void Add(int index,int into){var point=route.points[index];matches.Add((route,index,into,Vector2.Distance(new Vector2(gate.x,gate.z),new Vector2(point.x,point.z))));}
                }
                Need(matches.Count>0,"portal has no native span "+gate.id);var match=matches.OrderBy(m=>m.distance).First();Need(match.distance<.1f,"portal and tunnel span disagree "+gate.id);
                result.Add(new Portal{id=gate.id,profile=p,route=match.route,station=match.route.points[match.index].alongMetres,into=match.into});
            }
            return result;
        }
        static Vector3 At(RoaSectorSurface.RailInfrastructure route,float along)
        {
            var points=route.points;Need(along>=points[0].alongMetres-.01f&&along<=points[points.Length-1].alongMetres+.01f,"requested rolling-stock station leaves native route "+route.id+" "+along);
            int first=0,last=points.Length-1;while(last-first>1){int middle=(first+last)/2;if(along<=points[middle].alongMetres+.001f)last=middle;else first=middle;}return Vector3.Lerp(points[first].Vector,points[last].Vector,Mathf.InverseLerp(points[first].alongMetres,points[last].alongMetres,along));
        }
        static float NativeFloor(Vector3 formation)
        {
            var hits=Physics.RaycastAll(formation+Vector3.up*1.5f,Vector3.down,3,~0,QueryTriggerInteraction.Ignore).Where(h=>h.collider.name=="FreightFormationCollider").OrderBy(h=>Mathf.Abs(h.point.y-formation.y)).ToArray();
            Need(hits.Length>0,"native formation collider absent under "+formation);Need(Mathf.Abs(hits[0].point.y-formation.y)<.12f,"native formation floor differs from route");return hits[0].point.y;
        }
        static JObject WalkPortal(Portal portal,RoaLocationLoader loader=null)
        {
            CapturePortal(portal,"diagnostic-before-");
            var path=new List<Vector3>();for(float offset=-18;offset<=18.01f;offset+=1)path.Add(At(portal.route,portal.station+portal.into*offset));
            var go=new GameObject("Actual native tunnel capsule");var contacts=go.AddComponent<RoaRailTunnelContactRecorder>();var cc=go.AddComponent<CharacterController>();cc.height=RoaGameBootstrap.PlayerHeight;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);
            float floor=NativeFloor(path[0]);go.transform.position=new Vector3(path[0].x,floor+cc.height*.5f+.05f,path[0].z);Physics.SyncTransforms();int steps=0;float maxGap=0,maxRise=0;
            try
            {
                void Walk(IEnumerable<Vector3> route)
                {
                    foreach(var target in route)
                    {
                        contacts.Contacts.Clear();contacts.Colliders.Clear();
                        int budget=Mathf.CeilToInt(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),new Vector2(target.x,target.z))/.1f)*4+30;
                        for(int i=0;i<budget;i++)
                        {
                            var delta=new Vector2(target.x-go.transform.position.x,target.z-go.transform.position.z);if(delta.magnitude<.025f)break;delta=delta.normalized*Mathf.Min(.1f,delta.magnitude);float oldY=go.transform.position.y;
                            cc.Move(new Vector3(delta.x,-.04f,delta.y));float expected=RoaSectorRailInfrastructure.FormationHeight(portal.route,go.transform.position.x,go.transform.position.z);
                            float gap=cc.bounds.min.y-NativeFloor(new Vector3(go.transform.position.x,expected,go.transform.position.z));maxGap=Mathf.Max(maxGap,Mathf.Abs(gap));maxRise=Mathf.Max(maxRise,go.transform.position.y-oldY);
                            Need(gap>-.12f&&gap<.35f,"actual capsule left bore floor or climbed roof "+portal.id+" "+go.transform.position+" gap="+gap);Need(go.transform.position.y-oldY<.45f,"capsule jumped height layers "+portal.id);steps++;
                        }
                        if(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),new Vector2(target.x,target.z))>=.04f)
                        {
                            var planes=MouthDiagnosticPlanes(portal.profile);
                            File.WriteAllText(Output+"/contacts-"+portal.id+".json",new JObject{["status"]="BLOCKED",["portalId"]=portal.id,["zoneId"]=portal.profile.locationId,["target"]=V(target),["actual"]=V(go.transform.position),["capsuleFeet"]=cc.bounds.min.y,["radius"]=cc.radius,["height"]=cc.height,["stepOffset"]=cc.stepOffset,["skinWidth"]=cc.skinWidth,["actualControllerColliderHits"]=new JArray(contacts.Contacts),["targetMouthPlanes"]=MouthDiagnosticPoint(planes,target),["actualMouthPlanes"]=MouthDiagnosticPoint(planes,go.transform.position),["actualNativeTriangles"]=new JArray(contacts.Colliders.Select(c=>NativeTriangleDiagnostic(c,target,2,planes)))}.ToString());
                            CaptureContact(portal,go.transform.position,target);CapturePortal(portal,"diagnostic-blocked-");
                            Need(false,"actual capsule blocked at tunnel portal "+portal.id+" target="+target+" actual="+go.transform.position);
                        }
                    }
                }
                Walk(path);Vector3 inside=go.transform.position;
                // Check production safe-spawn with known interior feet;
                // this is not a server logout/login check.
                var saved=JObject.Parse(new JObject{["position"]=V(inside)}.ToString());var v=(JArray)saved["position"];Vector3 restored=new Vector3(v[0].Value<float>(),v[1].Value<float>(),v[2].Value<float>());
                var player=go.AddComponent<RoaPlayerController>();player.InputEnabled=false;player.TeleportToSafeSpawn(restored);Need(Vector3.Distance(go.transform.position,inside)<.12f,"saved interior spawn moved to roof or another cell "+portal.id);
                float layer=RoaZoneReliefProjection.GroundHeightAt(inside.x,inside.z,cc.bounds.min.y);Need(Mathf.Abs(layer-cc.bounds.min.y)<.35f,"production ground selector chose roof for saved interior "+portal.id);
                Vector3 correctionTarget=At(portal.route,portal.station+portal.into*17);RoaCoords.ToServer(correctionTarget,out float serverX,out float serverZ);
                var correction=typeof(RoaPlayerController).GetMethod("ApplyAuthoritativeState",Private);Need(correction!=null,"production authoritative correction handler absent");
                correction.Invoke(player,new object[]{new JObject{["reason"]="movementCorrection",["x"]=serverX,["z"]=serverZ}});Physics.SyncTransforms();
                float correctionGap=cc.bounds.min.y-NativeFloor(correctionTarget);
                Need(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),new Vector2(correctionTarget.x,correctionTarget.z))<.04f&&correctionGap>-.12f&&correctionGap<.35f,"production underground movementCorrection left bore floor "+portal.id+" gap="+correctionGap);
                JObject cutaway=loader==null?null:Cutaway(loader,portal,player);
                Walk(path.AsEnumerable().Reverse());Need(Vector2.Distance(new Vector2(go.transform.position.x,go.transform.position.z),new Vector2(path[0].x,path[0].z))<.04f,"same capsule did not return outside "+portal.id);
                return new JObject{["portalId"]=portal.id,["zoneId"]=portal.profile.locationId,["realCharacterControllerMove"]=true,["sameControllerBothDirections"]=true,["insideMetres"]=18,["steps"]=steps,["maximumAbsoluteFloorGap"]=maxGap,["maximumUpwardStep"]=maxRise,["safeSpawnWithKnownFeetRemainsInBore"]=true,["productionMovementCorrectionPreservesBore"]=true,["movementCorrectionFloorGap"]=correctionGap,["runtimeCutaway"]=cutaway};
            }
            finally{Object.DestroyImmediate(go);}
        }

        struct Part {public string name;public Vector3 centre,half;}
        struct MouthProbePlane {public Vector3 point,normal;}
        static List<MouthProbePlane[]> MouthDiagnosticPlanes(RoaSectorSurface.Profile p)
        {
            var method=typeof(RoaRailTunnelMouthAccess).GetMethod("Corridors",BindingFlags.Static|BindingFlags.NonPublic);Need(method!=null,"actual mouth corridor diagnostic producer absent");
            var result=new List<MouthProbePlane[]>();
            foreach(object corridor in (System.Collections.IEnumerable)method.Invoke(null,new object[]{p}))
            foreach(object piece in (System.Collections.IEnumerable)corridor.GetType().GetField("pieces").GetValue(corridor))
            {
                var planes=new List<MouthProbePlane>();foreach(object plane in (System.Collections.IEnumerable)piece.GetType().GetField("planes").GetValue(piece))planes.Add(new MouthProbePlane{point=(Vector3)plane.GetType().GetField("point").GetValue(plane),normal=(Vector3)plane.GetType().GetField("normal").GetValue(plane)});result.Add(planes.ToArray());
            }
            return result;
        }
        static JObject MouthDiagnosticPoint(List<MouthProbePlane[]> pieces,Vector3 point)
        {
            bool inside=false;double best=double.NegativeInfinity;int index=-1;double[] selected=null;
            for(int i=0;i<pieces.Count;i++)
            {
                var distances=pieces[i].Select(p=>((double)point.x-p.point.x)*p.normal.x+((double)point.z-p.point.z)*p.normal.z).ToArray();double minimum=distances.Min();
                if(minimum>=-1e-8)inside=true;if(minimum>best){best=minimum;index=i;selected=distances;}
            }
            return new JObject{["insideActualConvexCutPiece"]=inside,["nearestPiece"]=index,["nearestPieceMinimumSignedDistance"]=best,["nearestPiecePlaneDistances"]=selected==null?null:new JArray(selected)};
        }
        static JObject NativeTriangleDiagnostic(Collider collider,Vector3 point,float radius,List<MouthProbePlane[]> planes)
        {
            string path=collider.name;for(var parent=collider.transform.parent;parent!=null;parent=parent.parent)path=parent.name+"/"+path;
            var report=new JObject{["path"]=path,["type"]=collider.GetType().Name,["boundsCentre"]=V(collider.bounds.center),["boundsSize"]=V(collider.bounds.size),["queryPoint"]=V(point),["queryRadius"]=radius};
            if(!(collider is MeshCollider native)||native.sharedMesh==null)return report;var mesh=native.sharedMesh;var vertices=mesh.vertices;var triangles=mesh.triangles;var uv=mesh.uv;var rows=new JArray();int found=0;
            report["nativeMesh"]=mesh.name;report["nativeMeshSHA256"]=MeshHash(mesh);report["assetPath"]=AssetDatabase.GetAssetPath(mesh);report["vertexCount"]=vertices.Length;report["triangleCount"]=triangles.Length/3;
            for(int i=0;i<vertices.Length;i++)vertices[i]=collider.transform.TransformPoint(vertices[i]);
            for(int i=0;i<triangles.Length;i+=3)
            {
                Vector3 a=vertices[triangles[i]],b=vertices[triangles[i+1]],c=vertices[triangles[i+2]];
                var bounds=new Bounds(a,Vector3.zero);bounds.Encapsulate(b);bounds.Encapsulate(c);if(bounds.SqrDistance(point)>radius*radius)continue;found++;if(rows.Count>=2000)continue;
                double denominator=((double)b.z-c.z)*((double)a.x-c.x)+((double)c.x-b.x)*((double)a.z-c.z);double u=double.NaN,v=double.NaN,height=double.NaN;bool contains=false;
                if(Math.Abs(denominator)>1e-14)
                {
                    u=(((double)b.z-c.z)*((double)point.x-c.x)+((double)c.x-b.x)*((double)point.z-c.z))/denominator;
                    v=(((double)c.z-a.z)*((double)point.x-c.x)+((double)a.x-c.x)*((double)point.z-c.z))/denominator;height=u*a.y+v*b.y+(1-u-v)*c.y;contains=u>=-1e-6&&v>=-1e-6&&u+v<=1+1e-6;
                }
                Vector3 normal=Vector3.Cross(b-a,c-a);var centre=(a+b+c)/3;
                rows.Add(new JObject{["triangleIndex"]=i/3,["indices"]=new JArray(triangles[i],triangles[i+1],triangles[i+2]),["verticesWorld"]=new JArray(V(a),V(b),V(c)),["uv"]=uv.Length==mesh.vertexCount?new JArray(new JArray(uv[triangles[i]].x,uv[triangles[i]].y),new JArray(uv[triangles[i+1]].x,uv[triangles[i+1]].y),new JArray(uv[triangles[i+2]].x,uv[triangles[i+2]].y)):null,["crossMagnitude"]=normal.magnitude,["signedXZTwiceArea"]=denominator,["normal"]=V(normal.normalized),["queryXZInside"]=contains,["heightAtQueryXZ"]=double.IsNaN(height)?null:new JValue(height),["queryBarycentric"]=double.IsNaN(u)?null:new JArray(u,v,1-u-v),["centroidMouthPlanes"]=MouthDiagnosticPoint(planes,centre),["vertexAMouthPlanes"]=MouthDiagnosticPoint(planes,a),["vertexBMouthPlanes"]=MouthDiagnosticPoint(planes,b),["vertexCMouthPlanes"]=MouthDiagnosticPoint(planes,c)});
            }
            report["nearbyTrianglesFound"]=found;report["trianglesTruncated"]=found>rows.Count;report["nearbyTriangles"]=rows;return report;
        }
        static readonly Part[] CarParts={
            new Part{name="chassis",centre=new Vector3(0,.4775f,0),half=new Vector3(1.35f,.1225f,4.85f)},
            new Part{name="floor",centre=new Vector3(0,.65f,0),half=new Vector3(1.375f,.05f,4.95f)},
            new Part{name="body",centre=new Vector3(0,2.01f,0),half=new Vector3(1.45f,1.31f,5.15f)},
            new Part{name="roof",centre=new Vector3(0,3.4f,0),half=new Vector3(1.575f,.08f,5.15f)},
            new Part{name="front-coupler",centre=new Vector3(0,.35f,5.2f),half=new Vector3(.275f,.15f,.2f)},
            new Part{name="rear-coupler",centre=new Vector3(0,.35f,-5.2f),half=new Vector3(.275f,.15f,.2f)}};
        static JObject Envelope(RoaUnityLocationScene location,RoaSectorSurface.Profile p,JObject action)
        {
            var ids=(action["changedRouteIds"] as JArray)?.Values<string>().ToArray()??Array.Empty<string>();var paths=(action["trainEnvelopePaths"] as JArray)?.OfType<JObject>().ToArray()??Array.Empty<JObject>();
            string canonicalAnchor=null;
            if(ids.Length==0&&paths.Length==0&&Portals(p).Count>0)
            {
                // Opening a formerly closed mouth also changes its physical
                // approach, even when this sector has no edited rail points.
                // Reproject the same complete native train path used by the
                // curve probes, without rewriting their immutable input plan.
                var anchor=((JArray)Plan()["zones"]).OfType<JObject>().First(z=>z["trainEnvelopePaths"] is JArray a&&a.Count>0);
                var source=RoaSectorSurface.Find(anchor.Value<string>("zoneId"));Need(source!=null,"canonical envelope anchor profile absent");
                Need(source.width/source.mapSpan==p.width/p.mapSpan&&source.depth/source.mapSpan==p.depth/p.mapSpan,"canonical envelope map scale differs");canonicalAnchor=source.locationId;
                paths=((JArray)anchor["trainEnvelopePaths"]).OfType<JObject>().Select(path=>
                {
                    var copy=(JObject)path.DeepClone();foreach(var point in ((JArray)copy["points"]).OfType<JObject>())
                    {
                        double mapX=source.mapMinX+(point.Value<double>("x")/source.width+.5)*source.mapSpan,mapY=source.mapMinY+(.5-point.Value<double>("z")/source.depth)*source.mapSpan;
                        point["x"]=((mapX-p.mapMinX)/p.mapSpan-.5)*p.width;point["z"]=(.5-(mapY-p.mapMinY)/p.mapSpan)*p.depth;point["h"]=(source.datum+point.Value<double>("h")/source.gain-p.datum)*p.gain;
                    }
                    var portals=Portals(p);var native=new RoaSectorSurface.RailInfrastructure{points=copy["points"].ToObject<RoaSectorSurface.RailPoint[]>()};
                    foreach(var portal in portals)Need(Vector3.Distance(At(native,portal.station),At(portal.route,portal.station))<.01f,"canonical portal envelope station/frame mismatch");
                    // All three car centres traverse the entire walking-test
                    // window. Remote, intentionally closed viaduct service
                    // gates are a separate authored restriction.
                    copy["fromMetres"]=portals.Min(portal=>portal.station)-18;copy["toMetres"]=portals.Max(portal=>portal.station)+18+2*10.8;
                    return copy;
                }).ToArray();
            }
            if(ids.Length==0&&paths.Length==0)return new JObject{["changedRoutes"]=0,["notRequiredForGateOnlyScene"]=true};
            Physics.SyncTransforms();int poses=0,sweeps=0,axles=0,origins=0,insideBounds=0,boundaryOrigins=0;float railTop=.025f+RoaDamRoadRailProjection.RailHeadRise;
            var routes=new List<(RoaSectorSurface.RailInfrastructure route,float start,float end)>();
            foreach(string id in ids){var route=p.railInfrastructure.Single(r=>r.id==id);routes.Add((route,route.points[0].alongMetres+26.6f,route.points.Last().alongMetres-5.4f));}
            foreach(var path in paths)
            {
                var route=new RoaSectorSurface.RailInfrastructure{id=path.Value<string>("id"),points=path["points"].ToObject<RoaSectorSurface.RailPoint[]>()};Need(route.points.Length>2,"native envelope path missing");routes.Add((route,path.Value<float>("fromMetres"),path.Value<float>("toMetres")));
            }
            foreach(var range in routes)
            {
                var route=range.route;string id=route.id;float start=range.start,end=range.end;Need(end>start,"changed route is too short for a three-car envelope "+id);Need(start-26.6f>=route.points[0].alongMetres-.01f&&end+5.4f<=route.points.Last().alongMetres+.01f,"three-car native path lacks margin before/after changed joint "+id);
                var prior=new Dictionary<string,Vector3>();
                for(float station=start;station<=end;station+=.25f)for(int car=0;car<3;car++)
                {
                    float at=station-car*10.8f;Vector3 rear=At(route,at-3.3f),front=At(route,at+3.3f);Vector3 origin=(front+rear)*.5f+Vector3.up*railTop;Quaternion orientation=Quaternion.LookRotation(front-rear,Vector3.up);
                    origins++;if(Mathf.Abs(origin.x)<p.width*.5f-.0001f&&Mathf.Abs(origin.z)<p.depth*.5f-.0001f)insideBounds++;else if(Mathf.Abs(origin.x)<=p.width*.5f+.0001f&&Mathf.Abs(origin.z)<=p.depth*.5f+.0001f)boundaryOrigins++;
                    if(Mathf.Abs(origin.x)>p.width*.5f-6||Mathf.Abs(origin.z)>p.depth*.5f-6){foreach(var part in CarParts)prior.Remove(car+"/"+part.name);continue;}
                    foreach(var part in CarParts)
                    {
                        Vector3 centre=origin+orientation*part.centre;string key=car+"/"+part.name;
                        Collider[] overlaps=Physics.OverlapBox(centre,part.half,orientation,~0,QueryTriggerInteraction.Ignore);
                        if(overlaps.Length>0)
                        {
                            var probe=new GameObject("Actual rolling-stock penetration diagnostic");var box=probe.AddComponent<BoxCollider>();box.size=part.half*2;box.enabled=false;var hits=new JArray();var planes=MouthDiagnosticPlanes(p);
                            try
                            {
                                foreach(var collider in overlaps)
                                {
                                    bool penetrates=Physics.ComputePenetration(box,centre,orientation,collider,collider.transform.position,collider.transform.rotation,out Vector3 direction,out float distance);
                                    var detail=NativeTriangleDiagnostic(collider,centre,part.half.magnitude+.1f,planes);detail["computePenetration"]=penetrates;detail["penetrationDirection"]=V(direction);detail["penetrationDistance"]=distance;hits.Add(detail);
                                }
                            }
                            finally{Object.DestroyImmediate(probe);}
                            File.WriteAllText(Output+"/envelope-contact-"+p.locationId+".json",new JObject{["status"]="BLOCKED",["zoneId"]=p.locationId,["route"]=id,["station"]=at,["car"]=car,["part"]=part.name,["centre"]=V(centre),["halfExtents"]=V(part.half),["rotation"]=new JArray(orientation.x,orientation.y,orientation.z,orientation.w),["mouthPlanes"]=MouthDiagnosticPoint(planes,centre),["actualOverlaps"]=hits}.ToString());
                            CaptureContact(new Portal{id=p.locationId+"-envelope-"+part.name},centre,centre);
                            Need(false,"actual rolling-stock envelope hits "+overlaps.FirstOrDefault()?.name+" route="+id+" station="+at+" part="+part.name+" at="+centre);
                        }
                        if(prior.TryGetValue(key,out Vector3 old))
                        {
                            Vector3 delta=centre-old;if(delta.sqrMagnitude>1e-8f){var hit=Physics.BoxCastAll(old,part.half,delta.normalized,orientation,delta.magnitude,~0,QueryTriggerInteraction.Ignore);Need(hit.Length==0,"swept rolling-stock envelope hits "+hit.FirstOrDefault().collider?.name+" route="+id+" part="+part.name);sweeps++;}
                        }
                        prior[key]=centre;poses++;
                    }
                    foreach(float bogie in new[]{-3.3f,3.3f})foreach(float axle in new[]{-.65f,.65f}){At(route,at+bogie+axle);axles++;}
                }
            }
            if(poses==0&&origins>0&&insideBounds==0)return new JObject{["changedRoutes"]=routes.Count,["nativePartOBBTests"]=0,["actualColliderSweeps"]=0,["sampledCarOrigins"]=origins,["carOriginsInsideLocalBounds"]=0,["carOriginsOnSharedBoundary"]=boundaryOrigins,["notRequiredOutsideLocalBounds"]=boundaryOrigins==0,["notRequiredForSharedBoundaryHalo"]=boundaryOrigins>0};
            Need(poses>0&&sweeps>0,"no actual native rolling-stock collision coverage");
            return new JObject{["changedRoutes"]=routes.Count,["nativePartOBBTests"]=poses,["actualColliderSweeps"]=sweeps,["axleStations"]=axles,["cars"]=3,["bogieBase"]=6.6,["axleOffset"]=.65,["carSpacing"]=10.8,["maximumEnvelopeWidth"]=3.15,["bodyLength"]=10.3,["roofHeight"]=3.48,["nativeRailHeadAboveFormation"]=railTop,["modelResized"]=false,["canonicalPathReprojectedFrom"]=canonicalAnchor,["portalWindowPerCarMetres"]=canonicalAnchor==null?null:(JToken)18};
        }

        public static JObject AuditRuntime(RoaLocationLoader loader,string id)
        {
            Need(Application.isPlaying&&loader!=null&&!loader.IsLoading&&loader.Current?.Id==id,"actual location loader not ready "+id);
            var location=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Single(l=>l.LocationId==id);Bind(location,id);Physics.SyncTransforms();var p=RoaSectorSurface.Find(id);var portals=Portals(p);
            JObject goldenRaw=p.legacyDam?GoldenRuntimeRawLattice(location,p):null;
            var report=new JObject{["status"]="PASS",["actualRuntimeLoader"]=true,["zoneId"]=id,["portals"]=new JArray(portals.Select(portal=>WalkPortal(portal,loader)))};
            if(goldenRaw!=null)report["goldenRawNativeLattice"]=goldenRaw;
            foreach(var portal in portals)CapturePortal(portal,"runtime-");var action=((JArray)Plan()["zones"]).OfType<JObject>().SingleOrDefault(z=>z.Value<string>("zoneId")==id);if(action!=null)report["rollingStock"]=Envelope(location,p,action);
            report["seamReferenceLayers"]=SeamReferenceLayers(p);
            if(id=="z_11_10")report["interiorCurvePresentation"]=CaptureCurve(loader,p);
            File.WriteAllText(Output+"/runtime-"+id+".json",report.ToString());return report;
        }
        static JObject GoldenRuntimeRawLattice(RoaUnityLocationScene location,RoaSectorSurface.Profile p)
        {
            var projection=location.GroundRenderer.GetComponent<RoaZoneReliefProjection>();Need(projection!=null,"actual runtime Golden native producer absent");
            var mesh=(Mesh)typeof(RoaZoneReliefProjection).GetField("_mesh",Private).GetValue(projection);Need(mesh!=null&&p.hasGroundLattice&&p.groundLattice?.vertexBits?.Length==mesh.vertexCount*3,"actual runtime Golden raw lattice inventory differs");
            var vertices=mesh.vertices;var bits=p.groundLattice.vertexBits;for(int i=0;i<vertices.Length;i++)
            {
                Vector3 world=location.GroundRenderer.transform.TransformPoint(vertices[i]);for(int c=0;c<3;c++)Need(unchecked((uint)BitConverter.SingleToInt32Bits(world[c]))==bits[3*i+c],"mouth cleanup changed actual Golden raw native source at "+i+" / "+c);
            }
            var report=new JObject{["status"]="PASS",["actualRuntimeProjectionFullMesh"]=true,["verticesBitwiseEqual"]=vertices.Length,["rawNativeCacheCodeHash"]=p.groundLattice.codeHash,["rawNativeCacheGeometryHash"]=p.groundLattice.geometryHash,["visibleGeometryRevision"]=RoaRailTunnelMouthAccess.Revision,["cacheProvenanceUnchanged"]=true};File.WriteAllText(Output+"/mouth-golden-runtime-raw-proof.json",report.ToString());return report;
        }
        static JObject SeamReferenceLayers(RoaSectorSurface.Profile p)
        {
            var rows=new JArray();var seen=new HashSet<string>(StringComparer.Ordinal);
            var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            var neighbours=RoaSectorSurface.ProfileHeaders.Where(q=>q.locationId!=p.locationId&&Mathf.Abs(q.mapMinX-p.mapMinX)<=p.mapSpan&&Mathf.Abs(q.mapMinY-p.mapMinY)<=p.mapSpan).ToArray();
            foreach(var route in p.railInfrastructure??Array.Empty<RoaSectorSurface.RailInfrastructure>())
            for(int i=1;i<route.points.Length;i++)
            {
                var a=route.points[i-1];var b=route.points[i];if(a.kind!="tunnel"||b.kind!="tunnel")continue;
                foreach(int edge in new[]{0,1,2,3})
                {
                    bool xEdge=edge<2;float bound=(edge%2==0?-1:1)*(xEdge?p.width:p.depth)*.5f;
                    float first=xEdge?a.x:a.z,last=xEdge?b.x:b.z;if(Mathf.Abs(last-first)<.000001f)continue;
                    float t=(bound-first)/(last-first);if(t<0||t>1)continue;Vector3 at=Vector3.Lerp(a.Vector,b.Vector,t);
                    if(Mathf.Abs(at.x)>p.width*.5f+.0001f||Mathf.Abs(at.z)>p.depth*.5f+.0001f)continue;
                    Vector2 map=RoaSectorSurface.MapPoint(p,at.x,at.z),outside=map;
                    if(xEdge)outside.x+=(edge%2==0?-1:1)*.0001f;else outside.y+=(edge%2==0?1:-1)*.0001f;
                    var header=neighbours.SingleOrDefault(q=>outside.x>q.mapMinX&&outside.x<q.mapMinX+q.mapSpan&&outside.y>q.mapMinY&&outside.y<q.mapMinY+q.mapSpan);if(header==null)continue;
                    string key=header.locationId+":"+Mathf.RoundToInt(map.x*10000)+":"+Mathf.RoundToInt(map.y*10000);if(!seen.Add(key))continue;
                    var destination=RoaSectorSurface.Find(header.locationId);float dx=((map.x-destination.mapMinX)/destination.mapSpan-.5f)*destination.width,dz=(.5f-(map.y-destination.mapMinY)/destination.mapSpan)*destination.depth;
                    Need(RoaSectorSurface.TryRailFloor(p,at.x,at.z,out float floor),"source tunnel seam floor absent "+p.locationId);
                    Need(RoaSectorSurface.TryRailFloor(destination,dx,dz,out float destinationFloor),"destination tunnel seam floor absent "+key);
                    float natural=RoaSectorSurface.Height(p,relief,at.x,at.z,true,false),destinationNatural=RoaSectorSurface.Height(destination,relief,dx,dz,true,false);
                    // Only seams whose two real layers are distinct exercise
                    // preservation of underground feet. Portals are CC-tested.
                    if(natural-floor<2.6f||destinationNatural-destinationFloor<2.6f)continue;
                    float sourceFeet=floor+.27f+.05f,mapFeet=p.datum+sourceFeet/p.gain;
                    float reference=RoaGameBootstrap.CrossingReferenceFeet(mapFeet,destination);
                    Need(RoaSectorSurface.TryRailLayer(destination,relief,dx,dz,reference,out float chosen),"destination seam layer selector absent "+key);
                    Need(Mathf.Abs(chosen-destinationFloor)<.005f&&destinationNatural-chosen>2,"underground crossing selected destination roof "+key);
                    float expected=(p.datum+floor/p.gain-destination.datum)*destination.gain;
                    Need(Mathf.Abs(expected-destinationFloor)<.005f,"tunnel seam floor continuity differs "+key+" delta="+Mathf.Abs(expected-destinationFloor));
                    float reverseFeet=destination.datum+(destinationFloor+.27f+.05f)/destination.gain;
                    float reverseReference=RoaGameBootstrap.CrossingReferenceFeet(reverseFeet,p);
                    Need(RoaSectorSurface.TryRailLayer(p,relief,at.x,at.z,reverseReference,out float reverse)&&Mathf.Abs(reverse-floor)<.005f,"reverse underground crossing selected source roof "+key);
                    rows.Add(new JObject{["source"]=p.locationId,["destination"]=destination.locationId,["mapPoint"]=new JArray(map.x,map.y),["sourceFloor"]=floor,["destinationFloor"]=destinationFloor,["convertedReferenceFeet"]=reference,["selectedFloor"]=chosen,["floorContinuityDelta"]=Mathf.Abs(expected-destinationFloor),["bothDirectionsPreserveBore"]=true});
                }
            }
            return new JObject{["productionCrossingReferenceFeet"]=true,["productionTryRailLayer"]=true,["pairedUndergroundSeams"]=rows.Count,["pairs"]=rows};
        }
        static JObject CaptureCurve(RoaLocationLoader loader,RoaSectorSurface.Profile p)
        {
            Vector3 focus=Vector3.zero;float maximum=-1;
            foreach(var route in p.railInfrastructure)for(int i=1;i<route.points.Length-1;i++)
            {
                var point=route.points[i];if(point.kind!="tunnel"||Mathf.Abs(point.x)>p.width*.5f-18||Mathf.Abs(point.z)>p.depth*.5f-18)continue;
                float bend=Vector3.Angle(point.Vector-route.points[i-1].Vector,route.points[i+1].Vector-point.Vector);if(bend>maximum){maximum=bend;focus=point.Vector;}
            }
            Need(maximum>=0,"no actual native interior curve for desktop/mobile inspection");
            var go=new GameObject("Actual native interior curve character");var cc=go.AddComponent<CharacterController>();cc.height=RoaGameBootstrap.PlayerHeight;cc.center=Vector3.zero;RoaPlayerController.ConfigureAuthoritativeCollision(cc);go.transform.position=new Vector3(focus.x,NativeFloor(focus)+cc.height*.5f+.04f,focus.z);var player=go.AddComponent<RoaPlayerController>();player.InputEnabled=false;
            try{Physics.SyncTransforms();var result=Cutaway(loader,new Portal{id=p.locationId+"-interior-curve",profile=p},player);result["nativeCurvePoint"]=V(focus);result["adjacentNativeSegmentAngle"]=maximum;return result;}
            finally{Object.DestroyImmediate(go);}
        }
        static JObject Cutaway(RoaLocationLoader loader,Portal portal,RoaPlayerController player)
        {
            var nativeRenderers=new List<Renderer>();loader.CollectEnvironmentRenderers(nativeRenderers);var covers=nativeRenderers.Where(r=>r.name==RoaSectorRailInfrastructure.CoverName&&r.gameObject.activeInHierarchy).ToArray();
            Need(covers.Length>0&&covers.All(r=>RoaRoofCutaway.IsEnvironmentCandidate(r,loader.CurrentGroundRenderer)),"actual tunnel cover excluded from production cutaway");
            var host=new GameObject("Actual tunnel cutaway and camera");var camera=host.AddComponent<Camera>();var rig=host.AddComponent<RoaCameraRig>();rig.enabled=false;camera.enabled=true;camera.cullingMask=~0;camera.orthographic=true;camera.orthographicSize=8;camera.nearClipPlane=.01f;camera.farClipPlane=200;
            host.transform.position=player.transform.position+new Vector3(8,18,-10);host.transform.LookAt(player.transform.position);var cutaway=host.AddComponent<RoaRoofCutaway>();
            GameObject visual=null;
            try
            {
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Models/characters/base/character_male_medium.prefab");Need(prefab!=null,"actual gameplay character preview missing");visual=Object.Instantiate(prefab,player.transform,false);visual.transform.localPosition=Vector3.down*RoaGameBootstrap.PlayerHeight*.5f;foreach(var collider in visual.GetComponentsInChildren<Collider>())collider.enabled=false;
                cutaway.Configure(null,rig);cutaway.SetPlayer(player);cutaway.Build(loader.Current,loader);
                var update=typeof(RoaRoofCutaway).GetMethod("UpdateVisibleArea",Private);Need(update!=null,"production cutaway update absent");
                for(int i=0;i<6;i++)update.Invoke(cutaway,new object[]{.1f,Time.unscaledTime+i*.1f});
                Need(cutaway.FadedCount>0,"tunnel cover still hides actual entered character");
                var states=(System.Collections.IDictionary)typeof(RoaRoofCutaway).GetField("_environmentStates",Private).GetValue(cutaway);bool fadedCover=false;
                foreach(var cover in covers)if(states.Contains(cover)&&states[cover]!=null){object roof=states[cover];float opacity=(float)roof.GetType().GetField("Opacity").GetValue(roof);if(opacity<=RoaRoofCutaway.CutawayOpacity+.001f)fadedCover=true;}
                Need(fadedCover,"only an unrelated object faded; native cover still obscures bore");
                foreach(bool mobile in new[]{false,true})KromkaSceneShot.Capture(camera,Output+"/runtime-"+portal.id+"-inside-cutaway"+(mobile?"-mobile":"-desktop")+".png",mobile?844:1280,mobile?390:720);
                return new JObject{["actualRoaRoofCutaway"]=true,["actualLoadedCoverCandidate"]=true,["enteredCharacterCoverFades"]=true,["noColliderOrGeometryChange"]=true};
            }
            finally{cutaway.Clear();if(visual!=null)Object.DestroyImmediate(visual);Object.DestroyImmediate(host);}
        }
        static void CapturePortal(Portal portal,string prefix)
        {
            Vector3 at=At(portal.route,portal.station),inside=At(portal.route,portal.station+portal.into*4),direction=(inside-at).normalized;var focus=at+Vector3.up*2;
            foreach(bool mobile in new[]{false,true})
            {
                var go=new GameObject("Temporary native portal review camera");var camera=go.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=8;camera.nearClipPlane=.01f;camera.farClipPlane=120;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.16f,.18f);camera.transform.position=focus-direction*18+Vector3.up*6+Vector3.Cross(Vector3.up,direction)*5;camera.transform.LookAt(focus);
                try{KromkaSceneShot.Capture(camera,Output+"/"+prefix+portal.id+(mobile?"-mobile":"-desktop")+".png",mobile?844:1280,mobile?390:720);}finally{Object.DestroyImmediate(go);}
            }
        }
        static void CaptureContact(Portal portal,Vector3 actual,Vector3 target)
        {
            foreach(bool mobile in new[]{false,true})
            {
                var go=new GameObject("Native blocked capsule contact camera");var camera=go.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=4;camera.nearClipPlane=.01f;camera.farClipPlane=100;var focus=(actual+target)*.5f;camera.transform.position=focus+new Vector3(7,9,-7);camera.transform.LookAt(focus);
                try{KromkaSceneShot.Capture(camera,Output+"/diagnostic-contact-"+portal.id+(mobile?"-mobile":"-desktop")+".png",mobile?844:1280,mobile?390:720);}finally{Object.DestroyImmediate(go);}
            }
        }
    }
}
#endif
