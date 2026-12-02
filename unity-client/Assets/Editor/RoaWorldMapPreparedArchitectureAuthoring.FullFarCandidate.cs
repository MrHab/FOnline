#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedArchitectureAuthoring
    {
        internal static string FarMaterialStorageName(string authoredName, string sourceIdentity)
        {
            Need(!string.IsNullOrEmpty(sourceIdentity), "material source identity missing");
            string stem = (authoredName ?? "").Split('.')[0].ToUpperInvariant();
            bool reserved = stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL"
                || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && stem[3] >= '1' && stem[3] <= '9');
            if (!string.IsNullOrEmpty(authoredName) && authoredName.Length <= 128 && !reserved
                && !authoredName.Any(c => char.IsControl(c) || "<>:\"/\\|?*".IndexOf(c) >= 0)
                && !authoredName.EndsWith(".", StringComparison.Ordinal) && !authoredName.EndsWith(" ", StringComparison.Ordinal))
                return authoredName;
            // Embedded material names are labels, not filesystem paths. Only the
            // generated copy receives a stable storage name; the source stays intact.
            using var sha = SHA256.Create();
            return "Material_" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(sourceIdentity))).Replace("-", "").ToLowerInvariant();
        }
        internal static JObject FarMaterialCopyState(string serializedSource, string storageName)
        {
            var state = JObject.Parse(serializedSource);
            Need(state["Material"] is JObject material && material["m_Name"]?.Type == JTokenType.String,
                "serialized material name envelope missing");
            state["Material"]["m_Name"] = storageName;
            return state;
        }
        // The existing authoring dispatcher remains the only active publisher.
        // This entry processes an explicit bounded part of the SAME full inventory.
        // It does not load the canonical scene or mark a Catalog FarReady.
        static FullFarCandidateWork _farCandidate;
        public static void RunFullFarCandidate()
        {
            Need(_job==null&&_farCandidate==null&&Application.isBatchMode&&!EditorApplication.isPlayingOrWillChangePlaymode
                &&!EditorApplication.isUpdating&&!EditorApplication.isCompiling&&!BuildPipeline.isBuildingPlayer,"idle owned batch required");
            string path=Environment.GetEnvironmentVariable("ROA_MAP_FULL_FAR_INPUT"),sha=Environment.GetEnvironmentVariable("ROA_MAP_FULL_FAR_INPUT_SHA256");
            Need(!string.IsNullOrEmpty(path)&&Path.IsPathRooted(path)&&RoaWorldMapPreparedRenderCatalog.IsHash(sha),"explicit frozen full inventory input required");
            _farCandidate=new FullFarCandidateWork(path,sha);CurrentReportPath=_farCandidate.ReportPath;CurrentManifestPath=_farCandidate.Root+"/far-candidate-bindings.json";CurrentBundleRoot=null;LastSucceeded=false;
            EditorApplication.update+=TickFullFarCandidate;EditorApplication.quitting+=AbortFullFarCandidate;
            AssemblyReloadEvents.beforeAssemblyReload+=AbortFullFarCandidate;EditorApplication.playModeStateChanged+=PlayFullFarCandidate;
        }
        static void TickFullFarCandidate()
        {
            if(_farCandidate==null)return;
            try{if(!_farCandidate.Step())FinishFullFarCandidate(null);}catch(Exception e){FinishFullFarCandidate(e);}
        }
        static void AbortFullFarCandidate()=>FinishFullFarCandidate(new OperationCanceledException("Owned full Far candidate interrupted"));
        static void PlayFullFarCandidate(PlayModeStateChange state){if(state==PlayModeStateChange.ExitingEditMode)AbortFullFarCandidate();}
        static void FinishFullFarCandidate(Exception error)
        {
            var work=_farCandidate;if(work==null)return;_farCandidate=null;
            EditorApplication.update-=TickFullFarCandidate;EditorApplication.quitting-=AbortFullFarCandidate;
            AssemblyReloadEvents.beforeAssemblyReload-=AbortFullFarCandidate;EditorApplication.playModeStateChanged-=PlayFullFarCandidate;
            try{work.Cleanup();}catch(Exception e){error=error==null?e:new AggregateException(error,e);}
            try{work.Finish(error);}catch(Exception e){error=error==null?e:new AggregateException(error,e);Debug.LogException(e);}
            LastSucceeded=error==null;EditorApplication.Exit(error==null?0:2);
        }
        sealed partial class Job
        {
            // Reuse the existing, narrowly proved lazy-default policy. No ignored
            // render-time mutation, property setter, dirty clear or source save.
            public static JArray CheckFarMaterialInitialization(Material material,string before,string after)
                =>VerifyReadOnlyMaterialInitialization(material,before,after);
        }
        sealed class FullFarCandidateWork
        {
            const string TargetParent="Assets/Art/Kromka/PreparedArchitecture";
            readonly string _id=Guid.NewGuid().ToString("N"),_inputPath,_inputSHA;
            readonly Dictionary<string,string> _pins=new Dictionary<string,string>(StringComparer.Ordinal),_imports=new Dictionary<string,string>(StringComparer.Ordinal);
            readonly Dictionary<string,JObject> _textures=new Dictionary<string,JObject>(StringComparer.Ordinal),_materials=new Dictionary<string,JObject>(StringComparer.Ordinal);
            readonly Dictionary<string,JObject> _protectedGround=new Dictionary<string,JObject>(StringComparer.Ordinal);
            readonly Dictionary<Material,string> _materialStates=new Dictionary<Material,string>();
            readonly Dictionary<string,JObject> _importContexts = new Dictionary<string,JObject>(StringComparer.Ordinal);
            readonly Dictionary<string,string> _traceDependencyFiles = new Dictionary<string,string>(StringComparer.Ordinal), _traceLastHash = new Dictionary<string,string>(StringComparer.Ordinal);
            readonly JArray _traceImportTransitions = new JArray();
            readonly Dictionary<string,JObject> _borrowedMaterialGraphs = new Dictionary<string,JObject>(StringComparer.Ordinal);
            readonly Dictionary<string,JObject> _retainedMaterialGraphs = new Dictionary<string,JObject>(StringComparer.Ordinal);
            readonly HashSet<string> _releasePaths=new HashSet<string>(StringComparer.Ordinal);
            readonly List<Object> _transient=new List<Object>();readonly JArray _outputs=new JArray(),_releases=new JArray(),_materialInitialization=new JArray(),_materialCopies=new JArray(),_materialImportArtifacts=new JArray(),_texturePlatformReadbacks=new JArray();
            readonly Scene[] _scenes=Enumerable.Range(0,SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
            readonly Scene _active=SceneManager.GetActiveScene();readonly Object[] _selection=Selection.objects;
            readonly bool[] _dirty,_loaded;readonly IEnumerator _steps;
            JObject _input;Scene _preview;string _rootGuid;bool _clean;int _checkpoint,_inventorySourceCount;
            public string Root=>TargetParent+"/"+_id;
            string ReportRoot=>"Logs/game-quality-goal/full197-far-candidate-"+_id;
            public string ReportPath=>ReportRoot+"/report.json";
            public FullFarCandidateWork(string path,string sha){_inputPath=path;_inputSHA=sha;_dirty=_scenes.Select(s=>s.isDirty).ToArray();_loaded=_scenes.Select(s=>s.isLoaded).ToArray();_steps=Execute();}
            public bool Step(){Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Play entered during Far derivation");return _steps.MoveNext();}
            static string Digest(byte[] bytes){using var h=SHA256.Create();return Hex(h.ComputeHash(bytes));}
            static string NativeHash(NativeArray<byte> bytes)
            {using var h=SHA256.Create();var buffer=new byte[65536];for(int p=0;p<bytes.Length;p+=buffer.Length){int n=Math.Min(buffer.Length,bytes.Length-p);NativeArray<byte>.Copy(bytes,p,buffer,0,n);h.TransformBlock(buffer,0,n,buffer,0);}h.TransformFinalBlock(Array.Empty<byte>(),0,0);return Hex(h.Hash);}
            void Pin(string path,string sha)
            {Need(File.Exists(path)&&RoaWorldMapPreparedRenderCatalog.IsHash(sha),"missing pin "+path);if(_pins.TryGetValue(path,out var prior))Need(prior==sha,"pin rebound");else{Need(FileHash(path)==sha,"source pin changed "+path);_pins.Add(path,sha);}}
            JObject Read(JToken pointer)
            {string path=(string)pointer["path"],sha=(string)pointer["sha256"];Pin(path,sha);byte[] bytes=File.ReadAllBytes(path);Need(bytes.LongLength==(long)pointer["bytes"]&&Digest(bytes)==sha,"metadata capture changed");return JObject.Parse(new UTF8Encoding(false,true).GetString(bytes));}
            bool TraceFarImports => _input?.Value<bool?>("traceFarImportContext") == true;
            string TraceDependencyFile(string path, bool baseline)
            {
                if (!File.Exists(path)) return null;
                if (!baseline) return FileHash(path);
                if (!_traceDependencyFiles.TryGetValue(path, out string sha))
                {
                    sha = FileHash(path);
                    _traceDependencyFiles.Add(path, sha);
                }
                return sha;
            }
            JObject ObserveImportContext(string path, string dependencyHash, bool baseline)
            {
                var importer = AssetImporter.GetAtPath(path);
                var direct = new JArray();
                foreach (string dependency in AssetDatabase.GetDependencies(path, false).Where(d => d != path).OrderBy(d => d, StringComparer.Ordinal))
                {
                    direct.Add(new JObject { ["path"] = dependency, ["guid"] = AssetDatabase.AssetPathToGUID(dependency),
                        ["dependencyHash"] = AssetDatabase.GetAssetDependencyHash(dependency).ToString(),
                        ["sourceSHA256"] = TraceFarImports ? TraceDependencyFile(dependency, baseline) : null,
                        ["metaSHA256"] = TraceFarImports ? TraceDependencyFile(dependency + ".meta", baseline) : null });
                }
                _pins.TryGetValue(path, out string priorFile);
                _pins.TryGetValue(path + ".meta", out string priorMeta);
                return new JObject { ["path"] = path, ["guid"] = AssetDatabase.AssetPathToGUID(path),
                    ["activeBuildTarget"] = EditorUserBuildSettings.activeBuildTarget.ToString(),
                    ["importer"] = importer == null ? null : importer.GetType().FullName, ["dependencyHash"] = dependencyHash,
                    ["importerSettingsSHA256"] = importer == null ? null : Hash(EditorJsonUtility.ToJson(importer)),
                    ["sourceSHA256WhenPinned"] = priorFile, ["metaSHA256WhenPinned"] = priorMeta, ["directDependencies"] = direct };
            }
            void VerifyImportPin(string path, string expected, string current, string phase)
            {
                if (expected == current) return;
                _importContexts.TryGetValue(path, out var before);
                var after = ObserveImportContext(path, current, false);
                if (File.Exists(path)) after["actualFileSHA256"] = FileHash(path);
                if (File.Exists(path + ".meta")) after["actualMetaSHA256"] = FileHash(path + ".meta");
                var observed = new JObject { ["phase"] = phase, ["path"] = path, ["expectedDependencyHash"] = expected,
                    ["currentDependencyHash"] = current, ["before"] = before?.DeepClone(), ["after"] = after,
                    ["observedTransitions"] = _traceImportTransitions.DeepClone(),
                    ["observedBorrowedMaterialGraphs"] = new JArray(_borrowedMaterialGraphs.Values.Select(v => v.DeepClone())),
                    ["changedSourceWasAccepted"] = false };
                Fresh(ReportRoot + "/import-mismatch-" + Guid.NewGuid().ToString("N") + ".json", observed);
                Need(false, "observed import changed at " + phase + " for " + path + " from " + expected + " to " + current);
            }
            void ImportPin(string path)
            {
                string current = AssetDatabase.GetAssetDependencyHash(path).ToString();
                if (_imports.TryGetValue(path, out var previous)) VerifyImportPin(path, previous, current, "repeat");
                else
                {
                    _imports.Add(path, current);
                    if (TraceFarImports) _importContexts.Add(path, ObserveImportContext(path, current, true));
                }
            }
            void TraceImportPhase(string phase)
            {
                if (!TraceFarImports) return;
                foreach (var item in _imports)
                {
                    string current = AssetDatabase.GetAssetDependencyHash(item.Key).ToString();
                    string previous = _traceLastHash.TryGetValue(item.Key, out var last) ? last : item.Value;
                    if (current == previous) continue;
                    _traceLastHash[item.Key] = current;
                    _traceImportTransitions.Add(new JObject { ["path"] = item.Key, ["phase"] = phase,
                        ["completedSources"] = _outputs.Count, ["completedNativeUnloads"] = _releases.Count,
                        ["previous"] = previous, ["current"] = current });
                }
            }
            static void Fresh(string path,JToken value)
            {using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read);using var writer=new StreamWriter(stream,new UTF8Encoding(false));writer.Write(value.ToString(Newtonsoft.Json.Formatting.None));}
            static Object[] Inventory()=>Resources.FindObjectsOfTypeAll<Object>().Where(o=>o is Mesh||o is Material||o is Texture||o is Shader).ToArray();
            static string Id(Object o)=>o.GetEntityId().ToString();
            void RegisterNativePaths(string path){_releasePaths.Add(path);foreach(string dependency in AssetDatabase.GetDependencies(path,true))_releasePaths.Add(dependency);}
            static string AssetKey(Object value)
            {Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out string guid,out long id),"persistent source identity absent");return guid+":"+id.ToString(CultureInfo.InvariantCulture);}
            static T Resolve<T>(string guid,string localId)where T:Object
            {string path=AssetDatabase.GUIDToAssetPath(guid);Need(!string.IsNullOrEmpty(path),"source GUID missing");var found=AssetDatabase.LoadAllAssetsAtPath(path).OfType<T>().Where(v=>AssetKey(v)==guid+":"+localId).ToArray();Need(found.Length==1&&!EditorUtility.IsDirty(found[0]),"source object missing/dirty/ambiguous");return found[0];}
            static int[] MatrixBits(Matrix4x4 m)=>Enumerable.Range(0,16).Select(i=>BitConverter.SingleToInt32Bits(m[i])).ToArray();
            Matrix4x4 Frame(JArray nodes,out Matrix4x4 nativeRelative,out Matrix4x4 nativeWorld)
            {
                Need(nodes.Count>1&&nodes.Count<=64&&(string)nodes[0]["transformId"]=="1982829277","canonical source ancestry absent");
                var root=new GameObject("Owned Far source frame");SceneManager.MoveGameObjectToScene(root,_preview);_transient.Add(root);Transform at=root.transform;
                try
                {
                    for(int i=0;i<nodes.Count;i++)
                    {
                        var n=nodes[i];if(i>0){var child=new GameObject((string)n["name"]);child.transform.SetParent(at,false);at=child.transform;}
                        float[] Values(string field,int count){var a=(JArray)n[field];Need(a.Count==count,"frame arity");var f=a.Select(v=>float.Parse((string)v,NumberStyles.Float,CultureInfo.InvariantCulture)).ToArray();Need(f.All(v=>!float.IsNaN(v)&&!float.IsInfinity(v)),"nonfinite frame");return f;}
                        var p=Values("positionLexemes",3);var q=Values("rotationLexemes",4);var s=Values("scaleLexemes",3);
                        at.localPosition=new Vector3(p[0],p[1],p[2]);at.localRotation=new Quaternion(q[0],q[1],q[2],q[3]);at.localScale=new Vector3(s[0],s[1],s[2]);
                        Need(Enumerable.Range(0,3).All(k=>BitConverter.SingleToInt32Bits(at.localPosition[k])==BitConverter.SingleToInt32Bits(p[k])&&BitConverter.SingleToInt32Bits(at.localScale[k])==BitConverter.SingleToInt32Bits(s[k]))&&Enumerable.Range(0,4).All(k=>BitConverter.SingleToInt32Bits(at.localRotation[k])==BitConverter.SingleToInt32Bits(q[k])),"native frame setter changed scalar bits");
                    }
                    nativeWorld=at.localToWorldMatrix;nativeRelative=root.transform.worldToLocalMatrix*nativeWorld;
                    return RelativeMapFrame(at,root.transform);
                }
                finally{Object.DestroyImmediate(root);_transient.Remove(root);}
            }
            void NativeSource(Mesh mesh,JObject row)
            {
                var layout=row["layout"];Need(mesh.vertexBufferCount==1&&mesh.vertexCount==(int)row["sourceVertexCount"]&&mesh.GetVertexBufferStride(0)==(int)layout["stride"]&&mesh.subMeshCount==layout["submeshes"].Count()&&!EditorUtility.IsDirty(mesh),"native source layout differs");
                var attrs=mesh.GetVertexAttributes();Need(attrs.Length==layout["channels"].Count(),"source attributes missing");
                for(int i=0;i<attrs.Length;i++){var a=attrs[i];var e=layout["channels"][i];Need((int)a.attribute==(int)e["attribute"]&&a.stream==(int)e["stream"]&&(int)a.format==(int)e["format"]&&a.dimension==(int)e["dimension"]&&mesh.GetVertexAttributeOffset(a.attribute)==(int)e["offset"],"native source attribute differs");}
                using var data=MeshUtility.AcquireReadOnlyMeshData(mesh);Need(NativeHash(data[0].GetVertexData<byte>(0))==(string)row["sourceVertexSHA256"]&&NativeHash(data[0].GetIndexData<byte>())==(string)row["sourceIndexSHA256"],"native full source bytes differ");
                int width=mesh.indexFormat==IndexFormat.UInt16?2:4;Need(width==(int)layout["indexWidth"],"native source index width differs");
                for(int i=0;i<mesh.subMeshCount;i++){var a=mesh.GetSubMesh(i);var e=layout["submeshes"][i];Need(a.topology==MeshTopology.Triangles&&a.indexStart*width==(int)e["firstByte"]&&a.indexCount==(int)e["indexCount"]&&a.baseVertex==(int)e["baseVertex"],"native source index descriptor differs");}
            }
            static JObject TextureStorage(Texture source)
            {
                long rgba=0;int w=source.width,h=source.height,levels=source is Texture2D image?image.mipmapCount:1;
                for(int mip=0;mip<levels;mip++){rgba=checked(rgba+(long)w*h*4);w=Math.Max(1,w/2);h=Math.Max(1,h/2);}
                long? native=null;string issue=null;
                if(source is Texture2D texture)
                {
                    try
                    {
                        Need(texture.graphicsFormat!=UnityEngine.Experimental.Rendering.GraphicsFormat.None,"missing native texture graphics format");
                        long bytes=0;w=texture.width;h=texture.height;
                        for(int mip=0;mip<texture.mipmapCount;mip++)
                        {
                            long size=checked((long)UnityEngine.Experimental.Rendering.GraphicsFormatUtility.ComputeMipmapSize(w,h,texture.graphicsFormat));
                            Need(size>0,"unavailable native mip storage");bytes=checked(bytes+size);w=Math.Max(1,w/2);h=Math.Max(1,h/2);
                        }
                        native=bytes;
                    }
                    catch(Exception error)when(error is ArgumentException||error is NotSupportedException||error is InvalidOperationException)
                    {issue=error.GetType().Name+": "+error.Message;}
                }
                else issue="Non-Texture2D source: dimension/layers storage requires explicit qualification";
                return new JObject{["format"]=source is Texture2D t?t.format.ToString():null,["graphicsFormat"]=source.graphicsFormat.ToString(),
                    ["unsupportedCompressionRgbaFullMipStorageBytes"]=rgba,["nativeFormatFullMipStorageBytes"]=native.HasValue?new JValue(native.Value):JValue.CreateNull(),
                    ["conservativeFullMipStorageBytes"]=native.HasValue?new JValue(Math.Max(native.Value,rgba)):JValue.CreateNull(),
                    ["nativeFormatStorageKnown"]=native.HasValue,["reservationMayNeedMoreThanRgba32"]=!native.HasValue||native.Value>rgba,
                    ["storageIssue"]=issue,["actualGpuAllocationMeasured"]=false};
            }
            static byte[] OwnedFarTextureMeta(byte[] source,string sourceGuid,string newGuid,int maximum,int sourceDefaultFormat,int generatedDefaultFormat,out JObject proof)
            {
                string text=new UTF8Encoding(false,true).GetString(source);var lines=System.Text.RegularExpressions.Regex.Split(text,@"(?<=\n)");
                var output=(string[])lines.Clone();int guidCount=0,header=-1,topSize=0,readable=0,streaming=0,platformSizes=0,defaultTargets=0,defaultFormats=0,emptyPlatforms=0,changed=0;bool platforms=false,inDefault=false;var savedPlatforms=new JArray();
                for(int i=0;i<lines.Length;i++)
                {
                    string body=lines[i].TrimEnd('\r','\n'),ending=lines[i].Substring(body.Length),replacement=body;
                    if(body=="TextureImporter:"){Need(header<0,"duplicate TextureImporter metadata");header=i;}
                    if(body=="  platformSettings: []")emptyPlatforms++;
                    if(body.StartsWith("guid: ",StringComparison.Ordinal)){Need(body=="guid: "+sourceGuid,"source texture metadata GUID differs");guidCount++;replacement="guid: "+newGuid;}
                    if(System.Text.RegularExpressions.Regex.IsMatch(body,@"^  [A-Za-z_][A-Za-z0-9_]*:"))platforms=body.StartsWith("  platformSettings:",StringComparison.Ordinal);
                    if(platforms&&(body.StartsWith("    buildTarget: ",StringComparison.Ordinal)||body.StartsWith("  - buildTarget: ",StringComparison.Ordinal))){string savedPlatform=body.Substring(body.IndexOf("buildTarget: ",StringComparison.Ordinal)+"buildTarget: ".Length);Need(!string.IsNullOrEmpty(savedPlatform)&&!savedPlatforms.Values<string>().Contains(savedPlatform,StringComparer.Ordinal),"empty/duplicate saved texture platform");savedPlatforms.Add(savedPlatform);}
                    if(!platforms)inDefault=false;
                    if(platforms&&(body=="    buildTarget: DefaultTexturePlatform"||body=="  - buildTarget: DefaultTexturePlatform")){defaultTargets++;inDefault=true;}
                    else if(body.StartsWith("  - ",StringComparison.Ordinal))inDefault=false;
                    if(inDefault&&body.StartsWith("    textureFormat: ",StringComparison.Ordinal)){Need(int.TryParse(body.Substring("    textureFormat: ".Length),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int format)&&format==sourceDefaultFormat,"saved Default format differs from native source importer");defaultFormats++;replacement="    textureFormat: "+generatedDefaultFormat.ToString(CultureInfo.InvariantCulture);}
                    bool top=body.StartsWith("  maxTextureSize: ",StringComparison.Ordinal),platform=platforms&&body.StartsWith("    maxTextureSize: ",StringComparison.Ordinal);
                    if(top||platform){string prefix=top?"  maxTextureSize: ":"    maxTextureSize: ";Need(int.TryParse(body.Substring(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out int size)&&size>0,"invalid saved texture maximum");replacement=prefix+Math.Min(size,maximum).ToString(CultureInfo.InvariantCulture);if(top)topSize++;else platformSizes++;}
                    if(body.StartsWith("  isReadable: ",StringComparison.Ordinal)){Need(body=="  isReadable: 0"||body=="  isReadable: 1","invalid saved readable flag");readable++;replacement="  isReadable: 0";}
                    if(body.StartsWith("  streamingMipmaps: ",StringComparison.Ordinal)){Need(body=="  streamingMipmaps: 0"||body=="  streamingMipmaps: 1","invalid saved streaming flag");streaming++;replacement="  streamingMipmaps: 0";}
                    if(replacement!=body){changed++;output[i]=replacement+ending;}
                }
                bool implicitDefault=emptyPlatforms==1&&savedPlatforms.Count==0&&defaultTargets==0&&defaultFormats==0;
                Need(header>=0&&guidCount==1&&topSize==1&&readable<=1&&streaming<=1&&((defaultTargets==1&&defaultFormats==1&&emptyPlatforms==0)||implicitDefault)&&newGuid!=sourceGuid&&System.Text.RegularExpressions.Regex.IsMatch(newGuid,@"^[0-9a-f]{32}$"),"unsupported source texture metadata layout");
                string eol=lines[header].EndsWith("\r\n",StringComparison.Ordinal)?"\r\n":"\n";var result=new StringBuilder();
                for(int i=0;i<output.Length;i++){result.Append(output[i]);if(i==header){if(readable==0)result.Append("  isReadable: 0"+eol);if(streaming==0)result.Append("  streamingMipmaps: 0"+eol);}}
                proof=new JObject{["schema"]="roa.fullFarOwnedTextureMetaRewrite.v2",["sourceGuid"]=sourceGuid,["generatedGuid"]=newGuid,["changedExistingLines"]=changed,["insertedReadableDefault"]=readable==0,["insertedStreamingDefault"]=streaming==0,["platformMaximumFields"]=platformSizes,["savedPlatformTargets"]=savedPlatforms,["sourceDefaultFormat"]=sourceDefaultFormat,["generatedDefaultFormat"]=generatedDefaultFormat,["defaultFormatChanged"]=sourceDefaultFormat!=generatedDefaultFormat,["defaultFormatPolicy"]="Automatic only when source Default requests compression; Uncompressed and all nondefault platform fields preserved",["allOtherSourceMetaLinesPreserved"]=true,["sourceSerializedVersionChanged"]=false};
                proof["sourceDefaultPlatformImplicit"]=implicitDefault;
                return new UTF8Encoding(false).GetBytes(result.ToString());
            }
            JObject FarTexture(Texture source)
            {
                string path=AssetDatabase.GetAssetPath(source);var importer=string.IsNullOrEmpty(path)?null:AssetImporter.GetAtPath(path)as TextureImporter;
                bool persistent=AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source,out string guid,out long localId);string key=persistent?guid+":"+localId.ToString(CultureInfo.InvariantCulture):"builtin:"+source.GetType().FullName+":"+source.name;
                if(_textures.TryGetValue(key,out var prior))return prior;Need(!EditorUtility.IsDirty(source),"borrowed texture dirty");
                if(!(source is Texture2D)||importer==null||!path.StartsWith("Assets/",StringComparison.Ordinal)||!File.Exists(path))
                {
                    int levels=source is Texture2D image?image.mipmapCount:1;
                    if(File.Exists(path)){Pin(path,FileHash(path));if(File.Exists(path+".meta"))Pin(path+".meta",FileHash(path+".meta"));RegisterNativePaths(path);}
                    var fallback=new JObject{["source"]=key,["sourcePath"]=path,["path"]=path,["fullResolutionSourceReferenceRetained"]=true,["generatedImage"]=false,["width"]=source.width,["height"]=source.height,["mipCount"]=levels,["visualAccepted"]=false};foreach(var field in TextureStorage(source).Properties())fallback.Add(field.Name,field.Value.DeepClone());_textures.Add(key,fallback);return fallback;
                }
                Pin(path,FileHash(path));Pin(path+".meta",FileHash(path+".meta"));ImportPin(path);RegisterNativePaths(path);
                int limit=(int)_input["farTextureMaximumSize"];string copy=Root+"/FarTextures/t_"+_textures.Count.ToString("D4")+Path.GetExtension(path),generatedGuid=Guid.NewGuid().ToString("N");
                var sourceDefault=importer.GetDefaultPlatformTextureSettings();bool automaticDefault=sourceDefault.textureCompression!=TextureImporterCompression.Uncompressed;
                int generatedDefaultFormat=automaticDefault?(int)TextureImporterFormat.Automatic:(int)sourceDefault.format;
                byte[] sourceMeta=File.ReadAllBytes(path+".meta");Need(Digest(sourceMeta)==_pins[path+".meta"],"captured original texture metadata changed");byte[] generatedMeta=OwnedFarTextureMeta(sourceMeta,guid,generatedGuid,limit,(int)sourceDefault.format,generatedDefaultFormat,out var metaProof);
                // Write the complete owned image/meta pair before its FIRST import.
                // No global AssetPostprocessor type or source importer is changed.
                AssetDatabase.DisallowAutoRefresh();
                try{File.Copy(path,copy,false);using(var file=new FileStream(copy+".meta",FileMode.CreateNew,FileAccess.Write,FileShare.Read))file.Write(generatedMeta,0,generatedMeta.Length);Need(FileHash(copy)==_pins[path]&&Digest(File.ReadAllBytes(copy+".meta"))==Digest(generatedMeta),"generated image/meta capture changed");AssetDatabase.ImportAsset(copy,ImportAssetOptions.ForceSynchronousImport);}
                finally{AssetDatabase.AllowAutoRefresh();}
                RegisterNativePaths(copy);Need(FileHash(copy)==_pins[path]&&FileHash(path+".meta")==_pins[path+".meta"]&&AssetDatabase.AssetPathToGUID(copy)==generatedGuid,"source bytes/meta or generated identity changed");
                var target=(TextureImporter)AssetImporter.GetAtPath(copy);Need(target!=null,"generated texture importer missing");
                if(metaProof.Value<bool>("sourceDefaultPlatformImplicit"))
                {
                    // Legacy metas have no serialized Default block. Let Unity
                    // resolve their old fields, then configure only the owned copy
                    // from the source's effective native defaults. Never rewrite
                    // the original asset or guess a historical format enum mapping.
                    var nativeDefault=importer.GetDefaultPlatformTextureSettings();
                    nativeDefault.maxTextureSize=Math.Min(nativeDefault.maxTextureSize,limit);
                    nativeDefault.format=(TextureImporterFormat)generatedDefaultFormat;
                    target.SetPlatformTextureSettings(nativeDefault);
                    // Empty legacy lists can expose independent inherited defaults
                    // for each target. Preserve those native records explicitly,
                    // changing only the same cap/format used by the readback oracle.
                    foreach(string platform in new[]{"Standalone","WebGL","Android","iPhone"})
                    {
                        var inherited=importer.GetPlatformTextureSettings(platform);
                        Need(!inherited.overridden&&inherited.format==sourceDefault.format,
                            "empty legacy platform list has unexpected native override: "+platform);
                        inherited.maxTextureSize=Math.Min(inherited.maxTextureSize,limit);
                        inherited.format=(TextureImporterFormat)generatedDefaultFormat;
                        target.SetPlatformTextureSettings(inherited);
                    }
                    target.SaveAndReimport();
                    target=(TextureImporter)AssetImporter.GetAtPath(copy);
                    metaProof["ownedImplicitDefaultAppliedThroughNativeImporter"]=true;
                }
                Need(target!=null&&target.maxTextureSize<=limit&&target.maxTextureSize>0&&!target.isReadable&&!target.streamingMipmaps&&target.textureCompression==importer.textureCompression&&target.compressionQuality==importer.compressionQuality&&target.crunchedCompression==importer.crunchedCompression,"generated first-import settings differ");
                var originalSettings=new TextureImporterSettings();var generatedSettings=new TextureImporterSettings();importer.ReadTextureSettings(originalSettings);target.ReadTextureSettings(generatedSettings);originalSettings.readable=false;originalSettings.streamingMipmaps=false;
                // Both normalize the deprecated max-size compatibility fields only;
                // the native maximum/platform checks independently require the cap.
                originalSettings.maxTextureSize=limit;generatedSettings.maxTextureSize=limit;Need(TextureImporterSettings.Equal(originalSettings,generatedSettings),"generated importer changed other native texture settings");
                var expectedDefault=importer.GetDefaultPlatformTextureSettings();expectedDefault.maxTextureSize=Math.Min(expectedDefault.maxTextureSize,limit);expectedDefault.format=(TextureImporterFormat)generatedDefaultFormat;
                var actualDefault=target.GetDefaultPlatformTextureSettings();Need(JsonUtility.ToJson(actualDefault)==JsonUtility.ToJson(expectedDefault),"generated importer changed undeclared Default platform settings");
                var platformReadbacks=new JArray();
                foreach(string platform in new[]{"Standalone","WebGL","Android","iPhone"})
                {
                    bool explicitlySaved=((JArray)metaProof["savedPlatformTargets"]).Values<string>().Contains(platform,StringComparer.Ordinal);
                    var original=importer.GetPlatformTextureSettings(platform);var expected=importer.GetPlatformTextureSettings(platform);var actual=target.GetPlatformTextureSettings(platform);expected.maxTextureSize=Math.Min(expected.maxTextureSize,limit);
                    bool inheritedDefault=!explicitlySaved&&!original.overridden;if(inheritedDefault)expected.format=(TextureImporterFormat)generatedDefaultFormat;
                    string originalJson=JsonUtility.ToJson(original),expectedJson=JsonUtility.ToJson(expected),actualJson=JsonUtility.ToJson(actual);
                    var readback=new JObject{["source"]=key,["path"]=copy,["platform"]=platform,["explicitlySavedInSourceMeta"]=explicitlySaved,["inheritsDeclaredDefaultFormat"]=inheritedDefault,["sourceSettings"]=JObject.Parse(originalJson),["expectedSettings"]=JObject.Parse(expectedJson),["actualSettings"]=JObject.Parse(actualJson)};platformReadbacks.Add(readback);_texturePlatformReadbacks.Add(readback.DeepClone());
                    string detail=" platform="+platform+" explicitlySaved="+explicitlySaved+" source="+originalJson+" expected="+expectedJson+" actual="+actualJson;
                    Need(!inheritedDefault||original.format==sourceDefault.format,"absent nonoverridden source platform did not inherit source Default format;"+detail);
                    Need(actualJson==expectedJson,"generated importer changed native platform settings;"+detail);
                }
                var texture=AssetDatabase.LoadAssetAtPath<Texture2D>(copy);Need(texture!=null&&texture.width>0&&texture.height>0&&texture.width<=limit&&texture.height<=limit&&!texture.isReadable,"generated Far texture import failed");
                long rgba=0;int w=texture.width,h=texture.height;for(int mip=0;mip<texture.mipmapCount;mip++){rgba=checked(rgba+(long)w*h*4);w=Math.Max(1,w/2);h=Math.Max(1,h/2);}
                var row=new JObject{["source"]=key,["sourcePath"]=path,["sourceSHA256"]=_pins[path],["sourceMetaSHA256"]=_pins[path+".meta"],["path"]=copy,["sha256"]=FileHash(copy),["metaSHA256"]=FileHash(copy+".meta"),["sourceImageBytesCopiedExactly"]=true,["generatedMetaBeforeFirstImport"]=true,["generatedMetaRewrite"]=metaProof,["nativeImporterSettingsReadbackEqual"]=true,["sourceDefaultPlatformSettings"]=JObject.Parse(JsonUtility.ToJson(sourceDefault)),["generatedDefaultPlatformSettings"]=JObject.Parse(JsonUtility.ToJson(actualDefault)),["declaredDefaultFormatPolicyReadbackEqual"]=true,["nondefaultPlatformSettingsReadbackEqual"]=true,["platformSettingsReadbacks"]=platformReadbacks,["globalTexturePostprocessorUsed"]=false,["width"]=texture.width,["height"]=texture.height,["mipCount"]=texture.mipmapCount,["format"]=texture.format.ToString(),["graphicsFormat"]=texture.graphicsFormat.ToString(),["unsupportedCompressionRgbaFullMipStorageBytes"]=rgba,["textureReadWriteEnabled"]=texture.isReadable,["targetCompressionOrBrowserAccepted"]=false,["visualAccepted"]=false};
                foreach(var field in TextureStorage(texture).Properties())row[field.Name]=field.Value.DeepClone();_textures.Add(key,row);return row;
            }
            void PinMaterialCode(string path)
            {string physical=PhysicalPath(path);Pin(physical,FileHash(physical));}
            JArray MaterialVersions(string path)
            {
                var rows = new JArray();
                // NativeFormatImporter can expose a persistent embedded ImportLog
                // while GetImportLog returns null. Inspect both sources; identity
                // equality is an observation, not an ownership contract.
                var importerLog = AssetImporter.GetImportLog(path);
                void InspectLog(UnityEditor.AssetImporters.ImportLog log, string origin)
                {
                    var entries = log.logEntries;
                    int errors = entries == null ? 0 : entries.Count(entry => (entry.flags & UnityEditor.AssetImporters.ImportLogFlags.Error) != 0);
                    _materialImportArtifacts.Add(new JObject { ["path"] = path, ["type"] = log.GetType().FullName,
                        ["name"] = log.name, ["hideFlags"] = log.hideFlags.ToString(), ["origin"] = origin,
                        ["actualImporterLogIdentity"] = log == importerLog, ["entryCount"] = entries?.Length ?? 0,
                        ["errorCount"] = errors, ["entries"] = entries == null ? new JArray() : new JArray(entries.Select(entry => JObject.Parse(JsonUtility.ToJson(entry)))) });
                    Need(errors == 0, "material importer reported errors: " + path);
                }
                if (importerLog != null) InspectLog(importerLog, "AssetImporter.GetImportLog");
                foreach (var item in AssetDatabase.LoadAllAssetsAtPath(path).Where(item => item != null)
                    .OrderBy(item => item.GetType().FullName, StringComparer.Ordinal))
                {
                    if (item is Material) continue;
                    string type = item.GetType().FullName;
                    if (item is UnityEditor.AssetImporters.ImportLog importLog)
                    {
                        // Bind the embedded typed artifact to this material asset;
                        // never admit dirty, transient or foreign embedded logs.
                        Need(EditorUtility.IsPersistent(importLog) && !EditorUtility.IsDirty(importLog)
                            && AssetDatabase.GetAssetPath(importLog) == path
                            && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(importLog, out string logGuid, out long logId)
                            && logGuid == AssetDatabase.AssetPathToGUID(path) && logId != 0,
                            "embedded material ImportLog does not belong to the clean source asset");
                        InspectLog(importLog, "LoadAllAssetsAtPath:verified-embedded");
                        continue;
                    }
                    Need(type.EndsWith(".AssetVersion", StringComparison.Ordinal) && !EditorUtility.IsDirty(item),
                        "standalone material has an unsupported/dirty subasset: " + type);
                    using var serialized = new SerializedObject(item); var version = serialized.FindProperty("version");
                    Need(version != null && version.propertyType == SerializedPropertyType.Integer, "material version marker is malformed");
                    rows.Add(new JObject { ["type"] = type, ["version"] = version.intValue, ["serialized"] = EditorJsonUtility.ToJson(item) });
                }
                return rows;
            }
            Material CopyVersionedMaterial(Material source, string sourcePath, string path)
            {
                // Preserve saved importer-version subassets. Creating an unversioned
                // ShaderGraph .mat invokes URP InitializeLatest during CreateAsset;
                // the retained native crash shows its incompatible keyword space.
                PinMaterialCode("Packages/com.unity.render-pipelines.universal/Editor/AssetPostProcessors/MaterialPostprocessor.cs");
                PinMaterialCode("Packages/com.unity.render-pipelines.universal/Editor/AssetVersion.cs");
                Need(new FileInfo(sourcePath).Length <= 1024 * 1024, "standalone material is not a bounded material/version asset");
                Need(Path.GetFileNameWithoutExtension(path) == source.name, "copied material filename does not preserve its exact source name");
                JArray versions = MaterialVersions(sourcePath);
                if (source.shader.name == "Synty/Generic_Basic" || source.shader.name.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal))
                    Need(versions.Any(row => row.Value<string>("type") == "UnityEditor.Rendering.Universal.AssetVersion"
                        && row.Value<int>("version") == 10), "reviewed URP material must carry its saved current version10 marker");
                string original = EditorJsonUtility.ToJson(source), guid = AssetDatabase.AssetPathToGUID(sourcePath);
                string[] dependencies = AssetDatabase.GetDependencies(sourcePath, true).Where(item => item != sourcePath)
                    .Append(path).OrderBy(item => item, StringComparer.Ordinal).ToArray();
                Need(AssetDatabase.CopyAsset(sourcePath, path), "could not copy saved versioned material");
                var clone = AssetDatabase.LoadAssetAtPath<Material>(path);
                Need(clone != null && clone != source && AssetDatabase.IsMainAsset(clone)
                    && !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)) && AssetDatabase.AssetPathToGUID(path) != guid,
                    "copied material did not acquire an independent asset identity");
                // NativeFormatImporter assigns the filename to the main object.
                // An encoded storage name may differ from the authored label; no
                // other serialized property or importer version may change.
                var expectedCopy = FarMaterialCopyState(original, Path.GetFileNameWithoutExtension(path));
                Need(!EditorUtility.IsDirty(source) && EditorJsonUtility.ToJson(source) == original
                    && !EditorUtility.IsDirty(clone) && JToken.DeepEquals(JObject.Parse(EditorJsonUtility.ToJson(clone)), expectedCopy),
                    "saved material copy changed source or serialized render properties");
                Need(JToken.DeepEquals(MaterialVersions(path), versions), "copied importer-version subassets changed");
                Need(AssetDatabase.GetDependencies(path, true).OrderBy(item => item, StringComparer.Ordinal).SequenceEqual(dependencies),
                    "copied material dependency closure changed or retained the source container");
                _materialCopies.Add(new JObject { ["source"] = sourcePath, ["sourceSHA256"] = _pins[sourcePath], ["copy"] = path,
                    ["sourceGuid"] = guid, ["copyGuid"] = AssetDatabase.AssetPathToGUID(path), ["versions"] = versions,
                    ["serializedRenderPropertiesEqual"] = true, ["dependencyClosureEqual"] = true });
                return clone;
            }
            void RememberBorrowedMaterialGraph(Material material, string materialPath, string materialKey)
            {
                var shader = material.shader;
                if (shader == null || materialPath.StartsWith(TargetParent + "/", StringComparison.Ordinal)) return;
                string path = AssetDatabase.GetAssetPath(shader);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) || !path.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(TargetParent + "/", StringComparison.Ordinal)) return;
                Need(AssetDatabase.Contains(material) && EditorUtility.IsPersistent(material) && AssetKey(material) == materialKey
                    && AssetDatabase.GetDependencies(materialPath, true).Contains(path, StringComparer.Ordinal),
                    "source material did not own the witnessed shader dependency");
                if (_borrowedMaterialGraphs.TryGetValue(path, out var first))
                {
                    Need((string)first["shaderKey"] == AssetKey(shader) && (string)first["entityId"] == Id(shader),
                        "borrowed material shader changed native identity");
                    return;
                }
                Need(AssetDatabase.Contains(shader) && EditorUtility.IsPersistent(shader) && AssetDatabase.LoadAssetAtPath<Shader>(path) == shader
                    && AssetImporter.GetAtPath(path)?.GetType().FullName == "UnityEditor.ShaderGraph.ShaderGraphImporter",
                    "material shader lacks a persistent ShaderGraph importer identity");
                string key = AssetKey(shader);
                Need(key.StartsWith(AssetDatabase.AssetPathToGUID(path) + ":", StringComparison.Ordinal), "material shader GUID does not own the file");
                Pin(path, FileHash(path)); Pin(path + ".meta", FileHash(path + ".meta")); ImportPin(path);
                _borrowedMaterialGraphs.Add(path, new JObject
                {
                    ["path"] = path, ["shaderKey"] = key, ["shaderName"] = shader.name, ["entityId"] = Id(shader),
                    ["firstMaterialKey"] = materialKey, ["firstMaterialPath"] = materialPath, ["dirtyBeforeMaterialClone"] = EditorUtility.IsDirty(shader),
                    ["sourceSHA256Before"] = _pins[path], ["metaSHA256Before"] = _pins[path + ".meta"], ["importHashBefore"] = _imports[path]
                });
            }
            bool RetainBorrowedMaterialGraph(Shader shader, string path, bool dirtyAtReleaseStart)
            {
                if (!_borrowedMaterialGraphs.TryGetValue(path, out var first)) return false;
                Need(AssetKey(shader) == (string)first["shaderKey"] && Id(shader) == (string)first["entityId"]
                    && AssetDatabase.Contains(shader) && EditorUtility.IsPersistent(shader) && AssetDatabase.LoadAssetAtPath<Shader>(path) == shader
                    && AssetImporter.GetAtPath(path)?.GetType().FullName == "UnityEditor.ShaderGraph.ShaderGraphImporter",
                    "borrowed material shader identity changed before release");
                string source = FileHash(path), meta = FileHash(path + ".meta"), imported = AssetDatabase.GetAssetDependencyHash(path).ToString();
                VerifyImportPin(path, _imports[path], imported, "borrowed-shader-release");
                Need(source == _pins[path] && meta == _pins[path + ".meta"],
                    "borrowed material shader source, meta, or import changed before release");
                var row = (JObject)first.DeepClone();
                row["sourceSHA256AtRelease"] = source; row["metaSHA256AtRelease"] = meta; row["importHashAtRelease"] = imported;
                row["dirtyAtReleaseStart"] = dirtyAtReleaseStart; row["dirtyAtRelease"] = EditorUtility.IsDirty(shader);
                row["editorOwnsLifetime"] = true; row["residentBeforeCurrentContainer"] = false;
                _retainedMaterialGraphs[path] = row;
                return true;
            }
            JObject FarMaterial(JToken identity)
            {
                string key=(string)identity["guid"]+":"+(string)identity["localId"];if(_materials.TryGetValue(key,out var prior))return prior;
                var source=Resolve<Material>((string)identity["guid"],(string)identity["localId"]);string path=AssetDatabase.GetAssetPath(source);Pin(path,FileHash(path));Pin(path+".meta",FileHash(path+".meta"));ImportPin(path);RegisterNativePaths(path);
                RememberBorrowedMaterialGraph(source, path, key);
                string before=EditorJsonUtility.ToJson(source);Need(!EditorUtility.IsDirty(source),"source material dirty before clone");
                string authoredName=source.name,name=FarMaterialStorageName(authoredName,key);
                string folder=Root+"/FarMaterials/m_"+_materials.Count.ToString("D4");Folder(folder);string output=folder+"/"+name+".mat";
                bool versioned=AssetDatabase.IsMainAsset(source)&&path.EndsWith(".mat",StringComparison.OrdinalIgnoreCase);
                // Reuse the existing authoring path: preserve typed importer-version
                // subassets instead of CreateAsset(unversioned ShaderGraph material).
                Material clone=versioned?CopyVersionedMaterial(source,path,output):new Material(source){name=name};
                if(!versioned)_transient.Add(clone);
                var expected=Object.Instantiate(clone);expected.name=clone.name;_transient.Add(expected);
                string oracleSource=EditorJsonUtility.ToJson(clone),oracleCopy=EditorJsonUtility.ToJson(expected);
                if(oracleCopy!=oracleSource){Fresh(ReportRoot+"/material-oracle-drift-"+_materials.Count.ToString("D4")+".json",new JObject{["schema"]="roa.fullFarMaterialOracleDrift.v1",["source"]=key,["path"]=output,["persistentCopy"]=oracleSource,["transientOracle"]=oracleCopy,["exactSerializedEqualityRequired"]=true});Need(false,"remap oracle clone changed serialized properties; preserved before/after JSON");}
                var textures=new JArray();string[] slots=clone.GetTexturePropertyNames();
                foreach(string slot in slots){var texture=clone.GetTexture(slot);Need(expected.GetTexture(slot)==texture&&expected.GetTextureScale(slot)==clone.GetTextureScale(slot)&&expected.GetTextureOffset(slot)==clone.GetTextureOffset(slot),"remap oracle source slot differs");if(texture==null)continue;var derived=FarTexture(texture);if(derived.Value<bool?>("fullResolutionSourceReferenceRetained")!=true){var replacement=AssetDatabase.LoadAssetAtPath<Texture2D>((string)derived["path"]);Need(replacement!=null,"Far texture replacement missing");clone.SetTexture(slot,replacement);expected.SetTexture(slot,replacement);}textures.Add(new JObject{["slot"]=slot,["texture"]=derived["source"].DeepClone(),["scale"]=JArray.FromObject(new[]{clone.GetTextureScale(slot).x,clone.GetTextureScale(slot).y}),["offset"]=JArray.FromObject(new[]{clone.GetTextureOffset(slot).x,clone.GetTextureOffset(slot).y})});}
                Need(clone.GetTexturePropertyNames().SequenceEqual(slots)&&EditorJsonUtility.ToJson(clone)==EditorJsonUtility.ToJson(expected),"Far remap changed nontexture properties, keywords, ST or slot set");
                string expectedState=EditorJsonUtility.ToJson(expected);Object.DestroyImmediate(expected);_transient.Remove(expected);
                string after=EditorJsonUtility.ToJson(source);Need(!EditorUtility.IsDirty(source),"borrowed material dirty after clone");var additions=Job.CheckFarMaterialInitialization(source,before,after);_materialInitialization.Add(new JObject{["source"]=key,["before"]=before,["after"]=after,["verifiedLazyDefaultAdditions"]=additions});_materialStates[source]=after;
                if(!versioned){AssetDatabase.CreateAsset(clone,output);_transient.Remove(clone);}AssetDatabase.SaveAssetIfDirty(clone);RegisterNativePaths(output);
                Need(!EditorUtility.IsDirty(clone)&&EditorJsonUtility.ToJson(clone)==expectedState,"saved Far material changed remapped serialized properties");
                if(versioned)Need(JToken.DeepEquals(MaterialVersions(output),_materialCopies.Last["versions"]),"remapped material changed typed importer versions");
                var row=new JObject{["source"]=key,["authoredName"]=authoredName,["derivedStorageName"]=name,["storageNameEncoded"]=name!=authoredName,["path"]=output,["sha256"]=FileHash(output),["metaSHA256"]=FileHash(output+".meta"),["textures"]=textures,["shader"]=clone.shader.name,["enableInstancing"]=clone.enableInstancing,["versionedStandaloneCopy"]=versioned,["serializedRemappedPropertiesEqual"]=true,["authoredSourceMaterialChanged"]=false,["farAppearanceAccepted"]=false};_materials.Add(key,row);return row;
            }
            static long Raw(Mesh mesh){using var data=MeshUtility.AcquireReadOnlyMeshData(mesh);long b=data[0].GetIndexData<byte>().Length;for(int i=0;i<mesh.vertexBufferCount;i++)b+=data[0].GetVertexData<byte>(i).Length;return b;}
            static JObject MeshWitness(Mesh mesh,string fingerprint)
            {
                using var data=MeshUtility.AcquireReadOnlyMeshData(mesh);var buffers=new JArray();
                for(int stream=0;stream<mesh.vertexBufferCount;stream++)buffers.Add(new JObject{["stream"]=stream,["stride"]=mesh.GetVertexBufferStride(stream),["bytes"]=data[0].GetVertexData<byte>(stream).Length,["sha256"]=NativeHash(data[0].GetVertexData<byte>(stream))});
                var bounds=mesh.bounds;var parts=new JArray();
                for(int sub=0;sub<mesh.subMeshCount;sub++){var d=mesh.GetSubMesh(sub);parts.Add(new JObject{["indexStart"]=d.indexStart,["indexCount"]=d.indexCount,["baseVertex"]=d.baseVertex,["firstVertex"]=d.firstVertex,["vertexCount"]=d.vertexCount,["topology"]=(int)d.topology});}
                return new JObject{["name"]=mesh.name,["fingerprint"]=fingerprint,["vertexCount"]=mesh.vertexCount,["indexFormat"]=mesh.indexFormat.ToString(),["vertexBuffers"]=buffers,
                    ["indexBytes"]=data[0].GetIndexData<byte>().Length,["indexSHA256"]=NativeHash(data[0].GetIndexData<byte>()),["attributes"]=JArray.FromObject(mesh.GetVertexAttributes().Select(a=>new{attribute=(int)a.attribute,format=(int)a.format,a.dimension,a.stream,offset=mesh.GetVertexAttributeOffset(a.attribute)})),
                    ["boundsBits"]=JArray.FromObject(new[]{bounds.center.x,bounds.center.y,bounds.center.z,bounds.extents.x,bounds.extents.y,bounds.extents.z}.Select(BitConverter.SingleToInt32Bits)),["submeshes"]=parts,["dirty"]=EditorUtility.IsDirty(mesh)};
            }
            // Offline outward interval arithmetic. Ambiguous UV inverses never
            // authorise a lower-resolution material. No per-frame implementation.
            readonly struct Interval
            {
                public readonly double Lo,Hi;
                public Interval(double lo,double hi){Lo=lo;Hi=hi;}
                public static Interval Exact(double value)=>new Interval(value,value);
                static double Down(double value){if(double.IsNaN(value)||double.IsInfinity(value))return double.NegativeInfinity;if(value==0)return-double.Epsilon;long bits=BitConverter.DoubleToInt64Bits(value);return BitConverter.Int64BitsToDouble(bits+(value<0?1:-1));}
                static double Up(double value){if(double.IsNaN(value)||double.IsInfinity(value))return double.PositiveInfinity;if(value==0)return double.Epsilon;long bits=BitConverter.DoubleToInt64Bits(value);return BitConverter.Int64BitsToDouble(bits+(value<0?-1:1));}
                public static Interval operator+(Interval a,Interval b)=>new Interval(Down(a.Lo+b.Lo),Up(a.Hi+b.Hi));
                public static Interval operator-(Interval a,Interval b)=>new Interval(Down(a.Lo-b.Hi),Up(a.Hi-b.Lo));
                public static Interval operator*(Interval a,Interval b){double p=a.Lo*b.Lo,q=a.Lo*b.Hi,r=a.Hi*b.Lo,s=a.Hi*b.Hi;return new Interval(Down(Math.Min(Math.Min(p,q),Math.Min(r,s))),Up(Math.Max(Math.Max(p,q),Math.Max(r,s))));}
                public static Interval operator/(Interval a,Interval b){if(b.Lo<=0&&b.Hi>=0)return new Interval(double.NegativeInfinity,double.PositiveInfinity);return a*new Interval(Down(1/b.Hi),Up(1/b.Lo));}
                public double AbsUpper=>Math.Max(Math.Abs(Lo),Math.Abs(Hi));
                public static double PositiveUpper(double value)=>Up(value);
            }
            readonly struct IntervalVector
            {
                public readonly Interval X,Y,Z;
                public IntervalVector(Interval x,Interval y,Interval z){X=x;Y=y;Z=z;}
                public static IntervalVector Exact(Vector3 p)=>new IntervalVector(Interval.Exact(p.x),Interval.Exact(p.y),Interval.Exact(p.z));
                public static IntervalVector operator-(IntervalVector a,IntervalVector b)=>new IntervalVector(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
                public static IntervalVector operator*(IntervalVector a,Interval b)=>new IntervalVector(a.X*b,a.Y*b,a.Z*b);
                public static IntervalVector operator/(IntervalVector a,Interval b)=>new IntervalVector(a.X/b,a.Y/b,a.Z/b);
                public IntervalVector TransformVector(Matrix4x4 f)=>new IntervalVector(X*Interval.Exact(f.m00)+Y*Interval.Exact(f.m01)+Z*Interval.Exact(f.m02),X*Interval.Exact(f.m10)+Y*Interval.Exact(f.m11)+Z*Interval.Exact(f.m12),X*Interval.Exact(f.m20)+Y*Interval.Exact(f.m21)+Z*Interval.Exact(f.m22));
                public double LengthUpper{get{var a=Interval.Exact(X.AbsUpper);var b=Interval.Exact(Y.AbsUpper);var c=Interval.Exact(Z.AbsUpper);return Interval.PositiveUpper(Math.Sqrt((a*a+b*b+c*c).Hi));}}
            }
            JObject TexelDensity(Mesh mesh,Matrix4x4 frame,JArray bindings)
            {
                var evidence=new JObject{["actualProjectionGateRequiredBeforeUse"]=true,["maximumFarTexelSpanPixels"]=_input["maximumFarTexelSpanPixels"].DeepClone(),["enterThresholdMultiplier"]=0.8,["exitThresholdMultiplier"]=1.0,["nearFullDetailMustBeReadyBeforeSwap"]=true,["actualProjectionOrPixelQualification"]=false,["farMaterialMayBeUsedAtAllZooms"]=false};
                if(mesh.subMeshCount!=bindings.Count||!mesh.HasVertexAttribute(VertexAttribute.TexCoord0)||mesh.GetVertexAttributeFormat(VertexAttribute.TexCoord0)!=VertexAttributeFormat.Float32||mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0)!=2)
                {evidence["boundedUv0MetricAvailable"]=false;evidence["reason"]="unsupported material/submesh or UV0 domain; original texture state required";return evidence;}
                // Texture UV graph admission is deliberately separate from geometry.
                // These metrics are useful inputs; a shader-specific review and real
                // captures must qualify them before the runtime can select Far images.
                using var data=MeshUtility.AcquireReadOnlyMeshData(mesh);using var positions=new NativeArray<Vector3>(mesh.vertexCount,Allocator.Temp);using var uv=new NativeArray<Vector2>(mesh.vertexCount,Allocator.Temp);data[0].GetVertices(positions);data[0].GetUVs(0,uv);
                var perMaterial=new JArray();bool complete=true;
                for(int sub=0;sub<mesh.subMeshCount;sub++)
                {
                    var binding=bindings[sub];string shader=(string)binding["shader"];bool uvCandidate=shader=="Synty/Generic_Basic"||shader=="Universal Render Pipeline/Lit"||shader=="Universal Render Pipeline/Simple Lit"||shader=="Universal Render Pipeline/Unlit";
                    if(!uvCandidate){complete=false;perMaterial.Add(new JObject{["material"]=binding["source"].DeepClone(),["bounded"]=false,["reason"]="world-space/custom shader needs its own sampler-domain contract; retain original texture state"});continue;}
                    double du=0,dv=0;bool bounded=true;var sm=mesh.GetSubMesh(sub);
                    int Index(int at)=>checked((int)(mesh.indexFormat==IndexFormat.UInt16?data[0].GetIndexData<ushort>()[sm.indexStart+at]:data[0].GetIndexData<uint>()[sm.indexStart+at])+sm.baseVertex);
                    for(int at=0;at<sm.indexCount;at+=3)
                    {
                        int ia=Index(at),ib=Index(at+1),ic=Index(at+2);var a=IntervalVector.Exact(positions[ia]);var e1=IntervalVector.Exact(positions[ib])-a;var e2=IntervalVector.Exact(positions[ic])-a;
                        var u1=Interval.Exact(uv[ib].x)-Interval.Exact(uv[ia].x);var v1=Interval.Exact(uv[ib].y)-Interval.Exact(uv[ia].y);var u2=Interval.Exact(uv[ic].x)-Interval.Exact(uv[ia].x);var v2=Interval.Exact(uv[ic].y)-Interval.Exact(uv[ia].y);var determinant=u1*v2-u2*v1;
                        var pu=((e1*v2-e2*v1)/determinant).TransformVector(frame);var pv=((e2*u1-e1*u2)/determinant).TransformVector(frame);double lu=pu.LengthUpper,lv=pv.LengthUpper;
                        if(double.IsNaN(lu)||double.IsInfinity(lu)||double.IsNaN(lv)||double.IsInfinity(lv)){bounded=false;break;}du=Math.Max(du,lu);dv=Math.Max(dv,lv);
                    }
                    var slots=new JArray();foreach(var slot in(JArray)binding["textures"])
                    {
                        var texture=_textures[(string)slot["texture"]];double sx=Math.Abs((double)slot["scale"][0]),sy=Math.Abs((double)slot["scale"][1]);double span=double.PositiveInfinity;
                        if(bounded&&sx>0&&sy>0)span=(Interval.Exact(du)/Interval.Exact(sx)/Interval.Exact((int)texture["width"])+Interval.Exact(dv)/Interval.Exact(sy)/Interval.Exact((int)texture["height"])).Hi;
                        bool valid=bounded&&!double.IsInfinity(span)&&!double.IsNaN(span);complete&=valid;
                        double h=(int)_input["maximumViewportHeightPixels"],aspect=(double)_input["maximumViewportAspect"],fov=(double)_input["verticalFieldOfViewDegrees"],pixels=(double)_input["maximumFarTexelSpanPixels"];
                        double tangent=Math.Tan(fov*Math.PI/360),factor=h/(2*tangent)*(1+tangent*Math.Max(1,aspect));
                        slots.Add(new JObject{["slot"]=slot["slot"].DeepClone(),["bounded"]=valid,["maximumMapTexelSpanUpper"]=valid?(JToken)span:JValue.CreateNull(),["minimumPerspectiveDepthMapUnits"]=valid?(JToken)Interval.PositiveUpper(span+factor*span/pixels):JValue.CreateNull(),["minimumOrthographicHeightMapUnits"]=valid?(JToken)Interval.PositiveUpper(span*h/pixels):JValue.CreateNull(),["shaderSamplerContractQualified"]=false,["actualPixelAcceptance"]=false});
                    }
                    complete&=bounded;perMaterial.Add(new JObject{["material"]=binding["source"].DeepClone(),["bounded"]=bounded,["slots"]=slots});
                }
                evidence["boundedUv0MetricAvailable"]=complete;evidence["materials"]=perMaterial;evidence["requirement"]="Check actual per-part camera-depth/orthographic projection, viewport and declared sampler domain; unknown or crossing density threshold keeps original material. A/A and paired critic admission remain mandatory.";return evidence;
            }
            JObject ReadEvidence(string path,string sha)
                =>Read(new JObject{["path"]=path,["sha256"]=sha,["bytes"]=new FileInfo(path).Length});
            static bool SameProtectedGroundFrame(JToken a,JToken b)
            {
                var left=a as JArray;var right=b as JArray;if(left==null||right==null||left.Count!=right.Count||left.Count==0||left.Count>64)return false;
                // Two already-pinned readers name their document witness differently.
                // Keep every ordered native reconstruction input exact; the current
                // native matrix is checked again before copying any candidate bytes.
                foreach(string field in new[]{"transformId","parentId","name","positionLexemes","rotationLexemes","scaleLexemes"})
                    for(int i=0;i<left.Count;i++)if(left[i][field]==null||!JToken.DeepEquals(left[i][field],right[i][field]))return false;
                return true;
            }
            void ReadProtectedGround(Dictionary<string,JObject> sources,Dictionary<string,JObject> placements)
            {
                var batches=_input["protectedGroundNativeReports"] as JArray;if(batches==null)return;
                Need(batches.Count<=32,"bounded native ground evidence list required");
                var statuses=new Dictionary<string,string>(StringComparer.Ordinal){
                    ["roa.ordinaryGroundRoadCorridorNativeImport.v1"]="PASS_175_ORDINARY_ROAD_CORRIDOR_NATIVE_BYTES_FACES_AND_BORDER_REPLAY_ONLY",
                    ["roa.contactGroundPilotNativeImport.v1"]="PASS_SINGLE_CONTACT_NATIVE_BYTES_19_FRAMES_FACES_AND_BORDER_REPLAY_ONLY",
                    ["roa.z03BuildingGroundPilotNativeImport.v1"]="PASS_Z03_BUILDING_CONTACT_NATIVE_BYTES_2_FRAMES_FACES_AND_BORDER_REPLAY_ONLY",
                    ["roa.firstFourPropContactGroundNativeImport.v1"]="PASS_FIRST4_PROP_CONTACT_NATIVE_BYTES_11_FRAMES_FACES_AND_BORDER_REPLAY_ONLY"};
                foreach(JObject batch in batches)
                {
                    var report=Read(batch["report"]);var terminal=Read(batch["terminal"]);string schema=(string)report["schema"];
                    Need(statuses.TryGetValue(schema,out var status)&&(string)report["status"]==status&&(bool?)report["cleanupVerified"]==true
                        &&(bool?)report["sourceInputsUnchanged"]==true&&report["error"].Type==JTokenType.Null
                        &&report["outputs"].Count()==(int)report["expectedSources"]&&(int)report["sourcesCompleted"]==(int)report["expectedSources"],"native ground batch is not complete/clean");
                    Need((int?)terminal["exitCode"]==0&&terminal["interruption"].Type==JTokenType.Null
                        &&((JArray)terminal["reports"]).Any(p=>(string)p["sha256"]==(string)batch["report"]["sha256"]
                            &&Path.GetFullPath((string)p["path"])==Path.GetFullPath((string)batch["report"]["path"])),"native ground terminal/report do not match");
                    if((string)terminal["status"]!="PASS")
                    {
                        Need(schema=="roa.ordinaryGroundRoadCorridorNativeImport.v1"&&(string)terminal["status"]=="FAIL"&&batch["postcheck"] is JObject,"only explicit historical175 postcheck can supplement a preserved FAIL");
                        var proof=Read(batch["postcheck"]);
                        Need((string)proof["schema"]=="roa.ordinary175NativePostcheckReconciliation.v1"&&(string)proof["status"]=="PASS_CORRECTED_POSTCHECK_EXISTING_NATIVE_EXECUTION"
                            &&(bool?)proof["nativeExecutedAgain"]==false&&(bool?)proof["completeCorrectedNativeValidationPassed"]==true
                            &&(bool?)proof["allOriginalProcessSourceSettingsAndResourceGatesPassed"]==true
                            &&(string)proof["nativeReport"]["sha256"]==(string)batch["report"]["sha256"]
                            &&(string)proof["originalTerminal"]["sha256"]==(string)batch["terminal"]["sha256"]&&(bool?)proof["originalTerminal"]["failurePreserved"]==true,"historical175 postcheck authority differs");
                    }
                    var contract=ReadEvidence((string)report["nativeRoadContractPath"],(string)report["nativeRoadContractSHA256"]);
                    Need((string)contract["original2407SourceAuthority"]["sha256"]==(string)_input["sourceAuthority"]["sha256"]
                        &&(string)contract["original2407RendererCoverage"]["sha256"]==(string)_input["rendererCoverage"]["sha256"]
                        &&(string)contract["sourceScene"]["sha256"]==(string)_input["sceneAuthority"]["sha256"],"native ground has a different canonical source/scene authority");
                    var outputs=((JArray)report["outputs"]).OfType<JObject>().ToDictionary(r=>(string)r["key"],StringComparer.Ordinal);
                    foreach(string key in ((JArray)batch["keys"]).Values<string>())
                    {
                        Need(sources.ContainsKey(key)&&placements.ContainsKey(key)&&outputs.ContainsKey(key)
                            &&!_protectedGround.ContainsKey(key),"unknown/repeated protected ground key");
                        var original=sources[key];var placement=placements[key];var output=outputs[key];
                        Need((bool)placement["requiresProtectedContactGeometry"],"native ground key is not contact-sensitive");
                        var saved=output["sourcePlacement"];var frame=output["frameProof"];var proof=output["roadCorridorNativeProof"];
                        Need((string)output["sourcePath"]==(string)original["sourcePath"]&&(string)output["sourceGuid"]==(string)original["sourceGuid"]
                            &&(string)output["sourceLocalId"]==(string)original["sourceLocalId"]&&(string)output["sourceSHA256"]==(string)original["sourceSHA256"]
                            &&(string)output["sourceMetaSHA256"]==(string)original["sourceMetaSHA256"]&&(string)saved["rendererId"]==(string)placement["rendererId"]
                            &&(string)saved["rendererSavedDocumentSHA256"]==(string)placement["rendererSavedDocumentSHA256"]
                            &&(string)saved["rendererSavedDocument"]==(string)placement["rendererSavedDocument"]
                            &&SameProtectedGroundFrame(saved["nativeFrameInput"],placement["nativeFrameInput"])&&JToken.DeepEquals(saved["materials"],placement["materials"]),"native ground identity/frame/material authority differs");
                        Need((bool?)output["nativeFullSourceHashMatched"]==true&&(bool?)output["nativeOpaqueRecordsAndCandidateIndicesExactBeforeAfterSave"]==true
                            &&(bool?)output["savedAssetReloadedAndNativeByteExact"]==true&&(bool?)frame["nativeBoundsEqualAfterReplacement"]==true
                            &&(bool?)frame["nativeReconstructedSavedLocalTRSBitsExact"]==true&&(bool?)proof["allNativeRoadRawHashesAndDescriptorsExact"]==true
                            &&(bool?)proof["allNativeRoadGroundWorldMatrixBitsEqual"]==true&&(bool?)proof["offlineSATNativeBuffersAndCommonFrameBound"]==true
                            &&(bool?)proof["retainedFaces"]["orderedCornersAndMultiplicityExact"]==true
                            &&(bool?)proof["retainedFaces"]["opaqueVertexRecordsVerifiedSeparately"]==true
                            &&((JArray)output["patchBorders"]).All(p=>(int)p["missingComponents"]==0&&(int)p["missingProtectedEdges"]==0),"native protected faces/borders/save-reload proof incomplete");
                        _protectedGround.Add(key,new JObject{["output"]=output.DeepClone(),["report"]=batch["report"].DeepClone(),["terminal"]=batch["terminal"].DeepClone(),["postcheck"]=batch["postcheck"]?.DeepClone()});
                    }
                }
            }
            Mesh ProtectedGround(Mesh source,JObject row,Matrix4x4 nativeRelative,Matrix4x4 nativeWorld,JObject evidence,out JObject certificate)
            {
                var output=(JObject)evidence["output"];string path=(string)output["candidatePath"],key=(string)row["key"];
                Need(path.StartsWith("Assets/Art/Kromka/PreparedGround196Trials/",StringComparison.Ordinal)&&path.EndsWith("/"+key+".asset",StringComparison.Ordinal),"native ground candidate path is foreign");
                Pin(path,(string)output["candidateSHA256"]);Pin(path+".meta",(string)output["candidateMetaSHA256"]);ImportPin(path);RegisterNativePaths(path);
                Need(AssetDatabase.GetAssetDependencyHash(path).ToString()==(string)output["candidateImportHash"],"native ground observed import differs");
                var candidate=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                Need(candidate!=null&&!EditorUtility.IsDirty(candidate)&&candidate.subMeshCount==1&&source.subMeshCount==1
                    &&candidate.vertexBufferCount==1&&source.vertexBufferCount==1&&candidate.vertexCount==(int)output["vertices"]
                    &&candidate.indexFormat==IndexFormat.UInt16&&candidate.GetVertexBufferStride(0)==source.GetVertexBufferStride(0)
                    &&candidate.GetVertexAttributes().SequenceEqual(source.GetVertexAttributes())&&Raw(candidate)==(long)output["rawBytes"],"native protected ground layout/raw bytes differ");
                Need(JToken.DeepEquals(JArray.FromObject(MatrixBits(nativeRelative)),output["frameProof"]["localToMapColumnMajorBits"])
                    &&JToken.DeepEquals(JArray.FromObject(MatrixBits(nativeWorld)),output["frameProof"]["worldMatrixColumnMajorBits"]),"protected ground actual native frame differs");
                int[] BoundsBits(Bounds b)=>new[]{b.center.x,b.center.y,b.center.z,b.extents.x,b.extents.y,b.extents.z}.Select(BitConverter.SingleToInt32Bits).ToArray();
                Need(BoundsBits(source.bounds).SequenceEqual(BoundsBits(candidate.bounds))
                    &&JToken.DeepEquals(JArray.FromObject(BoundsBits(candidate.bounds)),new JArray(((JArray)output["wholeBoundsBits"]["centerBits"]).Concat((JArray)output["wholeBoundsBits"]["extentBits"]))),"protected ground source bounds differ");
                string mapPath=(string)output["sourceVertexMapPath"];Pin(mapPath,(string)output["sourceVertexMapSHA256"]);byte[] map=File.ReadAllBytes(mapPath);
                Need(Digest(map)==(string)output["sourceVertexMapSHA256"]&&map.LongLength==(long)candidate.vertexCount*4&&BitConverter.IsLittleEndian,"native source-vertex map differs");
                using(var originalData=MeshUtility.AcquireReadOnlyMeshData(source))using(var candidateData=MeshUtility.AcquireReadOnlyMeshData(candidate))
                {
                    var originalBytes=originalData[0].GetVertexData<byte>(0);var candidateBytes=candidateData[0].GetVertexData<byte>(0);int stride=source.GetVertexBufferStride(0);
                    Need(candidateBytes.Length==(long)candidate.vertexCount*stride,"native candidate vertex byte count differs");
                    for(int vertex=0;vertex<candidate.vertexCount;vertex++)
                    {
                        uint original=BitConverter.ToUInt32(map,vertex*4);Need(original<source.vertexCount,"native source vertex map escapes original");
                        for(int b=0;b<stride;b++)Need(candidateBytes[vertex*stride+b]==originalBytes[checked((int)original*stride+b)],"native protected ground opaque P/N/UV record differs");
                    }
                    var indices=candidateData[0].GetIndexData<ushort>();var descriptor=candidate.GetSubMesh(0);
                    Need(indices.Length==(int)output["triangles"]*3&&descriptor.topology==MeshTopology.Triangles&&descriptor.indexStart==0&&descriptor.indexCount==indices.Length
                        &&descriptor.baseVertex==0&&descriptor.firstVertex==0&&descriptor.vertexCount==candidate.vertexCount,"native protected ground selected index descriptor differs");
                    for(int i=0;i<indices.Length;i++)Need(indices[i]<candidate.vertexCount,"native ground index escapes records");
                }
                certificate=new JObject{["policy"]="existing-native-protected-ground-trial",["geometricApproximationUsed"]=true,
                    ["report"]=evidence["report"].DeepClone(),["terminal"]=evidence["terminal"].DeepClone(),["postcheck"]=evidence["postcheck"]?.DeepClone(),
                    ["candidateAssetSHA256"]=output["candidateSHA256"].DeepClone(),["sourceVertexMapSHA256"]=output["sourceVertexMapSHA256"].DeepClone(),
                    ["nativeOpaqueRecordsReplayedAgainstOriginal"]=true,["nativeFrameAndOriginalBoundsExact"]=true,["nativeFacesAndBordersAuthority"]=output["roadCorridorNativeProof"].DeepClone(),
                    ["continuousDistanceOrFacingCertifiedHere"]=false,["maximumMapDeviationCertified"]=false,["allStaticPropContactsQualified"]=false,
                    ["screenErrorSilhouetteOrPixelsAccepted"]=false,["trialOnly"]=true};
                return Object.Instantiate(candidate);
            }
            void Derive(JObject row,JObject placement)
            {
                string key=(string)row["key"],path=(string)row["sourcePath"];Pin(path,(string)row["sourceSHA256"]);Pin(path+".meta",(string)row["sourceMetaSHA256"]);ImportPin(path);RegisterNativePaths(path);
                var source=Resolve<Mesh>((string)row["sourceGuid"],(string)row["sourceLocalId"]);NativeSource(source,row);string sourceFingerprint=RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source);var frame=Frame((JArray)placement["nativeFrameInput"],out var nativeRelative,out var nativeWorld);
                bool contactSensitive=!source.name.StartsWith("SectorArchitecture_",StringComparison.Ordinal)||source.name.IndexOf("Bridge",StringComparison.OrdinalIgnoreCase)>=0;Need(contactSensitive==(bool)placement["requiresProtectedContactGeometry"],"contact-sensitive classification differs");
                RoaWorldMapFarArchitectureBaker.Result result=null;Mesh mesh=null;JObject certificate=null;
                try
                {
                    if(contactSensitive)
                    {
                        // Roads, terrain/bridge/cut/COW contact surfaces must not be
                        // blindly decimated by an architecture-only certificate.
                        // The first generic pass keeps their full source; an explicit
                        // accepted protected-contact derivative is the next input.
                        if(_protectedGround.TryGetValue(key,out var nativeGround))mesh=ProtectedGround(source,row,nativeRelative,nativeWorld,nativeGround,out certificate);
                        else{mesh=Object.Instantiate(source);certificate=new JObject{["policy"]="exact-contact-sensitive-source-fallback",["geometricApproximationUsed"]=false,["protectedCandidateSubstitutionPending"]=true};}
                        _transient.Add(mesh);
                    }
                    else
                    {
                        result=RoaWorldMapFarArchitectureBaker.Bake(source,frame,new RoaWorldMapFarArchitectureBaker.Options{MaximumMapDeviation=(float)_input["maximumMapDeviation"],MinimumFacingCosine=(float)_input["minimumFacingCosine"],MaximumRepairPasses=12,MaximumOutputRawBytes=(long)_input["maximumOutputRawBytesPerSource"],VisualTrialNormalUv0Deviation=(bool)_input["allowFarNormalUvRemapping"],VisualTrialMergeNearbyComponents=(bool)_input["allowFarComponentRemapping"]});
                        mesh=result.Mesh;_transient.Add(mesh);certificate=JObject.Parse(JsonUtility.ToJson(result.Certificate));Need(result.Certificate.SourceUnchanged&&result.Certificate.BidirectionalContinuousDistanceCertified,"Far geometric certificate failed");
                    }
                    Need(mesh!=null&&mesh.subMeshCount==source.subMeshCount,"candidate submesh set changed");
                    // CreateAsset assigns the filename to the generated asset name. Name it
                    // before the strict fingerprint; no authored source object is renamed.
                    mesh.name=key;long bytes=Raw(mesh);string geometry=RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
                    var beforeSave=MeshWitness(mesh,geometry);string output=Root+"/FarMeshes/"+key+".asset";
                    AssetDatabase.CreateAsset(mesh,output);if(result!=null)result.Mesh=null;_transient.Remove(mesh);RegisterNativePaths(output);AssetDatabase.SaveAssetIfDirty(mesh);
                    var materialBindings=new JArray();foreach(var material in(JArray)placement["materials"])materialBindings.Add(FarMaterial(material).DeepClone());
                    var density=TexelDensity(mesh,frame,materialBindings);
                    NativeSource(source,row);Need(RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(source)==sourceFingerprint,"source changed during Far derivation");
                    string savedGeometry=RoaWorldMapWebGlSceneBudget.ExactGeometryFingerprint(mesh);
                    if(savedGeometry!=geometry||EditorUtility.IsDirty(mesh))
                    {
                        Fresh(ReportRoot+"/saved-mesh-drift-"+key+".json",new JObject{["schema"]="roa.fullFarSavedMeshDrift.v1",["key"]=key,["path"]=output,["before"]=beforeSave,["after"]=MeshWitness(mesh,savedGeometry),["geometryEqualityRequired"]=true,["dirtyMustRemainFalse"]=true});
                        Need(false,"saved native Far mesh changed; preserved before/after native witness: "+key);
                    }
                    _outputs.Add(new JObject{["key"]=key,["domain"]=placement["domain"].DeepClone(),["sourceGuid"]=row["sourceGuid"].DeepClone(),["sourceLocalId"]=row["sourceLocalId"].DeepClone(),["sourceRawBytes"]=row["sourceRawBytes"].DeepClone(),["sourceFingerprint"]=sourceFingerprint,["savedRendererId"]=placement["rendererId"].DeepClone(),["savedRendererDocumentSHA256"]=placement["rendererSavedDocumentSHA256"].DeepClone(),["savedRendererDocument"]=placement["rendererSavedDocument"].DeepClone(),["nativeFrameInput"]=placement["nativeFrameInput"].DeepClone(),["relativeMapFrameBits"]=JArray.FromObject(MatrixBits(frame)),["meshPath"]=output,["meshSHA256"]=FileHash(output),["meshMetaSHA256"]=FileHash(output+".meta"),["meshFingerprint"]=geometry,["rawGeometryBytes"]=bytes,["materialBindings"]=materialBindings,["textureDensityAdmission"]=density,["geometricCertificate"]=certificate,["contactSensitiveExactFallback"]=contactSensitive&&!_protectedGround.ContainsKey(key),["protectedNativeGroundDerivativeUsed"]=_protectedGround.ContainsKey(key),["nativeCanonicalRendererContextCompared"]=false,["steadyMeshCpuPlusGpuLowerReservationBytes"]=checked(bytes*2),["temporaryBuildScratchIncludedInSteadyCost"]=false,["pixelsOrSourceShaderContextAccepted"]=false});
                    mesh=null;
                }
                finally{if(result!=null)result.Dispose();if(mesh!=null&&!EditorUtility.IsPersistent(mesh)){Object.DestroyImmediate(mesh);_transient.Remove(mesh);}}
            }
            void VerifyMaterials(){foreach(var pair in _materialStates)Need(!EditorUtility.IsDirty(pair.Key)&&EditorJsonUtility.ToJson(pair.Key)==pair.Value,"borrowed material drift after candidate preparation");}
            string DirtyReleaseDetails(Object live, JObject row, bool dirtyAtReleaseStart)
            {
                string path = (string)row["path"];
                var details = new JObject
                {
                    ["id"] = (string)row["id"], ["path"] = path, ["type"] = (string)row["type"],
                    ["name"] = live.name, ["dirtyAtReleaseStart"] = dirtyAtReleaseStart,
                    ["dirtyBeforeUnload"] = true, ["completedSources"] = _outputs.Count,
                    ["completedUnloads"] = _releases.Count
                };
                try
                {
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(live, out string guid, out long localId))
                    {
                        details["guid"] = guid;
                        details["localId"] = localId.ToString(CultureInfo.InvariantCulture);
                    }
                    string prior, priorMeta;
                    _pins.TryGetValue(path, out prior);
                    _pins.TryGetValue(path + ".meta", out priorMeta);
                    bool generated = path.StartsWith(Root + "/", StringComparison.Ordinal);
                    details["category"] = generated ? "generated" : prior != null ? "pinned-source" : "dependency";
                    if (generated)
                    {
                        var receipt = _outputs.OfType<JObject>().FirstOrDefault(o => (string)o["meshPath"] == path);
                        if (receipt != null)
                        {
                            prior = (string)receipt["meshSHA256"];
                            priorMeta = (string)receipt["meshMetaSHA256"];
                        }
                        else
                        {
                            receipt = _materials.Values.Concat(_textures.Values).FirstOrDefault(o => (string)o["path"] == path);
                            if (receipt != null)
                            {
                                prior = (string)receipt["sha256"];
                                priorMeta = (string)receipt["metaSHA256"];
                            }
                        }
                    }
                    details["priorFileSHA256"] = prior;
                    details["priorMetaSHA256"] = priorMeta;
                    if (File.Exists(path)) details["currentFileSHA256"] = FileHash(path);
                    if (File.Exists(path + ".meta")) details["currentMetaSHA256"] = FileHash(path + ".meta");
                }
                catch (Exception detailError)
                {
                    details["detailError"] = detailError.Message;
                }
                return details.ToString(Newtonsoft.Json.Formatting.None);
            }
            void Release(HashSet<string> initial)
            {
                VerifyMaterials();
                _materialStates.Clear();
                var inventory = Inventory();
                foreach (var graph in inventory.OfType<Shader>().Where(s => initial.Contains(Id(s))))
                {
                    string path = AssetDatabase.GetAssetPath(graph);
                    if (!string.IsNullOrEmpty(path) && RetainBorrowedMaterialGraph(graph, path, EditorUtility.IsDirty(graph)))
                        _retainedMaterialGraphs[path]["residentBeforeCurrentContainer"] = true;
                }
                var observed = inventory
                    .Where(o => !initial.Contains(Id(o)) && _releasePaths.Contains(AssetDatabase.GetAssetPath(o)))
                    .Select(o => (row: new JObject { ["id"] = Id(o), ["path"] = AssetDatabase.GetAssetPath(o),
                        ["type"] = o.GetType().FullName }, dirtyAtReleaseStart: EditorUtility.IsDirty(o))).ToArray();
                var retainedHere = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in observed)
                {
                    string id = (string)entry.row["id"];
                    var live = Inventory().SingleOrDefault(o => Id(o) == id);
                    if (!ReferenceEquals(live, null))
                    {
                        if (live is Shader graph && RetainBorrowedMaterialGraph(graph, (string)entry.row["path"], entry.dirtyAtReleaseStart))
                        {
                            retainedHere.Add(id);
                            continue;
                        }
                        if (EditorUtility.IsDirty(live))
                            Need(false, "changed native asset before release " + DirtyReleaseDetails(live, entry.row, entry.dirtyAtReleaseStart));
                        Resources.UnloadAsset(live);
                    }
                    _releases.Add(entry.row);
                }
                var requested = new HashSet<string>(observed.Select(entry => (string)entry.row["id"]), StringComparer.Ordinal);
                requested.ExceptWith(retainedHere);
                Need(!Inventory().Any(o => requested.Contains(Id(o))), "Far source/candidate native release left requested identities");
            }
            static (JObject Input,Dictionary<string,JObject> Sources,Dictionary<string,JObject> Placements) DetachValidatedFarMetadata(
                JObject input,Dictionary<string,JObject> sources,Dictionary<string,JObject> placements,string[] selected)
            {
                Need(input!=null&&sources!=null&&placements!=null&&selected!=null&&selected.Length>0
                    &&selected.Distinct(StringComparer.Ordinal).Count()==selected.Length,"invalid validated metadata selection");
                var boundedSources=new Dictionary<string,JObject>(StringComparer.Ordinal);
                var boundedPlacements=new Dictionary<string,JObject>(StringComparer.Ordinal);
                var placementRows=new JArray();
                foreach(string key in selected)
                {
                    Need(sources.ContainsKey(key)&&placements.ContainsKey(key),"validated metadata key missing");
                    boundedSources.Add(key,(JObject)sources[key].DeepClone());
                    var placement=(JObject)placements[key].DeepClone();placementRows.Add(placement);boundedPlacements.Add(key,placement);
                }
                var boundedInput=new JObject();
                foreach(var property in input.Properties())
                    boundedInput.Add(property.Name,property.Name=="placements"?placementRows:property.Value.DeepClone());
                Need(boundedInput["placements"]==placementRows,"validated placements missing");
                return(boundedInput,boundedSources,boundedPlacements);
            }
            (string[] Selected,Dictionary<string,JObject> Sources,Dictionary<string,JObject> Placements,string SceneSHA256) PrepareValidatedFarMetadata()
            {
                Pin(_inputPath,_inputSHA);const string self="Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.FullFarCandidate.cs";Pin(self,FileHash(self));Pin(self+".meta",FileHash(self+".meta"));Pin("Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.cs",FileHash("Assets/Editor/RoaWorldMapPreparedArchitectureAuthoring.cs"));byte[] capturedInput=File.ReadAllBytes(_inputPath);Need(Digest(capturedInput)==_inputSHA,"top input capture changed");_input=JObject.Parse(new UTF8Encoding(false,true).GetString(capturedInput));capturedInput=null;Need((string)_input["schema"]=="roa.full197FarCandidateInput.v1"&&(int)_input["canonicalSectorCount"]==197&&(int)_input["fullSourceCount"]>0&&(int)_input["exteriorSourceCount"]==4&&!(bool)_input["visualAccepted"]&&!(bool)_input["productionStripAuthorized"],"complete canonical inventory required");
                Need(!float.IsNaN((float)_input["maximumMapDeviation"])&&!float.IsInfinity((float)_input["maximumMapDeviation"])&&(float)_input["maximumMapDeviation"]>0&&(float)_input["minimumFacingCosine"]>0&&(float)_input["minimumFacingCosine"]<=1&&(int)_input["farTextureMaximumSize"]>=32&&(int)_input["farTextureMaximumSize"]<=4096&&(long)_input["maximumOutputRawBytesPerSource"]>0,"invalid explicit Far geometry/texture options");
                Need((double)_input["maximumFarTexelSpanPixels"]>0&&(double)_input["maximumFarTexelSpanPixels"]<=1&&(int)_input["maximumViewportHeightPixels"]>=1&&(int)_input["maximumViewportHeightPixels"]<=16384&&(double)_input["maximumViewportAspect"]>=1&&(double)_input["maximumViewportAspect"]<=8&&(double)_input["verticalFieldOfViewDegrees"]==40,"explicit supported projection/density envelope required");
                var original=Read(_input["sourceAuthority"]);var coverage=Read(_input["rendererCoverage"]);Pin((string)_input["sceneAuthority"]["path"],(string)_input["sceneAuthority"]["sha256"]);
                Need((string)_input["rendererCoverage"]["sha256"]==(string)original["coverageInputsSHA256"]&&(string)coverage["sceneSHA256"]==(string)_input["sceneAuthority"]["sha256"],"recipe/coverage/scene authority closure differs");
                Need((string)_input["savedFrameReader"]["sha256"]=="a774cf71ae57815850653de85db758b0330194fa3c8e11fd2d2508e6eb96d580","saved frame reader differs");Pin((string)_input["savedFrameReader"]["path"],(string)_input["savedFrameReader"]["sha256"]);_inventorySourceCount=Job.ValidateFullSourceInventory(original,coverage,_input);
                var sources=((JArray)original["rows"]).OfType<JObject>().ToDictionary(r=>(string)r["key"],StringComparer.Ordinal);var placements=((JArray)_input["placements"]).OfType<JObject>().ToDictionary(r=>(string)r["key"],StringComparer.Ordinal);var selected=((JArray)_input["selectedKeys"]).Values<string>().ToArray();Need(selected.Length>0&&selected.Length<=_inventorySourceCount&&selected.Distinct(StringComparer.Ordinal).Count()==selected.Length&&placements.Count==_inventorySourceCount&&selected.All(k=>sources.ContainsKey(k)&&placements.ContainsKey(k)),"selected bounded part is foreign/incomplete");
                var savedRenderers=((JArray)coverage["renderers"]).OfType<JObject>().ToDictionary(r=>(string)r["rendererId"],StringComparer.Ordinal);var exteriorIds=new HashSet<string>(((JArray)coverage["outsideZoneRendererIds"]).Values<string>(),StringComparer.Ordinal);
                foreach(string key in selected){var source=sources[key];var p=placements[key];Need(source["renderers"].Count()==1&&(string)p["rendererId"]==(string)source["renderers"][0],"source placement identity differs");var saved=savedRenderers[(string)p["rendererId"]];foreach(string field in new[]{"materials","rendererSavedDocument","rendererSavedDocumentSHA256"})Need(JToken.DeepEquals(p[field],saved[field]),"saved renderer state/material differs");Need((string)p["domain"]["kind"]==(exteriorIds.Contains((string)p["rendererId"])?"exterior":"sector")&&(exteriorIds.Contains((string)p["rendererId"])||(string)p["domain"]["id"]==(string)saved["zone"]),"explicit source domain differs");}
                ReadProtectedGround(sources,placements);
                var bounded=DetachValidatedFarMetadata(_input,sources,placements,selected);
                _input=bounded.Input;
                return(selected,bounded.Sources,bounded.Placements,(string)coverage["sceneSHA256"]);
            }
            IEnumerator Execute()
            {
                var metadata=PrepareValidatedFarMetadata();
                var selected=metadata.Selected;var sources=metadata.Sources;var placements=metadata.Placements;
                Need(!AssetDatabase.IsValidFolder(Root)&&!Directory.Exists(ReportRoot),"fresh Far output required");Folder(TargetParent);Need(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(TargetParent,_id)),"create Far derivative root");_rootGuid=AssetDatabase.AssetPathToGUID(Root);foreach(string suffix in new[]{"FarMeshes","FarMaterials","FarTextures"})Folder(Root+"/"+suffix);Directory.CreateDirectory(ReportRoot);_preview=EditorSceneManager.NewPreviewScene();
                // One shared source asset container is loaded once for its selected
                // subobjects, then released before the next container is acquired.
                foreach(var container in selected.Select(k=>sources[k]).GroupBy(r=>(string)r["sourcePath"]).OrderBy(g=>g.Key,StringComparer.Ordinal))
                {
                    var initial=new HashSet<string>(Inventory().Select(Id),StringComparer.Ordinal);
                    try{foreach(var source in container.OrderBy(r=>(string)r["key"],StringComparer.Ordinal)){Derive(source,placements[(string)source["key"]]);Fresh(ReportRoot+"/source-"+(++_checkpoint).ToString("D4")+".json",(JObject)_outputs.Last.DeepClone());TraceImportPhase("after-derive-before-yield");yield return null;TraceImportPhase("after-yield");}}
                    finally{TraceImportPhase("before-container-release");Release(initial);TraceImportPhase("after-container-release");}
                    yield return null;
                }
                Need(_outputs.Count==selected.Length,"bounded source batch incomplete");foreach(var p in _pins)Need(FileHash(p.Key)==p.Value,"final source/input hash changed");TraceImportPhase("final-before-bindings");foreach(var p in _imports)VerifyImportPin(p.Key,p.Value,AssetDatabase.GetAssetDependencyHash(p.Key).ToString(),"final-before-bindings");
                string bindings=Root+"/far-candidate-bindings.json";Fresh(bindings,new JObject{["schema"]="roa.full197FarCandidateBindings.v1",["inputSHA256"]=_inputSHA,["sourceSceneSHA256"]=new JValue(metadata.SceneSHA256),["canonicalSectors"]=197,["explicitExteriorDomain"]=true,["fullInventorySources"]=_inventorySourceCount,["completedInThisBatch"]=_outputs.Count,["outputs"]=_outputs,["farTextures"]=new JArray(_textures.Values),["sourceSizeOrPlacementChanged"]=false,["sourceRenderersMayBeStripped"]=false,["farPixelOrRuntimeAdmission"]=false});AssetDatabase.ImportAsset(bindings,ImportAssetOptions.ForceSynchronousImport);Need(AssetDatabase.GetDependencies(bindings,true).SequenceEqual(new[]{bindings}),"string-only Far bindings acquired object dependencies");
            }
            public void Cleanup()
            {
                var errors=new List<Exception>();void Attempt(Action action){try{action();}catch(Exception e){errors.Add(e);}}
                Attempt(()=>(_steps as IDisposable)?.Dispose());Attempt(VerifyMaterials);
                foreach(var o in _transient.ToArray())Attempt(()=>{if(o!=null&&!EditorUtility.IsPersistent(o))Object.DestroyImmediate(o);});_transient.Clear();
                Attempt(()=>{if(_preview.IsValid())EditorSceneManager.ClosePreviewScene(_preview);});Attempt(()=>Selection.objects=_selection);
                Attempt(()=>Need(SceneManager.sceneCount==_scenes.Length&&SceneManager.GetActiveScene()==_active&&Selection.objects.SequenceEqual(_selection),"caller scene/selection changed"));
                for(int i=0;i<_scenes.Length;i++){int at=i;Attempt(()=>Need(_scenes[at].IsValid()&&_scenes[at].isLoaded==_loaded[at]&&_scenes[at].isDirty==_dirty[at],"caller scene state changed"));}
                Attempt(()=>{if(_rootGuid!=null)Need(AssetDatabase.AssetPathToGUID(Root)==_rootGuid,"owned Far root identity changed");});
                foreach(var p in _pins)Attempt(()=>Need(FileHash(p.Key)==p.Value,"final immutable pin changed"));_clean=errors.Count==0;
                if(errors.Count>0)throw new AggregateException("Far cleanup attempted all owned actions",errors);
            }
            public void Finish(Exception error)
            {
                Directory.CreateDirectory(ReportRoot);long raw=_outputs.Sum(r=>(long)r["rawGeometryBytes"]),rgba=_textures.Values.Sum(r=>(long)r["unsupportedCompressionRgbaFullMipStorageBytes"]);
                Fresh(ReportPath,new JObject{["schema"]="roa.full197FarCandidatePublication.v1",["status"]=error==null?"DERIVED_EXPLICIT_FULL_INVENTORY_BATCH_GEOMETRY_AND_FAR_IMAGES_NOT_VISUALLY_ADMITTED":"FAIL",["inputPath"]=_inputPath,["inputSHA256"]=_inputSHA,["assetsRoot"]=Root,["assetsRootGuid"]=_rootGuid,["canonicalSectorCount"]=197,["fullInventorySourceCount"]=_inventorySourceCount,["completedSourceCount"]=_outputs.Count,["selectedSourceCount"]=_input?["selectedKeys"]?.Count(),["explicitExteriorDomain"]=true,["sourceGeometryRawBytes"]=_outputs.Sum(r=>(long)r["sourceRawBytes"]),["candidateGeometryRawBytes"]=raw,["meshCpuPlusGpuStorageLowerReservationBytes"]=checked(raw*2),["textureRgbaFallbackFullMipStorageBytes"]=rgba,["knownTextureConservativeFullMipStorageBytes"]=_textures.Values.Where(r=>r.Value<bool>("nativeFormatStorageKnown")).Sum(r=>(long)r["conservativeFullMipStorageBytes"]),["textureFullMipReservationComplete"]=_textures.Values.All(r=>r.Value<bool>("nativeFormatStorageKnown")),["bundleTransferAndStagingBytesMeasured"]=false,["temporaryBuildScratchIsSteadyResidency"]=false,["internal96MiBPolicyChanged"]=false,["actualBrowserHeapMeasured"]=false,["canonicalSceneOpenedOrSaved"]=false,["sourceAssetsWritten"]=false,["sourceModelsResized"]=false,["actualFramePixelsAccepted"]=false,["all197FarReady"]=false,["productionStripAuthorized"]=false,["cleanupVerified"]=_clean,["outputs"]=_outputs,["textures"]=new JArray(_textures.Values),["materials"]=new JArray(_materials.Values),["materialInitialization"]=_materialInitialization,["versionedMaterialCopies"]=_materialCopies,["materialImportArtifacts"]=_materialImportArtifacts,["texturePlatformReadbacks"]=_texturePlatformReadbacks,["nativeAssetReleases"]=_releases,["tracedImportTransitions"]=_traceImportTransitions,["residentBorrowedShaderGraphs"]=new JArray(_retainedMaterialGraphs.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>p.Value)),["immutablePins"]=new JArray(_pins.Select(p=>new JObject{["path"]=p.Key,["sha256"]=p.Value})),["error"]=error?.ToString()});
            }
        }
    }
}
#endif
