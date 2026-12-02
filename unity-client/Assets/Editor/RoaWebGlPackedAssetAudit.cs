#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    // Staged outside Assets. Metadata only; no asset loads, player rebuild or payload reads.
    public static class RoaWebGlPackedAssetAudit
    {
        const string SessionKey = "Roa.WebGlPackedAssetAudit";
        const string StrictMode = "strict-current", FailedMode = "measured-failed-player";
        static bool running;

        sealed class Row
        {
            public int packOrdinal;
            public string pack, sourceAssetPath, sourceAssetGUID, localObjectId, type, offsetBytes;
            public decimal packedBytes;
            public bool anonymous;
        }
        sealed class Total
        {
            public string key, path, guid, type;
            public decimal bytes;
            public long objects;
        }
        sealed class Contribution
        {
            public int ordinal;
            public string pack;
            public decimal bytes;
            public long objects;
            public readonly HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        }
        sealed class Source
        {
            public string path, guid;
            public readonly Dictionary<int, Contribution> packs = new Dictionary<int, Contribution>();
        }

        static void Idle()
        {
            if (BuildPipeline.isBuildingPlayer || EditorApplication.isCompiling || EditorApplication.isUpdating
                || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Packed asset export requires idle Edit mode after the build.");
        }
        static string Mode()
        {
            string requested = Environment.GetEnvironmentVariable("ROA_WEBGL_PACKED_AUDIT_MODE");
            if (string.IsNullOrEmpty(requested)) return StrictMode;
            if (requested != StrictMode && requested != FailedMode)
                throw new InvalidOperationException("Unknown ROA_WEBGL_PACKED_AUDIT_MODE; expected strict-current or measured-failed-player.");
            return requested;
        }
        // Only bounded JSON metadata is read; never use this helper for player payloads.
        static byte[] SmallBytes(string path)
        {
            const int maximum = 1024 * 1024;
            if (new FileInfo(path).Length > maximum) throw new BuildFailedException("Metadata exceeds 1 MiB: " + path);
            using (var input = File.OpenRead(path))
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[8192]; int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (memory.Length + count > maximum) throw new BuildFailedException("Metadata grew beyond 1 MiB: " + path);
                    memory.Write(buffer, 0, count);
                }
                return memory.ToArray();
            }
        }
        static string RawHash(byte[] bytes)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
        static JObject Metadata(string path, Dictionary<string, string> dependencies)
        {
            path = Full(path); byte[] bytes = SmallBytes(path);
            dependencies[path] = RawHash(bytes);
            return JObject.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        }
        static bool DigestMatches(JToken token, string hash) => string.Equals(token?.ToString(), hash, StringComparison.Ordinal);
        static JArray OutputStats(string output)
        {
            return new JArray(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories)
                .OrderBy(name => name, StringComparer.Ordinal).Select(filename => {
                    var info = new FileInfo(filename);
                    return new JObject { ["path"] = filename, ["bytes"] = info.Length,
                        ["lastWriteUtc"] = info.LastWriteTimeUtc.ToString("O") };
                }));
        }
        static JObject MeasuredFailure(string directory, string receiptPath, JObject receipt,
            Dictionary<string, string> dependencies)
        {
            string attemptPath = Path.Combine(directory, "webgl-current-actual-browser-attempt.json");
            string deliveryPath = Path.Combine(directory, "webgl-current-full-delivery.json");
            JObject attempt = Metadata(attemptPath, dependencies), delivery = Metadata(deliveryPath, dependencies);
            string measured = receipt["clientSourceHashAtFinish"].ToString();
            if (attempt["schema"]?.ToString() != "roa.currentWebGlActualBrowserAttempt.v1"
                || attempt["status"]?.ToString() != "FAILED_GAME_ENTRY_OUT_OF_MEMORY"
                || !DigestMatches(attempt["clientSourceHash"], measured)
                || !DigestMatches(receipt["clientSourceHash"], measured)
                || !DigestMatches(attempt["build"]?["receipt"]?["sha256"], dependencies[Full(receiptPath)])
                || !SamePath(Path.Combine(directory, attempt["build"]?["receipt"]?["path"]?.ToString() ?? ""), receiptPath)
                || !DigestMatches(attempt["build"]?["delivery"]?["sha256"], dependencies[Full(deliveryPath)])
                || !SamePath(Path.Combine(directory, attempt["build"]?["delivery"]?["path"]?.ToString() ?? ""), deliveryPath)
                || attempt["build"]?["result"]?.ToString() != "Succeeded"
                || attempt["build"]?["errors"]?.Value<long>() != 0 || attempt["build"]?["scenes"]?.Value<int>() != 235
                || attempt["build"]?["inputsIdentical"]?.Value<bool>() != true
                || attempt["build"]?["sectorAuthoringRestored"]?.Value<bool>() != true)
                throw new BuildFailedException("Measured OOM attempt is not linked to these exact full-build receipt/delivery bytes.");
            if (delivery["schema"]?.ToString() != "roa.actualCurrentWebGlDelivery.v1" || delivery["status"]?.ToString() != "PASS"
                || !DigestMatches(delivery["buildReceipt"]?["sha256"], dependencies[Full(receiptPath)])
                || !SamePath(delivery["buildReceipt"]?["path"]?.ToString() ?? "", receiptPath)
                || !DigestMatches(delivery["sourceHash"], measured)
                || !SamePath(delivery["output"]?.ToString() ?? "", receipt["output"].ToString())
                || delivery["inputSnapshotsIdentical"]?.Value<bool>() != true || delivery["enabledScenes"]?.Value<int>() != 235)
                throw new BuildFailedException("Current full-delivery receipt/source/output does not match the measured failed player.");
            JObject before = Metadata(Path.Combine(directory, "webgl-current-full-inputs-before.json"), dependencies);
            JObject after = Metadata(Path.Combine(directory, "webgl-current-full-inputs-after.json"), dependencies);
            if (!DigestMatches(before["clientSourceHash"], measured) || !DigestMatches(after["clientSourceHash"], measured)
                || before["enabledSceneCount"]?.Value<int>() != 235 || after["enabledSceneCount"]?.Value<int>() != 235
                || !JToken.DeepEquals(before["scenes"], after["scenes"]) || !JToken.DeepEquals(before["scenes"], receipt["scenes"])
                || !(before["files"] is JObject files) || files.Count == 0 || !JToken.DeepEquals(files, after["files"])
                || attempt["build"]?["comparedInputFiles"]?.Value<int>() != files.Count
                || after["sectorAuthoringRestored"]?.Value<bool>() != true)
                throw new BuildFailedException("Measured full-build input snapshots differ or do not identify the measured source/scenes.");
            JObject versions = Metadata(Path.Combine(receipt["output"].ToString(), "content-versions.json"), dependencies);
            if (versions["schema"]?.ToString() != "roa.webglContentVersions.v1" || !JToken.DeepEquals(versions, receipt["contentVersions"])
                || !(versions["files"] is JObject manifestFiles) || manifestFiles.Count < 4
                || !(delivery["payloads"] is JArray payloads) || payloads.Count != manifestFiles.Count)
                throw new BuildFailedException("Measured player content manifest/delivery payload list does not match the accepted receipt.");
            string[] roles = { ".loader.js", ".framework.js.", ".wasm.", ".data." };
            if (roles.Any(role => !manifestFiles.Properties().Any(file => role == ".loader.js"
                    ? file.Name.EndsWith(role, StringComparison.Ordinal) : file.Name.Contains(role)))
                || !DigestMatches(delivery["indexSHA256"], versions["indexSHA256"]?.ToString()))
                throw new BuildFailedException("Measured payload manifest is missing a mandatory player role.");
            foreach (JProperty file in manifestFiles.Properties())
            {
                if (Path.GetFileName(file.Name) != file.Name) throw new BuildFailedException("Payload path is not a basename.");
                var matches = payloads.OfType<JObject>().Where(row => row["name"]?.ToString() == file.Name).ToArray();
                string path = Path.Combine(receipt["output"].ToString(), "Build", file.Name);
                if (matches.Length != 1 || !DigestMatches(matches[0]["sha256"], file.Value.ToString())
                    || matches[0]["bytes"]?.Value<long>() != new FileInfo(path).Length)
                    throw new BuildFailedException("Measured payload metadata or current file length differs: " + file.Name);
            }
            return new JObject { ["attemptPath"] = attemptPath, ["attemptStatus"] = attempt["status"],
                ["measuredSourceHash"] = measured, ["receiptExactBytesSha256"] = dependencies[Full(receiptPath)],
                ["deliveryExactBytesSha256"] = dependencies[Full(deliveryPath)], ["inputFilesCompared"] = files.Count,
                ["snapshotFilesIdentical"] = true, ["contentManifestMatches"] = true,
                ["qualification"] = "Historical measured failed player provenance. Payload cryptographic hashes were attested by the linked delivery check; this exporter only reads bounded JSON metadata and stats payload lengths, without rehashing large binaries." };
        }
        static string Full(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        static bool SamePath(string a, string b) => string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);
        // Installed Unity 6000.5 stores UTC ticks as Unspecified, as the staging verifier documents.
        static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();
        static DateTime ReceiptTime(JObject receipt, string key)
        {
            JToken token = receipt[key] ?? throw new BuildFailedException("Missing receipt timestamp: " + key);
            // JObject.Parse normally creates Date tokens: do not erase their UTC kind through ToString().
            return token.Type == JTokenType.Date ? Utc(token.Value<DateTime>())
                : DateTime.Parse(token.Value<string>(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
        }
        static JObject Identity(BuildReport report)
        {
            var s = report.summary;
            return new JObject {
                ["entityId"] = report.GetEntityId().ToString(), ["guid"] = s.guid.ToString(),
                ["platform"] = s.platform.ToString(), ["result"] = s.result.ToString(),
                ["options"] = s.options.ToString(), ["optionsNumeric"] = (long)s.options,
                ["outputPath"] = Full(s.outputPath), ["startedUtc"] = Utc(s.buildStartedAt).ToString("O"),
                ["endedUtc"] = Utc(s.buildEndedAt).ToString("O"), ["totalSize"] = s.totalSize,
                ["totalErrors"] = s.totalErrors, ["totalWarnings"] = s.totalWarnings
            };
        }
        static void Validate(BuildReport report, JObject receipt, string currentSourceHash, string mode)
        {
            Idle();
            if (receipt["result"]?.ToString() != "Succeeded" || receipt["scriptsOnly"]?.Type != JTokenType.Boolean
                || receipt["scriptsOnly"].Value<bool>() || receipt["errors"]?.Value<long>() != 0
                || receipt["buildTarget"]?.ToString() != "WebGL" || string.IsNullOrWhiteSpace(receipt["output"]?.ToString())
                || string.IsNullOrWhiteSpace(receipt["clientSourceHashAtFinish"]?.ToString())
                || !DigestMatches(receipt["clientSourceHash"], receipt["clientSourceHashAtFinish"]?.ToString())
                || receipt["buildReportTargetVerified"]?.Value<bool>() != true
                || !(receipt["scenes"] is JArray scenes) || scenes.Count != 235)
                throw new BuildFailedException("A successful full WebGL receipt with source fingerprint and scenes is required.");
            if (report == null) throw new BuildFailedException("NOT_AVAILABLE: latest BuildReport is missing.");
            var s = report.summary;
            // Current full staging builder explicitly uses None; scripts-only or other options are rejected.
            if (s.platform != BuildTarget.WebGL || s.result != BuildResult.Succeeded || s.totalErrors != 0
                || s.options != BuildOptions.None || !SamePath(s.outputPath, receipt["output"].ToString())
                || receipt["bytes"]?.Value<ulong>() != s.totalSize)
                throw new BuildFailedException("Latest report is not the accepted full WebGL build/output/options.");
            DateTime receiptStart = ReceiptTime(receipt, "startedAt"), receiptEnd = ReceiptTime(receipt, "finishedAt");
            DateTime reportStart = Utc(s.buildStartedAt), reportEnd = Utc(s.buildEndedAt);
            if (receiptEnd < receiptStart || reportEnd < reportStart || reportStart < receiptStart.AddSeconds(-1)
                || reportEnd > receiptEnd.AddSeconds(1) || reportStart > receiptEnd || reportEnd < receiptStart)
                throw new BuildFailedException("Latest report timestamps do not belong to the accepted receipt interval.");
            if (!Directory.Exists(receipt["output"].ToString())
                || mode == StrictMode && currentSourceHash != receipt["clientSourceHashAtFinish"].ToString())
                throw new BuildFailedException("Accepted output is absent or current runtime C# source fingerprint differs.");
        }
        static void Add(Dictionary<string, Total> values, string key, Row row)
        {
            if (!values.TryGetValue(key, out Total value)) values[key] = value = new Total {
                key = key, path = row.sourceAssetPath, guid = row.sourceAssetGUID, type = row.type };
            value.bytes += row.packedBytes; value.objects++;
        }
        static void KeepTop(List<Row> rows, Row row, int count)
        {
            rows.Add(row);
            if (rows.Count <= count) return;
            int least = 0;
            for (int i = 1; i < rows.Count; i++) if (rows[i].packedBytes < rows[least].packedBytes) least = i;
            rows.RemoveAt(least);
        }
        static string ResourceFolder(Row row)
        {
            if (row.anonymous) return "_ANONYMOUS";
            int start = row.sourceAssetPath.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase);
            return start < 0 ? "_NOT_RESOURCES" : string.Join("/", row.sourceAssetPath.Substring(start + 11).Split('/').Take(2));
        }
        static bool RankedPack(string name)
        {
            string file = Path.GetFileName(name.Replace('\\', '/'));
            return file.Equals("resources.assets", StringComparison.OrdinalIgnoreCase)
                || file.StartsWith("resources.assets.", StringComparison.OrdinalIgnoreCase)
                || file.Equals("level1", StringComparison.OrdinalIgnoreCase)
                || file.StartsWith("level1.", StringComparison.OrdinalIgnoreCase);
        }
        static JArray Ranked(Dictionary<string, Total> values, int take, bool source)
        {
            return new JArray(values.Values.OrderByDescending(row => row.bytes).ThenBy(row => row.key, StringComparer.Ordinal)
                .Take(take).Select(row => source ? new JObject { ["sourceAssetPath"] = row.path,
                    ["sourceAssetGUID"] = row.guid, ["type"] = row.type, ["packedBytes"] = row.bytes, ["objects"] = row.objects }
                : new JObject { ["key"] = row.key, ["packedBytes"] = row.bytes, ["objects"] = row.objects }));
        }

        [MenuItem("Realm of Ashes/Checks/Export current WebGL packed assets")]
        public static void ExportLatest()
        {
            Idle();
            string mode = Mode();
            if (running || SessionState.GetBool(SessionKey, false))
                throw new InvalidOperationException("Another packed asset export is active.");
            string project = Full(Path.Combine(Application.dataPath, ".."));
            string directory = Path.Combine(project, "Logs", "game-quality-goal");
            Directory.CreateDirectory(directory);
            string output = Path.Combine(directory, mode == StrictMode ? "webgl-packed-assets-current.json"
                : "webgl-packed-assets-measured-failed-player.json");
            string lockPath = Path.Combine(directory, "webgl-packed-assets.audit-lock");
            string temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            FileStream ownedLock = null;
            try
            {
                ownedLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                running = true; SessionState.SetBool(SessionKey, true);
                string receiptPath = Path.Combine(project, "Logs", "staged-webgl-review-build.json");
                var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                JObject receipt = Metadata(receiptPath, dependencies);
                string currentSourceBefore = RoaWebGlBuild.ClientSourceFingerprint();
                BuildReport report = BuildReport.GetLatestReport();
                Validate(report, receipt, currentSourceBefore, mode);
                JObject measuredFailure = mode == FailedMode ? MeasuredFailure(directory, receiptPath, receipt, dependencies) : null;
                JArray outputStatsBefore = OutputStats(receipt["output"].ToString());
                JObject before = Identity(report);
                var packs = report.packedAssets;
                if (packs == null || packs.Length == 0 || !packs.Any(pack => pack.contents != null && pack.contents.Length > 0))
                    throw new BuildFailedException("NOT_AVAILABLE: latest report has no packed content rows; no source-size fallback.");
                var bySourceType = new Dictionary<string, Total>(StringComparer.Ordinal);
                var byType = new Dictionary<string, Total>(StringComparer.Ordinal);
                var byResource = new Dictionary<string, Total>(StringComparer.Ordinal);
                var sources = new Dictionary<string, Source>(StringComparer.Ordinal);
                var packSummary = new JArray(); var anonymousTop = new List<Row>();
                decimal allPacked = 0, allOverhead = 0, anonymousBytes = 0;
                long objectCount = 0, anonymousCount = 0;
                var serializer = new JsonSerializer();
                using (var text = new StreamWriter(temporary, false, new UTF8Encoding(false)))
                using (var writer = new JsonTextWriter(text) { Formatting = Formatting.None })
                {
                    writer.WriteStartObject();
                    writer.WritePropertyName("schema"); writer.WriteValue("roa.webglPackedAssetAudit.v1");
                    writer.WritePropertyName("status"); writer.WriteValue(mode == StrictMode
                        ? "PASS_METADATA_ATTRIBUTION_ONLY" : "PASS_MEASURED_FAILED_PLAYER_METADATA_ONLY");
                    writer.WritePropertyName("mode"); writer.WriteValue(mode);
                    writer.WritePropertyName("currentRuntimeSourceHash"); writer.WriteValue(currentSourceBefore);
                    writer.WritePropertyName("doesCurrentSourceMatchMeasured"); writer.WriteValue(currentSourceBefore == receipt["clientSourceHashAtFinish"].ToString());
                    writer.WritePropertyName("currentGameAcceptance"); writer.WriteValue(false);
                    writer.WritePropertyName("measuredFailureProvenance"); serializer.Serialize(writer, measuredFailure);
                    writer.WritePropertyName("recordedUtc"); writer.WriteValue(DateTime.UtcNow.ToString("O"));
                    writer.WritePropertyName("identityBefore"); before.WriteTo(writer);
                    writer.WritePropertyName("acceptedReceipt"); new JObject { ["path"] = receiptPath,
                        ["exactBytesSha256"] = dependencies[Full(receiptPath)], ["startedAt"] = receipt["startedAt"],
                        ["finishedAt"] = receipt["finishedAt"], ["scenes"] = receipt["scenes"],
                        ["clientSourceHashAtFinish"] = receipt["clientSourceHashAtFinish"] }.WriteTo(writer);
                    writer.WritePropertyName("objects"); writer.WriteStartArray();
                    for (int ordinal = 0; ordinal < packs.Length; ordinal++)
                    {
                        var pack = packs[ordinal]; decimal packBytes = 0; long packCount = 0;
                        var top = new List<Row>(); string packName = pack.shortPath ?? "";
                        foreach (var item in pack.contents ?? Array.Empty<PackedAssetInfo>())
                        {
                            var row = new Row { packOrdinal = ordinal, pack = packName,
                                sourceAssetPath = (item.sourceAssetPath ?? "").Replace('\\', '/'),
                                sourceAssetGUID = item.sourceAssetGUID.ToString(), localObjectId = item.id.ToString(CultureInfo.InvariantCulture),
                                type = item.type?.FullName ?? "_UNKNOWN", packedBytes = item.packedSize,
                                offsetBytes = item.offset.ToString(CultureInfo.InvariantCulture) };
                            row.anonymous = string.IsNullOrEmpty(row.sourceAssetPath);
                            serializer.Serialize(writer, row);
                            objectCount++; packCount++; packBytes += row.packedBytes; allPacked += row.packedBytes;
                            Add(byType, row.type, row); Add(byResource, ResourceFolder(row), row);
                            if (RankedPack(packName)) KeepTop(top, row, 100);
                            if (row.anonymous) { anonymousCount++; anonymousBytes += row.packedBytes; KeepTop(anonymousTop, row, 200); continue; }
                            string sourceKey = row.sourceAssetPath + "\0" + row.sourceAssetGUID;
                            Add(bySourceType, sourceKey + "\0" + row.type, row);
                            if (!sources.TryGetValue(sourceKey, out Source source)) sources[sourceKey] = source = new Source {
                                path = row.sourceAssetPath, guid = row.sourceAssetGUID };
                            if (!source.packs.TryGetValue(ordinal, out Contribution contribution)) source.packs[ordinal] = contribution = new Contribution { ordinal = ordinal, pack = packName };
                            contribution.bytes += row.packedBytes; contribution.objects++; contribution.ids.Add(row.localObjectId);
                        }
                        allOverhead += pack.overhead;
                        packSummary.Add(new JObject { ["packOrdinal"] = ordinal, ["shortPath"] = packName,
                            ["overheadBytes"] = pack.overhead, ["packedContentBytes"] = packBytes, ["objects"] = packCount,
                            ["top100WhenResourcesOrLevel1"] = JArray.FromObject(top.OrderByDescending(row => row.packedBytes), serializer) });
                    }
                    writer.WriteEndArray();
                    if (objectCount == 0) throw new BuildFailedException("NOT_AVAILABLE: empty packed content rows.");
                    writer.WritePropertyName("packs"); packSummary.WriteTo(writer);
                    writer.WritePropertyName("totals"); new JObject { ["packedContentBytes"] = allPacked,
                        ["packOverheadBytes"] = allOverhead, ["objects"] = objectCount, ["packCount"] = packs.Length }.WriteTo(writer);
                    writer.WritePropertyName("top200SourceGuidType"); Ranked(bySourceType, 200, true).WriteTo(writer);
                    writer.WritePropertyName("totalsByType"); Ranked(byType, int.MaxValue, false).WriteTo(writer);
                    writer.WritePropertyName("totalsByResourcesLogicalFolder"); Ranked(byResource, int.MaxValue, false).WriteTo(writer);
                    writer.WritePropertyName("anonymousGenerated"); new JObject { ["objects"] = anonymousCount,
                        ["packedBytes"] = anonymousBytes, ["top200"] = JArray.FromObject(anonymousTop.OrderByDescending(row => row.packedBytes), serializer),
                        ["interpretation"] = "Missing source paths retained as anonymous; no inferred source attribution." }.WriteTo(writer);
                    writer.WritePropertyName("sourcesInMultiplePacks");
                    serializer.Serialize(writer, sources.Values.Where(source => source.packs.Count > 1)
                        .OrderByDescending(source => source.packs.Values.Sum(pack => pack.bytes)).ThenBy(source => source.path, StringComparer.Ordinal)
                        .Select(source => new { sourceAssetPath = source.path, sourceAssetGUID = source.guid,
                            contributions = source.packs.Values.OrderBy(pack => pack.ordinal).Select(pack => new {
                                packOrdinal = pack.ordinal, shortPath = pack.pack, packedBytes = pack.bytes, objects = pack.objects,
                                distinctLocalObjectIds = pack.ids.OrderBy(id => id, StringComparer.Ordinal).ToArray() }) }));
                    writer.WritePropertyName("reportFiles"); serializer.Serialize(writer,
                        report.GetFiles().Select(file => new { file.path, file.role, file.size }));
                    writer.WritePropertyName("completedOutputFileStats"); outputStatsBefore.WriteTo(writer);
                    Idle(); BuildReport latest = BuildReport.GetLatestReport();
                    string currentSourceAfter = RoaWebGlBuild.ClientSourceFingerprint();
                    Validate(latest, receipt, currentSourceAfter, mode);
                    JObject after = Identity(latest);
                    if (!JToken.DeepEquals(before, after) || currentSourceBefore != currentSourceAfter
                        || !JToken.DeepEquals(outputStatsBefore, OutputStats(receipt["output"].ToString()))
                        || dependencies.Any(file => RawHash(SmallBytes(file.Key)) != file.Value))
                        throw new BuildFailedException("Report, runtime source, output stats or provenance metadata changed during enumeration.");
                    writer.WritePropertyName("identityAfter"); after.WriteTo(writer);
                    writer.WritePropertyName("identityUnchanged"); writer.WriteValue(true);
                    writer.WritePropertyName("currentRuntimeSourceHashAfter"); writer.WriteValue(currentSourceAfter);
                    writer.WritePropertyName("runtimeSourceUnchangedDuringExport"); writer.WriteValue(true);
                    writer.WritePropertyName("outputStatsUnchangedDuringExport"); writer.WriteValue(true);
                    writer.WritePropertyName("metadataExactByteHashes"); serializer.Serialize(writer, dependencies);
                    writer.WritePropertyName("interpretation"); writer.WriteValue("Serialized packed byte contributions and pack headers, not compressed transfer bytes, Wasm heap, used C# memory, process RSS or GPU memory. Raw rows and aggregates are alternative views, not additive totals. IDs and offsets are strings to preserve integer precision. Multiple-pack occurrence alone is not a proven duplicate download. Receipt scene order is recorded, not an inferred level1 scene attribution.");
                    writer.WriteEndObject();
                }
                if (File.Exists(output)) File.Replace(temporary, output, null); else File.Move(temporary, output);
                Debug.Log("[ROA] Current WebGL packed metadata exported: " + output);
            }
            catch (Exception error)
            {
                if (ownedLock != null) File.WriteAllText(output + ".failure.json", new JObject {
                    ["status"] = "FAIL_OR_NOT_AVAILABLE", ["mode"] = mode, ["atUtc"] = DateTime.UtcNow.ToString("O"),
                    ["error"] = error.Message, ["sourceAttributionAccepted"] = false,
                    ["previousSuccessfulOutputRetainedIfPresent"] = true }.ToString());
                throw;
            }
            finally
            {
                if (ownedLock != null)
                {
                    try { ownedLock.Dispose(); }
                    finally
                    {
                        running = false; SessionState.EraseBool(SessionKey);
                        if (File.Exists(temporary)) File.Delete(temporary);
                        File.Delete(lockPath);
                    }
                }
            }
        }
    }
}
#endif
