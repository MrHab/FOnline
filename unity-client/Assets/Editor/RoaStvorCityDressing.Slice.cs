#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Kromka.EditorTools;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorCityDressing
    {
        /// <summary>The site builder's body-height occupancy slice, queried in the explicit scene.
        /// No implicit InstantiatePrefab, active-scene switch, source modification or slice cache.</summary>
        internal static List<KromkaSiteBuilder.Box> SliceNativeInScene(GameObject root, Collider[] native, float groundOffset)
        {
            Physics.SyncTransforms();
            var physics = root.scene.GetPhysicsScene(); Need(physics.IsValid(), "Preview scene has no valid native physics scene");
            var nativeSet = new HashSet<Collider>(native); var corners = new List<Vector3>();
            foreach (var collider in native) for (int i = 0; i < 8; i++)
            {
                var b = collider.bounds;
                corners.Add(root.transform.InverseTransformPoint(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            }
            var bounds = BoundsOf(corners);
            List<KromkaSiteBuilder.Box> Sample(float cell)
            {
                int nx = Mathf.Max(1, Mathf.CeilToInt(bounds.size.x / cell)), nz = Mathf.Max(1, Mathf.CeilToInt(bounds.size.z / cell));
                float minX = bounds.center.x - nx * cell / 2, minZ = bounds.center.z - nz * cell / 2;
                var occupied = new bool[nx, nz]; var used = new bool[nx, nz]; var results = new Collider[128];
                float centreY = groundOffset + .975f - root.transform.position.y;
                for (int x = 0; x < nx; x++) for (int z = 0; z < nz; z++)
                {
                    var centre = root.transform.TransformPoint(new Vector3(minX + (x + .5f) * cell, centreY, minZ + (z + .5f) * cell));
                    int count;
                    while (true)
                    {
                        count = physics.OverlapBox(centre, new Vector3(cell * .49f, .775f, cell * .49f), results, root.transform.rotation, ~0, QueryTriggerInteraction.Ignore);
                        if (count < results.Length) break;
                        Need(results.Length < 4096, "Native walking slice overlap buffer exhausted"); results = new Collider[results.Length * 2];
                    }
                    for (int hit = 0; hit < count; hit++) if (nativeSet.Contains(results[hit])) { occupied[x, z] = true; break; }
                }
                var boxes = new List<KromkaSiteBuilder.Box>();
                for (int z = 0; z < nz; z++) for (int x = 0; x < nx; x++)
                {
                    if (!occupied[x, z] || used[x, z]) continue;
                    int width = 1; while (x + width < nx && occupied[x + width, z] && !used[x + width, z]) width++;
                    int depth = 1; bool grow = true;
                    while (grow && z + depth < nz)
                    { for (int j = 0; j < width; j++) if (!occupied[x + j, z + depth] || used[x + j, z + depth]) { grow = false; break; } if (grow) depth++; }
                    for (int dx = 0; dx < width; dx++) for (int dz = 0; dz < depth; dz++) used[x + dx, z + dz] = true;
                    boxes.Add(new KromkaSiteBuilder.Box { Center = new Vector3((float)Math.Round(minX + (x + width * .5f) * cell, 3), (float)Math.Round(centreY, 3), (float)Math.Round(minZ + (z + depth * .5f) * cell, 3)), Size = new Vector3(width * cell, 1.55f, depth * cell) });
                }
                return boxes;
            }
            var slice = Sample(.25f); if (slice.Count > 48) slice = Sample(.5f); return slice;
        }
    }
}
#endif
