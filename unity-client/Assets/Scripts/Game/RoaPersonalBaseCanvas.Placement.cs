using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaPersonalBaseCanvas
    {
        private static readonly Color ParcelOutline = new Color(0.98f, 0.77f, 0.40f, 0.9f);
        private static readonly Color FreeOutline = new Color(0.34f, 0.98f, 0.75f);
        private static readonly Color BlockedOutline = new Color(1f, 0.39f, 0.30f);
        private readonly List<Rect> _occupiedPlots = new List<Rect>();
        private Material _outlineMaterial;
        private LineRenderer _parcelOutline;
        private LineRenderer _footprintOutline;
        private Vector2 _footprintSize;
        private float _parcelSize;
        private string _placementProblem;

        private static Vector2 FootprintSize(JObject profile)
        {
            var size = profile["size"] as JArray;
            return size != null && size.Count == 2
                ? new Vector2(size[0].Value<float>(), size[1].Value<float>()) : Vector2.one;
        }

        private static Rect PlacementRect(float x, float z, Vector2 size, float degrees)
        {
            if (Mathf.Abs(Mathf.Sin(degrees * Mathf.Deg2Rad)) > 0.707f)
                size = new Vector2(size.y, size.x);
            return new Rect(new Vector2(x, z) - size * 0.5f, size);
        }

        private void BeginPlacementGuides(JObject profile)
        {
            _footprintSize = FootprintSize(profile);
            _outlineMaterial = new Material(Shader.Find("Sprites/Default")) { name = "Shelter placement guides" };
            _parcelOutline = CreateOutline("BuildParcelOutline", null, 0.10f, ParcelOutline);
            _footprintOutline = CreateOutline("BuildFootprint", _preview.transform, 0.065f, FreeOutline);
            SizeOutline(_footprintOutline, _footprintSize);
            RefreshParcel();
        }

        private LineRenderer CreateOutline(string name, Transform parent, float width, Color color)
        {
            var line = new GameObject(name).AddComponent<LineRenderer>();
            line.transform.SetParent(parent, false);
            line.sharedMaterial = _outlineMaterial;
            line.useWorldSpace = false;
            line.loop = true;
            line.positionCount = 4;
            line.startWidth = line.endWidth = width;
            line.startColor = line.endColor = color;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }

        private static void SizeOutline(LineRenderer line, Vector2 size)
        {
            const float height = 0.075f;
            Vector2 h = size * 0.5f;
            line.SetPosition(0, new Vector3(-h.x, height, -h.y));
            line.SetPosition(1, new Vector3(-h.x, height, h.y));
            line.SetPosition(2, new Vector3(h.x, height, h.y));
            line.SetPosition(3, new Vector3(h.x, height, -h.y));
        }

        private void RefreshParcel()
        {
            _parcelSize = _state?["tierProfile"]?["size"]?.Value<float>() ?? 0f;
            _parcelOutline.enabled = _parcelSize > 0f;
            SizeOutline(_parcelOutline, Vector2.one * _parcelSize);
            RefreshFootprint();
        }

        private void RefreshFootprint()
        {
            Vector3 point = _preview.transform.position;
            var rect = PlacementRect(point.x, point.z, _footprintSize, _rotation);
            _placementProblem = PlacementProblem(rect);
            _footprintOutline.startColor = _footprintOutline.endColor = _placementProblem == null ? FreeOutline : BlockedOutline;
            if (_placementConfirm != null && _placementOverlay.activeSelf)
            {
                _placementConfirm.interactable = _buildPositionSelected && _placementProblem == null && !_pending;
                if (_buildPositionSelected)
                    _placementHint.text = _placementProblem ?? "Место выбрано · поворот 90° или «Построить»";
            }
        }

        private string PlacementProblem(Rect rect)
        {
            float edge = _parcelSize * 0.5f;
            if (edge <= 0f) return "Ожидаем границы участка";
            if (rect.xMin < -edge || rect.yMin < -edge || rect.xMax > edge || rect.yMax > edge)
                return "Постройка выходит за границу участка";
            // The server keeps a 15 cm gap between the footprints of player-built objects.
            const float gap = 0.15f;
            foreach (Rect other in _occupiedPlots)
                if (rect.xMin < other.xMax + gap && rect.xMax > other.xMin - gap
                    && rect.yMin < other.yMax + gap && rect.yMax > other.yMin - gap)
                    return "Место занято другой постройкой";
            return null;
        }

        private void EndPlacementGuides()
        {
            if (_parcelOutline != null) Destroy(_parcelOutline.gameObject);
            if (_outlineMaterial != null) Destroy(_outlineMaterial);
            _parcelOutline = _footprintOutline = null;
            _outlineMaterial = null;
            _placementProblem = null;
        }
    }
}
