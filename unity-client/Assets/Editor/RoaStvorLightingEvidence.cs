#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaStvorLightingEvidence
    {
        internal static async Task Capture(RoaGameBootstrap game, RoaWorldLighting world, RoaCameraRig rig, GameObject focus, JObject report, string folder)
        {
            var camera = rig.GetComponent<Camera>();
            RoaStvorPopulationProbe.Ok(await RoaStvorPopulationProbe.Ack(game, "qaTravel", ("to", "sluiceCity"), ("x", -12f), ("z", 40f)), "Lighting evidence viewpoint");
            await RoaStvorPopulationProbe.Wait(() => game.InGame && !game.LoadingVisible, "Lighting evidence room failed");
            // qaTravel may replace the local scene even for the same city.
            // Never keep light references across that authoritative transfer.
            await Task.Delay(400);
            var circuit = UnityEngine.Object.FindFirstObjectByType<RoaStvorInfrastructureLighting>();
            if (circuit == null) throw new InvalidOperationException("Live lighting circuit missing after test viewpoint transfer");
            var fixtures = (Light[])typeof(RoaStvorInfrastructureLighting).GetField("fixtures", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(circuit);
            focus.transform.position = new Vector3(-14f, RoaZoneReliefProjection.GroundHeightAt(-14, 41), 41);
            rig.Target = focus.transform; rig.MaxDistance = 21.5f; rig.SetDistance(19f, false); rig.SnapToTarget();
            circuit.ApplyForProbe(1, false, focus.transform.position);
            const int width = 1280, height = 720;
            var render = new RenderTexture(width, height, 24); var on = new Texture2D(width, height, TextureFormat.RGB24, false); var off = new Texture2D(width, height, TextureFormat.RGB24, false);
            var target = camera.targetTexture; var active = RenderTexture.active; float aspect = camera.aspect;
            var canvases = UnityEngine.Object.FindObjectsByType<Canvas>().Where(c => c.isRootCanvas && c.enabled).ToArray();
            var enabled = fixtures.Select(l => l != null && l.enabled).ToArray();
            try
            {
                foreach (var canvas in canvases) canvas.enabled = false;
                render.Create(); camera.targetTexture = render; camera.aspect = width / (float)height;
                void Shot(Texture2D image)
                {
                    camera.Render(); RenderTexture.active = render; image.ReadPixels(new Rect(0, 0, width, height), 0, 0); image.Apply();
                }
                // SRP updates its visible-light data between frames. Keep the
                // same clock/camera, but let enable changes reach that data.
                await Task.Delay(150); rig.SnapToTarget(); Shot(on);
                foreach (var light in fixtures) if (light != null) light.enabled = false;
                await Task.Delay(150); rig.SnapToTarget(); Shot(off);
                File.WriteAllBytes(folder + "/lighting-on.png", on.EncodeToPNG()); File.WriteAllBytes(folder + "/lighting-off.png", off.EncodeToPNG());
                var samples = new JArray(); float total = 0f; int positive = 0;
                for (int ring = 0; ring < 2; ring++) for (int i = 0; i < 12; i++)
                {
                    float angle = i * Mathf.PI / 6, radius = ring == 0 ? 1.4f : 2.4f;
                    var p = new Vector3(-14f + Mathf.Cos(angle) * radius, 0, 41f + Mathf.Sin(angle) * radius);
                    p.y = RoaZoneReliefProjection.GroundHeightAt(p.x, p.z) + .05f;
                    var viewport = camera.WorldToViewportPoint(p);
                    if (viewport.z <= 0 || viewport.x < .02f || viewport.x > .98f || viewport.y < .02f || viewport.y > .98f) continue;
                    var direction = p - camera.transform.position;
                    if (!Physics.Raycast(camera.transform.position, direction.normalized, out var hit, direction.magnitude + .5f, ~0, QueryTriggerInteraction.Ignore) || Vector3.Distance(hit.point, p) > .4f) continue;
                    int x = Mathf.Clamp(Mathf.RoundToInt(viewport.x * width), 1, width - 2), y = Mathf.Clamp(Mathf.RoundToInt(viewport.y * height), 1, height - 2);
                    Color lit = Color.black, dark = Color.black;
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) { lit += on.GetPixel(x + dx, y + dy); dark += off.GetPixel(x + dx, y + dy); }
                    float delta = ((lit.r - dark.r) + (lit.g - dark.g) + (lit.b - dark.b)) / 27f;
                    total += delta; if (delta > .001f) positive++;
                    samples.Add(new JObject { ["x"] = p.x, ["z"] = p.z, ["meanRgbIncrease"] = delta });
                }
                report["groundIllumination"] = new JObject { ["hour"] = world.WorldHour, ["sameCameraAndClock"] = true,
                    ["emissiveBulbsUnchanged"] = true, ["enabledMunicipalLights"] = enabled.Count(b => b), ["positiveGroundSamples"] = positive,
                    ["meanRgbIncrease"] = samples.Count == 0 ? 0 : total / samples.Count, ["samples"] = samples,
                    ["fixtures"] = new JArray(fixtures.Select((l, i) => l == null ? new JObject { ["destroyed"] = true } : new JObject { ["enabledForOn"] = enabled[i], ["active"] = l.gameObject.activeInHierarchy,
                        ["position"] = new JObject { ["x"] = l.transform.position.x, ["y"] = l.transform.position.y, ["z"] = l.transform.position.z },
                        ["intensity"] = l.intensity, ["range"] = l.range, ["mask"] = l.cullingMask })),
                    ["otherEnabledLights"] = new JArray(UnityEngine.Object.FindObjectsByType<Light>().Where(l => l.enabled && !fixtures.Contains(l)).Select(l => new JObject {
                        ["name"] = l.name, ["scene"] = l.gameObject.scene.name, ["type"] = l.type.ToString(), ["intensity"] = l.intensity, ["mask"] = l.cullingMask })) };
                if (samples.Count < 6 || positive < 3 || total / samples.Count <= .001f)
                    throw new InvalidOperationException("Municipal point lights produced no measurable native ground illumination: samples=" + samples.Count + " positive=" + positive + " mean=" + (samples.Count == 0 ? 0 : total / samples.Count));
            }
            finally
            {
                for (int i = 0; i < fixtures.Length; i++) if (fixtures[i] != null) fixtures[i].enabled = enabled[i];
                foreach (var canvas in canvases) if (canvas != null) canvas.enabled = true;
                camera.targetTexture = target; camera.aspect = aspect; RenderTexture.active = active;
                render.Release(); UnityEngine.Object.Destroy(render); UnityEngine.Object.Destroy(on); UnityEngine.Object.Destroy(off);
            }
        }
    }
}
#endif
