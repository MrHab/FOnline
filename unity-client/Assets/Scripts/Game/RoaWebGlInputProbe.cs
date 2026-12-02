using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Opt-in Unity frame/input diagnostics, restricted to the entered game.
    /// Live URL flags support enabling a sample after login. Typed text is never logged.
    /// </summary>
    public sealed class RoaWebGlInputProbe : MonoBehaviour
    {
        private readonly RoaWebGlFrameWindow _window = new RoaWebGlFrameWindow();
        private readonly int[] _histogram = new int[RoaWebGlFrameWindow.HistogramBinCount];
        // At most2001 nonzero pairs: <=32016 chars (4-digit bin + ':' +10-digit count + ',').
        // Capacity also covers scalar metadata; construction/log-string allocations are outside Sample.
        private readonly StringBuilder _distributionText = new StringBuilder(49152, 49152);
        private double _nextFlagPoll;
        private int _flags;
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern int RoaWebGl_DiagnosticFlags();
#endif

        private void Update()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (RoaGameBootstrap.Active == null || !RoaGameBootstrap.Active.InGame || !Application.isFocused)
            { _window.Reset(); return; }
            double now = Time.realtimeSinceStartupAsDouble;
            if (now >= _nextFlagPoll)
            {
                _nextFlagPoll = now + .5;
                int flags = RoaWebGl_DiagnosticFlags();
                if (flags != _flags) _window.Reset();
                _flags = flags;
            }
            if ((_flags & 3) == 0) { _window.Reset(); return; }
            if ((_flags & 2) != 0)
            {
                if (Input.GetMouseButtonDown(0)) Debug.Log("[ROA-input] mouse down at " + Input.mousePosition);
                if (Input.anyKeyDown) Debug.Log("[ROA-input] key down");
            }
            if (!_window.Sample(now, out var sample))
            {
                if (_window.LastFault != RoaWebGlFrameWindow.WindowFault.None)
                    Debug.LogWarning("[ROA-input] distributionValid=0 frameWindowFault=" + _window.LastFault);
                return;
            }
            // Export while the token is valid, before any subsequent sample/reset can recycle its buffer.
            string distribution = FormatDistribution(sample);
            string renderCheckpoint = FormatRenderCheckpoint();
            EventSystem es = EventSystem.current;
            Debug.Log("[ROA-input] fps=" + sample.Fps.ToString("0.0", CultureInfo.InvariantCulture)
                + " frames=" + sample.Frames + " seconds=" + sample.Seconds.ToString("0.000", CultureInfo.InvariantCulture)
                + " maxFrameMs=" + sample.MaximumFrameMilliseconds.ToString("0.00", CultureInfo.InvariantCulture)
                + " over33=" + sample.Over33 + " over50=" + sample.Over50 + " over100=" + sample.Over100
                + " screen=" + Screen.width + "x" + Screen.height
                + " es=" + (es != null ? es.name + "/" + (es.currentInputModule != null ? es.currentInputModule.GetType().Name : "noModule") + " over=" + es.IsPointerOverGameObject() : "null")
                + " focus=" + Application.isFocused + distribution + renderCheckpoint);
#endif
        }

        string FormatDistribution(in RoaWebGlFrameWindow.Snapshot sample)
        {
            bool copied = _window.TryCopyHistogram(sample, _histogram);
            var text = _distributionText; text.Clear();
            text.Append(" frameSchema=").Append(RoaWebGlFrameWindow.HistogramSchema)
                .Append(" frameCoverage=focused-ingame-update-emitted-window-v1")
                .Append(" histUnits=ms histBinWidthMs=0.5 histTailLowerMs=1000 quantile=nearest-rank")
                .Append(" boundsUpper=exclusive-unless-tail")
                .Append(" frameSequence=").Append(sample.Sequence)
                .Append(" windowStart=").Append(sample.StartSeconds.ToString("R", CultureInfo.InvariantCulture))
                .Append(" windowEnd=").Append(sample.EndSeconds.ToString("R", CultureInfo.InvariantCulture))
                .Append(" secondsExact=").Append(sample.Seconds.ToString("R", CultureInfo.InvariantCulture))
                .Append(" maxFrameMsExact=").Append(sample.MaximumFrameMilliseconds.ToString("R", CultureInfo.InvariantCulture))
                .Append(" distributionValid=").Append(copied ? 1 : 0)
                .Append(" distributionCount=").Append(copied ? sample.DistributionCount : 0)
                .Append(" tailCount=").Append(copied ? sample.TailCount : 0)
                .Append(" p95LowerMs=").Append((copied ? sample.P95LowerMs : double.NaN).ToString("R", CultureInfo.InvariantCulture))
                .Append(" p95UpperMs=").Append((copied ? sample.P95UpperMs : double.NaN).ToString("R", CultureInfo.InvariantCulture))
                .Append(" p99LowerMs=").Append((copied ? sample.P99LowerMs : double.NaN).ToString("R", CultureInfo.InvariantCulture))
                .Append(" p99UpperMs=").Append((copied ? sample.P99UpperMs : double.NaN).ToString("R", CultureInfo.InvariantCulture))
                .Append(" hist=");
            bool first = true;
            if (copied)
            {
                for (int i = 0; i < _histogram.Length; i++)
                {
                    if (_histogram[i] == 0) continue;
                    if (!first) text.Append(',');
                    text.Append(i).Append(':').Append(_histogram[i]); first = false;
                }
            }
            else text.Append("unavailable");
            return text.ToString();
        }

        // Read-only emission checkpoint, not proof of constant scales across the window or all cameras.
        static string FormatRenderCheckpoint()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            var mainCamera = Camera.main;
            double renderScale = pipeline != null ? (double)pipeline.renderScale : double.NaN;
            int mainCameraDynamicResolution = mainCamera != null ? (mainCamera.allowDynamicResolution ? 1 : 0) : -1;
            return " renderCheckpoint=emission-only-v1"
                + " renderScale=" + renderScale.ToString("R", CultureInfo.InvariantCulture)
                + " resolutionScalingFixedDPIFactor=" + ((double)QualitySettings.resolutionScalingFixedDPIFactor).ToString("R", CultureInfo.InvariantCulture)
                + " widthScaleFactor=" + ((double)ScalableBufferManager.widthScaleFactor).ToString("R", CultureInfo.InvariantCulture)
                + " heightScaleFactor=" + ((double)ScalableBufferManager.heightScaleFactor).ToString("R", CultureInfo.InvariantCulture)
                + " qualityLevel=" + QualitySettings.GetQualityLevel().ToString(CultureInfo.InvariantCulture)
                + " mainCameraAllowDynamicResolution=" + mainCameraDynamicResolution.ToString(CultureInfo.InvariantCulture);
        }

        private void OnDisable() { _window.Reset(); _flags = 0; _nextFlagPoll = 0; }
    }
}
