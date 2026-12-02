#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Partition saved triangle streams without changing any expanded vertex attribute byte.</summary>
    public static class RoaWorldMapExactRenderChunkBaker
    {
        public const long MaximumChunkRawBytes = 2L * 1024 * 1024;
        public sealed class Chunk
        {
            public Mesh Mesh;
            public int SubMesh, FirstTriangle, TriangleCount;
            public long RawBytes;
        }
        public static List<Chunk> Bake(Mesh source)
        {
            if (source == null || source.vertexCount == 0 || source.blendShapeCount != 0 || source.bindposes.Length != 0)
                throw new InvalidOperationException("Exact render slicing requires a non-skinned static saved mesh.");
            var attributes = source.GetVertexAttributes(); int streams = source.vertexBufferCount;
            if (streams < 1 || attributes.Length < 1) throw new InvalidOperationException("No saved vertex records to partition.");
            var strides = new int[streams]; int sumStride = 0;
            for (int i = 0; i < streams; i++) { strides[i] = source.GetVertexBufferStride(i); sumStride = checked(sumStride + strides[i]); }
            int maximumTriangles = Math.Min(8192, checked((int)(MaximumChunkRawBytes / (sumStride * 3L + 6))));
            if (maximumTriangles < 1) throw new InvalidOperationException("A single triangle exceeds render integration admission.");
            var result = new List<Chunk>();
            try
            {
                using var lease = MeshUtility.AcquireReadOnlyMeshData(source); var input = lease[0];
                var vertices = new NativeArray<byte>[streams];
                for (int i = 0; i < streams; i++) vertices[i] = input.GetVertexData<byte>(i);
                var indices16 = source.indexFormat == IndexFormat.UInt16 ? input.GetIndexData<ushort>() : default;
                var indices32 = source.indexFormat == IndexFormat.UInt32 ? input.GetIndexData<uint>() : default;
                for (int subIndex = 0; subIndex < source.subMeshCount; subIndex++)
                {
                    var sub = source.GetSubMesh(subIndex);
                    if (sub.topology != MeshTopology.Triangles || sub.indexCount < 0 || sub.indexCount % 3 != 0 || sub.baseVertex < 0)
                        throw new InvalidOperationException("Exact render slicing requires valid saved triangle submeshes.");
                    for (int first = 0; first < sub.indexCount / 3; first += maximumTriangles)
                    {
                        int triangles = Math.Min(maximumTriangles, sub.indexCount / 3 - first);
                        var remap = new Dictionary<int, ushort>(); var originals = new List<int>(); var indices = new ushort[triangles * 3];
                        for (int i = 0; i < indices.Length; i++)
                        {
                            int index = checked(sub.indexStart + first * 3 + i);
                            int absolute = checked((int)(source.indexFormat == IndexFormat.UInt16 ? indices16[index] : indices32[index]) + sub.baseVertex);
                            if ((uint)absolute >= (uint)source.vertexCount) throw new InvalidOperationException("Invalid saved render triangle index.");
                            if (!remap.TryGetValue(absolute, out ushort local))
                            { local = checked((ushort)originals.Count); remap.Add(absolute, local); originals.Add(absolute); }
                            indices[i] = local;
                        }
                        var mesh = new Mesh { name = source.name + "_sub" + subIndex + "_tri" + first };
                        try
                        {
                            mesh.SetVertexBufferParams(originals.Count, attributes);
                            for (int stream = 0; stream < streams; stream++)
                            {
                                if (mesh.GetVertexBufferStride(stream) != strides[stream]) throw new InvalidOperationException("Partitioned vertex stream stride changed.");
                                foreach (var attribute in attributes.Where(attribute => attribute.stream == stream))
                                    if (mesh.GetVertexAttributeOffset(attribute.attribute) != source.GetVertexAttributeOffset(attribute.attribute))
                                        throw new InvalidOperationException("Partitioned vertex attribute layout changed.");
                                int stride = strides[stream]; var bytes = new byte[checked(originals.Count * stride)];
                                // Preserve encounter/remap order. Copy only maximal source-index
                                // runs; each run includes the COMPLETE opaque records and padding.
                                for (int runFirst = 0; runFirst < originals.Count;)
                                {
                                    int runEnd = runFirst + 1;
                                    while (runEnd < originals.Count && (long)originals[runEnd] == (long)originals[runEnd - 1] + 1) runEnd++;
                                    NativeArray<byte>.Copy(vertices[stream], checked(originals[runFirst] * stride),
                                        bytes, checked(runFirst * stride), checked((runEnd - runFirst) * stride));
                                    runFirst = runEnd;
                                }
                                mesh.SetVertexBufferData(bytes, 0, 0, bytes.Length, stream, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                            }
                            mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
                            mesh.SetIndexBufferData(indices, 0, 0, indices.Length, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                            mesh.subMeshCount = 1;
                            mesh.SetSubMesh(0, new SubMeshDescriptor(0, indices.Length, MeshTopology.Triangles)
                            { baseVertex = 0, firstVertex = 0, vertexCount = originals.Count, bounds = source.bounds },
                                MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                            // Preserve original conservative culling, including faces with
                            // shader displacement. Never shrink source bounds heuristically.
                            mesh.bounds = source.bounds;
                            long rawBytes = (long)originals.Count * sumStride + indices.Length * 2L;
                            if (rawBytes > MaximumChunkRawBytes) throw new InvalidOperationException("Exact chunk exceeded raw integration admission.");
                            VerifyExpanded(source, mesh, subIndex, first, triangles);
                            result.Add(new Chunk { Mesh = mesh, SubMesh = subIndex, FirstTriangle = first, TriangleCount = triangles, RawBytes = rawBytes });
                        }
                        catch { UnityEngine.Object.DestroyImmediate(mesh); throw; }
                    }
                }
                return result;
            }
            catch { foreach (var chunk in result) if (chunk.Mesh != null) UnityEngine.Object.DestroyImmediate(chunk.Mesh); throw; }
        }
        /// <summary>Compare complete expanded triangle records, not only xyz or a vertex-count proxy.</summary>
        public static void VerifyExpanded(Mesh source, Mesh candidate, int subIndex, int firstTriangle, int triangleCount)
        {
            var expected = source.GetVertexAttributes(); var actual = candidate.GetVertexAttributes();
            if (!expected.SequenceEqual(actual) || source.vertexBufferCount != candidate.vertexBufferCount)
                throw new InvalidOperationException("Exact render chunk attribute declaration changed.");
            using var leases = MeshUtility.AcquireReadOnlyMeshData(new[] { source, candidate }); var a = leases[0]; var b = leases[1];
            var source16 = source.indexFormat == IndexFormat.UInt16 ? a.GetIndexData<ushort>() : default;
            var source32 = source.indexFormat == IndexFormat.UInt32 ? a.GetIndexData<uint>() : default;
            var target16 = candidate.indexFormat == IndexFormat.UInt16 ? b.GetIndexData<ushort>() : default;
            var target32 = candidate.indexFormat == IndexFormat.UInt32 ? b.GetIndexData<uint>() : default;
            var sub = source.GetSubMesh(subIndex); var target = candidate.GetSubMesh(0);
            if (candidate.subMeshCount != 1 || target.indexCount != triangleCount * 3 || target.topology != MeshTopology.Triangles)
                throw new InvalidOperationException("Exact render chunk primitive count changed.");
            for (int stream = 0; stream < source.vertexBufferCount; stream++)
            {
                int stride = source.GetVertexBufferStride(stream);
                if (candidate.GetVertexBufferStride(stream) != stride) throw new InvalidOperationException("Exact render chunk stride changed.");
                var input = a.GetVertexData<byte>(stream); var output = b.GetVertexData<byte>(stream);
                // Reinterpret borrowed views once per stream, never per corner. Integer
                // equality compares every bit (including NaN payloads and padding).
                bool wordRecords = stride % 4 == 0 && input.Length % 4 == 0 && output.Length % 4 == 0;
                var inputWords = wordRecords ? input.Reinterpret<uint>(1) : default;
                var outputWords = wordRecords ? output.Reinterpret<uint>(1) : default;
                int wordsPerRecord = stride / 4;
                for (int corner = 0; corner < triangleCount * 3; corner++)
                {
                    int from = sub.indexStart + firstTriangle * 3 + corner, to = target.indexStart + corner;
                    int sourceVertex = checked((int)(source.indexFormat == IndexFormat.UInt16 ? source16[from] : source32[from]) + sub.baseVertex);
                    int targetVertex = checked((int)(candidate.indexFormat == IndexFormat.UInt16 ? target16[to] : target32[to]) + target.baseVertex);
                    if (wordRecords)
                    {
                        int sourceWord = checked(sourceVertex * wordsPerRecord), targetWord = checked(targetVertex * wordsPerRecord);
                        for (int offset = 0; offset < wordsPerRecord; offset++)
                            if (inputWords[sourceWord + offset] != outputWords[targetWord + offset])
                                throw new InvalidOperationException("Expanded render vertex record changed at triangle " + (firstTriangle + corner / 3) + ".");
                    }
                    else
                    {
                        for (int offset = 0; offset < stride; offset++)
                            if (input[sourceVertex * stride + offset] != output[targetVertex * stride + offset])
                                throw new InvalidOperationException("Expanded render vertex record changed at triangle " + (firstTriangle + corner / 3) + ".");
                    }
                }
            }
        }
    }
}
#endif
