#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Opt-in fixture only. Default RoaLairPlacementProbe and runtime stay unchanged.
    [InitializeOnLoad]
    public static class RoaLairPlacementIsolatedCapture
    {
        public const string RequestEnvironment="ROA_LAIR_PLACEMENT_REQUEST";
        const string SessionPath="RoaLairPlacementIsolatedCapture.Request",SessionHash="RoaLairPlacementIsolatedCapture.SHA256";
        sealed class FilePin { public string path,sha256; }
        sealed class ResourcePin { public string path,sha256,metaSHA256,guid; }
        sealed class ModelPin { public string speciesId,resource,rawSourcePath,rawSHA256,importedPath,importedSHA256,importedMetaSHA256,importedGuid; }
        sealed class ZonePin { public string id,dataSHA256,sceneSHA256,scenePath,groundAssetPath,groundSHA256,groundGuid; public long groundLocalId; }
        sealed class Control { public string id,standingDeadwoodId; }
        sealed class Request
        {
            public string schema,outputDirectory,anchorsSHA256,placementRulesSHA256,presentationSHA256,placementHelperSHA256;
            public FilePin beforeCatalog,constraintAudit;
            public ResourcePin presentationResource;
            public ModelPin[] models;
            public string[] globalChangedIds,captureIds;
            public Control[] unmovedTaxonomyControls;
            public ZonePin[] zones;
        }
        sealed class Inputs
        {
            public Request request;public JArray before,after;public JObject rules,audit;public string requestPath,requestSHA,repo;
            public string[] selected=>request.captureIds.Concat(request.unmovedTaxonomyControls.Select(c=>c.id)).ToArray();
        }
        static RoaLairPlacementIsolatedCapture(){EditorApplication.playModeStateChanged+=s=>{if(s==PlayModeStateChange.EnteredPlayMode&&!string.IsNullOrEmpty(SessionState.GetString(SessionPath,"")))Capture();};}
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static string SHA(byte[] bytes){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static string Hash(string path){using(var s=File.OpenRead(path))using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
        static bool Hex(string value)=>value!=null&&System.Text.RegularExpressions.Regex.IsMatch(value,"^[a-f0-9]{64}$");
        static string Safe(string path,string boundary)
        {
            Need(Path.IsPathFullyQualified(path),"Absolute path required");var p=Path.GetFullPath(path);var b=Path.GetFullPath(boundary).TrimEnd(Path.DirectorySeparatorChar);
            Need(p.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Path escaped boundary: "+p);
            for(var walk=p;walk!=null;walk=Path.GetDirectoryName(walk))if(File.Exists(walk)||Directory.Exists(walk))Need((File.GetAttributes(walk)&FileAttributes.ReparsePoint)==0,"Reparse ancestry refused: "+walk);
            return p;
        }
        static JObject Json(string path)=>JObject.Parse(File.ReadAllText(path),new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
        static JObject Bound(string path,string expected){Need(Hex(expected)&&File.Exists(path)&&Hash(path)==expected,"Pinned input differs: "+path);return Json(path);}
        static bool Finite(JToken token)=>token!=null&&(token.Type==JTokenType.Float||token.Type==JTokenType.Integer)&&double.IsFinite(token.Value<double>());
        static JObject Anchor(JArray rows,string id)=>rows.OfType<JObject>().Single(a=>a.Value<string>("id")==id);
        static string ZoneData(string repo,string id)=>Path.Combine(repo,"data/zones/authored",id+".json");
        static string FullAsset(string repo,string relative)=>Safe(Path.GetFullPath(Path.Combine(repo,"unity-client",relative)),Path.Combine(repo,"unity-client","Assets"));
        static bool Guid32(string value)=>value!=null&&System.Text.RegularExpressions.Regex.IsMatch(value,"^[a-f0-9]{32}$");
        static void ModelClosure(Inputs input)
        {
            var r=input.request;var resource=r.presentationResource;Need(resource!=null&&resource.path=="Assets/Resources/RealmOfAshes/LairPresentation.json"&&Guid32(resource.guid),"Exact packaged presentation resource required");
            var disk=Bound(FullAsset(input.repo,resource.path),resource.sha256);Need(Hex(resource.metaSHA256)&&Hash(FullAsset(input.repo,resource.path+".meta"))==resource.metaSHA256&&AssetDatabase.AssetPathToGUID(resource.path)==resource.guid,"Packaged presentation meta/GUID differs");
            var data=Bound(Path.Combine(input.repo,"data/kromka/lair-presentation.json"),r.presentationSHA256);var asset=Resources.Load<TextAsset>("RealmOfAshes/LairPresentation");Need(asset!=null&&SHA(asset.bytes)==resource.sha256&&JToken.DeepEquals(disk,data)&&JToken.DeepEquals(disk,RoaLairModels.Source),"Data, imported TextAsset bytes, or cached runtime catalog differs");
            var rows=(JArray)data["lairs"];Need(rows!=null&&rows.Count==9&&r.models!=null&&r.models.Length==9&&r.models.Select(m=>m.speciesId).Distinct(StringComparer.Ordinal).Count()==9,"Exactly all nine native lair models required");
            foreach(JObject row in rows)
            {
                var m=r.models.Single(p=>p.speciesId==row.Value<string>("speciesId"));Need(m.resource==row.Value<string>("resource")&&m.rawSourcePath==row.Value<string>("source")&&m.rawSHA256==row.Value<string>("sha256")&&m.importedPath=="Assets/Resources/"+m.resource+".glb"&&Guid32(m.importedGuid),"Native model catalog binding differs");
                Need(Hex(m.rawSHA256)&&Hash(Safe(Path.GetFullPath(Path.Combine(input.repo,m.rawSourcePath)),Path.Combine(input.repo,"art")))==m.rawSHA256&&Hex(m.importedSHA256)&&Hash(FullAsset(input.repo,m.importedPath))==m.importedSHA256&&Hex(m.importedMetaSHA256)&&Hash(FullAsset(input.repo,m.importedPath+".meta"))==m.importedMetaSHA256&&AssetDatabase.AssetPathToGUID(m.importedPath)==m.importedGuid,"Raw/imported GLB/meta/GUID closure differs "+m.speciesId);
                var prefab=Resources.Load<GameObject>(m.resource);Need(prefab!=null&&AssetDatabase.GetAssetPath(prefab)==m.importedPath&&prefab.transform.localScale==Vector3.one,"Imported prefab/resource or authored size differs "+m.speciesId);
            }
        }
        static Inputs Read(string requestPath,string expectedRequestSHA)
        {
            var repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));var acceptance=Path.Combine(repo,"output/acceptance");requestPath=Safe(requestPath,acceptance);
            Need(new FileInfo(requestPath).Length<=1024*1024,"Request exceeds bounded size");var raw=File.ReadAllBytes(requestPath);Need(Hex(expectedRequestSHA)&&SHA(raw)==expectedRequestSHA,"Request changed across Play Mode");
            var jo=JObject.Parse(System.Text.Encoding.UTF8.GetString(raw),new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
            var serializer=JsonSerializer.Create(new JsonSerializerSettings{MissingMemberHandling=MissingMemberHandling.Error,TypeNameHandling=TypeNameHandling.None,DateParseHandling=DateParseHandling.None});
            var r=jo.ToObject<Request>(serializer);Need(r!=null&&r.schema=="roa.lairPlacementIsolatedRequest.v2","Typed request schema differs");
            Need(r.globalChangedIds!=null&&r.globalChangedIds.Distinct(StringComparer.Ordinal).Count()==r.globalChangedIds.Length&&r.globalChangedIds.All(id=>System.Text.RegularExpressions.Regex.IsMatch(id??"","^lair_z_[0-9]{2}_[0-9]{2}_[0-9]+$"))&&r.captureIds!=null&&r.captureIds.Length<=16&&r.captureIds.All(id=>r.globalChangedIds.Contains(id))&&r.unmovedTaxonomyControls!=null&&r.unmovedTaxonomyControls.Length>=1&&r.unmovedTaxonomyControls.Length<=4,"Global changes, bounded batch and controls required");
            var selected=r.captureIds.Concat(r.unmovedTaxonomyControls.Select(c=>c.id)).ToArray();Need(selected.Length>=1&&selected.Length<=20&&selected.Distinct(StringComparer.Ordinal).Count()==selected.Length,"Bounded unique selection required");
            Need(selected.All(id=>System.Text.RegularExpressions.Regex.IsMatch(id??"","^lair_z_[0-9]{2}_[0-9]{2}_[0-9]+$")),"Only existing sector IDs allowed");
            r.outputDirectory=Safe(r.outputDirectory,acceptance);var parent=Path.GetDirectoryName(r.outputDirectory);
            Need(Path.GetFileName(r.outputDirectory)=="proof"&&System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(parent),"^lair-placement-isolated-[a-f0-9]{32}$")&&Directory.Exists(parent),"Fresh owned attempt/proof required");
            Need(requestPath==Path.Combine(parent,"request.json")&&!Directory.Exists(r.outputDirectory)&&!File.Exists(r.outputDirectory),"Output already exists or request belongs elsewhere; preserve and refuse");
            Need(r.beforeCatalog!=null&&r.constraintAudit!=null,"Pinned before catalog/audit required");
            var before=(JArray)Bound(Safe(r.beforeCatalog.path,acceptance),r.beforeCatalog.sha256)["lairAnchors"];
            var after=(JArray)Bound(Path.Combine(repo,"data/kromka/open-world-alife.json"),r.anchorsSHA256)["lairAnchors"];
            Need(before!=null&&after!=null&&before.Count==239&&after.Count==before.Count,"Full stable catalog expected");
            Need(before.OfType<JObject>().Select(a=>a.Value<string>("id")).Distinct().Count()==239&&after.OfType<JObject>().Select(a=>a.Value<string>("id")).Distinct().Count()==239,"Duplicate anchor");
            var changed=new List<string>();foreach(JObject old in before)
            {
                var next=Anchor(after,old.Value<string>("id"));var a=(JObject)old.DeepClone();var b=(JObject)next.DeepClone();
                foreach(string key in new[]{"tx","tz","x","z"}){Need(Finite(old[key])&&Finite(next[key]),"Nonfinite coordinate");a.Remove(key);b.Remove(key);}
                Need(JToken.DeepEquals(a,b),"Identity/species/location/enabled/yaw or other field changed: "+old.Value<string>("id"));
                if(!new[]{"tx","tz","x","z"}.All(k=>JToken.DeepEquals(old[k],next[k])))changed.Add(old.Value<string>("id"));
            }
            Need(changed.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(r.globalChangedIds.OrderBy(x=>x,StringComparer.Ordinal)),"globalChangedIds must cover every actual catalog coordinate change exactly");
            foreach(string id in selected){var a=Anchor(after,id);Need(a.Value<bool?>("enabled")!=false&&a.Value<string>("locationId")==id.Substring(5,7),"Selected anchor disabled or zone identity differs");Need(a["tx"].Type==JTokenType.Integer&&a["tz"].Type==JTokenType.Integer&&Math.Abs(a.Value<double>("x")-(a.Value<int>("tx")*2-159))<=.00001&&Math.Abs(a.Value<double>("z")-(a.Value<int>("tz")*2-159))<=.00001,"Tile/world mismatch");}
            foreach(var c in r.unmovedTaxonomyControls)Need(!r.globalChangedIds.Contains(c.id)&&Anchor(after,c.id).Value<string>("speciesId")=="gari_pack"&&!string.IsNullOrEmpty(c.standingDeadwoodId),"Unmoved gari/tree witness required");
            var rules=Bound(Path.Combine(repo,"data/kromka/lair-placement.json"),r.placementRulesSHA256);Need(rules.Value<double>("maximumGroundDelta")==.8&&rules.Value<double>("maximumFootprintSlope")==.3,"Original native ground thresholds required");
            Bound(Path.Combine(repo,"data/kromka/lair-presentation.json"),r.presentationSHA256);Need(Hex(r.placementHelperSHA256)&&Hash(Path.Combine(repo,"tools/lib/lair-placement.js"))==r.placementHelperSHA256,"Placement helper differs");
            var audit=Bound(Safe(r.constraintAudit.path,acceptance),r.constraintAudit.sha256);
            Need(audit.Value<string>("schema")=="roa.selectedLairConstraints.v1"&&audit.Value<string>("status")=="PASS_SELECTED_LAIR_CONSTRAINTS"&&audit.Value<string>("anchorsSHA256")==r.anchorsSHA256&&audit.Value<string>("placementHelperSHA256")==r.placementHelperSHA256&&audit.Value<string>("rulesSHA256")==r.placementRulesSHA256&&audit.Value<string>("presentationSHA256")==r.presentationSHA256,"Fresh bound independent Node constraint audit required");
            var cases=(JArray)audit["cases"];Need(cases!=null&&cases.Count==selected.Length&&cases.OfType<JObject>().Select(a=>a.Value<string>("id")).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(selected.OrderBy(x=>x,StringComparer.Ordinal)),"Audit selection differs");
            foreach(JObject row in cases)Need(row.Value<string>("status")=="PASS"&&row.Value<bool?>("habitat")==true&&row.Value<string>("geometryReason")==""&&Finite(row["footprintRadius"])&&row.Value<float>("footprintRadius")>0,"Independent unchanged geometry/habitat predicates must pass");
            var zones=selected.Select(id=>Anchor(after,id).Value<string>("locationId")).Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            Need(r.zones!=null&&r.zones.Select(z=>z.id).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(zones),"Exactly selected scene bindings required");
            foreach(var z in r.zones){Bound(ZoneData(repo,z.id),z.dataSHA256);Need(z.scenePath==KromkaLocationSceneCatalog.ScenePath(z.id)&&Hash(FullAsset(repo,z.scenePath))==z.sceneSHA256,"Saved scene differs");Need(z.groundAssetPath.StartsWith("Assets/",StringComparison.Ordinal)&&Hex(z.groundSHA256)&&Guid32(z.groundGuid)&&z.groundLocalId!=0&&Hash(FullAsset(repo,z.groundAssetPath))==z.groundSHA256&&AssetDatabase.AssetPathToGUID(z.groundAssetPath)==z.groundGuid,"Saved ground asset differs");}
            var input=new Inputs{request=r,before=before,after=after,rules=rules,audit=audit,repo=repo,requestPath=requestPath,requestSHA=expectedRequestSHA};ModelClosure(input);return input;
        }
        public static void Run()
        {
            try
            {
                Need(Application.isBatchMode&&!Application.isPlaying,"Use fresh owned graphics batch Editor");Need(!SessionState.GetBool("RoaLairPlacementProbe.Pending",false)&&string.IsNullOrEmpty(SessionState.GetString(SessionPath,"")),"Another placement fixture is pending");
                var path=Environment.GetEnvironmentVariable(RequestEnvironment);Need(!string.IsNullOrEmpty(path),"Explicit typed request required");path=Safe(path,Path.GetFullPath(Path.Combine(Application.dataPath,"../../output/acceptance")));var input=Read(path,Hash(path));
                Need(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null,"Actual rendering required; -nographics is not allowed");
                SessionState.SetString(SessionPath,input.requestPath);SessionState.SetString(SessionHash,input.requestSHA);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorApplication.isPlaying=true;
            }
            catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}
        }
        static void NewBytes(string file,byte[] bytes){using(var s=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read))s.Write(bytes,0,bytes.Length);}
        static void NewJson(string file,JObject value)=>NewBytes(file,System.Text.Encoding.UTF8.GetBytes(value.ToString()+"\n"));
        static Vector3[] Positions(Mesh mesh)
        {
            Need(mesh!=null,"Native mesh missing");using(var data=MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var m=data[0];Need(m.GetVertexAttributeFormat(VertexAttribute.Position)==VertexAttributeFormat.Float32&&m.GetVertexAttributeDimension(VertexAttribute.Position)==3,"Unknown native vertex format");var bytes=m.GetVertexData<byte>(m.GetVertexAttributeStream(VertexAttribute.Position));int offset=m.GetVertexAttributeOffset(VertexAttribute.Position),stride=m.GetVertexBufferStride(m.GetVertexAttributeStream(VertexAttribute.Position));var values=new Vector3[m.vertexCount];
                float Read(int at)=>BitConverter.Int32BitsToSingle(bytes[at]|bytes[at+1]<<8|bytes[at+2]<<16|bytes[at+3]<<24);
                for(int i=0;i<values.Length;i++){int at=i*stride+offset;values[i]=new Vector3(Read(at),Read(at+4),Read(at+8));Need(float.IsFinite(values[i].x)&&float.IsFinite(values[i].y)&&float.IsFinite(values[i].z),"Nonfinite native vertex");}return values;
            }
        }
        sealed class NativeGround:IDisposable
        {
            public readonly MeshCollider collider;public readonly Mesh mesh;public readonly string producer;public float MaximumY=>collider.bounds.max.y;readonly float top,length;readonly GameObject fixture;
            public NativeGround(Renderer renderer,ZonePin pin)
            {
                Need(renderer!=null,"Saved ground renderer missing");var owner=renderer.transform;var bridge=renderer.GetComponentInParent<RoaBridgeGroundCut>();
                if(bridge!=null){Need(bridge.SourcePairIntact()&&(renderer==bridge.VisualRenderer||renderer==bridge.SourceFilter?.GetComponent<Renderer>()),"Unknown bridge visual/source relation");owner=bridge.transform;producer="RoaBridgeGroundCut.SourcePairIntact/source physical";}
                else producer="exact uncut saved MeshFilter/MeshCollider pair";
                var filter=owner.GetComponent<MeshFilter>();var allPhysical=owner.GetComponents<MeshCollider>();Need(filter!=null&&allPhysical.Length==1&&allPhysical[0].enabled&&allPhysical[0].gameObject.activeInHierarchy&&!allPhysical[0].convex&&!allPhysical[0].isTrigger,"One active native walking MeshCollider required");var physical=allPhysical[0];mesh=physical.sharedMesh;Need(mesh!=null&&mesh.vertexCount>0,"Native physical mesh missing");
                var pond=owner.GetComponent<RoaLairGroundCut>();
                if(bridge!=null)Need(mesh==bridge.SourceMesh,"Bridge physical source changed");
                if(pond!=null&&pond.OriginalGroundMesh!=null){Need(mesh==pond.OriginalGroundMesh&&(filter.sharedMesh==mesh||pond.PondGroundMesh!=null&&filter.sharedMesh==pond.PondGroundMesh),"Unknown pond original/physical relation");producer+=" + RoaLairGroundCut retained physical original";}
                else Need(filter.sharedMesh==mesh,"Unrecognized visual/physical mesh replacement");
                Need(AssetDatabase.GetAssetPath(mesh)==pin.groundAssetPath&&AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh,out string guid,out long localId)&&guid==pin.groundGuid&&localId==pin.groundLocalId,"Exact physical ground GUID/localID binding differs");
                var actual=owner.localToWorldMatrix;var copied=Matrix4x4.TRS(owner.position,owner.rotation,owner.lossyScale);for(int i=0;i<16;i++)Need(Mathf.Abs(actual[i]-copied[i])<=.00001f,"Unsupported sheared ground frame; no approximation");fixture=new GameObject("Isolated native ground measurement");fixture.transform.SetPositionAndRotation(owner.position,owner.rotation);fixture.transform.localScale=owner.lossyScale;
                collider=fixture.AddComponent<MeshCollider>();collider.sharedMesh=mesh;collider.convex=false;collider.isTrigger=false;collider.enabled=true;Physics.SyncTransforms();
                top=collider.bounds.max.y+10;length=Mathf.Max(20,collider.bounds.size.y+20);
            }
            public bool Sample(float x,float z,out float height,out float slope)
            {
                height=slope=float.NaN;if(!collider.Raycast(new Ray(new Vector3(x,top,z),Vector3.down),out var hit,length))return false;
                height=hit.point.y;var n=hit.normal;slope=Mathf.Abs(n.y)>.000001f?new Vector2(n.x,n.z).magnitude/Mathf.Abs(n.y):float.PositiveInfinity;return float.IsFinite(height)&&float.IsFinite(slope);
            }
            public void Dispose(){if(fixture!=null){fixture.SetActive(false);Object.Destroy(fixture);}}
        }
        static float Radius(JObject model)
        {
            var prefab=Resources.Load<GameObject>(model.Value<string>("resource"));Need(prefab!=null&&prefab.transform.localScale==Vector3.one,"Imported lair absent or resized");float radius=0;int count=0;
            foreach(var f in prefab.GetComponentsInChildren<MeshFilter>(true))foreach(var v in Positions(f.sharedMesh)){var q=prefab.transform.InverseTransformPoint(f.transform.TransformPoint(v));radius=Mathf.Max(radius,new Vector2(q.x,q.z).magnitude);count++;}
            Need(count>0&&radius>0,"Native lair footprint missing");return Mathf.Ceil(radius);
        }
        static JObject GroundProof(NativeGround ground,JObject site,JObject model,float radius,Transform root)
        {
            float x=site.Value<float>("x"),z=site.Value<float>("z");int missing=0,samples=0;float delta=0,slope=0;
            Need(ground.Sample(x,z,out var center,out _),"No actual center ground triangle");
            for(float dx=-radius;dx<=radius;dx+=2)for(float dz=-radius;dz<=radius;dz+=2)if(dx*dx+dz*dz<=radius*radius){samples++;if(!ground.Sample(x+dx,z+dz,out var h,out var s)){missing++;continue;}delta=Mathf.Max(delta,Mathf.Abs(h-center));slope=Mathf.Max(slope,s);}
            int exitMissing=0;float exitSlope=0;var spawn=model["spawn"];var guard=model["guard"];for(int i=0;i<=10;i++){float t=i/10f;var p=root.TransformPoint(new Vector3(Mathf.Lerp(spawn.Value<float>("x"),guard.Value<float>("x"),t),0,Mathf.Lerp(spawn.Value<float>("z"),guard.Value<float>("z"),t)));if(!ground.Sample(p.x,p.z,out _,out var s))exitMissing++;else exitSlope=Mathf.Max(exitSlope,s);}
            bool pass=missing==0&&exitMissing==0&&delta<=.8f&&slope<=.3f&&exitSlope<=.5f&&Mathf.Abs(root.position.y-center)<=.005f;
            return new JObject{["status"]=pass?"PASS":"FAIL",["source"]="independent fixture MeshCollider.Raycast on bound saved walking source",["producer"]=ground.producer,["meshName"]=ground.mesh.name,["meshVertices"]=ground.mesh.vertexCount,["footprintRadius"]=radius,["sampleStepMetres"]=2,["samples"]=samples,["missingSamples"]=missing,["centerHeight"]=center,["rootHeight"]=root.position.y,["maxObservedGroundDelta"]=delta,["maxObservedNormalSlope"]=slope,["exitSamples"]=11,["exitMissing"]=exitMissing,["exitMaxObservedNormalSlope"]=exitSlope,["nativeExitCollisionChecked"]=false,["continuousTriangleExtremaProved"]=false};
        }
        static JObject NativeDeadwoodReadOnly(KromkaPlacedObjectAuthoring marker)
        {
            var parts=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh!=null&&f.GetComponent<MeshRenderer>()?.enabled==true&&f.gameObject.activeInHierarchy).ToArray();
            Need(parts.Length==1,"Exact active native deadwood part required");var mesh=parts[0].sharedMesh;var real=Positions(mesh);Need(real.Length==490,"Actual deadwood vertex inventory differs");
            var flags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
            T Canonical<T>(string name){var field=typeof(RoaSectorSurface).GetField(name,flags);Need(field!=null&&field.IsInitOnly&&field.FieldType==typeof(T),"Canonical native deadwood binding differs: "+name);return (T)field.GetValue(null);}
            var tip=Canonical<Vector3>("DeadwoodNativeTipRaw");var ring=(Vector3[])Canonical<Vector3[]>("DeadwoodNativeRingRaw").Clone();var ringIndices=(int[])Canonical<int[]>("DeadwoodNativeRingIndices").Clone();Need(ring.Length==6&&ringIndices.Length==6,"Canonical native root ring differs");
            var indices=new List<int>();using(var acquired=MeshUtility.AcquireReadOnlyMeshData(mesh))for(int si=0;si<mesh.subMeshCount;si++)
            {
                var sub=acquired[0].GetSubMesh(si);Need(sub.topology==MeshTopology.Triangles,"Actual native deadwood topology differs");
                for(int j=0;j<sub.indexCount;j++){int at=sub.indexStart+j;int index=(mesh.indexFormat==IndexFormat.UInt16?acquired[0].GetIndexData<ushort>()[at]:(int)acquired[0].GetIndexData<uint>()[at])+sub.baseVertex;Need(index>=0&&index<real.Length,"Native deadwood index outside actual vertices");indices.Add(index);}
            }
            Need(indices.Count==714,"Actual native deadwood index inventory differs");string topologySHA;
            using(var stream=new MemoryStream()){using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true))foreach(int index in indices)writer.Write(index);topologySHA=SHA(stream.ToArray());}
            Need(topologySHA=="5647432902805635ad416cda1223c2567d8da5e288a4f863395dd1ac916349ab","Actual whole native deadwood topology/reference differs");Need((real[2]-tip).sqrMagnitude<=2.5e-9f,"Actual native deadwood tip differs");
            for(int i=0;i<6;i++){Need(ringIndices[i]>=0&&ringIndices[i]<real.Length,"Canonical root index outside actual vertices");Need((real[ringIndices[i]]-ring[i]).sqrMagnitude<=2.5e-9f,"Actual native deadwood root ring differs");}
            return new JObject{["status"]="PASS",["meshReadApi"]="UnityEditor.MeshUtility.AcquireReadOnlyMeshData",["vertices"]=real.Length,["indices"]=indices.Count,["wholeTopologySHA256"]=topologySHA,["canonicalTipAndSixRingPointsMatched"]=true};
        }
        static JObject TreeProof(Inputs input,JObject data,RoaUnityLocationScene location,Control control,JObject site)
        {
            var row=((JArray)data["objects"]).OfType<JObject>().Single(o=>o.Value<string>("id")==control.standingDeadwoodId);var r=row["rotation"];var s=row["scale"];var p=row["position"];var tags=(JArray)row["tags"];
            Need(row.Value<string>("model")=="deadwood"&&(row.Value<string>("prefab")??"deadwood")=="deadwood"&&string.IsNullOrEmpty(row.Value<string>("nativePrefab"))&&row.Value<string>("role")=="scenery"&&row.Value<string>("resourceType")=="wood"&&tags!=null&&new[]{"resource","wood","zone-kit"}.All(t=>tags.Values<string>().Contains(t)),"Unknown authored tree witness");
            Need((r?["x"]?.Value<float>()??0)==0&&(r?["z"]?.Value<float>()??0)==0&&Finite(r?["y"])&&Finite(s?["x"])&&Finite(s?["y"])&&Finite(s?["z"])&&s.Value<float>("x")>0&&s.Value<float>("x")==s.Value<float>("y")&&s.Value<float>("x")==s.Value<float>("z")&&new[]{"x","y","z"}.All(k=>Finite(p?[k])),"Unknown standing-tree frame");
            var marker=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Single(m=>m.StableObjectId==control.standingDeadwoodId);Need(marker.gameObject.activeInHierarchy&&Mathf.Abs(marker.transform.position.x-p.Value<float>("x"))<.001f&&Mathf.Abs(marker.transform.position.z-p.Value<float>("z"))<.001f,"Actual/current tree position differs");
            Need(RoaSectorSurface.TryNativeDeadwoodRootPoints(marker,null,out _,out _),"Native standing deadwood reference not verified");var actual=NativeDeadwoodReadOnly(marker);float distance=Vector2.Distance(new Vector2(site.Value<float>("x"),site.Value<float>("z")),new Vector2(marker.transform.position.x,marker.transform.position.z));Need(distance<=input.rules["species"]["gari_pack"].Value<float>("treeMaximum"),"Control tree remains outside unchanged threshold");
            return new JObject{["status"]="PASS",["id"]=control.standingDeadwoodId,["distanceMetres"]=distance,["nativeReference"]="SM_Env_Tree_Dead_01 exact full native root predicate",["authoredAndActualFrameMatched"]=true,["actualNativeMeshRead"]=actual};
        }
        static async void Capture()
        {
            var result=new JObject{["schema"]="roa.lairPlacementIsolatedCapture.v2",["status"]="FAIL",["fixture"]="scene construction; not gameplay or FPS",["nativeExitCollisionAccepted"]=false,["cases"]=new JArray()};string output=null;Inputs input=null;bool outputOwned=false;
            try
            {
                input=Read(SessionState.GetString(SessionPath,""),SessionState.GetString(SessionHash,""));output=input.request.outputDirectory;Directory.CreateDirectory(output);Need(!Directory.EnumerateFileSystemEntries(output).Any(),"Fresh output raced; preserve and refuse");outputOwned=true;
                NewBytes(Path.Combine(output,"request.json"),File.ReadAllBytes(input.requestPath));NewJson(Path.Combine(output,"running.json"),new JObject{["requestSHA256"]=input.requestSHA,["startedUtc"]=DateTime.UtcNow.ToString("O")});bool allAfter=true;
                foreach(string id in input.selected)
                {
                    var old=Anchor(input.before,id);var next=Anchor(input.after,id);var item=new JObject{["id"]=id,["locationId"]=next["locationId"],["speciesId"]=next["speciesId"],["role"]=input.request.captureIds.Contains(id)?"changed":"unmoved-taxonomy-control",["phases"]=new JArray()};((JArray)result["cases"]).Add(item);
                    Vector3 commonCenter=Vector3.zero,oldCenter=Vector3.zero,newCenter=Vector3.zero,contextCameraPosition=Vector3.zero;float commonSize=0,closeSize=0;bool cameraBound=false;
                    foreach(bool after in new[]{false,true})
                    {
                        string phase=after?"after":"before";var site=after?next:old;var catalog=after?input.after:input.before;string zone=site.Value<string>("locationId");var zp=input.request.zones.Single(z=>z.id==zone);var entry=new JObject{["phase"]=phase,["status"]="FAIL",["images"]=new JArray()};((JArray)item["phases"]).Add(entry);RoaLairSiteState root=null;NativeGround ground=null;
                        try
                        {
                            EditorSceneManager.LoadSceneInPlayMode(KromkaLocationSceneCatalog.ScenePath(zone),new LoadSceneParameters(LoadSceneMode.Single));await Awaitable.NextFrameAsync();var location=Object.FindObjectsByType<RoaUnityLocationScene>(FindObjectsSortMode.None).Single(l=>l.LocationId==zone);Need(location.GroundRenderer!=null,"Missing saved native ground");
                            ground=new NativeGround(location.GroundRenderer,zp);var json=Bound(ZoneData(input.repo,zone),zp.dataSHA256);json["alifeLairs"]=new JArray(catalog.OfType<JObject>().Where(a=>a.Value<string>("locationId")==zone&&a.Value<bool?>("enabled")!=false).Select(a=>a.DeepClone()));if(json["zone"]!=null)json["zone"]["lairs"]=json["alifeLairs"].DeepClone();var definition=json.ToObject<LocationDefinition>();
                            if(!cameraBound){bool oldSample=ground.Sample(old.Value<float>("x"),old.Value<float>("z"),out var oldY,out _),newSample=ground.Sample(next.Value<float>("x"),next.Value<float>("z"),out var newY,out _);Need(oldSample&&newSample,"Cannot bind common before/after camera");oldCenter=new Vector3(old.Value<float>("x"),oldY+1,old.Value<float>("z"));newCenter=new Vector3(next.Value<float>("x"),newY+1,next.Value<float>("z"));commonCenter=(oldCenter+newCenter)*.5f;closeSize=Mathf.Max(15,Radius(RoaLairModels.Find(site.Value<string>("speciesId")))+3);commonSize=Mathf.Max(35,(Vector3.Distance(oldCenter,newCenter)*.5f+closeSize+5)*1.1f);var contextDirection=new Vector3(3,30,-4).normalized;float contextDistance=Mathf.Max(commonSize*2+50,(ground.MaximumY-commonCenter.y+50)/contextDirection.y);contextCameraPosition=commonCenter+contextDirection*contextDistance;cameraBound=true;}
                            var painter=new GameObject("Isolated material repaint").AddComponent<RoaLocalTerrain>();painter.RepaintAuthoredGround(definition,location.GroundRenderer);Need(RoaZoneLairDressing.Build(definition,location.transform)>0,"No lairs constructed");await Awaitable.NextFrameAsync();Physics.SyncTransforms();root=location.GetComponentsInChildren<RoaLairSiteState>().Single(s=>s.name.EndsWith("_"+id,StringComparison.Ordinal));var model=RoaLairModels.Find(site.Value<string>("speciesId"));Need(model!=null,"Imported theme absent");float radius=Radius(model);var expected=input.audit["cases"].OfType<JObject>().Single(c=>c.Value<string>("id")==id).Value<float>("footprintRadius");Need(radius==expected,"Actual imported radius differs from independent constraint audit");
                            var native=root.transform.Cast<Transform>().Single(t=>t.name=="NativeLair_"+model.Value<string>("id"));var imported=Resources.Load<GameObject>(model.Value<string>("resource"));Need(native.gameObject.activeInHierarchy&&native.localScale==Vector3.one&&native.GetComponentsInChildren<MeshFilter>(true).Count(f=>f.sharedMesh!=null)==imported.GetComponentsInChildren<MeshFilter>(true).Count(f=>f.sharedMesh!=null),"Actual imported native instance missing, resized or incomplete");entry["actualNativeInstance"]=new JObject{["status"]="PASS",["name"]=native.name,["localScale"]=new JArray(native.localScale.x,native.localScale.y,native.localScale.z)};
                            entry["nativeGround"]=GroundProof(ground,site,model,radius,root.transform);entry["clearedDecorations"]=root.ClearedDecorations;
                            var snapshot=new JArray(((JArray)json["alifeLairs"]).OfType<JObject>().Select(a=>new JObject{["id"]=a["id"],["speciesId"]=a["speciesId"],["x"]=a["x"],["z"]=a["z"],["yawDegrees"]=a["yawDegrees"]??new JValue(RoaLairModels.Yaw(a.Value<string>("id"))),["active"]=true}));RoaLairModelState.ApplySites(snapshot);await Awaitable.NextFrameAsync();Need(location.GetComponentsInChildren<RoaLairSiteState>().Length==snapshot.Count,"Duplicate/missing lairs after unchanged authoritative snapshot");Need(root!=null&&Mathf.Abs(root.transform.position.x-site.Value<float>("x"))<.001f&&Mathf.Abs(root.transform.position.z-site.Value<float>("z"))<.001f,"Snapshot moved the requested site");entry["samePlacementSnapshot"]="PASS";
                            var control=input.request.unmovedTaxonomyControls.SingleOrDefault(c=>c.id==id);if(control!=null)entry["standingDeadwood"]=TreeProof(input,json,location,control,site);
                            entry["status"]=entry["nativeGround"].Value<string>("status");
                        }
                        catch(Exception e){entry["error"]=e.ToString();Debug.LogWarning("[ISOLATED LAIR "+phase+"] "+id+": "+e.Message);}
                        // Known BEFORE geometry failures are evidence, not an abort. AFTER must pass.
                        try
                        {
                            Need(cameraBound,"No common camera frame available");foreach(var c in Object.FindObjectsByType<Camera>(FindObjectsSortMode.None))c.enabled=false;foreach(var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))l.enabled=false;
                            var camera=new GameObject("Isolated comparison camera").AddComponent<Camera>();camera.orthographic=true;camera.nearClipPlane=.05f;camera.farClipPlane=2000;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.24f,.28f,.29f);var light=new GameObject("Isolated comparison sunlight").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.25f;light.transform.rotation=Quaternion.Euler(48,-35,0);
                            foreach(string view in new[]{"context","old-locus-close","new-locus-close"})foreach(var size in new[]{new Vector2Int(1280,720),new Vector2Int(896,414)}){var center=view=="context"?commonCenter:view=="old-locus-close"?oldCenter:newCenter;camera.orthographicSize=view=="context"?commonSize:closeSize;camera.transform.position=view=="context"?contextCameraPosition:center+new Vector3(35,42,-50).normalized*(camera.orthographicSize*2+50);camera.transform.LookAt(center);string file=id+"-"+phase+"-"+view+"-"+size.x+"x"+size.y+".png";Render(camera,size,Path.Combine(output,file));((JArray)entry["images"]).Add(new JObject{["file"]=file,["sha256"]=Hash(Path.Combine(output,file)),["view"]=view,["width"]=size.x,["height"]=size.y,["orthographicSize"]=camera.orthographicSize,["cameraPosition"]=new JArray(camera.transform.position.x,camera.transform.position.y,camera.transform.position.z),["lookAt"]=new JArray(center.x,center.y,center.z)});}
                        }
                        catch(Exception e){entry["status"]="FAIL";entry["captureError"]=e.ToString();}
                        finally{ground?.Dispose();}
                        if(after&&entry.Value<string>("status")!="PASS")allAfter=false;
                    }
                }
                Need(Hash(input.requestPath)==input.requestSHA&&Hash(Path.Combine(input.repo,"data/kromka/open-world-alife.json"))==input.request.anchorsSHA256,"Request/current catalog drift during fixture");foreach(var z in input.request.zones)Need(Hash(ZoneData(input.repo,z.id))==z.dataSHA256&&Hash(FullAsset(input.repo,KromkaLocationSceneCatalog.ScenePath(z.id)))==z.sceneSHA256&&Hash(FullAsset(input.repo,z.groundAssetPath))==z.groundSHA256,"Saved input drift during fixture");ModelClosure(input);result["requestSHA256"]=input.requestSHA;result["beforeAnchorsSHA256"]=input.request.beforeCatalog.sha256;result["afterAnchorsSHA256"]=input.request.anchorsSHA256;result["constraintAuditSHA256"]=input.request.constraintAudit.sha256;result["globalChangedIds"]=new JArray(input.request.globalChangedIds);result["captureIds"]=new JArray(input.request.captureIds);result["graphicsDeviceType"]=SystemInfo.graphicsDeviceType.ToString();result["status"]=allAfter?"PASS_SELECTED_NATIVE_SAMPLES_AND_CAPTURE_ONLY":"FAIL";
            }
            catch(Exception e){result["error"]=e.ToString();Debug.LogException(e);}
            finally
            {
                if(outputOwned&&Directory.Exists(output))try{NewJson(Path.Combine(output,"report.json"),result);}catch(Exception e){Debug.LogException(e);result["status"]="FAIL";}
                SessionState.EraseString(SessionPath);SessionState.EraseString(SessionHash);EditorApplication.isPlaying=false;EditorApplication.delayCall+=()=>EditorApplication.Exit(result.Value<string>("status")=="PASS_SELECTED_NATIVE_SAMPLES_AND_CAPTURE_ONLY"?0:1);
            }
        }
        static void Render(Camera camera,Vector2Int size,string path)
        {
            var target=new RenderTexture(size.x,size.y,24);var image=new Texture2D(size.x,size.y,TextureFormat.RGB24,false);var previous=RenderTexture.active;
            try{camera.aspect=(float)size.x/size.y;camera.targetTexture=target;camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,size.x,size.y),0,0);image.Apply();NewBytes(path,image.EncodeToPNG());}
            finally{camera.targetTexture=null;RenderTexture.active=previous;Object.Destroy(target);Object.Destroy(image);}
        }
    }
}
#endif
