using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Instance-owned physical parts; imported prefabs are never mutated.</summary>
    public sealed class RoaWeaponModificationVisual : MonoBehaviour
    {
        private string _signature;
        private readonly List<GameObject> _parts = new List<GameObject>();
        private readonly Dictionary<Renderer, bool> _hidden = new Dictionary<Renderer, bool>();
        public IReadOnlyList<GameObject> Parts => _parts;
        public Transform Muzzle { get; private set; }
        public Transform SupportGrip { get; private set; }

        public bool Apply(string itemId, JObject mods)
        {
            JObject profile = RoaWeaponModificationData.ProfileFor(itemId);
            string signature = itemId + ":" + (mods?.ToString(Formatting.None) ?? "{}");
            if (signature == _signature) return false;
            _signature = signature;
            foreach (var row in _hidden) if (row.Key != null) row.Key.forceRenderingOff = row.Value;
            _hidden.Clear();
            foreach (GameObject part in _parts)
                if (part != null)
                {
                    foreach (Renderer renderer in part.GetComponentsInChildren<Renderer>(true)) renderer.forceRenderingOff = true;
                    part.SetActive(false); if (Application.isPlaying) Destroy(part); else DestroyImmediate(part);
                }
            _parts.Clear();
            Muzzle = null;
            SupportGrip = null;
            if (profile == null || mods == null) return true;
            GameObject weaponPrefab = RoaApocalypseModels.Weapon(itemId);
            foreach (JProperty row in mods.Properties())
            {
                string id = row.Value.ToString();
                JObject placement = profile["placements"]?[id] as JObject;
                var definition = RoaWeaponModificationData.Find(id);
                var asset = RoaWeaponModificationModels.Find(id);
                if (placement == null || definition?.Slot != row.Name || asset?.prefab == null) continue;
                Transform source = string.IsNullOrEmpty(asset.nodePath) ? asset.prefab.transform
                    : asset.prefab.transform.Find(asset.nodePath);
                if (source == null) continue;
                string parentPath = placement["parentPath"]?.ToString();
                Transform parent = string.IsNullOrEmpty(parentPath) ? transform : transform.Find(parentPath);
                Transform authoredParent = string.IsNullOrEmpty(parentPath) ? weaponPrefab?.transform
                    : weaponPrefab?.transform.Find(parentPath);
                if (parent == null || authoredParent == null) continue;
                foreach (string hiddenPath in placement["hide"].ToObject<string[]>())
                {
                    Transform hidden = transform.Find(hiddenPath);
                    if (hidden == null) continue;
                    foreach (Renderer renderer in hidden.GetComponentsInChildren<Renderer>(true))
                    {
                        if (_hidden.ContainsKey(renderer)) continue;
                        _hidden[renderer] = renderer.forceRenderingOff;
                        renderer.forceRenderingOff = true;
                    }
                }
                GameObject part = Instantiate(source.gameObject, parent, false);
                part.name = "WeaponMod_" + id + "_" + source.name;
                Matrix4x4 bind = weaponPrefab.transform.worldToLocalMatrix * authoredParent.localToWorldMatrix;
                part.transform.localPosition = bind.inverse.MultiplyPoint3x4(Vector(placement["position"]));
                part.transform.localRotation = Quaternion.Inverse(bind.rotation) * Quaternion.Euler(Vector(placement["rotation"]));
                part.transform.localScale = source.localScale;
                foreach (Transform node in part.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = gameObject.layer;
                foreach (Collider collider in part.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                foreach (Animator animator in part.GetComponentsInChildren<Animator>(true)) animator.enabled = false;
                _parts.Add(part);
                if (row.Name == "barrel" && id != "barrel_accelerator")
                {
                    Bounds bounds = RoaApocalypseVisuals.LocalBounds(part.transform,
                        part.GetComponentsInChildren<Renderer>(true));
                    Muzzle = new GameObject("WeaponModification_Muzzle").transform;
                    Muzzle.SetParent(part.transform, false);
                    Muzzle.localPosition = new Vector3(bounds.center.x, bounds.center.y, bounds.max.z);
                }
                if (row.Name == "forend")
                {
                    Bounds bounds = RoaApocalypseVisuals.LocalBounds(part.transform,
                        part.GetComponentsInChildren<Renderer>(true));
                    SupportGrip = new GameObject("WeaponModification_SupportGrip").transform;
                    SupportGrip.SetParent(part.transform, false);
                    SupportGrip.localPosition = bounds.center + new Vector3(-0.04f, -0.04f, -0.015f);
                }
            }
            var gate = GetComponentInParent<RoaVisibilityGate>();
            if (gate != null) { gate.Invalidate(); gate.SetVisible(gate.IsVisible); }
            return true;
        }

        private static Vector3 Vector(JToken row) => new Vector3(row[0].ToObject<float>(),
            row[1].ToObject<float>(), row[2].ToObject<float>());
    }
}
