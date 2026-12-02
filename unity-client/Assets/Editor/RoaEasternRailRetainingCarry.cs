#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using Kromka;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static RealmOfAshes.World.RoaSolvedDryRoadRetaining;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Transfers an existing accepted retaining product only when the
    /// current real indexed ground and all its construction operands are literal.
    /// The original full-audit identity and capture identity are retained.</summary>
    public static class RoaEasternRailRetainingCarry
    {
        static string Work=>Environment.GetEnvironmentVariable("ROA_EAST_RAIL_WORK");
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Rail retaining carry: "+message);}
        static JObject Read(string path)=>JObject.Parse(File.ReadAllText(path));
        static T Copy<T>(T value)=>JsonUtility.FromJson<T>(JsonUtility.ToJson(value));
        static void PreserveBytes(string path,byte[] bytes)
        {
            if(File.Exists(path)){Need(File.ReadAllBytes(path).SequenceEqual(bytes),"immutable original archive changed "+path);return;}
            using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write))stream.Write(bytes,0,bytes.Length);
        }
        static string FullRenderHash(Mesh mesh)=>Hash(w=>
        {
            Text(w,"roa.exactRenderedMeshBuffers.v1");w.Write(mesh.vertexCount);w.Write((int)mesh.indexFormat);w.Write(mesh.vertexBufferCount);
            using(var acquired=Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var data=acquired[0];
                for(int stream=0;stream<mesh.vertexBufferCount;stream++)
                {
                    w.Write(mesh.GetVertexBufferStride(stream));var bytes=data.GetVertexData<byte>(stream);w.Write(bytes.Length);for(int i=0;i<bytes.Length;i++)w.Write(bytes[i]);
                }
            }
            var attributes=mesh.GetVertexAttributes();w.Write(attributes.Length);foreach(var a in attributes){w.Write((int)a.attribute);w.Write((int)a.format);w.Write(a.dimension);w.Write(a.stream);}
            w.Write(mesh.subMeshCount);for(int i=0;i<mesh.subMeshCount;i++){w.Write((int)mesh.GetTopology(i));var indices=mesh.GetIndices(i);w.Write(indices.Length);foreach(int at in indices)w.Write(at);var sub=mesh.GetSubMesh(i);w.Write(sub.baseVertex);w.Write(sub.firstVertex);w.Write(sub.vertexCount);Vectors(w,new[]{sub.bounds.center,sub.bounds.extents});}
            Vectors(w,new[]{mesh.bounds.center,mesh.bounds.extents});var poses=mesh.bindposes;w.Write(poses.Length);foreach(var m in poses)for(int i=0;i<16;i++)w.Write(m[i]);
        });
        static void WriteImmutable(string asset,string text)
        {
            if(File.Exists(asset)){Need(File.ReadAllText(asset)==text,"immutable successor already differs "+asset);return;}
            Directory.CreateDirectory(Path.GetDirectoryName(asset));File.WriteAllText(asset,text,new System.Text.UTF8Encoding(false));AssetDatabase.ImportAsset(asset,ImportAssetOptions.ForceSynchronousImport);
            Need(AssetDatabase.LoadAssetAtPath<TextAsset>(asset)?.text==text,"successor import differs");
        }
        static string AssetId(Object asset)
        {
            string guid=null;long id=0;Need(asset!=null&&AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset,out guid,out id),"unpersisted accepted scene asset");return guid+":"+id;
        }
        static JArray Matrix(Transform t)=>JArray.FromObject(Enumerable.Range(0,16).Select(i=>t.localToWorldMatrix[i]).ToArray());
        static JObject MaterialProof(Material material)
        {
            string path=AssetDatabase.GetAssetPath(material),id=AssetId(material),text=File.ReadAllText(path);
            var headers=System.Text.RegularExpressions.Regex.Matches(text,@"(?m)^--- !u!21 &"+System.Text.RegularExpressions.Regex.Escape(id.Split(':')[1])+@"(?: stripped)?\r?$");
            Need(headers.Count==1,"exact unique serialized material document required");int start=headers[0].Index,end=text.IndexOf("--- !u!",start+headers[0].Length,StringComparison.Ordinal);
            string body=text.Substring(start,end<0?text.Length-start:end-start).Replace("\r\n","\n");
            body=System.Text.RegularExpressions.Regex.Replace(body,@"\A--- !u!21 &[^\n]+\n","");
            body=System.Text.RegularExpressions.Regex.Replace(body,@"(?m)^  m_Name:.*\n","");
            var dependencies=material.GetTexturePropertyNames().Select(n=>material.GetTexture(n)).Where(t=>t!=null).Cast<Object>().Append(material.shader)
                .Select(AssetDatabase.GetAssetPath).Distinct().OrderBy(p=>p,StringComparer.Ordinal).Select(p=>new JObject{["path"]=p,["hash"]=AssetDatabase.GetAssetDependencyHash(p).ToString()});
            return new JObject{["id"]=id,["assetPath"]=path,["bytesSHA256"]=BytesHash(File.ReadAllBytes(path)),["dependencyHash"]=AssetDatabase.GetAssetDependencyHash(path).ToString(),["serializedBodySHA256"]=BytesHash(new System.Text.UTF8Encoding(false).GetBytes(body)),["shaderAndTextureDependencies"]=new JArray(dependencies)};
        }
        static JObject SavedOperands(RoaUnityLocationScene location,Mesh acceptedRender)
        {
            var ground=location.GroundRenderer;var filter=ground.GetComponent<MeshFilter>();var collider=ActualCollider(ground.gameObject);
            Need(filter?.sharedMesh!=null&&collider?.sharedMesh!=null,"saved MF/MC ground missing");
            var retain=location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh==acceptedRender).ToArray();Need(retain.Length==1,"one original accepted retaining renderer required");
            JObject Part(MeshFilter mf)
            {
                var renderer=mf.GetComponent<MeshRenderer>();var mc=ActualCollider(mf.gameObject);
                Need(renderer!=null&&mc!=null,"accepted visible/collision pair missing");
                return new JObject{["nativeMeshHash"]=MeshHash(mf.sharedMesh.vertices,mf.sharedMesh.triangles),["colliderMeshHash"]=MeshHash(mc.sharedMesh.vertices,mc.sharedMesh.triangles),
                    ["fullRenderContentHash"]=FullRenderHash(mf.sharedMesh),["meshAssetId"]=AssetId(mf.sharedMesh),["meshAssetPath"]=AssetDatabase.GetAssetPath(mf.sharedMesh),["colliderAssetId"]=AssetId(mc.sharedMesh),
                    ["worldMatrix"]=Matrix(mf.transform),["rendererEnabled"]=renderer.enabled,["colliderEnabled"]=mc.enabled,["isTrigger"]=mc.isTrigger,["convex"]=mc.convex,["cookingOptions"]=(int)mc.cookingOptions,["active"]=mf.gameObject.activeInHierarchy,
                    ["layer"]=mf.gameObject.layer,["contactOffset"]=mc.contactOffset,["physicsMaterialId"]=mc.sharedMaterial==null?null:AssetId(mc.sharedMaterial),
                    ["materials"]=new JArray(renderer.sharedMaterials.Select(MaterialProof))};
            }
            var water=new JArray();foreach(var mf in location.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.IndexOf("Water",StringComparison.OrdinalIgnoreCase)>=0&&f.sharedMesh!=null))
            {
                var renderer=mf.GetComponent<MeshRenderer>();if(renderer==null)continue;
                water.Add(new JObject{["name"]=mf.name,["meshHash"]=MeshHash(mf.sharedMesh.vertices,mf.sharedMesh.triangles),["fullRenderContentHash"]=FullRenderHash(mf.sharedMesh),["meshAssetId"]=AssetId(mf.sharedMesh),["worldMatrix"]=Matrix(mf.transform),["active"]=mf.gameObject.activeInHierarchy,["enabled"]=renderer.enabled,
                    ["materials"]=new JArray(renderer.sharedMaterials.Select(MaterialProof))});
            }
            return new JObject{["ground"]=Part(filter),["retaining"]=Part(retain[0]),["water"]=water};
        }
        static MeshCollider ActualCollider(GameObject root)=>root.GetComponents<MeshCollider>().Single(c=>c.enabled&&c.gameObject.activeInHierarchy&&!c.isTrigger);
        public static void Run()
        {
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Edit mode required");
                var request=Read(Work+"/retaining-carry-request.json");
                Need(request.Value<string>("schema")=="roa.easternRailRetainingCarryRequest.v1","unknown request");
                string catalogFile="../data/kromka/sector-surfaces.json";
                Need(BytesHash(File.ReadAllBytes(catalogFile))==request.Value<string>("catalogSHA256"),"catalog changed before carry");
                RoaRuntimeSectorCatalogBuild.PreparePlayCatalog();RoaSectorSurface.ReloadAuthoredCatalog();var catalog=new RoaRuntimeSectorCatalog();
                var output=new JArray();var retired=new JArray();Directory.CreateDirectory(Work+"/retaining-originals");
                foreach(JObject row in (JArray)request["retiredEmpty"])
                {
                    var old=RoaFiniteRoadFormation.DecodeCatalog(new JObject{["profiles"]=new JArray(row["beforeProfile"].DeepClone())}.ToString()).Single();
                    Need(old.zoneId=="z_14_10","unreviewed empty product owner");var current=catalog.Find(old.locationId);var empty=old.solvedDryRoadRetainingMeshes.Single();
                    Need(empty.bakedPieceCount==0&&!HasRecipe(current)&&(current.solvedDryRoadRetainingMeshes?.Length??0)==0,"unreviewed empty product retirement");
                    var mesh=Resources.Load<Mesh>(RenderResourceKey(old,empty.renderMeshHash));Need(mesh!=null&&mesh.vertexCount==0&&mesh.GetIndexCount(0)==0,"retired product is not actually empty");
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(old.locationId));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    Need(!location.GetComponentsInChildren<MeshFilter>(true).Any(f=>f.sharedMesh==mesh),"retired product still has a scene renderer");
                    retired.Add(new JObject{["zoneId"]=old.zoneId,["status"]="PASS_EMPTY_RETIRED",["visibleRendererCount"]=0,["actualRenderVertexCount"]=mesh.vertexCount});
                }
                foreach(JObject row in (JArray)request["owners"])
                {
                    string zone=row.Value<string>("zoneId");Need(zone=="z_10_07"||zone=="z_15_10","unreviewed carry owner");
                    Need(row.Value<bool>("acceptedAuthorityRecoveredFromImmutableBinding")&&!row.Value<bool>("originalFullAuditProfileAvailable"),"explicit original acceptance context required");
                    var old=RoaFiniteRoadFormation.DecodeCatalog(new JObject{["profiles"]=new JArray(row["acceptedProfileContext"].DeepClone())}.ToString()).Single();var current=catalog.Find(old.locationId);
                    Need(current!=null&&current.zoneId==zone,"current owner missing");
                    Need(JsonUtility.ToJson(old.dryRoadCutRetaining)==JsonUtility.ToJson(current.dryRoadCutRetaining),"source retaining recipe changed");
                    Need(old.waterVertices.Length==current.waterVertices.Length&&old.waterVertices.Zip(current.waterVertices,(a,b)=>a.x==b.x&&a.h==b.h&&a.z==b.z&&a.g==b.g).All(equal=>equal)&&old.waterIndices.SequenceEqual(current.waterIndices),"source water changed");
                    var original=old.solvedDryRoadRetainingMeshes.Single();Need(original.deliverySchema==BakedDeliverySchema,"original product is not a baked compact delivery");
                    Need(JsonUtility.ToJson(current.solvedDryRoadRetainingMeshes.Single())==JsonUtility.ToJson(original),"original compact changed before carry");
                    string oldIndexPath="Assets/Resources/"+BindingResourceKey(old)+".json";Need(oldIndexPath==row.Value<string>("originalBindingAsset"),"original binding epoch differs from pinned acceptance context");
                    var oldIndexText=AssetDatabase.LoadAssetAtPath<TextAsset>(oldIndexPath);Need(oldIndexText!=null&&BytesHash(oldIndexText.bytes)==row.Value<string>("originalBindingSHA256"),"original immutable binding absent/changed");
                    var index=JsonUtility.FromJson<ResourceBinding>(oldIndexText.text);var acceptedText=Resources.Load<TextAsset>(index.acceptanceResourceKey);Need(acceptedText!=null&&BytesHash(acceptedText.bytes)==index.acceptanceSHA256,"original manifest bytes changed");
                    var manifest=JsonUtility.FromJson<AcceptanceManifest>(acceptedText.text);var before=Resources.Load<Mesh>(index.beforeResourceKey);var render=Resources.Load<Mesh>(index.renderResourceKey);
                    Need(before!=null&&render!=null,"original accepted native assets absent");
                    Need(index.schema==ResourceBindingSchema&&index.ownerZoneId==zone&&index.recipeId==old.dryRoadCutRetaining.id&&index.sourceGroundHash==old.groundLattice.geometryHash&&index.sourceProfileHash==old.groundLattice.profileGeometryHash&&index.sourceCodeHash==old.groundLattice.codeHash,"original resource authority differs");
                    Need(index.acceptedGeometryHash==original.geometryHash&&index.beforeMeshHash==original.beforeMeshHash&&index.beforeResourceKey==BeforeResourceKey(old,original.beforeMeshHash)&&index.renderResourceKey==RenderResourceKey(old,original.renderMeshHash)&&index.renderMeshHash==original.renderMeshHash&&index.bakedPieceCount==original.bakedPieceCount,"original resource identity differs");
                    Need(index.acceptanceResourceKey==AcceptanceResourceKey(old,original.compactHeaderHash)&&index.nativeCaptureManifestSHA256==manifest.nativeCaptureManifestSHA256&&index.nativeCaptureManifestSHA256==original.afterCaptureSHA256,"original acceptance/capture identity differs");
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(old.locationId));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();Need(location!=null,"original saved scene absent");
                    var actual=ActualCollider(location.GroundRenderer.gameObject).sharedMesh;
                    ValidateBaked(old,old.dryRoadCutRetaining,original,before.vertices,before.triangles,actual.vertices,actual.triangles,manifest,render);
                    var snapshot=SavedOperands(location,render);
                    // The regular Native cache AND refined cells are consumed by
                    // the ordinary terrain mesh builder. Compare complete buffers.
                    var fresh=RoaSolvedDryRoadRetainingNativeStage.BuildActualGround(current,Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey));
                    try{Need(MeshHash(fresh.vertices,fresh.triangles)==MeshHash(actual.vertices,actual.triangles),"actual current indexed ground changed "+zone);}
                    finally{Object.DestroyImmediate(fresh);}
                    PreserveBytes(Work+"/retaining-originals/"+zone+"-compact.json",new System.Text.UTF8Encoding(false).GetBytes(JsonUtility.ToJson(original,true)));
                    PreserveBytes(Work+"/retaining-originals/"+zone+"-manifest.json",acceptedText.bytes);
                    PreserveBytes(Work+"/retaining-originals/"+zone+"-binding.json",oldIndexText.bytes);
                    // Mutate the already validated private request objects. A
                    // JsonUtility clone can round double coverage measurements.
                    var successor=original;successor.sourceGroundHash=current.groundLattice.geometryHash;successor.sourceProfileHash=current.groundLattice.profileGeometryHash;successor.compactHeaderHash=CompactHeaderHash(successor);
                    var accepted=manifest.entries.Single(a=>a.ownerZoneId==zone&&a.id==original.id);accepted.sourceGroundHash=successor.sourceGroundHash;accepted.sourceProfileHash=successor.sourceProfileHash;accepted.acceptedCompactHeaderHash=successor.compactHeaderHash;accepted.acceptanceHash=AcceptanceHash(accepted);
                    var nextManifest=manifest;nextManifest.entries=new[]{accepted};
                    string key=AcceptanceResourceKey(current,successor.compactHeaderHash),path="Assets/Resources/"+key+".json";WriteImmutable(path,JsonUtility.ToJson(nextManifest,true));
                    index.sourceGroundHash=successor.sourceGroundHash;index.sourceProfileHash=successor.sourceProfileHash;index.sourceCodeHash=current.groundLattice.codeHash;index.acceptanceResourceKey=key;index.acceptanceSHA256=BytesHash(AssetDatabase.LoadAssetAtPath<TextAsset>(path).bytes);
                    WriteImmutable("Assets/Resources/"+BindingResourceKey(current)+".json",JsonUtility.ToJson(index,true));
                    ValidateBaked(current,current.dryRoadCutRetaining,successor,before.vertices,before.triangles,actual.vertices,actual.triangles,nextManifest,render);
                    output.Add(new JObject{["zoneId"]=zone,["status"]="PASS_EXACT_PHYSICAL_CARRY",["originalAuditIdentity"]=original.geometryHash,["originalNativeCaptureIdentity"]=manifest.nativeCaptureManifestSHA256,["fullOldAuditFilesAvailable"]=false,["fullAuditRegenerated"]=false,
                        ["currentOriginalValidateBakedPassed"]=true,["acceptedAuthorityRecoveredFromImmutableBinding"]=true,["authoringLatticeAuthority"]=row["authoringLatticeAuthority"].DeepClone(),["originalFullAuditProfileAvailable"]=false,["originalCompactCanonicalSerialization"]=true,["originalManifestSHA256"]=BytesHash(acceptedText.bytes),["originalBindingSHA256"]=BytesHash(oldIndexText.bytes),["actualSavedOperands"]=snapshot,["originalBindingFile"]=oldIndexPath,["successorBindingKey"]=BindingResourceKey(current),["compactCanonicalJson"]=JsonUtility.ToJson(successor),["compact"]=JObject.Parse(JsonUtility.ToJson(successor)),["protectedResourceBatch"]="HOLD"});
                }
                Need(BytesHash(File.ReadAllBytes(catalogFile))==request.Value<string>("catalogSHA256"),"catalog changed during carry");
                File.WriteAllText(Work+"/retaining-carry.json",new JObject{["schema"]="roa.easternRailRetainingCarry.v1",["status"]="PASS",["catalogSHA256"]=request["catalogSHA256"],["owners"]=output,["retiredEmptyProducts"]=retired}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){File.WriteAllText(Work+"/retaining-carry-error.txt",error.ToString());Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);}
        }
        public static void VerifySaved(RoaUnityLocationScene location,RoaSectorSurface.Profile profile)
        {
            if(profile.zoneId!="z_10_07"&&profile.zoneId!="z_15_10")return;
            string proof=Work+"/retaining-carry.json";Need(File.Exists(proof),"mandatory carry proof absent "+profile.zoneId);
            var row=((JArray)Read(proof)["owners"]).OfType<JObject>().SingleOrDefault(q=>q.Value<string>("zoneId")==profile.zoneId);Need(row!=null,"mandatory carry owner absent "+profile.zoneId);
            Need(JsonUtility.ToJson(profile.solvedDryRoadRetainingMeshes.Single())==row.Value<string>("compactCanonicalJson"),"current compact differs from the carried product");
            var mesh=Resources.Load<Mesh>(RenderResourceKey(profile,profile.solvedDryRoadRetainingMeshes.Single().renderMeshHash));
            var expected=(JObject)row["actualSavedOperands"].DeepClone();
            // Use the same lossless Float32 JSON representation as the persisted
            // receipt; comparing a live JValue(float) with JValue(double) would
            // otherwise reject e.g. unchanged contactOffset=0.01f.
            var actual=JObject.Parse(SavedOperands(location,mesh).ToString());var relocated=new JArray();
            string generated="Assets/Art/Kromka/SectorSurfaces/"+profile.locationId+".asset";
            foreach(string part in new[]{"ground","retaining"})
            {
                var a=(JObject)expected[part];var b=(JObject)actual[part];
                if(part=="ground"&&a.Value<string>("meshAssetPath")==generated&&b.Value<string>("meshAssetPath")==generated)
                    foreach(string key in new[]{"meshAssetId","colliderAssetId"})if(a.Value<string>(key)!=b.Value<string>(key))
                    {Need(a.Value<string>(key).Split(':')[0]==b.Value<string>(key).Split(':')[0],"generated mesh GUID changed");relocated.Add(part+"/"+key);a.Remove(key);b.Remove(key);}
                var ma=(JArray)a["materials"];var mb=(JArray)b["materials"];Need(ma.Count==mb.Count,"material count changed");
                for(int i=0;i<ma.Count;i++)if(!JToken.DeepEquals(ma[i],mb[i])&&ma[i].Value<string>("assetPath")==generated&&mb[i].Value<string>("assetPath")==generated)
                {
                    Need(ma[i].Value<string>("id").Split(':')[0]==mb[i].Value<string>("id").Split(':')[0],"generated material GUID changed");
                    Need(ma[i]["serializedBodySHA256"]!=null&&JToken.DeepEquals(ma[i]["serializedBodySHA256"],mb[i]["serializedBodySHA256"])&&JToken.DeepEquals(ma[i]["shaderAndTextureDependencies"],mb[i]["shaderAndTextureDependencies"]),"generated material properties or dependencies changed");
                    foreach(string key in new[]{"id","bytesSHA256","dependencyHash"}){((JObject)ma[i]).Remove(key);((JObject)mb[i]).Remove(key);}relocated.Add(part+"/material/"+i);
                }
            }
            File.WriteAllText(Work+"/retaining-saved-operands-"+profile.zoneId+".json",new JObject{["expected"]=expected,["actual"]=actual}.ToString());
            Need(JToken.DeepEquals(expected,actual),"saved renderer/collider/material/transform/water operands changed "+profile.zoneId);
            File.WriteAllText(Work+"/retaining-saved-"+profile.zoneId+".json",new JObject{["status"]="PASS",["actualPhysicalOperandsLiteral"]=true,["generatedAssetHandleRelocations"]=relocated,["zoneId"]=profile.zoneId}.ToString());
        }
    }
}
#endif
