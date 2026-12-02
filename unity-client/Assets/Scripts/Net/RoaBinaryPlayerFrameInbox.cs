using System.Collections.Generic;

namespace RealmOfAshes.Net
{
    // The normal binary receive path keeps numeric structs through the render
    // thread handoff. It never creates a JSON token tree for every actor/frame.
    public sealed class RoaBinaryPlayerFrameInbox
    {
        private readonly object _lock = new object();
        private readonly Dictionary<long, RoaPlayerFrameBinary.Row> _rows = new Dictionary<long, RoaPlayerFrameBinary.Row>();
        private string _room;
        private bool _scheduled;
        public bool Offer(RoaPlayerFrameBinary.Frame frame)
        {
            lock (_lock)
            {
                if (_room != frame.RoomId) { _room = frame.RoomId; _rows.Clear(); }
                for(int i=0;i<frame.Count;i++)
                {
                    var row=frame.Rows[i];
                    if (_rows.TryGetValue(row.Key, out var previous) && row.Seq < previous.Seq) continue;
                    _rows[row.Key] = row;
                }
                if (_scheduled || _rows.Count == 0) return false;
                _scheduled = true; return true;
            }
        }
        public RoaPlayerFrameBinary.Row[] Take(out string room)
        {
            lock (_lock)
            {
                room = _room;
                var rows = new RoaPlayerFrameBinary.Row[_rows.Count]; _rows.Values.CopyTo(rows, 0);
                _rows.Clear(); _scheduled = false; return rows;
            }
        }
        /// <summary>Copies into the render thread's reusable buffer under the producer lock.</summary>
        public void Take(List<RoaPlayerFrameBinary.Row> destination,out string room)
        {
            lock(_lock)
            {
                room=_room;destination.Clear();
                foreach(var row in _rows.Values)destination.Add(row);
                _rows.Clear();_scheduled=false;
            }
        }
    }
}
