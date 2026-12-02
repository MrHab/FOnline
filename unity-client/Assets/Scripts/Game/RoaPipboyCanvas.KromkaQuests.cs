using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaPipboyCanvas
    {
        private string _pinCharacter, _pinnedQuest, _pinnedStory;
        private string _resolvedPin;
        private JObject _resolvedJournal, _resolvedQuest;
        private string _resolvedObjective;

        public string TrackedQuestId { get { LoadQuestPin(); return _pinnedQuest; } }
        public string TrackedStoryQuestId
        {
            get
            {
                LoadQuestPin();
                if (_pinnedStory != null && Pipboy?.Self?["npcQuests"]?[_pinnedStory] is JValue saved)
                {
                    string status = saved.ToString();
                    if (status != "active" && status != "ready") SetQuestPin(null, true);
                }
                return _pinnedStory;
            }
        }

        private void LoadQuestPin()
        {
            string character = Socket?.Session?.CharacterId;
            if (_pinCharacter == character) return;
            _pinCharacter = character;
            string saved = string.IsNullOrEmpty(character) ? "" : PlayerPrefs.GetString("Roa.JournalPin." + character, "");
            _pinnedStory = saved.StartsWith("story:", System.StringComparison.Ordinal) ? saved.Substring(6) : null;
            _pinnedQuest = saved.StartsWith("quest:", System.StringComparison.Ordinal) ? saved.Substring(6) : null;
            _resolvedJournal = null;
            _resolvedQuest = null;
            _resolvedObjective = null;
        }

        private void SetQuestPin(string id, bool story)
        {
            LoadQuestPin();
            _pinnedQuest = story ? null : id;
            _pinnedStory = story ? id : null;
            _resolvedPin = null;
            _resolvedQuest = null;
            _resolvedObjective = null;
            if (string.IsNullOrEmpty(_pinCharacter)) return;
            string key = "Roa.JournalPin." + _pinCharacter;
            if (string.IsNullOrEmpty(id)) PlayerPrefs.DeleteKey(key);
            else PlayerPrefs.SetString(key, (story ? "story:" : "quest:") + id);
            PlayerPrefs.Save();
        }

        internal JObject PinnedKromkaQuest()
        {
            string id = TrackedQuestId;
            if (string.IsNullOrEmpty(id)) return null;
            JObject journal = Pipboy?.Self?["kromkaQuestJournal"] as JObject;
            if (ReferenceEquals(_resolvedJournal, journal) && _resolvedPin == id) return _resolvedQuest;
            _resolvedPin = id;
            _resolvedJournal = journal;
            _resolvedQuest = RoaInteraction.KromkaQuestJournalRow(journal, id);
            _resolvedObjective = null;
            if (_resolvedQuest == null) return null;
            string status = _resolvedQuest.Value<string>("status");
            if (status == "choice") _resolvedObjective = "Вернитесь к заказчику и выберите исход";
            else if (status == "turnin") _resolvedObjective = "Сдайте задание заказчику";
            else if (status == "active")
            {
                _resolvedObjective = _resolvedQuest.Value<string>("currentObjectiveLabel");
                if (string.IsNullOrWhiteSpace(_resolvedObjective)) _resolvedObjective = _resolvedQuest.Value<string>("title");
                int total = _resolvedQuest.Value<int?>("objectiveProgressTarget") ?? 0;
                if (total > 1) _resolvedObjective += " (" + (_resolvedQuest.Value<int?>("objectiveProgressCurrent") ?? 0) + "/" + total + ")";
            }
            else SetQuestPin(null, false);
            return _resolvedQuest;
        }

        internal string PinnedKromkaObjective()
        {
            return PinnedKromkaQuest() != null ? _resolvedObjective : null;
        }

        private List<(string, System.Action)> TrackQuestAction(string id, bool story)
        {
            bool pinned = (story ? TrackedStoryQuestId : TrackedQuestId) == id;
            return new List<(string, System.Action)> { (pinned ? "Снять метку" : "Закрепить", () =>
            {
                SetQuestPin(pinned ? null : id, story);
                RefreshQuests();
            }) };
        }

        private void AddKromkaJournalCards()
        {
            JObject journal = Pipboy?.Self?["kromkaQuestJournal"] as JObject;
            if (journal == null) return;
            AddSectionTitle(_questRows, _questsList, "КАМПАНИЯ КРОМКИ");
            AddKromkaQuestArray(journal["campaign"] as JArray);

            AddSectionTitle(_questRows, _questsList, "ФРАКЦИОННЫЕ ЦЕПОЧКИ");
            if (journal["factions"] is JObject factions)
                foreach (KeyValuePair<string, JToken> entry in factions) AddKromkaQuestArray(entry.Value as JArray);

            AddSectionTitle(_questRows, _questsList, "ЛИЧНЫЕ ДЕЛА И МЕХАНИКА");
            AddKromkaQuestArray(journal["mechanic"] as JArray);
            AddKromkaQuestArray(journal["personal"] as JArray);
        }

        private void AddKromkaQuestArray(JArray quests)
        {
            foreach (JToken token in quests ?? new JArray())
            {
                if (!(token is JObject quest)) continue;
                string id = quest["id"]?.ToString() ?? string.Empty;
                string status = quest["status"]?.ToString() ?? "available";
                string body = quest["summary"]?.ToString() ?? string.Empty;
                string current = quest["currentObjectiveLabel"]?.ToString() ?? string.Empty;
                string hint = quest["currentObjectiveHint"]?.ToString() ?? string.Empty;
                int progressCurrent = quest["objectiveProgressCurrent"]?.ToObject<int>() ?? 0;
                int progressTarget = quest["objectiveProgressTarget"]?.ToObject<int>() ?? 0;
                if (!string.IsNullOrEmpty(current) && progressTarget > 1)
                    current += " (" + progressCurrent + "/" + progressTarget + ")";
                if (!string.IsNullOrEmpty(current)) body += "\nТекущая цель: " + current;
                if (status == "active" && !string.IsNullOrEmpty(hint)) body += "\n" + hint;
                body += KromkaQuestOutcomeText(status, quest["outcomeLabel"]?.ToString());
                if (status == "available") body += "\nПолучите задание у указанного персонажа.";
                else if (status == "active") body += "\nВыполняется в игровом мире.";
                else if (status == "choice")
                {
                    body += "\nВернитесь к заказчику, чтобы принять решение.";
                }
                List<(string, System.Action)> actions = null;
                if (status == "active" || status == "choice" || status == "turnin")
                    actions = TrackQuestAction(id, false);
                AddTextCard(_questRows, _questsList,
                    KromkaQuestStatusLabel(status) + "  " + (quest["title"]?.ToString() ?? id), body, actions);
            }
        }

        private static string KromkaQuestOutcomeText(string status, string outcomeLabel)
        {
            return status == "completed" && !string.IsNullOrWhiteSpace(outcomeLabel)
                ? "\nИсход: " + outcomeLabel : string.Empty;
        }

        /// <summary>
        /// Статус задания по-русски. Раньше карточка печатала сырой ключ сервера, и
        /// игрок читал AVAILABLE, LOCKED и TURNIN в русском журнале.
        /// </summary>
        public static string KromkaQuestStatusLabel(string status)
        {
            switch (status)
            {
                case "available": return "ДОСТУПНО";
                case "active": return "В РАБОТЕ";
                case "choice": return "РЕШЕНИЕ";
                case "turnin": return "К СДАЧЕ";
                case "completed": return "ЗАВЕРШЕНО";
                case "locked": return "ЗАКРЫТО";
                case "failed": return "ПРОВАЛЕНО";
                default: return (status ?? string.Empty).ToUpperInvariant();
            }
        }

    }
}
