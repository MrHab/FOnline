#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorCityDressing
    {
        const string HydraulicRoot = "PressureFiltrationAssembly";
        const float HydraulicFloor = .654f;
        static readonly Vector3[] FilterCentres = { new Vector3(.2f, HydraulicFloor, .3f), new Vector3(.2f, HydraulicFloor, 1.4f) };

        static void BuildPressureFiltration(DressingBuild build, JObject spec)
        {
            string id = spec.Value<string>("id");
            Need(build.instances.TryGetValue(id, out var trailer), "Pressure filtration requires the completed native trailer");
            var native = trailer.GetComponentsInChildren<Transform>(true).Single(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject));
            Need(spec.Value<string>("prefab") == "SM_Bld_Trailer_01", "Pressure filtration layout is measured only for Trailer_01");
            Need(build.instances.TryGetValue("stvor_dress_water_manifold", out var manifold), "Pressure filtration requires the native three-pipe manifold");
            var nativeManifold = manifold.GetComponentsInChildren<Transform>(true).Single(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject));
            VerifyFilterSpace(native.gameObject);
            var assembly = new GameObject(HydraulicRoot); assembly.transform.SetParent(trailer.transform, false);
            assembly.transform.SetPositionAndRotation(native.position, native.rotation); assembly.transform.localScale = Vector3.one;
            var materials = AssetDatabase.LoadAllAssetsAtPath("Assets/Art/Kromka/StvorInfrastructure/InfrastructureGeometry.asset").OfType<Material>().ToArray();
            Material Material(string fragment) => materials.FirstOrDefault(m => m.name.Contains(fragment)) ?? throw new InvalidOperationException("Missing persistent hydraulic material " + fragment);
            var blue = Material("Uprava blue steel"); var metal = Material("Galvanized steel");
            var dark = AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Kromka/BunkerInteriors/BunkerWarmConcrete.mat") ?? metal;
            var light = AssetDatabase.LoadAssetAtPath<Material>("Assets/Resources/RealmOfAshes/StvorFormworkConcreteCrest.mat") ?? metal;
            void Tube(string name, Vector3 a, Vector3 b, float radius, Material m) => HydraulicRound(build, assembly.transform, name, a, b, radius, radius, m);
            void Cone(string name, Vector3 a, Vector3 b, float lower, float upper, Material m) => HydraulicRound(build, assembly.transform, name, a, b, lower, upper, m);
            var boxes = new RoaStvorInfrastructureGeometry.Builder(assembly, asset => { if (asset is Mesh mesh) build.generated.Add(mesh); });
            for (int vessel = 0; vessel < 2; vessel++)
            {
                Vector3 p = FilterCentres[vessel]; string prefix = "Filter " + (vessel + 1);
                var marker = new GameObject(prefix + " body contract"); marker.transform.SetParent(assembly.transform, false); marker.transform.localPosition = p;
                var capsule = marker.AddComponent<CapsuleCollider>(); capsule.radius = .3f; capsule.height = 1.6f; capsule.center = Vector3.up * .8f;
                Tube(prefix + " pressure shell", p + Vector3.up * .15f, p + Vector3.up * 1.5f, .3f, blue);
                Tube(prefix + " lower flange", p + Vector3.up * .15f, p + Vector3.up * .195f, .32f, metal);
                Tube(prefix + " bolted lid flange", p + Vector3.up * 1.48f, p + Vector3.up * 1.54f, .32f, metal);
                Cone(prefix + " pressure lid", p + Vector3.up * 1.54f, p + Vector3.up * 1.6f, .29f, .055f, blue);
                Tube(prefix + " head port", p + Vector3.up * 1.58f, p + Vector3.up * 1.675f, .055f, metal);
                for (int foot = 0; foot < 3; foot++)
                {
                    float angle = foot * Mathf.PI * 2 / 3;
                    Vector3 q = p + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * .22f;
                    Tube(prefix + " foot " + foot, q, q + Vector3.up * .19f, .035f, metal);
                    var plate = boxes.Box(prefix + " foot bearing plate " + foot, q + Vector3.up * .008f, new Vector3(.11f, .016f, .11f), metal, false, .003f);
                    var contact = new GameObject(prefix + " floor contact " + foot); contact.transform.SetParent(assembly.transform, false); contact.transform.localPosition = q;
                }
                for (int bolt = 0; bolt < 8; bolt++)
                {
                    float angle = bolt * Mathf.PI / 4; var q = p + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * .275f;
                    Tube(prefix + " lid bolt " + bolt, q + Vector3.up * 1.535f, q + Vector3.up * 1.565f, .018f, dark);
                }
                Vector3 gauge = p + new Vector3(-.385f, 1.12f, 0);
                Tube(prefix + " gauge stem", p + new Vector3(-.27f, 1.12f, 0), gauge, .024f, metal);
                Tube(prefix + " pressure gauge bezel", gauge, gauge + Vector3.left * .035f, .09f, metal);
                Tube(prefix + " pressure gauge dial", gauge + Vector3.left * .035f, gauge + Vector3.left * .039f, .075f, light);
                Vector3 dial = gauge + Vector3.left * .041f;
                Tube(prefix + " gauge needle", dial, dial + new Vector3(0, .044f, -.028f), .004f, dark);
                for (int tick = 0; tick < 7; tick++)
                { float a = (tick * 40 - 30) * Mathf.Deg2Rad; var d = new Vector3(0, Mathf.Cos(a), Mathf.Sin(a)); Tube(prefix + " gauge tick " + tick, dial + d * .055f, dial + d * .065f, .0025f, dark); }
            }
            Vector3 pump = new Vector3(.2f, HydraulicFloor, .85f);
            boxes.Box("Centrifugal pump floor bed", pump + Vector3.up * .035f, new Vector3(.36f, .07f, .32f), metal, true, .012f);
            Tube("Pump volute housing", pump + new Vector3(-.08f, .25f, 0), pump + new Vector3(.08f, .25f, 0), .13f, blue);
            Tube("Connected pump motor", pump + new Vector3(.08f, .25f, 0), pump + new Vector3(.33f, .25f, 0), .105f, metal);
            Tube("Pump inlet port", pump + new Vector3(0, .25f, -.10f), pump + new Vector3(0, .25f, -.15f), .055f, metal);
            Tube("Pump outlet port", pump + new Vector3(0, .25f, .10f), pump + new Vector3(0, .25f, .15f), .055f, metal);
            boxes.Box("Pump terminal box", pump + new Vector3(0, .37f, 0), new Vector3(.14f, .08f, .13f), metal, true, .006f);
            boxes.Box("Filter control cabinet", FilterCentres[1] + new Vector3(.385f, 1.03f, 0), new Vector3(.14f, .3f, .25f), blue, true, .012f);
            boxes.Box("Control cabinet mounting rail", FilterCentres[1] + new Vector3(.305f, 1.03f, 0), new Vector3(.05f, .26f, .25f), metal, false, .006f);
            for (int button = 0; button < 3; button++) boxes.Box("Control status button " + button, FilterCentres[1] + new Vector3(.46f, 1.10f - button * .07f, 0), new Vector3(.012f, .032f, .05f), button == 1 ? light : metal, false, .003f);
            var rings = ActualManifoldRingCentres(nativeManifold.gameObject);
            var pipeTargets = new[] { FilterCentres[0] + Vector3.up * 1.675f, FilterCentres[1] + Vector3.up * 1.675f, FilterCentres[0] + new Vector3(.34f, .66f, 0) };
            for (int line = 0; line < 3; line++)
            {
                Vector3 start = assembly.transform.InverseTransformPoint(rings[line]); Vector3 target = pipeTargets[line];
                float corridorX = line == 2 ? .62f : .1f + line * .15f;
                var points = new List<Vector3> { start, new Vector3(start.x, 3.05f + line * .07f, start.z), new Vector3(corridorX, 3.05f + line * .07f, start.z), new Vector3(corridorX, 3.05f + line * .07f, target.z) };
                if (line == 2) points.Add(new Vector3(corridorX, target.y, target.z));
                else points.Add(new Vector3(target.x, 3.05f + line * .07f, target.z));
                points.Add(target);
                HydraulicPipe(build, assembly.transform, "Manifold circuit " + line, points, .04f, metal);
                Tube("Manifold socket coupling " + line, start - Vector3.up * .012f, start + Vector3.up * .085f, .076f, blue);
                var anchor = new GameObject("Native manifold ring " + line); anchor.transform.SetParent(assembly.transform, false); anchor.transform.position = rings[line];
                Vector3 origin = assembly.transform.TransformPoint(new Vector3(3, 3.05f + line * .07f, start.z));
                Need(HorizontalHostHit(native.gameObject, origin, -assembly.transform.right, 4, out _, out Vector3 wall), "Hydraulic pipe has no actual solid rear wall penetration");
                Vector3 rear = assembly.transform.InverseTransformPoint(wall);
                Tube("Sealed rear wall pipe flange " + line, rear - Vector3.right * .075f, rear + Vector3.right * .075f, .085f, blue);
                var penetration = new GameObject("Actual rear wall penetration " + line); penetration.transform.SetParent(assembly.transform, false); penetration.transform.position = wall;
                if (line == 2) Tube("Filter backwash body port", target - Vector3.right * .07f, target, .06f, metal);
            }
            HydraulicPipe(build, assembly.transform, "Series filter transfer through pump", new[] { FilterCentres[0] + new Vector3(0, .25f, .34f), pump + new Vector3(0, .25f, -.15f), pump + new Vector3(0, .25f, .15f), FilterCentres[1] + new Vector3(0, .25f, -.34f) }, .04f, metal);
            Tube("First filter transfer port", FilterCentres[0] + new Vector3(0, .25f, .27f), FilterCentres[0] + new Vector3(0, .25f, .34f), .055f, metal);
            Tube("Second filter transfer port", FilterCentres[1] + new Vector3(0, .25f, -.34f), FilterCentres[1] + new Vector3(0, .25f, -.27f), .055f, metal);
            boxes.Flush();
            Physics.SyncTransforms();
            var row = build.rows[id]; var markerObject = trailer.GetComponent<KromkaPlacedObjectAuthoring>(); bool blocks = KromkaWalkCollision.BlocksWalking(trailer);
            markerObject.Configure(id, "cargoStack", "structure", row["tags"].ToObject<string[]>(), false, blocks, blocks); row["collision"] = blocks ? "solid" : "none";
            foreach (var p in KromkaWorldSceneExporter.ExportedCollision(markerObject, row).Properties()) row[p.Name] = p.Value.DeepClone();
            row["pressureFiltration"] = true;
        }

        static Vector3[] ActualManifoldRingCentres(GameObject native)
        {
            var points = RenderedVertices(native).Select(native.transform.InverseTransformPoint).ToArray(); float top = points.Max(p => p.y);
            var topPoints = points.Where(p => p.y >= top - .002f).OrderBy(p => p.x).ToArray(); var groups = new List<List<Vector3>>();
            foreach (var point in topPoints) { if (groups.Count == 0 || point.x - groups[groups.Count - 1].Last().x > .2f) groups.Add(new List<Vector3>()); groups[groups.Count - 1].Add(point); }
            Need(groups.Count == 3, "Native manifold must have three separate actual top pipe rings");
            return groups.Select(g => native.transform.TransformPoint(BoundsOf(g).center)).ToArray();
        }

        static void HydraulicPipe(DressingBuild build, Transform parent, string name, IReadOnlyList<Vector3> points, float radius, Material material)
        {
            for (int i = 1; i < points.Count; i++) if ((points[i] - points[i - 1]).sqrMagnitude > .000001f)
                HydraulicRound(build, parent, name + " segment " + (i - 1), points[i - 1], points[i], radius, radius, material);
            var route = new GameObject(name + " actual route"); route.transform.SetParent(parent, false);
            for (int i = 0; i < points.Count; i++) { var joint = new GameObject("Joint " + i); joint.transform.SetParent(route.transform, false); joint.transform.localPosition = points[i]; }
        }
        static void HydraulicRound(DressingBuild build, Transform parent, string name, Vector3 a, Vector3 b, float r0, float r1, Material material)
        {
            var direction = (b - a).normalized; Need(direction.sqrMagnitude > .9f, "Zero length hydraulic tube");
            var x = Vector3.Cross(direction, Mathf.Abs(direction.y) > .9f ? Vector3.right : Vector3.up).normalized; var y = Vector3.Cross(direction, x).normalized;
            var vertices = new List<Vector3>(); var triangles = new List<int>();
            void Triangle(Vector3 p, Vector3 q, Vector3 r) { int i = vertices.Count; vertices.Add(p); vertices.Add(q); vertices.Add(r); triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2); }
            for (int side = 0; side < 24; side++)
            {
                float p = side * Mathf.PI / 12, q = (side + 1) * Mathf.PI / 12; var u = x * Mathf.Cos(p) + y * Mathf.Sin(p); var v = x * Mathf.Cos(q) + y * Mathf.Sin(q);
                Triangle(a + u * r0, b + v * r1, b + u * r1); Triangle(a + u * r0, a + v * r0, b + v * r1); Triangle(a, a + v * r0, a + u * r0); Triangle(b, b + u * r1, b + v * r1);
            }
            var mesh = new Mesh { name = "Hydraulic_" + name.Replace(' ', '_') }; mesh.SetVertices(vertices); mesh.SetTriangles(triangles, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds(); build.generated.Add(mesh);
            var go = new GameObject(name); go.transform.SetParent(parent, false); go.AddComponent<MeshFilter>().sharedMesh = mesh; go.AddComponent<MeshRenderer>().sharedMaterial = material;
        }

        static JObject VerifyPressureFiltration(DressingBuild build, GameObject trailer)
        {
            var native = trailer.GetComponentsInChildren<Transform>(true).Single(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject));
            var assembly = trailer.transform.Find(HydraulicRoot); Need(assembly != null, "Saved pressure filtration assembly is missing");
            Need(!assembly.IsChildOf(native), "Hydraulic geometry must not alter the imported native subtree");
            var clearance = VerifyFilterSpace(native.gameObject); var vessels = new JArray(); float maximumFloorError = 0;
            for (int i = 0; i < 2; i++)
            {
                string prefix = "Filter " + (i + 1); var body = assembly.Find(prefix + " pressure shell"); Need(body != null, "Saved pressure vessel shell missing");
                var p = body.GetComponent<MeshFilter>().sharedMesh.vertices.Select(body.TransformPoint).Select(native.InverseTransformPoint).ToArray(); var bounds = BoundsOf(p);
                Need(Mathf.Abs(bounds.size.x - .6f) < .003f && Mathf.Abs(bounds.size.z - .6f) < .003f && Mathf.Abs(bounds.size.y - 1.35f) < .003f, "Saved pressure shell dimensions changed");
                for (int foot = 0; foot < 3; foot++)
                {
                    var anchor = assembly.Find(prefix + " floor contact " + foot); Need(anchor != null, "Saved filter floor contact missing");
                    var q = native.InverseTransformPoint(anchor.position); Need(NativeHydraulicFloorAt(native.gameObject, q.x, q.z, out float floor), "Filter foot leaves actual native floor triangles");
                    float error = Mathf.Abs(q.y - floor); Need(error < .003f, "Saved filter foot floats above native floor"); maximumFloorError = Mathf.Max(maximumFloorError, error);
                    var mesh = assembly.Find(prefix + " foot " + foot).GetComponent<MeshFilter>().sharedMesh;
                    Need(mesh.vertices.Select(assembly.TransformPoint).Any(v => Vector3.Distance(v, anchor.position) < .003f), "Actual saved foot mesh has no floor-bearing endpoint");
                }
                vessels.Add(new JObject { ["id"] = prefix, ["nativeFrameShellBounds"] = B(bounds), ["diameter"] = .6, ["equipmentHeightWithoutPorts"] = 1.6, ["actualNativeFloorContacts"] = 3 });
            }
            var nativeManifold = build.instances["stvor_dress_water_manifold"].GetComponentsInChildren<Transform>(true).Single(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject));
            var rings = ActualManifoldRingCentres(nativeManifold.gameObject); var connections = new JArray(); float maximumEndpointError = 0;
            foreach (var route in assembly.GetComponentsInChildren<Transform>(true).Where(t => t.name.EndsWith(" actual route", StringComparison.Ordinal)))
            {
                var joints = route.Cast<Transform>().ToArray(); string pipeName = route.name.Substring(0, route.name.Length - " actual route".Length);
                for (int segment = 1; segment < joints.Length; segment++)
                {
                    if (Vector3.Distance(joints[segment - 1].position, joints[segment].position) < .001f) continue;
                    var tube = assembly.Find(pipeName + " segment " + (segment - 1)); Need(tube != null, "Saved hydraulic tube segment missing");
                    var vertices = tube.GetComponent<MeshFilter>().sharedMesh.vertices.Select(tube.TransformPoint).ToArray();
                    foreach (var end in new[] { joints[segment - 1], joints[segment] })
                    { float gap = vertices.Min(v => Vector3.Distance(v, end.position)); Need(gap < .002f, "Saved hydraulic segments do not share their actual mesh endpoints"); maximumEndpointError = Mathf.Max(maximumEndpointError, gap); }
                }
                if (pipeName.StartsWith("Manifold circuit ", StringComparison.Ordinal))
                {
                    int line = int.Parse(pipeName.Substring("Manifold circuit ".Length)); float gap = Vector3.Distance(joints[0].position, rings[line]); Need(gap < .02f, "Saved hydraulic pipe misses native manifold ring"); maximumEndpointError = Mathf.Max(maximumEndpointError, gap);
                    var port = assembly.Find(line == 0 ? "Filter 1 head port" : line == 1 ? "Filter 2 head port" : "Filter backwash body port");
                    gap = port.GetComponent<MeshFilter>().sharedMesh.vertices.Select(port.TransformPoint).Min(v => Vector3.Distance(v, joints[joints.Length - 1].position));
                    Need(gap < .002f, "Saved circuit does not meet an actual filter port mesh endpoint"); maximumEndpointError = Mathf.Max(maximumEndpointError, gap);
                    var wall = assembly.Find("Actual rear wall penetration " + line); Need(wall != null, "Saved actual rear wall penetration is missing");
                    Need(HorizontalHostHit(native.gameObject, wall.position + assembly.right * .1f, -assembly.right, .2f, out _, out Vector3 contact) && Vector3.Distance(contact, wall.position) < .003f, "Saved rear pipe flange no longer contacts actual native wall");
                }
                else
                {
                    var ports = new[] { "First filter transfer port", "Pump inlet port", "Pump outlet port", "Second filter transfer port" };
                    for (int joint = 0; joint < joints.Length; joint++)
                    {
                        var port = assembly.Find(ports[joint]); float gap = port.GetComponent<MeshFilter>().sharedMesh.vertices.Select(port.TransformPoint).Min(v => Vector3.Distance(v, joints[joint].position));
                        Need(gap < .002f, "Saved serial filter connection misses its real pump/filter port"); maximumEndpointError = Mathf.Max(maximumEndpointError, gap);
                    }
                }
                connections.Add(new JObject { ["id"] = pipeName, ["actualSharedJoints"] = new JArray(joints.Select(t => V(t.position))), ["meshSegments"] = joints.Length - 1 });
            }
            Need(connections.Count == 4, "Expected inlet, outlet, backwash and serial pump transfer circuits");
            var bed = assembly.Find("Centrifugal pump floor bed").GetComponent<BoxCollider>();
            for (int sx = -1; sx <= 1; sx += 2) for (int sz = -1; sz <= 1; sz += 2)
            {
                var p = native.InverseTransformPoint(bed.transform.TransformPoint(new Vector3(bed.size.x * sx / 2, -bed.size.y / 2, bed.size.z * sz / 2)));
                Need(NativeHydraulicFloorAt(native.gameObject, p.x, p.z, out float floor), "Pump bed leaves actual native trailer floor");
                float error = Mathf.Abs(p.y - floor); Need(error < .003f, "Pump bed floats above actual native floor"); maximumFloorError = Mathf.Max(maximumFloorError, error);
            }
            return new JObject { ["type"] = "two-pressure-filter-bodies-pump-and-three-circuit-native-manifold", ["bodyCount"] = vessels.Count, ["nativePrefabCount"] = trailer.GetComponentsInChildren<Transform>(true).Count(t => PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)), ["floorSupportMaximumError"] = maximumFloorError, ["pipeEndpointMaximumError"] = maximumEndpointError, ["vessels"] = vessels, ["connections"] = connections, ["nativeInteriorClearance"] = clearance, ["nativePrefabUntouched"] = true };
        }

        static JObject VerifyFilterSpace(GameObject native)
        {
            int obstacles = 0; var reservations = new JArray();
            foreach (var centre in FilterCentres)
            {
                foreach (float dx in new[] { -.30f, 0, .30f }) foreach (float dz in new[] { -.30f, 0, .30f })
                { Need(NativeHydraulicFloorAt(native, centre.x + dx, centre.z + dz, out float floor) && Mathf.Abs(floor - HydraulicFloor) < .005f, "Pressure vessel footprint leaves actual broad native floor"); }
                foreach (var renderer in native.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy))
                {
                    var f = renderer.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                    var vertices = f.sharedMesh.vertices.Select(f.transform.TransformPoint).Select(native.transform.InverseTransformPoint).ToArray(); var indices = f.sharedMesh.triangles;
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        var polygon = new List<Vector3> { vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]] };
                        polygon = HydraulicClip(polygon, p => p.y - HydraulicFloor - .025f); polygon = HydraulicClip(polygon, p => HydraulicFloor + 1.85f - p.y);
                        polygon = HydraulicClip(polygon, p => p.x - centre.x + .37f); polygon = HydraulicClip(polygon, p => centre.x + .37f - p.x);
                        polygon = HydraulicClip(polygon, p => p.z - centre.z + .37f); polygon = HydraulicClip(polygon, p => centre.z + .37f - p.z);
                        if (polygon.Count > 0) obstacles++;
                    }
                }
                reservations.Add(new JObject { ["nativeFloorCentre"] = V(centre), ["clearanceBoxSize"] = new JObject { ["x"] = .74, ["y"] = 1.85, ["z"] = .74 } });
            }
            Need(obstacles == 0, "Pressure vessel body reservation intersects actual native furniture/wall triangles: " + obstacles);
            return new JObject { ["nativeFurnitureTriangleIntersections"] = obstacles, ["bodyReservations"] = reservations, ["method"] = "actual saved native triangle clipping against two body envelopes; floors excluded below floor+0.025m" };
        }
        static List<Vector3> HydraulicClip(List<Vector3> input, Func<Vector3, float> side)
        {
            var output = new List<Vector3>(); if (input.Count == 0) return output; var previous = input[input.Count - 1]; float pd = side(previous);
            foreach (var current in input) { float cd = side(current); if ((pd >= 0) != (cd >= 0)) output.Add(Vector3.LerpUnclamped(previous, current, pd / (pd - cd))); if (cd >= 0) output.Add(current); previous = current; pd = cd; } return output;
        }
        static bool NativeHydraulicFloorAt(GameObject native, float x, float z, out float height)
        {
            height = 0; bool found = false;
            foreach (var r in native.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy))
            {
                var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null) continue;
                var vertices = f.sharedMesh.vertices.Select(f.transform.TransformPoint).Select(native.transform.InverseTransformPoint).ToArray(); var indices = f.sharedMesh.triangles;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var p = new[] { vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]] };
                    if (p.Any(v => Mathf.Abs(v.y - HydraulicFloor) > .005f) || Vector3.Cross(p[1] - p[0], p[2] - p[0]).y <= 0 || !InsideTriangle(new Vector2(x, z), p)) continue;
                    height = PlaneHeight(p, x, z); found = true;
                }
            }
            return found;
        }
    }
}
#endif
