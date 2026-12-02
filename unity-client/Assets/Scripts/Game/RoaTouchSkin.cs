using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    // Artwork is authored on the 1862 x 845 landscape reference. Anchors use
    // the device safe area; touch bounds are sized independently of the art.
    internal static class RoaTouchSkin
    {
        internal static readonly Color Ink = new Color32(250, 236, 207, 255);
        private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>();

        internal const float SideInset = 23f;
        internal const float TopInset = 30f;
        internal const float MapBevel = 4f;
        internal const float RowGap = 9f;

        internal static float Factor(float safeCssHeight) => Mathf.Clamp(safeCssHeight / 845f, .39f, .72f);

        internal static float CanvasUnit(Canvas canvas)
        {
            float density = RoaUiViewport.PixelsPerCssPixel(canvas);
            return Factor(Screen.safeArea.height / density) * density / Mathf.Max(.01f, canvas.scaleFactor);
        }

        // Overlay canvas transforms are in physical screen pixels. Snap the visible
        // face, leaving the independent CSS-sized touch target in place.
        internal static void SnapFace(RectTransform rect)
        {
            Rect box = rect.rect;
            Vector3 topLeft = rect.TransformPoint(new Vector3(box.xMin, box.yMax));
            Vector3 bottomRight = rect.TransformPoint(new Vector3(box.xMax, box.yMin));
            float width = bottomRight.x - topLeft.x;
            float height = topLeft.y - bottomRight.y;
            if (width < 1f || height < 1f) return;
            Vector3 scale = rect.localScale;
            rect.localScale = new Vector3(scale.x * Mathf.Round(width) / width,
                scale.y * Mathf.Round(height) / height, scale.z);
            Vector3 origin = rect.TransformPoint(new Vector3(box.xMin, box.yMax));
            rect.position += new Vector3(Mathf.Round(topLeft.x) - origin.x, Mathf.Round(topLeft.y) - origin.y, 0f);
        }

        internal static Sprite Art(string name) => ResourceArt("TouchHud/" + name);

        internal static Sprite ResourceArt(string name)
        {
            if (!Sprites.TryGetValue(name, out Sprite sprite) || sprite == null)
                Sprites[name] = sprite = Resources.Load<Sprite>("RealmUi/" + name);
            return sprite;
        }

        internal static Image Plate(RectTransform parent, string name, Sprite artwork = null)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            var rect = (RectTransform)child.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            Image face = child.GetComponent<Image>();
            face.sprite = artwork != null ? artwork : Art(name);
            face.raycastTarget = false;
            return face;
        }
    }
}
