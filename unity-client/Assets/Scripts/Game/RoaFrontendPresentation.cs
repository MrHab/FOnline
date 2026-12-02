using System;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.Game
{
    /// <summary>Local presentation only: selecting a portrait never admits a player.</summary>
    public sealed class RoaFrontendPresentation : MonoBehaviour
    {
        public RoaGameBootstrap Bootstrap;
        public RenderTexture Texture => _stage != null ? _stage.StageCamera.targetTexture : null;
        public Camera Camera => _stage != null ? _stage.StageCamera : null;
        public Transform PanelAnchor => _stage != null ? _stage.AccountPanelAnchor : null;
        public bool Ready => Camera != null && PanelAnchor != null;
        public bool CinematicLogin => _stage != null && _stage.CinematicLogin;
        public int AccountLayer => _stage != null ? _stage.AccountLayer : RoaFrontendStage.PresentationLayer;
        public void PlaceAccountPanel(RectTransform panel, float pixelsPerCssPixel) => _stage.PlaceAccountPanel(panel, pixelsPerCssPixel);
        public string PreviewCharacterId { get; private set; } = string.Empty;
        public RoaCharacterView PreviewView => _view;
        public bool LoadingPreview { get; private set; }
        private RoaFrontendStage _stage;
        private string _wantedScene = string.Empty, _loadedScene = string.Empty;
        private bool _visible, _loadingScene;
        private float _retrySceneAt;
        private CharacterSummary _character;
        private string _modelFingerprint = string.Empty;
        private int _modelVersion;
        private GameObject _model;
        private RoaCharacterView _view;

        public void Show(string step, CharacterSummary character)
        {
            _visible = true;
            bool select = step == "select" || step == "creator"
                || (step == "connecting" && _wantedScene == RoaFrontendStage.SelectionScenePath);
            string path = select ? RoaFrontendStage.SelectionScenePath : RoaFrontendStage.LoginScenePath;
            _character = step == "creator" || !select ? null : character;
            if (_wantedScene != path) { _wantedScene = path; _retrySceneAt = 0; ClearModel(); }
            if (!_loadingScene && _loadedScene != _wantedScene && Time.unscaledTime >= _retrySceneAt) _ = LoadScene();
            UpdateCharacter();
        }

        public void Hide()
        {
            if (!_visible && string.IsNullOrEmpty(_loadedScene)) return;
            _visible = false; _character = null; _wantedScene = string.Empty; ClearModel();
            if (_stage != null) _stage.Bind(null, false);
            if (!string.IsNullOrEmpty(_loadedScene))
            {
                string old = _loadedScene; _loadedScene = string.Empty; _stage = null;
                _ = UnloadScene(old);
            }
        }

        private async Task LoadScene()
        {
            _loadingScene = true;
            try
            {
                while (this != null && _visible && _wantedScene != _loadedScene)
                {
                    string path = _wantedScene;
                    var operation = SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive);
                    if (operation == null) throw new InvalidOperationException("Missing frontend scene: " + path);
                    while (!operation.isDone) await Task.Yield();
                    if (this == null || !_visible || path != _wantedScene)
                    { await UnloadScene(path); continue; }
                    var scene = SceneManager.GetSceneByPath(path);
                    RoaFrontendStage next = null;
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        next = root.GetComponentInChildren<RoaFrontendStage>(true);
                        if (next != null) break;
                    }
                    if (next == null) { await UnloadScene(path); throw new InvalidOperationException("Frontend stage missing"); }
                    string old = _loadedScene; ClearModel();
                    if (_stage != null) _stage.Bind(null, false);
                    _stage = next; _loadedScene = path; _stage.Bind(null);
                    if (!string.IsNullOrEmpty(old)) await UnloadScene(old);
                    UpdateCharacter();
                }
            }
            catch (Exception error)
            {
                _retrySceneAt = Time.unscaledTime + 15f;
                if (this != null) Debug.LogWarning("[ROA] Account scene unavailable: " + error.Message);
            }
            finally { if (this != null) _loadingScene = false; }
        }

        private static async Task UnloadScene(string path)
        {
            var scene = SceneManager.GetSceneByPath(path);
            if (!scene.IsValid() || !scene.isLoaded) return;
            var operation = SceneManager.UnloadSceneAsync(scene);
            if (operation != null) while (!operation.isDone) await Task.Yield();
        }

        private void UpdateCharacter()
        {
            if (_stage == null || !_stage.CharacterSelection || _character == null)
            { if (_model != null || LoadingPreview || !string.IsNullOrEmpty(_modelFingerprint)) ClearModel(); return; }
            string fingerprint = _character.CharacterId + ":" + _character.Appearance?.ToString(Formatting.None)
                + ":" + _character.Equipment?.ToString(Formatting.None);
            if (_modelFingerprint == fingerprint) return;
            ClearModel(); _modelFingerprint = fingerprint;
            int version = _modelVersion; LoadingPreview = true;
            _ = LoadCharacter(_character, version);
        }

        private async Task LoadCharacter(CharacterSummary character, int version)
        {
            // Keep the rig active while importing so animation and native skin
            // bind correctly. Layer zero is invisible to the stage camera; only
            // the finished model moves to its isolated presentation layer.
            var candidate = new GameObject("Account character " + character.CharacterId);
            candidate.transform.SetParent(transform, false);
            try
            {
                var view = candidate.AddComponent<RoaCharacterView>();
                string origin = (Bootstrap?.AuthServerUrl ?? string.Empty).TrimEnd('/');
                await view.Load(origin, character.Appearance ?? new JObject());
                if (this == null || version != _modelVersion || !_visible || _stage == null) return;
                if (!view.Ready) throw new InvalidOperationException("Character body could not be loaded");
                var equipment = character.Equipment ?? new JObject { ["weapon"] = "fists" };
                await Task.WhenAll(view.EquipItems(origin, equipment), view.EquipWeapon(origin, RoaItemData.VisualId(equipment.Value<string>("weapon")) ?? "fists"));
                if (this == null || version != _modelVersion || !_visible || _stage == null) return;
                candidate.transform.SetParent(_stage.CharacterAnchor, false);
                foreach (var part in candidate.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = RoaFrontendStage.PresentationLayer;
                _model = candidate; _view = view; candidate = null;
                _model.SetActive(true); PreviewCharacterId = character.CharacterId;
                // Loading while inactive keeps unfinished meshes hidden, but
                // Animation.Play called during that load cannot start a clip.
                var idle = _model.GetComponentInChildren<Animation>();
                if (idle != null && idle["idle"] != null) { idle.Play("idle"); idle.Sample(); }
            }
            catch (Exception error)
            {
                if (this != null && version == _modelVersion) Debug.LogWarning("[ROA] Account portrait unavailable: " + error.Message);
            }
            finally
            {
                if (candidate != null) Destroy(candidate);
                if (this != null && version == _modelVersion) LoadingPreview = false;
            }
        }

        private void ClearModel()
        {
            _modelVersion++; _modelFingerprint = string.Empty; PreviewCharacterId = string.Empty;
            LoadingPreview = false; _view = null;
            if (_model != null) { _model.SetActive(false); Destroy(_model); _model = null; }
        }

        private void Update()
        {
            if (_visible && _view != null && _view.Ready && _model != null)
                _view.UpdateLocomotion(Vector3.zero, _stage.CharacterAnchor.eulerAngles.y, false, false);
        }

        private void OnDestroy() { Hide(); _modelVersion++; }
    }
}
