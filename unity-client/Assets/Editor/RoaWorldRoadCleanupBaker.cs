#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Kromka.EditorTools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Approved presentation-only delivery. Never regenerates, retags or renames native geometry.</summary>
    public static class RoaWorldRoadCleanupBaker
    {
        const string Work="D:/FOnline-work-runtime/world-road-cleanup",Folder="Assets/Art/Kromka/RoadCleanup";
        static readonly HashSet<string> Protected=new HashSet<string>{"z_10_10","z_09_13","z_10_13","z_10_14"};
        static JObject Computed;
        static readonly HashSet<string> UsedComputed=new HashSet<string>(StringComparer.Ordinal);
        static void CheckFile(JObject row)=>Need(File.Exists(row.Value<string>("path"))&&Sha(row.Value<string>("path"))==row.Value<string>("sha256"),"frozen input changed: "+row.Value<string>("path"));
        static void LoadComputed()
        {
            Computed=JObject.Parse(File.ReadAllText(Work+"/computed-world-road-artifacts.json"));UsedComputed.Clear();
            Need(Computed.Value<string>("schema")=="roa.computedRoadArtifactBinding.v1","computed manifest schema");
            CheckFile((JObject)Computed["generationSourceArchive"]);CheckFile((JObject)Computed["generationLog"]);CheckFile((JObject)Computed["worldScene"]);
            foreach(string group in new[]{"producers","inputs","receipts","localScenes","worldDirectDependencies","outputs"})foreach(JObject row in (JArray)Computed[group])
            {CheckFile(row);if(row["metaSHA256"]!=null)Need(Sha(row.Value<string>("path")+".meta")==row.Value<string>("metaSHA256"),"frozen asset identity changed");}
            var expected=((JArray)Computed["outputs"]).OfType<JObject>().Select(r=>r.Value<string>("path")).ToHashSet(StringComparer.Ordinal);
            Need(expected.Count==401&&Directory.GetFiles(Folder,"*-roads.asset").Select(p=>p.Replace('\\','/')).ToHashSet(StringComparer.Ordinal).SetEquals(expected),"computed output set changed");
            Need(((JArray)Computed["completedZoneIds"]).Count==193&&((JArray)Computed["localScenes"]).Count==193,"incomplete computed generation");
        }
        static Mesh ComputedMesh(string path)
        {
            var row=((JArray)Computed["outputs"]).OfType<JObject>().Single(r=>r.Value<string>("path")==path);
            Need(UsedComputed.Add(path),"computed mesh bound twice: "+path);CheckFile(row);var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            Need(mesh!=null&&ObjectIdentity(mesh)==row.Value<string>("guid")+":"+row.Value<long>("fileId"),"computed mesh GUID/fileID changed: "+path);return mesh;
        }
        static void VerifyBridgeClipLiteral()
        {
            string current=Folder+"/z_09_07-desktop-roads.asset",baseline=Work+"/z0907-original-clip-output.asset";
            string Normalize(string path,out string name)
            {
                string text=File.ReadAllText(path);var matches=System.Text.RegularExpressions.Regex.Matches(text,@"(?m)^  m_Name: ([^\r\n]*)");
                Need(matches.Count==1,"one root mesh name required");var value=matches[0].Groups[1];name=value.Value;
                Need(name=="z_09_07-desktop-roads"||name=="WorldSectorRoads_z_09_07_desktop","unexpected mesh metadata name");
                return text.Remove(value.Index,value.Length);
            }
            string a=Normalize(current,out string currentName),b=Normalize(baseline,out string baselineName);Need(a==b,"memoized mesh differs beyond the sole root m_Name field");
            File.WriteAllText(Work+"/bridge-clip-equivalence.json",new JObject{["status"]="PASS",["zoneId"]="z_09_07",["currentAssetSHA256"]=Sha(current),["baselineAssetSHA256"]=Sha(baseline),["currentRootName"]=currentName,["baselineRootName"]=baselineName,["excludedOnlySingleRootNameValue"]=true,["literalRemainingPayloadSHA256"]=Hash(Encoding.UTF8.GetBytes(a)),["allVerticesNormalsUVsSubmeshesAndIndicesLiteral"]=true}.ToString());
        }
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("World road delivery: "+why);}
        static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static readonly Dictionary<string,(long length,long ticks,string hash)> FileHashes=new Dictionary<string,(long,long,string)>();
        static string Sha(string path){var info=new FileInfo(path);if(FileHashes.TryGetValue(path,out var old)&&old.length==info.Length&&old.ticks==info.LastWriteTimeUtc.Ticks)return old.hash;using(var sha=SHA256.Create())using(var stream=File.OpenRead(path)){string hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();FileHashes[path]=(info.Length,info.LastWriteTimeUtc.Ticks,hash);return hash;}}
        static string AssetDigest(Object asset)
        {
            string path=AssetDatabase.GetAssetPath(asset);
            if(File.Exists(path))return Sha(path);
            Need(path=="Library/unity default resources"||path=="Resources/unity_builtin_extra","missing physical asset file: "+path);
            return "unity-builtin:"+ObjectIdentity(asset);
        }
        static void ValidatePairWithNode()
        {
            // Use the canonical JS payload encoder and graph validator. A JSON.NET
            // round-trip can format small numbers differently from JSON.stringify.
            string node=Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_NODE22")??"D:/FOnline-work-runtime/node22/node-v22.15.0-win-x64/node.exe";
            Need(File.Exists(node),"pinned Node 22 required for approved pair validation");
            const string script="const fs=require('node:fs');const m=require('./src/server/road-presentation-navigation.js');const l=JSON.parse(fs.readFileSync('data/kromka/road-presentation-layouts.json','utf8'));const n=JSON.parse(fs.readFileSync('data/kromka/road-presentation-navigation.json','utf8'));m.createRegistry(l,n);process.stdout.write('APPROVED_PAIR_VALID');";
            using(var process=new System.Diagnostics.Process())
            {
                process.StartInfo=new System.Diagnostics.ProcessStartInfo{FileName=node,Arguments="-e \""+script+"\"",WorkingDirectory=Path.GetFullPath(Application.dataPath+"/../.."),UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                Need(process.Start(),"could not start read-only approved pair validator");string output=process.StandardOutput.ReadToEnd();string error=process.StandardError.ReadToEnd();Need(process.WaitForExit(60000),"approved pair validator timeout");Need(process.ExitCode==0&&output=="APPROVED_PAIR_VALID","approved pair validation failed: "+error);
            }
        }
        static string CatalogSource()
        {
            using(var input=File.OpenText("../data/kromka/sector-surfaces.json"))using(var reader=new JsonTextReader(input))
                while(reader.Read())if(reader.TokenType==JsonToken.PropertyName&&reader.Depth==1&&(string)reader.Value=="sourceHash"){Need(reader.Read()&&reader.TokenType==JsonToken.String,"invalid source hash");return (string)reader.Value;}
            throw new InvalidOperationException("Missing native catalog source hash");
        }
        static JObject Guard(string selectedLocation=null)
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"requires saved Edit mode");
            Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_ROAD_PRESENTATION_DRAFT"))&&Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_CANDIDATE")!="1","draft publication prohibited");
            string layoutPath="../data/kromka/road-presentation-layouts.json",navPath="../data/kromka/road-presentation-navigation.json";
            var layout=JObject.Parse(File.ReadAllText(layoutPath));var nav=JObject.Parse(File.ReadAllText(navPath));
            Need(layout.Value<string>("sourceCatalogHash")==CatalogSource(),"native source catalog changed");
            foreach(var input in new[]{layout,nav})Need(input["approval"]?.Value<string>("state")=="approved"&&input["approval"]?.Value<bool>("nativeAccepted")==true,"both presentation and navigation need native approval");
            Need(layout.Value<string>("schema")=="roa.roadPresentationLayouts.v1"&&nav.Value<string>("schema")=="roa.roadPresentationNavigation.v1","schema mismatch");
            ValidatePairWithNode();
            string resource="Assets/Resources/RealmOfAshes/RoadPresentationLayouts.json";
            Need(Sha(resource)==Sha(layoutPath),"Unity/server presentation differs");
            RoaRoadPresentation.Reload();Need(RoaRoadPresentation.Revision==layout.Value<string>("roadPresentationSHA"),"active presentation differs");
            foreach(var row in ((JArray)layout["profiles"]).OfType<JObject>()
                .Where(row=>selectedLocation==null||row.Value<string>("locationId")==selectedLocation))
            {
                var p=RoaSectorSurface.Find(row.Value<string>("locationId"));Need(p!=null&&p.zoneId==row.Value<string>("zoneId"),"source owner changed");
                RoaRoadPresentation.Routes(p);Need(!Protected.Contains(p.zoneId),"protected route needs a separate approved bounded delivery: "+p.zoneId);
            }
            return new JObject{["layoutFileSHA256"]=Sha(layoutPath),["navigationFileSHA256"]=Sha(navPath),["roadPresentationSHA"]=layout["roadPresentationSHA"],["navigationPresentationSHA"]=nav["navigationPresentationSHA"]};
        }
        static void FolderReady(){if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","RoadCleanup");}
        static Object Persist(Object value,string name)
        {
            if(AssetDatabase.Contains(value))return value;string path=Folder+"/"+name;var saved=AssetDatabase.LoadMainAssetAtPath(path);string requestedName=value.name;
            if(saved==null){AssetDatabase.CreateAsset(value,path);value.name=requestedName;EditorUtility.SetDirty(value);return value;}Need(saved.GetType()==value.GetType(),"asset type collision "+path);EditorUtility.CopySerialized(value,saved);saved.name=requestedName;EditorUtility.SetDirty(saved);Object.DestroyImmediate(value);return saved;
        }
        static Material PersistMaterial(Material source,string prefix)
        {
            if(AssetDatabase.Contains(source))return source;
            foreach(string key in source.GetTexturePropertyNames())if(source.GetTexture(key) is Texture2D texture&&!AssetDatabase.Contains(texture))source.SetTexture(key,(Texture2D)Persist(Object.Instantiate(texture),prefix+"-"+key.TrimStart('_')+".asset"));
            return (Material)Persist(source,prefix+".mat");
        }
        static Texture2D Read(Texture texture,bool linear)
        {
            Need(texture!=null,"missing painted texture");var render=RenderTexture.GetTemporary(texture.width,texture.height,0,RenderTextureFormat.ARGB32,linear?RenderTextureReadWrite.Linear:RenderTextureReadWrite.sRGB);var old=RenderTexture.active;
            try{Graphics.Blit(texture,render);RenderTexture.active=render;var copy=new Texture2D(texture.width,texture.height,TextureFormat.RGBA32,true,linear){filterMode=texture.filterMode,wrapMode=texture.wrapMode,anisoLevel=texture.anisoLevel};copy.ReadPixels(new Rect(0,0,texture.width,texture.height),0,0);copy.Apply();return copy;}
            finally{RenderTexture.active=old;RenderTexture.ReleaseTemporary(render);}
        }
        static string Geometry(Transform owner)
        {
            using(var stream=new MemoryStream())
            {
                using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
                {
                    foreach(var t in owner.GetComponentsInChildren<Transform>(true))
                    {writer.Write(PathOf(t,owner));for(int i=0;i<16;i++)writer.Write(t.localToWorldMatrix[i]);}
                    foreach(var f in owner.GetComponentsInChildren<MeshFilter>(true))
                    {
                        writer.Write(PathOf(f.transform,owner));Mesh m=f.sharedMesh;writer.Write(m==null?"null":m.name);if(m==null)continue;
                        string path=AssetDatabase.GetAssetPath(m);Need(!string.IsNullOrEmpty(path),"native mesh not persistent: "+f.name);writer.Write(path);writer.Write(AssetDigest(m));
                        foreach(var v in m.vertices){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}foreach(var v in m.normals){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}foreach(int index in m.triangles)writer.Write(index);
                    }
                    foreach(var c in owner.GetComponentsInChildren<Collider>(true))
                    {
                        writer.Write(PathOf(c.transform,owner));writer.Write(c.GetType().FullName);writer.Write(c.enabled);writer.Write(c.isTrigger);writer.Write(c.contactOffset);
                        writer.Write(c.sharedMaterial==null?"null":AssetDatabase.GetAssetPath(c.sharedMaterial));
                        void Vector(Vector3 v){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}
                        if(c is MeshCollider mesh){writer.Write(mesh.convex);writer.Write((int)mesh.cookingOptions);writer.Write(mesh.sharedMesh==null?"null":AssetDatabase.GetAssetPath(mesh.sharedMesh));if(mesh.sharedMesh!=null){writer.Write(mesh.sharedMesh.name);foreach(var v in mesh.sharedMesh.vertices)Vector(v);foreach(int index in mesh.sharedMesh.triangles)writer.Write(index);}}
                        else if(c is BoxCollider box){Vector(box.center);Vector(box.size);}
                        else if(c is CapsuleCollider capsule){Vector(capsule.center);writer.Write(capsule.radius);writer.Write(capsule.height);writer.Write(capsule.direction);}
                        else if(c is SphereCollider sphere){Vector(sphere.center);writer.Write(sphere.radius);}
                        else if(c is CharacterController controller){Vector(controller.center);writer.Write(controller.radius);writer.Write(controller.height);writer.Write(controller.slopeLimit);writer.Write(controller.stepOffset);writer.Write(controller.skinWidth);}
                        else throw new InvalidOperationException("Unreviewed native collider type "+c.GetType().FullName);
                    }
                }
                return Hash(stream.ToArray());
            }
        }
        static string PathOf(Transform t,Transform root)=>t==root?t.name:PathOf(t.parent,root)+"/"+t.name;
        static string ObjectIdentity(Object value)
        {
            if(value==null)return "null";Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out string guid,out long fileId),"persistent asset identity required: "+value.name);return guid+":"+fileId;
        }
        static string WorldMeshFingerprint(MeshFilter filter)
        {
            var mesh=filter.sharedMesh;Need(mesh!=null&&mesh.isReadable,"readable saved world mesh required");
            using(var stream=new MemoryStream())
            {
                using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
                {
                    writer.Write(ObjectIdentity(mesh));writer.Write(mesh.name);writer.Write(AssetDigest(mesh));for(int i=0;i<16;i++)writer.Write(filter.transform.localToWorldMatrix[i]);
                    foreach(var v in mesh.vertices){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}foreach(var v in mesh.normals){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}foreach(int index in mesh.triangles)writer.Write(index);
                    var renderer=filter.GetComponent<MeshRenderer>();writer.Write(renderer!=null);if(renderer!=null){writer.Write(renderer.enabled);foreach(var material in renderer.sharedMaterials)writer.Write(ObjectIdentity(material));}
                }
                return Hash(stream.ToArray());
            }
        }
        static Dictionary<string,string> WorldOwners(RoaWorldMapSectorAppearance appearance)
            =>appearance.GetComponentsInChildren<MeshFilter>(true).Where(f=>!f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)&&f.sharedMesh!=null)
                .ToDictionary(f=>PathOf(f.transform,appearance.transform),WorldMeshFingerprint,StringComparer.Ordinal);
        static void VerifyWorldOwners(RoaWorldMapSectorAppearance appearance,Dictionary<string,string> before,HashSet<string> removed,HashSet<string> added)
        {
            var after=WorldOwners(appearance);foreach(var pair in before)
            {
                if(removed.Contains(pair.Key))continue;Need(after.TryGetValue(pair.Key,out string actual)&&actual==pair.Value,"retained ground/water/architecture owner changed "+pair.Key);
            }
            foreach(var pair in after)Need(before.ContainsKey(pair.Key)||added.Contains(pair.Key),"unreviewed nonroad world owner added "+pair.Key);
            foreach(string key in removed)Need(!after.ContainsKey(key),"retired exact owner survived "+key);
        }
        static MeshRenderer[] Covers(RoaUnityLocationScene location)=>location.GetComponentsInChildren<RoaSectorRailInfrastructure>(true)
            .SelectMany(rail=>rail.GetComponentsInChildren<MeshRenderer>(true)).Where(r=>r.name==RoaSectorRailInfrastructure.CoverName).Distinct().ToArray();
        static int BindSavedCovers(RoaUnityLocationScene location,Material finish)
        {
            Need(finish!=null&&AssetDatabase.Contains(finish),"persistent finish required before finite cover binding");
            var covers=Covers(location);foreach(var cover in covers){cover.sharedMaterial=finish;EditorUtility.SetDirty(cover);}return covers.Length;
        }
        static void VerifySavedFinish(RoaUnityLocationScene location)
        {
            var sector=location.GroundRenderer.GetComponent<RoaSectorSurface>();
            typeof(RoaSectorSurface).GetMethod("Bind",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).Invoke(sector,new object[]{location.LocationId});
            string definitionPath=location.LocationId==sector.Sector.zoneId?"../data/zones/authored/":"../data/locations/";
            var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(definitionPath+location.LocationId+".json"));
            Need(location.LocationId=="settlement"||RoaLocalTerrain.CanUsePreparedSurface(definition,location.GroundRenderer),"saved finish no longer satisfies the game's prepared-surface contract");
            var material=location.GroundRenderer.sharedMaterial;Need(material!=null&&AssetDatabase.Contains(material),"saved ground has transient finish");
            foreach(string property in material.GetTexturePropertyNames())
            {var texture=material.GetTexture(property);Need(texture==null||AssetDatabase.Contains(texture),"saved finish has transient texture "+property);}
            foreach(var cover in Covers(location))Need(cover.sharedMaterial==material&&AssetDatabase.Contains(cover.sharedMaterial),"saved finite tunnel cover finish differs");
        }
        static JObject Repaint(RoaUnityLocationScene location)
        {
            var ground=location.GroundRenderer;var original=ground.sharedMaterial;Need(original!=null&&AssetDatabase.Contains(original),"persistent ground material required");
            Texture bank=original.HasProperty("_RiverBankMask")?original.GetTexture("_RiverBankMask"):null;string bankPath=bank==null?null:AssetDatabase.GetAssetPath(bank),bankHash=bank==null?null:Sha(bankPath);
            var old=Read(original.GetTexture("_SurfaceMask"),true);var previous=old.GetPixels32();
            var sector=ground.GetComponent<RoaSectorSurface>();Need(sector!=null,"saved native sector binding required");typeof(RoaSectorSurface).GetMethod("Bind",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).Invoke(sector,new object[]{location.LocationId});
            string file=location.LocationId==RoaSectorSurface.Find(location.LocationId).zoneId?"../data/zones/authored/":"../data/locations/";
            var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(file+location.LocationId+".json"));var painterObject=new GameObject("Road presentation material painter");
            Texture2D albedo=null,mask=null;Material painted=null,deliveredMaterial=null;
            try
            {
                painterObject.AddComponent<RoaLocalTerrain>().RepaintAuthoredGround(definition,ground);painted=ground.sharedMaterial;albedo=Read(painted.GetTexture("_BaseMap"),false);mask=Read(painted.GetTexture("_SurfaceMask"),true);var pixels=mask.GetPixels32();Need(pixels.Length==previous.Length,"mask dimensions changed");int changed=0;
                for(int i=0;i<pixels.Length;i++){if(pixels[i].r!=previous[i].r)changed++;pixels[i].g=previous[i].g;pixels[i].b=previous[i].b;pixels[i].a=previous[i].a;}
                mask.SetPixels32(pixels);mask.Apply();string gba=Hash(pixels.SelectMany(v=>new[]{v.g,v.b,v.a}).ToArray());Need(gba==Hash(previous.SelectMany(v=>new[]{v.g,v.b,v.a}).ToArray()),"GBA bytes changed");
                albedo.name=location.LocationId+"_RoadPresentationAlbedo";mask.name=location.LocationId+"_RoadPresentationMask";
                // Original material may be a subasset in the native mesh bundle.
                // Persist the finish separately so its source file remains literally unchanged.
                var finish=new Material(original){name="AuthoredLocalGround:"+location.LocationId+"_RoadPresentation"};
                finish.SetTexture("_BaseMap",(Texture2D)Persist(albedo,location.LocationId+"-albedo.asset"));albedo=null;if(finish.HasProperty("_MainTex"))finish.SetTexture("_MainTex",finish.GetTexture("_BaseMap"));finish.SetTexture("_SurfaceMask",(Texture2D)Persist(mask,location.LocationId+"-mask.asset"));mask=null;
                if(finish.HasProperty("_MacroMean")&&painted.HasProperty("_MacroMean"))finish.SetColor("_MacroMean",painted.GetColor("_MacroMean"));
                Need((bank==null?null:Sha(bankPath))==bankHash&&(!finish.HasProperty("_RiverBankMask")||finish.GetTexture("_RiverBankMask")==bank),"RiverBankMask changed");
                deliveredMaterial=(Material)Persist(finish,location.LocationId+"-ground.mat");
                int covers=BindSavedCovers(location,deliveredMaterial);
                return new JObject{["changedRoadPixels"]=changed,["unchangedGBA_SHA256"]=gba,["riverBankSHA256"]=bankHash,["finiteCoverFinishBindings"]=covers};
            }
            finally{ground.sharedMaterial=deliveredMaterial!=null?deliveredMaterial:original;Object.DestroyImmediate(old);if(albedo!=null)Object.DestroyImmediate(albedo);if(mask!=null)Object.DestroyImmediate(mask);Object.DestroyImmediate(painterObject);if(painted!=null&&painted!=original&&!AssetDatabase.Contains(painted))Object.DestroyImmediate(painted);}
        }
        static string PixelDigest(Color32[] pixels,bool redOnly=false)
        {
            var bytes=new byte[pixels.Length*(redOnly?1:4)];int at=0;
            foreach(var p in pixels){bytes[at++]=p.r;if(!redOnly){bytes[at++]=p.g;bytes[at++]=p.b;bytes[at++]=p.a;}}
            return Hash(bytes);
        }
        static void VerifyPaintMatchesSaved()
        {
            // The expensive city is a literal saved result of the previous
            // painter. Compare actual output, not a second implementation.
            var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("settlement"));
            var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            var ground=location.GroundRenderer;var saved=ground.sharedMaterial;string physical=Geometry(location.transform);
            var baselineAlbedo=(Texture2D)saved.GetTexture("_BaseMap");var baselineMask=(Texture2D)saved.GetTexture("_SurfaceMask");
            Need(baselineAlbedo.isReadable&&baselineMask.isReadable,"literal saved city paint required");
            string albedoHash=PixelDigest(baselineAlbedo.GetPixels32()),maskHash=PixelDigest(baselineMask.GetPixels32(),true);
            var sector=ground.GetComponent<RoaSectorSurface>();typeof(RoaSectorSurface).GetMethod("Bind",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).Invoke(sector,new object[]{"settlement"});
            var definition=JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText("../data/locations/settlement.json"));
            var host=new GameObject("Road painter performance equivalence");Texture2D albedo=null,mask=null;Material painted=null;
            try
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();host.AddComponent<RoaLocalTerrain>().RepaintAuthoredGround(definition,ground);timer.Stop();painted=ground.sharedMaterial;
                albedo=Read(painted.GetTexture("_BaseMap"),false);mask=Read(painted.GetTexture("_SurfaceMask"),true);
                Need(PixelDigest(albedo.GetPixels32())==albedoHash,"optimized city albedo differs from saved original painter");
                Need(PixelDigest(mask.GetPixels32(),true)==maskHash,"optimized city road mask differs from saved original painter");
                Need(Geometry(location.transform)==physical,"paint performance refresh changed physical input");
                File.WriteAllText(Work+"/paint-performance-equivalence.json",new JObject{["status"]="PASS",["locationId"]="settlement",["actualPainterMilliseconds"]=timer.ElapsedMilliseconds,["literalAlbedoRGBA_SHA256"]=albedoHash,["literalRoadMaskR_SHA256"]=maskHash,["physicalBeforeAfterSHA256"]=physical,["savedSceneNotModified"]=true}.ToString());
            }
            finally{ground.sharedMaterial=saved;if(albedo!=null)Object.DestroyImmediate(albedo);if(mask!=null)Object.DestroyImmediate(mask);Object.DestroyImmediate(host);if(painted!=null&&!AssetDatabase.Contains(painted))Object.DestroyImmediate(painted);}
        }
        static bool Skip(RoaSectorSurface.Profile p)
        {
            if(!Protected.Contains(p.zoneId))return false;
            var roads=RoaRoadPresentation.Routes(p);
            // Protected variable-width approaches have their own bounded bake.
            if(roads.Any(RoaRoadPresentation.HasVariableWidth))return true;
            return ReferenceEquals(roads,p.roads)&&!(p.bridges??Array.Empty<RoaSectorSurface.Route>())
                .Any(b=>RoaRoadPresentation.GroundedBridge(p.zoneId,b.id));
        }
        public static void VerifyPaintPerformance()
        {
            try
            {
                RoaSectorSurface.ReloadAuthoredCatalog();Guard();
                File.WriteAllText(Work+"/translated-ground-paint-fixture.json",RoaRoadPaintFrameProbe.Verify().ToString());VerifyPaintMatchesSaved();
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/paint-performance-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        public static void RepaintLocal()
        {
            try
            {
                RoaSectorSurface.ReloadAuthoredCatalog();GC.Collect();
                Directory.CreateDirectory(Work);File.WriteAllText(Work+"/translated-ground-paint-fixture.json",RoaRoadPaintFrameProbe.Verify().ToString());var pair=Guard();FolderReady();GC.Collect();EditorUtility.UnloadUnusedAssetsImmediate();var rows=new JArray();var profiles=RoaSectorSurface.AllProfiles.OrderBy(p=>p.zoneId,StringComparer.Ordinal).ToArray();Need(profiles.Length==197,"expected 197 native profiles");
                foreach(var p in profiles)
                {
                    if(Skip(p)){rows.Add(new JObject{["zoneId"]=p.zoneId,["protectedUnchanged"]=true});continue;}
                    var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();string before=Geometry(location.transform);
                    var row=Repaint(location);var materials=RoaBridgeRoadFinish.ApplyPrepared(location.transform,p);
                    for(int i=0;i<materials.Length;i++){var source=materials[i];var targets=location.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.sharedMaterial==source).ToArray();var saved=PersistMaterial(source,p.zoneId+"-grounded-"+i);foreach(var renderer in targets)renderer.sharedMaterial=saved;}
                    Need(Geometry(location.transform)==before,"physical geometry/collider/TRS changed "+p.zoneId);AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"save local failed "+p.zoneId);
                    scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();Need(Geometry(location.transform)==before,"saved reload changed physical geometry "+p.zoneId);VerifySavedFinish(location);
                    row["zoneId"]=p.zoneId;row["locationId"]=p.locationId;row["physicalBeforeAndAfterSHA256"]=before;row["savedReloaded"]=true;rows.Add(row);File.WriteAllText(Work+"/local-delivery-progress.json",rows.ToString());Debug.Log("[ROAD CLEANUP LOCAL SAVE] "+rows.Count+"/197 "+p.zoneId);if(rows.Count%4==0){GC.Collect();EditorUtility.UnloadUnusedAssetsImmediate();}
                }
                pair["status"]="SAVED_RELOADED";pair["profiles"]=rows;File.WriteAllText(Work+"/local-delivery.json",pair.ToString());if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/local-delivery-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        public static void RepaintSecondHavenEast()
        {
            string evidence=Environment.GetEnvironmentVariable("ROA_SECOND_HAVEN_PAINT_RECEIPT");
            Need(!string.IsNullOrEmpty(evidence)&&!File.Exists(evidence),"specify a new receipt path");
            RoaCivicWorldOverviewRefresh.WithSavedSectorProfiles(new[]{"secondHaven"},()=>RepaintSecondHavenEast(evidence));
        }

        static void RepaintSecondHavenEast(string evidence)
        {
            const string id="secondHaven",zone="z_14_03";
            var pair=Guard(id);
            var profile=RoaSectorSurface.Find(id);
            var original=profile.roads.Single(road=>road.id=="gate_east");
            var active=RoaRoadPresentation.Routes(profile).Single(road=>road.id=="gate_east");
            Need(!ReferenceEquals(active,original),"approved east-gate presentation is missing");
            string worldPath=KromkaLocationSceneCatalog.WorldMapScenePath;
            string localPath=KromkaLocationSceneCatalog.ScenePath(id);
            string worldHash=Sha(worldPath),localHash=Sha(localPath);
            EditorSceneManager.OpenScene(worldPath);
            var local=EditorSceneManager.OpenScene(localPath,OpenSceneMode.Additive);
            var location=local.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();
            string physical=Geometry(location.transform);
            var originalMaterial=location.GroundRenderer.sharedMaterial;
            Need(AssetDatabase.GetAssetPath(originalMaterial)==Folder+"/"+id+"-ground.mat","saved city paint owner differs");
            var appearance=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>()
                .GetComponentsInChildren<RoaWorldMapSectorAppearance>(true).Single(sector=>sector.name==zone+"_LocalAppearance");
            var owners=WorldOwners(appearance);
            var concrete=RoaPreparedConcreteRoadExclusion.Collect(location.transform,location.transform);
            var bridges=RoaPreparedBridgeRoadExclusion.Collect(location.transform,location.transform,b=>!RoaRoadPresentation.GroundedBridge(zone,b));
            var lods=new[]{appearance.DesktopDetail,appearance.MobileDetail};
            var published=new JArray();
            foreach(var detail in lods)
            {
                string suffix=detail==appearance.DesktopDetail?"desktop":"mobile";
                string name="WorldSectorRoads_"+zone+"_"+suffix;
                var filters=detail.GetComponentsInChildren<MeshFilter>(true).Where(filter=>filter.transform.parent==detail.transform).ToArray();
                var road=filters.Single(filter=>filter.name==name).sharedMesh;
                var ground=filters.Single(filter=>filter.name!=name).sharedMesh;
                string asset=Folder+"/"+zone+"-"+suffix+"-roads.asset";
                Need(AssetDatabase.GetAssetPath(road)==asset,"saved overview road owner differs");
                var fresh=RoaWorldSurfaceBaker.BuildPreparedRoadMesh(profile,ground,concrete,detail.transform,connected:false,bridges:bridges);
                try
                {
                    Need(fresh.vertexCount>0,"east approach yielded no visible road");
                    fresh.name=road.name;
                    EditorUtility.CopySerialized(fresh,road);
                    EditorUtility.SetDirty(road);
                    published.Add(new JObject{["asset"]=asset,["triangles"]=road.triangles.Length/3,
                        ["meshSHA256"]=RoaSolvedDryRoadRetaining.MeshHash(fresh.vertices,fresh.triangles)});
                }
                finally{Object.DestroyImmediate(fresh);}
            }
            var paint=Repaint(location);
            Need(paint.Value<int>("changedRoadPixels")>0,"east approach did not update saved road paint");
            Need(location.GroundRenderer.sharedMaterial==originalMaterial&&Geometry(location.transform)==physical,"city paint changed a persistent geometry or material owner");
            VerifyWorldOwners(appearance,owners,new HashSet<string>(),new HashSet<string>());
            AssetDatabase.SaveAssets();
            EditorSceneManager.OpenScene(localPath);
            location=Object.FindAnyObjectByType<RoaUnityLocationScene>();
            Need(Geometry(location.transform)==physical,"city geometry changed after reload");
            VerifySavedFinish(location);
            Need(Sha(worldPath)==worldHash&&Sha(localPath)==localHash,"road delivery rewrote a saved scene");
            foreach(JObject row in published)
            {
                string asset=row.Value<string>("asset");
                AssetDatabase.ImportAsset(asset,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
                var saved=AssetDatabase.LoadAssetAtPath<Mesh>(asset);
                Need(saved!=null&&saved.triangles.Length/3==row.Value<int>("triangles"),"saved overview road could not be reloaded");
                Need(RoaSolvedDryRoadRetaining.MeshHash(saved.vertices,saved.triangles)==row.Value<string>("meshSHA256"),"reloaded overview road differs from the aligned mesh");
                row["sha256"]=Sha(asset);
            }
            pair["status"]="SAVED_RELOADED";
            pair["locationId"]=id;
            pair["physicalSHA256"]=physical;
            pair["paint"]=paint;
            pair["overviewLods"]=published;
            File.WriteAllText(evidence,pair.ToString()+"\n");
            Debug.Log("[ROAD CLEANUP LOCAL SAVE] Second Haven and both overview LODs saved");
        }

        static void ReplaceRoads(RoaWorldMapSectorAppearance appearance,Transform parent,Mesh ground,RoaSectorSurface.Profile p,RoaPreparedConcreteRoadExclusion concrete,RoaPreparedBridgeRoadExclusion bridges,string suffix,Material material,JArray rows,bool removeOld=true)
        {
            Need(ground!=null&&AssetDatabase.Contains(ground),"saved actual overview ground required");string groundPath=AssetDatabase.GetAssetPath(ground),groundHash=Sha(groundPath);
            string name="WorldSectorRoads_"+p.zoneId+"_"+suffix;Mesh saved;
            if(Computed!=null)saved=ComputedMesh(Folder+"/"+p.zoneId+"-"+suffix+"-roads.asset");
            else{var fresh=RoaWorldSurfaceBaker.BuildPreparedRoadMesh(p,ground,concrete,parent,connected:false,bridges:bridges);fresh.name=name;saved=(Mesh)Persist(fresh,p.zoneId+"-"+suffix+"-roads.asset");}
            var old=removeOld?parent.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).ToArray():Array.Empty<MeshFilter>();Need(old.All(f=>f.transform.parent==parent),"unreviewed nested road owner");foreach(var f in old)Object.DestroyImmediate(f.gameObject);
            if(saved.vertexCount>0){var go=new GameObject(name);go.layer=RoaWorldMap3D.MapLayer;go.transform.SetParent(parent,false);go.AddComponent<MeshFilter>().sharedMesh=saved;var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;}
            Need(Sha(groundPath)==groundHash,"overview native ground mutated");rows.Add(new JObject{["zoneId"]=p.zoneId,["lodOrCover"]=suffix,["removedOnlyRoadOwners"]=old.Length,["roadTriangles"]=saved.triangles.Length/3,["groundSHA256"]=groundHash});
        }
        static void RemoveMergedCoverRoads(RoaWorldMapSectorAppearance appearance,Material roadMaterial,JObject proof,JArray rows)
        {
            string id=appearance.name.Replace("_LocalAppearance","");
            var expected=((JArray)proof["owners"]).OfType<JObject>().Where(r=>r.Value<string>("zoneId")==id).ToArray();
            var candidates=appearance.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.transform.parent==appearance.transform&&f.name.StartsWith("SectorArchitecture_WorldSectorDirtRoad_",StringComparison.Ordinal)).ToArray();
            foreach(var filter in candidates)
            {
                var row=expected.SingleOrDefault(r=>r.Value<string>("name")==filter.name);Need(row!=null,"unbound merged cover road group "+id+"/"+filter.name);
                var renderer=filter.GetComponent<MeshRenderer>();var mesh=filter.sharedMesh;string path=AssetDatabase.GetAssetPath(mesh);
                Need(renderer!=null&&renderer.sharedMaterials.Length==1&&renderer.sharedMaterial==roadMaterial,"merged group is not solely the original road material");
                Need(mesh!=null&&mesh.name==row.Value<string>("name")&&mesh.vertexCount==row.Value<int>("vertices")&&path==row.Value<string>("asset")&&Sha(path)==row.Value<string>("assetSHA256"),"saved baseline merged road mesh changed");
                Need(appearance.SurfaceCovers!=null&&appearance.SurfaceCovers.Length>0,"merged road has no actual native tunnel cover owner");
                rows.Add(new JObject{["zoneId"]=id,["removedMergedCoverRoad"]=filter.name,["nativeBaselineAssetSHA256"]=row["assetSHA256"],["meshGUIDAndFileID"]=ObjectIdentity(mesh),["actualMeshAndFrameSHA256"]=WorldMeshFingerprint(filter),["originalRoadMaterialOnly"]=true});Object.DestroyImmediate(filter.gameObject);
            }
        }
        public static void RebuildWorldRoads()
        {
            try
            {
                RoaSectorSurface.ReloadAuthoredCatalog();GC.Collect();Directory.CreateDirectory(Work);var pair=Guard();FolderReady();var delivered=JObject.Parse(File.ReadAllText(Work+"/local-delivery.json"));Need(delivered.Value<string>("status")=="SAVED_RELOADED"&&delivered.Value<string>("roadPresentationSHA")==pair.Value<string>("roadPresentationSHA"),"matching saved local delivery required");
                if(Environment.GetEnvironmentVariable("ROA_ROAD_CLEANUP_REUSE_COMPUTED")=="1")LoadComputed();
                else{Computed=null;File.WriteAllText(Work+"/translated-ground-paint-fixture.json",RoaRoadPaintFrameProbe.Verify().ToString());VerifyPaintMatchesSaved();}GC.Collect();EditorUtility.UnloadUnusedAssetsImmediate();
                var coverProof=JObject.Parse(File.ReadAllText(Work+"/merged-cover-road-owners.json"));Need(coverProof.Value<string>("schema")=="roa.mergedCoverRoadOwners.v1"&&coverProof.Value<string>("beforeInventorySHA256")==Sha(Work+"/before-global/inventory.json"),"merged cover road provenance changed");
                var scene=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);var map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();var appearances=map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);Need(appearances.Length==197,"incomplete saved overview");var rows=new JArray();var grounded=new JArray();
                var retained=new Dictionary<string,Dictionary<string,string>>();var removed=new Dictionary<string,HashSet<string>>();var added=new Dictionary<string,HashSet<string>>();
                var roadMaterial=appearances.SelectMany(a=>a.GetComponentsInChildren<MeshRenderer>(true)).Where(r=>r.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).Select(r=>r.sharedMaterial).FirstOrDefault(m=>m!=null&&m.name.StartsWith("WorldSectorDirtRoad",StringComparison.Ordinal));Need(roadMaterial!=null&&AssetDatabase.Contains(roadMaterial),"original world dirt road material missing");
                foreach(var appearance in appearances.OrderBy(a=>a.name,StringComparer.Ordinal))
                {
                    string id=appearance.name.Replace("_LocalAppearance","");var p=RoaSectorSurface.AllProfiles.Single(profile=>profile.zoneId==id);retained[id]=WorldOwners(appearance);removed[id]=new HashSet<string>(StringComparer.Ordinal);added[id]=new HashSet<string>(StringComparer.Ordinal);if(Skip(p))continue;
                    var local=EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId),OpenSceneMode.Additive);var location=local.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();string physical=Geometry(location.transform);
                    Need(delivered["profiles"].OfType<JObject>().Single(r=>r.Value<string>("zoneId")==id).Value<string>("physicalBeforeAndAfterSHA256")==physical,"native local geometry differs from saved physical receipt: "+id);
                    RemoveMergedCoverRoads(appearance,roadMaterial,coverProof,rows);
                    var concrete=RoaPreparedConcreteRoadExclusion.Collect(location.transform,location.transform);var bridges=RoaPreparedBridgeRoadExclusion.Collect(location.transform,location.transform,b=>!RoaRoadPresentation.GroundedBridge(p.zoneId,b));
                    foreach(bool mobile in new[]{false,true})
                    {
                        var detail=mobile?appearance.MobileDetail:appearance.DesktopDetail;Need(detail!=null,"missing overview LOD");
                        // Picking sources retain the complete native surface. Roads follow the saved visible terrain after the tunnel cut.
                        var visible=detail.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.transform.parent==detail.transform&&!f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).ToArray();Need(visible.Length==1,"exactly one actual saved visible overview ground required");
                        Need(visible[0].transform.localPosition==Vector3.zero&&visible[0].transform.localRotation==Quaternion.identity&&visible[0].transform.localScale==Vector3.one,"unexpected visible ground frame");
                        var ground=visible[0].sharedMesh;ReplaceRoads(appearance,detail.transform,ground,p,concrete,bridges,mobile?"mobile":"desktop",roadMaterial,rows);
                    }
                    // Tunnel covers are independent saved native surfaces. Keep the cover meshes and picking references.
                    var covers=appearance.SurfaceCovers??Array.Empty<Mesh>();
                    var rootRoads=appearance.GetComponentsInChildren<MeshFilter>(true).Where(f=>f.transform.parent==appearance.transform&&f.name.StartsWith("WorldSectorRoads_",StringComparison.Ordinal)).ToArray();foreach(var old in rootRoads)Object.DestroyImmediate(old.gameObject);
                    for(int i=0;i<covers.Length;i++)ReplaceRoads(appearance,appearance.transform,covers[i],p,concrete,bridges,"cover-"+i,roadMaterial,rows,removeOld:false);
                    foreach(JObject row in RoaBridgeRoadFinishWorld.Apply(appearance.transform,location.transform,p,Persist))
                    {
                        grounded.Add(row);foreach(string field in new[]{"matchedOldBody","matchedOldRails"})if(row[field]?.Type==JTokenType.String)removed[id].Add(appearance.name+"/"+row.Value<string>(field));
                        added[id].Add(appearance.name+"/GroundedRoadFinish_"+p.zoneId+"_"+row.Value<string>("bridgeId"));
                    }
                    foreach(var row in rows.OfType<JObject>().Where(r=>r.Value<string>("zoneId")==id&&r["removedMergedCoverRoad"]!=null))removed[id].Add(appearance.name+"/"+row.Value<string>("removedMergedCoverRoad"));
                    VerifyWorldOwners(appearance,retained[id],removed[id],added[id]);
                    Need(Geometry(location.transform)==physical,"local physical geometry changed while reading overview input");EditorSceneManager.CloseScene(local,true);Debug.Log("[ROAD CLEANUP WORLD SAVE] "+id);
                }
                if(Computed!=null)Need(UsedComputed.Count==401,"computed outputs not completely consumed");
                AssetDatabase.SaveAssets();VerifyBridgeClipLiteral();
                EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"world save failed");
                RoaWorldMapSceneSplitBaker.BakeSavedScenes();EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath);map=Object.FindAnyObjectByType<RoaUnityGlobalMapScene>();
                foreach(var appearance in map.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true)){string id=appearance.name.Replace("_LocalAppearance","");VerifyWorldOwners(appearance,retained[id],removed[id],added[id]);}
                pair["status"]="SAVED_RELOADED";pair["roads"]=rows;pair["groundedBridges"]=grounded;pair["retainedWorldOwnerSHA256"]=JObject.FromObject(retained);pair["nativeGroundWaterAndArchitectureNotRebuilt"]=true;pair["existingDeferredDetailsAndIsolationRebaked"]=true;if(Computed!=null){pair["reusedComputedManifestSHA256"]=Sha(Work+"/computed-world-road-artifacts.json");pair["generationSourceArchive"]=Computed["generationSourceArchive"].DeepClone();pair["binderSourceSHA256"]=Sha("Assets/Editor/RoaWorldRoadCleanupBaker.cs");pair["computedMeshesBoundWithoutRegeneration"]=UsedComputed.Count;}File.WriteAllText(Work+"/world-delivery.json",pair.ToString());if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception e){File.WriteAllText(Work+"/world-delivery-error.txt",e.ToString());Debug.LogException(e);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
