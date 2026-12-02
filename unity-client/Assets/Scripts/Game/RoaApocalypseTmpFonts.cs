using System;
using TMPro;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>One bundled UI face for Latin, Cyrillic and numbers in Synty labels.</summary>
    public static class RoaApocalypseTmpFonts
    {
        private static TMP_FontAsset _font;
        private static bool _fontUnavailable;

        public static void Apply(GameObject root)
        {
            if (root == null || _fontUnavailable) return;
            if (_font == null)
            {
                if (TMP_Settings.instance == null) return;
                Font font = RoaUiFont.Default;
                if (font == null) return;
                // The dynamic SDF asset owns its atlas and material. Imported
                // Synty fonts are never cloned, modified or disposed here.
                try { _font = TMP_FontAsset.CreateFontAsset(font); }
                catch (Exception error)
                {
                    _fontUnavailable = true;
                    Debug.LogWarning("Unified UI TMP font unavailable: " + error.Message);
                    return;
                }
                if (_font == null) return;
                _font.name = "Realm UI Noto Sans";
            }
            foreach (TMP_Text label in root.GetComponentsInChildren<TMP_Text>(true))
            {
                if (label == null) continue;
                if (label.font != _font)
                {
                    label.font = _font;
                    // The original material preset references a different atlas.
                    label.fontSharedMaterial = _font.material;
                }
            }
        }
    }
}
