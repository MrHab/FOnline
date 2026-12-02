using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    public sealed partial class RoaStvorHydraulicInfrastructure
    {
        // A bonded lower contact course uses only the existing abutment sides.
        // It is a finish of their structural prism, never a new earth embankment
        // or a ring of arbitrary rocks around the whole concrete dam.
        private void BankContacts(RoaSectorSurface.Profile p, RoaGlobalMapRelief relief, Source d)
        {
            var rock = new Geometry(p);
            float cap = d.crest + .03f * HeightMetre;
            foreach (Vector2[] polygon in d.abutments)
            {
                Vector2 centre = polygon.Aggregate(Vector2.zero, (sum, point) => sum + point) / polygon.Length;
                for (int edge = 0; edge < polygon.Length; edge++)
                {
                    Vector2 from = polygon[edge], to = polygon[(edge + 1) % polygon.Length];
                    Vector2 outside = Outward(from, to, centre);
                    int count = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(from, to) / (2f * Metre)));
                    for (int step = 0; step < count; step++)
                    {
                        Vector2 a = Vector2.Lerp(from, to, step / (float)count);
                        Vector2 b = Vector2.Lerp(from, to, (step + 1) / (float)count);
                        Vector2 mid = (a + b) * .5f + outside * (.12f * Metre);
                        // The end bonded into the main dam is not an exposed
                        // bank face and must keep the continuous concrete skin.
                        if (mid.x >= d.upstream[0].x && mid.x <= d.upstream[d.upstream.Length - 1].x)
                        {
                            float upper = AtX(d.upstream, mid.x).y, lower = AtX(d.downstream, mid.x).y;
                            if (mid.y > Mathf.Min(upper, lower) && mid.y < Mathf.Max(upper, lower)) continue;
                        }
                        float topA = ContactTop(a), topB = ContactTop(b);
                        float bottomA = Toe(p, relief, a, d.sill), bottomB = Toe(p, relief, b, d.sill);
                        if (topA <= bottomA + .10f * HeightMetre || topB <= bottomB + .10f * HeightMetre) continue;
                        Vector3 localMid = Local(p, V(mid, d.crest));
                        var water = RoaSectorSurface.WaterAt(p, localMid.x, localMid.z);
                        // Only a bank's visible contact is dressed. A drowned
                        // face gets no broad masonry sheet beneath the lake.
                        if (water.Inside && (Mathf.Max(topA, topB) - p.datum) * p.gain <= water.Height + .25f) continue;
                        Vector2 coverA = a + outside * (.045f * Metre), coverB = b + outside * (.045f * Metre);
                        rock.Quad(V(coverA, bottomA), V(coverB, bottomB), V(coverB, topB), V(coverA, topA), N(outside));
                        // The small upper return actually meets the prism side;
                        // there is no floating or paper-thin top of the finish.
                        rock.Quad(V(a, topA), V(coverA, topA), V(coverB, topB), V(b, topB), Vector3.up);

                        float ContactTop(Vector2 at)
                        {
                            Vector2 sampled = at + outside * (.16f * Metre);
                            Vector3 local = Local(p, V(sampled, d.sill));
                            float ground = RoaSectorSurface.Height(p, relief, local.x, local.z, false, false, false, true) / p.gain + p.datum;
                            // At most 1.1 m of stone emerges from the measured
                            // native bank; the upper 1.8 m remains cast concrete.
                            return Mathf.Min(cap - 1.8f * HeightMetre, ground + 1.1f * HeightMetre);
                        }
                    }
                }
            }
            if (rock.indices.Count == 0) return;
            var albedo = Resources.Load<Texture2D>(RoaGroundTextures.ResourceFolder + "rocky_trail_albedo");
            var normal = Resources.Load<Texture2D>(RoaGroundTextures.ResourceFolder + "rocky_trail_normal");
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null || albedo == null || normal == null)
                throw new InvalidOperationException("Missing native Stvor rock-contact finish");
            var material = new Material(shader) { name = "StvorRockContact" };
            material.SetTexture("_BaseMap", albedo);
            material.SetTexture("_BumpMap", normal);
            material.SetTextureScale("_BaseMap", Vector2.one / 1.8f);
            material.SetTextureScale("_BumpMap", Vector2.one / 1.8f);
            material.SetColor("_BaseColor", new Color(.68f, .68f, .62f));
            material.SetFloat("_BumpScale", .7f);
            material.SetFloat("_Metallic", 0);
            material.SetFloat("_Smoothness", .12f);
            material.EnableKeyword("_NORMALMAP");
            _materials.Add(material);
            Render("StvorAbutmentRockContacts", "abutment-rock-contacts", rock, material, false, false);
        }

        // Detail stays in the shared authored frame: adjacent sectors clip the same
        // assemblies and never produce a second traffic surface over the crest.
        private void CrestRealism(RoaSectorSurface.Profile p, Source d)
        {
            var recess = new Geometry(p);
            var metal = new Geometry(p);
            var lamps = new Geometry(p);
            float floor = d.crest + .03f * HeightMetre;
            float first = d.upstream[0].x, last = d.upstream[d.upstream.Length - 1].x;

            // A fine, raised dark joint has finite thickness without coplanar
            // triangles or a step collider across the public concrete passage.
            for (float x = first + 12f * Metre; x < last - 3f * Metre; x += 12f * Metre)
            {
                Vector2 a = AtX(d.upstream, x), b = AtX(d.downstream, x);
                Vector2 across = (b - a).normalized;
                Vector2 centre = (a + b) * .5f;
                OrientedBox(recess, centre, across, Vector2.Distance(a, b) - 1.5f * Metre,
                    .035f * Metre, floor + .006f * HeightMetre, floor + .012f * HeightMetre);
            }

            foreach (Vector2[] edge in new[] { d.upstream, d.downstream })
            {
                for (int i = 1; i < edge.Length; i++)
                {
                    Vector2 a = edge[i - 1], b = edge[i], tangent = (b - a).normalized;
                    Vector2 middle = (a + b) * .5f;
                    Vector2 centre = (AtX(d.upstream, middle.x) + AtX(d.downstream, middle.x)) * .5f;
                    Vector2 inward = (centre - middle).normalized;
                    Vector2 start = a + inward * (.95f * Metre), end = b + inward * (.95f * Metre);
                    // Bonded dark drain channel, covered at maintenance intervals.
                    OrientedBox(recess, (start + end) * .5f, tangent,
                        Vector2.Distance(start, end), .26f * Metre,
                        floor + .006f * HeightMetre, floor + .014f * HeightMetre);
                    float length = Vector2.Distance(start, end) / Metre;
                    for (float distance = 2f; distance < length - 1f; distance += 6f)
                    {
                        Vector2 at = start + tangent * (distance * Metre);
                        foreach (float side in new[] { -1f, 1f })
                            OrientedBox(metal, at + inward * (side * .14f * Metre), tangent,
                                1.15f * Metre, .035f * Metre,
                                floor + .014f * HeightMetre, floor + .035f * HeightMetre);
                        for (int bar = -3; bar <= 3; bar++)
                            OrientedBox(metal, at + tangent * (bar * .17f * Metre), inward,
                                .29f * Metre, .04f * Metre,
                                floor + .014f * HeightMetre, floor + .035f * HeightMetre);
                    }
                }
            }

            foreach (JObject gate in d.gates)
            {
                float x = Required(gate, "x"), width = Required(gate, "widthMap");
                Vector2 face = AtX(d.downstream, x), along = TangentAtX(d.downstream, x);
                Vector2 outside = new Vector2(along.y, -along.x).normalized;
                if (outside.y > 0) outside = -outside;
                Vector2 drive = face - outside * (1.2f * Metre);
                // Gate spindle gantry occupies the existing drive's outer strip.
                // Its feet bear on the cap, leaving the centre completely open.
                float half = width * .5f - .75f * Metre;
                foreach (float sign in new[] { -1f, 1f })
                {
                    Vector2 foot = drive + along * (sign * half);
                    OrientedBox(metal, foot, along, .68f * Metre, .75f * Metre,
                        floor, floor + .12f * HeightMetre);
                    OrientedBox(metal, foot, along, .22f * Metre, .35f * Metre,
                        floor + .12f * HeightMetre, floor + 2.45f * HeightMetre);
                    Vector2 spindle = drive + along * (sign * .9f * Metre);
                    OrientedBox(metal, spindle, along, .09f * Metre, .09f * Metre,
                        floor + 1.25f * HeightMetre, floor + 2.7f * HeightMetre);
                    OrientedBox(metal, spindle, along, .3f * Metre, .35f * Metre,
                        floor + 2.35f * HeightMetre, floor + 2.65f * HeightMetre);
                    // A horizontal drive shaft joins the two bearings above the
                    // already supported housing, with no floating cable ends.
                    Beam(metal, V(drive, floor + 1.25f * HeightMetre),
                        V(spindle, floor + 1.25f * HeightMetre), .065f * Metre, .065f * Metre);
                    Beam(metal, V(foot, floor + .25f * HeightMetre),
                        V(foot - outside * (.5f * Metre), floor + 1.65f * HeightMetre),
                        .10f * Metre, .10f * Metre);
                    OrientedBox(metal, foot - outside * (.5f * Metre), along,
                        .4f * Metre, .4f * Metre, floor, floor + .15f * HeightMetre);
                    OrientedBox(metal, foot - outside * (.5f * Metre), along,
                        .12f * Metre, .12f * Metre, floor, floor + 1.65f * HeightMetre);
                }
                OrientedBox(metal, drive, along, 2f * half + .5f * Metre, .38f * Metre,
                    floor + 2.25f * HeightMetre, floor + 2.48f * HeightMetre);
                // Bulkhead light is fixed under the gantry beam, aimed at its
                // gate. The overview copies the fixture; local play uses its light.
                OrientedBox(metal,drive,along,.85f*Metre,.40f*Metre,floor+2.18f*HeightMetre,floor+2.25f*HeightMetre);
                OrientedBox(lamps,drive,along,.62f*Metre,.28f*Metre,floor+2.16f*HeightMetre,floor+2.18f*HeightMetre);
                Vector3 lampAt=Local(p,V(drive,floor+2.15f*HeightMetre));
                if(Mathf.Abs(lampAt.x)<p.width*.5f&&Mathf.Abs(lampAt.z)<p.depth*.5f)
                {
                    var fixture=new GameObject("GateWorkLight_"+gate.Value<string>("id"));fixture.transform.SetParent(transform,false);
                    fixture.transform.localPosition=lampAt;
                    fixture.transform.localRotation=Quaternion.LookRotation(Local(p,V(face+outside*(.3f*Metre),d.lowerWater+1.5f*HeightMetre))-lampAt);
                    var light=fixture.AddComponent<Light>();light.type=LightType.Spot;light.range=20;light.intensity=3;
                    light.spotAngle=65;light.innerSpotAngle=40;light.color=new Color(1,.83f,.58f);light.shadows=LightShadows.None;
                }
                Vector2 cableAt = drive - outside * (.5f * Metre);
                Beam(metal, V(drive, floor + 1.15f * HeightMetre),
                    V(cableAt, floor + 1.15f * HeightMetre), .055f * Metre, .055f * Metre);
                OrientedBox(metal, cableAt, along, .055f * Metre, .055f * Metre,
                    floor + .08f * HeightMetre, floor + 1.15f * HeightMetre);
            }

            Render("StvorCrestJointsAndDrainage", "crest-joints-drainage", recess,
                Metal("StvorJointRecess", new Color(.15f, .17f, .16f)), false, false);
            Render("StvorGateGantryAndDrainGrates", "gate-gantry-drain-grates", metal,
                Metal("StvorServiceSteel", new Color(.22f, .28f, .27f)), false, false);
            var lampMaterial=Metal("StvorGateWorkLamps",new Color(1,.85f,.55f));
            lampMaterial.EnableKeyword("_EMISSION");lampMaterial.SetColor("_EmissionColor",new Color(2,1.4f,.55f));
            Render("StvorGateWorkLampLenses","gate-work-lamp-lenses",lamps,lampMaterial,false,false);
            ControlPost(p, d, floor);
        }

        private void ControlPost(RoaSectorSurface.Profile p, Source d, float floor)
        {
            if (d.abutments.Length == 0) return;
            Vector2[] polygon = d.abutments[0];
            Vector2 centre = polygon.Aggregate(Vector2.zero, (sum, at) => sum + at) / polygon.Length;
            centre += Vector2.up * (1.5f * Metre);
            // A small open shelter protects the existing paired valve cabinets.
            // All additions, including the roof corners, stay two metres clear
            // of the public route. A constrained platform keeps its cabinets
            // exposed rather than acquiring an obstructing miniature building.
            foreach (float dx in new[] { -1.65f, 1.65f })
                foreach (float dz in new[] { -1.1f, 1.1f })
                {
                    Vector2 at = centre + new Vector2(dx, dz) * Metre;
                    if (!RealismInside(at, polygon) || !RealismRouteClear(p, at, .05f)) return;
                }
            var roof = new Geometry(p);
            float low = floor + 2.5f * HeightMetre, high = floor + 2.62f * HeightMetre;
            OrientedBox(roof, centre, Vector2.right, 3.3f * Metre, 2.2f * Metre, low, high);
            foreach (float x in new[] { -1.45f, 1.45f })
            {
                Vector2 foot = centre + new Vector2(x, .90f) * Metre;
                OrientedBox(roof, foot, Vector2.right, .36f * Metre, .36f * Metre,
                    floor, floor + .09f * HeightMetre);
                OrientedBox(roof, foot, Vector2.right, .12f * Metre, .12f * Metre, floor, low);
                Beam(roof, V(foot, floor + 1.9f * HeightMetre),
                    V(foot - Vector2.up * (1.3f * Metre), low), .10f * Metre, .10f * Metre);
            }
            foreach (float x in new[] { -1.45f, 0, 1.45f })
                OrientedBox(roof, centre + Vector2.right * (x * Metre), Vector2.right,
                    .09f * Metre, 2.2f * Metre, low - .12f * HeightMetre, low);
            Render("StvorCabinetShelter", "cabinet-weather-shelter", roof,
                Metal("StvorCabinetShelterSteel", new Color(.18f, .25f, .25f)), false, false);
        }

        private static bool RealismInside(Vector2 point, Vector2[] polygon)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
                if ((polygon[i].y > point.y) != (polygon[j].y > point.y)
                    && point.x < (polygon[j].x - polygon[i].x) * (point.y - polygon[i].y)
                        / (polygon[j].y - polygon[i].y) + polygon[i].x) inside = !inside;
            return inside;
        }

        private static bool RealismRouteClear(RoaSectorSurface.Profile p, Vector2 authored, float radiusMetres)
        {
            Vector3 local = Local(p, V(authored, p.datum));
            Vector2 point = new Vector2(local.x, local.z);
            foreach (var route in CrestAccessRoutes(p))
            {
                var points = route.points != null && route.points.Length > 1 ? route.points : new[] { route.a, route.b };
                for (int i = 1; i < points.Length; i++)
                {
                    Vector2 a = new Vector2(points[i - 1].x, points[i - 1].z);
                    Vector2 b = new Vector2(points[i].x, points[i].z), delta = b - a;
                    float t = delta.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(point - a, delta) / delta.sqrMagnitude) : 0;
                    if (Vector2.Distance(point, a + delta * t) < route.halfWidth + radiusMetres + 2f) return false;
                }
            }
            return true;
        }
    }
}
