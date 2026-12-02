using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Dense low-quality crowds keep readable labels, without moving labels off their actors.</summary>
    public sealed class RoaNameplateCrowdLayout : IComparer<RoaActorNameplates.Entry>
    {
        readonly List<Rect> _occupied=new List<Rect>(64);
        Vector3 _origin;
        string _hover;
        bool _enabled;
        public int Shown { get; private set; }
        public int Suppressed { get; private set; }
        public bool ReducedCrowd => _enabled;
        bool Focused(RoaActorNameplates.Entry entry) => entry.IsSelf || !string.IsNullOrEmpty(_hover)
            && entry.Key!=null && (entry.Key.Length==_hover.Length+7 && entry.Key.StartsWith("player:",StringComparison.Ordinal)
                || entry.Key.Length==_hover.Length+4 && entry.Key.StartsWith("npc:",StringComparison.Ordinal))
            && entry.Key.EndsWith(_hover,StringComparison.Ordinal);
        public bool IsFocus(RoaActorNameplates.Entry entry) => Focused(entry);
        // Focus reserves space first, but renders last over other required NPC
        // labels. Selection priority and painter order are different concerns.
        int Priority(RoaActorNameplates.Entry entry) => Focused(entry)?(entry.IsSelf?2:3):!entry.IsPlayer?0:1;
        public int Compare(RoaActorNameplates.Entry a,RoaActorNameplates.Entry b)
        {
            int priority=Priority(a).CompareTo(Priority(b));if(priority!=0)return priority;
            int distance=(a.World-_origin).sqrMagnitude.CompareTo((b.World-_origin).sqrMagnitude);
            return distance!=0?distance:string.CompareOrdinal(a.Key,b.Key);
        }
        public void Begin(List<RoaActorNameplates.Entry> entries,Vector3 origin,string hoveredId,bool reduced)
        {
            _occupied.Clear();Shown=Suppressed=0;_origin=origin;_hover=hoveredId;
            _enabled=reduced&&entries.Count>32;
            if(_enabled)entries.Sort(this);
        }
        public bool Place(RoaActorNameplates.Entry entry,Rect footprint)
        {
            // Self, pointer target and NPC services/combat information remain
            // available even when another actor occupies the same screen area.
            if(_enabled && entry.IsPlayer && !Focused(entry))
                foreach(Rect occupied in _occupied)if(occupied.Overlaps(footprint))
                {Suppressed++;return false;}
            if(_enabled)_occupied.Add(footprint);
            Shown++;return true;
        }
        public void ReserveFocus(Rect footprint){if(_enabled)_occupied.Add(footprint);}
    }
}
