using Newtonsoft.Json.Linq;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Visual local-world ground built from the server-authoritative tile snapshot.
    /// The browser deliberately hides its technical 38x38 planes and paints one
    /// continuous wasteland backplate with soft road, scorch and water patches.
    /// Unity follows the same composition, baked into one runtime texture so the
    /// result stays cheap on desktop and mobile and never exposes a square grid.
    /// </summary>
    public sealed class RoaLocalTerrain : MonoBehaviour
    {
        private const int Grass = 0;
        private const int Tree = 1;
        private const int Water = 3;
        private const int Dark = 4;
        private const int Path = 5;
        private const int Ore = 6;
        private const int Wood = 7;
        private const int Oil = 9;

        private LocationDefinition _location;
        private Mesh _mesh;
        private Material _material;
        private readonly System.Collections.Generic.List<Object> _earthworkRuntimeAssets = new System.Collections.Generic.List<Object>();
        private Texture2D _albedo;
        private Texture2D _microDetail;
        private Texture2D _surfaceMask;
        private bool _borrowedSurfaceMask;
        private Texture2D _riverBankMask;
        private Color32[] _riverBankPixels;
        // Маска поверхности на время покраски: R — тропа, G — гарь, B — вода (шейдер земли).
        private Color32[] _maskPixels;
        private static readonly int SurfaceMaskId = Shader.PropertyToID("_SurfaceMask");
        private static readonly int MacroMeanId = Shader.PropertyToID("_MacroMean");
        private static readonly int RiverBankMaskId = Shader.PropertyToID("_RiverBankMask");
        private int _textureSize;
        private float _visualWidth;
        private float _visualDepth;
        private bool _authoredSurface;
        private bool _usesPreparedSurface;
#if UNITY_EDITOR
        private bool? _editorSurfaceMobile;
#endif
        private bool SurfaceMobile
        {
            get
            {
#if UNITY_EDITOR
                return _editorSurfaceMobile??Application.isMobilePlatform;
#else
                return Application.isMobilePlatform;
#endif
            }
        }
        public bool UsesPreparedSurface => _usesPreparedSurface;
        public bool UsesPreparedUvMirror { get; private set; }
#if UNITY_EDITOR
        public int LegacyUvMirrorScanCount { get; private set; }
#endif
        private bool _mirrorAlbedoX;
        private bool _mirrorAlbedoZ;
        private int _mapSignature = int.MinValue;
        private GameObject _movementRoot;
        private RoaGroundDressing _groundDressing;

        public Renderer GroundRenderer { get; private set; }
        public int AuthoritativeMapWidth { get; private set; }
        public int AuthoritativeMapDepth { get; private set; }
        public int SurfaceDetailClusterCount { get { return _groundDressing != null ? _groundDressing.SurfaceClusterCount : 0; } }
        public int DistantRidgeCount { get { return _groundDressing != null ? _groundDressing.RidgeCount : 0; } }
        public int DetailVertexCount { get { return _groundDressing != null ? _groundDressing.VertexCount : 0; } }
        public int MicroDetailTextureSize { get { return _microDetail != null ? _microDetail.width : 0; } }
        public int AlbedoTextureSize { get { return _albedo != null ? _albedo.width : 0; } }
        /// <summary>Земля нарисована шейдером Kromka Ground (бесшовные наборы по пресету грунта).</summary>
        public bool UsesGroundTextures { get { return _material != null && _material.HasProperty(SurfaceMaskId); } }
        public Texture2D SurfaceMaskTexture { get { return _surfaceMask; } }

        /// <summary>
        /// Маска поверхности в точке мира — то, что читает шейдер земли: R — тропа, G — гарь,
        /// B — вода. Вне площадки и без маски — пусто.
        /// </summary>
        public Color SurfaceAt(Vector3 world)
        {
            if (_surfaceMask == null || !_surfaceMask.isReadable || _visualWidth <= 0f || _visualDepth <= 0f) return Color.clear;
            float u = world.x / _visualWidth + 0.5f;
            float v = world.z / _visualDepth + 0.5f;
            if (u < 0f || u > 1f || v < 0f || v > 1f) return Color.clear;
            // Маска авторской земли отражена вслед за развёрткой куба (MirrorPixels).
            if (_mirrorAlbedoX) u = 1f - u;
            if (_mirrorAlbedoZ) v = 1f - v;
            return _surfaceMask.GetPixelBilinear(u, v);
        }
        /// <summary>Same map coordinates used by the rendered ground, including authored mirrors.</summary>
        public Vector2 SurfaceUv(Vector3 world)
        {
            float u = world.x / _visualWidth + .5f, v = world.z / _visualDepth + .5f;
            return new Vector2(_mirrorAlbedoX ? 1f-u : u, _mirrorAlbedoZ ? 1f-v : v);
        }
        public int PathConnectionCount { get; private set; }
        public bool UsesAuthoredEnvironment { get { return _groundDressing != null && _groundDressing.UsesAuthoredPrefabs; } }
        public int AuthoredEnvironmentPrefabCount { get { return _groundDressing != null ? _groundDressing.AuthoredPrefabCount : 0; } }
        public int GroundAccentCount { get { return _groundDressing != null ? _groundDressing.GroundAccentCount : 0; } }

        public void Initialize(LocationDefinition location, JArray stateMap)
        {
            _location = location;
            name = "Ground";

            float worldWidth = location != null ? location.WorldWidth : 76f;
            float worldDepth = location != null ? location.WorldDepth : 76f;
            bool settlement = IsSettlement;
            float edgeBorder = settlement ? 40f : 32f;
            _visualWidth = worldWidth + edgeBorder * 2f;
            _visualDepth = worldDepth + edgeBorder * 2f;
            _textureSize = AlbedoResolution(SurfaceMobile);

            _mesh = BuildReliefMesh(_visualWidth, _visualDepth, settlement ? 48 : 12,
                location != null ? location.Seed : 1L, settlement);
            var filter = gameObject.AddComponent<MeshFilter>();
            filter.sharedMesh = _mesh;
            var renderer = gameObject.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            GroundRenderer = renderer;

            // The web relief is visual only. A flat authoritative walk surface keeps
            // movement/raycasting identical to the Node server's XZ simulation.
            var collider = gameObject.AddComponent<BoxCollider>();
            collider.center = new Vector3(0f, -0.12f, 0f);
            collider.size = new Vector3(worldWidth, 0.24f, worldDepth);
            BuildPlayableBoundary(location);
            _groundDressing = gameObject.GetComponent<RoaGroundDressing>();
            if (_groundDressing == null) _groundDressing = gameObject.AddComponent<RoaGroundDressing>();

            _material = RoaGroundTextures.CreateMaterial(location?.Ground?.Preset,
                "RuntimeLocalGround:" + (location?.Id ?? "unknown"), SurfaceMobile);
            if (_material != null) renderer.sharedMaterial = _material;
            Shader shader = _material != null ? null : (Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            if (shader != null)
            {
                _material = new Material(shader) { name = "RuntimeLocalGround:" + (location?.Id ?? "unknown") };
                SetMaterialColor(_material, Color.white);
                if (_material.HasProperty("_Smoothness")) _material.SetFloat("_Smoothness", 0.015f);
                if (_material.HasProperty("_Glossiness")) _material.SetFloat("_Glossiness", 0.015f);
                renderer.sharedMaterial = _material;
            }
            ApplyMicroDetail(_material, location != null ? location.Seed : 1L);

            ApplyMap(stateMap, true);
        }

        /// <summary>
        /// Красит землю авторской сцены вместо того, чтобы строить свою.
        ///
        /// У авторских локаций земля — это куб размером с карту с плоским цветом
        /// региона и без единой текстуры, а весь этот генератор до сих пор
        /// вызывался только там, где авторской сцены нет, то есть нигде. Здесь
        /// берётся ровно покраска: запечённое по авторитетной карте альбедо с
        /// тропами, водой и рудой плюс микродеталь. Геометрия, коллизии и
        /// обстановка остаются авторскими — их сцена уже несёт сама. Для
        /// Дамбового проезда перед покраской проецируется рельеф глобальной
        /// карты вместе с поверхностью для ходьбы.
        ///
        /// Границы текстуры совпадают с картой без запаса по краям: развёртка
        /// верхней грани или её рельефной сетки идёт 0..1 ровно по площадке,
        /// тогда как собственный
        /// рельефный меш рисуется с полем вокруг.
        /// </summary>
        public void InitializeAuthoredSurface(LocationDefinition location, JArray stateMap, Renderer target)
            => InitializeAuthoredSurfaceCore(location,stateMap,target,true);
#if UNITY_EDITOR
        // Material-only editor refresh of an already surveyed, saved surface.
        // Running the infrastructure builders here would invalidate its geometry proof.
        public void RepaintAuthoredGround(LocationDefinition location, Renderer target)
            => InitializeAuthoredSurfaceCore(location,null,target,false);
        // Explicit same-producer resolution/material choice, scoped to this
        // editor-owned painter. It never changes a global platform preference.
        public void RepaintAuthoredGroundForBake(LocationDefinition location,Renderer target,bool mobile)
        {
            bool? prior=_editorSurfaceMobile;
            try { _editorSurfaceMobile=mobile;InitializeAuthoredSurfaceCore(location,null,target,false); }
            finally { _editorSurfaceMobile=prior; }
        }
#endif
        private void InitializeAuthoredSurfaceCore(LocationDefinition location,JArray stateMap,Renderer target,bool prepareGeometry)
        {
            if (target == null) return;
            _location = location;
            _authoredSurface = true;
            _visualWidth = location != null ? location.WorldWidth : 76f;
            _visualDepth = location != null ? location.WorldDepth : 76f;
            _textureSize = AlbedoResolution(SurfaceMobile);
            if(prepareGeometry)
            {
#if UNITY_EDITOR
                using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "LocalTerrain.Project"))
#endif
                if (RoaZoneReliefProjection.Supports(location?.Id))
                    RoaZoneReliefProjection.Project(target, _visualWidth, _visualDepth);
                else if(!RoaSectorSurface.Project(location?.Id,target))RoaRoomSurface.Project(location?.Id,target);
            }
            var preparedMirror=target.GetComponent<RoaPreparedGroundSurface>();
            UsesPreparedUvMirror=Application.isPlaying&&preparedMirror!=null
                &&preparedMirror.TrySelectUvMirror(location,SurfaceMobile,target,out _mirrorAlbedoX,out _mirrorAlbedoZ);
            if(!UsesPreparedUvMirror)
            {
#if UNITY_EDITOR
                LegacyUvMirrorScanCount++;
#endif
                GroundUvMirror(target,out _mirrorAlbedoX,out _mirrorAlbedoZ);
            }

            // The saved sector already contains the deterministic soil/route/bank
            // textures. Tile snapshots do not paint these sectors (see ApplyMap).
            // Keep offline authoring on the producer path; only the player reuses it.
            bool prepared = (Application.isPlaying || location?.Id == "personalBase")
                && TryUsePreparedSurface(location, target);

            // Материал — копия авторского: сохраняются шейдер и его настройки, а
            // цвет уходит в белый, иначе URP помножил бы запечённое альбедо на
            // заливку региона и погасил бы его.
            // Шейдер земли с бесшовными наборами, если он есть; иначе — копия авторского.
            if (!prepared) _material = RoaGroundTextures.CreateMaterial(location?.Ground?.Preset,
                "AuthoredLocalGround:" + (location?.Id ?? "unknown"), SurfaceMobile);
            if (_material == null)
            {
                Material source = target.sharedMaterial;
                Shader shader = source != null
                    ? source.shader
                    : (Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
                if (shader == null) return;
                _material = source != null ? new Material(source) : new Material(shader);
                _material.name = "AuthoredLocalGround:" + (location?.Id ?? "unknown");
            }
            SetMaterialColor(_material, Color.white);
            if (_material.HasProperty("_Smoothness")) _material.SetFloat("_Smoothness", 0.015f);
            if (_material.HasProperty("_Glossiness")) _material.SetFloat("_Glossiness", 0.015f);
            if (location?.Id == RoaCircuitStairwell.LocationId && _material.HasProperty("_ServicePath"))
            {
                var path = Resources.Load<Texture2D>("RealmOfAshes/CircuitServicePath");
                if (path != null)
                {
                    _material.SetTexture("_ServicePath", path);
                    _material.SetTexture("_ServicePathNormal", Resources.Load<Texture2D>("RealmOfAshes/CircuitServicePathNormal"));
                    _material.SetVector("_ServicePathRect", new Vector4(-68f, 64f, 1f / 8f, 1f / 16f));
                    _material.EnableKeyword("_KROMKA_SERVICE_PATH");
                }
            }
            target.sharedMaterial = _material;
            if (location?.Id == "personalBase" && target.transform.Find(YardBackdropName) is Transform backdrop
                && backdrop.TryGetComponent(out MeshRenderer continuation))
                continuation.sharedMaterial = _material;
            GroundRenderer = target;
            // A visual repaint must retain the saved native mesh and normals.
            // The bounded editor caller binds its persisted finish to covers.
            if(prepareGeometry)
#if UNITY_EDITOR
                using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "LocalTerrain.BindTerrainMaterial"))
#endif
                RoaSectorRailInfrastructure.BindTerrainMaterial(target.transform.root,_material,target);

            if (!prepared)
#if UNITY_EDITOR
                using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "LocalTerrain.ApplyMicroDetail"))
#endif
                ApplyMicroDetail(_material, location != null ? location.Seed : 1L);
            // The route painter reads the actual concrete top footprints. Keep
            // the existing producer before painting, including on a fresh bake.
            if(prepareGeometry)
#if UNITY_EDITOR
                using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "LocalTerrain.EnsureHydraulic"))
#endif
                RoaStvorHydraulicInfrastructure.Ensure(location,target);
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "LocalTerrain.ApplyMap"))
#endif
            ApplyMap(stateMap, true);
            if(!prepareGeometry)return;
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "LocalTerrain.RemainingBinds"))
            {
#endif
            BindExcavatedEarth(target);
            BindCityPaving(target);
            BindFacilityConcrete(target);
            RoaRoomEarthworkShape.Bind(location?.Id, target, _material, _earthworkRuntimeAssets);
            RoaRoomMasonryFooting.Bind(location?.Id, target, _earthworkRuntimeAssets);
            RoaOilExtraction.Ensure(location,target);
            RoaWaterCistern.Ensure(location,target);
            RoaDamSafetySource.ApplyPrepared(target.GetComponentInParent<RoaUnityLocationScene>()?.transform);
            RoaStvorConcreteFinish.Apply(target.GetComponentInParent<RoaUnityLocationScene>()?.transform);
#if UNITY_EDITOR
            }
#endif
        }

        private bool TryUsePreparedSurface(LocationDefinition location, Renderer target)
        {
            if (!TryPreparedSource(location,target,SurfaceMobile,out Material source,out int pathConnections)) return false;
            var albedo = source.GetTexture("_BaseMap") as Texture2D;
            var mask = source.GetTexture(SurfaceMaskId) as Texture2D;
            // The shared GPU mask stays borrowed; footprints receive their own
            // readable linear copy, released with this runtime painter.
            bool shelter = location.Id == "personalBase";
            _borrowedSurfaceMask = shelter && mask.isReadable;
            _surfaceMask = _borrowedSurfaceMask ? mask : ReadableMask(mask);
            if (_surfaceMask == null) return false;
            _material = new Material(source) { name = "PreparedLocalGround:" + location.Id };
            if (shelter)
            {
                // This painting is registered in world metres, including the
                // unplayable margin outside the yard. Imported cube UVs can be mirrored.
                AlignYardMaterial(_material, target.bounds, _mirrorAlbedoX, _mirrorAlbedoZ);
                _visualWidth = _visualDepth = YardPaintSpan;
                _mirrorAlbedoX = _mirrorAlbedoZ = false;
            }
            if (SurfaceMobile) _material.EnableKeyword(RoaGroundTextures.LiteKeyword);
            else _material.DisableKeyword(RoaGroundTextures.LiteKeyword);
            _albedo = albedo;
            _textureSize = albedo.width;
            _usesPreparedSurface = true;
            if(!shelter && location.Id!="settlement")
                pathConnections=(target.GetComponent<RoaSectorSurface>().Sector.roads??System.Array.Empty<RoaSectorSurface.Route>())
                    .Count(r=>!r.blocked&&r.type!="pipeline"&&r.type!="railway");
            PathConnectionCount = pathConnections;
            return true;
        }

        private const float YardPaintSpan = 76f;
        public const string YardBackdropName = "YardBackdrop";

        private static void AlignYardMaterial(Material material, Bounds bounds, bool mirrorX, bool mirrorZ)
        {
            Vector2 scale = new Vector2(bounds.size.x * (mirrorX ? -1f : 1f),
                bounds.size.z * (mirrorZ ? -1f : 1f)) / YardPaintSpan;
            Vector2 center = new Vector2(bounds.center.x, bounds.center.z) / YardPaintSpan + Vector2.one * .5f;
            material.SetTextureScale("_BaseMap", scale);
            material.SetTextureOffset("_BaseMap", center - scale * .5f);
        }

#if UNITY_EDITOR
        public static void AlignYardMaterialForBake(Renderer target)
        {
            GroundUvMirror(target, out bool mirrorX, out bool mirrorZ);
            AlignYardMaterial(target.sharedMaterial, target.bounds, mirrorX, mirrorZ);
        }
#endif

        public static bool CanUsePreparedSurface(LocationDefinition location, Renderer target)
            =>TryPreparedSource(location,target,Application.isMobilePlatform,out _,out _);

        private static bool TryPreparedSource(LocationDefinition location,Renderer target,bool mobile,out Material source,out int pathConnections)
        {
            source=null;pathConnections=0;
            if (location == null || target == null) return false;
            if (location.Id == "personalBase")
            {
                source = target.sharedMaterial;
                if (source == null || source.shader == null || source.shader.name != RoaGroundTextures.ShaderName
                    || (source.name != "AuthoredLocalGround:personalBase_ServiceYard"
                        && source.name != "PreparedLocalGround:personalBase")
                    || !(source.GetTexture("_BaseMap") is Texture2D) || !(source.GetTexture(SurfaceMaskId) is Texture2D))
                    return false;
                pathConnections = 3;
                return true;
            }
            var sector = target.GetComponent<RoaSectorSurface>();
            var profile = sector != null ? sector.Sector : null;
            if(profile==null||profile.legacyDam)return false;
            if(location.Id=="settlement")
            {
                if(profile.locationId!=location.Id||profile.width!=location.WorldWidth||profile.depth!=location.WorldDepth)return false;
                var binding=target.GetComponent<RoaPreparedGroundSurface>();
                return binding!=null&&binding.TrySelect(location,mobile,out source,out pathConnections);
            }
            source=target.sharedMaterial;
            if (source == null || source.shader == null
                || source.shader.name != RoaGroundTextures.ShaderName
                || !source.name.StartsWith("AuthoredLocalGround:" + location.Id + "_", System.StringComparison.Ordinal)) return false;
            var albedo = source.GetTexture("_BaseMap") as Texture2D;
            var mask = source.GetTexture(SurfaceMaskId) as Texture2D;
            if (albedo == null || mask == null || albedo.width < 512 || mask.width != albedo.width || mask.height != albedo.height) return false;
            return true;
        }

        private static Texture2D ReadableMask(Texture2D source)
        {
            var copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true)
                { name = "PreparedReadableMask:" + source.name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            if (source.isReadable) { copy.SetPixels32(source.GetPixels32()); copy.Apply(false, false); return copy; }
            RenderTexture previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            try { Graphics.Blit(source, target); RenderTexture.active = target; copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0); copy.Apply(false, false); return copy; }
            catch (System.Exception error) { DestroyRuntime(copy); Debug.LogWarning("[ROA] Prepared ground mask unavailable; repainting ground: " + error.Message); return null; }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); }
        }

        // Earthwork rims share the surrounding sector's PBR soil and map coordinates.
        // Only authored nest entrances are bound; native vertices, TRS and colliders stay intact.
        private void BindExcavatedEarth(Renderer ground)
        {
            RoaSectorSurface.Profile profile = RoaSectorSurface.Find(_location?.Id);
            if (profile == null || profile.legacyDam || _material == null) return;
            foreach (var marker in ground.transform.root.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true))
            {
                string id = marker.StableObjectId;
                if (id != "facility_radscorpionNest_physical_door" && id != "facility_radscorpionNest_nest"
                    && id != "facility_mutantCrater_physical_door" && id != "facility_geckoCanyon_physical_door") continue;
                foreach (var renderer in marker.GetComponentsInChildren<MeshRenderer>(true))
                {
                    bool lip = renderer.name == "ExcavatedEarthLip", floor = renderer.name == "NestDarkSoil";
                    if (!lip && !floor) continue;
                    MeshFilter filter = renderer.GetComponent<MeshFilter>();
                    Mesh native = filter != null ? filter.sharedMesh : null;
#if UNITY_EDITOR
                    if (native == null && filter != null)
                    {
                        var sourceFilter = UnityEditor.PrefabUtility.GetCorrespondingObjectFromSource(filter);
                        native = sourceFilter != null ? sourceFilter.sharedMesh : null;
                        if (native != null) filter.sharedMesh = native;
                    }
#endif
                    if (native == null || !native.isReadable || native.vertexCount != (lip ? 99 : 34))
                        throw new System.InvalidOperationException("Unexpected authored earthwork mesh " + id + "/" + renderer.name);
                    Vector3[] vertices = native.vertices;
                    Vector2[] mapped = new Vector2[vertices.Length], previous = native.uv;
                    bool changed = previous.Length != vertices.Length;
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        Vector3 point = renderer.transform.TransformPoint(vertices[i]);
                        mapped[i] = new Vector2(point.x / profile.width + .5f, point.z / profile.depth + .5f);
                        if (_mirrorAlbedoX) mapped[i].x = 1f - mapped[i].x;
                        if (_mirrorAlbedoZ) mapped[i].y = 1f - mapped[i].y;
                        if (!changed && (mapped[i] - previous[i]).sqrMagnitude > 1e-12f) changed = true;
                    }
                    // The baker replaces its previous asset bundle. Detach an already
                    // mapped mesh as well, so deleting the old bundle cannot remove it.
                    if (changed || native.name.StartsWith(renderer.name + "_SectorSoilMapped", System.StringComparison.Ordinal))
                    {
                        Mesh visible = Instantiate(native);
                        visible.name = renderer.name + "_SectorSoilMapped";
                        visible.uv = mapped;
                        filter.sharedMesh = visible;
                        _earthworkRuntimeAssets.Add(visible);
                    }
                    if (lip) renderer.sharedMaterial = _material;
                    else
                    {
                        Material subsoil = new Material(_material) { name = "AuthoredNestSubsoil:" + _location.Id };
                        SetMaterialColor(subsoil, new Color(.38f, .38f, .38f, 1f));
                        renderer.sharedMaterial = subsoil;
                        _earthworkRuntimeAssets.Add(subsoil);
                    }
                }
            }
        }

        private void BindFacilityConcrete(Renderer ground)
        {
            if (!RoaGroundTextures.Available) return;
            foreach (var marker in ground.transform.root.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true))
            {
                if (!marker.GameplayTags.Contains("facility-kit")) continue;
                foreach (var renderer in marker.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (renderer.name != "SM_Bld_Bunker_Wall_Concrete_x2_01"
                        && renderer.name != "SM_Bld_Bunker_Floor_Stone_x2_01") continue;
                    Material source = renderer.sharedMaterial;
                    if (source == null) throw new System.InvalidOperationException("Missing native facility material " + marker.StableObjectId);
                    Material concrete = RoaGroundTextures.CreateMaterial("wet_concrete",
                        "AuthoredFacilityConcrete:" + _location.Id + ":" + marker.StableObjectId, SurfaceMobile);
                    if (concrete == null) throw new System.InvalidOperationException("Missing facility concrete textures " + marker.StableObjectId);
                    // Preserve the native palette UVs and tint while adding grain in world metres.
                    Texture palette = source.HasProperty("_BaseMap") ? source.GetTexture("_BaseMap")
                        : source.HasProperty("_MainTex") ? source.GetTexture("_MainTex") : null;
                    if (palette != null) concrete.SetTexture("_BaseMap", palette);
                    concrete.SetFloat("_MacroStrength", palette != null ? 1f : 0f);
                    concrete.SetColor("_MacroMean", new Color(.45f, .45f, .45f, 1f));
                    concrete.SetFloat("_GroundTiling", 2.3f);
                    concrete.SetFloat("_GroundSaturation", .3f);
                    concrete.SetFloat("_NormalStrength", .55f);
                    concrete.SetFloat("_DrySmoothness", .12f);
                    concrete.SetColor("_BaseColor", source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor") : Color.white);
                    renderer.sharedMaterial = concrete;
                    _earthworkRuntimeAssets.Add(concrete);
                }
            }
        }

        private void BindCityPaving(Renderer ground)
        {
            RoaSectorSurface.Profile profile = RoaSectorSurface.Find(_location?.Id);
            if (profile == null || profile.locationId == profile.zoneId || !RoaGroundTextures.Available) return;
            // The rebuilt terrain already carries the current road network. The
            // older municipal slabs would paint a second, brighter road over it.
            bool terrainRoads = profile.roads != null && profile.roads.Any(r => !r.blocked && r.type != "pipeline" && r.type != "railway")
                && _material != null && _material.HasProperty(SurfaceMaskId);
            if (terrainRoads) RoaUrbanGroundPresentation.RetireLegacyStreetOverlays(ground.transform.root);
            Material roads = null, plots = null, bank = null;
            foreach (var marker in ground.transform.root.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>(true))
            {
                if (marker.ServerArchetypeId != "roadTile") continue;
                if (terrainRoads && marker.GameplayTags.Contains("city-street")) continue;
                Material paving;
                if (marker.StableObjectId == "bank_ground")
                    paving = bank ?? (bank = CityPavingMaterial("wet_concrete", "Bank", new Color(.85f, .84f, .8f)));
                else if (marker.StableObjectId.StartsWith("plot_", System.StringComparison.Ordinal))
                    paving = plots ?? (plots = CityPavingMaterial(_location.Ground?.Preset, "Plot", new Color(.86f, .83f, .77f)));
                else
                    paving = roads ?? (roads = CityPavingMaterial("tract_dust", "Road", new Color(.9f, .87f, .81f)));
                if (paving == null) throw new System.InvalidOperationException("City paving textures unavailable " + _location.Id);
                foreach (var renderer in marker.GetComponentsInChildren<MeshRenderer>(true)) renderer.sharedMaterial = paving;
            }
        }

        private Material CityPavingMaterial(string preset, string purpose, Color tint)
        {
            Material material = RoaGroundTextures.CreateMaterial(preset,
                "AuthoredCityPaving:" + _location.Id + ":" + purpose, SurfaceMobile);
            if (material == null) return null;
            if (purpose == "Road")
            {
                // Use the gravel set itself, rather than the dusty zone's base layer.
                foreach (string channel in new[] { "Albedo", "Normal", "Mask" })
                    material.SetTexture("_Ground" + channel, material.GetTexture("_Path" + channel));
                material.SetFloat("_GroundTiling", material.GetFloat("_PathTiling"));
                material.SetFloat("_GroundSaturation", material.GetFloat("_PathSaturation"));
                material.SetColor("_GroundTint", material.GetColor("_PathTint"));
            }
            material.SetFloat("_MacroStrength", 0f);
            material.SetFloat("_DrySmoothness", .12f);
            SetMaterialColor(material, tint);
            _earthworkRuntimeAssets.Add(material);
            return material;
        }

        public static int AlbedoResolution(bool mobile)
        {
            return mobile ? 512 : 1024;
        }

        /// <summary>Repaints the visual surface when the server publishes a new map.</summary>
        public bool ApplyMap(JArray stateMap, bool force = false)
        {
            int signature = MapSignature(stateMap);
            if (!force && signature == _mapSignature) return false;
            _mapSignature = signature;

            ReadMapSize(stateMap, out int mapWidth, out int mapDepth);
            AuthoritativeMapWidth = mapWidth;
            AuthoritativeMapDepth = mapDepth;
            if (_usesPreparedSurface) return true;
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.Prepare"))
            {
#endif
            PathConnectionCount = 0;
            if (!_authoredSurface) BuildTileMovementColliders(stateMap, mapWidth, mapDepth);
            if (_groundDressing != null)
                _groundDressing.Build(_location, stateMap, mapWidth, mapDepth, _visualWidth, _visualDepth);

#if UNITY_EDITOR
            }
#endif
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.EnsureAlbedo"))
            {
#endif
            if (_albedo == null || _albedo.width != _textureSize)
            {
                DestroyRuntime(_albedo);
                _albedo = new Texture2D(_textureSize, _textureSize, TextureFormat.RGBA32, true, false)
                {
                    name = "RuntimeLocalGroundAlbedo:" + (_location?.Id ?? "unknown"),
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    anisoLevel = SurfaceMobile ? 2 : 8
                };
            }

#if UNITY_EDITOR
            }
#endif
#if UNITY_EDITOR
            Color32[] pixels;
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.BuildBasePixels"))
                pixels = BuildBasePixels();
#else
            Color32[] pixels = BuildBasePixels();
#endif
            bool withMask = _material != null && _material.HasProperty(SurfaceMaskId);
            _maskPixels = withMask ? new Color32[pixels.Length] : null;
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.SettlementOrAuthoritativeLayers"))
            {
#endif
            if (IsSettlement) PaintSettlementLayers(pixels);
            else if(RoaSectorSurface.Find(_location?.Id)==null || RoaZoneReliefProjection.Supports(_location?.Id))
                PaintAuthoritativeTiles(pixels, stateMap, mapWidth, mapDepth);
#if UNITY_EDITOR
            }
#endif
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.AmbientAge"))
#endif
            PaintAmbientAge(pixels);
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.RoomGeologyAndRoutes"))
            {
#endif
            RoaRoomSurface.Profile roomSurface=RoaRoomSurface.Find(_location?.Id);
            if(roomSurface!=null)
            {
                PaintRoomGeology(pixels,roomSurface);
                PaintSectorRoutes(pixels,new RoaSectorSurface.Profile{roads=roomSurface.routes??System.Array.Empty<RoaSectorSurface.Route>()});
            }
#if UNITY_EDITOR
            }
#endif
#if UNITY_EDITOR
            RoaSectorSurface.Profile sector;
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.FindSectorProfile"))
                sector=RoaSectorSurface.Find(_location?.Id);
#else
            RoaSectorSurface.Profile sector=RoaSectorSurface.Find(_location?.Id);
#endif
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.SectorRoutes"))
#endif
            if(sector!=null)PaintSectorRoutes(pixels,sector);
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.BanksAndShoreSand"))
            {
#endif
            _riverBankPixels = RoaZoneReliefProjection.Supports(_location?.Id) || (sector!=null && sector.waterIndices.Length>0)
                ? new Color32[pixels.Length] : null;
            if (_riverBankPixels != null)
            {
                if(sector!=null && !sector.legacyDam)PaintSectorBanks(pixels,sector);
                else PaintRiverBanks(pixels);
                if (sector != null) RoaStvorShoreSand.Paint(sector, _riverBankPixels, _textureSize, _material);
            }
#if UNITY_EDITOR
            }
#endif
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.MirrorPixels"))
            {
#endif
            if (_mirrorAlbedoX || _mirrorAlbedoZ)
            {
                MirrorPixels(pixels, _textureSize, _mirrorAlbedoX, _mirrorAlbedoZ);
                if (_maskPixels != null) MirrorPixels(_maskPixels, _textureSize, _mirrorAlbedoX, _mirrorAlbedoZ);
                if (_riverBankPixels != null) MirrorPixels(_riverBankPixels, _textureSize, _mirrorAlbedoX, _mirrorAlbedoZ);
            }

#if UNITY_EDITOR
            }
#endif
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.UploadAlbedo"))
            {
#endif
            _albedo.SetPixels32(pixels);
            _albedo.Apply(true, false);
#if UNITY_EDITOR
            }
#endif
            if (_material != null)
            {
                if (_material.HasProperty("_BaseMap")) _material.SetTexture("_BaseMap", _albedo);
                if (_material.HasProperty("_MainTex")) _material.SetTexture("_MainTex", _albedo);
                if (_maskPixels != null)
                {
#if UNITY_EDITOR
                    using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.UploadSurfaceMask"))
#endif
                    UploadSurfaceMask();
                    _material.SetTexture(SurfaceMaskId, _surfaceMask);
#if UNITY_EDITOR
                    using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.MeanColor"))
#endif
                    _material.SetColor(MacroMeanId, MeanColor(pixels));
                }
#if UNITY_EDITOR
            using (RealmOfAshes.Game.RoaStartupCoroutineObserver.PhaseIfOwned(RealmOfAshes.Game.RoaGameBootstrap.Active?.Loader, "ApplyMap.UploadRiverBankMask"))
            {
#endif
                if (_riverBankPixels != null && _material.HasProperty(RiverBankMaskId))
                {
                    if (_riverBankMask == null || _riverBankMask.width != _textureSize)
                    {
                        DestroyRuntime(_riverBankMask);
                        _riverBankMask = new Texture2D(_textureSize, _textureSize,
                            TextureFormat.RGBA32, true, true)
                        {
                            name = "RuntimeRiverBankMask:" + _location.Id,
                            filterMode = FilterMode.Bilinear,
                            wrapMode = TextureWrapMode.Clamp
                        };
                    }
                    _riverBankMask.SetPixels32(_riverBankPixels);
                    _riverBankMask.Apply(true, false);
                    _material.SetTexture(RiverBankMaskId, _riverBankMask);
                }
#if UNITY_EDITOR
            }
#endif
            }
            _maskPixels = null;
            _riverBankPixels = null;
            return true;
        }

        private void PaintSectorBanks(Color32[] pixels,RoaSectorSurface.Profile sector)
        {
            const float band=6;
            var distances=new float[pixels.Length];var levels=new float[pixels.Length];
            for(int i=0;i<distances.Length;i++)distances[i]=band;
            foreach(RoaSectorSurface.Edge edge in sector.visibleShore??sector.waterEdges)
            {
                int left=Mathf.Max(0,Mathf.FloorToInt(((Mathf.Min(edge.a.x,edge.b.x)-band)/_visualWidth+.5f)*(_textureSize-1)));
                int right=Mathf.Min(_textureSize-1,Mathf.CeilToInt(((Mathf.Max(edge.a.x,edge.b.x)+band)/_visualWidth+.5f)*(_textureSize-1)));
                int bottom=Mathf.Max(0,Mathf.FloorToInt(((Mathf.Min(edge.a.z,edge.b.z)-band)/_visualDepth+.5f)*(_textureSize-1)));
                int top=Mathf.Min(_textureSize-1,Mathf.CeilToInt(((Mathf.Max(edge.a.z,edge.b.z)+band)/_visualDepth+.5f)*(_textureSize-1)));
                Vector2 a=new Vector2(edge.a.x,edge.a.z),delta=new Vector2(edge.b.x-edge.a.x,edge.b.z-edge.a.z);
                for(int row=bottom;row<=top;row++)for(int column=left;column<=right;column++)
                {
                    Vector2 point=new Vector2((column/(_textureSize-1f)-.5f)*_visualWidth,(row/(_textureSize-1f)-.5f)*_visualDepth);
                    float t=Mathf.Clamp01(Vector2.Dot(point-a,delta)/Mathf.Max(.00001f,delta.sqrMagnitude));
                    float d=Vector2.Distance(point,a+delta*t);int index=row*_textureSize+column;
                    if(d<distances[index]){distances[index]=d;levels[index]=Mathf.Lerp(edge.a.h,edge.b.h,t);}
                }
            }
            RoaGlobalMapRelief relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            var heightQuery=new RoaSectorSurface.BankHeightQuery();
            for(int i=0;i<pixels.Length;i++)
            {
                if(distances[i]>=band)continue;
                float x=(i%_textureSize/(_textureSize-1f)-.5f)*_visualWidth,z=(i/_textureSize/(_textureSize-1f)-.5f)*_visualDepth;
                float height=RoaSectorSurface.HeightForBank(sector,relief,x,z,heightQuery),rise=height-levels[i];
                if(rise<-.1f || rise>2)continue;
                float variation=Mathf.PerlinNoise(x*.23f,z*.19f),d=distances[i];
                float wet=(1-Mathf.SmoothStep(0,1,d/Mathf.Lerp(1.4f,2.3f,variation)))*(1-Mathf.SmoothStep(0,1,rise/1.2f));
                float deposit=(1-Mathf.SmoothStep(0,1,d/Mathf.Lerp(4.2f,5.8f,variation)))*.88f;
                _riverBankPixels[i]=new Color32((byte)(wet*255),(byte)(deposit*255),0,255);
                Color32 c=pixels[i];float stain=wet*.24f;
                pixels[i]=new Color32((byte)(c.r*(1-stain)),(byte)(c.g*(1-stain*.88f)),(byte)(c.b*(1-stain*.72f)),c.a);
            }
        }

        private void PaintRoomGeology(Color32[] pixels,RoaRoomSurface.Profile room)
        {
            for(int row=0;row<_textureSize;row++)for(int column=0;column<_textureSize;column++)
            {
                float x=(column/(_textureSize-1f)-.5f)*_visualWidth,z=(row/(_textureSize-1f)-.5f)*_visualDepth;
                float h=RoaRoomSurface.Height(room,x,z),noise=Mathf.PerlinNoise(x*.31f+17,z*.27f+31);
                int index=row*_textureSize+column;Color color=pixels[index];
                if(room.surfaceStyle=="chalk")
                {
                    float slope=new Vector2(RoaRoomSurface.Height(room,x+.2f,z)-RoaRoomSurface.Height(room,x-.2f,z),RoaRoomSurface.Height(room,x,z+.2f)-RoaRoomSurface.Height(room,x,z-.2f)).magnitude/.4f;
                    float exposure=Mathf.SmoothStep(0,1,(slope-.15f)/.45f);
                    Color chalk=Color.Lerp(new Color(.57f,.53f,.41f),new Color(.77f,.73f,.60f),noise*.45f+.3f);
                    color=Color.Lerp(color,chalk,exposure*.84f);
                    if(h<-.7f)color=Color.Lerp(color,new Color(.62f,.58f,.45f)*(noise*.13f+.93f),.48f);
                }
                else if(room.surfaceStyle=="burnt")
                {
                    float distance=Mathf.Abs(x-Mathf.Sin(z*.13f)*3.8f),along=1-Mathf.SmoothStep(20,26,Mathf.Abs(z-10));
                    float scorch=(1-Mathf.SmoothStep(1,7,distance))*along;
                    color=Color.Lerp(color,new Color(.14f,.13f,.105f)*(noise*.3f+.9f),scorch*.9f);
                    if(_maskPixels!=null){Color32 mask=_maskPixels[index];mask.g=(byte)Mathf.Max(mask.g,scorch*255);_maskPixels[index]=mask;}
                }
                else if(room.surfaceStyle=="woodland")color=Color.Lerp(color,new Color(.30f,.29f,.19f),Mathf.SmoothStep(13,25,Mathf.Abs(x))*.55f);
                else if(room.surfaceStyle=="settling"||room.surfaceStyle=="crater"||room.surfaceStyle=="nest")
                {
                    float deposit=Mathf.SmoothStep(0,2,-h);
                    Color earth=room.surfaceStyle=="settling"?new Color(.47f,.43f,.33f):new Color(.34f,.28f,.185f);
                    color=Color.Lerp(color,earth*(noise*.18f+.92f),deposit*.55f);
                    if(room.surfaceStyle=="nest")foreach(float nestZ in new[]{9f,22f})
                    {
                        float distance=new Vector2(x,z-nestZ).magnitude;
                        float aperture=1-Mathf.SmoothStep(2.35f,3.1f,distance);
                        color=Color.Lerp(color,new Color(.105f,.08f,.05f),aperture);
                        if(_maskPixels!=null){Color32 mask=_maskPixels[index];mask.g=(byte)Mathf.Max(mask.g,aperture*220);_maskPixels[index]=mask;}
                    }
                }
                pixels[index]=color;
            }
        }
        private void PaintSectorRoutes(Color32[] pixels,RoaSectorSurface.Profile sector)
        {
            var owner=GroundRenderer!=null?GroundRenderer.GetComponentInParent<RoaUnityLocationScene>()?.transform:null;
            var concrete=RoaPreparedConcreteRoadExclusion.Collect(owner,owner);
            var bridges=RoaPreparedBridgeRoadExclusion.Collect(owner,owner,id=>!RoaRoadPresentation.GroundedBridge(sector.zoneId,id));
            var preparedMesh=GroundRenderer!=null?GroundRenderer.GetComponent<MeshFilter>()?.sharedMesh:null;
            RoaMeshSurfaceHeight bridgeGround=null;
            if(bridges.TriangleCount>0&&preparedMesh!=null&&owner!=null)
            {
                // Deck/water snapshots use the location owner's native frame.
                // Saved ground meshes may have a translation relative to it.
                var frame=owner.worldToLocalMatrix*GroundRenderer.transform.localToWorldMatrix;
                var vertices=preparedMesh.vertices;
                for(int i=0;i<vertices.Length;i++)vertices[i]=frame.MultiplyPoint3x4(vertices[i]);
                bridgeGround=new RoaMeshSurfaceHeight(vertices,preparedMesh.triangles);
            }
            // All strips query the same immutable snapshot at the same pixel XZ.
            // Cache only bridge exclusion; route weights and colour still run in order.
            var bridgeExclusions=bridgeGround==null?null:new byte[pixels.Length];
            foreach(RoaSectorSurface.Route route in RoaRoadPresentation.Routes(sector))
            {
                if(route.blocked || route.type=="pipeline" || route.type=="railway")continue;
                RoaSectorSurface.Point[] points=route.points!=null && route.points.Length>1?route.points:new[]{route.a,route.b};
                bool variableWidth=RoaRoadPresentation.HasVariableWidth(route);
                for(int j=1;j<points.Length;j++)
                {
                    float startWidth=RoaRoadPresentation.HalfWidthAt(route,j-1),endWidth=RoaRoadPresentation.HalfWidthAt(route,j);
                    float band=Mathf.Max(startWidth,endWidth)+(variableWidth?0f:.5f);
                    Vector2 a=new Vector2(points[j-1].x,points[j-1].z),b=new Vector2(points[j].x,points[j].z),delta=b-a;
                    int left=Mathf.Max(0,Mathf.FloorToInt(((Mathf.Min(a.x,b.x)-band)/_visualWidth+.5f)*(_textureSize-1))),right=Mathf.Min(_textureSize-1,Mathf.CeilToInt(((Mathf.Max(a.x,b.x)+band)/_visualWidth+.5f)*(_textureSize-1)));
                    int bottom=Mathf.Max(0,Mathf.FloorToInt(((Mathf.Min(a.y,b.y)-band)/_visualDepth+.5f)*(_textureSize-1))),top=Mathf.Min(_textureSize-1,Mathf.CeilToInt(((Mathf.Max(a.y,b.y)+band)/_visualDepth+.5f)*(_textureSize-1)));
                    for(int row=bottom;row<=top;row++)for(int column=left;column<=right;column++)
                    {
                        Vector2 point=new Vector2((column/(_textureSize-1f)-.5f)*_visualWidth,(row/(_textureSize-1f)-.5f)*_visualDepth);
                        // Suppress both baked macro colour and the shader's R
                        // road layer; clearing R alone leaves a brown road stain.
                        if(concrete.Contains(point.x,point.y))continue;
                        if(bridgeGround!=null)
                        {
                            int bridgeIndex=row*_textureSize+column;byte decision=bridgeExclusions[bridgeIndex];
                            if(decision==0)
                            {
                                decision=bridges.ContainsFootprint(point.x,point.y)&&bridgeGround.TryHeight(point.x,point.y,out float groundY)&&bridges.Contains(point.x,groundY,point.y)?(byte)2:(byte)1;
                                bridgeExclusions[bridgeIndex]=decision;
                            }
                            if(decision==2)continue;
                        }
                        float t=Mathf.Clamp01(Vector2.Dot(point-a,delta)/Mathf.Max(.0001f,delta.sqrMagnitude)),distance=Vector2.Distance(point,a+delta*t);
                        if(distance>band)continue;
                        float halfWidth=Mathf.Lerp(startWidth,endWidth,t);
                        // Keep the feather inside the surveyed foot passage.
                        // At the normal sector width preserve the usual total fade.
                        float feather=variableWidth?Mathf.Min(.7f,halfWidth*.35f):.7f;
                        float weight=1-Mathf.SmoothStep(0,1,variableWidth
                            ? (distance-halfWidth+feather)/feather
                            : (distance-halfWidth+.2f)/.7f);
                        float noise=Mathf.PerlinNoise(point.x*.31f,point.y*.31f),rut=1-Mathf.SmoothStep(0,1,Mathf.Abs(distance-1.1f)/.22f);
                        Color surface=route.type=="track"?new Color(.36f,.30f,.22f):new Color(.17f,.18f,.17f);
                        surface*=Mathf.Lerp(.9f,1.12f,noise)*(1-rut*.13f);
                        int index=row*_textureSize+column;pixels[index]=Color.Lerp(pixels[index],surface,weight*.92f);
                        if(_maskPixels!=null){Color32 mask=_maskPixels[index];mask.r=(byte)Mathf.Max(mask.r,weight*255);_maskPixels[index]=mask;}
                    }
                }
                PathConnectionCount++;
            }
        }

        private void PaintRiverBanks(Color32[] pixels)
        {
            const float band = 6f;
            for (int row = 0; row < _textureSize; row++)
            {
                float worldZ = (row / (_textureSize - 1f) - 0.5f) * _visualDepth;
                if (!RoaDamRoadWaterProjection.TryBanksAt(worldZ,
                    out float left, out float right)) continue;
                PaintBank(left, -1f, worldZ, row);
                PaintBank(right, 1f, worldZ, row);
            }

            void PaintBank(float edge, float direction, float worldZ, int row)
            {
                float first = edge + Mathf.Min(0f, direction * band);
                float last = edge + Mathf.Max(0f, direction * band);
                int start = Mathf.Max(0, Mathf.FloorToInt((first / _visualWidth + 0.5f)
                    * (_textureSize - 1)));
                int end = Mathf.Min(_textureSize - 1, Mathf.CeilToInt((last / _visualWidth + 0.5f)
                    * (_textureSize - 1)));
                for (int column = start; column <= end; column++)
                {
                    float worldX = (column / (_textureSize - 1f) - 0.5f) * _visualWidth;
                    float distance = (worldX - edge) * direction;
                    if (distance < 0f || distance > band) continue;
                    float fade = 1f - Mathf.SmoothStep(0f, 1f, distance / band);
                    float variation = Mathf.PerlinNoise(worldX * 0.23f, worldZ * 0.19f);
                    float stain = fade * Mathf.Lerp(0.18f, 0.28f, variation);
                    float silt = (1f - Mathf.SmoothStep(0f, 1f,
                        distance / Mathf.Lerp(1.3f, 2.1f, variation)))
                        * Mathf.Lerp(0.18f, 0.30f, variation);
                    int index = row * _textureSize + column;
                    // R: permanently wet silt at the actual waterline; G: the
                    // wider gravel/sand deposit. Uneven widths avoid a painted stripe.
                    float wetWidth = Mathf.Lerp(1.4f, 2.3f, variation);
                    float wet = 1f - Mathf.SmoothStep(0f, 1f, distance / wetWidth);
                    float deposit = (1f - Mathf.SmoothStep(0f, 1f,
                        distance / Mathf.Lerp(4.2f, 5.8f, variation))) * 0.88f;
                    _riverBankPixels[index] = new Color32(
                        (byte)(wet * 255f), (byte)(deposit * 255f), 0, 255);
                    Color32 baseColor = pixels[index];
                    pixels[index] = new Color32(
                        (byte)Mathf.Lerp(baseColor.r * (1f - stain), 139f, silt),
                        (byte)Mathf.Lerp(baseColor.g * (1f - stain * 0.88f), 132f, silt),
                        (byte)Mathf.Lerp(baseColor.b * (1f - stain * 0.72f), 111f, silt),
                        baseColor.a);
                }
            }
        }

        private void UploadSurfaceMask()
        {
            if (_surfaceMask == null || _surfaceMask.width != _textureSize)
            {
                DestroyRuntime(_surfaceMask);
                _surfaceMask = new Texture2D(_textureSize, _textureSize, TextureFormat.RGBA32, true, true)
                {
                    name = "RuntimeLocalGroundSurfaceMask:" + (_location?.Id ?? "unknown"),
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
            }
            for (int i = 0; i < _maskPixels.Length; i++) _maskPixels[i].a = 255;
            _surfaceMask.SetPixels32(_maskPixels);
            _surfaceMask.Apply(true, false);
        }

        /// <summary>Средний цвет запечённой карты: шейдер берёт от неё только отклонения.</summary>
        private static Color MeanColor(Color32[] pixels)
        {
            long r = 0, g = 0, b = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                r += pixels[i].r;
                g += pixels[i].g;
                b += pixels[i].b;
            }
            float n = Mathf.Max(1, pixels.Length) * 255f;
            return new Color(r / n, g / n, b / n, 1f);
        }

        /// <summary>
        /// The Node simulation treats only water as an ordinary full-tile terrain
        /// blocker. The legacy settlement additionally blocks its hand-built tree
        /// cells. Procedural trees, rocks, ruins and resources instead use their
        /// exact rotated model boxes from RoaLocationLoader, just like the server.
        /// Merge adjacent terrain-only cells so prediction stays cheap.
        /// </summary>
        private void BuildTileMovementColliders(JArray stateMap, int mapWidth, int mapDepth)
        {
            if (_movementRoot != null) DestroyRuntime(_movementRoot);
            _movementRoot = new GameObject("AuthoritativeTileMovement");
            // Movement-only volumes must not pretend that water or a low resource
            // tile blocks bullets. Physics.DefaultRaycastLayers excludes layer 2.
            _movementRoot.layer = 2;
            _movementRoot.transform.SetParent(transform, false);
            if (stateMap == null || mapWidth <= 0 || mapDepth <= 0) return;

            var blocked = new bool[mapWidth, mapDepth];
            var used = new bool[mapWidth, mapDepth];
            for (int z = 0; z < mapDepth; z++)
            {
                JArray row = z < stateMap.Count ? stateMap[z] as JArray : null;
                for (int x = 0; x < mapWidth; x++)
                {
                    int type = row != null && x < row.Count ? row[x]?.ToObject<int>() ?? Grass : Grass;
                    blocked[x, z] = BlocksTerrainMovement(type);
                }
            }

            int boxes = 0;
            for (int z = 0; z < mapDepth; z++)
            {
                for (int x = 0; x < mapWidth; x++)
                {
                    if (!blocked[x, z] || used[x, z]) continue;

                    int spanX = 1;
                    while (x + spanX < mapWidth && blocked[x + spanX, z] && !used[x + spanX, z])
                        spanX++;

                    int spanZ = 1;
                    bool extend = true;
                    while (z + spanZ < mapDepth && extend)
                    {
                        for (int sx = 0; sx < spanX; sx++)
                        {
                            if (!blocked[x + sx, z + spanZ] || used[x + sx, z + spanZ])
                            {
                                extend = false;
                                break;
                            }
                        }
                        if (extend) spanZ++;
                    }

                    for (int dz = 0; dz < spanZ; dz++)
                        for (int dx = 0; dx < spanX; dx++)
                            used[x + dx, z + dz] = true;

                    Vector3 first = RoaCoords.TileToWorld(x, z, mapWidth, mapDepth);
                    Vector3 last = RoaCoords.TileToWorld(x + spanX - 1, z + spanZ - 1, mapWidth, mapDepth);
                    var holder = new GameObject("BlockedTiles:" + x + ":" + z + ":" + spanX + "x" + spanZ);
                    holder.layer = 2;
                    holder.transform.SetParent(_movementRoot.transform, false);
                    var collider = holder.AddComponent<BoxCollider>();
                    collider.center = new Vector3((first.x + last.x) * 0.5f, 1.6f, (first.z + last.z) * 0.5f);
                    collider.size = new Vector3(spanX * RoaCoords.Tile, 3.2f, spanZ * RoaCoords.Tile);
                    boxes++;
                }
            }

            _movementRoot.name += ":" + boxes;
        }

        private bool BlocksTerrainMovement(int type)
        {
            return type == Water || (IsSettlement && type == Tree);
        }

        private bool IsSettlement
        {
            get { return string.Equals(_location?.Id, "settlement", System.StringComparison.Ordinal); }
        }

        private void BuildPlayableBoundary(LocationDefinition location)
        {
            if (location == null) return;
            int mapWidth = location.TileWidth;
            int mapDepth = location.TileDepth;

            // Стены строятся ВСЕГДА, даже когда играбельная зона совпадает с
            // картой. Ни одна из 30 авторских локаций не задаёт playableBounds,
            // и без стен по краю карты персонаж уходил за пределы мира и падал
            // с обрыва земли (проверено живым прогоном: y улетал к −270).
            // Web-клиент за границу не пускает всегда:
            // isWorldTerrainWalkableTile → false вне bounds (02c:1398).
            PlayableBoundsDefinition bounds = location.PlayableBounds;
            int minX = 0;
            int minZ = 0;
            int maxX = mapWidth - 1;
            int maxZ = mapDepth - 1;

            if (bounds != null && bounds.Width > 0 && bounds.Height > 0)
            {
                minX = bounds.MinX;
                minZ = bounds.MinZ;
                maxX = bounds.MaxX;
                maxZ = bounds.MaxZ;
            }

            // Края в серверных метрах; север — старший tz (+Z), как у сервера.
            float left = (minX - mapWidth / 2f) * RoaCoords.Tile;
            float right = (maxX + 1f - mapWidth / 2f) * RoaCoords.Tile;
            float south = (minZ - mapDepth / 2f) * RoaCoords.Tile;
            float north = (maxZ + 1f - mapDepth / 2f) * RoaCoords.Tile;
            float width = Mathf.Max(RoaCoords.Tile, right - left);
            float depth = Mathf.Max(RoaCoords.Tile, north - south);
            const float thickness = 0.24f;
            const float height = 3.2f;
            Vector3 Wall(float serverX, float serverZ) => RoaCoords.ToUnity(serverX, height * 0.5f, serverZ);

            AddBoundaryBox("West", Wall(left - thickness * 0.5f, (south + north) * 0.5f),
                new Vector3(thickness, height, depth));
            AddBoundaryBox("East", Wall(right + thickness * 0.5f, (south + north) * 0.5f),
                new Vector3(thickness, height, depth));
            AddBoundaryBox("North", Wall((left + right) * 0.5f, north + thickness * 0.5f),
                new Vector3(width, height, thickness));
            AddBoundaryBox("South", Wall((left + right) * 0.5f, south - thickness * 0.5f),
                new Vector3(width, height, thickness));
        }

        private void AddBoundaryBox(string suffix, Vector3 center, Vector3 size)
        {
            var wall = new GameObject("PlayableBoundary:" + suffix);
            wall.transform.SetParent(transform, false);
            var box = wall.AddComponent<BoxCollider>();
            box.center = center;
            box.size = size;
        }

        private Color32[] BuildBasePixels()
        {
            var pixels = new Color32[_textureSize * _textureSize];
            int seed = unchecked((int)(_location != null ? _location.Seed : 1L));
            Color32 low = IsSettlement ? Hex(0x80603a) : Hex(0x725a3b);
            Color32 high = IsSettlement ? Hex(0xc2a471) : Hex(0xb79a68);
            Color32 dust = IsSettlement ? Hex(0xa78654) : Hex(0x9d7a4d);

            for (int y = 0; y < _textureSize; y++)
            {
                float worldZ = (y / (_textureSize - 1f) - 0.5f) * _visualDepth;
                for (int x = 0; x < _textureSize; x++)
                {
                    float worldX = (x / (_textureSize - 1f) - 0.5f) * _visualWidth;
                    float macro = SurfaceMacroSample(worldX, worldZ, seed);
                    float mottle = ValueNoise((worldX + macro * 2.1f) * 0.23f,
                        (worldZ - macro * 1.7f) * 0.21f, seed + 73);
                    float grain = ValueNoise(worldX * 1.15f, worldZ * 1.15f, seed + 79);
                    float tone = 0.47f + (macro - 0.5f) * 0.44f + (mottle - 0.5f) * 0.14f;
                    Color32 color = Lerp(low, high, tone);
                    color = Lerp(color, dust, 0.055f + grain * 0.075f);
                    pixels[y * _textureSize + x] = color;
                }
            }
            return pixels;
        }

        /// <summary>
        /// Continuous large-scale surface variation in world metres. Rotated coordinates
        /// and a low-frequency domain warp prevent the tile-sized square cells produced
        /// by sampling noise in texture pixels. The result is resolution-independent.
        /// </summary>
        public static float SurfaceMacroSample(float worldX, float worldZ, int seed)
        {
            float rotatedX = worldX * 0.82f + worldZ * 0.41f;
            float rotatedZ = worldZ * 0.86f - worldX * 0.37f;
            float warpX = (ValueNoise(rotatedX * 0.028f, rotatedZ * 0.028f, seed + 41) - 0.5f) * 9f;
            float warpZ = (ValueNoise(rotatedX * 0.031f, rotatedZ * 0.031f, seed + 47) - 0.5f) * 9f;
            float broad = ValueNoise((rotatedX + warpX) * 0.052f,
                (rotatedZ + warpZ) * 0.046f, seed + 53);
            float wash = ValueNoise((rotatedX - warpZ * 0.38f) * 0.105f,
                (rotatedZ + warpX * 0.28f) * 0.082f, seed + 59);
            float streak = ValueNoise((rotatedX + rotatedZ * 0.22f) * 0.15f,
                (rotatedZ - rotatedX * 0.08f) * 0.038f, seed + 61);
            return Mathf.Clamp01(broad * 0.58f + wash * 0.28f + streak * 0.14f);
        }

        private void PaintAuthoritativeTiles(Color32[] pixels, JArray stateMap, int mapWidth, int mapDepth)
        {
            if (stateMap == null || mapWidth <= 0 || mapDepth <= 0) return;
            int locationSeed = unchecked((int)(_location != null ? _location.Seed : 1L));
            for (int tz = 0; tz < mapDepth; tz++)
            {
                JArray row = tz < stateMap.Count ? stateMap[tz] as JArray : null;
                if (row == null) continue;
                for (int tx = 0; tx < mapWidth && tx < row.Count; tx++)
                {
                    int type = row[tx]?.ToObject<int>() ?? Grass;
                    Vector3 center = JitteredTileCenter(tx, tz, mapWidth, mapDepth);
                    float rotation = Hash01(tx, tz, 381) * Mathf.PI * 2f;

                    if (type == Water)
                    {
                        PaintEllipse(pixels, center.x, center.z, 2.36f, 1.84f, rotation + 0.34f,
                            Hex(0x695334), 0.42f, tx * 97 + tz * 193);
                        PaintEllipse(pixels, center.x, center.z, 1.88f, 1.48f, rotation,
                            Hex(0x1c5361), 0.82f, tx * 101 + tz * 197, MaskWater);
                    }
                    else if (type == Path)
                    {
                        PaintPathTile(pixels, stateMap, tx, tz, mapWidth, mapDepth, center);
                    }
                    else if (type == Dark)
                    {
                        PaintEllipse(pixels, center.x, center.z, 2.12f, 1.72f, rotation,
                            Hex(0x33261b), 0.38f, tx * 107 + tz * 211, MaskScorch);
                    }

                    float h = Hash01(tx, tz, locationSeed);
                    float h2 = Hash01(tx, tz, 777);
                    float h3 = Hash01(tx, tz, 991);
                    if ((type == Grass || type == Dark) && h < 0.24f)
                    {
                        PaintEllipse(pixels, center.x + (h2 - 0.5f) * 0.8f,
                            center.z + (h3 - 0.5f) * 0.8f, 0.34f, 0.20f,
                            h3 * Mathf.PI, Hex(0x756640), 0.54f, tx + tz * 43);
                    }
                    if (type != Water && h3 < 0.10f)
                    {
                        PaintEllipse(pixels, center.x, center.z, 0.60f + h * 0.5f,
                            0.32f + h2 * 0.26f, rotation, Hex(0xe8c995), 0.18f, tx * 41 + tz);
                    }
                }
            }
        }

        private void PaintPathTile(Color32[] pixels, JArray stateMap, int tx, int tz,
                                   int mapWidth, int mapDepth, Vector3 center)
        {
            PaintEllipse(pixels, center.x, center.z, 2.46f, 2.18f, 0f,
                Hex(0x73583a), 0.16f, tx * 101 + tz * 197);
            PaintEllipse(pixels, center.x, center.z, 2.18f, 1.92f, 0f,
                Hex(0xb99764), 0.34f, tx * 103 + tz * 199, MaskPath);

            if (TileType(stateMap, tx + 1, tz, mapWidth, mapDepth) == Path)
                PaintPathConnection(pixels, center,
                    JitteredTileCenter(tx + 1, tz, mapWidth, mapDepth), tx, tz, 1);
            if (TileType(stateMap, tx, tz + 1, mapWidth, mapDepth) == Path)
                PaintPathConnection(pixels, center,
                    JitteredTileCenter(tx, tz + 1, mapWidth, mapDepth), tx, tz, 2);
        }
        private void PaintPathConnection(Color32[] pixels, Vector3 from, Vector3 to,
                                         int tx, int tz, int salt)
        {
            PathConnectionCount++;
            PaintLine(pixels, from.x, from.z, to.x, to.z, 1.12f,
                Hex(0x705538), 0.18f);
            PaintLine(pixels, from.x, from.z, to.x, to.z, 0.88f,
                Hex(0xb79561), 0.42f, MaskPath);
            Vector2 direction = new Vector2(to.x - from.x, to.z - from.z).normalized;
            Vector2 side = new Vector2(-direction.y, direction.x) * 0.29f;
            PaintLine(pixels, from.x + side.x, from.z + side.y,
                to.x + side.x, to.z + side.y, 0.090f,
                Hex(0x675035), 0.16f);
            PaintLine(pixels, from.x - side.x, from.z - side.y,
                to.x - side.x, to.z - side.y, 0.090f,
                Hex(0x675035), 0.16f);
            float t = 0.24f + Hash01(tx, tz, 430 + salt) * 0.52f;
            PaintEllipse(pixels, Mathf.Lerp(from.x, to.x, t), Mathf.Lerp(from.z, to.z, t),
                0.34f, 0.18f, Mathf.Atan2(direction.y, direction.x),
                Hex(0x71583a), 0.34f, tx * 131 + tz * 17 + salt);
        }
        private static int TileType(JArray stateMap, int tx, int tz, int mapWidth, int mapDepth)
        {
            if (stateMap == null || tx < 0 || tz < 0 || tx >= mapWidth || tz >= mapDepth
                || tz >= stateMap.Count) return -1;
            JArray row = stateMap[tz] as JArray;
            return row != null && tx < row.Count ? row[tx]?.ToObject<int>() ?? Grass : -1;
        }

        private static Vector3 JitteredTileCenter(int tx, int tz, int mapWidth, int mapDepth)
        {
            Vector3 center = RoaCoords.TileToWorld(tx, tz, mapWidth, mapDepth);
            center.x += (Hash01(tx, tz, 371) - 0.5f) * 0.18f;
            center.z += (Hash01(tx, tz, 373) - 0.5f) * 0.18f;
            return center;
        }

        private void PaintSettlementLayers(Color32[] pixels)
        {
            // Same authored zones as createTraderYardTerrainLayers() in the web client.
            PaintServerPatch(pixels, 0f, 2f, 28f, 22f, 0.01f, 0xc8a36c, 0.62f, 7601);
            PaintServerPatch(pixels, 0f, 22f, 28f, 4f, 0.02f, 0xc8a36c, 0.34f, 7602);
            PaintServerPatch(pixels, -25f, 2f, 4f, 21f, Mathf.PI / 2f, 0xc8a36c, 0.20f, 7603);
            PaintServerPatch(pixels, 25f, 2f, 4f, 21f, Mathf.PI / 2f, 0xc8a36c, 0.20f, 7604);
            PaintServerPatch(pixels, 0f, 1f, 24f, 17f, -0.04f, 0x4f3c2b, 0.20f, 7610);

            PaintServerPatch(pixels, 1f, -10f, 9.5f, 29f, 0.015f, 0xb89a62, 0.64f, 7620);
            PaintServerPatch(pixels, -13f, 3f, 13.5f, 7.2f, -0.02f, 0xb89a62, 0.46f, 7621);
            PaintServerPatch(pixels, 2f, 1f, 12f, 9f, 0.04f, 0xb89a62, 0.36f, 7622);

            PaintServerPatch(pixels, 3f, -8f, 7.4f, 16f, 0.02f, 0x5b4932, 0.32f, 7630);
            PaintServerPatch(pixels, 11f, 4f, 15f, 6f, -0.18f, 0x5b4932, 0.22f, 7631);
            PaintServerPatch(pixels, -12f, -5f, 13f, 8f, -0.02f, 0x362923, 0.30f, 7640);
            PaintServerPatch(pixels, 13f, 1f, 7f, 4f, 0.18f, 0x362923, 0.22f, 7641);
            PaintServerPatch(pixels, 15f, 10f, 15f, 15f, 0.10f, 0xa39173, 0.44f, 7650);
            PaintServerPatch(pixels, -5f, 11f, 5f, 4f, -0.08f, 0xa39173, 0.34f, 7651);

            // Cheap baked contact AO under the same important prop clusters.
            PaintServerPatch(pixels, -14.3f, 3.2f, 11.6f, 5.4f, 0f, 0x30261d, 0.30f, 7660);
            PaintServerPatch(pixels, -12f, -5f, 12f, 6.6f, 0f, 0x30261d, 0.24f, 7661);
            PaintServerPatch(pixels, -5f, 11f, 4.2f, 3f, 0.08f, 0x30261d, 0.22f, 7662);
            PaintServerPatch(pixels, 13f, 1f, 6f, 3.3f, 0.26f, 0x30261d, 0.20f, 7663);
            PaintServerPatch(pixels, 18f, 18f, 5.3f, 3.7f, 0f, 0x30261d, 0.20f, 7664);
        }

        private void PaintServerPatch(Color32[] pixels, float serverX, float serverZ,
            float sizeX, float sizeZ, float serverRotation, int rgb, float opacity, int seed)
        {
            Vector3 center = RoaCoords.ToUnity(serverX, serverZ);
            PaintEllipse(pixels, center.x, center.z, sizeX, sizeZ, serverRotation,
                Hex(rgb), opacity, seed);
        }

        /// <summary>
        /// Альбедо рисуется в мировых осях: столбец растёт с X, строка — с Z. Развёртка
        /// авторской земли может идти иначе: у встроенного куба Unity верхняя грань
        /// повёрнута на 180° (u растёт к −X, v — к −Z), и вода, тропы и руда с карты
        /// сервера легли бы в противоположный угол площадки. Оси берутся из верхней
        /// грани самого меша.
        /// </summary>
        private static void GroundUvMirror(Renderer target, out bool mirrorX, out bool mirrorZ)
        {
            mirrorX = false;
            mirrorZ = false;
            MeshFilter filter = target != null ? target.GetComponent<MeshFilter>() : null;
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null || !mesh.isReadable) return;
            Vector3[] vertices = mesh.vertices;
            Vector2[] uv = mesh.uv;
            int[] triangles = mesh.triangles;
            if (uv.Length != vertices.Length) return;

            Transform frame = target.transform;
            float topHeight = float.NegativeInfinity;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                Vector3 a = frame.TransformPoint(vertices[triangles[i]]);
                Vector3 b = frame.TransformPoint(vertices[triangles[i + 1]]);
                Vector3 c = frame.TransformPoint(vertices[triangles[i + 2]]);
                Vector3 normal = Vector3.Cross(b - a, c - a);
                if (normal.sqrMagnitude < 1e-8f || Mathf.Abs(normal.normalized.y) < 0.9f) continue;
                float height = (a.y + b.y + c.y) / 3f;
                if (height <= topHeight) continue;

                // uv = M·(x, z) + t на грани: M = F·E⁻¹, столбцы E — рёбра по земле, F — по uv.
                Vector2 e1 = new Vector2(b.x - a.x, b.z - a.z);
                Vector2 e2 = new Vector2(c.x - a.x, c.z - a.z);
                Vector2 f1 = uv[triangles[i + 1]] - uv[triangles[i]];
                Vector2 f2 = uv[triangles[i + 2]] - uv[triangles[i]];
                float det = e1.x * e2.y - e1.y * e2.x;
                if (Mathf.Abs(det) < 1e-8f) continue;
                float uAlongX = (f1.x * e2.y - f2.x * e1.y) / det;
                float uAlongZ = (f2.x * e1.x - f1.x * e2.x) / det;
                float vAlongZ = (f2.y * e1.x - f1.y * e2.x) / det;
                topHeight = height;
                if (Mathf.Abs(uAlongZ) > Mathf.Abs(uAlongX))
                {
                    // Развёртка повёрнута на 90°: зеркалом это не исправить.
                    Debug.LogWarning("[ROA] Земля " + target.name + ": u верхней грани идёт вдоль Z, "
                        + "покраска по карте сервера ляжет со сдвигом.");
                    mirrorX = false;
                    mirrorZ = false;
                    continue;
                }
                mirrorX = uAlongX < 0f;
                mirrorZ = vAlongZ < 0f;
            }
        }

        private static void MirrorPixels(Color32[] pixels, int size, bool mirrorX, bool mirrorZ)
        {
            var source = (Color32[])pixels.Clone();
            for (int y = 0; y < size; y++)
            {
                int row = (mirrorZ ? size - 1 - y : y) * size;
                for (int x = 0; x < size; x++)
                    pixels[y * size + x] = source[row + (mirrorX ? size - 1 - x : x)];
            }
        }

        private void PaintAmbientAge(Color32[] pixels)
        {
            int count = SurfaceMobile ? 70 : 150;
            int seed = unchecked((int)(_location != null ? _location.Seed : 1L));
            for (int i = 0; i < count; i++)
            {
                float x = (Hash01(i, seed, 7701) - 0.5f) * _visualWidth * 0.62f;
                float z = (Hash01(i, seed, 7703) - 0.5f) * _visualDepth * 0.62f;
                float size = 0.18f + Hash01(i, seed, 7705) * 0.54f;
                Color32 color = Hash01(i, seed, 7707) > 0.48f ? Hex(0x665938) : Hex(0xb19b79);
                PaintEllipse(pixels, x, z, size, size * 0.55f,
                    Hash01(i, seed, 7709) * Mathf.PI, color, 0.30f, seed + i);
            }
        }


        private const int MaskPath = 0;
        private const int MaskScorch = 1;
        private const int MaskWater = 2;

        private void PaintLine(Color32[] pixels, float x1, float z1, float x2, float z2,
            float width, Color32 color, float opacity, int maskChannel = -1)
        {
            float distance = Vector2.Distance(new Vector2(x1, z1), new Vector2(x2, z2));
            int steps = Mathf.Max(2, Mathf.CeilToInt(distance / Mathf.Max(0.04f, width)));
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                PaintEllipse(pixels, Mathf.Lerp(x1, x2, t), Mathf.Lerp(z1, z2, t),
                    width * 2f, width * 2f, 0f, color, opacity, i + steps * 17, maskChannel);
            }
        }

        /// <summary>
        /// Пятно на запечённой карте. maskChannel ≥ 0 — то же пятно пишется в маску
        /// поверхности (тропа, гарь, вода) покрытием, а не прозрачностью.
        /// </summary>
        private void PaintEllipse(Color32[] pixels, float centerX, float centerZ,
            float sizeX, float sizeZ, float rotation, Color32 color, float opacity, int seed,
            int maskChannel = -1)
        {
            bool mask = maskChannel >= 0 && _maskPixels != null;
            if (sizeX <= 0.001f || sizeZ <= 0.001f || opacity <= 0.001f) return;
            float pixelsPerX = (_textureSize - 1f) / _visualWidth;
            float pixelsPerZ = (_textureSize - 1f) / _visualDepth;
            int radiusPx = Mathf.CeilToInt(Mathf.Max(sizeX * pixelsPerX, sizeZ * pixelsPerZ) * 0.58f) + 2;
            int centerPx = Mathf.RoundToInt((centerX / _visualWidth + 0.5f) * (_textureSize - 1));
            int centerPy = Mathf.RoundToInt((centerZ / _visualDepth + 0.5f) * (_textureSize - 1));
            float cos = Mathf.Cos(rotation);
            float sin = Mathf.Sin(rotation);
            float halfX = Mathf.Max(0.01f, sizeX * 0.5f);
            float halfZ = Mathf.Max(0.01f, sizeZ * 0.5f);

            int minX = Mathf.Max(0, centerPx - radiusPx);
            int maxX = Mathf.Min(_textureSize - 1, centerPx + radiusPx);
            int minY = Mathf.Max(0, centerPy - radiusPx);
            int maxY = Mathf.Min(_textureSize - 1, centerPy + radiusPx);
            for (int py = minY; py <= maxY; py++)
            {
                float worldZ = (py / (_textureSize - 1f) - 0.5f) * _visualDepth - centerZ;
                for (int px = minX; px <= maxX; px++)
                {
                    float worldX = (px / (_textureSize - 1f) - 0.5f) * _visualWidth - centerX;
                    float localX = cos * worldX + sin * worldZ;
                    float localZ = -sin * worldX + cos * worldZ;
                    float radial = Mathf.Sqrt(localX * localX / (halfX * halfX)
                        + localZ * localZ / (halfZ * halfZ));
                    float irregular = (Hash01(px, py, seed) - 0.5f) * 0.12f;
                    float coverage = Mathf.Clamp01((1.04f + irregular - radial) / 0.28f);
                    if (coverage <= 0f) continue;
                    int index = py * _textureSize + px;
                    pixels[index] = Lerp(pixels[index], color, opacity * coverage);
                    if (mask) RaiseMask(index, maskChannel, coverage);
                }
            }
        }

        private void RaiseMask(int index, int channel, float coverage)
        {
            byte value = (byte)Mathf.RoundToInt(Mathf.Clamp01(coverage) * 255f);
            Color32 current = _maskPixels[index];
            if (channel == MaskPath) current.r = (byte)Mathf.Max(current.r, value);
            else if (channel == MaskScorch) current.g = (byte)Mathf.Max(current.g, value);
            else current.b = (byte)Mathf.Max(current.b, value);
            _maskPixels[index] = current;
        }

        private Mesh BuildReliefMesh(float width, float depth, int segments, long seedValue, bool relief)
        {
            int side = segments + 1;
            var vertices = new Vector3[side * side];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[segments * segments * 6];
            int seed = unchecked((int)seedValue);
            int v = 0;
            for (int z = 0; z <= segments; z++)
            {
                float tz = z / (float)segments;
                for (int x = 0; x <= segments; x++)
                {
                    float tx = x / (float)segments;
                    float wx = (tx - 0.5f) * width;
                    float wz = (tz - 0.5f) * depth;
                    float baseY = relief ? -0.086f : -0.052f;
                    float lift = relief
                        ? (ValueNoise(wx * 0.11f, wz * 0.11f, seed + 601) - 0.5f) * 0.075f
                        : 0f;
                    vertices[v] = new Vector3(wx, baseY + lift, wz);
                    uv[v] = new Vector2(tx, tz);
                    v++;
                }
            }

            int t = 0;
            for (int z = 0; z < segments; z++)
            {
                for (int x = 0; x < segments; x++)
                {
                    int a = z * side + x;
                    int b = a + 1;
                    int c = a + side;
                    int d = c + 1;
                    triangles[t++] = a; triangles[t++] = c; triangles[t++] = b;
                    triangles[t++] = b; triangles[t++] = c; triangles[t++] = d;
                }
            }

            var mesh = new Mesh { name = "RuntimeLocalGroundMesh" };
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void ReadMapSize(JArray stateMap, out int width, out int depth)
        {
            depth = stateMap?.Count ?? 0;
            width = 0;
            if (stateMap == null) return;
            for (int z = 0; z < stateMap.Count; z++)
            {
                if (stateMap[z] is JArray row && row.Count > width) width = row.Count;
            }
        }

        private static int MapSignature(JArray stateMap)
        {
            if (stateMap == null) return 0;
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + stateMap.Count;
                for (int z = 0; z < stateMap.Count; z++)
                {
                    JArray row = stateMap[z] as JArray;
                    hash = hash * 31 + (row?.Count ?? 0);
                    if (row == null) continue;
                    for (int x = 0; x < row.Count; x++) hash = hash * 31 + (row[x]?.ToObject<int>() ?? 0);
                }
                return hash;
            }
        }

        private static float ValueNoise(float x, float y, int seed)
        {
            int x0 = Mathf.FloorToInt(x);
            int y0 = Mathf.FloorToInt(y);
            float tx = Mathf.SmoothStep(0f, 1f, x - x0);
            float ty = Mathf.SmoothStep(0f, 1f, y - y0);
            float a = Hash01(x0, y0, seed);
            float b = Hash01(x0 + 1, y0, seed);
            float c = Hash01(x0, y0 + 1, seed);
            float d = Hash01(x0 + 1, y0 + 1, seed);
            return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), ty);
        }

        /// <summary>Exact integer hash used by the browser terrain composer.</summary>
        private static float Hash01(int a, int b, int c)
        {
            unchecked
            {
                uint x = (uint)(((a ^ unchecked((int)0x9e3779b9)) * unchecked((int)0x85ebca6b)));
                x ^= (uint)((b + unchecked((int)0xc2b2ae35)) * unchecked((int)0x27d4eb2d));
                x ^= (uint)((c + unchecked((int)0x165667b1)) * unchecked((int)0x9e3779b1));
                x ^= x >> 15;
                return (x % 100000u) / 100000f;
            }
        }

        private static Color32 Hex(int rgb)
        {
            return new Color32((byte)((rgb >> 16) & 0xff), (byte)((rgb >> 8) & 0xff),
                (byte)(rgb & 0xff), 255);
        }

        private static Color32 Lerp(Color32 a, Color32 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Color32(
                (byte)Mathf.RoundToInt(Mathf.Lerp(a.r, b.r, t)),
                (byte)Mathf.RoundToInt(Mathf.Lerp(a.g, b.g, t)),
                (byte)Mathf.RoundToInt(Mathf.Lerp(a.b, b.b, t)),
                255);
        }

        private void ApplyMicroDetail(Material material, long seedValue)
        {
            if (material != null && material.HasProperty("_GrainMacroContrast"))
                material.SetFloat("_GrainMacroContrast", .2f);
            if (material == null || !material.HasProperty("_DetailAlbedoMap")) return;
            int size = SurfaceMobile ? 64 : 128;
            _microDetail = new Texture2D(size, size, TextureFormat.RGB24, true, true)
            {
                name = "RuntimeLocalGroundMicroDetail:" + (_location?.Id ?? "unknown"),
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = SurfaceMobile ? 2 : 8
            };
            int seed = unchecked((int)seedValue);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float broad = ValueNoise(x * 0.16f, y * 0.16f, seed + 9011);
                float grain = Hash01(x, y, seed + 9013);
                float value = Mathf.Clamp01(0.5f + (broad - 0.5f) * 0.14f + (grain - 0.5f) * 0.06f);
                byte channel = (byte)Mathf.RoundToInt(value * 255f);
                pixels[y * size + x] = new Color32(channel, channel, channel, 255);
            }
            _microDetail.SetPixels32(pixels);
            _microDetail.Apply(true, true);
            material.SetTexture("_DetailAlbedoMap", _microDetail);
            material.SetTextureScale("_DetailAlbedoMap", new Vector2(
                Mathf.Max(1f, _visualWidth / 4.2f), Mathf.Max(1f, _visualDepth / 4.2f)));
            if (material.HasProperty("_DetailAlbedoMapScale")) material.SetFloat("_DetailAlbedoMapScale", 0.48f);
            material.EnableKeyword("_DETAIL_MULX2");
        }

        private static void SetMaterialColor(Material material, Color color)
        {
            if (material == null) return;
            material.color = color;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        }

        private static void DestroyRuntime(Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Destroy(value);
            else DestroyImmediate(value);
        }

        private void OnDestroy()
        {
            foreach (Object asset in _earthworkRuntimeAssets) DestroyRuntime(asset);
            _earthworkRuntimeAssets.Clear();
            if (!_usesPreparedSurface) DestroyRuntime(_albedo);
            DestroyRuntime(_microDetail);
            if (!_borrowedSurfaceMask) DestroyRuntime(_surfaceMask);
            DestroyRuntime(_riverBankMask);
            DestroyRuntime(_material);
            DestroyRuntime(_mesh);
            _albedo = null;
            _microDetail = null;
            _surfaceMask = null;
            _material = null;
            _mesh = null;
        }
    }
}
