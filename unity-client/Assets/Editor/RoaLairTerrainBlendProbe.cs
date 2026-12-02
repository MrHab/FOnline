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
    [InitializeOnLoad]
    public static class RoaLairTerrainBlendProbe
    {
        const string Pending = "RoaLairTerrainBlendProbe.Pending";
        const string Site = "lair_z_13_03_0";
        static RoaLairTerrainBlendProbe()
        {
            EditorApplication.playModeStateChanged += s => { if (s == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Pending, false)) { SessionState.SetBool(Pending, false); Capture(); } };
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
            string output = Path.Combine(repo, "art/models/lair-review/terrain-blend");
            Directory.CreateDirectory(output);
            var report = new JObject { ["status"] = "RUNNING", ["siteId"] = Site, ["cases"] = new JArray() };
            string geometryBefore = null;
            try
            {
                if (!JToken.DeepEquals(JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/kromka/lair-terrain-blend.json"))), JObject.Parse(Resources.Load<TextAsset>("RealmOfAshes/LairTerrainBlend").text))) throw new Exception("Published blend settings differ");
                var anchors = ((JArray)JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/kromka/open-world-alife.json")))["lairAnchors"]).OfType<JObject>().ToArray();
                var site = anchors.Single(a => a["id"]?.ToString() == Site);
                string zone = site["locationId"].Value<string>();
                foreach (bool enabled in new[] { false, true })
                {
                    EditorSceneManager.LoadSceneInPlayMode(KromkaLocationSceneCatalog.ScenePath(zone), new LoadSceneParameters(LoadSceneMode.Single));
                    await Awaitable.NextFrameAsync();
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    JObject json = JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/zones/authored/" + zone + ".json")));
                    json["alifeLairs"] = new JArray(anchors.Where(a => a["locationId"]?.ToString() == zone && a["enabled"]?.Value<bool>() != false).Select(a => a.DeepClone()));
                    if (json["zone"] != null) json["zone"]["lairs"] = json["alifeLairs"].DeepClone();
                    var definition = json.ToObject<LocationDefinition>();
                    new GameObject("Blend probe terrain").AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(definition, null, location.GroundRenderer);
                    RoaLairTerrainBlend.CaptureWithoutBlend = !enabled;
                    RoaZoneLairDressing.Build(definition, location.transform);
                    await Awaitable.NextFrameAsync();
                    var root = location.GetComponentsInChildren<RoaLairSiteState>().Single(s => s.name.EndsWith(Site, StringComparison.Ordinal));
                    var blend = root.GetComponentInChildren<RoaLairTerrainBlend>();
                    if ((blend != null) != enabled) throw new Exception("Per-site opt-in failed");
                    if (blend != null && (blend.BlendedMaterials < 1 || blend.ContactVertexCount < 1 || blend.NativeVertexCount < 1)) throw new Exception("Missing ground contact or native sculpture band");
                    string geometry = string.Join(";", root.GetComponentsInChildren<MeshFilter>().Select(f => f.sharedMesh.vertexCount + ":" + string.Join(",", f.sharedMesh.vertices.Select(v => v.ToString("R"))) + ":uv:" + string.Join(",",f.sharedMesh.uv.Select(v=>v.ToString("R"))) + ":tri:" + string.Join(",",f.sharedMesh.triangles)));
                    if (!enabled) geometryBefore = geometry;
                    else if (geometryBefore != geometry) throw new Exception("Texture blend changed native geometry");
                    foreach (var c in Object.FindObjectsByType<Camera>(FindObjectsSortMode.None)) c.enabled = false;
                    var camera = new GameObject("Blend probe camera").AddComponent<Camera>();
                    camera.orthographic = true; camera.nearClipPlane = .05f; camera.farClipPlane = 1500;
                    camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.24f,.28f,.29f);
                    var light = new GameObject("Blend probe sunlight").AddComponent<Light>();
                    light.type = LightType.Directional; light.intensity = 1.25f; light.transform.rotation = Quaternion.Euler(48,-35,0);
                    Vector3 center = root.transform.position + Vector3.up;
                    camera.transform.position = center + new Vector3(35,42,-50); camera.transform.LookAt(center);
                    foreach (var size in new[] { new Vector2Int(1280,720), new Vector2Int(896,414) })
                    {
                        bool lite = size.x == 896;
                        foreach (var r in root.GetComponentsInChildren<Renderer>().Concat(new[] { location.GroundRenderer })) foreach (var mat in r.sharedMaterials)
                            if (mat.shader.name == RoaGroundTextures.ShaderName) { if (lite) mat.EnableKeyword(RoaGroundTextures.LiteKeyword); else mat.DisableKeyword(RoaGroundTextures.LiteKeyword); }
                        foreach (string view in new[] { "close", "context", "front", "reverse", "dusk" })
                        {
                            camera.orthographicSize = view == "context" ? 43 : view == "front" || view == "dusk" ? 10 : 15;
                            Vector3 offset = view == "front" || view == "dusk" ? root.transform.TransformDirection(new Vector3(-17,18,38)) : view == "reverse" ? new Vector3(-35,30,45) : new Vector3(35,42,-50);
                            camera.transform.position=center+offset;camera.transform.LookAt(center);
                            light.intensity=view=="dusk"?.65f:1.25f;light.transform.rotation=view=="dusk"?Quaternion.Euler(17,110,0):view=="front"?Quaternion.Euler(48,145,0):Quaternion.Euler(48,-35,0);
                            string name = (enabled ? "after" : "before") + (view == "close" ? "" : "-"+view) + "-" + size.x + "x" + size.y + ".png";
                            Render(camera, size, Path.Combine(output,name));
                        }
                    }
                    ((JArray)report["cases"]).Add(new JObject { ["enabled"] = enabled, ["materials"] = blend?.BlendedMaterials ?? 0, ["contactVertices"] = blend?.ContactVertexCount ?? 0, ["nativeVertices"] = blend?.NativeVertexCount ?? 0, ["sameNativeVertices"] = true });
                    if (enabled)
                    {
                        var untouched = new GameObject("Unlisted lair");
                        RoaLairModels.Build("dustling_brood", "unlisted-probe", untouched.transform);
                        if (untouched.GetComponentInChildren<RoaLairTerrainBlend>() == null) throw new Exception("Species default profile missing");
                        if(RoaLairTerrainBlend.SettingsFor("unknown","unknown")!=null)throw new Exception("Unknown species received a profile");
                        Object.Destroy(untouched);
                        // The contact renderer follows the live ground's weather property block.
                        var weather = new MaterialPropertyBlock(); weather.SetFloat("_Wetness", .7f); location.GroundRenderer.SetPropertyBlock(weather,0);
                        blend.SendMessage("LateUpdate");
                        var bound = blend.GetComponentsInChildren<Renderer>().First(); bound.GetPropertyBlock(weather,0);
                        if (Mathf.Abs(weather.GetFloat("_Wetness")-.7f)>.001f) throw new Exception("Ground weather not copied to lair");
                        report["weatherSynced"] = true; report["speciesDefaultApplied"] = true;
                    }
                }
                var shader = Shader.Find(RoaGroundTextures.ShaderName);
                var errors = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error).ToArray();
                if (errors.Length > 0) throw new Exception(string.Join("\n", errors.Select(e => e.message)));
                report["status"] = "PASS";
                Debug.Log("[LAIR SOIL BLEND] PASS exact native geometry/UV/topology, isolated site, native/contact bands, weather, desktop/mobile shader renders");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally { RoaLairTerrainBlend.CaptureWithoutBlend = false; File.WriteAllText(Path.Combine(output,"unity.json"),report.ToString()); EditorApplication.isPlaying = false; EditorApplication.delayCall += () => EditorApplication.Exit(report["status"].ToString()=="PASS"?0:1); }
        }
        static void Render(Camera camera,Vector2Int size,string file)
        {
            var target=new RenderTexture(size.x,size.y,24);var image=new Texture2D(size.x,size.y,TextureFormat.RGB24,false);var previous=RenderTexture.active;
            try { camera.targetTexture=target;camera.Render();RenderTexture.active=target;image.ReadPixels(new Rect(0,0,size.x,size.y),0,0);image.Apply();File.WriteAllBytes(file,image.EncodeToPNG()); }
            finally { camera.targetTexture=null;RenderTexture.active=previous;Object.Destroy(target);Object.Destroy(image); }
        }
    }
}
#endif
