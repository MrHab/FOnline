using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Presentation contract; the server owns every attack and hit.</summary>
    public static class RoaCreatureAnimationCatalog
    {
        public readonly struct Cue
        {
            public readonly string Clip;
            public readonly float Impact01;
            public Cue(string clip, float impact) { Clip = clip; Impact01 = impact; }
        }

        private static JObject _data;
        private static readonly HashSet<string> AttackClips = new HashSet<string>(StringComparer.Ordinal);

        private static JObject Data
        {
            get
            {
                if (_data != null) return _data;
                TextAsset asset = Resources.Load<TextAsset>("RealmOfAshes/CreatureAnimations");
                _data = asset != null ? JObject.Parse(asset.text) : new JObject();
                AttackClips.Clear(); AttackClips.Add("attack"); AttackClips.Add("lure");
                if (_data["species"] is JObject species)
                    foreach (JProperty group in species.Properties())
                        foreach (JProperty action in ((JObject)group.Value).Properties())
                            AttackClips.Add(action.Value["clip"].ToString());
                return _data;
            }
        }

        public static string Species(JObject snapshot)
        {
            string id = snapshot?["creatureTypeId"]?.ToString();
            if (!string.IsNullOrEmpty(id)) return id;
            string model = snapshot?["modelKey"]?.ToString();
            if (string.IsNullOrEmpty(model)) model = snapshot?["model"]?.ToString() ?? string.Empty;
            return model.StartsWith("kromka", StringComparison.Ordinal) ? model.Substring(6).ToLowerInvariant() : string.Empty;
        }

        public static Cue Resolve(JObject snapshot, string attackId)
        {
            JToken row = Data["species"]?[Species(snapshot)]?[attackId ?? string.Empty];
            return row != null ? new Cue(row["clip"].ToString(), row["impact01"].Value<float>()) : new Cue("attack", .65f);
        }

        public static string[] RequiredAttacks(string species)
        {
            var names = new List<string>();
            if (Data["species"]?[species] is JObject rows)
                foreach (JProperty row in rows.Properties()) names.Add(row.Name);
            return names.ToArray();
        }

        public static bool IsAttack(string clip) { _ = Data; return AttackClips.Contains(clip ?? string.Empty); }

        public static float Impact01(string clip)
        {
            if (Data["species"] is JObject species)
                foreach (JProperty group in species.Properties())
                    foreach (JProperty action in ((JObject)group.Value).Properties())
                        if (action.Value["clip"]?.ToString() == clip) return action.Value["impact01"].Value<float>();
            return .65f;
        }

        public static float WindupSpeed(float clipLength, float impact01, float windowSeconds) =>
            Mathf.Max(.01f, clipLength * Mathf.Clamp(impact01, .1f, .95f) / Mathf.Max(.08f, windowSeconds));

        public static float LateStartTime(float clipLength, float impact01, float windowSeconds, float remainingSeconds) =>
            Mathf.Max(0f, clipLength) * Mathf.Clamp01(impact01)
                * (1f - Mathf.Clamp01(remainingSeconds / Mathf.Max(.08f, windowSeconds)));

        public static float FollowThrough(float windowSeconds, float impact01) =>
            Mathf.Max(.08f, windowSeconds * (1f - impact01) / Mathf.Max(.1f, impact01));

        public static float GroundClearance(JObject snapshot, string clip) =>
            Data["groundClearanceMetres"]?[Species(snapshot)]?[clip ?? string.Empty]?.Value<float>() ?? 0f;
    }
}
