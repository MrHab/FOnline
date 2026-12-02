using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>Small vector monster marker. Each current hunting species has a distinct head silhouette.</summary>
    public sealed class RoaHuntingGroundGlyph : Graphic
    {
        private string _speciesId = string.Empty;
        private bool _lair;
        private string _worldSiteKind = string.Empty;
        private string _worldSiteFaction = string.Empty;
        private RawImage _visibleIcon;
        private static readonly Dictionary<string, Texture2D> IconTextures = new Dictionary<string, Texture2D>();
        public string SpeciesId => _speciesId;
        public Texture IconTexture => _visibleIcon != null ? _visibleIcon.texture : null;
        public void SetIconVisible(bool visible)
        {
            if (_visibleIcon != null) _visibleIcon.color = visible ? Color.white : new Color(1f, 1f, 1f, 0f);
        }

        public void SetIconSize(float pixels)
        {
            if (_visibleIcon != null) _visibleIcon.rectTransform.sizeDelta = new Vector2(pixels, pixels);
        }

        public void SetSpecies(string speciesId)
        {
            SetSiteSpecies(speciesId, false);
        }

        public void SetLairSpecies(string speciesId)
        {
            SetSiteSpecies(speciesId, true);
        }

        public void SetWorldSite(string kind, string factionId = null)
        {
            factionId = factionId ?? string.Empty;
            if (_worldSiteKind == kind && _worldSiteFaction == factionId) return;
            _worldSiteKind = kind ?? string.Empty;
            _worldSiteFaction = factionId;
            _speciesId = string.Empty;
            _lair = false;
            EnsureIcon();
            _visibleIcon.texture = RoaWorldSiteIconCatalog.Texture(kind, factionId);
            SetVerticesDirty();
        }

        private void SetSiteSpecies(string speciesId, bool lair)
        {
            speciesId = speciesId ?? string.Empty;
            if (_speciesId == speciesId && _lair == lair && _worldSiteKind.Length == 0) return;
            _speciesId = speciesId;
            _lair = lair;
            _worldSiteKind = string.Empty;
            _worldSiteFaction = string.Empty;
            SetVerticesDirty();
            EnsureIcon();
            _visibleIcon.texture = lair ? RoaLairIconCatalog.Texture(speciesId) : GetIconTexture(speciesId);
        }

        private void EnsureIcon()
        {
            if (_visibleIcon == null)
            {
                var child = new GameObject("MonsterIcon", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
                child.transform.SetParent(transform, false);
                RectTransform rect = (RectTransform)child.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.sizeDelta = new Vector2(29f, 29f);
                _visibleIcon = child.GetComponent<RawImage>();
                _visibleIcon.raycastTarget = false;
            }
        }

        private static Texture2D GetIconTexture(string speciesId)
        {
            string kind = speciesId.ToLowerInvariant().Contains("listener") ? "listener" :
                speciesId.ToLowerInvariant().Contains("dust") ? "dustling" : "gari";
            if (IconTextures.TryGetValue(kind, out Texture2D cached)) return cached;
            Texture2D authored = Resources.Load<Texture2D>("RealmUi/Hunting/" + kind);
            if (authored != null) { IconTextures[kind] = authored; return authored; }
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = "HuntingIcon_" + kind;
            texture.filterMode = FilterMode.Bilinear;
            var pixels = new Color32[size * size];
            Color32 red = new Color32(239, 82, 61, 255);
            Color32 dark = new Color32(28, 20, 19, 255);
            Color32 eye = new Color32(255, 219, 163, 255);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float px = (x + 0.5f - 32f) / 2.5f, py = (y + 0.5f - 32f) / 2.5f;
                bool head = Mathf.Abs(px) < 8f && py > -7f && py < 9f &&
                    Mathf.Abs(px) + Mathf.Max(0f, py - 4f) * 0.65f < 10f;
                bool ears = kind == "listener"
                    ? Mathf.Abs(px) > 5f && Mathf.Abs(px) < 12f && py > -2f && py < 9f
                    : Mathf.Abs(px) > 5f && Mathf.Abs(px) < 11f && py > 2f && py < 12f;
                bool muzzle = Mathf.Abs(px) + Mathf.Abs(py + 6f) * 0.7f < 5f;
                bool inner = Mathf.Abs(px) < 6f && py > -5f && py < 7f;
                bool eyes = py > -1f && py < 2f && Mathf.Abs(Mathf.Abs(px) - 3f) < 1.2f;
                pixels[y * size + x] = eyes ? eye : inner ? dark : head || ears || muzzle ? red : new Color32(0, 0, 0, 0);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            IconTextures[kind] = texture;
            return texture;
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (_worldSiteKind.Length > 0) return;
            // The imported species portrait is the visible marker. Vector art remains a fallback.
            if (_lair && RoaLairIconCatalog.Texture(_speciesId) != null) return;
            if (Resources.Load<Texture2D>("RealmUi/Hunting/" + (_speciesId.Contains("listener") ? "listener" :
                _speciesId.Contains("dust") ? "dustling" : "gari")) != null) return;
            Color32 rim = color;
            Color32 face = new Color32(28, 20, 19, 255);
            Color32 eye = new Color32(255, 206, 152, 255);
            Polygon(vh, rim, new Vector2(-8, -3), new Vector2(-8, 5), new Vector2(-4, 10),
                new Vector2(4, 10), new Vector2(8, 5), new Vector2(8, -3), new Vector2(4, -9), new Vector2(-4, -9));
            Polygon(vh, face, new Vector2(-6, -2), new Vector2(-6, 4), new Vector2(-3, 7),
                new Vector2(3, 7), new Vector2(6, 4), new Vector2(6, -2), new Vector2(3, -6), new Vector2(-3, -6));
            string id = _speciesId.ToLowerInvariant();
            if (id.Contains("listener"))
            {
                // Wide listening ears, narrow muzzle.
                Polygon(vh, rim, new Vector2(-6, 4), new Vector2(-12, 8), new Vector2(-11, -3), new Vector2(-6, -1));
                Polygon(vh, rim, new Vector2(6, 4), new Vector2(12, 8), new Vector2(11, -3), new Vector2(6, -1));
                Polygon(vh, rim, new Vector2(-3, -4), new Vector2(0, -10), new Vector2(3, -4));
            }
            else if (id.Contains("dust"))
            {
                // Spiny dustling crest.
                for (int i = -2; i <= 2; i++)
                    Polygon(vh, rim, new Vector2(i * 3f - 1.5f, 7), new Vector2(i * 3f, 12 + (2 - Math.Abs(i))), new Vector2(i * 3f + 1.5f, 7));
                Polygon(vh, rim, new Vector2(-5, -3), new Vector2(0, -9), new Vector2(5, -3));
            }
            else
            {
                // Gari and unknown pack species: swept horns and a broad jaw.
                Polygon(vh, rim, new Vector2(-5, 4), new Vector2(-11, 12), new Vector2(-8, 1));
                Polygon(vh, rim, new Vector2(5, 4), new Vector2(11, 12), new Vector2(8, 1));
                Polygon(vh, rim, new Vector2(-5, -4), new Vector2(0, -10), new Vector2(5, -4));
            }
            Polygon(vh, eye, new Vector2(-4, 1), new Vector2(-1, 1), new Vector2(-2, -1));
            Polygon(vh, eye, new Vector2(4, 1), new Vector2(1, 1), new Vector2(2, -1));
        }

        private static void Polygon(VertexHelper vh, Color32 tint, params Vector2[] points)
        {
            if (points.Length < 3) return;
            int start = vh.currentVertCount;
            foreach (Vector2 point in points) vh.AddVert(point, tint, Vector2.zero);
            // UI geometry is front-facing counterclockwise. The authored head
            // contours run clockwise, so reverse each fan triangle for Unity.
            for (int i = 1; i < points.Length - 1; i++) vh.AddTriangle(start, start + i + 1, start + i);
        }
    }

    /// <summary>Translucent territory and bright boundary, using authoritative centre/radius.</summary>
    public sealed class RoaHuntingGroundAreaGraphic : Graphic
    {
        private readonly List<Vector2> _points = new List<Vector2>(48);
        public bool HasArea => _points.Count >= 3;
        public int VertexCount => _points.Count;
        public float BoundaryWidth
        {
            get
            {
                if (!HasArea) return 0f;
                float min = float.PositiveInfinity, max = float.NegativeInfinity;
                foreach (Vector2 point in _points) { min = Mathf.Min(min, point.x); max = Mathf.Max(max, point.x); }
                return max - min;
            }
        }

        public void SetBoundary(IReadOnlyList<Vector2> points)
        {
            _points.Clear();
            if (points != null) for (int i = 0; i < points.Count; i++) _points.Add(points[i]);
            gameObject.SetActive(HasArea);
            SetVerticesDirty();
        }


        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (!HasArea) return;
            Vector2 centre = Vector2.zero;
            foreach (Vector2 point in _points) centre += point;
            centre /= _points.Count;
            float signedArea = 0f;
            for (int i = 0; i < _points.Count; i++)
            {
                Vector2 a = _points[i], b = _points[(i + 1) % _points.Count];
                signedArea += a.x * b.y - b.x * a.y;
            }
            bool clockwise = signedArea < 0f;
            Color32 fill = new Color(color.r, color.g, color.b, 0.14f);
            Color32 border = new Color(color.r, color.g, color.b, 0.98f);
            const float edgeWidth = 2.5f;
            for (int i = 0; i < _points.Count; i++)
            {
                Vector2 a = _points[i], b = _points[(i + 1) % _points.Count];
                int start = vh.currentVertCount;
                vh.AddVert(centre, fill, Vector2.zero);
                vh.AddVert(a, fill, Vector2.zero);
                vh.AddVert(b, fill, Vector2.zero);
                if (clockwise) vh.AddTriangle(start, start + 1, start + 2);
                else vh.AddTriangle(start, start + 2, start + 1);
                Vector2 inward = (centre - (a + b) * 0.5f).normalized * edgeWidth;
                start = vh.currentVertCount;
                vh.AddVert(a, border, Vector2.zero);
                vh.AddVert(b, border, Vector2.zero);
                vh.AddVert(b + inward, border, Vector2.zero);
                vh.AddVert(a + inward, border, Vector2.zero);
                if (clockwise)
                {
                    vh.AddTriangle(start, start + 1, start + 2);
                    vh.AddTriangle(start, start + 2, start + 3);
                }
                else
                {
                    vh.AddTriangle(start, start + 2, start + 1);
                    vh.AddTriangle(start, start + 3, start + 2);
                }
            }
            // Short hatch strokes rather than a solid disc, clipped to the authored polygon.
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            foreach (Vector2 point in _points)
            { minX = Mathf.Min(minX, point.x); maxX = Mathf.Max(maxX, point.x);
              minY = Mathf.Min(minY, point.y); maxY = Mathf.Max(maxY, point.y); }
            Color32 hatch = new Color(color.r, color.g, color.b, 0.42f);
            float pitch = Mathf.Max(8f, (maxX - minX) / 15f);
            for (float y = minY + pitch * 0.5f; y < maxY; y += pitch)
            for (float x = minX + pitch * 0.5f; x < maxX; x += pitch)
            {
                Vector2 p = new Vector2(x, y), q = p + new Vector2(pitch * 0.38f, pitch * 0.38f);
                if (!Inside(p) || !Inside(q)) continue;
                Vector2 side = new Vector2(-0.55f, 0.55f);
                int v = vh.currentVertCount;
                vh.AddVert(p - side, hatch, Vector2.zero); vh.AddVert(q - side, hatch, Vector2.zero);
                vh.AddVert(q + side, hatch, Vector2.zero); vh.AddVert(p + side, hatch, Vector2.zero);
                vh.AddTriangle(v, v + 2, v + 1); vh.AddTriangle(v, v + 3, v + 2);
            }
        }

        private bool Inside(Vector2 point)
        {
            bool inside = false;
            for (int i = 0, j = _points.Count - 1; i < _points.Count; j = i++)
            {
                Vector2 a = _points[i], b = _points[j];
                if ((a.y > point.y) != (b.y > point.y) &&
                    point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }
    }
}
