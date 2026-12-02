using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace RealmOfAshes.Game
{
    /// <summary>Auth-only set; never registered as a gameplay location.</summary>
    public sealed class RoaFrontendStage : MonoBehaviour
    {
        public const int PresentationLayer = 29;
        private const int AccountUiLayer = 5;
        public const int ArtworkWidth = 1672;
        public const int ArtworkHeight = 941;
        public const float ArtworkAspect = (float)ArtworkWidth / ArtworkHeight;
        private const float WidestArtworkFraming = 2.4f;
        public const string LoginScenePath = "Assets/Scenes/Frontend/RoaFrontendLogin.unity";
        public const string SelectionScenePath = "Assets/Scenes/Frontend/RoaFrontendSelection.unity";
        public Camera StageCamera;
        [SerializeField] private Camera artworkCamera;
        [SerializeField] private MeshRenderer artworkScreen;
        public Camera ArtworkCamera => artworkCamera;
        public int AccountLayer => artworkCamera != null ? AccountUiLayer : PresentationLayer;
        public Transform CharacterAnchor;
        public Transform AccountPanelAnchor;
        [SerializeField] private bool frameLoginForm;
        public bool CinematicLogin => frameLoginForm;
        public const float PanelWidth = 2.7f;
        public static readonly Vector2 PanelResolution = new Vector2(960f, 800f);
        public bool CharacterSelection;
        private float _authoredFov;
        private Vector2Int _lastSize;
        private Rect _lastSafeArea;
        private RenderTexture _artwork;
        private MaterialPropertyBlock _screenMaterial;
        private Vector2Int _failedArtworkSize;
        private float _renderArtworkAfter;
        private bool _frameDirty;

        public void EnableLoginFraming(Camera camera, MeshRenderer screen)
        {
            frameLoginForm = true;
            artworkCamera = camera;
            artworkScreen = screen;
        }

        public void Bind(RenderTexture texture, bool visible = true)
        {
            if (StageCamera == null) return;
            StageCamera.targetTexture = texture;
            StageCamera.enabled = visible;
            if (visible) FitComposition();
            else
            {
                _failedArtworkSize = Vector2Int.zero;
                ReleaseArtwork();
            }
        }

        private void LateUpdate()
        {
            if (StageCamera == null || !StageCamera.enabled) return;
            FitComposition();
            if (artworkCamera != null) RenderArtwork();
        }

        public static void SetArtworkViewport(Camera camera, float aspect)
        {
            float authoredTangent = Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f);
            // Narrow screens keep the authored silhouette at the top and reveal the actual road below.
            float topFraction = Mathf.Min(1f, aspect / ArtworkAspect);
            float tangent = authoredTangent / topFraction * Mathf.Min(1f, WidestArtworkFraming / aspect);
            float fieldOfView = 2f * Mathf.Atan(tangent) * Mathf.Rad2Deg;
            camera.aspect = aspect;
            Matrix4x4 projection = Matrix4x4.Perspective(fieldOfView, aspect, camera.nearClipPlane, camera.farClipPlane);
            projection.m12 = topFraction - 1f;
            camera.projectionMatrix = projection;
        }

        private static Vector2Int ArtworkRenderSize(Vector2Int viewport)
        {
            int longestSide = Mathf.Max(viewport.x, viewport.y);
            // Cap the cached art texture on HiDPI screens without changing its aspect ratio.
            int longestRenderSide = longestSide <= 768 ? 768 : longestSide <= 1152 ? 1152 : ArtworkWidth;
            float scale = (float)longestRenderSide / longestSide;
            return new Vector2Int(Mathf.Max(2, Mathf.RoundToInt(viewport.x * scale)),
                Mathf.Max(2, Mathf.RoundToInt(viewport.y * scale)));
        }

        private void RenderArtwork()
        {
            if (_lastSize.x < 1 || _lastSize.y < 1) return;
            float aspect = (float)_lastSize.x / _lastSize.y;
            Vector2Int renderSize = ArtworkRenderSize(_lastSize);
            bool missingTexture = _artwork == null || !_artwork.IsCreated();
            bool resizeReady = !Application.isPlaying || Time.unscaledTime >= _renderArtworkAfter;

            if (renderSize != _failedArtworkSize && (missingTexture
                || (resizeReady && (_artwork.width != renderSize.x || _artwork.height != renderSize.y))))
            {
                var target = new RenderTexture(renderSize.x, renderSize.y, 24, RenderTextureFormat.ARGB32)
                {
                    name = "Checkpoint art",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                try
                {
                    if (!target.Create()) throw new System.InvalidOperationException("Checkpoint render texture could not be created.");
                    SetArtworkViewport(artworkCamera, (float)renderSize.x / renderSize.y);
                    var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                    if (!RenderPipeline.SupportsRenderRequest(artworkCamera, request))
                        throw new System.InvalidOperationException("Checkpoint camera requests are unavailable.");
                    RenderPipeline.SubmitRenderRequest(artworkCamera, request);
                    ReleaseArtwork();
                    _artwork = target;
                    _frameDirty = true;
                }
                catch (System.Exception error)
                {
                    target.Release();
                    DestroyArtwork(target);
                    _failedArtworkSize = renderSize;
                    if (missingTexture)
                    {
                        artworkScreen.enabled = false;
                        StageCamera.cullingMask |= 1 << PresentationLayer;
                    }
                    Debug.LogWarning("[FRONTEND] Checkpoint composition fallback: " + error.Message);
                }
            }

            if (_artwork == null || !_artwork.IsCreated() || !_frameDirty) return;
            _frameDirty = false;
            artworkScreen.enabled = true;
            StageCamera.cullingMask = 1 << AccountUiLayer;
            if (_screenMaterial == null) _screenMaterial = new MaterialPropertyBlock();
            _screenMaterial.SetTexture("_BaseMap", _artwork);
            // Fill the viewport with the cached texture even while a mobile resize is settling.
            float textureAspect = (float)_artwork.width / _artwork.height;
            float u = Mathf.Min(1f, aspect / textureAspect);
            float v = Mathf.Min(1f, textureAspect / aspect);
            _screenMaterial.SetVector("_ArtworkUv", new Vector4(u, v, (1f - u) * .5f,
                (1f - v) * (aspect < ArtworkAspect ? 1f : .5f)));
            artworkScreen.SetPropertyBlock(_screenMaterial);
        }

        private void ReleaseArtwork()
        {
            if (_artwork == null) return;
            _artwork.Release();
            DestroyArtwork(_artwork);
            _artwork = null;
        }

        private static void DestroyArtwork(RenderTexture target)
        {
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }

        private void OnDestroy() => ReleaseArtwork();

        private void FitComposition()
        {
            RenderTexture target = StageCamera.targetTexture;
            var size = new Vector2Int(StageCamera.pixelWidth, StageCamera.pixelHeight);
            if (size.x < 1 || size.y < 1) return;
            Rect safe = target == null ? Screen.safeArea : new Rect(0, 0, size.x, size.y);
            if (safe.width < 1f || safe.height < 1f) safe = new Rect(0, 0, size.x, size.y);
            if (_lastSize == size && _lastSafeArea == safe) return;
            if (_authoredFov <= 0f) _authoredFov = StageCamera.fieldOfView;
            if (_lastSize != size) _renderArtworkAfter = Time.unscaledTime + .12f;
            _lastSize = size;
            _lastSafeArea = safe;
            _frameDirty = true;

            if (CinematicLogin)
            {
                if (artworkScreen != null)
                {
                    float height = 4f * Mathf.Tan(_authoredFov * Mathf.Deg2Rad * .5f);
                    artworkScreen.transform.localScale = new Vector3(height * size.x / size.y, height, 1f);
                }
                return;
            }

            // Both the terminal and the full-length portrait fit the authored 16:9 view.
            // Widen only enough to keep that view inside the usable screen after a resize.
            float halfWidth = Mathf.Min(size.x * .5f - safe.xMin, safe.xMax - size.x * .5f);
            float halfHeight = Mathf.Min(size.y * .5f - safe.yMin, safe.yMax - size.y * .5f);
            float availableHeight = 2f * Mathf.Min(halfHeight, halfWidth * 9f / 16f);
            float expansion = Mathf.Max(1f, size.y / Mathf.Max(1f, availableHeight));
            float halfAngle = _authoredFov * .5f * Mathf.Deg2Rad;
            StageCamera.fieldOfView = 2f * Mathf.Atan(Mathf.Tan(halfAngle) * expansion) * Mathf.Rad2Deg;
        }

        public void PlaceAccountPanel(RectTransform panel, float pixelsPerCssPixel)
        {
            if (!CinematicLogin)
            {
                panel.sizeDelta = PanelResolution;
                panel.localScale = Vector3.one * (PanelWidth / PanelResolution.x);
                panel.SetPositionAndRotation(AccountPanelAnchor.position, AccountPanelAnchor.rotation);
                return;
            }

            FitComposition();
            if (_lastSize.x < 1 || _lastSize.y < 1) return;
            Rect safe = RoaUiViewport.ScaleRect(_lastSafeArea, 1f / pixelsPerCssPixel);
            float margin = Mathf.Clamp(safe.width * .047f, 12f, 84f);
            float width = Mathf.Min(safe.width - 2f * margin, Mathf.Clamp(safe.width * .48f, 350f, 504f));
            float formHeight = safe.height;
            if (artworkCamera != null && safe.height > safe.width)
                formHeight -= Mathf.Min(safe.width / ArtworkAspect, Mathf.Max(0, safe.height - 430f));
            float height = Mathf.Min(formHeight - 24f, 506f);
            if (width <= 0f || height <= 0f) return;
            bool sidePanel = safe.width >= 700f || (safe.width >= 560f && safe.width >= safe.height * 1.35f);
            float x = sidePanel ? safe.xMax - margin - width * .5f : safe.center.x;
            const float distance = 1f;
            Vector3 point = new Vector3(x, safe.yMin + formHeight * .5f, 0f) * pixelsPerCssPixel;
            point.z = distance;
            Vector3 center = StageCamera.ScreenToWorldPoint(point);
            // Derive the projection scale before translating to the isolated world origin.
            // Subtracting two positions one pixel apart there loses precision on high-DPI screens.
            float viewHeight = 2f * distance * Mathf.Tan(StageCamera.fieldOfView * Mathf.Deg2Rad * .5f);
            float units = viewHeight * pixelsPerCssPixel / _lastSize.y;
            AccountPanelAnchor.SetPositionAndRotation(center, StageCamera.transform.rotation);
            panel.sizeDelta = new Vector2(width, height);
            panel.localScale = Vector3.one * units;
            panel.SetPositionAndRotation(center, AccountPanelAnchor.rotation);
        }
    }
}
