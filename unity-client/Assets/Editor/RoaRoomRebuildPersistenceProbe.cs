using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // Opens saved scenes only. Rebuilds and runtime projection belong to the
    // external controller, between the BEFORE and AFTER snapshots.
    public static class RoaRoomRebuildPersistenceProbe
    {
        public static void Run()
        {
            try
            {
                string output=Environment.GetEnvironmentVariable("ROA_ROOM_REBUILD_SNAPSHOT");
                string baseline=Environment.GetEnvironmentVariable("ROA_ROOM_REBUILD_BASELINE");
                string[] rooms=(Environment.GetEnvironmentVariable("ROA_ROOM_IDS")??"").Split(',');
                if(string.IsNullOrWhiteSpace(output)||rooms.Length!=36||rooms.Distinct(StringComparer.Ordinal).Count()!=36||rooms.Any(string.IsNullOrWhiteSpace)||rooms.Contains("clanSiege"))
                    throw new InvalidOperationException("Explicit output and exactly36 unique room IDs required");
                var capture=typeof(RoaWorldRebuildPersistenceProbe).GetMethod("Capture",BindingFlags.NonPublic|BindingFlags.Static);
                if(capture==null)throw new InvalidOperationException("Existing public-world saved sampler unavailable");
                var rows=new JArray();var dependencies=new SortedSet<string>(StringComparer.Ordinal);
                foreach(string id in rooms.Concat(new[]{"clanSiege"}).OrderBy(v=>v,StringComparer.Ordinal))
                {
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));
                    foreach(string asset in AssetDatabase.GetDependencies(scene.path,true))
                    {
                        string absolute=Path.GetFullPath(Path.Combine(Application.dataPath,"..",asset));
                        if(!File.Exists(absolute)&&asset.StartsWith("Packages/",StringComparison.Ordinal))
                        {
                            var package=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(asset);
                            if(package!=null){string prefix="Packages/"+package.name+"/";if(asset.StartsWith(prefix,StringComparison.Ordinal))absolute=Path.Combine(package.resolvedPath,asset.Substring(prefix.Length));}
                        }
                        if(!File.Exists(absolute))throw new InvalidOperationException("Unresolved saved AssetDatabase dependency "+asset);
                        dependencies.Add(Path.GetFullPath(absolute));if(File.Exists(absolute+".meta"))dependencies.Add(Path.GetFullPath(absolute+".meta"));
                    }
                    var location=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if(location==null||location.GroundRenderer==null)throw new InvalidOperationException("Missing native saved room "+id);
                    JObject common=JObject.Parse(JsonConvert.SerializeObject(capture.Invoke(null,new object[]{scene,id})));
                    var roots=scene.GetRootGameObjects();
                    var transforms=roots.SelectMany(r=>r.GetComponentsInChildren<Transform>(true)).ToArray();
                    var meshes=new Dictionary<Mesh,string>();var materials=new Dictionary<Material,string>();var lines=new List<string>();
                    foreach(var t in transforms)
                    {
                        string key=Hierarchy(t);lines.Add(key+"|TRS|"+V(t.localPosition)+"|"+Q(t.localRotation)+"|"+V(t.localScale)+"|"+t.gameObject.activeSelf+"|"+t.gameObject.layer);
                        foreach(var filter in t.GetComponents<MeshFilter>())lines.Add(key+"|MeshFilter|"+MeshHash(filter.sharedMesh,meshes));
                        foreach(var renderer in t.GetComponents<Renderer>())
                        {
                            lines.Add(key+"|Renderer|"+renderer.GetType().Name+"|"+renderer.enabled+"|"+renderer.shadowCastingMode+"|"+renderer.receiveShadows+"|"+renderer.sortingLayerID+"|"+renderer.sortingOrder+"|"+string.Join("/",renderer.sharedMaterials.Select(m=>MaterialHash(m,materials))));
                            if(renderer is MeshRenderer staticRenderer&&staticRenderer.additionalVertexStreams!=null)lines.Add(key+"|AdditionalVertexStreams|"+MeshHash(staticRenderer.additionalVertexStreams,meshes));
                            if(renderer is SkinnedMeshRenderer skin){lines.Add(key+"|Skin|"+MeshHash(skin.sharedMesh,meshes)+"|"+string.Join("/",skin.bones.Select(b=>b==null?"null":Hierarchy(b)))+"|"+(skin.rootBone==null?"null":Hierarchy(skin.rootBone))+"|"+V(skin.localBounds.center)+"|"+V(skin.localBounds.size)+"|"+skin.quality+"|"+skin.updateWhenOffscreen);if(skin.sharedMesh!=null)for(int i=0;i<skin.sharedMesh.blendShapeCount;i++)lines.Add(key+"|BlendShapeWeight|"+i+"|"+F(skin.GetBlendShapeWeight(i)));}
                        }
                        foreach(var c in t.GetComponents<Collider>())
                        {
                            string shape;
                            if(c is BoxCollider box)shape=V(box.center)+"|"+V(box.size);
                            else if(c is SphereCollider sphere)shape=V(sphere.center)+"|"+F(sphere.radius);
                            else if(c is CapsuleCollider capsule)shape=V(capsule.center)+"|"+F(capsule.radius)+"|"+F(capsule.height)+"|"+capsule.direction;
                            else if(c is MeshCollider mc)shape=mc.convex+"|"+mc.cookingOptions+"|"+MeshHash(mc.sharedMesh,meshes);
                            else if(c is CharacterController cc)shape=V(cc.center)+"|"+F(cc.radius)+"|"+F(cc.height)+"|"+F(cc.skinWidth)+"|"+F(cc.stepOffset)+"|"+F(cc.slopeLimit)+"|"+F(cc.minMoveDistance);
                            else throw new InvalidOperationException("Unsupported native collider sampler "+id+"/"+key+" "+c.GetType().Name);
                            var material=c.sharedMaterial;string physics=material==null?"default":F(material.dynamicFriction)+"|"+F(material.staticFriction)+"|"+F(material.bounciness)+"|"+material.frictionCombine+"|"+material.bounceCombine;
                            lines.Add(key+"|Collider|"+c.GetType().Name+"|"+c.enabled+"|"+c.isTrigger+"|"+F(c.contactOffset)+"|"+shape+"|"+physics);
                        }
                    }
                    if(common.Value<int>("meshVertices")<=0||common.Value<int>("renderers")<=0||common.Value<int>("colliders")<=0)throw new InvalidOperationException("Empty saved geometry "+id);
                    lines.Sort(StringComparer.Ordinal);
                    string detailFolder=Environment.GetEnvironmentVariable("ROA_ROOM_REBUILD_DETAIL_FOLDER");
                    if(!string.IsNullOrWhiteSpace(detailFolder))
                    {
                        Directory.CreateDirectory(detailFolder);
                        File.WriteAllLines(Path.Combine(detailFolder,id+".txt"),lines);
                        File.WriteAllText(Path.Combine(detailFolder,id+"-materials.json"),JsonConvert.SerializeObject(materials.Keys.OrderBy(m=>m.name,StringComparer.Ordinal).Select(m=>new{name=m.name,shader=m.shader.name,hash=materials[m],properties=MaterialParts(m)}),Formatting.Indented));
                    }
                    common["nativeExactHash"]=Hash(Encoding.UTF8.GetBytes(string.Join("\n",lines)));common["nativeMeshAssets"]=meshes.Count;common["nativeMaterialAssets"]=materials.Count;rows.Add(common);
                }
                var report=new JObject{["schema"]="roa.savedRoomRebuild.v1",["savedOnly"]=true,["runtimeInitialized"]=false,["roomCount"]=36,["arenaCount"]=1,["unityVersion"]=Application.unityVersion,["precision"]="raw native IEEE754 mesh values and round-trip float TRS/material/collider values; no tolerance",["scenes"]=rows,["dependencyProvenance"]="AssetDatabase.GetDependencies(scene,true), resolved package paths, binary import references included",["dependencyFiles"]=new JArray(dependencies)};
                File.WriteAllText(output,report.ToString(Formatting.Indented)+"\n");
                if(!string.IsNullOrWhiteSpace(baseline))
                {
                    JObject before=JObject.Parse(File.ReadAllText(baseline));
                    if(before.Value<string>("schema")!="roa.savedRoomRebuild.v1"||before.Value<bool>("savedOnly")!=true||before.Value<bool>("runtimeInitialized")||before.Value<int>("roomCount")!=36||before.Value<int>("arenaCount")!=1)throw new InvalidOperationException("Invalid37 scene baseline");
                    if(before.Value<string>("unityVersion")!=Application.unityVersion)throw new InvalidOperationException("Unity version changed across native repeat");
                    var previous=((JArray)before["scenes"]).OfType<JObject>().ToDictionary(r=>r.Value<string>("id"),StringComparer.Ordinal);
                    if(previous.Count!=37||rows.Count!=37)throw new InvalidOperationException("Incomplete native37 coverage");
                    foreach(JObject row in rows)if(!previous.TryGetValue(row.Value<string>("id"),out var old)||!JToken.DeepEquals(LogicalRow(old),LogicalRow(row)))throw new InvalidOperationException("Saved room geometry/material/TRS/physics changed on repeat "+row["id"]);
                }
                Debug.Log("[ROOM REBUILD PERSISTENCE] PASS:37 saved native scenes"+(string.IsNullOrWhiteSpace(baseline)?" captured":" exact against BEFORE"));
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        private static string MeshHash(Mesh mesh,Dictionary<Mesh,string> cache)
        {
            if(mesh==null)return "null";if(cache.TryGetValue(mesh,out var value))return value;
            using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
            {
                writer.Write(mesh.vertexCount);writer.Write(mesh.subMeshCount);writer.Write(V(mesh.bounds.center));writer.Write(V(mesh.bounds.size));
                foreach(var v in mesh.vertices){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}
                writer.Write(mesh.normals.Length);foreach(var v in mesh.normals){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}
                writer.Write(mesh.tangents.Length);foreach(var v in mesh.tangents){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);writer.Write(v.w);}
                writer.Write(mesh.colors.Length);foreach(var v in mesh.colors){writer.Write(v.r);writer.Write(v.g);writer.Write(v.b);writer.Write(v.a);}
                var uv=new List<Vector4>();for(int channel=0;channel<8;channel++){mesh.GetUVs(channel,uv);writer.Write(uv.Count);foreach(var v in uv){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);writer.Write(v.w);}}
                for(int sub=0;sub<mesh.subMeshCount;sub++){writer.Write((int)mesh.GetTopology(sub));var indices=mesh.GetIndices(sub);writer.Write(indices.Length);foreach(var i in indices)writer.Write(i);}
                writer.Write(mesh.bindposes.Length);foreach(var matrix in mesh.bindposes)for(int i=0;i<16;i++)writer.Write(matrix[i]);
                writer.Write(mesh.boneWeights.Length);foreach(var b in mesh.boneWeights){writer.Write(b.boneIndex0);writer.Write(b.boneIndex1);writer.Write(b.boneIndex2);writer.Write(b.boneIndex3);writer.Write(b.weight0);writer.Write(b.weight1);writer.Write(b.weight2);writer.Write(b.weight3);}
                var bonesPerVertex=mesh.GetBonesPerVertex();try{writer.Write(bonesPerVertex.Length);foreach(var count in bonesPerVertex)writer.Write(count);}finally{if(bonesPerVertex.IsCreated)bonesPerVertex.Dispose();}
                var allWeights=mesh.GetAllBoneWeights();try{writer.Write(allWeights.Length);foreach(var weight in allWeights){writer.Write(weight.boneIndex);writer.Write(weight.weight);}}finally{if(allWeights.IsCreated)allWeights.Dispose();}
                writer.Write(mesh.blendShapeCount);for(int shape=0;shape<mesh.blendShapeCount;shape++){writer.Write(mesh.GetBlendShapeName(shape));int frames=mesh.GetBlendShapeFrameCount(shape);writer.Write(frames);for(int frame=0;frame<frames;frame++){writer.Write(mesh.GetBlendShapeFrameWeight(shape,frame));var dv=new Vector3[mesh.vertexCount];var dn=new Vector3[mesh.vertexCount];var dt=new Vector3[mesh.vertexCount];mesh.GetBlendShapeFrameVertices(shape,frame,dv,dn,dt);foreach(var values in new[]{dv,dn,dt})foreach(var v in values){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}}}
            }
            return cache[mesh]=Hash(stream.ToArray());
        }
        private static string MaterialHash(Material m,Dictionary<Material,string> cache)
        {
            if(m==null)return "null";if(cache.TryGetValue(m,out var value))return value;
            return cache[m]=Hash(Encoding.UTF8.GetBytes(string.Join("\n",MaterialParts(m))));
        }
        private static List<string> MaterialParts(Material m)
        {
            var parts=new List<string>{m.shader.name,m.renderQueue.ToString(),string.Join(",",m.shaderKeywords.OrderBy(k=>k,StringComparer.Ordinal))};
            for(int i=0;i<ShaderUtil.GetPropertyCount(m.shader);i++)
            {
                string name=ShaderUtil.GetPropertyName(m.shader,i),type=ShaderUtil.GetPropertyType(m.shader,i).ToString(),property;
                if(type=="Color")property=V4(m.GetColor(name));else if(type=="Vector")property=V4(m.GetVector(name));
                else if(type=="TexEnv"){var texture=m.GetTexture(name);property=TextureHash(texture)+"|"+V2(m.GetTextureScale(name))+"|"+V2(m.GetTextureOffset(name));}
                else if(type=="Int")property=m.GetInt(name).ToString();else property=F(m.GetFloat(name));
                parts.Add(name+"="+property);
            }
            return parts;
        }
        private static JObject LogicalRow(JObject row){var value=(JObject)row.DeepClone();value.Remove("hash");return value;}
        private static string TextureHash(Texture texture)
        {
            if(texture==null)return "null";
            string value=texture.GetType().Name+"/"+texture.width+"/"+texture.height+"/"+texture.dimension+"/"+texture.graphicsFormat+"/"+texture.imageContentsHash+"/"+texture.filterMode+"/"+texture.wrapModeU+"/"+texture.wrapModeV+"/"+texture.wrapModeW+"/"+texture.anisoLevel+"/"+F(texture.mipMapBias);
            if(texture is Texture2D image)value+="/"+image.mipmapCount+"/"+image.format+"/"+image.isDataSRGB;
            if(texture is Texture2DArray images)value+="/"+images.depth+"/"+images.mipmapCount;
            if(texture is Cubemap cube)value+="/"+cube.mipmapCount+"/"+cube.format;
            if(texture is CubemapArray cubes)value+="/"+cubes.cubemapCount+"/"+cubes.mipmapCount;
            return value;
        }
        private static string Hierarchy(Transform t)=>t.parent==null?t.name:Hierarchy(t.parent)+"/"+t.name;
        private static string Hash(byte[] data){using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();}
        private static string F(float n)=>n.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
        private static string V(Vector3 n)=>F(n.x)+","+F(n.y)+","+F(n.z);
        private static string Q(Quaternion n)=>F(n.x)+","+F(n.y)+","+F(n.z)+","+F(n.w);
        private static string V2(Vector2 n)=>F(n.x)+","+F(n.y);
        private static string V4(Vector4 n)=>F(n.x)+","+F(n.y)+","+F(n.z)+","+F(n.w);
        private static string V4(Color n)=>F(n.r)+","+F(n.g)+","+F(n.b)+","+F(n.a);
    }
}
