using System.Collections.Generic;
using Kromka.Authoring;
using UnityEngine;

namespace RealmOfAshes.World
{
    // These authored raid earthworks use the exact saved ground triangles.
    // The depression belongs to RoomSurfaces; this is its soil and debris skin.
    public sealed class RoaRoomEarthworkShape : MonoBehaviour
    {
        public float Radius = 6.1f;
        public float EntranceHalfX = 2.2f;
        public float EntranceHalfZ = 1.55f;
        public Vector2 EntranceOffset;

        public static void Bind(string locationId, Renderer ground, Material soil, List<Object> owned)
        {
            if (RoaRoomSurface.Find(locationId) == null) return;
            var filter = ground.GetComponent<MeshFilter>();
            if (filter?.sharedMesh == null || soil == null) return;
            Mesh source = filter.sharedMesh;
            Vector3[] vertices = source.vertices; int[] triangles = source.triangles;
            Vector2[] uv = source.uv;
            foreach (var shape in ground.transform.root.GetComponentsInChildren<RoaRoomEarthworkShape>(true))
            {
                var marker = shape.GetComponentInParent<KromkaPlacedObjectAuthoring>();
                if (marker == null) continue;
                Vector3 centre = shape.transform.position;
                var outer = new List<int>(); var inner = new List<int>();
                for (int i = 0; i < triangles.Length; i += 3)
                {
                    Vector3 p = ground.transform.TransformPoint((vertices[triangles[i]] + vertices[triangles[i + 1]] + vertices[triangles[i + 2]]) / 3f);
                    float dx = p.x - centre.x, dz = p.z - centre.z;
                    float angle = Mathf.Atan2(dz, dx);
                    float r = Mathf.Sqrt(dx * dx + dz * dz);
                    float rim = shape.Radius + .16f * Mathf.Sin(angle * 2f) + .09f * Mathf.Sin(angle * 3f + 1f);
                    if (r > rim) continue;
                    float entrance = Mathf.Sqrt(Mathf.Pow((dx-shape.EntranceOffset.x)/shape.EntranceHalfX,2)
                        +Mathf.Pow((dz-shape.EntranceOffset.y)/shape.EntranceHalfZ,2));
                    var target = entrance < 1f + .035f*Mathf.Sin(angle*3f) ? inner : outer;
                    target.Add(triangles[i]); target.Add(triangles[i + 1]); target.Add(triangles[i + 2]);
                }
                Replace("RoomEarthworkSoil", outer, false);
                Replace("RoomEarthworkDarkEntrance", inner, true);
                foreach (Transform child in shape.transform)
                {
                    if (!child.name.StartsWith("EarthworkDebris", System.StringComparison.Ordinal)) continue;
                    Vector3 p = child.position;
                    p.y = RoaRoomSurface.GroundHeightAt(p.x, p.z) - .05f - .025f + (child.name.Contains("Cable") ? .04f : 0f);
                    child.position = p;
                }

                void Replace(string name, List<int> indices, bool dark)
                {
                    Transform child = shape.transform.Find(name);
                    if (child == null || indices.Count == 0) throw new System.InvalidOperationException("Room earthwork skin missing " + marker.StableObjectId + "/" + name);
                    var used = new Dictionary<int, int>(); var points = new List<Vector3>();
                    var mapped = new List<Vector2>(); var result = new int[indices.Count];
                    for (int i = 0; i < indices.Count; i++)
                    {
                        int sourceIndex = indices[i];
                        if (!used.TryGetValue(sourceIndex, out int local))
                        {
                            local = points.Count; used.Add(sourceIndex, local);
                            Vector3 p = ground.transform.TransformPoint(vertices[sourceIndex]) + Vector3.up * .014f;
                            points.Add(child.InverseTransformPoint(p)); mapped.Add(uv[sourceIndex]);
                        }
                        result[i] = local;
                    }
                    var mesh = new Mesh { name = name + "_GroundMatched_" + marker.StableObjectId };
                    mesh.SetVertices(points); mesh.SetUVs(0, mapped); mesh.triangles = result;
                    mesh.RecalculateNormals(); mesh.RecalculateBounds();
                    child.GetComponent<MeshFilter>().sharedMesh = mesh; owned.Add(mesh);
                    var material = new Material(soil) { name = "RoomNestSoil:" + marker.StableObjectId + ":" + name };
                    if (dark && material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", new Color(.57f, .55f, .5f, 1f));
                    child.GetComponent<MeshRenderer>().sharedMaterial = material; owned.Add(material);
                }
            }
        }
    }
}
