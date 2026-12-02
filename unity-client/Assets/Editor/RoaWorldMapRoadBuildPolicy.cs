#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Explicit opt-in only. Strip two proven road references before scene-budget callback100 copies meshes.</summary>
    [BuildCallbackVersion(1)]
    public sealed class RoaWorldMapRoadBuildPolicy:IProcessSceneWithReport
    {
        public const string CatalogPath="Assets/Art/Kromka/PreparedArchitecture/4f3a6717845d4079a498113dce67a143/manifest.json";
        public const string RecipePath="Assets/Art/Kromka/PreparedArchitecture/6352d71dbe124b348b73ab6fac965820/near-foundation.json";
        public const string PayloadPublicationPath="Logs/game-quality-goal/prepared-near-payload-publication-4f3a6717845d4079a498113dce67a143.json";
        public const string PayloadPublicationSHA256="50c62cc9b0aafc504efdc813e78fd2bf2fab1c57db8f24768488d5159f7e6b8c";
        public const string OriginalMaterialGuid="9a488c0c2b920324bba1e248765577c5",OriginalMaterialId="4818998246390068992";
        public int callbackOrder=>95;
        public sealed class Inputs
        {
            public TextAsset Catalog;
            public RoaWorldMapPreparedRenderCatalog.Document Document;
            public JObject Recipe;
            public JObject PayloadPublication;
            public Dictionary<string,string> Pins=new Dictionary<string,string>(StringComparer.Ordinal);
            public Dictionary<string,string> Imports=new Dictionary<string,string>(StringComparer.Ordinal);
            public JObject[] Parts;
        }
        public sealed class Result
        {
            public RoaWorldMapRoadConsumer Consumer;
            public JObject Receipt;
            public string[] RendererPaths;
            public string ReceiptSHA256;
        }
        public static void Need(bool value,string why){if(!value)throw new BuildFailedException("Road21 strip: "+why);}
        public static string Hash(string path){using var sha=SHA256.Create();using var stream=File.OpenRead(path);return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
        public static void Pin(Inputs inputs,string path,string hash)
        {
            Need(!string.IsNullOrEmpty(path)&&File.Exists(path)&&RoaWorldMapPreparedRenderCatalog.IsHash(hash)&&Hash(path)==hash,"changed/missing pinned input: "+path);
            if(inputs.Pins.TryGetValue(path,out string prior))Need(prior==hash,"conflicting pin: "+path);else inputs.Pins.Add(path,hash);
        }
        public static void VerifyPins(Inputs inputs)
        {
            foreach(var pair in inputs.Pins)Need(File.Exists(pair.Key)&&Hash(pair.Key)==pair.Value,"input changed: "+pair.Key);
            foreach(var pair in inputs.Imports)Need(AssetDatabase.GetAssetDependencyHash(pair.Key).ToString()==pair.Value,"import changed: "+pair.Key);
        }
        public static Inputs ReadInputs(bool nativeProbe=false)
        {
            var value=new Inputs();
            Need(EditorUserBuildSettings.activeBuildTarget==(nativeProbe?BuildTarget.StandaloneWindows64:BuildTarget.WebGL),"explicit matching source-import target required");
            Pin(value,KromkaLocationSceneCatalog.WorldMapScenePath,RoaWorldMapRoadConsumer.SourceSceneSHA256);
            Pin(value,CatalogPath,RoaWorldMapRoadConsumer.SourceCatalogSHA256);Pin(value,RecipePath,RoaWorldMapRoadConsumer.SourceNearRecipeSHA256);
            Pin(value,PayloadPublicationPath,PayloadPublicationSHA256);value.PayloadPublication=JObject.Parse(File.ReadAllText(PayloadPublicationPath));
            Need((string)value.PayloadPublication["status"]=="PASS_RETAINED_EXACT_NEAR_WEBGL_PAYLOADS_ONLY"&&(string)value.PayloadPublication["target"]=="WebGL"
                &&(string)value.PayloadPublication["manifestSHA256"]==RoaWorldMapRoadConsumer.SourceCatalogSHA256&&(string)value.PayloadPublication["nearRecipeSHA256"]==RoaWorldMapRoadConsumer.SourceNearRecipeSHA256,"WebGL publication authority differs");
            void Import(string path,string historical)
            {
                string current=historical;
                if(!nativeProbe)
                {
                    var binding=((JArray)value.PayloadPublication["currentTargetImports"]).OfType<JObject>().Single(r=>(string)r["path"]==path);
                    Need((string)binding["historicalNearTarget"]=="StandaloneWindows64"&&(string)binding["historicalImportHash"]==historical
                        &&(string)binding["currentTarget"]=="WebGL"&&!(bool)binding["crossTargetImportHashesClaimedEqual"],"target import authority differs: "+path);
                    current=(string)binding["currentImportHash"];
                }
                Need(AssetDatabase.GetAssetDependencyHash(path).ToString()==current,"target-specific import changed: "+path);value.Imports.Add(path,current);
            }
            value.Catalog=AssetDatabase.LoadAssetAtPath<TextAsset>(CatalogPath);Need(value.Catalog!=null,"catalog TextAsset unavailable");
            value.Document=RoaWorldMapPreparedRenderCatalog.Parse(value.Catalog);value.Recipe=JObject.Parse(File.ReadAllText(RecipePath));
            Need((string)value.Recipe["status"]=="EXACT_NEAR_OFFLINE_PROOF_ONLY_NOT_RUNTIME_CATALOG"
                &&(bool)value.Recipe["allExpandedRecordsAndFreshGuidDiskImportsVerified"]&&(bool)value.Recipe["nativeRelativeTrsBoundsAndProbeContextVerified"]
                &&(string)value.Recipe["sourceSceneSHA256"]==RoaWorldMapRoadConsumer.SourceSceneSHA256,"Near authority differs");
            var keys=new HashSet<string>(RoaWorldMapRoadConsumer.RoadKeys,StringComparer.Ordinal);
            value.Parts=((JArray)value.Recipe["near"]).OfType<JObject>().Where(r=>keys.Contains((string)r["key"])).OrderBy(r=>(string)r["key"],StringComparer.Ordinal).ToArray();
            Need(value.Parts.Length==21,"incomplete21 retained Near parts");
            foreach(var part in value.Parts)
                foreach(string stem in new[]{"mesh","prefab"})
                {
                    string path=(string)part[stem+"Path"];Pin(value,path,(string)part[stem+"SHA256"]);Pin(value,path+".meta",(string)part[stem+"MetaSHA256"]);
                    Import(path,(string)part[stem+"ImportHash"]);
                }
            string material=(string)value.Parts[0]["materialPath"];
            Need(value.Parts.All(p=>(string)p["materialPath"]==material),"road shared material differs");
            var derivative=((JArray)value.Recipe["sharedMaterialDerivatives"]).OfType<JObject>().Single(r=>(string)r["path"]==material);
            Pin(value,material,(string)derivative["sha256"]);Pin(value,material+".meta",(string)derivative["metaSHA256"]);
            Import(material,(string)derivative["importHash"]);
            foreach(string guid in new[]{"21eba8edb22461f4fbc2aeb8bf2052a4","acf4fe1be6ebd234ba989ae2dacc9339",OriginalMaterialGuid})
            {
                string path=AssetDatabase.GUIDToAssetPath(guid);Need(!string.IsNullOrEmpty(path),"source GUID missing");
                foreach(string item in new[]{path,path+".meta"})
                {
                    string hash=(string)((JArray)value.Recipe["sourceInputs"]).OfType<JObject>().Single(r=>(string)r["path"]==item)["sha256"];Pin(value,item,hash);
                }
            }
            return value;
        }
        public void OnProcessScene(Scene scene,BuildReport report)
        {
            string manifest=Environment.GetEnvironmentVariable("ROA_ROAD21_BUILD_MANIFEST");
            if(string.IsNullOrEmpty(manifest)||!BuildPipeline.isBuildingPlayer||report==null||scene.path!=KromkaLocationSceneCatalog.WorldMapScenePath)return;
            Need(report.summary.platform==BuildTarget.WebGL,"opt-in strip is WebGL-only");
            string hash=Environment.GetEnvironmentVariable("ROA_ROAD21_BUILD_MANIFEST_SHA256");
            Need(Path.IsPathRooted(manifest)&&RoaWorldMapPreparedRenderCatalog.IsHash(hash)&&Hash(manifest)==hash,"unbound opt-in manifest");
            var request=JObject.Parse(File.ReadAllText(manifest));var inputs=ReadInputs();
            Need((string)request["schema"]=="roa.road21TransientBuild.v1"&&(string)request["catalogSHA256"]==RoaWorldMapRoadConsumer.SourceCatalogSHA256
                &&(string)request["sourceSceneSHA256"]==RoaWorldMapRoadConsumer.SourceSceneSHA256&&(string)request["nearRecipeSHA256"]==RoaWorldMapRoadConsumer.SourceNearRecipeSHA256,"wrong opt-in source tuple");
            string payload=Path.GetFullPath("Assets/StreamingAssets/"+RoaWorldMapPreparedRenderCatalog.BundleFolder+"/WebGL");
            Need(Path.GetFullPath((string)request["payloadDirectory"]??"")==payload,"payload must use the default WebGL StreamingAssets root");
            var selected=inputs.Document.Chunks.Where(c=>RoaWorldMapRoadConsumer.RoadKeys.Contains(c.Key)).Select(c=>c.Bundle)
                .Concat(new[]{inputs.Document.Shared.Single(s=>s.Key=="s_00022")}).ToArray();
            Need(selected.Length==22&&Directory.Exists(payload),"exact22 deployed payloads required before stripping");
            foreach(var bundle in selected)
            {
                string file=Path.Combine(payload,bundle.File);Need(File.Exists(file)&&new FileInfo(file).Length==bundle.Bytes&&Hash(file)==bundle.SHA256,"deployed payload differs: "+bundle.Key);
                var published=((JArray)inputs.PayloadPublication["outputs"]).OfType<JObject>().Single(r=>Path.GetFileName((string)r["path"])==bundle.File);
                string sidecar=file+".manifest";Need(File.Exists(sidecar)&&new FileInfo(sidecar).Length==(long)published["sidecarBytes"]&&Hash(sidecar)==(string)published["sidecarSHA256"]
                    &&(long)published["bytes"]==bundle.Bytes&&(string)published["sha256"]==bundle.SHA256&&(uint)published["crc"]==bundle.Crc,"deployed sidecar/publication tuple differs: "+bundle.Key);
                Need(BuildPipeline.GetCRCForAssetBundle(file,out uint crc)&&crc==bundle.Crc,"deployed CRC differs: "+bundle.Key);
            }
            Need(Directory.GetFiles(payload).Where(p=>!p.EndsWith(".meta",StringComparison.Ordinal)).Select(Path.GetFileName).OrderBy(p=>p,StringComparer.Ordinal)
                .SequenceEqual(selected.SelectMany(b=>new[]{b.File,b.File+".manifest"}).OrderBy(p=>p,StringComparer.Ordinal)),"road-only deployment directory includes unknown payloads/sidecars");
            var roots=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).ToArray();
            Need(roots.Length==1&&roots[0].SectorAppearances.Length==197,"canonical197 owner set missing");
            var result=Apply(scene,roots[0].transform,inputs,hash);
            string output="Logs/game-quality-goal/road21-transient-strip-"+Guid.NewGuid().ToString("N")+".json";
            File.WriteAllText(output,result.Receipt.ToString(Newtonsoft.Json.Formatting.None),new System.Text.UTF8Encoding(false));
            Need(Hash(output)==result.ReceiptSHA256,"written strip receipt differs from serialized marker");Debug.Log("[ROAD21 STRIP] "+Path.GetFullPath(output));
        }
        public static Result ApplyForOwnedPreview(Scene scene,Transform root,Inputs inputs)
        {
            Need(!Application.isPlaying&&EditorSceneManager.IsPreviewScene(scene),"owned preview required");return Apply(scene,root,inputs);
        }
        static bool Bits(float a,float b)=>BitConverter.SingleToInt32Bits(a)==BitConverter.SingleToInt32Bits(b);
        static string TRS(Transform t)
        {var p=t.localPosition;var q=t.localRotation;var s=t.localScale;return string.Join(",",new[]{p.x,p.y,p.z,q.x,q.y,q.z,q.w,s.x,s.y,s.z}.Select(BitConverter.SingleToInt32Bits));}
        static JObject StateBody(Object value,string expected)
        {
            var envelope=JObject.Parse(EditorJsonUtility.ToJson(value));
            Need(envelope.Properties().Count()==1&&envelope[expected] is JObject,"unknown serialized state envelope: "+expected);
            return (JObject)envelope[expected].DeepClone();
        }
        static JArray StateDifferences(string actual,string expected)
        {
            var a=new Dictionary<string,JToken>(StringComparer.Ordinal);var b=new Dictionary<string,JToken>(StringComparer.Ordinal);
            void Flatten(JToken token,string path,Dictionary<string,JToken> values)
            {
                if(token is JObject obj){foreach(var property in obj.Properties())Flatten(property.Value,path+"."+property.Name,values);}
                else if(token is JArray array){for(int i=0;i<array.Count;i++)Flatten(array[i],path+"["+i+"]",values);if(array.Count==0)values.Add(path,array);}
                else values.Add(path,token);
            }
            Flatten(JObject.Parse(actual),"$",a);Flatten(JObject.Parse(expected),"$",b);Need(a.Count<=4096&&b.Count<=4096,"unbounded renderer/material witness");
            return new JArray(a.Keys.Union(b.Keys,StringComparer.Ordinal).OrderBy(k=>k,StringComparer.Ordinal).Where(k=>!a.ContainsKey(k)||!b.ContainsKey(k)||!JToken.DeepEquals(a[k],b[k]))
                .Select(k=>new JObject{["field"]=k,["actualPresent"]=a.ContainsKey(k),["expectedPresent"]=b.ContainsKey(k),["actual"]=a.TryGetValue(k,out var av)?av.DeepClone():null,["expected"]=b.TryGetValue(k,out var bv)?bv.DeepClone():null}));
        }
        static string WriteStateMismatch(string zone,MeshRenderer actual,MeshRenderer expected,string ar,string er,string am,string em)
        {
            var witness=new JObject{["schema"]="roa.road21RendererMaterialMismatch.v1",["zone"]=zone,["rendererStateEqual"]=ar==er,["materialStateEqual"]=am==em,
                ["actualRendererPersistent"]=EditorUtility.IsPersistent(actual),["expectedRendererPersistent"]=EditorUtility.IsPersistent(expected),
                ["actualMaterialPath"]=AssetDatabase.GetAssetPath(actual.sharedMaterial),["expectedMaterialPath"]=AssetDatabase.GetAssetPath(expected.sharedMaterial),
                ["rendererDifferences"]=StateDifferences(ar,er),["materialDifferences"]=StateDifferences(am,em),
                ["actualRendererRaw"]=ar,["expectedRendererRaw"]=er,["actualMaterialRaw"]=am,["expectedMaterialRaw"]=em};
            Directory.CreateDirectory("Logs/game-quality-goal");string path="Logs/game-quality-goal/road21-state-mismatch-"+Guid.NewGuid().ToString("N")+".json";
            File.WriteAllText(path,witness.ToString()+"\n");return Path.GetFullPath(path);
        }
        public static string RendererState(MeshRenderer renderer)
        {
            var json=StateBody(renderer,"MeshRenderer");
            foreach(string field in new[]{"m_GameObject","m_Materials"})json.Remove(field);
            return json.ToString(Newtonsoft.Json.Formatting.None);
        }
        public static string MaterialState(Material material)
        {
            var json=StateBody(material,"Material");
            foreach(string field in new[]{"m_Name","m_ObjectHideFlags","m_CorrespondingSourceObject","m_PrefabInstance","m_PrefabAsset"})json.Remove(field);
            return json.ToString(Newtonsoft.Json.Formatting.None);
        }
        static string Identity(Object value)
        {
            string guid=null;long id=0;Need(value!=null&&AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out guid,out id),"persistent source identity missing");return guid+":"+id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        static bool IsSourceMesh(Mesh mesh,string identity)=>mesh!=null&&AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh,out string guid,out long id)&&guid+":"+id.ToString(System.Globalization.CultureInfo.InvariantCulture)==identity;
        static RoaWorldMapWebGlSceneBudget.MeshReference[] AllAliases(Scene scene,Mesh[] selected)
        {
            var result=new List<RoaWorldMapWebGlSceneBudget.MeshReference>();
            var dependencies=EditorUtility.CollectDependencies(scene.GetRootGameObjects());
            foreach(var owner in dependencies.Where(o=>o is Component||o is ScriptableObject||o is GameObject).Distinct())
            {
                using var serialized=new SerializedObject(owner);var property=serialized.GetIterator();
                while(property.Next(true))if(property.propertyType==SerializedPropertyType.ObjectReference&&property.objectReferenceValue is Mesh mesh&&selected.Contains(mesh))
                    result.Add(new RoaWorldMapWebGlSceneBudget.MeshReference{Owner=owner as Component,Property=property.propertyPath,Mesh=mesh});
            }
            return result.ToArray();
        }
        static Result Apply(Scene scene,Transform root,Inputs inputs,string optInManifestSHA256=null)
        {
            Need(scene.IsValid()&&scene.isLoaded&&root!=null&&root.gameObject.scene==scene&&!EditorUtility.IsPersistent(root)
                &&root.parent==null&&Bits(root.localPosition.x,0)&&Bits(root.localPosition.y,0)&&Bits(root.localPosition.z,0)
                &&Bits(root.localRotation.x,0)&&Bits(root.localRotation.y,0)&&Bits(root.localRotation.z,0)&&Bits(root.localRotation.w,1)
                &&Bits(root.localScale.x,20)&&Bits(root.localScale.y,20)&&Bits(root.localScale.z,20),"source root frame changed");
            Need(!scene.GetRootGameObjects().Any(g=>g.GetComponentInChildren<RoaWorldMapRoadConsumer>(true)!=null),"duplicate strip/consumer");VerifyPins(inputs);
            var filters=new List<MeshFilter>();var renderers=new List<MeshRenderer>();var paths=new List<string>();var rows=new JArray();
            foreach(string zone in new[]{"z_10_07","z_15_10"})
            {
                string guid=zone=="z_10_07"?"21eba8edb22461f4fbc2aeb8bf2052a4":"acf4fe1be6ebd234ba989ae2dacc9339";
                string id=zone=="z_10_07"?"4300000":"2793694184320785093";
                var matches=root.GetComponentsInChildren<MeshFilter>(true).Where(f=>IsSourceMesh(f.sharedMesh,guid+":"+id)).ToArray();
                Need(matches.Length==1,"source road missing/duplicated: "+zone);var filter=matches[0];var renderer=filter.GetComponent<MeshRenderer>();
                Need(renderer!=null&&renderer.enabled&&filter.gameObject.activeSelf&&filter.transform.childCount==0
                    &&filter.GetComponents<Component>().Length==3&&!renderer.HasPropertyBlock()&&renderer.additionalVertexStreams==null
                    &&renderer.sharedMaterials.Length==1&&Identity(renderer.sharedMaterial)==OriginalMaterialGuid+":"+OriginalMaterialId,"road renderer/material/components changed");
                var source=inputs.Document.Chunks.First(c=>c.ZoneId==zone&&RoaWorldMapRoadConsumer.RoadKeys.Contains(c.Key));
                Need(RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(filter.sharedMesh)==source.GeometryFingerprint,"original road geometry changed");
                var part=inputs.Parts.First(p=>(string)p["key"]==source.Key);var prefab=AssetDatabase.LoadAssetAtPath<GameObject>((string)part["prefabPath"]);
                Need(prefab!=null,"retained prefab missing");var peer=prefab.GetComponentInChildren<MeshRenderer>(true);var actual=filter.transform;var expected=peer.transform;
                for(;actual!=root;actual=actual.parent,expected=expected.parent)
                {
                    Need(actual!=null&&expected!=null&&expected!=prefab.transform&&actual.name==expected.name&&TRS(actual)==TRS(expected),"saved road ancestry/TRS changed");
                    bool mobile=actual.name=="MobileDetail";Need(actual.gameObject.activeSelf==(mobile?false:expected.gameObject.activeSelf),"saved road activation changed");
                }
                Need(expected==prefab.transform,"saved road ancestry does not terminate at exact prefab root");
                string ar=RendererState(renderer),er=RendererState(peer),am=MaterialState(renderer.sharedMaterial),em=MaterialState(peer.sharedMaterial);
                if(ar!=er||am!=em)
                {
                    string witness=WriteStateMismatch(zone,renderer,peer,ar,er,am,em);
                    Need(false,"renderer/material state differs from accepted Near context; witness: "+witness);
                }
                var bounds=filter.sharedMesh.bounds;var partBounds=prefab.GetComponentInChildren<MeshFilter>(true).sharedMesh.bounds;
                Need(Bits(bounds.center.x,partBounds.center.x)&&Bits(bounds.center.y,partBounds.center.y)&&Bits(bounds.center.z,partBounds.center.z)
                    &&Bits(bounds.extents.x,partBounds.extents.x)&&Bits(bounds.extents.y,partBounds.extents.y)&&Bits(bounds.extents.z,partBounds.extents.z),"full-source bounds changed");
                string path=AnimationUtility.CalculateTransformPath(filter.transform,root);Need(root.Find(path)==filter.transform,"ambiguous source renderer path");
                filters.Add(filter);renderers.Add(renderer);paths.Add(path);rows.Add(new JObject{["path"]=path,["sourceGuid"]=guid,["sourceLocalId"]=id,["geometryFingerprint"]=source.GeometryFingerprint});
            }
            Mesh[] meshes=filters.Select(f=>f.sharedMesh).ToArray();var aliases=AllAliases(scene,meshes);
            Need(aliases.Length==2&&aliases.All(a=>a.Owner is MeshFilter&&filters.Contains((MeshFilter)a.Owner)&&a.Property=="m_Mesh"),"road Mesh has another serialized scene/asset alias");
            var transforms=root.GetComponentsInChildren<Transform>(true).ToDictionary(t=>t,TRS);
            foreach(var filter in filters)filter.sharedMesh=null;foreach(var renderer in renderers)renderer.enabled=false;
            Need(AllAliases(scene,meshes).Length==0&&!EditorUtility.CollectDependencies(scene.GetRootGameObjects()).Any(o=>meshes.Contains(o as Mesh)),"road dependency remains after direct strip");
            Need(transforms.All(t=>t.Key!=null&&TRS(t.Key)==t.Value),"strip changed authored transforms");
            var receipt=new JObject{["schema"]="roa.road21TransientStrip.v1",["scope"]="ONLY2roadMeshFilterrefs; othergeometryandheightunchanged",["sourceSceneSHA256"]=RoaWorldMapRoadConsumer.SourceSceneSHA256,
                ["catalogSHA256"]=RoaWorldMapRoadConsumer.SourceCatalogSHA256,["nearRecipeSHA256"]=RoaWorldMapRoadConsumer.SourceNearRecipeSHA256,["removedOriginalMeshReferences"]=2,["originalRawBytesRemoved"]=9914424,
                ["serializedAliasesAfter"]=0,["sourceTransformBitsUnchanged"]=true,["rows"]=rows,["optInManifestSHA256"]=optInManifestSHA256,["full197OrOomAccepted"]=false};
            string digest;using(var sha=SHA256.Create())digest=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(receipt.ToString(Newtonsoft.Json.Formatting.None)))).Replace("-","").ToLowerInvariant();
            var consumer=root.gameObject.AddComponent<RoaWorldMapRoadConsumer>();consumer.ConfigureTransientBuild(inputs.Catalog,null,digest,paths.ToArray());VerifyPins(inputs);
            return new Result{Consumer=consumer,Receipt=receipt,RendererPaths=paths.ToArray(),ReceiptSHA256=digest};
        }
    }
}
#endif
