using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Position, topology and UV copies for imported meshes that discard CPU geometry.</summary>
    public static class RoaCutawayGeometryCatalog
    {
        public const int Magic = 0x32474352; // RCG2
        private const int PositionOnlyMagic = 0x31474352; // RCG1
        private static bool _hasUv;
        private static byte[] _packed;
        private static Dictionary<ulong, (int offset, int length)> _entries;

#if UNITY_EDITOR
        public static void ResetEditorCache()
        {
            _entries = null;
            _packed = null;
        }
#endif

        // The baker checks uniqueness against actual positions and indices.
        // Only metadata available for non-readable meshes participates in this key.
        public static ulong Signature(Mesh source)
        {
            ulong hash = 14695981039346656037UL;
            void Add(uint value) => hash = unchecked((hash ^ value) * 1099511628211UL);
            void AddVector(Vector3 value)
            {
                Add((uint)BitConverter.SingleToInt32Bits(value.x == 0f ? 0f : value.x));
                Add((uint)BitConverter.SingleToInt32Bits(value.y == 0f ? 0f : value.y));
                Add((uint)BitConverter.SingleToInt32Bits(value.z == 0f ? 0f : value.z));
            }
            foreach (char c in source.name) Add(c);
            Add((uint)source.vertexCount);
            AddVector(source.bounds.center);
            AddVector(source.bounds.extents);
            Add((uint)source.subMeshCount);
            for (int submesh = 0; submesh < source.subMeshCount; ++submesh)
            {
                Add(source.GetIndexCount(submesh));
                Add((uint)source.GetTopology(submesh));
            }
            return hash;
        }

        public static bool TryRead(Mesh source, out Vector3[] positions, out int[][] submeshes)
            => TryRead(source, out positions, out submeshes, out _);

        public static bool TryRead(Mesh source, out Vector3[] positions, out int[][] submeshes, out Vector2[] uv)
        {
            positions = null;
            submeshes = null;
            uv = null;
            if (_entries == null) Load();
            if (_entries.Count == 0 || !_entries.TryGetValue(Signature(source), out var range)) return false;
            using var slice = new MemoryStream(_packed, range.offset, range.length, false);
            using var data = new DeflateStream(slice, CompressionMode.Decompress);
            using var reader = new BinaryReader(data);
            positions = new Vector3[source.vertexCount];
            for (int i = 0; i < positions.Length; ++i)
                positions[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            submeshes = new int[source.subMeshCount][];
            for (int part = 0; part < submeshes.Length; ++part)
            {
                if (source.GetTopology(part) != MeshTopology.Triangles) continue;
                var triangles = new int[checked((int)source.GetIndexCount(part))];
                for (int i = 0; i < triangles.Length; ++i) triangles[i] = reader.ReadInt32();
                submeshes[part] = triangles;
            }
            if (_hasUv && reader.ReadBoolean())
            {
                uv = new Vector2[positions.Length];
                for (int i = 0; i < uv.Length; ++i)
                    uv[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            }
            return true;
        }

        private static void Load()
        {
            _entries = new Dictionary<ulong, (int, int)>();
            var resource = Resources.Load<TextAsset>("RealmOfAshes/WorldCutawayGeometry");
            if (resource == null) return;
            _packed = resource.bytes;
            Resources.UnloadAsset(resource);
            using var stream = new MemoryStream(_packed, false);
            using var reader = new BinaryReader(stream);
            int magic = reader.ReadInt32();
            if (magic != Magic && magic != PositionOnlyMagic) throw new InvalidDataException("Invalid cutaway geometry catalog.");
            _hasUv = magic == Magic;
            int count = reader.ReadInt32();
            for (int i = 0; i < count; ++i)
            {
                ulong signature = reader.ReadUInt64();
                int length = reader.ReadInt32();
                int offset = checked((int)stream.Position);
                if (length <= 0 || length > stream.Length - offset)
                    throw new InvalidDataException("Invalid cutaway geometry entry.");
                _entries.Add(signature, (offset, length));
                stream.Position = offset + length;
            }
            if (stream.Position != stream.Length) throw new InvalidDataException("Extra cutaway geometry data.");
        }
    }
}
