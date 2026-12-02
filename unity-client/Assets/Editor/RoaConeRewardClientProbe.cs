#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.Net;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    [InitializeOnLoad]
    public static class RoaConeRewardClientProbe
    {
        const string Output = "D:/FOnline-work-runtime/cone-reward-client";
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static RoaConeRewardClientProbe() { EditorApplication.update += Poll; }
        static void Poll()
        {
            string request = Application.dataPath + "/../Library/ConeRewardClient.request";
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(request)) return;
            File.Delete(request); Run();
        }
        [MenuItem("Realm of Ashes/Checks/Cone reward client packet replay")]
        public static void Run()
        {
            var report = new JObject { ["status"] = "RUNNING" };
            var host = new GameObject("Isolated cone reward packet replay");
            // Exercise production packet handling without opening a connection,
            // changing a real session or requesting any character/NPC models.
            host.SetActive(false);
            try
            {
                var packets = JObject.Parse(File.ReadAllText(Output + "/packets.json"));
                var ack = (JObject)packets["ack"];
                int killed = ((JArray)ack["enemyResults"]).OfType<JObject>().Count(row => row.Value<bool>("killed"));
                Need(killed >= 2, "Capture did not contain simultaneous actual NPC kills");
                var socket = host.AddComponent<RoaSocketClient>();
                var combat = host.AddComponent<RoaCombat>(); combat.Socket = socket;
                combat.Enemies = host.AddComponent<RoaEnemies>();
                var notices = new List<RoaEconomyNotice>();
                var balances = new List<int>();
                RoaEconomySnapshot baseline = RoaEconomyFeedback.Read((JObject)packets["before"]);
                int initial = baseline.Marks;
                socket.OnAuthoritativeSelf += self =>
                {
                    var next = RoaEconomyFeedback.Read(self, baseline);
                    notices.AddRange(RoaEconomyFeedback.Diff(baseline, next)); baseline = next;
                    balances.Add(next.Marks);
                };
                foreach (var self in ((JArray)packets["broadcasts"]).OfType<JObject>()) socket.ApplyAuthoritativeSelf(self);
                int beforeAck = balances.Count;
                // Actor geometry is unrelated to this money regression. Keep all
                // real per-target self/loot/progression snapshots and damage,
                // omitting only public actor poses to avoid model downloads.
                var replay = (JObject)ack.DeepClone();
                foreach (var row in ((JArray)replay["enemyResults"]).OfType<JObject>()) row.Remove("enemy");
                var handler = typeof(RoaCombat).GetMethod("HandleUntargetedAttackResult", Private);
                Need(handler != null, "Actual cone response handler is missing");
                object[] arguments = { replay, 0f, 0f, 0f, -14f, Vector3.zero, null, "recorded-cone" };
                handler.Invoke(combat, arguments);
                int final = ack["self"]["account"].Value<int>("marks");
                Need(balances.Count == beforeAck + 1 && baseline.Marks == final, "Cone did not publish its final self exactly once");
                Need(balances.Select((value, index) => index == 0 || value >= balances[index - 1]).All(value => value), "Client rolled back the rewarded wallet");
                Need(!notices.Any(row => row.Kind == RoaEconomyNoticeKind.Spend && row.ItemId == "silver"), "Client still generated phantom currency expense");
                Need(notices.Where(row => row.Kind == RoaEconomyNoticeKind.Gain && row.ItemId == "silver").Sum(row => row.Amount) == final - initial,
                    "Reward notice was duplicated or lost");
                var hitMarkers = (ICollection)typeof(RoaCombat).GetField("_hitConfirmations", Private).GetValue(combat);
                int expectedHits = ((JArray)ack["enemyResults"]).OfType<JObject>().Count(row =>
                    row.Value<bool?>("ok") == true && (row.Value<bool?>("hit") ?? true) && row.Value<bool?>("protected") != true);
                Need(hitMarkers.Count == expectedHits, "Per-target confirmed hit feedback was lost");
                int hitCount = hitMarkers.Count;
                int noticesBeforeDuplicate = notices.Count;
                handler.Invoke(combat, arguments);
                Need(notices.Count == noticesBeforeDuplicate, "Duplicate final ack generated money notices");
                socket.ApplyAuthoritativeSelf(new JObject { ["account"] = new JObject { ["marks"] = final - 7 } });
                Need(notices.Last().Kind == RoaEconomyNoticeKind.Spend && notices.Last().ItemId == "silver" && notices.Last().Amount == 7,
                    "Genuine expenses were hidden instead of fixing snapshot ordering");
                report["status"] = "PASS"; report["actualNpcKills"] = killed; report["initialMarks"] = initial;
                report["finalMarks"] = final; report["ackSelfPublications"] = 1;
                report["perTargetHitFeedback"] = hitCount; report["phantomExpense"] = false;
                report["genuineExpensePreserved"] = true;
                Debug.Log("[CONE REWARD CLIENT] PASS: recorded simultaneous NPC kills, one final self, no phantom expense; genuine debits preserved");
            }
            catch (Exception error) { report["status"] = "FAIL"; report["error"] = error.ToString(); Debug.LogException(error); }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host); Directory.CreateDirectory(Output);
                File.WriteAllText(Output + "/client.json", report.ToString());
            }
        }
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
#endif
