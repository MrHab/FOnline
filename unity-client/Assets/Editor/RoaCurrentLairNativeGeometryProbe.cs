#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Measures the actual runtime lair constructor on saved terrain. This is source
    // geometry evidence; a changed soil field still needs a fresh native contact run.
    [InitializeOnLoad]
    public static class RoaCurrentLairNativeGeometryProbe
    {
        const string Pending="RoaCurrentLairNativeGeometryProbe.Pending";
        static RoaCurrentLairNativeGeometryProbe()
        {
            EditorApplication.playModeStateChanged+=state=>
            {
                if(state!=PlayModeStateChange.EnteredPlayMode||!SessionState.GetBool(Pending,false))return;
                SessionState.SetBool(Pending,false);Capture();
            };
        }
        static void Need(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
        static string Hash(byte[] bytes){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static string HashFile(string file)=>Hash(File.ReadAllBytes(file));
        static string ProjectAssetFile(string asset)=>Path.GetFullPath(Path.Combine(Application.dataPath,"..",asset));
        static HashSet<string> PacketAssetRoots(string file,string expectedSchema)
        {
            var roots=new HashSet<string>(StringComparer.Ordinal);
            var properties=new HashSet<string>(new[]{"meshAsset","mappedImportedPrefabAsset","municipalNativePrefabAsset","cisternTemplatePrefabAsset","importedPrefabAsset","asset"},StringComparer.Ordinal);
            string schema=null;
            using(var input=File.OpenText(file))using(var reader=new JsonTextReader(input))
            {
                while(reader.Read())
                {
                    if(reader.TokenType!=JsonToken.PropertyName)continue;
                    string property=(string)reader.Value;
                    if(property!="schema"&&!properties.Contains(property))continue;
                    Need(reader.Read(),"Truncated historical native packet "+file);
                    if(reader.TokenType!=JsonToken.String)continue;
                    string value=(string)reader.Value;
                    if(property=="schema"&&schema==null)schema=value;
                    else if((value.StartsWith("Assets/",StringComparison.Ordinal)||value.StartsWith("Packages/",StringComparison.Ordinal))&&property!="schema")roots.Add(value);
                }
            }
            Need(schema==expectedSchema&&roots.Count>0,"Wrong or empty historical native packet "+file);
            return roots;
        }
        static Dictionary<string,string> HistoricBindings(string file)
        {
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            using(var input=File.OpenText(file))using(var reader=new JsonTextReader(input))
            {
                while(reader.Read())if(reader.TokenType==JsonToken.PropertyName&&(string)reader.Value=="bindings")break;
                Need(reader.TokenType==JsonToken.PropertyName&&reader.Read()&&reader.TokenType==JsonToken.StartArray,"Missing historical binding array");
                while(reader.Read()&&reader.TokenType!=JsonToken.EndArray)
                {
                    Need(reader.TokenType==JsonToken.StartObject,"Malformed historical binding row");
                    var row=JObject.Load(reader);string fileName=row.Value<string>("file"),digest=row.Value<string>("sha256");
                    Need(!string.IsNullOrWhiteSpace(fileName)&&digest?.Length==64&&result.TryAdd(Path.GetFullPath(fileName),digest),"Duplicate or malformed historical bound file");
                }
            }
            Need(result.Count>1000,"Incomplete historical native bindings");return result;
        }
        static string DependencyFile(string asset)
        {
            if(asset.StartsWith("Assets/",StringComparison.Ordinal))return ProjectAssetFile(asset);
            Need(asset.StartsWith("Packages/",StringComparison.Ordinal),"Unexpected native package dependency "+asset);
            var package=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(asset);
            Need(package!=null&&asset.StartsWith("Packages/"+package.name+"/",StringComparison.Ordinal),"Unresolved native package "+asset);
            return Path.GetFullPath(Path.Combine(package.resolvedPath,asset.Substring(("Packages/"+package.name+"/").Length)));
        }
        static void CaptureStaticDependencyReview(JObject request,string repo)
        {
            var packets=request["historicalStaticPackets"] as JArray;
            Need(packets!=null&&packets.Count==3,"Three historical static native packets required");
            string destination=Path.GetFullPath(request.Value<string>("staticDependencyOutput"));
            string external=Path.GetFullPath("D:/FOnline-work-runtime/world-map-sync");
            Need(destination.StartsWith(external+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(destination),"Static dependency report must be new and external");
            var schemas=new Dictionary<string,string>(StringComparer.Ordinal){
                ["ordinary617"]="roa.urbanActualNativeBearingGeometry.v1",
                ["appearance11and83"]="roa.actualMunicipalAppearanceBodyGeometry.v1",
                ["wholeSource2314"]="roa.actualWholeFacilityNativeEnvelopes.v1"};
            var seen=new HashSet<string>(StringComparer.Ordinal);var reviews=new JArray();
            foreach(JObject packet in packets)
            {
                string kind=packet.Value<string>("kind"),output=Path.GetFullPath(packet.Value<string>("output")),bindingsFile=Path.GetFullPath(packet.Value<string>("bindingRequest"));
                Need(kind!=null&&schemas.ContainsKey(kind)&&seen.Add(kind),"Duplicate or unknown historical native packet");
                Need(HashFile(output)==packet.Value<string>("outputSHA256")&&HashFile(bindingsFile)==packet.Value<string>("bindingRequestSHA256"),"Historical native packet bytes changed "+kind);
                var roots=PacketAssetRoots(output,schemas[kind]);var bindings=HistoricBindings(bindingsFile);
                foreach(string root in roots)Need(File.Exists(DependencyFile(root)),"Historical imported native asset missing "+root);
                string[] dependencies=AssetDatabase.GetDependencies(roots.ToArray(),true);
                var rows=new JArray();int changed=0,unknown=0;
                foreach(string asset in dependencies.OrderBy(x=>x,StringComparer.Ordinal))
                {
                    if(asset.StartsWith("Resources/unity_builtin_extra",StringComparison.Ordinal)||asset.StartsWith("Library/unity default resources",StringComparison.Ordinal))continue;
                    string file=DependencyFile(asset);Need(File.Exists(file),"Missing current imported dependency "+asset);
                    string current=HashFile(file);bool bound=bindings.TryGetValue(file,out string old);
                    if(!bound)unknown++;else if(current!=old)changed++;
                    string meta=file+".meta";string metaCurrent=File.Exists(meta)?HashFile(meta):null;
                    string metaOld=null;bool metaBound=metaCurrent!=null&&bindings.TryGetValue(meta,out metaOld);
                    if(metaCurrent!=null){if(!metaBound)unknown++;else if(metaCurrent!=metaOld)changed++;}
                    rows.Add(new JObject{["asset"]=asset,["file"]=file,["guid"]=AssetDatabase.AssetPathToGUID(asset),
                        ["historicalSHA256"]=old,["currentSHA256"]=current,["metaHistoricalSHA256"]=metaBound?metaOld:null,
                        ["metaCurrentSHA256"]=metaCurrent,["historicallyBound"]=bound,["metaHistoricallyBound"]=metaCurrent==null||metaBound});
                }
                Need(HashFile(output)==packet.Value<string>("outputSHA256")&&HashFile(bindingsFile)==packet.Value<string>("bindingRequestSHA256"),"Historical native packet changed during dependency review "+kind);
                reviews.Add(new JObject{["kind"]=kind,["outputSHA256"]=packet["outputSHA256"],["bindingRequestSHA256"]=packet["bindingRequestSHA256"],
                    ["assetRoots"]=roots.Count,["dependencyRows"]=rows,["changedFileCount"]=changed,["unknownBoundFileCount"]=unknown});
            }
            Need(seen.SetEquals(schemas.Keys),"Historical native packet coverage incomplete");
            var report=new JObject{["schema"]="roa.currentStaticNativeDependencyReview.v1",["status"]="SOURCE_ASSET_GRAPH_ONLY",
                ["historicalPackets"]=reviews,["staticGeometryAccepted"]=false,["runtimeLairContactAccepted"]=false,
                ["note"]="The original native receipts keep their original compiled epoch; changed shader visuals and any changed import require separate causal review."};
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(output))writer.Write(report.ToString(Formatting.None));
        }
        static void CheckNativeModels(JObject request,string repo)
        {
            var rows=(JArray)request["nativeModels"];
            Need(rows!=null&&rows.Count==9,"Incomplete imported lair model request");
            var catalog=RoaLairModels.Source["lairs"] as JArray;
            Need(catalog!=null&&catalog.Count==9,"Current native lair catalog changed");
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(JObject item in rows)
            {
                string species=item.Value<string>("speciesId");
                Need(!string.IsNullOrWhiteSpace(species)&&seen.Add(species),"Duplicate imported lair species");
                var model=catalog.OfType<JObject>().SingleOrDefault(row=>row.Value<string>("speciesId")==species);
                Need(model!=null,"Unknown imported lair species "+species);
                string imported="Assets/Resources/"+model.Value<string>("resource")+".glb",raw=model.Value<string>("source");
                Need(imported==item.Value<string>("importedPath")&&raw==item.Value<string>("rawSourcePath")&&model.Value<string>("sha256")==item.Value<string>("rawSourceSHA256"),"Native lair source identity changed "+species);
                Need(AssetDatabase.AssetPathToGUID(imported)==item.Value<string>("importedGuid")
                    &&HashFile(ProjectAssetFile(imported))==item.Value<string>("importedSHA256")
                    &&HashFile(ProjectAssetFile(imported)+".meta")==item.Value<string>("importedMetaSHA256")
                    &&HashFile(Path.Combine(repo,raw))==item.Value<string>("rawSourceSHA256"),"Imported or raw lair model changed "+species);
            }
        }
        static long Bit(float value)=>unchecked((uint)BitConverter.SingleToInt32Bits(value));
        static JArray Vector(Vector3 v)=>new JArray(Bit(v.x),Bit(v.y),Bit(v.z));
        static JArray Matrix(Matrix4x4 m)
        {
            var values=new JArray();for(int r=0;r<4;r++)for(int c=0;c<4;c++)values.Add(Bit(m[r,c]));return values;
        }
        static int[][] Indices(Mesh mesh)
        {
            Need(mesh!=null,"Missing native mesh indices");
            var result=new int[mesh.subMeshCount][];
            using(var data=Mesh.AcquireReadOnlyMeshData(mesh))for(int i=0;i<mesh.subMeshCount;i++)
            {
                var sub=data[0].GetSubMesh(i);
                Need(sub.topology==MeshTopology.Triangles&&sub.indexCount%3==0,"Actual native mesh uses nontriangular topology");
                var values=new int[sub.indexCount];
                for(int j=0;j<values.Length;j++)
                {
                    int at=sub.indexStart+j;
                    values[j]=(mesh.indexFormat==UnityEngine.Rendering.IndexFormat.UInt16
                        ?data[0].GetIndexData<ushort>()[at]:(int)data[0].GetIndexData<uint>()[at])+sub.baseVertex;
                }
                result[i]=values;
            }
            return result;
        }
        static string Relative(Transform root,Transform child)
        {
            var segments=new Stack<string>();for(var p=child;p!=root;p=p.parent)
            {
                Need(p!=null,"Mesh part escaped lair model");segments.Push(p.name);
            }
            return string.Join("/",segments);
        }
        static JObject MeshPart(Transform root,Transform child,Mesh mesh,Mesh imported)
        {
            Need(mesh!=null&&imported!=null,"Missing current/imported lair mesh");
            var current=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh);
            var source=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(imported);
            Need(current.Length>0&&current.Length==source.Length,"Lair mesh vertices no longer match imported topology");
            Need(mesh.subMeshCount==imported.subMeshCount,"Lair submesh topology changed");
            string asset=AssetDatabase.GetAssetPath(imported);
            Need(!string.IsNullOrWhiteSpace(asset),"Imported lair source mesh has no bound asset");
            var triangles=new JArray();var actualIndices=Indices(mesh);var authoredIndices=Indices(imported);
            for(int i=0;i<mesh.subMeshCount;i++)
            {
                var actual=actualIndices[i];var authored=authoredIndices[i];
                Need(actual.SequenceEqual(authored),"Lair imported triangle topology changed");
                triangles.Add(new JArray(actual.Select(v=>new JValue(v))));
            }
            if(mesh!=imported)Need(mesh.name.EndsWith(" terrain contact",StringComparison.Ordinal)||mesh.name.EndsWith(" soil contact",StringComparison.Ordinal),
                "Unrecognized generated lair mesh producer");
            return new JObject{
                ["path"]=Relative(root,child),["meshAsset"]=asset,
                ["meshGuid"]=AssetDatabase.AssetPathToGUID(asset),["meshAssetSHA256"]=HashFile(ProjectAssetFile(asset)),
                ["currentGeneratedByKnownLairContactOrBlend"]=mesh!=imported,
                ["meshName"]=mesh.name,["partToWorldBits"]=Matrix(child.localToWorldMatrix),
                ["verticesBits"]=new JArray(current.Select(v=>Vector(v))),["submeshIndices"]=triangles,
                ["activeInHierarchy"]=child.gameObject.activeInHierarchy
            };
        }
        static string GroundHash(Mesh mesh)
        {
            Need(mesh!=null,"Missing saved lair ground mesh");
            var vertices=RoaDryRoadNativePhysicalCapture.NativePositionsForSemanticFixture(mesh);
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                writer.Write(vertices.Length);foreach(var v in vertices){writer.Write(BitConverter.SingleToInt32Bits(v.x));writer.Write(BitConverter.SingleToInt32Bits(v.y));writer.Write(BitConverter.SingleToInt32Bits(v.z));}
                var submeshes=Indices(mesh);writer.Write(submeshes.Length);foreach(var indices in submeshes){writer.Write(indices.Length);foreach(int index in indices)writer.Write(index);}
                return Hash(stream.ToArray());
            }
        }
        static JObject ColliderPart(Transform root,BoxCollider c)
        {
            return new JObject{["path"]=Relative(root,c.transform),["partToWorldBits"]=Matrix(c.transform.localToWorldMatrix),
                ["centerBits"]=Vector(c.center),["sizeBits"]=Vector(c.size),["enabled"]=c.enabled,
                ["activeInHierarchy"]=c.gameObject.activeInHierarchy,["isTrigger"]=c.isTrigger};
        }
        static JObject Site(RoaLairSiteState site,JObject anchor)
        {
            string id=anchor.Value<string>("id"),species=anchor.Value<string>("speciesId");
            Need(site.name.EndsWith(id,StringComparison.Ordinal),"Actual lair ID differs from source: "+id);
            var row=RoaLairModels.Find(species);Need(row!=null,"Unknown authored lair species "+species);
            var state=site.GetComponent<RoaLairModelState>();Need(state!=null,"Lair used fallback dressing instead of imported model: "+id);
            string resource=row.Value<string>("resource");var prefab=Resources.Load<GameObject>(resource);
            Need(prefab!=null,"Missing actual lair Resources prefab "+resource);
            string prefabAsset=AssetDatabase.GetAssetPath(prefab);Need(!string.IsNullOrWhiteSpace(prefabAsset),"Unbound lair prefab resource");
            var model=site.transform.Find("NativeLair_"+row.Value<string>("id"));Need(model!=null&&model.localScale==Vector3.one,"Lair imported scale changed "+id);
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string modelSource=Path.GetFullPath(Path.Combine(repo,row.Value<string>("source")));
            Need(HashFile(modelSource)==row.Value<string>("sha256"),"Imported lair source model changed "+id);
            float x=anchor.Value<float>("x"),z=anchor.Value<float>("z");
            Need(Mathf.Abs(site.transform.position.x-x)<.001f&&Mathf.Abs(site.transform.position.z-z)<.001f,"Actual lair anchor moved "+id);
            float yaw=anchor.Value<float?>("yawDegrees")??RoaLairModels.Yaw(id);
            Need(Mathf.Abs(Mathf.DeltaAngle(site.transform.eulerAngles.y,yaw))<.001f,"Actual lair yaw changed "+id);
            var parts=new JArray();
            foreach(var filter in model.GetComponentsInChildren<MeshFilter>(true))
            {
                string relative=Relative(model,filter.transform);
                Transform importedTransform=relative.Length==0?prefab.transform:prefab.transform.Find(relative);
                var imported=importedTransform?.GetComponent<MeshFilter>()?.sharedMesh;
                parts.Add(MeshPart(model,filter.transform,filter.sharedMesh,imported));
            }
            Need(parts.Count>0,"Actual lair has no mesh parts "+id);
            var colliders=site.GetComponentsInChildren<Collider>(true);
            Need(colliders.All(c=>c is BoxCollider),"Unknown runtime lair collider producer "+id);
            int expected=((JArray)row["collisionParts"]).Count;
            Need(colliders.Length==expected,"Actual lair blocker count differs from authored model "+id);
            var blockers=new JArray(colliders.Cast<BoxCollider>().Select(c=>ColliderPart(site.transform,c)));
            Need(blockers.OfType<JObject>().All(c=>c.Value<bool>("enabled")&&!c.Value<bool>("isTrigger")),"Runtime lair blocker is disabled or trigger "+id);
            return new JObject{["id"]=id,["speciesId"]=species,["sourceAnchor"]=(JObject)anchor.DeepClone(),
                ["resource"]=resource,["sourceModelSHA256"]=row.Value<string>("sha256"),
                ["importedPrefabAsset"]=prefabAsset,["importedPrefabGuid"]=AssetDatabase.AssetPathToGUID(prefabAsset),
                ["importedPrefabSHA256"]=HashFile(ProjectAssetFile(prefabAsset)),["rootLocalToWorldBits"]=Matrix(site.transform.localToWorldMatrix),
                ["contactVertices"]=state.ContactVertices,["meshParts"]=parts,["blockers"]=blockers,
                ["nativeContactAccepted"]=false};
        }
        [MenuItem("Realm of Ashes/Checks/Current lair native geometry")]
        public static void Run()
        {
            Need(Application.isBatchMode&&!EditorApplication.isPlayingOrWillChangePlaymode,"Use an idle owned batch editor");
            string file=Environment.GetEnvironmentVariable("ROA_LAIR_NATIVE_REQUEST");Need(!string.IsNullOrWhiteSpace(file)&&File.Exists(file),"Missing typed current lair request");
            var request=JObject.Parse(File.ReadAllText(file));
            Need(request.Value<string>("schema")=="roa.currentRuntimeLairNativeRequest.v1","Wrong runtime lair request");
            CaptureStaticDependencyReview(request,Path.GetFullPath(Path.Combine(Application.dataPath,"../..")));
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            SessionState.SetString("RoaCurrentLairNativeGeometryProbe.Request",Path.GetFullPath(file));
            SessionState.SetBool(Pending,true);EditorApplication.isPlaying=true;
        }
        // Keep Unity objects and the large per-vertex JSON tokens within one owner.
        // A completed owner is written before its scene is unloaded; the final
        // report streams those files without materializing all sites together.
        static async System.Threading.Tasks.Task<Tuple<string,int>> CaptureOwner(
            JObject owner,JObject[] all,string repo,string output)
        {
            string zone=owner.Value<string>("zoneId");
            string sourcePath=Path.Combine(repo,"data/zones/authored/"+zone+".json");
            Need(HashFile(sourcePath)==owner.Value<string>("sourceSHA256"),"Current lair authored source changed "+zone);
            string scenePath=KromkaLocationSceneCatalog.ScenePath(zone);
            Need(scenePath==owner.Value<string>("scenePath")&&HashFile(Path.Combine(repo,"unity-client",scenePath))==owner.Value<string>("sceneSHA256"),"Current lair saved scene changed "+zone);
            var expected=((JArray)owner["anchors"]).OfType<JObject>().ToArray();
            var actual=all.Where(a=>a.Value<string>("locationId")==zone).ToArray();
            Need(expected.Length==actual.Length&&expected.Length>0,"Current lair owner anchors missing "+zone);
            foreach(var item in expected)Need(actual.Count(a=>a.Value<string>("id")==item.Value<string>("id")&&JToken.DeepEquals(a,item))==1,"Actual source lair anchor changed "+zone);
            EditorSceneManager.LoadSceneInPlayMode(scenePath,new LoadSceneParameters(LoadSceneMode.Single));
            await Awaitable.NextFrameAsync();
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location?.GroundRenderer!=null,"Missing actual saved lair ground "+zone);
            JObject source=JObject.Parse(File.ReadAllText(sourcePath));source["alifeLairs"]=new JArray(actual.Select(a=>a.DeepClone()));
            if(source["zone"]!=null)source["zone"]["lairs"]=source["alifeLairs"].DeepClone();
            var definition=source.ToObject<LocationDefinition>();
            var painter=new GameObject("Lair geometry terrain").AddComponent<RoaLocalTerrain>();
            painter.InitializeAuthoredSurface(definition,null,location.GroundRenderer);
            var ground=location.GroundRenderer.GetComponent<MeshFilter>();Need(ground?.sharedMesh!=null,"Missing actual lair ground mesh "+zone);
            string before=GroundHash(ground.sharedMesh);
            Need(RoaZoneLairDressing.Build(definition,location.transform)==actual.Length,"Actual lair constructor omitted sites "+zone);
            await Awaitable.NextFrameAsync();Physics.SyncTransforms();
            var roots=location.GetComponentsInChildren<RoaLairSiteState>(true);
            Need(roots.Length==actual.Length,"Actual lair roots duplicated/omitted "+zone);
            var measured=new JArray();foreach(var anchor in actual)
            {
                var found=roots.Where(s=>s.name.EndsWith(anchor.Value<string>("id"),StringComparison.Ordinal)).ToArray();
                Need(found.Length==1,"Current lair root identity ambiguous "+anchor.Value<string>("id"));
                measured.Add(Site(found[0],anchor));
            }
            var cut=ground.GetComponent<RoaLairGroundCut>();
            var row=new JObject{["zoneId"]=zone,["sourceSHA256"]=owner["sourceSHA256"],
                ["sceneSHA256"]=owner["sceneSHA256"],["groundBeforeSHA256"]=before,
                ["groundAfterSHA256"]=GroundHash(ground.sharedMesh),["removedRenderTriangles"]=cut?.RemovedTriangles??0,
                ["sites"]=measured};
            string file=output+".owner-"+zone+".json";
            Need(!File.Exists(file),"Owner checkpoint already exists: "+zone);
            using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write))
            using(var text=new StreamWriter(stream))
            using(var writer=new JsonTextWriter(text)){row.WriteTo(writer);writer.Flush();}
            return Tuple.Create(file,actual.Length);
        }
        static void WriteFinal(string output,JObject result,IReadOnlyList<string> ownerFiles)
        {
            using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))
            using(var text=new StreamWriter(stream))
            using(var writer=new JsonTextWriter(text))
            {
                writer.WriteStartObject();
                foreach(var property in result.Properties())
                {
                    writer.WritePropertyName(property.Name);
                    if(property.Name=="owners")
                    {
                        writer.WriteStartArray();
                        foreach(string file in ownerFiles)
                            using(var input=File.OpenText(file))
                            using(var reader=new JsonTextReader(input))
                            {Need(reader.Read()&&reader.TokenType==JsonToken.StartObject,"Malformed lair owner checkpoint");writer.WriteToken(reader,true);}
                        writer.WriteEndArray();
                    }
                    else property.Value.WriteTo(writer);
                }
                writer.WriteEndObject();writer.Flush();
            }
        }
        static async void Capture()
        {
            string requestFile=SessionState.GetString("RoaCurrentLairNativeGeometryProbe.Request",null);
            string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            JObject result=new JObject{["schema"]="roa.currentRuntimeLairNativeGeometry.v1",["status"]="RUNNING",["owners"]=new JArray(),
                ["matrixLayout"]="row-major m[r,c], r=0..3 then c=0..3",["floatEncoding"]="unsigned uint32 IEEE754 binary32 bits",
                ["nativeContactAccepted"]=false,["worldAccepted"]=false,["savedSceneWritten"]=false};
            string output=null;
            var ownerFiles=new List<string>();
            try
            {
                var request=JObject.Parse(File.ReadAllText(requestFile));
                Need(request.Value<string>("schema")=="roa.currentRuntimeLairNativeRequest.v1","Wrong current lair request schema");
                output=Path.GetFullPath(request.Value<string>("output"));
                string external=Path.GetFullPath("D:/FOnline-work-runtime/world-map-sync");
                Need(output.StartsWith(external+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(output),"Lair output must be new and external");
                string anchorsFile=Path.Combine(repo,"data/kromka/open-world-alife.json");
                Need(HashFile(anchorsFile)==request.Value<string>("anchorsSHA256"),"Actual A-Life anchors changed");
                string catalogFile=Path.Combine(repo,"unity-client/Assets/Resources/RealmOfAshes/LairPresentation.json");
                Need(HashFile(catalogFile)==request.Value<string>("modelCatalogSHA256"),"Actual lair model catalog changed");
                CheckNativeModels(request,repo);
                var all=((JArray)JObject.Parse(File.ReadAllText(anchorsFile))["lairAnchors"]).OfType<JObject>().Where(a=>a.Value<bool?>("enabled")!=false).ToArray();
                var owners=(JArray)request["owners"];
                Need(owners!=null&&owners.Count==15,"Current lair request must cover exactly 15 scene owners");
                var seen=new HashSet<string>(StringComparer.Ordinal);int sites=0;
                foreach(JObject owner in owners)
                {
                    string zone=owner.Value<string>("zoneId");Need(seen.Add(zone),"Duplicate lair owner "+zone);
                    var saved=await CaptureOwner(owner,all,repo,output);
                    ownerFiles.Add(saved.Item1);sites+=saved.Item2;
                    // No per-owner mesh/scene/JToken reference survives CaptureOwner.
                    // Unload the captured scene before asking Unity to release assets.
                    var oldScene=SceneManager.GetActiveScene();
                    var empty=SceneManager.CreateScene("Lair capture release "+zone);
                    SceneManager.SetActiveScene(empty);
                    var unload=SceneManager.UnloadSceneAsync(oldScene);
                    if(unload!=null)while(!unload.isDone)await Awaitable.NextFrameAsync();
                    await Resources.UnloadUnusedAssets();GC.Collect();
                }
                Need(sites==17,"Current lair coverage omitted a live anchor");
                Need(HashFile(anchorsFile)==request.Value<string>("anchorsSHA256")&&HashFile(catalogFile)==request.Value<string>("modelCatalogSHA256"),"Runtime lair inputs changed during capture");
                CheckNativeModels(request,repo);
                foreach(JObject owner in owners)
                {
                    string zone=owner.Value<string>("zoneId"),source=Path.Combine(repo,"data/zones/authored/"+zone+".json");
                    Need(HashFile(source)==owner.Value<string>("sourceSHA256")&&HashFile(Path.Combine(repo,"unity-client",owner.Value<string>("scenePath")))==owner.Value<string>("sceneSHA256"),"Runtime lair owner changed during capture "+zone);
                }
                result["status"]="PASS";result["requestSHA256"]=HashFile(requestFile);result["sourceOwners"]=seen.Count;result["liveSites"]=sites;
                result["sourceOnly"]=true;result["postBPhysicalAccepted"]=false;
            }
            catch(Exception error){result["status"]="FAIL";result["error"]=error.ToString();Debug.LogException(error);}
            finally
            {
                try
                {
                    if(output!=null){Directory.CreateDirectory(Path.GetDirectoryName(output));WriteFinal(output,result,ownerFiles);}
                }
                catch(Exception error){Debug.LogException(error);result["status"]="FAIL";}
                EditorApplication.isPlaying=false;
                EditorApplication.delayCall+=()=>EditorApplication.Exit(result.Value<string>("status")=="PASS"?0:1);
            }
        }
    }
}
#endif
