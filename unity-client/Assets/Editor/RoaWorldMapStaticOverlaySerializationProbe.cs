#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Small actual asset roundtrip diagnostic; no map loading or authored source writes.</summary>
    public static class RoaWorldMapStaticOverlaySerializationProbe
    {
        [MenuItem("Realm of Ashes/World map/Inspect tiny saved overlay serialization")]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Serialization diagnostic requires Edit mode.");
            string path = "Assets/__RoaOwnedStaticOverlaySerialization_" + Guid.NewGuid().ToString("N") + ".asset";
            string output = "Library/WorldMapStaticOverlaySerialization/" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + ".json";
            var scene = SceneManager.GetActiveScene(); bool dirty = scene.isDirty;
            var report = new JObject { ["status"] = "RUNNING", ["atUtc"] = DateTime.UtcNow.ToString("o"), ["ownedAsset"] = path };
            RoaWorldMapStaticOverlay source = null, saved = null;
            try
            {
                source = ScriptableObject.CreateInstance<RoaWorldMapStaticOverlay>();
                source.WorldWidth = source.WorldHeight = source.ZoneKm = 20;
                source.ProducerFingerprint = new string('1', 64); source.InputsFingerprint = new string('2', 64);
                source.SourceFingerprint = new string('3', 64);
                source.Vertices = new Vector3[27]; source.Indices = new int[27];
                var cell = new RoaWorldMapStaticOverlay.Cell { Col = 0, Row = 0,
                    Closed = new RoaWorldMapStaticOverlay.Block[4], Open = new RoaWorldMapStaticOverlay.Block[4] };
                RoaWorldMapStaticOverlay.Block Block(int slot)
                {
                    int at = slot * 3;
                    source.Vertices[at] = new Vector3(slot, .125f, 0);
                    source.Vertices[at + 1] = new Vector3(slot + 1, .25f, 0);
                    source.Vertices[at + 2] = new Vector3(slot, .5f, 1);
                    source.Indices[at] = 0; source.Indices[at + 1] = 1; source.Indices[at + 2] = 2;
                    return new RoaWorldMapStaticOverlay.Block { VertexStart = at, VertexCount = 3, IndexStart = at, IndexCount = 3 };
                }
                cell.Fill = Block(0);
                for (int i = 0; i < 4; i++) { cell.Closed[i] = Block(1 + i * 2); cell.Open[i] = Block(2 + i * 2); }
                source.Cells = new[] { cell };
                if (!source.Validate(out string reason)) throw new InvalidOperationException(reason);
                report["beforeSave"] = Snapshot(source);
                saved = Object.Instantiate(source); AssetDatabase.CreateAsset(saved, path);
                AssetDatabase.SaveAssetIfDirty(saved); Resources.UnloadAsset(saved); saved = null;
                saved = AssetDatabase.LoadAssetAtPath<RoaWorldMapStaticOverlay>(path);
                if (saved == null || !saved.Validate(out reason)) throw new InvalidOperationException("Saved tiny overlay invalid: " + reason);
                report["sourceAfterSave"] = Snapshot(source); report["actualReload"] = Snapshot(saved);
                var job = typeof(RoaWorldMapStaticOverlayAuthoring).GetNestedType("Job", BindingFlags.NonPublic);
                var equal = job?.GetMethod("Equal", BindingFlags.Static | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("Actual offline reload comparison is missing.");
                report["actualReloadGuard"] = (JArray)equal.Invoke(null, new object[] { source, saved });
                var rejected = new JArray();
                void Reject(string name, Action<RoaWorldMapStaticOverlay> change)
                {
                    var altered = Object.Instantiate(saved);
                    try
                    {
                        change(altered); bool failed = false;
                        try { equal.Invoke(null, new object[] { source, altered }); }
                        catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException)
                        { failed = true; rejected.Add(new JObject { ["case"] = name, ["reason"] = error.InnerException.Message }); }
                        if (!failed) throw new InvalidOperationException("Reload guard accepted changed data: " + name);
                    }
                    finally { Object.DestroyImmediate(altered); }
                }
                Reject("version", data => data.Version++);
                Reject("vertex-float-bit", data => { var v = data.Vertices[0]; v.y = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(v.y) + 1); data.Vertices[0] = v; });
                Reject("index", data => data.Indices[0] = 1);
                Reject("cell-range", data => data.Cells[0].Fill.VertexStart = 1);
                report["negativeDataGuards"] = rejected;
                report["allFourChangesRejected"] = rejected.Count == 4;
                report["status"] = "DIAGNOSTIC_COMPLETE";
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                if (source != null) Object.DestroyImmediate(source);
                if (File.Exists(path)) AssetDatabase.DeleteAsset(path);
                report["ownedAssetRemoved"] = !File.Exists(path) && !File.Exists(path + ".meta");
                report["activeSceneAndDirtyRestored"] = SceneManager.GetActiveScene() == scene && scene.isDirty == dirty;
                Directory.CreateDirectory(Path.GetDirectoryName(output)); File.WriteAllText(output, report.ToString() + "\n");
                Debug.Log("[OVERLAY SERIALIZATION] " + report["status"] + "; " + output);
            }
        }
        static JObject Snapshot(RoaWorldMapStaticOverlay data)
        {
            var json = JObject.Parse(EditorJsonUtility.ToJson(data));
            return new JObject { ["typedVersion"] = data.Version, ["rootHasVersion"] = json.Property("Version") != null,
                ["rootKeys"] = new JArray(json.Properties().Select(p => p.Name)),
                ["objectChildKeys"] = new JArray(json.Properties().Where(p => p.Value is JObject).Select(p =>
                    new JObject { ["name"] = p.Name, ["keys"] = new JArray(((JObject)p.Value).Properties().Select(child => child.Name)) })),
                ["editorJson"] = json, ["publicFieldsJson"] = JObject.Parse(JsonUtility.ToJson(data)) };
        }
    }
}
#endif
