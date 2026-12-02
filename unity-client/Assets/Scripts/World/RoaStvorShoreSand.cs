using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>Visual sediment only. Uses the authored reservoir, never navigation tiles or sector cuts.</summary>
    public static class RoaStvorShoreSand
    {
        public const float MaximumDistance = 22f;
        public const string Keyword = "_KROMKA_SHORE_SAND";
        static Vector2[] _shore;
        static float _water;
        static Vector2[] Shore
        {
            get
            {
                if (_shore != null) return _shore;
                var source = Resources.Load<TextAsset>(RoaStvorHydraulicInfrastructure.ResourceKey);
                if (source == null) return _shore = Array.Empty<Vector2>();
                var data = JObject.Parse(source.text);
                _water = data["reservoir"].Value<float>("waterLevelWorld");
                var contour = data["reservoir"]["contour"].Select(p => new Vector2(p.Value<float>("x"), p.Value<float>("y"))).ToArray();
                var concrete = data["dam"]["upstreamFace"].Select(p => new Vector2(p.Value<float>("x"), p.Value<float>("y"))).ToArray();
                var edges = new System.Collections.Generic.List<Vector2>();
                for (int i = 0; i < contour.Length; i++)
                {
                    Vector2 a = contour[i], b = contour[(i + 1) % contour.Length], mid = (a + b) * .5f;
                    bool artificial = false;
                    for (int j = 1; j < concrete.Length; j++)
                        if (Distance(mid, concrete[j - 1], concrete[j]) < .0003f) { artificial = true; break; }
                    if (!artificial) { edges.Add(a); edges.Add(b); }
                }
                return _shore = edges.ToArray();
            }
        }

        public static bool Active(RoaSectorSurface.Profile p)
        {
            if (p == null || p.legacyDam) return false;
            var shore = Shore; float band = MaximumDistance * p.mapSpan / p.width;
            for (int i = 0; i < shore.Length; i += 2)
                if (Mathf.Min(shore[i].x, shore[i+1].x) - band <= p.mapMinX + p.mapSpan
                    && Mathf.Max(shore[i].x, shore[i+1].x) + band >= p.mapMinX
                    && Mathf.Min(shore[i].y, shore[i+1].y) - band <= p.mapMinY + p.mapSpan
                    && Mathf.Max(shore[i].y, shore[i+1].y) + band >= p.mapMinY) return true;
            return false;
        }

        public static float Weight(float distance, float rise, float mapX, float mapY)
        {
            float variation = Mathf.PerlinNoise(mapX * 1.7f + 17f, mapY * 1.7f + 31f);
            float edge = Mathf.Lerp(14f, 21f, variation);
            float along = 1f - Mathf.SmoothStep(0f, 1f, (distance - 2.5f) / (edge - 2.5f));
            float uphill = 1f - Mathf.SmoothStep(0f, 1f, (rise - 1.5f) / 4f);
            return .95f * along * uphill;
        }

        public static void ApplyMaterial(Material material)
        {
            if (material == null || !material.HasProperty("_ShoreSandEnabled")) return;
            var texture = Resources.Load<Texture2D>(RoaGroundTextures.ResourceFolder + "gravelly_sand_albedo");
            if (texture == null) throw new InvalidOperationException("Missing authored shore sand texture");
            var info = RoaGroundTextures.Info("gravelly_sand");
            material.SetTexture("_ShoreSandAlbedo", texture);
            material.SetFloat("_ShoreSandTiling", info.TilingMeters);
            material.SetColor("_ShoreSandTint", info.Tint);
            material.SetFloat("_ShoreSandSaturation", info.Saturation);
            material.SetFloat("_ShoreSandEnabled", 1f);
            material.EnableKeyword(Keyword);
        }

        public static bool Paint(RoaSectorSurface.Profile p, Color32[] bank, int size, Material material,
            Func<float,float,float> savedHeight = null)
        {
            if (!Active(p)) return false;
            if (bank == null || bank.Length != size * size) throw new ArgumentException("A square native bank mask is required");
            ApplyMaterial(material);
            var distances = new float[bank.Length];
            for (int i = 0; i < distances.Length; i++) distances[i] = MaximumDistance + 1f;
            Vector2 Local(Vector2 q) => new Vector2((q.x-p.mapMinX)/p.mapSpan*p.width-p.width*.5f,
                (.5f-(q.y-p.mapMinY)/p.mapSpan)*p.depth);
            var shore = Shore;
            for (int i = 0; i < shore.Length; i += 2)
            {
                Vector2 a = Local(shore[i]), b = Local(shore[i+1]);
                int left = Mathf.Max(0, Mathf.FloorToInt(((Mathf.Min(a.x,b.x)-MaximumDistance)/p.width+.5f)*(size-1)));
                int right = Mathf.Min(size-1, Mathf.CeilToInt(((Mathf.Max(a.x,b.x)+MaximumDistance)/p.width+.5f)*(size-1)));
                int bottom = Mathf.Max(0, Mathf.FloorToInt(((Mathf.Min(a.y,b.y)-MaximumDistance)/p.depth+.5f)*(size-1)));
                int top = Mathf.Min(size-1, Mathf.CeilToInt(((Mathf.Max(a.y,b.y)+MaximumDistance)/p.depth+.5f)*(size-1)));
                for (int row = bottom; row <= top; row++) for (int column = left; column <= right; column++)
                {
                    Vector2 q = new Vector2((column/(size-1f)-.5f)*p.width,(row/(size-1f)-.5f)*p.depth);
                    int index = row*size+column;
                    distances[index] = Mathf.Min(distances[index], Distance(q,a,b));
                }
            }
            var relief = savedHeight == null ? Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey) : null;
            float level = (_water-p.datum)*p.gain;
            for (int i = 0; i < bank.Length; i++)
            {
                Color32 pixel = bank[i]; pixel.b = 0;
                if (distances[i] <= MaximumDistance)
                {
                    float x = (i%size/(size-1f)-.5f)*p.width, z = (i/size/(size-1f)-.5f)*p.depth;
                    float height = savedHeight != null ? savedHeight(x,z) : RoaSectorSurface.Height(p,relief,x,z);
                    float mx = p.mapMinX+(x/p.width+.5f)*p.mapSpan, my = p.mapMinY+(.5f-z/p.depth)*p.mapSpan;
                    pixel.b = (byte)Mathf.RoundToInt(Weight(distances[i],height-level,mx,my)*255);
                }
                bank[i] = pixel;
            }
            return true;
        }

        static float Distance(Vector2 q, Vector2 a, Vector2 b)
        {
            Vector2 d = b-a;
            return Vector2.Distance(q,a+d*(d.sqrMagnitude>1e-12f?Mathf.Clamp01(Vector2.Dot(q-a,d)/d.sqrMagnitude):0));
        }
    }
}
