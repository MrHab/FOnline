using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using RealmOfAshes.World;

namespace RealmOfAshes.EditorTools
{
    public sealed class RoaRuntimeSectorCatalogBuild : IDisposable
    {
        private const string Authoring="Assets/Resources/RealmOfAshes/SectorSurfaces.json";
        private const string Staged="Assets/Art/Kromka/BuildOnlySectorSurfaces.json";
        private const string Folder="Assets/Resources/RealmOfAshes/RuntimeSectors";
        private const string PlayReceipt="Library/RuntimeSectorPlayCatalog.json";
        private static readonly Dictionary<Type,FieldInfo[]> Fields=new Dictionary<Type,FieldInfo[]>();
        [Serializable] private sealed class Catalog { public RoaSectorSurface.Profile[] profiles; }
        public static void RestoreAuthoringCatalog()
        {
            if(!File.Exists(Authoring)&&File.Exists(Staged))Move(Staged,Authoring);
            if(!File.Exists(Authoring)||File.Exists(Staged))throw new InvalidOperationException("Sector authoring catalog recovery failed.");
        }
        // Refresh only the generated split documents. Play Mode must never use
        // an older WebGL export, or move the authoring source out of Resources.
        public static void PreparePlayCatalog()
        {
            RestoreAuthoringCatalog();
            string sourceHash=AssetDatabase.GetAssetDependencyHash(Authoring).ToString();
            string runtimeHash=RuntimeFilesHash();
            if(File.Exists(PlayReceipt))
            {
                var receipt=JObject.Parse(File.ReadAllText(PlayReceipt));
                if(receipt.Value<int?>("version")==2 && receipt.Value<string>("source")==sourceHash && receipt.Value<string>("runtime")==runtimeHash)return;
            }
            Directory.CreateDirectory(Folder);
            var headers=new JArray();var ids=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach(string document in RoaSectorProfileSplit.FileDocuments(Authoring))
            {
                var header=RoaSectorProfileSplit.Header(document);string id=header.Value<string>("locationId");
                if(string.IsNullOrEmpty(id)||id.IndexOfAny(new[]{'/','\\'})>=0||!ids.Add(id))throw new InvalidOperationException("Invalid/duplicate runtime sector "+id);
                WriteIfChanged(Folder+"/"+id+".json",document);
                headers.Add(header);
            }
            if(ids.Count==0)throw new InvalidOperationException("Empty sector authoring catalog");
            foreach(string file in Directory.GetFiles(Folder,"*.json"))
                if(Path.GetFileName(file)!="index.json"&&!ids.Contains(Path.GetFileNameWithoutExtension(file)))throw new InvalidOperationException("Unexpected generated runtime sector "+file);
            WriteIfChanged(Folder+"/index.json",new JObject{["profiles"]=headers}.ToString(Formatting.None));
            AssetDatabase.Refresh();
            File.WriteAllText(PlayReceipt,new JObject{["version"]=2,["source"]=sourceHash,["runtime"]=RuntimeFilesHash()}.ToString(Formatting.None));
            Debug.Log("[RUNTIME SECTORS] Refreshed "+ids.Count+" complete Play profiles from the current authoring catalog.");
        }
        private static void WriteIfChanged(string file,string text)
        {
            if (File.Exists(file) && new FileInfo(file).Length == Encoding.UTF8.GetByteCount(text))
            {
                // Some individual profiles are tens of megabytes. Compare in small blocks
                // and preserve the imported file's timestamp when its canonical UTF-8 matches.
                try
                {
                    using (var current = new StreamReader(file, new UTF8Encoding(false, true), false, 16384))
                    {
                        var buffer = new char[8192];
                        int offset = 0;
                        while (offset < text.Length)
                        {
                            int count = current.Read(buffer, 0, Math.Min(buffer.Length, text.Length - offset));
                            if (count == 0 || !text.AsSpan(offset, count).SequenceEqual(buffer.AsSpan(0, count))) break;
                            offset += count;
                        }
                        if (offset == text.Length && current.Read() < 0) return;
                    }
                }
                catch (DecoderFallbackException) { /* Replace an invalid generated file below. */ }
            }
            File.WriteAllText(file, text);
        }
        private static string RuntimeFilesHash()
        {
            if(!Directory.Exists(Folder))return "missing";
            using(var sha=System.Security.Cryptography.SHA256.Create())
            {
                var hashes=new System.Text.StringBuilder();
                foreach(string file in Directory.GetFiles(Folder,"*.json").OrderBy(p=>p,StringComparer.Ordinal))
                    using(var stream=File.OpenRead(file))hashes.Append(Path.GetFileName(file)).Append(':').Append(Convert.ToBase64String(sha.ComputeHash(stream))).Append(';');
                return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(hashes.ToString())));
            }
        }
        // Keep the parameterless entry for existing build callers and reflection.
        public RoaRuntimeSectorCatalogBuild():this(null){}
        // Editor probes can observe bounded phases without changing the player codec.
        public RoaRuntimeSectorCatalogBuild(Action<string,string,int> observe)
        {
            RestoreAuthoringCatalog();
            if(File.Exists(Staged))throw new InvalidOperationException("Unexpected staged sector catalog; preserve it before rebuilding.");
            // One read-only handle prevents the source changing between passes.
            // Close it before AssetDatabase.MoveAsset moves the authoring asset.
            using(var source=new FileStream(Authoring,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                observe?.Invoke("headers-before",null,0);
                var expectedHeaders=ReadHeaders(ReadDocuments(source));
                CheckFiles(Folder,expectedHeaders.Keys);
                observe?.Invoke("headers-after",null,0);
                Directory.CreateDirectory(Folder);
                var written=new HashSet<string>(StringComparer.Ordinal);
                var headers=new JArray();
                foreach(string document in ReadDocuments(source))
                {
                    var header=CheckedHeader(document,expectedHeaders,written);
                    string id=header.Value<string>("locationId");
                    observe?.Invoke("write-before",id,0);
                    WriteIfChanged(Folder+"/"+id+".json",document);
                    headers.Add(header);
                    observe?.Invoke("write-after",id,0);
                }
                CheckCoverage(written,expectedHeaders.Keys,"Generated sector coverage mismatch");
                CheckFiles(Folder,expectedHeaders.Keys);
                WriteIfChanged(Folder+"/index.json",new JObject{["profiles"]=headers}.ToString(Formatting.None));
                observe?.Invoke("refresh-before",null,0);
                AssetDatabase.Refresh();
                observe?.Invoke("refresh-after",null,0);
                var runtime=new RoaRuntimeSectorCatalog();
                var runtimeIds=runtime.Headers.Select(h=>h.locationId).ToArray();
                if(runtimeIds.Length!=expectedHeaders.Count||!new HashSet<string>(runtimeIds,StringComparer.Ordinal).SetEquals(expectedHeaders.Keys))
                    throw new InvalidOperationException("Runtime sector header coverage mismatch");
                int verified=0;
                var seen=new HashSet<string>(StringComparer.Ordinal);
                foreach(string document in ReadDocuments(source))
                {
                    VerifyDocument(runtime,document,expectedHeaders,seen,observe,verified);
                    verified++;
                }
                CheckCoverage(seen,expectedHeaders.Keys,"Runtime sector coverage mismatch");
                CheckFiles(Folder,expectedHeaders.Keys);
                if(verified!=headers.Count||runtime.LoadedCount!=0)throw new InvalidOperationException("Runtime sector coverage mismatch");
                observe?.Invoke("verified",null,verified);
                Debug.Log("[RUNTIME SECTORS] PASS: "+headers.Count+" exact sector profiles; player loads selected profiles lazily.");
            }
            observe?.Invoke("source-closed",null,0);
            Move(Authoring,Staged);
        }
        private static IEnumerable<string> ReadDocuments(FileStream source)
        {
            source.Position=0;
            using(var reader=new StreamReader(source,Encoding.UTF8,true,16384,true))
                foreach(string document in RoaSectorProfileSplit.Documents(reader))yield return document;
        }
        private static Dictionary<string,JObject> ReadHeaders(IEnumerable<string> documents)
        {
            var headers=new Dictionary<string,JObject>(StringComparer.Ordinal);
            var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string document in documents)
            {
                var header=RoaSectorProfileSplit.Header(document);
                string id=Identity(header);
                if(!files.Add(id+".json"))
                    throw new InvalidOperationException("Invalid/duplicate runtime sector "+id);
                headers.Add(id,header);
            }
            if(headers.Count==0)throw new InvalidOperationException("Empty sector authoring catalog");
            return headers;
        }
        private static string Identity(JObject header)
        {
            string id=header.Value<string>("locationId");
            if(string.IsNullOrEmpty(id)||id=="."||id==".."||string.Equals(id,"index",StringComparison.OrdinalIgnoreCase)||
                id.IndexOfAny(new[]{'/','\\'})>=0||id.IndexOfAny(Path.GetInvalidFileNameChars())>=0||id.EndsWith(".",StringComparison.Ordinal)||id.EndsWith(" ",StringComparison.Ordinal))
                throw new InvalidOperationException("Invalid runtime sector filename "+id);
            return id;
        }
        private static void CheckFiles(string folder,IEnumerable<string> ids)
        {
            if(!Directory.Exists(folder))return;
            var files=ids.Select(id=>id+".json").Append("index.json").ToHashSet(StringComparer.Ordinal);
            foreach(string file in Directory.GetFiles(folder,"*.json"))
                if(!files.Contains(Path.GetFileName(file)))throw new InvalidOperationException("Unexpected generated runtime sector file "+file);
        }
        private static JObject CheckedHeader(string document,Dictionary<string,JObject> headers,HashSet<string> seen)
        {
            var header=RoaSectorProfileSplit.Header(document);
            string id=Identity(header);
            if(!headers.TryGetValue(id,out var expected)||!seen.Add(id))
                throw new InvalidOperationException("Invalid/duplicate sector identity "+id);
            if(!JToken.DeepEquals(expected,header))throw new InvalidOperationException("Sector header changed between passes "+id);
            return header;
        }
        private static void CheckCoverage(HashSet<string> seen,IEnumerable<string> expected,string message)
        {
            if(!seen.SetEquals(expected))throw new InvalidOperationException(message);
        }
        private static void VerifyDocument(RoaRuntimeSectorCatalog runtime,string document,Dictionary<string,JObject> headers,HashSet<string> seen,Action<string,string,int> observe,int verified)
        {
            string id=CheckedHeader(document,headers,seen).Value<string>("locationId");
            bool passed=false;
            try
            {
                observe?.Invoke("expected-decode-before",id,verified);
                var expected=RoaFiniteRoadFormation.DecodeProfile(document);
                if(expected.locationId!=id)throw new InvalidOperationException("Expected sector identity mismatch "+id);
                observe?.Invoke("expected-decode-after",id,verified);
                observe?.Invoke("actual-load-before",id,verified);
                var actual=runtime.Find(id);
                observe?.Invoke("actual-load-after",id,verified);
                observe?.Invoke("compare-before",id,verified);
                CompareProfiles(expected,actual);
                var header=runtime.Headers.Single(h=>h.locationId==id);
                if(header.zoneId!=expected.zoneId||header.mapMinX!=expected.mapMinX||header.mapMinY!=expected.mapMinY||header.mapSpan!=expected.mapSpan||header.width!=expected.width||header.depth!=expected.depth||header.gain!=expected.gain||header.datum!=expected.datum)
                    throw new InvalidOperationException("Runtime sector bounds changed "+id);
                passed=true;
                observe?.Invoke("compare-after",id,verified+1);
            }
            finally
            {
                runtime.ReleaseProfiles();
                observe?.Invoke("release-after",id,verified+(passed?1:0));
            }
        }
        private static void CompareProfiles(RoaSectorSurface.Profile expected,RoaSectorSurface.Profile actual)
        {
            if(!SameValue(expected,actual,typeof(RoaSectorSurface.Profile),out string difference))
                throw new InvalidOperationException("Runtime sector data changed "+expected.locationId+": "+difference);
        }
        // Compare each public DTO field directly, including the decoded public
        // NonSerialized stvor descriptor. No second giant JSON string or hash.
        private static bool SameValue(object expected,object actual,Type type,out string difference)
        {
            difference=null;
            if(ReferenceEquals(expected,actual))return true;
            if(expected==null||actual==null){difference="null";return false;}
            if(type==typeof(float))return Scalar(BitConverter.SingleToInt32Bits((float)expected)==BitConverter.SingleToInt32Bits((float)actual),out difference);
            if(type==typeof(double))return Scalar(BitConverter.DoubleToInt64Bits((double)expected)==BitConverter.DoubleToInt64Bits((double)actual),out difference);
            if(type==typeof(string))return Scalar(string.Equals((string)expected,(string)actual,StringComparison.Ordinal),out difference);
            if(type.IsPrimitive||type.IsEnum||type==typeof(decimal))return Scalar(expected.Equals(actual),out difference);
            if(expected.GetType()!=type||actual.GetType()!=type)throw new InvalidOperationException("Unsupported polymorphic sector DTO type "+type.FullName);
            if(type.IsArray)
            {
                // Numeric geometry arrays can contain millions of values. Avoid
                // boxing every primitive through Array.GetValue/reflection.
                if(type==typeof(float[]))return FloatArray((float[])expected,(float[])actual,out difference);
                if(type==typeof(double[]))return DoubleArray((double[])expected,(double[])actual,out difference);
                if(type==typeof(long[]))return PrimitiveArray((long[])expected,(long[])actual,out difference);
                if(type==typeof(int[]))return PrimitiveArray((int[])expected,(int[])actual,out difference);
                if(type==typeof(ulong[]))return PrimitiveArray((ulong[])expected,(ulong[])actual,out difference);
                if(type==typeof(uint[]))return PrimitiveArray((uint[])expected,(uint[])actual,out difference);
                if(type==typeof(short[]))return PrimitiveArray((short[])expected,(short[])actual,out difference);
                if(type==typeof(ushort[]))return PrimitiveArray((ushort[])expected,(ushort[])actual,out difference);
                if(type==typeof(byte[]))return PrimitiveArray((byte[])expected,(byte[])actual,out difference);
                if(type==typeof(sbyte[]))return PrimitiveArray((sbyte[])expected,(sbyte[])actual,out difference);
                if(type==typeof(char[]))return PrimitiveArray((char[])expected,(char[])actual,out difference);
                if(type==typeof(bool[]))return PrimitiveArray((bool[])expected,(bool[])actual,out difference);
                if(type==typeof(string[]))return StringArray((string[])expected,(string[])actual,out difference);
                var left=(Array)expected;var right=(Array)actual;
                if(left.Rank!=1||right.Rank!=1)throw new InvalidOperationException("Unsupported multidimensional sector DTO array");
                if(left.Length!=right.Length){difference="Length";return false;}
                Type element=type.GetElementType();
                for(int i=0;i<left.Length;i++)
                    if(!SameValue(left.GetValue(i),right.GetValue(i),element,out difference)){difference="["+i+"]"+difference;return false;}
                return true;
            }
            if(typeof(UnityEngine.Object).IsAssignableFrom(type))throw new InvalidOperationException("Unexpected live Unity object in decoded sector DTO "+type.FullName);
            if(!Fields.TryGetValue(type,out var fields))
            {
                fields=type.GetFields(BindingFlags.Public|BindingFlags.Instance).OrderBy(f=>f.Name,StringComparer.Ordinal).ToArray();
                Fields.Add(type,fields);
            }
            if(fields.Length==0)throw new InvalidOperationException("Unsupported sector DTO type "+type.FullName);
            foreach(var field in fields)
                if(!SameValue(field.GetValue(expected),field.GetValue(actual),field.FieldType,out difference)){difference="."+field.Name+difference;return false;}
            return true;
        }
        private static bool PrimitiveArray<T>(T[] left,T[] right,out string difference) where T:struct
        {
            difference=null;
            if(left.Length!=right.Length){difference="Length";return false;}
            var equality=EqualityComparer<T>.Default;
            for(int i=0;i<left.Length;i++)if(!equality.Equals(left[i],right[i])){difference="["+i+"] value";return false;}
            return true;
        }
        private static bool FloatArray(float[] left,float[] right,out string difference)
        {
            difference=null;
            if(left.Length!=right.Length){difference="Length";return false;}
            for(int i=0;i<left.Length;i++)if(BitConverter.SingleToInt32Bits(left[i])!=BitConverter.SingleToInt32Bits(right[i])){difference="["+i+"] value";return false;}
            return true;
        }
        private static bool DoubleArray(double[] left,double[] right,out string difference)
        {
            difference=null;
            if(left.Length!=right.Length){difference="Length";return false;}
            for(int i=0;i<left.Length;i++)if(BitConverter.DoubleToInt64Bits(left[i])!=BitConverter.DoubleToInt64Bits(right[i])){difference="["+i+"] value";return false;}
            return true;
        }
        private static bool StringArray(string[] left,string[] right,out string difference)
        {
            difference=null;
            if(left.Length!=right.Length){difference="Length";return false;}
            for(int i=0;i<left.Length;i++)if(!string.Equals(left[i],right[i],StringComparison.Ordinal)){difference="["+i+"] value";return false;}
            return true;
        }
        private static bool Scalar(bool equal,out string difference){difference=equal?null:" value";return equal;}
        private static void Move(string from,string to)
        {
            string error=AssetDatabase.MoveAsset(from,to);
            if(!string.IsNullOrEmpty(error))throw new InvalidOperationException(error);
        }
        public void Dispose()
        {
            if(File.Exists(Staged))Move(Staged,Authoring);
        }
    }
}
