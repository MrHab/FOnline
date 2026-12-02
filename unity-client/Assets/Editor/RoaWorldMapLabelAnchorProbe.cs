#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static class RoaWorldMapLabelAnchorProbe
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

        [MenuItem("Realm of Ashes/Check bounded world map label anchors")]
        public static void Run()
        {
            try{Verify();if(Application.isBatchMode)EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }

        public static void Verify()
        {
            string output = Environment.GetEnvironmentVariable("ROA_WORLD_LABEL_ANCHOR_PROBE_OUT");
            if (string.IsNullOrEmpty(output)) output = Path.GetFullPath("Logs/world-map-label-anchor-probe.json");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            var report = new JObject { ["status"] = "RUNNING" };
            try {
                CheckHelper(report); CheckCanvas(report);
                report["status"] = "PASS"; File.WriteAllText(output, report.ToString());
                Debug.Log("[WORLD LABEL ANCHORS] PASS: " + report.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch (Exception error) {
                report["status"] = "FAIL"; report["error"] = error.ToString();
                File.WriteAllText(output, report.ToString()); Debug.LogException(error);
                throw;
            }
        }

        static void CheckHelper(JObject report)
        {
            var cache = new RoaWorldMapLabelAnchors(); cache.SetContext(1);
            int calls = 0;
            Func<Vector2, Vector3> sample = p => { calls++; return new Vector3(p.x, 7f, p.y); };
            for (int frame = 0; frame < 197; frame++) for (int repeat = 0; repeat < 2; repeat++)
                for (int i = 0; i < 197; i++) cache.TryGet(new Vector2(i, i * 2), frame, sample, out _);
            Need(calls == 197 && cache.Count == 197 && cache.HeightQueries == 197 && cache.MaximumQueriesInFrame == 1,
                "Cold 197-anchor scan exceeded one height query per simulated frame");
            for (int frame = 197; frame < 497; frame++) for (int i = 0; i < 197; i++)
                Need(cache.TryGet(new Vector2(i, i * 2), frame, sample, out var p) && p.y == 7f, "Warm anchor missing");
            Need(calls == 197, "300 warm frames re-sampled terrain");
            cache.SetContext(2);
            Func<Vector2, Vector3> changed = p => { calls++; return new Vector3(p.x, 19f, p.y); };
            Need(cache.TryGet(Vector2.zero, 497, changed, out var next) && next.y == 19f, "Context change retained stale height");
            cache.Invalidate();
            Need(!cache.TryGet(Vector2.zero, 497, changed, out _), "Same-frame invalidation granted another terrain allocation");
            Need(cache.TryGet(Vector2.zero, 498, changed, out next) && next.y == 19f, "Next frame did not refresh invalidated anchor");
            Need(cache.MaximumQueriesInFrame == 1 && calls == 199, "Height-query budget changed after invalidation");
            report["helper"] = new JObject { ["coldPoints"] = 197, ["simulatedColdFrames"] = 197, ["warmFrames"] = 300,
                ["heightQueriesAfterWarmFrames"] = 197, ["sameFrameInvalidationHeld"] = true, ["maximumQueriesInFrame"] = cache.MaximumQueriesInFrame };
        }

        static void CheckCanvas(JObject report)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++) Need(!SceneManager.GetSceneAt(i).isDirty, "Probe requires saved scenes");
            var priorScenes = EditorSceneManager.GetSceneManagerSetup();
            GameObject host = null; Mesh replacement = null; RenderTexture target = null;
            RoaWorldMapSectorAppearance sector = null; Mesh originalMesh = null;
            bool originalMobile = false;
            try {
                var scene = EditorSceneManager.OpenScene(Kromka.KromkaLocationSceneCatalog.WorldMapScenePath, OpenSceneMode.Single);
                var authored = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoaUnityGlobalMapScene>(true)).Single();
                sector = authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true)
                    .Where(s => s.DesktopGround != null && s.MobileGround != null && s.DesktopDetail != null && s.MobileDetail != null)
                    .OrderBy(s => s.DesktopGround.vertexCount).First();
                originalMobile = (bool)typeof(RoaWorldMapSectorAppearance).GetField("_mobile", PrivateInstance).GetValue(sector);
                originalMesh = sector.DesktopGround;
                host = new GameObject("World label anchor behavioral probe") { hideFlags = HideFlags.DontSave };
                var map = host.AddComponent<RoaWorldMap3D>(); map.SetWorldSize(380, 300); map.AttachForProbe(scene, authored, false);
                var canvas = host.AddComponent<RoaWorldOverviewCanvas>();
                typeof(RoaWorldOverviewCanvas).GetField("_map3D", PrivateInstance).SetValue(canvas, map);
                var context = typeof(RoaWorldOverviewCanvas).GetMethod("UpdateStaticLabelAnchorContext", PrivateInstance);
                var project = typeof(RoaWorldOverviewCanvas).GetMethod("StaticLabelPointToScreen", PrivateInstance);
                var cache = (RoaWorldMapLabelAnchors)typeof(RoaWorldOverviewCanvas).GetField("_staticLabelAnchors", PrivateInstance).GetValue(canvas);
                Vector2 point = (sector.MapMin + sector.MapMax) * .5f;
                Vector3 anchor = map.PointToWorld(point, 0);
                Camera camera = map.MapCamera;
                target = new RenderTexture(960, 540, 16); target.Create(); camera.targetTexture = target;
                camera.transform.position = anchor + new Vector3(8, 12, -10); camera.transform.LookAt(anchor);
                context.Invoke(canvas, null);

                Vector2 Project(float lift) {
                    object[] args = { point, lift, Vector2.zero };
                    Need((bool)project.Invoke(canvas, args), "Actual static label was not projected");
                    Need(map.PointToScreen(point, lift, out var expected), "Independent map projection failed");
                    var screen = (Vector2)args[2];
                    Need(Vector2.Distance(screen, expected) <= .002f, "Cached anchor projection differs from actual saved terrain");
                    return screen;
                }
                Vector2 initial = Project(.12f); int queries = canvas.StaticLabelHeightQueries;
                Project(.35f); Need(canvas.StaticLabelHeightQueries == queries, "Different lifts re-sampled same anchor");
                for (int i = 0; i < 12; i++) {
                    camera.transform.position = anchor + Quaternion.Euler(0, i * 9, 0) * new Vector3(8, 12 + i * .3f, -10 - i * .4f);
                    camera.transform.LookAt(anchor + Vector3.right * .3f);
                    context.Invoke(canvas, null); Project(.12f);
                }
                Need(canvas.StaticLabelHeightQueries == queries, "Camera pan/zoom/rotation re-sampled static terrain");
                Need(Vector2.Distance(initial, Project(.12f)) > 1f, "Camera change did not move projected label");

                int invalidations = canvas.StaticLabelAnchorInvalidations;
                replacement = UnityEngine.Object.Instantiate(originalMesh); replacement.name = "Temporary exact label source replacement";
                sector.DesktopGround = replacement; context.Invoke(canvas, null);
                Need(canvas.StaticLabelAnchorInvalidations > invalidations, "Relevant mesh replacement did not invalidate anchors");
                object[] pending = { point, .12f, Vector2.zero };
                Need(!(bool)project.Invoke(canvas, pending) && canvas.StaticLabelHeightQueries == queries,
                    "Mesh invalidation bypassed same-frame cold budget");
                // Edit-mode probes need no player loop. Advance only the helper's
                // explicit simulated-frame input; actual sampling/projection is unchanged.
                int frame = Time.frameCount + 1;
                Need(cache.TryGet(point, frame, p => map.PointToWorld(p, 0), out _), "Replacement source did not refresh in next simulated frame");
                Project(.12f);
                invalidations = canvas.StaticLabelAnchorInvalidations;
                sector.SetMobile(true); context.Invoke(canvas, null);
                Need(canvas.StaticLabelAnchorInvalidations > invalidations, "Actual LOD change did not invalidate anchor context");
                Need(cache.TryGet(point, frame + 1, p => map.PointToWorld(p, 0), out _), "Mobile source did not refresh in next simulated frame");
                Project(.12f);
                Need(canvas.StaticLabelMaximumQueriesInFrame == 1, "Actual projection exceeded source-query frame budget");
                report["canvas"] = new JObject { ["scene"] = scene.path, ["sector"] = sector.name,
                    ["cameraCases"] = 12, ["warmCameraHeightQueries"] = queries, ["sharedLiftAnchor"] = true,
                    ["meshReplacementInvalidates"] = true, ["mobileLODInvalidates"] = true,
                    ["nextPhaseUsesSimulatedHelperFrames"] = true, ["projectionTolerancePixels"] = .002,
                    ["maximumQueriesInFrame"] = canvas.StaticLabelMaximumQueriesInFrame, ["savedSceneWritten"] = false };
            }
            finally {
                if (sector != null) { sector.DesktopGround = originalMesh; sector.SetMobile(originalMobile); }
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
                if (target != null) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                if (replacement != null) UnityEngine.Object.DestroyImmediate(replacement);
                RoaWorldMapHeightCache.Clear();
                if(priorScenes.Any(s=>s.isLoaded&&!string.IsNullOrEmpty(s.path)))
                    EditorSceneManager.RestoreSceneManagerSetup(priorScenes);
                else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            }
        }
    }
}
#endif
