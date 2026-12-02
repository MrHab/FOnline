using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Saved concrete enclosure and service equipment for the single Stvor hydraulic node.
    /// Input X/Y and heights use the same authored map frame as the reservoir source.
    /// No imported model is resized and no geometry is rebuilt during Update.
    /// </summary>
    public sealed partial class RoaStvorHydraulicInfrastructure : MonoBehaviour
    {
        public const string ResourceKey = "RealmOfAshes/StvorHydrology";
        public const string RootName = "StvorHydraulicInfrastructure_AUTHORED";
        public const string SourceSchema = "roa.stvorHydrology.v1";
        public const int GeometryRevision = 3;
        public const int RealismRevision = 1;
        [SerializeField] private int _realismRevision;
        private const int MaterialRevision = 1;
        [SerializeField] private int _materialRevision;
        // Metres expressed in the common 320 m / 20 point, gain 160 authored frame.
        // Conversion through Profile below also handles a differently sized sector.
        private const float Metre = 1f / 16f;
        private const float HeightMetre = 1f / 160f;
        private const float ApronLengthMetres = 14f;
        [SerializeField] private string _authoredStructureId;
        [SerializeField] private string _sourceFingerprint;
        [SerializeField] private string _zoneId;
        [SerializeField] private List<PartDefinition> _parts = new List<PartDefinition>();
        [SerializeField] private List<OutletDefinition> _outlets = new List<OutletDefinition>();
        [SerializeField] private int _geometryRevision;
        [SerializeField] private string _crestAccessFingerprint;
        private readonly List<Mesh> _meshes = new List<Mesh>();
        private readonly List<Material> _materials = new List<Material>();
        public string AuthoredStructureId => _authoredStructureId;
        public string SourceFingerprint => _sourceFingerprint;
        public string ZoneId => _zoneId;
        public IReadOnlyList<PartDefinition> Parts => _parts;
        public IReadOnlyList<OutletDefinition> Outlets => _outlets;
        public int SavedGeometryRevision => _geometryRevision;

        [Serializable]
        public sealed class OutletDefinition
        {
            public string gateId, mouthZoneId;
            public Vector3 mouthAuthored, apronEndAuthored;
            public float distanceMetres, nativeGroundWorld;
            public float minimumWaterWorld, apronEndMinimumWaterWorld;
            public Vector2 direction;
        }

        [Serializable]
        public sealed class PartDefinition
        {
            [SerializeField] private string _rendererName;
            [SerializeField] private string _stablePartId;
            [SerializeField] private bool _hasNativeCollider;
            public string RendererName => _rendererName;
            public string StablePartId => _stablePartId;
            public bool HasNativeCollider => _hasNativeCollider;
            public PartDefinition(string rendererName, string stablePartId, bool hasNativeCollider)
            { _rendererName = rendererName; _stablePartId = stablePartId; _hasNativeCollider = hasNativeCollider; }
        }

        private sealed class Source
        {
            public string id;
            public Vector2[] upstream, downstream;
            public Vector2[][] abutments;
            public Vector3[] tailrace;
            public JObject[] gates;
            public HashSet<string> activeGates;
            public float crest, sill, upperWater, lowerWater;
        }

        public static void Ensure(LocationDefinition definition, Renderer ground)
        {
            if (definition == null || ground == null) return;
            var profile = RoaSectorSurface.Find(definition.Id);
            if (profile == null) return;
            var source = Resources.Load<TextAsset>(ResourceKey);
            if (source == null) return;
            var owner = ground.GetComponentInParent<RoaUnityLocationScene>()?.transform ?? ground.transform.root;
            var saved = owner.Find(RootName)?.GetComponent<RoaStvorHydraulicInfrastructure>();
            // A saved component is the prepared scene result. Runtime loading keeps
            // its exact meshes/colliders, rather than making a second dam over them.
            if (saved != null && saved.ZoneId == profile.zoneId && saved.Parts != null && saved.Parts.Count > 0
                && saved.SavedGeometryRevision == GeometryRevision
                && saved._realismRevision == RealismRevision
                && saved._materialRevision == MaterialRevision
                && saved.SourceFingerprint == Fingerprint(source.text)
                && saved._crestAccessFingerprint == CrestAccessFingerprint(profile)) { RoaStvorConcreteTraffic.Ensure(owner,profile,saved);return; }
            Build(owner, profile, Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey), source);
        }

        private static string Fingerprint(string text)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text)))
                    .Replace("-", string.Empty).ToLowerInvariant();
        }

        /// <summary>
        /// Call after terrain foundations have been prepared, before saving the sector.
        /// An explicit TextAsset permits editor probes to use the exact authored source.
        /// Water belongs to the shared hydrology source; this builder never adds a second water surface.
        /// </summary>
        public static RoaStvorHydraulicInfrastructure Build(Transform parent,
            RoaSectorSurface.Profile profile, RoaGlobalMapRelief relief, TextAsset source = null)
        {
            if (parent == null || profile == null || relief == null) return null;
            source = source != null ? source : Resources.Load<TextAsset>(ResourceKey);
            if (source == null) return null;
            Source data = Read(source.text);
            if (!Intersects(profile, data)) return null;
            Transform old = parent.Find(RootName);
            if (old != null)
            {
                old.gameObject.SetActive(false);
                if (Application.isPlaying) Destroy(old.gameObject); else DestroyImmediate(old.gameObject);
            }
            var host = new GameObject(RootName);
            host.transform.SetParent(parent, false);
            var builder = host.AddComponent<RoaStvorHydraulicInfrastructure>();
            builder._authoredStructureId = data.id;
            builder._zoneId = profile.zoneId;
            builder._sourceFingerprint = Fingerprint(source.text);
            builder._geometryRevision = GeometryRevision;
            builder._realismRevision = RealismRevision;
            builder._materialRevision = MaterialRevision;
            builder._crestAccessFingerprint = CrestAccessFingerprint(profile);
            builder.Generate(profile, relief, data);
            if (builder._meshes.Count == 0)
            {
                host.SetActive(false);
                if (Application.isPlaying) Destroy(host); else DestroyImmediate(host);
                return null;
            }
            RoaStvorConcreteTraffic.Ensure(parent,profile,builder);
            return builder;
        }

        // Exact existing cap producer, using the same Source/Outward/Geometry
        // triangle clip/Local path as Generate. It creates no scene objects.
        public static RoaStvorConcreteTraffic.MeshData SourceCapGeometry(RoaSectorSurface.Profile p,string sourceText)
        {
            Source d=Read(sourceText);var deck=new Geometry(p);float cap=d.crest+.03f*HeightMetre;
            for(int i=1;i<d.upstream.Length;i++)
            {
                Vector2 ua=d.upstream[i-1],ub=d.upstream[i],da=d.downstream[i-1],db=d.downstream[i];
                Vector2 un=Outward(ua,ub,(da+db)*.5f),dn=Outward(da,db,(ua+ub)*.5f);
                Vector2 uoA=ua+un*(.08f*Metre),uoB=ub+un*(.08f*Metre),doA=da+dn*(.08f*Metre),doB=db+dn*(.08f*Metre);
                deck.Quad(V(uoA,cap),V(doA,cap),V(doB,cap),V(uoB,cap),Vector3.up);
            }
            return new RoaStvorConcreteTraffic.MeshData{vertices=deck.vertices.ConvertAll(v=>new RoaStvorConcreteTraffic.Vertex{x=v.x,z=v.z,h=v.y}).ToArray(),indices=deck.indices.ToArray()};
        }

        private static Source Read(string text)
        {
            var root = JObject.Parse(text);
            if (root.Value<string>("schema") != SourceSchema)
                throw new InvalidOperationException("Unexpected Stvor hydrology schema");
            var dam = root["dam"] as JObject;
            if (dam == null) throw new InvalidOperationException("Missing Stvor dam definition");
            var source = new Source
            {
                id = dam.Value<string>("id"),
                upstream = Points(dam["upstreamFace"]),
                downstream = Points(dam["downstreamFace"]),
                crest = Required(dam, "crestWorld"), sill = Required(dam, "lowerSillWorld"),
                upperWater = Required(dam, "upstreamLevelWorld"),
                lowerWater = Required(dam, "downstreamPoolWorld"),
                gates = (dam["gates"] as JArray)?.ToObject<JObject[]>() ?? Array.Empty<JObject>()
            };
            source.activeGates = new HashSet<string>(dam["activeGateIds"] is JArray active
                ? active.ToObject<string[]>() : new[] { "stvor_flow_gate_1" }, StringComparer.Ordinal);
            var banks = dam["abutmentPolygons"] as JArray;
            source.abutments = new Vector2[banks?.Count ?? 0][];
            for (int i = 0; i < source.abutments.Length; i++) source.abutments[i] = Points(banks[i]);
            var tail = root["tailrace"]?["centerline"] as JArray;
            source.tailrace = new Vector3[tail?.Count ?? 0];
            for (int i = 0; i < source.tailrace.Length; i++)
            {
                var row = tail[i] as JObject;
                if (row == null) throw new InvalidOperationException("Invalid Stvor tailrace point");
                source.tailrace[i] = new Vector3(Required(row, "x"), Required(row, "h"), Required(row, "y"));
            }
            if (string.IsNullOrWhiteSpace(source.id) || source.upstream.Length < 2
                || source.downstream.Length != source.upstream.Length || source.crest <= source.upperWater
                || source.upperWater <= source.lowerWater || source.sill >= source.lowerWater || source.tailrace.Length < 2)
                throw new InvalidOperationException("Invalid Stvor dam geometry or levels");
            // Eight-metre monoliths and exact gate edges give the gravity base
            // enough vertices to taper before each real portal, without moving
            // the authored crest or water boundaries.
            var cuts = new SortedSet<float>(source.upstream.Select(v => v.x));
            for (float x = source.upstream[0].x + 8 * Metre; x < source.upstream[source.upstream.Length - 1].x; x += 8 * Metre) cuts.Add(x);
            foreach (var gate in source.gates)
                foreach (float side in new[] { -1f, 1f })
                {
                    foreach (float clearance in new[] { .75f, 3.75f })
                    {
                        float edge = Required(gate, "x") + side * (Required(gate, "widthMap") * .5f + clearance * Metre);
                        if (edge > source.upstream[0].x && edge < source.upstream[source.upstream.Length - 1].x) cuts.Add(edge);
                    }
                }
            Vector2[] upstream = source.upstream, downstream = source.downstream;
            source.upstream = cuts.Select(x => AtX(upstream, x)).ToArray();
            source.downstream = cuts.Select(x => AtX(downstream, x)).ToArray();
            return source;
        }
        private static float Required(JObject value, string name)
        {
            float result = value[name]?.Value<float>() ?? float.NaN;
            if (float.IsNaN(result) || float.IsInfinity(result))
                throw new InvalidOperationException("Invalid Stvor hydrology field " + name);
            return result;
        }
        private static Vector2[] Points(JToken token)
        {
            var rows = token as JArray;
            var points = new Vector2[rows?.Count ?? 0];
            for (int i = 0; i < points.Length; i++)
            {
                if (!(rows[i] is JObject row)) throw new InvalidOperationException("Invalid Stvor polygon");
                points[i] = new Vector2(Required(row, "x"), Required(row, "y"));
            }
            return points;
        }
        private static bool Intersects(RoaSectorSurface.Profile p, Source data)
        {
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            void Include(Vector2 point)
            {
                minX = Mathf.Min(minX, point.x); minY = Mathf.Min(minY, point.y);
                maxX = Mathf.Max(maxX, point.x); maxY = Mathf.Max(maxY, point.y);
            }
            foreach (var point in data.upstream) Include(point);
            foreach (var point in data.downstream) Include(point);
            foreach (var polygon in data.abutments) foreach (var point in polygon) Include(point);
            const float margin = 1f;
            return minX - margin < p.mapMinX + p.mapSpan && maxX + margin > p.mapMinX
                && minY - margin < p.mapMinY + p.mapSpan && maxY + margin > p.mapMinY;
        }

        private void Generate(RoaSectorSurface.Profile p, RoaGlobalMapRelief relief, Source d)
        {
            var shell = new Geometry(p);
            var deck = new Geometry(p);
            var steel = new Geometry(p);
            var wet = new Geometry(p);
            var warning = new Geometry(p);
            var mechanisms = new Geometry(p);
            float cap = d.crest + .03f * HeightMetre;
            // The terrain core is deliberately supported. Its entire exposed edge
            // is enclosed by concrete, including below the actual bank/water floor.
            for (int i = 1; i < d.upstream.Length; i++)
            {
                Vector2 ua = d.upstream[i - 1], ub = d.upstream[i];
                Vector2 da = d.downstream[i - 1], db = d.downstream[i];
                float uaBottom = Toe(p, relief, ua, d.sill), ubBottom = Toe(p, relief, ub, d.sill);
                float daBottom = Toe(p, relief, da, d.sill), dbBottom = Toe(p, relief, db, d.sill);
                Vector2 upstreamNormal = Outward(ua, ub, (da + db) * .5f);
                Vector2 downstreamNormal = Outward(da, db, (ua + ub) * .5f);
                // A small outward cover hides the soil core without changing its crest height.
                Vector2 uoA = ua + upstreamNormal * (.08f * Metre), uoB = ub + upstreamNormal * (.08f * Metre);
                Vector2 doA = da + downstreamNormal * (.08f * Metre), doB = db + downstreamNormal * (.08f * Metre);
                Vector2 footA = DownstreamFoot(d, i - 1), footB = DownstreamFoot(d, i);
                daBottom = Toe(p, relief, footA, d.sill); dbBottom = Toe(p, relief, footB, d.sill);
                shell.Quad(V(uoA, uaBottom), V(uoB, ubBottom), V(uoB, cap), V(uoA, cap), N(upstreamNormal));
                shell.Quad(V(footA, daBottom), V(footB, dbBottom), V(doB, cap), V(doA, cap), N(downstreamNormal));
                deck.Quad(V(uoA, cap), V(doA, cap), V(doB, cap), V(uoB, cap), Vector3.up);
                // Embedded concrete end caps close the whole body at its rock contacts.
                if (i == 1)
                    shell.Quad(V(uoA, uaBottom), V(footA, daBottom), V(doA, cap), V(uoA, cap),
                        new Vector3(ua.x - ub.x, 0, ua.y - ub.y));
                if (i == d.upstream.Length - 1)
                    shell.Quad(V(footB, dbBottom), V(uoB, ubBottom), V(uoB, cap), V(doB, cap),
                        new Vector3(ub.x - ua.x, 0, ub.y - ua.y));
                // Waterline staining is a finish on the concrete wall, not a floating shore decal.
                float waterline = d.upperWater;
                wet.Quad(V(uoA + upstreamNormal * (.01f * Metre), Mathf.Max(uaBottom, waterline - .7f * HeightMetre)),
                    V(uoB + upstreamNormal * (.01f * Metre), Mathf.Max(ubBottom, waterline - .7f * HeightMetre)),
                    V(uoB + upstreamNormal * (.01f * Metre), waterline + .15f * HeightMetre),
                    V(uoA + upstreamNormal * (.01f * Metre), waterline + .15f * HeightMetre), N(upstreamNormal));
                GuardRail(steel, p, ua, ub, cap, upstreamNormal);
                GuardRail(steel, p, da, db, cap, downstreamNormal);
                // Vertical construction joints follow the dam's own sections.
                if (i > 1)
                    Beam(wet, V(footA + downstreamNormal * (.012f * Metre), daBottom),
                        V(doA + downstreamNormal * (.012f * Metre), cap), .055f * Metre, .04f * Metre);
                // Formwork lifts are attached to the battered face, never flat decals in space.
                for (float h = cap - 2.5f * HeightMetre; h > Mathf.Max(daBottom, dbBottom); h -= 2.5f * HeightMetre)
                {
                    Vector2 a = Vector2.Lerp(footA, doA, Mathf.InverseLerp(daBottom, cap, h));
                    Vector2 b = Vector2.Lerp(footB, doB, Mathf.InverseLerp(dbBottom, cap, h));
                    wet.Quad(V(a + downstreamNormal * (.014f * Metre), h), V(b + downstreamNormal * (.014f * Metre), h),
                        V(b + downstreamNormal * (.014f * Metre), h + .025f * HeightMetre), V(a + downstreamNormal * (.014f * Metre), h + .025f * HeightMetre), N(downstreamNormal));
                }
            }
            Render("StvorDamConcreteBody", "dam-body", shell, Concrete("StvorDamConcrete", Color.white), true, true);
            Render("StvorDamCrestWalkSurface", "crest-passage", deck, Concrete("StvorCrestConcrete", new Color(.81f, .82f, .80f)), true, false);
            Render("StvorDamWaterlineAndJoints", "waterline-finish", wet, Concrete("StvorWetConcrete", new Color(.44f, .49f, .46f)), false, false);

            for (int i = 0; i < d.abutments.Length; i++)
            {
                var bank = new Geometry(p);
                PolygonPrism(bank, p, relief, d.abutments[i], cap, d.sill);
                Render("StvorAbutment_" + i, "abutment-" + i, bank, Concrete("StvorAbutmentConcrete_" + i, Color.white), true, true);
            }
            foreach (JObject gate in d.gates) Gate(p, relief, d, gate, new Geometry(p), steel, warning, mechanisms);
            ServiceEquipment(p, d, mechanisms, warning);
            CrestRealism(p, d);
            BankContacts(p, relief, d);
            Render("StvorCrestGuards", "crest-guards", steel, Metal("StvorGuardSteel", new Color(.20f, .25f, .24f)), true, false);
            Render("StvorGateDrivesAndServiceEquipment", "service-equipment", mechanisms, Metal("StvorMachinery", new Color(.22f, .27f, .29f)), false, false);
            Render("StvorServiceWarnings", "service-warnings", warning, Metal("StvorWarningOchre", new Color(.65f, .46f, .12f)), false, false);
        }

        // Retain the authored crest and portal planes. The base broadens only on
        // the downstream side, tapering into the existing abutments and gate bays.
        // A shared vertex normal prevents cracks between neighbouring monoliths.
        private static Vector2 DownstreamFoot(Source d, int index)
        {
            Vector2 point = d.downstream[index];
            Vector2 tangent = (d.downstream[Mathf.Min(index + 1, d.downstream.Length - 1)]
                - d.downstream[Mathf.Max(index - 1, 0)]).normalized;
            Vector2 normal = new Vector2(tangent.y, -tangent.x);
            if (normal.y > 0) normal = -normal;
            float endDistance = Mathf.Min(Vector2.Distance(point, d.downstream[0]),
                Vector2.Distance(point, d.downstream[d.downstream.Length - 1])) / Metre;
            float amount = Mathf.SmoothStep(0, 1, endDistance / 9f);
            foreach (var gate in d.gates)
            {
                float edge = (Mathf.Abs(point.x - Required(gate, "x")) - Required(gate, "widthMap") * .5f) / Metre - .75f;
                amount *= Mathf.SmoothStep(0, 1, edge / 3f);
            }
            // Existing dry approaches retain their whole soil/collider width.
            // A new concrete toe must never cut a hole through a passing track.
            float extension = 4.0f * amount;
            bool Clear(float metres)
            {
                for(int sample=0;sample<=4;sample++)
                {
                    Vector2 at=point+normal*((.08f+metres*sample/4f)*Metre);
                    var owner=ProfileAt(at);Vector3 local=Local(owner,V(at,d.crest));
                    foreach(var route in owner.roads??Array.Empty<RoaSectorSurface.Route>())
                    {
                        if(route.type=="pipeline"||route.halfWidth<=0)continue;
                        var line=route.points?.Length>1?route.points:new[]{route.a,route.b};
                        for(int k=1;k<line.Length;k++)
                        {
                            Vector2 a=new Vector2(line[k-1].x,line[k-1].z),b=new Vector2(line[k].x,line[k].z),delta=b-a;
                            float t=delta.sqrMagnitude>0?Mathf.Clamp01(Vector2.Dot(new Vector2(local.x,local.z)-a,delta)/delta.sqrMagnitude):0;
                            if(Vector2.Distance(new Vector2(local.x,local.z),a+delta*t)<=route.halfWidth+.8f)return false;
                        }
                    }
                }
                return true;
            }
            if(!Clear(extension))
            {
                float lo=0,hi=extension;
                if(!Clear(0))extension=0;
                else {for(int i=0;i<12;i++){float mid=(lo+hi)*.5f;if(Clear(mid))lo=mid;else hi=mid;}extension=lo;}
            }
            return point + normal * ((.08f + extension) * Metre);
        }

        private void Gate(RoaSectorSurface.Profile p, RoaGlobalMapRelief relief, Source d, JObject gate, Geometry concrete,
            Geometry steel, Geometry warning, Geometry mechanisms)
        {
            float x = Required(gate, "x"), width = Required(gate, "widthMap");
            string id = gate.Value<string>("id");
            if (string.IsNullOrWhiteSpace(id) || width <= 0) throw new InvalidOperationException("Invalid Stvor outlet");
            Vector2 face = AtX(d.downstream, x);
            Vector2 tangent = TangentAtX(d.downstream, x);
            Vector2 normal = new Vector2(tangent.y, -tangent.x).normalized;
            if (normal.y > 0) normal = -normal;
            float outletTop = d.upperWater + .65f * HeightMetre;
            float outletBottom = d.lowerWater + .35f * HeightMetre;
            float pier = .75f * Metre;
            // These are guarded outlets of enclosed water conduits, not public doors.
            // The opaque terrain core behind the gate is retained intentionally.
            Vector2 outlet = face + normal * (.14f * Metre);
            OrientedBox(concrete, outlet - tangent * (width * .5f + pier * .5f), tangent,
                pier, .85f * Metre, outletBottom, d.crest + .45f * HeightMetre);
            OrientedBox(concrete, outlet + tangent * (width * .5f + pier * .5f), tangent,
                pier, .85f * Metre, outletBottom, d.crest + .45f * HeightMetre);
            OrientedBox(concrete, outlet, tangent, width + pier * 2, 1.0f * Metre,
                outletTop, outletTop + .5f * HeightMetre);
            bool activeGate = d.activeGates.Contains(id);
            // Recessed dark gate plate and horizontal stiffeners, readable from the lower bank.
            // Only the authored central gate releases water; side gates are closed reserves.
            float plateBottom = activeGate ? outletBottom + .2f * HeightMetre : outletBottom - .35f * HeightMetre;
            if (!activeGate)
            {
                OrientedBox(steel, outlet + normal * (.5f * Metre), tangent, width, .20f * Metre,
                    plateBottom, outletTop);
                for (float h = outletBottom + 1.4f * HeightMetre; h < outletTop; h += 1.4f * HeightMetre)
                    OrientedBox(mechanisms, outlet + normal * (.63f * Metre), tangent,
                        width, .12f * Metre, h, h + .12f * HeightMetre);
            }
            foreach (float sign in new[] { -1f, 1f })
            {
                Vector2 guide = outlet + tangent * (sign * (width * .5f + .16f * Metre));
                OrientedBox(mechanisms, guide + normal * (.68f * Metre), tangent,
                    .18f * Metre, .20f * Metre, outletBottom, d.crest + .65f * HeightMetre);
                OrientedBox(warning, guide + normal * (.80f * Metre), tangent,
                    .20f * Metre, .06f * Metre, outletTop, outletTop + .6f * HeightMetre);
            }
            // Drive housings stand on the crest over their own gates, outside the public centre lane.
            Vector2 drive = face - normal * (1.2f * Metre);
            OrientedBox(mechanisms, drive, tangent, 1.7f * Metre, 1.1f * Metre,
                d.crest + .06f * HeightMetre, d.crest + 1.3f * HeightMetre);
            OrientedBox(warning, drive, tangent, 1.75f * Metre, 1.15f * Metre,
                d.crest + 1.30f * HeightMetre, d.crest + 1.38f * HeightMetre);

            // The shared source supplies actual released water above the working apron.
            // No independently moving or overlapping water plane is introduced here.
            if (!activeGate)
            {
                Render("StvorOutletConcrete_" + id, id, concrete, Concrete("StvorOutletConcreteMaterial_" + id, Color.white), true, true);
                return;
            }
            ActiveOutlet(p, relief, d, gate, face, concrete, steel, mechanisms, warning);
            Render("StvorOutletConcrete_" + id, id, concrete, Concrete("StvorOutletConcreteMaterial_" + id, Color.white), true, true);
        }

        /// <summary>Actual source/ground mouth, in the shared authored frame; no geometry or water is modified.</summary>
        public static OutletDefinition LocateActiveOutlet(TextAsset source, RoaGlobalMapRelief relief, string gateId)
        {
            Source d = Read(source.text);
            JObject gate = d.gates.Single(g => g.Value<string>("id") == gateId);
            if (!d.activeGates.Contains(gateId)) throw new InvalidOperationException("Requested a closed outlet");
            return LocateActiveOutlet(d, relief, gate);
        }

        private static OutletDefinition LocateActiveOutlet(Source d, RoaGlobalMapRelief relief, JObject gate)
        {
            float half = Required(gate, "widthMap") * .5f;
            Vector2 face = AtX(d.downstream, Required(gate, "x"));
            float totalLength=0;for(int k=1;k<d.tailrace.Length;k++)totalLength+=Vector2.Distance(new Vector2(d.tailrace[k-1].x,d.tailrace[k-1].z),new Vector2(d.tailrace[k].x,d.tailrace[k].z));
            float travelled = 0;
            for (int i = 1; i < d.tailrace.Length; i++)
            {
                Vector3 a = d.tailrace[i - 1], b = d.tailrace[i];
                Vector2 av = new Vector2(a.x, a.z), bv = new Vector2(b.x, b.z), direction = (bv - av).normalized;
                Vector2 across = new Vector2(-direction.y, direction.x);
                float length = Vector2.Distance(av, bv), step = .4f * Metre;
                for (float at = 0; at < length; at += step)
                {
                    Vector3 sample = Vector3.Lerp(a, b, at / length);
                    Vector2 point = new Vector2(sample.x, sample.z);
                    if (Vector2.Dot(point - face, direction) <= .85f * Metre) continue;
                    bool wet = true; float centreGround = float.NaN; string zone = null;
                    foreach (float offset in Enumerable.Range(0,9).Select(k=>Mathf.Lerp(-half,half,k/8f)))
                    {
                        Vector2 check = point + across * offset;
                        RoaSectorSurface.Profile owner = ProfileAt(check);
                        Vector3 local = Local(owner, V(check, sample.y));
                        var water = RoaSectorSurface.WaterAt(owner, local.x, local.z);
                        float ground = RoaSectorSurface.Height(owner, relief, local.x, local.z) / owner.gain + owner.datum;
                        float sourceHeight = water.Height / owner.gain + owner.datum;
                        wet &= water.Inside && RoaSectorSurface.IsWaterAt(owner, local.x, local.z)
                            && sourceHeight - ground >= .35f * HeightMetre;
                        if (offset == 0) wet &= Mathf.Abs(sourceHeight - sample.y) < .01f * HeightMetre;
                        if (offset == 0) { centreGround = ground; zone = owner.zoneId; sample.y = sourceHeight; }
                    }
                    if (!wet) continue;
                    // Verify the complete future floor, not merely three mouth
                    // samples. Protected crest/road soil must remain upstream of
                    // the visible portal, under the enclosed pressure conduit.
                    if(travelled+at+ApronLengthMetres*Metre>totalLength)continue;
                    bool channelClear=true;
                    for(float metre=0;metre<=ApronLengthMetres&&channelClear;metre+=1)
                    {
                        float station=travelled+at+metre*Metre;
                        Vector3 centre=AlongTailrace(d,station);
                        Vector3 before=AlongTailrace(d,Mathf.Max(0,station-.1f*Metre)),after=AlongTailrace(d,Mathf.Min(totalLength,station+.1f*Metre));
                        Vector2 flow=new Vector2(after.x-before.x,after.z-before.z).normalized;
                        Vector2 side=new Vector2(-flow.y,flow.x),centreMap=new Vector2(centre.x,centre.z);
                        float minimum=MinimumSourceWaterHeight(centreMap,side,half);
                        foreach(float offset in Enumerable.Range(0,13).Select(k=>Mathf.Lerp(-half,half,k/12f)))
                        {
                            Vector2 q=centreMap+side*offset;var owner=ProfileAt(q);Vector3 local=Local(owner,V(q,centre.y));
                            float soil=RoaSectorSurface.Height(owner,relief,local.x,local.z)/owner.gain+owner.datum;
                            if(soil+.08f*HeightMetre>minimum-.15f*HeightMetre){channelClear=false;break;}
                        }
                    }
                    if(!channelClear)continue;
                    Vector3 apronEnd = AlongTailrace(d, travelled + at + ApronLengthMetres * Metre);
                    return new OutletDefinition { gateId = gate.Value<string>("id"), mouthZoneId = zone, mouthAuthored = sample,
                        apronEndAuthored = apronEnd, direction = direction,
                        minimumWaterWorld = MinimumSourceWaterHeight(point, across, half),
                        apronEndMinimumWaterWorld = MinimumSourceWaterHeight(new Vector2(apronEnd.x, apronEnd.z), across, half),
                        distanceMetres = Vector2.Distance(face, point) / Metre, nativeGroundWorld = centreGround };
                }
                travelled += length;
            }
            throw new InvalidOperationException("No exposed common-water outlet found below the supported Stvor dam");
        }

        private static RoaSectorSurface.Profile ProfileAt(Vector2 point)
        {
            foreach (var p in RoaSectorSurface.ProfileHeaders)
                if (point.x >= p.mapMinX && point.x < p.mapMinX + p.mapSpan && point.y >= p.mapMinY && point.y < p.mapMinY + p.mapSpan)
                    return RoaSectorSurface.Find(p.locationId);
            throw new InvalidOperationException("Tailrace point outside authored sectors " + point);
        }

        /// <summary>Submerged concrete follows the lowest actual source triangle across the full outlet width.</summary>
        public static float MinimumSourceWaterHeight(Vector2 point, Vector2 across, float halfWidthMap)
        {
            float minimum = float.PositiveInfinity;
            int samples = Mathf.Max(2, Mathf.CeilToInt(halfWidthMap * 2 / (.4f * Metre)));
            for (int i = 0; i <= samples; i++)
            {
                Vector2 at = point + across * Mathf.Lerp(-halfWidthMap, halfWidthMap, i / (float)samples);
                var profile = ProfileAt(at);
                Vector3 local = Local(profile, V(at, 0));
                var water = RoaSectorSurface.WaterAt(profile, local.x, local.z);
                if (!water.Inside) throw new InvalidOperationException("Stvor concrete outlet extends outside the shared source water at " + at);
                minimum = Mathf.Min(minimum, water.Height / profile.gain + profile.datum);
            }
            return minimum;
        }

        private static float MaximumSourceWaterHeight(Vector2 point, Vector2 across, float halfWidthMap)
        {
            float maximum=float.NegativeInfinity;
            int samples=Mathf.Max(2,Mathf.CeilToInt(halfWidthMap*2/(.4f*Metre)));
            for(int i=0;i<=samples;i++)
            {
                Vector2 at=point+across*Mathf.Lerp(-halfWidthMap,halfWidthMap,i/(float)samples);
                var owner=ProfileAt(at);Vector3 local=Local(owner,V(at,0));var water=RoaSectorSurface.WaterAt(owner,local.x,local.z);
                if(!water.Inside)throw new InvalidOperationException("Stvor training wall leaves the shared source water");
                maximum=Mathf.Max(maximum,water.Height/owner.gain+owner.datum);
            }
            return maximum;
        }

        private static Vector3 AlongTailrace(Source d, float distance)
        {
            for (int i = 1; i < d.tailrace.Length; i++)
            {
                Vector3 a = d.tailrace[i - 1], b = d.tailrace[i];
                float length = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                if (distance <= length) return Vector3.Lerp(a, b, distance / length);
                distance -= length;
            }
            throw new InvalidOperationException("Stvor apron would extend beyond the source tailrace");
        }

        private void ActiveOutlet(RoaSectorSurface.Profile p, RoaGlobalMapRelief relief, Source d, JObject gate,
            Vector2 face, Geometry concrete, Geometry steel, Geometry mechanisms, Geometry warning)
        {
            OutletDefinition layout = LocateActiveOutlet(d, relief, gate);
            _outlets.Add(layout);
            float width = Required(gate, "widthMap"), half = width * .5f;
            Vector3 mouth = layout.mouthAuthored;
            Vector2 mouthPoint = new Vector2(mouth.x, mouth.z), direction = layout.direction;
            Vector2 across = new Vector2(-direction.y, direction.x);
            // This is an enclosed pressure conduit under the existing dry support halo.
            // Its floor is submerged; only the final portal and low apron emerge into the common river.
            var route = new List<Vector3> { V(face, d.lowerWater) };
            foreach (Vector3 point in d.tailrace)
            {
                if (point.z >= face.y || point.z <= mouth.z) continue;
                route.Add(point);
            }
            route.Add(mouth);
            for (int i = 1; i < route.Count; i++)
            {
                Vector3 a = route[i - 1], b = route[i];
                Vector2 start = new Vector2(a.x, a.z), end = new Vector2(b.x, b.z);
                Vector2 side = new Vector2(-(end - start).normalized.y, (end - start).normalized.x);
                float lowA = MinimumSourceWaterHeight(start, side, half), lowB = MinimumSourceWaterHeight(end, side, half);
                SlopedBox(concrete, start, end, side, width + .8f * Metre,
                    lowA - .65f * HeightMetre, lowB - .65f * HeightMetre, lowA - .30f * HeightMetre, lowB - .30f * HeightMetre);
                SlopedBox(concrete, start, end, side, width + .8f * Metre,
                    a.y + 1.4f * HeightMetre, b.y + 1.4f * HeightMetre, a.y + 1.75f * HeightMetre, b.y + 1.75f * HeightMetre);
                foreach (float sign in new[] { -1f, 1f })
                    SlopedBox(concrete, start + side * sign * (half + .2f * Metre), end + side * sign * (half + .2f * Metre), side, .4f * Metre,
                        lowA - .65f * HeightMetre, lowB - .65f * HeightMetre, a.y + 1.75f * HeightMetre, b.y + 1.75f * HeightMetre);
            }
            // The real active gate is lifted above the window; there is no plate across the flowing water.
            OrientedBox(steel, mouthPoint, across, width, .20f * Metre,
                mouth.y + 1.45f * HeightMetre, mouth.y + 2.6f * HeightMetre);
            foreach (float sign in new[] { -1f, 1f })
            {
                Vector2 pier = mouthPoint + across * sign * (half + .3f * Metre);
                OrientedBox(concrete, pier, across, .6f * Metre, .8f * Metre,
                    layout.minimumWaterWorld - .65f * HeightMetre, mouth.y + 2.8f * HeightMetre);
                OrientedBox(mechanisms, pier, across, .16f * Metre, .25f * Metre,
                    mouth.y + 1.4f * HeightMetre, mouth.y + 2.9f * HeightMetre);
                OrientedBox(warning, pier + direction * (.43f * Metre), across, .3f * Metre, .06f * Metre,
                    mouth.y + .8f * HeightMetre, mouth.y + 1.4f * HeightMetre);
            }
            OrientedBox(concrete, mouthPoint, across, width + 1.2f * Metre, .8f * Metre,
                mouth.y + 2.65f * HeightMetre, mouth.y + 3f * HeightMetre);
            var apron = new List<Vector3> { mouth };
            foreach (Vector3 point in d.tailrace)
                if (point.z < mouth.z && point.z > layout.apronEndAuthored.z) apron.Add(point);
            apron.Add(layout.apronEndAuthored);
            var sampledApron=new List<Vector3>{apron[0]};
            for(int k=1;k<apron.Count;k++)
            {
                int steps=Mathf.CeilToInt(Vector2.Distance(new Vector2(apron[k-1].x,apron[k-1].z),new Vector2(apron[k].x,apron[k].z))/Metre);
                for(int j=1;j<=steps;j++)sampledApron.Add(Vector3.Lerp(apron[k-1],apron[k],j/(float)steps));
            }
            apron=sampledApron;
            float ApronFloor(Vector2 at,Vector2 side,float waterLevel)
            {
                float floor=waterLevel-.50f*HeightMetre;
                int count=Mathf.CeilToInt(width/(.4f*Metre));
                for(int k=0;k<=count;k++)
                {
                    Vector2 q=at+side*Mathf.Lerp(-half,half,k/(float)count);
                    var owner=ProfileAt(q);Vector3 local=Local(owner,V(q,0));
                    float soil=RoaSectorSurface.Height(owner,relief,local.x,local.z)/owner.gain+owner.datum;
                    floor=Mathf.Max(floor,soil+.08f*HeightMetre);
                }
                if(floor>waterLevel-.15f*HeightMetre)throw new InvalidOperationException("Stvor apron would obstruct the actual channel at "+at);
                return floor;
            }
            Vector2 ApronSide(int index)
            {
                Vector3 prev=apron[Mathf.Max(0,index-1)],at=apron[index],next=apron[Mathf.Min(apron.Count-1,index+1)];
                Vector2 a=new Vector2(at.x-prev.x,at.z-prev.z).normalized,b=new Vector2(next.x-at.x,next.z-at.z).normalized;
                if(a.sqrMagnitude==0)a=b;if(b.sqrMagnitude==0)b=a;
                Vector2 first=new Vector2(-a.y,a.x),second=new Vector2(-b.y,b.x),miter=(first+second).normalized;
                return miter/Mathf.Max(.5f,Vector2.Dot(miter,first));
            }
            float FoundationBottom(Vector2 at,Vector2 side,float widthHalf)
            {
                float bottom=float.PositiveInfinity;
                for(int k=0;k<=24;k++)
                {
                    Vector2 q=at+side*Mathf.Lerp(-widthHalf,widthHalf,k/24f);var owner=ProfileAt(q);Vector3 local=Local(owner,V(q,0));
                    bottom=Mathf.Min(bottom,RoaSectorSurface.Height(owner,relief,local.x,local.z)/owner.gain+owner.datum);
                }
                return bottom-.25f*HeightMetre;
            }
            for (int i = 1; i < apron.Count; i++)
            {
                Vector3 a = apron[i - 1], b = apron[i];
                Vector2 start = new Vector2(a.x, a.z), end = new Vector2(b.x, b.z);
                Vector2 side = new Vector2(-(end - start).normalized.y, (end - start).normalized.x);
                Vector2 sideA=ApronSide(i-1),sideB=ApronSide(i);
                float lowA = MinimumSourceWaterHeight(start, sideA, half), lowB = MinimumSourceWaterHeight(end, sideB, half);
                float floorA=ApronFloor(start,sideA,lowA),floorB=ApronFloor(end,sideB,lowB);
                float wallA=MaximumSourceWaterHeight(start,sideA,half)+.65f*HeightMetre;
                float wallB=MaximumSourceWaterHeight(end,sideB,half)+.65f*HeightMetre;
                float bottomA=Mathf.Min(floorA-.4f*HeightMetre,FoundationBottom(start,sideA,half+.5f*Metre));
                float bottomB=Mathf.Min(floorB-.4f*HeightMetre,FoundationBottom(end,sideB,half+.5f*Metre));
                // The shared miter cross-section closes even sub-millimetre
                // Float32 gaps between successive floor and wall pieces.
                SlopedBox(concrete, start, end, sideA, sideB, width,bottomA,bottomB,floorA,floorB);
                foreach (float sign in new[] { -1f, 1f })
                    SlopedBox(concrete, start + sideA * sign * (half + .25f * Metre), end + sideB * sign * (half + .25f * Metre), sideA,sideB,.5f * Metre,
                        bottomA,bottomB,wallA,wallB);
                // Submerged baffle blocks break up the outlet jet. Each bears on
                // the basin floor and stays below the lowest actual water plane.
                Vector2 mid = (start + end) * .5f;
                float level = MinimumSourceWaterHeight(mid, side, half);
                if(i==5||i==10)
                    foreach (float offset in new[] { -.3f, 0f, .3f })
                        OrientedBox(concrete, mid + side * (width * offset), side, .8f * Metre, 1.0f * Metre,
                            level - .65f * HeightMetre, level - .18f * HeightMetre);
            }
            Vector2 basinEnd = new Vector2(layout.apronEndAuthored.x, layout.apronEndAuthored.z);
            Vector2 basinAlong = (basinEnd - new Vector2(apron[apron.Count-2].x,apron[apron.Count-2].z)).normalized;
            Vector2 basinAcross = new Vector2(-basinAlong.y, basinAlong.x);
            float endLevel = MinimumSourceWaterHeight(basinEnd, basinAcross, half);
            OrientedBox(concrete, basinEnd - basinAlong * (.35f * Metre), basinAcross, width, .7f * Metre,
                endLevel - .50f * HeightMetre, endLevel - .22f * HeightMetre);
        }

        private static void ServiceEquipment(RoaSectorSurface.Profile p, Source d, Geometry machines, Geometry warning)
        {
            if (d.abutments.Length == 0) return;
            // All small technical equipment belongs to the supported rock-contact platforms.
            // Existing city fuel yards, NPC facilities and repair stores stay in their authored city.
            for (int i = 0; i < d.abutments.Length; i++)
            {
                Vector2 centre = Vector2.zero;
                foreach (Vector2 point in d.abutments[i]) centre += point;
                centre /= d.abutments[i].Length;
                Vector2 along = Vector2.right;
                float floor = d.crest + .05f * HeightMetre;
                if (i == 0)
                {
                    // Water dispatch: paired valve control/measurement cabinets with service access.
                    foreach (float offset in new[] { -1.1f, 1.1f })
                    {
                        Vector2 at = centre + new Vector2(offset * Metre, .7f * Metre);
                        OrientedBox(machines, at, along, .8f * Metre, .55f * Metre, floor, floor + 1.55f * HeightMetre);
                        OrientedBox(warning, at + Vector2.down * (.30f * Metre), along,
                            .65f * Metre, .04f * Metre, floor + .85f * HeightMetre, floor + 1.15f * HeightMetre);
                    }
                    // A supported closed cabinet rack, not a scattering of generic barrels.
                    OrientedBox(machines, centre + Vector2.up * (3f * Metre), along,
                        3f * Metre, .75f * Metre, floor, floor + .8f * HeightMetre);
                }
                else
                {
                    // Repair stock: three spare gate-drive beams aligned on two sleepers.
                    foreach (float z in new[] { -1f, 1f })
                        OrientedBox(machines, centre + Vector2.up * (z * Metre), along,
                            2.8f * Metre, .3f * Metre, floor, floor + .22f * HeightMetre);
                    for (int j = 0; j < 3; j++)
                        OrientedBox(machines, centre + Vector2.right * ((j - 1) * .7f * Metre), along,
                            .28f * Metre, 3.2f * Metre, floor + .22f * HeightMetre, floor + .48f * HeightMetre);
                }
            }
        }

        private static Vector2 AtX(Vector2[] line, float x)
        {
            for (int i = 1; i < line.Length; i++)
                if (x >= Mathf.Min(line[i - 1].x, line[i].x) && x <= Mathf.Max(line[i - 1].x, line[i].x))
                    return Vector2.Lerp(line[i - 1], line[i], Mathf.InverseLerp(line[i - 1].x, line[i].x, x));
            throw new InvalidOperationException("Stvor gate lies outside its authored dam face");
        }
        private static float TailraceHeight(Source source, float mapY)
        {
            if (mapY >= source.tailrace[0].z) return source.tailrace[0].y;
            for (int i = 1; i < source.tailrace.Length; i++)
                if (mapY >= source.tailrace[i].z)
                    return Mathf.Lerp(source.tailrace[i - 1].y, source.tailrace[i].y,
                        Mathf.InverseLerp(source.tailrace[i - 1].z, source.tailrace[i].z, mapY));
            return source.tailrace[source.tailrace.Length - 1].y;
        }
        private static Vector2 TangentAtX(Vector2[] line, float x)
        {
            for (int i = 1; i < line.Length; i++)
                if (x >= Mathf.Min(line[i - 1].x, line[i].x) && x <= Mathf.Max(line[i - 1].x, line[i].x))
                    return (line[i] - line[i - 1]).normalized;
            throw new InvalidOperationException("Stvor gate has no face tangent");
        }
        private static Vector2 Outward(Vector2 a, Vector2 b, Vector2 inside)
        {
            Vector2 edge = b - a, normal = new Vector2(-edge.y, edge.x).normalized;
            return Vector2.Dot(normal, inside - (a + b) * .5f) > 0 ? -normal : normal;
        }
        private static Vector3 V(Vector2 point, float height) => new Vector3(point.x, height, point.y);
        private static Vector3 N(Vector2 normal) => new Vector3(normal.x, 0, normal.y);
        private static float Toe(RoaSectorSurface.Profile p, RoaGlobalMapRelief relief, Vector2 map, float sill)
        {
            Vector3 local = Local(p, V(map, sill));
            float floor = RoaSectorSurface.Height(p, relief, local.x, local.z, false, false, false, true) / p.gain + p.datum;
            return Mathf.Min(sill - .5f * HeightMetre, floor - .5f * HeightMetre);
        }
        public static Vector3 Local(RoaSectorSurface.Profile p, Vector3 authored)
            => new Vector3(((authored.x - p.mapMinX) / p.mapSpan - .5f) * p.width,
                (authored.y - p.datum) * p.gain, (.5f - (authored.z - p.mapMinY) / p.mapSpan) * p.depth);

        // Keep the existing rail solid except where an actual traversable route
        // crosses it. GeometryRevision remains the exact concrete-cap contract.
        private static IEnumerable<RoaSectorSurface.Route> CrestAccessRoutes(RoaSectorSurface.Profile p)
            => (p.roads ?? Array.Empty<RoaSectorSurface.Route>()).Where(r=>r!=null&&!r.blocked&&(r.type=="road"||r.type=="track"))
                .Concat((p.bridges ?? Array.Empty<RoaSectorSurface.Route>()).Where(r=>r!=null&&!r.blocked));
        private static string CrestAccessFingerprint(RoaSectorSurface.Profile p)
            => Fingerprint(Newtonsoft.Json.JsonConvert.SerializeObject(new { revision=1,p.width,p.depth,p.mapSpan,p.mapMinX,p.mapMinY,
                routes=CrestAccessRoutes(p).Select(r=>new {r.id,r.type,r.halfWidth,points=(r.points!=null&&r.points.Length>1?r.points:new[]{r.a,r.b}).Select(v=>new {v.x,v.z,v.h}).ToArray()}).ToArray() }));
        private static void GuardRail(Geometry target, RoaSectorSurface.Profile p, Vector2 a, Vector2 b, float floor, Vector2 outward)
        {
            Vector2 edgeA=a-outward*(.5f*Metre),edgeB=b-outward*(.5f*Metre);
            Vector3 ma=Local(p,V(edgeA,floor)),mb=Local(p,V(edgeB,floor));
            Vector2 origin=new Vector2(ma.x,ma.z),delta=new Vector2(mb.x-ma.x,mb.z-ma.z);
            var openings=new List<Vector2>();
            foreach(var route in CrestAccessRoutes(p))
            {
                if(!(route.halfWidth>0))throw new InvalidOperationException("Invalid Stvor route clearance "+route.id);
                var points=route.points!=null&&route.points.Length>1?route.points:new[]{route.a,route.b};
                for(int i=1;i<points.Length;i++)
                {
                    Vector2 from=new Vector2(points[i-1].x,points[i-1].z),to=new Vector2(points[i].x,points[i].z);
                    // The whole authored road/deck width includes the authoritative
                    // capsule/vehicle lanes; add only the existing rail half-thickness.
                    RouteOpening(openings,origin,delta,from,to,route.halfWidth+.06f);
                }
            }
            openings.Sort((x,y)=>x.x.CompareTo(y.x));
            var merged=new List<Vector2>();foreach(var interval in openings)
            {if(merged.Count==0||interval.x>merged[merged.Count-1].y)merged.Add(interval);else{var last=merged[merged.Count-1];last.y=Mathf.Max(last.y,interval.y);merged[merged.Count-1]=last;}}
            float cursor=0;foreach(var interval in merged){if(interval.x>cursor)Rails(cursor,interval.x);cursor=Mathf.Max(cursor,interval.y);}if(cursor<1)Rails(cursor,1);
            float length=Vector2.Distance(a,b)/Metre;int count=Mathf.Max(1,Mathf.CeilToInt(length/4f));
            for(int j=0;j<count;j++){float t=j/(float)count;if(merged.Any(v=>t>=v.x&&t<=v.y))continue;Vector2 point=Vector2.Lerp(edgeA,edgeB,t);OrientedBox(target,point,(b-a).normalized,.12f*Metre,.12f*Metre,floor,floor+1.12f*HeightMetre);}
            void Rails(float lo,float hi)
            {
                Vector2 x=Vector2.Lerp(edgeA,edgeB,lo),y=Vector2.Lerp(edgeA,edgeB,hi);
                Beam(target,V(x,floor+1.05f*HeightMetre),V(y,floor+1.05f*HeightMetre),.12f*Metre,.10f*Metre);
                Beam(target,V(x,floor+.52f*HeightMetre),V(y,floor+.52f*HeightMetre),.08f*Metre,.07f*Metre);
            }
        }
        // Exact line/capsule intersection, split at the segment projection ends.
        private static void RouteOpening(List<Vector2> output,Vector2 origin,Vector2 delta,Vector2 a,Vector2 b,float radius)
        {
            Vector2 along=b-a;float length2=along.sqrMagnitude;var cuts=new List<float>{0,1};
            float u0=length2>0?Vector2.Dot(origin-a,along)/length2:0,du=length2>0?Vector2.Dot(delta,along)/length2:0;
            if(du!=0)foreach(float u in new[]{0f,1f}){float t=(u-u0)/du;if(t>0&&t<1)cuts.Add(t);}cuts.Sort();
            for(int i=1;i<cuts.Count;i++)
            {
                float lo=cuts[i-1],hi=cuts[i],u=u0+du*(lo+hi)*.5f;Vector2 q,d;
                if(length2==0||u<=0){q=origin-a;d=delta;}
                else if(u>=1){q=origin-b;d=delta;}
                else{q=origin-a-along*u0;d=delta-along*du;}
                float aa=d.sqrMagnitude,bb=2*Vector2.Dot(q,d),cc=q.sqrMagnitude-radius*radius;
                if(aa==0){if(cc<=0)output.Add(new Vector2(lo,hi));continue;}
                float disc=bb*bb-4*aa*cc;if(disc<0)continue;float root=Mathf.Sqrt(Mathf.Max(0,disc));
                lo=Mathf.Max(lo,(-bb-root)/(2*aa));hi=Mathf.Min(hi,(-bb+root)/(2*aa));if(hi>lo)output.Add(new Vector2(lo,hi));
            }
        }
        private static void PolygonPrism(Geometry target, RoaSectorSurface.Profile p, RoaGlobalMapRelief relief,
            Vector2[] points, float top, float sill)
        {
            if (points.Length < 3) throw new InvalidOperationException("Stvor abutment is not a polygon");
            Vector2 centre = Vector2.zero;
            foreach (Vector2 point in points) centre += point;
            centre /= points.Length;
            for (int i = 0; i < points.Length; i++)
            {
                Vector2 a = points[i], b = points[(i + 1) % points.Length];
                float ba = Toe(p, relief, a, sill), bb = Toe(p, relief, b, sill);
                target.Quad(V(a, ba), V(b, bb), V(b, top), V(a, top), N(Outward(a, b, centre)));
                target.Triangle(V(centre, top), V(a, top), V(b, top), Vector3.up);
            }
        }
        private static void OrientedBox(Geometry target, Vector2 centre, Vector2 along, float width,
            float depth, float bottom, float top)
        {
            Vector2 side = new Vector2(-along.y, along.x);
            Vector2 a = centre - along * width * .5f - side * depth * .5f;
            Vector2 b = centre + along * width * .5f - side * depth * .5f;
            Vector2 c = centre + along * width * .5f + side * depth * .5f;
            Vector2 e = centre - along * width * .5f + side * depth * .5f;
            target.Quad(V(a, top), V(b, top), V(c, top), V(e, top), Vector3.up);
            target.Quad(V(e, bottom), V(c, bottom), V(b, bottom), V(a, bottom), Vector3.down);
            target.Quad(V(a, bottom), V(b, bottom), V(b, top), V(a, top), N(-side));
            target.Quad(V(b, bottom), V(c, bottom), V(c, top), V(b, top), N(along));
            target.Quad(V(c, bottom), V(e, bottom), V(e, top), V(c, top), N(side));
            target.Quad(V(e, bottom), V(a, bottom), V(a, top), V(e, top), N(-along));
        }
        private static void SlopedBox(Geometry target, Vector2 a, Vector2 b, Vector2 across, float width,
            float bottomA, float bottomB, float topA, float topB)
            => SlopedBox(target,a,b,across,across,width,bottomA,bottomB,topA,topB);
        private static void SlopedBox(Geometry target, Vector2 a, Vector2 b, Vector2 acrossA,Vector2 acrossB,float width,
            float bottomA,float bottomB,float topA,float topB)
        {
            Vector2 la = a - acrossA * width * .5f, ra = a + acrossA * width * .5f;
            Vector2 lb = b - acrossB * width * .5f, rb = b + acrossB * width * .5f;
            Vector2 across=(acrossA+acrossB).normalized;
            Vector2 along = (b - a).normalized;
            target.Quad(V(la, topA), V(ra, topA), V(rb, topB), V(lb, topB), Vector3.up);
            target.Quad(V(lb, bottomB), V(rb, bottomB), V(ra, bottomA), V(la, bottomA), Vector3.down);
            target.Quad(V(la, bottomA), V(lb, bottomB), V(lb, topB), V(la, topA), N(-across));
            target.Quad(V(rb, bottomB), V(ra, bottomA), V(ra, topA), V(rb, topB), N(across));
            target.Quad(V(ra, bottomA), V(la, bottomA), V(la, topA), V(ra, topA), N(-along));
            target.Quad(V(lb, bottomB), V(rb, bottomB), V(rb, topB), V(lb, topB), N(along));
        }
        private static void Beam(Geometry target, Vector3 a, Vector3 b, float halfWidth, float halfDepth)
        {
            Vector3 direction = (b - a).normalized;
            // Beam cross section is specified in the authored metric frame before conversion.
            Vector3 side = new Vector3(-direction.z, 0, direction.x);
            if (side.sqrMagnitude < 1e-8f) side = Vector3.right;
            side.Normalize();
            Vector3 other = Vector3.Cross(direction, side).normalized;
            Vector3 s = side * halfWidth * .5f;
            Vector3 t = other * halfDepth * .5f;
            // Correct a horizontal beam's vertical thickness to the common height scale.
            s.y *= HeightMetre / Metre; t.y *= HeightMetre / Metre;
            var aa = new[] { a - s - t, a + s - t, a + s + t, a - s + t };
            var bb = new[] { b - s - t, b + s - t, b + s + t, b - s + t };
            for (int i = 0; i < 4; i++)
                target.Quad(aa[i], bb[i], bb[(i + 1) % 4], aa[(i + 1) % 4], (aa[i] + aa[(i + 1) % 4]) * .5f - a);
            target.Quad(aa[3], aa[2], aa[1], aa[0], -direction);
            target.Quad(bb[0], bb[1], bb[2], bb[3], direction);
        }

        private Material Concrete(string name, Color tint)
        {
            // Dedicated dam finish: the bank revetment atlas has large aggregate
            // and markings which look like road paving when wrapped over a dam.
            var albedo = Resources.Load<Texture2D>(RoaGroundTextures.ResourceFolder + "dirty_concrete_albedo");
            var normal = Resources.Load<Texture2D>(RoaGroundTextures.ResourceFolder + "dirty_concrete_normal");
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null || albedo == null || normal == null)
                throw new InvalidOperationException("Missing authored Stvor concrete textures");
            var result = new Material(shader) { name = name };
            result.SetTexture("_BaseMap", albedo);
            result.SetTexture("_BumpMap", normal);
            // Geometry UVs are authored metres, continuous across sector seams.
            result.SetTextureScale("_BaseMap", Vector2.one / 3f);
            result.SetColor("_BaseColor", tint);
            result.SetFloat("_BumpScale", .55f);
            result.SetFloat("_Metallic", 0f);
            result.SetFloat("_Smoothness", .14f);
            result.EnableKeyword("_NORMALMAP");
            _materials.Add(result); return result;
        }
        private Material Metal(string name, Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) throw new InvalidOperationException("Missing URP/Lit for Stvor equipment");
            var result = new Material(shader) { name = name };
            result.SetColor("_BaseColor", color); result.SetFloat("_Metallic", .45f); result.SetFloat("_Smoothness", .26f);
            _materials.Add(result); return result;
        }
        private void Render(string name, string stablePartId, Geometry geometry, Material material,
            bool physical, bool blocksVision)
        {
            if (geometry.indices.Count == 0) return;
            var mesh = new Mesh { name = name + "_" + _zoneId, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(geometry.vertices); mesh.SetUVs(0, geometry.uv); mesh.SetTriangles(geometry.indices, 0);
            mesh.RecalculateNormals(); mesh.RecalculateTangents(); mesh.RecalculateBounds(); _meshes.Add(mesh);
            var part = new GameObject(name); part.transform.SetParent(transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            part.AddComponent<MeshRenderer>().sharedMaterial = material;
            if (physical) part.AddComponent<MeshCollider>().sharedMesh = mesh;
            // These are prepared terrain/infrastructure surfaces, just like freight
            // decks and tunnel lining. They must not enter ExportObject's object
            // collisionParts path: that path projects a MeshCollider's overall XZ
            // bounds through the legacy 0.2..1.75 body band and would turn a walkable
            // crest/abutment into one solid server rectangle, or reject its flag.
            // The server's shared foundations and hydrology retain authority over
            // the crest and blocked wet faces. Unity uses the exact triangle collider.
            // World appearance is selected by this parent component, not an object marker.
            _parts.Add(new PartDefinition(name, _authoredStructureId + "_" + stablePartId + "_" + _zoneId, physical));
        }
        private void OnDestroy()
        {
            // Saved assets are owned by the editor baker; only runtime allocations are disposed here.
            if (!Application.isPlaying) return;
            foreach (Mesh mesh in _meshes)
            {
                if (mesh == null) continue;
#if UNITY_EDITOR
                if (UnityEditor.EditorUtility.IsPersistent(mesh)) continue;
#endif
                Destroy(mesh);
            }
            foreach (Material material in _materials)
            {
                if (material == null) continue;
#if UNITY_EDITOR
                if (UnityEditor.EditorUtility.IsPersistent(material)) continue;
#endif
                Destroy(material);
            }
        }

        private sealed class Geometry
        {
            public readonly List<Vector3> vertices = new List<Vector3>();
            public readonly List<Vector2> uv = new List<Vector2>();
            public readonly List<int> indices = new List<int>();
            private readonly RoaSectorSurface.Profile _profile;
            public Geometry(RoaSectorSurface.Profile profile) { _profile = profile; }
            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward)
            { Triangle(a, b, c, outward); Triangle(a, c, d, outward); }
            public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
            {
                // Clip in authored map coordinates: neighbours generate disjoint interiors
                // and identical boundary positions without duplicate complete structures.
                var polygon = new List<Vector3> { a, b, c };
                polygon = Clip(polygon, 0, _profile.mapMinX, false);
                polygon = Clip(polygon, 0, _profile.mapMinX + _profile.mapSpan, true);
                polygon = Clip(polygon, 2, _profile.mapMinY, false);
                polygon = Clip(polygon, 2, _profile.mapMinY + _profile.mapSpan, true);
                if (polygon.Count < 3) return;
                Vector3 normal = new Vector3(outward.x * _profile.mapSpan / _profile.width,
                    outward.y / _profile.gain, -outward.z * _profile.mapSpan / _profile.depth).normalized;
                for (int i = 1; i < polygon.Count - 1; i++)
                {
                    Vector3 x = Local(_profile, polygon[0]), y = Local(_profile, polygon[i]), z = Local(_profile, polygon[i + 1]);
                    Vector3 face = Vector3.Cross(y - x, z - x);
                    if (face.sqrMagnitude < 1e-10f) continue;
                    if (Vector3.Dot(face, normal) < 0) { var swap = y; y = z; z = swap; }
                    Vector3 actual = Vector3.Cross(y - x, z - x).normalized;
                    foreach (Vector3 v in new[] { x, y, z })
                    {
                        indices.Add(vertices.Count); vertices.Add(v);
                        // Shared authored metre UVs remain continuous at sector boundaries.
                        float mapX = (v.x / _profile.width + .5f) * _profile.mapSpan + _profile.mapMinX;
                        float mapY = (.5f - v.z / _profile.depth) * _profile.mapSpan + _profile.mapMinY;
                        float height = v.y / _profile.gain + _profile.datum;
                        var metric = new Vector3(mapX / Metre, height / HeightMetre, -mapY / Metre);
                        uv.Add(Mathf.Abs(actual.y) > .65f ? new Vector2(metric.x, metric.z)
                            : Mathf.Abs(actual.z) >= Mathf.Abs(actual.x) ? new Vector2(metric.x, metric.y) : new Vector2(metric.z, metric.y));
                    }
                }
            }
            private static List<Vector3> Clip(List<Vector3> input, int axis, float value, bool less)
            {
                var result = new List<Vector3>();
                for (int i = 0; i < input.Count; i++)
                {
                    Vector3 a = input[i], b = input[(i + 1) % input.Count];
                    bool inA = less ? a[axis] <= value : a[axis] >= value;
                    bool inB = less ? b[axis] <= value : b[axis] >= value;
                    if (inA) result.Add(a);
                    if (inA == inB) continue;
                    float t = (value - a[axis]) / (b[axis] - a[axis]);
                    Vector3 intersection = Vector3.LerpUnclamped(a, b, t); intersection[axis] = value;
                    result.Add(intersection);
                }
                return result;
            }
        }
    }
}
