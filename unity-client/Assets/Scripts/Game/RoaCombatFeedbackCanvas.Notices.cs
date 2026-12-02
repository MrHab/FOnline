using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    // The existing feedback Canvas owns one noninteractive screen notice at a time.
    public sealed partial class RoaCombatFeedbackCanvas
    {
        private sealed class Notice
        {
            public string Text;
            public Color Color;
            public int Offset;
        }
        private readonly List<Notice> _notices = new List<Notice>(12);
        private readonly List<Rect> _noticeObstacles = new List<Rect>(32);
        private readonly Vector3[] _noticeScreenCorners = new Vector3[4];
        private RectTransform _noticeRect;
        private Text _noticeLabel;
        private Image _noticeBackground;
        private CanvasGroup _noticeGroup;
        private Notice _noticeShown;
        private RoaHudCanvas _noticeHud;
        private RoaKromkaShiftAndDetector _noticeShift;
        private RoaWorldActivityCanvas _noticeActivity;
        private int _noticeEnd;
        private float _noticeElapsed;
        private float _noticeClock = -1f;
        private float _noticeWidth = -1f;
        private float _noticeHeight = -1f;
        private float _noticeLifetime;
        public int NoticeCount => _notices.Count;
        public string ActiveNoticeText => _noticeRect != null && _noticeRect.gameObject.activeSelf
            ? _noticeLabel.text : string.Empty;

        // Actual displayed panel bounds, in the same top-left physical screen
        // coordinates used by HUD/activity collectors. Does not build or relayout UI.
        public int CollectNoticeScreenRects(List<Rect> output)
        {
            if (output == null) throw new System.ArgumentNullException(nameof(output));
            if (!isActiveAndEnabled || _canvas == null || !_canvas.isActiveAndEnabled
                || _noticeRect == null || !_noticeRect.gameObject.activeInHierarchy
                || _noticeGroup == null || _noticeGroup.alpha <= 0f) return 0;
            _noticeRect.GetWorldCorners(_noticeScreenCorners);
            Camera camera = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            Vector2 a = RectTransformUtility.WorldToScreenPoint(camera, _noticeScreenCorners[0]);
            Vector2 b = RectTransformUtility.WorldToScreenPoint(camera, _noticeScreenCorners[2]);
            if (b.x <= a.x || b.y <= a.y) return 0;
            output.Add(new Rect(a.x, Screen.height - b.y, b.x - a.x, b.y - a.y));
            return 1;
        }

        public void ShowNotice(string text, Color color)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            EnsureCanvas();
            text = text.Trim();
            for (int i = 0; i < _notices.Count; i++)
                if (_notices[i].Text == text) return; // Do not reset a reader's clock.
            // Keep the visible message. Superseded waiting messages remain in full in chat.
            if (_notices.Count == 12) _notices.RemoveAt(1);
            _notices.Add(new Notice { Text = text, Color = color });
        }

        private void BuildNotice()
        {
            var root = new GameObject("WorldNotice", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
            root.transform.SetParent(_layer, false);
            _noticeRect = (RectTransform)root.transform;
            _noticeRect.anchorMin = _noticeRect.anchorMax = new Vector2(0.5f, 0.5f);
            _noticeRect.pivot = new Vector2(0.5f, 1f);
            _noticeGroup = root.GetComponent<CanvasGroup>();
            _noticeGroup.blocksRaycasts = false;
            _noticeGroup.interactable = false;
            _noticeBackground = root.GetComponent<Image>();
            _noticeBackground.color = new Color(0.035f, 0.045f, 0.034f, 0.96f);
            _noticeBackground.raycastTarget = false;
            var outline = root.AddComponent<Outline>();
            outline.effectColor = new Color(0.52f, 0.43f, 0.24f, 0.9f);
            outline.effectDistance = new Vector2(1f, -1f);
            var label = new GameObject("Text", typeof(RectTransform), typeof(Text));
            label.transform.SetParent(root.transform, false);
            var rect = (RectTransform)label.transform;
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(14f, 10f); rect.offsetMax = new Vector2(-14f, -10f);
            _noticeLabel = label.GetComponent<Text>();
            _noticeLabel.font = RoaUiFont.Default;
            _noticeLabel.fontSize = 16;
            _noticeLabel.alignment = TextAnchor.UpperLeft;
            _noticeLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
            _noticeLabel.verticalOverflow = VerticalWrapMode.Truncate;
            _noticeLabel.supportRichText = false;
            _noticeLabel.raycastTarget = false;
            root.SetActive(false);
        }

        private void ClearNotices()
        {
            _notices.Clear(); _noticeShown = null; _noticeClock = -1f;
            _noticeElapsed = 0f;
            if (_noticeRect != null) _noticeRect.gameObject.SetActive(false);
        }

        private float NoticeTextHeight(string text, float width)
        {
            var settings = _noticeLabel.GetGenerationSettings(new Vector2(width, 0f));
            return _noticeLabel.cachedTextGeneratorForLayout.GetPreferredHeight(text, settings)
                / _noticeLabel.pixelsPerUnit;
        }

        private void LayoutNotice(Notice notice, float width, float maximumHeight)
        {
            string remaining = notice.Text.Substring(notice.Offset);
            float innerWidth = width - 28f;
            int count = remaining.Length;
            if (NoticeTextHeight(remaining, innerWidth) > maximumHeight - 20f)
            {
                int low = 1, high = count;
                while (low < high)
                {
                    int mid = (low + high + 1) / 2;
                    if (NoticeTextHeight(remaining.Substring(0, mid), innerWidth) <= maximumHeight - 20f) low = mid;
                    else high = mid - 1;
                }
                count = low;
                // Break on word boundaries; keep every character in subsequent pages.
                for (int i = count - 1; i > 0; i--)
                    if (char.IsWhiteSpace(remaining[i])) { count = i + 1; break; }
                if (count < remaining.Length && char.IsHighSurrogate(remaining[count - 1])) count--;
            }
            _noticeEnd = notice.Offset + Mathf.Max(1, count);
            _noticeLabel.text = notice.Text.Substring(notice.Offset, _noticeEnd - notice.Offset);
            _noticeLabel.color = notice.Color;
            _noticeRect.sizeDelta = new Vector2(width,
                Mathf.Min(maximumHeight, Mathf.Ceil(NoticeTextHeight(_noticeLabel.text, innerWidth)) + 20f));
            _noticeLifetime = Mathf.Clamp(3f + _noticeLabel.text.Length / 18f, 6f, 18f);
            _noticeWidth = width; _noticeHeight = maximumHeight;
        }

        private void RefreshNotices(float now, bool show)
        {
            if (!show || _notices.Count == 0)
            {
                if (_noticeRect != null) _noticeRect.gameObject.SetActive(false);
                _noticeClock = -1f; return;
            }
            if (_noticeRect == null) BuildNotice();
            Camera uiCamera = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            Rect pixels = _canvas.pixelRect;
            if (_canvas.renderMode == RenderMode.ScreenSpaceOverlay)
            {
                Rect safe = Screen.safeArea;
                pixels = Rect.MinMaxRect(Mathf.Max(pixels.xMin, safe.xMin), Mathf.Max(pixels.yMin, safe.yMin),
                    Mathf.Min(pixels.xMax, safe.xMax), Mathf.Min(pixels.yMax, safe.yMax));
            }
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_layer, pixels.min, uiCamera, out Vector2 min);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_layer, pixels.max, uiCamera, out Vector2 max);
            float width = Mathf.Min(560f, max.x - min.x - 32f);
            float center = (min.x + max.x) * 0.5f;
            float top = max.y - 12f;
            _noticeObstacles.Clear();
            if (_noticeHud == null) _noticeHud = RoaGameBootstrap.Active?.HudCanvas ?? GetComponent<RoaHudCanvas>();
            _noticeHud?.CollectOccupiedScreenRects(_noticeObstacles);
            if (_noticeShift == null) _noticeShift = RoaGameBootstrap.Active?.ShiftAndDetector ?? GetComponent<RoaKromkaShiftAndDetector>();
            if (_noticeActivity == null) _noticeActivity = RoaGameBootstrap.Active?.WorldActivityCanvas ?? GetComponent<RoaWorldActivityCanvas>();
            _noticeShift?.CollectOccupiedScreenRects(_noticeObstacles);
            _noticeActivity?.CollectOccupiedScreenRects(_noticeObstacles);
            // Convert once; reuse the list for bounded collision resolution in Canvas units.
            for (int i = 0; i < _noticeObstacles.Count; i++)
            {
                Rect obstacle = _noticeObstacles[i];
                RectTransformUtility.ScreenPointToLocalPointInRectangle(_layer,
                    new Vector2(obstacle.xMin, Screen.height - obstacle.yMax), uiCamera, out Vector2 a);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(_layer,
                    new Vector2(obstacle.xMax, Screen.height - obstacle.yMin), uiCamera, out Vector2 b);
                _noticeObstacles[i] = Rect.MinMaxRect(a.x, a.y, b.x, b.y);
            }
            // Move only below panels that intersect the candidate. Revisit earlier panels
            // after a move, since collectors are not ordered by screen position.
            for (int pass = 0; pass < _noticeObstacles.Count; pass++)
            {
                bool moved = false;
                foreach (Rect obstacle in _noticeObstacles)
                {
                    float candidateHeight = Mathf.Min(144f, top - min.y - 140f);
                    if (candidateHeight < 52f) break;
                    if (obstacle.xMax > center - width * 0.5f && obstacle.xMin < center + width * 0.5f
                        && obstacle.yMin < top && obstacle.yMax > top - candidateHeight)
                    {
                        top = obstacle.yMin - 8f;
                        moved = true;
                    }
                }
                if (!moved) break;
            }
            float maximumHeight = Mathf.Min(144f, top - min.y - 140f);
            if (width < 120f || maximumHeight < 52f)
            {
                _noticeRect.gameObject.SetActive(false); _noticeClock = -1f; return;
            }
            // Preserve the desktop type size and a readable minimum at smaller Canvas scales.
            int fontSize = Mathf.Max(16, Mathf.CeilToInt(14f / Mathf.Max(0.01f, _canvas.scaleFactor)));
            bool fontChanged = _noticeLabel.fontSize != fontSize;
            if (fontChanged) _noticeLabel.fontSize = fontSize;
            Notice notice = _notices[0];
            bool changed = !ReferenceEquals(_noticeShown, notice);
            if (changed) { _noticeShown = notice; _noticeElapsed = 0f; _noticeClock = -1f; }
            if (changed || fontChanged || !Mathf.Approximately(width, _noticeWidth) || !Mathf.Approximately(maximumHeight, _noticeHeight))
            {
                LayoutNotice(notice, width, maximumHeight);
                // A resize can change the current page; give the entire new page reading time.
                _noticeElapsed = 0f; _noticeClock = -1f;
            }
            if (_noticeClock >= 0f) _noticeElapsed += Mathf.Max(0f, now - _noticeClock);
            _noticeClock = now;
            if (_noticeElapsed >= _noticeLifetime)
            {
                if (_noticeEnd < notice.Text.Length) notice.Offset = _noticeEnd;
                else _notices.RemoveAt(0);
                _noticeShown = null; _noticeClock = -1f;
                _noticeRect.gameObject.SetActive(false);
                return;
            }
            _noticeRect.anchoredPosition = new Vector2(center, top);
            _noticeGroup.alpha = 1f;
            _noticeRect.gameObject.SetActive(true);
        }
    }
}
