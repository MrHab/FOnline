#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json;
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
    // This probe owns only disposable fixtures/output. It never saves scenes or assets.
    [InitializeOnLoad]
    public static class RoaSurfaceOverlayProjectionProbe
    {
        const string Key = "ROA.SurfaceOverlayProjectionProbe";
        static IEnumerator _routine;
        static readonly List<string> UnityErrors = new List<string>();
        static readonly JArray Cases = new JArray(), Images = new JArray();
        static string Folder => Environment.GetEnvironmentVariable("ROA_OVERLAY_PROBE_OUT")
            ?? throw new InvalidOperationException("ROA_OVERLAY_PROBE_OUT is required");
        static RoaSurfaceOverlayProjectionProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            AssemblyReloadEvents.beforeAssemblyReload += () => Cancel("assembly reload");
            EditorApplication.quitting += () => Cancel("editor quitting");
            EditorApplication.playModeStateChanged += state => {
                if (!SessionState.GetBool(Key, false)) return;
                if (state == PlayModeStateChange.ExitingPlayMode && _routine != null) Cancel("Play interrupted");
                if (state == PlayModeStateChange.EnteredPlayMode)
                { UnityErrors.Clear(); Application.logMessageReceived += OnUnityLog; _routine = Audit(); EditorApplication.update += Tick; }
                if (state == PlayModeStateChange.EnteredEditMode)
                {
                    EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Key + ".start", ""));
                    SessionState.SetBool(Key, false);
                    if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetInt(Key + ".exit", 1));
                }
            };
        }
        public static void Run()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit PlayMode first");
            for (int i = 0; i < SceneManager.sceneCount; i++) Require(!SceneManager.GetSceneAt(i).isDirty, "Save open scenes first");
            Directory.CreateDirectory(Folder);
            Require(!File.Exists(Path.Combine(Folder, "report.json")), "Use fresh output folder");
            SessionState.SetString(Key + ".start", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetBool(Key, true); SessionState.SetInt(Key + ".exit", 1);
            EditorSceneManager.playModeStartScene = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }
        static void OnUnityLog(string message, string stack, LogType type)
        { if ((type == LogType.Error || type == LogType.Exception || type == LogType.Assert) && UnityErrors.Count < 32) UnityErrors.Add(message); }
        static void Cancel(string reason)
        { if (_routine != null) Finish(new OperationCanceledException("Owned projection probe: " + reason)); }
        static void Tick()
        {
            if (_routine == null) return;
            try { Require(Application.isPlaying, "Play ended before probe completion"); if (!_routine.MoveNext()) Finish(null); }
            catch (Exception e) { Finish(e); }
        }
        static void Finish(Exception error)
        {
            var pending = _routine; _routine = null; EditorApplication.update -= Tick;
            try { (pending as IDisposable)?.Dispose(); }
            catch (Exception disposal) { error = error == null ? disposal : new AggregateException(error, disposal); }
            Application.logMessageReceived -= OnUnityLog;
            if (error == null && UnityErrors.Count != 0) error = new InvalidOperationException("Unexpected Unity errors during projection probe");
            var result = new JObject { ["schema"] = "roa.surfaceOverlayProjectionProbe.v2", ["complete"] = true,
                ["status"] = error == null ? "PASS" : "FAIL", ["applicationIsPlaying"] = Application.isPlaying,
                ["cases"] = Cases, ["images"] = Images, ["failure"] = error?.ToString(), ["unityErrorsDuringProbe"] = new JArray(UnityErrors),
                ["sceneOrAssetSaved"] = false, ["gameplayOrWholeWorldAcceptance"] = false,
                ["fogSourceSHA256"] = Hash("Assets/Scripts/Game/RoaFogOfWar.cs"),
                ["probeSourceSHA256"] = Hash("Assets/Editor/RoaSurfaceOverlayProjectionProbe.cs"),
                ["reference"] = "Independent MeshCollider.Raycast on actual fixture/saved ground triangles; actual saved bridge collider for layer witness",
                ["finishedUTC"] = DateTime.UtcNow.ToString("O") };
            File.WriteAllText(Path.Combine(Folder, "report.json"), result.ToString(Formatting.Indented));
            SessionState.SetInt(Key + ".exit", error == null ? 0 : 1);
            if (error != null) Debug.LogException(error); else Debug.Log("[ROA OVERLAY] actual projection fixtures PASS");
            EditorApplication.isPlaying = false;
        }
        static IEnumerator Audit()
        {
            Cases.Clear(); Images.Clear();
            string fixtureKinds = Environment.GetEnvironmentVariable("ROA_OVERLAY_PROBE_FIXTURE_KINDS") ?? "raised-ridge,lowered-shore,transformed-ground,retained-room";
            foreach (string kind in fixtureKinds.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                var host = new GameObject("OverlayFixture_" + kind);
                Renderer ground = Ground(host.transform, kind);
                var reference = ground.GetComponent<MeshCollider>();
                var location = new LocationDefinition { Id = kind, Map = new MapDefinition { Width = 24, Depth = 24, Origin = "center" } };
                var loader = host.AddComponent<RoaLocationLoader>(); BindLoader(loader, ground, location);
                var fog = host.AddComponent<RoaFogOfWar>(); fog.Loader = loader; fog.Build(location);
                var position = new Vector3(1, RayHeight(reference, 1, 1), 1);
                fog.Rebuild(position, false);
                var boundary = host.AddComponent<RoaWorldExitBoundary>(); boundary.SetGround(ground);
                boundary.ConfigureSides(12, 12, new[] { true, false, true, false }, new[] { "N", "E", "S", "W" }, "closed", "fixture");
                Physics.SyncTransforms();
                var metrics = new JObject { ["kind"] = kind };
                metrics["fog"] = CheckMesh(FindMesh(fog.transform, "VisibilityTileShadingMesh"), reference, .16f);
                metrics["band"] = CheckMesh(FindMesh(boundary.transform, "PlaceExitBandMesh"), reference, .075f);
                metrics["closedAndOpenStops"] = CheckStops(boundary, reference);
                Require(boundary.SideOpen("north") && !boundary.SideOpen("east") && boundary.SideOpen("south") && !boundary.SideOpen("west"), "Side direction changed");
                Require(RoaWorldExitBoundary.IsInSideBand(new Vector3(0, 900, 11), 12, 12, "north")
                    && !RoaWorldExitBoundary.IsInSideBand(new Vector3(0, 900, 11), 12, 12, "south"), "XZ crossing direction changed");
                int visible = fog.VisibleCount, version = fog.Version;
                typeof(RoaFogOfWar).GetField("_nextSafetyRefreshAt", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(fog, float.MaxValue);
                var oldVertices = WorldVertices(FindMesh(fog.transform, "VisibilityTileShadingMesh"));
                ground.transform.position += Vector3.up * 3;
                Physics.SyncTransforms(); BindLoader(loader, ground, location);
                boundary.RefreshSurface(ground); fog.Rebuild(position, false);
                var newVertices = WorldVertices(FindMesh(fog.transform, "VisibilityTileShadingMesh"));
                Require(oldVertices.Length == newVertices.Length && oldVertices.Length > 0, "Rebind changed fog topology");
                for (int i = 0; i < oldVertices.Length; i++) Require(Mathf.Abs(newVertices[i].y - oldVertices[i].y - 3) < .002f, "Same-XZ rebind retained stale height");
                Require(fog.VisibleCount == visible && fog.Version == version, "Visual-only rebind changed visibility cells");
                metrics["sameXZRebind"] = true; Cases.Add(metrics);
                Capture(host, ground, position + Vector3.up * 3, kind);
                Object.DestroyImmediate(host); yield return null;
            }
            // An actual saved sector supplies real route profiles and bridge colliders.
            string ids = Environment.GetEnvironmentVariable("ROA_OVERLAY_PROBE_SAVED_IDS") ?? "z_09_13";
            foreach (string id in ids.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                string scenePath = Kromka.KromkaLocationSceneCatalog.ScenePath(id);
                Require(!string.IsNullOrEmpty(scenePath), "Missing saved scene path " + id);
                var load = SceneManager.LoadSceneAsync(scenePath, LoadSceneMode.Additive);
                while (!load.isDone) yield return null;
                Scene scene = SceneManager.GetSceneByPath(scenePath);
                Require(scene.IsValid() && scene.isLoaded, "Saved scene did not load " + id);
                var marker = scene.GetRootGameObjects().SelectMany(x => x.GetComponentsInChildren<RoaUnityLocationScene>(true))
                    .FirstOrDefault(x => x.LocationId == id);
                Require(marker != null && marker.GroundRenderer != null, "Saved GroundRenderer missing " + id);
                var ground = marker.GroundRenderer;
                var host = new GameObject("SavedOverlayDiagnostic_" + id);
                var dataPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../../data/" + (id.StartsWith("z_") ? "zones/authored/" : "locations/") + id + ".json"));
                var location = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(dataPath));
                var loader = host.AddComponent<RoaLocationLoader>();
                typeof(RoaLocationLoader).GetMethod("AdoptAuthoredEnvironment", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(loader, new object[] { scene });
                // Match Loader.PaintAuthoredGround: saved scene is the source, runtime projection and painter are initialized before sampling.
                host.AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(location, null, ground);
                // Independent collision reference duplicates only the saved Ground vertices, without changing original collider.
                var refNode = new GameObject("IndependentSavedGroundRayReference"); refNode.transform.SetParent(host.transform, false);
                var worldVertices = ground.GetComponent<MeshFilter>().sharedMesh.vertices;
                for (int i = 0; i < worldVertices.Length; i++) worldVertices[i] = ground.transform.TransformPoint(worldVertices[i]);
                var refMesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, vertices = worldVertices,
                    triangles = ground.GetComponent<MeshFilter>().sharedMesh.triangles };
                var reference = refNode.AddComponent<MeshCollider>(); reference.sharedMesh = refMesh;
                BindLoader(loader, ground, location);
                Physics.SyncTransforms();
                var fog = host.AddComponent<RoaFogOfWar>(); fog.Loader = loader; fog.Build(location);
                var profile = RoaSectorSurface.Find(id);
                Vector3 focus = new Vector3(0, RayHeight(reference, 0, 0), 0);
                var row = new JObject { ["kind"] = "actual-runtime-from-saved", ["runtimePainterInitialized"] = true, ["projectedDuringProbe"] = true, ["id"] = id, ["scenePath"] = scenePath,
                    ["sceneSHA256"] = Hash(Path.GetFullPath(Path.Combine(Application.dataPath, "..", scenePath))) };
                // Retain the incomplete case and its measured values when a later assertion fails.
                Cases.Add(row);
                row["profileBridgeCount"] = profile?.bridges?.Length ?? 0;
                if (id == "z_07_13" || id == "z_09_13")
                {
                    float best = -1;
                    foreach (float fx in new[] { -.25f, 0f, .25f }) foreach (float fz in new[] { -.25f, 0f, .25f })
                    {
                        float x = location.WorldWidth * fx, z = location.WorldDepth * fz;
                        float change = Mathf.Abs(RayHeight(reference,x+4,z)-RayHeight(reference,x-4,z))
                            + Mathf.Abs(RayHeight(reference,x,z+4)-RayHeight(reference,x,z-4));
                        if (change > best) { best = change; focus = new Vector3(x,RayHeight(reference,x,z),z); }
                    }
                    Require(best > .02f, "No nonflat actual saved slope witness " + id);
                    fog.Rebuild(focus,false);
                    row["savedGroundProjection"] = CheckMesh(FindMesh(fog.transform,"VisibilityTileShadingMesh"),reference,.16f);
                    row["slopeChangeAcross8m"] = best;
                    row["slopeFocus"] = new JArray(focus.x,focus.y,focus.z);
                }
                if (id == "z_09_12") Require(profile?.bridges != null && profile.bridges.Any(x => x.id == "tesma_catchment_access_0"), "Required real bridge profile missing");
                if (profile?.bridges != null && profile.bridges.Length > 0)
                {
                    // Cross-sector service decks may have their midpoint in the
                    // neighbour. The independent ground reference belongs only
                    // to this scene: choose an owned point, never an outside ray.
                    var owned = profile.bridges.SelectMany(b => new[] { .5f, .25f, .75f, .125f, .875f }
                        .Select(t => (bridge:b, point:BridgePoint(b,t))))
                        .Where(q => Mathf.Abs(q.point.x) < profile.width*.5f-.1f && Mathf.Abs(q.point.z) < profile.depth*.5f-.1f).ToArray();
                    Require(owned.Length > 0, "No owned bridge witness inside " + id);
                    var bridge = owned[0].bridge;
                    Vector3 axis = owned[0].point;
                    float x = axis.x, z = axis.z;
                    float floor = RayHeight(reference, x, z), deck = RoaSectorSurface.BridgeHeight(bridge, x, z);
                    var hits = Physics.RaycastAll(new Vector3(x, deck + 2, z), Vector3.down, 4,
                        ~0, QueryTriggerInteraction.Ignore).Where(h => h.collider.gameObject.scene == scene && Mathf.Abs(h.point.y - deck) < .2f).ToArray();
                    Require(hits.Length > 0, "No actual bridge collider at route midpoint " + bridge.id);
                    float actualDeck = hits.OrderBy(h => Mathf.Abs(h.point.y - deck)).First().point.y;
                    Require(Mathf.Abs(actualDeck - floor) > .5f && Mathf.RoundToInt(actualDeck*4) != Mathf.RoundToInt(floor*4), "Degenerate bridge layer witness");
                    var sampler = loader.SurfaceOverlay;
                    Require(Mathf.Abs(sampler.HeightAt(x, z, floor) - floor) < .03f, "Under-bridge overlay chose deck");
                    Require(Mathf.Abs(sampler.HeightAt(x, z, actualDeck) - actualDeck) < .1f, "On-bridge overlay chose ground");
                    row["bridge"] = new JObject { ["id"] = bridge.id, ["floor"] = floor, ["actualDeck"] = actualDeck,
                        ["underHeight"] = sampler.HeightAt(x, z, floor), ["deckHeight"] = sampler.HeightAt(x, z, actualDeck) };
                    focus = new Vector3(x, actualDeck, z);
                    // Fog is drawn outside the visible disc: test an actual edge/deck footprint, not only invisible centre vertices.
                    fog.Perception = 1;
                    fog.Rebuild(new Vector3(x, floor, z), false);
                    var underMesh = FindMesh(fog.transform, "VisibilityTileShadingMesh");
                    var underVertices = WorldVertices(underMesh);
                    var underIndices = underMesh.sharedMesh.triangles;
                    var underMask = CaptureMask(fog);
                    int version = fog.Version, visible = fog.VisibleCount;
                    const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                    var visibleBefore = new HashSet<int>((HashSet<int>)typeof(RoaFogOfWar).GetField("_visible", hidden).GetValue(fog));
                    var exploredBefore = new HashSet<int>((HashSet<int>)typeof(RoaFogOfWar).GetField("_explored", hidden).GetValue(fog));
                    typeof(RoaFogOfWar).GetField("_nextSafetyRefreshAt", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(fog, float.MaxValue);
                    fog.Rebuild(focus, false);
                    Require(fog.Version == version && fog.VisibleCount == visible, "Layer-only refresh changed fog cells");
                    Require(visibleBefore.SetEquals((HashSet<int>)typeof(RoaFogOfWar).GetField("_visible", hidden).GetValue(fog))
                        && exploredBefore.SetEquals((HashSet<int>)typeof(RoaFogOfWar).GetField("_explored", hidden).GetValue(fog)), "Layer-only refresh changed visibility identities");
                    row["sameVisibilityIdentitiesAcrossFeet"] = true;
                    var feetField = typeof(RoaFogOfWar).GetField("_overlayReferenceFeet", BindingFlags.NonPublic | BindingFlags.Instance);
                    Require(feetField != null && Mathf.Abs((float)feetField.GetValue(fog) - actualDeck) < .01f, "Same-XZ layer refresh stale");
                    row["sameXZLayerRefresh"] = true;
                    var deckMesh = FindMesh(fog.transform, "VisibilityTileShadingMesh");
                    var deckVertices = WorldVertices(deckMesh);
                    var deckIndices = deckMesh.sharedMesh.triangles;
                    var deckMask = CaptureMask(fog);
                    var nativeBridgeColliders = hits.Select(h => h.collider).Distinct().ToArray();
                    // Saved overlays contain every physical floor in XZ. Changing feet
                    // selects HeightAt's floor, but must not pull ground triangles onto the deck.
                    var bridgeMetrics = new JObject(); row["renderedBridge"] = bridgeMetrics;
                    var physicalWitnesses = CheckBridgeLayers(host, fog, reference, nativeBridgeColliders, underVertices, underIndices,
                        deckVertices, deckIndices, underMask, deckMask, bridgeMetrics);
                    var controls = new JArray(); row["bridgeNegativeControls"] = controls;
                    foreach (string mutation in new[] { "missing-deck", "missing-ground", "fused-floors-interior", "under-mask-cleared" })
                    {
                        Vector3[] badVertices = (Vector3[])underVertices.Clone();
                        var badIndices = new List<int>(); int changedTriangles = 0, changedVertices = 0, changedMaskPixels = 0;
                        var badMask = underMask;
                        for (int i = 0; i < underIndices.Length; i += 3)
                        {
                            bool remove = false;
                            if (mutation == "missing-deck" || mutation == "missing-ground")
                                for (int j = 0; j < 3; j++)
                                {
                                    Vector3 p = underVertices[underIndices[i+j]];
                                    if (TryBridgeHeight(nativeBridgeColliders,p.x,p.z,out float d) && TryRayHeight(reference,p.x,p.z,out float g)
                                        && Mathf.Abs(d-g)>.5f && Mathf.Abs(p.y-(mutation=="missing-deck"?d:g)-.16f)<.1f) remove=true;
                                }
                            if (remove) changedTriangles++; else { badIndices.Add(underIndices[i]); badIndices.Add(underIndices[i+1]); badIndices.Add(underIndices[i+2]); }
                        }
                        if (mutation == "fused-floors-interior")
                        {
                            // Add a small wrong triangle BETWEEN grid rays, retaining
                            // every valid floor triangle. Only interior validation can reject it.
                            foreach (Vector3 witness in physicalWitnesses)
                            {
                                var extra = new[] { witness+new Vector3(.13f,0,.13f), witness+new Vector3(.37f,0,.13f), witness+new Vector3(.13f,0,.37f) };
                                bool usable = true;
                                for (int i = 0; i < extra.Length; i++)
                                {
                                    Vector3 p = extra[i];
                                    if (!TryBridgeHeight(nativeBridgeColliders,p.x,p.z,out float d) || !TryRayHeight(reference,p.x,p.z,out float g) || Mathf.Abs(d-g)<=.5f) { usable=false; break; }
                                    p.y=(i==0?g:d)+.16f; extra[i]=p;
                                }
                                if (!usable) continue;
                                int first=badVertices.Length; badVertices=badVertices.Concat(extra).ToArray();
                                badIndices.Add(first); badIndices.Add(first+2); badIndices.Add(first+1);
                                changedTriangles=1; changedVertices=3; break;
                            }
                        }
                        if (mutation == "under-mask-cleared")
                        {
                            changedMaskPixels=underMask.Pixels.Count(p=>p.r!=0||p.g!=0||p.b!=0||p.a!=0);
                            badMask=new FogMaskSnapshot { Pixels=new Color32[underMask.Pixels.Length], World=underMask.World, Width=underMask.Width, Height=underMask.Height };
                        }
                        var control = new JObject { ["mutation"] = mutation, ["changedTriangles"] = changedTriangles,
                            ["changedVertices"] = changedVertices, ["changedMaskPixels"] = changedMaskPixels, ["rejected"] = false };
                        controls.Add(control);
                        Require(changedTriangles+changedVertices+changedMaskPixels>0, "Bridge negative control did not mutate its input: "+mutation);
                        var failedMetrics = new JObject(); control["metrics"] = failedMetrics;
                        try { CheckBridgeLayers(host,fog,reference,nativeBridgeColliders,badVertices,badIndices.ToArray(),
                            deckVertices,deckIndices,badMask,deckMask,failedMetrics); }
                        catch (InvalidOperationException error) when (mutation=="under-mask-cleared"
                            ? error.Message=="Layer-only refresh changed actual fog mask pixels or world mapping"
                            : error.Message.StartsWith("Actual emitted fog does not follow both saved physical floors:",StringComparison.Ordinal))
                        { control["rejected"]=true; control["reason"]=error.Message; }
                        Require((bool)control["rejected"], "Bridge gate accepted corrupted geometry: "+mutation);
                        if (mutation=="fused-floors-interior")
                        {
                            var sample=(JObject)failedMetrics["underFeet"];
                            bool fullRays=(int)sample["groundWitnessMatches"]==physicalWitnesses.Length && (int)sample["deckWitnessMatches"]==physicalWitnesses.Length;
                            control["retainedFullBaselineRayCoverage"]=fullRays;
                            Require(fullRays && (int)sample["unmatchedTriangleSamples"]>0, "Fused-floor control did not isolate triangle interior validation");
                        }
                    }
                    foreach(var step in CaptureFogComparison(host, ground, fog, location, new Vector3(x,floor,z), id+"-under")) yield return step;
                    if(id=="z_09_12") foreach(var step in CaptureDryBridgeComparison(host,ground,fog,location,reference,nativeBridgeColliders,row)) yield return step;
                }
                fog.Rebuild(focus, false);
                foreach(var step in CaptureFogComparison(host, ground, fog, location, focus, id)) yield return step;
                Object.DestroyImmediate(host); Object.DestroyImmediate(refMesh);
                var unload = SceneManager.UnloadSceneAsync(scene); while (unload != null && !unload.isDone) yield return null;
            }
        }
        static IEnumerable<object> CaptureDryBridgeComparison(GameObject host,Renderer ground,RoaFogOfWar fog,LocationDefinition location,
            MeshCollider reference,Collider[] decks,JObject row)
        {
            // The central lower floor is underwater. Inspect the real dry
            // western abutment without hiding water, rails or bridge geometry.
            // These are diagnostic reference heights, not a new walking route.
            var observer=new Vector3(13.234315f,0,28.398683f);
            float floor=RayHeight(reference,observer.x,observer.z);
            Require(TryBridgeHeight(decks,observer.x,observer.z,out float deck),"Dry bridge observer missed actual deck");
            var witness=new Vector3(20.710608f,0,35.905682f);
            witness.y=RayHeight(reference,witness.x,witness.z);
            Require(TryBridgeHeight(decks,witness.x,witness.z,out float witnessDeck)&&witnessDeck-witness.y>.5f,"Dry abutment lacks separate physical floors");
            var upperWitness=new Vector3(22.235422f,0,32.755294f);
            Require(TryBridgeHeight(decks,upperWitness.x,upperWitness.z,out float upperHeight),"Dry upper witness missed actual deck");
            upperWitness.y=upperHeight;
            var views=new[] {
                (name:"low",view:new DiagnosticView { Position=new Vector3(13.407045f,4.8f,41.813979f),Target=new Vector3(21.581930f,2.8f,34.105461f),Purpose="Dry abutment lower-floor diagnostic; normal opaque water/deck/rails retained; no walkable underpass claim" }),
                (name:"upper",view:new DiagnosticView { Position=new Vector3(13.407045f,7.8f,41.813979f),Target=new Vector3(21.581930f,3f,34.105461f),Purpose="Dry abutment upper-deck diagnostic; normal opaque scene retained" }) };
            FogMaskSnapshot before=null;
            var evidence=new JObject { ["observerXZ"]=Coordinates(observer),["groundReferenceFeet"]=floor,["deckReferenceFeet"]=deck,
                ["lowerWitness"]=Coordinates(witness),["witnessDeck"]=witnessDeck,["upperWitness"]=Coordinates(upperWitness),["standingLowerRouteClaimed"]=false };
            row["dryAbutmentCapture"]=evidence;
            foreach(var state in new[] { (name:"ground-reference",height:floor),(name:"deck-reference",height:deck) })
            {
                observer.y=state.height; fog.Build(location); fog.Rebuild(observer,false);
                foreach(var step in NextPlayerFrame()) yield return step;
                var mask=CaptureMask(fog);
                if(before==null) before=mask;
                else Require(before.Width==mask.Width&&before.Height==mask.Height&&before.World.Equals(mask.World)&&before.Pixels.SequenceEqual(mask.Pixels),"Dry abutment reference feet changed actual mask");
                var material=CurrentFogMesh(fog).GetComponent<MeshRenderer>().sharedMaterial;
                var texture=(Texture2D)material.GetTexture("_VisibilityMask");
                Color pixel=texture.GetPixelBilinear((witness.x-mask.World.x)*mask.World.z,(witness.z-mask.World.y)*mask.World.w);
                evidence["witnessMaskStrength"]=Mathf.Max(pixel.r,pixel.g);
                Require(Mathf.Max(pixel.r,pixel.g)>=.75f,"Dry lower-floor witness is outside visible fog");
                foreach(var view in views) foreach(var step in CaptureFogComparison(host,ground,fog,location,observer,"z_09_12-dry-"+state.name+"-"+view.name,view.view)) yield return step;
            }
            evidence["sameMaskAcrossReferenceFeet"]=true;
            var dryContourFocus=new Vector3(.632764f,0,22.299427f);
            dryContourFocus.y=RayHeight(reference,dryContourFocus.x,dryContourFocus.z);
            fog.Build(location); fog.Rebuild(dryContourFocus,false);
            evidence["dryContourObserver"]=Coordinates(dryContourFocus);
            foreach(var step in NextPlayerFrame()) yield return step;
            foreach(var step in CaptureFogComparison(host,ground,fog,location,dryContourFocus,"z_09_12-dry-contour")) yield return step;
        }
        static IEnumerable<object> NextPlayerFrame()
        {
            // Object.Destroy is deferred in Play Mode. A manual camera render
            // during this Editor tick must not include the retired A/B overlay.
            int frame=Time.frameCount;
            while(Time.frameCount<=frame) yield return null;
        }
        static IEnumerable<object> CaptureFogComparison(GameObject host, Renderer ground, RoaFogOfWar fog, LocationDefinition location, Vector3 focus, string label,DiagnosticView comparisonView=null)
        {
            const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
            HashSet<int> visible=null,explored=null;
            // Freeze framing before switching presentation. Both versions use
            // the same camera and include the whole world-space mask bounds.
            var mask = CaptureMask(fog);
            var vertices = WorldVertices(CurrentFogMesh(fog));
            float minX=mask.World.x, minZ=mask.World.y;
            float maxX=minX+1f/mask.World.z, maxZ=minZ+1f/mask.World.w;
            var inside=vertices.Where(p=>p.x>=minX&&p.x<=maxX&&p.z>=minZ&&p.z<=maxZ).ToArray();
            Require(inside.Length>0,"Full mask framing has no physical geometry");
            var bounds=new Bounds(new Vector3((minX+maxX)*.5f,(inside.Min(p=>p.y)+inside.Max(p=>p.y))*.5f,(minZ+maxZ)*.5f),
                new Vector3(maxX-minX,Mathf.Max(.1f,inside.Max(p=>p.y)-inside.Min(p=>p.y)),maxZ-minZ));
            var fullView=comparisonView==null?FitMaskView(bounds):null;
            foreach (bool smooth in new[] { false,true })
            {
                fog.Build(location);
                if (!smooth) RoaStvorFogPilotProbe.LegacyPresentation(fog);
                fog.Rebuild(focus,false);
                foreach(var step in NextPlayerFrame()) yield return step;
                var v=(HashSet<int>)typeof(RoaFogOfWar).GetField("_visible",hidden).GetValue(fog);
                var e=(HashSet<int>)typeof(RoaFogOfWar).GetField("_explored",hidden).GetValue(fog);
                if (!smooth) { visible=new HashSet<int>(v); explored=new HashSet<int>(e); }
                else Require(visible.SetEquals(v) && explored.SetEquals(e),"Actual saved A/B visibility identities changed "+label);
                var overlay=(GameObject)typeof(RoaFogOfWar).GetField("_overlayRoot",hidden).GetValue(fog);
                Require(fog.GetComponentsInChildren<MeshFilter>(true).Count(m=>m.sharedMesh!=null&&m.sharedMesh.name=="VisibilityTileShadingMesh")==1,"A/B retained a retired overlay past the next game frame");
                var mats=overlay.GetComponent<MeshRenderer>().sharedMaterials;
                Require(mats.Length==(smooth?1:2) && mats.All(m=>m!=null&&m.shader.isSupported),"A/B actual shader unsupported");
                Require((mats[0].shader.name=="Kromka/VisibilityGroundFog")==smooth,"A/B presentation route differs");
                Capture(host,ground,focus,label+(smooth?"-continuous":"-legacy"),comparisonView);
                if(fullView!=null) Capture(host,ground,focus,label+"-full-mask"+(smooth?"-continuous":"-legacy"),fullView);
            }
        }
        static Vector3 BridgePoint(RoaSectorSurface.Route bridge,float fraction)
        {
            var points = bridge.points != null && bridge.points.Length > 1 ? bridge.points : new[] { bridge.a, bridge.b };
            float length = 0; for (int i = 1; i < points.Length; i++) length += Vector2.Distance(new Vector2(points[i-1].x, points[i-1].z), new Vector2(points[i].x, points[i].z));
            float remaining = length * fraction;
            for (int i = 1; i < points.Length; i++)
            { float step = Vector2.Distance(new Vector2(points[i-1].x, points[i-1].z), new Vector2(points[i].x, points[i].z)); if (remaining <= step) return Vector3.Lerp(points[i-1].Vector, points[i].Vector, step > 0 ? remaining / step : 0); remaining -= step; }
            return points[points.Length - 1].Vector;
        }
        static Renderer Ground(Transform parent, string kind)
        {
            var go = new GameObject("ActualFixtureGround"); go.transform.SetParent(parent, false);
            if (kind == "transformed-ground") { go.transform.position = new Vector3(2, 6, -3); go.transform.rotation = Quaternion.Euler(8, 27, 3); go.transform.localScale = new Vector3(1.1f, .9f, 1.2f); }
            int n = 80; var vertices = new Vector3[(n + 1) * (n + 1)]; var triangles = new int[n * n * 6]; int k = 0;
            for (int z = 0; z <= n; z++) for (int x = 0; x <= n; x++)
            {
                float px = x * .6f - 24, pz = z * .6f - 24;
                float h = kind == "retained-room" ? 4f : kind == "lowered-shore"
                    ? -5 + .25f * Mathf.Abs(px + .37f) + .12f * Mathf.Sin(pz * .8f)
                    : 2 + .45f * Mathf.Abs(px + .37f) + .18f * Mathf.Sin(pz * 1.3f);
                int i = z * (n + 1) + x; vertices[i] = new Vector3(px, h, pz);
                if (x == n || z == n) continue;
                int b = i + 1, c = i + n + 1, d = c + 1;
                triangles[k++] = i; triangles[k++] = c; triangles[k++] = b; triangles[k++] = b; triangles[k++] = c; triangles[k++] = d;
            }
            var mesh = new Mesh { name = "OverlayActualFixture", vertices = vertices, triangles = triangles }; mesh.RecalculateNormals(); mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh; var renderer = go.AddComponent<MeshRenderer>();
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit")); mat.color = new Color(.5f, .42f, .31f); renderer.sharedMaterial = mat;
            go.AddComponent<MeshCollider>().sharedMesh = mesh; return renderer;
        }
        static void BindLoader(RoaLocationLoader loader, Renderer ground, LocationDefinition location)
        {
            typeof(RoaLocationLoader).GetProperty("SurfaceOverlay").GetSetMethod(true).Invoke(loader, new object[] { new RoaSurfaceOverlaySampler(ground) });
            typeof(RoaLocationLoader).GetProperty("CurrentGroundRenderer").GetSetMethod(true).Invoke(loader, new object[] { ground });
            typeof(RoaLocationLoader).GetProperty("Current").GetSetMethod(true).Invoke(loader, new object[] { location });
        }
        static MeshFilter FindMesh(Transform root, string name)
        { var f = root.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(x => x.sharedMesh != null && x.sharedMesh.name == name); Require(f != null, "Output mesh missing " + name); return f; }
        static Vector3[] WorldVertices(MeshFilter f) => f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray();
        sealed class FogMaskSnapshot
        {
            public Color32[] Pixels;
            public Vector4 World;
            public int Width, Height;
        }
        static FogMaskSnapshot CaptureMask(RoaFogOfWar fog)
        {
            var material = CurrentFogMesh(fog).GetComponent<MeshRenderer>().sharedMaterial;
            Require(material!=null&&material.HasProperty("_VisibilityMask"),"Current presentation has no visibility mask property");
            var texture = material.GetTexture("_VisibilityMask") as Texture2D;
            Require(texture!=null,"Actual fog mask missing for feet-state snapshot");
            return new FogMaskSnapshot { Pixels=texture.GetPixels32(), World=material.GetVector("_MaskWorld"), Width=texture.width, Height=texture.height };
        }
        static MeshFilter CurrentFogMesh(RoaFogOfWar fog)
        {
            var root=(GameObject)typeof(RoaFogOfWar).GetField("_overlayRoot",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(fog);
            Require(root!=null,"Current fog overlay missing");
            var mesh=root.GetComponent<MeshFilter>();
            Require(mesh!=null&&mesh.sharedMesh!=null&&mesh.sharedMesh.name=="VisibilityTileShadingMesh","Current fog mesh missing");
            return mesh;
        }
        static bool TryRayHeight(Collider collider, float x, float z, out float height)
        {
            Bounds bounds = collider.bounds;
            bool found = collider.Raycast(new Ray(new Vector3(x, bounds.max.y + 10, z), Vector3.down), out var hit, bounds.size.y + 20);
            height = found ? hit.point.y : 0;
            return found && hit.normal.y > .25f;
        }
        static bool TryBridgeHeight(Collider[] colliders, float x, float z, out float height)
        {
            bool found = false; height = float.MinValue;
            foreach (var collider in colliders)
                if (TryRayHeight(collider, x, z, out float candidate)) { height = Mathf.Max(height, candidate); found = true; }
            return found;
        }
        static Vector3[] CheckBridgeLayers(GameObject host, RoaFogOfWar fog, MeshCollider ground, Collider[] decks,
            Vector3[] underVertices, int[] underIndices, Vector3[] deckVertices, int[] deckIndices,
            FogMaskSnapshot underMask, FogMaskSnapshot deckMask, JObject metrics)
        {
            const float bias = .16f;
            bool sameMask = underMask.Width==deckMask.Width && underMask.Height==deckMask.Height
                && underMask.World.Equals(deckMask.World) && underMask.Pixels.SequenceEqual(deckMask.Pixels);
            metrics["sameMaskAcrossFeet"] = sameMask;
            metrics["maskDimensions"] = new JArray(underMask.Width,underMask.Height);
            metrics["underMaskWorld"] = new JArray(underMask.World.x,underMask.World.y,underMask.World.z,underMask.World.w);
            metrics["deckMaskWorld"] = new JArray(deckMask.World.x,deckMask.World.y,deckMask.World.z,deckMask.World.w);
            Require(sameMask,"Layer-only refresh changed actual fog mask pixels or world mapping");
            var material = FindMesh(fog.transform, "VisibilityTileShadingMesh").GetComponent<MeshRenderer>().sharedMaterial;
            var mask = material.GetTexture("_VisibilityMask") as Texture2D;
            Vector4 maskWorld = material.GetVector("_MaskWorld");
            Require(mask != null, "Actual fog mask missing for independent bridge footprint");
            var points = new List<Vector3>(); var deckHeights = new List<float>();
            // Choose witnesses from physical collision + nonzero mask, independently
            // of the emitted fog. Missing geometry cannot remove its own test samples.
            Bounds bounds = decks[0].bounds; foreach (var collider in decks) bounds.Encapsulate(collider.bounds);
            for (float z = bounds.min.z + .37f; z < bounds.max.z; z += 1f)
            for (float x = bounds.min.x + .37f; x < bounds.max.x; x += 1f)
            {
                float u = (x - maskWorld.x) * maskWorld.z, v = (z - maskWorld.y) * maskWorld.w;
                if (u < 0 || u > 1 || v < 0 || v > 1) continue;
                Color pixel = mask.GetPixelBilinear(u, v);
                if (Mathf.Max(pixel.r, pixel.g) < .75f || !TryRayHeight(ground, x, z, out float floor)
                    || !TryBridgeHeight(decks, x, z, out float deck) || Mathf.Abs(deck - floor) <= .5f) continue;
                points.Add(new Vector3(x, floor, z)); deckHeights.Add(deck);
            }
            metrics["independentFootprintPoints"] = points.Count;
            metrics["witnessSelection"] = "1m physical ground/deck intersection grid, gap>0.5m, actual fog mask>=0.75";
            foreach (var state in new[] { (name: "underFeet", vertices: underVertices, indices: underIndices),
                                          (name: "deckFeet", vertices: deckVertices, indices: deckIndices) })
            {
                var row = new JObject(); metrics[state.name] = row;
                int groundSamples = 0, deckSamples = 0, unmatched = 0; float worst = 0;
                for (int i = 0; i < state.indices.Length; i += 3)
                {
                    Vector3 a = state.vertices[state.indices[i]], b = state.vertices[state.indices[i + 1]], c = state.vertices[state.indices[i + 2]];
                    foreach (var p in new[] { a, b, c, (a+b)*.5f, (b+c)*.5f, (c+a)*.5f, (a+b+c)/3f })
                    {
                        if (!TryBridgeHeight(decks, p.x, p.z, out float deck) || !TryRayHeight(ground, p.x, p.z, out float floor)
                            || Mathf.Abs(deck-floor) <= .5f) continue;
                        float floorError = Mathf.Abs(p.y-floor-bias), deckError = Mathf.Abs(p.y-deck-bias);
                        worst = Mathf.Max(worst, Mathf.Min(floorError, deckError));
                        if (floorError <= .045f) groundSamples++; else if (deckError <= .1f) deckSamples++; else unmatched++;
                    }
                }
                row["groundTriangleSamples"] = groundSamples; row["deckTriangleSamples"] = deckSamples;
                row["unmatchedTriangleSamples"] = unmatched; row["worstPhysicalFloorError"] = worst;
                var node = new GameObject("IndependentEmittedFogRayReference"); node.transform.SetParent(host.transform, false);
                var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, vertices = state.vertices, triangles = state.indices };
                int groundMatches = 0, deckMatches = 0;
                try
                {
                    var emitted = node.AddComponent<MeshCollider>(); emitted.sharedMesh = mesh; Physics.SyncTransforms();
                    for (int i = 0; i < points.Count; i++)
                    {
                        Vector3 p = points[i];
                        if (emitted.Raycast(new Ray(new Vector3(p.x,p.y+bias+.2f,p.z),Vector3.down),out var groundHit,.4f)
                            && Mathf.Abs(groundHit.point.y-p.y-bias) <= .045f) groundMatches++;
                        if (emitted.Raycast(new Ray(new Vector3(p.x,deckHeights[i]+bias+.2f,p.z),Vector3.down),out var deckHit,.4f)
                            && Mathf.Abs(deckHit.point.y-deckHeights[i]-bias) <= .1f) deckMatches++;
                    }
                }
                finally { Object.DestroyImmediate(node); Object.DestroyImmediate(mesh); }
                row["groundWitnessMatches"] = groundMatches; row["deckWitnessMatches"] = deckMatches;
            }
            // All metrics survive a failed assertion in the per-case report.
            Require(points.Count >= 3, "Independent nontransparent ground/deck footprint has fewer than three distinct witnesses");
            foreach (string name in new[] { "underFeet", "deckFeet" })
            {
                var row = (JObject)metrics[name];
                Require((int)row["groundTriangleSamples"] >= 3 && (int)row["deckTriangleSamples"] >= 3
                    && (int)row["unmatchedTriangleSamples"] == 0 && (int)row["groundWitnessMatches"] == points.Count
                    && (int)row["deckWitnessMatches"] == points.Count,
                    "Actual emitted fog does not follow both saved physical floors: " + name);
            }
            return points.ToArray();
        }
        static JObject CheckMesh(MeshFilter filter, MeshCollider reference, float bias)
        {
            var vertices = WorldVertices(filter); var indices = filter.sharedMesh.triangles; Require(indices.Length > 0, "Empty actual output mesh");
            double worst = 0; int count = 0;
            for (int i = 0; i < indices.Length; i += 3)
            {
                var a = vertices[indices[i]]; var b = vertices[indices[i + 1]]; var c = vertices[indices[i + 2]];
                foreach (var q in new[] { a, b, c, (a + b) * .5f, (b + c) * .5f, (c + a) * .5f, (a + b + c) / 3f })
                { double error = Math.Abs(q.y - RayHeight(reference, q.x, q.z) - bias); worst = Math.Max(worst, error); count++; }
            }
            Require(worst <= .045, "Projected triangle crosses ridge: " + filter.sharedMesh.name + " error=" + worst);
            return new JObject { ["vertices"] = vertices.Length, ["triangles"] = indices.Length / 3, ["raySamples"] = count, ["worstInteriorError"] = worst, ["bias"] = bias };
        }
        static JObject CheckStops(RoaWorldExitBoundary boundary, MeshCollider reference)
        {
            var stops = boundary.GetComponentsInChildren<MeshCollider>(true).Where(x => x.name.StartsWith("ClosedBoundary") || x.name.StartsWith("EdgeStop_")).ToArray();
            Require(stops.Length == 4 && boundary.LockedColliderCount == 2, "Boundary lost or duplicated side stops");
            float minBase = float.MaxValue, maxTop = float.MinValue;
            foreach (var stop in stops)
            {
                var v = stop.sharedMesh.vertices.Select(stop.transform.TransformPoint).ToArray();
                for (int i = 0; i < v.Length; i += 4) for (int j = 0; j < 2; j++)
                {
                    Vector3 p = v[i + j]; float ground = RayHeight(reference, Mathf.Clamp(p.x, -12, 12), Mathf.Clamp(p.z, -12, 12));
                    float bottom = p.y - ground, top = v[i + 2 + j].y - ground;
                    Require(Mathf.Abs(bottom + .1f) < .02f && Mathf.Abs(top - 4) < .02f, "Stop is floating or wrong height " + stop.name + ": " + bottom + "/" + top);
                    minBase = Mathf.Min(minBase, bottom); maxTop = Mathf.Max(maxTop, top);
                }
            }
            return new JObject { ["count"] = stops.Length, ["closed"] = 2, ["base"] = minBase, ["top"] = maxTop };
        }
        static float RayHeight(MeshCollider collider, float x, float z)
        {
            // A two-kilometre ray loses float precision at exact shared vertices
            // of a transformed mesh. Start just above this physical reference.
            Bounds bounds = collider.bounds;
            Require(collider.Raycast(new Ray(new Vector3(x, bounds.max.y + 10, z), Vector3.down), out RaycastHit hit,
                bounds.size.y + 20), "Independent ground ray missed " + x + "," + z);
            return hit.point.y;
        }
        sealed class DiagnosticView
        {
            public Vector3 Position, Target;
            public float FieldOfView=52;
            public string Purpose;
            public Bounds? CompleteBounds;
        }
        static Vector3[] Corners(Bounds bounds)
        {
            return (from x in new[] { bounds.min.x,bounds.max.x }
                    from y in new[] { bounds.min.y,bounds.max.y }
                    from z in new[] { bounds.min.z,bounds.max.z } select new Vector3(x,y,z)).ToArray();
        }
        static bool InsideFrustum(Camera camera, Bounds bounds)
        {
            return Corners(bounds).All(p=> { var q=camera.WorldToViewportPoint(p); return q.z>camera.nearClipPlane&&q.x>=.04f&&q.x<=.96f&&q.y>=.04f&&q.y<=.96f; });
        }
        static DiagnosticView FitMaskView(Bounds bounds)
        {
            var node=new GameObject("MaskFramingCalculation"); var camera=node.AddComponent<Camera>();
            try
            {
                camera.fieldOfView=52; camera.aspect=1280f/720; camera.nearClipPlane=.1f;
                var direction=new Vector3(16,32,-24).normalized;
                float distance=Mathf.Max(12,bounds.size.magnitude);
                for(int i=0;i<40;i++)
                {
                    camera.transform.position=bounds.center+direction*distance; camera.transform.LookAt(bounds.center);
                    if(InsideFrustum(camera,bounds)) return new DiagnosticView { Position=camera.transform.position,Target=bounds.center,
                        Purpose="Complete mask bounds, ordinary opaque scene; hidden water/deck portions remain occluded",CompleteBounds=bounds };
                    distance*=1.1f;
                }
                throw new InvalidOperationException("Cannot fit complete physical mask bounds");
            }
            finally { Object.DestroyImmediate(node); }
        }
        static JArray Coordinates(Vector3 point) => new JArray(point.x,point.y,point.z);
        static void Capture(GameObject host, Renderer ground, Vector3 focus, string label, DiagnosticView view=null)
        {
            var camNode = new GameObject("OverlayProbeCamera"); var camera = camNode.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.19f, .22f, .25f); camera.nearClipPlane = .1f; camera.farClipPlane = 600;
            camera.transform.position = view?.Position ?? focus + new Vector3(16, 20, -20);
            camera.transform.LookAt(view?.Target ?? focus); camera.fieldOfView = view?.FieldOfView ?? 52;
            var lightNode = new GameObject("OverlayProbeSun");
            if (!Object.FindObjectsByType<Light>(FindObjectsSortMode.None).Any(x => x.enabled && x.type == LightType.Directional))
            { var light = lightNode.AddComponent<Light>(); light.type = LightType.Directional; light.intensity = 1.2f; lightNode.transform.rotation = Quaternion.Euler(48, -35, 0); }
            foreach (var size in new[] { new Vector2Int(1280, 720), new Vector2Int(896, 414) })
            {
                camera.aspect=size.x/(float)size.y;
                if(view?.CompleteBounds!=null) Require(InsideFrustum(camera,view.CompleteBounds.Value),"Full mask bounds cropped at "+size);
                string name = label + (size.x == 1280 ? "-pc" : "-mobile") + ".png", path = Path.Combine(Folder, name);
                var rt = RenderTexture.GetTemporary(size.x, size.y, 24); var previous = RenderTexture.active; camera.targetTexture = rt; camera.Render(); RenderTexture.active = rt;
                var image = new Texture2D(size.x, size.y, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, size.x, size.y), 0, 0); image.Apply(); File.WriteAllBytes(path, image.EncodeToPNG());
                RenderTexture.active = previous; camera.targetTexture = null; RenderTexture.ReleaseTemporary(rt); Object.DestroyImmediate(image);
                Images.Add(new JObject { ["name"] = name, ["path"] = path, ["sha256"] = Hash(path), ["width"] = size.x, ["height"] = size.y,
                    ["diagnosticCamera"] = true, ["mobileGeometryLODClaimed"] = false,
                    ["cameraPosition"]=Coordinates(camera.transform.position),["cameraTarget"]=Coordinates(view?.Target??focus),["fieldOfView"]=camera.fieldOfView,
                    ["focus"]=Coordinates(focus),["purpose"]=view?.Purpose??"Original diagnostic comparison",
                    ["completeMaskBoundsInFrustum"]=view?.CompleteBounds!=null,
                    ["framingBounds"]=view?.CompleteBounds==null?null:new JObject { ["center"]=Coordinates(view.CompleteBounds.Value.center),["size"]=Coordinates(view.CompleteBounds.Value.size) } });
            }
            Object.DestroyImmediate(camNode); Object.DestroyImmediate(lightNode);
        }
        static string Hash(string path) { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant(); }
        static void Require(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
    }
}
#endif
