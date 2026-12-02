using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Verify frozen player content while allowing new IL2CPP bootstrap metadata.</summary>
    public static class RoaWebGlPlayerData
    {
        private sealed class Entry{public string Name;public long Offset,Length;}
        private static readonly HashSet<string> ScriptMetadata=new HashSet<string>(StringComparer.Ordinal)
        {"RuntimeInitializeOnLoads.json","boot.config","Il2CppData/Metadata/global-metadata.dat"};

        public static JArray Entries(string path)
        {
            using(var file=File.OpenRead(path))
            using(var gzip=new GZipStream(file,CompressionMode.Decompress))
            using(var reader=new BinaryReader(gzip,Encoding.UTF8))
            {
                if(Encoding.ASCII.GetString(reader.ReadBytes(16))!="UnityWebData1.0\0")throw new InvalidDataException("Unknown Unity player data archive.");
                long headerEnd=reader.ReadUInt32(),position=20;
                if(headerEnd<20||headerEnd>1024*1024)throw new InvalidDataException("Invalid Unity player data header.");
                var entries=new List<Entry>();
                while(position<headerEnd)
                {
                    long offset=reader.ReadUInt32(),length=reader.ReadUInt32();int nameLength=checked((int)reader.ReadUInt32());
                    if(nameLength<1||nameLength>headerEnd-position-12)throw new InvalidDataException("Invalid Unity player entry.");
                    byte[] name=reader.ReadBytes(nameLength);if(name.Length!=nameLength)throw new EndOfStreamException();
                    entries.Add(new Entry{Name=Encoding.UTF8.GetString(name),Offset=offset,Length=length});position+=12+nameLength;
                }
                if(position!=headerEnd||entries.Select(e=>e.Name).Distinct(StringComparer.Ordinal).Count()!=entries.Count)throw new InvalidDataException("Invalid Unity player entry table.");
                byte[] buffer=new byte[64*1024];var result=new JArray();
                foreach(var entry in entries.OrderBy(e=>e.Offset))
                {
                    if(entry.Offset<position)throw new InvalidDataException("Overlapping Unity player entries.");
                    while(position<entry.Offset){int n=gzip.Read(buffer,0,(int)Math.Min(buffer.Length,entry.Offset-position));if(n==0)throw new EndOfStreamException();position+=n;}
                    using(var sha=SHA256.Create())
                    {
                        long remaining=entry.Length;
                        while(remaining>0){int n=gzip.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));if(n==0)throw new EndOfStreamException();sha.TransformBlock(buffer,0,n,buffer,0);remaining-=n;position+=n;}
                        sha.TransformFinalBlock(Array.Empty<byte>(),0,0);
                        result.Add(new JObject{["name"]=entry.Name,["length"]=entry.Length,["sha256"]=BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant()});
                    }
                }
                if(gzip.ReadByte()!=-1)throw new InvalidDataException("Trailing Unity player data.");
                return result;
            }
        }

        public static JArray VerifyScriptsOnly(JArray before,JArray after)
        {
            var previous=before.Cast<JObject>().ToDictionary(e=>(string)e["name"],StringComparer.Ordinal);
            var current=after.Cast<JObject>().ToDictionary(e=>(string)e["name"],StringComparer.Ordinal);
            if(!previous.Keys.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(current.Keys.OrderBy(x=>x,StringComparer.Ordinal)))throw new InvalidDataException("Scripts-only build changed player content entries.");
            var changed=new JArray();
            foreach(var name in previous.Keys)
            {
                if((long)previous[name]["length"]==(long)current[name]["length"]&&(string)previous[name]["sha256"]==(string)current[name]["sha256"])continue;
                if(!ScriptMetadata.Contains(name))throw new InvalidDataException("Scripts-only build changed frozen player content: "+name);
                changed.Add(name);
            }
            if(!previous.ContainsKey("data.unity3d"))throw new InvalidDataException("Missing prepared scene archive.");
            return changed;
        }

        public static void VerifyGuardBehavior()
        {
            var before=new JArray(new JObject{["name"]="data.unity3d",["length"]=10,["sha256"]="scene"},
                new JObject{["name"]="RuntimeInitializeOnLoads.json",["length"]=5,["sha256"]="old"});
            var metadata=(JArray)before.DeepClone();metadata[1]["sha256"]="new";
            if(VerifyScriptsOnly(before,metadata).Count!=1)throw new InvalidOperationException("Script bootstrap update was rejected.");
            void MustReject(JArray changed)
            {
                try{VerifyScriptsOnly(before,changed);}
                catch(InvalidDataException){return;}
                throw new InvalidOperationException("Frozen player content mutation was accepted.");
            }
            var scene=(JArray)metadata.DeepClone();scene[0]["sha256"]="changed scene";MustReject(scene);
            var missing=(JArray)metadata.DeepClone();missing.RemoveAt(0);MustReject(missing);
            var added=(JArray)metadata.DeepClone();added.Add(new JObject{["name"]="extra.asset",["length"]=1,["sha256"]="added"});MustReject(added);
        }
    }
}
