#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.IO;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Decode changed cities and their exact shared-boundary neighbours.</summary>
    public static class RoaCivicWorldOverviewRefresh
    {
        static HashSet<string> Selection()
        {
            var allowed=new HashSet<string>(new[]{"settlement","caravanCamp","scrapTown","relayStation","sluiceCity","secondHaven"},StringComparer.Ordinal);
            string request=Environment.GetEnvironmentVariable("ROA_CIVIC_CITY_IDS");
            if(string.IsNullOrWhiteSpace(request))return allowed;
            var selected=new HashSet<string>(request.Split(',').Select(id=>id.Trim()).Where(id=>id.Length>0),StringComparer.Ordinal);
            if(selected.Count==0||selected.Any(id=>!allowed.Contains(id)))throw new InvalidOperationException("Unknown civic overview selection");
            return selected;
        }
        static void NeedCanonical(bool value,string reason){if(!value)throw new InvalidOperationException("Civic canonical selection: "+reason);}
        static string FileDigest(string path){using var hash=System.Security.Cryptography.SHA256.Create();using var stream=File.OpenRead(path);return Convert.ToBase64String(hash.ComputeHash(stream));}
        static bool SameHeader(RoaSectorSurface.Profile a,RoaSectorSurface.Profile b)
            =>a.zoneId==b.zoneId&&a.locationId==b.locationId&&new[]{a.mapMinX,a.mapMinY,a.mapSpan,a.width,a.depth,a.gain,a.datum}.Select(BitConverter.SingleToInt32Bits).SequenceEqual(new[]{b.mapMinX,b.mapMinY,b.mapSpan,b.width,b.depth,b.gain,b.datum}.Select(BitConverter.SingleToInt32Bits));
        static Dictionary<string,string> CanonicalDocuments(RoaRuntimeSectorCatalog catalog,HashSet<string> selected,out RoaSectorSurface.Profile[] headers)
        {
            // This real saved-city entry has always refused preview surfaces in
            // SavedLocalSurfaceProblem. Refuse before reading or binding a cache.
            NeedCanonical(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")),"saved refresh does not consume a preview catalog");
            string authoring="Assets/Resources/RealmOfAshes/SectorSurfaces.json";
            string canonical=Path.GetFullPath(Path.Combine(Application.dataPath,"../../data/kromka/sector-surfaces.json"));
            string beforeDigest=FileDigest(authoring);NeedCanonical(beforeDigest==FileDigest(canonical),"authoring resource differs from canonical source");
            string source=File.ReadAllText(authoring);var all=catalog.Headers.ToArray();headers=all;
            NeedCanonical(all.Length==197&&all.Select(p=>p.locationId).Distinct(StringComparer.Ordinal).Count()==197&&all.Select(p=>p.zoneId).Distinct(StringComparer.Ordinal).Count()==197,"complete unique197 runtime headers required");
            var byId=all.ToDictionary(p=>p.locationId,StringComparer.Ordinal);var rawHeaders=new Newtonsoft.Json.Linq.JArray();var sourceIds=new HashSet<string>(StringComparer.Ordinal);var sourceZones=new HashSet<string>(StringComparer.Ordinal);
            foreach(string document in RoaSectorProfileSplit.Documents(source))
            {
                var raw=RoaSectorProfileSplit.Header(document);var header=JsonUtility.FromJson<RoaSectorSurface.Profile>(raw.ToString(Newtonsoft.Json.Formatting.None));
                NeedCanonical(!string.IsNullOrEmpty(header.locationId)&&header.locationId.IndexOfAny(new[]{'/','\\'})<0&&sourceIds.Add(header.locationId)&&sourceZones.Add(header.zoneId)&&byId.TryGetValue(header.locationId,out var actual)&&SameHeader(header,actual),"canonical/runtime header identity or exact frame differs");rawHeaders.Add(raw);
            }
            NeedCanonical(sourceIds.Count==197&&sourceIds.SetEquals(byId.Keys),"canonical197 header coverage differs");
            var runtimeIndex=Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText("Assets/Resources/RealmOfAshes/RuntimeSectors/index.json"));
            NeedCanonical(runtimeIndex.Count==1&&Newtonsoft.Json.Linq.JToken.DeepEquals(runtimeIndex["profiles"],rawHeaders),"runtime index differs from complete canonical197 headers");
            var cities=all.Where(p=>selected.Contains(p.locationId)).ToArray();NeedCanonical(cities.Length==selected.Count&&cities.Length>0,"selected canonical city absent");
            var closure=all.Where(p=>cities.Any(city=>Mathf.Abs(p.mapMinX-city.mapMinX)<=city.mapSpan&&Mathf.Abs(p.mapMinY-city.mapMinY)<=city.mapSpan)).Select(p=>p.locationId).ToHashSet(StringComparer.Ordinal);
            var documents=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string document in RoaSectorProfileSplit.Documents(source))
            {
                string id=RoaSectorProfileSplit.Header(document).Value<string>("locationId");if(!closure.Contains(id))continue;
                byte[] exact=new System.Text.UTF8Encoding(false).GetBytes(document);string file="Assets/Resources/RealmOfAshes/RuntimeSectors/"+id+".json";
                using(var hash=System.Security.Cryptography.SHA256.Create())using(var stream=File.OpenRead(file))
                    NeedCanonical(stream.Length==exact.Length&&Convert.ToBase64String(hash.ComputeHash(stream))==Convert.ToBase64String(hash.ComputeHash(exact)),"saved full profile bytes differ from verbatim canonical document: "+id);
                documents.Add(id,document);
            }
            NeedCanonical(documents.Count==closure.Count&&closure.SetEquals(documents.Keys),"complete selected and diagonal boundary closure absent");
            NeedCanonical(FileDigest(authoring)==beforeDigest&&FileDigest(canonical)==beforeDigest,"canonical source changed during validation");
            Debug.Log("[CIVIC CANONICAL SOURCE] exact197 headers and "+documents.Count+" verbatim selected/boundary documents verified; no source refresh or mutation");return documents;
        }
        // Shared by the real product refresh and its owned source/registry
        // preflight. This does not install a partial or unverified catalog.
        public static RoaSectorSurface.Profile[] SourceAuthenticatedHeadersForSavedCities(params string[] selectedIds)
        {
            var selected=new HashSet<string>(selectedIds,StringComparer.Ordinal);var catalog=new RoaRuntimeSectorCatalog();CanonicalDocuments(catalog,selected,out var headers);return headers;
        }
        static Dictionary<string,RoaSectorSurface.Profile> Profiles(RoaRuntimeSectorCatalog catalog,HashSet<string> selected,out int decodedCount)
        {
            var documents=CanonicalDocuments(catalog,selected,out var headers);var complete=headers.ToDictionary(p=>p.locationId,p=>p,StringComparer.Ordinal);
            foreach(var row in documents)
            {
                // Decode ORIGINAL decimal lexemes, not a JObject reserialization.
                var profile=RoaFiniteRoadFormation.DecodeProfile(row.Value);NeedCanonical(profile.locationId==row.Key&&SameHeader(profile,complete[row.Key]),"decoded canonical selected/boundary frame differs");complete[row.Key]=profile;
            }
            decodedCount=documents.Count;return complete;
        }
        // The same canonical selected/neighbour closure as the ordinary civic bake.
        // No global scene is opened and no partial source proxy is installed.
        internal static void WithSavedCityProfiles(string[] ids,Action<RoaSectorSurface.Profile> build)
        {
            if(ids==null||ids.Length!=1||ids[0]!="sluiceCity"||build==null)
                throw new InvalidOperationException("Bounded bank refresh requires exactly sluiceCity");
            WithSavedSectorProfiles(ids,()=>build(RoaSectorSurface.Find(ids[0])));
        }

        internal static void WithSavedSectorProfiles(string[] ids,Action build)
        {
            if(ids==null||ids.Length==0||build==null)
                throw new InvalidOperationException("A saved sector closure and bake are required");
            var field=typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic);
            object previous=field.GetValue(null);string oldRequire=Environment.GetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES");
            try
            {
                var selected=new HashSet<string>(ids,StringComparer.Ordinal);
                var profiles=Profiles(new RoaRuntimeSectorCatalog(),selected,out _);
                field.SetValue(null,profiles);Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES","1");
                GC.Collect();
                build();
            }
            finally { field.SetValue(null,previous);Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES",oldRequire); }
        }
        public static void ValidateSourcesBatch()
        {
            var field=typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic);object previous=field.GetValue(null);
            try
            {
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string version=(string)typeof(RoaWorldSurfaceBaker).GetMethod("CurrentSavedSurfaceVersion",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{repository});
                var catalog=new RoaRuntimeSectorCatalog();
                var selected=Selection();
                field.SetValue(null,Profiles(catalog,selected,out _));
                Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES","1");
                foreach(string id in selected)
                {
                    EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/"+id+".unity");
                    var location=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    string problem=RoaWorldSurfaceBaker.SavedLocalSurfaceProblem(catalog.Find(id),location,File.ReadAllText(Path.Combine(repository,"data/locations/"+id+".json")),version);
                    Debug.Log("[CIVIC SOURCE] "+id+": "+(problem??"PASS"));
                }
                field.SetValue(null,previous);EditorApplication.Exit(0);
            }
            catch(Exception error){field.SetValue(null,previous);Debug.LogException(error);EditorApplication.Exit(1);}
        }
        [MenuItem("Realm of Ashes/Stvor/Refresh saved city overview (keep editor open)")]
        public static void RefreshStvorInEditor()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Exit Play before refreshing the city overview");
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
                if(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)throw new InvalidOperationException("Save open scenes first");
            string old=Environment.GetEnvironmentVariable("ROA_CIVIC_CITY_IDS");
            try { Environment.SetEnvironmentVariable("ROA_CIVIC_CITY_IDS","sluiceCity"); Refresh(false); }
            finally { Environment.SetEnvironmentVariable("ROA_CIVIC_CITY_IDS",old); }
        }
        public static void RunBatch()=>Refresh(true);
        static void Refresh(bool exit)
        {
            var field=typeof(RoaSectorSurface).GetField("_profiles",BindingFlags.Static|BindingFlags.NonPublic);
            object previous=field.GetValue(null);
            string oldSelection=Environment.GetEnvironmentVariable("ROA_WORLD_SECTOR_IDS"),oldRequire=Environment.GetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES");
            int code=1;
            try
            {
                var selected=Selection();
                var catalog=new RoaRuntimeSectorCatalog();
                var profiles=Profiles(catalog,selected,out int decodedCount);
                if(selected.Any(id=>!profiles.ContainsKey(id)))throw new InvalidOperationException("Partial overview profile selection mismatch");
                // Other sectors retain their saved overview meshes; headers are
                // sufficient for their bounds, identity and untouched markers.
                field.SetValue(null,profiles);
                Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",string.Join(",",selected));
                Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES","1");
                string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
                string version=(string)typeof(RoaWorldSurfaceBaker).GetMethod("CurrentSavedSurfaceVersion",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{repository});
                foreach(string id in selected)
                {
                    EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/"+id+".unity");
                    var location=UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    string problem=RoaWorldSurfaceBaker.SavedLocalSurfaceProblem(profiles[id],location,File.ReadAllText(Path.Combine(repository,"data/locations/"+id+".json")),version);
                    if(problem!=null)throw new InvalidOperationException("Saved city overview preflight "+id+": "+problem);
                }
                RoaWorldSurfaceBaker.Run(false);
                Debug.Log("[CIVIC OVERVIEW] PASS: "+selected.Count+" cities and "+decodedCount+" canonical boundary-closure profiles decoded; saved local surfaces required; other overview sectors retained");code=0;
            }
            catch(Exception error){Debug.LogException(error);}
            finally
            {
                field.SetValue(null,previous);Environment.SetEnvironmentVariable("ROA_WORLD_SECTOR_IDS",oldSelection);Environment.SetEnvironmentVariable("ROA_REQUIRE_SAVED_SURFACES",oldRequire);
                if(exit)EditorApplication.Exit(code);
                else if(code!=0)throw new InvalidOperationException("City overview refresh failed; inspect the Unity diagnostic");
            }
        }
    }
}
namespace RealmOfAshes.EditorTools
{
    using System.Security.Cryptography;
    using System.Text;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Linq;
    using UnityEngine.SceneManagement;
    using Object=UnityEngine.Object;

    /// <summary>Geometry-only refresh with stable saved scene references. No global scene load.</summary>
    public static class RoaBoundedStvorOverviewRefresh
    {
        const string Sector="Assets/Art/Kromka/WorldSectorSurfaces/z_08_13.asset";
        const string ChangedMesh="SectorArchitecture_StvorBank_2_Bank concrete_45";
        const string ScenePath="Assets/Scenes/Kromka/KromkaGlobalMap.unity";
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Bounded bank: "+message);}
        static string Hash(string path){using var h=SHA256.Create();using var f=File.OpenRead(path);return BitConverter.ToString(h.ComputeHash(f)).Replace("-","").ToLowerInvariant();}
        static JObject Pin(string path)=>new JObject{["path"]=Path.GetFullPath(path),["sha256"]=Hash(path),["bytes"]=new FileInfo(path).Length};
        static string Identity(Object value)=>value!=null&&AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out string guid,out long id)?guid+":"+id:null;
        static JArray Matrix(Matrix4x4 value)=>new JArray(Enumerable.Range(0,16).Select(i=>BitConverter.SingleToInt32Bits(value[i])));
        static string Geometry(Mesh mesh)=>RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
        static void Write(string path,JObject value){byte[] bytes=new UTF8Encoding(false).GetBytes(value.ToString(Formatting.Indented)+"\n");using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read);f.Write(bytes,0,bytes.Length);f.Flush(true);}
        static void CopyDurable(string from,string to){using(var input=File.OpenRead(from))using(var output=new FileStream(to,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){input.CopyTo(output);output.Flush(true);}Need(Hash(from)==Hash(to),"durable backup mismatch");}
        static Dictionary<string,Mesh> Meshes(string path)
        {
            var all=AssetDatabase.LoadAllAssetsAtPath(path);
            Need(all.Length==46&&all.All(o=>o is Mesh&&EditorUtility.IsPersistent(o)&&!EditorUtility.IsDirty(o)&&Identity(o)!=null),"expected46 clean persistent Mesh slots: "+path);
            Need(all.Select(o=>o.name).Distinct(StringComparer.Ordinal).Count()==46,"ambiguous Mesh slot names");
            return all.Cast<Mesh>().ToDictionary(m=>m.name,StringComparer.Ordinal);
        }
        static JArray Snapshot(Dictionary<string,Mesh> meshes)=>new JArray(meshes.Values.OrderBy(Identity,StringComparer.Ordinal).Select(m=>new JObject{
            ["identity"]=Identity(m),["type"]=m.GetType().FullName,["name"]=m.name,["geometryFingerprint"]=Geometry(m)}));
        static string HierarchyPath(Transform value,Transform stop)
        {var names=new List<string>();for(var p=value;p!=null;p=p.parent){names.Add(p.name);if(p==stop)break;}names.Reverse();return string.Join("/",names);}
        static JArray Layout(RoaWorldMapSectorAppearance appearance,Dictionary<string,Mesh> saved)
        {
            string SavedIdentity(Object mesh){Need(mesh is Mesh&&saved.ContainsKey(mesh.name),"candidate renderer references a foreign or missing Mesh");return Identity(saved[mesh.name]);}
            return new JArray(appearance.GetComponentsInChildren<MeshRenderer>(true).Select(r=>new JObject{
                ["path"]=HierarchyPath(r.transform,appearance.transform),["active"]=r.gameObject.activeInHierarchy,["enabled"]=r.enabled,
                ["localToWorld"]=Matrix(r.transform.localToWorldMatrix),["mesh"]=SavedIdentity(r.GetComponent<MeshFilter>()?.sharedMesh),
                ["materials"]=new JArray(r.sharedMaterials.Select(m=>{Need(m!=null&&EditorUtility.IsPersistent(m)&&!EditorUtility.IsDirty(m),"candidate material is not an unchanged persistent source");return Identity(m);})),
                ["cast"]=r.shadowCastingMode.ToString(),["receive"]=r.receiveShadows
            }).OrderBy(r=>r.Value<string>("path"),StringComparer.Ordinal));
        }
        static void AssertPins(JArray pins)
        {foreach(var p in pins.OfType<JObject>())Need(Hash(p.Value<string>("path"))==p.Value<string>("sha256"),"immutable input changed: "+p.Value<string>("path"));}
        static JArray Memory(string phase)=>new JArray(new JObject{["phase"]=phase,["managedBytes"]=GC.GetTotalMemory(false),
            ["nativeAllocatedBytes"]=UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong(),["nativeReservedBytes"]=UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong()});

        // Release imported city assets only after its scene is closed. Live output
        // renderer/material references and both native Mesh dictionaries remain roots.
        static void ReleaseUnused(string folder,string phase,JArray memory)
        {
            var before=Memory(phase+"-before");
            GC.Collect();GC.WaitForPendingFinalizers();
            EditorUtility.UnloadUnusedAssetsImmediate(true);
            GC.Collect();GC.WaitForPendingFinalizers();
            var after=Memory(phase+"-after");
            foreach(var row in before)memory.Add(row.DeepClone());foreach(var row in after)memory.Add(row.DeepClone());
            Write(Path.Combine(folder,"memory-"+phase+".json"),new JObject{["before"]=before,["after"]=after});
        }
        public static void Run()
        {
            string folder=Path.GetFullPath("Logs/game-quality-goal/bank-bounded-selected-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            var report=new JObject{["schema"]="roa.boundedStvorSectorRefresh.v1",["status"]="FAIL",["globalSceneOpened"]=false,
                ["fullGlobalAcceptance"]=false,["pixelsAccepted"]=false,["ordinaryGameInputAccepted"]=false};
            string inputPath=Environment.GetEnvironmentVariable("ROA_BANK_BOUNDED_INPUT"),inputSHA=Environment.GetEnvironmentVariable("ROA_BANK_BOUNDED_INPUT_SHA256");
            string stage="Assets/Art/Kromka/WorldSectorSurfaces/BoundedStage_"+Guid.NewGuid().ToString("N")+".asset";
            string stageGuid=null;JArray sourcePins=null;Exception failure=null;var cleanupErrors=new JArray();Scene output=default;
            Dictionary<string,Mesh> saved=null,candidate=null;GameObject frame=null;var memory=new JArray();bool published=false,publicationStarted=false;
            try
            {
                Need(Application.isBatchMode&&!EditorApplication.isPlayingOrWillChangePlaymode,"clean owned batch Editor required");
                Need(SceneManager.sceneCount==1&&!SceneManager.GetSceneAt(0).isDirty&&string.IsNullOrEmpty(SceneManager.GetSceneAt(0).path),"clean empty startup required");
                Need(Hash(inputPath)==inputSHA,"explicit input pin mismatch");var input=JObject.Parse(File.ReadAllText(inputPath));
                Need(input.Value<string>("schema")=="roa.boundedStvorSectorRefreshInput.v1","input schema");
                report["inputPath"]=Path.GetFullPath(inputPath);report["inputSHA256"]=inputSHA;
                sourcePins=(JArray)input["sourcePins"].DeepClone();Need(sourcePins.Count>197,"complete immutable source pins required");AssertPins(sourcePins);
                report["sourcePins"]=sourcePins.DeepClone();
                foreach(var p in input["outputBefore"].OfType<JObject>())Need(Hash(p.Value<string>("path"))==p.Value<string>("sha256"),"saved output changed before build");
                var receiptPin=(JObject)input["nativeLayoutReceipt"];Need(Hash(receiptPin.Value<string>("path"))==receiptPin.Value<string>("sha256"),"native layout receipt differs");
                var receipt=JObject.Parse(File.ReadAllText(receiptPin.Value<string>("path")));
                Need(receipt.Value<string>("schema")=="roa.bankProductSelectedBake.v1"
                    &&receipt.Value<string>("status")=="SAVED_SELECTED_BANK_SOURCE_CLOSURE_GLYPH_AND_FULL_ASSET_RELOAD_PIXELS_FOR_REVIEW"
                    &&receipt.Value<bool>("fullSectorNativeAssetsFreshReloadExact")&&receipt.Value<bool>("selectedAppearanceFreshSceneReloadExact"),"prior genuine native layout/reload proof required");
                var globalPin=receipt["outputs"].OfType<JObject>().Single(p=>p.Value<string>("path")==ScenePath);
                Need(Hash(ScenePath)==globalPin.Value<string>("sha256"),"global scene no longer matches native layout proof");
                var discovery=RoaWorldMapHeightCatalogAuthoring.DiscoverSources();
                Need(discovery.SectorCount==197&&discovery.ExteriorCount==1&&discovery.SourceSceneFingerprint==Hash(ScenePath),"complete197+exterior saved references required");
                foreach(var path in discovery.Sources.Select(s=>s.Path).Distinct(StringComparer.Ordinal).Where(p=>p!=Sector))
                    foreach(string suffix in new[]{"",".meta"})Need(sourcePins.OfType<JObject>().Any(pin=>Path.GetFullPath(pin.Value<string>("path"))==Path.GetFullPath(path+suffix)),"discovered source not pinned: "+path+suffix);
                report["all197SavedReferencesDiscovered"]=true;report["savedHeightContextCount"]=discovery.Sources.Length;
                saved=Meshes(Sector);var before=Snapshot(saved);Need(JToken.DeepEquals(before,receipt["savedAssetsAfterFreshReload"]),"saved46Mesh identity/geometry differs from native proof");
                report["beforeAssets"]=before;var expectedLayout=(JArray)receipt["savedAppearanceBeforeFreshReload"];
                Need(expectedLayout.Count==44,"expected44 saved renderer rows");
                CopyDurable(Sector,Path.Combine(folder,"sector-before.asset"));CopyDurable(Sector+".meta",Path.Combine(folder,"sector-before.asset.meta"));
                report["backupAsset"]=Pin(Path.Combine(folder,"sector-before.asset"));report["backupMeta"]=Pin(Path.Combine(folder,"sector-before.asset.meta"));
                foreach(var row in Memory("before-canonical-and-local-build"))memory.Add(row);
                output=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                frame=new GameObject("BoundedSectorOutputFrame");SceneManager.MoveGameObjectToScene(frame,output);
                RoaWorldMapSectorAppearance appearance=null;
                RoaCivicWorldOverviewRefresh.WithSavedCityProfiles(new[]{"sluiceCity"},profile=>
                {
                    Need(profile.zoneId=="z_08_13","selected canonical sector differs");
                    // Recover the output coordinate frame from the prior native layout,
                    // never from a synthetic source mesh or guessed model bounds.
                    var expected=(JArray)expectedLayout[0]["localToWorld"];
                    Need(expectedLayout.All(row=>JToken.DeepEquals(expected,row["localToWorld"])),"bounded path requires the existing common merged-renderer frame");
                    var m=new Matrix4x4();for(int i=0;i<16;i++)m[i]=BitConverter.Int32BitsToSingle(expected[i].Value<int>());
                    float scale=m[0]*profile.gain;
                    Need(scale>0&&float.IsFinite(scale)&&m[0]==m[5]&&m[0]==m[10],"unsupported native parent scale");
                    frame.transform.localScale=Vector3.one*scale;
                    Vector3 localPosition=new Vector3((profile.mapMinX+10-190)*.1f,profile.datum,(150-profile.mapMinY-10)*.1f);
                    frame.transform.position=m.GetColumn(3)-(Vector4)(localPosition*scale);
                    var projected=frame.transform.localToWorldMatrix*Matrix4x4.TRS(localPosition,Quaternion.identity,Vector3.one/profile.gain);
                    Need(JToken.DeepEquals(Matrix(projected),expected),"saved native frame cannot be reproduced exactly");
                    appearance=RoaWorldSurfaceBaker.BuildSavedSectorCandidate(profile,output,frame.transform,stage);
                });
                stageGuid=AssetDatabase.AssetPathToGUID(stage);Need(!string.IsNullOrEmpty(stageGuid),"persistent owned stage missing");
                var stageMain=AssetDatabase.LoadAssetAtPath<Mesh>(stage);Need(stageMain!=null,"owned stage main Mesh missing");
                EditorUtility.SetDirty(stageMain);AssetDatabase.SaveAssetIfDirty(stageMain);candidate=Meshes(stage);
                // Capture actual unaliased native slots before any guard can fail.
                Write(Path.Combine(folder,"candidate-native-slots.json"),new JObject{
                    ["stagePath"]=stage,["stageGUID"]=stageGuid,["saved"]=Snapshot(saved),["candidate"]=Snapshot(candidate)});
                ReleaseUnused(folder,"closed-local-before-validation",memory);
                var savedMain=AssetDatabase.LoadMainAssetAtPath(Sector) as Mesh;
                Need(savedMain!=null&&Identity(savedMain).EndsWith(":4300000",StringComparison.Ordinal)
                    &&Identity(stageMain).EndsWith(":4300000",StringComparison.Ordinal)
                    &&savedMain.vertexCount==0&&stageMain.vertexCount==0
                    &&!appearance.GetComponentsInChildren<MeshFilter>(true).Any(f=>f.sharedMesh==stageMain),"only an empty unreferenced main4300000 may have a filename alias");
                // Unity names the main asset after its owned staging filename.
                // Normalize ONLY a transient empty clone for full binary/layout
                // comparison; neither persistent Mesh is renamed or overwritten.
                string stageMainName=stageMain.name,mainGeometry;Mesh normalizedMain=null;
                try{normalizedMain=Object.Instantiate(stageMain);normalizedMain.name=savedMain.name;mainGeometry=Geometry(normalizedMain);}
                finally{if(normalizedMain!=null)Object.DestroyImmediate(normalizedMain);}
                Need(mainGeometry==Geometry(savedMain),"empty main container differs beyond its owned filename");
                Need(candidate.Remove(stageMainName)&&!candidate.ContainsKey(savedMain.name),"main container alias collides with a real subasset");
                candidate.Add(savedMain.name,stageMain);
                report["mainContainerAlias"]=new JObject{["actualStageName"]=stageMainName,["savedName"]=savedMain.name,["stageIdentity"]=Identity(stageMain),["savedIdentity"]=Identity(savedMain),["emptyUnreferenced"]=true,["normalizedFullFingerprint"]=mainGeometry};
                string CandidateGeometry(string name)=>name==savedMain.name?mainGeometry:Geometry(candidate[name]);
                Need(saved.Keys.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(candidate.Keys.OrderBy(x=>x,StringComparer.Ordinal)),"candidate changed Mesh slot membership beyond main filename");
                var layout=Layout(appearance,saved);Need(JToken.DeepEquals(layout,expectedLayout),"candidate changes saved renderer layout, frame, material or state");
                report["savedRendererLayoutUnchanged"]=true;report["savedRendererLayout"]=layout;
                Need(appearance.HeightSide==0&&(appearance.Heights?.Length??0)==0&&appearance.GetComponentsInChildren<Collider>(true).Length==0,"candidate must retain geometry-only picking");
                var selectedHeight=discovery.Sources.Where(s=>s.OwnerName=="z_08_13_LocalAppearance").ToArray();
                var roles=new Dictionary<string,Mesh>{{RoaWorldMapHeightCatalog.DesktopRole,appearance.DesktopGround},{RoaWorldMapHeightCatalog.MobileRole,appearance.MobileGround}};
                for(int i=0;i<(appearance.SurfaceCovers?.Length??0);i++)roles.Add(RoaWorldMapHeightCatalog.CoverRole(i),appearance.SurfaceCovers[i]);
                Need(roles.Count==selectedHeight.Length&&selectedHeight.All(s=>roles.ContainsKey(s.Role)&&roles[s.Role]!=null&&Identity(saved[roles[s.Role].name])==s.Guid+":"+s.LocalId),"saved ground/cover role references change");
                Need(appearance.TryHeight((appearance.MapMin+appearance.MapMax)*.5f,out float height)&&float.IsFinite(height),"native selected picking height missing");
                var closure=RoaWorldSurfaceBankSource.LastProof;
                Need(closure!=null&&closure.Value<int>("requiredEnabledRenderers")==15&&closure.Value<int>("copiedEnabledRenderers")==15&&closure.Value<int>("pureGlyphCandidates")==1&&closure.Value<bool>("completeSourceClosureCopiedBeforeMerge")&&closure.Value<bool>("allGlyphsPreflightedBeforeSectorContainerMutation"),"bank15/glyph source closure failed");
                report["bankSourceClosure"]=closure.DeepClone();
                Need(RoaStvorSavedSurfaceChain.Reports.Count>0&&RoaStvorSavedSurfaceChain.Reports.All(r=>r.Value<bool>("all11NativeStreetReplaysEqualSaved")&&r.Value<bool>("cleanupVerified")),"saved street11 current-source chain failed");
                report["savedStreetCurrentSourceChain"]=new JArray(RoaStvorSavedSurfaceChain.Reports.Select(r=>r.DeepClone()));
                var names=saved.Keys.Where(name=>Geometry(saved[name])!=CandidateGeometry(name)).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
                Need(names.SequenceEqual(new[]{ChangedMesh}),"unexpected changed Mesh set; all45 unaffected slots must remain exact");
                report["changedMeshNames"]=new JArray(names);report["unchangedNativeMeshSlots"]=45;
                var glyph=candidate.Values.Single(m=>m.name.StartsWith("SavedBank_StaticFloatLettering",StringComparison.Ordinal));
                Need(glyph.vertexCount==16&&glyph.GetIndexCount(0)==24&&Geometry(glyph)==Geometry(saved[glyph.name]),"native-proven glyph changed");
                foreach(var row in Memory("candidate-built-no-global-scene"))memory.Add(row);
                AssertPins(sourcePins);Need(Hash(inputPath)==inputSHA,"input changed during generation");
                var expectedAfter=(JArray)before.DeepClone();foreach(var row in expectedAfter.OfType<JObject>())row["geometryFingerprint"]=CandidateGeometry(row.Value<string>("name"));
                Need(Hash(Sector)==Hash(Path.Combine(folder,"sector-before.asset")),"saved container changed while building candidate");
                Write(Path.Combine(folder,"publication-before.json"),new JObject{
                    ["schema"]="roa.boundedStvorSectorPublicationBefore.v1",["pid"]=System.Diagnostics.Process.GetCurrentProcess().Id,
                    ["inputPath"]=Path.GetFullPath(inputPath),["inputSHA256"]=inputSHA,["target"]=Pin(Sector),["targetMeta"]=Pin(Sector+".meta"),
                    ["backupAsset"]=report["backupAsset"].DeepClone(),["backupMeta"]=report["backupMeta"].DeepClone(),
                    ["stagingAsset"]=Pin(stage),["stagingGUID"]=stageGuid,["beforeAssets"]=before.DeepClone(),["expectedAfterAssets"]=expectedAfter.DeepClone(),
                    ["candidateFullyValidatedBeforeMutation"]=true,["fullGlobalAcceptance"]=false});
                foreach(string name in names)
                {
                    publicationStarted=true;
                    string identity=Identity(saved[name]);EditorUtility.CopySerialized(candidate[name],saved[name]);
                    Need(Identity(saved[name])==identity&&Geometry(saved[name])==Geometry(candidate[name]),"in-place Mesh publication changed identity or native bytes");
                    EditorUtility.SetDirty(saved[name]);AssetDatabase.SaveAssetIfDirty(saved[name]);published=true;
                }
                Need(JToken.DeepEquals(Snapshot(saved),expectedAfter),"complete saved46Mesh snapshot mismatch after publication");
                if(input.Value<bool>("injectFailureAfterPublication")){report["injectedFailureAfterPublication"]=true;throw new InvalidOperationException("Requested bounded publication rollback exercise");}
                Object.DestroyImmediate(frame);frame=null;EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);output=default;
                var previousIds=saved.Values.Select(m=>m.GetEntityId().ToString()).ToHashSet(StringComparer.Ordinal);
                foreach(var mesh in saved.Values)Resources.UnloadAsset(mesh);saved.Clear();saved=null;
                Need(!Resources.FindObjectsOfTypeAll<Object>().Any(o=>o!=null&&previousIds.Contains(o.GetEntityId().ToString())),"saved native wrappers survived explicit unload");
                saved=Meshes(Sector);var after=Snapshot(saved);Need(JToken.DeepEquals(after,expectedAfter),"native reload differs from complete expected sector data");
                report["nativeSectorReloadExact"]=true;report["allPreviousSavedNativeIdsAbsent"]=true;report["guidAndLocalIdsPreserved"]=true;report["afterAssets"]=after;
                Need(Hash(Sector+".meta")==input["outputBefore"].OfType<JObject>().Single(p=>Path.GetFullPath(p.Value<string>("path"))==Path.GetFullPath(Sector+".meta")).Value<string>("sha256"),"sector GUID meta changed");
                AssertPins(sourcePins);report["sourcePinsUnchanged"]=true;report["globalSceneBytesUnchanged"]=Hash(ScenePath)==globalPin.Value<string>("sha256");
                Need(report.Value<bool>("globalSceneBytesUnchanged"),"saved global scene changed");report["outsideAndOther196BytesUnchanged"]=true;
                report["status"]="PASS_SELECTED_SAVED_NATIVE_MESH_REFRESH_ONLY";
            }
            catch(Exception error){failure=error;report["error"]=error.ToString();Debug.LogException(error);Write(Path.Combine(folder,"failure-before-cleanup.json"),new JObject{["error"]=error.ToString(),["publicationStarted"]=publicationStarted,["stagePath"]=stage,["stageGUID"]=stageGuid,["memory"]=Memory("failure-before-cleanup")});}
            finally
            {
                void Clean(Action action){try{action();}catch(Exception e){cleanupErrors.Add(e.ToString());}}
                Clean(()=>{if(frame!=null)Object.DestroyImmediate(frame);EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);});
                Clean(()=>{if(saved!=null){foreach(var m in saved.Values)if(m!=null)Resources.UnloadAsset(m);saved.Clear();}});
                Clean(()=>{candidate?.Clear();candidate=null;saved=null;if(File.Exists(stage)){Need(stageGuid==null||AssetDatabase.AssetPathToGUID(stage)==stageGuid,"owned staging GUID changed; refusing cleanup");Need(AssetDatabase.DeleteAsset(stage),"owned staging cleanup failed");}Need(!File.Exists(stage)&&!File.Exists(stage+".meta"),"staging artifact remains");});
                Clean(()=>ReleaseUnused(folder,"cleanup-before-source-hashes",memory));
                Clean(()=>
                {
                    var changed=new JArray();
                    if(sourcePins!=null)foreach(var p in sourcePins.OfType<JObject>())
                        if(!File.Exists(p.Value<string>("path"))||Hash(p.Value<string>("path"))!=p.Value<string>("sha256"))changed.Add(p.Value<string>("path"));
                    report["sourceChanged"]=changed;Need(sourcePins!=null&&changed.Count==0,"immutable source pins changed");report["sourcePinsUnchanged"]=true;
                });
                // Catchable failure is transactional. Restore the original whole
                // generated container from its durable backup, after releasing
                // native wrappers; never leave a dirty modified Mesh for shutdown.
                // The owned launcher must perform the same byte recovery after
                // process termination/kill, where native finally cannot execute.
                if(publicationStarted&&(failure!=null||cleanupErrors.Count!=0))Clean(()=>
                {
                    string backup=Path.Combine(folder,"sector-before.asset"),meta=Path.Combine(folder,"sector-before.asset.meta");
                    Need(Hash(backup)==report["backupAsset"].Value<string>("sha256")&&Hash(meta)==report["backupMeta"].Value<string>("sha256"),"rollback backups changed");
                    Need(Hash(Sector+".meta")==Hash(meta),"unexpected GUID/meta change; refusing unowned rollback");
                    var loaded=Resources.FindObjectsOfTypeAll<Mesh>().Where(m=>m!=null&&AssetDatabase.GetAssetPath(m)==Sector).ToArray();
                    var ids=loaded.Select(m=>m.GetEntityId().ToString()).ToHashSet(StringComparer.Ordinal);
                    foreach(var m in loaded)Resources.UnloadAsset(m);
                    Need(!Resources.FindObjectsOfTypeAll<Object>().Any(o=>o!=null&&ids.Contains(o.GetEntityId().ToString())),"rollback native wrappers survived unload");
                    File.Copy(backup,Sector,true);AssetDatabase.ImportAsset(Sector,ImportAssetOptions.ForceUpdate);
                    Need(Hash(Sector)==Hash(backup)&&Hash(Sector+".meta")==Hash(meta),"rollback persistent bytes differ");
                    var restored=Meshes(Sector);Need(JToken.DeepEquals(Snapshot(restored),report["beforeAssets"]),"rollback native46 identity/geometry differs");
                    foreach(var m in restored.Values)Resources.UnloadAsset(m);restored.Clear();
                    report["failedPublicationRolledBack"]=true;report["rollbackExactNativeAndBytes"]=true;
                });
                report["cleanupErrors"]=cleanupErrors;report["cleanupVerified"]=cleanupErrors.Count==0;report["publicationOccurred"]=published;
                if(failure!=null||cleanupErrors.Count!=0)report["status"]="FAIL";
                report["outputs"]=new JArray(new[]{Sector,Sector+".meta",ScenePath,ScenePath+".meta",RoaWorldMapSceneSplitBaker.DetailPath,RoaWorldMapSceneSplitBaker.DetailPath+".meta"}.Where(File.Exists).Select(Pin));
                report["memoryStages"]=memory;Write(Path.Combine(folder,"report.json"),report);
                Debug.Log("[BOUNDED BANK] "+report.Value<string>("status")+" "+folder);
                if(Application.isBatchMode)EditorApplication.Exit(report.Value<string>("status")=="PASS_SELECTED_SAVED_NATIVE_MESH_REFRESH_ONLY"?0:1);
            }
        }
    }
}

#endif
