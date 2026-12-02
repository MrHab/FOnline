using System;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    internal sealed class RoaPersonalBaseRowButton : Button
    {
        internal int BindingVersion;
        internal Func<int, bool> NavigateList;
        private int _pressedVersion, _pointerId;

        public override void OnPointerDown(PointerEventData eventData)
        {
            _pressedVersion = BindingVersion;
            _pointerId = eventData.pointerId;
            base.OnPointerDown(eventData);
        }

        public override void OnPointerClick(PointerEventData eventData)
        {
            if (_pointerId == eventData.pointerId && _pressedVersion == BindingVersion)
                base.OnPointerClick(eventData);
        }

        public override void OnMove(AxisEventData eventData)
        {
            int direction = eventData.moveDir == MoveDirection.Down ? 1 : eventData.moveDir == MoveDirection.Up ? -1 : 0;
            if (direction == 0 || NavigateList?.Invoke(direction) != true) base.OnMove(eventData);
        }
    }
}
