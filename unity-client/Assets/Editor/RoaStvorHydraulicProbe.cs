using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Evidence from saved native assets only. Never builds, projects, saves or simulates movement.</summary>
    public static class RoaStvorHydraulicProbe
    {
        private const string CanonicalWater = "Assets/Art/Kromka/Meshes/Kromka_GlobalWater_Clean.asset";
        private static readonly HashSet<string> StructuralZones = new HashSet<string> { "z_09_13", "z_10_13" };

        public static void Run() => RunCore(true);
        public static void RunForAcceptance() => RunCore(false);
        private static void RunCore(bool exitEditor)
        {
            string output = Environment.GetEnvironmentVariable("ROA_STVOR_PROBE_OUT")
                ?? Path.GetFullPath(Path.Combine(Application.dataPath, "../../artifacts/stvor-reference/native"));
            Directory.CreateDirectory(output);
            var sectors = new List<object>();
            var captures = new List<object>();
            var globals = new List<object>();
            bool passed = false;
            string failure = null;
            try
            {
                TextAsset text = Resources.Load<TextAsset>(RoaStvorHydraulicInfrastructure.ResourceKey);
                Require(text != null, "Missing saved Stvor source resource");
                JObject source = JObject.Parse(text.text);
                Require(source.Value<string>("schema") == RoaStvorHydraulicInfrastructure.SourceSchema, "Wrong source schema");
                JArray affected = (JArray)source["affectedSectors"];
                Require(affected.Count == 18 && affected.Select(s => (string)s["zoneId"]).Distinct().Count() == 18,
                    "Expected 18 distinct authored affected sectors");
                string fingerprint = Hash(Encoding.UTF8.GetBytes(text.text));
                foreach (JToken sector in affected.OrderBy(s => (string)s["zoneId"], StringComparer.Ordinal))
                {
                    string id = (string)sector["locationId"], zone = (string)sector["zoneId"];
                    RoaSectorSurface.Profile profile = RoaSectorSurface.Find(id);
                    Require(profile != null && profile.zoneId == zone, "Missing/mismatched profile " + id);
                    string path = KromkaLocationSceneCatalog.ScenePath(id);
                    Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    RoaUnityLocationScene location = Find<RoaUnityLocationScene>(scene).Single(s => s.LocationId == id);
                    Require(location.GroundRenderer != null, "Missing saved ground " + id);
                    var ground = location.GroundRenderer.GetComponent<MeshFilter>()?.sharedMesh;
                    Require(ground != null, "Missing saved ground mesh " + id);
                    string groundReference = Reference(ground);
                    var structures = location.GetComponentsInChildren<RoaStvorHydraulicInfrastructure>(true);
                    Require(structures.Length == (StructuralZones.Contains(zone) ? 1 : 0), "Unexpected hydraulic clipping owner " + zone);
                    string[] before = structures.SelectMany(s => AuditParts(s, profile, source, fingerprint)).OrderBy(s => s, StringComparer.Ordinal).ToArray();
                    var rays = new List<object>();
                    Physics.SyncTransforms();
                    foreach (var structure in structures)
                    {
                        AuditRays(structure, profile, (JObject)source["dam"], rays);
                        AuditOutlets(structure, profile, source, text, location, rays);
                    }
                    scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    location = Find<RoaUnityLocationScene>(scene).Single(s => s.LocationId == id);
                    Require(Reference(location.GroundRenderer.GetComponent<MeshFilter>().sharedMesh) == groundReference, "Ground reference changed after reload " + id);
                    structures = location.GetComponentsInChildren<RoaStvorHydraulicInfrastructure>(true);
                    string[] after = structures.SelectMany(s => AuditParts(s, profile, source, fingerprint)).OrderBy(s => s, StringComparer.Ordinal).ToArray();
                    Require(before.SequenceEqual(after), "Persistent hydraulic references changed after reload " + id);
                    sectors.Add(new { id, zone, path, groundReference, sourceFingerprint = fingerprint, structures = structures.Length,
                        persistedReferences = after, reloadPreserved = true, rays });
                    if (StructuralZones.Contains(zone)) CaptureLocal(location, structures.Single(), profile, output, captures);
                }
                foreach (bool mobile in new[] { false, true })
                    CaptureGlobal(source, mobile, output, captures, globals);
                passed = true;
                Debug.Log("[STVOR NATIVE] PASS: saved assets in 18 sectors, geometry raycasts, references after reload, actual desktop/mobile overview. Walk and vehicle movement were not tested.");
            }
            catch (Exception error) { failure = error.ToString(); Debug.LogException(error); }
            File.WriteAllText(Path.Combine(output, "report.json"), JsonConvert.SerializeObject(new {
                schema = "roa.stvorNativeEvidence.v1", passed, failure, evidence = "saved native geometry and actual rendered assets",
                scenesRegenerated = false, scenesSaved = false, playerMovementTested = false, vehicleMovementTested = false,
                sectors, globals, captures }, Formatting.Indented));
            if (exitEditor && Application.isBatchMode) EditorApplication.Exit(passed ? 0 : 1);
            else if (!passed) throw new InvalidOperationException(failure);
        }

        private static IEnumerable<string> AuditParts(RoaStvorHydraulicInfrastructure structure, RoaSectorSurface.Profile profile,
            JObject source, string fingerprint)
        {
            string context = profile.zoneId;
            Require(structure.ZoneId == context && structure.AuthoredStructureId == (string)source["dam"]["id"], "Wrong hydraulic identity " + context);
            Require(structure.SourceFingerprint == fingerprint, "Stale hydraulic source " + context);
            Require(structure.SavedGeometryRevision == RoaStvorHydraulicInfrastructure.GeometryRevision, "Stale outlet geometry revision " + context);
            Require(structure.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Length == 0, "Generic object blockers on hydraulic walk surface " + context);
            MeshRenderer[] renderers = structure.GetComponentsInChildren<MeshRenderer>(true);
            Require(structure.Parts != null && structure.Parts.Count == renderers.Length && renderers.Length > 0, "Incomplete saved parts ledger " + context);
            Require(structure.Parts.Select(p => p.RendererName).Distinct().Count() == renderers.Length
                && structure.Parts.Select(p => p.StablePartId).Distinct().Count() == renderers.Length, "Duplicate part identity " + context);
            foreach (var part in structure.Parts)
            {
                MeshRenderer renderer = renderers.Single(r => r.name == part.RendererName);
                Require(renderer.enabled && renderer.gameObject.activeInHierarchy, "Disabled hydraulic part " + part.RendererName);
                Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                Require(mesh != null && mesh.isReadable && mesh.vertexCount > 0, "Missing saved readable mesh " + renderer.name);
                string meshReference = Reference(mesh);
                Require(renderer.sharedMaterials.Length > 0, "Missing materials " + renderer.name);
                string[] materialReferences = renderer.sharedMaterials.Select(Reference).ToArray();
                foreach (Material material in renderer.sharedMaterials)
                    Require(material.shader != null && material.shader.isSupported && !ShaderUtil.ShaderHasError(material.shader), "Unsupported native shader " + renderer.name);
                Collider[] colliders = renderer.GetComponents<Collider>();
                Require(colliders.Length == (part.HasNativeCollider ? 1 : 0), "Ledger collider mismatch " + renderer.name);
                if (part.HasNativeCollider)
                {
                    var collider = colliders[0] as MeshCollider;
                    Require(collider != null && collider.enabled && !collider.isTrigger && !collider.convex && collider.sharedMesh == mesh,
                        "Native collider is not the exact visible mesh " + renderer.name);
                    Require(Reference(collider.sharedMesh) == meshReference, "Collider native asset mismatch");
                }
                AuditMesh(mesh, renderer.name);
                foreach (Vector3 point in mesh.vertices)
                {
                    Vector3 local = structure.transform.InverseTransformPoint(renderer.transform.TransformPoint(point));
                    Require(local.x >= -profile.width * .5f - .02f && local.x <= profile.width * .5f + .02f
                        && local.z >= -profile.depth * .5f - .02f && local.z <= profile.depth * .5f + .02f,
                        "Geometry outside clipped sector " + renderer.name);
                }
                yield return part.StablePartId + ":" + meshReference + ":" + HashMesh(mesh) + ":" + string.Join("|", materialReferences);
            }
            foreach (var outlet in structure.Outlets)
                yield return "outlet:" + JsonConvert.SerializeObject(new {
                    outlet.gateId, outlet.mouthZoneId, mouth = XYZ(outlet.mouthAuthored), apronEnd = XYZ(outlet.apronEndAuthored),
                    outlet.distanceMetres, outlet.nativeGroundWorld, outlet.minimumWaterWorld, outlet.apronEndMinimumWaterWorld,
                    direction = new[] { outlet.direction.x, outlet.direction.y } }, Formatting.None);
        }

        private static void AuditOutlets(RoaStvorHydraulicInfrastructure structure, RoaSectorSurface.Profile profile, JObject source,
            TextAsset text, RoaUnityLocationScene location, List<object> reports)
        {
            string[] active = ((JArray)source["dam"]["activeGateIds"]).Values<string>().ToArray();
            Require(structure.Outlets != null && structure.Outlets.Select(o => o.gateId).OrderBy(id => id).SequenceEqual(active.OrderBy(id => id)), "Incomplete active outlet ledger " + profile.zoneId);
            var relief = Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            foreach (var saved in structure.Outlets)
            {
                var expected = RoaStvorHydraulicInfrastructure.LocateActiveOutlet(text, relief, saved.gateId);
                Require(Vector3.Distance(saved.mouthAuthored, expected.mouthAuthored) < .00001f
                    && Vector3.Distance(saved.apronEndAuthored, expected.apronEndAuthored) < .00001f
                    && Mathf.Abs(saved.minimumWaterWorld - expected.minimumWaterWorld) < .00001f
                    && saved.mouthZoneId == expected.mouthZoneId, "Stale physical outlet mouth " + saved.gateId);
                var owner = RoaSectorSurface.AllProfiles.Single(p => p.zoneId == saved.mouthZoneId);
                Vector3 local = RoaStvorHydraulicInfrastructure.Local(owner, saved.mouthAuthored);
                var water = RoaSectorSurface.WaterAt(owner, local.x, local.z);
                float waterWorld = water.Height / owner.gain + owner.datum;
                Require(water.Inside && RoaSectorSurface.IsWaterAt(owner, local.x, local.z)
                    && Mathf.Abs(waterWorld - saved.mouthAuthored.y) < .01f / 160f, "Outlet does not reach the actual common water " + saved.gateId);
                if (owner.zoneId != profile.zoneId)
                {
                    reports.Add(new { label = "outlet-mouth-ledger-neighbour", saved.gateId, saved.mouthZoneId, authored = XYZ(saved.mouthAuthored), waterWorld });
                    continue;
                }
                Vector3 worldMouth = structure.transform.TransformPoint(local);
                MeshCollider ground = location.GroundRenderer.GetComponent<MeshCollider>();
                RaycastHit bed = default;
                Require(ground != null && ground.Raycast(new Ray(worldMouth + Vector3.up * 100, Vector3.down), out bed, 200), "Missing actual saved ground at outlet");
                Require(bed.point.y < worldMouth.y - .10f * profile.gain / 160f, "Saved terrain still hides outlet source water");
                MeshCollider concrete = NamedCollider(structure, "StvorOutletConcrete_" + saved.gateId);
                Vector3 direction = structure.transform.TransformDirection(new Vector3(saved.direction.x * profile.width / profile.mapSpan, 0,
                    -saved.direction.y * profile.depth / profile.mapSpan).normalized).normalized;
                float mouthMetre = profile.gain / 160f;
                var hydraulicColliders = structure.GetComponentsInChildren<MeshCollider>();
                // At the real portal, the open window above source water must have no lifted plate, roof or pier across it.
                foreach (float lift in new[] { .15f, .55f, 1.05f })
                {
                    Vector3 start = worldMouth - direction * .65f + Vector3.up * (lift * mouthMetre);
                    Ray clear = new Ray(start, direction);
                    foreach (MeshCollider collider in hydraulicColliders)
                        Require(!collider.Raycast(clear, out RaycastHit _, 1.5f), "Native portal window occluded by " + collider.name + " / " + saved.gateId);
                }
                // The exact saved concrete floor remains submerged and physically present.
                Vector2 belowMap = new Vector2(saved.mouthAuthored.x, saved.mouthAuthored.z) + saved.direction * (1.2f / 16f);
                JObject gate = ((JArray)source["dam"]["gates"]).OfType<JObject>().Single(g => g.Value<string>("id") == saved.gateId);
                float sourceLevel = RoaStvorHydraulicInfrastructure.MinimumSourceWaterHeight(belowMap,
                    new Vector2(-saved.direction.y, saved.direction.x), gate.Value<float>("widthMap") * .5f);
                Vector3 sourcePoint = World(structure, profile, belowMap, sourceLevel);
                Require(concrete.Raycast(new Ray(sourcePoint + Vector3.up * 2, Vector3.down), out RaycastHit apronHit, 4), "Missing native outlet apron");
                Require(apronHit.point.y <= sourcePoint.y - .08f * mouthMetre && Vector3.Dot(apronHit.normal, Vector3.up) > .8f,
                    "Concrete apron closes the lowest actual cross-section of source water");
                reports.Add(new { label = "active-outlet-submerged-apron", point = XYZ(apronHit.point), normal = XYZ(apronHit.normal),
                    lowestSourceWater = XYZ(sourcePoint), submergedDepth = sourcePoint.y - apronHit.point.y });
                reports.Add(new { label = "actual-outlet-mouth", saved.gateId, saved.mouthZoneId, saved.distanceMetres, saved.minimumWaterWorld,
                    authored = XYZ(saved.mouthAuthored), world = XYZ(worldMouth), actualGround = XYZ(bed.point),
                    waterWorld, commonWaterOnly = true, portalWindowOpen = true });
            }
        }

        private static float WaterLevel(RoaSectorSurface.Profile profile, Vector2 map)
        {
            Vector3 local = RoaStvorHydraulicInfrastructure.Local(profile, new Vector3(map.x, 0, map.y));
            var water = RoaSectorSurface.WaterAt(profile, local.x, local.z);
            Require(water.Inside, "Native apron point outside authoritative water");
            return water.Height / profile.gain + profile.datum;
        }

        private static void AuditMesh(Mesh mesh, string context)
        {
            Vector3[] vertices = mesh.vertices, normals = mesh.normals;
            int[] indices = mesh.triangles;
            Require(normals.Length == vertices.Length && indices.Length > 0 && indices.Length % 3 == 0, "Invalid mesh channels " + context);
            for (int i = 0; i < vertices.Length; i++)
                Require(Finite(vertices[i]) && Finite(normals[i]) && normals[i].sqrMagnitude > .9f, "Nonfinite or missing mesh normal " + context);
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 cross = Vector3.Cross(vertices[indices[i + 1]] - vertices[indices[i]], vertices[indices[i + 2]] - vertices[indices[i]]);
                Require(cross.sqrMagnitude > 1e-12f && Vector3.Dot(cross.normalized, normals[indices[i]]) > .98f,
                    "Degenerate/backwards native triangle " + context + " / " + i / 3);
            }
        }

        private static void AuditRays(RoaStvorHydraulicInfrastructure structure, RoaSectorSurface.Profile profile, JObject dam, List<object> reports)
        {
            Vector2[] upstream = Points(dam["upstreamFace"]), downstream = Points(dam["downstreamFace"]);
            float cap = (float)dam["crestWorld"] + .03f / 160f;
            float wallHeight = ((float)dam["crestWorld"] + (float)dam["upstreamLevelWorld"]) * .5f;
            MeshCollider crest = NamedCollider(structure, "StvorDamCrestWalkSurface");
            MeshCollider wall = NamedCollider(structure, "StvorDamConcreteBody");
            int crestRays = 0, wallRays = 0, abutmentRays = 0;
            for (int i = 1; i < upstream.Length; i++)
                foreach (float fraction in new[] { .2f, .5f, .8f })
                {
                    Vector2 u = Vector2.Lerp(upstream[i - 1], upstream[i], fraction);
                    Vector2 d = Vector2.Lerp(downstream[i - 1], downstream[i], fraction);
                    Vector2 centre = (u + d) * .5f;
                    if (Inside(profile, centre)) { RayHit(crest, World(structure, profile, centre, cap), Vector3.up, "crest", reports); crestRays++; }
                    foreach (bool upper in new[] { true, false })
                    {
                        Vector2 a = upper ? upstream[i - 1] : downstream[i - 1];
                        Vector2 b = upper ? upstream[i] : downstream[i];
                        Vector2 at = upper ? u : d, across = upper ? d : u;
                        Vector2 n = Outward(a, b, across);
                        Vector2 cover = at + n * (.08f / 16f);
                        if (!Inside(profile, cover)) continue;
                        Vector3 normal = structure.transform.TransformDirection(new Vector3(n.x * profile.mapSpan / profile.width, 0,
                            -n.y * profile.mapSpan / profile.depth).normalized).normalized;
                        RayHit(wall, World(structure, profile, cover, wallHeight), normal, upper ? "upstream-wall" : "downstream-wall", reports);
                        wallRays++;
                    }
                }
            var polygons = (JArray)dam["abutmentPolygons"];
            for (int i = 0; i < polygons.Count; i++)
            {
                Vector2[] polygon = Points(polygons[i]);
                Vector2 centre = polygon.Aggregate(Vector2.zero, (sum, v) => sum + v) / polygon.Length;
                MeshCollider abutment = structure.GetComponentsInChildren<MeshCollider>().FirstOrDefault(c => c.name == "StvorAbutment_" + i);
                if (abutment == null) continue;
                if (Inside(profile, centre)) { RayHit(abutment, World(structure, profile, centre, cap), Vector3.up, "abutment-cap-" + i, reports); abutmentRays++; }
                for (int edge = 0; edge < polygon.Length; edge++)
                {
                    Vector2 a = polygon[edge], b = polygon[(edge + 1) % polygon.Length], at = (a + b) * .5f;
                    if (!Inside(profile, at)) continue;
                    Vector2 n = Outward(a, b, centre);
                    Vector3 normal = structure.transform.TransformDirection(new Vector3(n.x * profile.mapSpan / profile.width, 0,
                        -n.y * profile.mapSpan / profile.depth).normalized).normalized;
                    RayHit(abutment, World(structure, profile, at, wallHeight), normal, "abutment-wall-" + i, reports); abutmentRays++;
                }
            }
            Require(crestRays > 0 && wallRays > 0 && abutmentRays > 0, "Missing structural native ray coverage " + profile.zoneId);
        }

        private static void RayHit(MeshCollider collider, Vector3 expected, Vector3 outward, string label, List<object> reports)
        {
            Require(collider.Raycast(new Ray(expected + outward * 2, -outward), out RaycastHit hit, 4), "Missing native ray hit " + label + "/" + collider.name);
            float error = Vector3.Distance(hit.point, expected), alignment = Vector3.Dot(hit.normal, outward);
            Require(error < .025f && alignment > .98f, "Incorrect native contact/normal " + label + " error=" + error + " normal=" + alignment);
            reports.Add(new { label, collider = collider.name, expected = XYZ(expected), point = XYZ(hit.point), normal = XYZ(hit.normal), error, alignment });
        }

        private static void CaptureGlobal(JObject source, bool mobile, string output, List<object> captures, List<object> reports)
        {
            Scene scene = EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.WorldMapScenePath, OpenSceneMode.Single);
            RoaUnityGlobalMapScene authored = Find<RoaUnityGlobalMapScene>(scene).Single();
            var appearances = authored.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true);
            Require(appearances.Length == 197, "Incomplete saved overview");
            Mesh canonical = AssetDatabase.LoadAssetAtPath<Mesh>(CanonicalWater);
            Require(canonical != null && canonical.isReadable, "Missing canonical saved water");
            var owners = new List<object>();
            foreach (var appearance in appearances)
            {
                Require(appearance.GetComponentsInChildren<Collider>(true).Length == 0, "Gameplay colliders in overview " + appearance.name);
                if (appearance.OriginalRenderers == null) continue;
                Require(appearance.OriginalMeshes != null && appearance.OriginalMeshes.Length == appearance.OriginalRenderers.Length, "Invalid originals ledger " + appearance.name);
                for (int i = 0; i < appearance.OriginalRenderers.Length; i++)
                {
                    MeshRenderer original = appearance.OriginalRenderers[i];
                    if (original == null || original.name != "CleanWater_SURFACE_MEP") continue;
                    Mesh mesh = appearance.OriginalMeshes[i];
                    Require(mesh == canonical && AssetDatabase.GetAssetPath(mesh) == CanonicalWater, "Noncanonical original clean water " + appearance.name);
                    Require(mesh.vertexCount == canonical.vertexCount && mesh.triangles.Length == canonical.triangles.Length, "Original clean water topology mismatch");
                    owners.Add(new { owner = appearance.name, index = i, reference = Reference(mesh), vertices = mesh.vertexCount, triangles = mesh.triangles.Length / 3 });
                }
            }
            Require(owners.Count == 1, "Canonical original water must have exactly one owner");
            var obsolete = Find<Transform>(scene).Where(t => t.name == "NorthernSluices_DamComplex_MEP"
                || t.name == "NorthernReservoirs_3_REFERENCE" || t.name == "NorthernDamCrowns_3_REFERENCE"
                || t.name.StartsWith("NorthernSluice_CrownDam_", StringComparison.Ordinal)
                || t.name.StartsWith("NorthernSluice_WesternSpillway_", StringComparison.Ordinal)
                || t.name.StartsWith("NorthernSluice_EasternDiversion_", StringComparison.Ordinal)).ToArray();
            foreach (var node in obsolete)
                Require(!node.gameObject.activeInHierarchy, "Obsolete dam hierarchy is active " + node.name);
            var map = new GameObject("StvorNativeOverviewCapture").AddComponent<RoaWorldMap3D>();
            map.SetWorldSize(380, 300); map.AttachForProbe(scene, authored, mobile);
            foreach (var appearance in appearances)
            {
                appearance.SetMobile(mobile);
                Require(appearance.DesktopDetail.activeSelf == !mobile && appearance.MobileDetail.activeSelf == mobile, "Wrong actual mobile appearance " + appearance.name);
            }
            var hydraulicRenderers = authored.GetComponentsInChildren<MeshRenderer>(false).Where(r => r.enabled
                && r.sharedMaterials.Any(m => m != null && m.name.IndexOf("Stvor", StringComparison.Ordinal) >= 0)).ToArray();
            Require(hydraulicRenderers.Length > 0, "Missing visible saved hydraulic structure in actual overview mode");
            foreach (MeshRenderer renderer in hydraulicRenderers)
            {
                Require(renderer.GetComponent<MeshFilter>()?.sharedMesh != null, "Missing overview structure mesh " + renderer.name);
                Reference(renderer.GetComponent<MeshFilter>().sharedMesh);
                foreach (Material material in renderer.sharedMaterials) Reference(material);
            }
            string mode = mobile ? "mobile" : "desktop";
            int width = mobile ? 1280 : 1920, height = mobile ? 720 : 1080;
            foreach (var focus in new[] { (name: "hydro-overview", centre: new Vector2(200, 276), distance: 10f),
                (name: "dam-close", centre: new Vector2(206.7984f, 262.3f), distance: 2.5f) })
                foreach (bool top in new[] { true, false })
                {
                    map.FocusOn(focus.centre, focus.distance); map.SetView(top ? 0 : -25, top ? 86 : 58);
                    string path = Path.Combine(output, "global-" + focus.name + "-" + (top ? "top-" : "angle-") + mode + ".png");
                    map.CaptureTo(path, width, height);
                    captures.Add(new { path, mode, width, height, actualMobileAppearance = mobile, savedNativeScene = scene.path,
                        focus = new[] { focus.centre.x, focus.centre.y }, camera = XYZ(map.MapCamera.transform.position), sha256 = Hash(File.ReadAllBytes(path)) });
                }
            reports.Add(new { mobile, canonicalWater = owners, canonicalAsset = Reference(canonical), obsolete = obsolete.Select(t => new { t.name, active = t.gameObject.activeInHierarchy }).ToArray(),
                hydraulicRenderers = hydraulicRenderers.Select(r => new { r.name, mesh = Reference(r.GetComponent<MeshFilter>().sharedMesh), materials = r.sharedMaterials.Select(Reference).ToArray() }).ToArray(),
                actualAppearanceCount = appearances.Length, visibleRenderers = authored.GetComponentsInChildren<MeshRenderer>(false).Count(r => r.enabled) });
        }

        private static void CaptureLocal(RoaUnityLocationScene location, RoaStvorHydraulicInfrastructure structure, RoaSectorSurface.Profile profile,
            string output, List<object> captures)
        {
            var originalLights = Object.FindObjectsByType<Light>(FindObjectsSortMode.None).ToDictionary(l => l, l => l.enabled);
            bool oldFog = RenderSettings.fog; AmbientMode oldMode = RenderSettings.ambientMode; Color oldAmbient = RenderSettings.ambientLight;
            SphericalHarmonicsL2 oldProbe = RenderSettings.ambientProbe;
            var lightHost = new GameObject("StvorNativeCaptureLight");
            var cameraHost = new GameObject("StvorNativeCaptureCamera");
            Camera camera = cameraHost.AddComponent<Camera>();
            try
            {
                foreach (var pair in originalLights) pair.Key.enabled = false;
                RenderSettings.fog = false; RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = new Color(.38f, .37f, .34f);
                var ambient = new SphericalHarmonicsL2(); ambient.AddAmbientLight(RenderSettings.ambientLight); RenderSettings.ambientProbe = ambient;
                Light sun = lightHost.AddComponent<Light>(); sun.type = LightType.Directional; sun.color = new Color(1, .94f, .83f); sun.intensity = 1.05f; sun.shadows = LightShadows.Soft;
                sun.transform.rotation = Quaternion.Euler(52, -35, 0);
                camera.orthographic = true; camera.nearClipPlane = .1f; camera.farClipPlane = 2000; camera.backgroundColor = new Color(.22f, .25f, .26f); camera.clearFlags = CameraClearFlags.SolidColor;
                var renderers = structure.GetComponentsInChildren<MeshRenderer>();
                Bounds bounds = renderers[0].bounds; foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
                Bounds zone = location.GroundRenderer.bounds;
                foreach (bool mobile in new[] { false, true })
                    foreach (var focus in new[] { (name: "structure", bounds), (name: "approaches", bounds: zone) })
                        foreach (bool top in new[] { true, false })
                        {
                            Vector3 centre = focus.bounds.center;
                            float extent = Mathf.Max(focus.bounds.size.z, focus.bounds.size.x * 9f / 16f);
                            camera.orthographicSize = Mathf.Max(8, extent * .62f);
                            camera.transform.rotation = top ? Quaternion.Euler(90, 0, 0) : Quaternion.Euler(58, -32, 0);
                            camera.transform.position = centre - camera.transform.forward * 700;
                            string mode = mobile ? "mobile" : "desktop"; int width = mobile ? 1280 : 1920, height = mobile ? 720 : 1080;
                            string path = Path.Combine(output, profile.zoneId + "-" + focus.name + "-" + (top ? "top-" : "angle-") + mode + ".png");
                            Capture(camera, path, width, height, mobile, location);
                            captures.Add(new { path, mode, width, height, savedNativeScene = location.gameObject.scene.path, geometryChanged = false,
                                diagnosticLighting = true, focus = XYZ(centre), camera = XYZ(camera.transform.position), sha256 = Hash(File.ReadAllBytes(path)) });
                        }
            }
            finally
            {
                foreach (var pair in originalLights) if (pair.Key != null) pair.Key.enabled = pair.Value;
                RenderSettings.fog = oldFog; RenderSettings.ambientMode = oldMode; RenderSettings.ambientLight = oldAmbient; RenderSettings.ambientProbe = oldProbe;
                Object.DestroyImmediate(cameraHost); Object.DestroyImmediate(lightHost);
            }
        }

        private static void Capture(Camera camera, string path, int width, int height, bool mobile, RoaUnityLocationScene location)
        {
            Material[] grounds = location.GetComponentsInChildren<MeshRenderer>(true).SelectMany(r => r.sharedMaterials)
                .Where(m => m != null && m.shader != null && m.shader.name == RoaGroundTextures.ShaderName).Distinct().ToArray();
            var original = grounds.ToDictionary(m => m, m => m.IsKeywordEnabled(RoaGroundTextures.LiteKeyword));
            RenderTexture previous = RenderTexture.active, target = camera.targetTexture;
            float aspect = camera.aspect;
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                foreach (Material material in grounds) if (mobile) material.EnableKeyword(RoaGroundTextures.LiteKeyword); else material.DisableKeyword(RoaGroundTextures.LiteKeyword);
                rt.Create();
                camera.aspect = width / (float)height; camera.targetTexture = rt; camera.Render(); camera.Render();
                RenderTexture.active = rt; texture.ReadPixels(new Rect(0, 0, width, height), 0, 0); texture.Apply(); File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally
            {
                foreach (var pair in original) if (pair.Value) pair.Key.EnableKeyword(RoaGroundTextures.LiteKeyword); else pair.Key.DisableKeyword(RoaGroundTextures.LiteKeyword);
                camera.targetTexture = target; camera.aspect = aspect; RenderTexture.active = previous;
                Object.DestroyImmediate(texture); rt.Release(); Object.DestroyImmediate(rt);
            }
        }

        private static T[] Find<T>(Scene scene) where T : Component => scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<T>(true)).ToArray();
        private static MeshCollider NamedCollider(RoaStvorHydraulicInfrastructure structure, string name) => structure.GetComponentsInChildren<MeshCollider>().Single(c => c.name == name);
        private static Vector2[] Points(JToken points) => ((JArray)points).Select(p => new Vector2((float)p["x"], (float)p["y"])).ToArray();
        private static bool Inside(RoaSectorSurface.Profile p, Vector2 v) => v.x > p.mapMinX + .001f && v.x < p.mapMinX + p.mapSpan - .001f && v.y > p.mapMinY + .001f && v.y < p.mapMinY + p.mapSpan - .001f;
        private static Vector3 World(RoaStvorHydraulicInfrastructure s, RoaSectorSurface.Profile p, Vector2 v, float h) => s.transform.TransformPoint(RoaStvorHydraulicInfrastructure.Local(p, new Vector3(v.x, h, v.y)));
        private static Vector2 Outward(Vector2 a, Vector2 b, Vector2 inside) { Vector2 edge = b - a, n = new Vector2(-edge.y, edge.x).normalized; return Vector2.Dot(n, (a + b) * .5f - inside) < 0 ? -n : n; }
        private static bool Finite(Vector3 v) => !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
        private static float[] XYZ(Vector3 v) => new[] { v.x, v.y, v.z };
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static string Reference(Object asset)
        {
            Require(asset != null && AssetDatabase.Contains(asset), "Missing/transient native asset");
            Require(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long id), "Unresolved native asset " + asset.name);
            return AssetDatabase.GetAssetPath(asset) + "#" + guid + ":" + id;
        }
        private static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static string HashMesh(Mesh mesh)
        {
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream))
            {
                foreach (Vector3 p in mesh.vertices) { writer.Write(p.x); writer.Write(p.y); writer.Write(p.z); }
                foreach (Vector3 n in mesh.normals) { writer.Write(n.x); writer.Write(n.y); writer.Write(n.z); }
                foreach (int i in mesh.triangles) writer.Write(i);
                writer.Flush(); return Hash(stream.ToArray());
            }
        }
    }
}
