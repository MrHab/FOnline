#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaFogPerformanceProbe
    {
        const string Key = "RoaFogPerformanceProbe";
        static IEnumerator routine;
        static JObject report;
        static string Output => Environment.GetEnvironmentVariable("ROA_OVERLAY_PROBE_OUT");
        static RoaFogPerformanceProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += state => {
                if (!SessionState.GetBool(Key, false)) return;
                if (state == PlayModeStateChange.EnteredPlayMode)
                { routine = Audit(); EditorApplication.update += Tick; }
                if (state == PlayModeStateChange.EnteredEditMode)
                { SessionState.SetBool(Key, false); if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetInt(Key+".exit", 1)); }
            };
        }
        public static void Run()
        {
            Directory.CreateDirectory(Output);
            EditorSceneManager.playModeStartScene = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetBool(Key, true); SessionState.SetInt(Key+".exit", 1);
            EditorApplication.isPlaying = true;
        }
        static void Tick()
        {
            try { if (!routine.MoveNext()) Finish(null); }
            catch (Exception e) { Finish(e); }
        }
        static void Finish(Exception e)
        {
            EditorApplication.update -= Tick; routine = null;
            report["status"] = e == null ? "PASS" : "FAIL"; report["error"] = e?.ToString();
            report["nativeCPUFixtureNotBrowserFPS"] = true;
            File.WriteAllText(Path.Combine(Output, "report.json"), report.ToString());
            if (e != null) Debug.LogException(e);
            SessionState.SetInt(Key+".exit", e == null ? 0 : 1); EditorApplication.isPlaying = false;
        }
        static object Fixture(string name, params object[] args) => typeof(RoaSurfaceOverlayProjectionProbe)
            .GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
        static IEnumerator Audit()
        {
            report = new JObject(); var rows = new JArray(); report["cases"] = rows;
            RoaFogProbe.Run();
            foreach (string kind in new[] { "raised-ridge", "lowered-shore" })
            {
                var host = new GameObject("FogPerformance_"+kind);
                var ground = (Renderer)Fixture("Ground", host.transform, kind);
                var location = new LocationDefinition { Id = kind, Map = new MapDefinition { Width = 48, Depth = 48, Origin = "center" } };
                var loader = host.AddComponent<RoaLocationLoader>(); Fixture("BindLoader", loader, ground, location);
                var fog = host.AddComponent<RoaFogOfWar>(); fog.Loader = loader; fog.Build(location);
                var pos = new Vector3(1, ground.bounds.center.y, 1); fog.Rebuild(pos, false);
                var filter = host.GetComponentsInChildren<MeshFilter>().First(x=>x.sharedMesh.name=="VisibilityTileShadingMesh");
                var mesh = filter.sharedMesh;
                int initialVertices = mesh.vertexCount, visible = fog.VisibleCount, version = fog.Version;
                var buildsProperty = typeof(RoaFogOfWar).GetProperty("VisualTileBuilds");
                int beforeBuilds = buildsProperty != null ? (int)buildsProperty.GetValue(fog) : -1;
                var heights = new double[120]; var timer = new System.Diagnostics.Stopwatch();
                for (int i=0;i<heights.Length;i++)
                { timer.Restart(); fog.Rebuild(new Vector3(pos.x, pos.y + i*.26f, pos.z), false); timer.Stop(); heights[i]=timer.Elapsed.TotalMilliseconds; }
                if (fog.VisibleCount != visible) throw new InvalidOperationException("Height-only movement changed gameplay visibility");
                if (buildsProperty != null && (int)buildsProperty.GetValue(fog) != beforeBuilds)
                    throw new InvalidOperationException("Ordinary slope invalidated cached tile geometry");
                var geometry = (JObject)Fixture("CheckMesh", filter, ground.GetComponent<MeshCollider>(), .16f);
                var moves = new double[80];
                for (int i=0;i<moves.Length;i++)
                { pos.x = -8 + (i%16); pos.z = -6+(i%12); pos.y = (float)Fixture("RayHeight", ground.GetComponent<MeshCollider>(), pos.x,pos.z);
                  timer.Restart(); fog.Rebuild(pos,false); timer.Stop(); moves[i]=timer.Elapsed.TotalMilliseconds; }
                Array.Sort(heights); Array.Sort(moves);
                rows.Add(new JObject { ["kind"]=kind, ["initialVertices"]=initialVertices, ["geometry"]=geometry,
                    ["heightChangeMedianMs"]=heights[60], ["heightChangeP95Ms"]=heights[114],
                    ["movementMedianMs"]=moves[40], ["movementP95Ms"]=moves[76],
                    ["heightChangesReusedTiles"]=buildsProperty != null });
                Fixture("Capture", host, ground, pos, "fog-"+kind);
                if (buildsProperty != null)
                {
                    for (int z=-20;z<=20;z+=2) for(int x=-20;x<=20;x+=2)
                        fog.Rebuild(new Vector3(x, 0, z), false);
                    var cache = (System.Collections.IDictionary)typeof(RoaFogOfWar)
                        .GetField("_tileGeometry", BindingFlags.Instance|BindingFlags.NonPublic).GetValue(fog);
                    int side = 2*(fog.Radius+10)+1;
                    if(cache.Count > Math.Max(1400,side*side*2)) throw new InvalidOperationException("Visited-map geometry cache grew unbounded");
                    rows.Last["cacheAfterLongWalk"] = cache.Count;
                    fog.Build(location);
                    if(cache.Count != 0 || mesh.vertexCount != 0) throw new InvalidOperationException("Zone change retained old geometry");
                    rows.Last["zoneChangeClearsCache"] = true;
                }
                Object.DestroyImmediate(host); yield return null;
            }
        }
    }
}
#endif
