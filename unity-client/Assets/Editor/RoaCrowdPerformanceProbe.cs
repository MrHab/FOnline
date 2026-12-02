#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaCrowdPerformanceProbe
    {
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        public static void Run()
        {
            var queue = new ConcurrentQueue<Action>(); var order = new List<int>(); double now = 0;
            for (int i = 0; i < 10; i++) { int value = i; queue.Enqueue(() => { order.Add(value); now += .9; }); }
            int first = RoaFrameActionQueue.Drain(queue, action => action(), 2, 256, () => now);
            Need(first == 3 && queue.Count == 7, "Network actions exceeded the frame time budget");
            while (!queue.IsEmpty) RoaFrameActionQueue.Drain(queue, action => action(), 2, 256, () => now);
            for (int i = 0; i < 10; i++) Need(order[i] == i, "Network action order changed across frames");
            Action replenishing = null; replenishing = () => queue.Enqueue(replenishing); queue.Enqueue(replenishing);
            Need(RoaFrameActionQueue.Drain(queue, action => action(), 2, 8, () => 0) == 8 && queue.Count == 1,
                "A self-replenishing inbox monopolized the frame");
            var host = new GameObject("PerformanceProbe");
            GameObject a = null, b = null; Material material = null;
            try
            {
                host.SetActive(false);
                var labels = host.AddComponent<RoaActorNameplates>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(RoaActorNameplates).GetMethod("EnsureCanvas", flags).Invoke(labels, null);
                MethodInfo warm = typeof(RoaActorNameplates).GetMethod("AcquirePlate", flags);
                warm.Invoke(labels, new object[] { 0 }); warm.Invoke(labels, new object[] { 1 });
                MethodInfo acquire = typeof(RoaActorNameplates).GetMethod("ActorPlate", flags);
                object alice = acquire.Invoke(labels, new object[] { "alice" });
                object bob = acquire.Invoke(labels, new object[] { "bob" });
                Need(alice != null && bob != null && !ReferenceEquals(alice, bob)
                    && ReferenceEquals(acquire.Invoke(labels, new object[] { "alice" }), alice),
                    "A visible-order change reassigned another actor's label");
                var labelField = alice.GetType().GetField("ApocalypseEnemyName");
                var firstName = labelField.GetValue(alice) as TMPro.TextMeshProUGUI;
                var secondName = labelField.GetValue(bob) as TMPro.TextMeshProUGUI;
                if (firstName != null && secondName != null)
                {
                    Need(firstName.fontSharedMaterial == secondName.fontSharedMaterial
                        && Mathf.Approximately(firstName.outlineWidth, .16f),
                        "Labels instantiated separate outline materials or lost their outline");
                    GameObject secondRoot=(GameObject)bob.GetType().GetField("Root").GetValue(bob);
                    var compactLevel=(TMPro.TextMeshProUGUI)bob.GetType().GetField("ApocalypseLevel").GetValue(bob);
                    var badgeImages=secondRoot.GetComponentsInChildren<UnityEngine.UI.Image>(true);
                    Need(badgeImages.Length>0,"Compact actor lost the level badge background");
                    foreach(var badgeImage in badgeImages)
                        Need(badgeImage.transform.IsChildOf(compactLevel.transform.parent),
                            "A subsequent actor recreated individual health-bar images");
                    foreach(string field in new[]{"ApocalypseEnemyName","ApocalypseLevel"})
                    {
                        var original=((TMPro.TextMeshProUGUI)alice.GetType().GetField(field).GetValue(alice)).rectTransform;
                        var compact=((TMPro.TextMeshProUGUI)bob.GetType().GetField(field).GetValue(bob)).rectTransform;
                        var originalRoot=(RectTransform)alice.GetType().GetField("Rect").GetValue(alice);
                        var compactRoot=(RectTransform)bob.GetType().GetField("Rect").GetValue(bob);
                        Need(original.localScale==compact.localScale,
                            "Compact text changed TMP's local glyph scale: "+field);
                        var expected=new Vector3[4];var actual=new Vector3[4];
                        original.GetWorldCorners(expected);compact.GetWorldCorners(actual);
                        for(int corner=0;corner<4;corner++)
                            Need(Vector3.Distance(originalRoot.InverseTransformPoint(expected[corner]),
                                compactRoot.InverseTransformPoint(actual[corner]))<.01f,
                                "Compact actor text moved relative to its shared badge: "+field);
                    }
                }
                var same = typeof(RoaActorNameplates).GetMethod("SameContent", BindingFlags.Static | BindingFlags.NonPublic);
                var entry = new RoaActorNameplates.Entry { Name = "Игрок", Hp = 100, MaxHp = 100, Level = 3 };
                var moved = entry; moved.World = Vector3.one;
                Need((bool)same.Invoke(null, new object[] { entry, moved }), "Movement needlessly invalidated label content");
                moved.Hp--;
                Need(!(bool)same.Invoke(null, new object[] { entry, moved }), "Health changes did not invalidate label content");
                var view = host.AddComponent<RoaCharacterView>();
                view.SetPresentationLod(RoaActorPresentationTier.Far);
                Need(view.RemotePoseInterval > 0, "Distant NPCs still retarget every frame");
                view.SetPresentationLod(RoaActorPresentationTier.Near);
                Need(view.RemotePoseInterval == 0, "Near animation lost its full cadence");

                a = GameObject.CreatePrimitive(PrimitiveType.Cube); b = GameObject.CreatePrimitive(PrimitiveType.Cube);
                a.name = "Fixed prop a"; b.name = "Fixed prop b"; b.transform.position = Vector3.right * 3;
                material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                var ar = a.GetComponent<MeshRenderer>(); var br = b.GetComponent<MeshRenderer>();
                ar.sharedMaterial = br.sharedMaterial = material;
                Need(RoaCityRenderBatches.Eligible(ar), "An ordinary fixed opaque prop cannot batch");
                a.AddComponent<RoaAuthoredWalkFloor>();
                Need(!RoaCityRenderBatches.Eligible(ar), "Walkable mesh geometry was exposed to static batching");
                UnityEngine.Object.DestroyImmediate(a.GetComponent<RoaAuthoredWalkFloor>());
                a.name = "Gate prop";
                Need(!RoaCityRenderBatches.Eligible(ar), "Moving gate was eligible for fixed batching");
                a.name = "Fixed prop a";
                Bounds beforeA = ar.bounds, beforeB = br.bounds;
                StaticBatchingUtility.Combine(new[] { a, b }, null);
                Need(ar.isPartOfStaticBatch && br.isPartOfStaticBatch, "Runtime static batching did not activate");
                Need((ar.bounds.center - beforeA.center).sqrMagnitude < .000001f
                    && (br.bounds.center - beforeB.center).sqrMagnitude < .000001f
                    && a.GetComponent<Collider>().enabled && b.GetComponent<Collider>().enabled,
                    "Batching moved authored geometry or disabled collision");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                if (a != null) UnityEngine.Object.DestroyImmediate(a);
                if (b != null) UnityEngine.Object.DestroyImmediate(b);
                if (material != null) UnityEngine.Object.DestroyImmediate(material);
            }
            RoaActorPresentationLodProbe.Run();
            RoaHudCanvasProbe.Run();
            string audit = Environment.GetEnvironmentVariable("ROA_CITY_RENDER_AUDIT");
            if (!string.IsNullOrEmpty(audit)) InspectCity(audit);
            Debug.Log("[CROWD PERFORMANCE] PASS: bounded FIFO inbox, stable actor labels, content invalidation, near/far cadence and fixed-prop batching with original positions/colliders.");
        }

        static void InspectCity(string output)
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/sluiceCity.unity");
            var roots = new Newtonsoft.Json.Linq.JArray();
            foreach (Transform root in RoaCityRenderBatches.FixedRoots(scene))
            {
                int total = 0, eligible = 0, unreadable = 0, blocked = 0;
                var materials = new Dictionary<Material, int>();
                foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>())
                {
                    total++;
                    if (r.HasPropertyBlock()) blocked++;
                    MeshFilter filter = r.GetComponent<MeshFilter>();
                    if (filter != null && filter.sharedMesh != null && !filter.sharedMesh.isReadable) unreadable++;
                    if (!RoaCityRenderBatches.Eligible(r)) continue;
                    eligible++; Material m = r.sharedMaterial;
                    materials.TryGetValue(m, out int count); materials[m] = count + 1;
                }
                int repeated = 0; foreach (int count in materials.Values) if (count > 1) repeated += count;
                roots.Add(new Newtonsoft.Json.Linq.JObject { ["root"] = root.name, ["renderers"] = total,
                    ["eligible"] = eligible, ["unreadable"] = unreadable, ["propertyBlocked"] = blocked,
                    ["materials"] = materials.Count, ["repeatedMaterialRenderers"] = repeated });
            }
            System.IO.File.WriteAllText(output, roots.ToString());
        }

        public static void CheckBatchLifetime()
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                var container = new GameObject("Container");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(container, scene);
                var first = new GameObject("CityLayout"); first.transform.SetParent(container.transform);
                new GameObject("Removed decoration").transform.SetParent(first.transform);
                var second = new GameObject("StvorInfrastructure");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(second, scene);
                using (var roots = RoaCityRenderBatches.FixedRoots(scene).GetEnumerator())
                {
                    Need(roots.MoveNext() && roots.Current == first.transform, "Nested fixed root was not discovered");
                    UnityEngine.Object.DestroyImmediate(first);
                    Need(roots.MoveNext() && roots.Current == second.transform,
                        "Removing a root between batching frames broke the remaining hierarchy scan");
                }
            }
            finally { UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene); }
            Debug.Log("[CITY BATCH LIFETIME] PASS: nested roots and decoration removed between frames.");
        }
    }
}
#endif
