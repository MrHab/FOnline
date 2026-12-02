#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldMap3D
    {
        /// <summary>Editor production producer: same sampled operations with bounded cooperative yields.</summary>
        public IEnumerator CreateStaticOverlayIncrementallyForAuthoring(Vector2Int[] cells, float zoneKm, Action<RoaWorldMapStaticOverlay> complete)
        {
            if (Application.isPlaying || _root == null || cells == null || cells.Length == 0 || complete == null)
                throw new InvalidOperationException("An Edit-mode saved map is required.");
            if (_staticOverlaySources == null) _staticOverlaySources = new StaticOverlaySources(this);
            if (!_staticOverlaySources.TryFingerprint(this, false, out string fingerprint))
                throw new InvalidOperationException("Static overlay sources cannot bind to the published exact height catalog.");
            var vertices = new List<Vector3>(); var indices = new List<int>(); var output = new List<RoaWorldMapStaticOverlay.Cell>();
            var all = new Dictionary<int, JObject>();
            foreach (var at in cells) all[at.x * 1000 + at.y] = new JObject { ["col"] = at.x, ["row"] = at.y };
            var budget = new OverlayBuildBudget(this, _zonesBuildGeneration);
            var sample = new RoaWorldMapHeightCache.HeightSample();
            RoaWorldMapStaticOverlay.Block Save(MeshBuilder builder)
            {
                var block = new RoaWorldMapStaticOverlay.Block { VertexStart = vertices.Count, VertexCount = builder.Vertices.Count,
                    IndexStart = indices.Count, IndexCount = builder.Triangles.Count };
                vertices.AddRange(builder.Vertices); indices.AddRange(builder.Triangles); return block;
            }
            char[] sides = { 'n', 'w', 'e', 's' };
            foreach (var at in cells)
            {
                if (budget.Cancelled) yield break;
                var cell = new RoaWorldMapStaticOverlay.Cell { Col = at.x, Row = at.y,
                    Closed = new RoaWorldMapStaticOverlay.Block[4], Open = new RoaWorldMapStaticOverlay.Block[4] };
                var fill = new MeshBuilder();
                yield return AddDrapedCellIncrementally(fill, new Vector2(at.x * zoneKm, at.y * zoneKm), zoneKm, Color.white, FillLift, budget, sample);
                if (budget.Cancelled || sample.Cancelled) yield break;
                cell.Fill = Save(fill);
                for (int side = 0; side < sides.Length; side++)
                {
                    var closed = new MeshBuilder(); var zone = new JObject { ["col"] = at.x, ["row"] = at.y, ["gates"] = "" };
                    yield return AddEdgeIncrementally(closed, zone, all, at.x, at.y, sides[side], zoneKm, budget, sample);
                    if (budget.Cancelled || sample.Cancelled) yield break;
                    cell.Closed[side] = Save(closed);
                    var opened = new MeshBuilder(); zone["gates"] = sides[side].ToString();
                    RoaWorldMapRoute.Step(at.x, at.y, sides[side], out int nc, out int nr);
                    var adjacent = new Dictionary<int, JObject>(all); adjacent[nc * 1000 + nr] = new JObject();
                    yield return AddEdgeIncrementally(opened, zone, adjacent, at.x, at.y, sides[side], zoneKm, budget, sample);
                    if (budget.Cancelled || sample.Cancelled) yield break;
                    cell.Open[side] = Save(opened);
                }
                output.Add(cell); yield return null; budget.Restart();
            }
            if (budget.Cancelled) yield break;
            var asset = ScriptableObject.CreateInstance<RoaWorldMapStaticOverlay>();
            asset.WorldWidth = _widthKm; asset.WorldHeight = _heightKm; asset.ZoneKm = zoneKm; asset.Mobile = _mobile;
            asset.SourceFingerprint = fingerprint; asset.Cells = output.ToArray(); asset.Vertices = vertices.ToArray(); asset.Indices = indices.ToArray();
            complete(asset);
        }
    }
}
#endif
