using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Матовые поверхности, текст и состояния полевого терминала.</summary>
    public static class RoaUiPalette
    {
        public static readonly Color InkPrimary = new Color32(242, 240, 229, 255);
        public static readonly Color InkLabel = new Color32(186, 199, 198, 255);
        public static readonly Color InkMuted = new Color32(141, 156, 157, 255);
        public static readonly Color Accent = new Color32(244, 187, 102, 255);
        public static readonly Color Negative = new Color32(244, 149, 125, 255);
        public static readonly Color Positive = new Color32(157, 204, 174, 255);
        public static readonly Color CanvasBg = new Color32(19, 27, 29, 255);
        public static readonly Color PanelBg = new Color32(26, 36, 39, 255);
        public static readonly Color TileBg = new Color32(38, 50, 53, 255);
        public static readonly Color TileSelected = new Color32(71, 58, 39, 255);
        public static readonly Color TileBorder = new Color32(103, 123, 124, 110);
        public static readonly Color PanelBorder = new Color32(100, 120, 122, 115);
        public static readonly Color EquippedEdge = Accent;
        public static readonly Color Divider = new Color32(110, 131, 132, 108);

        /// <summary>
        /// Цвет имени предмета по тиру. RoaGearData.TierTint для нулевого тира отдаёт
        /// Color.clear — для подписи это прозрачный, то есть невидимый текст, поэтому
        /// здесь нетированные предметы получают обычный яркий цвет.
        /// </summary>
        public static Color TierInk(int tier)
        {
            if (tier < 1 || tier > 5) return InkPrimary;
            Color tint = RoaGearData.TierTint(tier);
            return Color.Lerp(tint, InkPrimary, .4f);
        }

        private static Sprite _plate, _pill;

        public static Sprite Pill() => _pill != null ? _pill : _pill = RoundedPlate(64, 31f);

        /// <summary>
        /// Белая плитка со скруглением под 9-slice: итоговый цвет задаёт Image.color.
        /// Одна текстура на весь интерфейс — Image.sprite её только ссылается.
        /// </summary>
        public static Sprite Plate()
        {
            if (_plate != null) return _plate;
            return _plate = RoundedPlate(24, 5f);
        }

        private static Sprite RoundedPlate(int size, float radius)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "PipboyPlate"
            };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(0f, Mathf.Max(radius - x, x - (size - 1 - radius)));
                    float dy = Mathf.Max(0f, Mathf.Max(radius - y, y - (size - 1 - radius)));
                    float corner = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(radius - corner + 0.5f);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f),
                                   100f, 0, SpriteMeshType.FullRect, Vector4.one * (radius + 1f));
        }
    }
}
