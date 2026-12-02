using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Raw presence/schema data required after the native sector decoder.
    /// Large mesh/lattice values are validated without retaining a second tree.
    /// Exact surveyed numbers still come from their original lexical decoder.
    /// </summary>
    public static class RoaProfilePresenceProjection
    {
        static readonly HashSet<string> Retained = new HashSet<string>(StringComparer.Ordinal) {
            "legacyDamRegionalApronBlend", "legacyDamGroundPolicy", "legacyDamApronBlend",
            "bridges", "railInfrastructure", "corridors", "soilGrading", "stvorConcreteTraffic"
        };
        static readonly JsonLoadSettings StrictTokens = new JsonLoadSettings {
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
        };

        // JsonTextReader.Skip calls virtual Read. Duplicate validation therefore
        // also covers every object inside a discarded value, not only the tree
        // retained by JToken.ReadFrom. Reuse sets by object nesting depth.
        sealed class StrictReader : JsonTextReader
        {
            readonly List<HashSet<string>> _objects = new List<HashSet<string>>();
            int _openObjects;
            public StrictReader(TextReader source) : base(source) { }
            public override bool Read()
            {
                if (!base.Read()) return false;
                if (TokenType == JsonToken.StartObject)
                {
                    if (_openObjects == _objects.Count)
                        _objects.Add(new HashSet<string>(StringComparer.Ordinal));
                    else _objects[_openObjects].Clear();
                    _openObjects++;
                }
                else if (TokenType == JsonToken.PropertyName)
                {
                    if (_openObjects == 0 || !_objects[_openObjects - 1].Add((string)Value))
                        throw new JsonReaderException("Duplicate sector property at " + Path + ".");
                }
                else if (TokenType == JsonToken.EndObject)
                {
                    if (_openObjects == 0) throw new JsonReaderException("Unexpected sector object end.");
                    _objects[--_openObjects].Clear();
                }
                return true;
            }
        }

        static bool ReadContent(JsonReader reader)
        {
            while (reader.Read()) if (reader.TokenType != JsonToken.Comment) return true;
            return false;
        }

        public static JObject Read(string json)
        {
            using (var text = new StringReader(json))
            using (var reader = new StrictReader(text))
            {
                // Keep the original JsonTextReader defaults, including depth,
                // numeric/date parsing and comments, and JObject.Load's first
                // root-object boundary (it does not consume a second document).
                if (!ReadContent(reader) || reader.TokenType != JsonToken.StartObject)
                    throw new JsonReaderException("Expected a sector profile object.");
                var result = new JObject();
                while (ReadContent(reader))
                {
                    if (reader.TokenType == JsonToken.EndObject) return result;
                    if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1)
                        throw new JsonReaderException("Expected a sector profile property.");
                    string name = (string)reader.Value;
                    if (!ReadContent(reader)) throw new JsonReaderException("Missing sector property value.");
                    if (Retained.Contains(name))
                        result.Add(name, JToken.ReadFrom(reader, StrictTokens));
                    else reader.Skip();
                }
                throw new JsonReaderException("Incomplete sector profile object.");
            }
        }
    }
}
