using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaApocalypseCaravanProbe
    {
        private static bool _enteredPlayMode;

        [InitializeOnLoadMethod]
        private static void RunIfRequested()
        {
            string request = Path.Combine(Application.dataPath,
                "../Library/roa-apocalypse-caravan-probe.request");
            if (!File.Exists(request)) return;
            EditorApplication.delayCall += () =>
            {
                if (!File.Exists(request)) return;
                File.Delete(request);
                if (EditorApplication.isPlaying) { Run(); return; }
                _enteredPlayMode = true;
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
                EditorApplication.EnterPlaymode();
            };
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            Run();
        }

        [MenuItem("Realm of Ashes/PolygonApocalypse/Check caravan cast")]
        public static async void Run()
        {
            GameObject host = null;
            try
            {
                if (!Application.isPlaying)
                    throw new InvalidOperationException("Caravan probe requires Play Mode.");
                host = new GameObject("ApocalypseCaravanProbe");
                host.SetActive(false);
                var stage = host.AddComponent<RoaCaravanAmbushStage>();
                stage.BeginLoad("http://127.0.0.1:3000", null, null);
                Task completed = await Task.WhenAny(stage.Loading, Task.Delay(90000));
                if (completed != stage.Loading || !stage.Ready)
                    throw new InvalidOperationException("Caravan cast: " + stage.LoadError
                        + "; people=" + stage.LoadedPeople);
                if (stage.LoadedPeople != RoaCaravanAmbushStage.Cast.Length
                    || host.transform.childCount != RoaCaravanAmbushStage.Cast.Length + 1
                    || host.transform.Find("AmbushAftermath_Scorch_Smoke") == null)
                    throw new InvalidOperationException("Caravan stage contains missing or extra actors.");
                foreach (RoaCaravanAmbushStage.Role role in RoaCaravanAmbushStage.Cast)
                {
                    Transform actor = host.transform.Find(role.Id);
                    if (actor == null)
                        throw new InvalidOperationException("Missing caravan actor: " + role.Id);
                    int visuals = 0;
                    foreach (Transform node in actor.GetComponentsInChildren<Transform>(true))
                        if (node.name == RoaApocalypseVisuals.ChildName) visuals++;
                    if (visuals == 0)
                        throw new InvalidOperationException("Missing character visual: " + role.Id);
                }
                RoaCharacterView[] views = host.GetComponentsInChildren<RoaCharacterView>(true);
                if (RoaCaravanAmbushStage.Cast.Length != 9 || stage.LoadedPeople != 9
                    || views.Length != 9 || views.Any(view => !view.Ready || !view.WeaponReady
                        || view.LoadedEquipmentSlotCount < 3))
                    throw new InvalidOperationException("The nine authored people need ready bodies, weapons and equipment.");
                foreach (RoaCharacterView view in views)
                    if (!view.GetComponentsInChildren<Renderer>(true).Any(renderer => renderer.enabled
                        && (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null
                            && skinned.sharedMesh.vertexCount > 0
                            || renderer is MeshRenderer && renderer.GetComponent<MeshFilter>()?.sharedMesh != null
                                && renderer.GetComponent<MeshFilter>().sharedMesh.vertexCount > 0)))
                        throw new InvalidOperationException("Missing native character mesh: " + view.transform.parent.name);
                Debug.Log("[ROA APOCALYPSE] Caravan cast PASS: " + stage.LoadedPeople
                    + " equipped people with native character meshes.");
            }
            catch (Exception error) { Debug.LogError("[ROA APOCALYPSE] Caravan cast FAIL " + error); }
            finally
            {
                if (host != null) UnityEngine.Object.Destroy(host);
                if (_enteredPlayMode)
                {
                    _enteredPlayMode = false;
                    EditorApplication.ExitPlaymode();
                }
            }
        }
    }
}
