#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Kromka.Authoring;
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
    public static partial class RoaPreparedSettlementGroundBaker
    {
        internal const string ScenePath="Assets/Scenes/Kromka/Locations/settlement.unity";
        internal const string Folder="Assets/Art/Kromka/PreparedGround/settlement";
        internal const string ReceiptPath=Folder+"/paint-receipt.json";
        internal const string ReceiptSchema="roa.preparedSettlementGround.v1";
        static readonly string[] Maps={"_BaseMap","_SurfaceMask","_RiverBankMask"};
        const BindingFlags StaticPrivate=BindingFlags.Static|BindingFlags.NonPublic;
        static void Need(bool pass,string message){if(!pass)throw new InvalidOperationException(message);}
        static string Digest(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static string Digest(byte[] bytes,int offset,int count){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes,offset,count)).Replace("-","").ToLowerInvariant();}
        static byte[] Bytes(Color32[] pixels){var b=new byte[pixels.Length*4];for(int i=0;i<pixels.Length;i++){int j=i*4;b[j]=pixels[i].r;b[j+1]=pixels[i].g;b[j+2]=pixels[i].b;b[j+3]=pixels[i].a;}return b;}
        static void Equal(byte[] a,byte[] b,string message){Need(a.Length==b.Length,message+" length");for(int i=0;i<a.Length;i++)if(a[i]!=b[i])throw new InvalidOperationException(message+" byte "+i);}
        static JObject TextureMetadata(Texture2D texture)=>new JObject{
            ["width"]=texture.width,["height"]=texture.height,["format"]=texture.format.ToString(),["mipCount"]=texture.mipmapCount,
            ["filter"]=texture.filterMode.ToString(),["wrapU"]=texture.wrapModeU.ToString(),["wrapV"]=texture.wrapModeV.ToString(),["wrapW"]=texture.wrapModeW.ToString(),
            ["aniso"]=texture.anisoLevel,["mipBias"]=texture.mipMapBias,["sRGB"]=texture.isDataSRGB,["readable"]=texture.isReadable};
        static string MipPath(string evidence,string label,string property,int mip)=>Path.Combine(evidence,label+"-"+property.TrimStart('_')+(mip==0?"":"-mip"+mip)+".rgba");
        static void CompareTexture(Texture2D texture,JObject row,string property,string evidence)
        {
            Need(texture!=null&&texture.isReadable,"Saved map must retain exact CPU evidence: "+property);
            Need(JToken.DeepEquals(row["textureMetadata"][property],TextureMetadata(texture)),"Saved texture metadata changed: "+property);
            for(int mip=0;mip<texture.mipmapCount;mip++)
                Equal(File.ReadAllBytes(MipPath(evidence,row.Value<string>("label"),property,mip)),Bytes(texture.GetPixels32(mip)),"Saved "+row.Value<string>("label")+property+" mip"+mip);
        }
        static string Identity(Object asset)
        {
            if(asset==null)return "null";
            Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset,out string guid,out long file),"Persistent native asset required: "+asset.name);
            return guid+":"+file;
        }
        static string Hierarchy(Transform t,Transform root)=>t==root?".":Hierarchy(t.parent,root)+"/"+t.GetSiblingIndex()+":"+t.name;
        static void V(BinaryWriter w,Vector3 v){w.Write(v.x);w.Write(v.y);w.Write(v.z);}
        static void Q(BinaryWriter w,Quaternion q){w.Write(q.x);w.Write(q.y);w.Write(q.z);w.Write(q.w);}
        static string AuthoredComponent(Component component)
        {
            var value=JObject.Parse(EditorJsonUtility.ToJson(component));
            var iterator=new SerializedObject(component).GetIterator();
            while(iterator.Next(true))
                if(iterator.propertyType==SerializedPropertyType.ObjectReference)
                {
                    Need(iterator.propertyPath.IndexOf('.')<0,"Unreviewed nested authored object reference: "+iterator.propertyPath);
                    Object reference=iterator.objectReferenceValue;
                    value[iterator.propertyPath]=reference==null?JValue.CreateNull():(JToken)GlobalObjectId.GetGlobalObjectIdSlow(reference).ToString();
                }
            return value.ToString(Formatting.None);
        }
        static string Physical(RoaUnityLocationScene location,JArray details=null)
        {
            var meshes=new Dictionary<Mesh,string>();var files=new Dictionary<string,string>(StringComparer.Ordinal);
            string MeshId(Mesh mesh)
            {
                if(mesh==null)return "null";if(meshes.TryGetValue(mesh,out string known))return known;
                bool persistent=AssetDatabase.Contains(mesh);
                Need(persistent?!EditorUtility.IsDirty(mesh):mesh.isReadable,"Native mesh is unsaved or its generated geometry is unreadable: "+mesh.name);
                string identity=persistent?Identity(mesh):"generated:"+mesh.name;
                string path=AssetDatabase.GetAssetPath(mesh);string hash="generated-readable";
                if(persistent&&!files.TryGetValue(path,out hash))
                {
                    if(File.Exists(ProofFullPath(path)))hash=FileSha(path);
                    else{Need(mesh.isReadable&&(path.StartsWith("Library/",StringComparison.Ordinal)||path=="Resources/unity_builtin_extra"),"Unbound native mesh source: "+path);hash="builtin:"+Identity(mesh)+":"+Application.unityVersion;}
                    files[path]=hash;
                }
                using(var bytes=new MemoryStream())
                {
                    using(var w=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                    {
                        w.Write(identity);w.Write(hash);w.Write(mesh.vertexCount);w.Write(mesh.subMeshCount);w.Write(mesh.isReadable);
                        for(int i=0;i<mesh.subMeshCount;i++){w.Write((int)mesh.GetTopology(i));w.Write(mesh.GetIndexCount(i));}
                        if(!persistent)
                        {
                            // Generated contact shadows are legitimate scene
                            // previews. Compare their full vertex/index payload,
                            // including colours, rather than asset identity.
                            w.Write((int)mesh.indexFormat);V(w,mesh.bounds.center);V(w,mesh.bounds.size);
                            var attributes=mesh.GetVertexAttributes();w.Write(attributes.Length);
                            foreach(var attribute in attributes){w.Write((int)attribute.attribute);w.Write((int)attribute.format);w.Write(attribute.dimension);w.Write(attribute.stream);}
                            using(var data=Mesh.AcquireReadOnlyMeshData(mesh))
                            {
                                var native=data[0];w.Write(mesh.vertexBufferCount);
                                for(int stream=0;stream<mesh.vertexBufferCount;stream++)
                                {var values=native.GetVertexData<byte>(stream);w.Write(values.Length);w.Write(values.ToArray());}
                                var indices=native.GetIndexData<byte>();w.Write(indices.Length);w.Write(indices.ToArray());
                                for(int sub=0;sub<mesh.subMeshCount;sub++)
                                {var part=native.GetSubMesh(sub);w.Write(part.indexStart);w.Write(part.indexCount);w.Write(part.baseVertex);w.Write(part.firstVertex);w.Write(part.vertexCount);V(w,part.bounds.center);V(w,part.bounds.size);}
                            }
                        }
                        // Readable native geometry is compared in memory too;
                        // unreadable imported geometry retains literal source-file
                        // identity and bytes, with no GPU/mesh mutation by repaint.
                        if(mesh.isReadable){foreach(var v in mesh.vertices)V(w,v);foreach(var n in mesh.normals)V(w,n);foreach(var uv in mesh.uv){w.Write(uv.x);w.Write(uv.y);}foreach(int i in mesh.triangles)w.Write(i);}
                    }
                    return meshes[mesh]=Digest(bytes.ToArray());
                }
            }
            using(var bytes=new MemoryStream())
            {
                using(var w=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                {
                    foreach(var t in location.GetComponentsInChildren<Transform>(true))
                    {
                        int nodeStart=(int)bytes.Position;
                        w.Write(Hierarchy(t,location.transform));w.Write(t.gameObject.activeSelf);w.Write(t.gameObject.layer);V(w,t.localPosition);Q(w,t.localRotation);V(w,t.localScale);
                        var npc=t.GetComponent<KromkaNpcAuthoring>();w.Write(npc!=null);
                        if(npc!=null){w.Write(AuthoredComponent(npc));var spawn=t.GetComponent<KromkaSpawnAuthoring>();Need(spawn!=null,"Authored NPC spawn absent");w.Write(AuthoredComponent(spawn));}
                        foreach(var f in t.GetComponents<MeshFilter>())w.Write(MeshId(f.sharedMesh));
                        foreach(var r in t.GetComponents<Renderer>()){w.Write(r.GetType().FullName);w.Write(r.enabled);w.Write((int)r.shadowCastingMode);w.Write(r.receiveShadows);if(r is SkinnedMeshRenderer skin)w.Write(MeshId(skin.sharedMesh));}
                        foreach(var c in t.GetComponents<Collider>())
                        {
                            w.Write(c.GetType().FullName);w.Write(c.enabled);w.Write(c.isTrigger);w.Write(c.contactOffset);w.Write(Identity(c.sharedMaterial));
                            if(c is MeshCollider m){w.Write(m.convex);w.Write((int)m.cookingOptions);w.Write(MeshId(m.sharedMesh));}
                            else if(c is BoxCollider box){V(w,box.center);V(w,box.size);}
                            else if(c is SphereCollider sphere){V(w,sphere.center);w.Write(sphere.radius);}
                            else if(c is CapsuleCollider capsule){V(w,capsule.center);w.Write(capsule.radius);w.Write(capsule.height);w.Write(capsule.direction);}
                            else if(c is CharacterController controller){V(w,controller.center);w.Write(controller.radius);w.Write(controller.height);w.Write(controller.slopeLimit);w.Write(controller.stepOffset);w.Write(controller.skinWidth);w.Write(controller.minMoveDistance);w.Write(controller.detectCollisions);w.Write(controller.enableOverlapRecovery);}
                            else throw new InvalidOperationException("Unreviewed native collider type: "+c.GetType().FullName);
                        }
                        if(details!=null)
                        {
                            w.Flush();details.Add(new JObject{["path"]=Hierarchy(t,location.transform),["sha256"]=Digest(bytes.GetBuffer(),nodeStart,(int)bytes.Position-nodeStart),
                                ["active"]=t.gameObject.activeSelf,["position"]=new JArray(t.localPosition.x,t.localPosition.y,t.localPosition.z),
                                ["rotation"]=new JArray(t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w),["scale"]=new JArray(t.localScale.x,t.localScale.y,t.localScale.z),
                                ["meshes"]=new JArray(t.GetComponents<MeshFilter>().Select(f=>f.sharedMesh==null?"null":f.sharedMesh.name)),
                                ["components"]=new JArray(t.GetComponents<Component>().Where(c=>c!=null).Select(c=>c.GetType().Name))});
                        }
                    }
                }
                return Digest(bytes.ToArray());
            }
        }
        static string Properties(Material m)
        {
            using(var bytes=new MemoryStream())
            {
                using(var w=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                {
                    w.Write(m.shader.name);w.Write(m.renderQueue);w.Write(m.enableInstancing);w.Write(m.doubleSidedGI);w.Write((int)m.globalIlluminationFlags);
                    foreach(string key in m.shaderKeywords.OrderBy(x=>x,StringComparer.Ordinal))w.Write(key);
                    for(int i=0;i<ShaderUtil.GetPropertyCount(m.shader);i++)
                    {
                        string name=ShaderUtil.GetPropertyName(m.shader,i);var type=ShaderUtil.GetPropertyType(m.shader,i);w.Write(name);w.Write((int)type);
                        if(type==ShaderUtil.ShaderPropertyType.Color){Color c=m.GetColor(name);w.Write(c.r);w.Write(c.g);w.Write(c.b);w.Write(c.a);}
                        else if(type==ShaderUtil.ShaderPropertyType.Vector){Vector4 v=m.GetVector(name);w.Write(v.x);w.Write(v.y);w.Write(v.z);w.Write(v.w);}
                        else if(type==ShaderUtil.ShaderPropertyType.TexEnv)
                        {
                            var texture=m.GetTexture(name);w.Write(Maps.Contains(name)?texture==null?"null":Digest(Bytes(((Texture2D)texture).GetPixels32())):Identity(texture));
                            var scale=m.GetTextureScale(name);var offset=m.GetTextureOffset(name);w.Write(scale.x);w.Write(scale.y);w.Write(offset.x);w.Write(offset.y);
                        }
                        else w.Write(m.GetFloat(name));
                    }
                }
                return Digest(bytes.ToArray());
            }
        }
        sealed class Rollback
        {
            readonly string folder;readonly Dictionary<string,bool> paths=new Dictionary<string,bool>(StringComparer.Ordinal);
            public Rollback(string folder){this.folder=folder;}
            public void Capture(string path)
            {
                foreach(string file in new[]{path,path+".meta"})
                {
                    Need(file==ScenePath||file==ScenePath+".meta"||file.StartsWith(Folder+"/",StringComparison.Ordinal),"Rollback path outside owned scope");
                    if(paths.ContainsKey(file))continue;bool exists=File.Exists(ProofFullPath(file));paths.Add(file,exists);
                    if(exists){string copy=Path.Combine(folder,file);Directory.CreateDirectory(Path.GetDirectoryName(copy));File.Copy(ProofFullPath(file),copy,false);}
                }
            }
            public void Restore()
            {
                foreach(var pair in paths)
                    if(pair.Value)File.Copy(Path.Combine(folder,pair.Key),ProofFullPath(pair.Key),true);
                    else if(File.Exists(ProofFullPath(pair.Key)))File.Delete(ProofFullPath(pair.Key));
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }
        }
        sealed class StaticScope:IDisposable
        {
            readonly List<Action> restore=new List<Action>();
            public StaticScope()
            {
                foreach(Type type in new[]{typeof(RoaSectorSurface),typeof(RoaRoadPresentation),typeof(RoaRoomSurface),typeof(RoaGroundTextures),typeof(RoaStvorShoreSand),typeof(RoaSurfaceCellPatches),typeof(RoaDamGroundExcavation)})
                    foreach(var field in type.GetFields(StaticPrivate|BindingFlags.Public))
                    {
                        if(field.IsLiteral)continue;object prior=field.GetValue(null);
                        if(prior is IDictionary dictionary)
                        {
                            var entries=new List<DictionaryEntry>();foreach(DictionaryEntry entry in dictionary)entries.Add(entry);
                            if(!field.IsInitOnly)restore.Add(()=>field.SetValue(null,prior));
                            restore.Add(()=>{dictionary.Clear();foreach(var entry in entries)dictionary.Add(entry.Key,entry.Value);});
                        }
                        else if(prior is HashSet<string> set){var values=set.ToArray();restore.Add(()=>{set.Clear();foreach(string value in values)set.Add(value);});}
                        else if(!field.IsInitOnly)restore.Add(()=>field.SetValue(null,prior));
                    }
            }
            public void Dispose(){for(int i=restore.Count-1;i>=0;i--)restore[i]();}
        }
        static T Save<T>(T value,string path,Rollback rollback)where T:Object
        {
            rollback.Capture(path);var existing=AssetDatabase.LoadAssetAtPath<T>(path);
            if(existing==null)
            {
                Need(!File.Exists(ProofFullPath(path)),"Output type collision: "+path);
                string semanticName=value.name;AssetDatabase.CreateAsset(value,path);
                // Native asset creation can adopt the filename. Runtime
                // admission deliberately requires the authored material prefix.
                string createdName=value.name;value.name=semanticName;EditorUtility.SetDirty(value);
                Debug.Log("[ROA] Prepared ground asset name: "+path+" created="+createdName+" authored="+value.name);
                return value;
            }
            Need(!EditorUtility.IsDirty(existing),"Unsaved prepared output: "+path);EditorUtility.CopySerialized(value,existing);EditorUtility.SetDirty(existing);Object.DestroyImmediate(value);return existing;
        }
        static void Folders()
        {
            string[] parts=Folder.Split('/');string current=parts[0];for(int i=1;i<parts.Length;i++){string next=current+"/"+parts[i];if(!AssetDatabase.IsValidFolder(next))AssetDatabase.CreateFolder(current,parts[i]);current=next;}
        }
        static JObject CaptureVariant(RoaUnityLocationScene location,LocationDefinition definition,bool mobile,string evidence,Rollback rollback,out Material delivered)
        {
            string label=mobile?"mobile":"desktop";int size=RoaLocalTerrain.AlbedoResolution(mobile);var ground=location.GroundRenderer;var original=ground.sharedMaterial;
            var host=new GameObject("Owned prepared Klyuchi paint "+label){hideFlags=HideFlags.HideAndDontSave};SceneManager.MoveGameObjectToScene(host,location.gameObject.scene);
            Material painted=null,copy=null;delivered=null;var detached=new List<Object>();
            try
            {
                var painter=host.AddComponent<RoaLocalTerrain>();var timer=System.Diagnostics.Stopwatch.StartNew();
                painter.RepaintAuthoredGroundForBake(definition,ground,mobile);timer.Stop();painted=ground.sharedMaterial;
                Need(!painter.UsesPreparedSurface&&!painter.UsesPreparedUvMirror&&painted!=null&&painted.shader.name==RoaGroundTextures.ShaderName,"Baseline must execute the actual producer");
                Need(painted.IsKeywordEnabled(RoaGroundTextures.LiteKeyword)==mobile,"Producer mobile keyword mismatch");
                var raw=new JObject();var metadata=new JObject();var mipHashes=new JObject();
                foreach(string property in Maps)
                {
                    var texture=painted.GetTexture(property) as Texture2D;Need(texture!=null&&texture.isReadable&&texture.width==size&&texture.height==size,"Producer map absent: "+property);
                    metadata[property]=TextureMetadata(texture);var hashes=new JArray();
                    for(int mip=0;mip<texture.mipmapCount;mip++)
                    {byte[] bytes=Bytes(texture.GetPixels32(mip));File.WriteAllBytes(MipPath(evidence,label,property,mip),bytes);hashes.Add(Digest(bytes));}
                    mipHashes[property]=hashes;raw[property]=hashes[0].DeepClone();
                }
                bool mirrorX=(bool)typeof(RoaLocalTerrain).GetField("_mirrorAlbedoX",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(painter);
                bool mirrorZ=(bool)typeof(RoaLocalTerrain).GetField("_mirrorAlbedoZ",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(painter);
                string properties=Properties(painted);
                var row=new JObject{["label"]=label,["mobile"]=mobile,["size"]=size,["producerMs"]=timer.Elapsed.TotalMilliseconds,["rgbaSHA256"]=raw,["mipSHA256"]=mipHashes,["textureMetadata"]=metadata,["materialPropertiesSHA256"]=properties,["pathConnections"]=painter.PathConnectionCount,["legacyMirrorX"]=mirrorX,["legacyMirrorZ"]=mirrorZ};
                // Durable old-producer evidence precedes every output mutation.
                File.WriteAllText(Path.Combine(evidence,label+"-baseline.json"),row.ToString(Formatting.Indented));
                copy=new Material(painted){name="AuthoredLocalGround:settlement_Prepared_"+label};detached.Add(copy);var paths=new JObject();
                foreach(string property in Maps)
                {
                    var source=(Texture2D)painted.GetTexture(property);var texture=Object.Instantiate(source);texture.name="settlement_Prepared_"+label+"_"+property.TrimStart('_');detached.Add(texture);
                    string path=Folder+"/"+label+"-"+property.TrimStart('_')+".asset";var saved=Save(texture,path,rollback);copy.SetTexture(property,saved);paths[property]=path;
                    CompareTexture(saved,row,property,evidence);
                }
                string materialPath=Folder+"/"+label+".mat";delivered=Save(copy,materialPath,rollback);copy=null;paths["material"]=materialPath;
                Need(Properties(delivered)==properties,"Persisted material properties changed");row["paths"]=paths;row["materialName"]=delivered.name;
                return row;
            }
            finally
            {
                ground.sharedMaterial=original;
                foreach(var item in detached)if(item!=null&&!EditorUtility.IsPersistent(item))Object.DestroyImmediate(item);
                Object.DestroyImmediate(host);
            }
        }
        static JObject UvMirrorBindingWitness(RoaPreparedGroundSurface binding,Renderer ground,bool mirrorX,bool mirrorZ,string geometryHash128)
        {
            Need(binding!=null&&binding.UvMirrorBindingMatchesForBake(ground,mirrorX,mirrorZ,geometryHash128),"Saved UV mirror binding differs from independent producer flags/source/pose");
            var poses=new JArray();
            for(Transform node=ground.transform;node!=null;node=node.parent)
            {
                var p=node.localPosition;var r=node.localRotation;var s=node.localScale;
                poses.Add(new JObject{["path"]=Hierarchy(node,node.root),["positionBits"]=new JArray(BitConverter.SingleToInt32Bits(p.x),BitConverter.SingleToInt32Bits(p.y),BitConverter.SingleToInt32Bits(p.z)),
                    ["rotationBits"]=new JArray(BitConverter.SingleToInt32Bits(r.x),BitConverter.SingleToInt32Bits(r.y),BitConverter.SingleToInt32Bits(r.z),BitConverter.SingleToInt32Bits(r.w)),
                    ["scaleBits"]=new JArray(BitConverter.SingleToInt32Bits(s.x),BitConverter.SingleToInt32Bits(s.y),BitConverter.SingleToInt32Bits(s.z))});
            }
            return new JObject{["version"]=2,["algorithm"]="UnityEngine.Hash128/SpookyHashV2",["domain"]="roa.preparedUvMirrorGeometry.nativeHash128.v2",["meshIdentity"]=Identity(ground.GetComponent<MeshFilter>().sharedMesh),["geometryHash128"]=geometryHash128,
                ["mirrorX"]=mirrorX,["mirrorZ"]=mirrorZ,["poses"]=poses};
        }

        static RoaUnityLocationScene Location(Scene scene)=>scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single(x=>x.LocationId=="settlement");
        static void CompareSaved(JArray variants,string evidence)
        {
            foreach(JObject row in variants)
            {
                var material=AssetDatabase.LoadAssetAtPath<Material>(row["paths"].Value<string>("material"));Need(material!=null,"Saved material absent");
                foreach(string property in Maps)
                {
                    CompareTexture(material.GetTexture(property) as Texture2D,row,property,evidence);
                }
                Need(Properties(material)==row.Value<string>("materialPropertiesSHA256"),"Reloaded material property mismatch");
            }
        }
        [MenuItem("Realm of Ashes/Checks/Bake prepared Klyuchi ground (1024 and 512)")]
        public static void Bake()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Stop Play before the focused ground bake");
            Need(!EditorApplication.isCompiling&&!EditorApplication.isUpdating,"Wait for source compilation/import before the focused bake");
            Need(!RoaGroundTextures.ForceLegacy,"Disable the diagnostic legacy ground override before the focused bake");
            Need(!SceneManager.GetSceneByPath(ScenePath).isLoaded,"Use a clean non-Klyuchi scene for the isolated bake; the saved city is opened and restored by this command");
            for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"Save or revert the open scene before ground bake");
            foreach(string key in new[]{"ROA_SURFACE_PREVIEW_INPUT","ROA_NATURAL_BANKS_INPUT","ROA_ROAD_PRESENTATION_DRAFT"})Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)),"Diagnostic source override is active: "+key);
            string evidenceRelative="Library/PreparedSettlementGround/"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff");string evidence=ProofFullPath(evidenceRelative);Directory.CreateDirectory(evidence);
            var setup=EditorSceneManager.GetSceneManagerSetup();var rollback=new Rollback(evidence+"/rollback");rollback.Capture(ScenePath);rollback.Capture(ReceiptPath);
            using var previews=KromkaNpcPreview.SuspendForAudit();
            bool committed=false;Scene scene=default;var report=new JObject{["status"]="RUNNING",["evidence"]=evidence};
            try
            {
                using(var state=new StaticScope())
                {
                    AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                    RoaRuntimeSectorCatalogBuild.PreparePlayCatalog();
                    RoaRoadPresentation.Reload();
                    typeof(RoaGroundTextures).GetField("_catalog",StaticPrivate).SetValue(null,null);
                    typeof(RoaGroundTextures).GetField("_catalogLoaded",StaticPrivate).SetValue(null,false);
                    ((IDictionary)typeof(RoaGroundTextures).GetField("Textures",StaticPrivate).GetValue(null)).Clear();
                    typeof(RoaRoomSurface).GetField("_profiles",StaticPrivate).SetValue(null,null);
                    typeof(RoaStvorShoreSand).GetField("_shore",StaticPrivate).SetValue(null,null);
                    JObject inputs=InputHashes();var catalog=new RoaRuntimeSectorCatalog();var profile=catalog.Find("settlement");Need(profile!=null&&!profile.legacyDam,"Current settlement runtime profile absent");
                    typeof(RoaSectorSurface).GetField("_profiles",StaticPrivate).SetValue(null,new Dictionary<string,RoaSectorSurface.Profile>{{"settlement",profile}});
                    scene=SceneManager.GetSceneByPath(ScenePath);if(!scene.isLoaded)scene=EditorSceneManager.OpenScene(ScenePath,OpenSceneMode.Additive);
                    var location=Location(scene);var ground=location.GroundRenderer;Need(ground!=null,"Saved ground renderer absent");
                    typeof(RoaSectorSurface).GetProperty("Sector").SetValue(ground.GetComponent<RoaSectorSurface>(),profile);
                    var original=ground.sharedMaterial;Need(original!=null&&AssetDatabase.Contains(original),"Persistent original finish absent");
                    string physical=Physical(location);var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(ProofFullPath("../data/locations/settlement.json")));
                    var covers=location.GetComponentsInChildren<RoaSectorRailInfrastructure>(true).SelectMany(x=>x.GetComponentsInChildren<MeshRenderer>(true))
                        .Where(x=>x.name==RoaSectorRailInfrastructure.CoverName&&x.sharedMaterial==original).Distinct().ToArray();
                    Folders();var variants=new JArray();Material desktop,mobile;
                    variants.Add(CaptureVariant(location,definition,false,evidence,rollback,out desktop));report["variants"]=variants;File.WriteAllText(evidence+"/progress.json",report.ToString());
                    variants.Add(CaptureVariant(location,definition,true,evidence,rollback,out mobile));
                    Need(variants[0].Value<int>("pathConnections")==variants[1].Value<int>("pathConnections"),"Resolution changed path connection count");
                    var binding=ground.GetComponent<RoaPreparedGroundSurface>()??ground.gameObject.AddComponent<RoaPreparedGroundSurface>();
                    binding.ConfigureForBake(definition,desktop,mobile,variants[0].Value<int>("pathConnections"));ground.sharedMaterial=desktop;EditorUtility.SetDirty(binding);EditorUtility.SetDirty(ground);
                    bool mirrorX=variants[0].Value<bool>("legacyMirrorX"),mirrorZ=variants[0].Value<bool>("legacyMirrorZ");
                    Need(variants[1].Value<bool>("legacyMirrorX")==mirrorX&&variants[1].Value<bool>("legacyMirrorZ")==mirrorZ,"Resolution changed independent legacy UV mirror flags");
                    bool hasMirrorBinding=RoaBorrowedSurfaceHeight.TryUvMirrorGeometryHash128ForBake(ground.GetComponent<MeshFilter>().sharedMesh,out string mirrorGeometryHash128);
                    JObject mirrorBinding=null;
                    if(hasMirrorBinding)
                    {
                        binding.ConfigureUvMirrorForBake(ground,mirrorX,mirrorZ,mirrorGeometryHash128);
                        mirrorBinding=UvMirrorBindingWitness(binding,ground,mirrorX,mirrorZ,mirrorGeometryHash128);
                    }
                    else binding.ClearUvMirrorForBake();
                    EditorUtility.SetDirty(binding);
                    foreach(var cover in covers){cover.sharedMaterial=desktop;EditorUtility.SetDirty(cover);}
                    Need(Physical(location)==physical,"Material-only bake changed geometry, visibility, colliders or transforms");
                    var paintPaths=variants.OfType<JObject>().SelectMany(v=>((JObject)v["paths"]).Properties().Select(p=>p.Value.ToString())).ToArray();
                    foreach(string path in paintPaths)AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(path));
                    EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"Cannot save prepared settlement scene");
                    EditorSceneManager.CloseScene(scene,true);desktop=null;mobile=null;binding=null;ground=null;location=null;
                    // Drop only these owned outputs, then import and reopen the
                    // serialized assets. A warm object comparison is insufficient.
                    foreach(string path in paintPaths.OrderBy(p=>p.EndsWith(".mat",StringComparison.Ordinal)?0:1))
                    {var asset=AssetDatabase.LoadMainAssetAtPath(path);if(asset!=null)Resources.UnloadAsset(asset);}
                    foreach(string path in paintPaths)AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
                    scene=EditorSceneManager.OpenScene(ScenePath,OpenSceneMode.Additive);location=Location(scene);
                    Need(Physical(location)==physical,"Reloaded scene changed native geometry/colliders/TRS");
                    ground=location.GroundRenderer;binding=ground.GetComponent<RoaPreparedGroundSurface>();
                    Need(binding!=null&&binding.TrySelect(definition,false,out Material selected,out _)&&ground.sharedMaterial==selected,"Reloaded prepared binding mismatch");
                    Need(binding.TrySelect(definition,true,out _,out _),"Reloaded mobile binding mismatch");CompareSaved(variants,evidence);
                    if(hasMirrorBinding)
                    {
                        Need(RoaBorrowedSurfaceHeight.TryUvMirrorGeometryHash128ForBake(ground.GetComponent<MeshFilter>().sharedMesh,out string reloadedMirrorSHA)&&reloadedMirrorSHA==mirrorGeometryHash128,"Reloaded UV geometry byte digest differs");
                        Need(JToken.DeepEquals(mirrorBinding,UvMirrorBindingWitness(binding,ground,mirrorX,mirrorZ,mirrorGeometryHash128)),"Reloaded serialized UV mirror metadata/pose differs");
                    }
                    else Need(!binding.HasUvMirrorMetadataForBake,"Unsupported UV layout retained stale mirror metadata");
                    Need(JToken.DeepEquals(inputs,InputHashes()),"Paint inputs changed during the focused bake");
                    var outputPaths=paintPaths.SelectMany(p=>new[]{p,p+".meta"});
                    var receipt=new JObject{["schema"]=ReceiptSchema,["status"]="SAVED_RELOADED_EQUIVALENT",["inputs"]=inputs,["outputs"]=FileHashes(outputPaths),["sceneSHA"]=FileSha(ScenePath),["variants"]=variants,["uvMirror"]=mirrorBinding,["physicalSHA256"]=physical,["baselineEvidence"]=evidenceRelative,["scope"]="Current producer before output writes vs saved/reloaded 1024/512 full RGBA textures and material properties; no connected/WebGL acceptance"};
                    File.WriteAllText(ProofFullPath(ReceiptPath),receipt.ToString(Formatting.Indented));AssetDatabase.ImportAsset(ReceiptPath,ImportAssetOptions.ForceSynchronousImport);ValidateFresh();
                    report["status"]="PASS_SAVED_RELOADED_ALL_RGBA_AND_MATERIAL_PROPERTIES";report["receipt"]=ReceiptPath;report["physicalSHA256"]=physical;committed=true;
                    catalog.ReleaseProfiles();
                }
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();throw;}
            finally
            {
                if(!committed){if(scene.IsValid()&&scene.isLoaded)EditorSceneManager.CloseScene(scene,true);rollback.Restore();}
                EditorSceneManager.RestoreSceneManagerSetup(setup);report["sceneSetupRestored"]=true;File.WriteAllText(evidence+"/report.json",report.ToString(Formatting.Indented));
            }
            Debug.Log("[ROA] Prepared Klyuchi ground saved and verified: "+evidence);
        }
        public static void BakeBatch()
        {
            Need(Application.isBatchMode&&!EditorApplication.isPlayingOrWillChangePlaymode,"Isolated edit batch required");
            for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"Open scene is dirty");
            // A fresh batch may have an empty startup scene setup, which Unity
            // cannot restore after closing the additive settlement scene.
            EditorSceneManager.OpenScene("Assets/Scenes/Wasteland.unity",OpenSceneMode.Single);
            Bake();
        }
        [MenuItem("Realm of Ashes/Checks/Validate prepared Klyuchi ground receipt")]
        public static void VerifyReceipt(){ValidateFresh();Debug.Log("[ROA] Prepared Klyuchi ground receipt is current");}
        [MenuItem("Realm of Ashes/Checks/Inspect Klyuchi physical reload only")]
        public static void InspectPhysicalReload()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode&&!EditorApplication.isCompiling&&!EditorApplication.isUpdating,"Use a clean idle Editor");
            Need(!SceneManager.GetSceneByPath(ScenePath).isLoaded,"Klyuchi must not already be open");
            for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"Open scene is dirty");
            string evidence=ProofFullPath("Library/PreparedSettlementGroundPhysical/"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff"));Directory.CreateDirectory(evidence);
            string sourceSHA=FileSha(ScenePath);var setup=EditorSceneManager.GetSceneManagerSetup();Scene scene=default;
            using var previews=KromkaNpcPreview.SuspendForAudit();
            var report=new JObject{["status"]="RUNNING",["paintInvoked"]=false};
            try
            {
                using(var state=new StaticScope())
                {
                    var catalog=new RoaRuntimeSectorCatalog();var profile=catalog.Find("settlement");
                    typeof(RoaSectorSurface).GetField("_profiles",StaticPrivate).SetValue(null,new Dictionary<string,RoaSectorSurface.Profile>{{"settlement",profile}});
                    var before=new JArray();var after=new JArray();scene=EditorSceneManager.OpenScene(ScenePath,OpenSceneMode.Additive);
                    string first=Physical(Location(scene),before);File.WriteAllText(evidence+"/before.json",before.ToString(Formatting.Indented));EditorSceneManager.CloseScene(scene,true);
                    scene=EditorSceneManager.OpenScene(ScenePath,OpenSceneMode.Additive);string second=Physical(Location(scene),after);File.WriteAllText(evidence+"/after.json",after.ToString(Formatting.Indented));
                    var left=before.OfType<JObject>().ToDictionary(row=>row.Value<string>("path"));var right=after.OfType<JObject>().ToDictionary(row=>row.Value<string>("path"));
                    var changes=new JArray();foreach(string path in left.Keys.Union(right.Keys).OrderBy(x=>x,StringComparer.Ordinal))
                        if(!left.TryGetValue(path,out var a)||!right.TryGetValue(path,out var b)||a.Value<string>("sha256")!=b.Value<string>("sha256"))changes.Add(new JObject{["path"]=path,["before"]=left.ContainsKey(path)?left[path].DeepClone():null,["after"]=right.ContainsKey(path)?right[path].DeepClone():null});
                    report["beforeSHA256"]=first;report["afterSHA256"]=second;report["changes"]=changes;report["status"]=first==second?"RELOAD_IDENTICAL":"RELOAD_DIFFERENCES_RECORDED";catalog.ReleaseProfiles();
                }
            }
            catch(Exception error){report["status"]="FAIL";report["error"]=error.ToString();throw;}
            finally
            {
                if(scene.IsValid()&&scene.isLoaded)EditorSceneManager.CloseScene(scene,true);EditorSceneManager.RestoreSceneManagerSetup(setup);
                report["sceneSetupRestored"]=true;report["savedSceneBytesUnchanged"]=FileSha(ScenePath)==sourceSHA;File.WriteAllText(evidence+"/report.json",report.ToString(Formatting.Indented));
            }
            Debug.Log("[ROA] Physical reload-only evidence: "+evidence);
        }
    }
}
#endif
