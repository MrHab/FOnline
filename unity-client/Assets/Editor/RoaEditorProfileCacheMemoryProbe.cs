#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
 // Owned empty-Editor observation only; never invokes a catalog-loading getter.
 public static class RoaEditorProfileCacheMemoryProbe
 {
  const string Source="Assets/Editor/RoaEditorProfileCacheMemoryProbe.cs";
  const string Defining="Assets/Scripts/World/RoaSectorSurface.cs";
  const string DefiningSHA="193ac08bcad8438069350d46dbc106b6ea0127f0a171d383b0f94ca7c3b75052";
  const string AuditSHA="c71725f79471d4be676ce6544154215f01e2d897a2a61d341343951aef9f2e63";
  const string Audit="editor-startup-authored-profile-cache-source-facts-20261117-32ac763b.json";
  [StructLayout(LayoutKind.Sequential)]
  sealed class Memory {public uint length=64,load;public ulong totalPhys,availPhys,totalPage,availPage,totalVirtual,availVirtual,extended;}
  [DllImport("kernel32.dll",SetLastError=true)]
  [return:MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx([In,Out] Memory value);
  static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
  static string Hash(string path){using(var h=SHA256.Create())using(var s=File.OpenRead(path))return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
  static void Write(string path,JObject value)
  {using(var s=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){var b=Encoding.UTF8.GetBytes(value.ToString());s.Write(b,0,b.Length);s.Flush(true);}}
  static void Empty(bool single)
  {
   Need(!Application.isPlaying&&!EditorApplication.isPlayingOrWillChangePlaymode&&!BuildPipeline.isBuildingPlayer,"idle Edit required");
   Need(!single||SceneManager.sceneCount==1,"one empty scene required");
   for(int i=0;i<SceneManager.sceneCount;i++)
   {var s=SceneManager.GetSceneAt(i);Need(s.isLoaded&&!s.isDirty&&s.rootCount==0&&string.IsNullOrEmpty(s.path),"nonempty/saved/dirty scene");}
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  static JObject Cache()
  {
   const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
   var type=typeof(RoaSectorSurface);
   object Read(string name){var f=type.GetField(name,flags);Need(f!=null,"cache field "+name);return f.GetValue(null);}
   object value=Read("_profiles");Need(value==null||value is IDictionary,"profile dictionary type");
   var former=Read("FormerCivilProfiles") as IDictionary;Need(former!=null,"former dictionary type");
   return new JObject{["profilesIsNull"]=value==null,["profilesCount"]=value==null?JValue.CreateNull():new JValue(((IDictionary)value).Count),
    ["playCatalogPresent"]=Read("_playCatalog")!=null,["formerCivilProfilesCount"]=former.Count};
  }
  static JObject Phase(string dir,string name,JObject report,bool single=true)
  {
   Empty(single);var m=new Memory();Need(GlobalMemoryStatusEx(m),"OS query");
   bool safe=m.availPhys>=262144UL*1024&&m.availPage>=524288UL*1024;
   var cache=Cache();
   var row=new JObject{["schema"]="roa.editorProfileCacheMemoryPhase.v1",["status"]="RUNNING_NOT_ACCEPTED",
    ["requestSHA256"]=report["requestSHA256"],["nonce"]=report["nonce"],["phase"]=name,["utc"]=DateTime.UtcNow.ToString("O"),
    ["sceneCount"]=SceneManager.sceneCount,["sceneRootCount"]=0,["cache"]=cache,
    ["managedLiveBytesEstimate"]=GC.GetTotalMemory(false),["unityAllocatedBytes"]=Profiler.GetTotalAllocatedMemoryLong(),
    ["unityReservedBytes"]=Profiler.GetTotalReservedMemoryLong(),["unityUnusedReservedBytes"]=Profiler.GetTotalUnusedReservedMemoryLong(),
    ["zeroUnityCounterMeaning"]="ZERO_OR_UNAVAILABLE_UNKNOWN",["availablePhysicalBytes"]=m.availPhys,["availableCommitPagefileBytes"]=m.availPage,["actionGatePassed"]=safe};
   Write(Path.Combine(dir,name+".json"),row);Debug.Log("[ROA EDITOR PROFILE CACHE MEMORY] "+name+" "+(string)row["utc"]);
   Need(safe,"physical/availablecommit action floor");return cache;
  }
  static void Collect(){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
  static void Bind(JObject r,string audit)
  {
   Need((string)r["definingSourceSHA256"]==DefiningSHA&&Hash(Defining)==DefiningSHA,"defining source");
   Need((string)r["sourceAuditSHA256"]==AuditSHA&&Hash(audit)==AuditSHA,"source audit");
   Need(Hash(Source)==(string)r["probeSHA256"]&&Hash(Source+".meta")== (string)r["probeMetaSHA256"],"probe bindings");
  }
  public static void Run()
  {
   string dir=null;JObject report=null;
   try
   {
    string input=Environment.GetEnvironmentVariable("ROA_EDITOR_PROFILE_CACHE_MEMORY_REQUEST");
    Need(File.Exists(input)&&new FileInfo(input).Length<=65536,"request file");string sha=Hash(input);
    Need(sha==Environment.GetEnvironmentVariable("ROA_EDITOR_PROFILE_CACHE_MEMORY_REQUEST_SHA256"),"request hash");
    var r=JObject.Parse(File.ReadAllText(input));Need((string)r["schema"]=="roa.editorProfileCacheMemoryRequest.v1","schema");
    string nonce=(string)r["nonce"];Need(nonce!=null&&System.Text.RegularExpressions.Regex.IsMatch(nonce,"^[0-9a-f]{32}$"),"nonce");
    string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../../output/acceptance"))+Path.DirectorySeparatorChar;
    string audit=Path.Combine(root,Audit);
    dir=Path.GetFullPath((string)r["outputDirectory"]);Need(dir.StartsWith(root,StringComparison.OrdinalIgnoreCase)&&Directory.Exists(dir)&&Directory.GetFileSystemEntries(dir).Length==0,"fresh output");
    for(var p=new DirectoryInfo(dir);p!=null;p=p.Parent)Need((p.Attributes&FileAttributes.ReparsePoint)==0,"reparse path");
    report=new JObject{["schema"]="roa.editorProfileCacheMemoryTerminal.v1",["status"]="FAIL",["requestSHA256"]=sha,["nonce"]=nonce,["reloadInvoked"]=false,["reloadReturned"]=false};
    Bind(r,audit);Phase(dir,"00-empty-scene-before",report,false);EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
    report["preGCCache"]=Phase(dir,"01-pre-gc",report);
    Phase(dir,"02-gc-before",report);Collect();
    var baseline=Phase(dir,"03-gc-baseline",report);report["baselineCache"]=baseline;
    var decision=Phase(dir,"04-release-decision",report);Need(JToken.DeepEquals(baseline,decision),"cache drift before decision");bool known197=(int?)baseline["profilesCount"]==197;
    if(known197)
    {
     Need((int?)decision["profilesCount"]==197,"profile state changed");Empty(true);
     report["reloadInvoked"]=true;RoaSectorSurface.ReloadAuthoredCatalog();report["reloadReturned"]=true;
    }
    var after=Phase(dir,"05-post-decision-gc-before",report);report["postDecisionCache"]=after;
    if(known197)Need((bool)after["profilesIsNull"]&&!(bool)after["playCatalogPresent"],"reset closure");
    Need((int)after["formerCivilProfilesCount"]==(int)baseline["formerCivilProfilesCount"],"former cache changed");
    Collect();var final=Phase(dir,"06-post-decision-gc-after",report);report["afterGCCache"]=final;
    Need(JToken.DeepEquals(after,final),"cache state changed after GC");Bind(r,audit);
    report["status"]=known197?"OBSERVED_KNOWN197_CACHE_RESET":"SKIPPED_NO_KNOWN197_RELEASE";
   }
   catch(Exception error){if(report!=null)report["error"]=error.ToString();throw;}
   finally{if(report!=null){report["utc"]=DateTime.UtcNow.ToString("O");Write(Path.Combine(dir,"terminal.json"),report);}}
  }
 }
}
#endif
