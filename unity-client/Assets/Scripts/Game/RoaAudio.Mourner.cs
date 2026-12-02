using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaAudio
    {
        private readonly Dictionary<string, AudioClip> _mournerClips =
            new Dictionary<string, AudioClip>(StringComparer.Ordinal);
        public int MournerCueCount { get; private set; }

        public AudioClip MournerClip(string cue)
        {
            if (cue != "idle" && cue != "step" && cue != "attack" && cue != "lure"
                && cue != "hurt" && cue != "death") return null;
            if (!_mournerClips.TryGetValue(cue, out AudioClip clip) || clip == null)
            {
                clip = Resources.Load<AudioClip>("Audio/Creatures/Mourner/" + cue);
                if (clip != null) _mournerClips[cue] = clip;
            }
            return clip;
        }

        public void PlayMournerCue(string cue, Vector3 position)
        {
            AudioClip clip = MournerClip(cue);
            if (clip == null) return;
            bool background = cue == "idle" || cue == "step";
            PlayWorld(clip, position, cue == "step" ? .30f : cue == "idle" ? .40f : .85f,
                1f, cue == "lure" ? 24f : background ? 10f : 18f, !background);
            MournerCueCount++;
        }
    }
}
