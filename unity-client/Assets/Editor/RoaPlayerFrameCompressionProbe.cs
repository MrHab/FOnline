#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPlayerFrameCompressionProbe
    {
        [MenuItem("Realm of Ashes/Checks/Compressed player frames")]
        public static void Run()
        {
            string file = Path.GetFullPath(Path.Combine(Application.dataPath,
                "../../tools/fixtures/player-frame-compression.json"));
            var fixture = JObject.Parse(File.ReadAllText(file));
            int count = 0;
            foreach (JObject frame in (JArray)fixture["frames"])
            {
                JArray rows = null;
                RoaPlayerFrameCompression.ReadPlayers((JObject)frame["payload"], decoded => rows = decoded);
                Require(rows != null, "decode rejected");
                Require(JToken.DeepEquals(rows, frame["expected"]), "Node/Unity rows differ");
                var inbox = new RoaPlayerFrameInbox();
                if (rows.Count > 0)
                {
                    Require(inbox.Offer("room", rows), "decoded frame did not enter the actual inbox");
                    Require(inbox.Take(out string room).Count == rows.Count && room == "room", "inbox lost actors");
                }
                count++;
            }
            foreach (JObject payload in (JArray)fixture["invalid"])
                Require(!RoaPlayerFrameCompression.TryReadPlayers(payload, out _), "invalid frame accepted");
            Require(!RoaPlayerFrameCompression.TryReadPlayers(JObject.Parse(
                "{\"playersBytes\":1267650600228229401496703205376,\"playersGzip\":\"AAAA\"}"), out _), "size overflow accepted");
            Debug.Log($"[ROA] Compressed player frames PASS: {count} Node fixtures, exact rows/flags/sequences, actual inbox, corrupted/bounded/oversized payloads.");
        }

        public static void RunBatch()
        {
            try { Run(); EditorApplication.Exit(0); }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }

        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Player frame compression: " + message); }
    }
}
#endif
