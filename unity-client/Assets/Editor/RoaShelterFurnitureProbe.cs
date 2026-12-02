using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaShelterFurnitureProbe
    {
        [MenuItem("Realm of Ashes/Probe/Shelter furniture")]
        public static void Run()
        {
            var catalog = JObject.Parse(File.ReadAllText(Path.Combine(Application.dataPath, "../../data/kromka/base-building.json")));
            var create = typeof(RoaPersonalBaseCanvas).GetMethod("CreateBaseObject", BindingFlags.NonPublic | BindingFlags.Static);
            foreach (var row in catalog["objects"].Children<JObject>().Where(p => p["personalPrefab"] != null))
            {
                string id = row.Value<string>("id");
                var prefab = Resources.Load<GameObject>("RealmOfAshes/PersonalBase/" + row.Value<string>("personalPrefab"));
                if (prefab == null) throw new InvalidDataException("Missing shelter prefab for " + id);
                foreach (bool preview in new[] { false, true })
                {
                    var view = (GameObject)create.Invoke(null, new object[] { row, preview });
                    try
                    {
                        var renderers = view.GetComponentsInChildren<MeshRenderer>();
                        if (renderers.Length == 0 || renderers.Any(r => !r.GetComponent<MeshFilter>().sharedMesh || !r.sharedMaterial))
                            throw new InvalidDataException("Missing native mesh or material for " + id);
                        // Only this explicitly authored, low ground child may extend
                        // past a workstation's physical placement rectangle.
                        var ground = renderers.Where(r => id == "tool_bench"
                            && r.name == "GroundBlend_WorkbenchUse").ToArray();
                        if (ground.Length > 1 || renderers.Any(r => r.name.StartsWith("GroundBlend", StringComparison.Ordinal)
                            && !ground.Contains(r)))
                            throw new InvalidDataException("Unexpected ground dressing for " + id);
                        var physical = renderers.Except(ground).ToArray();
                        if (physical.Length == 0)
                            throw new InvalidDataException("Missing physical furniture for " + id);
                        foreach (var detail in ground)
                        {
                            var parent = detail.transform.parent;
                            if (parent == null || parent.GetComponent<MeshRenderer>() == null
                                || detail.sharedMaterial != parent.GetComponent<MeshRenderer>().sharedMaterial
                                || detail.GetComponent<MeshFilter>().sharedMesh.name != "ShelterToolBenchGroundBlend"
                                || detail.GetComponents<Component>().Any(c => !(c is Transform)
                                    && !(c is MeshFilter) && !(c is MeshRenderer)))
                                throw new InvalidDataException("Unexpected ground components/material for " + id);
                        }
                        var box = view.GetComponent<BoxCollider>();
                        if (preview == (box != null)) throw new InvalidDataException("Unexpected placement collider for " + id);
                        for (int yaw = 0; yaw < 360; yaw += 90)
                        {
                            view.transform.rotation = Quaternion.Euler(0, yaw, 0);
                            Physics.SyncTransforms();
                            Bounds bounds = physical[0].bounds;
                            foreach (var renderer in physical.Skip(1)) bounds.Encapsulate(renderer.bounds);
                            float width = (float)row["size"][yaw % 180 == 0 ? 0 : 1];
                            float depth = (float)row["size"][yaw % 180 == 0 ? 1 : 0];
                            const float tolerance = 0.001f;
                            if (Mathf.Abs(bounds.center.x) + bounds.extents.x > width / 2 + tolerance
                                || Mathf.Abs(bounds.center.z) + bounds.extents.z > depth / 2 + tolerance)
                                throw new InvalidDataException(id + " extends outside its placement footprint at yaw " + yaw);
                            foreach (var detail in ground)
                            {
                                Bounds dressing = detail.bounds;
                                float groundWidth = yaw % 180 == 0 ? 2.5f : 2.7f;
                                float groundDepth = yaw % 180 == 0 ? 2.7f : 2.5f;
                                if (Mathf.Abs(dressing.center.x) + dressing.extents.x > groundWidth / 2 + tolerance
                                    || Mathf.Abs(dressing.center.z) + dressing.extents.z > groundDepth / 2 + tolerance
                                    || dressing.min.y < 0.01f - tolerance || dressing.max.y > 0.055f + tolerance
                                    || Mathf.Abs(bounds.center.x) > tolerance || Mathf.Abs(bounds.center.z) > tolerance
                                    || Mathf.Abs(bounds.min.y) > tolerance)
                                    throw new InvalidDataException("Ground dressing changed body grounding or exceeded its envelope at yaw " + yaw);
                            }
                            if (id == "bed_fold" && ((new Vector2(bounds.size.x - width, bounds.size.z - depth)).magnitude > tolerance
                                || (box != null && ((box.bounds.min - bounds.min).magnitude > tolerance
                                    || (box.bounds.max - bounds.max).magnitude > tolerance))))
                                throw new InvalidDataException("Bed frame, placement guide and collider differ at yaw " + yaw);
                        }
                    }
                    finally { UnityEngine.Object.DestroyImmediate(view); }
                }
            }
            Debug.Log("[ROA PROBE] Shelter furniture meshes, placement and collisions OK");
        }
    }
}
