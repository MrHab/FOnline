#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Focused DTO ingress/clone/gate behaviour. Actual native geometry is a separate proof.</summary>
    public static class RoaWorldMapPreparedArchitectureAuthoringProbe
    {
        static readonly string H = new string('a', 64), G = new string('b', 32);
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static RoaWorldMapPreparedRenderCatalog.Bundle Bundle(string key, string asset)
            => new RoaWorldMapPreparedRenderCatalog.Bundle { Key = key, File = key + ".bundle", SHA256 = H,
                Crc = uint.MaxValue, Bytes = 1024, NativeReservationBytes = 4096, AssetNames = new[] { asset } };
        static RoaWorldMapPreparedRenderCatalog.Chunk Chunk(string key, string zone)
        {
            string asset = "assets/art/kromka/preparedarchitecture/fixture/" + key + ".prefab";
            return new RoaWorldMapPreparedRenderCatalog.Chunk { Key = key, ZoneId = zone, AssetName = asset,
                Bundle = Bundle(key, asset), SharedKeys = new[] { "shared" }, RawGeometryBytes = 2048,
                NativeReservationBytes = 8192, MapBounds = new[] { 1f, 2f, 3f, 4f, 5f, 6f },
                SourceMeshName = "SectorArchitecture_Fixture", SourcePath = "Assets/Art/Kromka/WorldSectorSurfaces/fixture.asset",
                SourceGuid = G, SourceLocalId = "-8754953453678835060", GeometryFingerprint = H,
                SubMesh = 0, FirstTriangle = 0, TriangleCount = 12 };
        }
        static RoaWorldMapPreparedRenderCatalog.Document Fixture()
            => new RoaWorldMapPreparedRenderCatalog.Document { PublicationId = G, Target = "StandaloneWindows64",
                PublicationKind = RoaWorldMapPreparedRenderCatalog.ProbePublication, SourceSceneSHA256 = H,
                ProducerFingerprint = H, HeightPublicationSHA256 = H, SourceZoneCount = 2,
                Shared = new[] { Bundle("shared", "assets/art/kromka/preparedarchitecture/fixture/shared.mat") },
                Zones = new[] {
                    new RoaWorldMapPreparedRenderCatalog.Zone { Id = "z_15_10", Context = "fixture/context1", MapMin = Vector2.zero,
                        MapMax = new Vector2(20,20), SourceArchitectureMeshes = 1, SourceRawGeometryBytes = 4096 },
                    new RoaWorldMapPreparedRenderCatalog.Zone { Id = "z_10_07", Context = "fixture/context2", MapMin = new Vector2(20,0),
                        MapMax = new Vector2(40,20), SourceArchitectureMeshes = 1, SourceRawGeometryBytes = 4096 } },
                Chunks = new[] { Chunk("c_000000", "z_15_10"), Chunk("c_000001", "z_10_07") } };
        public static JObject Verify()
        {
            var cases = new JArray();
            var document = Fixture(); RoaWorldMapPreparedRenderCatalog.Validate(document);
            string json = JsonUtility.ToJson(document);
            var parsed = RoaWorldMapPreparedRenderCatalog.Parse(json);
            Need(JsonUtility.ToJson(parsed) == json && parsed.Chunks[0].SourceLocalId == "-8754953453678835060"
                && parsed.Chunks[0].Bundle.Crc == uint.MaxValue, "typed parser changed precision-safe source ID or uint CRC");
            cases.Add("typed-field roundtrip preserves signed64 localID string and full UInt32 CRC");
            var frozen = RoaWorldMapPreparedRenderCatalog.Clone(document);
            document.Chunks[0].MapBounds[0] = 99; document.Chunks[0].Bundle.AssetNames[0] = "assets/mutated.prefab";
            document.Chunks[0].SharedKeys[0] = "mutated"; document.Zones[0].Context = "mutated";
            Need(frozen.Chunks[0].MapBounds[0] == 1 && frozen.Chunks[0].Bundle.AssetNames[0] == frozen.Chunks[0].AssetName
                && frozen.Chunks[0].SharedKeys[0] == "shared" && frozen.Zones[0].Context == "fixture/context1", "clone shared mutable arrays with caller");
            Need(frozen.Chunks[0].Bounds.center == new Vector3(1, 2, 3) && frozen.Chunks[0].Bounds.extents == new Vector3(4, 5, 6), "map bounds frame changed");
            cases.Add("deep clone owns all nested arrays and map bounds");
            void Reject(string name, Action<RoaWorldMapPreparedRenderCatalog.Document> mutate, bool production = false)
            {
                var value = Fixture(); mutate(value); bool rejected = false;
                try
                {
                    // Configure/Clone accepts typed caller data too. Check it before
                    // JSON serialization can normalize an unrepresentable infinity.
                    RoaWorldMapPreparedRenderCatalog.Validate(value, production);
                    RoaWorldMapPreparedRenderCatalog.Parse(JsonUtility.ToJson(value), production);
                }
                catch (Exception error) when (error is InvalidOperationException || error is ArgumentException || error is OverflowException) { rejected = true; }
                Need(rejected, "catalog accepted " + name); cases.Add(name);
            }
            Reject("duplicate chunk key", value => value.Chunks[1].Key = value.Chunks[0].Key);
            Reject("duplicate bundle filename", value => value.Chunks[1].Bundle.File = value.Chunks[0].Bundle.File);
            Reject("duplicate shared/chunk bundle key", value => value.Chunks[0].Bundle.Key = "shared");
            Reject("traversing bundle path", value => value.Chunks[0].Bundle.File = "../outside.bundle");
            Reject("foreign shared dependency", value => value.Chunks[0].SharedKeys[0] = "other");
            Reject("duplicate shared dependency", value => value.Chunks[0].SharedKeys = new[] { "shared", "shared" });
            Reject("source localID precision represented as malformed text", value => value.Chunks[0].SourceLocalId = "9.007199254740993e15");
            Reject("unbound prefab asset", value => value.Chunks[0].AssetName = "assets/other.prefab");
            Reject("chunk reservation below compressed+raw", value => value.Chunks[0].NativeReservationBytes = 2048);
            Reject("chunk reservation below bundle ownership", value => value.Chunks[0].Bundle.NativeReservationBytes = 16384);
            Reject("oversized native chunk", value => value.Chunks[0].RawGeometryBytes = RoaWorldMapPreparedRenderCatalog.MaximumChunkRawBytes + 1);
            Reject("negative chunk extents", value => value.Chunks[0].MapBounds[3] = -1);
            Reject("incomplete bounds", value => value.Chunks[0].MapBounds = new float[5]);
            Reject("nonfinite map bounds", value => value.Chunks[0].MapBounds[1] = float.PositiveInfinity);
            Reject("unknown height provenance", value => value.HeightPublicationSHA256 = "missing");
            Reject("missing authored zone", value => value.Zones = new[] { value.Zones[0] });
            Reject("duplicate zone context", value => value.Zones[1].Context = value.Zones[0].Context);
            Reject("two-heavy publication cannot claim far-ready", value => { value.FarReady = true; value.FarPublicationSHA256 = H; });
            Reject("two-heavy fixture cannot pass production gate even with flags", value => {
                value.FarReady = true; value.FarPublicationSHA256 = H; value.BaseSceneSHA256 = H; value.BaseBudgetVerified = true;
                value.BaseRawGeometryBudgetBytes = 4096; value.BaseRawGeometryBytes = 2048;
            }, true);
            Reject("explicit base budget must be respected", value => { value.BaseRawGeometryBudgetBytes = 100; value.BaseRawGeometryBytes = 101; });
            Reject("full publication still requires197 authored zones", value => value.PublicationKind = RoaWorldMapPreparedRenderCatalog.FullPublication);
            return new JObject { ["status"] = "PASS", ["scope"] = "Prepared render manifest typed fields, deep ownership and fail-closed ingress/production gates only",
                ["cases"] = cases, ["caseCount"] = cases.Count, ["nativeBundleOrGeometryExecuted"] = false,
                ["sourceScenesOrAssetsChanged"] = false, ["productionMemoryOrVisualAcceptance"] = false };
        }
    }
}
#endif
