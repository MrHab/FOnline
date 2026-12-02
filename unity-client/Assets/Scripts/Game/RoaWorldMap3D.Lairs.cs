using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldMap3D
    {
        private struct LairIcon
        {
            public Vector2 Centre;
            public string Kind;
        }

        private GameObject _lairIconRoot;
        private readonly Dictionary<string, LairIcon> _lairIcons = new Dictionary<string, LairIcon>();
        private readonly HashSet<string> _seenLairIcons = new HashSet<string>();
        private readonly Dictionary<string, Vector3[]> _lairIconCorners = new Dictionary<string, Vector3[]>();
        private readonly List<Mesh> _lairIconMeshes = new List<Mesh>();
        private readonly List<Material> _lairIconMaterials = new List<Material>();
        private bool _lairIconsDirty;
        public int LairIconBatchCountForProbe => _lairIconMaterials.Count;
        public int LairIconCountForProbe => _lairIcons.Count;

        public void BeginLairIcons() { _seenLairIcons.Clear(); }

        public void ShowLairIcon(string id, Vector2 centre, string speciesId)
        {
            if (_root == null || string.IsNullOrEmpty(id)) return;
            string kind = RoaLairIconCatalog.Kind(speciesId);
            ShowIcon(id, centre, kind);
        }

        public void ShowWorldSiteIcon(string id, Vector2 centre, string kind, string factionId = null)
        {
            if (_root == null || string.IsNullOrEmpty(id) || RoaWorldSiteIconCatalog.Texture(kind) == null) return;
            string faction = string.IsNullOrEmpty(factionId) ? string.Empty : RoaPipboy.CanonicalFactionId(factionId);
            ShowIcon(id, centre, "site_" + kind + (faction.Length > 0 ? "|" + faction : string.Empty));
        }

        private void ShowIcon(string id, Vector2 centre, string kind)
        {
            _seenLairIcons.Add(id);
            if (!_lairIcons.TryGetValue(id, out LairIcon old) || old.Centre != centre || old.Kind != kind)
            {
                _lairIcons[id] = new LairIcon { Centre = centre, Kind = kind };
                _lairIconsDirty = true;
            }
        }

        public void FinishLairIcons()
        {
            if (_root == null) return;
            var missing = new List<string>();
            foreach (string id in _lairIcons.Keys) if (!_seenLairIcons.Contains(id)) missing.Add(id);
            foreach (string id in missing) { _lairIcons.Remove(id); _lairIconsDirty = true; }
            if (!_lairIconsDirty) return;
            _lairIconsDirty = false;
            if (_lairIconRoot != null) Discard(_lairIconRoot);
            foreach (Mesh mesh in _lairIconMeshes) { _meshes.Remove(mesh); Discard(mesh); }
            foreach (Material material in _lairIconMaterials) { _materials.Remove(material); Discard(material); }
            _lairIconMeshes.Clear();
            _lairIconMaterials.Clear();
            _lairIconCorners.Clear();
            _lairIconRoot = new GameObject("LairIcons");
            _lairIconRoot.layer = MapLayer;
            _lairIconRoot.transform.SetParent(_root, false);
            var byKind = new Dictionary<string, List<Vector3>>();
            foreach (var pair in _lairIcons)
            {
                float halfKm = pair.Value.Kind.StartsWith("site_") ? 1.5f : 1.1f;
                const float lift = 0.097f;
                Vector2 centre = pair.Value.Centre;
                Vector3[] corners = {
                    PointToLocal(centre + new Vector2(-halfKm, halfKm), lift),
                    PointToLocal(centre + new Vector2(-halfKm, -halfKm), lift),
                    PointToLocal(centre + new Vector2(halfKm, -halfKm), lift),
                    PointToLocal(centre + new Vector2(halfKm, halfKm), lift)
                };
                _lairIconCorners[pair.Key] = corners;
                if (!byKind.TryGetValue(pair.Value.Kind, out List<Vector3> vertices))
                    byKind[pair.Value.Kind] = vertices = new List<Vector3>();
                vertices.AddRange(corners);
            }
            foreach (var pair in byKind)
            {
                string siteKey = pair.Key.StartsWith("site_") ? pair.Key.Substring(5) : string.Empty;
                int split = siteKey.IndexOf('|');
                Texture2D texture = pair.Key.StartsWith("site_")
                    ? RoaWorldSiteIconCatalog.Texture(split >= 0 ? siteKey.Substring(0, split) : siteKey,
                        split >= 0 ? siteKey.Substring(split + 1) : null)
                    : RoaLairIconCatalog.Texture(pair.Key);
                if (texture == null) continue;
                List<Vector3> vertices = pair.Value;
                var uv = new Vector2[vertices.Count];
                var triangles = new int[vertices.Count / 4 * 6];
                for (int i = 0; i < vertices.Count / 4; i++)
                {
                    int v = i * 4, t = i * 6;
                    uv[v] = new Vector2(0, 0); uv[v + 1] = new Vector2(0, 1);
                    uv[v + 2] = new Vector2(1, 1); uv[v + 3] = new Vector2(1, 0);
                    triangles[t] = v; triangles[t + 1] = v + 1; triangles[t + 2] = v + 2;
                    triangles[t + 3] = v; triangles[t + 4] = v + 2; triangles[t + 5] = v + 3;
                }
                var mesh = new Mesh { name = "LairIcons_" + pair.Key, vertices = vertices.ToArray(), uv = uv, triangles = triangles };
                mesh.RecalculateBounds();
                _meshes.Add(mesh); _lairIconMeshes.Add(mesh);
                var material = TransparentMaterial("LairIcons_" + pair.Key);
                material.renderQueue = 3011;
                if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
                if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
                _materials.Add(material); _lairIconMaterials.Add(material);
                var layer = new GameObject("LairIcons_" + pair.Key);
                layer.layer = MapLayer;
                layer.transform.SetParent(_lairIconRoot.transform, false);
                layer.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = layer.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
        }

        public bool LairIconContainsScreenPoint(string id, Vector2 cursor)
        {
            if (!IsOpen || _camera == null || _root == null || string.IsNullOrEmpty(id)
                || !_lairIconCorners.TryGetValue(id, out Vector3[] corners)) return false;
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            foreach (Vector3 corner in corners)
            {
                Vector3 screen = _camera.WorldToScreenPoint(_root.TransformPoint(corner));
                if (screen.z <= _camera.nearClipPlane) return false;
                minX = Mathf.Min(minX, screen.x); maxX = Mathf.Max(maxX, screen.x);
                minY = Mathf.Min(minY, screen.y); maxY = Mathf.Max(maxY, screen.y);
            }
            float centreX = (minX + maxX) * 0.5f, centreY = (minY + maxY) * 0.5f;
            return Mathf.Abs(cursor.x - centreX) <= Mathf.Max(15f, (maxX - minX) * 0.5f)
                && Mathf.Abs(cursor.y - centreY) <= Mathf.Max(15f, (maxY - minY) * 0.5f);
        }

        private void ReleaseLairs()
        {
            if (_lairIconRoot != null) Discard(_lairIconRoot);
            _lairIconRoot = null;
            _lairIcons.Clear(); _seenLairIcons.Clear(); _lairIconCorners.Clear();
            _lairIconMeshes.Clear(); _lairIconMaterials.Clear();
            _lairIconsDirty = false;
        }
    }
}
