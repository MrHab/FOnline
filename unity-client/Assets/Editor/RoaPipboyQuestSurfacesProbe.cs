#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaPipboyQuestSurfacesProbe
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [MenuItem("Realm of Ashes/Проверить журнал и контракты")]
        public static void Run()
        {
            GameObject host = null;
            try
            {
                host = new GameObject("PIP-ASH quest surfaces probe");
                RoaInteraction interaction = host.AddComponent<RoaInteraction>();

                JObject definitions = new JObject
                {
                    ["story_active"] = Quest("Именной поручитель", "Активный сюжет", "Сюжет продолжается."),
                    ["story_done"] = Quest("Именной поручитель", "Завершённый сюжет", "Сюжет завершён."),
                    ["story_available"] = Quest("Именной поручитель", "Ещё не принято", "Можно получить у персонажа."),
                    ["story_locked"] = Quest("Именной поручитель", "Ещё закрыто", "Сначала нужно условие.")
                };

                JObject acceptedShared = Contract(
                    "accepted-shared", "shared-contract", "active", "Принятый персональный контракт");
                JObject acceptedOffFeed = Contract(
                    "accepted-off-feed", "off-feed-contract", "active", "Принятый контракт вне витрины");
                JObject completedPending = Contract(
                    "completed-pending", "completed-contract", "completed", "Награда ожидает получения");
                completedPending["rewardEligible"] = true;

                JObject self = new JObject
                {
                    ["npcQuests"] = new JObject
                    {
                        ["story_active"] = "active",
                        ["story_done"] = "done",
                        ["story_available"] = "available",
                        ["story_locked"] = "locked",
                        ["story_internal_flag"] = true
                    },
                    ["worldTaskAccepted"] = new JArray(
                        acceptedShared["id"], acceptedOffFeed["id"], completedPending["id"]),
                    ["worldTaskTrackedId"] = acceptedOffFeed["id"],
                    ["worldTaskRewardClaims"] = new JArray(),
                    ["worldTaskRecords"] = new JArray(
                        acceptedShared, acceptedOffFeed, completedPending)
                };
                JObject dialogueQuest = new JObject
                {
                    ["id"] = "side_quiet_squeak",
                    ["title"] = "Тихий писк",
                    ["summary"] = "Вернуть измерительный блок с повреждённого поста.",
                    ["status"] = "active",
                    ["dialogue"] = "Не вскрывайте блок в поле. Продолжим по порядку.",
                    ["currentObjective"] = "recover_measurement_block",
                    ["currentObjectiveLabel"] = "Вернуть измерительный блок",
                    ["currentObjectiveHint"] = "Найдите и используйте объект задания: Периметр К-3.",
                    ["currentObjectiveInteraction"] = "object",
                    ["currentObjectiveNpcIds"] = new JArray(),
                    ["outcomes"] = new JArray()
                };
                self["kromkaQuestJournal"] = new JObject
                {
                    ["campaign"] = new JArray(),
                    ["factions"] = new JObject(),
                    ["mechanic"] = new JArray(dialogueQuest),
                    ["personal"] = new JArray()
                };
                JObject world = new JObject
                {
                    ["worldHour"] = 10,
                    ["sites"] = new JArray(),
                    ["worldTasks"] = new JArray
                    {
                        Contract("accepted-shared", "shared-contract", "active", "Публичный дубль по id"),
                        Contract("public-semantic-copy", "shared-contract", "active", "Публичный дубль по contractKey"),
                        Contract("public-unique", "unique-contract", "active", "Отдельный публичный контракт"),
                        Contract("completed-pending", "completed-contract", "completed", "Публичный дубль завершённого")
                    }
                };

                SetPrivate(interaction, "_quests", definitions);
                SetPrivate(interaction, "_self", self);
                SetPrivate(interaction, "_world", world);
                SetPrivate(interaction, "_active", new JObject
                {
                    ["kromkaQuestIds"] = new JArray("side_quiet_squeak"),
                    ["kromkaNamedNpcId"] = "rada_menshova",
                    ["boardSiteId"] = "settlement"
                });

                List<RoaInteraction.KromkaQuestOption> kromkaQuests = interaction.NpcKromkaQuests();
                Require(kromkaQuests.Count == 1
                        && kromkaQuests[0].Id == "side_quiet_squeak"
                        && !kromkaQuests[0].CanAdvanceDialogue,
                    "world-bound Kromka objective incorrectly exposed a dialogue completion shortcut");
                Require(kromkaQuests[0].Dialogue == dialogueQuest["dialogue"]?.ToString()
                        && kromkaQuests[0].Description.Contains("Вернуть измерительный блок")
                        && kromkaQuests[0].Description.Contains("Периметр К-3"),
                    "Kromka NPC card lost its quest-specific line, current objective or condition hint");

                List<RoaInteraction.StoryQuestCard> activeQuests = interaction.JournalQuests(false);
                List<RoaInteraction.StoryQuestCard> completedQuests = interaction.JournalQuests(true);
                Require(activeQuests.Count == 1 && activeQuests[0].Id == "story_active",
                    "journal includes available, locked or procedural rows beside the active authored quest");
                Require(completedQuests.Count == 1 && completedQuests[0].Id == "story_done",
                    "journal includes non-completed or procedural rows beside the completed authored quest");
                Require(activeQuests.Concat(completedQuests).All(row => definitions[row.Id] is JObject),
                    "journal exposed a row that has no authored quest definition");
                Require(activeQuests.Concat(completedQuests).All(row =>
                        row.Id != "accepted-shared" && row.Id != "accepted-off-feed"),
                    "worldTaskRecords leaked into the authored story journal");

                Require(interaction.TrackedWorldTask?["id"]?.ToString() == "accepted-off-feed",
                    "tracked contract disappeared after removing the PIP-ASH contracts page");
                List<RoaInteraction.JobBoardTask> boardContracts = interaction.JobBoardTasks();
                Require(boardContracts.Count(row => row.Id == "accepted-shared") == 1
                        && boardContracts.Single(row => row.Id == "accepted-shared").Title
                            == "Принятый персональный контракт",
                    "job board lost the accepted personal contract or duplicated it by id");
                Require(boardContracts.Any(row => row.Id == "accepted-off-feed"
                        && row.Accepted && row.Tracked),
                    "job board lost the tracked personal contract");
                Require(boardContracts.Any(row => row.Id == "completed-pending" && row.RewardEligible),
                    "job board lost the completed contract with a pending reward");

                RoaPipboyCanvas canvas = host.AddComponent<RoaPipboyCanvas>();
                canvas.Pipboy = host.AddComponent<RoaPipboy>();
                SetPrivate(canvas.Pipboy, "_self", self);
                VerifyJournalPin(canvas, self);
                MethodInfo ensureBuilt = typeof(RoaPipboyCanvas).GetMethod("EnsureBuilt", PrivateInstance);
                Require(ensureBuilt != null, "PIP-ASH Canvas build entry point is missing");
                ensureBuilt.Invoke(canvas, null);
                Transform pages = host.transform.Find(
                    "PipboyCanvas/PipboyWindow/Frame/Screen/Pages");
                Require(pages != null, "PIP-ASH Canvas pages root was not built");
                Require(pages.Find("Page:Quests") != null,
                    "PIP-ASH Canvas has no global authored journal page");
                foreach (string removed in new[] { "Contracts", "World", "Factions" })
                    Require(pages.Find("Page:" + removed) == null,
                        "removed PIP-ASH page is still built: " + removed);
                Require(pages.Find("Page:Friends") != null && pages.Find("Page:Clan") != null,
                    "remaining social pages were removed with the redundant tabs");
                Transform tabs = host.transform.Find("PipboyCanvas/PipboyWindow/Frame/Screen/Tabs");
                Require(tabs != null && tabs.childCount == 9,
                    "PIP-ASH navigation has an unexpected number of tabs");
                foreach (string removed in new[] { "Contracts", "World", "Factions" })
                    Require(tabs.Find("Tab:" + removed) == null,
                        "removed PIP-ASH tab is still in navigation: " + removed);

                Debug.Log("[PIP-ASH ЖУРНАЛ] готово: лишние вкладки удалены, "
                    + "журнал, доска контрактов и отслеживание работают");
            }
            finally
            {
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static JObject Quest(string giver, string name, string text)
        {
            return new JObject
            {
                ["title"] = giver,
                ["name"] = name,
                ["panel"] = new JObject
                {
                    ["active"] = text,
                    ["done"] = text
                },
                ["requirements"] = new JObject(),
                ["reward"] = new JObject { ["xp"] = 10, ["silver"] = 5 }
            };
        }

        private static JObject Contract(string id, string contractKey, string status, string title)
        {
            return new JObject
            {
                ["id"] = id,
                ["contractKey"] = contractKey,
                ["type"] = "deliver_supplies",
                ["status"] = status,
                ["title"] = title,
                ["text"] = "Проверочный контракт.",
                ["siteId"] = "settlement",
                ["issuerSiteId"] = "settlement",
                ["expiresHour"] = 24,
                ["reward"] = new JObject { ["xp"] = 20, ["caps"] = 10 },
                ["details"] = new JObject
                {
                    ["demand"] = new JObject { ["culinaryHerbs"] = 2 }
                }
            };
        }

        private static void VerifyJournalPin(RoaPipboyCanvas canvas, JObject self)
        {
            var setPin = typeof(RoaPipboyCanvas).GetMethod("SetQuestPin", PrivateInstance);
            var getObjective = typeof(RoaPipboyCanvas).GetMethod("PinnedKromkaObjective", PrivateInstance);
            string Read() => (string)getObjective.Invoke(canvas, null);
            void Pin(string id, bool story = false) => setPin.Invoke(canvas, new object[] { id, story });
            Require(Read() == null, "An active quest appeared before the player pinned it");
            Pin("side_quiet_squeak");
            Require(Read() == "Вернуть измерительный блок", "The pin did not select the journal's current action");
            var updated = (JObject)self["kromkaQuestJournal"].DeepClone();
            var row = (JObject)updated["mechanic"][0];
            row["currentObjectiveLabel"] = "Соберите детали";
            row["objectiveProgressCurrent"] = 1;
            row["objectiveProgressTarget"] = 3;
            self["kromkaQuestJournal"] = updated;
            Require(Read() == "Соберите детали (1/3)", "The pin did not follow new server progress");
            Pin("story_active", true);
            Require(canvas.TrackedStoryQuestId == "story_active" && Read() == null,
                "A story pin left the previous Kromka objective visible");
            ((JObject)self["npcQuests"])["story_active"] = "done";
            Require(canvas.TrackedStoryQuestId == null, "Completed story remained pinned");
            Pin("side_quiet_squeak");
            var completed = (JObject)updated.DeepClone();
            completed["mechanic"][0]["status"] = "completed";
            self["kromkaQuestJournal"] = completed;
            Require(Read() == null && canvas.TrackedQuestId == null, "Completed journal quest remained pinned");
            self["kromkaQuestJournal"] = updated;
            Pin("side_quiet_squeak");
            Pin(null);
            Require(Read() == null, "Unpinning fell back to another active quest");
        }

        private static void SetPrivate(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, PrivateInstance);
            Require(field != null, "missing private fixture field: " + fieldName);
            field.SetValue(target, value);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
