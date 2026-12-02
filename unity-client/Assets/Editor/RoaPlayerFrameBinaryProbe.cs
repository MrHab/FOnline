#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using RealmOfAshes.Net.SocketIo;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPlayerFrameBinaryProbe
    {
        private static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Binary movement: " + message); }
        private static void Compare(JArray rows, JArray expected)
        {
            Need(rows.Count == expected.Count, "actor count differs");
            for (int i = 0; i < rows.Count; i++)
            {
                Need(rows[i][0].Value<long>() == expected[i][0].Value<long>(), "identity differs");
                Need(rows[i][1].Value<long>() == expected[i][1].Value<long>(), "sequence differs");
                for (int field = 2; field < 8; field++)
                    Need(Math.Abs(rows[i][field].Value<double>() - expected[i][field].Value<double>()) < 1e-10, "value differs");
            }
        }
        [MenuItem("Realm of Ashes/Checks/Binary player frames")]
        public static void Run()
        {
            var fixture = JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,
                "../../tools/fixtures/player-frame-binary.json"))));
            byte[] bytes = Convert.FromBase64String(fixture["packet"].Value<string>());
            Need(RoaPlayerFrameBinary.TryDecode(bytes, out JObject payload), "valid Node packet rejected");
            Compare((JArray)payload["players"], (JArray)fixture["payload"]["players"]);
            Need(payload["roomId"].Value<string>() == fixture["payload"]["roomId"].Value<string>(), "UTF8 room differs");
            Need(RoaPlayerFrameBinary.TryDecode(Convert.FromBase64String(fixture["extreme"]["packet"].Value<string>()), out JObject extreme), "boundaries rejected");
            Compare((JArray)extreme["players"], (JArray)fixture["extreme"]["expected"]);
            foreach (JToken bad in (JArray)fixture["invalid"])
                Need(!RoaPlayerFrameBinary.TryDecode(Convert.FromBase64String(bad.Value<string>()), out _), "malformed packet accepted");
            Need(RoaPlayerFrameBinary.TryRead(bytes, out var typed), "typed decode rejected");
            var inbox = new RoaBinaryPlayerFrameInbox();
            Need(inbox.Offer(typed) && !inbox.Offer(typed), "typed inbox scheduled duplicate callbacks");
            Need(inbox.Take(out string typedRoom).Length == typed.Rows.Length && typedRoom == typed.RoomId, "typed inbox lost rows");
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++) Need(RoaPlayerFrameBinary.TryRead(bytes, out _), "typed allocation fixture failed");
            long typedBytes = GC.GetAllocatedBytesForCurrentThread() - start;
            start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++) Need(RoaPlayerFrameBinary.TryDecode(bytes, out _), "JSON allocation fixture failed");
            long jsonBytes = GC.GetAllocatedBytesForCurrentThread() - start;
            if (typedBytes == 0 && jsonBytes == 0)
                Debug.LogWarning("[ROA] Per-thread allocation counter unavailable; byte comparison skipped, typed dispatch and values are still checked.");
            else Need(typedBytes < jsonBytes / 2, $"typed decoder allocations: {typedBytes}, JSON: {jsonBytes}");
            using (var connection = new RoaSocketIoConnection("http://127.0.0.1:3000", null))
            {
                int dispatched = 0;
                connection.On("playerFrame", args => { dispatched++; Compare((JArray)args[0]["players"], (JArray)fixture["payload"]["players"]); });
                typeof(RoaSocketIoConnection).GetMethod("HandleBinaryFrame", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(connection, new object[] { bytes });
                Need(dispatched == 1, "transport did not dispatch exactly one frame");
                int typedDispatches = 0;
                connection.OnBinaryMovement += frame => { typedDispatches++; Need(frame.Rows.Length == typed.Rows.Length, "typed dispatch lost actors"); };
                typeof(RoaSocketIoConnection).GetMethod("HandleBinaryFrame", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(connection, new object[] { bytes });
                Need(typedDispatches == 1 && dispatched == 1, "typed path also constructed/dispatched JSON");
            }
            var host = new GameObject("Binary identity probe"); host.SetActive(false);
            try
            {
                var client = host.AddComponent<RoaSocketClient>(); int delivered = 0;
                client.OnRemotePlayerMoved += move => { Need(move.Id == "actor", "numeric identity resolved to another player"); delivered++; };
                var baseline = JObject.Parse("{\"roomId\":\"room-a\",\"locationId\":\"room-a\",\"players\":[{\"id\":\"actor\",\"movementWireId\":1}]}");
                client.ApplyServerRoomTransfer(baseline);
                var apply = typeof(RoaSocketClient).GetMethod("ApplyPlayerFrameRows", BindingFlags.Instance | BindingFlags.NonPublic);
                var row = new JArray(1, 1, 1.25, -2.5, .1, 0, 1, 1);
                apply.Invoke(client, new object[] { "room-a", new List<JArray> { row } }); Need(delivered == 1, "identity did not reach actual movement callback");
                var applyTyped = typeof(RoaSocketClient).GetMethod("ApplyBinaryPlayerFrameRows", BindingFlags.Instance | BindingFlags.NonPublic);
                var typedRows = new[] { new RoaPlayerFrameBinary.Row(1, 2, 1.25, -2.5, .1, 0, 1, 1) };
                applyTyped.Invoke(client, new object[] { "room-a", typedRows }); Need(delivered == 2, "typed identity did not reach movement callback");
                baseline["roomId"] = "room-b"; baseline["players"] = new JArray(); client.ApplyServerRoomTransfer(baseline);
                apply.Invoke(client, new object[] { "room-a", new List<JArray> { row } });
                apply.Invoke(client, new object[] { "room-b", new List<JArray> { row } });
                applyTyped.Invoke(client, new object[] { "room-b", typedRows });
                Need(delivered == 2, "old room/identity survived transition");
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
            Debug.Log($"[ROA] Binary player frames PASS: Node fixtures, exact values/sequences, malformed packets, typed dispatch/inbox, transition reset. Allocations for 40 frames: typed={typedBytes}, JSON={jsonBytes} bytes.");
        }
        public static void RunBatch()
        {
            try { Run(); EditorApplication.Exit(0); }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
    }
}
#endif
