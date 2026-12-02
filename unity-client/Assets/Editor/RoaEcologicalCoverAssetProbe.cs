#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using RealmOfAshes.World;

namespace RealmOfAshes.EditorTools
{
    // Read-only native asset measurement. No scenes, prefabs or model imports
    // are saved; actual Unity mesh bounds and authored part matrices are read.
    public static class RoaEcologicalCoverAssetProbe
    {
        static string SHA(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        static void Verify(string repo,JArray bindings){foreach(JObject b in bindings){string file=Path.GetFullPath(Path.Combine(repo,b.Value<string>("file")));Require(File.Exists(file)&&SHA(File.ReadAllBytes(file))==b.Value<string>("sha256"),"Cover source changed: "+file);}}
        static bool ActiveWithin(Transform t,Transform root){for(;t!=null;t=t.parent){if(!t.gameObject.activeSelf)return false;if(t==root)return true;}return false;}
        static string SourceFile(string project,string asset)
        {
            if(asset.StartsWith("Assets/",StringComparison.Ordinal))return Path.GetFullPath(Path.Combine(project,asset));
            var package=UnityEditor.PackageManager.PackageInfo.FindForAssetPath(asset);Require(package!=null,"Unresolved actual asset dependency: "+asset);
            string prefix="Packages/"+package.name+"/";Require(asset.StartsWith(prefix,StringComparison.Ordinal),"Unexpected package dependency "+asset);
            return Path.GetFullPath(Path.Combine(package.resolvedPath,asset.Substring(prefix.Length)));
        }
        public static void Run()
        {
            try
            {
                string requestFile=Environment.GetEnvironmentVariable("ROA_ECOLOGICAL_COVER_ASSET_REQUEST"),output=Environment.GetEnvironmentVariable("ROA_ECOLOGICAL_COVER_ASSET_OUT");
                Require(File.Exists(requestFile)&&!string.IsNullOrEmpty(output),"Cover request/output environment required");
                byte[] requestBytes=File.ReadAllBytes(requestFile);var request=JObject.Parse(System.Text.Encoding.UTF8.GetString(requestBytes));
                Require(request.Value<string>("schema")=="roa.ecologicalCoverAssetRequest.v1","Invalid cover asset request");
                Require(Path.GetFullPath(output)==Path.GetFullPath(request.Value<string>("resultFile"))&&!File.Exists(output),"Cover output must be the new exact requested external artifact");
                string project=Directory.GetParent(Application.dataPath).FullName,repo=Directory.GetParent(project).FullName;
                var bindings=(JArray)request["bindings"];Verify(repo,bindings);
                var results=new JArray();var dependencies=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var builtins=new HashSet<string>(StringComparer.Ordinal);
                foreach(JObject spec in (JArray)request["assets"])
                {
                    string assetPath=AssetDatabase.GUIDToAssetPath(spec.Value<string>("guid"));Require(assetPath==spec.Value<string>("assetPath"),"Actual cover GUID path mismatch");
                    foreach(string dep in AssetDatabase.GetDependencies(assetPath,true))
                    {
                        if(dep=="Resources/unity_builtin_extra"||dep=="Library/unity default resources"){builtins.Add(dep);continue;}
                        string file=SourceFile(project,dep);bool allowed=false;foreach(string root in ((JArray)request["allowedReadRoots"]).Values<string>())if(file.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)){allowed=true;break;}
                        Require(allowed&&File.Exists(file),"Missing/untrusted actual native dependency: "+dep);
                        dependencies[file]=SHA(File.ReadAllBytes(file));if(File.Exists(file+".meta"))dependencies[file+".meta"]=SHA(File.ReadAllBytes(file+".meta"));
                    }
                    GameObject prefab=RoaZoneKitCatalog.Instance?.Find(spec.Value<string>("key"));Require(prefab!=null&&AssetDatabase.GetAssetPath(prefab)==assetPath,"Current native kit does not resolve the requested prefab");
                    Require((prefab.transform.localScale-Vector3.one).sqrMagnitude<1e-8f,"Cover root is not authored unit scale");
                    Matrix4x4 toRoot=prefab.transform.worldToLocalMatrix;Bounds total=new Bounds();bool any=false;var parts=new JArray();
                    foreach(MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
                    {
                        var renderer=filter.GetComponent<MeshRenderer>();Mesh mesh=filter.sharedMesh;
                        if(mesh==null||renderer==null||!renderer.enabled||!ActiveWithin(filter.transform,prefab.transform))continue;
                        Matrix4x4 local=toRoot*filter.transform.localToWorldMatrix;Bounds bounds=mesh.bounds;
                        for(int i=0;i<8;i++){Vector3 p=local.MultiplyPoint3x4(bounds.center+Vector3.Scale(bounds.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1)));if(!any){total=new Bounds(p,Vector3.zero);any=true;}else total.Encapsulate(p);}
                        var matrix=new JArray();for(int i=0;i<16;i++)matrix.Add(local[i]);parts.Add(new JObject{["mesh"]=AssetDatabase.GetAssetPath(mesh),["name"]=mesh.name,["authoredPartMatrix"]=matrix});
                    }
                    Require(any&&parts.Count>0&&total.extents.x>0&&total.extents.z>0&&total.size.y>0,"No actual active rendered native cover bounds");
                    results.Add(new JObject{["key"]=spec["key"],["guid"]=spec["guid"],["assetPath"]=assetPath,["bounds"]=new JObject{["centerX"]=total.center.x,["centerZ"]=total.center.z,["halfX"]=total.extents.x,["halfZ"]=total.extents.z,["minY"]=total.min.y,["maxY"]=total.max.y},["parts"]=parts,["rootScale"]=new JArray(1,1,1)});
                }
                Require(results.Count==2,"Exactly the two selected native cover assets required");Verify(repo,bindings);
                var dependencyRows=new JArray();foreach(var pair in dependencies){Require(SHA(File.ReadAllBytes(pair.Key))==pair.Value,"Native asset dependency changed while measuring: "+pair.Key);dependencyRows.Add(new JObject{["file"]=pair.Key,["sha256"]=pair.Value});}
                Require(SHA(File.ReadAllBytes(requestFile))==SHA(requestBytes),"Cover request changed while measuring");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output,new JObject{["schema"]="roa.ecologicalCoverNativeAssets.v1",["status"]="ACTUAL_NATIVE_ASSETS_MEASURED",["requestSHA256"]=SHA(requestBytes),["unityVersion"]=Application.unityVersion,["assets"]=results,["bindings"]=bindings,["actualDependencies"]=dependencyRows,["builtInDependencies"]=new JArray(builtins),["sceneSaved"]=false,["modelSizeChanged"]=false,["wholeWorldAccepted"]=false}.ToString(Formatting.Indented));
                Debug.Log("[ROA] Actual two cover assets measured; whole-world/native appearance acceptance remains pending");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogError(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
    }
}
#endif
