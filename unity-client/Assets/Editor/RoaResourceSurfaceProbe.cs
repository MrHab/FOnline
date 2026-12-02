#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaResourceSurfaceProbe
    {
        const string Key = "RoaResourceSurfaceProbe.active";
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static string Output => Environment.GetEnvironmentVariable("ROA_RESOURCE_SURFACE_OUT");
        static RoaResourceSurfaceProbe()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.playModeStateChanged += state => {
                if (!SessionState.GetBool(Key, false)) return;
                if (state == PlayModeStateChange.EnteredPlayMode) EditorApplication.delayCall += Audit;
                if (state == PlayModeStateChange.EnteredEditMode)
                {
                    SessionState.SetBool(Key, false);
                    if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetInt(Key + ".exit", 1));
                }
            };
        }
        public static void Run()
        {
            Require(!EditorApplication.isPlayingOrWillChangePlaymode, "Idle Edit mode required");
            Require(!string.IsNullOrEmpty(Output), "ROA_RESOURCE_SURFACE_OUT required");
            Directory.CreateDirectory(Output);
            Require(!File.Exists(Path.Combine(Output, "report.json")), "Use fresh output");
            EditorSceneManager.playModeStartScene = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetBool(Key, true); SessionState.SetInt(Key + ".exit", 1);
            EditorApplication.isPlaying = true;
        }
        static void Audit()
        {
            bool baseline = Environment.GetEnvironmentVariable("ROA_RESOURCE_SURFACE_BASELINE") == "1";
            bool renderOnly = Environment.GetEnvironmentVariable("ROA_RESOURCE_SURFACE_RENDER_ONLY") == "1";
            bool depletionOnly = Environment.GetEnvironmentVariable("ROA_RESOURCE_SURFACE_DEPLETION_ONLY") == "1";
            var cases = new JArray(); Exception failure = null; int mismatches = 0;
            try
            {
                Require(RoaApocalypseModels.TierNode("ore", 1) != null, "Imported resource prefab missing");
                foreach (float height in new[] { -12f, 0f, 28f })
                {
                    var host = new GameObject("ResourceSurfaceFixture");
                    host.transform.position = new Vector3(3, -2, 5);
                    var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    var sun = new GameObject("FixtureSun").AddComponent<Light>(); sun.transform.SetParent(host.transform,false);
                    sun.type=LightType.Directional;sun.intensity=1;sun.transform.rotation=Quaternion.Euler(45,-30,0);
                    ground.transform.SetParent(host.transform, false);
                    ground.transform.position = new Vector3(0, height - .5f, 0);
                    ground.transform.localScale = new Vector3(30, 1, 30);
                    var loader = host.AddComponent<RoaLocationLoader>();
                    typeof(RoaLocationLoader).GetProperty("SurfaceOverlay").GetSetMethod(true).Invoke(loader,
                        new object[] { new RoaSurfaceOverlaySampler(ground.GetComponent<Renderer>()) });
                    var player = new GameObject("Player").AddComponent<RoaPlayerController>(); player.enabled = false;
                    player.transform.SetParent(host.transform, false); player.transform.position = new Vector3(3, height + .9f, 1);
                    var socket = host.AddComponent<RoaSocketClient>();
                    var interaction = host.AddComponent<RoaInteraction>(); interaction.enabled = false;
                    interaction.Player = player; interaction.Loader = loader; interaction.Socket = socket;
                    Field(interaction, "_mapWidth", 160); Field(interaction, "_mapDepth", 160); Field(interaction, "_locationReady", true);
                    var row = new JObject { ["id"] = "surface_ore", ["tx"] = 80, ["tz"] = 80,
                        ["type"] = "ore", ["tier"] = 1, ["hp"] = 3, ["maxHp"] = 3 };
                    Invoke(interaction, "UpsertResource", row);
                    var resource = ((IDictionary)typeof(RoaInteraction).GetField("_resources", Private).GetValue(interaction))["surface_ore"];
                    var position = (Vector3)resource.GetType().GetField("Position").GetValue(resource);
                    var marker = (GameObject)resource.GetType().GetField("Marker").GetValue(resource);
                    Physics.SyncTransforms();
                    Require(ground.GetComponent<Collider>().Raycast(new Ray(new Vector3(1, height + 100, 1), Vector3.down), out RaycastHit hit, 200), "Independent ground reference missed");
                    bool poseMatches = Mathf.Abs(position.y - hit.point.y) < .001f && Mathf.Abs(marker.transform.position.y - hit.point.y) < .001f;
                    if (!poseMatches) mismatches++;
                    if (!baseline) Require(poseMatches, "Resource remained at old height " + height);
                    var mesh = marker.GetComponentsInChildren<Renderer>().First(r => r.enabled && r is MeshRenderer);
                    Vector3 expectedFocus = mesh.bounds.center + Vector3.up * (hit.point.y - marker.transform.position.y);
                    var camera = new GameObject("ResourceCamera").AddComponent<Camera>(); camera.tag = "MainCamera";
                    camera.transform.position = expectedFocus + new Vector3(8, 10, -8); camera.transform.LookAt(expectedFocus);
                    camera.orthographic = true; camera.orthographicSize = 7; camera.nearClipPlane = .01f; camera.farClipPlane = 120;
                    if (depletionOnly)
                    {
                        var authored = new GameObject("AuthoredDepletionWitness"); authored.transform.SetParent(host.transform,false);
                        authored.transform.position = new Vector3(1,height+2.75f,1);
                        ((IDictionary)typeof(RoaLocationLoader).GetField("_objectRoots",Private).GetValue(loader))["surface_ore"] = authored;
                        Invoke(interaction,"UpsertResource",row);
                        var visible = authored.GetComponentsInChildren<Renderer>().First(r=>r.enabled&&r is MeshRenderer);
                        Vector3 focus = visible.bounds.center;
                        camera.transform.position=focus+new Vector3(8,10,-8);camera.transform.LookAt(focus);
                        Vector3 click = camera.WorldToScreenPoint(focus);
                        Require(interaction.TryGatherAtScreenPoint(click),"Depletion witness was not selectable before exhaustion");
                        row["hp"]=0;Invoke(interaction,"UpsertResource",row);
                        Require(!authored.activeSelf&&!interaction.TryGatherAtScreenPoint(click),"Depleted node retained its visual or click target");
                        cases.Add(new JObject { ["surfaceY"]=height,["availableBeforeDepletion"]=true,
                            ["sameScreenPointRejectedAfterDepletion"]=true,["modelHiddenAfterDepletion"]=true });
                        Object.DestroyImmediate(camera.gameObject);Object.DestroyImmediate(host);continue;
                    }
                    var picks = new JArray();
                    foreach (var size in new[] { new Vector2Int(1280,720), new Vector2Int(844,390) })
                    {
                        camera.pixelRect = new Rect(0,0,size.x,size.y);
                        Vector3 screen = camera.WorldToScreenPoint(expectedFocus);
                        bool picked = !renderOnly && interaction.TryGatherAtScreenPoint(screen);
                        if (!baseline && !renderOnly) Require(picked, "Resource click missed its current height");
                        picks.Add(new JObject { ["width"] = size.x, ["height"] = size.y, ["pickedAtActualSurface"] = picked });
                        Capture(camera, height, size);
                    }
                    if (!baseline && !renderOnly)
                    {
                        ((HashSet<string>)typeof(RoaInteraction).GetField("_authoredResourceIds",Private).GetValue(interaction)).Add("surface_ore");
                        Invoke(interaction,"UpsertResource",row);
                        Require(resource.GetType().GetField("Marker").GetValue(resource) != null,
                            "A declared resource without a scene root lost its fallback visual");
                        var authored = new GameObject("AuthoredResource"); authored.transform.SetParent(host.transform,false);
                        authored.transform.position = new Vector3(1,height+2.75f,1);
                        ((IDictionary)typeof(RoaLocationLoader).GetField("_objectRoots",Private).GetValue(loader))["surface_ore"] = authored;
                        Invoke(interaction,"UpsertResource",row);
                        Require(Mathf.Abs(((Vector3)resource.GetType().GetField("Position").GetValue(resource)).y-authored.transform.position.y)<.001f,
                            "Authored resource ignored its current model height");
                        Require(resource.GetType().GetField("Marker").GetValue(resource)==null,"Authored resource acquired a duplicate model");
                        var authoredMesh=authored.GetComponentsInChildren<Renderer>().First(r=>r.enabled&&r is MeshRenderer);
                        camera.transform.position=authoredMesh.bounds.center+new Vector3(8,10,-8);camera.transform.LookAt(authoredMesh.bounds.center);
                        Require(interaction.TryGatherAtScreenPoint(camera.WorldToScreenPoint(authoredMesh.bounds.center)),"Authored node click missed");
                        player.transform.position += Vector3.right * 20;
                        Require(!interaction.TryGatherAtScreenPoint(camera.WorldToScreenPoint(authoredMesh.bounds.center)), "Distance limit lost");
                        player.transform.position -= Vector3.right * 20;
                        row["hp"] = 0; Invoke(interaction, "UpsertResource", row);
                        Require(!interaction.TryGatherAtScreenPoint(camera.WorldToScreenPoint(authoredMesh.bounds.center)), "Depleted resource selected");
                    }
                    cases.Add(new JObject { ["surfaceY"] = height, ["resourceY"] = position.y, ["markerY"] = marker.transform.position.y,
                        ["poseMatches"] = poseMatches, ["screenPicking"] = picks,
                        ["missingAuthoredRootFallback"] = !baseline && !renderOnly, ["authoredModelHeight"] = !baseline && !renderOnly });
                    Object.DestroyImmediate(camera.gameObject); Object.DestroyImmediate(host);
                }
                if (baseline) Require(mismatches == 2, "Expected old-height reproduction changed");
            }
            catch (Exception e) { failure = e; Debug.LogException(e); }
            File.WriteAllText(Path.Combine(Output,"report.json"), new JObject {
                ["status"] = failure != null ? "FAIL" : baseline ? "BUG_REPRODUCED" : "PASS", ["cases"] = cases,
                ["failure"] = failure?.ToString(), ["playMode"] = Application.isPlaying, ["serverConnected"] = false,
                ["functionalTestsSkipped"] = renderOnly,
                ["depletionOnly"] = depletionOnly,
                ["reference"] = "Imported ore prefab, live production interaction and independent ground Collider.Raycast",
                ["finishedUTC"] = DateTime.UtcNow.ToString("O") }.ToString());
            SessionState.SetInt(Key + ".exit", failure == null ? 0 : 1); EditorApplication.isPlaying = false;
        }
        static void Capture(Camera camera, float height, Vector2Int size)
        {
            var texture = RenderTexture.GetTemporary(size.x,size.y,24); camera.targetTexture = texture;
            camera.rect = new Rect(0,0,1,1);
            var previous = RenderTexture.active; camera.Render(); RenderTexture.active = texture;
            var png = new Texture2D(size.x,size.y,TextureFormat.RGB24,false);
            png.ReadPixels(new Rect(0,0,size.x,size.y),0,0); png.Apply();
            File.WriteAllBytes(Path.Combine(Output,"ground-"+height+(size.x==1280?"-desktop.png":"-mobile.png")),png.EncodeToPNG());
            RenderTexture.active=previous;camera.targetTexture=null;RenderTexture.ReleaseTemporary(texture);Object.DestroyImmediate(png);
        }
        static void Field(object obj,string name,object value)=>obj.GetType().GetField(name,Private).SetValue(obj,value);
        static object Invoke(object obj,string name,params object[] values)=>obj.GetType().GetMethod(name,Private).Invoke(obj,values);
        static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    }
}
#endif
