#if UNITY_EDITOR
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Lossless repack of a verified saved source and its existing V4 index; no bucket regeneration.</summary>
    public static class RoaWorldMapPackedHeightIndexBaker
    {
        public sealed class Result
        {
            public byte[] Bytes;
            public string GeometryFingerprint, PayloadFingerprint;
        }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static byte[] PayloadHash(byte[] bytes)
        {
            using var sha = SHA256.Create();
            using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
            stream.Write(bytes, 0, 40); stream.Write(new byte[32], 0, 32); stream.Write(bytes, 72, bytes.Length - 72);
            stream.FlushFinalBlock(); return sha.Hash;
        }
        public static void ValidatePayload(byte[] bytes)
        {
            if (bytes == null || bytes.Length < (RoaWorldMapPackedHeightIndex.PackedHeaderWords + RoaWorldMapMeshHeightIndex.HeaderWords) * 4 || bytes.Length % 4 != 0)
                throw new InvalidOperationException("Invalid packed height payload length.");
            byte[] actual = PayloadHash(bytes);
            for (int i = 0; i < actual.Length; i++) if (bytes[40 + i] != actual[i]) throw new InvalidOperationException("Packed height payload checksum changed.");
        }
        public static Result Bake(Mesh source, TextAsset verifiedV4, string fingerprint)
        {
            if (!BitConverter.IsLittleEndian) throw new NotSupportedException("Packed height index requires little-endian data.");
            if (source == null || verifiedV4 == null) throw new ArgumentNullException(source == null ? nameof(source) : nameof(verifiedV4));
            // This checks full semantic geometry and the full existing V4 checksum.
            // Unlike the runtime open, the exporter is allowed to scan all bytes.
            RoaWorldMapMeshHeightIndexBaker.ValidateForBuild(source, verifiedV4, fingerprint);
            var layout = RoaWorldMapMeshHeightIndex.Describe(source);
            var original = verifiedV4.GetData<byte>();
            long positionStart = RoaWorldMapPackedHeightIndex.PackedHeaderWords;
            long triangleStart = positionStart + (long)layout.VertexCount * 3;
            long originalStart = triangleStart + layout.IndexCount;
            long wordCount = originalStart + original.Length / 4;
            if (original.Length % 4 != 0 || wordCount * 4 > RoaWorldMapPackedHeightIndex.MaximumIndexBytes || wordCount > int.MaxValue)
                throw new InvalidOperationException("The complete packed source cannot fit the 64 MiB reader admission budget.");
            byte[] bytes = new byte[checked((int)(wordCount * 4))];
            var words = MemoryMarshal.Cast<byte, int>(bytes.AsSpan());
            words[0] = RoaWorldMapPackedHeightIndex.PackedMagic; words[1] = RoaWorldMapPackedHeightIndex.PackedVersion; words[2] = (int)wordCount;
            words[3] = (int)originalStart; words[4] = original.Length / 4; words[5] = (int)positionStart; words[6] = layout.VertexCount;
            words[7] = (int)triangleStart; words[8] = layout.IndexCount;
            using (var lease = Mesh.AcquireReadOnlyMeshData(source))
            {
                var data = lease[0]; var vertices = data.GetVertexData<float>(layout.PositionStream);
                var indices16 = layout.IndexFormat == IndexFormat.UInt16 ? data.GetIndexData<ushort>() : default;
                var indices32 = layout.IndexFormat == IndexFormat.UInt32 ? data.GetIndexData<uint>() : default;
                for (int i = 0; i < layout.VertexCount; i++)
                {
                    int from = checked((i * layout.PositionStride + layout.PositionOffset) / 4), to = (int)positionStart + i * 3;
                    for (int axis = 0; axis < 3; axis++)
                    {
                        float value = vertices[from + axis];
                        if (!RoaWorldMapMeshHeightIndex.Finite(value)) throw new InvalidOperationException("Nonfinite packed source position.");
                        words[to + axis] = BitConverter.SingleToInt32Bits(value);
                    }
                }
                int write = (int)triangleStart;
                foreach (var sub in layout.SubMeshes)
                {
                    int capacity = layout.IndexFormat == IndexFormat.UInt16 ? indices16.Length : indices32.Length;
                    if ((long)sub.IndexStart + sub.IndexCount > capacity) throw new InvalidOperationException("Packed source submesh exceeds index data.");
                    for (int i = 0; i < sub.IndexCount; i++)
                    {
                        int at = sub.IndexStart + i;
                        int absolute = checked((int)(layout.IndexFormat == IndexFormat.UInt16 ? indices16[at] : indices32[at]) + sub.BaseVertex);
                        if ((uint)absolute >= (uint)layout.VertexCount) throw new InvalidOperationException("Packed source triangle references an invalid vertex.");
                        words[write++] = absolute;
                    }
                }
                if (write != originalStart) throw new InvalidOperationException("Incomplete packed source index stream.");
            }
            NativeArray<byte>.Copy(original, 0, bytes, checked((int)(originalStart * 4)), original.Length);
            byte[] payload = PayloadHash(bytes); Buffer.BlockCopy(payload, 0, bytes, 40, payload.Length);
            ValidatePayload(bytes);
            return new Result { Bytes = bytes, GeometryFingerprint = fingerprint, PayloadFingerprint = Hex(payload) };
        }
    }
}
#endif
