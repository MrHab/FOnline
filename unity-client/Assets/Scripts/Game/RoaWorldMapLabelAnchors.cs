using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Fixed map anchors: one cold terrain query per frame, camera projection stays live.</summary>
    public sealed class RoaWorldMapLabelAnchors
    {
        private readonly Dictionary<Vector2, Vector3> _anchors = new Dictionary<Vector2, Vector3>();
        private ulong _context;
        private bool _hasContext;
        private int _frame = int.MinValue;
        private int _queriesThisFrame;
        public int Count => _anchors.Count;
        public int HeightQueries { get; private set; }
        public int Invalidations { get; private set; }
        public int MaximumQueriesInFrame { get; private set; }

        public void SetContext(ulong context)
        {
            if (_hasContext && _context == context) return;
            _context = context; _hasContext = true; Invalidate();
        }

        public void Invalidate()
        {
            _anchors.Clear(); Invalidations++;
            // Keep the current frame's allocation budget across invalidation.
        }

        public bool TryGet(Vector2 point, int frame, Func<Vector2, Vector3> sample, out Vector3 world)
        {
            if (_anchors.TryGetValue(point, out world)) return true;
            if (_frame != frame) { _frame = frame; _queriesThisFrame = 0; }
            if (_queriesThisFrame >= 1) { world = default; return false; }
            _queriesThisFrame++; HeightQueries++;
            MaximumQueriesInFrame = Mathf.Max(MaximumQueriesInFrame, _queriesThisFrame);
            world = sample(point);
            if (float.IsNaN(world.x) || float.IsNaN(world.y) || float.IsNaN(world.z)
                || float.IsInfinity(world.x) || float.IsInfinity(world.y) || float.IsInfinity(world.z))
                throw new InvalidOperationException("Nonfinite world map label anchor");
            _anchors.Add(point, world);
            return true;
        }
    }
}
