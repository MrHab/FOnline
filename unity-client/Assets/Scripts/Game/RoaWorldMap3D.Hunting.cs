using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldMap3D
    {
        private GameObject _huntingTerritory;
        private readonly Dictionary<string, GameObject> _huntingTerritories = new Dictionary<string, GameObject>();
        private string _huntingTerritoryId;
        private GameObject _huntingIcons;
        private readonly Dictionary<string, GameObject> _huntingIconObjects = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, Vector3[]> _huntingIconCorners = new Dictionary<string, Vector3[]>();

        public void ShowHuntingIcon(string id, Vector2 centre, Texture2D texture)
        {
            if (_root == null || texture == null || string.IsNullOrEmpty(id) || _huntingIconObjects.ContainsKey(id)) return;
            if (_huntingIcons == null)
            {
                _huntingIcons = new GameObject("HuntingGroundIcons");
                _huntingIcons.layer = MapLayer;
                _huntingIcons.transform.SetParent(_root, false);
            }
            const float halfKm = 1.1f;
            const float lift = 0.095f;
            var mesh = new Mesh { name = "HuntingIcon_" + id };
            Vector3[] corners = {
                PointToLocal(centre + new Vector2(-halfKm, halfKm), lift),
                PointToLocal(centre + new Vector2(-halfKm, -halfKm), lift),
                PointToLocal(centre + new Vector2(halfKm, -halfKm), lift),
                PointToLocal(centre + new Vector2(halfKm, halfKm), lift)
            };
            mesh.vertices = corners;
            mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            _meshes.Add(mesh);
            var icon = new GameObject("HuntingIcon_" + id);
            icon.layer = MapLayer;
            icon.transform.SetParent(_huntingIcons.transform, false);
            icon.AddComponent<MeshFilter>().sharedMesh = mesh;
            var material = TransparentMaterial("HuntingIcon_" + id);
            material.renderQueue = 3010;
            if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
            _materials.Add(material);
            MeshRenderer renderer = icon.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _huntingIconObjects[id] = icon;
            _huntingIconCorners[id] = corners;
        }

        /// <summary>Hit test against the decal's actual screen projection at the current zoom and tilt.</summary>
        public bool HuntingIconContainsScreenPoint(string id, Vector2 cursor)
        {
            if (!IsOpen || _camera == null || string.IsNullOrEmpty(id)
                || !_huntingIconObjects.TryGetValue(id, out GameObject icon) || icon == null
                || !_huntingIconCorners.TryGetValue(id, out Vector3[] corners)) return false;
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < corners.Length; i++)
            {
                Vector3 screen = _camera.WorldToScreenPoint(icon.transform.TransformPoint(corners[i]));
                if (screen.z <= _camera.nearClipPlane) return false;
                minX = Mathf.Min(minX, screen.x); maxX = Mathf.Max(maxX, screen.x);
                minY = Mathf.Min(minY, screen.y); maxY = Mathf.Max(maxY, screen.y);
            }
            // At a distant zoom the decal can be tiny; retain a comfortable target.
            float centreX = (minX + maxX) * 0.5f, centreY = (minY + maxY) * 0.5f;
            float halfWidth = Mathf.Max(15f, (maxX - minX) * 0.5f);
            float halfHeight = Mathf.Max(15f, (maxY - minY) * 0.5f);
            return Mathf.Abs(cursor.x - centreX) <= halfWidth
                && Mathf.Abs(cursor.y - centreY) <= halfHeight;
        }

        public void ShowHuntingTerritory(string id, IReadOnlyList<Vector2> outline, Color? tint = null)
        {
            if (_root == null) return;
            if (string.IsNullOrEmpty(id) || outline == null || outline.Count != 5)
            {
                if (_huntingTerritory != null) _huntingTerritory.SetActive(false);
                _huntingTerritory = null;
                _huntingTerritoryId = null;
                return;
            }
            if (_huntingTerritoryId == id && _huntingTerritory != null) return;
            if (_huntingTerritory != null) _huntingTerritory.SetActive(false);
            if (_huntingTerritories.TryGetValue(id, out GameObject cached))
            {
                _huntingTerritory = cached;
                _huntingTerritoryId = id;
                cached.SetActive(true);
                return;
            }
            _huntingTerritory = new GameObject("HuntingGroundTerritory");
            _huntingTerritory.layer = MapLayer;
            _huntingTerritory.transform.SetParent(_root, false);
            _huntingTerritoryId = id;
            _huntingTerritories[id] = _huntingTerritory;
            var border = new MeshBuilder();
            var stipple = new MeshBuilder();
            Color selected = tint ?? new Color(0.94f, 0.32f, 0.24f, 1f);
            Color edge = new Color(selected.r, selected.g, selected.b, 0.94f);
            Color dot = new Color(selected.r, selected.g, selected.b, 0.42f);
            for (int i = 0; i < 5; i++) AddDrapedRibbon(border, outline[i], outline[(i + 1) % 5], 0.08f, edge, 0.10f);
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            foreach (Vector2 p in outline)
            { minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
              minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y); }
            const float pitch = 0.32f;
            for (float y = minY + pitch * 0.5f; y < maxY; y += pitch)
            for (float x = minX + pitch * 0.5f; x < maxX; x += pitch)
            {
                Vector2 a = new Vector2(x, y), b = a + new Vector2(0.13f, 0.13f);
                if (InsideHuntingPolygon(a, outline) && InsideHuntingPolygon(b, outline))
                    AddDrapedRibbon(stipple, a, b, 0.028f, dot, 0.105f);
            }
            AddMesh(_huntingTerritory.transform, "Stipple", stipple, 3008);
            AddMesh(_huntingTerritory.transform, "Border", border, 3009);
        }

        private static bool InsideHuntingPolygon(Vector2 p, IReadOnlyList<Vector2> outline)
        {
            bool inside = false;
            for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
            {
                Vector2 a = outline[i], b = outline[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        private void ReleaseHunting()
        {
            ReleaseLairs();
            foreach (GameObject territory in _huntingTerritories.Values)
                if (territory != null) Discard(territory);
            if (_huntingIcons != null) Discard(_huntingIcons);
            _huntingTerritory = _huntingIcons = null;
            _huntingTerritoryId = null;
            _huntingTerritories.Clear();
            _huntingIconObjects.Clear();
            _huntingIconCorners.Clear();
        }
    }
}
