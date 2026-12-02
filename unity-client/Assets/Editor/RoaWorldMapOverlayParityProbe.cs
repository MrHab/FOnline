#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Unsaved exact-height fixtures; no Play, source assets, authored scenes, or real Resources IO.</summary>
    public static class RoaWorldMapOverlayParityProbe
    {
        public const string MenuPath = "Realm of Ashes/Check world map overlay exact parity and cancellation (synthetic)";
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static NestedDrain _driver;
        static JObject _report;
        static string _output;
        static double _deadline;
        static RoaWorldMap3D _cancelTarget;
        static bool _forceBudget, _cancelledAtYield;
        static int _budgetInjections;

        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static FieldInfo Field(Type type, string name)
        {
            var field = type.GetField(name, Fields);
            Need(field != null, "Runtime probe contract changed: " + type.Name + "." + name); return field;
        }
        static void Set(object target, string name, object value) => Field(target.GetType(), name).SetValue(target, value);
        static T Get<T>(object target, string name) => (T)Field(target.GetType(), name).GetValue(target);
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

        [MenuItem(MenuPath)]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && _driver == null, "Overlay parity probe requires idle Edit mode.");
            string run = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_" + Guid.NewGuid().ToString("N");
            _output = Path.GetFullPath(Path.Combine("Library", "WorldMapOverlayParityProbe", run, "report.json"));
            _report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = "Synthetic unsaved meshes; synchronous protected legacy versus indexed incremental overlay; desktop/mobile selector simulation in Edit mode",
                ["exclusions"] = "No real Resources IO, native scene loading, rendered visual acceptance, browser/WebGL performance, or production scene mutation",
                ["variants"] = new JArray() };
            _deadline = EditorApplication.timeSinceStartup + 90;
            _cancelTarget = null; _forceBudget = _cancelledAtYield = false; _budgetInjections = 0;
            _driver = new NestedDrain(Execute(), BeforeAdvance, OnYield);
            Write(); EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += AbortForReload;
            EditorApplication.quitting += AbortForQuit;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        static void Tick()
        {
            try
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "Overlay parity probe exceeded its bounded 90-second deadline.");
                if (_driver.AdvanceToYield()) return;
                _report["status"] = "PASS"; Finish();
            }
            catch (Exception error)
            {
                _report["status"] = "FAIL"; _report["error"] = error.ToString();
                try { _driver?.Dispose(); } catch (Exception restore) { _report["disposeError"] = restore.ToString(); }
                Finish(); Debug.LogException(error);
            }
        }
        static void Write() { Directory.CreateDirectory(Path.GetDirectoryName(_output)); File.WriteAllText(_output, _report.ToString()); }
        static void Finish()
        {
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= AbortForReload;
            EditorApplication.quitting -= AbortForQuit;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            var driver = _driver; _driver = null;
            driver?.Dispose(); _cancelTarget = null;
            _report["nestedMoveNextCalls"] = driver?.Moves ?? 0;
            _report["cooperativeNullYields"] = driver?.NullYields ?? 0;
            _report["maximumNestedDepth"] = driver?.MaximumDepth ?? 0;
            _report["finishedUtc"] = DateTime.UtcNow.ToString("o"); Write();
            Debug.Log("[WORLD MAP OVERLAY PARITY] " + _report["status"] + "; " + _output);
        }
        static void AbortForReload() => Abort("Assembly reload requested.");
        static void AbortForQuit() => Abort("Editor shutdown requested.");
        static void OnPlayMode(PlayModeStateChange change)
        { if (change == PlayModeStateChange.ExitingEditMode) Abort("Play requested while the Edit-mode probe was suspended."); }
        static void Abort(string reason)
        {
            if (_driver == null) return;
            _report["status"] = "ABORTED"; _report["reason"] = reason;
            try { _driver.Dispose(); }
            catch (Exception error) { _report["restoreError"] = error.ToString(); }
            Finish();
        }

        // Drive nested production iterators with the same ordering as Unity. A
        // null yield returns to EditorApplication.update; it is never flattened
        // into a tight MoveNext loop. Every completed/abandoned iterator is disposed.
        sealed class NestedDrain : IDisposable
        {
            readonly Stack<IEnumerator> _stack = new Stack<IEnumerator>();
            readonly Action<IEnumerator> _before; readonly Action _yield;
            public long Moves; public int NullYields, MaximumDepth;
            public NestedDrain(IEnumerator root, Action<IEnumerator> before, Action yielded)
            { _stack.Push(root); _before = before; _yield = yielded; MaximumDepth = 1; }
            public bool AdvanceToYield()
            {
                int burst = 0;
                while (_stack.Count > 0)
                {
                    Need(++burst < 100000 && ++Moves < 1000000, "Nested iterator exceeded the bounded operation count.");
                    var top = _stack.Peek(); _before?.Invoke(top);
                    if (!top.MoveNext()) { _stack.Pop(); (top as IDisposable)?.Dispose(); continue; }
                    object current = top.Current;
                    if (current is IEnumerator nested)
                    {
                        _stack.Push(nested); MaximumDepth = Math.Max(MaximumDepth, _stack.Count);
                        Need(_stack.Count < 32, "Unexpected recursive iterator depth."); continue;
                    }
                    Need(current == null, "Synthetic height probe unexpectedly requested a non-null/non-iterator yield: " + current?.GetType().Name);
                    NullYields++; _yield?.Invoke(); return true;
                }
                return false;
            }
            public void Dispose() { while (_stack.Count > 0) (_stack.Pop() as IDisposable)?.Dispose(); }
        }

        static void BeforeAdvance(IEnumerator iterator)
        {
            if (!_forceBudget) return;
            foreach (var field in iterator.GetType().GetFields(Fields))
            {
                if (field.FieldType.Name != "OverlayBuildBudget") continue;
                object budget = field.GetValue(iterator); if (budget == null) continue;
                Set(budget, "_started", Time.realtimeSinceStartupAsDouble - 1d);
                _budgetInjections++; _forceBudget = false; return;
            }
        }
        static void OnYield()
        {
            if (_cancelTarget == null || _cancelledAtYield) return;
            Need(_budgetInjections > 0 && _cancelTarget.IsBuildingZones && !_cancelTarget.HasZones,
                "Cancellation did not reach an actual partial-build cooperative yield.");
            // Call the real Close path without opening cameras or changing layers.
            Set(_cancelTarget, "_savedFog", RenderSettings.fog);
            Set(_cancelTarget, "_savedAmbientMode", RenderSettings.ambientMode);
            Set(_cancelTarget, "_savedAmbient", RenderSettings.ambientLight);
            Set(_cancelTarget, "<IsOpen>k__BackingField", true);
            _cancelTarget.Close(); _cancelledAtYield = true;
        }

        sealed class Snapshot
        {
            public string Name; public Vector3[] Vertices; public Color[] Colors; public int[] Triangles;
        }
        static Snapshot[] Capture(RoaWorldMap3D map)
        {
            GameObject view = Get<GameObject>(map, "_zonesView"); Need(view != null, "Overlay did not publish its view.");
            var filters = view.GetComponentsInChildren<MeshFilter>(); Need(filters.Length == 2, "Expected fill and border meshes.");
            var snapshots = new Snapshot[filters.Length];
            for (int i = 0; i < filters.Length; i++)
            {
                Mesh mesh = filters[i].sharedMesh; Need(mesh != null, "Overlay contains no mesh.");
                snapshots[i] = new Snapshot { Name = filters[i].name, Vertices = mesh.vertices, Colors = mesh.colors, Triangles = mesh.triangles };
            }
            Array.Sort(snapshots, (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name)); return snapshots;
        }
        static void Equal(Snapshot[] expected, Snapshot[] actual, string label)
        {
            Need(expected.Length == actual.Length, label + ": mesh count changed.");
            for (int m = 0; m < expected.Length; m++)
            {
                var a = expected[m]; var b = actual[m];
                Need(a.Name == b.Name && a.Vertices.Length == b.Vertices.Length && a.Colors.Length == b.Colors.Length
                    && a.Triangles.Length == b.Triangles.Length, label + ": mesh layout changed: " + a.Name);
                for (int i = 0; i < a.Vertices.Length; i++)
                    Need(Bits(a.Vertices[i].x) == Bits(b.Vertices[i].x) && Bits(a.Vertices[i].y) == Bits(b.Vertices[i].y)
                        && Bits(a.Vertices[i].z) == Bits(b.Vertices[i].z), label + ": vertex differs: " + a.Name + " #" + i);
                for (int i = 0; i < a.Colors.Length; i++)
                    Need(Bits(a.Colors[i].r) == Bits(b.Colors[i].r) && Bits(a.Colors[i].g) == Bits(b.Colors[i].g)
                        && Bits(a.Colors[i].b) == Bits(b.Colors[i].b) && Bits(a.Colors[i].a) == Bits(b.Colors[i].a), label + ": color differs.");
                for (int i = 0; i < a.Triangles.Length; i++) Need(a.Triangles[i] == b.Triangles[i], label + ": triangle order differs.");
            }
        }
        static int TriangleIndices(Snapshot[] meshes, string name)
        { foreach (var mesh in meshes) if (mesh.Name == name) return mesh.Triangles.Length; throw new InvalidOperationException("Missing " + name); }

        static Mesh Surface(string name, float height, bool hole, bool sloped, params Rect[] rectangles)
        {
            var vertices = new List<Vector3>(); var triangles = new List<int>();
            void Rect(float left, float right, float bottom, float top)
            {
                int start = vertices.Count;
                foreach (Vector2 point in new[] { new Vector2(left, bottom), new Vector2(right, bottom), new Vector2(left, top), new Vector2(right, top) })
                    vertices.Add(new Vector3(point.x, height + (sloped ? point.x * .03125f + point.y * .0625f : 0), point.y));
                triangles.AddRange(new[] { start, start + 1, start + 2, start + 1, start + 3, start + 2 });
            }
            if (hole)
            {
                Rect(-1, -.25f, -1, 1); Rect(.25f, 1, -1, 1); Rect(-.25f, .25f, -1, -.25f); Rect(-.25f, .25f, .25f, 1);
            }
            else foreach (var rect in rectangles) Rect(rect.xMin, rect.xMax, rect.yMin, rect.yMax);
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(vertices); mesh.SetTriangles(triangles, 0); mesh.RecalculateBounds(); return mesh;
        }
        static List<JObject> Zones(bool open) => new List<JObject>
        {
            new JObject { ["id"] = "probe_nw", ["col"] = 9, ["row"] = 6, ["mode"] = "red", ["gates"] = open ? "es" : "" },
            new JObject { ["id"] = "probe_ne", ["col"] = 10, ["row"] = 6, ["mode"] = "blue", ["gates"] = open ? "ws" : "" },
            new JObject { ["id"] = "probe_sw", ["col"] = 9, ["row"] = 7, ["mode"] = "blue", ["gates"] = open ? "ne" : "" },
            new JObject { ["id"] = "probe_se", ["col"] = 10, ["row"] = 7, ["mode"] = "red", ["gates"] = open ? "nw" : "" }
        };
        static Color ColorOf(string mode) => mode == "red" ? new Color(.75f, .125f, .25f, 1) : new Color(.125f, .5f, .75f, 1);

        static void ClearOverlays(RoaWorldMap3D map)
        {
            GameObject view = Get<GameObject>(map, "_zonesView"); if (view != null) Object.DestroyImmediate(view);
            Set(map, "_zonesView", null);
            var meshes = Get<List<Mesh>>(map, "_meshes"); foreach (var mesh in meshes) if (mesh != null) Object.DestroyImmediate(mesh); meshes.Clear();
            var materials = Get<List<Material>>(map, "_materials"); foreach (var material in materials) if (material != null) Object.DestroyImmediate(material); materials.Clear();
            // The private shared base material persists between passes, but is owned
            // by this synthetic map and removed before its Edit-mode OnDestroy.
        }

        sealed class Source
        {
            public Mesh Mesh; public RoaWorldMapHeightCatalog.Entry Entry;
            public RoaWorldMapHeightCatalog.Binding Binding;
        }
        static Source AddSource(List<Object> owned, List<Source> sources, Dictionary<string, TextAsset> assets, Mesh mesh, string context)
        {
            owned.Add(mesh); var bake = RoaWorldMapMeshHeightIndexBaker.Bake(mesh);
            var asset = new TextAsset(new ReadOnlySpan<byte>(bake.Bytes)) { hideFlags = HideFlags.DontSave }; owned.Add(asset);
            int id = sources.Count + 1; string guid = id.ToString("x32"), key = RoaWorldMapHeightCatalog.IndexResourceKey(guid, id);
            var source = new Source { Mesh = mesh, Entry = RoaWorldMapHeightCatalog.DescribeEntry(mesh, context, guid, id,
                "Assets/UnsavedOverlayParity.asset", bake.GeometryFingerprint, key, bake.Bytes.Length) };
            sources.Add(source); assets.Add(key, asset); return source;
        }
        static void BindSector(RoaWorldMapSectorAppearance sector, bool indexed, Source desktop, Source mobile, params Source[] covers)
        {
            Set(sector, "_sourcesCaptured", true); Set(sector, "_originalDesktopGround", desktop.Mesh); Set(sector, "_originalMobileGround", mobile.Mesh);
            Set(sector, "_originalCovers", Array.ConvertAll(covers, item => item.Mesh));
            Set(sector, "_desktopBinding", indexed ? desktop.Binding : null); Set(sector, "_mobileBinding", indexed ? mobile.Binding : null);
            Set(sector, "_coverBindings", Array.ConvertAll(covers, item => indexed ? item.Binding : null));
            Set(sector, "_bindingRevision", RoaWorldMapHeightCatalog.Revision);
        }
        static void BindExterior(RoaWorldExteriorSurface exterior, bool indexed, Source desktop, Source mobile)
        {
            Set(exterior, "_sourcesCaptured", true); Set(exterior, "_originalDesktopMesh", desktop.Mesh); Set(exterior, "_originalMobileMesh", mobile.Mesh);
            Set(exterior, "_desktopBinding", indexed ? desktop.Binding : null); Set(exterior, "_mobileBinding", indexed ? mobile.Binding : null);
            Set(exterior, "_bindingRevision", RoaWorldMapHeightCatalog.Revision);
        }

        static IEnumerator Execute()
        {
            Scene active = SceneManager.GetActiveScene();
            Object[] selection = Selection.objects; Object activeSelection = Selection.activeObject;
            var previousScenes = new List<(Scene scene, bool dirty)>();
            for (int i = 0; i < SceneManager.sceneCount; i++) { var scene = SceneManager.GetSceneAt(i); previousScenes.Add((scene, scene.isDirty)); }
            Scene temporary = default; GameObject root = null; RoaWorldMap3D map = null;
            var owned = new List<Object>(); IDisposable catalogScope = null;
            // Existing shared-LRU entries are disposable performance state. Keep
            // independently owned readers outside that cache in the leak baseline.
            _report["sharedCacheEntriesClearedBeforeProbe"] = RoaWorldMapHeightCache.Count;
            bool fog = RenderSettings.fog; var ambientMode = RenderSettings.ambientMode; Color ambient = RenderSettings.ambientLight;
            RoaWorldMapHeightCache.Clear();
            int leases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            try
            {
                temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                if (SceneManager.GetActiveScene() != temporary) SceneManager.SetActiveScene(temporary);
                Need(temporary.IsValid() && temporary.isLoaded && SceneManager.GetActiveScene() == temporary,
                    "Owned fixture scene is not loaded/active after creation: " + temporary.name + "; active=" + SceneManager.GetActiveScene().name);
                root = new GameObject("Owned exact overlay fixture") { hideFlags = HideFlags.DontSave };
                Need(root.scene == temporary, "Fixture object was created outside its owned scene.");
                map = root.AddComponent<RoaWorldMap3D>(); Set(map, "_root", root.transform);
                var aHost = new GameObject("SyntheticSectorA"); aHost.transform.SetParent(root.transform, false);
                var a = aHost.AddComponent<RoaWorldMapSectorAppearance>(); a.MapMin = new Vector2(180, 120); a.MapMax = new Vector2(200, 140);
                a.transform.localPosition = new Vector3(0, .75f, 0); a.transform.localScale = new Vector3(1, 1.25f, 1);
                var bHost = new GameObject("SyntheticSectorB"); bHost.transform.SetParent(root.transform, false);
                var b = bHost.AddComponent<RoaWorldMapSectorAppearance>(); b.MapMin = new Vector2(200, 120); b.MapMax = new Vector2(220, 140);
                b.transform.localPosition = new Vector3(0, .25f, 0); b.transform.localScale = new Vector3(1, 1.5f, 1);
                var exteriorHost = new GameObject("SyntheticExterior"); exteriorHost.transform.SetParent(root.transform, false);
                var exterior = exteriorHost.AddComponent<RoaWorldExteriorSurface>();
                var sources = new List<Source>(); var assets = new Dictionary<string, TextAsset>(StringComparer.Ordinal);
                string A(string role) => RoaWorldMapHeightCatalog.SectorContext(a.name, a.MapMin, a.MapMax, role);
                string B(string role) => RoaWorldMapHeightCatalog.SectorContext(b.name, b.MapMin, b.MapMax, role);
                string E(string role) => RoaWorldMapHeightCatalog.ExteriorContext(exterior.name, role);
                Rect full = new Rect(-1, -1, 2, 2), outside = new Rect(-3, -3, 8, 8);
                var ad = AddSource(owned, sources, assets, Surface("A desktop hole", 1, true, true), A(RoaWorldMapHeightCatalog.DesktopRole));
                var am = AddSource(owned, sources, assets, Surface("A mobile hole", 2, true, true), A(RoaWorldMapHeightCatalog.MobileRole));
                var bd = AddSource(owned, sources, assets, Surface("B desktop", 4, false, true, full), B(RoaWorldMapHeightCatalog.DesktopRole));
                var bm = AddSource(owned, sources, assets, Surface("B mobile", 6, false, true, full), B(RoaWorldMapHeightCatalog.MobileRole));
                var upper = AddSource(owned, sources, assets, Surface("Upper cover", 8, false, false, new Rect(-.9f, -.7f, .6f, 1.4f)), A(RoaWorldMapHeightCatalog.CoverRole(0)));
                var lower = AddSource(owned, sources, assets, Surface("Lower overlap cover", 5, false, false, new Rect(-.8f, -.3f, .3f, .6f)), A(RoaWorldMapHeightCatalog.CoverRole(1)));
                var ed = AddSource(owned, sources, assets, Surface("Exterior desktop", -2, false, false, outside), E(RoaWorldMapHeightCatalog.DesktopRole));
                var em = AddSource(owned, sources, assets, Surface("Exterior mobile", -4, false, false, outside), E(RoaWorldMapHeightCatalog.MobileRole));
                a.DesktopGround = ad.Mesh; a.MobileGround = am.Mesh; a.SurfaceCovers = new[] { upper.Mesh, lower.Mesh };
                b.DesktopGround = bd.Mesh; b.MobileGround = bm.Mesh; b.SurfaceCovers = Array.Empty<Mesh>();
                exterior.DesktopMesh = ed.Mesh; exterior.MobileMesh = em.Mesh;
                var entries = new RoaWorldMapHeightCatalog.Entry[sources.Count]; for (int i = 0; i < sources.Count; i++) entries[i] = sources[i].Entry;
                catalogScope = RoaWorldMapHeightCatalog.InstallForProbe(new RoaWorldMapHeightCatalog.Document
                { ScenePath = KromkaLocationSceneCatalog.WorldMapScenePath, SourceSceneFingerprint = new string('a', 64), ProducerFingerprint = new string('b', 64), Entries = entries }, assets);
                foreach (var source in sources)
                { source.Binding = RoaWorldMapHeightCatalog.BindForProbe(source.Mesh, source.Entry.Context); Need(source.Binding != null, "Synthetic binding rejected."); }
                long loads = RoaWorldMapHeightCache.ResourceLoadCount;
                foreach (bool mobile in new[] { false, true })
                {
                    Set(map, "_mobile", mobile); Set(map, "_sectorIndex", null);
                    BindSector(a, false, ad, am, upper, lower); BindSector(b, false, bd, bm); BindExterior(exterior, false, ed, em);
                    long legacyBuilds = RoaWorldMapHeightCache.SamplerBuildCount;
                    map.ShowZones(Zones(true), 20, ColorOf); Snapshot[] reference = Capture(map);
                    Need(Array.Find(reference, item => item.Name == "Fill").Vertices.Length == 4 * 36,
                        "Four-zone reference did not contain all 36 fill vertices per zone.");
                    Need(RoaWorldMapHeightCache.SamplerBuildCount > legacyBuilds, "Synchronous reference did not exercise protected legacy sampling.");
                    Need(Bits(map.ReliefAt(new Vector2(190, 130))) == Bits(mobile ? -4 : -2), "Sector hole did not fall through to actual exterior geometry.");
                    Need(Bits(map.ReliefAt(new Vector2(184, 130))) == Bits(.75f + 8 * 1.25f), "Overlapping covers did not select the highest surface.");
                    ClearOverlays(map); RoaWorldMapHeightCache.Clear();
                    map.ShowZones(Zones(false), 20, ColorOf); Snapshot[] closed = Capture(map);
                    Need(TriangleIndices(reference, "Borders") != TriangleIndices(closed, "Borders"), "Open-border positive control did not change ribbon geometry.");
                    ClearOverlays(map); RoaWorldMapHeightCache.Clear();
                    BindSector(a, true, ad, am, upper, lower); BindSector(b, true, bd, bm); BindExterior(exterior, true, ed, em);
                    long builds = RoaWorldMapHeightCache.SamplerBuildCount, pressure = RoaWorldMapHeightCache.PressureCollectionCount;
                    yield return map.BuildZonesIncrementally(Zones(true), 20, ColorOf);
                    Need(!map.IsBuildingZones && map.HasZones, "Incremental build did not finish cleanly.");
                    Equal(reference, Capture(map), mobile ? "mobile indexed" : "desktop indexed");
                    Need(RoaWorldMapHeightCache.SamplerBuildCount == builds && RoaWorldMapHeightCache.PressureCollectionCount == pressure,
                        "Incremental saved-index path rebuilt a legacy sampler or invoked pressure GC.");
                    ClearOverlays(map);
                    _cancelTarget = map; _forceBudget = true; _cancelledAtYield = false; int injectedBefore = _budgetInjections;
                    yield return map.BuildZonesIncrementally(Zones(true), 20, ColorOf);
                    Need(_cancelledAtYield && _budgetInjections == injectedBefore + 1 && !map.HasZones && !map.IsBuildingZones,
                        "Close at a partial geometry yield published a view or retained its building flag.");
                    Need(RoaWorldMapHeightCache.Count == 0 && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases,
                        "Cancelled build retained cache entries or geometry leases.");
                    _cancelTarget = null; _forceBudget = false;
                    yield return map.BuildZonesIncrementally(Zones(true), 20, ColorOf);
                    Equal(reference, Capture(map), mobile ? "mobile retry" : "desktop retry");
                    ClearOverlays(map);
                    ((JArray)_report["variants"]).Add(new JObject { ["mobileSelector"] = mobile, ["meshCount"] = reference.Length,
                        ["fillVertices"] = Array.Find(reference, item => item.Name == "Fill").Vertices.Length,
                        ["borderVertices"] = Array.Find(reference, item => item.Name == "Borders").Vertices.Length,
                        ["bitwiseVerticesColorsAndTriangles"] = true, ["holeExteriorCoverPositiveControls"] = true,
                        ["openBorderPositiveControl"] = true, ["cancelAtActualCooperativeYield"] = true, ["retryExact"] = true });
                    Write(); yield return null;
                }
                Need(RoaWorldMapHeightCache.ResourceLoadCount == loads, "Synthetic override performed real Resources IO.");
                Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Completed build retained native geometry leases.");
                _report["realResourceLoads"] = 0; _report["budgetExpiryInjections"] = _budgetInjections;
                _report["nativeLeasesAfterBuild"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases - leases;
            }
            finally
            {
                _cancelTarget = null; _forceBudget = false; RoaWorldMapHeightCache.Clear();
                if (map != null)
                {
                    ClearOverlays(map);
                    foreach (string name in new[] { "_overlayMaterial", "_markerMaterial" })
                    { Material material = Get<Material>(map, name); if (material != null) Object.DestroyImmediate(material); Set(map, name, null); }
                    Set(map, "<IsOpen>k__BackingField", false); Set(map, "_root", null);
                }
                if (root != null) Object.DestroyImmediate(root);
                catalogScope?.Dispose(); foreach (Object item in owned) if (item != null) Object.DestroyImmediate(item);
                if (active.IsValid() && active.isLoaded) SceneManager.SetActiveScene(active);
                if (temporary.IsValid() && temporary.isLoaded) EditorSceneManager.CloseScene(temporary, true);
                Selection.objects = selection; Selection.activeObject = activeSelection;
                bool restored = SceneManager.GetActiveScene() == active;
                foreach (var previous in previousScenes) restored &= previous.scene.IsValid() && previous.scene.isLoaded && previous.scene.isDirty == previous.dirty;
                restored &= RenderSettings.fog == fog && RenderSettings.ambientMode == ambientMode
                    && Bits(RenderSettings.ambientLight.r) == Bits(ambient.r) && Bits(RenderSettings.ambientLight.g) == Bits(ambient.g)
                    && Bits(RenderSettings.ambientLight.b) == Bits(ambient.b) && Bits(RenderSettings.ambientLight.a) == Bits(ambient.a);
                _report["restore"] = new JObject { ["previousScenesAndDirtyFlags"] = restored,
                    ["nativeLeasesRestored"] = RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases,
                    ["temporarySceneClosed"] = !temporary.IsValid() || !temporary.isLoaded };
                Need(restored && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases, "Fixture did not restore its scene/environment/native lease state.");
            }
        }
    }
}
#endif
