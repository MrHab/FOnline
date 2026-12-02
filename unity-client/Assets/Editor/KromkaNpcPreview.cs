#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Scene NPCs use the actual game character, native outfit and held-weapon pipeline.</summary>
    [InitializeOnLoad]
    internal static class KromkaNpcPreview
    {
        internal const string PreviewName = "Облик (только в редакторе)";
        private const HideFlags PreviewFlags = HideFlags.DontSave | HideFlags.NotEditable;
        private sealed class Preview
        {
            public GameObject Holder;
            public string Key;
            public RoaCharacterView View;
            public Task Loading;
            public float Phase;
            public string Error;
        }
        private static readonly Dictionary<KromkaNpcAuthoring, Preview> Previews = new Dictionary<KromkaNpcAuthoring, Preview>();
        private static double _nextFrame;
        private static int _auditSuspensions;

        // Geometry audits compare saved authoring, while the temporary display
        // loads asynchronously and samples idle at live Editor time. Remove only
        // the display we own and keep it absent through the complete audit scope.
        internal static IDisposable SuspendForAudit()
        {
            checked { ++_auditSuspensions; }
            try
            {
                if (_auditSuspensions == 1) ClearAll();
                return new AuditSuspension();
            }
            catch
            {
                --_auditSuspensions;
                if (_auditSuspensions == 0 && !Application.isBatchMode) EditorApplication.delayCall += Refresh;
                throw;
            }
        }

        private sealed class AuditSuspension : IDisposable
        {
            private bool _disposed;
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                --_auditSuspensions;
                if (_auditSuspensions == 0 && !Application.isBatchMode) EditorApplication.delayCall += Refresh;
            }
        }


        static KromkaNpcPreview()
        {
            if (Application.isBatchMode) return;
            EditorApplication.hierarchyChanged += Refresh;
            EditorSceneManager.sceneOpened += (scene, mode) => Refresh();
            EditorApplication.update += Tick;
            KromkaNpcAuthoring.AppearanceChanged += npc => EditorApplication.delayCall += () =>
            {
                if (npc != null && (!Previews.TryGetValue(npc, out var p) || p.Holder == null || p.Key != KeyOf(npc))) Rebuild(npc);
            };
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode) ClearAll();
                if (state == PlayModeStateChange.EnteredEditMode) EditorApplication.delayCall += Refresh;
            };
            AssemblyReloadEvents.beforeAssemblyReload += ClearAll;
            EditorApplication.delayCall += Refresh;
        }

        private static void Refresh()
        {
            if (_auditSuspensions > 0 || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var alive = new HashSet<KromkaNpcAuthoring>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var npc in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<KromkaNpcAuthoring>(true)))
                {
                    alive.Add(npc);
                    if (!Previews.TryGetValue(npc, out var preview) || preview.Holder == null || preview.Key != KeyOf(npc)) Rebuild(npc);
                }
            }
            foreach (var gone in Previews.Keys.Where(n => n == null || !alive.Contains(n)).ToArray())
            {
                if (Previews[gone].Holder != null) Object.DestroyImmediate(Previews[gone].Holder);
                Previews.Remove(gone);
            }
        }

        private static string KeyOf(KromkaNpcAuthoring n) => n.SexId + "|" + n.HairId + "|" + n.HairColorId
            + "|" + n.Weapon + "|" + n.Armor + "|" + n.Helmet + "|" + n.Boots + "|" + n.Backpack;

        internal static void Rebuild(KromkaNpcAuthoring npc)
        {
            if (_auditSuspensions > 0 || npc == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (Previews.TryGetValue(npc, out var old) && old.Holder != null) Object.DestroyImmediate(old.Holder);
            foreach (Transform child in npc.transform.Cast<Transform>().ToArray())
                if (child.name == PreviewName) Object.DestroyImmediate(child.gameObject);
            var holder = new GameObject(PreviewName) { hideFlags = PreviewFlags };
            holder.transform.SetParent(npc.transform, false);
            var preview = new Preview { Holder = holder, Key = KeyOf(npc), Phase = Mathf.Abs(npc.NpcId.GetHashCode() % 1000) / 1000f };
            Previews[npc] = preview;
            preview.Loading = Load(npc, preview);
        }

        private static async Task Load(KromkaNpcAuthoring npc, Preview p)
        {
            try
            {
                // Offline local assets, no running server or accounts required.
                string baseUrl = new Uri(Path.GetFullPath(Path.Combine(Application.dataPath, "../../public/"))).AbsoluteUri.TrimEnd('/');
                if (RoaApocalypseModels.Character(npc.BodyKey) == null) throw new InvalidOperationException("No current native character for " + npc.BodyKey);
                var appearance = new JObject { ["sex"] = npc.SexId, ["hairId"] = npc.HairId, ["hairColorId"] = npc.HairColorId };
                var equipment = new JObject { ["weapon"] = npc.Weapon, ["armor"] = npc.Armor, ["helmet"] = npc.Helmet, ["boots"] = npc.Boots, ["backpack"] = npc.Backpack };
                p.View = p.Holder.AddComponent<RoaCharacterView>();
                p.View.enabled = false;
                await p.View.Load(baseUrl, appearance);
                if (p.Holder == null) return;
                if (!p.View.Ready || p.View.GetComponent<RoaApocalypseCharacterSkin>()?.PhysicalRigRoot == null)
                    throw new InvalidOperationException("Current game character did not bind");
                p.View.SetGroundingLod(false);
                await Task.WhenAll(p.View.EquipItems(baseUrl, equipment), p.View.EquipWeapon(baseUrl, equipment.Value<string>("weapon")));
                if (p.Holder == null) return;
                SetFlags(p.Holder);
                Sample(p, EditorApplication.timeSinceStartup);
            }
            catch (Exception e)
            {
                if (p.Holder == null) return; // Owner removed during an async import.
                p.Error = e.Message;
                // Never show a legacy fallback when the current game asset is missing.
                foreach (var r in p.Holder.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
                Debug.LogError("[НПС] Не удалось собрать актуальный облик «" + npc.name + "»: " + e);
            }
        }

        internal static Task WhenReady(KromkaNpcAuthoring npc) => Previews.TryGetValue(npc, out var p) ? p.Loading : Task.CompletedTask;
        internal static string Error(KromkaNpcAuthoring npc) => Previews.TryGetValue(npc, out var p) ? p.Error : "Preview missing";

        private static void Tick()
        {
            if (_auditSuspensions > 0 || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.timeSinceStartup < _nextFrame) return;
            _nextFrame = EditorApplication.timeSinceStartup + .05;
            foreach (var p in Previews.Values.ToArray())
            {
                if (p.Holder == null) continue;
                SetFlags(p.Holder); // Also protect children arriving from asynchronous GLB imports.
                if (p.Loading?.IsCompleted == true && p.Error == null) Sample(p, EditorApplication.timeSinceStartup);
            }
            if (Previews.Count > 0) SceneView.RepaintAll();
        }

        private static void Sample(Preview p, double time)
        {
            if (p.View == null || !p.View.Ready) return;
            var animation = p.Holder.GetComponentInChildren<Animation>(true);
            var idle = animation != null ? animation["idle"]?.clip : null;
            if (idle != null) idle.SampleAnimation(animation.gameObject, (float)((time + p.Phase * idle.length) % Mathf.Max(.01f, idle.length)));
            p.View.HeldWeapon?.Apply(Vector3.zero, false);
            var skin = p.View.GetComponent<RoaApocalypseCharacterSkin>();
            skin?.SyncPose();
            skin?.HideLegacyVisuals();
            SetFlags(p.Holder);
        }

        private static void ClearAll()
        {
            foreach (var p in Previews.Values) if (p.Holder != null) Object.DestroyImmediate(p.Holder);
            Previews.Clear();
        }
        private static void SetFlags(GameObject holder)
        {
            foreach (Transform t in holder.GetComponentsInChildren<Transform>(true))
            {
                t.gameObject.hideFlags = PreviewFlags;
                foreach (var component in t.GetComponents<Component>()) if (component != null) component.hideFlags = PreviewFlags;
            }
        }
    }
}
#endif
