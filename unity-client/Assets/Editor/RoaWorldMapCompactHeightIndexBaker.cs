#if UNITY_EDITOR
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using RealmOfAshes.World;
using Unity.Collections;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // DRAFT ONLY. Transcodes a SHA-verified V1 publication without touching its
    // source Mesh, V4 asset, geometry catalog, canonical scene or painted ground.
    public static class RoaWorldMapCompactHeightIndexBaker
    {
        public sealed class Result
        {
            public byte[] Bytes;
            public string GeometryFingerprint, PayloadFingerprint;
            public long PriorBytes, TriangleIntegerSaving, ReferenceIntegerSaving;
        }
        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Compact height bake: " + message); }
        static string Hex(byte[] value) => BitConverter.ToString(value).Replace("-", "").ToLowerInvariant();
        static int Align4(long value)
        { Need(value >= 0 && value <= int.MaxValue - 3, "section overflow"); return (int)((value + 3) & ~3L); }
        static int VarBytes(int value)
        { Need(value >= 0, "negative delta"); int count = 1; while ((value >>= 7) != 0) count++; return count; }
        static byte[] PayloadHash(byte[] bytes)
        {
            Need(bytes != null && bytes.Length >= 160, "short payload");
            using var hash = SHA256.Create(); using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
            stream.Write(bytes, 0, 128); stream.Write(new byte[32], 0, 32); stream.Write(bytes, 160, bytes.Length - 160);
            stream.FlushFinalBlock(); return hash.Hash;
        }
        public static void ValidatePayload(byte[] bytes)
        {
            Need(bytes != null && bytes.Length >= 160 && bytes.Length % 4 == 0
                && bytes.LongLength <= RoaWorldMapPackedHeightIndex.MaximumIndexBytes, "payload byte count");
            var header = MemoryMarshal.Cast<byte, int>(bytes.AsSpan(0, 160));
            Need(header[0] == RoaWorldMapPackedHeightIndex.PackedMagic && header[1] == 2
                && header[2] == bytes.Length && header[3] == 40, "payload version/length");
            byte[] actual = PayloadHash(bytes);
            for (int i = 0; i < 32; i++) Need(bytes[128 + i] == actual[i], "payload SHA changed");
        }
        static void Integer(byte[] bytes, ref int at, int value, int width)
        { Need(value >= 0 && (width == 4 || value < (1 << (width * 8))), "integer does not fit"); for (int b = 0; b < width; b++) bytes[at++] = (byte)((uint)value >> (b * 8)); }
        static void Delta(byte[] bytes, ref int at, int value)
        { do { byte word = (byte)(value & 127); value >>= 7; bytes[at++] = (byte)(word | (value != 0 ? 128 : 0)); } while (value != 0); }
        public static void ValidatePrior(TextAsset prior)
        {
            Need(prior != null, "prior asset absent"); var data = prior.GetData<byte>();
            Need(data.Length >= 288 && data.Length % 4 == 0 && data.Length <= RoaWorldMapPackedHeightIndex.MaximumIndexBytes, "V1 length");
            var words = prior.GetData<int>(); Need(words[0] == RoaWorldMapPackedHeightIndex.PackedMagic && words[1] == 1, "V1 identity");
            byte[] buffer = new byte[Math.Min(65536, data.Length)];
            using var hash = SHA256.Create(); byte[] actual;
            using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            {
                for (int at = 0; at < data.Length; at += buffer.Length)
                {
                    int count = Math.Min(buffer.Length, data.Length - at); NativeArray<byte>.Copy(data, at, buffer, 0, count);
                    for (int i = Math.Max(40, at); i < Math.Min(72, at + count); i++) buffer[i - at] = 0;
                    stream.Write(buffer, 0, count);
                }
                stream.FlushFinalBlock(); actual = hash.Hash;
            }
            for (int i = 0; i < 32; i++) Need(data[40 + i] == actual[i], "V1 payload SHA changed");
        }
        public static Result Transcode(TextAsset prior, string geometryFingerprint)
        {
            Need(BitConverter.IsLittleEndian, "little endian required"); Need(prior != null, "prior payload absent");
            var sourceBytes = prior.GetData<byte>();
            // Same V1 hash semantics, with one bounded 64 KiB work buffer rather
            // than a second full copy of the heavy publication.
            ValidatePrior(prior);
            using var verified = RoaWorldMapPackedHeightIndex.Open(prior, geometryFingerprint);
            var source = prior.GetData<int>();
            Need(source[0] == RoaWorldMapPackedHeightIndex.PackedMagic && source[1] == 1, "only verified V1 can be transcoded");
            int vertices = source[6], indices = source[8], originalAt = source[3];
            int side = source[originalAt + 2], subs = source[originalAt + 6], triangles = source[originalAt + 7];
            int references = source[originalAt + 8], broad = source[originalAt + 30], refWord = source[originalAt + 19];
            int metadataWords = checked(40 + subs * 6), offsetsCount = checked(side * side + 1);
            int offsetWord = checked(originalAt + metadataWords), referencesWord = checked(originalAt + refWord);
            int broadWord = checked(referencesWord + references), boundsWord = checked(broadWord + broad);
            Need(boundsWord + (long)triangles * 2 == source.Length, "V1 terminal sections");
            int indexWidth = RoaWorldMapCompactHeightStorage.Width(vertices), broadWidth = RoaWorldMapCompactHeightStorage.Width(triangles);
            long deltaBytes = 0; int maximum = 0, count = 0;
            for (int bucket = 0; bucket < offsetsCount - 1; bucket++)
            {
                int begin = source[offsetWord + bucket], end = source[offsetWord + bucket + 1], previous = -1;
                Need(begin >= 0 && end >= begin && end <= references, "V1 CSR bounds"); maximum = Math.Max(maximum, end - begin);
                for (int r = begin; r < end; r++)
                {
                    int triangle = source[referencesWord + r];
                    Need(triangle >= 0 && triangle < triangles && triangle > previous, "V1 CSR order/range");
                    deltaBytes += VarBytes(previous < 0 ? triangle : triangle - previous); previous = triangle; count++;
                }
            }
            Need(count == references && deltaBytes <= int.MaxValue, "V1 CSR coverage/size");
            int positionsAt = 160, triangleAt = checked(positionsAt + vertices * 12);
            int metadataAt = Align4(triangleAt + (long)indices * indexWidth);
            int offsetsAt = checked(metadataAt + metadataWords * 4), countsAt = checked(offsetsAt + offsetsCount * 4);
            int referenceAt = checked(countsAt + offsetsCount * 4);
            int broadAt = checked(referenceAt + (int)deltaBytes), boundsAt = Align4(broadAt + (long)broad * broadWidth);
            long total = boundsAt + (long)triangles * 8;
            Need(total <= RoaWorldMapPackedHeightIndex.MaximumIndexBytes && total <= int.MaxValue, "V2 exceeds single-reader policy");
            byte[] bytes = new byte[(int)total]; var header = MemoryMarshal.Cast<byte, int>(bytes.AsSpan(0, 160));
            header[0] = RoaWorldMapPackedHeightIndex.PackedMagic; header[1] = 2; header[2] = bytes.Length; header[3] = 40;
            header[4] = positionsAt; header[5] = vertices; header[6] = triangleAt; header[7] = indices; header[8] = indexWidth;
            header[9] = metadataAt; header[10] = metadataWords; header[11] = offsetsAt; header[12] = offsetsCount;
            header[13] = referenceAt; header[14] = (int)deltaBytes; header[15] = broadAt; header[16] = broad; header[17] = broadWidth;
            header[18] = boundsAt; header[19] = triangles; header[20] = side; header[21] = references; header[22] = maximum; header[23] = countsAt;
            for (int w = 0; w < 8; w++) header[24 + w] = source[originalAt + 20 + w];
            for (int word = 0; word < vertices * 3; word++)
                Need(RoaWorldMapPackedHeightIndex.Finite(BitConverter.Int32BitsToSingle(source[source[5] + word])), "nonfinite position");
            NativeArray<byte>.Copy(sourceBytes, checked(source[5] * 4), bytes, positionsAt, checked(vertices * 12));
            NativeArray<byte>.Copy(sourceBytes, checked(originalAt * 4), bytes, metadataAt, checked(metadataWords * 4));
            NativeArray<byte>.Copy(sourceBytes, checked(boundsWord * 4), bytes, boundsAt, checked(triangles * 8));
            NativeArray<byte>.Copy(sourceBytes, checked(offsetWord * 4), bytes, countsAt, checked(offsetsCount * 4));
            int at = triangleAt;
            for (int i = 0; i < indices; i++)
            { int value = source[source[7] + i]; Need((uint)value < (uint)vertices, "V1 vertex index"); Integer(bytes, ref at, value, indexWidth); }
            var offsets = MemoryMarshal.Cast<byte, int>(bytes.AsSpan(offsetsAt, offsetsCount * 4)); at = referenceAt;
            for (int bucket = 0; bucket < offsetsCount - 1; bucket++)
            {
                offsets[bucket] = at - referenceAt; int previous = -1;
                for (int r = source[offsetWord + bucket]; r < source[offsetWord + bucket + 1]; r++)
                { int value = source[referencesWord + r]; Delta(bytes, ref at, previous < 0 ? value : value - previous); previous = value; }
            }
            offsets[offsetsCount - 1] = at - referenceAt; Need(at == broadAt, "encoded reference length");
            for (int i = 0; i < broad; i++) Integer(bytes, ref at, source[broadWord + i], broadWidth);
            byte[] fingerprint = PayloadHash(bytes); Buffer.BlockCopy(fingerprint, 0, bytes, 128, 32); ValidatePayload(bytes);
            return new Result { Bytes = bytes, GeometryFingerprint = geometryFingerprint, PayloadFingerprint = Hex(fingerprint),
                PriorBytes = sourceBytes.Length, TriangleIntegerSaving = (4L - indexWidth) * indices,
                ReferenceIntegerSaving = references * 4L - deltaBytes + (4L - broadWidth) * broad };
        }
        // Independent reverse representation proof via the runtime decoder. It
        // reconstructs the complete original V1 stream, including its original
        // V4 checksum, all offsets/references/order and every Float32 bit.
        public static byte[] ExpandV1ForProof(TextAsset compact, string geometry)
        {
            var storage = new RoaWorldMapCompactHeightStorage(compact, geometry); var layout = storage.Layout;
            int oldV4Words = storage.MetadataWordForProof(3), originalAt = checked(32 + layout.VertexCount * 3 + layout.IndexCount);
            byte[] bytes = new byte[checked((originalAt + oldV4Words) * 4)]; var words = MemoryMarshal.Cast<byte, int>(bytes.AsSpan());
            words[0] = RoaWorldMapPackedHeightIndex.PackedMagic; words[1] = 1; words[2] = bytes.Length / 4;
            words[3] = originalAt; words[4] = oldV4Words; words[5] = 32; words[6] = layout.VertexCount;
            words[7] = 32 + layout.VertexCount * 3; words[8] = layout.IndexCount;
            for (int i = 0; i < layout.VertexCount; i++)
            { Vector3 v = storage.Vertex(i); int at = 32 + i * 3; words[at] = BitConverter.SingleToInt32Bits(v.x); words[at + 1] = BitConverter.SingleToInt32Bits(v.y); words[at + 2] = BitConverter.SingleToInt32Bits(v.z); }
            for (int i = 0; i < layout.IndexCount; i++) words[words[7] + i] = storage.TriangleIndex(i);
            for (int i = 0; i < storage.MetadataWordCountForProof; i++) words[originalAt + i] = storage.MetadataWordForProof(i);
            int offsetAt = originalAt + storage.MetadataWordCountForProof, referenceAt = originalAt + storage.MetadataWordForProof(19);
            int count = 0, maximum = 0;
            for (int bucket = 0; bucket < storage.Side * storage.Side; bucket++)
            {
                words[offsetAt + bucket] = count; int cursor = storage.Offset(bucket), end = storage.Offset(bucket + 1), previous = -1, begin = count;
                while (cursor < end)
                {
                    Need(count < storage.References && count - begin < layout.TriangleCount, "expanded CSR count overflow");
                    words[referenceAt + count++] = storage.NextReference(ref cursor, end, ref previous);
                }
                Need(cursor == end && count - begin == storage.Count(bucket), "expanded bucket byte/count coverage"); maximum = Math.Max(maximum, count - begin);
            }
            words[offsetAt + storage.Side * storage.Side] = count;
            Need(count == storage.References && maximum == storage.MaximumCandidates, "expanded CSR exact counts");
            int broadAt = referenceAt + count, boundsAt = broadAt + storage.BroadCount;
            for (int i = 0; i < storage.BroadCount; i++) words[broadAt + i] = storage.Broad(i);
            for (int i = 0; i < layout.TriangleCount; i++)
            { words[boundsAt + i * 2] = unchecked((int)storage.Lower(i)); words[boundsAt + i * 2 + 1] = unchecked((int)storage.Upper(i)); }
            // V1 payload fingerprint excludes its own words 10..17.
            using var hash = SHA256.Create(); byte[] fingerprint = hash.ComputeHash(bytes); Buffer.BlockCopy(fingerprint, 0, bytes, 40, 32);
            RoaWorldMapPackedHeightIndexBaker.ValidatePayload(bytes); return bytes;
        }
    }
}
#endif
