using System.Runtime.InteropServices;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Local window layout in browser CSS pixels. The framebuffer and renderer
    /// keep their native resolution; only the window's UI units are compensated.
    /// </summary>
    public static class RoaUiViewport
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern float RoaUi_CanvasPixelRatio();
        private static int _sampleFrame = -1;
        private static float _sampleRatio = 1f;
#endif
#if UNITY_EDITOR
        // Scoped by behavioral probes, restored in finally; never in a player.
        internal static float? DiagnosticPixelRatio { get; set; }
#endif

        public static float PixelsPerCssPixel(Canvas canvas = null)
        {
            float pixelsPerCssPixel = 1f;
#if UNITY_EDITOR
            if (DiagnosticPixelRatio.HasValue) pixelsPerCssPixel = DiagnosticPixelRatio.Value;
#elif UNITY_WEBGL
            // An offscreen camera texture has its own pixel viewport.
            if (canvas == null || canvas.worldCamera == null || canvas.worldCamera.targetTexture == null)
            {
                if (_sampleFrame != Time.frameCount)
                {
                    _sampleRatio = RoaUi_CanvasPixelRatio();
                    _sampleFrame = Time.frameCount;
                }
                pixelsPerCssPixel = _sampleRatio;
            }
#endif
            if (float.IsNaN(pixelsPerCssPixel) || float.IsInfinity(pixelsPerCssPixel) || pixelsPerCssPixel <= 0f)
                pixelsPerCssPixel = 1f;
            return pixelsPerCssPixel;
        }

        public static Rect ScaleRect(Rect rect, float factor)
        {
            return new Rect(rect.position * factor, rect.size * factor);
        }

        public static Vector2 Read(Canvas canvas, out float pixelsPerCssPixel)
        {
            pixelsPerCssPixel = canvas != null ? PixelsPerCssPixel(canvas) : 1f;
            return canvas != null ? canvas.pixelRect.size / pixelsPerCssPixel : Vector2.zero;
        }
    }
}
