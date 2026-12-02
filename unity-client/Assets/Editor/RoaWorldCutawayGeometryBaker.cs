using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldCutawayGeometryBaker
    {
        private const string AssetPath = "Assets/Resources/RealmOfAshes/WorldCutawayGeometry.bytes";

        [MenuItem("Realm of Ashes/Art/Bake world cutaway geometry")]
        public static void Run()
        {
            string directory = Environment.GetEnvironmentVariable("ROA_CUTAWAY_INVENTORY")
                ?? Path.GetFullPath(Path.Combine(Application.dataPath, "../../output/acceptance/world-cutaway"));
            var inventory = JObject.Parse(File.ReadAllText(Path.Combine(directory, "mesh-catalog.json")));
            var records = new SortedDictionary<ulong, byte[]>();
            var sources = new Dictionary<Mesh, ulong>();
            foreach (var file in inventory.Properties().Where(entry => !entry.Value.Value<bool>("readable"))
                         .GroupBy(entry => entry.Value.Value<string>("asset"), StringComparer.Ordinal))
            {
                var meshes = new Dictionary<string, Mesh>(StringComparer.Ordinal);
                foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(file.Key).OfType<Mesh>())
                {
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long id))
                        meshes.Add(guid + ":" + id, mesh);
                }
                foreach (var entry in file)
                {
                    if (!meshes.TryGetValue(entry.Name, out Mesh mesh) || mesh.isReadable)
                        throw new InvalidDataException("Cutaway inventory changed: " + file.Key + "/" + entry.Name);
                    ulong signature = RoaCutawayGeometryCatalog.Signature(mesh);
                    byte[] packed = Pack(mesh);
                    if (records.TryGetValue(signature, out byte[] previous) && !previous.SequenceEqual(packed))
                        throw new InvalidDataException("Ambiguous geometry for imported cutaway mesh " + file.Key + "/" + mesh.name);
                    records[signature] = packed;
                    sources.Add(mesh, signature);
                }
            }
            if (records.Count == 0) throw new InvalidDataException("No non-readable meshes in the world inventory.");
            using var output = new MemoryStream();
            using (var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true))
            {
                writer.Write(RoaCutawayGeometryCatalog.Magic);
                writer.Write(records.Count);
                foreach (var entry in records)
                {
                    writer.Write(entry.Key);
                    writer.Write(entry.Value.Length);
                    writer.Write(entry.Value);
                }
            }
            string project = Path.GetDirectoryName(Application.dataPath);
            string destination = Path.Combine(project, AssetPath);
            byte[] data = output.ToArray();
            if (!File.Exists(destination) || !File.ReadAllBytes(destination).SequenceEqual(data))
            {
                File.WriteAllBytes(destination, data);
                AssetDatabase.ImportAsset(AssetPath, ImportAssetOptions.ForceSynchronousImport);
            }
            RoaCutawayGeometryCatalog.ResetEditorCache();
            foreach (var source in sources)
            {
                if (!RoaCutawayGeometryCatalog.TryRead(source.Key, out Vector3[] positions, out int[][] triangles, out Vector2[] uv)
                    || !records[source.Value].SequenceEqual(Pack(positions, triangles, uv)))
                    throw new InvalidDataException("Catalog decoder changed geometry: " + source.Key.name);
            }
            Debug.Log($"[WORLD CUTAWAY] Baked {records.Count} exact imported meshes, {data.Length} bytes. Verified {sources.Count} meshes through the runtime reader.");
        }

        private static byte[] Pack(Mesh mesh)
        {
            using var snapshots = MeshUtility.AcquireReadOnlyMeshData(mesh);
            var snapshot = snapshots[0];
            using var positions = new NativeArray<Vector3>(snapshot.vertexCount, Allocator.Temp);
            snapshot.GetVertices(positions);
            bool narrow = snapshot.indexFormat == IndexFormat.UInt16;
            var indices16 = narrow ? snapshot.GetIndexData<ushort>() : default;
            var indices32 = narrow ? default : snapshot.GetIndexData<uint>();
            var submeshes = new int[mesh.subMeshCount][];
            for (int part = 0; part < submeshes.Length; ++part)
            {
                var section = snapshot.GetSubMesh(part);
                if (section.topology != MeshTopology.Triangles) continue;
                var triangles = new int[section.indexCount];
                for (int i = 0; i < triangles.Length; ++i)
                {
                    int index = section.indexStart + i;
                    int v = section.baseVertex + (narrow ? indices16[index] : checked((int)indices32[index]));
                    if ((uint)v >= (uint)positions.Length) throw new InvalidDataException("Invalid cutaway mesh index: " + mesh.name);
                    triangles[i] = v;
                }
                submeshes[part] = triangles;
            }
            Vector2[] uv = null;
            if (snapshot.HasVertexAttribute(VertexAttribute.TexCoord0))
            {
                using var coordinates = new NativeArray<Vector2>(snapshot.vertexCount, Allocator.Temp);
                snapshot.GetUVs(0, coordinates);
                uv = coordinates.ToArray();
            }
            return Pack(positions.ToArray(), submeshes, uv);
        }

        private static byte[] Pack(Vector3[] positions, int[][] submeshes, Vector2[] uv)
        {
            using var output = new MemoryStream();
            using (var compression = new DeflateStream(output, System.IO.Compression.CompressionLevel.Optimal, true))
            using (var writer = new BinaryWriter(compression))
            {
                foreach (Vector3 p in positions) { writer.Write(p.x); writer.Write(p.y); writer.Write(p.z); }
                foreach (int[] part in submeshes)
                    if (part != null) foreach (int index in part) writer.Write(index);
                writer.Write(uv != null);
                if (uv != null)
                    foreach (Vector2 coordinate in uv) { writer.Write(coordinate.x); writer.Write(coordinate.y); }
            }
            return output.ToArray();
        }
    }
}
