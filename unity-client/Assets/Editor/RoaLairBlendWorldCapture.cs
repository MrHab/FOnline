#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Capture authored placements without exercising or changing simulation state.
    [InitializeOnLoad]
    public static class RoaLairBlendWorldCapture
    {
        const string Pending = "RoaLairBlendWorldCapture.Pending";
        static RoaLairBlendWorldCapture()
        {
            EditorApplication.playModeStateChanged += s =>
            {
                if (s != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending, false)) return;
                SessionState.SetBool(Pending, false);
                Capture();
            };
        }
        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Use an owned batch editor");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetBool(Pending, true);
            EditorApplication.isPlaying = true;
        }
        static async void Capture()
        {
            string repo = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string previous = Path.Combine(repo, "art/models/lair-review/placement/all-lairs");
            string output = Path.Combine(repo,"art/models/lair-review/terrain-blend/all-sites");
            string revision;
            using(var hash=System.Security.Cryptography.SHA256.Create())
                revision=BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",new[]{"data/kromka/open-world-alife.json","data/kromka/lair-terrain-blend.json","data/kromka/lair-presentation.json","unity-client/Assets/Scripts/World/RoaLairTerrainBlend.cs","unity-client/Assets/Resources/RealmOfAshes/KromkaGround.shader"}.Select(f=>File.ReadAllText(Path.Combine(repo,f))))))).Replace("-","");
            bool resume=File.Exists(Path.Combine(output,"manifest.json"))&&JObject.Parse(File.ReadAllText(Path.Combine(output,"manifest.json")))["revision"]?.ToString()==revision;
            Directory.CreateDirectory(output);
            var result = new JObject { ["status"] = "RUNNING", ["revision"]=revision, ["mode"] = "Unity Play Mode, saved scenes, authored placements", ["cases"] = new JArray() };
            var cases = (JArray)result["cases"];
            try
            {
                var anchors = ((JArray)JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/kromka/open-world-alife.json")))["lairAnchors"]).OfType<JObject>().ToArray();
                foreach (var group in anchors.GroupBy(a => a["locationId"].Value<string>()))
                {
                    var missing = group.Where(a => a["enabled"]?.Value<bool>() != false && !(resume && Complete(output, a["id"].ToString())) && (NeedsBlend(a) || !Complete(previous, a["id"].ToString()))).ToArray();
                    RoaUnityLocationScene location = null;
                    Camera camera = null;
                    string failure = null;
                    if (missing.Length > 0)
                    {
                        try
                        {
                            EditorSceneManager.LoadSceneInPlayMode(KromkaLocationSceneCatalog.ScenePath(group.Key), new LoadSceneParameters(LoadSceneMode.Single));
                            await Awaitable.NextFrameAsync();
                            location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                            if (location?.GroundRenderer == null) throw new InvalidOperationException("Missing terrain " + group.Key);
                            var json = JObject.Parse(File.ReadAllText(Path.Combine(repo, group.Key.StartsWith("z_") ? "data/zones/authored/" + group.Key + ".json" : "data/locations/" + group.Key + ".json")));
                            json["alifeLairs"] = new JArray(group.Where(a => a["enabled"]?.Value<bool>() != false).Select(a => a.DeepClone()));
                            if (json["zone"] != null) json["zone"]["lairs"] = json["alifeLairs"].DeepClone();
                            var definition = json.ToObject<LocationDefinition>();
                            new GameObject("Capture terrain").AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(definition, null, location.GroundRenderer);
                            RoaZoneLairDressing.Build(definition, location.transform);
                            await Awaitable.NextFrameAsync();
                            Physics.SyncTransforms();
                            foreach (var c in Object.FindObjectsByType<Camera>(FindObjectsSortMode.None)) c.enabled = false;
                            camera = new GameObject("Lair capture camera").AddComponent<Camera>();
                            camera.orthographic = true;
                            camera.nearClipPlane = .05f;
                            camera.farClipPlane = 1500;
                            camera.clearFlags = CameraClearFlags.SolidColor;
                            camera.backgroundColor = new Color(.24f, .28f, .29f);
                            var light = new GameObject("Lair capture sunlight").AddComponent<Light>();
                            light.type = LightType.Directional;
                            light.intensity = 1.25f;
                            light.transform.rotation = Quaternion.Euler(48, -35, 0);
                        }
                        catch (Exception error) { failure = error.ToString(); Debug.LogException(error); }
                    }
                    foreach (var site in group)
                    {
                        string id = site["id"].Value<string>();
                        var row = (JObject)site.DeepClone();
                        cases.Add(row);
                        if (site["enabled"]?.Value<bool>() == false) row["captureStatus"] = "DISABLED";
                        else
                        {
                            try
                            {
                                if (!NeedsBlend(site) && Complete(previous, id))
                                {
                                    foreach (string view in new[] { "context", "close" })
                                        File.Copy(Path.Combine(previous, FileName(id, view)), Path.Combine(output, FileName(id, view)), true);
                                    row["captureStatus"] = "REUSED";
                                }
                                else if (resume && Complete(output, id)) row["captureStatus"] = "RESUMED";
                                else
                                {
                                    if (failure != null) throw new InvalidOperationException(failure);
                                    var root = location.GetComponentsInChildren<RoaLairSiteState>().Single(s => s.name.EndsWith(id, StringComparison.Ordinal));
                                    if ((root.transform.position - RoaCoords.ToUnity(site["x"].Value<float>(), site["z"].Value<float>())).sqrMagnitude > .001f)
                                        throw new InvalidOperationException("Placement mismatch " + id);
                                    var blend=root.GetComponentInChildren<RoaLairTerrainBlend>();
                                    if(NeedsBlend(site)&&blend==null)throw new InvalidOperationException("Missing lair blend profile "+id);
                                    row["blendMaterials"]=blend?.BlendedMaterials??0;row["protectedMaterials"]=blend?.ProtectedMaterials??0;
                                    location.GroundRenderer.SetPropertyBlock(null,0);blend?.SendMessage("LateUpdate");
                                    Vector3 center = root.transform.position + Vector3.up;
                                    camera.transform.position = center + new Vector3(35, 42, -50);
                                    camera.transform.LookAt(center);
                                    foreach (string view in new[] { "context", "close" })
                                    {
                                        camera.orthographicSize = view == "context" ? 43 : 15;
                                        Render(camera, Path.Combine(output, FileName(id, view)));
                                    }
                                    row["captureStatus"] = "CAPTURED";
                                }
                            }
                            catch (Exception error) { row["captureStatus"] = "FAIL"; row["error"] = error.ToString(); Debug.LogException(error); }
                        }
                        File.WriteAllText(Path.Combine(output, "manifest.json"), result.ToString());
                        Debug.Log("[ALL LAIRS] " + cases.Count + "/" + anchors.Length + " " + id + " " + row["captureStatus"]);
                    }
                    if (missing.Length > 0) await Resources.UnloadUnusedAssets();
                }
                result["status"] = cases.OfType<JObject>().Any(a => a["captureStatus"]?.ToString() == "FAIL") ? "FAIL" : "PASS";
            }
            catch (Exception error) { result["status"] = "FAIL"; result["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                File.WriteAllText(Path.Combine(output, "manifest.json"), result.ToString());
                EditorApplication.isPlaying = false;
                EditorApplication.delayCall += () => EditorApplication.Exit(result["status"].ToString() == "PASS" ? 0 : 1);
            }
        }
        static bool NeedsBlend(JObject site)=>RoaLairTerrainBlend.SettingsFor(site["id"].Value<string>(),site["speciesId"]?.Value<string>()??"")!=null;
        static string FileName(string id, string view) => id + "-" + view + "-1280x720.png";
        static bool Complete(string folder, string id) => new[] { "context", "close" }.All(v => File.Exists(Path.Combine(folder, FileName(id, v))));
        static void Render(Camera camera, string file)
        {
            var target = new RenderTexture(1280, 720, 24);
            var image = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                image.Apply();
                File.WriteAllBytes(file, image.EncodeToPNG());
            }
            finally { camera.targetTexture = null; RenderTexture.active = previous; Object.Destroy(target); Object.Destroy(image); }
        }
    }
}
#endif
