using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Exact saved geometry only. No terrain/mesh/material references or server state.</summary>
    public sealed class RoaWorldMapStaticOverlay : ScriptableObject
    {
        public const int CurrentVersion = 1;
        public const string ResourcePrefix = "RealmOfAshes/WorldMapStaticOverlay-";
        public const string AssetPrefix = "Assets/Resources/RealmOfAshes/WorldMapStaticOverlay-";
        public int Version = CurrentVersion;
        public float WorldWidth, WorldHeight, ZoneKm;
        public bool Mobile;
        public string ProducerFingerprint, InputsFingerprint, SourceFingerprint;
        public Vector3[] Vertices;
        public int[] Indices;
        public Cell[] Cells;

        [Serializable]
        public struct Block
        {
            public int VertexStart, VertexCount, IndexStart, IndexCount;
        }
        [Serializable]
        public sealed class Cell
        {
            public int Col, Row;
            public Block Fill;
            // Stable order: north, west, east, south. Open alternatives contain
            // two independently draped ribbons, exactly as the original oracle.
            public Block[] Closed, Open;
        }

        public static string Role(bool mobile) => mobile ? "mobile" : "desktop";
        public static long CellKey(int col, int row) => ((long)col << 32) | (uint)row;
        public static bool BitsEqual(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Hash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
        public bool Validate(out string reason)
        {
            reason = null;
            if (Version != CurrentVersion || !Finite(WorldWidth) || !Finite(WorldHeight) || !Finite(ZoneKm)
                || WorldWidth < 1 || WorldHeight < 1 || ZoneKm < 1 || !Hash(ProducerFingerprint)
                || !Hash(InputsFingerprint) || !Hash(SourceFingerprint) || Vertices == null || Indices == null
                || Cells == null || Cells.Length == 0 || Cells.Length > 65536 || Vertices.Length > 16000000 || Indices.Length > 64000000)
            { reason = "Invalid static-overlay header."; return false; }
            var keys = new HashSet<long>();
            int vertexCursor = 0, indexCursor = 0;
            foreach (Cell cell in Cells)
            {
                if (cell == null || cell.Col < 0 || cell.Row < 0 || cell.Col >= 1000 || cell.Row >= 1000
                    || !keys.Add(CellKey(cell.Col, cell.Row)) || cell.Closed == null || cell.Open == null
                    || cell.Closed.Length != 4 || cell.Open.Length != 4)
                { reason = "Invalid or duplicate static-overlay cell."; return false; }
                if (!BlockValid(cell.Fill, ref vertexCursor, ref indexCursor))
                { reason = "Invalid static-overlay fill block."; return false; }
                for (int side = 0; side < 4; side++)
                    if (!BlockValid(cell.Closed[side], ref vertexCursor, ref indexCursor)
                        || !BlockValid(cell.Open[side], ref vertexCursor, ref indexCursor))
                    { reason = "Invalid static-overlay border block."; return false; }
            }
            if (vertexCursor != Vertices.Length || indexCursor != Indices.Length)
            { reason = "Unreferenced static-overlay payload."; return false; }
            return true;
        }
        bool BlockValid(Block block, ref int vertexCursor, ref int indexCursor)
        {
            if (block.VertexStart != vertexCursor || block.IndexStart != indexCursor || block.VertexCount < 1
                || block.IndexCount < 3 || block.IndexCount % 3 != 0
                || (long)block.VertexStart + block.VertexCount > Vertices.Length
                || (long)block.IndexStart + block.IndexCount > Indices.Length) return false;
            for (int i = 0; i < block.VertexCount; i++)
            {
                Vector3 v = Vertices[block.VertexStart + i];
                if (!Finite(v.x) || !Finite(v.y) || !Finite(v.z)) return false;
            }
            for (int i = 0; i < block.IndexCount; i++)
            {
                int at = Indices[block.IndexStart + i]; if (at < 0 || at >= block.VertexCount) return false;
            }
            vertexCursor += block.VertexCount; indexCursor += block.IndexCount; return true;
        }
    }
}
