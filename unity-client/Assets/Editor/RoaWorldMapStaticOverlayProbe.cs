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
    /// <summary>Unsaved legacy-oracle versus saved-overlay assembly; no authored scene or real Resources IO.</summary>
    public static class RoaWorldMapStaticOverlayProbe
    {
        public const string MenuPath = "Realm of Ashes/Check saved world map overlay geometry and server selection (synthetic)";
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static Driver _driver;
        static JObject _report;
        static string _output;
        static double _deadline;
        static bool _forceBudget, _cancelled;
        static int _injections;
        static RoaWorldMap3D _cancelTarget;
        static Action _yieldAction;

        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static FieldInfo Field(Type type, string name)
        {
            var field = type.GetField(name, Fields);
            Need(field != null, "Static-overlay probe contract changed: " + type.Name + "." + name);
            return field;
        }
        static void Set(object target, string name, object value) => Field(target.GetType(), name).SetValue(target, value);
        static T Get<T>(object target, string name) => (T)Field(target.GetType(), name).GetValue(target);
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

        [MenuItem(MenuPath)]
        public static void Run()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && _driver == null, "Static-overlay probe requires idle Edit mode.");
            _output = Path.GetFullPath(Path.Combine("Library", "WorldMapStaticOverlayProbe",
                DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_" + Guid.NewGuid().ToString("N"), "report.json"));
            _report = new JObject { ["status"] = "RUNNING", ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = "Unsaved desktop/mobile fixtures; legacy ShowZones oracle versus saved static blocks selected from current server zones",
                ["exclusions"] = "No actual player build, real Resources IO, production scene mutation, rendering or WebGL performance acceptance",
                ["variants"] = new JArray() };
            _deadline = EditorApplication.timeSinceStartup + 180;
            _forceBudget = _cancelled = false; _cancelTarget = null; _yieldAction = null; _injections = 0;
            _driver = new Driver(Execute()); Write();
            EditorApplication.update += Tick; AssemblyReloadEvents.beforeAssemblyReload += Reload;
            EditorApplication.quitting += Quit; EditorApplication.playModeStateChanged += Play;
        }
        static void Write() { Directory.CreateDirectory(Path.GetDirectoryName(_output)); File.WriteAllText(_output, _report.ToString()); }
        static void Reload() => Abort("Assembly reload requested.");
        static void Quit() => Abort("Editor shutdown requested.");
        static void Play(PlayModeStateChange change) { if (change == PlayModeStateChange.ExitingEditMode) Abort("Play requested."); }
        static void Abort(string reason)
        {
            if (_driver == null) return;
            _report["status"] = "ABORTED"; _report["reason"] = reason; Finish();
        }
        static void Tick()
        {
            try
            {
                Need(EditorApplication.timeSinceStartup < _deadline, "Static-overlay probe exceeded its bounded 180-second deadline.");
                if (_driver.Advance()) return;
                _report["status"] = "PASS"; Finish();
            }
            catch (Exception error)
            {
                _report["status"] = "FAIL"; _report["error"] = error.ToString(); Finish(); Debug.LogException(error);
            }
        }
        static void Finish()
        {
            EditorApplication.update -= Tick; AssemblyReloadEvents.beforeAssemblyReload -= Reload;
            EditorApplication.quitting -= Quit; EditorApplication.playModeStateChanged -= Play;
            var driver = _driver; _driver = null; _cancelTarget = null; _yieldAction = null; _forceBudget = false;
            try { driver?.Dispose(); } catch (Exception error) { _report["status"] = "FAIL"; _report["restoreError"] = error.ToString(); }
            _report["nestedMoveNextCalls"] = driver?.Moves ?? 0; _report["cooperativeNullYields"] = driver?.NullYields ?? 0;
            _report["budgetExpiryInjections"] = _injections; _report["finishedUtc"] = DateTime.UtcNow.ToString("o");
            Write(); Debug.Log("[WORLD MAP STATIC OVERLAY] " + _report["status"] + "; " + _output);
        }
        sealed class Driver : IDisposable
        {
            readonly Stack<IEnumerator> _stack = new Stack<IEnumerator>();
            public long Moves; public int NullYields;
            public Driver(IEnumerator root) { _stack.Push(root); }
            public bool Advance()
            {
                int burst = 0;
                while (_stack.Count > 0)
                {
                    Need(++burst < 100000 && ++Moves < 2000000, "Static-overlay iterator exceeded its bounded operation count.");
                    var iterator = _stack.Peek(); Before(iterator);
                    if (!iterator.MoveNext()) { _stack.Pop(); (iterator as IDisposable)?.Dispose(); continue; }
                    if (iterator.Current is IEnumerator nested) { _stack.Push(nested); Need(_stack.Count < 32, "Unexpected iterator recursion."); continue; }
                    Need(iterator.Current == null, "Synthetic probe requested real IO or an unsupported yield.");
                    NullYields++; OnYield(); return true;
                }
                return false;
            }
            public void Dispose()
            {
                Exception failure = null;
                while (_stack.Count > 0) try { (_stack.Pop() as IDisposable)?.Dispose(); } catch (Exception error) { failure = failure ?? error; }
                if (failure != null) throw failure;
            }
        }
        static void Before(IEnumerator iterator)
        {
            if (!_forceBudget) return;
            foreach (var field in iterator.GetType().GetFields(Fields))
            {
                if (field.FieldType.Name != "OverlayBuildBudget") continue;
                object budget = field.GetValue(iterator); if (budget == null) continue;
                Set(budget, "_started", Time.realtimeSinceStartupAsDouble - 1);
                _forceBudget = false; _injections++; return;
            }
        }
        static void OnYield()
        {
            var action = _yieldAction; _yieldAction = null; action?.Invoke();
            if (_cancelTarget == null || _cancelled) return;
            Need(_injections > 0 && _cancelTarget.IsBuildingZones && !_cancelTarget.HasZones,
                "Cancellation did not reach an actual partial static-build budget yield.");
            Set(_cancelTarget, "_savedFog", RenderSettings.fog);
            Set(_cancelTarget, "_savedAmbientMode", RenderSettings.ambientMode);
            Set(_cancelTarget, "_savedAmbient", RenderSettings.ambientLight);
            Set(_cancelTarget, "<IsOpen>k__BackingField", true);
            _cancelTarget.Close(); _cancelled = true;
        }

        sealed class Snapshot
        {
            public string Name; public Vector3[] Vertices; public Color[] Colors; public int[] Indices;
        }
        static Snapshot[] Capture(RoaWorldMap3D map)
        {
            var view = Get<GameObject>(map, "_zonesView"); Need(view != null, "No complete overlay view was published.");
            var filters = view.GetComponentsInChildren<MeshFilter>(); Need(filters.Length == 2, "Expected fill and border meshes.");
            var result = new Snapshot[filters.Length];
            for (int i = 0; i < filters.Length; i++)
            {
                Mesh mesh = filters[i].sharedMesh; Need(mesh != null, "Published overlay has no mesh.");
                result[i] = new Snapshot { Name = filters[i].name, Vertices = mesh.vertices, Colors = mesh.colors, Indices = mesh.triangles };
            }
            Array.Sort(result, (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name)); return result;
        }
        static void Equal(Snapshot[] expected, Snapshot[] actual, string label)
        {
            Need(expected.Length == actual.Length, label + ": mesh count differs.");
            for (int m = 0; m < expected.Length; m++)
            {
                var a = expected[m]; var b = actual[m];
                Need(a.Name == b.Name && a.Vertices.Length == b.Vertices.Length && a.Colors.Length == b.Colors.Length
                    && a.Indices.Length == b.Indices.Length, label + ": mesh layout differs: " + a.Name);
                for (int i = 0; i < a.Vertices.Length; i++)
                    Need(Bits(a.Vertices[i].x) == Bits(b.Vertices[i].x) && Bits(a.Vertices[i].y) == Bits(b.Vertices[i].y)
                        && Bits(a.Vertices[i].z) == Bits(b.Vertices[i].z), label + ": vertex differs: " + a.Name + " #" + i);
                for (int i = 0; i < a.Colors.Length; i++)
                    Need(Bits(a.Colors[i].r) == Bits(b.Colors[i].r) && Bits(a.Colors[i].g) == Bits(b.Colors[i].g)
                        && Bits(a.Colors[i].b) == Bits(b.Colors[i].b) && Bits(a.Colors[i].a) == Bits(b.Colors[i].a), label + ": color differs.");
                for (int i = 0; i < a.Indices.Length; i++) Need(a.Indices[i] == b.Indices[i], label + ": index order differs.");
            }
        }
        static void ClearOverlays(RoaWorldMap3D map)
        {
            var view = Get<GameObject>(map, "_zonesView"); if (view != null) Object.DestroyImmediate(view);
            Set(map, "_zonesView", null);
            var meshes = Get<List<Mesh>>(map, "_meshes"); foreach (var mesh in meshes) if (mesh != null) Object.DestroyImmediate(mesh); meshes.Clear();
            var materials = Get<List<Material>>(map, "_materials"); foreach (var material in materials) if (material != null) Object.DestroyImmediate(material); materials.Clear();
        }
        readonly struct HeightCounters
        {
            readonly long _builds, _gc, _loads, _fallbacks, _opens;
            public HeightCounters(bool capture)
            {
                _builds = RoaWorldMapHeightCache.SamplerBuildCount; _gc = RoaWorldMapHeightCache.PressureCollectionCount;
                _loads = RoaWorldMapHeightCache.ResourceLoadCount; _fallbacks = RoaWorldMapHeightCache.FallbackQueryCount;
                _opens = RoaWorldMapHeightCache.IndexedOpenCount;
            }
            public void Unchanged(string label)
            {
                Need(_builds == RoaWorldMapHeightCache.SamplerBuildCount && _gc == RoaWorldMapHeightCache.PressureCollectionCount
                    && _loads == RoaWorldMapHeightCache.ResourceLoadCount && _fallbacks == RoaWorldMapHeightCache.FallbackQueryCount
                    && _opens == RoaWorldMapHeightCache.IndexedOpenCount, label + ": saved geometry assembly read/built a height sampler or triggered pressure GC/IO.");
            }
        }

        static readonly Vector2Int[] Coordinates = { new Vector2Int(9, 6), new Vector2Int(10, 6), new Vector2Int(9, 7), new Vector2Int(10, 7) };
        static string Gates(int mask)
        {
            string result = ""; const string sides = "nwes";
            for (int i = 0; i < 4; i++) if ((mask & (1 << i)) != 0) result += sides[i];
            return result;
        }
        static List<JObject> Zones(int mask, int topology, bool reverse, bool duplicate = false)
        {
            var zones = new List<JObject>();
            for (int i = 0; i < Coordinates.Length; i++)
            {
                if (topology == 1 && i == 1 || topology == 2 && i != 0 && i != 3) continue;
                zones.Add(new JObject { ["id"] = "static_probe_" + i, ["col"] = Coordinates[i].x, ["row"] = Coordinates[i].y,
                    ["mode"] = i % 2 == 0 ? "red" : "blue", ["gates"] = Gates(mask) });
            }
            if (duplicate) zones.Add(new JObject { ["id"] = "static_probe_duplicate", ["col"] = 9, ["row"] = 6, ["mode"] = "blue", ["gates"] = Gates(mask ^ 15) });
            if (reverse) zones.Reverse(); return zones;
        }
        static Color ColorOf(string mode) => mode == "red" ? new Color(.75f, .125f, .25f, .9f) : new Color(.125f, .5f, .75f, .4f);
        static Color Recolored(string mode) => mode == "red" ? new Color(.2f, .8f, .3f, .1f) : new Color(.9f, .3f, .1f, .7f);
        static Mesh Surface(string name, float height, bool hole, bool sloped, params Rect[] rectangles)
        {
            var vertices = new List<Vector3>(); var indices = new List<int>();
            void Rectangle(float left, float right, float bottom, float top)
            {
                int first = vertices.Count;
                foreach (var point in new[] { new Vector2(left, bottom), new Vector2(right, bottom), new Vector2(left, top), new Vector2(right, top) })
                    vertices.Add(new Vector3(point.x, height + (sloped ? point.x * .03125f + point.y * .0625f : 0), point.y));
                indices.AddRange(new[] { first, first + 1, first + 2, first + 1, first + 3, first + 2 });
            }
            if (hole)
            {
                Rectangle(-1, -.25f, -1, 1); Rectangle(.25f, 1, -1, 1);
                Rectangle(-.25f, .25f, -1, -.25f); Rectangle(-.25f, .25f, .25f, 1);
            }
            else foreach (var rect in rectangles) Rectangle(rect.xMin, rect.xMax, rect.yMin, rect.yMax);
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(vertices); mesh.SetTriangles(indices, 0); mesh.RecalculateBounds(); return mesh;
        }
        sealed class Source
        {
            public Mesh Mesh; public RoaWorldMapHeightCatalog.Entry Entry; public RoaWorldMapHeightCatalog.Binding Binding;
        }
        static Source AddSource(List<Object> owned, List<Source> sources, Dictionary<string, TextAsset> assets, Mesh mesh, string context)
        {
            owned.Add(mesh); var bake = RoaWorldMapMeshHeightIndexBaker.Bake(mesh);
            var asset = new TextAsset(new ReadOnlySpan<byte>(bake.Bytes)) { hideFlags = HideFlags.DontSave }; owned.Add(asset);
            int id = sources.Count + 1; string guid = id.ToString("x32"), key = RoaWorldMapHeightCatalog.IndexResourceKey(guid, id);
            var source = new Source { Mesh = mesh, Entry = RoaWorldMapHeightCatalog.DescribeEntry(mesh, context, guid, id,
                "Assets/UnsavedStaticOverlayProbe.asset", bake.GeometryFingerprint, key, bake.Bytes.Length) };
            sources.Add(source); assets.Add(key, asset); return source;
        }
        static void BindSector(RoaWorldMapSectorAppearance sector, bool indexed, Source desktop, Source mobile, params Source[] covers)
        {
            Set(sector, "_sourcesCaptured", true); Set(sector, "_originalDesktopGround", desktop.Mesh); Set(sector, "_originalMobileGround", mobile.Mesh);
            Set(sector, "_originalCovers", Array.ConvertAll(covers, source => source.Mesh));
            Set(sector, "_desktopBinding", indexed ? desktop.Binding : null); Set(sector, "_mobileBinding", indexed ? mobile.Binding : null);
            Set(sector, "_coverBindings", Array.ConvertAll(covers, source => indexed ? source.Binding : null));
            Set(sector, "_bindingRevision", RoaWorldMapHeightCatalog.Revision);
        }
        static void BindExterior(RoaWorldExteriorSurface exterior, bool indexed, Source desktop, Source mobile)
        {
            Set(exterior, "_sourcesCaptured", true); Set(exterior, "_originalDesktopMesh", desktop.Mesh); Set(exterior, "_originalMobileMesh", mobile.Mesh);
            Set(exterior, "_desktopBinding", indexed ? desktop.Binding : null); Set(exterior, "_mobileBinding", indexed ? mobile.Binding : null);
            Set(exterior, "_bindingRevision", RoaWorldMapHeightCatalog.Revision);
        }
        static Snapshot[] Oracle(RoaWorldMap3D map, List<JObject> zones, Func<string, Color> colors, Action<bool> bind)
        {
            ClearOverlays(map); bind(false); RoaWorldMapHeightCache.Clear();
            long builds = RoaWorldMapHeightCache.SamplerBuildCount;
            map.ShowZones(zones, 20, colors); var result = Capture(map);
            Need(RoaWorldMapHeightCache.SamplerBuildCount > builds, "Legacy oracle did not exercise the CPU height sampler.");
            ClearOverlays(map); bind(true); RoaWorldMapHeightCache.Clear(); return result;
        }
        static IEnumerator StaticCase(RoaWorldMap3D map, RoaWorldMapStaticOverlay data, List<JObject> zones,
            Func<string, Color> colors, Snapshot[] expected, string label, bool refresh = false)
        {
            map.SetStaticOverlayForProbe(data); RoaWorldMapHeightCache.Clear(); var counters = new HeightCounters(true);
            long before = map.StaticOverlayBuildCount;
            if (refresh) yield return map.RefreshZonesIncrementally(zones, 20, colors);
            else yield return map.BuildZonesIncrementally(zones, 20, colors);
            Need(!map.IsBuildingZones && map.HasZones && map.StaticOverlayBuildCount == before + 1,
                label + ": did not assemble the saved geometry path: " + map.LastStaticOverlayIssue);
            counters.Unchanged(label); Equal(expected, Capture(map), label);
        }
        static IEnumerator RejectionCase(RoaWorldMap3D map, RoaWorldMapStaticOverlay data, List<JObject> zones,
            Snapshot[] expected, string label)
        {
            ClearOverlays(map); map.SetStaticOverlayForProbe(data); long before = map.StaticOverlayBuildCount;
            yield return map.BuildZonesIncrementally(zones, 20, ColorOf);
            Need(!map.IsBuildingZones && map.HasZones && map.StaticOverlayBuildCount == before && !string.IsNullOrEmpty(map.LastStaticOverlayIssue),
                label + ": incompatible saved data was accepted or fallback was not diagnosed.");
            Equal(expected, Capture(map), label + " legacy fallback"); ClearOverlays(map);
        }

        static IEnumerator Execute()
        {
            Scene active = SceneManager.GetActiveScene(); var selection = Selection.objects; Object activeSelection = Selection.activeObject;
            var previous = new List<(Scene scene, bool dirty)>();
            for (int i = 0; i < SceneManager.sceneCount; i++) { var scene = SceneManager.GetSceneAt(i); previous.Add((scene, scene.isDirty)); }
            RoaWorldMapHeightCache.Clear(); int leases = RoaWorldMapMeshHeightIndex.LiveGeometryLeases;
            Scene temporary = default; GameObject root = null; RoaWorldMap3D map = null; IDisposable scope = null;
            var owned = new List<Object>();
            try
            {
                temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                if (SceneManager.GetActiveScene() != temporary) SceneManager.SetActiveScene(temporary);
                Need(temporary.IsValid() && temporary.isLoaded && SceneManager.GetActiveScene() == temporary,
                    "Could not activate the owned fixture scene.");
                root = new GameObject("Owned saved-overlay fixture") { hideFlags = HideFlags.DontSave };
                Need(root.scene == temporary, "Owned fixture was created in another scene.");
                map = root.AddComponent<RoaWorldMap3D>(); Set(map, "_root", root.transform); map.SetWorldSize(380, 300);
                var aHost = new GameObject("StaticSectorA"); aHost.transform.SetParent(root.transform, false);
                var a = aHost.AddComponent<RoaWorldMapSectorAppearance>(); a.MapMin = new Vector2(180, 120); a.MapMax = new Vector2(200, 140);
                a.transform.localPosition = new Vector3(0, .75f, 0); a.transform.localScale = new Vector3(1, 1.25f, 1);
                var bHost = new GameObject("StaticSectorB"); bHost.transform.SetParent(root.transform, false);
                var b = bHost.AddComponent<RoaWorldMapSectorAppearance>(); b.MapMin = new Vector2(200, 120); b.MapMax = new Vector2(220, 140);
                b.transform.localPosition = new Vector3(0, .25f, 0); b.transform.localScale = new Vector3(1, 1.5f, 1);
                var exteriorHost = new GameObject("StaticExterior"); exteriorHost.transform.SetParent(root.transform, false);
                var exterior = exteriorHost.AddComponent<RoaWorldExteriorSurface>();
                var sources = new List<Source>(); var assets = new Dictionary<string, TextAsset>(StringComparer.Ordinal);
                string A(string role) => RoaWorldMapHeightCatalog.SectorContext(a.name, a.MapMin, a.MapMax, role);
                string B(string role) => RoaWorldMapHeightCatalog.SectorContext(b.name, b.MapMin, b.MapMax, role);
                string E(string role) => RoaWorldMapHeightCatalog.ExteriorContext(exterior.name, role);
                var full = new Rect(-1, -1, 2, 2); var outside = new Rect(-3, -3, 8, 8);
                var ad = AddSource(owned, sources, assets, Surface("Static A desktop", 1, true, true), A(RoaWorldMapHeightCatalog.DesktopRole));
                var am = AddSource(owned, sources, assets, Surface("Static A mobile", 2, true, true), A(RoaWorldMapHeightCatalog.MobileRole));
                var bd = AddSource(owned, sources, assets, Surface("Static B desktop", 4, false, true, full), B(RoaWorldMapHeightCatalog.DesktopRole));
                var bm = AddSource(owned, sources, assets, Surface("Static B mobile", 6, false, true, full), B(RoaWorldMapHeightCatalog.MobileRole));
                var upper = AddSource(owned, sources, assets, Surface("Static upper cover", 8, false, false, new Rect(-.9f, -.7f, .6f, 1.4f)), A(RoaWorldMapHeightCatalog.CoverRole(0)));
                var lower = AddSource(owned, sources, assets, Surface("Static lower cover", 5, false, false, new Rect(-.8f, -.3f, .3f, .6f)), A(RoaWorldMapHeightCatalog.CoverRole(1)));
                var ed = AddSource(owned, sources, assets, Surface("Static exterior desktop", -2, false, false, outside), E(RoaWorldMapHeightCatalog.DesktopRole));
                var em = AddSource(owned, sources, assets, Surface("Static exterior mobile", -4, false, false, outside), E(RoaWorldMapHeightCatalog.MobileRole));
                a.DesktopGround = ad.Mesh; a.MobileGround = am.Mesh; a.SurfaceCovers = new[] { upper.Mesh, lower.Mesh };
                b.DesktopGround = bd.Mesh; b.MobileGround = bm.Mesh; b.SurfaceCovers = Array.Empty<Mesh>();
                exterior.DesktopMesh = ed.Mesh; exterior.MobileMesh = em.Mesh;
                var entries = new RoaWorldMapHeightCatalog.Entry[sources.Count]; for (int i = 0; i < sources.Count; i++) entries[i] = sources[i].Entry;
                scope = RoaWorldMapHeightCatalog.InstallForProbe(new RoaWorldMapHeightCatalog.Document
                { ScenePath = KromkaLocationSceneCatalog.WorldMapScenePath, SourceSceneFingerprint = new string('a', 64), ProducerFingerprint = new string('b', 64), Entries = entries }, assets);
                foreach (var source in sources)
                { source.Binding = RoaWorldMapHeightCatalog.BindForProbe(source.Mesh, source.Entry.Context); Need(source.Binding != null, "Synthetic height binding failed."); }
                void Bind(bool indexed) { BindSector(a, indexed, ad, am, upper, lower); BindSector(b, indexed, bd, bm); BindExterior(exterior, indexed, ed, em); }
                long resourceLoads = RoaWorldMapHeightCache.ResourceLoadCount;
                foreach (bool mobile in new[] { false, true })
                {
                    Bind(true); map.PrepareStaticOverlayAuthoring(root.transform, mobile, 380, 300, null);
                    var data = RoaWorldMapStaticOverlayAuthoring.CreateForProbe(map, Coordinates, 20, mobile); owned.Add(data);
                    Need(data != null, "Synthetic saved overlay authoring returned no data.");
                    Need(data.Validate(out string validReason), "Synthetic saved overlay is invalid: " + validReason);
                    int cases = 0;
                    for (int mask = 0; mask < 16; mask++) for (int topology = 0; topology < 3; topology++) foreach (bool reverse in new[] { false, true })
                    {
                        var zones = Zones(mask, topology, reverse); Func<string, Color> colors = ColorOf;
                        if ((mask & 1) != 0) colors = Recolored;
                        var expected = Oracle(map, zones, colors, Bind);
                        Need(Bits(map.ReliefAt(new Vector2(190, 130))) == Bits(mobile ? -4f : -2f), "Hole/exterior positive control changed.");
                        Need(Bits(map.ReliefAt(new Vector2(184, 130))) == Bits(.75f + 8 * 1.25f), "Highest-cover positive control changed.");
                        RoaWorldMapHeightCache.Clear();
                        yield return StaticCase(map, data, zones, colors, expected, (mobile ? "mobile" : "desktop") + " mask " + mask + " topology " + topology + " reverse " + reverse);
                        cases++; ClearOverlays(map);
                    }
                    var normal = Zones(15, 0, false); var normalExpected = Oracle(map, normal, ColorOf, Bind);
                    yield return StaticCase(map, data, normal, ColorOf, normalExpected, "initial dynamic state");
                    var update = Zones(0, 1, true); var updateExpected = Oracle(map, update, Recolored, Bind);
                    yield return StaticCase(map, data, normal, ColorOf, normalExpected, "refresh initial state");
                    yield return StaticCase(map, data, update, Recolored, updateExpected, "current color/gates/topology refresh", true);
                    ClearOverlays(map);

                    var duplicate = Zones(9, 0, true, true); var duplicateExpected = Oracle(map, duplicate, ColorOf, Bind);
                    map.SetStaticOverlayForProbe(data); long duplicateBefore = map.StaticOverlayBuildCount;
                    yield return map.BuildZonesIncrementally(duplicate, 20, ColorOf); Equal(duplicateExpected, Capture(map), "duplicate cell payload");
                    Need(map.StaticOverlayBuildCount == duplicateBefore + 1 || !string.IsNullOrEmpty(map.LastStaticOverlayIssue),
                        "Duplicate payload neither used saved blocks nor diagnosed its fallback."); ClearOverlays(map);

                    var bad = Object.Instantiate(data); owned.Add(bad); bad.Indices = (int[])bad.Indices.Clone(); bad.Indices[0] = bad.Vertices.Length + 1;
                    Need(!bad.Validate(out _), "Out-of-range saved triangle index was accepted.");
                    yield return RejectionCase(map, bad, normal, normalExpected, "invalid index");
                    bad = Object.Instantiate(data); owned.Add(bad); bad.Cells[0].Fill.VertexStart = bad.Vertices.Length;
                    Need(!bad.Validate(out _), "Out-of-range saved vertex block was accepted.");
                    yield return RejectionCase(map, bad, normal, normalExpected, "invalid range");
                    bad = Object.Instantiate(data); owned.Add(bad); bad.Mobile = !mobile;
                    yield return RejectionCase(map, bad, normal, normalExpected, "wrong role");
                    bad = Object.Instantiate(data); owned.Add(bad); bad.WorldWidth += 1;
                    yield return RejectionCase(map, bad, normal, normalExpected, "wrong map size");
                    bad = Object.Instantiate(data); owned.Add(bad); bad.InputsFingerprint = "not-a-sha256";
                    Need(!bad.Validate(out _), "Malformed static-overlay input fingerprint was accepted.");
                    yield return RejectionCase(map, bad, normal, normalExpected, "malformed input fingerprint");
                    bad = RoaWorldMapStaticOverlayAuthoring.CreateForProbe(map,
                        new[] { Coordinates[0], Coordinates[1], Coordinates[2] }, 20, mobile); owned.Add(bad);
                    Need(bad.Validate(out _), "Missing-cell fixture must otherwise be a valid saved overlay.");
                    yield return RejectionCase(map, bad, normal, normalExpected, "missing requested cell");

                    Vector3 oldPosition = a.transform.localPosition;
                    try
                    {
                        a.transform.localPosition = oldPosition + Vector3.up * .125f;
                        var changedExpected = Oracle(map, normal, ColorOf, Bind);
                        yield return RejectionCase(map, data, normal, changedExpected, "changed source placement");
                    }
                    finally { a.transform.localPosition = oldPosition; }
                    Bind(true); ClearOverlays(map); map.SetStaticOverlayForProbe(data); RoaWorldMapHeightCache.Clear();
                    int injectionsBefore = _injections; long cancelledBefore = map.StaticOverlayBuildCount; var cancelCounters = new HeightCounters(true);
                    _cancelTarget = map; _forceBudget = true; _cancelled = false;
                    yield return map.BuildZonesIncrementally(normal, 20, ColorOf);
                    Need(_cancelled && _injections == injectionsBefore + 1 && !map.HasZones && !map.IsBuildingZones
                        && map.StaticOverlayBuildCount == cancelledBefore, "Close during a static budget yield published partial geometry.");
                    cancelCounters.Unchanged("cancelled static build"); _cancelTarget = null; _forceBudget = false;
                    yield return StaticCase(map, data, normal, ColorOf, normalExpected, "cancel/retry");

                    // A is already visible. Suspend B at an actual static-cell budget
                    // yield, then advance a real A refresh once while B is building.
                    // A must invalidate B even though A's signature matches the view.
                    IEnumerator returnToA = null;
                    GameObject visibleA = Get<GameObject>(map, "_zonesView");
                    long raceBuilds = map.StaticOverlayBuildCount; int raceInjections = _injections;
                    var raceCounters = new HeightCounters(true);
                    try
                    {
                        _forceBudget = true;
                        _yieldAction = () =>
                        {
                            Need(_injections == raceInjections + 1 && map.IsBuildingZones && map.HasZones,
                                "A-B-A control did not reach a real partial replacement budget yield.");
                            returnToA = map.RefreshZonesIncrementally(normal, 20, ColorOf);
                            Need(returnToA.MoveNext() && returnToA.Current == null,
                                "A refresh returned before invalidating the in-flight B replacement.");
                        };
                        yield return map.RefreshZonesIncrementally(update, 20, Recolored);
                        Need(returnToA != null, "A-B-A cancellation injection was not exercised.");
                        yield return returnToA; returnToA = null;
                        Need(!map.IsBuildingZones && ReferenceEquals(Get<GameObject>(map, "_zonesView"), visibleA)
                            && map.StaticOverlayBuildCount == raceBuilds, "An obsolete B replacement published after the server returned to A.");
                        Equal(normalExpected, Capture(map), "A-B-A latest authoritative payload");
                        raceCounters.Unchanged("A-B-A cancellation");
                    }
                    finally { _yieldAction = null; _forceBudget = false; (returnToA as IDisposable)?.Dispose(); }
                    ClearOverlays(map);
                    ((JArray)_report["variants"]).Add(new JObject { ["mobile"] = mobile, ["gateTopologyOrderColorCases"] = cases,
                        ["fullBitwiseMeshParity"] = true, ["dynamicRefresh"] = true, ["duplicatePayloadParity"] = true,
                        ["invalidAndStaleFallbackParity"] = true, ["cancelAtActualBudgetYield"] = true, ["retryExact"] = true,
                        ["aToBToARetainsCurrentView"] = true });
                    Write(); yield return null;
                }
                Need(RoaWorldMapHeightCache.ResourceLoadCount == resourceLoads, "Synthetic fixture performed real height Resources IO.");
                _report["realHeightResourceLoads"] = 0;
            }
            finally
            {
                _cancelTarget = null; _yieldAction = null; _forceBudget = false; RoaWorldMapHeightCache.Clear();
                if (map != null)
                {
                    map.SetStaticOverlayForProbe(null); ClearOverlays(map);
                    foreach (string field in new[] { "_overlayMaterial", "_markerMaterial" })
                    { var material = Get<Material>(map, field); if (material != null) Object.DestroyImmediate(material); Set(map, field, null); }
                    Set(map, "<IsOpen>k__BackingField", false); Set(map, "_root", null);
                }
                if (root != null) Object.DestroyImmediate(root);
                scope?.Dispose(); foreach (var item in owned) if (item != null) Object.DestroyImmediate(item);
                if (active.IsValid() && active.isLoaded) SceneManager.SetActiveScene(active);
                if (temporary.IsValid() && temporary.isLoaded) EditorSceneManager.CloseScene(temporary, true);
                Selection.objects = selection; Selection.activeObject = activeSelection;
                bool restored = SceneManager.GetActiveScene() == active;
                foreach (var before in previous) restored &= before.scene.IsValid() && before.scene.isLoaded && before.scene.isDirty == before.dirty;
                bool native = RoaWorldMapMeshHeightIndex.LiveGeometryLeases == leases;
                _report["restore"] = new JObject { ["previousScenesAndDirtyFlags"] = restored, ["nativeLeases"] = native,
                    ["temporarySceneClosed"] = !temporary.IsValid() || !temporary.isLoaded };
                Need(restored && native, "Static-overlay fixture did not restore scene/native state.");
            }
        }
    }
}
#endif
