using System;
using System.Collections.Generic;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Softens only the parts of location geometry covering the player or a
    /// visible selected target. Collision and gameplay LOS are untouched.
    /// The class name retains existing scene and probe bindings.
    /// </summary>
    public sealed partial class RoaRoofCutaway : MonoBehaviour
    {
        public const float CutawayOpacity = 0.24f;
        public const float CameraCutawayOpacity = 0.02f;
        public const float ReleaseDelay = 0.22f;

        private const float RefreshInterval = 0.12f;
        private const float PlayerEyeHeight = 1.12f;

        private static readonly int FallbackBaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int[] FallbackColorIds =
        {
            Shader.PropertyToID("_BaseColor"), Shader.PropertyToID("_Color"),
            Shader.PropertyToID("_Base_Color"), Shader.PropertyToID("baseColorFactor"),
            Shader.PropertyToID("_LairTint")
        };

        private sealed class MaterialState
        {
            public Material Material;
            // Some authored construction materials use the opaque Kromka Ground
            // shader. Its fragment output is alpha=1 regardless of _BaseColor.
            // The original owned copy stays on the renderer outside cutaway.
            public Material CutawayFallback;
            public Renderer SourceRenderer;
            public bool HasFallbackColor;
            public int FallbackColorId;
            public bool HasBaseColor;
            public Color BaseColor;
            public bool HasLegacyColor;
            public Color LegacyColor;
            public int RenderQueue;
            public bool TransparentKeyword;
            public bool SurfaceKeyword;
            public bool AlphaTestKeyword;
            public bool HasSurface;
            public float Surface;
            public bool HasBlend;
            public float Blend;
            public bool HasSrcBlend;
            public float SrcBlend;
            public bool HasDstBlend;
            public float DstBlend;
            public bool HasZWrite;
            public float ZWrite;
            public bool OriginallyTransparent;
        }

        private sealed class Roof
        {
            public string Id;
            public GameObject Root;
            public readonly List<MaterialState> Materials = new List<MaterialState>();
            public readonly List<Renderer> Renderers = new List<Renderer>();
            public readonly List<Material[]> OriginalMaterials = new List<Material[]>();
            public readonly List<Material[]> OpaqueMaterials = new List<Material[]>();
            public readonly List<Material[]> CutawayMaterials = new List<Material[]>();
            public readonly List<ShadowCastingMode> OriginalShadows = new List<ShadowCastingMode>();
            public readonly List<bool> OriginalReceiveShadows = new List<bool>();
            public bool MaterialsPrepared;
            public bool Faded;
            public float Opacity = 1f;
            public Renderer OrientedPart;
            public float ReleaseSince = -1f;
        }

        private readonly List<Roof> _roofs = new List<Roof>();
        private RoaFogOfWar _fog;
        private RoaCameraRig _cameraRig;
        private RoaPlayerController _player;
        private RoaCombat _combat;
        private RoaWetSurfaces _wetSurfaces;
        private float _elapsed;
        private int _lastFogVersion = -1;

        public int RoofCount { get { return _roofs.Count; } }
        public int FadedCount { get; private set; }

        public void Configure(RoaFogOfWar fog, RoaCameraRig cameraRig, RoaCombat combat = null, RoaWetSurfaces wetSurfaces = null)
        {
            _fog = fog;
            _cameraRig = cameraRig;
            _combat = combat;
            _wetSurfaces = wetSurfaces;
        }

        public void SetPlayer(RoaPlayerController player)
        {
            _player = player;
            _playerBody = player != null ? player.GetComponent<CharacterController>() : null;
            _elapsed = RefreshInterval;
        }

        public void Build(LocationDefinition location, RoaLocationLoader loader)
        {
#if UNITY_EDITOR
            using var roofPass = RoaTransitionPhaseTrace.BeginRoofBuild(this, location?.Id);
#endif
            Clear();
            if (location == null || loader == null || location.Objects == null) return;
            _localPlayerFocusOnly = location.Id == "coreLabCircuit";
            RegisterGroundSurfaces(location, loader);
            loader.CurrentGroundRenderer?.GetComponent<RoaSectorSurface>()?.PrepareParapetsForCutaway();

#if UNITY_EDITOR
            using (RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.AuthoredEnumeration))
#endif
            {
            for (int i = 0; i < location.Objects.Count; i++)
            {
#if UNITY_EDITOR
                RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.AuthoredRows);
#endif
                LocationObject entry = location.Objects[i];
                if (entry != null && (IsGroundArchetype(entry.Model) || IsGroundArchetype(entry.Prefab) || HasTag(entry,"keep-visible-surface"))) continue;
                bool cameraOnly=HasTag(entry,"camera-cutaway");
                bool oriented=HasTag(entry,"cutaway-oriented-bounds");
                bool authoredRoof=IsCutawayRoof(entry);
                if (!authoredRoof && !cameraOnly && !oriented) continue;

                GameObject root;
                if (!loader.TryGetObjectRoot(entry.Id, out root) || root == null) continue;

                var renderers = new List<Renderer>();
                root.GetComponentsInChildren(true, renderers);
#if UNITY_EDITOR
                RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.AuthoredRootsScanned);
                RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.AuthoredRendererVisits, renderers.Count);
#endif
                if (renderers.Count == 0) continue;
                if(cameraOnly && !authoredRoof)
                {
                    var expected=new HashSet<string>(StringComparer.Ordinal);
                    foreach(string tag in entry.Tags)
                        if(tag!=null && tag.StartsWith("camera-cutaway-renderer:",StringComparison.Ordinal))expected.Add(tag.Substring("camera-cutaway-renderer:".Length));
                    if(expected.Count==0)throw new InvalidOperationException("Camera cutaway requires explicit renderer names: "+entry.Id);
                    foreach(Renderer renderer in renderers)
                        if(IsCameraCutawayRenderer(entry,renderer))
                        {
                            expected.Remove(renderer.name);
                            AddRoof(entry.Id,root,new List<Renderer>{renderer},
                                oriented ? renderer : null);
                        }
                    if(expected.Count>0)throw new InvalidOperationException("Camera cutaway renderer missing: "+entry.Id+"/"+string.Join(",",expected));
                }
                else foreach (Renderer renderer in renderers)
                    if (IsEnvironmentCandidate(renderer, loader.CurrentGroundRenderer))
                        AddRoof(entry.Id,root,new List<Renderer>{renderer},oriented ? renderer : null);
            }
            }

            _elapsed = RefreshInterval;
            _lastFogVersion = -1;
            RegisterEnvironment(loader);
#if UNITY_EDITOR
            using (RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.BuildLog))
#endif
            Debug.Log("[ROA] Environment cutaway: " + _roofs.Count + " authored part(s)");
#if UNITY_EDITOR
            RoaTransitionPhaseTrace.CompleteRoofPass(this);
#endif
        }

        private void AddRoof(string id,GameObject root,List<Renderer> renderers,Renderer orientedPart=null)
        {
#if UNITY_EDITOR
            using var registration = RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.RoofRegistration);
#endif
            var roof = new Roof { Id = id, Root = root, OrientedPart=orientedPart };
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null) continue;
                roof.Renderers.Add(renderer);
                roof.OriginalMaterials.Add(renderer.sharedMaterials);
                roof.OriginalShadows.Add(renderer.shadowCastingMode);
                roof.OriginalReceiveShadows.Add(renderer.receiveShadows);
            }
            _roofs.Add(roof);
#if UNITY_EDITOR
            RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.RoofGroupsRegistered);
#endif
        }

        // Registration never clones materials. Prepare the whole enclosure only
        // when its first real opacity update needs a transparent pass.
        private void EnsureMaterials(Roof roof)
        {
            if (roof.MaterialsPrepared) return;
#if UNITY_EDITOR
            using var preparation = RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.MaterialPreparation);
#endif
            try
            {
                for (int r = 0; r < roof.Renderers.Count; r++)
                {
                    Material[] shared = roof.OriginalMaterials[r];
                    var owned = new Material[shared.Length];
                    var faded = new Material[shared.Length];
                    roof.OpaqueMaterials.Add(owned); roof.CutawayMaterials.Add(faded);
                    if (roof.Renderers[r] == null) continue;
#if UNITY_EDITOR
                    RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.MaterialSlots, shared.Length);
#endif
                    for (int m = 0; m < shared.Length; m++)
                    {
                        if (shared[m] == null) continue;
                        owned[m] = new Material(shared[m]) { name = shared[m].name + " (roof cutaway)" };
#if UNITY_EDITOR
                        RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.OpaqueMaterialsCreated);
#endif
                        RoaWetSurfaces.CopyDry(shared[m], owned[m]);
                        MaterialState state = Capture(owned[m]);
                        state.SourceRenderer = roof.Renderers[r];
                        faded[m] = MakeTransparentFallback(owned[m]);
                        state.CutawayFallback = faded[m];
                        roof.Materials.Add(state);
                        if (_wetSurfaces != null) _wetSurfaces.TrackLocalWorldCopy(roof.Renderers[r], owned[m]);
                        else RoaWetSurfaces.RegisterDryCopy(shared[m], owned[m]);
#if UNITY_EDITOR
                        RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.FallbackMaterialsCreated);
#endif
                    }
                }
                // Renderer references are assigned only by ApplyOpacity after
                // every slot succeeded; a failed creation leaves sources intact.
                roof.MaterialsPrepared = true;
            }
            catch
            {
                foreach (Material[] array in roof.OpaqueMaterials)
                    foreach (Material material in array) DestroyPreparedMaterial(material);
                foreach (Material[] array in roof.CutawayMaterials)
                    foreach (Material material in array) DestroyPreparedMaterial(material);
                roof.OpaqueMaterials.Clear(); roof.CutawayMaterials.Clear(); roof.Materials.Clear();
                throw;
            }
        }

        private static void DestroyPreparedMaterial(Material material)
        {
            if (material == null) return;
            if (Application.isPlaying) Destroy(material); else DestroyImmediate(material);
        }

        public void Clear()
        {
#if UNITY_EDITOR
            using var clearPhase = RoaTransitionPhaseTrace.MeasureRoof(this, RoaTransitionPhaseTrace.RoofMetric.Clear);
            RoaTransitionPhaseTrace.CountRoof(this, RoaTransitionPhaseTrace.RoofCounter.RoofGroupsCleared, _roofs.Count);
#endif
            for (int i = 0; i < _roofs.Count; i++)
            {
                Roof roof = _roofs[i];
                ApplyOpacity(roof, 1f);
                // A rebuild can reuse these renderers. Restore their asset
                // references before disposing the materials owned by this system.
                for (int r = 0; roof.MaterialsPrepared && r < roof.Renderers.Count; r++)
                {
                    Renderer renderer = roof.Renderers[r];
                    if (renderer == null) continue;
                    renderer.sharedMaterials = roof.OriginalMaterials[r];
                    renderer.shadowCastingMode = roof.OriginalShadows[r];
                    renderer.receiveShadows = roof.OriginalReceiveShadows[r];
                }
                for (int m = 0; m < roof.Materials.Count; m++)
                {
                    Material material = roof.Materials[m].Material;
                    if (material != null)
                    {
                        if (Application.isPlaying) Destroy(material);
                        else DestroyImmediate(material);
                    }
                    Material fallback = roof.Materials[m].CutawayFallback;
                    if (fallback != null)
                    {
                        if (Application.isPlaying) Destroy(fallback);
                        else DestroyImmediate(fallback);
                    }
                }
            }
            _roofs.Clear();
            ClearVisibleArea();
            FadedCount = 0;
            _lastFogVersion = -1;
            _elapsed = 0f;
        }

        private void OnDisable()
        {
            for (int i = 0; i < _roofs.Count; i++) ApplyOpacity(_roofs[i], 1f);
            foreach (Roof roof in _roofs) { roof.Opacity = 1f; roof.Faded = false; roof.ReleaseSince = -1f; }
            FadedCount = 0;
        }

        private void OnDestroy()
        {
            Clear();
        }

        private void LateUpdate()
        {
#if UNITY_EDITOR
            using var roofPass = RoaTransitionPhaseTrace.BeginRoofUpdate(this);
#endif
            UpdateVisibleArea(Time.unscaledDeltaTime, Time.unscaledTime);
#if UNITY_EDITOR
            RoaTransitionPhaseTrace.CompleteRoofPass(this);
#endif
        }

        private static bool StableCutaway(Roof roof, bool raw, float now)
        {
            if (raw)
            {
                roof.ReleaseSince = -1f;
                return true;
            }
            if (!roof.Faded)
            {
                roof.ReleaseSince = -1f;
                return false;
            }
            if (roof.ReleaseSince < 0f)
            {
                roof.ReleaseSince = now;
                return true;
            }
            if (now - roof.ReleaseSince < ReleaseDelay) return true;
            roof.ReleaseSince = -1f;
            return false;
        }

        /// <summary>Pure cutaway test exposed for the editor parity probe.</summary>
        public static bool ShouldCutaway(Bounds roof, Vector3 playerPoint, Vector3 cameraPoint,
                                         Func<Vector3, bool> gameplayVisible)
        {
            return CameraOccludesPlayer(roof, playerPoint, cameraPoint);
        }

        public static bool OccludesPlayer(Bounds roof, Vector3 playerPoint, Vector3 cameraPoint)
        {
            Vector3 direction = playerPoint - cameraPoint;
            float length = direction.magnitude;
            if (length <= 0.001f) return false;
            var ray = new Ray(cameraPoint, direction / length);
            float distance;
            return roof.IntersectRay(ray, out distance) && distance > 0.02f && distance < length - 0.08f;
        }

        public static bool CameraOccludesPlayer(Bounds bounds,Vector3 eye,Vector3 cameraPoint)
        {
            var planes = new Plane[5];
            Vector3 feet = eye - Vector3.up * PlayerEyeHeight;
            return FillBodyVolume(planes, feet, cameraPoint, 1.7f)
                && CoversBody(bounds, planes, feet);
        }

        public static bool IsCameraCutawayRenderer(LocationObject entry,Renderer renderer)
        {
            return renderer!=null && HasTag(entry,"camera-cutaway")
                && entry.Tags.Contains("camera-cutaway-renderer:"+renderer.name);
        }
        private static bool HasTag(LocationObject entry,string tag)
        {
            return entry?.Tags!=null && entry.Tags.Contains(tag);
        }

        public static bool AnyFootprintSampleVisible(Bounds roof, Func<Vector3, bool> gameplayVisible)
        {
            if (gameplayVisible == null) return false;
            Vector3 min = roof.min;
            Vector3 max = roof.max;
            float cx = roof.center.x;
            float cz = roof.center.z;
            var samples = new[]
            {
                new Vector3(cx, 0.1f, cz),
                new Vector3(min.x, 0.1f, min.z), new Vector3(min.x, 0.1f, max.z),
                new Vector3(max.x, 0.1f, min.z), new Vector3(max.x, 0.1f, max.z),
                new Vector3(cx, 0.1f, min.z), new Vector3(cx, 0.1f, max.z),
                new Vector3(min.x, 0.1f, cz), new Vector3(max.x, 0.1f, cz)
            };
            for (int i = 0; i < samples.Length; i++)
                if (gameplayVisible(samples[i])) return true;
            return false;
        }

        public static bool ProjectionCoversVisibleGround(Bounds roof, Vector3 cameraPoint,
                                                         Func<Vector3, bool> gameplayVisible)
        {
            if (gameplayVisible == null) return false;
            Vector3 min = roof.min;
            Vector3 max = roof.max;
            Vector3 center = roof.center;
            var points = new[]
            {
                center,
                new Vector3(min.x, center.y, min.z), new Vector3(min.x, center.y, max.z),
                new Vector3(max.x, center.y, min.z), new Vector3(max.x, center.y, max.z),
                new Vector3(center.x, max.y, center.z),
                new Vector3(min.x, max.y, center.z), new Vector3(max.x, max.y, center.z),
                new Vector3(center.x, max.y, min.z), new Vector3(center.x, max.y, max.z)
            };

            for (int i = 0; i < points.Length; i++)
            {
                Vector3 direction = points[i] - cameraPoint;
                if (Mathf.Abs(direction.y) < 0.0001f) continue;
                float t = (0.1f - cameraPoint.y) / direction.y;
                if (t <= 0f) continue;
                Vector3 ground = cameraPoint + direction * t;
                ground.y = 0.1f;
                if (gameplayVisible(ground)) return true;
            }
            return false;
        }

        private static bool IsCutawayRoof(LocationObject entry)
        {
            if (entry == null) return false;
            if (entry.Tags != null)
            {
                for (int i = 0; i < entry.Tags.Count; i++)
                {
                    string tag = (entry.Tags[i] ?? string.Empty).Trim().ToLowerInvariant();
                    if (tag == "trader-cutaway" || tag == "roof-cutaway") return true;
                }
            }
            return entry.Occlusion != null && (bool?)entry.Occlusion["cutaway"] == true;
        }

        private static MaterialState Capture(Material material)
        {
            var state = new MaterialState
            {
                Material = material,
                HasBaseColor = material.HasProperty("_BaseColor"),
                HasLegacyColor = material.HasProperty("_Color"),
                RenderQueue = material.renderQueue,
                TransparentKeyword = material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"),
                SurfaceKeyword = material.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON"),
                AlphaTestKeyword = material.IsKeywordEnabled("_ALPHATEST_ON"),
                HasSurface = material.HasProperty("_Surface"),
                HasBlend = material.HasProperty("_Blend"),
                HasSrcBlend = material.HasProperty("_SrcBlend"),
                HasDstBlend = material.HasProperty("_DstBlend"),
                HasZWrite = material.HasProperty("_ZWrite")
            };
            state.HasFallbackColor = TryGetFallbackColorId(material, out state.FallbackColorId);
            if (state.HasBaseColor) state.BaseColor = material.GetColor("_BaseColor");
            if (state.HasLegacyColor) state.LegacyColor = material.GetColor("_Color");
            if (state.HasSurface) state.Surface = material.GetFloat("_Surface");
            if (state.HasBlend) state.Blend = material.GetFloat("_Blend");
            if (state.HasSrcBlend) state.SrcBlend = material.GetFloat("_SrcBlend");
            if (state.HasDstBlend) state.DstBlend = material.GetFloat("_DstBlend");
            if (state.HasZWrite) state.ZWrite = material.GetFloat("_ZWrite");
            state.OriginallyTransparent = state.TransparentKeyword || state.Surface > 0.5f
                || material.GetTag("RenderType", false, "") == "Transparent";
            return state;
        }

        private static Material MakeTransparentFallback(Material source)
        {
            Shader shader = Resources.Load<Shader>("RealmOfAshes/EnvironmentCutaway");
            if (shader == null) throw new InvalidOperationException("Environment cutaway shader is missing");
            var result = new Material(shader);
            result.name=source.name+" (transparent roof fallback)";
            Color color = TryGetFallbackColorId(source, out int colorId) ? source.GetColor(colorId) : Color.white;
            result.SetColor("_BaseColor", color);
            if (TryGetCutawayAlbedo(source, out int property, out Texture texture))
            {
                result.SetTexture("_BaseMap", texture);
                result.SetTextureScale("_BaseMap", source.GetTextureScale(property));
                result.SetTextureOffset("_BaseMap", source.GetTextureOffset(property));
            }
            MaterialState state = Capture(source);
            bool cutout = UsesCutawayAlphaClip(source);
            result.SetFloat("_TextureAlphaMode", cutout ? 1f : state.OriginallyTransparent ? 2f : 0f);
            result.SetFloat("_Cutoff", CutawayAlphaCutoff(source));
            result.SetFloat("_Cull", source.HasProperty("_Cull") ? source.GetFloat("_Cull") : 2f);
            return result;
        }

        private static bool TryGetFallbackColorId(Material material, out int id)
        {
            for (int i = 0; i < FallbackColorIds.Length; i++)
                if (material.HasProperty(FallbackColorIds[i]))
                {
                    id = FallbackColorIds[i];
                    return true;
                }
            id = 0;
            return false;
        }

        private void RefreshFallbackColors(Roof roof)
        {
            for (int i = 0; i < roof.Materials.Count; i++)
            {
                MaterialState state = roof.Materials[i];
                // The explicit local-world owner can re-register this opaque copy
                // after RestoreAll, or when rain begins after the first fade.
                if (_wetSurfaces != null) _wetSurfaces.TrackLocalWorldCopy(state.SourceRenderer, state.Material);
                if (state.Material == null || state.CutawayFallback == null || !state.HasFallbackColor) continue;
                Color live = state.Material.GetColor(state.FallbackColorId);
                Color fallback = state.CutawayFallback.GetColor(FallbackBaseColorId);
                if (live.r == fallback.r && live.g == fallback.g && live.b == fallback.b) continue;
                // Wetness owns RGB on the opaque copy; cutaway alone owns alpha.
                fallback.r = live.r;
                fallback.g = live.g;
                fallback.b = live.b;
                state.CutawayFallback.SetColor(FallbackBaseColorId, fallback);
            }
        }

        private static void ApplyOpacity(Roof roof, float opacity)
        {
            if (!roof.MaterialsPrepared && roof.Materials.Count == 0) return;
            bool transparent = opacity < 0.999f;
            for (int i = 0; i < roof.Materials.Count; i++)
            {
                MaterialState state = roof.Materials[i];
                Material material = transparent && state.CutawayFallback != null
                    ? state.CutawayFallback : state.Material;
                if (material == null) continue;

                // РљСЂС‹С€Р° РјРµРЅСЏРµС‚ С‚РѕР»СЊРєРѕ РїСЂРѕР·СЂР°С‡РЅРѕСЃС‚СЊ: С†РІРµС‚ РґРµСЂР¶РёС‚ РІР»Р°Р¶РЅРѕСЃС‚СЊ (RoaWetSurfaces).
                if (material.HasProperty("_BaseColor"))
                {
                    Color color = material.GetColor("_BaseColor");
                    float authoredAlpha = state.HasBaseColor ? state.BaseColor.a
                        : state.HasLegacyColor ? state.LegacyColor.a : 1f;
                    color.a = transparent ? (state.OriginallyTransparent ? Mathf.Min(authoredAlpha, opacity) : opacity) : authoredAlpha;
                    material.SetColor("_BaseColor", color);
                }
                if (material.HasProperty("_Color"))
                {
                    Color color = material.GetColor("_Color");
                    float authoredAlpha = state.HasLegacyColor ? state.LegacyColor.a
                        : state.HasBaseColor ? state.BaseColor.a : 1f;
                    color.a = transparent ? (state.OriginallyTransparent ? Mathf.Min(authoredAlpha, opacity) : opacity) : authoredAlpha;
                    material.SetColor("_Color", color);
                }

                if (transparent)
                {
                    if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
                    if (material.HasProperty("_Blend")) material.SetFloat("_Blend", 0f);
                    if (material.HasProperty("_SrcBlend")) material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                    if (material.HasProperty("_DstBlend")) material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                    if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
                    material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                    material.DisableKeyword("_ALPHATEST_ON");
                    material.SetOverrideTag("RenderType", "Transparent");
                    material.renderQueue = (int)RenderQueue.Transparent;
                }
                else
                {
                    if (state.HasSurface) material.SetFloat("_Surface", state.Surface);
                    if (state.HasBlend) material.SetFloat("_Blend", state.Blend);
                    if (state.HasSrcBlend) material.SetFloat("_SrcBlend", state.SrcBlend);
                    if (state.HasDstBlend) material.SetFloat("_DstBlend", state.DstBlend);
                    if (state.HasZWrite) material.SetFloat("_ZWrite", state.ZWrite);
                    if (state.TransparentKeyword) material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    else material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    if (state.AlphaTestKeyword) material.EnableKeyword("_ALPHATEST_ON");
                    else material.DisableKeyword("_ALPHATEST_ON");
                    if (state.SurfaceKeyword) material.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                    else material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                    material.SetOverrideTag("RenderType", state.Surface > 0.5f ? "Transparent" : string.Empty);
                    material.renderQueue = state.RenderQueue;
                }
            }
            for (int i = 0; i < roof.Renderers.Count; i++)
                if (roof.Renderers[i] != null)
                {
                    roof.Renderers[i].sharedMaterials = transparent
                        ? roof.CutawayMaterials[i] : roof.OpaqueMaterials[i];
                    roof.Renderers[i].shadowCastingMode=transparent?ShadowCastingMode.Off:roof.OriginalShadows[i];
                    roof.Renderers[i].receiveShadows=transparent?false:roof.OriginalReceiveShadows[i];
                }
        }
    }
}
