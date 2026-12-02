// Output-only candidate. Pure managed validation; never opens a Unity scene or rewrites a receipt.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.EditorTools
{
    public sealed class RoaWorldMapSelectedSourceEquivalence
    {
        public const string Schema = "roa.selectedCurrentSourceEquivalence.v1";
        static void Need(bool value, string reason) { if (!value) throw new InvalidOperationException("Source equivalence: " + reason); }
        public static string Hash(byte[] bytes) { using var sha = SHA256.Create(); return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2"))); }
        static string TextHash(string text) => Hash(Encoding.UTF8.GetBytes(text));
        static string TokenHash(JToken token) => TextHash(token.ToString(Formatting.None));
        static void Equal(JToken a, JToken b, string reason) => Need(a != null && b != null && JToken.DeepEquals(a, b), reason);
        static Dictionary<string, JObject> Index(JToken rows, string key)
        {
            Need(rows is JArray, "array absent: " + key);
            var result = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (JToken token in rows) { Need(token is JObject, "non-object row"); var row = (JObject)token; string id = (string)row[key]; Need(id != null && !result.ContainsKey(id), "missing/duplicate " + key); result.Add(id, row); }
            return result;
        }
        static readonly string[] PolicyFields = { "maximumMapDeviation", "minimumFacingCosine", "farTextureMaximumSize", "maximumOutputRawBytesPerSource", "allowFarNormalUvRemapping", "allowFarComponentRemapping", "maximumFarTexelSpanPixels", "maximumViewportHeightPixels", "maximumViewportAspect", "verticalFieldOfViewDegrees", "derivationPolicySHA256" };
        readonly JObject current;
        readonly Dictionary<string, JObject> inventory, coverage, placements;
        readonly Dictionary<string, string> docs = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Func<JToken, JObject> readPointer;
        readonly Action<string, string> verifyFile;
        readonly Func<string, string> resolve;
        readonly Dictionary<string, string> currentChildren;

        public sealed class Proof
        {
            public JObject Document { get; internal set; }
            internal readonly Dictionary<string, JObject> Old = new Dictionary<string, JObject>(StringComparer.Ordinal);
            internal readonly Dictionary<string, JObject> Current = new Dictionary<string, JObject>(StringComparer.Ordinal);
            public bool PlacementMatches(string key, JObject oldPlacement, JObject currentPlacement)
                => Old.TryGetValue(key, out var a) && Current.TryGetValue(key, out var b) && JToken.DeepEquals(a, oldPlacement) && JToken.DeepEquals(b, currentPlacement);
            public bool FramesMatch(string key, JToken oldFrames, JToken currentFrames)
                => Old.TryGetValue(key, out var a) && Current.TryGetValue(key, out var b) && JToken.DeepEquals(a["nativeFrameInput"], oldFrames) && JToken.DeepEquals(b["nativeFrameInput"], currentFrames);
            public void RequireExpected(JObject expected) => Equal(Document, expected, "fresh computed proof differs from explicitly pinned equivalence receipt");
        }

        public RoaWorldMapSelectedSourceEquivalence(JObject currentInput, JObject currentInventory, JObject currentCoverage,
            byte[] actualSavedScene, Func<JToken, JObject> pointerReader, Action<string, string> fileVerifier, Func<string, string> physicalPath)
        {
            current = currentInput; readPointer = pointerReader; verifyFile = fileVerifier; resolve = physicalPath;
            Need(Hash(actualSavedScene) == (string)current["sceneAuthority"]["sha256"], "actual current scene bytes changed");
            Need((int)current["fullSourceCount"] == 2444 && (int)current["canonicalSectorCount"] == 197 && (int)current["exteriorSourceCount"] == 4, "current domain differs");
            inventory = Index(currentInventory["rows"], "key"); coverage = Index(currentCoverage["renderers"], "rendererId"); placements = Index(current["placements"], "key");
            Need(inventory.Count == 2444 && placements.Count == 2444 && coverage.Count == 2444, "complete current authority required");
            Equal(currentInventory["coverageInputsSHA256"], current["rendererCoverage"]["sha256"], "inventory/coverage hash differs");
            Equal(currentCoverage["sceneSHA256"], current["sceneAuthority"]["sha256"], "coverage/current scene hash differs");
            string yaml = new UTF8Encoding(false, true).GetString(actualSavedScene).TrimStart('\ufeff').Replace("\r\n", "\n");
            var headers = Regex.Matches(yaml, @"^--- !u!(\d+) &(-?\d+)( stripped)?$", RegexOptions.Multiline);
            for (int i = 0; i < headers.Count; i++) { var m = headers[i]; string id = m.Groups[2].Value; Need(!docs.ContainsKey(id), "duplicate scene document"); docs.Add(id, yaml.Substring(m.Index + m.Length, (i + 1 < headers.Count ? headers[i + 1].Index : yaml.Length) - m.Index - m.Length)); }
            currentChildren = Children(current);
        }
        static Dictionary<string, string> Children(JObject input)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JToken p in input["placements"]) foreach (JToken f in p["nativeFrameInput"])
                if ((string)f["parentId"] == "1665949705") { string name = (string)f["name"], id = (string)f["transformId"]; Need(Regex.IsMatch(name, @"^z_\d\d_\d\d_LocalAppearance$"), "unknown sector child"); if (result.TryGetValue(name, out string prior)) Need(prior == id, "ambiguous child frame"); else result.Add(name, id); }
            Need(result.Count == 197 && result.Values.Distinct().Count() == 197, "complete unique child-frame domain required"); return result;
        }
        static void SameObjectExcept(JObject a, JObject b, string exception, string what)
        {
            Need(a.Properties().Select(p => p.Name).OrderBy(n => n).SequenceEqual(b.Properties().Select(p => p.Name).OrderBy(n => n)), what + " field set differs");
            foreach (var p in a.Properties()) if (p.Name != exception) Equal(p.Value, b[p.Name], what + ": " + p.Name);
        }
        JObject Frame(JObject old, JObject now, Dictionary<string, string> oldChildren)
        {
            SameObjectExcept(old, now, "sourceTransformDocumentSHA256", "ancestor identity/TRS");
            string id = (string)now["transformId"]; Need(docs.TryGetValue(id, out string actual), "current ancestor document missing");
            actual = actual.TrimStart('\n'); Need(TextHash(actual) == (string)now["sourceTransformDocumentSHA256"], "current ancestor raw document hash differs");
            foreach (var pair in new[] { new[] { "m_LocalPosition", "positionLexemes" }, new[] { "m_LocalRotation", "rotationLexemes" }, new[] { "m_LocalScale", "scaleLexemes" } })
            { var match = Regex.Match(actual, @"(?m)^  " + pair[0] + @": \{([^}]+)\}$"); Need(match.Success, "actual TRS absent"); string[] lexemes = match.Groups[1].Value.Split(',').Select(x => x.Substring(x.IndexOf(':') + 1).Trim()).ToArray(); Equal(JArray.FromObject(lexemes), now[pair[1]], "actual current TRS lexemes changed"); }
            Need(Regex.IsMatch(actual, @"(?m)^  m_Father: \{fileID: " + Regex.Escape((string)now["parentId"]) + @"\}$"), "actual parent changed");
            string gameObject = null;
            var go = Regex.Match(actual, @"(?m)^  m_GameObject: \{fileID: (-?\d+)\}$"); Need(go.Success && docs.TryGetValue(go.Groups[1].Value, out gameObject), "ancestor GO missing");
            Need(Regex.IsMatch(gameObject, @"(?m)^  m_Name: " + Regex.Escape((string)now["name"]) + @"$"), "actual ancestor name changed");
            if ((string)old["sourceTransformDocumentSHA256"] == (string)now["sourceTransformDocumentSHA256"]) return null;
            // The only accepted document-only difference is fully reconstructed and SHA matched.
            // No hash is ignored: reversing just the child PPtrs must reproduce the WHOLE old document.
            Need(id == "1665949705" && oldChildren.Keys.OrderBy(n => n).SequenceEqual(currentChildren.Keys.OrderBy(n => n)), "unproved ancestor-document change");
            var children = Regex.Match(actual, @"(?m)^  m_Children:\n((?:  - \{fileID: -?\d+\}\n)*)"); Need(children.Success, "actual children block missing");
            var currentById = currentChildren.ToDictionary(x => x.Value, x => x.Key, StringComparer.Ordinal); var found = new HashSet<string>();
            string previousBlock = Regex.Replace(children.Groups[1].Value, @"\{fileID: (-?\d+)\}", match => { string child = match.Groups[1].Value; Need(currentById.TryGetValue(child, out string name) && found.Add(name), "unknown/duplicate current child PPtr"); return "{fileID: " + oldChildren[name] + "}"; });
            Need(found.Count == 197, "child block omitted a sector");
            string reconstructed = actual.Substring(0, children.Groups[1].Index) + previousBlock + actual.Substring(children.Groups[1].Index + children.Groups[1].Length);
            Need(TextHash(reconstructed) == (string)old["sourceTransformDocumentSHA256"], "whole old document is not exactly a children-only predecessor");
            return new JObject { ["transformId"] = id, ["oldDocumentSHA256"] = TextHash(reconstructed), ["currentDocumentSHA256"] = TextHash(actual), ["changedChildReferences"] = currentChildren.Count(pair => oldChildren[pair.Key] != pair.Value), ["allOtherDocumentBytesEqual"] = true };
        }
        void CurrentSavedSource(JObject row, JObject p, JObject c)
        {
            string rid = (string)p["rendererId"], fid = (string)c["filterId"]; Need(docs.ContainsKey(rid) && docs.ContainsKey(fid), "actual renderer/filter missing");
            Equal(new JValue(docs[rid]), p["rendererSavedDocument"], "actual saved renderer bytes differ");
            Need(TextHash(docs[rid]) == (string)p["rendererSavedDocumentSHA256"], "actual saved renderer hash differs");
            string ptr = "{fileID: " + (string)row["sourceLocalId"] + ", guid: " + (string)row["sourceGuid"] + ", type: ";
            Need(docs[fid].Contains("  m_Mesh: " + ptr), "actual Mesh PPtr differs");
            foreach (string suffix in new[] { "", ".meta" }) verifyFile(resolve((string)row["sourcePath"] + suffix), (string)row[suffix.Length == 0 ? "sourceSHA256" : "sourceMetaSHA256"]);
        }
        public Proof Prove(JObject oldInput, JObject report, JObject[] selectedRows)
        {
            Equal(oldInput["schema"], current["schema"], "source input schema differs");
            foreach (string field in PolicyFields) Equal(oldInput[field], current[field], "derivation/projection policy changed: " + field);
            var oldInventory = readPointer(oldInput["sourceAuthority"]); var oldCoverage = readPointer(oldInput["rendererCoverage"]);
            var oldSources = Index(oldInventory["rows"], "key"); var oldCovered = Index(oldCoverage["renderers"], "rendererId"); var oldPlacements = Index(oldInput["placements"], "key");
            Need(oldSources.Count == (int)oldInput["fullSourceCount"] && oldCovered.Count == oldSources.Count && oldPlacements.Count == oldSources.Count, "old full input domain incomplete");
            Equal(oldInventory["coverageInputsSHA256"], oldInput["rendererCoverage"]["sha256"], "old inventory/coverage linkage differs");
            Equal(oldCoverage["sceneSHA256"], oldInput["sceneAuthority"]["sha256"], "old coverage/scene linkage differs");
            var oldChildren = Children(oldInput); var proof = new Proof(); var rows = new JArray(); var changes = new Dictionary<string, JObject>();
            Need(selectedRows.Length > 0 && selectedRows.Select(x => (string)x["key"]).Distinct().Count() == selectedRows.Length, "empty/duplicate selected source");
            foreach (var output in selectedRows.OrderBy(x => (string)x["key"], StringComparer.Ordinal))
            {
                string key = (string)output["key"]; Need(oldSources.ContainsKey(key) && inventory.ContainsKey(key) && oldPlacements.ContainsKey(key) && placements.ContainsKey(key), "unknown/retired selected source");
                var a = oldSources[key]; var b = inventory[key]; var p = oldPlacements[key]; var n = placements[key];
                Equal(a, b, "complete source record differs: " + key); // Includes every opaque buffer SHA, descriptor, bounds, asset and meta SHA.
                string rid = (string)n["rendererId"]; Need(oldCovered.ContainsKey(rid) && coverage.ContainsKey(rid), "selected renderer missing");
                Equal(oldCovered[rid], coverage[rid], "complete renderer/material/order/observational-frame record differs: " + key);
                SameObjectExcept(p, n, "nativeFrameInput", "complete placement"); CurrentSavedSource(b, n, coverage[rid]);
                Need(p["nativeFrameInput"].Count() == n["nativeFrameInput"].Count(), "ancestor count differs");
                for (int i = 0; i < p["nativeFrameInput"].Count(); i++) { var change = Frame((JObject)p["nativeFrameInput"][i], (JObject)n["nativeFrameInput"][i], oldChildren); if (change != null) changes[(string)change["transformId"]] = change; }
                foreach (var field in new[] { new[] { "sourceGuid", "sourceGuid" }, new[] { "sourceLocalId", "sourceLocalId" }, new[] { "sourceRawBytes", "sourceRawBytes" } }) Equal(output[field[0]], b[field[1]], "Far source identity/raw changed");
                Equal(output["savedRendererId"], n["rendererId"], "Far renderer ID changed"); Equal(output["savedRendererDocument"], n["rendererSavedDocument"], "Far saved renderer changed"); Equal(output["savedRendererDocumentSHA256"], n["rendererSavedDocumentSHA256"], "Far saved renderer SHA changed"); Equal(output["domain"], n["domain"], "Far domain changed");
                Equal(output["nativeFrameInput"], p["nativeFrameInput"], "Far frame is not exactly its historical input");
                Equal(new JArray(output["materialBindings"].Select(m => (string)m["source"])), new JArray(n["materials"].Select(m => (string)m["guid"] + ":" + (string)m["localId"])), "Far material/pass order changed");
                proof.Old.Add(key, (JObject)p.DeepClone()); proof.Current.Add(key, (JObject)n.DeepClone());
                rows.Add(new JObject { ["key"] = key, ["sourceRecordSHA256"] = TokenHash(b), ["rendererRecordSHA256"] = TokenHash(coverage[rid]), ["oldPlacementSHA256"] = TokenHash(p), ["currentPlacementSHA256"] = TokenHash(n), ["farOutputSHA256"] = TokenHash(output), ["sourceRawBytes"] = b["sourceRawBytes"] });
            }
            // Source textures/materials/shaders/importer metadata are data dependencies too.
            // Producer implementation pins are historical provenance, not a false claim that current code is unchanged.
            foreach (JObject pin in (JArray)report["immutablePins"])
            { string path = ((string)pin["path"]).Replace('\\', '/'); if (path.StartsWith("Assets/", StringComparison.Ordinal) && !path.StartsWith("Assets/Editor/", StringComparison.Ordinal)) verifyFile(resolve(path), (string)pin["sha256"]); }
            proof.Document = new JObject { ["schema"] = Schema, ["status"] = "PASS_SELECTED_SOURCE_DATA_EQUIVALENCE_ONLY", ["oldInputSHA256"] = report["inputSHA256"], ["oldSourceAuthority"] = oldInput["sourceAuthority"].DeepClone(), ["currentSourceAuthority"] = current["sourceAuthority"].DeepClone(), ["oldRendererCoverage"] = oldInput["rendererCoverage"].DeepClone(), ["currentRendererCoverage"] = current["rendererCoverage"].DeepClone(), ["currentSceneSHA256"] = current["sceneAuthority"]["sha256"], ["selectedKeys"] = new JArray(rows.Select(r => r["key"])), ["rows"] = rows, ["childrenOnlyDocumentProofs"] = new JArray(changes.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value)), ["nativeOrTargetOrVisualAcceptanceGranted"] = false, ["historicalRecordsModified"] = false };
            return proof;
        }
    }
}
