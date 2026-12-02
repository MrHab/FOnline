using UnityEngine;
using UnityEngine.UI;
using PageId = RealmOfAshes.Game.RoaPipboyCanvas.Page;

namespace RealmOfAshes.Game
{
    /// <summary>Small terminal pictograms, drawn in a shared 24-unit square without a font or texture.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class RoaTerminalSymbol : MaskableGraphic
    {
        [SerializeField] private PageId _page = PageId.Status;

        public RoaPipboyCanvas.Page Page
        {
            get => _page;
            set
            {
                if (_page == value) return;
                _page = value;
                SetVerticesDirty();
            }
        }

        // A symbol decorates its parent button; it never becomes a separate hit target.
        public override bool raycastTarget { get => false; set => base.raycastTarget = false; }

        protected override void OnEnable()
        {
            base.raycastTarget = false;
            base.OnEnable();
        }

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            base.raycastTarget = false;
            base.OnValidate();
            SetVerticesDirty();
        }
#endif

        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            Rect rect = GetPixelAdjustedRect();
            float unit = Mathf.Min(rect.width, rect.height) / 24f;
            if (unit <= 0f) return;
            var pen = new RoaTerminalPen(vertices, rect.center - Vector2.one * (12f * unit), unit, color);
            switch (_page)
            {
                case PageId.Items: Backpack(pen); break;
                case PageId.Skills: Skills(pen); break;
                case PageId.Perks: Perk(pen); break;
                case PageId.Craft: Hammer(pen); break;
                case PageId.Quests: Journal(pen); break;
                case PageId.Friends: Friends(pen); break;
                case PageId.Clan: Clan(pen); break;
                case PageId.Base: Shelter(pen); break;
                case PageId.Radio: Radio(pen); break;
                default: Terminal(pen); break;
            }
        }

        private static void Terminal(RoaTerminalPen p)
        {
            p.Line(5, 6, 11, 12, 2f); p.Line(11, 12, 5, 18, 2f);
            p.Line(13, 6, 19, 12, 2f); p.Line(19, 12, 13, 18, 2f);
        }

        private static void Backpack(RoaTerminalPen p)
        {
            p.Box(6, 4, 18, 18);
            p.Line(9, 18, 9, 21); p.Line(9, 21, 15, 21); p.Line(15, 21, 15, 18);
            p.Box(9, 7, 15, 12);
            p.Line(4, 7, 4, 15); p.Line(20, 7, 20, 15);
        }

        private static void Skills(RoaTerminalPen p)
        {
            p.Line(6, 16, 6, 13); p.Line(6, 13, 18, 13); p.Line(18, 13, 18, 16);
            p.Line(12, 13, 12, 8);
            p.Ring(6, 19, 2.4f); p.Ring(18, 19, 2.4f); p.Ring(12, 5, 2.4f);
        }

        private static void Perk(RoaTerminalPen p)
        {
            // The ten triangles share a centre: no concave polygon triangulator is needed.
            for (int point = 0; point < 10; point++)
            {
                float a = Mathf.PI * .5f + point * Mathf.PI / 5f;
                float b = a + Mathf.PI / 5f;
                float ra = point % 2 == 0 ? 9.4f : 4.3f;
                float rb = point % 2 == 0 ? 4.3f : 9.4f;
                p.Triangle(new Vector2(12, 12), new Vector2(12 + Mathf.Cos(a) * ra, 12 + Mathf.Sin(a) * ra),
                    new Vector2(12 + Mathf.Cos(b) * rb, 12 + Mathf.Sin(b) * rb));
            }
        }

        private static void Hammer(RoaTerminalPen p)
        {
            p.Line(11, 4, 11, 15, 3f);
            p.Quad(new Vector2(5, 15), new Vector2(5, 20), new Vector2(15, 20), new Vector2(15, 15));
            p.Quad(new Vector2(15, 15), new Vector2(15, 20), new Vector2(20, 17), new Vector2(17, 15));
        }

        private static void Journal(RoaTerminalPen p)
        {
            p.Box(5, 4, 19, 20); p.Line(8, 4, 8, 20);
            p.Line(11, 15, 16, 15); p.Line(11, 11, 16, 11);
        }

        private static void Friends(RoaTerminalPen p)
        {
            p.Ring(8, 17, 3f); p.Ring(17, 16, 2.4f);
            p.Line(2, 5, 2, 8); p.Line(2, 8, 5, 12); p.Line(5, 12, 11, 12);
            p.Line(11, 12, 14, 8); p.Line(14, 8, 14, 5);
            p.Line(16, 11, 19, 11); p.Line(19, 11, 22, 8); p.Line(22, 8, 22, 5);
        }

        private static void Clan(RoaTerminalPen p)
        {
            p.Line(4, 20, 20, 20); p.Line(20, 20, 19, 11); p.Line(19, 11, 16, 6);
            p.Line(16, 6, 12, 3); p.Line(12, 3, 8, 6); p.Line(8, 6, 5, 11); p.Line(5, 11, 4, 20);
            p.Quad(new Vector2(12, 8), new Vector2(9, 12), new Vector2(12, 16), new Vector2(15, 12));
        }

        private static void Shelter(RoaTerminalPen p)
        {
            p.Line(3, 12, 12, 20); p.Line(12, 20, 21, 12);
            p.Line(5, 13, 5, 4); p.Line(5, 4, 10, 4); p.Line(10, 4, 10, 11);
            p.Line(10, 11, 14, 11); p.Line(14, 11, 14, 4); p.Line(14, 4, 19, 4); p.Line(19, 4, 19, 13);
        }

        private static void Radio(RoaTerminalPen p)
        {
            p.Box(4, 4, 20, 16); p.Line(14, 16, 19, 22);
            p.Ring(9, 10, 2.5f);
            p.Line(15, 8, 15, 12); p.Line(18, 8, 18, 12);
        }
    }

    /// <summary>Four quiet parallel contours for a terminal header; these are abstract decoration, not world data.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class RoaTerminalCartography : MaskableGraphic
    {
        public override bool raycastTarget { get => false; set => base.raycastTarget = false; }

        protected override void OnEnable()
        {
            base.raycastTarget = false;
            base.OnEnable();
        }

        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            Rect rect = GetPixelAdjustedRect();
            if (rect.width <= 0f || rect.height <= 0f) return;
            var pen = new RoaTerminalPen(vertices, rect.min, 1f, color);
            float stroke = Mathf.Min(rect.height / 48f, 1.5f);
            for (int contour = 0; contour < 4; contour++)
            {
                Vector2 previous = Point(0f, contour, rect.size);
                for (int step = 1; step <= 32; step++)
                {
                    Vector2 next = Point(step / 32f, contour, rect.size);
                    pen.Line(previous.x, previous.y, next.x, next.y, stroke);
                    previous = next;
                }
            }
        }

        private static Vector2 Point(float t, int contour, Vector2 size)
        {
            // Every curve shares the same cubic bend and a constant vertical
            // separation. They cannot intersect, even when the header resizes.
            float u = 1f - t;
            float bend = 3f * u * u * t * .25f - 3f * u * t * t * .21f + t * t * t * .04f;
            return new Vector2(size.x * (.02f + .96f * t), size.y * (.5f + bend + (contour - 1.5f) * .17f));
        }
    }

    /// <summary>One mesh, small solid shapes and softly covered stroke edges. Coordinates stay in the owner's rectangle.</summary>
    internal readonly struct RoaTerminalPen
    {
        private readonly VertexHelper _vertices;
        private readonly Vector2 _origin;
        private readonly float _unit;
        private readonly Color32 _ink;

        internal RoaTerminalPen(VertexHelper vertices, Vector2 origin, float unit, Color ink)
        { _vertices = vertices; _origin = origin; _unit = unit; _ink = ink; }

        internal void Line(float x1, float y1, float x2, float y2, float width = 1.7f)
        {
            Vector2 a = new Vector2(x1, y1), b = new Vector2(x2, y2);
            Vector2 direction = b - a;
            if (direction.sqrMagnitude < .000001f) return;
            Vector2 normal = new Vector2(-direction.y, direction.x).normalized;
            Vector2 edge = normal * (width * .5f), fringe = normal * .3f;
            Quad(a - edge, a + edge, b + edge, b - edge);
            Color32 clear = _ink; clear.a = 0;
            Quad(a + edge, a + edge + fringe, b + edge + fringe, b + edge, _ink, clear, clear, _ink);
            Quad(a - edge - fringe, a - edge, b - edge, b - edge - fringe, clear, _ink, _ink, clear);
        }

        internal void Box(float left, float bottom, float right, float top)
        {
            Line(left, bottom, right, bottom); Line(right, bottom, right, top);
            Line(right, top, left, top); Line(left, top, left, bottom);
        }

        internal void Ring(float x, float y, float radius)
        {
            const int steps = 16;
            for (int step = 0; step < steps; step++)
            {
                float a = step * Mathf.PI * 2f / steps, b = (step + 1) * Mathf.PI * 2f / steps;
                Line(x + Mathf.Cos(a) * radius, y + Mathf.Sin(a) * radius, x + Mathf.Cos(b) * radius, y + Mathf.Sin(b) * radius, 1.6f);
            }
        }

        internal void Triangle(Vector2 a, Vector2 b, Vector2 c)
        {
            int start = _vertices.currentVertCount;
            Add(a, _ink); Add(b, _ink); Add(c, _ink);
            _vertices.AddTriangle(start, start + 1, start + 2);
        }

        internal void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d) => Quad(a, b, c, d, _ink, _ink, _ink, _ink);

        private void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 ca, Color32 cb, Color32 cc, Color32 cd)
        {
            int start = _vertices.currentVertCount;
            Add(a, ca); Add(b, cb); Add(c, cc); Add(d, cd);
            _vertices.AddTriangle(start, start + 1, start + 2);
            _vertices.AddTriangle(start, start + 2, start + 3);
        }

        private void Add(Vector2 point, Color32 tint)
        {
            Vector2 position = _origin + point * _unit;
            _vertices.AddVert(new Vector3(position.x, position.y, 0f), tint, Vector2.zero);
        }
    }
}
