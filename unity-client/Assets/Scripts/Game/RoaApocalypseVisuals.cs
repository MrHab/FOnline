using System.Collections.Generic;
using System.Linq;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Places pack art at its native world size on existing gameplay sockets.</summary>
    public static class RoaApocalypseVisuals
    {
        public const string ChildName = "PolygonApocalypse_Visual";

        public static GameObject CreateGrounded(Transform parent, GameObject prefab)
        {
            if (parent == null || prefab == null) return null;
            GameObject visual = Object.Instantiate(prefab, parent, false);
            visual.name = ChildName;
            foreach (Transform node in visual.GetComponentsInChildren<Transform>(true))
                node.gameObject.layer = parent.gameObject.layer;
            SetNativeWorldScale(visual.transform, prefab.transform.localScale);
            visual.AddComponent<RoaApocalypseNativeScale>().Configure(prefab.transform.localScale);
            foreach (Collider collider in visual.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
            foreach (Animator animator in visual.GetComponentsInChildren<Animator>(true)) animator.enabled = false;
            Bounds bounds = LocalBounds(parent, visual.GetComponentsInChildren<Renderer>(true));
            visual.transform.localPosition = new Vector3(-bounds.center.x, -bounds.min.y, -bounds.center.z);
            Bounds rendered = default;
            bool found = false;
            foreach (Renderer renderer in visual.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                if (!found) { rendered = renderer.bounds; found = true; }
                else rendered.Encapsulate(renderer.bounds);
            }
            if (found) visual.transform.position += Vector3.up * (parent.position.y - rendered.min.y);
            return visual;
        }

        public static GameObject AttachStatic(Transform original, GameObject prefab, float yaw = 0f,
            float pitch = 0f)
        {
            if (original == null || prefab == null || original.Find(ChildName) != null) return null;
            if (original.name.StartsWith("EnemyModel:") && pitch <= 0f)
            {
                string key = original.name.Substring("EnemyModel:".Length);
                if (key == "enemyGhoul" || key == "enemySuperMutant"
                    || key == "kromkaBurned" || key == "kromkaFold")
                {
                    var skin = original.gameObject.AddComponent<RoaApocalypseCharacterSkin>();
                    if (skin.Bind(prefab, original)) return original.gameObject;
                    Object.Destroy(skin);
                }
            }
            var legacy = new List<Renderer>();
            foreach (Renderer renderer in original.GetComponentsInChildren<Renderer>(true))
                if (renderer.enabled && (renderer is MeshRenderer || renderer is SkinnedMeshRenderer))
                    legacy.Add(renderer);
            if (legacy.Count == 0) return null;

            Bounds oldBounds = LocalBounds(original, legacy);
            GameObject replacement = Object.Instantiate(prefab, original, false);
            replacement.name = ChildName;
            foreach (Transform node in replacement.GetComponentsInChildren<Transform>(true))
                node.gameObject.layer = original.gameObject.layer;
            replacement.transform.localRotation = Quaternion.Euler(pitch, yaw, 0f);
            SetNativeWorldScale(replacement.transform, prefab.transform.localScale);
            replacement.AddComponent<RoaApocalypseNativeScale>().Configure(prefab.transform.localScale);
            foreach (Animator animator in replacement.GetComponentsInChildren<Animator>(true))
                animator.enabled = false;
            foreach (Collider collider in replacement.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;
            if (pitch > 0f)
                replacement.AddComponent<RoaApocalypseCreaturePose>().ApplyRestPose(original);
            var newRenderers = new List<Renderer>();
            foreach (Renderer renderer in replacement.GetComponentsInChildren<Renderer>(true))
                if (renderer.enabled && ActiveWithin(renderer.transform, replacement.transform))
                    newRenderers.Add(renderer);
            Bounds newBounds = LocalBounds(original, newRenderers);
            if (newBounds.size.sqrMagnitude < 0.000001f)
            {
                Object.Destroy(replacement);
                return null;
            }

            // Imported assets retain their authored scale. Only their position
            // changes to align with the existing world or gameplay socket.
            replacement.transform.localPosition = oldBounds.center - newBounds.center;
            foreach (Renderer renderer in legacy) renderer.enabled = false;
            return replacement;
        }

        // Mapped recovered environments whose authored gameplay roots may be scaled.
        // Imported visual dimensions stay those of the current mapped prefab;
        // source root TRS, collision boxes and visual ground/centre are retained.
        public static bool EnsureRecoveredMappedNativePose(Transform root, string model, string authoredPrefabKey = null, LocationObject source = null)
        {
            if (string.IsNullOrEmpty(model)) return false;
            if (root == null) throw new System.InvalidOperationException("Missing recovered mapped source root");
            Transform visual = root.Find(ChildName);
            // The absent child keeps the existing legacy path unchanged. The
            // native geometry capture still rejects a missing imported visual.
            if (visual == null) return false;
            GameObject prefab = RoaApocalypseModels.EnvironmentForSource(authoredPrefabKey, model);
            if (prefab == null) throw new System.InvalidOperationException("Missing recovered mapped imported prefab " + model);
            MeshFilter[] actual = visual.GetComponentsInChildren<MeshFilter>(true);
            MeshFilter[] expected = prefab.GetComponentsInChildren<MeshFilter>(true);
            if (actual.Length == 0 || actual.Length != expected.Length)
                throw new System.InvalidOperationException("Recovered imported mesh inventory differs " + model);
            foreach (MeshFilter part in actual)
            {
                string key = RecoveredPartKey(part.transform, visual);
                MeshFilter match = null;
                foreach (MeshFilter candidate in expected)
                    if (RecoveredPartKey(candidate.transform, prefab.transform) == key)
                    {
                        if (match != null) throw new System.InvalidOperationException("Duplicate mapped imported part " + model);
                        match = candidate;
                    }
                if (match == null || part.sharedMesh == null || part.sharedMesh != match.sharedMesh)
                    throw new System.InvalidOperationException("Recovered imported part/mesh differs " + model + "/" + key);
                Matrix4x4 a = ImportedPartMatrix(part.transform, visual);
                Matrix4x4 b = ImportedPartMatrix(match.transform, prefab.transform);
                for (int i = 0; i < 16; i++)
                    if (float.IsNaN(a[i]) || float.IsInfinity(a[i]) || float.IsNaN(b[i]) || float.IsInfinity(b[i]) || Mathf.Abs(a[i] - b[i]) > .00002f)
                        throw new System.InvalidOperationException("Recovered imported part matrix differs " + model + "/" + key);
            }
            var renderers = new List<Renderer>();
            foreach (Renderer renderer in visual.GetComponentsInChildren<Renderer>(true))
                if (renderer.enabled && ActiveWithin(renderer.transform, visual) && !renderer.forceRenderingOff)
                    renderers.Add(renderer);
            if (renderers.Count == 0)
            {
                if (!VerifiedSavedCistern(root, visual, source))
                    throw new System.InvalidOperationException("Recovered mapped visual is inactive " + model);
                // The authored imported visual remains disabled by the verified cistern
                // producer. Its mesh and child matrices were checked above; its
                // disabled Renderer bounds still define the old root's native pose.
                foreach (Renderer renderer in visual.GetComponentsInChildren<Renderer>(true))
                    if (!renderer.forceRenderingOff && ActiveWithin(renderer.transform, visual)) renderers.Add(renderer);
                if (renderers.Count == 0)
                    throw new System.InvalidOperationException("Verified cistern has no imported source bounds " + model);
            }
            Vector3 native = prefab.transform.localScale;
            if (Vector3.Distance(visual.lossyScale, native) < .00001f) return false;
            Bounds before = renderers[0].bounds;
            foreach (Renderer renderer in renderers) before.Encapsulate(renderer.bounds);
            SetNativeWorldScale(visual, native);
            Bounds after = renderers[0].bounds;
            foreach (Renderer renderer in renderers) after.Encapsulate(renderer.bounds);
            visual.position += new Vector3(before.center.x - after.center.x,
                before.min.y - after.min.y, before.center.z - after.center.z);
            return true;
        }

        // An authored small cistern intentionally turns off the old water-tank
        // renderers. Admit that one source-only state only when the saved replacement
        // is the exact resource/template assembly, including every native mesh.
        private static bool VerifiedSavedCistern(Transform root, Transform visual, LocationObject source)
        {
            if (!RoaWaterCistern.Supports(source) || source.Id == null) return false;
            string name = "SmallWaterCistern_" + source.Id;
            var matches = root.GetComponentsInChildren<RoaWaterCistern>(true)
                // Runtime Ensure retires the previous assembly immediately but
                // Unity destroys it at the end of the frame. Only the active
                // replacement is an owner during same-frame loading checks.
                .Where(c => c != null && c.gameObject.activeSelf
                    && c.transform.parent == root && c.name == name).ToArray();
            // A prepared neighbour has inactive scene roots by design. Validate
            // activity inside the saved assembly, independently of those owners.
            if (matches.Length != 1 ||
                matches[0].StableObjectId != source.Id) return false;
            Transform saved = matches[0].transform;
            // Ensure raises the child vertically in world space. A rotated
            // authored root therefore gives nonzero local X/Z despite exact
            // producer placement at the root's world X/Z.
            if (Mathf.Abs(saved.position.x - root.position.x) > .00002f ||
                Mathf.Abs(saved.position.z - root.position.z) > .00002f ||
                Quaternion.Angle(saved.localRotation, Quaternion.identity) > .0001f ||
                Vector3.Distance(saved.lossyScale, Vector3.one) > .00002f) return false;
            if (matches[0].SoilContacts == null || matches[0].SoilContacts.Length != 8) return false;
            var saddles = saved.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => f.transform.parent == saved &&
                    f.name.StartsWith("GroundedConcreteSaddle_", System.StringComparison.Ordinal)).ToArray();
            if (saddles.Length != 2 || saddles.Any(f => f.sharedMesh == null ||
                f.sharedMesh.vertexCount != 36 || f.sharedMesh.subMeshCount != 1 || f.sharedMesh.GetIndexCount(0) != 36 ||
                f.GetComponent<MeshRenderer>()?.enabled != true || !ActiveWithin(f.transform, saved))) return false;
            GameObject template = Resources.Load<GameObject>(RoaWaterCistern.ResourceKey);
            if (template == null || template.GetComponent<RoaWaterCistern>() == null) return false;
            MeshFilter[] expected = template.GetComponentsInChildren<MeshFilter>(true);
            MeshFilter[] actual = saved.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => !f.transform.name.StartsWith("GroundedConcreteSaddle_", System.StringComparison.Ordinal)).ToArray();
            if (expected.Length == 0 || actual.Length != expected.Length) return false;
            foreach (MeshFilter part in actual)
            {
                string key = RecoveredPartKey(part.transform, saved);
                var peers = expected.Where(f => RecoveredPartKey(f.transform, template.transform) == key).ToArray();
                if (peers.Length != 1 || part.sharedMesh == null || part.sharedMesh != peers[0].sharedMesh) return false;
                Matrix4x4 a = ImportedPartMatrix(part.transform, saved), b = ImportedPartMatrix(peers[0].transform, template.transform);
                for (int i = 0; i < 16; i++)
                    if (float.IsNaN(a[i]) || float.IsInfinity(a[i]) || Mathf.Abs(a[i] - b[i]) > .00002f) return false;
            }
            return visual.GetComponentsInChildren<Renderer>(true).All(r => !r.enabled);
        }

        // Compose the actual local chain in the imported root frame. Inverse
        // world-matrix multiplication loses translation precision for large
        // owning-root coordinates, even when the part IS the imported root.
        public static Matrix4x4 ImportedPartMatrix(Transform part, Transform root)
        {
            if (part == null || root == null) throw new System.InvalidOperationException("Missing imported part/root frame");
            Matrix4x4 result = Matrix4x4.identity;
            for (Transform at = part; at != root; at = at.parent)
            {
                if (at == null) throw new System.InvalidOperationException("Imported part leaves canonical visual root");
                result = Matrix4x4.TRS(at.localPosition, at.localRotation, at.localScale) * result;
            }
            return result;
        }

        private static string RecoveredPartKey(Transform node, Transform root)
        {
            var parts = new List<string>();
            while (node != root)
            {
                if (node == null) throw new System.InvalidOperationException("Recovered imported part leaves mapped root");
                parts.Add(node.name + "#" + node.GetSiblingIndex()); node = node.parent;
            }
            parts.Reverse(); return string.Join("/", parts);
        }
        public static void SetNativeWorldScale(Transform visual, Vector3 authoredScale)
        {
            if (visual == null || visual.parent == null) return;
            Vector3 inherited = visual.parent.lossyScale;
            visual.localScale = new Vector3(
                Mathf.Abs(inherited.x) > 0.0001f ? authoredScale.x / inherited.x : authoredScale.x,
                Mathf.Abs(inherited.y) > 0.0001f ? authoredScale.y / inherited.y : authoredScale.y,
                Mathf.Abs(inherited.z) > 0.0001f ? authoredScale.z / inherited.z : authoredScale.z);
        }

        private static bool ActiveWithin(Transform node, Transform root)
        {
            for (Transform item = node; item != null; item = item.parent)
            {
                if (!item.gameObject.activeSelf) return false;
                if (item == root) return true;
            }
            return false;
        }

        public static Bounds LocalBounds(Transform root, IEnumerable<Renderer> renderers)
        {
            Bounds bounds = default;
            bool found = false;
            foreach (Renderer renderer in renderers)
            {
                if (renderer.forceRenderingOff) continue;
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                Mesh mesh = filter != null ? filter.sharedMesh : null;
                Bounds source = renderer is SkinnedMeshRenderer skin
                    ? skin.sharedMesh != null ? skin.sharedMesh.bounds : skin.localBounds
                    : mesh != null ? mesh.bounds : renderer.localBounds;
                Matrix4x4 matrix = root.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                for (int x = 0; x < 2; x++)
                for (int y = 0; y < 2; y++)
                for (int z = 0; z < 2; z++)
                {
                    Vector3 point = matrix.MultiplyPoint3x4(new Vector3(
                        x == 0 ? source.min.x : source.max.x,
                        y == 0 ? source.min.y : source.max.y,
                        z == 0 ? source.min.z : source.max.z));
                    if (!found) { bounds = new Bounds(point, Vector3.zero); found = true; }
                    else bounds.Encapsulate(point);
                }
            }
            return bounds;
        }
    }

    /// <summary>Keeps runtime pack art at its authored size when a gameplay root resizes.</summary>
    public sealed class RoaApocalypseNativeScale : MonoBehaviour
    {
        [SerializeField] private Vector3 authoredScale = Vector3.one;

        public void Configure(Vector3 scale)
        {
            authoredScale = scale;
            EnsureNativeSize();
        }

        public void EnsureNativeSize()
        {
            if (transform.parent == null) return;
            if (Vector3.Distance(transform.lossyScale, authoredScale) < 0.0001f) return;
            RoaApocalypseVisuals.SetNativeWorldScale(transform, authoredScale);
        }

        private void LateUpdate() => EnsureNativeSize();
    }
}
