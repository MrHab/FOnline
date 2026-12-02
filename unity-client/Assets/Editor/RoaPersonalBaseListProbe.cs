using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPersonalBaseListProbe
    {
        private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

        [MenuItem("Realm of Ashes/Probe/Personal base management list")]
        public static void Run()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var host = new GameObject("Personal base management list probe");
            SceneManager.MoveGameObjectToScene(host, scene);
            try
            {
                var socket = host.AddComponent<RoaSocketClient>();
                typeof(RoaSocketClient).GetProperty("Session").SetValue(socket,
                    new JoinAck { LocationId = "personalBase", RoomId = "personalBase#probe" });
                var ui = host.AddComponent<RoaPersonalBaseCanvas>();
                ui.Configure(null, socket);
                var scroll = host.GetComponentInChildren<ScrollRect>(true);
                var window = scroll.transform.parent.gameObject;
                var objects = new JArray();
                for (int i = 0; i < 220; i++)
                    objects.Add(new JObject { ["id"] = "probe_" + i, ["typeId"] = "Bench" + i,
                        ["buildingTier"] = 1, ["nextUpgrade"] = new JObject { ["ok"] = true } });
                var state = new JObject { ["available"] = true, ["isOwner"] = true, ["tier"] = 5, ["objects"] = objects };
                Invoke(ui, "ApplyState", state);
                Require(scroll.content.childCount == 0, "Closed panel materialized rows");
                window.SetActive(true);
                Invoke(ui, "RefreshUi");
                Canvas.ForceUpdateCanvases();
                var first = scroll.content.GetComponentsInChildren<Button>().First(b => TextOf(b).StartsWith("Bench0 "));
                var rect = (RectTransform)first.transform;
                Require(Mathf.Abs(rect.rect.height - 112f) < .01f && Mathf.Abs(rect.offsetMin.x - 8f) < .01f
                    && Mathf.Abs(rect.offsetMax.x + 8f) < .01f, "Original row dimensions changed");
                float initialTop = -rect.offsetMax.y;
                Require(Mathf.Abs(initialTop - (8f + 58f + 34f + 100f + 34f + 4f * 6f)) < .01f, "Original section offsets changed");
                Button[] initialButtons = scroll.content.GetComponentsInChildren<Button>();
                Invoke(ui, "ApplyState", state.DeepClone());
                Require(initialButtons.SequenceEqual(scroll.content.GetComponentsInChildren<Button>()),
                    "Repeated state replaced unchanged visible rows");
                float fullHeight = scroll.content.rect.height;
                Require(fullHeight > 220f * 112f, "Virtual content lost its logical length");
                for (int i = 0; i <= 220; i += 11)
                {
                    scroll.verticalNormalizedPosition = 1f - i / 220f;
                    Invoke(ui, "UpdateVisibleRows", false);
                    Require(scroll.content.childCount < 30, "Scrolling grew an unbounded view pool");
                }
                Invoke(ui, "ShowResidents");
                Require(scroll.content.GetComponentsInChildren<Text>().Any(t => t.text.StartsWith("ЖИТЕЛИ ·")), "Resident shortcut missed its header");
                scroll.verticalNormalizedPosition = 1f;
                Invoke(ui, "UpdateVisibleRows", false);
                var active = scroll.content.GetComponentsInChildren<Button>().First(b => TextOf(b).StartsWith("Bench0 "));
                var pointer = new PointerEventData(null) { button = PointerEventData.InputButton.Left, pointerId = 3 };
                active.OnPointerDown(pointer);
                int clicks = 0;
                active.onClick.RemoveAllListeners();
                active.onClick.AddListener(() => clicks++);
                var changed = (JObject)state.DeepClone();
                changed["objects"][0]["typeId"] = "Replacement";
                Invoke(ui, "ApplyState", changed);
                active.OnPointerClick(pointer);
                Require(clicks == 0 && TextOf(active).StartsWith("Replacement T1"), "Rebound button accepted the previous press");
                active.OnPointerDown(pointer);
                active.OnPointerClick(pointer);
                Require(clicks == 1, "Fresh press on a rebound button failed");
                Debug.Log("[BASE LIST] PASS: 220 upgrades, original geometry, bounded row pool, hidden/duplicate state, resident shortcut and pointer recycling.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private static object Invoke(RoaPersonalBaseCanvas ui, string method, params object[] args) =>
            typeof(RoaPersonalBaseCanvas).GetMethod(method, Hidden).Invoke(ui, args);
        private static string TextOf(Button button) => button.GetComponentInChildren<Text>().text;
        private static void Require(bool condition, string error) { if (!condition) throw new InvalidOperationException(error); }
    }
}
