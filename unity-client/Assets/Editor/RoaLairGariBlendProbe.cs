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
    public static class RoaLairGariBlendProbe
    {
        const string Pending = "RoaLairGariBlendProbe.Pending";
        static RoaLairGariBlendProbe()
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
            string output = Path.Combine(repo, "art/models/lair-review/terrain-blend/catalog/gari");
            Directory.CreateDirectory(output);
            var report = new JObject { ["status"] = "RUNNING", ["cases"] = new JArray() };
            string geometryBefore = null, protectedBefore = null;
            try
            {
                if (!JToken.DeepEquals(JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/kromka/lair-terrain-blend.json"))), JObject.Parse(Resources.Load<TextAsset>("RealmOfAshes/LairTerrainBlend").text))) throw new Exception("Published blend settings differ");
                var anchors = ((JArray)JObject.Parse(File.ReadAllText(Path.Combine(repo, "data/kromka/open-world-alife.json")))["lairAnchors"]).OfType<JObject>().ToArray();
                var selected=new[]{"lair_z_08_14_0","lair_z_10_00_0"};
                foreach(string Site in selected)
                {
                var site = anchors.Single(a => a["id"]?.ToString() == Site);
                string zone = site["locationId"].Value<string>();
                foreach (bool enabled in new[] { false, true })
                {
                    EditorSceneManager.LoadSceneInPlayMode(KromkaLocationSceneCatalog.ScenePath(zone), new LoadSceneParameters(LoadSceneMode.Single));
                    await Awaitable.NextFrameAsync();
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    JObject json = JObject.Parse(File.ReadAllText(Path.Combine(repo, zone.StartsWith("z_") ? "data/zones/authored/" + zone + ".json" : "data/locations/"+zone+".json")));
                    json["alifeLairs"] = new JArray(anchors.Where(a => a["locationId"]?.ToString() == zone && a["enabled"]?.Value<bool>() != false).Select(a => a.DeepClone()));
                    if (json["zone"] != null) json["zone"]["lairs"] = json["alifeLairs"].DeepClone();
                    var definition = json.ToObject<LocationDefinition>();
                    new GameObject("Blend probe terrain").AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(definition, null, location.GroundRenderer);
                    RoaLairTerrainBlend.CaptureWithoutBlend = !enabled;
                    RoaZoneLairDressing.Build(definition, location.transform);
                    await Awaitable.NextFrameAsync();
                    var root = location.GetComponentsInChildren<RoaLairSiteState>().Single(s => s.name.EndsWith(Site, StringComparison.Ordinal));
                    var blend = root.GetComponentInChildren<RoaLairTerrainBlend>();
                    if ((blend != null) != (enabled && RoaLairTerrainBlend.SettingsFor(Site,site["speciesId"].Value<string>())!=null)) throw new Exception("Per-site opt-in failed");
                    if (blend != null && (blend.BlendedMaterials < 1 || blend.ContactVertexCount < 1 || (blend.NativeVertexCount < 1 && blend.ProtectedMaterials < 1))) throw new Exception("Missing ground contact or native sculpture band");
                    string geometry = string.Join(";", root.GetComponentsInChildren<MeshFilter>().Select(f => f.sharedMesh.vertexCount + ":" + string.Join(",", f.sharedMesh.vertices.Select(v => v.ToString("R"))) + ":uv:" + string.Join(",",f.sharedMesh.uv.Select(v=>v.ToString("R"))) + ":tri:" + string.Join(",",f.sharedMesh.triangles) + ":colors:"+string.Join(",",f.sharedMesh.colors.Select(c=>c.ToString("R")))));
                    var settings=RoaLairTerrainBlend.SettingsFor(Site,site["speciesId"].Value<string>());
                    string protectedNow=Protected(root,settings);
                    if(!enabled)protectedBefore=protectedNow;
                    else if(protectedNow!=protectedBefore)throw new Exception("Protected material or its vertex normals changed: "+Site);
                    if (!enabled) geometryBefore = geometry;
                    else if (geometryBefore != geometry) throw new Exception("Texture blend changed native geometry");
                    foreach (var c in Object.FindObjectsByType<Camera>(FindObjectsSortMode.None)) c.enabled = false;
                    var camera = new GameObject("Blend probe camera").AddComponent<Camera>();
                    camera.orthographic = true; camera.nearClipPlane = .05f; camera.farClipPlane = 1500;
                    camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.24f,.28f,.29f);
                    var light = new GameObject("Blend probe sunlight").AddComponent<Light>();
                    light.type = LightType.Directional; light.intensity = 1.25f; light.transform.rotation = Quaternion.Euler(48,-35,0);
                    location.GroundRenderer.SetPropertyBlock(null,0);
                    blend?.SendMessage("LateUpdate");
                    if(blend!=null)foreach(var r in blend.GetComponentsInChildren<Renderer>())foreach(var m in r.sharedMaterials)
                        if(m.IsKeywordEnabled("_KROMKA_LAIR_BLEND")&&Mathf.Abs(m.GetFloat("_Cull"))>.001f)throw new Exception("Native double-sided soil became single-sided");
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
                            string name = Site+"-"+(enabled ? "after" : "before") + (view == "close" ? "" : "-"+view) + "-" + size.x + "x" + size.y + ".png";
                            Render(camera, size, Path.Combine(output,name));
                            if(enabled && view=="front")
                            {
                                var renderers=root.GetComponentsInChildren<Renderer>();
                                var casts=renderers.Select(r=>r.shadowCastingMode).ToArray();
                                foreach(var renderer in renderers)renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                                Render(camera,size,Path.Combine(output,Site+"-diagnostic-no-shadow-"+size.x+"x"+size.y+".png"));
                                for(int i=0;i<renderers.Length;i++)renderers[i].shadowCastingMode=casts[i];
                            }
                        }
                    }
                    ((JArray)report["cases"]).Add(new JObject { ["siteId"]=Site, ["speciesId"]=site["speciesId"], ["protectedMaterials"]=blend?.ProtectedMaterials??0, ["protectedMaterialsUnchanged"]=true, ["doubleSidedPreserved"]=true, ["enabled"] = enabled, ["materials"] = blend?.BlendedMaterials ?? 0, ["contactVertices"] = blend?.ContactVertexCount ?? 0, ["nativeVertices"] = blend?.NativeVertexCount ?? 0, ["sameNativeVertices"] = true });
                    if (enabled && blend!=null)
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
                }
                report["profileCount"]=JObject.Parse(Resources.Load<TextAsset>("RealmOfAshes/LairTerrainBlend").text)["profiles"].Count();
                report["activeNativeSites"]=anchors.Count(a=>a["enabled"]?.Value<bool>()!=false&&RoaLairTerrainBlend.SettingsFor(a["id"].Value<string>(),a["speciesId"]?.Value<string>()??"")!=null);
                var shader = Shader.Find(RoaGroundTextures.ShaderName);
                var errors = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error).ToArray();
                if (errors.Length > 0) throw new Exception(string.Join("\n", errors.Select(e => e.message)));
                report["status"] = "PASS";
                Debug.Log("[LAIR SOIL BLEND] PASS exact native geometry/UV/topology, isolated site, native/contact bands, weather, desktop/mobile shader renders");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally { RoaLairTerrainBlend.CaptureWithoutBlend = false; File.WriteAllText(Path.Combine(output,"unity.json"),report.ToString()); EditorApplication.isPlaying = false; EditorApplication.delayCall += () => EditorApplication.Exit(report["status"].ToString()=="PASS"?0:1); }
        }
        static string Protected(RoaLairSiteState root,JObject settings)
        {
            var targets=(settings?["materials"] as JArray)?.Values<string>().ToArray()??Array.Empty<string>();
            var result=new System.Text.StringBuilder();
            foreach(var filter in root.GetComponentsInChildren<MeshFilter>())
            {
                var renderer=filter.GetComponent<Renderer>();if(renderer==null)continue;
                Mesh mesh=filter.sharedMesh;var normals=mesh.normals;Material[] materials=renderer.sharedMaterials;
                for(int slot=0;slot<materials.Length;slot++)
                {
                    var m=materials[slot];if(targets.Any(n=>m.name.IndexOf(n,StringComparison.OrdinalIgnoreCase)>=0))continue;
                    result.Append(filter.name).Append('/').Append(slot).Append(m.name).Append(m.shader.name).Append(m.mainTexture?.name);
                    if(m.HasProperty("baseColorFactor"))result.Append(m.GetColor("baseColorFactor").ToString("R"));
                    if(m.HasProperty("_BaseColor"))result.Append(m.GetColor("_BaseColor").ToString("R"));
                    if(slot<mesh.subMeshCount)foreach(int index in mesh.GetIndices(slot))if(normals.Length>index)result.Append(normals[index].ToString("R"));
                }
            }
            return result.ToString();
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
