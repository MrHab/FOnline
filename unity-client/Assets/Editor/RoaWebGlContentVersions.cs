#if UNITY_EDITOR
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>
    /// Batch builds use stable filenames, while the server caches Build assets
    /// immutably. Version every referenced payload by its delivered bytes.
    /// </summary>
    public static class RoaWebGlContentVersions
    {
        static string Hash(string file)
        {
            using(var sha=SHA256.Create())using(var stream=File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        // Large versioned archives can exceed UnityCache's default cleanup budget.
        // A zero hint leaves the engine policy intact for small or unknown encodings.
        const long StockCacheBytes = 1L << 30;
        const long MaximumCacheBytes = 2L << 30;
        static long DataCacheBytes(string file)
        {
            using (var stream = File.OpenRead(file))
            {
                if (file.EndsWith(".data", StringComparison.Ordinal))
                    return stream.Length < StockCacheBytes ? 0 : Math.Min(stream.Length, MaximumCacheBytes);
                if (stream.Length < 18 || stream.ReadByte() != 0x1f || stream.ReadByte() != 0x8b || stream.ReadByte() != 8)
                    return 0;
                // Unity emits one gzip member. Its footer gives a cheap filter for small builds.
                stream.Seek(-4, SeekOrigin.End);
                using (var reader = new BinaryReader(stream, Encoding.UTF8, true))
                    if (reader.ReadUInt32() < StockCacheBytes) return 0;
                stream.Position = 0;
                using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
                {
                    var buffer = new byte[128 * 1024];
                    long bytes = 0;
                    int read;
                    while (bytes < MaximumCacheBytes && (read = gzip.Read(buffer, 0, buffer.Length)) != 0)
                        bytes += read;
                    return bytes < StockCacheBytes ? 0 : Math.Min(bytes, MaximumCacheBytes);
                }
            }
        }
        public static JObject Stamp(string output)
        {
            string root=Path.GetFullPath(output),index=Path.Combine(root,"index.html"),build=Path.Combine(root,"Build");
            Need(File.Exists(index)&&Directory.Exists(build),"Complete WebGL output is required");
            Need((File.GetAttributes(build)&FileAttributes.ReparsePoint)==0,"Build must not be a link");
            string html=File.ReadAllText(index);var versions=new JObject();
            foreach(string file in Directory.GetFiles(build).OrderBy(p=>p,StringComparer.Ordinal))
            {
                string name=Path.GetFileName(file);
                string pattern="([\"'])/"+Regex.Escape(name)+"(?:\\?[^\"']*)?\\1";
                if(!Regex.IsMatch(html,pattern))continue;
                Need((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0,"Build payload must not be a link");
                string hash=Hash(file);
                html=Regex.Replace(html,pattern,m=>m.Groups[1].Value+"/"+name+"?v="+hash+m.Groups[1].Value);
                if ((name.EndsWith(".data",StringComparison.Ordinal) || name.Contains(".data.")) &&
                    html.Contains("data-unity-cache-bytes="))
                {
                    string bytes=DataCacheBytes(file).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    html=Regex.Replace(html,"data-unity-cache-bytes=\"[0-9]+\"", "data-unity-cache-bytes=\""+bytes+"\"");
                }
                versions[name]=hash;
            }
            Need(versions.Properties().Any(p=>p.Name.Contains(".data."))
                &&versions.Properties().Any(p=>p.Name.Contains(".wasm."))
                &&versions.Properties().Any(p=>p.Name.EndsWith(".loader.js",StringComparison.Ordinal))
                &&versions.Properties().Any(p=>p.Name.Contains(".framework.js.")),"Missing versioned WebGL bootstrap payload");
            File.WriteAllText(index,html,new UTF8Encoding(false));
            var result=new JObject{["schema"]="roa.webglContentVersions.v1",["files"]=versions,["indexSHA256"]=Hash(index)};
            File.WriteAllText(Path.Combine(root,"content-versions.json"),result.ToString()+"\n",new UTF8Encoding(false));
            return result;
        }
        public static void VerifyAndStampStaged()
        {
            string temporary=Path.Combine(Path.GetTempPath(),"roa-webgl-versions-"+Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(temporary,"Build"));
                foreach(string name in new[]{"unity.loader.js","unity.framework.js.unityweb","unity.wasm.unityweb","unity.data.unityweb"})
                    File.WriteAllText(Path.Combine(temporary,"Build",name),"first:"+name);
                string source="var dataUrl=buildUrl+\"/unity.data.unityweb\"; var frameworkUrl=buildUrl+\"/unity.framework.js.unityweb?v=old-codec\"; var codeUrl=buildUrl+\"/unity.wasm.unityweb\"; script.src=buildUrl+\"/unity.loader.js\";";
                File.WriteAllText(Path.Combine(temporary,"index.html"),source);
                JObject first=Stamp(temporary);string firstHtml=File.ReadAllText(Path.Combine(temporary,"index.html"));
                Stamp(temporary);Need(firstHtml==File.ReadAllText(Path.Combine(temporary,"index.html")),"Content URL stamping is not idempotent");
                File.WriteAllText(Path.Combine(temporary,"Build/unity.data.unityweb"),"changed scene geometry");
                JObject next=Stamp(temporary);string nextHtml=File.ReadAllText(Path.Combine(temporary,"index.html"));
                foreach(var file in ((JObject)first["files"]).Properties())
                {
                    bool same=JToken.DeepEquals(file.Value,next["files"][file.Name]);
                    Need(same==(file.Name!="unity.data.unityweb"),"Payload-specific cache invalidation failed: "+file.Name);
                    Need(nextHtml.Contains("/"+file.Name+"?v="+next["files"][file.Name]),"Versioned payload reference absent");
                }
                Need(!nextHtml.Contains("old-codec")&&!nextHtml.Contains(first["files"]["unity.data.unityweb"].Value<string>()),"Stale payload identity retained");
                string output=Environment.GetEnvironmentVariable("ROA_WEBGL_STAGING_OUTPUT");
                Need(!string.IsNullOrWhiteSpace(output),"Explicit staged output required");
                string receiptPath=Path.GetFullPath("Logs/staged-webgl-review-build.json");
                var receipt=JObject.Parse(File.ReadAllText(receiptPath));
                Need(receipt.Value<string>("result")=="Succeeded"&&Path.GetFullPath(receipt.Value<string>("output"))==Path.GetFullPath(output)
                    &&receipt.Value<string>("clientSourceHash")==receipt.Value<string>("clientSourceHashAtFinish"),"Unchanged successful staged build required");
                JObject actual=Stamp(output);receipt["contentVersions"]=actual.DeepClone();File.WriteAllText(receiptPath,receipt.ToString());
                actual["behavioralFixture"]="PASS: changed data invalidates only its URL; repeat stamping is stable";
                File.WriteAllText(Path.GetFullPath("Logs/webgl-content-versions-probe.json"),actual.ToString());
                Debug.Log("[ROA WEBGL CONTENT VERSIONS] PASS: delivered payload hashes, targeted invalidation and stable reapplication");
                if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally
            {
                string parent=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(Path.GetFullPath(temporary).StartsWith(parent,StringComparison.OrdinalIgnoreCase)&&Directory.Exists(temporary))Directory.Delete(temporary,true);
            }
        }
    }
}
#endif
