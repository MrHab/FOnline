using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed class RoaMeshDetailCatalog : ScriptableObject
    {
        public const string ResourcePath = "RealmOfAshes/MeshDetails";
        [Serializable] public sealed class Entry { public Mesh Source; public Mesh Far; public Mesh Crowd; }
        public Entry[] Entries = Array.Empty<Entry>();
        private static RoaMeshDetailCatalog _instance;
        private Dictionary<Mesh, Mesh> _far, _original, _crowd;
        public static bool HasCrowdVariant(Mesh mesh)
        {
            Mesh source=Detail(mesh,false);
            return source!=null&&_instance!=null&&_instance._crowd.ContainsKey(source);
        }
        public static Mesh Detail(Mesh mesh, bool reduced, bool crowded=false)
        {
            if (mesh == null) return null;
            if (_instance == null) _instance = Resources.Load<RoaMeshDetailCatalog>(ResourcePath);
            if (_instance == null) return mesh;
            if (_instance._far == null)
            {
                _instance._far = new Dictionary<Mesh, Mesh>(); _instance._original = new Dictionary<Mesh, Mesh>();
                _instance._crowd = new Dictionary<Mesh, Mesh>();
                foreach (Entry entry in _instance.Entries)
                    if (entry.Source != null && entry.Far != null)
                    {
                        _instance._far[entry.Source] = entry.Far; _instance._original[entry.Far] = entry.Source;
                        if(entry.Crowd!=null){_instance._crowd[entry.Source]=entry.Crowd;_instance._original[entry.Crowd]=entry.Source;}
                    }
            }
            if (_instance._original.TryGetValue(mesh, out Mesh source)) mesh = source;
            if(reduced&&crowded&&_instance._crowd.TryGetValue(mesh,out Mesh crowd))return crowd;
            return reduced && _instance._far.TryGetValue(mesh, out Mesh far) ? far : mesh;
        }
    }
}
