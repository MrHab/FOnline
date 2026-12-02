#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using RealmOfAshes.Net.SocketIo;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Private server projections and actual interaction/loot widgets, using an in-memory Socket.IO transport.</summary>
    public static class RoaPrivateCacheProbe
    {
        private const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const string CacheId = "probe_private_cache";
        private static readonly string Output = Path.GetFullPath("Temp/PrivateCacheReview");

        [MenuItem("Realm of Ashes/Probe/Private exploration caches")]
        public static void Run()
        {
            Directory.CreateDirectory(Output);
            foreach (bool mobile in new[] { false, true }) Verify(mobile);
            File.WriteAllText(Path.Combine(Output, "result.json"), new JObject {
                ["status"] = "passed", ["at"] = DateTimeOffset.UtcNow.ToString("O"),
                ["scope"] = "Unity components and protocol fixtures; not a connected PlayMode session",
                ["checks"] = new JArray("hidden snapshot absence", "unopened loot-empty cache can be selected and opened",
                    "explicit opening without automatic loot", "partial update and loot widgets", "removed acknowledgement",
                    "full snapshot removal", "per-character projection isolation", "ordinary empty loot bag remains a bag"),
                ["desktop"] = "1280x720", ["mobileLandscape"] = "896x414"
            }.ToString());
            Debug.Log("[ROA PRIVATE CACHE] Private projections, explicit open, partial loot, removal and desktop/mobile components OK.");
        }

        private sealed class MemoryTransport : IRoaWebSocketTransport
        {
            public readonly List<string> Sent = new List<string>();
            public bool IsOpen => true;
            public int BufferedBytes => 0;
            public event Action<string> OnMessage { add { } remove { } }
            public event Action<string> OnClosed { add { } remove { } }
            public event Action<Exception> OnError { add { } remove { } }
            public Task ConnectAsync(Uri uri, CancellationToken token) => Task.CompletedTask;
            public Task SendAsync(string text, CancellationToken token) { Sent.Add(text); return Task.CompletedTask; }
            public void Dispose() { }
        }

        private sealed class CharacterFixture : IDisposable
        {
            public readonly GameObject Host;
            public readonly RoaInteraction Interaction;
            public readonly RoaSocketClient Socket;
            public readonly RoaSocketIoConnection Connection;
            public readonly MemoryTransport Transport = new MemoryTransport();

            public CharacterFixture(string characterId)
            {
                Host = new GameObject("PrivateCacheCharacter:" + characterId);
                Socket = Host.AddComponent<RoaSocketClient>(); Socket.enabled = false;
                Connection = new RoaSocketIoConnection("http://127.0.0.1:1", null);
                Set(Connection, "_transport", Transport); Set(Connection, "_cancellation", new CancellationTokenSource());
                Set(Connection, "<IsConnected>k__BackingField", true);
                Set(Socket, "_connection", Connection); Set(Socket, "<Phase>k__BackingField", RoaSocketClient.ConnectionPhase.Joined);
                Interaction = Host.AddComponent<RoaInteraction>(); Interaction.enabled = false; Interaction.Socket = Socket;
                var player = Host.AddComponent<RoaPlayerController>(); player.enabled = false; Interaction.Player = player;
                Set(Interaction, "_locationReady", true);
                Invoke(Interaction, "HandleSelf", new JObject { ["id"] = characterId, ["inventory"] = new JArray() });
            }

            public int ContainerCount => ((IDictionary)Get(Interaction, "_containers")).Count;

            public void Reply(JObject acknowledgement)
            {
                string frame = Transport.Sent[Transport.Sent.Count - 1];
                int array = frame.IndexOf('['); string ackId = frame.Substring(2, array - 2);
                Invoke(Connection, "HandleFrame", "43" + ackId + new JArray(acknowledgement).ToString(Formatting.None));
                var queue = (ConcurrentQueue<Action>)Get(Socket, "_mainThread");
                while (queue.TryDequeue(out Action callback)) callback();
            }

            // Edit Mode has no delayed Destroy frame. Retire the visual immediately while the production handler
            // still owns removal of its dictionary entry, active panel and minimap eligibility.
            public void RetireEditorVisual(string id)
            {
                object view = ((IDictionary)Get(Interaction, "_containers"))[id];
                if (view == null) return;
                var root = (GameObject)Get(view, "Root"); Set(view, "Root", null);
                if (root != null) Object.DestroyImmediate(root);
            }

            public void Dispose()
            {
                ((IDictionary)Get(Socket, "_pendingAcks")).Clear(); Set(Socket, "_connection", null);
                Connection.Dispose(); Object.DestroyImmediate(Host);
            }
        }

        private static JObject Projection(bool opened = false) => new JObject {
            ["id"] = CacheId, ["name"] = "Тайник разведчика", ["kind"] = "explorationCache", ["personal"] = true,
            ["x"] = 1, ["z"] = 0, ["locked"] = false, ["terminalLocked"] = false, ["empty"] = false,
            ["lootCount"] = opened ? 3 : 0, ["loot"] = opened ? Loot(2, 3) : new JArray()
        };

        private static JArray Loot(int medicine, int ore) => new JArray(
            new JObject { ["id"] = "medkit", ["qty"] = medicine }, new JObject { ["id"] = "ore", ["qty"] = ore });

        private static void Verify(bool mobile)
        {
            using (var first = new CharacterFixture("first"))
            using (var second = new CharacterFixture("second"))
            {
                Invoke(first.Interaction, "HandleWorldState", new JObject { ["containers"] = new JArray() });
                Require(first.ContainerCount == 0 && Markers(first.Interaction) == 0, "hidden cache appeared without a server projection");
                JObject unopened = Projection();
                Invoke(first.Interaction, "HandleContainerSnapshot", new JObject { ["containers"] = new JArray(unopened) });
                Require(first.ContainerCount == 1 && Markers(first.Interaction) == 1, "nearby private projection is missing");
                Invoke(first.Interaction, "FindCandidate");
                JObject candidate = (JObject)Get(first.Interaction, "_candidate");
                Require(candidate?["id"]?.ToString() == CacheId && candidate["empty"]?.Value<bool>() == false
                    && candidate["personal"]?.Value<bool>() == true && ((JArray)candidate["loot"]).Count == 0,
                    "unopened private fields were lost or an empty projected loot list prevented interaction");
                Require(first.Transport.Sent.Count == 0 && !first.Interaction.LootOpen, "projection arrival automatically opened or looted a cache");
                Invoke(first.Interaction, "Interact");
                Require(first.Transport.Sent.Count == 1 && Event(first.Transport.Sent[0]) == "openWorldContainer",
                    "explicit interaction did not request opening the unopened cache");
                JObject opened = Projection(true); first.Reply(new JObject { ["ok"] = true, ["container"] = opened });
                Require(first.Interaction.LootOpen && first.Interaction.LootRows.Count == 2 && first.Transport.Sent.Count == 1,
                    "opening did not show the server loot or automatically took it");
                Capture(first.Interaction, mobile, "opened-", 2);

                JObject partial = (JObject)opened.DeepClone(); partial["loot"] = Loot(1, 3);
                Invoke(first.Interaction, "HandleContainerUpdated", new JObject { ["container"] = partial });
                Require(first.Interaction.LootRows[0]["qty"].Value<int>() == 1 && first.ContainerCount == 1,
                    "targeted partial update did not refresh the open private cache");
                partial["loot"] = Loot(1, 2);
                Invoke(first.Interaction, "HandleContainerSnapshot", new JObject { ["containers"] = new JArray(partial) });
                Require(first.Interaction.LootRows[1]["qty"].Value<int>() == 2 && first.Interaction.LootOpen,
                    "full snapshot partial update did not refresh an already open loot window");
                Capture(first.Interaction, mobile, "partial-", 2);

                Invoke(second.Interaction, "HandleWorldState", new JObject { ["containers"] = new JArray(Projection()) });
                Require(second.ContainerCount == 1, "same cache template ID cannot be projected to another character");
                first.Interaction.TakeAllLoot();
                Require(first.Transport.Sent.Count == 2 && Event(first.Transport.Sent[1]) == "lootWorldContainer"
                    && Payload(first.Transport.Sent[1])["mode"]?.ToString() == "all", "explicit take-all sent the wrong request");
                first.RetireEditorVisual(CacheId);
                first.Reply(new JObject { ["ok"] = true, ["removed"] = true, ["items"] = partial["loot"].DeepClone() });
                Require(first.ContainerCount == 0 && !first.Interaction.LootOpen && Markers(first.Interaction) == 0,
                    "completed private cache remains in the active panel or map after removed acknowledgement");
                Require(second.ContainerCount == 1, "one character's completion removed another character's projection");
                Invoke(first.Interaction, "HandleWorldState", new JObject { ["containers"] = new JArray() });
                Require(first.ContainerCount == 0, "full state resurrected a completed cache");
                second.RetireEditorVisual(CacheId);
                Invoke(second.Interaction, "HandleContainerSnapshot", new JObject { ["containers"] = new JArray() });
                Require(second.ContainerCount == 0 && Markers(second.Interaction) == 0, "hidden authoritative snapshot did not remove a private cache");

                JObject bag = new JObject { ["id"] = "probe_bag", ["name"] = "Вещмешок", ["kind"] = "bag", ["lootBag"] = true,
                    ["empty"] = true, ["x"] = 1, ["z"] = 0, ["loot"] = new JArray() };
                Invoke(first.Interaction, "HandleContainerSnapshot", new JObject { ["containers"] = new JArray(bag) });
                Invoke(first.Interaction, "FindCandidate");
                Require(RoaInteraction.IsLootBag((JObject)Get(first.Interaction, "_candidate")), "ordinary empty bag became an exploration cache");
                Invoke(first.Interaction, "Interact"); first.Reply(new JObject { ["ok"] = true, ["container"] = bag });
                Require(first.Interaction.LootOpen && first.Interaction.LootRows.Count == 0, "ordinary empty bag interaction regressed");
                first.RetireEditorVisual("probe_bag");
                Invoke(first.Interaction, "HandleContainerSnapshot", new JObject { ["containers"] = new JArray() });
                Require(!first.Interaction.LootOpen, "snapshot removal did not close the ordinary bag window");
            }
        }

        private static int Markers(RoaInteraction interaction)
        {
            var markers = new List<RoaMinimap.Marker>(); interaction.CollectMinimapMarkers(markers); return markers.Count;
        }

        private static JArray Args(string frame) => JArray.Parse(frame.Substring(frame.IndexOf('[')));
        private static string Event(string frame) => Args(frame)[0].ToString();
        private static JObject Payload(string frame) => (JObject)Args(frame)[1];

        private static void Capture(RoaInteraction interaction, bool mobile, string prefix, int expectedRows)
        {
            int width = mobile ? 896 : 1280, height = mobile ? 414 : 720;
            var host = new GameObject("PrivateCacheLootWidgets");
            var cameraHost = new GameObject("PrivateCacheCapture");
            var target = new RenderTexture(width, height, 24); var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                var panel = host.AddComponent<RoaLootCanvas>(); panel.enabled = false; panel.Interaction = interaction;
                Invoke(panel, "EnsureBuilt"); Invoke(panel, "ApplyMode"); ((GameObject)Get(panel, "_root")).SetActive(true); Invoke(panel, "Refresh");
                Require(((IList)Get(panel, "_rows")).Count == expectedRows && ((Button)Get(panel, "_primaryButton")).interactable,
                    "server-confirmed partial cache loot is missing or unavailable in actual widgets");
                var camera = cameraHost.AddComponent<Camera>(); camera.enabled = false; camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.09f, .12f, .10f);
                target.Create(); camera.targetTexture = target;
                foreach (Canvas canvas in host.GetComponentsInChildren<Canvas>())
                {
                    RoaUiScale.Apply(canvas.GetComponent<CanvasScaler>(), mobile);
                    canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1;
                }
                foreach (Transform child in host.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 31;
                Canvas.ForceUpdateCanvases();
                if (GraphicsSettings.currentRenderPipeline != null) RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
                else camera.Render();
                RenderTexture.active = target; pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0); pixels.Apply();
                File.WriteAllBytes(Path.Combine(Output, prefix + (mobile ? "mobile" : "desktop") + ".png"), pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous; Object.DestroyImmediate(host); Object.DestroyImmediate(cameraHost);
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }
        }

        private static object Get(object host, string field) => host.GetType().GetField(field, Fields).GetValue(host);
        private static void Set(object host, string field, object value) => host.GetType().GetField(field, Fields).SetValue(host, value);
        private static object Invoke(object host, string method, params object[] args) => host.GetType().GetMethod(method, Fields).Invoke(host, args);
        private static void Require(bool condition, string text) { if (!condition) throw new InvalidOperationException("[ROA PRIVATE CACHE] " + text); }
    }
}
#endif
