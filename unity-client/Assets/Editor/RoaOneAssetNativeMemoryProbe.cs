#if UNITY_EDITOR
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools{
public static class RoaOneAssetNativeMemoryProbe{
const string Asset="Assets/Art/Kromka/WorldSectorSurfaces/z_15_10.asset";
const string Guid="acf4fe1be6ebd234ba989ae2dacc9339";
const string Source="Assets/Editor/RoaOneAssetNativeMemoryProbe.cs";
const string AssetSHA="a2ada65e7a647d77cf6db6e9b898c5e609be1ab21179e40e1cd2db9ddbc6d6a2";
const string MetaSHA="d9846c8b9622afc55ca8792a0ef160173c69b03ecfe11522ba0229e76c9677c1";
[StructLayout(LayoutKind.Sequential)]
sealed class Memory { public uint length=64,load; public ulong totalPhys,availPhys,totalPage,availPage,totalVirtual,availVirtual,extended; }
[DllImport("kernel32.dll",SetLastError=true)]
[return:MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx([In,Out] Memory value);
static void Need(bool ok,string why){if(!ok)throw new Exception(why);}
static string Hash(string path){using(var h=SHA256.Create())using(var s=File.OpenRead(path))return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
static void Write(string path,JObject value){
using(var s=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){var bytes=Encoding.UTF8.GetBytes(value.ToString());s.Write(bytes,0,bytes.Length);s.Flush(true);}}
static JObject Os(){
var m=new Memory();Need(GlobalMemoryStatusEx(m),"OS query");
return new JObject{["availablePhysicalBytes"]=m.availPhys,["availableCommitPagefileBytes"]=m.availPage};}
static void Phase(string dir,string name,JObject t,bool gate=false){
var os=Os();
var row=new JObject{["schema"]="roa.oneAssetNativeMemoryPhase.v1",["status"]="RUNNING_NOT_ACCEPTED",
["requestSHA256"]=t["requestSHA256"],["nonce"]=t["nonce"],["phase"]=name,["utc"]=DateTime.UtcNow.ToString("O"),
["managedLiveBytes"]=GC.GetTotalMemory(false),["unityAllocatedBytes"]=Profiler.GetTotalAllocatedMemoryLong(),
["unityReservedBytes"]=Profiler.GetTotalReservedMemoryLong(),["unityUnusedReservedBytes"]=Profiler.GetTotalUnusedReservedMemoryLong(),
["os"]=os,["actionGate"]=gate};
if(name=="03-load-returned")row["objects"]=t["objects"].DeepClone();
bool safe=(ulong)os["availablePhysicalBytes"]>=262144UL*1024&&(ulong)os["availableCommitPagefileBytes"]>=524288UL*1024;
row["actionGatePassed"]=safe;Write(Path.Combine(dir,name+".json"),row);
Debug.Log("[ROA ONE ASSET MEMORY] "+name+" "+(string)row["utc"]);
Need(safe,"action floor");}
[MethodImpl(MethodImplOptions.NoInlining)]
static int Inventory(JArray rows=null){
int n=0;foreach(var o in Resources.FindObjectsOfTypeAll<Object>())if(o!=null){bool found=AssetDatabase.GetAssetPath(o)==Asset;if(rows!=null)foreach(var r in rows)found|=(string)r["entityId"]==o.GetEntityId().ToString();if(found)n++;}return n;}
static void Bind(JObject r){
Need(new FileInfo(Asset).Length==300620166&&new FileInfo(Asset+".meta").Length==188,"asset length");
Need(Hash(Asset+".meta")==MetaSHA&&AssetDatabase.AssetPathToGUID(Asset)==Guid,"meta/GUID");
Need(Hash(Source)==(string)r["probeSHA256"]&&Hash(Source+".meta")== (string)r["probeMetaSHA256"],"probe bindings");}
[MethodImpl(MethodImplOptions.NoInlining)]
static void LoadRelease(string dir,JObject t){
Object[] held=null;
try{
Phase(dir,"02-load-before",t,true);t["assetLoadCalls"]=1;
held=AssetDatabase.LoadAllAssetsAtPath(Asset);Need(held!=null&&held.Length>0,"empty load");
var rows=new JArray();long known=0;int unknown=0;
foreach(var o in held){
Need(o!=null&&AssetDatabase.GetAssetPath(o)==Asset,"load path");
Need(!(o is GameObject)&&!(o is Component)&&!(o is AssetBundle),"unload type");
Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o,out string guid,out long local)&&guid==Guid,"object ID");
long bytes=Profiler.GetRuntimeMemorySizeLong(o);Need(bytes>=0,"native size");
if(bytes>0)known+=bytes;else unknown++;
var row=new JObject{["entityId"]=o.GetEntityId().ToString(),["localId"]=local.ToString(System.Globalization.CultureInfo.InvariantCulture),
["guid"]=guid,["name"]=o.name,["type"]=o.GetType().FullName,["nativeMemoryBytes"]=bytes,["nativeMemorySizeAvailable"]=bytes>0};
if(o is Mesh m){row["vertexCount"]=m.vertexCount;row["subMeshCount"]=m.subMeshCount;row["indexFormat"]=m.indexFormat.ToString();row["isReadable"]=m.isReadable;}
rows.Add(row);}
t["objects"]=rows;t["knownNativeMemoryBytes"]=known;t["unknownNativeMemoryCount"]=unknown;
Phase(dir,"03-load-returned",t);}
finally{
if(held!=null)try{
Phase(dir,"04-release-before",t,true);
foreach(var o in held)if(o!=null&&AssetDatabase.GetAssetPath(o)==Asset&&!(o is GameObject)&&!(o is Component)&&!(o is AssetBundle)){Resources.UnloadAsset(o);t["unloadedCount"]=(int)t["unloadedCount"]+1;}}
finally {Array.Clear(held,0,held.Length);held=null;}}}
public static void Run(){
string dir=null;JObject t=null;
try{
string path=Environment.GetEnvironmentVariable("ROA_ONE_ASSET_NATIVE_MEMORY_REQUEST");
Need(File.Exists(path)&&new FileInfo(path).Length<=65536,"request file");string sha=Hash(path);
Need(sha==Environment.GetEnvironmentVariable("ROA_ONE_ASSET_NATIVE_MEMORY_REQUEST_SHA256"),"request hash");
var r=JObject.Parse(File.ReadAllText(path));Need((string)r["schema"]=="roa.oneAssetNativeMemoryRequest.v1","schema");
string nonce=(string)r["nonce"];Need(nonce!=null&&System.Text.RegularExpressions.Regex.IsMatch(nonce,"^[0-9a-f]{32}$"),"nonce");
Need((string)r["assetPath"]==Asset&&(string)r["assetGuid"]==Guid&&(string)r["assetSHA256"]==AssetSHA&&(string)r["assetMetaSHA256"]==MetaSHA,"target pins");
string output=Path.GetFullPath(Path.Combine(Application.dataPath,"../../output/acceptance"))+Path.DirectorySeparatorChar;
dir=Path.GetFullPath((string)r["outputDirectory"]);Need(dir.StartsWith(output,StringComparison.OrdinalIgnoreCase)&&Directory.Exists(dir)&&Directory.GetFileSystemEntries(dir).Length==0,"output");
for(var p=new DirectoryInfo(dir);p!=null;p=p.Parent)Need((p.Attributes&FileAttributes.ReparsePoint)==0,"reparse path");
t=new JObject{["schema"]="roa.oneAssetNativeMemoryTerminal.v1",["status"]="FAIL",["requestSHA256"]=sha,["nonce"]=nonce,["assetPath"]=Asset,["assetLoadCalls"]=0,["unloadedCount"]=0};
Need(!Application.isPlaying&&!EditorApplication.isPlayingOrWillChangePlaymode&&!BuildPipeline.isBuildingPlayer,"idle Edit required");Bind(r);
t["initialNativeCount"]=Inventory();t["initialMainAssetLoaded"]=AssetDatabase.IsMainAssetAtPathLoaded(Asset);
Need((int)t["initialNativeCount"]==0&&!(bool)t["initialMainAssetLoaded"],"target warm");
for(int i=0;i<SceneManager.sceneCount;i++)Need(!SceneManager.GetSceneAt(i).isDirty,"dirty initial scene");
Phase(dir,"00-empty-scene-before",t,true);EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
string dep=AssetDatabase.GetAssetDependencyHash(Asset).ToString();t["dependencyHashBefore"]=dep;
Need(Inventory()==0&&!AssetDatabase.IsMainAssetAtPathLoaded(Asset),"target warm");
Need(r["expectedDependencyHash"]!=null&&(r["expectedDependencyHash"].Type==JTokenType.Null||(string)r["expectedDependencyHash"]==dep),"dependency hash");
Phase(dir,"01-empty-baseline",t);LoadRelease(dir,t);
Phase(dir,"05-reclaim-before",t,true);GC.Collect();GC.WaitForPendingFinalizers();EditorUtility.UnloadUnusedAssetsImmediate(true);GC.Collect();
t["afterReleaseNativeCount"]=Inventory((JArray)t["objects"]);t["afterReleaseMainAssetLoaded"]=AssetDatabase.IsMainAssetAtPathLoaded(Asset);
t["dependencyHashAfter"]=AssetDatabase.GetAssetDependencyHash(Asset).ToString();t["dependencyStable"]=dep==(string)t["dependencyHashAfter"];
Bind(r);Need((int)t["afterReleaseNativeCount"]==0&&!(bool)t["afterReleaseMainAssetLoaded"]&&(bool)t["dependencyStable"],"closure");
Phase(dir,"06-release-after",t);t["status"]="OBSERVED_ONE_ASSET_NATIVE_LOAD_AND_RELEASE";}
catch(Exception e){if(t!=null)t["error"]=e.ToString();throw;}
finally {if(t!=null){t["utc"]=DateTime.UtcNow.ToString("O");Write(Path.Combine(dir,"terminal.json"),t);}}}}}
#endif
