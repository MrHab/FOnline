using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaPersonalBaseCanvas
    {
        private const float ListPadding = 8f;
        private const float RowSpacing = 6f;
        private enum RowKind { Action, Header, Note }

        private struct BaseRow
        {
            public RowKind Kind;
            public float Top, Height;
            public string Text;
            public Action Click;
            public JObject Building;
        }

        private sealed class RowView
        {
            public RowKind Kind;
            public RectTransform Rect;
            public Text Label;
            public RoaPersonalBaseRowButton Button;
            public int Index = -1;
            public Action Click;
            public void Invoke() => Click?.Invoke();
        }

        private readonly List<BaseRow> _rows = new List<BaseRow>();
        private readonly List<RowView> _rowViews = new List<RowView>();
        private readonly List<RoaInventory.Row> _listBag = new List<RoaInventory.Row>();
        private bool _rowsDirty = true, _listAtBase, _listMobile;
        private string _stateRoom, _stateSession;
        private int _visibleFrom = -1, _visibleUntil = -1;

        private bool BagMatches()
        {
            var bag = _bootstrap?.Inventory?.Items;
            if (_listBag.Count != (bag?.Count ?? 0)) return false;
            for (int i = 0; i < _listBag.Count; i++)
                if (_listBag[i].Id != bag[i].Id || _listBag[i].Qty != bag[i].Qty) return false;
            return true;
        }

        private void RememberBag()
        {
            _listBag.Clear();
            var bag = _bootstrap?.Inventory?.Items;
            if (bag == null) return;
            for (int i = 0; i < bag.Count; i++) _listBag.Add(bag[i]);
        }

        private void AddRow(RowKind kind, float height, string text, Action click = null, JObject building = null)
        {
            float top = _rows.Count == 0 ? ListPadding : _rows[_rows.Count - 1].Top + _rows[_rows.Count - 1].Height + RowSpacing;
            _rows.Add(new BaseRow { Kind = kind, Top = top, Height = height, Text = text, Click = click, Building = building });
        }

        private void AddHeader(string text) => AddRow(RowKind.Header, 34f, text);
        private void AddNote(string text) => AddRow(RowKind.Note, NoteHeight, text);
        private void AddAction(string title, string details, Action action, float height = 58f) =>
            AddRow(RowKind.Action, height, title + "\n" + details, action);

        private void AddBuildingRow(JObject placed, string name)
        {
            bool canUpgrade = placed["nextUpgrade"]?["ok"]?.Value<bool>() == true;
            AddRow(canUpgrade ? RowKind.Action : RowKind.Note, canUpgrade ? 112f : NoteHeight, name, building: placed);
        }

        private void SetListHeight()
        {
            float bottom = ListPadding;
            if (_rows.Count > 0)
            {
                var last = _rows[_rows.Count - 1];
                bottom = last.Top + last.Height;
            }
            _list.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, bottom + ListPadding);
            float offset = Mathf.Clamp(_list.anchoredPosition.y, 0f, Mathf.Max(0f, _list.rect.height - _scroll.viewport.rect.height));
            _list.anchoredPosition = new Vector2(_list.anchoredPosition.x, offset);
        }

        private int FirstRowEndingAfter(float position)
        {
            int low = 0, high = _rows.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                var row = _rows[middle];
                if (row.Top + row.Height <= position) low = middle + 1;
                else high = middle;
            }
            return low;
        }

        private void UpdateVisibleRows(bool refresh = false)
        {
            if (!IsOpen) return;
            float offset = Mathf.Max(0f, _list.anchoredPosition.y);
            int first = Mathf.Max(0, FirstRowEndingAfter(offset) - 1);
            int end = Mathf.Min(_rows.Count, FirstRowEndingAfter(offset + _scroll.viewport.rect.height) + 2);
            if (!refresh && first == _visibleFrom && end == _visibleUntil) return;
            _visibleFrom = first;
            _visibleUntil = end;
            foreach (RowView view in _rowViews)
            {
                if (view.Index < 0) continue;
                if (view.Index >= first && view.Index < end && view.Kind == _rows[view.Index].Kind) continue;
                view.Click = null;
                view.Index = -1;
                view.Rect.gameObject.SetActive(false);
            }
            for (int i = first; i < end; i++)
            {
                BaseRow row = _rows[i];
                RowView existing = null, spare = null;
                foreach (RowView view in _rowViews)
                {
                    if (view.Index == i) { existing = view; break; }
                    if (view.Kind == row.Kind && view.Index < 0) spare = view;
                }
                if (!refresh && existing != null) continue;
                BindRow(existing ?? spare ?? CreateRowView(row.Kind), row, i);
            }
        }

        private RowView CreateRowView(RowKind kind)
        {
            var view = new RowView { Kind = kind };
            if (kind == RowKind.Action)
            {
                view.Button = (RoaPersonalBaseRowButton)Button(_list, "Action", "", out view.Label, typeof(RoaPersonalBaseRowButton));
                view.Rect = (RectTransform)view.Button.transform;
                view.Label.alignment = TextAnchor.MiddleLeft;
                view.Label.rectTransform.offsetMin = new Vector2(12f, 4f);
                view.Label.rectTransform.offsetMax = new Vector2(-12f, -4f);
                view.Button.onClick.AddListener(view.Invoke);
                view.Button.NavigateList = direction => SelectAdjacent(view.Index, direction);
            }
            else
            {
                view.Label = Label(_list, kind.ToString(), kind == RowKind.Header ? 15 : 14, TextAnchor.MiddleLeft);
                view.Rect = view.Label.rectTransform;
                if (kind == RowKind.Header) view.Label.color = new Color(0.95f, 0.8f, 0.38f);
                else view.Label.horizontalOverflow = HorizontalWrapMode.Wrap;
            }
            view.Rect.anchorMin = new Vector2(0f, 1f);
            view.Rect.anchorMax = Vector2.one;
            view.Rect.pivot = new Vector2(.5f, 1f);
            _rowViews.Add(view);
            return view;
        }

        private void BindRow(RowView view, BaseRow row, int index)
        {
            view.Index = index;
            view.Click = row.Click;
            if (view.Button != null) view.Button.BindingVersion++;
            string text = row.Text;
            if (row.Building != null)
            {
                var placed = row.Building;
                var quote = placed["nextUpgrade"] as JObject;
                int tier = placed.Value<int?>("buildingTier") ?? 1;
                string details = RoaBuildingTierUi.Effects(placed["effects"] as JObject) + "\n" + RoaBuildingTierUi.Upgrade(quote);
                text += " T" + tier + " · ";
                if (row.Kind == RowKind.Action)
                {
                    string id = placed.Value<string>("id") ?? "";
                    text += "УЛУЧШИТЬ\n" + details;
                    view.Click = () => SendAction(new Dictionary<string, object> {
                        ["action"] = "upgradeObject", ["objectId"] = id, ["expectedFromTier"] = tier });
                }
                else text += details;
            }
            view.Label.text = text;
            view.Rect.offsetMin = new Vector2(ListPadding, -row.Top - row.Height);
            view.Rect.offsetMax = new Vector2(-ListPadding, -row.Top);
            view.Rect.gameObject.SetActive(true);
        }

        private void SetScrollOffset(float offset)
        {
            float overflow = _list.rect.height - _scroll.viewport.rect.height;
            if (overflow <= 0f) return;
            _scroll.StopMovement();
            _scroll.verticalNormalizedPosition = 1f - Mathf.Clamp01(offset / overflow);
            UpdateVisibleRows();
        }

        private void ShowResidents()
        {
            if (_residentsHeader >= 0) SetScrollOffset(_rows[_residentsHeader].Top);
        }

        private bool SelectAdjacent(int index, int direction)
        {
            if (index < 0 || EventSystem.current == null) return false;
            for (int i = index + direction; i >= 0 && i < _rows.Count; i += direction)
            {
                var row = _rows[i];
                if (row.Kind != RowKind.Action) continue;
                float top = _list.anchoredPosition.y, height = _scroll.viewport.rect.height;
                if (row.Top < top) SetScrollOffset(row.Top);
                else if (row.Top + row.Height > top + height) SetScrollOffset(row.Top + row.Height - height);
                foreach (var view in _rowViews)
                    if (view.Index == i) { EventSystem.current.SetSelectedGameObject(view.Rect.gameObject); return true; }
                return false;
            }
            return false;
        }
    }
}
