using System;
using RealmOfAshes.World;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Rebuild only authored terrain meshes. Keep the canonical import as the
    // immutable source of XZ, topology, UVs, colors and material slots.
    internal static class RoaWorldReliefBackground
    {
        public static Mesh Project(Mesh canonical, Transform mesh, Transform map, RoaGlobalMapRelief relief, float offset = 0f, RoaNaturalBanks.Catalog banks = null)
        {
            if (canonical == null || mesh == null || map == null || relief == null || !relief.Ready)
                throw new InvalidOperationException("Shared world background requires its canonical mesh, frame and relief");
            var copy = Object.Instantiate(canonical);
            copy.name = canonical.name + "_SharedGeography";
            var vertices = canonical.vertices;
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 point = map.InverseTransformPoint(mesh.TransformPoint(vertices[i]));
                Vector2 mapped=new Vector2(point.x * 10f + relief.WidthPoints / 2f,relief.HeightPoints / 2f - point.z * 10f);
                Vector2 source = RoaSectorSurface.SourcePoint(mapped);
                float raw=relief.HeightAt(source.x, source.y);
                point.y = (banks==null?raw:RoaNaturalBanks.HeightAt(banks,mapped,raw)) + offset;
                if (float.IsNaN(point.y) || float.IsInfinity(point.y))
                {
                    Object.DestroyImmediate(copy);
                    throw new InvalidOperationException("Nonfinite shared world background height");
                }
                vertices[i] = mesh.InverseTransformPoint(map.TransformPoint(point));
            }
            copy.vertices = vertices;
            copy.RecalculateBounds(); copy.RecalculateNormals();
            if (copy.uv.Length == vertices.Length) copy.RecalculateTangents();
            return copy;
        }
    }
}
