using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Private five-minute marker sent by the server; independent of loot bags.</summary>
    public static class RoaDeathMapMarker
    {
        private static Sprite _sprite;

        public static bool TryRead(JObject self, out JObject marker)
        {
            marker = self?["deathMapMarker"] as JObject;
            long expiresAt = marker?["expiresAt"]?.Value<long>() ?? 0;
            if (marker == null || expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                || string.IsNullOrEmpty(marker["locationId"]?.ToString()))
            {
                marker = null;
                return false;
            }
            return true;
        }

        public static Sprite Sprite
        {
            get
            {
                if (_sprite != null) return _sprite;
                const int side = 48;
                var texture = new Texture2D(side, side, TextureFormat.RGBA32, false)
                {
                    name = "WhiteDeathSkull", filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
                };
                var pixels = new Color32[side * side];
                var silhouette = new bool[side * side];
                for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    float dx = (x - 23.5f) / 18f;
                    float dy = (y - 26f) / 17f;
                    bool dome = dx * dx + dy * dy < 1f && y >= 18;
                    bool jaw = x >= 13 && x <= 34 && y >= 10 && y < 24;
                    bool teeth = y >= 8 && y < 14 && ((x >= 15 && x <= 20) || (x >= 22 && x <= 26) || (x >= 28 && x <= 33));
                    bool eyes = y >= 22 && y <= 29 && ((x >= 12 && x <= 19) || (x >= 28 && x <= 35));
                    bool nose = y >= 18 && y <= 23 && Mathf.Abs(x - 23.5f) <= (23 - y) * 0.55f;
                    bool gap = y >= 12 && y <= 17 && (x == 21 || x == 27);
                    silhouette[y * side + x] = (dome || jaw || teeth) && !eyes && !nose && !gap;
                }
                for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    int index = y * side + x;
                    if (silhouette[index]) { pixels[index] = new Color32(255, 255, 255, 255); continue; }
                    bool outline = false;
                    for (int oy = -2; oy <= 2 && !outline; oy++)
                    for (int ox = -2; ox <= 2; ox++)
                        if (Mathf.Abs(ox) + Mathf.Abs(oy) <= 2 && x + ox >= 0 && x + ox < side
                            && y + oy >= 0 && y + oy < side && silhouette[(y + oy) * side + x + ox])
                            outline = true;
                    pixels[index] = outline ? new Color32(27, 24, 21, 255) : new Color32(255, 255, 255, 0);
                }
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                _sprite = UnityEngine.Sprite.Create(texture, new Rect(0, 0, side, side),
                    new Vector2(0.5f, 0.5f), 100f);
                _sprite.name = "WhiteDeathSkull";
                return _sprite;
            }
        }
    }
}
