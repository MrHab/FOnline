#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using RenderPipeline = UnityEngine.Rendering.RenderPipeline;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Owned Edit-mode source/import/GPU diagnostic. Never opens a gameplay scene or writes Assets.</summary>
    public static class RoaItemAssetResolutionProbe
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const string Origin = "http://127.0.0.1:3000";
        const int Columns = 12, Rows = 8, Cell = 96, Layer = 31;
        static bool _running, _cancel;
        static string Project => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        static string Repository => Path.GetFullPath(Path.Combine(Project, ".."));
        static string Latest => Path.Combine(Project, "Logs/game-quality-goal/item-asset-resolution-probe.json");
        static void Need(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
        static FieldInfo Field(Type type, string name) => type.GetField(name, Static)
            ?? throw new MissingFieldException(type.FullName, name);
        static string Hash(byte[] bytes) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static string HashFile(string path) { using var sha = SHA256.Create(); using var stream = File.OpenRead(path); return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
        static JObject Vec(Vector3 v) => new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
        static bool Close(Vector3 a, Vector3 b) => (a - b).sqrMagnitude <= 1e-10f * Mathf.Max(1f, a.sqrMagnitude, b.sqrMagnitude);

        [MenuItem("Realm of Ashes/Probe/All item asset resolution (635, Edit preview)")]
        public static async void Run()
        {
            try { await RunAsync(); }
            catch (Exception error) { Debug.LogException(error); }
        }
        [MenuItem("Realm of Ashes/Probe/Food trophy herb icons (51, Edit GPU only)")]
        public static async void RunReadabilityIcons()
        {
            try { await RunAsync(true); }
            catch (Exception error) { Debug.LogException(error); }
        }
        [MenuItem("Realm of Ashes/Probe/Cancel item asset resolution")]
        public static void Cancel() { _cancel = true; }

        public static Task<JObject> RunAsync() => RunAsync(false);
        static async Task<JObject> RunAsync(bool readabilityIconsOnly)
        {
            Need(!_running, "Item asset resolution is already running.");
            Need(!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                "Use an idle Editor in Edit mode.");
            Need(!RoaItemInspectionCanvas.IsOpen, "Close the user's item inspection before running this owned diagnostic.");
            string output = Path.Combine(Project, "Library/ItemAssetResolution", (readabilityIconsOnly ? "icons51_" : "run_") + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_ffff"));
            Directory.CreateDirectory(output); Directory.CreateDirectory(Path.GetDirectoryName(Latest));
            _running = true; _cancel = false;
            var report = new JObject { ["schema"] = "roa.item-asset-resolution-probe.v1", ["status"] = "RUNNING",
                ["scope"] = readabilityIconsOnly ? "Only the51 food/meal/herb/trophy icons: actual catalog, icon API and GPU readback. No native/GLB model resolver or instantiation acceptance. Not live UI/WebGL/gameplay."
                    : "Edit preview scene; actual catalog/icon/inspection resolver and GPU readback. Not live WebGL, gameplay, network admission or UI interaction acceptance.",
                ["readabilityIconsOnly"] = readabilityIconsOnly,
                ["startedUtc"] = DateTime.UtcNow.ToString("o"), ["output"] = output,
                ["reportedFactoryMode"] = readabilityIconsOnly ? "NOT_USED_ICONS_ONLY"
                    : "Edit/RoaModelImport.Create/UninterruptedDeferAgent; GLTFast default not changed" };
            var items = new JArray(); var models = new JArray(); var sheets = new JArray(); var failures = new JArray();
            report["items"] = items; report["models"] = models; report["contactSheets"] = sheets; report["failures"] = failures;
            Scope scope = null; Scene scene = default; GameObject host = null; ContactPage page = null;
            try
            {
                string iconAuditPath = Path.Combine(Project, "Logs/game-quality-goal/item-icon-resolution-audit.json");
                string modelAuditPath = Path.Combine(Project, "Logs/game-quality-goal/item-preview-resolution-audit.json");
                JObject iconAudit = JObject.Parse(File.ReadAllText(iconAuditPath));
                JObject modelAudit = JObject.Parse(File.ReadAllText(modelAuditPath));
                report["inputAuditHashes"] = new JObject { ["icons"] = HashFile(iconAuditPath), ["models"] = HashFile(modelAuditPath) };
                var iconRows = ((JArray)iconAudit["items"]).Cast<JObject>().ToDictionary(row => (string)row["id"], StringComparer.Ordinal);
                var modelRows = ((JArray)modelAudit["items"]).Cast<JObject>().ToDictionary(row => (string)row["id"], StringComparer.Ordinal);
                Need(iconRows.Count == 635 && modelRows.Count == 635, "Expected both 635-ID audits.");
                JObject sources = SourceHashes(iconAudit, modelAudit);
                report["sourceHashesAtStart"] = sources;
                report["probeAssemblySha256"] = HashFile(typeof(RoaItemAssetResolutionProbe).Assembly.Location);
                report["gameAssemblySha256"] = HashFile(typeof(RoaGroundItems).Assembly.Location);
                Write(report, output);
                JObject response;
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                    response = JObject.Parse(await client.GetStringAsync(Origin + "/api/kromka/items"));
                Need(response.Value<bool?>("ok") == true && response["catalog"] is JObject, "Public local server catalog is unavailable.");
                var catalog = (JObject)response["catalog"]; var rows = ((JArray)catalog["items"]).Cast<JObject>().ToArray();
                Need(rows.Length == 635 && rows.Select(row => (string)row["id"]).Distinct().Count() == 635, "Expected the actual 635 unique item catalog.");
                foreach (JObject row in rows)
                {
                    string id = (string)row["id"]; Need(iconRows.ContainsKey(id) && modelRows.ContainsKey(id), "Audit catalog mismatch: " + id);
                    string visual = (string)row["visualId"]; if (string.IsNullOrEmpty(visual)) visual = id;
                    Need(visual == (string)iconRows[id]["catalogVisualId"] && row.Value<int>("tier") == iconRows[id].Value<int>("tier")
                        && (row.Value<string>("tierGroup") ?? "") == (iconRows[id].Value<string>("tierGroup") ?? ""), "Refresh source audits for changed item: " + id);
                }
                report["catalogSha256"] = Hash(Encoding.UTF8.GetBytes(catalog.ToString(Newtonsoft.Json.Formatting.None)));
                report["catalogSource"] = Origin + "/api/kromka/items"; report["catalogHttpGetCount"] = 1;
                if (readabilityIconsOnly)
                {
                    // These are the exact existing families affected by the
                    // three base PNGs. Do not count model checks as rerun.
                    rows = rows.Where(row => {
                        string id = (string)row["id"];
                        return id == "food" || id == "culinaryHerbs" || id == "trophy"
                            || id.StartsWith("meal_", StringComparison.Ordinal) || id.StartsWith("trophy_", StringComparison.Ordinal);
                    }).ToArray();
                    Need(rows.Length == 51, "The frozen51 affected icon scope changed; review it explicitly.");
                    report["selectedItemIds"] = new JArray(rows.Select(row => (string)row["id"]));
                    report["modelAcceptance"] = "NOT_RUN_ICONS_ONLY";
                }
                scope = new Scope(); report["preservationBefore"] = scope.Before;
                Need(RoaItemData.ApplyCatalog(catalog, out string error), error);
                RoaTierData.Apply((JObject)response["tiers"]); RoaVehicleCatalog.Apply((JArray)response["vehicles"]);
                if (!readabilityIconsOnly)
                {
                Need(RoaModelUrl.UseLite, "This audit expects actual default models-lite consumer URLs.");
                Type factoryType = typeof(RoaGroundItems).Assembly.GetType("RealmOfAshes.Game.RoaModelImport", true);
                using (var factory = (GltfImport)factoryType.GetMethod("Create", Static).Invoke(null, null))
                {
                    Need(factory.DeferAgent is UninterruptedDeferAgent, "Actual Edit factory must use UninterruptedDeferAgent.");
                    report["factoryDeferAgentType"] = factory.DeferAgent.GetType().FullName;
                }
                }
                scene = EditorSceneManager.NewPreviewScene(); host = new GameObject("Owned item asset resolution");
                host.hideFlags = HideFlags.HideAndDontSave; SceneManager.MoveGameObjectToScene(host, scene);
                Need(Close(host.transform.lossyScale, Vector3.one), "The owned preview parent must have unit scale.");
                int index = 0;
                var unique = new Dictionary<string, JObject>(StringComparer.Ordinal);
                foreach (JObject row in rows)
                {
                    CheckCancellation(); string id = (string)row["id"];
                    var result = new JObject { ["id"] = id, ["tier"] = RoaItemData.Tier(id), ["isTiered"] = RoaItemData.IsTiered(id) };
                    items.Add(result);
                    try
                    {
                        page ??= new ContactPage(host.transform, scene);
                        ResolveIcon(id, iconRows[id], result, page);
                        result["icon"]["contactSheetIndex"] = sheets.Count;
                        result["icon"]["contactTileIndex"] = page.Count - 1;
                        if (page.Count == Columns * Rows)
                        {
                            sheets.Add(page.Save(output, sheets.Count)); page.Dispose(); page = null;
                        }
                        if (!readabilityIconsOnly)
                        {
                        ResolveNative(id, modelRows[id], result, out GameObject prefab, out string modelKey);
                        if (id == "fists")
                        {
                            Need(row["acquisition"] is JArray acquisition && acquisition.Any(value => (string)value == "intrinsic")
                                && row.Value<int>("stackLimit") == 0, "fists skip must remain intrinsic and nonphysical.");
                            result["modelStatus"] = "EXPECTED_INTRINSIC_SKIP";
                        }
                        else if (unique.TryGetValue(modelKey, out JObject previous))
                        {
                            result["modelStatus"] = "SHARED_SOURCE_INSTANCE_VERIFIED";
                            result["verifiedByItemId"] = previous["itemId"];
                        }
                        else
                        {
                            GameObject instance = null;
                            var staging = new GameObject("Owned pending inspection " + id) { hideFlags = HideFlags.HideAndDontSave };
                            staging.transform.SetParent(host.transform, false);
                            try
                            {
                                Task<GameObject> loading = RoaGroundItems.InstantiateInspectionModel(Origin, id, staging.transform);
                                bool exceededDeadline = await Task.WhenAny(loading, Task.Delay(30000)) != loading;
                                if (exceededDeadline)
                                {
                                    // The production API owns an uncancellable continuation. Keep the
                                    // preview parent and scoped caches until it settles; restoring borrowed
                                    // caches first would let a late import mutate the user's restored state.
                                    report["pendingOwnedInspection"] = new JObject { ["id"] = id,
                                        ["status"] = "DRAINING_AFTER_30S_DEADLINE", ["atUtc"] = DateTime.UtcNow.ToString("o") };
                                    Write(report, output);
                                }
                                instance = await loading;
                                report.Remove("pendingOwnedInspection");
                                if (exceededDeadline) throw new TimeoutException("Inspection API exceeded30s: " + id);
                                Need(instance != null && instance.scene == scene, "Actual inspection resolver returned no owned preview object: " + id);
                                JObject model = InspectModel(id, instance, prefab, modelRows[id], modelAudit);
                                model["modelKey"] = modelKey; models.Add(model); unique.Add(modelKey, model);
                                result["modelStatus"] = "ACTUAL_INSPECTION_INSTANCE_VERIFIED";
                            }
                            finally
                            {
                                if (instance != null) Object.DestroyImmediate(instance);
                                Object.DestroyImmediate(staging);
                                scope.ReleaseOwnedImports(); scope.ClearOwnedRenderCaches();
                            }
                        }
                        }
                        else result["modelStatus"] = "NOT_RUN_ICONS_ONLY";
                        result["status"] = "PASS";
                    }
                    catch (Exception itemError)
                    {
                        result["status"] = "FAIL"; result["error"] = itemError.ToString();
                        failures.Add(new JObject { ["id"] = id, ["error"] = itemError.Message });
                        if (itemError is TimeoutException || itemError is OperationCanceledException) throw;
                    }
                    finally { scope.ClearOwnedRenderCaches(); }
                    index++; report["completedItems"] = index;
                    if (index % 8 == 0) { Write(report, output); await Task.Yield(); }
                }
                if (page != null) { sheets.Add(page.Save(output, sheets.Count)); page.Dispose(); page = null; }
                report["sourceHashesAtEnd"] = SourceHashes(iconAudit, modelAudit);
                Need(JToken.DeepEquals(sources, report["sourceHashesAtEnd"]), "Source inputs changed during the run.");
                if (readabilityIconsOnly)
                {
                    Need(items.Count == 51 && models.Count == 0, "Incomplete51 icon coverage or an unexpected model execution.");
                    Need(items.Cast<JObject>().Select(row => (string)row["id"]).OrderBy(id => id, StringComparer.Ordinal)
                        .SequenceEqual(rows.Select(row => (string)row["id"]).OrderBy(id => id, StringComparer.Ordinal)), "Affected icon ID coverage changed.");
                }
                else
                {
                    Need(items.Count == 635 && models.Count > 0, "Incomplete item coverage.");
                    Need(models.Cast<JObject>().Count(row => row.Value<string>("kind") == "GLB") == 13, "Expected each of13 actual artifact GLBs.");
                }
                Need(failures.Count == 0, failures.Count + " item asset failures; see report.");
                report["status"] = readabilityIconsOnly ? "PASS_51_AFFECTED_ICONS_EDITOR_GPU_ONLY" : "PASS_EDITOR_RESOLUTION_GPU_READBACK";
            }
            catch (Exception error)
            {
                report["status"] = "FAIL"; report["error"] = error.ToString();
            }
            finally
            {
                page?.Dispose();
                if (host != null) Object.DestroyImmediate(host);
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                try
                {
                    if (scope != null) { report["preservation"] = scope.Restore(); Need(report["preservation"].Value<bool>("restored"), "Scoped state restoration failed."); }
                }
                catch (Exception error) { report["status"] = "FAIL_RESTORE"; report["restoreError"] = error.ToString(); }
                report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                report["summary"] = new JObject {
                    ["itemRows"] = items.Count, ["passingItemRows"] = items.Cast<JObject>().Count(row => row.Value<string>("status") == "PASS"),
                    ["actualIconApiAndGpuPasses"] = items.Cast<JObject>().Count(row => row["icon"] is JObject icon && icon.Value<string>("status") == "PASS"),
                    ["actualNativeApiResolutionPasses"] = items.Cast<JObject>().Count(row => row["nativeResolution"] is JObject native && native.Value<string>("status") == "PASS_ASSETDATABASE"),
                    ["uniqueNativeInstances"] = models.Cast<JObject>().Count(row => row.Value<string>("kind") == "NATIVE"),
                    ["actualGlbInstances"] = models.Cast<JObject>().Count(row => row.Value<string>("kind") == "GLB"),
                    ["intrinsicSkips"] = items.Cast<JObject>().Count(row => row.Value<string>("modelStatus") == "EXPECTED_INTRINSIC_SKIP"),
                    ["contactSheets"] = sheets.Count, ["failures"] = failures.Count };
                report["limitations"] = readabilityIconsOnly
                    ? "Only51 affected icon API/import/GPU-readback rows and contact sheet. Models,13 artifact GLBs, other584 icons, live account/auction interactions, desktop/mobile UI, browser heap and WebGL are NOT_RUN. Current source audit hashes are still enforced; no prior failure or full635 report is overwritten."
                    : "Editor API/import/GPU-readback evidence only. No gameplay scene was opened; no Assets were baked/saved; no live account, auction interactions, desktop/mobile layout, browser heap or WebGL rendering was accepted. Native shared prefab is instantiated once after every ID resolves through actual APIs. All13 GLBs use the actual resolver sequentially.";
                _running = false; Write(report, output);
            }
            Debug.Log("[ITEM ASSET RESOLUTION] " + report.Value<string>("status") + "; " + items.Count + " IDs; " + models.Count + " unique model instances; " + output);
            return report;
        }

        static void CheckCancellation()
        {
            if (_cancel || EditorApplication.isPlayingOrWillChangePlaymode) throw new OperationCanceledException("Owned item diagnostic cancelled; Edit mode is required.");
        }
        static void Write(JObject report, string output)
        {
            string latest = report.Value<bool?>("readabilityIconsOnly") == true
                ? Path.Combine(Project, "Logs/game-quality-goal/item-icon-readability-runtime-probe.json") : Latest;
            string text = report.ToString(); File.WriteAllText(Path.Combine(output, "report.json"), text); File.WriteAllText(latest, text);
        }
        static JObject SourceHashes(JObject icons, JObject models)
        {
            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JObject set in new[] { (JObject)icons["sourceProvenance"]["start"], (JObject)models["sourceProvenance"]["start"] })
                foreach (JProperty pair in set.Properties()) expected[pair.Name] = (string)pair.Value;
            foreach (JObject asset in (JArray)icons["assets"])
            {
                expected[(string)asset["path"]] = (string)asset["sha256"];
                expected[(string)asset["metaPath"]] = (string)asset["metaSha256"];
            }
            foreach (JProperty pair in ((JObject)models["sourceProvenance"]["referencedFileHashes"]).Properties()) expected[pair.Name] = (string)pair.Value;
            // GroundItems' agreed factory correction is reported by the new source and assembly hash.
            expected.Remove("unity-client/Assets/Scripts/Game/RoaGroundItems.cs");
            var result = new JObject();
            foreach (var pair in expected.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                string full = Path.GetFullPath(Path.Combine(Repository, pair.Key));
                Need(full.StartsWith(Repository + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Audit path escaped repository.");
                string actual = HashFile(full); Need(actual == pair.Value, "Source audit stale: " + pair.Key); result[pair.Key] = actual;
            }
            result["unity-client/Assets/Scripts/Game/RoaGroundItems.cs"] = HashFile(Path.Combine(Project, "Assets/Scripts/Game/RoaGroundItems.cs"));
            string own = "Assets/Editor/RoaItemAssetResolutionProbe.cs";
            if (File.Exists(Path.Combine(Project, own))) result[own] = HashFile(Path.Combine(Project, own));
            return result;
        }

        static void ResolveIcon(string id, JObject expected, JObject row, ContactPage page)
        {
            string key = (string)expected["auction"]["source"]["resourceKey"];
            string sourcePath = (string)expected["auction"]["source"]["path"];
            Need(sourcePath.StartsWith("unity-client/", StringComparison.Ordinal), "Unexpected source asset path.");
            string assetPath = sourcePath.Substring("unity-client/".Length);
            Texture2D resource = Resources.Load<Texture2D>(key);
            Need(resource != null && ReferenceEquals(resource, AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath)), "Resources/AssetDatabase mismatch: " + id);
            Sprite sprite = RoaApocalypseItemIcons.For(id); Sprite untinted = RoaApocalypseItemIcons.Untinted(id);
            Need(sprite != null && sprite.texture != null && untinted != null && ReferenceEquals(untinted.texture, resource), "Actual icon API did not resolve expected source: " + id);
            Need(sprite.texture.width > 0 && sprite.texture.height > 0, "Empty imported icon dimensions: " + id);
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            Need(guid == (string)expected["auction"]["source"]["assetGuid"], "Icon GUID changed: " + id);
            Texture2D pixels = null, original = null;
            try
            {
                pixels = Readback(sprite.texture, sprite.texture.width, sprite.texture.height);
                Color32[] colors = pixels.GetPixels32(); Need(colors.Any(color => color.a > 0), "GPU icon is fully transparent: " + id);
                var result = new JObject { ["status"] = "PASS", ["resourceKey"] = key, ["sourceAssetPath"] = assetPath,
                    ["sourceGuid"] = guid, ["sourceSha256"] = HashFile(Path.Combine(Project, assetPath)),
                    ["width"] = pixels.width, ["height"] = pixels.height, ["pixelSha256"] = Hash(pixels.GetRawTextureData()),
                    ["spriteRect"] = new JArray(sprite.textureRect.x, sprite.textureRect.y, sprite.textureRect.width, sprite.textureRect.height) };
                if (RoaItemData.IsTiered(id))
                {
                    Need(!ReferenceEquals(sprite.texture, resource), "Tier icon did not create a separate badge texture: " + id);
                    original = Readback(resource, resource.width, resource.height);
                    float radius = Mathf.Max(4f, pixels.width * .085f);
                    int x = Mathf.Clamp(Mathf.RoundToInt(pixels.width - radius * 1.5f), 0, pixels.width - 1);
                    int y = Mathf.Clamp(Mathf.RoundToInt(radius * 1.5f), 0, pixels.height - 1);
                    Color32 actual = colors[y * pixels.width + x];
                    Color32 expectedColor = RoaTierData.TierColor(RoaItemData.Tier(id));
                    Color32 calibrated = CalibratedColor(expectedColor);
                    Need(ColorDistance(actual, calibrated) <= 8, "GPU tier badge center has wrong color: " + id);
                    result["tierBadge"] = new JObject { ["status"] = "PASS_GPU_COLOR", ["center"] = new JArray(x, y),
                        ["actualRgba"] = Rgba(actual), ["expectedTierRgba"] = Rgba(expectedColor), ["calibratedGpuRgba"] = Rgba(calibrated),
                        ["untintedPixelSha256"] = Hash(original.GetRawTextureData()), ["badgedDiffersFromUntinted"] = Hash(pixels.GetRawTextureData()) != Hash(original.GetRawTextureData()) };
                }
                else result["tierBadge"] = "NOT_APPLICABLE";
                row["icon"] = result; page.Add(id, pixels);
            }
            finally { if (pixels != null) Object.DestroyImmediate(pixels); if (original != null) Object.DestroyImmediate(original); }
        }
        static int ColorDistance(Color32 a, Color32 b) => Mathf.Max(Mathf.Abs(a.r-b.r), Mathf.Abs(a.g-b.g), Mathf.Abs(a.b-b.b), Mathf.Abs(a.a-b.a));
        static JArray Rgba(Color32 c) => new JArray(c.r,c.g,c.b,c.a);
        static Color32 CalibratedColor(Color32 value)
        {
            var texture = new Texture2D(1,1,TextureFormat.RGBA32,false); Texture2D copy = null;
            try { texture.SetPixels32(new[] { value }); texture.Apply(); copy = Readback(texture,1,1); return copy.GetPixels32()[0]; }
            finally { if(copy!=null)Object.DestroyImmediate(copy);Object.DestroyImmediate(texture); }
        }
        static Texture2D Readback(Texture texture, int width, int height)
        {
            Need(width * (long)height <= 1024L * 1024L, "Icon readback exceeds the bounded diagnostic size.");
            var target = RenderTexture.GetTemporary(width,height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            RenderTexture old = RenderTexture.active; Texture2D result = null;
            try { Graphics.Blit(texture,target);RenderTexture.active=target;result=new Texture2D(width,height,TextureFormat.RGBA32,false);result.ReadPixels(new Rect(0,0,width,height),0,0);result.Apply();return result; }
            catch { if(result!=null)Object.DestroyImmediate(result);throw; }
            finally { RenderTexture.active=old;RenderTexture.ReleaseTemporary(target); }
        }

        static void ResolveNative(string id, JObject expected, JObject row, out GameObject prefab, out string modelKey)
        {
            // Invoke all three actual APIs for every ID, including native variants/shared visuals.
            GameObject weapon=RoaApocalypseModels.Weapon(id),vehicle=RoaApocalypseModels.Vehicle(id),item=RoaApocalypseModels.Item(id);
            prefab=weapon??vehicle??item;
            if(prefab!=null)
            {
                Need(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(prefab,out string guid,out long localId),"Native prefab has no imported identity: "+id);
                var reference=(JObject)expected["nativeReference"];Need(reference!=null,"Unexpected new native route: "+id);
                Need(guid==(string)reference["guid"]&&localId==reference.Value<long>("fileId"),"Imported native localID/GUID mismatch: "+id);
                row["nativeResolution"]=new JObject{["status"]="PASS_ASSETDATABASE",["path"]=AssetDatabase.GetAssetPath(prefab),["guid"]=guid,["localId"]=localId,["route"]=weapon!=null?"weapon":vehicle!=null?"vehicle":"item"};
                modelKey="native:"+guid+":"+localId;
            }
            else
            {
                Need(id=="fists"||expected.Value<string>("route")=="HTTP_GLB","Actual native API returned null: "+id);
                row["nativeResolution"]="EXPECTED_NO_NATIVE_PREFAB";modelKey="glb:"+expected.Value<string>("urlPath");
            }
        }
        static JObject InspectModel(string id, GameObject instance, GameObject prefab, JObject expected, JObject audit)
        {
            var renderers=instance.GetComponentsInChildren<Renderer>(true).Where(renderer=>renderer.enabled&&renderer.gameObject.activeInHierarchy).ToArray();
            Need(renderers.Length>0,"No active enabled renderer: "+id);
            Bounds bounds=renderers[0].bounds;foreach(Renderer renderer in renderers.Skip(1))bounds.Encapsulate(renderer.bounds);
            Need(Finite(bounds.center)&&Finite(bounds.size)&&bounds.size.sqrMagnitude>1e-10f,"Invalid/nonfinite/empty bounds: "+id);
            var result=new JObject{["itemId"]=id,["status"]="PASS",["kind"]=prefab!=null?"NATIVE":"GLB",["activeRenderers"]=renderers.Length,["boundsCenter"]=Vec(bounds.center),["boundsSize"]=Vec(bounds.size),["rootLocalScale"]=Vec(instance.transform.localScale)};
            if(prefab!=null)
            {
                int count=CompareNativeScale(prefab.transform,instance.transform);result["authoredScale"]=new JObject{["status"]="PASS_ALL_NATIVE_TRANSFORMS",["transformsCompared"]=count,["sourceRootScale"]=Vec(prefab.transform.localScale)};
            }
            else
            {
                Need(Close(instance.transform.localScale,Vector3.one),"Inspection holder altered GLB scale: "+id);
                string original=(string)expected["urlPath"];string actual=RoaModelUrl.Lite(Origin+original);
                JObject source=((JArray)audit["httpGlbs"]).Cast<JObject>().Single(row=>row.Value<string>("originalUrlPath")==original);
                Need(actual==Origin+source.Value<string>("runtimeUrlPath"),"Actual GLB consumer URL differs from audited optimized URL: "+id);
                JObject document=ReadGlbJson(Path.Combine(Repository,source.Value<string>("sourcePath")));
                var nodes=(JArray)document["nodes"];var transforms=instance.GetComponentsInChildren<Transform>(true);var matched=new HashSet<Transform>();var scales=new JArray();
                foreach(JObject node in nodes)
                {
                    Need(node["matrix"]==null,"New matrix-authored artifact requires an explicit matrix scale comparison.");
                    string name=node.Value<string>("name");var candidates=transforms.Where(t=>t.name==name).ToArray();
                    Need(!string.IsNullOrEmpty(name)&&candidates.Length==1,"GLB source node name is not uniquely instantiated: "+id+"/"+name);
                    var scale=node["scale"] as JArray;Vector3 value=scale==null?Vector3.one:new Vector3(scale[0].Value<float>(),scale[1].Value<float>(),scale[2].Value<float>());
                    Need(Close(value,candidates[0].localScale),"Authored GLB node scale changed: "+id+"/"+name);matched.Add(candidates[0]);
                    scales.Add(new JObject{["node"]=name,["sourceScale"]=Vec(value),["instanceScale"]=Vec(candidates[0].localScale)});
                }
                foreach(Transform wrapper in transforms.Where(t=>!matched.Contains(t)))Need(Close(wrapper.localScale,Vector3.one),"GLB wrapper introduced fit scale: "+id+"/"+wrapper.name);
                result["consumerUrl"]=actual;result["sourceSha256"]=source["sha256"];
                result["authoredScale"]=new JObject{["status"]="PASS_SOURCE_GLB_NODE_SCALES_AND_UNIT_WRAPPERS",["nodes"]=scales};
            }
            return result;
        }
        static bool Finite(Vector3 v)=>!float.IsNaN(v.x)&&!float.IsNaN(v.y)&&!float.IsNaN(v.z)&&!float.IsInfinity(v.x)&&!float.IsInfinity(v.y)&&!float.IsInfinity(v.z);
        static int CompareNativeScale(Transform source,Transform instance)
        {
            Need(Close(source.localScale,instance.localScale),"Native authored localScale changed: "+source.name);
            Need(source.childCount==instance.childCount,"Native instance hierarchy changed: "+source.name);
            int count=1;for(int i=0;i<source.childCount;i++)count+=CompareNativeScale(source.GetChild(i),instance.GetChild(i));return count;
        }
        static JObject ReadGlbJson(string path)
        {
            using var file=File.OpenRead(path);using var reader=new BinaryReader(file);
            Need(reader.ReadUInt32()==0x46546c67&&reader.ReadUInt32()==2,"Invalid audited GLB header.");uint length=reader.ReadUInt32();Need(length==file.Length,"GLB length changed.");
            uint size=reader.ReadUInt32(),type=reader.ReadUInt32();Need(type==0x4e4f534a&&size<=4*1024*1024,"Expected bounded first JSON chunk.");
            return JObject.Parse(Encoding.UTF8.GetString(reader.ReadBytes((int)size)).TrimEnd('\0',' ','\r','\n','\t'));
        }
        sealed class ContactPage : IDisposable
        {
            readonly GameObject _root;readonly Camera _camera;readonly Canvas _canvas;readonly List<Texture2D> _icons=new List<Texture2D>();
            public int Count{get;private set;}
            public ContactPage(Transform parent,Scene scene)
            {
                _root=new GameObject("Owned icon contact page");_root.transform.SetParent(parent,false);
                var cameraObject=new GameObject("Contact camera");cameraObject.transform.SetParent(_root.transform,false);_camera=cameraObject.AddComponent<Camera>();_camera.enabled=false;_camera.scene=scene;
                _camera.clearFlags=CameraClearFlags.SolidColor;_camera.backgroundColor=new Color(.055f,.065f,.06f,1);_camera.cullingMask=1<<Layer;_camera.allowHDR=false;_camera.orthographic=true;_camera.orthographicSize=Rows*Cell*.5f;
                _camera.gameObject.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing=false;
                var go=new GameObject("Contact canvas",typeof(RectTransform),typeof(Canvas));go.transform.SetParent(_root.transform,false);go.layer=Layer;
                _canvas=go.GetComponent<Canvas>();_canvas.renderMode=RenderMode.ScreenSpaceCamera;_canvas.worldCamera=_camera;_canvas.planeDistance=1;
            }
            public void Add(string id,Texture2D pixels)
            {
                Texture2D small=Readback(pixels,64,64);_icons.Add(small);int x=Count%Columns,y=Count/Columns;
                var go=new GameObject(id,typeof(RectTransform),typeof(RawImage));go.transform.SetParent(_canvas.transform,false);go.layer=Layer;
                var rect=(RectTransform)go.transform;rect.anchorMin=rect.anchorMax=new Vector2(0,1);rect.pivot=new Vector2(0,1);rect.anchoredPosition=new Vector2(x*Cell+16,-y*Cell-2);rect.sizeDelta=new Vector2(64,64);go.GetComponent<RawImage>().texture=small;
                var label=new GameObject("ID",typeof(RectTransform),typeof(Text));label.transform.SetParent(_canvas.transform,false);label.layer=Layer;
                var text=label.GetComponent<Text>();text.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");text.fontSize=9;text.alignment=TextAnchor.UpperCenter;text.color=Color.white;text.text=id;text.horizontalOverflow=HorizontalWrapMode.Wrap;
                var lr=(RectTransform)label.transform;lr.anchorMin=lr.anchorMax=new Vector2(0,1);lr.pivot=new Vector2(0,1);lr.anchoredPosition=new Vector2(x*Cell+2,-y*Cell-68);lr.sizeDelta=new Vector2(Cell-4,26);Count++;
            }
            public JObject Save(string output,int index)
            {
                var target=new RenderTexture(Columns*Cell,Rows*Cell,24,RenderTextureFormat.ARGB32);RenderTexture old=RenderTexture.active;Texture2D image=null;
                try
                {
                    target.Create();_camera.targetTexture=target;Canvas.ForceUpdateCanvases();
                    if(GraphicsSettings.currentRenderPipeline!=null)RenderPipeline.SubmitRenderRequest(_camera,new RenderPipeline.StandardRequest{destination=target});else _camera.Render();
                    RenderTexture.active=target;image=new Texture2D(target.width,target.height,TextureFormat.RGBA32,false);image.ReadPixels(new Rect(0,0,target.width,target.height),0,0);image.Apply();
                    byte[] png=image.EncodeToPNG();string path=Path.Combine(output,"icons-"+index.ToString("00")+".png");File.WriteAllBytes(path,png);
                    return new JObject{["path"]=path,["sha256"]=Hash(png),["width"]=target.width,["height"]=target.height,["items"]=Count,["columns"]=Columns,["rows"]=Rows,["cellPixels"]=Cell};
                }
                finally{_camera.targetTexture=null;RenderTexture.active=old;if(image!=null)Object.DestroyImmediate(image);target.Release();Object.DestroyImmediate(target);}
            }
            public void Dispose(){if(_root!=null)Object.DestroyImmediate(_root);foreach(var texture in _icons)if(texture!=null)Object.DestroyImmediate(texture);_icons.Clear();}
        }

        sealed class DictionaryState
        {
            public readonly IDictionary Current;readonly DictionaryEntry[] _before;public readonly bool OwnedObjects;
            public DictionaryState(Type type,string name,bool owned=false)
            {
                Current=(IDictionary)Field(type,name).GetValue(null);Need(Current!=null,"Missing cache: "+type.Name+"."+name);
                var entries = new List<DictionaryEntry>(); IDictionaryEnumerator cursor = Current.GetEnumerator();
                while (cursor.MoveNext()) entries.Add(cursor.Entry);
                _before=entries.ToArray();OwnedObjects=owned;
            }
            public IEnumerable<object> Previous=>_before.Select(pair=>pair.Value);
            public void Restore(){Current.Clear();foreach(var pair in _before)Current.Add(pair.Key,pair.Value);}
            public bool Matches()=>Current.Count==_before.Length&&_before.All(pair=>Current.Contains(pair.Key)&&Equals(Current[pair.Key],pair.Value));
        }
        sealed class Scope
        {
            readonly List<DictionaryState> _states=new List<DictionaryState>();readonly List<(IList list,object[] values)> _lists=new List<(IList,object[])>();
            readonly List<(FieldInfo field,object target,object value)> _values=new List<(FieldInfo,object,object)>();
            readonly HashSet<Object> _borrowed=new HashSet<Object>();readonly IDictionary _imports;readonly JObject _sceneBefore,_settingsBefore;readonly RenderTexture _renderTarget;readonly bool _srgb;
            bool _locked,_restored;int _releasedImports,_pendingImports;
            readonly JArray _importCleanupErrors = new JArray();
            public JObject Before{get;}
            public Scope()
            {
                _sceneBefore=Scenes();_settingsBefore=Settings();_renderTarget=RenderTexture.active;_srgb=GL.sRGBWrite;
                var catalog=Save(typeof(RoaItemData),"ById");SaveValue(typeof(RoaItemData),"<CatalogVersion>k__BackingField");
                Save(typeof(RoaVehicleCatalog),"ServerStats");SaveList(typeof(RoaTierData),"Tiers");SaveList(typeof(RoaTierData),"Professions");
                Save(typeof(RoaApocalypseItemIcons),"Cache",true);Save(typeof(RoaApocalypseItemIcons),"TierCache",true);
                Save(typeof(RoaItemCategories),"ArtCache",true);Save(typeof(RoaItemCategories),"TierArtCache",true);
                Save(typeof(RoaTierMark),"Sprays",true);SaveValue(typeof(RoaTierMark),"_shader");SaveValue(typeof(RoaApocalypseModels),"_instance");
                var palette=AssetDatabase.LoadAssetAtPath<RoaApocalypseModels>("Assets/Resources/RealmOfAshes/PolygonApocalypseModels.asset");Need(palette!=null,"Native palette did not import.");
                foreach(string name in new[]{"_weapons","_weaponRigs","_weaponCombats","_items"})
                {var field=typeof(RoaApocalypseModels).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);Need(field!=null,"Palette cache field missing.");_values.Add((field,palette,field.GetValue(palette)));}
                _imports=Save(typeof(RoaGroundItems),"ModelCache").Current;
                Need(_imports.Values.Cast<Task<GltfImport>>().All(task=>task==null||task.IsCompleted),"A user model import is pending; run after it completes.");
                foreach(var state in _states.Where(state=>state.OwnedObjects))foreach(object value in state.Previous)RememberBorrowed(value);
                Before=new JObject{["scenes"]=_sceneBefore,["settings"]=_settingsBefore,["catalogRows"]=catalog.Current.Count,["foreignModelCacheEntries"]=_imports.Count};
                try
                {
                    EditorApplication.LockReloadAssemblies();_locked=true;
                    foreach(var state in _states.Where(state=>state.OwnedObjects))state.Current.Clear();_imports.Clear();
                }
                catch
                {
                    try { foreach(var state in _states)state.Restore();foreach(var value in _values)value.field.SetValue(value.target,value.value); }
                    finally { if(_locked){EditorApplication.UnlockReloadAssemblies();_locked=false;} }
                    throw;
                }
            }
            DictionaryState Save(Type type,string name,bool owned=false){var state=new DictionaryState(type,name,owned);_states.Add(state);return state;}
            void SaveValue(Type type,string name){var field=Field(type,name);_values.Add((field,null,field.GetValue(null)));}
            void SaveList(Type type,string name){var list=(IList)Field(type,name).GetValue(null);_lists.Add((list,list.Cast<object>().ToArray()));}
            void RememberBorrowed(object value){if(value is Object obj){_borrowed.Add(obj);if(obj is Sprite sprite&&sprite.texture!=null)_borrowed.Add(sprite.texture);}}
            public void ClearOwnedRenderCaches()
            {
                var owned=new HashSet<Object>();
                foreach(var state in _states.Where(state=>state.OwnedObjects))
                {
                    foreach(object value in state.Current.Values)if(value is Object obj&&obj!=null&&!_borrowed.Contains(obj)&&!EditorUtility.IsPersistent(obj))
                    {owned.Add(obj);if(obj is Sprite sprite&&sprite.texture!=null&&!_borrowed.Contains(sprite.texture)&&!EditorUtility.IsPersistent(sprite.texture))owned.Add(sprite.texture);}
                    state.Current.Clear();
                }
                foreach(Object obj in owned.OrderBy(obj=>obj is Sprite?0:1))if(obj!=null)Object.DestroyImmediate(obj);
            }
            public void ReleaseOwnedImports()
            {
                foreach(Task<GltfImport> task in _imports.Values.Cast<Task<GltfImport>>().Distinct().ToArray())
                {
                    if(task==null)continue;
                    if(task.IsCompleted){try{task.GetAwaiter().GetResult()?.Dispose();_releasedImports++;}catch(Exception error){_importCleanupErrors.Add(error.ToString());}}
                    else{_pendingImports++;ReleaseAfterCompletion(task);}
                }
                _imports.Clear();
            }
            static async void ReleaseAfterCompletion(Task<GltfImport> task){try{(await task)?.Dispose();}catch(Exception error){Debug.LogWarning("[ITEM RESOLUTION] Owned import cleanup: "+error.Message);}}
            public JObject Restore()
            {
                Need(!_restored,"Scope already restored.");_restored=true;
                try
                {
                    ReleaseOwnedImports();ClearOwnedRenderCaches();
                    foreach(var list in _lists){list.list.Clear();foreach(object value in list.values)list.list.Add(value);}
                    foreach(var state in _states)state.Restore();
                    foreach(var value in _values)value.field.SetValue(value.target,value.value);
                    RenderTexture.active=_renderTarget;GL.sRGBWrite=_srgb;
                    JObject scenes=Scenes(),settings=Settings();bool restored=_states.All(state=>state.Matches())
                        &&_lists.All(list=>list.list.Cast<object>().SequenceEqual(list.values))&&_values.All(value=>Equals(value.field.GetValue(value.target),value.value))
                        &&JToken.DeepEquals(_sceneBefore,scenes)&&JToken.DeepEquals(_settingsBefore,settings)&&_pendingImports==0&&_importCleanupErrors.Count==0;
                    return new JObject{["restored"]=restored,["catalogAndCachesRestored"]=_states.All(state=>state.Matches()),["sceneSetupUnchanged"]=JToken.DeepEquals(_sceneBefore,scenes),["settingsUnchanged"]=JToken.DeepEquals(_settingsBefore,settings),["afterScenes"]=scenes,["afterSettings"]=settings,["ownedImportsDisposed"]=_releasedImports,["pendingOwnedImportsAtCleanup"]=_pendingImports,["ownedImportCleanupErrors"]=_importCleanupErrors,["preferencesWrittenByProbe"]=false,["qualityOrUrpScaleChangedByProbe"]=false,["gltfDefaultDeferAgentChangedByProbe"]=false};
                }
                finally{if(_locked){EditorApplication.UnlockReloadAssemblies();_locked=false;}}
            }
            static JObject Scenes()=>new JObject{["setup"]=new JArray(EditorSceneManager.GetSceneManagerSetup().Select(s=>new JObject{["path"]=s.path,["loaded"]=s.isLoaded,["active"]=s.isActive})),["openScenes"]=new JArray(Enumerable.Range(0,SceneManager.sceneCount).Select(i=>{Scene s=SceneManager.GetSceneAt(i);return new JObject{["handle"]=s.handle.ToString(),["path"]=s.path,["dirty"]=s.isDirty,["roots"]=s.rootCount};}))};
            static JObject Settings()
            {
                var urp=GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var prefs=new JObject();foreach(string key in new[]{"roa.graphicsQuality","roa.deviceId","roa.cameraDistance.v4","roa.firstRunCoach.v1","roa.craft.useFocus"})
                    prefs[key]=new JObject{["present"]=PlayerPrefs.HasKey(key),["string"]=PlayerPrefs.GetString(key,""),["int"]=PlayerPrefs.GetInt(key,int.MinValue),["float"]=PlayerPrefs.GetFloat(key,float.MinValue)};
                return new JObject{["qualityLevel"]=QualitySettings.GetQualityLevel(),["vSyncCount"]=QualitySettings.vSyncCount,["targetFrameRate"]=Application.targetFrameRate,["urpRenderScale"]=urp!=null?(JToken)urp.renderScale:JValue.CreateNull(),["pipelineEntityId"]=GraphicsSettings.currentRenderPipeline!=null?GraphicsSettings.currentRenderPipeline.GetEntityId().ToString():null,["preferences"]=prefs,["gltfStableFramerateObjects"]=new JArray(Resources.FindObjectsOfTypeAll<GameObject>().Where(go=>go.name=="glTF-StableFramerate").Select(go=>go.GetEntityId().ToString()))};
            }
        }
    }
}
#endif
