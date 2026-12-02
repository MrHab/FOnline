using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Общая гарнитура uGUI и TextMeshPro для кириллицы, латиницы и цифр.
    /// В Standalone LegacyRuntime.ttf дополняется системными
    /// шрифтами и кириллица есть; в WebGL системных шрифтов нет, поэтому в сборку
    /// вложен Noto Sans (OFL, Resources/RealmUi/Fonts) с полной кириллицей.
    /// </summary>
    public static class RoaUiFont
    {
        private static Font _font;

        public static void FitSingleLine(Text label, string value)
        {
            label.text = value;
            float width = label.rectTransform.rect.width;
            if (label.preferredWidth <= width) return;
            int low = 0, high = value.Length;
            while (low < high)
            {
                int mid = (low + high + 1) / 2;
                label.text = value.Substring(0, mid) + "…";
                if (label.preferredWidth <= width) low = mid;
                else high = mid - 1;
            }
            if (low > 0 && char.IsHighSurrogate(value[low - 1])) low--;
            label.text = value.Substring(0, low).TrimEnd() + "…";
        }

        public static Font Default
        {
            get
            {
                if (_font != null) return _font;
                _font = Resources.Load<Font>("RealmUi/Fonts/NotoSans");
                if (_font == null) _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                return _font;
            }
        }
    }
}
