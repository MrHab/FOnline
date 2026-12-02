#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Old full-tree oracle exists only in this owned Editor probe.</summary>
    public static class RoaRuntimeSectorDecodeProbe
    {
        static readonly JsonLoadSettings Strict = new JsonLoadSettings {
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
        };
        static readonly string[] Keys = { "legacyDamRegionalApronBlend", "legacyDamGroundPolicy",
            "legacyDamApronBlend", "bridges", "railInfrastructure", "corridors", "soilGrading", "stvorConcreteTraffic" };
        static readonly MethodInfo Restore = typeof(RoaFiniteRoadFormation).GetMethod("RestorePresence", BindingFlags.NonPublic | BindingFlags.Static);
        static readonly Dictionary<Type, FieldInfo[]> Fields = new Dictionary<Type, FieldInfo[]>();
        const string Empty = "{\"zoneId\":\"decode_presence_fixture\",\"locationId\":\"decode_presence_fixture\",\"width\":320,\"depth\":320,\"gain\":160,\"mapSpan\":20,\"corridors\":[],\"bridges\":[],\"railInfrastructure\":[]}";
        const string Corridor = "{\"id\":\"finite\",\"halfWidth\":3,\"blend\":4,\"points\":[{\"x\":0,\"z\":0},{\"x\":0,\"z\":64}],\"formationEndBlend\":{\"schema\":\"roa.finiteRoadFormationEndBlend.v1\",\"run\":16}}";

        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException("Sector decode probe: " + message); }
        static string Hash(string path) { using (var h = SHA256.Create()) using (var s = File.OpenRead(path)) return Hex(h.ComputeHash(s)); }
        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        static JObject Parse(string json) { using (var r = new JsonTextReader(new StringReader(json))) return JObject.Load(r, Strict); }
        static RoaSectorSurface.Profile FullTreeOracle(string json)
        {
            var profile = JsonUtility.FromJson<RoaSectorSurface.Profile>(json);
            RoaSurveyedSoilGrading.RestoreExactNumbers(profile, json);
            try { Restore.Invoke(null, new object[] { profile, Parse(json) }); }
            catch (TargetInvocationException error) { throw error.InnerException ?? error; }
            return profile;
        }

        sealed class Counts { public long objects, arrays, elements, floats, doubles, strings; }
        static FieldInfo[] PublicFields(Type type)
        {
            if (!Fields.TryGetValue(type, out var fields))
            {
                fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
                Fields.Add(type, fields);
            }
            return fields;
        }
        // Hash all public typed DTO fields without producing another giant JSON
        // string. Float/Double values are written as their IEEE bits. Public
        // nonserialized stvorConcreteTraffic is deliberately included too.
        static void Value(BinaryWriter writer, object value, Type type, Counts counts)
        {
            if (value == null) { writer.Write((byte)0); return; }
            writer.Write((byte)1);
            if (type == typeof(float)) { writer.Write(BitConverter.SingleToInt32Bits((float)value)); counts.floats++; return; }
            if (type == typeof(double)) { writer.Write(BitConverter.DoubleToInt64Bits((double)value)); counts.doubles++; return; }
            if (type == typeof(string)) { var text = (string)value; writer.Write(text.Length); foreach (char c in text) writer.Write((ushort)c); counts.strings++; return; }
            if (type == typeof(bool)) { writer.Write((bool)value); return; }
            if (type == typeof(int)) { writer.Write((int)value); return; }
            if (type == typeof(long)) { writer.Write((long)value); return; }
            if (type == typeof(uint)) { writer.Write((uint)value); return; }
            if (type == typeof(ulong)) { writer.Write((ulong)value); return; }
            if (type.IsArray)
            {
                var rows = (Array)value; writer.Write(rows.Length); counts.arrays++; counts.elements += rows.Length;
                Type element = type.GetElementType(); foreach (var row in rows) Value(writer, row, element, counts);
                return;
            }
            Need(!typeof(UnityEngine.Object).IsAssignableFrom(type), "Unexpected live Unity object in decoded DTO " + type.FullName);
            counts.objects++;
            foreach (var field in PublicFields(type)) Value(writer, field.GetValue(value), field.FieldType, counts);
        }
        static string Digest(Action<BinaryWriter> write)
        {
            using (var hash = SHA256.Create())
            {
                using (var crypto = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
                using (var writer = new BinaryWriter(crypto, Encoding.UTF8, true))
                { write(writer); writer.Flush(); crypto.FlushFinalBlock(); return Hex(hash.Hash); }
            }
        }
        static JObject Fingerprint(RoaSectorSurface.Profile profile)
        {
            var counts = new Counts();
            string digest = Digest(w => Value(w, profile, typeof(RoaSectorSurface.Profile), counts));
            return new JObject { ["allPublicTypedFieldsSHA256"] = digest, ["float32BitValues"] = counts.floats,
                ["float64BitValues"] = counts.doubles, ["objects"] = counts.objects, ["arrays"] = counts.arrays,
                ["arrayElements"] = counts.elements, ["strings"] = counts.strings };
        }
        static JObject ExactCritical(RoaSectorSurface.Profile profile)
        {
            long soilFloat = 0, soilDouble = 0, retainingDouble = 0;
            string digest = Digest(w => {
                var d = profile.soilGrading; w.Write(d != null);
                if (d != null)
                {
                    foreach (float v in d.xs.Concat(d.zs).Concat(new[] { d.frame.width, d.frame.depth, d.frame.gain, d.frame.datum, d.frame.mapMinX, d.frame.mapMinY }))
                    { w.Write(BitConverter.SingleToInt32Bits(v)); soilFloat++; }
                    foreach (double v in d.cutFillDepths.Concat(d.boundaryDepths)) { w.Write(BitConverter.DoubleToInt64Bits(v)); soilDouble++; }
                }
                var rows = profile.solvedDryRoadRetainingMeshes; w.Write(rows?.Length ?? -1);
                if (rows != null) foreach (var row in rows)
                {
                    w.Write(row != null); if (row == null) continue;
                    w.Write(row.id ?? ""); w.Write(row.ownerZoneId ?? "");
                    foreach (double v in new[] { row.requiredCutArea, row.coveredCutArea, row.requiredToeArea, row.coveredToeArea,
                        row.requiredFillArea, row.coveredFillArea, row.surfaceDressingArea })
                    { w.Write(BitConverter.DoubleToInt64Bits(v)); retainingDouble++; }
                }
            });
            return new JObject { ["criticalIEEEBitsSHA256"] = digest, ["soilFloat32Values"] = soilFloat,
                ["soilFloat64Values"] = soilDouble, ["retainingFloat64Values"] = retainingDouble };
        }
        static void CollectProbeGarbage() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        static JObject DecodeAndDigest(string json, bool oracle)
        {
            long allocations = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
            var profile = oracle ? FullTreeOracle(json) : RoaFiniteRoadFormation.DecodeProfile(json);
            timer.Stop(); allocations = GC.GetAllocatedBytesForCurrentThread() - allocations;
            var result = new JObject { ["decodeMs"] = timer.Elapsed.TotalMilliseconds,
                ["managedAllocatedBytesCurrentThread"] = allocations, ["typed"] = Fingerprint(profile), ["critical"] = ExactCritical(profile) };
            return result;
        }
        static void DecodeCase(JArray results, string name, string json, bool reject = false)
        {
            JObject before = null, after = null; Exception oldError = null, newError = null;
            try { before = DecodeAndDigest(json, true); } catch (Exception error) { oldError = error; }
            try { after = DecodeAndDigest(json, false); } catch (Exception error) { newError = error; }
            Need((oldError != null) == reject && (newError != null) == reject, name + " old/new rejection contract differs");
            if (!reject) Need(JToken.DeepEquals(before["typed"], after["typed"]) && JToken.DeepEquals(before["critical"], after["critical"]), name + " typed/IEEE data changed");
            results.Add(new JObject { ["name"] = name, ["status"] = reject ? "PASS_BOTH_REJECTED" : "PASS_TYPED_AND_IEEE_EQUAL" });
        }
        static void RawCase(JArray results, string name, string json, bool reject = false)
        {
            JObject before = null, after = null; Exception oldError = null, newError = null;
            try { before = Parse(json); } catch (Exception error) { oldError = error; }
            try { after = RoaProfilePresenceProjection.Read(json); } catch (Exception error) { newError = error; }
            Need((oldError != null) == reject && (newError != null) == reject, name + " raw strict reader rejection differs");
            if (!reject)
            {
                var selected = new JObject(); foreach (var property in before.Properties()) if (Keys.Contains(property.Name)) selected.Add(property.Name, property.Value.DeepClone());
                Need(JToken.DeepEquals(selected, after), name + " retained raw token tree changed");
            }
            results.Add(new JObject { ["name"] = name, ["status"] = reject ? "PASS_BOTH_RAW_READERS_REJECTED" : "PASS_RAW_PROJECTION_EQUAL",
                ["directProjectionReaderExercised"] = true });
        }
        static JObject Active() { var p = JObject.Parse(Empty); p["corridors"] = new JArray(JObject.Parse(Corridor)); return p; }
        static string Json(JObject value) => value.ToString(Formatting.None);
        static string SoilFixture()
        {
            const int n = 128, side = n + 1;
            var p = JsonUtility.FromJson<RoaSectorSurface.Profile>(Empty); p.terrainSegments = n;
            var d = new RoaSurveyedSoilGrading.Data { schema = RoaSurveyedSoilGrading.Schema, id = "explicit_decode_source", ownerZoneId = p.zoneId, segments = n,
                frame = new RoaSurveyedSoilGrading.Frame { width = p.width, depth = p.depth, gain = p.gain, datum = p.datum, mapMinX = p.mapMinX, mapMinY = p.mapMinY },
                xs = new float[side * side], zs = new float[side], cutFillDepths = new double[side * side], boundaryDepths = new double[4 * n],
                parentSHA256 = new string('a', 64), profileSHA256 = new string('b', 64), fieldSHA256 = new string('c', 64), constraintsSHA256 = new string('d', 64) };
            for (int z = 0; z < side; z++) { d.zs[z] = (z / (float)n - .5f) * p.depth; for (int x = 0; x < side; x++) d.xs[z * side + x] = (x / (float)n - .5f) * p.width; }
            d.cutFillDepths[side * 64 + 64] = .1d; d.cutFillDepths[side * 65 + 65] = Math.PI;
            d.cutFillDepths[0] = BitConverter.Int64BitsToDouble(unchecked((long)0x8000000000000000UL));
            RoaSurveyedSoilGrading.ComputeDigests(d, out d.xzSHA256, out d.boundarySHA256, out d.geometrySHA256);
            p.soilGrading = d; return RoaFiniteRoadFormation.EncodeProfile(p);
        }
        static void SmallCases(JArray results)
        {
            DecodeCase(results, "absent-descriptors", Empty);
            DecodeCase(results, "finite-active", Json(Active()));
            foreach (var value in new JToken[] { JValue.CreateNull(), new JObject(), new JObject { ["schema"] = RoaFiniteRoadFormation.Schema, ["run"] = "16" },
                new JObject { ["schema"] = RoaFiniteRoadFormation.Schema, ["run"] = 16, ["unknown"] = true }, new JObject { ["schema"] = "unknown", ["run"] = 16 } })
            { var p = Active(); p["corridors"][0]["formationEndBlend"] = value; DecodeCase(results, "finite-malformed-" + results.Count, Json(p), true); }
            var emptyAlias = Active(); emptyAlias["corridors"][0]["earthworkPoints"] = new JArray(); DecodeCase(results, "explicit-empty-alias", Json(emptyAlias), true);
            foreach (string schema in new[] { "roa.finiteRailCivilEarthworkTransition.v1", "roa.finiteRailCivilEarthworkTransition.v2" })
            {
                var p = JObject.Parse(Empty); var civil = new JObject { ["schema"] = schema, ["startMetres"] = 10, ["endMetres"] = 20 };
                if (schema.EndsWith("v2", StringComparison.Ordinal)) { civil["fromWeight"] = 0; civil["toWeight"] = 1; }
                p["railInfrastructure"] = new JArray(new JObject { ["id"] = "rail", ["civilEarthworkTransition"] = civil });
                DecodeCase(results, schema, Json(p));
                var bad = (JObject)p.DeepClone(); bad["railInfrastructure"][0]["civilEarthworkTransition"] = JValue.CreateNull(); DecodeCase(results, schema + "-null", Json(bad), true);
                bad = (JObject)p.DeepClone(); bad["railInfrastructure"][0]["civilEarthworkTransition"]["extra"] = true; DecodeCase(results, schema + "-extra", Json(bad), true);
                bad = (JObject)p.DeepClone(); bad["railInfrastructure"][0]["civilEarthworkTransition"]["endMetres"] = 9; DecodeCase(results, schema + "-reversed", Json(bad), true);
            }
            foreach (string descriptor in new[] { "retainedEarthwork", "pavementStructuralSection" })
            { var p = JObject.Parse(Empty); p["bridges"] = new JArray(new JObject { ["id"] = "bridge", [descriptor] = JValue.CreateNull() }); DecodeCase(results, descriptor + "-null", Json(p), true); }
            foreach (string descriptor in new[] { "soilGrading", "stvorConcreteTraffic" })
            { var p = JObject.Parse(Empty); p[descriptor] = JValue.CreateNull(); DecodeCase(results, descriptor + "-null", Json(p), true); }
            var paired = JObject.Parse(Empty); paired["legacyDamGroundPolicy"] = "unknown"; DecodeCase(results, "unpaired-legacy-policy", Json(paired), true);
            var landing = JObject.Parse(Empty); landing["bridges"] = new JArray(new JObject { ["id"] = "bridge", ["dryLandingCorridorIds"] = new JArray() }); DecodeCase(results, "empty-explicit-landing-alias", Json(landing), true);
            string soil = SoilFixture(); DecodeCase(results, "exact-soil-f32-f64-and-signed-zero", soil);
            var decodedSoil = RoaFiniteRoadFormation.DecodeProfile(soil).soilGrading;
            Need(BitConverter.DoubleToInt64Bits(decodedSoil.cutFillDepths[129 * 64 + 64]) == BitConverter.DoubleToInt64Bits(.1d)
                && BitConverter.DoubleToInt64Bits(decodedSoil.cutFillDepths[0]) == long.MinValue, "Original exact soil bits were not preserved");
            var retaining = JObject.Parse(Empty); retaining["solvedDryRoadRetainingMeshes"] = new JArray(new JObject { ["id"] = "retain_fixture", ["ownerZoneId"] = "decode_presence_fixture",
                ["requiredCutArea"] = new JRaw("0.1000000000000000055511151231257827021181583404541015625"), ["coveredCutArea"] = new JRaw("-0") });
            DecodeCase(results, "exact-retaining-header-double", Json(retaining));
            var metric = RoaFiniteRoadFormation.DecodeProfile(Json(retaining)).solvedDryRoadRetainingMeshes[0];
            Need(BitConverter.DoubleToInt64Bits(metric.requiredCutArea) == BitConverter.DoubleToInt64Bits(.1d)
                && BitConverter.DoubleToInt64Bits(metric.coveredCutArea) == long.MinValue, "Retaining exact header bits changed");

            RawCase(results, "raw-comments-and-distinct-objects", "/* before */ {\"surfacePatches\":[{\"x\":1},{\"x\":2}],\"corridors\":[]} // after");
            RawCase(results, "raw-preserve-extra-selected-descriptor", "{\"corridors\":[{\"id\":\"a\",\"formationEndBlend\":{\"schema\":\"x\",\"run\":1,\"extra\":true}}]}");
            RawCase(results, "raw-first-root-boundary", "{\"corridors\":[]} {\"trailing\":true}");
            RawCase(results, "duplicate-root-discarded", "{\"ignored\":1,\"ignored\":2}", true);
            RawCase(results, "duplicate-retained-root", "{\"corridors\":[],\"corridors\":[]}", true);
            RawCase(results, "duplicate-selected-descriptor", "{\"corridors\":[{\"id\":\"a\",\"formationEndBlend\":{\"run\":1,\"run\":2}}]}", true);
            RawCase(results, "duplicate-discarded-patch", "{\"surfacePatches\":[{\"vertices\":[{\"x\":1,\"x\":2}]}]}", true);
            RawCase(results, "duplicate-discarded-escaped-key", "{\"groundLattice\":{\"nested\":{\"x\":1,\"\\u0078\":2}}}", true);
            RawCase(results, "duplicate-discarded-constructor-object", "{\"ignored\":new Ignored({\"x\":1,\"x\":2})}", true);
            RawCase(results, "comment-between-name-and-value", "{\"corridors\":/* value comment */[],\"ignored\":/* skipped value */{\"x\":1}}");
            RawCase(results, "eof-inside-discarded-container", "{\"surfacePatches\":[{\"vertices\":[{\"x\":1}]}", true);
            RawCase(results, "reader-depth64-boundary", "{\"ignored\":" + new string('[', 63) + "0" + new string(']', 63) + "}");
            RawCase(results, "reader-depth65-boundary", "{\"ignored\":" + new string('[', 64) + "0" + new string(']', 64) + "}", true);
            RawCase(results, "malformed-discarded-value", "{\"surfacePatches\":[{\"x\":]}", true);
            RawCase(results, "reader-default-depth", "{\"ignored\":" + new string('[', 70) + "0" + new string(']', 70) + "}", true);
        }

        [MenuItem("Realm of Ashes/Checks/Runtime sector decode projection")]
        public static void RunBatch()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess() || EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer)
                throw new InvalidOperationException("Sector decode probe requires an owned idle Edit session.");
            string project = Directory.GetParent(Application.dataPath).FullName;
            string output = Path.Combine(project, "Library", "RuntimeSectorDecodeProbe", "run_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff"));
            Directory.CreateDirectory(output); string file = Path.Combine(output, "report.json");
            var report = new JObject { ["schema"] = "roa.runtimeSectorDecodeProjectionProbe.v1", ["status"] = "RUNNING_NOT_ACCEPTED",
                ["oracle"] = "Prior full JObject.Load path in Editor only; unchanged native DTO/exact/presence validators shared.", ["runtimeJsonChanged"] = false,
                ["serverStarted"] = false, ["actualProfiles"] = new JArray(), ["focusedCases"] = new JArray(), ["matchingWebGl"] = "NOT_RUN" };
            try
            {
                foreach (string id in new[] { "settlement", "relayStation" })
                {
                    string input = Path.Combine(Application.dataPath, "Resources", "RealmOfAshes", "RuntimeSectors", id + ".json");
                    string beforeHash = Hash(input); string json = File.ReadAllText(input);
                    CollectProbeGarbage(); var baseline = DecodeAndDigest(json, true); CollectProbeGarbage();
                    var current = DecodeAndDigest(json, false);
                    Need(JToken.DeepEquals(baseline["typed"], current["typed"]) && JToken.DeepEquals(baseline["critical"], current["critical"]), id + " complete typed/exact fields differ");
                    Need(Hash(input) == beforeHash, "Actual source changed during probe " + id);
                    ((JArray)report["actualProfiles"]).Add(new JObject { ["id"] = id, ["path"] = input, ["bytes"] = new FileInfo(input).Length,
                        ["sha256"] = beforeHash, ["status"] = "PASS_ALL_TYPED_FIELDS_AND_IEEE_BITS", ["oldFullTree"] = baseline, ["currentProjection"] = current });
                    json = null; CollectProbeGarbage(); File.WriteAllText(file, report.ToString());
                }
                SmallCases((JArray)report["focusedCases"]);
                report["status"] = "PASS_SCOPED_EDITOR_DECODE_PROJECTION";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                Fields.Clear(); CollectProbeGarbage();
                report["cleanup"] = new JObject { ["sceneOrProjectSettingsChanged"] = false, ["temporaryAssetsCreated"] = false,
                    ["runtimeProfilesOrJsonModified"] = false, ["probeOnlyGarbageCollection"] = true };
                report["measurementLimits"] = "Decode allocation is managed current-thread total, not peak/native-arena/RSS. Reflection fingerprints and forced GC are probe-only, never player acceptance.";
                File.WriteAllText(file, report.ToString());
                Debug.Log("[SECTOR DECODE PROJECTION] " + report["status"] + " " + file);
                if (Application.isBatchMode) EditorApplication.Exit(report["status"].ToString() == "PASS_SCOPED_EDITOR_DECODE_PROJECTION" ? 0 : 1);
            }
        }
    }
}
#endif
