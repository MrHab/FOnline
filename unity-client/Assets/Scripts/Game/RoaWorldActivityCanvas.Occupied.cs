using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldActivityCanvas
    {
        private readonly Vector3[] _noticeOccupiedCorners = new Vector3[4];
        // Fixed HUD panels only. World-projected objective labels remain world overlays.
        public int CollectOccupiedScreenRects(List<Rect> output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (_activityCanvas == null || !_activityCanvas.isActiveAndEnabled) return 0;
            int before = output.Count;
            AppendNoticeOccupied(_root, output);
            AppendNoticeOccupied(_introRoot, output);
            AppendNoticeOccupied(_resultRoot, output);
            AppendNoticeOccupied(_navigationRoot, output);
            AppendNoticeOccupied(_pingMenuRoot, output);
            return output.Count - before;
        }

        private void AppendNoticeOccupied(GameObject panel, List<Rect> output)
        {
            if (panel == null || !panel.activeInHierarchy) return;
            var rect = panel.transform as RectTransform;
            if (rect == null) return;
            rect.GetWorldCorners(_noticeOccupiedCorners);
            Camera camera = _activityCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _activityCanvas.worldCamera;
            Vector2 a = RectTransformUtility.WorldToScreenPoint(camera, _noticeOccupiedCorners[0]);
            Vector2 b = RectTransformUtility.WorldToScreenPoint(camera, _noticeOccupiedCorners[2]);
            if (b.x <= a.x || b.y <= a.y) return;
            output.Add(new Rect(a.x, Screen.height - b.y, b.x - a.x, b.y - a.y));
        }
    }
}
