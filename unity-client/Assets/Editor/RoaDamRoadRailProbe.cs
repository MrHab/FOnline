using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaDamRoadRailProbe
    {
        [MenuItem("Realm of Ashes/Zones/Check dam road railway")]
        public static void Run()
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            var definition = JsonConvert.DeserializeObject<LocationDefinition>(File.ReadAllText(
                Path.Combine(root, "data/zones/authored/z_10_10.json")));
            EditorSceneManager.OpenScene("Assets/Scenes/Kromka/Locations/z_10_10.unity");
            var location = UnityEngine.Object.FindFirstObjectByType<RoaUnityLocationScene>();
            var painter = new GameObject("RailProbeGroundPainter");
            painter.AddComponent<RoaLocalTerrain>().InitializeAuthoredSurface(definition, null, location.GroundRenderer);
            try
            {
                Physics.SyncTransforms();
                var rail = UnityEngine.Object.FindObjectsByType<RoaDamRoadRailProjection>(FindObjectsSortMode.None).FirstOrDefault(r=>r.Profile.route=="ore_freight_rail"||r.Profile.route.Contains("ore_freight_rail_authored_part_"));
                if (rail == null || rail.GetComponentsInChildren<MeshFilter>().Length != 4)
                    throw new InvalidOperationException("Railway render geometry is missing.");
                if (rail.GetComponentsInChildren<Collider>().Length != 0)
                    throw new InvalidOperationException("Rail components block the shared deck.");
                AssertVisibleDeckRails(location);
                AssertHeavyVehicleCorridor(root);
                var points = rail.Profile.points;
                if (Mathf.Abs(points[0].x + 160f) > 0.001f || Mathf.Abs(points[points.Length - 1].x - 160f) > 0.001f)
                    throw new InvalidOperationException("Railway does not reach both sector edges.");
                for (int i = 0; i < points.Length; i++)
                {
                    var p = points[i];
                    if(RoaSectorSurface.IsClosedFreightAt(p.x,p.z))continue;
                    if (RoaDamRoadWaterProjection.InWater(new Vector3(p.x, 0f, p.z)))
                        throw new InvalidOperationException($"Railway enters water at {p.x}, {p.z}.");
                    if (p.x > -122f && p.x < -87f && Mathf.Abs(p.z + 106f) > 0.001f)
                        throw new InvalidOperationException("Rails miss the bridge deck.");
                    if (i % 4 != 0 || i < 8 || i > points.Length - 9) continue;
                    float y = RoaDamRoadRailProjection.SurfaceAt(p.x, p.z);
                    var overlaps = Physics.OverlapCapsule(new Vector3(p.x, y + 0.55f, p.z),
                        new Vector3(p.x, y + 1.45f, p.z), 0.32f);
                    foreach (Collider collider in overlaps)
                        if (collider.bounds.max.y > y + 0.4f)
                            throw new InvalidOperationException($"Track blocked at {p.x}, {p.z} by {collider.name} < {collider.transform.parent?.name}.");
                }
                Debug.Log("[ROA DAM ROAD RAIL] PASS: continuous ballasted railway on both banks, walkable bridge crown, clear route corridor.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(painter);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
            RoaDamRoadBridgeWalkProbe.Run();
        }

        private static void AssertVisibleDeckRails(RoaUnityLocationScene location)
        {
            var proxies = new List<GameObject>();
            var decks = new List<MeshCollider>();
            try
            {
                foreach (var placed in location.GetComponentsInChildren<Kromka.Authoring.KromkaPlacedObjectAuthoring>())
                {
                    if (!placed.StableObjectId.StartsWith("roadOutpost_bridge_deck_", StringComparison.Ordinal)) continue;
                    foreach (MeshFilter filter in placed.GetComponentsInChildren<MeshFilter>())
                    {
                        var proxy = new GameObject("ImportedBridgeSurfaceProbe");
                        proxies.Add(proxy);
                        proxy.transform.SetPositionAndRotation(filter.transform.position, filter.transform.rotation);
                        proxy.transform.localScale = filter.transform.lossyScale;
                        MeshCollider collider = proxy.AddComponent<MeshCollider>();
                        collider.sharedMesh = filter.sharedMesh;
                        decks.Add(collider);
                    }
                }
                Physics.SyncTransforms();
                for (float x = -118f; x < -90f; x += 2f)
                foreach (float z in new[] { -106.8f, -105.2f })
                {
                    float top = float.NegativeInfinity;
                    foreach (MeshCollider deck in decks)
                        if (deck.Raycast(new Ray(new Vector3(x, 3f, z), Vector3.down), out RaycastHit hit, 6f))
                            top = Mathf.Max(top, hit.point.y);
                    if (!float.IsFinite(top)) throw new InvalidOperationException("No imported deck under railway.");
                    float railTop = RoaDamRoadRailProjection.SurfaceAt(x, z) + RoaDamRoadRailProjection.RailHeadRise;
                    var p=RoaSectorSurface.Find(RoaZoneReliefProjection.DamRoadZone);
                    var freight=p?.railInfrastructure?.FirstOrDefault(r=>!r.foreign&&r.sourceRoadId=="ore_freight_rail_authored");
                    if(freight==null)
                    {
                        if(railTop<top+.235f||railTop>top+.255f)throw new InvalidOperationException($"Rail head at {railTop} is buried or floating above native deck {top}.");
                        if(Mathf.Abs(top+RoaDamRoadRailProjection.BridgeBedRiseAt(z)-RoaZoneReliefProjection.GroundHeightAt(x,z))>.01f)throw new InvalidOperationException("Actor feet and the ballast crown disagree.");
                    }
                    else
                    {
                        float declared=RoaSectorRailInfrastructure.FormationHeight(freight,x,z);
                        if(Mathf.Abs(RoaZoneReliefProjection.GroundHeightAt(x,z)-declared)>.01f)throw new InvalidOperationException("Actor feet disagree with the continuous engineered freight formation.");
                        float physical=float.NegativeInfinity;
                        foreach(var surface in location.GetComponentsInChildren<MeshCollider>().Where(c=>c.name=="FreightFormationCollider"))
                            if(surface.Raycast(new Ray(new Vector3(x,3,z),Vector3.down),out RaycastHit hit,6))physical=Mathf.Max(physical,hit.point.y);
                        if(!float.IsFinite(physical)||Mathf.Abs(physical-declared)>.01f)throw new InvalidOperationException("Freight bed collision does not support the visible track.");
                        if(physical<top-.01f||physical-.25f>top+.01f)throw new InvalidOperationException("Freight foundation has a gap above or intersects below the native bridge deck.");
                    }
                }
            }
            finally { foreach (GameObject proxy in proxies) UnityEngine.Object.DestroyImmediate(proxy); }
        }

        private static void AssertHeavyVehicleCorridor(string root)
        {
            var vehicles = JObject.Parse(File.ReadAllText(Path.Combine(root, "data/kromka/vehicles.json")));
            foreach (JObject vehicle in vehicles["vehicles"])
            {
                string id = (string)vehicle["itemId"];
                if (id != "pickup" && id != "armyTruck") continue;
                Vector3 half = new Vector3((float)vehicle["hull"]["length"] * 0.5f, 0.4f,
                    (float)vehicle["hull"]["width"] * 0.5f);
                for (float x = -130f; x <= -19f; x += 0.5f)
                {
                    float y = RoaZoneReliefProjection.GroundHeightAt(x, -106f);
                    foreach (Collider collider in Physics.OverlapBox(new Vector3(x, y + 0.65f, -106f), half))
                        throw new InvalidOperationException($"{id} full rectangle blocked at x={x} by {collider.name} < {collider.transform.parent?.name}.");
                }
            }
        }
    }
}
