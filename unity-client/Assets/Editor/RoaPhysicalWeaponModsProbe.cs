#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPhysicalWeaponModsProbe
    {
        [MenuItem("Realm of Ashes/Probe/Physical weapon modifications")]
        public static void Run()
        {
            var catalog = JObject.Parse(Resources.Load<TextAsset>("RealmOfAshes/weapon-modifications").text);
            string output = Path.GetFullPath("Temp/PhysicalWeaponMods");
            Directory.CreateDirectory(output);
            int pairs = 0;
            foreach (JObject profile in catalog["weapons"])
            {
                string id = profile["id"].ToString();
                GameObject prefab = RoaApocalypseModels.Weapon(id);
                Require(prefab != null, "missing native weapon " + id);
                var weapon = Object.Instantiate(prefab);
                var neighbour = Object.Instantiate(prefab);
                try
                {
                    var visual = weapon.AddComponent<RoaWeaponModificationVisual>();
                    foreach (JProperty option in ((JObject)profile["placements"]).Properties())
                    {
                        string mod = option.Name;
                        string slot = RoaWeaponModificationData.Find(mod).Slot;
                        visual.Apply(id, new JObject { [slot] = mod });
                        Require(visual.Parts.Count == 1, id + "/" + mod + " has no physical part");
                        var part = visual.Parts[0].transform;
                        string parentPath = option.Value["parentPath"]?.ToString();
                        if (!string.IsNullOrEmpty(parentPath))
                        {
                            Transform animatedNode = weapon.transform.Find(parentPath);
                            Require(part.parent == animatedNode, "replacement lost its animated node");
                            Vector3 before = part.position;
                            Vector3 nodeBefore = animatedNode.localPosition;
                            animatedNode.localPosition += new Vector3(.01f, .02f, .03f);
                            Require(Vector3.Distance(part.position, before) > .03f, "replacement does not follow reload animation");
                            animatedNode.localPosition = nodeBefore;
                        }
                        foreach (Renderer renderer in neighbour.GetComponentsInChildren<Renderer>(true))
                            Require(!renderer.forceRenderingOff, "neighbour instance was mutated");
                        foreach (Renderer renderer in prefab.GetComponentsInChildren<Renderer>(true))
                            Require(!renderer.forceRenderingOff, "asset was mutated");
                        Capture(weapon, Path.Combine(output, id + "--" + mod + ".png"));
                        visual.Apply(id, new JObject());
                        Require(visual.Parts.Count == 0, "removed part remains");
                        foreach (Renderer renderer in weapon.GetComponentsInChildren<Renderer>(true))
                            Require(!renderer.forceRenderingOff, "default part did not return");
                        pairs++;
                    }
                    var combined = new JObject();
                    foreach (JProperty slot in ((JObject)profile["slots"]).Properties())
                        combined[slot.Name] = slot.Value[0].ToString();
                    visual.Apply(id, combined);
                    Require(visual.Parts.Count == combined.Count, "combined parts incomplete");
                    Capture(weapon, Path.Combine(output, id + "--combined.png"));
                }
                finally { Object.DestroyImmediate(weapon); Object.DestroyImmediate(neighbour); }
            }
            File.WriteAllText(Path.Combine(output, "result.json"), new JObject
                { ["pairs"] = pairs, ["instanceIsolation"] = true, ["restoration"] = true }.ToString());
            Debug.Log("[ROA PHYSICAL MODS] " + pairs + " pairs; native size, instance isolation and removal OK.");
        }

        private static void Capture(GameObject model, string file)
        {
            model.transform.position = new Vector3(0, -12000, 0);
            Bounds bounds = default;
            bool first = true;
            foreach (Renderer r in model.GetComponentsInChildren<Renderer>(true))
            {
                r.gameObject.layer = 31;
                if (r.forceRenderingOff) continue;
                if (first) bounds = r.bounds; else bounds.Encapsulate(r.bounds);
                first = false;
            }
            var host = new GameObject("PhysicalWeaponCapture");
            var target = new RenderTexture(400, 220, 24);
            var image = new Texture2D(400, 220, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                var camera = host.AddComponent<Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = Mathf.Max(.08f, bounds.extents.magnitude * .68f);
                camera.nearClipPlane = .01f; camera.farClipPlane = 20;
                camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.18f, .19f, .20f);
                host.transform.position = bounds.center + new Vector3(3, 1.2f, -.5f);
                host.transform.LookAt(bounds.center);
                var light = new GameObject("CaptureLight").AddComponent<Light>();
                light.transform.SetParent(host.transform, false);
                light.type = LightType.Directional; light.intensity = 2; light.cullingMask = 1 << 31;
                target.Create(); camera.targetTexture = target;
                if (GraphicsSettings.currentRenderPipeline != null)
                    RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, 400, 220), 0, 0); image.Apply();
                File.WriteAllBytes(file, image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(image); target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(host);
                model.transform.position = Vector3.zero;
            }
        }

        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("[ROA PHYSICAL MODS] " + message); }
    }
}
#endif
