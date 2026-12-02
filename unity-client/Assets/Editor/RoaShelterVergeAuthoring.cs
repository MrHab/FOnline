using System;
using System.Linq;
using Kromka.Authoring;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Kromka.EditorTools
{
    public static class RoaShelterVergeAuthoring
    {
        public static void Apply(Renderer ground)
        {
            if (ground == null || ground.transform.parent == null)
                throw new InvalidOperationException("The shelter verge requires the authored ground.");
            const string folder = "Assets/Art/Kromka/PreparedGround/personalBase/";
            Bounds floor = ground.bounds;
            string meshFile = Mathf.Min(floor.extents.x, floor.extents.z) >= 35f
                ? "YardVerge.asset" : "YardVergeCompact.asset";
            var sections = AssetDatabase.LoadAllAssetsAtPath(folder + meshFile).OfType<Mesh>().ToArray();
            var material = AssetDatabase.LoadAssetAtPath<Material>(folder + "YardVerge.mat");
            if (sections.Length != 8 || material == null)
                throw new InvalidOperationException("Missing baked shelter verge mesh or material.");

            const string name = "YardVerge";
            Transform parent = ground.transform.parent;
            Transform existing = parent.Find(name);
            var verge = existing != null ? existing.gameObject : new GameObject(name);
            verge.transform.SetParent(parent, false);
            verge.transform.SetPositionAndRotation(new Vector3(floor.center.x, floor.max.y, floor.center.z), Quaternion.identity);
            verge.transform.localScale = Vector3.one;
            // Each section has its own renderer so the camera can cull distant banks.
            // The terrain marker also covers the child renderers during roof cutaway.
            if (!verge.TryGetComponent(out KromkaPlacedObjectAuthoring surface))
                surface = verge.AddComponent<KromkaPlacedObjectAuthoring>();
            surface.Configure("personalBase-verge", "ground", "terrain", new[] { "keep-visible-surface" },
                false, false, false);
            foreach (Mesh section in sections)
            {
                var part = verge;
                if (!AssetDatabase.IsMainAsset(section))
                {
                    var child = verge.transform.Find(section.name);
                    part = child ? child.gameObject : new GameObject(section.name);
                    part.transform.SetParent(verge.transform, false);
                }
                if (!part.TryGetComponent(out MeshFilter filter)) filter = part.AddComponent<MeshFilter>();
                if (!part.TryGetComponent(out MeshRenderer renderer)) renderer = part.AddComponent<MeshRenderer>();
                filter.sharedMesh = section;
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = true;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                EditorUtility.SetDirty(part);
            }

            var ring = AssetDatabase.LoadAssetAtPath<Mesh>(folder + "YardBackdrop.asset");
            if (ring == null) throw new InvalidOperationException("Missing shelter backdrop mesh.");
            var existingBackdrop = ground.transform.Find(RoaLocalTerrain.YardBackdropName);
            var backdrop = existingBackdrop != null ? existingBackdrop.gameObject : new GameObject(RoaLocalTerrain.YardBackdropName);
            backdrop.transform.SetParent(ground.transform, false);
            backdrop.transform.localPosition = Vector3.zero;
            backdrop.transform.localRotation = Quaternion.identity;
            backdrop.transform.localScale = Vector3.one;
            if (!backdrop.TryGetComponent(out MeshFilter ringFilter)) ringFilter = backdrop.AddComponent<MeshFilter>();
            if (!backdrop.TryGetComponent(out MeshRenderer ringRenderer)) ringRenderer = backdrop.AddComponent<MeshRenderer>();
            if (!backdrop.TryGetComponent(out KromkaPlacedObjectAuthoring ringSurface))
                ringSurface = backdrop.AddComponent<KromkaPlacedObjectAuthoring>();
            ringSurface.Configure("personalBase-backdrop", "ground", "terrain", new[] { "keep-visible-surface" },
                false, false, false);
            ringFilter.sharedMesh = ring;
            ringRenderer.sharedMaterial = ground.sharedMaterial;
            ringRenderer.shadowCastingMode = ShadowCastingMode.Off;
            ringRenderer.receiveShadows = true;
            ringRenderer.lightProbeUsage = ground.lightProbeUsage;
            ringRenderer.reflectionProbeUsage = ground.reflectionProbeUsage;
            ringRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            EditorUtility.SetDirty(backdrop);
        }
    }
}
