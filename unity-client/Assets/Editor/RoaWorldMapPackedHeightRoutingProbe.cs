#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// <summary>Actual native IO followed by the production components and map readiness state machine.</summary>
    public static class RoaWorldMapPackedHeightRoutingProbe
    {
        const string Key = "Roa.WorldMapPackedHeightRoutingProbe";
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly Stack<IEnumerator> Work = new Stack<IEnumerator>();
        static readonly List<Object> Owned = new List<Object>();
        static Scene _preview;
        static Scene[] _scenes;
        static bool[] _dirty;
        static Object[] _selection;
        static Object _activeSelection;
        static IDisposable _sourceScope;
        static RoaWorldMap3D _map;
        static string _assets, _bundles, _output, _previousRoot;
        static JObject _report;
        static bool _running, _cleaning, _locked;
        static bool _thenCache;
        static double _deadline;
        static readonly Dictionary<string, string> Preserved = new Dictionary<string, string>();
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
        static string Hash(string path)
        {
            if (!File.Exists(path)) return null;
            using var sha = System.Security.Cryptography.SHA256.Create(); using var stream = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        static void Set(object owner, string name, object value) => owner.GetType().GetField(name, Hidden).SetValue(owner, value);
        static object Call(object owner, string name, params object[] args) => owner.GetType().GetMethod(name, Hidden).Invoke(owner, args);
        static T Keep<T>(T value) where T : Object { Owned.Add(value); return value; }
        static GameObject Host(string name, Transform parent = null)
        {
            var go = Keep(new GameObject(name)); SceneManager.MoveGameObjectToScene(go, _preview);
            go.SetActive(false); if (parent != null) go.transform.SetParent(parent, false); return go;
        }
        static Mesh Surface(string name, float y, bool hole)
        {
            var mesh = Keep(new Mesh { name = name });
            mesh.vertices = new[] { new Vector3(0,y,0), new Vector3(2,y+.2f,0), new Vector3(0,y+.4f,2), new Vector3(2,y+.6f,2) };
            mesh.triangles = hole ? new[] { 0,2,1 } : new[] { 0,2,1,1,2,3 }; mesh.RecalculateBounds(); return mesh;
        }
        static TextAsset Text(byte[] bytes) => Keep(new TextAsset(new ReadOnlySpan<byte>(bytes)));
        static void Write()
        {
            File.WriteAllText(_output, _report.ToString() + "\n");
            File.WriteAllText("Logs/game-quality-goal/world-map-packed-height-routing-current.json", _report.ToString() + "\n");
        }
        static void Row(string name, JObject detail = null)
        {
            var row = detail ?? new JObject(); row["case"] = name; row["outcome"] = "PASS";
            ((JArray)_report["cases"]).Add(row); Write();
        }
        [MenuItem("Realm of Ashes/World map packed picking/Check component routing (isolated native)")]
        public static void Run()
        {
            Need(!_running && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling
                && !BuildPipeline.isBuildingPlayer && EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64,
                "Packed routing probe requires idle Windows Edit mode (-buildTarget Win64).");
            Need(RoaWorldMapPackedHeightCache.AccountedBytes == 0 && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 0,
                "Do not replace another owner's packed cache.");
            string id = Guid.NewGuid().ToString("N");
            _assets = "Assets/Art/Kromka/PackedMapHeights/RoutingProbe_" + id;
            _bundles = Path.GetFullPath("Library/PackedHeightRoutingProbe_" + id);
            string reports = "Logs/game-quality-goal/packed-height-routing-probe-" + id; Directory.CreateDirectory(reports);
            _output = reports + "/report.json";
            _scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
            _dirty = _scenes.Select(scene => scene.isDirty).ToArray(); _selection = Selection.objects; _activeSelection = Selection.activeObject;
            _previousRoot = RoaWorldMapPackedHeightCache.BundleRootForProbe;
            Preserved.Clear();
            foreach (string path in new[] { KromkaLocationSceneCatalog.WorldMapScenePath, RoaWorldMapHeightCatalog.CatalogAssetPath,
                RoaWorldMapPackedHeightCatalog.CatalogAssetPath, "Assets/Art/Kromka/PackedMapHeights/publication.json" }) Preserved.Add(path, Hash(path));
            _report = new JObject { ["status"] = "RUNNING", ["runId"] = id, ["startedUtc"] = DateTime.UtcNow.ToString("o"),
                ["scope"] = "Three synthetic exact native bundles, actual sector/exterior/map preparation and static-overlay fingerprint",
                ["cases"] = new JArray(), ["webGlOrProductionSceneVerified"] = false, ["visualAcceptance"] = false };
            _preview = EditorSceneManager.NewPreviewScene(); _running = true; _cleaning = false;
            SessionState.SetBool(Key, true); EditorApplication.LockReloadAssemblies(); _locked = true;
            _deadline = EditorApplication.timeSinceStartup + 180; Work.Push(Exercise()); Write();
            EditorApplication.update += Tick;
        }
        public static void RunCombined()
        {
            Need(!_running, "A packed routing probe is already active.");
            _thenCache = true; Run();
        }
        static void Tick()
        {
            try
            {
                if (_cleaning) { Cleanup(); return; }
                Need(EditorApplication.timeSinceStartup < _deadline, "Packed routing probe timed out.");
                int burst = 0;
                while (Work.Count > 0)
                {
                    Need(++burst < 10000, "Unbounded routing fixture work."); var iterator = Work.Peek();
                    if (!iterator.MoveNext()) { Work.Pop(); (iterator as IDisposable)?.Dispose(); continue; }
                    if (iterator.Current is IEnumerator nested) { Work.Push(nested); continue; }
                    Need(iterator.Current == null, "Unsupported fixture yield."); return;
                }
                BeginCleanup("PASS");
            }
            catch (Exception error) { BeginCleanup("FAIL", error.ToString()); Debug.LogException(error); }
        }
        static void BeginCleanup(string status, string error = null)
        {
            if (_cleaning) return;
            _report["status"] = status; if (error != null) _report["error"] = error;
            while (Work.Count > 0) (Work.Pop() as IDisposable)?.Dispose();
            if (_map != null) Object.DestroyImmediate(_map.gameObject); _map = null;
            RoaWorldMapPackedHeightCache.Clear(); RoaWorldMapHeightCache.Clear();
            _cleaning = true; _deadline = EditorApplication.timeSinceStartup + 30; Write();
        }
        static void Cleanup()
        {
            if (RoaWorldMapPackedHeightCache.AccountedBytes != 0 || RoaWorldMapPackedHeightCache.PendingLoads != 0 || RoaWorldMapPackedHeightCache.PendingUnloads != 0)
            {
                if (EditorApplication.timeSinceStartup < _deadline) return;
                _report["status"] = "FAIL"; _report["cleanupError"] = "Packed routing native callbacks did not drain; fixture retained.";
                Finish(); return;
            }
            try
            {
                Need(RoaWorldMapPackedHeightIndex.LiveReaders == 0 && RoaWorldMapMeshHeightIndex.LiveGeometryLeases == 0
                    && RoaWorldMapPackedHeightCache.ResidentOwnerCount == 0, "Routing fixture leaked a reader/lease.");
                Need(!AssetBundle.GetAllLoadedAssetBundles().Any(bundle => bundle.name.StartsWith("routing_", StringComparison.Ordinal)), "Fixture bundle remained loaded.");
                _sourceScope?.Dispose(); _sourceScope = null; RoaWorldMapPackedHeightCatalog.Reload();
                RoaWorldMapPackedHeightCache.BundleRootForProbe = _previousRoot;
                for (int i = Owned.Count - 1; i >= 0; i--) if (Owned[i] != null) Object.DestroyImmediate(Owned[i]); Owned.Clear();
                if (_preview.IsValid()) EditorSceneManager.ClosePreviewScene(_preview);
                if (AssetDatabase.IsValidFolder(_assets)) Need(AssetDatabase.DeleteAsset(_assets), "Fixture asset cleanup failed.");
                string approved = Path.GetFullPath("Library/PackedHeightRoutingProbe_");
                Need(_bundles.StartsWith(approved, StringComparison.OrdinalIgnoreCase), "Unsafe fixture bundle cleanup.");
                if (Directory.Exists(_bundles)) Directory.Delete(_bundles, true);
                foreach (var pair in Preserved) Need(Hash(pair.Key) == pair.Value, "Published source changed: " + pair.Key);
                Need(SceneManager.sceneCount == _scenes.Length, "Normal scene count changed.");
                for (int i = 0; i < _scenes.Length; i++) Need(_scenes[i].IsValid() && _scenes[i].isDirty == _dirty[i], "Normal scene state changed.");
                Selection.objects = _selection; Selection.activeObject = _activeSelection;
                _report["cleanup"] = new JObject { ["liveReaders"] = 0, ["sourceMeshLeases"] = 0, ["ownedBundles"] = 0,
                    ["residentOwners"] = 0, ["publishedFilesUnchanged"] = true, ["normalScenesPreserved"] = true,
                    ["fixtureAssetsRemoved"] = !AssetDatabase.IsValidFolder(_assets), ["fixtureBundlesRemoved"] = !Directory.Exists(_bundles) };
            }
            catch (Exception error) { _report["status"] = "FAIL"; _report["cleanupError"] = error.ToString(); }
            Finish();
        }
        static void Finish()
        {
            _report["finishedUtc"] = DateTime.UtcNow.ToString("o"); Write();
            EditorApplication.update -= Tick; SessionState.SetBool(Key, false); _running = false;
            if (_locked) { _locked = false; EditorApplication.UnlockReloadAssemblies(); }
            Debug.Log("[PACKED HEIGHT ROUTING] " + _report["status"] + "; " + _output);
            bool next = _thenCache; _thenCache = false;
            if (next && (string)_report["status"] == "PASS")
            {
                EditorApplication.delayCall += RoaWorldMapPackedHeightCacheProbe.Run;
                return;
            }
            if (Application.isBatchMode) EditorApplication.Exit((string)_report["status"] == "PASS" ? 0 : 1);
        }
        static string Fingerprint(RoaWorldMap3D map)
        {
            object sources = typeof(RoaWorldMap3D).GetField("_staticOverlaySources", Hidden).GetValue(map);
            object[] args = { map, true, null };
            Need((bool)sources.GetType().GetMethod("TryFingerprint").Invoke(sources, args), "Static-overlay source binding failed."); return (string)args[2];
        }
        static (RoaWorldMap3D map, RoaWorldMapSectorAppearance sector, RoaWorldExteriorSurface exterior) Fixture(Mesh[] meshes, bool packed)
        {
            var root = Host("PackedRoutingWorld"); var authored = root.AddComponent<RoaUnityGlobalMapScene>();
            var sector = Host("RoutingSector", root.transform).AddComponent<RoaWorldMapSectorAppearance>();
            sector.MapMin = new Vector2(190,130); sector.MapMax = new Vector2(210,150);
            sector.MobileGround = meshes[0]; sector.SurfaceCovers = new[] { null, meshes[1], null }; sector.PackedHeights = packed;
            sector.transform.localPosition = new Vector3(0,.25f,0); sector.transform.localScale = new Vector3(1,1.4f,1);
            var exterior = Host("RoutingExterior", root.transform).AddComponent<RoaWorldExteriorSurface>();
            exterior.MobileMesh = meshes[2]; exterior.PackedHeights = packed;
            authored.SetSectorAppearances(new[] { sector });
            var map = Host("RoutingMapOwner").AddComponent<RoaWorldMap3D>();
            Set(map,"_root",root.transform); Set(map,"_mobile",true); map.SetWorldSize(380,300);
            Set(map,"_playerMarker",Host("FixturePlayer",root.transform).transform);
            Set(map,"_selectionMarker",Host("FixtureSelection",root.transform).transform);
            Call(map,"BuildSectorIndex"); map.gameObject.SetActive(true); return (map, sector, exterior);
        }
        static void Throws(Action action, string message)
        {
            bool rejected = false; try { action(); } catch (InvalidOperationException) { rejected = true; } Need(rejected, message);
        }
        static IEnumerator Exercise()
        {
            Directory.CreateDirectory(_assets); Directory.CreateDirectory(_bundles); AssetDatabase.Refresh();
            Mesh[] sources = { Surface("RoutingGround",1,true), Surface("RoutingCover",6,false), Surface("RoutingOutside",2,true) };
            var contexts = new[] { RoaWorldMapHeightCatalog.SectorContext("RoutingSector",new Vector2(190,130),new Vector2(210,150),RoaWorldMapHeightCatalog.MobileRole),
                RoaWorldMapHeightCatalog.SectorContext("RoutingSector",new Vector2(190,130),new Vector2(210,150),RoaWorldMapHeightCatalog.CoverRole(1)),
                RoaWorldMapHeightCatalog.ExteriorContext("RoutingExterior",RoaWorldMapHeightCatalog.MobileRole) };
            var old = new RoaWorldMapHeightCatalog.Entry[3]; var entries = new RoaWorldMapPackedHeightCatalog.Entry[3];
            var assets = new Dictionary<string,TextAsset>(); var builds = new AssetBundleBuild[3]; var clones = new Mesh[3];
            string id = Guid.NewGuid().ToString("N");
            for (int i=0;i<3;i++)
            {
                var baked = RoaWorldMapMeshHeightIndexBaker.Bake(sources[i]); var v4 = Text(baked.Bytes);
                var packed = RoaWorldMapPackedHeightIndexBaker.Bake(sources[i],v4,baked.GeometryFingerprint);
                string guid=(i+100).ToString("x32"), key=RoaWorldMapHeightCatalog.IndexResourceKey(guid,i+1);
                old[i]=RoaWorldMapHeightCatalog.DescribeEntry(sources[i],contexts[i],guid,i+1,"Assets/UnsavedRoutingProbe.asset",baked.GeometryFingerprint,key,baked.Bytes.Length); assets.Add(key,v4);
                string path=_assets+"/height_"+i+".bytes", bundle="routing_"+id+"_"+i+".bundle";
                File.WriteAllBytes(path,packed.Bytes); AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
                Bounds b=sources[i].bounds;
                entries[i]=new RoaWorldMapPackedHeightCatalog.Entry { Context=contexts[i], GeometryFingerprint=packed.GeometryFingerprint, PayloadFingerprint=packed.PayloadFingerprint,
                    BundleFile=bundle,AssetName=path.ToLowerInvariant(),IndexBytes=packed.Bytes.LongLength,VertexCount=sources[i].vertexCount,
                    TriangleCount=old[i].IndexCount/3,SubMeshCount=sources[i].subMeshCount,Bounds=new[]{b.center.x,b.center.y,b.center.z,b.extents.x,b.extents.y,b.extents.z} };
                builds[i]=new AssetBundleBuild { assetBundleName=bundle,assetNames=new[]{path} };
                clones[i]=Keep(Object.Instantiate(sources[i])); clones[i].name=sources[i].name; clones[i].UploadMeshData(true);
            }
            _sourceScope=RoaWorldMapHeightCatalog.InstallForProbe(new RoaWorldMapHeightCatalog.Document { ScenePath=KromkaLocationSceneCatalog.WorldMapScenePath,
                SourceSceneFingerprint=new string('a',64),ProducerFingerprint=new string('b',64),Entries=old },assets);
            var baseline=Fixture(sources,false); _map=baseline.map; string expectedFingerprint=Fingerprint(_map);
            var points=new List<Vector2>(); var found=new List<bool>(); var heights=new List<int>();
            var outsideFound=new List<bool>(); var outsideHeights=new List<int>();
            for(int x=0;x<=10;x++)for(int y=0;y<=10;y++)
            {
                var point=new Vector2(190+x*2,130+y*2); points.Add(point);
                found.Add(baseline.sector.TryHeight(point,out float h)); heights.Add(Bits(h));
                outsideFound.Add(baseline.exterior.TryHeight(point,out float e)); outsideHeights.Add(Bits(e));
            }
            Need(found.Any(v=>v)&&found.Any(v=>!v),"Routing oracle lacks actual ground holes.");
            Object.DestroyImmediate(_map.gameObject); _map=null; Object.DestroyImmediate(baseline.sector.transform.parent.gameObject);
            RoaWorldMapHeightCache.Clear(); foreach(var mesh in sources)Object.DestroyImmediate(mesh);
            Need(sources.All(mesh=>mesh==null),"Original readable fixture sources survived.");
            var manifest=BuildPipeline.BuildAssetBundles(_bundles,builds,BuildAssetBundleOptions.ChunkBasedCompression|BuildAssetBundleOptions.StrictMode,BuildTarget.StandaloneWindows64);
            Need(manifest!=null,"Routing bundles failed to build.");
            foreach(var entry in entries) { Need(manifest.GetAllDependencies(entry.BundleFile).Length==0,"Routing bundle has dependencies."); Need(BuildPipeline.GetCRCForAssetBundle(_bundles+"/"+entry.BundleFile,out uint crc),"Routing CRC absent."); entry.Crc=crc; }
            var document=new RoaWorldMapPackedHeightCatalog.Document { Target="StandaloneWindows64",SourceSceneFingerprint=new string('a',64),HeightCatalogSHA256=new string('c',64),ProducerFingerprint=new string('d',64),Entries=entries };
            RoaWorldMapPackedHeightCatalog.InstallForProbe(document); RoaWorldMapPackedHeightCache.BundleRootForProbe=_bundles;
            var current=Fixture(clones,true); _map=current.map;
            Need(!_map.Ready,"Packed map became ready before native IO.");
            Throws(()=>current.sector.TryHeight(points[0],out _),"Cold packed ground fell through to approximate height.");
            Throws(()=>current.exterior.TryHeight(points[0],out _),"Cold packed exterior fell through to approximation.");
            Row("cold-readiness-and-no-approximation");
            yield return _map.Prepare(true);
            Need(_map.Ready&&!_map.IsLoading&&RoaWorldMapPackedHeightCache.Count==3&&RoaWorldMapPackedHeightCache.ResidentOwnerCount==1,_map.FailReason);
            Need(clones.All(mesh=>!mesh.isReadable),"Routing sources retained readable CPU buffers.");
            long opens=RoaWorldMapPackedHeightCache.OpenCount;
            for(int i=0;i<points.Count;i++)
            {
                bool hit=current.sector.TryHeight(points[i],out float h);
                Need(hit==found[i]&&Bits(h)==heights[i],"Packed sector/covers/TRS/holes differ at "+points[i]);
                bool outside=current.exterior.TryHeight(points[i],out float e);
                Need(outside==outsideFound[i]&&Bits(e)==outsideHeights[i],"Packed exterior differs at "+points[i]);
                var result=new RoaWorldMapHeightCache.HeightSample(); yield return current.sector.SampleHeight(points[i],result);
                Need(!result.Cancelled&&result.Found==hit&&Bits(result.Height)==Bits(h),"Async sector routing differs from hot query.");
            }
            Need(RoaWorldMapPackedHeightCache.OpenCount==opens,"Warm synchronous/async component queries reopened bundles.");
            Need(RoaWorldMapMeshHeightIndex.LiveGeometryLeases==0,"Packed production routing acquired source MeshData.");
            Row("readonly-components-exact-parity",new JObject{["sectorSamples"]=points.Count,["exteriorSamples"]=points.Count,["asyncSectorSamples"]=points.Count,["reopenedBundles"]=0});
            Need(Fingerprint(_map)==expectedFingerprint,"Packed clone binding invalidated unchanged static-overlay identity.");
            Row("unchanged-static-overlay-fingerprint");
            Need(_map.OpenPrepared(),"Prepared map could not open."); _map.Close(); Need(_map.Ready&&RoaWorldMapPackedHeightCache.Count==3,"Close discarded retained packed publication.");
            Row("close-preserves-resident-ready-map");
            Mesh replacement=Surface(clones[0].name,99,true); replacement.bounds=clones[0].bounds; current.sector.MobileGround=replacement;
            Throws(()=>current.sector.TryHeight(points[0],out _),"Replacement Mesh reused original packed identity."); current.sector.MobileGround=clones[0];
            Row("replacement-source-fails-closed");
            RoaWorldMapPackedHeightCache.Clear(); Need(!_map.Ready,"Clear left map falsely ready.");
            yield return _map.Prepare(true); Need(_map.Ready,_map.FailReason); Row("clear-and-exact-reprepare");
            document.Entries=entries.Take(2).ToArray(); RoaWorldMapPackedHeightCatalog.InstallForProbe(document);
            Need(!_map.Ready,"Catalog replacement left map falsely ready."); yield return _map.Prepare(true);
            Need(!_map.Ready&&!string.IsNullOrEmpty(_map.FailReason),"Missing exterior publication was accepted."); Row("incomplete-publication-refused-before-exposure");
        }
    }
}
#endif
