using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Net
{
    /// <summary>One pending absolute transform per actor while the render thread is busy.</summary>
    public sealed class RoaPlayerFrameInbox
    {
        private readonly object _lock = new object();
        private Dictionary<string, JArray> _rows = new Dictionary<string, JArray>();
        private string _roomId;
        private bool _scheduled;

        public bool Offer(string roomId, JArray players)
        {
            if (players == null || string.IsNullOrEmpty(roomId)) return false;
            lock (_lock)
            {
                if (_roomId != roomId) { _roomId = roomId; _rows.Clear(); }
                foreach (JToken token in players)
                {
                    if (!(token is JArray row) || row.Count != 8) continue;
                    string id = row[0].Value<string>(); if (string.IsNullOrEmpty(id)) continue;
                    if (_rows.TryGetValue(id, out JArray previous) && row[1].Value<long>() != 0
                        && row[1].Value<long>() < previous[1].Value<long>()) continue;
                    _rows[id] = row;
                }
                if (_scheduled || _rows.Count == 0) return false;
                _scheduled = true; return true;
            }
        }

        public List<JArray> Take(out string roomId)
        {
            lock (_lock)
            {
                roomId = _roomId; var rows = new List<JArray>(_rows.Values);
                _rows.Clear(); _scheduled = false; return rows;
            }
        }
    }
}
