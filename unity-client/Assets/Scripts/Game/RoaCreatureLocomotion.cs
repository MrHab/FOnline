using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Native planted-foot travel, measured from the shipped GLBs.</summary>
    public static class RoaCreatureLocomotion
    {
        public readonly struct Gait
        {
            public readonly float WalkSpeed, RunSpeed, RunPhase;
            public Gait(float walk, float run, float phase)
            { WalkSpeed = walk; RunSpeed = run; RunPhase = phase; }
            public float Speed(string clip) => clip == "run" ? RunSpeed : WalkSpeed;
            public float Phase(string clip) => clip == "run" ? RunPhase : 0f;
        }

        static readonly Dictionary<string, Gait> Gaits = new Dictionary<string, Gait>(StringComparer.Ordinal);
        static bool loaded;
        public static bool IsGait(string clip) => clip == "walk" || clip == "run";

        public static Gait For(JObject snapshot)
        {
            if (!loaded)
            {
                loaded = true;
                TextAsset asset = Resources.Load<TextAsset>("RealmOfAshes/CreatureLocomotion");
                if (asset != null && JObject.Parse(asset.text)["species"] is JObject species)
                    foreach (JProperty row in species.Properties())
                        Gaits[row.Name] = new Gait(row.Value["walk"]["speed"].Value<float>(),
                            row.Value["run"]["speed"].Value<float>(), row.Value["run"]["phase"].Value<float>());
            }
            string speciesId = RoaCreatureAnimationCatalog.Species(snapshot);
            if (string.IsNullOrEmpty(speciesId))
            {
                string key = RoaEnemyModels.ResolveKey(snapshot?["modelKey"]?.ToString() ?? snapshot?["model"]?.ToString(),
                    snapshot?["visual"]?.ToString(), snapshot?["species"]?.ToString());
                if (key.StartsWith("kromka", StringComparison.Ordinal)) speciesId = key.Substring(6).ToLowerInvariant();
            }
            return Gaits.TryGetValue(speciesId, out Gait gait)
                ? gait : new Gait(1f, 3f, 0f);
        }

        public static Vector3 VisibleVelocity(Vector3 before, Vector3 after, Vector3 snapVelocity, bool snapped, float dt)
        {
            // The interpolation integrator caps its dt for stability. Cadence
            // uses the real rendered interval, including a slow/mobile frame.
            // An instantaneous network correction is not a footstep.
            Vector3 velocity = snapped ? snapVelocity : dt > .0001f ? (after - before) / dt : Vector3.zero;
            velocity.y = 0f;
            return velocity;
        }

        public static float NativeScale(Transform root) => root == null ? 1f
            : Mathf.Max(.001f, (Mathf.Abs(root.lossyScale.x) + Mathf.Abs(root.lossyScale.z)) * .5f);

        public static string Select(Gait gait, float speed, float scale, string previous)
        {
            // Equal proportional deviation from each native cadence, with a
            // dead band to avoid switching on every interpolated network frame.
            float boundary = Mathf.Sqrt(gait.WalkSpeed * gait.RunSpeed) * Mathf.Max(.001f, scale);
            float threshold = boundary * (previous == "run" ? .9f : 1.1f);
            return speed > threshold ? "run" : "walk";
        }

        public static float Tempo(Gait gait, string clip, float speed, float scale) =>
            Mathf.Max(0f, speed) / Mathf.Max(.001f, gait.Speed(clip) * scale);

        public static float TransferPhase(Gait gait, string previous, string next, float normalizedTime) =>
            Mathf.Repeat(normalizedTime + gait.Phase(next) - gait.Phase(previous), 1f);

        public static void Apply(Animation animation, Gait gait, float speed, float scale)
        {
            // Both crossfading gaits need the same ground velocity. Never
            // touch attack, hurt, recovery or death playback here.
            foreach (string clip in GaitNames)
            {
                AnimationState state = animation[clip];
                if (state != null) state.speed = Tempo(gait, clip, speed, scale);
            }
        }
        static readonly string[] GaitNames = { "walk", "run" };
    }
}
