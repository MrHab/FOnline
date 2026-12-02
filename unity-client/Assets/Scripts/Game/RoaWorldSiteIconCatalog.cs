using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Map portraits for mobile groups, outposts and raider bases.</summary>
    public static class RoaWorldSiteIconCatalog
    {
        private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>();

        public static void Preload()
        {
            Sprite("caravan");
            Sprite("outpost");
            Sprite("patrol");
            Sprite("raiderBase");
            Sprite("anomalyCluster");
        }

        // Map colours are deliberately brighter than clothing colours so small portraits
        // remain identifiable on both the dark world map and the light local map.
        public static Color FactionColor(string factionId)
        {
            switch (RoaPipboy.CanonicalFactionId(factionId))
            {
                case "uprava": return new Color32(73, 161, 229, 255);
                case "free_artels": return new Color32(234, 145, 66, 255);
                case "contour": return new Color32(83, 204, 153, 255);
                case "tract_league": return new Color32(239, 205, 78, 255);
                case "seconds": return new Color32(153, 221, 231, 255);
                case "continuity": return new Color32(174, 130, 219, 255);
                case "raiders":
                case "ash_raiders": return new Color32(231, 78, 77, 255);
                case "free_settlers": return new Color32(161, 199, 92, 255);
                case "iron_clans": return new Color32(198, 105, 117, 255);
                default: return new Color32(191, 196, 182, 255);
            }
        }

        public static string FactionForSite(JObject site)
        {
            string kind = site?["kind"]?.ToString();
            return kind == "outpost" ? site?["ownerFaction"]?.ToString() ?? "neutral"
                : kind == "patrol" ? site?["faction"]?.ToString() ?? "neutral"
                : kind == "raiderBase" && site?["active"]?.Value<bool>() == false ? "inactive" : string.Empty;
        }

        public static string FactionHex(string factionId)
        {
            return ColorUtility.ToHtmlStringRGB(FactionColor(factionId));
        }

        public static Texture2D Texture(string kind, string factionId = null)
        {
            if (kind == "anomalyCluster")
            {
                if (!Textures.TryGetValue(kind, out Texture2D anomaly))
                    Textures[kind] = anomaly = BuildAnomalyClusterIcon();
                return anomaly;
            }
            if (kind != "caravan" && kind != "outpost" && kind != "patrol" && kind != "raiderBase") return null;
            if (!Textures.TryGetValue(kind, out Texture2D texture))
            {
                texture = Resources.Load<Texture2D>("RealmUi/WorldSites/" + kind);
                if (texture != null) Textures[kind] = texture;
            }
            if (texture == null || (kind != "outpost" && kind != "patrol"
                && !(kind == "raiderBase" && factionId == "inactive")) || string.IsNullOrEmpty(factionId)) return texture;
            string faction = RoaPipboy.CanonicalFactionId(factionId);
            string key = kind + ":" + faction;
            if (Textures.TryGetValue(key, out Texture2D coloured)) return coloured;
            Color tint = FactionColor(faction);
            Color32[] pixels = texture.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 pixel = pixels[i];
                if (pixel.a == 0) continue;
                if (kind == "raiderBase" && faction == "inactive")
                {
                    byte gray = (byte)Mathf.RoundToInt((pixel.r * 0.30f + pixel.g * 0.59f + pixel.b * 0.11f) * 0.72f);
                    pixels[i] = new Color32(gray, gray, gray, pixel.a);
                    continue;
                }
                float light = (pixel.r * 0.30f + pixel.g * 0.59f + pixel.b * 0.11f) / 255f;
                float strength = Mathf.Clamp(0.23f + light * 1.45f, 0f, 1.35f);
                pixels[i] = new Color32((byte)Mathf.RoundToInt(Mathf.Min(255f, tint.r * 255f * strength)),
                    (byte)Mathf.RoundToInt(Mathf.Min(255f, tint.g * 255f * strength)),
                    (byte)Mathf.RoundToInt(Mathf.Min(255f, tint.b * 255f * strength)), pixel.a);
            }
            coloured = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false)
            {
                name = "WorldSite_" + key, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
            };
            coloured.SetPixels32(pixels);
            coloured.Apply(false, true);
            Textures[key] = coloured;
            return coloured;
        }

        public static Sprite Sprite(string kind, string factionId = null)
        {
            string key = kind + ":" + (factionId ?? string.Empty);
            if (Sprites.TryGetValue(key, out Sprite sprite)) return sprite;
            Texture2D texture = Texture(kind, factionId);
            if (texture == null) return null;
            sprite = UnityEngine.Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                new Vector2(0.5f, 0.5f), 100f);
            Sprites[key] = sprite;
            return sprite;
        }

        private static Texture2D BuildAnomalyClusterIcon()
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "AnomalyClusterIcon", filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float px = x + 0.5f - size * 0.5f;
                float py = y + 0.5f - size * 0.5f;
                float r = Mathf.Sqrt(px * px + py * py);
                float angle = Mathf.Atan2(py, px);
                bool badge = Mathf.Abs(px) < 27f && Mathf.Abs(py) < 27f
                    && Mathf.Abs(px) * 0.58f + Mathf.Abs(py) < 36f;
                bool rim = badge && (Mathf.Abs(px) > 24f || Mathf.Abs(py) > 24f
                    || Mathf.Abs(px) * 0.58f + Mathf.Abs(py) > 33f);
                bool orbit = Mathf.Abs(r - 19f) < 2.1f && Mathf.Sin(angle * 3f + r * 0.3f) > -0.55f;
                bool inner = Mathf.Abs(r - 11f) < 1.7f && Mathf.Sin(angle * 3f - 0.7f) < 0.6f;
                float spiral = Mathf.Abs(r - (7f + 2.5f * (angle + Mathf.PI)));
                bool arc = spiral < 2f && r > 8f && r < 22f;
                bool spark = (Mathf.Abs(px) < 2.4f && Mathf.Abs(py) < 9f)
                    || (Mathf.Abs(py) < 2.4f && Mathf.Abs(px) < 9f);
                pixels[y * size + x] = !badge ? new Color32(0, 0, 0, 0)
                    : spark ? new Color32(255, 225, 146, 255)
                    : orbit || arc ? new Color32(108, 231, 229, 255)
                    : inner ? new Color32(79, 174, 204, 255)
                    : rim ? new Color32(71, 183, 197, 255)
                    : new Color32(18, 37, 43, 238);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
