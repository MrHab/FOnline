using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace RealmOfAshes.Game
{
    // Readable, authored copies of licensed meshes whose import deliberately
    // discards the CPU vertex buffer. Loaded only when a corpse needs one.
    public static class RoaCorpseMeshes
    {
        [Serializable] public sealed class Entry { public string key,path; public bool authoring; }
        [Serializable] public sealed class Catalog { public Entry[] entries; }
        static Dictionary<string,string> _paths;
        static Dictionary<string,Entry> _bindings;
        static readonly Dictionary<Mesh,byte[]> Fingerprints=new Dictionary<Mesh,byte[]>();
        public static byte[] Fingerprint(Mesh mesh)
        {
            if(Fingerprints.TryGetValue(mesh,out var cached))return cached;
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))using(var hash=SHA256.Create())
            {
                var vertices=mesh.vertices;writer.Write(vertices.Length);foreach(var v in vertices){writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);}
                var triangles=mesh.triangles;writer.Write(triangles.Length);foreach(int index in triangles)writer.Write(index);
                var bind=mesh.bindposes;writer.Write(bind.Length);foreach(var matrix in bind)for(int r=0;r<4;r++)for(int c=0;c<4;c++)writer.Write(matrix[r,c]);
                writer.Flush();cached=hash.ComputeHash(stream.ToArray());
            }
            if(Fingerprints.Count>=128)Fingerprints.Clear();Fingerprints[mesh]=cached;return cached;
        }
        public static TextAsset Binding(string profile,Mesh source)
        {
            if(_bindings==null)
            {
                _bindings=new Dictionary<string,Entry>();var catalog=Resources.Load<TextAsset>("RealmOfAshes/CorpseBindings/catalog");
                if(catalog!=null)foreach(var entry in JsonUtility.FromJson<Catalog>(catalog.text).entries)_bindings.Add(entry.key,entry);
            }
            if(!_bindings.TryGetValue(profile+"|"+Key(source),out var binding))return null;
            if(binding.authoring)
            {
#if UNITY_EDITOR
                if(!RoaHybridRagdoll.AllowCandidateSkin)return null;
#else
                return null;
#endif
            }
            return Resources.Load<TextAsset>(binding.path);
        }
        public static string Key(Mesh mesh)
        {
            uint hash=2166136261;
            foreach(var matrix in mesh.bindposes)for(int i=0;i<16;i++)
            {
                byte[] bytes=BitConverter.GetBytes(matrix[i]);
                foreach(byte value in bytes)hash=(hash^value)*16777619;
            }
            return mesh.name+"|"+mesh.vertexCount+"|"+mesh.subMeshCount+"|"+hash.ToString("x8");
        }
        public static Mesh Readable(Mesh mesh)
        {
            if(mesh==null || mesh.isReadable)return mesh;
            if(_paths==null)
            {
                _paths=new Dictionary<string,string>();
                var file=Resources.Load<TextAsset>("RealmOfAshes/CorpseMeshes/catalog");
                if(file!=null)foreach(var entry in JsonUtility.FromJson<Catalog>(file.text).entries)_paths.Add(entry.key,entry.path);
            }
            return _paths.TryGetValue(Key(mesh),out string path)?Resources.Load<Mesh>(path):null;
        }
    }
}
