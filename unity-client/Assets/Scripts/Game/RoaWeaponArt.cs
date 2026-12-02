using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;
using UnityEngine.Rendering;
using RenderPipeline = UnityEngine.Rendering.RenderPipeline;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Силуэт оружия для центра оружейной консоли.
    ///
    /// Web показывает там инлайн-SVG на каждый ствол (itemArtHtml). SVG в Unity
    /// нет, зато есть сами GLB-модели оружия — те же, что держит персонаж.
    /// Для HUD модель рендерится один раз в RenderTexture. Оружейный верстак
    /// включает LivePreview: поворот и масштаб камеры обновляют изображение.
    ///
    /// Сцены спрятаны ниже Y = −10500, с интервалом 30 м. Камеры со служебным
    /// слоем 31 и far 20 м не видят модели других превью.
    /// </summary>
    public sealed class RoaWeaponArt : MonoBehaviour
    {
        public string BaseUrl = "http://127.0.0.1:3000";
        public bool LivePreview;

        private const float SceneY = -10500f;
        private const int Width = 512;
        private const int Height = 192;

        private Transform _sceneRoot;
        private Transform _pivot;
        private static int _sceneIndex;
        private bool _visible = true;
        private bool _dirty;
        private float _yaw;
        private float _pitch;
        private float _zoom = 1f;
        private float _frameSize;
        private Camera _camera;
        private RenderTexture _texture;
        private GameObject _model;
        private GameObject _nativeVisual;
        private JObject _mods = new JObject();
        private string _loadedWeaponId = string.Empty;
        private string _loadingWeaponId = string.Empty;

        /// <summary>Готовый кадр; null, пока оружие без модели (кулаки) или грузится.</summary>
        public Texture ArtTexture { get; private set; }

        public void SetVisible(bool visible)
        {
            _visible = visible;
            if (_sceneRoot != null) _sceneRoot.gameObject.SetActive(visible);
            if (visible) _dirty = true;
        }

        public void Rotate(Vector2 delta)
        {
            if (!LivePreview || _pivot == null) return;
            _yaw -= delta.x * 0.45f;
            _pitch = Mathf.Clamp(_pitch + delta.y * 0.35f, -70f, 70f);
            _pivot.localRotation = Quaternion.Euler(_pitch, _yaw, 0f);
            _dirty = true;
        }

        public void Zoom(float delta)
        {
            if (!LivePreview || _camera == null) return;
            _zoom = Mathf.Clamp(_zoom * Mathf.Exp(-delta * 0.12f), 0.6f, 1.8f);
            _camera.orthographicSize = _frameSize * _zoom;
            _dirty = true;
        }

        private void LateUpdate()
        {
            if (LivePreview && _visible && _dirty && _model != null) RenderNow();
        }

        private void RenderNow()
        {
            if (GraphicsSettings.currentRenderPipeline != null)
                RenderPipeline.SubmitRenderRequest(_camera,
                    new RenderPipeline.StandardRequest { destination = _texture });
            else _camera.Render();
            ArtTexture = _texture;
            _dirty = false;
        }

        /// <summary>Показать оружие. Пустой id и кулаки гасят арт.</summary>
        public void Show(string weaponId, JObject mods = null)
        {
            weaponId = weaponId ?? string.Empty;
            bool changed = !JToken.DeepEquals(_mods, mods ?? new JObject());
            if (changed) _mods = mods != null ? (JObject)mods.DeepClone() : new JObject();
            if (weaponId == _loadedWeaponId || weaponId == _loadingWeaponId)
            {
                if (changed && weaponId == _loadedWeaponId && _nativeVisual != null) FrameAndRender();
                return;
            }

            if (string.IsNullOrEmpty(weaponId) || weaponId == "fists")
            {
                Clear(weaponId);
                return;
            }

            _loadingWeaponId = weaponId;
            _ = LoadAndRender(weaponId);
        }

        private void Clear(string weaponId)
        {
            if (_model != null) Destroy(_model);
            _model = null;
            _nativeVisual = null;
            ArtTexture = null;
            _loadedWeaponId = weaponId;
            _loadingWeaponId = string.Empty;
        }

        private async Task LoadAndRender(string weaponId)
        {
            EnsureScene();

            GameObject prefab = LivePreview ? RoaApocalypseModels.Weapon(weaponId) : null;
            if (prefab != null)
            {
                if (_model != null) Destroy(_model);
                _model = new GameObject("WeaponArt:" + weaponId);
                _model.transform.SetParent(_pivot, false);
                GameObject visual = Instantiate(prefab, _model.transform, false);
                _nativeVisual = visual;
                foreach (Collider collider in visual.GetComponentsInChildren<Collider>(true))
                    collider.enabled = false;
                foreach (Animator animator in visual.GetComponentsInChildren<Animator>(true))
                    animator.enabled = false;
                SetLayerRecursively(_model, RoaCharacterPreview.PreviewLayer);
                FrameAndRender();
                _loadedWeaponId = weaponId;
                _loadingWeaponId = string.Empty;
                return;
            }

            string rigId = RoaApocalypseModels.WeaponRig(weaponId);
            string url = BaseUrl.TrimEnd('/') + "/assets/models/weapons/weapon_" + rigId + ".glb";
            var import = new GltfImport();

            if (!await import.Load(RoaModelUrl.Lite(url)))
            {
                // Нет модели — нет арта; консоль переживёт, но след в логе обязателен.
                Debug.LogWarning("[ROA] Арт оружия не загрузился: " + url);
                import.Dispose();
                if (this != null && _loadingWeaponId == weaponId) Clear(weaponId);
                return;
            }

            // Пока грузили, оружие могли сменить ещё раз — этот рендер уже никому не нужен.
            if (this == null || _loadingWeaponId != weaponId) { import.Dispose(); return; }

            var candidate = new GameObject("WeaponArt:" + weaponId);
            candidate.transform.SetParent(_pivot, false);
            candidate.SetActive(false);

            bool instantiated = await import.InstantiateMainSceneAsync(candidate.transform);
            if (this == null || _loadingWeaponId != weaponId)
            {
                if (candidate != null) Destroy(candidate);
                import.Dispose();
                return;
            }
            if (!instantiated)
            {
                Debug.LogWarning("[ROA] Арт оружия не создан: " + weaponId);
                Destroy(candidate);
                import.Dispose();
                if (_loadingWeaponId == weaponId) Clear(weaponId);
                return;
            }

            if (_model != null) Destroy(_model);
            _model = candidate;
            _model.SetActive(true);

            _nativeVisual = RoaApocalypseVisuals.AttachStatic(_model.transform,
                RoaApocalypseModels.Weapon(weaponId), 180f);

            SetLayerRecursively(_model, RoaCharacterPreview.PreviewLayer);
            FrameAndRender();

            _loadedWeaponId = weaponId;
            _loadingWeaponId = string.Empty;
            import.Dispose();
        }

        /// <summary>
        /// Поставить модель в профиль и отрендерить один кадр.
        ///
        /// Оружие в GLB лежит стволом вдоль Z (в руках персонаж смотрит по +Z),
        /// а камера сцены смотрит с +X — значит без поворота модель видна сбоку,
        /// в полный профиль. Первый вариант поворачивал её на 90° и рисовал
        /// ствол В ТОРЕЦ: на скриншоте от винтовки оставалась точка.
        /// Экранное «вправо» у этой камеры — мировой −Z, поэтому для позы
        /// «стволом вправо», как на web-артах, модель разворачивается на 180°.
        /// </summary>
        private void FrameAndRender()
        {
            _pivot.localRotation = Quaternion.identity;
            if (_nativeVisual != null)
            {
                var attachments = _nativeVisual.GetComponent<RoaWeaponModificationVisual>();
                if (attachments == null) attachments = _nativeVisual.AddComponent<RoaWeaponModificationVisual>();
                attachments.Apply(string.IsNullOrEmpty(_loadingWeaponId) ? _loadedWeaponId : _loadingWeaponId, _mods);
            }
            _model.transform.localPosition = Vector3.zero;
            _model.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

            Bounds bounds = ComputeBounds(_model);
            if (bounds.size.sqrMagnitude < 0.000001f)
            {
                Debug.LogWarning("[ROA] У модели оружия нет рендереров — арт пуст.");
                return;
            }

            // Центрируем модель относительно корня сцены.
            _model.transform.localPosition = -(bounds.center - _sceneRoot.position);

            // orthographicSize — половина ВЫСОТЫ кадра; ширина = size × aspect.
            // Вписываем и длину ствола (ось Z в мире → горизонталь кадра),
            // и высоту оружия, с небольшим полем.
            float aspect = _texture.width / (float)_texture.height;
            float halfLength = Mathf.Max(bounds.extents.z, bounds.extents.x);
            float halfHeight = bounds.extents.y;
            _frameSize = LivePreview ? bounds.extents.magnitude * 1.12f
                : Mathf.Max(0.03f, Mathf.Max(halfHeight * 1.25f, halfLength * 1.1f / aspect));
            _zoom = 1f;
            _yaw = LivePreview ? 20f : 0f;
            _pitch = LivePreview ? -10f : 0f;
            _pivot.localRotation = Quaternion.Euler(_pitch, _yaw, 0f);
            _camera.orthographicSize = _frameSize;
            RenderNow();
        }

        private static Bounds ComputeBounds(GameObject root)
        {
            var renderers = new List<Renderer>();
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
                if (renderer.enabled && !renderer.forceRenderingOff) renderers.Add(renderer);
            if (renderers.Count == 0) return new Bounds(root.transform.position, Vector3.zero);

            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Count; i++) bounds.Encapsulate(renderers[i].bounds);
            return bounds;
        }

        private void EnsureScene()
        {
            if (_sceneRoot != null) return;

            var root = new GameObject("WeaponArtScene");
            root.transform.SetParent(transform, false);
            root.transform.position = new Vector3(0f, SceneY - 30f * ++_sceneIndex, 0f);
            _sceneRoot = root.transform;
            _pivot = new GameObject("WeaponPreviewPivot").transform;
            _pivot.SetParent(_sceneRoot, false);

            var cameraObject = new GameObject("WeaponArtCamera");
            cameraObject.transform.SetParent(_sceneRoot, false);
            cameraObject.transform.localPosition = new Vector3(3f, 0f, 0f);
            cameraObject.transform.LookAt(_sceneRoot.position);
            cameraObject.layer = RoaCharacterPreview.PreviewLayer;

            _camera = cameraObject.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
            _camera.orthographic = true;
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 20f;
            _camera.cullingMask = 1 << RoaCharacterPreview.PreviewLayer;

            var lightObject = new GameObject("WeaponArtLight");
            lightObject.transform.SetParent(_sceneRoot, false);
            lightObject.transform.localPosition = new Vector3(2.2f, 2.6f, -1.4f);
            lightObject.transform.LookAt(_sceneRoot.position);
            lightObject.layer = RoaCharacterPreview.PreviewLayer;
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color(1f, 0.9f, 0.72f);
            light.intensity = 1.5f;
            light.shadows = LightShadows.None;
            light.cullingMask = 1 << RoaCharacterPreview.PreviewLayer;

            _texture = new RenderTexture(LivePreview ? 768 : Width,
                LivePreview ? 512 : Height, 24, RenderTextureFormat.ARGB32)
            {
                name = "RoaWeaponArt",
                useMipMap = false,
                autoGenerateMips = false
            };
            _texture.Create();
            _camera.targetTexture = _texture;
        }

        private static void SetLayerRecursively(GameObject root, int layer)
        {
            root.layer = layer;
            foreach (Transform child in root.transform) SetLayerRecursively(child.gameObject, layer);
        }

        private void OnDestroy()
        {
            if (_texture != null)
            {
                _texture.Release();
                Destroy(_texture);
            }
        }
    }
}
