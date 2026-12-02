using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaAudio
    {
        private struct ArtifactCue
        {
            public float Seconds, StartHz, EndHz, Noise, Tremolo, Volume;
            public int Timbre;
            public ArtifactCue(float seconds, float startHz, float endHz, float noise,
                               float tremolo, float volume, int timbre)
            {
                Seconds = seconds; StartHz = startHz; EndHz = endHz; Noise = noise;
                Tremolo = tremolo; Volume = volume; Timbre = timbre;
            }
        }

        private readonly Dictionary<string, AudioClip> _artifactCues = new Dictionary<string, AudioClip>();
        public int ArtifactCueCount { get { return _artifactCues.Count; } }

        public void PlayArtifactAbility(string typeId, Vector3 center)
        {
            if (!TryArtifactCue(typeId, out ArtifactCue cue)) return;
            if (!_artifactCues.TryGetValue(typeId, out AudioClip clip))
            {
                clip = GenerateArtifactCue(typeId, cue);
                _artifactCues[typeId] = clip;
                _clips.Add(clip); // RoaAudio owns and releases every generated clip.
            }
            PlayWorld(clip, center, cue.Volume, 1f, 28f);
        }

        private static bool TryArtifactCue(string typeId, out ArtifactCue cue)
        {
            switch (typeId)
            {
                case "spring": cue = new ArtifactCue(0.38f, 330f, 920f, 0.16f, 2f, 0.72f, 0); return true;
                case "vein": cue = new ArtifactCue(0.56f, 105f, 42f, 0.52f, 1f, 0.95f, 1); return true;
                case "node": cue = new ArtifactCue(0.65f, 195f, 125f, 0.20f, 18f, 0.63f, 2); return true;
                case "drop": cue = new ArtifactCue(0.65f, 520f, 780f, 0.04f, 5f, 0.60f, 3); return true;
                case "bloodkin": cue = new ArtifactCue(0.62f, 150f, 75f, 0.25f, 3f, 0.82f, 4); return true;
                case "shell": cue = new ArtifactCue(0.64f, 410f, 245f, 0.12f, 12f, 0.70f, 5); return true;
                case "warmer": cue = new ArtifactCue(0.76f, 125f, 330f, 0.68f, 9f, 0.78f, 6); return true;
                case "sieve": cue = new ArtifactCue(0.72f, 610f, 285f, 0.18f, 22f, 0.58f, 7); return true;
                case "thunderer": cue = new ArtifactCue(0.72f, 480f, 80f, 0.72f, 28f, 0.95f, 8); return true;
                case "husher": cue = new ArtifactCue(0.74f, 720f, 145f, 0.55f, 4f, 0.55f, 9); return true;
                case "anchor": cue = new ArtifactCue(0.55f, 180f, 60f, 0.30f, 2f, 0.83f, 10); return true;
                case "dew": cue = new ArtifactCue(0.72f, 300f, 105f, 0.42f, 15f, 0.72f, 11); return true;
                case "memory": cue = new ArtifactCue(0.90f, 590f, 1050f, 0.05f, 7f, 0.62f, 12); return true;
                default: cue = default; return false;
            }
        }

        private static AudioClip GenerateArtifactCue(string id, ArtifactCue cue)
        {
            int count = Mathf.CeilToInt(cue.Seconds * SampleRate);
            float[] samples = new float[count];
            double phase = 0d;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)count;
                float frequency = Mathf.Lerp(cue.StartHz, cue.EndHz, t);
                phase += 2d * Math.PI * frequency / SampleRate;
                float fundamental = Mathf.Sin((float)phase);
                float harmonic = Mathf.Sin((float)phase * 2.01f) * 0.35f;
                float noise = Mathf.Sin(i * 12.9898f + cue.Timbre * 37.719f) * 43758.5453f;
                noise = (noise - Mathf.Floor(noise)) * 2f - 1f;
                float pulse = 1f;
                switch (cue.Timbre)
                {
                    case 1: pulse = Mathf.Exp(-t * 8f); break; // ground impact
                    case 3: pulse = Mathf.Exp(-t * 3f) * (0.7f + 0.3f * Mathf.Sin(t * 28f)); break;
                    case 4: pulse = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(t * 18f)), 7f); break; // two heartbeats
                    case 6: pulse = 0.5f + 0.5f * Mathf.Sin(t * 29f); break; // flames
                    case 8: pulse = Mathf.Exp(-t * 5f) + 0.35f * Mathf.Exp(-Mathf.Abs(t - 0.42f) * 28f); break;
                    case 9: pulse = Mathf.SmoothStep(0f, 1f, t) * (1f - t * 0.5f); break;
                    case 11: pulse = 0.65f + 0.35f * Mathf.Sin(t * 65f); break; // bubbling
                    case 12: pulse = Mathf.Exp(-t * 4f) + 0.55f * Mathf.Exp(-Mathf.Abs(t - 0.42f) * 20f); break;
                }
                float attack = Mathf.Min(1f, t * 45f);
                float release = Mathf.Clamp01((1f - t) * 12f);
                float tremolo = 0.78f + 0.22f * Mathf.Sin(t * cue.Tremolo * Mathf.PI * 2f);
                float wave = fundamental * (1f - cue.Noise * 0.65f) + harmonic * 0.35f + noise * cue.Noise;
                samples[i] = Mathf.Clamp(wave * attack * release * pulse * tremolo * 0.38f, -1f, 1f);
            }
            AudioClip clip = AudioClip.Create("Artifact_" + id, count, 1, SampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }
}
