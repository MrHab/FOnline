using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Unity.Collections;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Water-only view of the existing runtime sector documents. No terrain/profile DOM is built.</summary>
    public sealed class RoaRuntimeSectorWater
    {
        [Serializable] private sealed class WaterOnly
        {
            public string zoneId, locationId;
            public float width, depth, mapMinX, mapMinY, mapSpan, gain, datum;
            public RoaSectorSurface.Point[] waterVertices;
            public int[] waterIndices;
            public RoaSectorSurface.Edge[] waterEdges;
            public RoaSectorSurface.HydroCut[] hydroCuts;
        }
        private static readonly HashSet<string> Fields = new HashSet<string>(StringComparer.Ordinal) {
            "zoneId", "locationId", "width", "depth", "mapMinX", "mapMinY", "mapSpan", "gain", "datum",
            "waterVertices", "waterIndices", "waterEdges", "hydroCuts"
        };
        private readonly RoaRuntimeSectorCatalog _catalog;
        private readonly Dictionary<string, RoaSectorSurface.Profile> _headers = new Dictionary<string, RoaSectorSurface.Profile>(StringComparer.Ordinal);
        private readonly Dictionary<string, RoaSectorSurface.Profile> _loaded = new Dictionary<string, RoaSectorSurface.Profile>(StringComparer.Ordinal);
        public int LoadedCount => _loaded.Count;
        public int FullProfileCount => _catalog.LoadedCount;
        public long ReadBytes { get; private set; }
        public long ProjectedCharacters { get; private set; }

        public RoaRuntimeSectorWater(RoaRuntimeSectorCatalog catalog = null)
        {
            _catalog = catalog ?? new RoaRuntimeSectorCatalog();
            foreach (var header in _catalog.Headers) {
                AddHeader(header.locationId, header);
                AddHeader(header.zoneId, header);
            }
        }

        private void AddHeader(string id, RoaSectorSurface.Profile header)
        {
            if (string.IsNullOrEmpty(id)) throw new InvalidOperationException("Runtime water header identity absent");
            if (_headers.TryGetValue(id, out var prior) && prior != header)
                throw new InvalidOperationException("Ambiguous runtime water header " + id);
            _headers[id] = header;
        }

        public RoaSectorSurface.Profile Find(string id)
        {
            if (id == null || !_headers.TryGetValue(id, out var header)) return null;
            if (_loaded.TryGetValue(header.locationId, out var profile)) return profile;
            var asset = Resources.Load<TextAsset>(RoaRuntimeSectorCatalog.ResourceFolder + "/" + header.locationId);
            if (asset == null) throw new InvalidOperationException("Missing runtime water sector " + header.locationId);
            try {
                var bytes = asset.GetData<byte>();
                int characters;
                using (var input = new AssetDataStream(bytes)) profile = Decode(input, out characters);
                RequireFrame(profile, header);
                _loaded.Add(header.locationId, profile);
                ReadBytes += bytes.Length;
                ProjectedCharacters += characters;
                return profile;
            }
            finally { Resources.UnloadAsset(asset); }
        }

        // The TextAsset owns this memory. Only StreamReader's small byte/char
        // buffers are copied; do not Dispose the aliased NativeArray itself.
        private sealed class AssetDataStream : Stream
        {
            private readonly NativeArray<byte> _bytes;
            private int _position;
            public AssetDataStream(NativeArray<byte> bytes) { _bytes = bytes; }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _bytes.Length;
            public override long Position { get => _position; set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (buffer == null) throw new ArgumentNullException(nameof(buffer));
                if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException();
                int length = Math.Min(count, _bytes.Length - _position);
                if (length == 0) return 0;
                NativeArray<byte>.Copy(_bytes, _position, buffer, offset, length);
                _position += length;
                return length;
            }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        public static RoaSectorSurface.Profile Decode(Stream input) => Decode(input, out _);

        private static RoaSectorSurface.Profile Decode(Stream input, out int characters)
        {
            string json = Project(input);
            characters = json.Length;
            var water = JsonUtility.FromJson<WaterOnly>(json);
            if (water == null) throw new InvalidOperationException("Missing runtime water view");
            // Do not deserialize Profile itself: Unity may instantiate absent
            // inline reference fields (terrain lattices/engineering recipes).
            var p = new RoaSectorSurface.Profile {
                zoneId = water.zoneId, locationId = water.locationId,
                width = water.width, depth = water.depth, mapMinX = water.mapMinX, mapMinY = water.mapMinY,
                mapSpan = water.mapSpan, gain = water.gain, datum = water.datum,
                waterVertices = water.waterVertices, waterIndices = water.waterIndices,
                waterEdges = water.waterEdges, hydroCuts = water.hydroCuts
            };
            if (string.IsNullOrEmpty(p.zoneId) || string.IsNullOrEmpty(p.locationId)
                || p.width <= 0 || p.depth <= 0 || p.mapSpan <= 0 || p.gain <= 0)
                throw new InvalidOperationException("Invalid runtime water frame");
            if (p.waterVertices == null || p.waterIndices == null || p.waterEdges == null || p.waterIndices.Length % 3 != 0)
                throw new InvalidOperationException("Missing or malformed runtime water geometry");
            foreach (var v in p.waterVertices) ValidatePoint(v);
            foreach (int index in p.waterIndices) if (index < 0 || index >= p.waterVertices.Length)
                throw new InvalidOperationException("Runtime water index outside vertices");
            foreach (var edge in p.waterEdges) {
                if (edge == null) throw new InvalidOperationException("Null runtime water edge");
                ValidatePoint(edge.a); ValidatePoint(edge.b);
            }
            return p;
        }

        private static void ValidatePoint(RoaSectorSurface.Point p)
        {
            if (p == null || float.IsNaN(p.x) || float.IsNaN(p.z) || float.IsNaN(p.h)
                || float.IsInfinity(p.x) || float.IsInfinity(p.z) || float.IsInfinity(p.h))
                throw new InvalidOperationException("Nonfinite runtime water vertex");
        }

        private static string Project(Stream input)
        {
            using (var text = new StreamReader(input, new UTF8Encoding(false, true), true, 16384, true))
            {
                // JsonTextReader -> double -> JsonTextWriter changes decimal
                // literals at Float32 midpoints. Preserve selected values byte
                // for byte in UTF-16, then let the same JsonUtility parser as
                // the complete profile perform their first numeric conversion.
                string projected = new RawProjection(text).Read();
                ValidateProjection(projected);
                return projected;
            }
        }

        private static void ValidateProjection(string json)
        {
            var objects = new Stack<HashSet<string>>();
            using (var text = new StringReader(json))
            using (var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None }) {
                while (reader.Read()) {
                    if (reader.TokenType == JsonToken.StartObject) objects.Push(new HashSet<string>(StringComparer.Ordinal));
                    else if (reader.TokenType == JsonToken.EndObject) objects.Pop();
                    else if (reader.TokenType == JsonToken.PropertyName && !objects.Peek().Add((string)reader.Value))
                        throw new InvalidOperationException("Duplicate runtime water geometry property " + reader.Value);
                    else if (reader.TokenType == JsonToken.Comment || reader.TokenType == JsonToken.Undefined)
                        throw new InvalidOperationException("Non-JSON runtime water token");
                }
            }
        }

        // Streaming structural projection. Skipped strings and arrays never
        // become managed strings/JValues, including canonical retaining JSON.
        private sealed class RawProjection
        {
            private readonly TextReader _input;
            private int _next;
            public RawProjection(TextReader input) { _input = input; _next = input.Read(); }
            private void Advance() { _next = _input.Read(); }
            private void White(StringBuilder output = null) { while (_next == ' ' || _next == '\t' || _next == '\n' || _next == '\r') Copy(output); }
            private void Require(char token) { if (_next != token) throw new InvalidOperationException("Malformed runtime water document: expected " + token); Advance(); }
            private void Copy(StringBuilder output) { if (_next < 0) throw new InvalidOperationException("Truncated runtime water document"); output?.Append((char)_next); Advance(); }
            public string Read()
            {
                White(); Require('{'); White();
                var names = new HashSet<string>(StringComparer.Ordinal);
                var result = new StringBuilder(4096); result.Append('{');
                bool first = true;
                if (_next != '}') while (true) {
                    var rawName = new StringBuilder(); Quoted(rawName);
                    string name = JsonConvert.DeserializeObject<string>(rawName.ToString());
                    if (!names.Add(name)) throw new InvalidOperationException("Duplicate runtime sector property " + name);
                    White(); Require(':'); White();
                    bool include = Fields.Contains(name);
                    if (include) { if (!first) result.Append(','); first = false; result.Append(rawName).Append(':'); }
                    Value(include ? result : null);
                    White();
                    if (_next == '}') break;
                    Require(','); White();
                }
                Require('}'); White();
                if (_next != -1) throw new InvalidOperationException("Trailing runtime water document");
                result.Append('}'); return result.ToString();
            }
            private void Quoted(StringBuilder output)
            {
                if (_next != '"') throw new InvalidOperationException("Expected runtime water JSON string");
                Copy(output);
                while (true) {
                    if (_next < 32) throw new InvalidOperationException("Truncated or invalid runtime water JSON string");
                    if (_next == '"') { Copy(output); return; }
                    if (_next == '\\') {
                        Copy(output);
                        if (_next == 'u') {
                            Copy(output);
                            for (int i = 0; i < 4; i++) {
                                if (!(_next >= '0' && _next <= '9' || _next >= 'a' && _next <= 'f' || _next >= 'A' && _next <= 'F'))
                                    throw new InvalidOperationException("Invalid runtime water Unicode escape");
                                Copy(output);
                            }
                        }
                        else {
                            if (_next != '"' && _next != '\\' && _next != '/' && _next != 'b' && _next != 'f' && _next != 'n' && _next != 'r' && _next != 't')
                                throw new InvalidOperationException("Invalid runtime water JSON escape");
                            Copy(output);
                        }
                    }
                    else Copy(output);
                }
            }
            private void Value(StringBuilder output, int depth = 0)
            {
                if (depth > 64) throw new InvalidOperationException("Runtime water JSON exceeds maximum depth");
                if (_next == '"') { Quoted(output); return; }
                if (_next == '{') {
                    Copy(output); White(output);
                    if (_next != '}') while (true) {
                        Quoted(output); White(output);
                        if (_next != ':') throw new InvalidOperationException("Missing runtime water property separator");
                        Copy(output); White(output); Value(output, depth + 1); White(output);
                        if (_next == '}') break;
                        if (_next != ',') throw new InvalidOperationException("Missing runtime water object separator");
                        Copy(output); White(output);
                    }
                    Copy(output); return;
                }
                if (_next == '[') {
                    Copy(output); White(output);
                    if (_next != ']') while (true) {
                        Value(output, depth + 1); White(output);
                        if (_next == ']') break;
                        if (_next != ',') throw new InvalidOperationException("Missing runtime water array separator");
                        Copy(output); White(output);
                    }
                    Copy(output); return;
                }
                if (_next == 't' || _next == 'f' || _next == 'n') {
                    string literal = _next == 't' ? "true" : _next == 'f' ? "false" : "null";
                    foreach (char c in literal) {
                        if (_next != c) throw new InvalidOperationException("Invalid runtime water JSON literal");
                        Copy(output);
                    }
                }
                else {
                    if (_next == '-') Copy(output);
                    if (_next == '0') Copy(output);
                    else {
                        if (_next < '1' || _next > '9') throw new InvalidOperationException("Invalid runtime water JSON number");
                        while (_next >= '0' && _next <= '9') Copy(output);
                    }
                    if (_next == '.') {
                        Copy(output);
                        if (_next < '0' || _next > '9') throw new InvalidOperationException("Invalid runtime water JSON fraction");
                        while (_next >= '0' && _next <= '9') Copy(output);
                    }
                    if (_next == 'e' || _next == 'E') {
                        Copy(output);
                        if (_next == '+' || _next == '-') Copy(output);
                        if (_next < '0' || _next > '9') throw new InvalidOperationException("Invalid runtime water JSON exponent");
                        while (_next >= '0' && _next <= '9') Copy(output);
                    }
                }
                if (_next != -1 && _next != ',' && _next != '}' && _next != ']' && _next != ' ' && _next != '\t' && _next != '\n' && _next != '\r')
                    throw new InvalidOperationException("Invalid runtime water JSON value terminator");
            }
        }

        private static void RequireFrame(RoaSectorSurface.Profile p, RoaSectorSurface.Profile header)
        {
            if (p.zoneId != header.zoneId || p.locationId != header.locationId || p.width != header.width || p.depth != header.depth
                || p.mapMinX != header.mapMinX || p.mapMinY != header.mapMinY || p.mapSpan != header.mapSpan || p.gain != header.gain || p.datum != header.datum)
                throw new InvalidOperationException("Runtime water/index frame mismatch " + header.locationId);
        }
    }
}
