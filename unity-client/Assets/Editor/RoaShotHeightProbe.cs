#if UNITY_EDITOR
using System;
using System.Collections;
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
    public static class RoaShotHeightProbe
    {
        const string Key = "RoaShotHeightProbe.active";
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static string Output => Environment.GetEnvironmentVariable("ROA_SHOT_HEIGHT_OUT");
        static RoaShotHeightProbe()
        {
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
            Require(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit PlayMode first");
            Require(!string.IsNullOrEmpty(Output), "ROA_SHOT_HEIGHT_OUT required");
            Directory.CreateDirectory(Output);
            EditorSceneManager.playModeStartScene = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetBool(Key, true); SessionState.SetInt(Key + ".exit", 1);
            EditorApplication.isPlaying = true;
        }
        static void Audit()
        {
            var cases = new JArray(); Exception failure = null;
            bool aimOnly = Environment.GetEnvironmentVariable("ROA_SHOT_HEIGHT_AIM_ONLY") == "1";
            try
            {
                Require(Application.isPlaying, "Runtime probe requires PlayMode");
                var prefab = RoaApocalypseModels.Weapon("pistol");
                Require(prefab != null, "Actual imported pistol missing");
                foreach (float groundY in new[] { -12f, 0f, 28f })
                {
                    var host = new GameObject("ShotHeightRuntimeFixture");
                    var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    ground.name = "Ground"; ground.transform.SetParent(host.transform, false);
                    ground.transform.position = new Vector3(0, groundY - .5f, 0);
                    ground.transform.localScale = new Vector3(30, 1, 30);
                    var groundRenderer = ground.GetComponent<Renderer>();
                    var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                    material.color = new Color(.45f, .38f, .28f); groundRenderer.sharedMaterial = material;
                    var sampler = new RoaSurfaceOverlaySampler(groundRenderer);
                    var loader = host.AddComponent<RoaLocationLoader>();
                    typeof(RoaLocationLoader).GetProperty("SurfaceOverlay").GetSetMethod(true).Invoke(loader, new object[] { sampler });
                    var effectsRoot = new GameObject("EffectsParent"); effectsRoot.transform.SetParent(host.transform, false);
                    effectsRoot.transform.position = new Vector3(1, 3, -1);
                    var polish = effectsRoot.AddComponent<RoaCombatPresentationFx>();
                    var fx = effectsRoot.AddComponent<RoaCombatFx>(); fx.Polish = polish; fx.Loader = loader;
                    var actor = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                    actor.name = "Actor"; actor.transform.SetParent(host.transform, false);
                    Object.DestroyImmediate(actor.GetComponent<Collider>());
                    actor.transform.position = new Vector3(0, groundY + .9f, 0);
                    actor.transform.rotation = Quaternion.Euler(0, 38, 0);
                    var view = actor.AddComponent<RoaCharacterView>();
                    Transform main = Weapon(prefab, actor.transform, false, out Transform grip),
                        off = Weapon(prefab, actor.transform, true, out _);
                    var weapon = new RoaWeaponView(); Field(weapon, "_socketMuzzle", main); Field(view, "_weapon", weapon);
                    Field(weapon, "_socketGrip", grip);
                    var offhand = new RoaOffhandWeaponView(); Field(offhand, "_socketMuzzle", off); Field(view, "_offhandWeapon", offhand);
                    var player = actor.AddComponent<RoaPlayerController>(); player.View = view; player.enabled = false;
                    var socket = host.AddComponent<RoaSocketClient>(); // Remains disconnected: no accounts, server or saves.
                    var combat = host.AddComponent<RoaCombat>(); combat.Player = player; combat.Socket = socket; combat.Fx = fx; combat.enabled = false;
                    var remotes = host.AddComponent<RoaRemotePlayers>(); remotes.enabled = false; fx.RemotePlayers = remotes;
                    Register(remotes, "Remote", "_remotes", "remote", actor, view);
                    var enemies = host.AddComponent<RoaEnemies>(); enemies.enabled = false;
                    Register(enemies, "Enemy", "_enemies", "npc", actor, view);
                    fx.Configure(null, enemies);
                    Physics.SyncTransforms();
                    var target = new Vector3(6, groundY, 4);
                    if (aimOnly)
                    {
                        Require(view.TryGetAimPlaneY(out float aimHeight) && Mathf.Abs(aimHeight - grip.position.y) < .0001f,
                            "Aim plane rejected current grip height");
                        player.AimAtWorld(target);
                        var aim = (Vector3)typeof(RoaCharacterView).GetField("_aimPoint", Private).GetValue(view);
                        Require(Mathf.Abs(aim.y - grip.position.y) < .0001f, "Touch aim used ground instead of barrel plane");
                        float originalY = actor.transform.position.y;
                        actor.transform.position -= Vector3.up * grip.position.y;
                        Require(view.TryGetAimPlaneY(out aimHeight) && Mathf.Abs(aimHeight) < .0001f,
                            "A real zero-height grip was mistaken for a missing weapon");
                        player.AimAtWorld(target);
                        aim = (Vector3)typeof(RoaCharacterView).GetField("_aimPoint", Private).GetValue(view);
                        Require(Mathf.Abs(aim.y) < .0001f, "Zero-height aim fallback was stale");
                        actor.transform.position = new Vector3(actor.transform.position.x, originalY, actor.transform.position.z);
                        cases.Add(new JObject { ["groundY"] = groundY, ["aimOnly"] = true,
                            ["negativeAndZeroPlaneSupported"] = true, ["touchAimMatchesNativeGrip"] = true });
                        Capture(host, main.position, groundY);
                        fx.Clear(); Object.DestroyImmediate(host); Object.DestroyImmediate(material);
                        continue;
                    }
                    Require(ground.GetComponent<Collider>().Raycast(new Ray(target + Vector3.up * 100, Vector3.down), out RaycastHit hit, 200), "Ground reference missed");
                    foreach (string hand in new[] { "weapon", "offhand" })
                    {
                        var muzzle = hand == "weapon" ? main : off;
                        fx.Clear();
                        typeof(RoaCombat).GetMethod("PlayRangedVisual", Private).Invoke(combat, new object[] {
                            actor.transform.position, target, 0f, 0f, target.x, target.z, 0f, hand, "pistol", false });
                        VerifyVisual(fx, muzzle.position, "local " + hand);
                        object tracer = ((IEnumerable)typeof(RoaCombatPresentationFx).GetField("_tracers", Private).GetValue(polish))
                            .Cast<object>().First(x => (bool)x.GetType().GetField("Active").GetValue(x));
                        Vector3 end = (Vector3)tracer.GetType().GetField("End").GetValue(tracer);
                        Require(Mathf.Abs(end.y - (hit.point.y + 1.02f)) < .001f, "Local aim used old ground height");
                        var payload = new JObject { ["shooterId"] = "remote", ["startX"] = -1f, ["startY"] = 1.05f,
                            ["startZ"] = -1f, ["endX"] = target.x, ["endZ"] = target.z, ["handSlot"] = hand };
                        Require(fx.TryResolveShotEndpoints(payload, out Vector3 start, out end, out bool exact) && exact,
                            "Remote muzzle not resolved");
                        Require(Vector3.Distance(start, muzzle.position) < .0001f, "Remote start differs from current socket");
                        payload["shooterId"] = "npc"; payload["enemyShooter"] = true;
                        Require(fx.TryResolveShotEndpoints(payload, out start, out end, out exact) && exact
                            && Vector3.Distance(start, muzzle.position) < .0001f, "NPC used old relay height");
                        fx.Clear(); fx.PlayShot(start, end, "pistol", exact); VerifyVisual(fx, muzzle.position, "NPC " + hand);
                        actor.transform.position += Vector3.up * 2.5f;
                        Require(fx.TryResolveShotEndpoints(payload, out start, out end, out exact)
                            && Vector3.Distance(start, muzzle.position) < .0001f, "Shot retained previous actor height");
                        actor.transform.position -= Vector3.up * 2.5f;
                        cases.Add(new JObject { ["groundY"] = groundY, ["hand"] = hand, ["muzzleY"] = muzzle.position.y,
                            ["localRemoteNpc"] = true, ["translatedActor"] = true, ["nativeImportedPistol"] = true });
                    }
                    var legacy = new JObject { ["enemyShooter"] = true, ["startY"] = 1.05f,
                        ["originX"] = 0f, ["originZ"] = 0f, ["dirX"] = 1f, ["dirZ"] = 0f, ["endDist"] = 5f };
                    Require(RoaCombatFx.TryShotEndpoints(legacy, out Vector3 ls, out Vector3 le, sampler)
                        && Mathf.Abs(ls.y - hit.point.y - 1.12f) < .001f && Mathf.Abs(le.y - ls.y) < .001f,
                        "Unloaded NPC fallback uses flat Y");
                    Require(Mathf.Abs(RoaCombatFx.ResolveMissPoint(ls, target, "height-test").y - groundY - .08f) < .001f,
                        "Miss spark retained an absolute height clamp");
                    Capture(host, main.position, groundY);
                    fx.Clear(); Object.DestroyImmediate(host); Object.DestroyImmediate(material);
                }
            }
            catch (Exception e) { failure = e; Debug.LogException(e); }
            File.WriteAllText(Path.Combine(Output, "report.json"), new JObject {
                ["status"] = failure == null ? "PASS" : "FAIL", ["cases"] = cases, ["failure"] = failure?.ToString(),
                ["playMode"] = Application.isPlaying, ["serverConnected"] = false,
                ["reference"] = "Live imported pistol muzzle transform and independent ground Collider.Raycast",
                ["finishedUTC"] = DateTime.UtcNow.ToString("O") }.ToString());
            SessionState.SetInt(Key + ".exit", failure == null ? 0 : 1); EditorApplication.isPlaying = false;
        }
        static void Field(object obj, string name, object value) => obj.GetType().GetField(name, Private).SetValue(obj, value);
        static void Register(object registry, string nested, string field, string id, GameObject actor, RoaCharacterView view)
        {
            var type = registry.GetType().GetNestedType(nested, BindingFlags.NonPublic);
            var row = Activator.CreateInstance(type); type.GetField("Root").SetValue(row, actor);
            type.GetField(nested == "Remote" ? "View" : "CharacterView").SetValue(row, view);
            ((IDictionary)registry.GetType().GetField(field, Private).GetValue(registry)).Add(id, row);
        }
        static Transform Weapon(GameObject prefab, Transform actor, bool offhand, out Transform grip)
        {
            var mount = new GameObject("WeaponMount").transform; mount.SetParent(actor, false);
            mount.localPosition = new Vector3(offhand ? -.34f : .34f, .23f, .24f);
            var socket = new GameObject("HandSocket").transform; socket.SetParent(mount, false);
            var visual = Object.Instantiate(prefab, mount);
            var holds = RoaWeaponVisualGrip.Configure(visual, mount, socket, "pistol", true, false);
            Require(holds.Muzzle != null && holds.Primary != null, "Native pistol muzzle/grip missing");
            grip = holds.Primary; return holds.Muzzle;
        }
        static void VerifyVisual(RoaCombatFx fx, Vector3 muzzle, string label)
        {
            var flash = fx.transform.GetComponentsInChildren<Transform>().First(x => x.name == "DirectionalMuzzleFlash" && x.gameObject.activeInHierarchy);
            var tracer = fx.transform.GetComponentsInChildren<LineRenderer>().First(x => x.name == "PolishedTracerFx" && x.gameObject.activeInHierarchy);
            Require(Vector3.Distance(flash.position, muzzle) < .0001f && Vector3.Distance(tracer.GetPosition(0), muzzle) < .0001f,
                "Effect detached from muzzle: " + label);
        }
        static void Capture(GameObject host, Vector3 focus, float height)
        {
            var cam = new GameObject("ShotProbeCamera").AddComponent<Camera>();
            cam.transform.position = focus + new Vector3(5, 3, -5); cam.transform.LookAt(focus + Vector3.forward);
            cam.nearClipPlane = .01f; cam.farClipPlane = 60;
            var sun = new GameObject("ShotProbeSun").AddComponent<Light>(); sun.type = LightType.Directional;
            sun.transform.rotation = Quaternion.Euler(45, -30, 0); sun.intensity = 1;
            foreach (var size in new[] { new Vector2Int(1280, 720), new Vector2Int(844, 390) })
            {
                var target = RenderTexture.GetTemporary(size.x, size.y, 24); cam.targetTexture = target;
                var previous = RenderTexture.active; cam.Render(); RenderTexture.active = target;
                var png = new Texture2D(size.x, size.y, TextureFormat.RGB24, false);
                png.ReadPixels(new Rect(0, 0, size.x, size.y), 0, 0); png.Apply();
                File.WriteAllBytes(Path.Combine(Output, "ground-" + height + (size.x == 1280 ? "-desktop.png" : "-mobile.png")), png.EncodeToPNG());
                RenderTexture.active = previous; cam.targetTexture = null; RenderTexture.ReleaseTemporary(target); Object.DestroyImmediate(png);
            }
            Object.DestroyImmediate(cam.gameObject); Object.DestroyImmediate(sun.gameObject);
        }
        static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    }
}
#endif
