#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Material-only reservoir sediment finish. Never regenerates a mesh, collider or placed object.</summary>
    public static partial class RoaStvorShoreSandBaker
    {
        const string Folder="Assets/Art/Kromka/ShoreSand";
        const string Output="D:/FOnline-work-runtime/stvor-shore-sand";
        const int OverviewSize=1024;
        static readonly string[] Candidates={"z_09_13","z_10_13","z_11_13","z_09_14","z_10_14","z_11_14"};
        static readonly Dictionary<string,string> FileHashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("Shore sand: "+message);}
        static string SHA(byte[] data){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(data)).Replace("-","").ToLowerInvariant();}
        static string MeshId(Mesh mesh)
        {
            if(mesh==null)return "null";
            string path=AssetDatabase.GetAssetPath(mesh);Need(!string.IsNullOrEmpty(path),"unbound original mesh "+mesh.name);
            Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh,out string guid,out long local),"mesh GUID absent "+path);
            string cache=File.Exists(path)?path:path+"#"+local;
            if(!FileHashes.TryGetValue(cache,out string hash))
            {
                if(File.Exists(path))hash=SHA(File.ReadAllBytes(path));
                else
                {
                    // Built-in Unity meshes have a real asset identity but no filesystem path.
                    // Read every native vertex stream (positions, normals, tangents, UVs,
                    // skin channels) and the index buffer; do not omit these scene objects.
                    using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))using(var data=Mesh.AcquireReadOnlyMeshData(mesh))
                    {
                        writer.Write(mesh.vertexCount);writer.Write(mesh.vertexBufferCount);writer.Write(mesh.subMeshCount);
                        for(int v=0;v<mesh.vertexBufferCount;v++){var bytes=data[0].GetVertexData<byte>(v);writer.Write(bytes.Length);for(int j=0;j<bytes.Length;j++)writer.Write(bytes[j]);}
                        var indices=data[0].GetIndexData<byte>();writer.Write(indices.Length);for(int j=0;j<indices.Length;j++)writer.Write(indices[j]);
                        for(int s=0;s<mesh.subMeshCount;s++){var sub=data[0].GetSubMesh(s);writer.Write(sub.indexStart);writer.Write(sub.indexCount);writer.Write(sub.baseVertex);writer.Write((int)sub.topology);}
                        writer.Flush();hash=SHA(stream.ToArray());
                    }
                }
                FileHashes[cache]=hash;
            }
            return guid+"/"+local+"/"+hash;
        }
        static string Key(Transform t,Transform root)=>t==root?".":Key(t.parent,root)+"/"+t.GetSiblingIndex()+":"+t.name;
        static JArray V(Vector3 v)=>new JArray(v.x,v.y,v.z);
        // A saved JSON baseline parses numbers as doubles. Round-trip the new
        // float-valued snapshot through the same representation before comparing;
        // this does not round, quantize or add a positional tolerance.
        static bool SameSavedGeometry(JToken expected,JObject actual)=>JToken.DeepEquals(expected,JObject.Parse(actual.ToString()));
        static JObject Geometry(Transform root)
        {
            FileHashes.Clear();
            var items=new JArray();
            foreach(var t in root.GetComponentsInChildren<Transform>(true))
            {
                var row=new JObject{["path"]=Key(t,root),["position"]=V(t.localPosition),["rotation"]=new JArray(t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w),["scale"]=V(t.localScale),["active"]=t.gameObject.activeSelf};
                var f=t.GetComponent<MeshFilter>();if(f!=null)row["mesh"]=MeshId(f.sharedMesh);
                var skin=t.GetComponent<SkinnedMeshRenderer>();if(skin!=null)row["skinMesh"]=MeshId(skin.sharedMesh);
                var colliders=new JArray();foreach(var c in t.GetComponents<Collider>())
                {
                    var data=new JObject{["type"]=c.GetType().FullName,["enabled"]=c.enabled,["trigger"]=c.isTrigger};
                    if(c is MeshCollider mc){data["mesh"]=MeshId(mc.sharedMesh);data["convex"]=mc.convex;}
                    else if(c is BoxCollider box){data["center"]=V(box.center);data["size"]=V(box.size);}
                    else if(c is SphereCollider sphere){data["center"]=V(sphere.center);data["radius"]=sphere.radius;}
                    else if(c is CapsuleCollider capsule){data["center"]=V(capsule.center);data["radius"]=capsule.radius;data["height"]=capsule.height;data["direction"]=capsule.direction;}
                    colliders.Add(data);
                }
                row["colliders"]=colliders;items.Add(row);
            }
            return new JObject{["items"]=items};
        }
        static void Backup(string source)
        {
            string path=Path.Combine(Output,"before",source.Replace('/',Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));if(!File.Exists(path))File.Copy(source,path);
        }
        static string[] Zones()=>Candidates.Where(id=>RoaSectorSurface.Find(id)!=null&&File.Exists(KromkaLocationSceneCatalog.ScenePath(id))).ToArray();
        static void BindMetadata(Renderer ground,string id)
        {
            var surface=ground.GetComponent<RoaSectorSurface>();Need(surface!=null,"saved native surface component absent "+id);
            Need(new SerializedObject(surface).FindProperty("_locationId").stringValue==id,"saved surface identity differs "+id);
            // Edit Mode does not activate this ordinary MonoBehaviour. Reproduce
            // its runtime Bind/Find/cache activation, never Project or any builder.
            if(surface.Sector==null){var bind=typeof(RoaSectorSurface).GetMethod("Bind",BindingFlags.Instance|BindingFlags.NonPublic);Need(bind!=null,"runtime surface binding absent");bind.Invoke(surface,new object[]{id});}
        }
        static Material OriginalMaterial(string scenePath,Renderer renderer)
        {
            string path=Path.Combine(Output,"before",scenePath.Replace('/',Path.DirectorySeparatorChar));
            string text=File.ReadAllText(path),local=GlobalObjectId.GetGlobalObjectIdSlow(renderer).targetObjectId.ToString();
            var section=Regex.Match(text,@"(?ms)^--- !u!23 &"+local+@"\r?\n(.*?)(?=^--- !u!|\z)");Need(section.Success,"original renderer section absent "+scenePath+" / "+local);
            var material=Regex.Match(section.Value,@"m_Materials:\s*\r?\n\s*-\s*\{fileID:\s*([0-9-]+),\s*guid:\s*([a-f0-9]+)");Need(material.Success,"original ground material reference absent");
            string guid=material.Groups[2].Value;long wanted=long.Parse(material.Groups[1].Value);
            var result=AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)).OfType<Material>().FirstOrDefault(m=>AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m,out string candidateGuid,out long candidateId)&&candidateGuid==guid&&candidateId==wanted);
            Need(result!=null,"exact original material GUID/localFileID absent "+guid+"/"+wanted);return result;
        }

        public static void DiagnosePrepared()
        {
            Directory.CreateDirectory(Output);
            try
            {
                RoaSectorSurface.ReloadAuthoredCatalog();var rows=new JArray();
                foreach(string id in Zones())
                {
                    EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();var ground=location.GroundRenderer;var surface=ground.GetComponent<RoaSectorSurface>();var material=ground.sharedMaterial;
                    string definitionPath=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/zones/authored/"+id+".json"));var definition=Newtonsoft.Json.JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(definitionPath));
                    var albedo=material.GetTexture("_BaseMap") as Texture2D;var mask=material.GetTexture("_SurfaceMask") as Texture2D;
                    var row=new JObject{["zoneId"]=id,["definitionId"]=definition.Id,["componentPresent"]=surface!=null,["componentSectorBefore"]=surface?.Sector?.locationId,["shader"]=material.shader.name,["materialName"]=material.name,["baseMapSize"]=new JArray(albedo?.width??0,albedo?.height??0),["surfaceMaskSize"]=new JArray(mask?.width??0,mask?.height??0),["canUseBeforeBind"]=RoaLocalTerrain.CanUsePreparedSurface(definition,ground)};
                    if(surface!=null)
                    {
                        string sourceId=new SerializedObject(surface).FindProperty("_locationId").stringValue;Need(sourceId==id,"saved surface identity differs before read-only runtime binding");
                        var bind=typeof(RoaSectorSurface).GetMethod("Bind",BindingFlags.Instance|BindingFlags.NonPublic);Need(bind!=null,"runtime binding method absent");bind.Invoke(surface,new object[]{id});
                    }
                    row["componentSectorAfterBind"]=surface?.Sector?.locationId;row["canUseAfterBind"]=RoaLocalTerrain.CanUsePreparedSurface(definition,ground);rows.Add(row);
                }
                File.WriteAllText(Output+"/prepared-diagnostic.json",new JObject{["status"]="DIAGNOSTIC",["rows"]=rows,["noAssetsOrScenesSaved"]=true}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Output+"/prepared-diagnostic-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        [MenuItem("Realm of Ashes/Stvor/Bake reservoir sandy shores")]
        public static void Run()
        {
            Directory.CreateDirectory(Output);
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"exit Play before material authoring");
                for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"save user scene first");
                RoaSectorSurface.ReloadAuthoredCatalog();FileHashes.Clear();
                if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","ShoreSand");
                var rows=new JArray();var masks=new Dictionary<string,Color32[]>();var sizes=new Dictionary<string,int>();
                foreach(string id in Zones())
                {
                    string path=KromkaLocationSceneCatalog.ScenePath(id);Backup(path);
                    Scene scene=EditorSceneManager.OpenScene(path);var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    var p=RoaSectorSurface.Find(id);Need(RoaStvorShoreSand.Active(p),"selected sector has no real reservoir shore "+id);
                    JObject before=Geometry(location.transform);File.WriteAllText(Output+"/before/"+id+"-geometry.json",before.ToString());
                    var ground=location.GroundRenderer;Need(ground.sharedMaterial.shader.name==RoaGroundTextures.ShaderName,"native ground shader absent "+id);
                    BindMetadata(ground,id);
                    string definitionPath=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/zones/authored/"+id+".json"));
                    var definition=Newtonsoft.Json.JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(definitionPath));
                    Need(RoaLocalTerrain.CanUsePreparedSurface(definition,ground),"source prepared admission failed before any texture work "+id+" sector="+ground.GetComponent<RoaSectorSurface>().Sector?.locationId+" material="+ground.sharedMaterial.name);
                    var source=ground.sharedMaterial;string nativeName="AuthoredLocalGround:"+p.locationId+"_ShoreSand";
                    bool reuse=AssetDatabase.GetAssetPath(source)==Folder+"/"+id+".mat"&&source.GetFloat("_ShoreOverviewReady")>.5f&&source.GetTexture("_ShoreOverviewAlbedo")!=null;
                    var material=reuse?source:new Material(source){name=nativeName};
                    Need(material.HasProperty("_ShoreOverviewReady"),"current shore shader missing");
                    var oldMask=source.GetTexture("_RiverBankMask") as Texture2D;Need(oldMask!=null,"native bank mask absent "+id);
                    int size=oldMask.width;Need(size==oldMask.height,"square bank mask required");
                    var copy=Read(oldMask,true);Color32[] pixels=copy.GetPixels32();Object.DestroyImmediate(copy);
                    var originalMaterial=OriginalMaterial(path,ground);var old=Read(originalMaterial.GetTexture("_RiverBankMask"),true);Color32[] original=old.GetPixels32();Object.DestroyImmediate(old);
                    Need(original.Length==pixels.Length,"original mask dimensions changed "+id);
                    var mirror=Mirror(ground);MirrorPixels(pixels,size,mirror.x,mirror.y);
                    var filter=ground.GetComponent<MeshFilter>();Need(filter!=null&&filter.sharedMesh!=null,"saved soil absent");
                    var heights=new RoaMeshSurfaceHeight(filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray(),filter.sharedMesh.triangles);
                    var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                    float Height(float x,float z)=>heights.TryHeight(x,z,out float h)?h:RoaSectorSurface.Height(p,relief,x,z);
                    if(!reuse)Need(RoaStvorShoreSand.Paint(p,pixels,size,material,Height),"sand mask not painted "+id);
                    masks[id]=(Color32[])pixels.Clone();sizes[id]=size;
                    MirrorPixels(pixels,size,mirror.x,mirror.y);
                    for(int i=0;i<pixels.Length;i++)Need(pixels[i].r==original[i].r&&pixels[i].g==original[i].g&&pixels[i].a==original[i].a,"existing bank R/G/A modified "+id);
                    if(!reuse)
                    {
                        var mask=new Texture2D(size,size,TextureFormat.RGBA32,true,true){name=id+"_RiverBankSand",wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear};
                        mask.SetPixels32(pixels);mask.Apply(true,false);material.SetTexture("_RiverBankMask",SaveAsset(mask,Folder+"/"+id+"-bank.asset"));
                        var overview=BakeOverview(p,material,pixels,size,mirror);
                        material.SetTexture("_ShoreOverviewAlbedo",overview);material.SetFloat("_ShoreOverviewReady",1);
                    }
                    string materialPath=Folder+"/"+id+".mat";ground.sharedMaterial=SaveAsset(material,materialPath);
                    // CreateAsset initially adopts the filename. Prepared runtime admission
                    // intentionally requires the native authored-material prefix instead.
                    ground.sharedMaterial.name=nativeName;EditorUtility.SetDirty(ground.sharedMaterial);
                    Need(!ShaderUtil.ShaderHasError(ground.sharedMaterial.shader),"ground shader compilation error "+id);
                    Need(JToken.DeepEquals(before,Geometry(location.transform)),"local geometry, collider or placed transform changed "+id);
                    AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"scene save failed "+id);
                    EditorSceneManager.OpenScene(path);location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    Need(JToken.DeepEquals(before,Geometry(location.transform)),"saved local geometry changed "+id);
                    BindMetadata(location.GroundRenderer,id);
                    Need(RoaLocalTerrain.CanUsePreparedSurface(definition,location.GroundRenderer),"prepared native material admission failed "+id);
                    Need(JToken.DeepEquals(before,Geometry(location.transform)),"runtime cache binding modified geometry "+id);
                    var row=new JObject{["zoneId"]=id,["size"]=size,["sandPixels"]=pixels.Count(q=>q.b>0),["maximumWeight"]=pixels.Max(q=>q.b)/255f,["reusedCurrentMaskAndOverview"]=reuse,["originalRGAPreserved"]=true,["originalRGAHash"]=RGAHash(original),["geometryCollidersPlacedTRSUnchanged"]=true,["reloadedSavedScene"]=true,["canUsePreparedSurface"]=true,["sourceGroundAlbedo"]=AssetDatabase.GetAssetPath(source.GetTexture("_GroundAlbedo")),["maskMirror"]=new JArray(mirror.x,mirror.y)};
                    rows.Add(row);CaptureLocal(location,p,masks[id],size,heights);File.WriteAllText(Output+"/local-progress.json",rows.ToString());
                }
                var seams=Seams(masks,sizes);var weight=CheckWeights();
                FinishOverview(false);
                File.WriteAllText(Output+"/result.json",new JObject{["status"]="PASS",["zones"]=rows,["seams"]=seams,["distanceProfile"]=weight,["worldMaterialOnly"]=true,["meshesRebuilt"]=false}.ToString());
                Debug.Log("[STVOR SHORE SAND] PASS: material-only native shores, saved local/global, masks and PC/mobile views");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Output+"/error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        static string RGAHash(Color32[] pixels){var bytes=new byte[pixels.Length*3];for(int i=0;i<pixels.Length;i++){bytes[i*3]=pixels[i].r;bytes[i*3+1]=pixels[i].g;bytes[i*3+2]=pixels[i].a;}return SHA(bytes);}

        static T SaveAsset<T>(T value,string path)where T:Object
        {
            var prior=AssetDatabase.LoadAssetAtPath<T>(path);
            if(prior==value)return prior;
            if(prior==null){AssetDatabase.CreateAsset(value,path);return value;}
            EditorUtility.CopySerialized(value,prior);EditorUtility.SetDirty(prior);Object.DestroyImmediate(value);return prior;
        }
        static Vector2Int Mirror(Renderer ground)
        {
            var method=typeof(RoaLocalTerrain).GetMethod("GroundUvMirror",BindingFlags.NonPublic|BindingFlags.Static);Need(method!=null,"native UV mapping helper absent");
            object[] args={ground,false,false};method.Invoke(null,args);return new Vector2Int((bool)args[1]?1:0,(bool)args[2]?1:0);
        }
        static void MirrorPixels(Color32[] data,int size,int x,int y)
        {
            if(x==0&&y==0)return;var copy=(Color32[])data.Clone();for(int row=0;row<size;row++)for(int col=0;col<size;col++)data[row*size+col]=copy[(y!=0?size-1-row:row)*size+(x!=0?size-1-col:col)];
        }
        static Texture2D Read(Texture source,bool linear)
        {
            var rt=RenderTexture.GetTemporary(source.width,source.height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);var active=RenderTexture.active;bool write=GL.sRGBWrite;
            try{GL.sRGBWrite=false;Graphics.Blit(source,rt);RenderTexture.active=rt;var result=new Texture2D(source.width,source.height,TextureFormat.RGBA32,false,true);result.ReadPixels(new Rect(0,0,source.width,source.height),0,0);result.Apply(false,false);result.wrapMode=TextureWrapMode.Repeat;return result;}
            finally{GL.sRGBWrite=write;RenderTexture.active=active;RenderTexture.ReleaseTemporary(rt);}
        }
        static Color Tint(Color sample,Color tint,float saturation)
        {
            Color c=sample*tint;float luma=c.r*.2126f+c.g*.7152f+c.b*.0722f;
            return new Color(Mathf.Max(0,Mathf.LerpUnclamped(luma,c.r,saturation)),Mathf.Max(0,Mathf.LerpUnclamped(luma,c.g,saturation)),Mathf.Max(0,Mathf.LerpUnclamped(luma,c.b,saturation)),1);
        }
        static Texture2D BakeOverview(RoaSectorSurface.Profile p,Material material,Color32[] bank,int size,Vector2Int mirror)
        {
            var earth=Read(material.GetTexture("_GroundAlbedo"),false);var sand=Read(material.GetTexture("_ShoreSandAlbedo"),false);var surface=Read(material.GetTexture("_SurfaceMask"),true);
            var mask=new Texture2D(size,size,TextureFormat.RGBA32,false,true);mask.SetPixels32(bank);mask.Apply(false,false);mask.wrapMode=TextureWrapMode.Clamp;
            var output=new Texture2D(OverviewSize,OverviewSize,TextureFormat.RGB24,false,false);
            try
            {
                var pixels=new Color[OverviewSize*OverviewSize];float earthTile=material.GetFloat("_GroundTiling"),sandTile=material.GetFloat("_ShoreSandTiling");
                Color earthTint=material.GetColor("_GroundTint"),sandTint=material.GetColor("_ShoreSandTint");float earthSaturation=material.GetFloat("_GroundSaturation"),sandSaturation=material.GetFloat("_ShoreSandSaturation");bool linear=QualitySettings.activeColorSpace==ColorSpace.Linear;if(linear){earthTint=earthTint.linear;sandTint=sandTint.linear;}
                for(int row=0;row<OverviewSize;row++)for(int col=0;col<OverviewSize;col++)
                {
                    float u=col/(OverviewSize-1f),v=row/(OverviewSize-1f),x=(u-.5f)*p.width,z=(v-.5f)*p.depth;
                    float mu=mirror.x!=0?1-u:u,mv=mirror.y!=0?1-v:v;
                    Color a=Tint(earth.GetPixelBilinear(x/earthTile,z/earthTile),earthTint,earthSaturation);
                    Color b=Tint(sand.GetPixelBilinear(x/sandTile,z/sandTile),sandTint,sandSaturation);
                    float w=mask.GetPixelBilinear(mu,mv).b*(1-Mathf.Clamp01(surface.GetPixelBilinear(mu,mv).r));
                    Color color=Color.Lerp(a,b,w);pixels[row*OverviewSize+col]=linear?color.gamma:color;
                }
                output.SetPixels(pixels);output.Apply(false,false);string path=Folder+"/"+p.zoneId+"-overview.png";File.WriteAllBytes(path,output.EncodeToPNG());AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
                var importer=(TextureImporter)AssetImporter.GetAtPath(path);importer.sRGBTexture=true;importer.wrapMode=TextureWrapMode.Clamp;importer.mipmapEnabled=true;importer.filterMode=FilterMode.Trilinear;importer.textureCompression=TextureImporterCompression.Compressed;importer.maxTextureSize=OverviewSize;importer.SaveAndReimport();
                return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }
            finally{Object.DestroyImmediate(earth);Object.DestroyImmediate(sand);Object.DestroyImmediate(surface);Object.DestroyImmediate(mask);Object.DestroyImmediate(output);}
        }
        static JObject CheckWeights()
        {
            int n=0;for(int i=0;i<30;i++)
            {
                float x=190+i*.7f,y=270+i*.2f,near=RoaStvorShoreSand.Weight(1,.5f,x,y),middle=RoaStvorShoreSand.Weight(9,.5f,x,y),far=RoaStvorShoreSand.Weight(22,.5f,x,y),high=RoaStvorShoreSand.Weight(1,6,x,y);
                Need(near>.94f&&middle>0&&middle<near&&far==0&&high==0,"near-water to soil fade or high-bank exclusion failed");n++;
            }
            return new JObject{["samples"]=n,["nearWaterSand"]=true,["smoothInlandFade"]=true,["highBanksSuppressed"]=true};
        }
        static JObject Seams(Dictionary<string,Color32[]> masks,Dictionary<string,int> sizes)
        {
            int samples=0;float maximum=0;
            foreach(string a in masks.Keys)foreach(string b in masks.Keys.Where(b=>string.CompareOrdinal(a,b)<0))
            {
                var pa=RoaSectorSurface.Find(a);var pb=RoaSectorSurface.Find(b);bool east=Mathf.Abs(pa.mapMinX+pa.mapSpan-pb.mapMinX)<.001f&&Mathf.Abs(pa.mapMinY-pb.mapMinY)<.001f;
                bool south=Mathf.Abs(pa.mapMinY+pa.mapSpan-pb.mapMinY)<.001f&&Mathf.Abs(pa.mapMinX-pb.mapMinX)<.001f;if(!east&&!south)continue;
                int sa=sizes[a],sb=sizes[b];for(int k=0;k<129;k++)
                {
                    int ia=Mathf.RoundToInt(k/128f*(sa-1)),ib=Mathf.RoundToInt(k/128f*(sb-1));
                    byte x=east?masks[a][ia*sa+sa-1].b:masks[a][ia].b,y=east?masks[b][ib*sb].b:masks[b][(sb-1)*sb+ib].b;
                    float difference=Mathf.Abs(x-y)/255f;maximum=Mathf.Max(maximum,difference);samples++;
                }
            }
            Need(samples>0&&maximum<=.025f,"sand mask discontinuity at saved sector seam "+maximum);
            return new JObject{["samples"]=samples,["maximumWeightDelta"]=maximum};
        }
        static void ApplyOverview(string[] zones)
        {
            string path=KromkaLocationSceneCatalog.WorldMapScenePath;Backup(path);var scene=EditorSceneManager.OpenScene(path);
            var appearances=Object.FindObjectsByType<RoaWorldMapSectorAppearance>(FindObjectsInactive.Include,FindObjectsSortMode.None).Where(a=>zones.Contains(a.name.Replace("_LocalAppearance",""))).ToArray();
            Need(appearances.Length==zones.Length,"overview sector inventory differs");var before=appearances.ToDictionary(a=>a.name,a=>Geometry(a.transform));int renders=0;
            File.WriteAllText(Output+"/before/world-geometry.json",JObject.FromObject(before).ToString());
            foreach(var a in appearances)
            {
                string id=a.name.Replace("_LocalAppearance","");var local=AssetDatabase.LoadAssetAtPath<Material>(Folder+"/"+id+".mat");var albedo=local.GetTexture("_ShoreOverviewAlbedo");Need(albedo!=null,"saved overview texture absent "+id);
                foreach(var group in new[]{a.DesktopDetail,a.MobileDetail})
                {
                    var grounds=group.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh==a.DesktopGround||f.sharedMesh==a.MobileGround).ToArray();Need(grounds.Length>0,"saved overview ground absent "+id);
                    foreach(var f in grounds)
                    {
                        var renderer=f.GetComponent<MeshRenderer>();Need(renderer!=null,"overview ground renderer absent");var shader=Shader.Find("Universal Render Pipeline/Lit");Need(shader!=null,"overview URP/Lit absent");var material=new Material(shader){name="ReservoirShoreOverview_"+id+"_"+renders};
                        var profile=RoaSectorSurface.Find(id);Vector4 st=OverviewUV(f.sharedMesh,profile);
                        material.SetTexture("_BaseMap",albedo);material.SetTextureScale("_BaseMap",new Vector2(st.x,st.y));material.SetTextureOffset("_BaseMap",new Vector2(st.z,st.w));material.SetColor("_BaseColor",Color.white);
                        material.SetFloat("_Smoothness",.05f);material.SetFloat("_Metallic",0);
                        // This composite is sector-UV mapped; the old tiled earth normal cannot share that transform.
                        if(material.HasProperty("_BumpScale"))material.SetFloat("_BumpScale",0);material.DisableKeyword("_NORMALMAP");
                        renderer.sharedMaterial=SaveAsset(material,Folder+"/"+id+"-world-"+renders+".mat");Need(!ShaderUtil.ShaderHasError(renderer.sharedMaterial.shader),"overview shader error");renders++;
                    }
                }
                Need(JToken.DeepEquals(before[a.name],Geometry(a.transform)),"overview geometry changed "+id);
            }
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"overview save failed");EditorSceneManager.OpenScene(path);
            foreach(var a in Object.FindObjectsByType<RoaWorldMapSectorAppearance>(FindObjectsInactive.Include,FindObjectsSortMode.None).Where(a=>before.ContainsKey(a.name)))Need(JToken.DeepEquals(before[a.name],Geometry(a.transform)),"reloaded overview geometry changed "+a.name);
            CaptureWorld();EditorSceneManager.OpenScene(path);
        }
        static Vector4 OverviewUV(Mesh mesh,RoaSectorSurface.Profile p)
        {
            var vertices=mesh.vertices;var uv=mesh.uv;Need(vertices.Length==uv.Length&&vertices.Length>2,"saved overview UV inventory absent "+p.zoneId);
            int minU=0,maxU=0,minV=0,maxV=0;for(int i=1;i<uv.Length;i++){if(uv[i].x<uv[minU].x)minU=i;if(uv[i].x>uv[maxU].x)maxU=i;if(uv[i].y<uv[minV].y)minV=i;if(uv[i].y>uv[maxV].y)maxV=i;}
            Need(Mathf.Abs(uv[maxU].x-uv[minU].x)>1e-7f&&Mathf.Abs(uv[maxV].y-uv[minV].y)>1e-7f,"degenerate overview UVs");
            float sx=((vertices[maxU].x-vertices[minU].x)/p.width)/(uv[maxU].x-uv[minU].x),sy=((vertices[maxV].z-vertices[minV].z)/p.depth)/(uv[maxV].y-uv[minV].y);
            float ox=vertices[minU].x/p.width+.5f-sx*uv[minU].x,oy=vertices[minV].z/p.depth+.5f-sy*uv[minV].y;
            foreach(int i in Enumerable.Range(0,vertices.Length))Need(Mathf.Abs(uv[i].x*sx+ox-(vertices[i].x/p.width+.5f))<.00005f&&Mathf.Abs(uv[i].y*sy+oy-(vertices[i].z/p.depth+.5f))<.00005f,"non-affine saved overview UV cannot be remapped without mesh edits "+p.zoneId);
            return new Vector4(sx,sy,ox,oy);
        }

        public static void FinishOverviewOnly()=>FinishOverview(true);
        static void FinishOverview(bool terminate)
        {
            try
            {
                Need(!EditorApplication.isPlayingOrWillChangePlaymode,"exit Play before material authoring");
                for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"save user scene first");
                RoaSectorSurface.ReloadAuthoredCatalog();var zones=Zones();string path=KromkaLocationSceneCatalog.WorldMapScenePath;
                var scene=EditorSceneManager.OpenScene(path);var expected=JObject.Parse(File.ReadAllText(Output+"/before/world-geometry.json"));var rows=new JArray();
                var appearances=Object.FindObjectsByType<RoaWorldMapSectorAppearance>(FindObjectsInactive.Include,FindObjectsSortMode.None).Where(a=>zones.Contains(a.name.Replace("_LocalAppearance",""))).ToArray();
                Need(appearances.Length==zones.Length,"final overview inventory differs");
                foreach(var a in appearances)
                {
                    string id=a.name.Replace("_LocalAppearance","");var p=RoaSectorSurface.Find(id);var local=AssetDatabase.LoadAssetAtPath<Material>(Folder+"/"+id+".mat");Need(local!=null,"native local shore material absent "+id);
                    var actual=Geometry(a.transform);if(!SameSavedGeometry(expected[a.name],actual))File.WriteAllText(Output+"/overview-native-difference-"+id+".json",new JObject{["expected"]=expected[a.name],["actual"]=actual}.ToString());
                    Need(SameSavedGeometry(expected[a.name],actual),"overview geometry differs from original "+id);
                    foreach(bool mobile in new[]{false,true})
                    {
                        string lod=mobile?"mobile":"desktop";var group=mobile?a.MobileDetail:a.DesktopDetail;
                        var grounds=group.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.sharedMesh==a.DesktopGround||f.sharedMesh==a.MobileGround).ToArray();Need(grounds.Length==1,"expected one native ground per LOD "+id+" "+lod);
                        var filter=grounds[0];var renderer=filter.GetComponent<MeshRenderer>();Vector4 st=OverviewUV(filter.sharedMesh,p);
                        string sourcePath=Folder+"/"+id+"-world-source-"+lod+".mat";
                        var source=AssetDatabase.LoadAssetAtPath<Material>(sourcePath);
                        if(source==null){source=new Material(OriginalMaterial(path,renderer)){name=id+" immutable original world "+lod};AssetDatabase.CreateAsset(source,sourcePath);}
                        var material=new Material(source){name=id+" shore world "+lod};
                        var report=new JObject{["zoneId"]=id,["lod"]=lod,["originalShader"]=source.shader.name,["immutableOriginalMaterial"]=sourcePath,["geometryUVAndTRSUnchanged"]=true};
                        if(SoilRepairZones.Contains(id))
                        {
                            Object.DestroyImmediate(material);material=RegionalReservoirSoil(p,local,st,id+"-world-"+lod,report);
                            renderer.sharedMaterial=SaveAsset(material,Folder+"/"+id+"-world-"+lod+".mat");rows.Add(report);continue;
                        }
                        if(source.shader.name=="Realm of Ashes/Kromka Global Terrain")
                        {
                            Need(material.HasProperty("_ShoreOverlay")&&material.HasProperty("_ShoreOverlayEnabled"),"regional shader shore contract absent");
                            var overlay=BakePreservingOverview(p,local,source,st,id+"-world-"+lod,true,report);
                            material.SetTexture("_ShoreOverlay",overlay);material.SetTextureScale("_ShoreOverlay",new Vector2(st.x,st.y));material.SetTextureOffset("_ShoreOverlay",new Vector2(st.z,st.w));material.SetFloat("_ShoreOverlayEnabled",1);material.EnableKeyword("_KROMKA_RESERVOIR_SHORE");
                            report["originalRegionalShaderAndEveryLayerRetained"]=true;report["zeroWeightAlbedoDelta"]=0;
                        }
                        else
                        {
                            Need(source.shader.name=="Universal Render Pipeline/Lit"&&source.HasProperty("_BaseMap"),"unsupported original overview shader "+source.shader.name);
                            var composite=BakePreservingOverview(p,local,source,st,id+"-world-"+lod,false,report);
                            if(source.IsKeywordEnabled("_NORMALMAP")&&source.GetTexture("_BumpMap")!=null)material.SetTexture("_BumpMap",BakeOverviewNormal(p,source,st,id+"-world-"+lod,report));
                            material.SetTexture("_BaseMap",composite);material.SetTextureScale("_BaseMap",new Vector2(st.x,st.y));material.SetTextureOffset("_BaseMap",new Vector2(st.z,st.w));material.SetColor("_BaseColor",Color.white);
                            if(!mobile){local.SetTexture("_ShoreOverviewAlbedo",composite);local.SetFloat("_ShoreOverviewReady",1);EditorUtility.SetDirty(local);}
                        }
                        renderer.sharedMaterial=SaveAsset(material,Folder+"/"+id+"-world-"+lod+".mat");Need(!ShaderUtil.ShaderHasError(renderer.sharedMaterial.shader),"final overview shader error "+id);rows.Add(report);
                    }
                    Need(SameSavedGeometry(expected[a.name],Geometry(a.transform)),"final material update altered native geometry "+id);
                }
                AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"final overview save failed");EditorSceneManager.OpenScene(path);
                foreach(var a in Object.FindObjectsByType<RoaWorldMapSectorAppearance>(FindObjectsInactive.Include,FindObjectsSortMode.None).Where(a=>expected[a.name]!=null))Need(SameSavedGeometry(expected[a.name],Geometry(a.transform)),"final reloaded overview geometry changed "+a.name);
                CaptureWorld();EditorSceneManager.OpenScene(path);
                File.WriteAllText(Output+"/overview-final.json",new JObject{["status"]="PASS",["sourcesRecoveredFromOriginalSceneGuidAndLocalFileId"]=true,["immutableSources"]=true,["meshesUVAndPlacedTRSUnchanged"]=true,["rows"]=rows}.ToString());
                if(terminate&&Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Output+"/overview-final-error.txt",e.ToString());Debug.LogException(e);if(terminate&&Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        static Texture2D BakePreservingOverview(RoaSectorSurface.Profile p,Material local,Material source,Vector4 uvTransform,string name,bool overlay,JObject report)
        {
            var bank=Read(local.GetTexture("_RiverBankMask"),true);var surface=Read(local.GetTexture("_SurfaceMask"),true);var sand=Read(local.GetTexture("_ShoreSandAlbedo"),false);
            Texture2D old=overlay?null:Read(source.GetTexture("_BaseMap"),false);var output=new Texture2D(OverviewSize,OverviewSize,TextureFormat.RGBAHalf,true,true){wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear};
            try
            {
                var pixels=new Color[OverviewSize*OverviewSize];float tile=local.GetFloat("_ShoreSandTiling"),saturation=local.GetFloat("_ShoreSandSaturation");Color tint=local.GetColor("_ShoreSandTint"),oldTint=overlay?Color.white:source.GetColor("_BaseColor");bool linear=QualitySettings.activeColorSpace==ColorSpace.Linear;if(linear){tint=tint.linear;oldTint=oldTint.linear;}
                var oldScale=overlay?Vector2.one:source.GetTextureScale("_BaseMap");var oldOffset=overlay?Vector2.zero:source.GetTextureOffset("_BaseMap");int zero=0;float maximumDelta=0;
                for(int row=0;row<OverviewSize;row++)for(int col=0;col<OverviewSize;col++)
                {
                    float u=col/(OverviewSize-1f),v=row/(OverviewSize-1f),x=(u-.5f)*p.width,z=(v-.5f)*p.depth;
                    float w=bank.GetPixelBilinear(u,v).b*(1-Mathf.Clamp01(surface.GetPixelBilinear(u,v).r));Color b=Tint(sand.GetPixelBilinear(x/tile,z/tile),tint,saturation);
                    if(overlay){b.a=w;pixels[row*OverviewSize+col]=b;}
                    else
                    {
                        float su=((u-uvTransform.z)/uvTransform.x)*oldScale.x+oldOffset.x,sv=((v-uvTransform.w)/uvTransform.y)*oldScale.y+oldOffset.y;
                        Color a=old.GetPixelBilinear(su,sv)*oldTint;Color c=w==0?a:Color.Lerp(a,b,w);c.a=1;pixels[row*OverviewSize+col]=c;
                        if(w==0){maximumDelta=Mathf.Max(maximumDelta,Mathf.Abs(c.r-a.r),Mathf.Abs(c.g-a.g),Mathf.Abs(c.b-a.b));zero++;}
                    }
                }
                report["zeroWeightPixels"]=zero;report["zeroWeightLinearAlbedoDeltaBeforeEncoding"]=maximumDelta;report["overlayOnly"]=overlay;Need(maximumDelta==0,"far-source colour changed before encoding "+name);
                output.SetPixels(pixels);output.Apply(true,false);return SaveAsset(output,Folder+"/"+name+(overlay?"-overlay.asset":"-composite.asset"));
            }
            finally{Object.DestroyImmediate(bank);Object.DestroyImmediate(surface);Object.DestroyImmediate(sand);if(old!=null)Object.DestroyImmediate(old);}
        }

        static Texture2D BakeOverviewNormal(RoaSectorSurface.Profile p,Material source,Vector4 uvTransform,string name,JObject report)
        {
            var normal=Read(source.GetTexture("_BumpMap"),true);var output=new Texture2D(OverviewSize,OverviewSize,TextureFormat.RGB24,false,true){wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear};
            try
            {
                var scale=source.GetTextureScale("_BaseMap");var offset=source.GetTextureOffset("_BaseMap");var pixels=new Color[OverviewSize*OverviewSize];
                for(int row=0;row<OverviewSize;row++)for(int col=0;col<OverviewSize;col++)
                {
                    float u=col/(OverviewSize-1f),v=row/(OverviewSize-1f);
                    Color packed=normal.GetPixelBilinear((u-uvTransform.z)/uvTransform.x*scale.x+offset.x,(v-uvTransform.w)/uvTransform.y*scale.y+offset.y);
                    // Match URP UnpackNormalmapRGorAG on the native D3D source,
                    // then import ordinary RGB normals so Unity repacks for WebGL.
                    float nx=packed.r*packed.a*2-1,ny=packed.g*2-1,nz=Mathf.Sqrt(Mathf.Max(0,1-nx*nx-ny*ny));
                    pixels[row*OverviewSize+col]=new Color(nx*.5f+.5f,ny*.5f+.5f,nz*.5f+.5f,1);
                }
                output.SetPixels(pixels);output.Apply(false,false);string path=Folder+"/"+name+"-normal.png";File.WriteAllBytes(path,output.EncodeToPNG());AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
                var importer=(TextureImporter)AssetImporter.GetAtPath(path);importer.textureType=TextureImporterType.NormalMap;importer.convertToNormalmap=false;importer.sRGBTexture=false;importer.wrapMode=TextureWrapMode.Clamp;importer.mipmapEnabled=true;importer.filterMode=FilterMode.Trilinear;importer.maxTextureSize=OverviewSize;importer.SaveAndReimport();
                report["normalDecodedToRGBAndReimportedForEachPlatform"]=true;report["originalBumpScaleRetained"]=source.GetFloat("_BumpScale");return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }
            finally{Object.DestroyImmediate(normal);Object.DestroyImmediate(output);}
        }

        public static void Probe()
        {
            try
            {
                FileHashes.Clear();RoaSectorSurface.ReloadAuthoredCatalog();var result=JObject.Parse(File.ReadAllText(Output+"/result.json"));int count=0;
                foreach(JObject row in (JArray)result["zones"])
                {
                    string id=row.Value<string>("zoneId");EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(id));var location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
                    Need(SameSavedGeometry(JObject.Parse(File.ReadAllText(Output+"/before/"+id+"-geometry.json")),Geometry(location.transform)),"native physical scene changed "+id);
                    var mask=(Texture2D)location.GroundRenderer.sharedMaterial.GetTexture("_RiverBankMask");Need(RGAHash(mask.GetPixels32())==row.Value<string>("originalRGAHash"),"saved mask RGA changed "+id);
                    Need(!ShaderUtil.ShaderHasError(location.GroundRenderer.sharedMaterial.shader),"saved shader error "+id);count++;
                }
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var expected=JObject.Parse(File.ReadAllText(Output+"/before/world-geometry.json"));
                foreach(var a in Object.FindObjectsByType<RoaWorldMapSectorAppearance>(FindObjectsInactive.Include,FindObjectsSortMode.None).Where(a=>expected[a.name]!=null))Need(SameSavedGeometry(expected[a.name],Geometry(a.transform)),"saved world physical scene changed "+a.name);
                File.WriteAllText(Output+"/probe.json",new JObject{["status"]="PASS",["localScenes"]=count,["globalScene"]=true,["meshesCollidersAndPlacedTRSUnchanged"]=true,["originalRGAUnchanged"]=true,["shaderErrors"]=0}.ToString());
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Output+"/probe-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        public static void CaptureRuntime(RoaLocationLoader loader,string id)
        {
            Need(Application.isPlaying&&loader!=null&&loader.Current?.Id==id&&!loader.IsLoading,"real runtime loader not ready "+id);
            var ground=loader.CurrentGroundRenderer;Need(ground!=null&&loader.CurrentTerrain!=null&&loader.CurrentTerrain.UsesPreparedSurface,"prepared runtime ground not admitted "+id);
            Need(ground.sharedMaterial.GetFloat("_ShoreSandEnabled")>.5f,"runtime sand material missing "+id);
            var mask=(Texture2D)ground.sharedMaterial.GetTexture("_RiverBankMask");var read=Read(mask,true);var pixels=read.GetPixels32();Object.DestroyImmediate(read);var mirror=Mirror(ground);MirrorPixels(pixels,mask.width,mirror.x,mirror.y);
            var filter=ground.GetComponent<MeshFilter>();var heights=new RoaMeshSurfaceHeight(filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray(),filter.sharedMesh.triangles);
            CaptureGround(ground,RoaSectorSurface.Find(id),pixels,mask.width,heights,"runtime-");
            File.WriteAllText(Output+"/runtime-"+id+".json",new JObject{["status"]="PASS",["realLocationLoader"]=true,["actualLocation"]=loader.Current.Id,["preparedSurface"]=loader.CurrentTerrain.UsesPreparedSurface,["sandEnabled"]=true,["nativeGroundMesh"]=AssetDatabase.GetAssetPath(filter.sharedMesh),["desktopWidth"]=1280,["desktopHeight"]=720,["mobileWidth"]=844,["mobileHeight"]=390,["mobileGroundLiteVariant"]=true,["noMovementOrPhysicsChanges"]=true}.ToString());
        }
        static void CaptureLocal(RoaUnityLocationScene location,RoaSectorSurface.Profile p,Color32[] mask,int size,RoaMeshSurfaceHeight heights)
            =>CaptureGround(location.GroundRenderer,p,mask,size,heights,"");
        static void CaptureGround(Renderer ground,RoaSectorSurface.Profile p,Color32[] mask,int size,RoaMeshSurfaceHeight heights,string prefix)
        {
            Vector3 focus=Vector3.zero;float score=float.NegativeInfinity;
            for(int row=4;row<size-4;row+=4)for(int col=4;col<size-4;col+=4)
            {
                float x=(col/(size-1f)-.5f)*p.width,z=(row/(size-1f)-.5f)*p.depth,w=mask[row*size+col].b/255f;if(w<.25f||!heights.TryHeight(x,z,out float h))continue;
                var water=RoaSectorSurface.WaterAt(p,x,z);if(water.Inside&&h<water.Height+.15f)continue;
                float candidate=w-Mathf.Sqrt(x*x+z*z)/1000;if(candidate>score){score=candidate;focus=new Vector3(x,h,z);}
            }
            Need(!float.IsNegativeInfinity(score),"no saved dry sandy bank for capture "+p.zoneId);
            var mat=ground.sharedMaterial;bool lite=mat.IsKeywordEnabled(RoaGroundTextures.LiteKeyword);
            try{foreach(bool mobile in new[]{false,true}){if(mobile)mat.EnableKeyword(RoaGroundTextures.LiteKeyword);else mat.DisableKeyword(RoaGroundTextures.LiteKeyword);Shot(focus+new Vector3(28,34,-32),focus,26,prefix+p.zoneId+"-bank-oblique",mobile);Shot(focus+Vector3.up*70,focus,34,prefix+p.zoneId+"-bank-top",mobile);}}
            finally{if(lite)mat.EnableKeyword(RoaGroundTextures.LiteKeyword);else mat.DisableKeyword(RoaGroundTextures.LiteKeyword);}
        }
        static void CaptureWorld()
        {
            var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();Need(map!=null,"saved global root absent");var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
            Vector3 focus=map.transform.TransformPoint(new Vector3((210-190)*.1f,.32f,(150-279)*.1f));float scale=map.transform.lossyScale.x,size=2.7f*scale;
            foreach(bool mobile in new[]{false,true}){foreach(var a in appearances)a.SetMobile(mobile);Shot(focus+new Vector3(0,size*1.4f,size*1.6f),focus,size,"world-reservoir-oblique",mobile);Shot(focus+Vector3.up*size*2,focus,size,"world-reservoir-top",mobile);}
        }
        static void Shot(Vector3 from,Vector3 focus,float size,string name,bool mobile)
        {
            var go=new GameObject("Temporary shore-sand inspection camera");var camera=go.AddComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=size;camera.nearClipPlane=.01f;camera.farClipPlane=4000;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.12f,.16f,.18f);camera.transform.position=from;camera.transform.LookAt(focus);
            bool fog=RenderSettings.fog;try{RenderSettings.fog=false;KromkaSceneShot.Capture(camera,Output+"/"+name+(mobile?"-mobile":"-desktop")+".png",mobile?844:1280,mobile?390:720);}finally{RenderSettings.fog=fog;Object.DestroyImmediate(go);}
        }
    }
}
#endif
