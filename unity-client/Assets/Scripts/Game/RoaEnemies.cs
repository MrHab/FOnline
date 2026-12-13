using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Враги, NPC и существа комнаты.
    ///
    /// Сервер шлёт два потока: надёжный <c>enemySnapshot</c> задаёт состав
    /// сущностей, а volatile <c>enemyFrame</c> двигает уже известных.
    /// Кадр НЕ создаёт и не удаляет никого — появление и смерть приходят только
    /// снимком (docs/wiki/SOCKET_EVENTS.md).
    /// </summary>
    [DefaultExecutionOrder(-80)]
    public sealed class RoaEnemies : MonoBehaviour
    {
        [Tooltip("Origin сервера — отсюда грузятся модели существ.")]
        public string BaseUrl = "http://127.0.0.1:3000";

        [Tooltip("Время сглаживания к серверной позиции, сек.")]
        public float SmoothTime = 0.12f;

        [Tooltip("Сколько секунд продолжать движение по последней скорости без новых пакетов.")]
        // Server AI publishes at 5 Hz. A 0.4 s horizon could carry a melee NPC
        // almost a metre beyond its final engagement slot before the stop frame.
        public float MaxExtrapolationSeconds = 0.22f;

        [Tooltip("Коррекция больше этой дистанции считается телепортом или спавном.")]
        public float SnapDistance = 4f;

        public RoaSocketClient Socket;

        [Tooltip("Туман войны. Пока не назначен, существа видны всегда.")]
        public RoaFogOfWar Fog;

        // Cinematic stand-ins must not overlap live actors. Keep receiving server
        // snapshots, and restore visibility immediately when the movie ends.
        public bool CinematicPresentationSuppressed { get; set; }

        private RoaMovementFx _movementFx;
        private Camera _worldCamera;
        private RoaPlayerController _localPlayer;

        public const float LocalPlayerBodyRadius = 0.35f;
        public const float ActorContactMargin = 0.08f;

        private const float MeleeFollowThroughSeconds = 0.22f;
        private const float RangedRecoverySeconds = 0.10f;

        /// <summary>
        /// Кеш хранит ЗАДАЧУ загрузки, а не результат: в комнате несколько
        /// существ одной модели создаются в одном кадре, и кеш по результату
        /// давал бы промах у всех сразу — файл качался бы столько раз,
        /// сколько существ.
        /// </summary>
        private static readonly Dictionary<string, Task<GltfImport>> ModelCache =
            new Dictionary<string, Task<GltfImport>>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetModelCache() => RoaModelImportLifetime.Clear(ModelCache);

        // Существа-гуманоиды с костью hand_r, которые держат оружие в руке.
        // Звери (волк, геккон, скорпион, муравей) сюда не входят.
        private static readonly HashSet<string> CreatureWeaponModels =
            new HashSet<string> { "enemySuperMutant", "enemyGhoul", "kromkaBurned" };

        private sealed class Enemy
        {
            public GameObject Root;
            public RoaVisibilityGate Gate;
            public Animation Animation;
            public Transform VisualRoot;
            public Vector3 VisualBaseLocalPosition;
            public float EmergenceStartedAt;
            public Vector3 PreviousEmergenceOffset;
            public bool HadEmergenceOffset;
            public RoaCharacterView CharacterView;
            public bool UnifiedHumanoid;
            public string Clip = string.Empty;
            public string AttackClip = "attack";
            public float NextCreatureStepAt;
            public float NextCreatureBreathAt;
            public float ThreatConeRange;
            public float ThreatConeDegrees;
            public bool CreatureWasAlive;
            public bool CreatureDeathCuePlayed;
            public float YawOffset;
            public float NameplateLift = DefaultNameplateLift;

            // Существа-гуманоиды (супермутант, гуль) не единая humanoid-база, но
            // носят видимую броню и оружие — как в web (05a_remote_actor_equipment,
            // 04d). Их GLB несёт полный humanoid-скелет (spine/pelvis/hand_r/...),
            // поэтому броня перепривязывается к их костям по имени, а оружие
            // цепляется к hand_r. Звери оружие/броню не носят.
            public bool CarriesWeapon;
            public GameObject WeaponHolder;
            public string WeaponModelId = string.Empty;
            public RoaEquipmentView CreatureEquipment;
            public Dictionary<string, Transform> CreatureBones;

            /// <summary>Локальный срок показа реплики, вычисленный из speechMs снимка.</summary>
            public long SpeechUntilMs;

            public Vector3 TargetPosition;
            public Vector3 Velocity;
            public Vector3 PresentationVelocity;
            public Vector3 SmoothVelocity;
            public float TargetYawDeg;

            public bool Moving;
            public bool PresentationMoving;
            public bool Dead;
            public float LastPacketTime;
            public float ActionUntil;
            public float ReactionUntil;
            public int ActivityRevision;
            public int Hp;
            public JObject Snapshot;
            public RoaMovementFx.ActorStepState StepFx;
            public RoaEnemyThreatTelegraph ThreatView;
            public RoaKromkaMutantPresentation KromkaPresentation;
            public RoaCorpseGrounding CorpseGrounding;
            public Transform MachineHead;
            public Quaternion MachineHeadRest;
            public bool MachinePoweredDown;
            public Vector3 LookPoint;
            public float ThreatRemaining;
            public float ThreatWindow;
            public float AttackWindupUntil;
            public bool ThreatActive;
            public bool ThreatRanged;
            public bool ThreatTargetsLocalPlayer;
            public CapsuleCollider BodyCollider;
            public Rigidbody BodyRigidbody;
            public float BodyRadius;
            public float ContactFallbackAngleDeg;
            public float ActivityPhase01;
        }

        private readonly Dictionary<string, Enemy> _enemies = new Dictionary<string, Enemy>();

        private sealed class MeleePresentationHold
        {
            public float ReleaseAt;
            public JObject PendingSnapshot;
            public JObject PendingKilled;
            public bool SawDeadFrame;
        }

        private readonly Dictionary<string, MeleePresentationHold> _meleePresentationHolds =
            new Dictionary<string, MeleePresentationHold>();
        private readonly List<string> _dueMeleePresentationHolds = new List<string>();

        public void ConfigureMovementFx(RoaMovementFx movementFx, Camera worldCamera)
        {
            _movementFx = movementFx;
            _worldCamera = worldCamera;
        }

        public void SetLocalPlayer(RoaPlayerController player)
        {
            _localPlayer = player;
        }

        public struct BodyProfile
        {
            public float Radius;
            public float Height;
            public float CenterY;

            public BodyProfile(float radius, float height, float centerY)
            {
                Radius = radius;
                Height = height;
                CenterY = centerY;
            }
        }

        /// <summary>
        /// Lightweight collision silhouette used only by Unity presentation.
        /// Exact movement authority stays on the server; this body lets the local
        /// CharacterController classify point-blank contact as another actor.
        /// </summary>
        public static BodyProfile PresentationBodyProfile(string modelKey, bool unifiedHumanoid)
        {
            if (unifiedHumanoid) return new BodyProfile(0.38f, 1.82f, 0.91f);
            switch (modelKey ?? string.Empty)
            {
                case "circuitLabGuard": return new BodyProfile(0.55f, 1.49f, 0.745f);
                case "kromkaBurned": return new BodyProfile(0.42f, 1.74f, 0.87f);
                case "kromkaFold": return new BodyProfile(0.68f, 1.62f, 0.81f);
                case "kromkaGari": return new BodyProfile(0.44f, 0.96f, 0.48f);
                case "kromkaRykhlyak": return new BodyProfile(0.68f, 1.12f, 0.56f);
                case "kromkaDustling": return new BodyProfile(0.46f, 0.58f, 0.29f);
                case "kromkaListener": return new BodyProfile(0.47f, 1.08f, 0.54f);
                case "kromkaMourner": return new BodyProfile(0.30f, 0.83f, 0.415f);
                case "kromkaLantern": return new BodyProfile(0.38f, 1.34f, 0.67f);
                case "kromkaRat": return new BodyProfile(0.20f, 0.40f, 0.20f);
                case "enemySuperMutant": return new BodyProfile(0.52f, 2.38f, 1.19f);
                case "enemyRadscorpion": return new BodyProfile(0.58f, 0.72f, 0.36f);
                case "enemyMutantAnt": return new BodyProfile(0.38f, 0.48f, 0.24f);
                case "enemyAshWolf": return new BodyProfile(0.44f, 0.92f, 0.46f);
                case "enemyGecko":
                case "enemyFireGecko": return new BodyProfile(0.43f, 1.10f, 0.55f);
                default: return new BodyProfile(0.40f, 1.78f, 0.89f);
            }
        }

        private const float DefaultNameplateLift = 2.05f;

        /// <summary>
        /// Высота таблички имени над корнем. Крысюк ростом с кошку: на обычных
        /// двух метрах табличка висела бы над пустым местом, а не над зверьком.
        /// </summary>
        public static float NameplateLiftFor(string modelKey) =>
            (modelKey ?? string.Empty) == "kromkaRat" ? 0.95f
                : modelKey == "kromkaLantern" ? 1.65f : modelKey == "circuitLabGuard" ? 1.73f : DefaultNameplateLift;

        public static CapsuleCollider InstallPresentationBody(GameObject root, BodyProfile profile,
                                                               out Rigidbody rigidbody)
        {
            rigidbody = null;
            if (root == null) return null;
            CapsuleCollider capsule = root.GetComponent<CapsuleCollider>();
            if (capsule == null) capsule = root.AddComponent<CapsuleCollider>();
            capsule.direction = 1;
            capsule.radius = Mathf.Max(0.12f, profile.Radius);
            capsule.height = Mathf.Max(capsule.radius * 2f, profile.Height);
            capsule.center = new Vector3(0f, profile.CenterY, 0f);
            capsule.isTrigger = false;

            rigidbody = root.GetComponent<Rigidbody>();
            if (rigidbody == null) rigidbody = root.AddComponent<Rigidbody>();
            rigidbody.isKinematic = true;
            rigidbody.useGravity = false;
            rigidbody.detectCollisions = true;
            rigidbody.interpolation = RigidbodyInterpolation.None;
            rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rigidbody.constraints = RigidbodyConstraints.FreezeRotation;
            return capsule;
        }

        public static void SetPresentationBodyAlive(CapsuleCollider capsule, Rigidbody rigidbody,
                                                    bool alive)
        {
            if (capsule != null) capsule.enabled = alive;
            if (rigidbody != null) rigidbody.detectCollisions = alive;
        }

        public static float StableContactAngle(string id)
        {
            uint hash = 2166136261u;
            unchecked
            {
                foreach (char c in id ?? string.Empty)
                {
                    hash ^= c;
                    hash *= 16777619u;
                }
            }
            return (hash / (float)uint.MaxValue) * 360f;
        }

        public static float StableActivityPhase01(string id)
        {
            return StableContactAngle("activity:" + (id ?? string.Empty)) / 360f;
        }

        public static Vector3 ResolvePresentationContact(Vector3 actorPosition,
                                                         Vector3 playerPosition,
                                                         float minimumDistance,
                                                         float fallbackAngleDeg)
        {
            float minimum = Mathf.Max(0f, minimumDistance);
            Vector2 delta = new Vector2(actorPosition.x - playerPosition.x,
                                        actorPosition.z - playerPosition.z);
            if (delta.sqrMagnitude >= minimum * minimum) return actorPosition;
            if (delta.sqrMagnitude < 0.000001f)
            {
                float angle = fallbackAngleDeg * Mathf.Deg2Rad;
                delta = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
            }
            else delta.Normalize();
            actorPosition.x = playerPosition.x + delta.x * minimum;
            actorPosition.z = playerPosition.z + delta.y * minimum;
            return actorPosition;
        }

        public static bool CombatMotionLocked(bool dead, bool threatActive,
                                              float actionUntil, float now)
        {
            return CombatMotionLocked(dead, threatActive, actionUntil, 0f, now);
        }

        public static bool CombatMotionLocked(bool dead, bool threatActive,
                                              float actionUntil, float reactionUntil,
                                              float now)
        {
            return dead || threatActive || now < actionUntil || now < reactionUntil;
        }

        public static bool AttackPresentationBlocked(bool dead, float reactionUntil, float now)
        {
            return dead || now < reactionUntil;
        }

        public static float AttackRootLockSeconds(float remainingSeconds, bool ranged)
        {
            return Mathf.Max(0f, remainingSeconds)
                + (ranged ? RangedRecoverySeconds : MeleeFollowThroughSeconds);
        }

        public static bool AnimateAttackAtTelegraph(bool ranged)
        {
            return !ranged;
        }

        public static bool AnimateAttackAtImpact(bool ranged, bool windupAnimated)
        {
            return ranged || !windupAnimated;
        }

        public static int ResolveFrameHealth(int currentHp, int frameHp,
                                             bool dead, bool deferDamage)
        {
            if (dead) return 0;
            if (deferDamage && frameHp < currentHp) return Mathf.Max(0, currentHp);
            return Mathf.Max(0, frameHp);
        }

        public static bool IsCombatAiState(string aiState)
        {
            switch ((aiState ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "attack":
                case "chase":
                case "pressure":
                case "tactical":
                case "combat":
                case "factioncombat":
                case "reload":
                case "stagger":
                case "recover":
                case "flank":
                case "cover":
                case "coverhold":
                    return true;
                default:
                    return false;
            }
        }

        public static string NpcIntentLabel(string aiState, bool hostile,
                                            bool localThreat, bool threatRanged = false)
        {
            if (localThreat) return threatRanged ? "ЦЕЛИТСЯ В ВАС" : "АТАКУЕТ ВАС";
            switch ((aiState ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "pressure": return "ИЩЕТ МОМЕНТ";
                case "reload": return "ПЕРЕЗАРЯЖАЕТСЯ";
                case "chase": return "СБЛИЖАЕТСЯ";
                case "investigate": return "ИЩЕТ";
                case "stagger": return "ОГЛУШЁН";
                case "recover": return "УЯЗВИМ";
                case "flank": return "ОБХОДИТ";
                case "cover": return "К УКРЫТИЮ";
                case "coverhold": return "В УКРЫТИИ";
                case "alarm": return "ТРЕВОГА";
                case "attack": return "АТАКУЕТ";
                case "flee": return "УДИРАЕТ";
                case "combat":
                case "factioncombat":
                case "tactical": return "В БОЮ";
                default: return hostile ? "ВРАГ" : "МИРНЫЙ";
            }
        }

        public static string NpcCombatFactionLine(string factionId, bool hostile,
                                                  string aiState, bool localThreat,
                                                  bool threatRanged = false,
                                                  string activityType = "",
                                                  string activityPhase = "")
        {
            string label = RoaPipboy.FactionLabel(factionId);
            string intent = NpcIntentLabel(aiState, hostile, localThreat, threatRanged);
            if (!hostile && !localThreat && intent == "МИРНЫЙ")
            {
                string activity = NpcActivityLabel(activityType, activityPhase);
                if (!string.IsNullOrEmpty(activity)) intent = activity;
            }
            return intent
                + " · " + label;
        }

        public static string NpcActivityLabel(string activityType, string activityPhase)
        {
            string phase = (activityPhase ?? string.Empty).Trim().ToLowerInvariant();
            if (phase == "travel") return "ИДЁТ К МЕСТУ";
            switch ((activityType ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "work":
                case "craft": return "РАБОТАЕТ";
                case "shop":
                case "merchant":
                case "trade": return "ТОРГУЕТ";
                case "guard": return "НА ПОСТУ";
                case "patrol": return "ПАТРУЛИРУЕТ";
                case "social":
                case "socialize": return "ОБЩАЕТСЯ";
                case "eat": return "ЕСТ";
                case "rest":
                case "dialogue": return "РАЗГОВАРИВАЕТ";
                default: return string.Empty;
            }
        }

        public static string ResolveNpcActivityVisual(string activityType,
                                                       string activityPhase,
                                                       string visualAction,
                                                       string aiState,
                                                       bool moving,
                                                       bool dead,
                                                       bool hostile = false)
        {
            string state = (aiState ?? string.Empty).Trim().ToLowerInvariant();
            string phase = (activityPhase ?? string.Empty).Trim().ToLowerInvariant();
            string action = (visualAction ?? string.Empty).Trim().ToLowerInvariant();
            if (!dead && action == "emerge" && !IsCombatAiState(state)) return "emerge";
            // Artifact activation is a deliberate combat action. Keep its pose
            // while stationary, but let server motion and death take priority.
            if (!dead && !moving && action == "ability") return "ability";
            // Only the explicit authoritative grenade action gets the off-hand
            // wind-up. Never infer it from a normal attack or projectile.
            if (!dead && !moving && (action == "grenade" || action == "throwgrenade"))
                return "grenade";
            // A site defender holds cover during tactical/combat AI states.
            // Only a stationary actor may use this full-body crouch pose.
            if (!dead && !moving && action == "cover") return "cover";
            if (!dead && !moving && state == "alarm") return "detect";
            if (!dead && !moving && state == "investigate") return "observe";
            if (dead || moving || phase == "travel" || IsCombatAiState(state))
                return string.Empty;

            string type = (activityType ?? string.Empty).Trim().ToLowerInvariant();
            string source = !string.IsNullOrEmpty(action) && action != "idle" ? action : type;
            switch (source)
            {
                case "clerk":
                case "inspect":
                case "repair":
                case "converse":
                case "sentry": return source;
                case "work":
                case "craft": return "work";
                case "shop":
                case "merchant":
                case "trade": return "shop";
                case "guard":
                case "patrol": return "guard";
                case "social":
                case "socialize":
                case "dialogue": return "social";
                case "eat": return "eat";
                case "rest": return "rest";
                case "emerge": return "emerge";
                case "search":
                case "artifactsearch": return "search";
                case "gather": return "gather";
                case "mine": return "work";
                case "loot": return "loot";
                case "heal": return "heal";
                case "interact": return "work";
                case "takecover": return "cover";
                default: return string.Empty;
            }
        }

        /// <summary>Сколько сущностей в комнате сейчас. Для диагностики.</summary>
        public int Count { get { return _enemies.Count; } }
        public int MeleePresentationHoldCount { get { return _meleePresentationHolds.Count; } }

        /// <summary>
        /// Удержать только раннее уменьшение HP/смерть выбранной PvE-цели до
        /// контактной позы уже начатого локального замаха. Движение и прочие
        /// снимки продолжают применяться как обычно.
        /// </summary>
        public void BeginMeleePresentationHold(string enemyId, float seconds)
        {
            if (string.IsNullOrEmpty(enemyId)) return;
            _meleePresentationHolds[enemyId] = new MeleePresentationHold
            {
                ReleaseAt = Time.unscaledTime + Mathf.Clamp(seconds, 0.05f, 0.35f)
            };
        }

        /// <summary>
        /// ACK дошёл до контактной фазы и содержит полное состояние цели —
        /// ранние копии больше не нужны, следующий ApplyPublicEnemyHit применит
        /// точную направленную реакцию или смерть.
        /// </summary>
        public void CompleteMeleePresentationHold(string enemyId)
        {
            if (!string.IsNullOrEmpty(enemyId)) _meleePresentationHolds.Remove(enemyId);
        }

        public static bool ShouldDeferMeleeState(float now, float releaseAt,
                                                 int currentHp, int nextHp, bool dead)
        {
            return now < releaseAt && (dead || (currentHp > 0 && nextHp < currentHp));
        }

        /// <summary>
        /// Volatile enemy frames may arrive after the reliable kill event. They can
        /// confirm death, but must never revive an already dead presentation merely
        /// because an older frame did not carry the Dead bit.
        /// </summary>
        public static bool ResolveFrameDeadState(bool currentlyDead, bool frameReportsDead,
                                                 bool deferFrameDeath)
        {
            return currentlyDead || (frameReportsDead && !deferFrameDeath);
        }

        public static bool ResolveSnapshotDeadState(bool currentlyDead, bool snapshotReportsDead)
        {
            return currentlyDead || snapshotReportsDead;
        }

        /// <summary>
        /// Server snapshots may contain an explicit JSON null for optional flags.
        /// Newtonsoft treats that token differently from a missing C# value and
        /// throws when it is converted directly to bool, so all NPC flags pass
        /// through this boundary before entering the per-frame presentation code.
        /// </summary>
        public static bool ReadBoolean(JToken token, bool fallback = false)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                return fallback;
            if (token.Type == JTokenType.Boolean) return token.Value<bool>();
            if (token.Type == JTokenType.Integer) return token.Value<long>() != 0L;
            return bool.TryParse(token.ToString(), out bool value) ? value : fallback;
        }

        private bool MeleePresentationHeld(string enemyId)
        {
            return !string.IsNullOrEmpty(enemyId)
                && _meleePresentationHolds.TryGetValue(enemyId, out MeleePresentationHold hold)
                && Time.unscaledTime < hold.ReleaseAt;
        }

        private bool TryDeferMeleeSnapshot(string enemyId, JObject row,
                                           out JObject presentationRow)
        {
            presentationRow = row;
            if (row == null
                || !_meleePresentationHolds.TryGetValue(enemyId, out MeleePresentationHold hold)
                || !_enemies.TryGetValue(enemyId, out Enemy enemy)) return false;
            if (Time.unscaledTime >= hold.ReleaseAt)
            {
                _meleePresentationHolds.Remove(enemyId);
                return false;
            }

            int nextHp = row["hp"]?.ToObject<int>() ?? enemy.Hp;
            bool dead = ReadBoolean(row["dead"]);
            if (!ShouldDeferMeleeState(Time.unscaledTime, hold.ReleaseAt,
                                       enemy.Hp, nextHp, dead)) return false;

            hold.PendingSnapshot = (JObject)row.DeepClone();
            presentationRow = (JObject)row.DeepClone();
            presentationRow["hp"] = enemy.Hp;
            presentationRow["dead"] = enemy.Dead;
            return true;
        }

        private void ReleaseDueMeleePresentationHolds()
        {
            if (_meleePresentationHolds.Count == 0) return;
            _dueMeleePresentationHolds.Clear();
            float now = Time.unscaledTime;
            foreach (KeyValuePair<string, MeleePresentationHold> entry in _meleePresentationHolds)
                if (now >= entry.Value.ReleaseAt) _dueMeleePresentationHolds.Add(entry.Key);
            foreach (string enemyId in _dueMeleePresentationHolds)
                ReleaseMeleePresentationHold(enemyId);
            _dueMeleePresentationHolds.Clear();
        }

        private void ReleaseMeleePresentationHold(string enemyId)
        {
            if (!_meleePresentationHolds.TryGetValue(enemyId, out MeleePresentationHold hold)) return;
            _meleePresentationHolds.Remove(enemyId);

            bool snapshotKilled = ReadBoolean(hold.PendingSnapshot?["dead"]);
            if (hold.PendingSnapshot != null)
                ApplySnapshotRow(enemyId, hold.PendingSnapshot);
            if (hold.PendingKilled != null)
                ApplyEnemyKilledNow(hold.PendingKilled);
            else if (hold.SawDeadFrame && !snapshotKilled)
                ApplyEnemyKilledNow(new JObject { ["enemyId"] = enemyId });
        }

        public struct ConeTarget
        {
            public string Id;
            public Vector3 Position;
            public float Distance;
            public float Perp;
            public float Width;
        }

        public struct MobileTarget
        {
            public string Id;
            public Vector3 Position;
            public float Distance;
        }

        /// <summary>
        /// Ближайшая живая цель к точке на земле. Используется для выбора цели
        /// по курсору: в игре с видом сверху попадать курсором точно в модель
        /// неудобно, поэтому берётся ближайшая в радиусе.
        /// </summary>
        public bool TryFindTarget(Vector3 worldPoint, float maxDistance, out string id, out Vector3 position)
        {
            return TryFindTarget(worldPoint, maxDistance, out id, out position, out _);
        }

        public bool TryFindTarget(Vector3 worldPoint, float maxDistance,
                                  out string id, out Vector3 position, out float cursorDistance)
        {
            id = null;
            position = Vector3.zero;
            cursorDistance = float.PositiveInfinity;

            float best = maxDistance * maxDistance;
            bool found = false;

            foreach (KeyValuePair<string, Enemy> entry in _enemies)
            {
                Enemy enemy = entry.Value;
                if (enemy.Dead || enemy.Root == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;

                Vector3 delta = enemy.Root.transform.position - worldPoint;
                delta.y = 0f;

                float distance = delta.sqrMagnitude;
                if (distance > best) continue;

                best = distance;
                id = entry.Key;
                position = enemy.Root.transform.position;
                cursorDistance = Mathf.Sqrt(distance);
                found = true;
            }

            return found;
        }

        /// <summary>
        /// Ближайшая видимая сущность вдоль линии выстрела. Радиус повторяет
        /// <c>enemyCombatHitRadius</c> web-клиента для авторского масштаба NPC.
        /// </summary>
        public bool TryFindTargetAlongRay(Vector3 origin, Vector3 direction, float maxDistance,
                                          out string id, out Vector3 position,
                                          out float projection, out float perpendicular)
        {
            id = null;
            position = Vector3.zero;
            projection = float.PositiveInfinity;
            perpendicular = float.PositiveInfinity;
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.0001f) return false;
            direction.Normalize();

            float bestProjection = maxDistance + 1f;
            foreach (KeyValuePair<string, Enemy> entry in _enemies)
            {
                Enemy enemy = entry.Value;
                if (enemy.Dead || enemy.Root == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;

                Vector3 delta = enemy.Root.transform.position - origin;
                delta.y = 0f;
                float along = Vector3.Dot(delta, direction);
                if (along < 0.45f || along > maxDistance || along >= bestProjection) continue;
                float side = (delta - direction * along).magnitude;
                float authoredScale = Value(enemy.Snapshot, "scale");
                if (authoredScale <= 0.01f) authoredScale = 1f;
                float hitRadius = Mathf.Max(0.5f, 0.78f * authoredScale + 0.28f);
                if (side > hitRadius) continue;

                bestProjection = along;
                id = entry.Key;
                position = enemy.Root.transform.position;
                projection = along;
                perpendicular = side;
            }

            return id != null;
        }


        private static readonly List<Renderer> CursorRenderers = new List<Renderer>();

        /// <summary>Hit every visible model part, including offset and animated creature bodies.</summary>
        public static bool RayHitsModel(GameObject root, Ray ray, out float distance)
        {
            distance = float.PositiveInfinity;
            if (root == null || !root.activeInHierarchy || ray.direction.sqrMagnitude < .000001f) return false;
            ray.direction = ray.direction.normalized;
            CursorRenderers.Clear();
            root.GetComponentsInChildren(false, CursorRenderers);
            foreach (Renderer renderer in CursorRenderers)
            {
                if (renderer == null || !renderer.enabled || renderer.forceRenderingOff
                    || renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) continue;
                // Trails, particles and threat cones are not the actor's body.
                bool mesh = renderer is SkinnedMeshRenderer skin && skin.sharedMesh != null
                    || renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null;
                if (!mesh) continue;
                // Test each part separately: the gap between an outstretched
                // weapon and the body must not enlarge every other part.
                if (renderer.bounds.IntersectRay(ray, out float hit) && hit >= 0f && hit < distance) distance = hit;
            }
            CursorRenderers.Clear();
            return !float.IsPositiveInfinity(distance);
        }

        /// <summary>Сущность под курсором: луч экрана пересекает модель (ближайшая по лучу).</summary>
        public bool TryFindTargetUnderCursor(Ray ray, out string id, out Vector3 position, out float rayDistance)
        {
            id = null;
            position = Vector3.zero;
            rayDistance = float.PositiveInfinity;
            foreach (KeyValuePair<string, Enemy> entry in _enemies)
            {
                Enemy enemy = entry.Value;
                if (enemy.Dead || enemy.Root == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;
                float distance;
                if (!RayHitsModel(enemy.Root, ray, out distance) || distance >= rayDistance) continue;
                rayDistance = distance;
                id = entry.Key;
                position = enemy.Root.transform.position;
            }
            return id != null;
        }

        /// <summary>Позиция сущности по id, если она ещё в комнате.</summary>
        public bool TryGetPosition(string id, out Vector3 position)
        {
            position = Vector3.zero;

            Enemy enemy;
            if (string.IsNullOrEmpty(id) || !_enemies.TryGetValue(id, out enemy)) return false;
            if (enemy.Root == null) return false;

            position = enemy.Root.transform.position;
            return true;
        }

        /// <summary>Visible off-hand position for the cosmetic NPC grenade arc.</summary>
        public bool TryGetGrenadeHandPosition(string id, out Vector3 position)
        {
            position = Vector3.zero;
            if (string.IsNullOrEmpty(id) || !_enemies.TryGetValue(id, out Enemy enemy)
                || enemy.Dead || enemy.CharacterView == null
                || (enemy.Gate != null && !enemy.Gate.IsVisible)) return false;
            RoaApocalypseCharacterSkin skin =
                enemy.CharacterView.GetComponent<RoaApocalypseCharacterSkin>();
            Transform hand = skin != null ? skin.VisibleHand(true) : null;
            if (hand == null) return false;
            position = hand.position;
            return true;
        }

        public bool TryGetShotOrigin(string id, string handSlot, out Vector3 position, out bool exactMuzzle)
        {
            position = Vector3.zero;
            exactMuzzle = false;
            if (string.IsNullOrEmpty(id) || !_enemies.TryGetValue(id, out Enemy enemy)
                || enemy.Root == null) return false;
            exactMuzzle = enemy.CharacterView != null && enemy.CharacterView.TryGetMuzzle(handSlot, out position);
            if (!exactMuzzle && enemy.WeaponHolder != null)
                foreach (Transform socket in enemy.WeaponHolder.GetComponentsInChildren<Transform>())
                    if (socket.name == "socket_muzzle" || socket.name == "PolygonApocalypse_Muzzle")
                    { position = socket.position; exactMuzzle = true; break; }
            if (!exactMuzzle) position = enemy.Root.transform.position + Vector3.up * 0.23f;
            return true;
        }

        /// <summary>Read-only public state used by the target forecast UI.</summary>
        public bool TryGetSnapshot(string id, out JObject snapshot)
        {
            snapshot = null;
            Enemy enemy;
            if (string.IsNullOrEmpty(id) || !_enemies.TryGetValue(id, out enemy)) return false;
            if (enemy == null || enemy.Dead || enemy.Snapshot == null) return false;
            if (enemy.Gate != null && !enemy.Gate.IsVisible) return false;
            snapshot = enemy.Snapshot;
            return true;
        }

        /// <summary>Копии видимых живых серверных снимков для мобильных меню и внешнего выбора действия.</summary>
        public void CollectPublicSnapshots(List<JObject> snapshots)
        {
            if (snapshots == null) return;
            snapshots.Clear();
            foreach (Enemy enemy in _enemies.Values)
            {
                if (enemy == null || enemy.Dead || enemy.Snapshot == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;
                snapshots.Add((JObject)enemy.Snapshot.DeepClone());
            }
        }

        /// <summary>
        /// NPC part of the mobile auto-target list, ordered by distance. Players in a PvP zone
        /// are added by RoaRemotePlayers.CollectMobileTargets.
        /// </summary>
        public void CollectMobileTargets(Vector3 origin, float maxDistance, List<MobileTarget> targets, bool medical = false)
        {
            if (targets == null) return;
            targets.Clear();
            float maxSq = maxDistance * maxDistance;
            foreach (KeyValuePair<string, Enemy> entry in _enemies)
            {
                Enemy enemy = entry.Value;
                if (enemy == null || enemy.Dead || enemy.Root == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;
                bool hostile = ReadBoolean(enemy.Snapshot?["hostileToPlayer"], true);
                bool training = ReadBoolean(enemy.Snapshot?["trainingTarget"]);
                bool prey = ReadBoolean(enemy.Snapshot?["prey"]);
                if (medical ? (hostile || training || prey || Value(enemy.Snapshot, "hp") >= Value(enemy.Snapshot, "maxHp"))
                    : (!hostile && !training && !prey)) continue;
                Vector3 delta = enemy.Root.transform.position - origin;
                delta.y = 0f;
                float sq = delta.sqrMagnitude;
                if (sq > maxSq) continue;
                targets.Add(new MobileTarget
                {
                    Id = entry.Key,
                    Position = enemy.Root.transform.position,
                    Distance = Mathf.Sqrt(sq)
                });
            }
            targets.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        }

        /// <summary>
        /// Кандидаты для конуса дробовика/огнемёта. Финальную дальность, линию огня,
        /// радиус модели и повтор токена проверяет serverValidateMultiTargetHit.
        /// </summary>
        public List<ConeTarget> FindTargetsInCone(Vector3 origin, Vector3 direction, string weaponId)
        {
            var result = new List<ConeTarget>();
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.0001f) return result;
            direction.Normalize();

            float range = weaponId == "flamethrower" ? 8f : 11f;
            foreach (KeyValuePair<string, Enemy> entry in _enemies)
            {
                Enemy enemy = entry.Value;
                if (enemy.Dead || enemy.Root == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;

                Vector3 offset = enemy.Root.transform.position - origin;
                offset.y = 0f;
                float projection = Vector3.Dot(offset, direction);
                if (projection < 0.35f || projection > range) continue;
                float perp = (offset - direction * projection).magnitude;
                float width = weaponId == "flamethrower"
                    ? 0.42f + projection * 0.24f
                    : 0.28f + projection * 0.24f + projection * projection * 0.006f;
                const float targetRadius = 0.9f;
                if (perp > width + targetRadius) continue;

                result.Add(new ConeTarget
                {
                    Id = entry.Key,
                    Position = enemy.Root.transform.position,
                    Distance = offset.magnitude,
                    Perp = perp,
                    Width = width
                });
            }

            result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            return result;
        }

        /// <summary>
        /// Ближайший объект, с которым можно взаимодействовать: труп либо живой
        /// не враждебный NPC. Возвращается копия последнего полного серверного
        /// снимка — volatile enemyFrame намеренно не меняет социальные поля и лут.
        /// </summary>
        public bool TryFindInteractable(Vector3 origin, float maxDistance,
                                        out JObject snapshot, out Vector3 position)
        {
            snapshot = null;
            position = Vector3.zero;
            float best = maxDistance * maxDistance;

            foreach (Enemy enemy in _enemies.Values)
            {
                if (enemy.Root == null || enemy.Snapshot == null) continue;
                // Скрытый туманом труп или НПС не должен предлагать «обыскать»:
                // подсказка показывала имя невидимой цели, а сервер отвечал отказом
                // по линии видимости, и игрок видел непонятную ошибку. Остальные
                // выборки целей этот же гейт уже проверяют.
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;

                bool dead = ReadBoolean(enemy.Snapshot["dead"], enemy.Dead);
                bool hostile = ReadBoolean(enemy.Snapshot["hostileToPlayer"], true);
                bool canDialogue = ReadBoolean(enemy.Snapshot["canDialogue"]);
                bool hasTrade = enemy.Snapshot["tradeOpen"]?.Type == JTokenType.Boolean
                    ? ReadBoolean(enemy.Snapshot["tradeOpen"])
                    : !string.IsNullOrEmpty(enemy.Snapshot["traderProfile"]?.ToString())
                        || !string.IsNullOrEmpty(enemy.Snapshot["traderId"]?.ToString())
                        || ReadBoolean(enemy.Snapshot["personalTrade"]);

                string service = enemy.Snapshot["service"]?.ToString();
                bool hasServiceMenu = service == "registrar" || service == "artifactLab"
                    || service == "fastTravel"
                    || !string.IsNullOrEmpty(enemy.Snapshot["stationObjectId"]?.ToString());

                if (!dead && (hostile || (!canDialogue && !hasTrade && !hasServiceMenu))) continue;
                // Добыча убитого лежит в мешке рядом с телом: пустое тело не обыскивают.
                if (dead && !(enemy.Snapshot["loot"] is JArray loot && loot.Count > 0)) continue;

                Vector3 delta = enemy.Root.transform.position - origin;
                delta.y = 0f;
                float distance = delta.sqrMagnitude;
                if (distance > best) continue;

                best = distance;
                snapshot = (JObject)enemy.Snapshot.DeepClone();
                position = enemy.Root.transform.position;
            }

            return snapshot != null;
        }

        /// <summary>Применить точечное публичное состояние NPC из ack/сделки.</summary>
        public void ApplyPublicEnemy(JObject row)
        {
            if (row == null) return;
            string id = row["id"]?.ToString();
            if (string.IsNullOrEmpty(id)) return;
            ApplySnapshotRow(id, row);
        }

        /// <summary>
        /// Apply the authoritative post-hit state while preserving the shot
        /// direction, damage and critical strength that a plain HP snapshot loses.
        /// </summary>
        public void ApplyPublicEnemyHit(JObject row, Vector3 sourceWorld,
                                        int damage, bool critical)
        {
            if (row == null) return;
            string id = row["id"]?.ToString();
            if (string.IsNullOrEmpty(id)) return;
            ApplySnapshotRow(id, row, true, sourceWorld, damage, critical);
        }

        private void OnEnable()
        {
            if (Socket == null) return;
            Socket.OnEnemySnapshot += HandleSnapshot;
            Socket.OnEnemyFrame += HandleFrame;
            Socket.OnEnemyActivityDelta += HandleActivityDelta;
            Socket.OnJoined += HandleJoined;
            Socket.OnEnemyTradeUpdated += HandleTradeUpdated;
            Socket.OnEncounterFactionHostile += HandleEncounterFactionHostile;
            Socket.OnShot += HandleEnemyShot;
            Socket.OnEnemyMelee += HandleEnemyMelee;
            Socket.OnEnemyKilled += HandleEnemyKilled;
        }

        private void OnDisable()
        {
            if (Socket == null) return;
            Socket.OnEnemySnapshot -= HandleSnapshot;
            Socket.OnEnemyFrame -= HandleFrame;
            Socket.OnEnemyActivityDelta -= HandleActivityDelta;
            Socket.OnJoined -= HandleJoined;
            Socket.OnEnemyTradeUpdated -= HandleTradeUpdated;
            Socket.OnEncounterFactionHostile -= HandleEncounterFactionHostile;
            Socket.OnShot -= HandleEnemyShot;
            Socket.OnEnemyMelee -= HandleEnemyMelee;
            Socket.OnEnemyKilled -= HandleEnemyKilled;
        }

        private void HandleJoined(JoinAck ack)
        {
            // Смена комнаты: старые сущности принадлежат прошлой сцене.
            Clear();
        }

        private void HandleTradeUpdated(JObject payload)
        {
            ApplyPublicEnemy(payload?["enemy"] as JObject);
        }

        private void HandleEncounterFactionHostile(JObject payload)
        {
            JArray rows = payload?["enemies"] as JArray;
            if (rows == null) return;
            foreach (JToken token in rows)
                ApplyPublicEnemy(token as JObject);
        }

        private void HandleEnemyShot(JObject payload)
        {
            if (!ReadBoolean(payload?["enemyShooter"])) return;
            PlayEnemyAttack(payload["shooterId"]?.ToString(), payload, true);
        }

        private void HandleEnemyMelee(JObject payload)
        {
            PlayEnemyAttack(payload?["enemyId"]?.ToString(), payload, false);
        }

        private void PlayEnemyAttack(string id, JObject payload, bool ranged)
        {
            if (string.IsNullOrEmpty(id) || !_enemies.TryGetValue(id, out Enemy enemy)) return;
            if (AttackPresentationBlocked(enemy.Dead, enemy.ReactionUntil, Time.time)) return;
            if (enemy.Snapshot != null)
            {
                if (payload?["weapon"] != null) enemy.Snapshot["weapon"] = payload["weapon"].DeepClone();
                if (payload?["equipment"] != null) enemy.Snapshot["equipment"] = payload["equipment"].DeepClone();
                if (enemy.UnifiedHumanoid) _ = RefreshHumanoidEquipment(enemy);
                else if (enemy.CarriesWeapon) _ = RefreshCreatureWeapon(enemy);
            }
            // Выстрелы NPC озвучивает общий слой эффектов через событие shoot, а
            // ближний бой не озвучивал никто: мутант замахивался и бил беззвучно.
            enemy.AttackClip = CreatureAttackClip(enemy.Snapshot, payload?["attackId"]?.ToString());
            if (!ranged && enemy.Root != null && !IsMourner(enemy))
            {
                string meleeWeapon = payload?["weapon"]?.ToString();
                RoaAudio.Active?.PlayMeleeSwing(enemy.Root.transform.position,
                    string.IsNullOrEmpty(meleeWeapon) ? "fists" : meleeWeapon);
            }
            bool windupAnimated = Time.time < enemy.AttackWindupUntil;
            enemy.ThreatActive = false;
            enemy.ThreatRemaining = 0f;
            enemy.ActionUntil = Mathf.Max(enemy.ActionUntil, Time.time + 0.45f);
            enemy.Moving = false;
            enemy.PresentationMoving = false;
            enemy.Velocity = Vector3.zero;
            enemy.PresentationVelocity = Vector3.zero;
            if (AnimateAttackAtImpact(ranged, windupAnimated))
            {
                enemy.Clip = string.Empty;
                if (enemy.CharacterView != null) enemy.CharacterView.PlayAttack();
                else PlayClip(enemy, enemy.AttackClip);
            }
        }

        private void HandleEnemyKilled(JObject payload)
        {
            string id = payload?["enemyId"]?.ToString();
            if (string.IsNullOrEmpty(id) || !_enemies.ContainsKey(id)) return;
            if (MeleePresentationHeld(id))
            {
                _meleePresentationHolds[id].PendingKilled = (JObject)payload.DeepClone();
                return;
            }

            _meleePresentationHolds.Remove(id);
            ApplyEnemyKilledNow(payload);
        }

        private void ApplyEnemyKilledNow(JObject payload)
        {
            string id = payload?["enemyId"]?.ToString();
            if (string.IsNullOrEmpty(id) || !_enemies.TryGetValue(id, out Enemy enemy)) return;
            bool newlyDead = !enemy.Dead;
            if (newlyDead && enemy.CorpseGrounding != null && enemy.Root != null
                && payload?["sourceX"] != null && payload["sourceZ"] != null)
                enemy.CorpseGrounding.SetImpactDirection(enemy.Root.transform.position - RoaCoords.ToUnity(
                    Value(payload, "sourceX"), Value(payload, "sourceZ")));
            if (newlyDead && enemy.CharacterView != null
                && payload?["sourceX"] != null && payload["sourceZ"] != null)
            {
                enemy.CharacterView.PrepareDeath(RoaCoords.ToUnity(
                    Value(payload, "sourceX"), Value(payload, "sourceZ")));
            }
            // Смерть существа была полностью беззвучной.
            if (newlyDead && enemy.Root != null)
                RoaAudio.Active?.PlayCreatureDown(enemy.Root.transform.position);
            enemy.Dead = true;
            enemy.Moving = false;
            enemy.PresentationMoving = false;
            enemy.Velocity = Vector3.zero;
            enemy.PresentationVelocity = Vector3.zero;
            enemy.ActionUntil = 0f;
            enemy.ReactionUntil = 0f;
            enemy.ThreatActive = false;
            enemy.ThreatRemaining = 0f;
            if (payload["x"] != null && payload["z"] != null)
            {
                enemy.TargetPosition = RoaCoords.ToUnity(Value(payload, "x"), Value(payload, "z"));
                if (enemy.Root != null) enemy.Root.transform.position = RoaNetworkActorMotion.GroundedPosition(
                    enemy.TargetPosition, enemy.Root.transform.position.y);
            }
            else if (enemy.Root != null)
            {
                enemy.TargetPosition = enemy.Root.transform.position;
            }
            enemy.SmoothVelocity = Vector3.zero;
            SetPresentationBodyAlive(enemy.BodyCollider, enemy.BodyRigidbody, false);
            if (enemy.Snapshot != null)
            {
                enemy.Snapshot["dead"] = true;
                enemy.Snapshot["hp"] = 0;
            }
            enemy.Clip = string.Empty;
            if (enemy.CharacterView != null) enemy.CharacterView.SetDead(true);
            else PlayClip(enemy, "death");
        }

        private void HandleActivityDelta(JObject payload)
        {
            JArray activities = payload?["activities"] as JArray;
            if (activities == null) return;
            foreach (JToken token in activities)
            {
                JObject row = token as JObject;
                string id = row?["id"]?.ToString();
                JArray activity = row?["a"] as JArray;
                if (string.IsNullOrEmpty(id) || activity == null || activity.Count < 6
                    || !_enemies.TryGetValue(id, out Enemy enemy)) continue;

                int revision = activity[0]?.ToObject<int>() ?? 0;
                if (revision <= enemy.ActivityRevision) continue;
                enemy.ActivityRevision = revision;
                if (enemy.Snapshot == null) enemy.Snapshot = new JObject { ["id"] = id };

                string type = activity[1]?.ToString() ?? string.Empty;
                enemy.Snapshot["activityRevision"] = revision;
                enemy.Snapshot["activityType"] = type;
                enemy.Snapshot["goalActivity"] = type;
                enemy.Snapshot["activityPhase"] = activity[2]?.ToString() ?? string.Empty;
                enemy.Snapshot["visualAction"] = activity[3]?.ToString() ?? string.Empty;
                JToken facing = activity[4];
                enemy.Snapshot["activityFacing"] = facing == null || facing.Type == JTokenType.Null
                    ? JValue.CreateNull()
                    : facing.DeepClone();
                enemy.Snapshot["serviceAvailable"] = (activity[5]?.ToObject<int>() ?? 0) != 0;

                string label = ScheduleLabel(type);
                if (!string.IsNullOrEmpty(label)) enemy.Snapshot["scheduleLabel"] = label;
                if (facing != null && facing.Type != JTokenType.Null)
                    enemy.TargetYawDeg = RoaCoords.AngleToYawDeg(facing.ToObject<float>());
            }
        }

        private static string ScheduleLabel(string activity)
        {
            if (activity == "work") return "работает";
            if (activity == "eat") return "ест";
            if (activity == "shop") return "торгует";
            if (activity == "patrol") return "патрулирует";
            if (activity == "guard") return "на посту";
            if (activity == "rest") return "отдыхает";
            if (activity == "social") return "общается";
            if (activity == "combat") return "тревога";
            if (activity == "dialogue") return "разговор";
            return string.Empty;
        }

        /// <summary>
        /// Полный снимок: он и только он задаёт состав. Кого нет в снимке —
        /// того больше нет в комнате.
        /// </summary>
        private void HandleSnapshot(JObject payload)
        {
            JArray rows = payload["enemies"] as JArray;
            if (rows == null) return;

            var seen = new HashSet<string>();

            foreach (JToken row in rows)
            {
                JObject enemy = row as JObject;
                if (enemy == null) continue;

                string id = enemy["id"]?.ToString();
                if (string.IsNullOrEmpty(id)) continue;

                seen.Add(id);
                ApplySnapshotRow(id, enemy);
            }

            var stale = new List<string>();
            foreach (string id in _enemies.Keys)
                if (!seen.Contains(id)) stale.Add(id);

            foreach (string id in stale) Remove(id);
        }

        private void ApplySnapshotRow(string id, JObject row)
        {
            ApplySnapshotRow(id, row, false, Vector3.zero, 0, false);
        }

        private void ApplySnapshotRow(string id, JObject row, bool confirmedHit,
                                      Vector3 hitSource, int hitDamage, bool hitCritical)
        {
            if (!confirmedHit && TryDeferMeleeSnapshot(id, row, out JObject presentationRow))
                row = presentationRow;

            Enemy enemy;
            if (!_enemies.TryGetValue(id, out enemy))
            {
                enemy = Create(id, row);
                if (enemy == null) return;
            }

            float x = Value(row, "x");
            float z = Value(row, "z");
            Vector3 position = RoaCoords.ToUnity(x, z);

            int previousHp = enemy.Hp;
            int nextHp = row["hp"]?.ToObject<int>() ?? previousHp;

            bool wasDead = enemy.Dead;
            bool snapshotDead = ReadBoolean(row["dead"]);
            bool resolvedDead = ResolveSnapshotDeadState(wasDead, snapshotDead);
            bool acceptPosition = !wasDead || snapshotDead;
            if (acceptPosition) enemy.TargetPosition = position;
            enemy.Velocity = resolvedDead
                ? Vector3.zero
                : RoaCoords.VelocityToUnity(Value(row, "vx"), Value(row, "vz"));
            enemy.Moving = !resolvedDead && ReadBoolean(row["moving"]);
            enemy.Dead = resolvedDead;
            enemy.LastPacketTime = Time.time;
            int snapshotRevision = row["activityRevision"]?.ToObject<int>() ?? enemy.ActivityRevision;
            // Взгляд из полного снимка: пакет активности с той же ревизией клиент
            // уже не примет, и НПС, повёрнутый в сцене к своей стойке, у вошедшего
            // позже игрока смотрел бы куда попало. Берём его один раз — на новой ревизии.
            if (snapshotRevision > enemy.ActivityRevision && row["activityFacing"] is JValue snapshotFacing
                && snapshotFacing.Type != JTokenType.Null)
                enemy.TargetYawDeg = RoaCoords.AngleToYawDeg(snapshotFacing.ToObject<float>());
            enemy.ActivityRevision = snapshotRevision;
            enemy.Hp = resolvedDead ? 0 : nextHp;
            string previousAction = enemy.Snapshot?["visualAction"]?.ToString();
            string nextAction = row["visualAction"]?.ToString();
            string previousStart = enemy.Snapshot?["visualActionStartedAt"]?.ToString();
            string nextStart = row["visualActionStartedAt"]?.ToString();
            if (nextAction == "emerge" && (previousAction != nextAction || previousStart != nextStart))
                enemy.EmergenceStartedAt = Time.time - (row["emergeMs"] != null ? 1.5f - Value(row, "emergeMs") / 1000f : 0f);
            enemy.Snapshot = (JObject)row.DeepClone();
            // Сервер присылает speechMs — сколько реплике осталось висеть, и делает
            // это заново в каждом снимке. Клиент же читал speechUntil, которого в
            // протоколе нет вовсе, поэтому пузыри NPC не показывались никогда.
            // Переводим остаток в локальный срок при получении снимка.
            long speechMs = row["speechMs"]?.ToObject<long>() ?? 0L;
            string speechLine = row["speechText"]?.ToString();
            enemy.SpeechUntilMs = speechMs > 0 && !string.IsNullOrWhiteSpace(speechLine)
                ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + speechMs
                : 0L;
            enemy.Snapshot["dead"] = resolvedDead;
            enemy.Snapshot["moving"] = enemy.Moving;
            if (resolvedDead) enemy.Snapshot["hp"] = 0;
            SetPresentationBodyAlive(enemy.BodyCollider, enemy.BodyRigidbody, !resolvedDead);

            if (resolvedDead)
            {
                enemy.Moving = false;
                enemy.PresentationMoving = false;
                enemy.Velocity = Vector3.zero;
                enemy.PresentationVelocity = Vector3.zero;
                enemy.SmoothVelocity = Vector3.zero;
                enemy.ActionUntil = 0f;
                enemy.ReactionUntil = 0f;
                enemy.ThreatActive = false;
                enemy.ThreatRemaining = 0f;
                if (acceptPosition && enemy.Root != null)
                    enemy.Root.transform.position = RoaNetworkActorMotion.GroundedPosition(
                        enemy.TargetPosition, enemy.Root.transform.position.y);
            }
            else if (previousHp > 0 && nextHp > 0 && nextHp < previousHp)
            {
                enemy.ReactionUntil = Mathf.Max(enemy.ReactionUntil, Time.time + 0.28f);
            }

            if (enemy.CharacterView != null)
            {
                if (resolvedDead && !wasDead && confirmedHit)
                    enemy.CharacterView.PrepareDeath(hitSource);
                enemy.CharacterView.SetDead(enemy.Dead);
                if (!enemy.Dead && previousHp > 0 && nextHp > 0 && nextHp < previousHp)
                {
                    if (confirmedHit)
                        enemy.CharacterView.PlayHit(hitSource, hitDamage, hitCritical);
                    else enemy.CharacterView.PlayHit();
                }
                if (enemy.CharacterView.Ready) _ = RefreshHumanoidEquipment(enemy);
            }
            else if (enemy.CarriesWeapon) _ = RefreshCreatureWeapon(enemy);

            if (enemy.Root != null && enemy.Root.transform.position == Vector3.zero)
                enemy.Root.transform.position = position;

            float scale = Value(row, "scale");
            if (enemy.Root != null && enemy.MachineHead == null && scale > 0.01f)
                enemy.Root.transform.localScale = Vector3.one * scale;
        }

        private Enemy Create(string id, JObject row)
        {
            if (ReadBoolean(row["trainingTarget"]))
            {
                GameObject target = RoaTutorialProps.Build("target", transform);
                var dummy = new Enemy { Root = target, Gate = target.AddComponent<RoaVisibilityGate>(),
                    Snapshot = (JObject)row.DeepClone(), LastPacketTime = Time.time,
                    BodyRadius = 0.45f, ContactFallbackAngleDeg = StableContactAngle(id) };
                dummy.BodyCollider = InstallPresentationBody(target, PresentationBodyProfile("", false),
                    out dummy.BodyRigidbody);
                _enemies[id] = dummy;
                return dummy;
            }
            string key = RoaEnemyModels.ResolveKey(
                row["modelKey"]?.ToString(),
                row["visual"]?.ToString(),
                row["species"]?.ToString());

            // The guard's legacy equipment model key may be normalised to a mutant
            // by older servers. Its machine species and room identity are authoritative.
            bool circuitGuard = row["species"]?.ToString() == "machine" && Socket?.Session?.LocationId == "coreLabCircuit";
            if (circuitGuard) key = "circuitLabGuard";
            bool unifiedHumanoid = !circuitGuard && RoaEnemyModels.IsUnifiedHumanoid(
                row["modelKey"]?.ToString(),
                row["visual"]?.ToString(),
                row["species"]?.ToString());

            string path = unifiedHumanoid || circuitGuard ? string.Empty : RoaEnemyModels.Url(key);

            // Путь в карте моделей относительный — glTFast требует абсолютный URI
            // и без префикса падает с "URI must be absolute".
            string url = string.IsNullOrEmpty(path) ? string.Empty : BaseUrl.TrimEnd('/') + path;

            if (!unifiedHumanoid && !circuitGuard && string.IsNullOrEmpty(url))
            {
                // Неизвестная модель — молча пропускать нельзя: в комнате
                // окажется невидимый противник, который стреляет.
                Debug.LogWarning("[ROA] Нет модели для существа: modelKey='"
                    + row["modelKey"] + "' visual='" + row["visual"] + "'");
                return null;
            }

            string name = row["name"]?.ToString();
            var root = new GameObject("Enemy:" + (string.IsNullOrEmpty(name) ? id : name));
            root.transform.SetParent(transform, false);
            RoaKromkaMutantPresentation mutantPresentation = root.AddComponent<RoaKromkaMutantPresentation>();
            if (!circuitGuard) mutantPresentation.Configure(row["creatureTypeId"]?.ToString(), key, id);
            BodyProfile bodyProfile = PresentationBodyProfile(key, unifiedHumanoid);

            var enemy = new Enemy
            {
                Root = root,
                Gate = root.AddComponent<RoaVisibilityGate>(),
                KromkaPresentation = mutantPresentation,
                UnifiedHumanoid = unifiedHumanoid,
                CarriesWeapon = !unifiedHumanoid && CreatureWeaponModels.Contains(key),
                YawOffset = unifiedHumanoid ? 0f : RoaEnemyModels.YawOffset(key),
                NameplateLift = unifiedHumanoid ? DefaultNameplateLift : NameplateLiftFor(key),
                Snapshot = (JObject)row.DeepClone(),
                LastPacketTime = Time.time,
                BodyRadius = bodyProfile.Radius,
                ContactFallbackAngleDeg = StableContactAngle(id),
                ActivityPhase01 = StableActivityPhase01(id)
            };
            if (row["visualAction"]?.ToString() == "emerge")
                enemy.EmergenceStartedAt = Time.time - (row["emergeMs"] != null ? 1.5f - Value(row, "emergeMs") / 1000f : 0f);
            enemy.BodyCollider = InstallPresentationBody(root, bodyProfile,
                out enemy.BodyRigidbody);

            if (circuitGuard)
            {
                var prefab = Resources.Load<GameObject>("Kromka/Kromka_CircuitLabGuard");
                if (prefab == null)
                {
                    Debug.LogError("[ROA] Missing authored Circuit guard prefab.");
                    Destroy(root);
                    return null;
                }
                Transform model = Instantiate(prefab, root.transform, false).transform;
                enemy.VisualRoot = model;
                enemy.VisualBaseLocalPosition = model.localPosition;
                enemy.MachineHead = model.Find("OpticalHead");
                if (enemy.MachineHead != null) enemy.MachineHeadRest = enemy.MachineHead.localRotation;
                enemy.Gate.Invalidate();
            }
            _enemies[id] = enemy;
            if (unifiedHumanoid)
            {
                var viewRoot = new GameObject("View");
                viewRoot.transform.SetParent(root.transform, false);
                enemy.VisualRoot = viewRoot.transform;
                enemy.VisualBaseLocalPosition = viewRoot.transform.localPosition;
                enemy.CharacterView = viewRoot.AddComponent<RoaCharacterView>();
                enemy.CharacterView.OnVisualChanged += enemy.Gate.Invalidate;
                _ = LoadHumanoidGuarded(enemy, HumanoidAppearance(row));
            }
            else if (!circuitGuard)
            {
                _ = LoadModelGuarded(enemy, url, key, id);
            }

            return enemy;
        }

        private async Task LoadHumanoidGuarded(Enemy enemy, JObject appearance)
        {
            try
            {
                if (enemy == null || enemy.CharacterView == null) return;
                await enemy.CharacterView.Load(BaseUrl, appearance);
                if (enemy.Root == null || enemy.CharacterView == null) return;
                enemy.CharacterView.SetDead(enemy.Dead);
                await RefreshHumanoidEquipment(enemy);
                if (enemy.Gate != null) enemy.Gate.Invalidate();
            }
            catch (MissingReferenceException)
            {
                // NPC покинул комнату во время загрузки общей модели.
            }
            catch (System.Exception error)
            {
                if (enemy == null || enemy.Root == null || enemy.CharacterView == null) return;
                Debug.LogError("[ROA] Сбой загрузки unified humanoid NPC: " + error);
            }
        }

        private async Task RefreshHumanoidEquipment(Enemy enemy)
        {
            if (enemy == null || enemy.Root == null || enemy.CharacterView == null
                || !enemy.CharacterView.Ready || enemy.Snapshot == null) return;

            JObject equipment = EnemyEquipment(enemy.Snapshot);
            string weapon = equipment["weapon"]?.ToString() ?? "fists";
            await Task.WhenAll(
                enemy.CharacterView.EquipWeapon(BaseUrl, weapon),
                enemy.CharacterView.EquipItems(BaseUrl, equipment));
            enemy.CharacterView.ApplyWeaponModifications(enemy.Snapshot["weaponVisuals"] as JObject
                ?? new JObject { ["weapon"] = new JObject { ["weaponMods"] = enemy.Snapshot["weaponMods"] as JObject ?? new JObject() } });
            if (enemy.Gate != null) enemy.Gate.Invalidate();
        }

        private static JObject EnemyEquipment(JObject row)
        {
            JObject source = row?["equipment"] as JObject ?? new JObject();
            var result = new JObject();
            foreach (string slot in new[] { "weapon", "offhand", "armor", "helmet", "boots", "backpack" })
                result[slot] = BaseItemId(source[slot]?.ToString() ?? string.Empty);
            if (string.IsNullOrEmpty(result["weapon"]?.ToString()))
                result["weapon"] = BaseItemId(row?["weapon"]?.ToString() ?? "fists");
            return result;
        }

        private static string BaseItemId(string id)
        {
            if (string.IsNullOrEmpty(id) || !id.StartsWith("ui_")) return id;
            string[] parts = id.Split('_');
            return parts.Length == 4 ? parts[1] : id;
        }

        /// <summary>Детерминированная внешность — тот же FNV-1a seed, что в web 05f.</summary>
        private static JObject HumanoidAppearance(JObject row)
        {
            if (row?["appearance"] is JObject authored) return (JObject)authored.DeepClone();

            string seed = string.Join("|", new[]
            {
                row?["id"]?.ToString() ?? string.Empty,
                row?["name"]?.ToString() ?? string.Empty,
                row?["role"]?.ToString() ?? string.Empty,
                row?["faction"]?.ToString() ?? string.Empty,
                row?["visual"]?.ToString() ?? string.Empty,
                row?["modelKey"]?.ToString() ?? string.Empty
            });
            uint hash = 2166136261u;
            unchecked
            {
                foreach (char c in seed)
                {
                    hash ^= c;
                    hash *= 16777619u;
                }
            }

            string sex = (hash & 1u) == 0u ? "female" : "male";
            string[] hairs = { "shaved", "short_crop", "tied_back" };
            string hair = hairs[(int)((hash >> 7) % (uint)hairs.Length)];
            if (sex == "female" && hair == "short_crop") hair = "tied_back";
            if (sex == "male" && hair == "tied_back") hair = "short_crop";

            return new JObject
            {
                ["schema"] = "realm.character-appearance.v1",
                ["sex"] = sex,
                ["hairId"] = hair,
                ["skinToneId"] = "skin_03",
                ["hairColorId"] = "hair_0" + (1 + ((hash >> 11) % 8u))
            };
        }

        /// <summary>
        /// Обёртка над загрузкой. Задача запускается без ожидания, а исключение
        /// в такой задаче никто не наблюдает: без этого перехвата сбой выглядит
        /// как «модель просто не появилась», без единой строки в консоли.
        /// </summary>
        private async Task LoadModelGuarded(Enemy enemy, string url, string modelKey, string id)
        {
            try
            {
                await LoadModel(enemy, url, modelKey, id);
            }
            catch (MissingReferenceException)
            {
                // Существо покинуло комнату или остановился Play Mode, пока
                // качалась модель. Это штатная гонка, а не сбой.
            }
            catch (System.Exception error)
            {
                Debug.LogError("[ROA] Сбой загрузки модели существа " + url + ": " + error);
            }
        }

        private async Task LoadModel(Enemy enemy, string url, string modelKey, string id)
        {
            GltfImport import = await LoadCached(url);

            if (import == null)
            {
                // Молчать нельзя: в комнате окажется невидимая сущность,
                // которая ходит и стреляет.
                Debug.LogError("[ROA] Модель существа не загрузилась: " + url);
                return;
            }

            if (enemy.Root == null) return;

            var model = new GameObject("EnemyModel:" + modelKey);
            model.transform.SetParent(enemy.Root.transform, false);
            if (!await import.InstantiateMainSceneAsync(model.transform))
            {
                Destroy(model);
                Debug.LogError("[ROA] Экземпляр модели существа не создан: " + url);
                return;
            }

            if (enemy.Root == null) { Destroy(model); return; }
            RoaEnemyModels.RestoreApprovedScale(modelKey, model.transform);
            enemy.VisualRoot = model.transform;
            enemy.VisualBaseLocalPosition = model.transform.localPosition;

            // У части существ клипы свои, а часть моделей — статичный меш.
            enemy.Animation = model.GetComponentInChildren<Animation>();
            RoaCreatureLegBend.Bind(modelKey, model.transform, enemy.Animation);
            enemy.CorpseGrounding = model.AddComponent<RoaCorpseGrounding>();
            var deathProfile=RoaHybridRagdoll.ForModel(modelKey);
            if(deathProfile!=null)enemy.CorpseGrounding.ConfigureHybrid(deathProfile.id);
            float pitch = 0f;
            GameObject packPrefab = RoaEnemyModels.OwnsVisual(modelKey)
                ? null : RoaApocalypseModels.Creature(modelKey, id, out pitch);
            if (packPrefab != null)
                RoaApocalypseVisuals.AttachStatic(model.transform, packPrefab, 0f, pitch);
            else if (!RoaEnemyModels.OwnsVisual(modelKey))
                Debug.LogWarning("[ROA] No PolygonApocalypse creature model for " + modelKey);
            if (enemy.Animation != null)
            {
                enemy.Animation.wrapMode = WrapMode.Loop;
                PlayClip(enemy, enemy.Dead ? "death" : "idle");
            }

            if (enemy.CarriesWeapon) await RefreshCreatureWeapon(enemy);
            enemy.Gate?.Invalidate();
        }

        // Тип телосложения для брони существа: под её кости подбирается ближайший
        // авторский вариант скина. Мутант крупный → male_large, гуль суше → medium.
        private static string CreatureArmorBodyKey(Enemy enemy)
        {
            string key = RoaEnemyModels.ResolveKey(
                enemy?.Snapshot?["modelKey"]?.ToString(),
                enemy?.Snapshot?["visual"]?.ToString(),
                enemy?.Snapshot?["species"]?.ToString());
            return key == "enemyGhoul" || key == "kromkaBurned" ? "male_medium" : "male_large";
        }

        /// <summary>
        /// Броня и оружие существа-гуманоида (супермутант, гуль). Их GLB несёт
        /// полный humanoid-скелет, поэтому броня перепривязывается к их костям по
        /// имени (RoaEquipmentView, как у людей), а оружие цепляется к hand_r и
        /// совмещается узлом socket_grip_r с центром кисти. Обновляется по
        /// серверному снимку. Звери сюда не попадают.
        /// </summary>
        private async Task RefreshCreatureWeapon(Enemy enemy)
        {
            if (enemy == null || enemy.Root == null || !enemy.CarriesWeapon) return;
            // Snapshots can arrive while glTFast is still building the skin.
            // Do not cache the temporary Enemy/Silhouette-only hierarchy as a
            // skeleton: equipment would then retry forever with no hand bones.
            if (enemy.VisualRoot == null || enemy.Animation == null) return;

            JObject equipment = EnemyEquipment(enemy.Snapshot);

            // Кости строятся один раз из загруженного скелета существа.
            if (enemy.CreatureBones == null || !enemy.CreatureBones.ContainsKey("hand_r"))
                enemy.CreatureBones = CollectBones(enemy.VisualRoot);
            if (!enemy.CreatureBones.ContainsKey("hand_r")) return;

            // Броня: перепривязка утверждённых скинов к костям существа.
            if (enemy.CreatureBones.Count > 0)
            {
                if (enemy.CreatureEquipment == null) enemy.CreatureEquipment = new RoaEquipmentView();
                await enemy.CreatureEquipment.Apply(BaseUrl, equipment,
                    CreatureArmorBodyKey(enemy), enemy.Root.transform, enemy.CreatureBones);
                if (enemy.Root == null) return;
            }

            // Оружие в руке.
            string weaponId = equipment["weapon"]?.ToString() ?? "fists";
            string modelId = string.IsNullOrEmpty(weaponId) || weaponId == "fists"
                ? string.Empty : weaponId;
            if (modelId != enemy.WeaponModelId)
            {
                enemy.WeaponModelId = modelId;
                if (enemy.WeaponHolder != null)
                {
                    Destroy(enemy.WeaponHolder);
                    enemy.WeaponHolder = null;
                }
                if (!string.IsNullOrEmpty(modelId))
                    await AttachCreatureWeapon(enemy, modelId);
            }
            enemy.Gate?.Invalidate();
        }

        private async Task AttachCreatureWeapon(Enemy enemy, string modelId)
        {
            Transform hand = FindDeepChild(enemy.Root.transform, "hand_r");
            if (hand == null) return;

            string url = BaseUrl.TrimEnd('/')
                + "/assets/models/weapons/weapon_" + RoaApocalypseModels.WeaponRig(modelId) + ".glb";
            GltfImport import = await LoadCached(url);
            if (import == null || enemy.Root == null || enemy.WeaponModelId != modelId) return;

            var holder = new GameObject("CreatureWeapon:" + modelId);
            holder.transform.SetParent(hand, false);
            if (!await import.InstantiateMainSceneAsync(holder.transform)
                || enemy.Root == null || enemy.WeaponModelId != modelId)
            {
                Destroy(holder);
                return;
            }

            // Совместить рукоять оружия с центром кисти: socket_grip_r → начало
            // hand_r. Точная доводка поворота — по визуальной проверке.
            Transform grip = FindDeepChild(holder.transform, "socket_grip_r");
            if (grip != null)
                holder.transform.localPosition =
                    -holder.transform.InverseTransformPoint(grip.position);

            // На оружии врага метка тира: по ней видно, насколько он опасен.
            RoaApocalypseModels.MarkItem(RoaApocalypseVisuals.AttachStatic(holder.transform,
                RoaApocalypseModels.Weapon(modelId), 180f), modelId);

            enemy.WeaponHolder = holder;
        }

        private static Dictionary<string, Transform> CollectBones(Transform root)
        {
            var bones = new Dictionary<string, Transform>();
            if (root == null) return bones;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (!bones.ContainsKey(t.name)) bones[t.name] = t;
            return bones;
        }

        private static Transform FindDeepChild(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindDeepChild(root.GetChild(i), name);
                if (found != null) return found;
            }
            return null;
        }

        internal static Task<GltfImport> LoadCached(string url)
        {
            Task<GltfImport> cached;
            if (ModelCache.TryGetValue(url, out cached)) return cached;

            Task<GltfImport> loading = LoadImport(url);
            ModelCache[url] = loading;
            return loading;
        }

        private static async Task<GltfImport> LoadImport(string url)
        {
            var settings = new ImportSettings { AnimationMethod = AnimationMethod.Legacy };
            var import = new GltfImport();

            if (!await RoaEnemyModels.LoadAuthoredSkin(import, RoaModelUrl.Lite(url), settings))
            {
                import.Dispose();

                // Неудачную загрузку из кеша убираем: иначе одна сетевая
                // ошибка навсегда оставила бы модель отсутствующей.
                ModelCache.Remove(url);
                return null;
            }

            return import;
        }

        /// <summary>
        /// Volatile-кадр: двигает уже известных. Незнакомый id игнорируется —
        /// его появление придёт снимком.
        /// </summary>
        private void HandleFrame(EnemyFrameEvent frame)
        {
            if (frame.Enemies == null) return;

            foreach (JToken row in frame.Enemies)
            {
                JObject data = row as JObject;
                if (data == null) continue;

                string id = data["id"]?.ToString();
                if (string.IsNullOrEmpty(id)) continue;

                Enemy enemy;
                if (!_enemies.TryGetValue(id, out enemy)) continue;

                enemy.LastPacketTime = Time.time;

                int flags = data["flags"]?.ToObject<int>() ?? 0;
                bool frameReportsDead = (flags & EnemyFrameFlags.Dead) != 0;
                bool wasDead = enemy.Dead;
                int previousHp = enemy.Hp;
                int frameHp = data["hp"]?.ToObject<int>() ?? previousHp;
                bool deferredDeadFrame = frameReportsDead && MeleePresentationHeld(id);
                bool deferredDamageFrame = MeleePresentationHeld(id)
                    && frameHp < previousHp;
                if (deferredDeadFrame)
                {
                    _meleePresentationHolds[id].SawDeadFrame = true;
                }
                else if (frameReportsDead)
                {
                    _meleePresentationHolds.Remove(id);
                }
                bool deadFrame = ResolveFrameDeadState(
                    enemy.Dead, frameReportsDead, deferredDeadFrame);
                if (!wasDead || frameReportsDead)
                    enemy.TargetPosition = RoaCoords.ToUnity(Value(data, "x"), Value(data, "z"));
                enemy.Moving = !deferredDeadFrame && !deadFrame
                    && (flags & EnemyFrameFlags.Moving) != 0;
                enemy.Dead = deadFrame;
                enemy.Hp = ResolveFrameHealth(previousHp, frameHp, deadFrame,
                    deferredDamageFrame);
                enemy.Velocity = enemy.Moving
                    ? RoaCoords.VelocityToUnity(Value(data, "vx"), Value(data, "vz"))
                    : Vector3.zero;
                SetPresentationBodyAlive(enemy.BodyCollider, enemy.BodyRigidbody, !enemy.Dead);
                if (!wasDead && enemy.Dead)
                {
                    enemy.Moving = false;
                    enemy.PresentationMoving = false;
                    enemy.Velocity = Vector3.zero;
                    enemy.PresentationVelocity = Vector3.zero;
                    enemy.SmoothVelocity = Vector3.zero;
                    enemy.ActionUntil = 0f;
                    enemy.ReactionUntil = 0f;
                    if (enemy.Root != null) enemy.Root.transform.position = RoaNetworkActorMotion.GroundedPosition(
                        enemy.TargetPosition, enemy.Root.transform.position.y);
                }
                else if (!deferredDamageFrame && previousHp > 0
                    && enemy.Hp > 0 && enemy.Hp < previousHp)
                {
                    enemy.ReactionUntil = Mathf.Max(enemy.ReactionUntil,
                        Time.time + 0.28f);
                    if (enemy.CharacterView != null) enemy.CharacterView.PlayHit();
                }

                if (enemy.Snapshot != null)
                {
                    enemy.Snapshot["hp"] = enemy.Hp;
                    enemy.Snapshot["dead"] = enemy.Dead;
                    enemy.Snapshot["moving"] = enemy.Moving;
                    enemy.Snapshot["crouching"] = (flags & EnemyFrameFlags.Crouching) != 0;
                    enemy.Snapshot["looted"] = (flags & EnemyFrameFlags.Searched) != 0;
                    enemy.Snapshot["hostileToPlayer"] =
                        (flags & EnemyFrameFlags.HostileToViewer) != 0;
                    if (data["aiState"] != null)
                        enemy.Snapshot["aiState"] = data["aiState"].ToString();
                }

                // lookX/lookZ — абсолютная серверная точка, а не направление.
                if (!enemy.Dead && (flags & EnemyFrameFlags.HasLook) != 0)
                {
                    enemy.LookPoint = RoaCoords.ToUnity(Value(data, "lookX"), Value(data, "lookZ"));
                    Vector3 look = enemy.LookPoint - enemy.TargetPosition;
                    look.y = 0f;
                    if (look.sqrMagnitude > 0.0001f)
                        enemy.TargetYawDeg = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
                }

                bool threat = !enemy.Dead
                    && (flags & EnemyFrameFlags.AttackTelegraph) != 0
                    && Value(data, "attackMs") > 0f;
                bool started = threat && !enemy.ThreatActive;
                enemy.ThreatActive = threat;
                enemy.ThreatConeRange = threat ? Value(data, "attackRange") : 0f;
                enemy.ThreatConeDegrees = threat ? Value(data, "attackConeDegrees") : 0f;
                enemy.ThreatRemaining = threat ? Value(data, "attackMs") / 1000f : 0f;
                enemy.ThreatWindow = threat
                    ? Mathf.Max(enemy.ThreatRemaining, Value(data, "attackWindowMs") / 1000f) : 0f;
                enemy.ThreatRanged = threat
                    && (flags & EnemyFrameFlags.RangedAttackTelegraph) != 0;
                enemy.ThreatTargetsLocalPlayer = threat
                    && string.Equals(data["attackTargetId"]?.ToString(), Socket?.Session?.Id,
                        StringComparison.Ordinal);
                if (threat)
                {
                    enemy.Moving = false;
                    enemy.Velocity = Vector3.zero;
                }

                if (threat && enemy.ThreatView == null && enemy.Root != null)
                    enemy.ThreatView = enemy.Root.AddComponent<RoaEnemyThreatTelegraph>();

                if (started)
                {
                    enemy.AttackClip = CreatureAttackClip(enemy.Snapshot, data["attackId"]?.ToString());
                    // Небольшой запас поглощает джиттер между volatile frame и
                    // надёжным enemyMelee, не запуская второй замах после контакта.
                    float contactPoint = RoaCreatureAnimationCatalog.Impact01(enemy.AttackClip);
                    float followThrough = enemy.CharacterView == null
                        ? RoaCreatureAnimationCatalog.FollowThrough(enemy.ThreatWindow, contactPoint) : 0f;
                    enemy.AttackWindupUntil = Time.time + enemy.ThreatRemaining + 0.36f;
                    enemy.ActionUntil = Mathf.Max(enemy.ActionUntil,
                        Time.time + AttackRootLockSeconds(
                            enemy.ThreatRemaining, enemy.ThreatRanged),
                        Time.time + enemy.ThreatRemaining + (enemy.ThreatRanged ? 0f : followThrough));
                    enemy.Clip = string.Empty;
                    if (!AttackPresentationBlocked(enemy.Dead, enemy.ReactionUntil, Time.time)
                        && AnimateAttackAtTelegraph(enemy.ThreatRanged))
                    {
                        if (enemy.CharacterView != null)
                            enemy.CharacterView.PlayAttack(
                                RoaMeleeGrip.SwingSecondsForImpact(enemy.ThreatRemaining));
                        else PlayClip(enemy, enemy.AttackClip, enemy.ThreatWindow, enemy.ThreatRemaining);
                    }
                    if (enemy.ThreatTargetsLocalPlayer)
                        RoaAudio.Active?.PlayThreatWarning(enemy.ThreatRanged);
                }
            }
        }

        private void Update()
        {
            ReleaseDueMeleePresentationHolds();

            foreach (Enemy enemy in _enemies.Values)
            {
                if (enemy.Root == null) continue;

                float sincePacket = Time.time - enemy.LastPacketTime
                    + RoaNetworkActorMotion.OneWayLatencySeconds(
                        Socket != null ? Socket.PingMs : -1f,
                        Mathf.Min(MaxExtrapolationSeconds, 0.22f));
                Transform t = enemy.Root.transform;
                bool motionLocked = CombatMotionLocked(enemy.Dead, enemy.ThreatActive,
                    enemy.ActionUntil, enemy.ReactionUntil, Time.time)
                    || enemy.Snapshot?["aiState"]?.ToString() == "recover";
                RoaNetworkActorMotion.Sample motion = RoaNetworkActorMotion.Step(
                    t.position, motionLocked ? t.position : enemy.TargetPosition,
                    motionLocked ? Vector3.zero : enemy.Velocity,
                    enemy.Moving && !motionLocked,
                    sincePacket, Time.deltaTime, SmoothTime,
                    Mathf.Min(MaxExtrapolationSeconds, 0.22f), SnapDistance,
                    ref enemy.SmoothVelocity);
                Vector3 presentedPosition = motion.Position;
                // Network motion interpolates XZ only. Re-sample relief at the
                // visible position, including after a terrain change or late load.
                presentedPosition = RoaNetworkActorMotion.GroundedPosition(presentedPosition, t.position.y);
                bool contactConstrained = false;
                Vector3 contactNormal = Vector3.zero;
                if (!enemy.Dead && _localPlayer != null
                    && Mathf.Abs(_localPlayer.transform.position.y - presentedPosition.y) < 1.8f)
                {
                    Vector3 scale = t.lossyScale;
                    float worldRadius = enemy.BodyRadius
                        * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
                    Vector3 separated = ResolvePresentationContact(presentedPosition,
                        _localPlayer.transform.position,
                        LocalPlayerBodyRadius + worldRadius + ActorContactMargin,
                        enemy.ContactFallbackAngleDeg);
                    contactConstrained = (separated - presentedPosition).sqrMagnitude > 0.000001f;
                    presentedPosition = separated;
                    if (contactConstrained)
                    {
                        contactNormal = presentedPosition - _localPlayer.transform.position;
                        contactNormal.y = 0f;
                        if (contactNormal.sqrMagnitude > 0.0001f) contactNormal.Normalize();
                    }
                }
                if (contactConstrained)
                {
                    enemy.SmoothVelocity = Vector3.zero;
                    presentedPosition = RoaNetworkActorMotion.GroundedPosition(presentedPosition, t.position.y);
                }
                Vector3 previousPresentedPosition = t.position;
                t.position = presentedPosition;
                enemy.PresentationVelocity = motionLocked || contactConstrained
                    ? Vector3.zero : motion.VisualVelocity;
                enemy.PresentationMoving = motion.Moving && !motionLocked
                    && !contactConstrained && !enemy.Dead;
                if (!enemy.UnifiedHumanoid && !motionLocked && !contactConstrained)
                {
                    enemy.PresentationVelocity = RoaCreatureLocomotion.VisibleVelocity(previousPresentedPosition,
                        presentedPosition, motion.VisualVelocity, motion.Snapped, Time.deltaTime);
                    enemy.PresentationMoving = !enemy.Dead && enemy.PresentationVelocity.sqrMagnitude
                        >= RoaNetworkActorMotion.PresentationMoveSpeed * RoaNetworkActorMotion.PresentationMoveSpeed;
                }
                if (motion.Snapped)
                {
                    enemy.StepFx = default(RoaMovementFx.ActorStepState);
                    enemy.HadEmergenceOffset = false;
                }

                // Поворот следует видимому пути, а не устаревшей скорости пакета.
                if (enemy.PresentationMoving && enemy.PresentationVelocity.sqrMagnitude > 0.0001f)
                    enemy.TargetYawDeg = Mathf.Atan2(
                        enemy.PresentationVelocity.x, enemy.PresentationVelocity.z) * Mathf.Rad2Deg;

                if (!enemy.Dead)
                {
                    Quaternion wanted = Quaternion.Euler(0f, enemy.TargetYawDeg + enemy.YawOffset, 0f);
                    t.rotation = Quaternion.Slerp(t.rotation, wanted, 1f - Mathf.Exp(-10f * Time.deltaTime));
                }

                UpdateEmergenceVisual(enemy);
                if (enemy.CharacterView != null)
                {
                    enemy.CharacterView.SetDead(enemy.Dead);
                    enemy.CharacterView.UpdateLocomotion(enemy.PresentationVelocity, enemy.TargetYawDeg,
                        enemy.PresentationMoving, ReadBoolean(enemy.Snapshot?["crouching"]), contactNormal,
                        contactConstrained ? 1f : 0f);
                    bool hostile = ReadBoolean(enemy.Snapshot?["hostileToPlayer"], true);
                    enemy.CharacterView.SetActivityPresentation(ResolveNpcActivityVisual(
                        enemy.Snapshot?["activityType"]?.ToString(),
                        enemy.Snapshot?["activityPhase"]?.ToString(),
                        enemy.Snapshot?["visualAction"]?.ToString(),
                        enemy.Snapshot?["aiState"]?.ToString(),
                        enemy.PresentationMoving, enemy.Dead, hostile),
                        enemy.ActivityPhase01);
                }
                else UpdateClip(enemy);

                // Существо за стеной или за краем обзора не показывается вовсе:
                // видеть его на экране значило бы знать то, чего персонаж не знает.
                if (enemy.Gate != null)
                {
                    if (CinematicPresentationSuppressed) enemy.Gate.SetVisible(false);
                    else enemy.Gate.SetVisible(Fog == null || Fog.IsVisible(t.position,
                        ReadBoolean(enemy.Snapshot?["crouching"])));
                }

                bool visible = enemy.Gate == null || enemy.Gate.IsVisible;
                bool presentationVisible = visible && !RoaGameBootstrap.BlocksWorldHud;
                if (presentationVisible && !enemy.Dead && IsMourner(enemy)
                    && _localPlayer != null && (t.position - _localPlayer.transform.position).sqrMagnitude < 18f * 18f)
                {
                    if (enemy.PresentationMoving && Time.time >= enemy.NextCreatureStepAt)
                    {
                        RoaAudio.Active?.PlayMournerCue("step", t.position);
                        enemy.NextCreatureStepAt = Time.time + (enemy.Clip == "run" ? .24f : .40f);
                    }
                    else if (!enemy.PresentationMoving && enemy.Clip == "idle" && Time.time >= enemy.NextCreatureBreathAt)
                    {
                        RoaAudio.Active?.PlayMournerCue("idle", t.position);
                        enemy.NextCreatureBreathAt = Time.time + UnityEngine.Random.Range(7f, 13f);
                    }
                }
                if (enemy.ThreatView != null)
                {
                    RoaEnemyThreatTelegraph.Frame threatFrame = RoaEnemyThreatTelegraph.Evaluate(
                        enemy.ThreatRemaining, enemy.ThreatWindow, enemy.ThreatRanged,
                        enemy.ThreatTargetsLocalPlayer);
                    Vector3 aimPoint = enemy.LookPoint;
                    if ((aimPoint - t.position).sqrMagnitude < 0.1f)
                        aimPoint = t.position + t.forward * 5f;
                    if (enemy.ThreatConeRange > 0f && enemy.ThreatConeDegrees > 0f)
                        enemy.ThreatView.PresentCone(threatFrame, t.position, aimPoint,
                            enemy.ThreatConeRange, enemy.ThreatConeDegrees, presentationVisible && !enemy.Dead);
                    else enemy.ThreatView.Present(threatFrame, t.position, aimPoint,
                        presentationVisible && !enemy.Dead);
                    enemy.ThreatRemaining = Mathf.Max(0f,
                        enemy.ThreatRemaining - Time.deltaTime);
                }
                Vector3 observer = _worldCamera != null ? _worldCamera.transform.position : t.position;
                if (enemy.CharacterView != null)
                    enemy.CharacterView.SetPresentationLod(RoaActorPresentationLod.Select(
                        t.position, observer, presentationVisible, Application.isMobilePlatform,
                        enemy.CharacterView.PresentationTier));
                if (_movementFx != null)
                {
                    // Люди оставляют подошвы, звери — лапы по размеру тела.
                    _movementFx.TrackActor(ref enemy.StepFx, t.position, enemy.PresentationVelocity,
                        enemy.PresentationMoving, presentationVisible, false, observer, 1f,
                        enemy.UnifiedHumanoid ? RoaGroundPrints.Kind.Boot : RoaGroundPrints.Kind.Paw,
                        enemy.UnifiedHumanoid ? 1f : Mathf.Clamp(enemy.BodyRadius / 0.38f, 0.35f, 2f));
                }
            }
        }

        private void UpdateClip(Enemy enemy)
        {
            if (enemy.CharacterView != null) return;
            if (enemy.Animation == null) return;
            RoaCreatureLocomotion.Gait gait = RoaCreatureLocomotion.For(enemy.Snapshot);
            float speed = new Vector2(enemy.PresentationVelocity.x, enemy.PresentationVelocity.z).magnitude;
            float scale = RoaCreatureLocomotion.NativeScale(enemy.Root.transform);

            if (!enemy.Dead && (enemy.Snapshot?["aiState"]?.ToString() == "recover"
                || enemy.Snapshot?["aiState"]?.ToString() == "stunned"))
            {
                // Existing rig reaction clip supplies the exhausted pose. Hold
                // its end rather than replaying an attack during server recovery.
                string recoveryClip = enemy.Animation.GetClip("recover") != null ? "recover"
                    : enemy.Animation.GetClip("hurt") != null ? "hurt" : "idle";
                PlayClip(enemy, recoveryClip);
                AnimationState recovery = enemy.Animation[recoveryClip];
                recovery.wrapMode = recoveryClip == "recover" ? WrapMode.Loop : WrapMode.ClampForever;
                recovery.speed = recoveryClip == "recover" ? 1f : .65f;
                RoaCreatureLocomotion.Apply(enemy.Animation, gait, 0f, scale);
                return;
            }

            bool reacting = Time.time < enemy.ReactionUntil
                && enemy.Animation.GetClip("hurt") != null;
            bool attacking = Time.time < enemy.ActionUntil
                && enemy.Animation.GetClip("attack") != null;
            RoaCharacterView.CombatPresentationPhase phase =
                RoaCharacterView.ResolveCombatPresentationPhase(
                    enemy.Dead, reacting, attacking, enemy.PresentationMoving);
            string wanted = phase == RoaCharacterView.CombatPresentationPhase.Death ? "death"
                : phase == RoaCharacterView.CombatPresentationPhase.Reaction ? "hurt"
                : phase == RoaCharacterView.CombatPresentationPhase.Attack ? enemy.AttackClip
                : phase == RoaCharacterView.CombatPresentationPhase.Idle ? "idle"
                : RoaCreatureLocomotion.Select(gait, speed, scale, enemy.Clip);
            PlayClip(enemy, wanted);
            // Freeze the outgoing gait as soon as the actor stops, including
            // the brief blend to idle or a stationary combat pose.
            RoaCreatureLocomotion.Apply(enemy.Animation, gait,
                RoaCreatureLocomotion.IsGait(wanted) ? speed : 0f, scale);
        }

        private static void UpdateEmergenceVisual(Enemy enemy)
        {
            if (enemy.VisualRoot == null) return;
            if (enemy.MachineHead != null)
            {
                if (enemy.MachinePoweredDown != enemy.Dead)
                {
                    enemy.MachinePoweredDown = enemy.Dead;
                    enemy.MachineHead.localRotation = enemy.MachineHeadRest
                        * (enemy.Dead ? Quaternion.Euler(24f, 0f, 0f) : Quaternion.identity);
                }
                return;
            }
            bool emerging = !enemy.Dead && enemy.Snapshot?["visualAction"]?.ToString() == "emerge";
            if (emerging && enemy.Snapshot?["emergeFromX"] != null)
            {
                float left = 1f - Mathf.Clamp01((Time.time - enemy.EmergenceStartedAt) / 1.5f);
                Vector3 mouth = RoaCoords.ToUnity(Value(enemy.Snapshot, "emergeFromX"), Value(enemy.Snapshot, "emergeFromZ"));
                enemy.VisualRoot.localPosition = enemy.VisualBaseLocalPosition
                    + enemy.Root.transform.InverseTransformVector(mouth - enemy.Root.transform.position) * left;
                Vector3 offset = (mouth - enemy.Root.transform.position) * left;
                if (enemy.HadEmergenceOffset && Time.deltaTime > .0001f)
                {
                    Vector3 velocity = enemy.PresentationVelocity + (offset - enemy.PreviousEmergenceOffset) / Time.deltaTime;
                    velocity.y = 0f;
                    enemy.PresentationVelocity = velocity;
                    enemy.PresentationMoving = velocity.sqrMagnitude > RoaNetworkActorMotion.PresentationMoveSpeed * RoaNetworkActorMotion.PresentationMoveSpeed;
                }
                enemy.PreviousEmergenceOffset = offset;
                enemy.HadEmergenceOffset = true;
                return;
            }
            enemy.HadEmergenceOffset = false;
            float rise = emerging && !IsMourner(enemy) ? 1f - Mathf.Clamp01((Time.time - enemy.EmergenceStartedAt) / 1.2f) : 0f;
            enemy.VisualRoot.localPosition = enemy.VisualBaseLocalPosition + Vector3.down * (rise * 0.65f)
                + Vector3.up * RoaCreatureAnimationCatalog.GroundClearance(enemy.Snapshot, enemy.Clip);
            if (enemy.CorpseGrounding != null)
            {
                enemy.CorpseGrounding.SetDead(enemy.Dead, enemy.Animation, enemy.Root.transform);
                enemy.CorpseGrounding.PreparePose(enemy.VisualRoot.localPosition);
            }
            if (enemy.CharacterView == null)
                enemy.KromkaPresentation?.SetEmergenceOffset(-rise * 0.65f);
        }

        private static void PlayClip(Enemy enemy, string clip, float durationSeconds = 0f, float remainingSeconds = -1f)
        {
            if (enemy.Animation == null || enemy.Clip == clip) return;
            if (enemy.Animation.GetClip(clip) == null)
            {
                if (!RoaCreatureAnimationCatalog.IsAttack(clip) || enemy.Animation.GetClip("attack") == null) return;
                clip = "attack";
            }

            string previousClip = enemy.Clip;
            AnimationState previousState = RoaCreatureLocomotion.IsGait(previousClip) ? enemy.Animation[previousClip] : null;
            float previousPhase = previousState != null ? previousState.normalizedTime : 0f;
            enemy.Clip = clip;
            if (!enemy.Dead) { enemy.CreatureWasAlive = true; enemy.CreatureDeathCuePlayed = false; }
            bool deathCue = clip == "death" && enemy.CreatureWasAlive && !enemy.CreatureDeathCuePlayed;
            if (IsMourner(enemy) && enemy.Root != null && (RoaCreatureAnimationCatalog.IsAttack(clip) || deathCue
                || (clip == "hurt" && Time.time < enemy.ReactionUntil)))
            {
                RoaAudio.Active?.PlayMournerCue(RoaCreatureAnimationCatalog.IsAttack(clip) && clip != "lure" ? "attack" : clip,
                    enemy.Root.transform.position);
                if (deathCue) enemy.CreatureDeathCuePlayed = true;
            }
            AnimationState state = enemy.Animation[clip];

            // Одноразовые клипы всегда начинаются с нулевого кадра. Без этого
            // повторная атака могла CrossFade-нуться в уже закончившееся состояние,
            // а смерть сохраняла вес предыдущей ходьбы за ClampForever.
            state.wrapMode = clip == "death"
                ? WrapMode.ClampForever
                : (RoaCreatureAnimationCatalog.IsAttack(clip) || clip == "hurt" ? WrapMode.Once : WrapMode.Loop);
            bool combatClip = RoaCreatureAnimationCatalog.IsAttack(clip);
            state.speed = combatClip && durationSeconds > 0.01f
                ? RoaCreatureAnimationCatalog.WindupSpeed(state.length,
                    RoaCreatureAnimationCatalog.Impact01(clip), durationSeconds)
                : 1f;
            if (clip == "death")
            {
                state.time = 0f;
                enemy.Animation.Play(clip, PlayMode.StopAll);
                return;
            }
            if (combatClip || clip == "hurt") state.time = remainingSeconds >= 0f
                ? RoaCreatureAnimationCatalog.LateStartTime(state.length,
                    RoaCreatureAnimationCatalog.Impact01(clip), durationSeconds, remainingSeconds) : 0f;
            if (RoaCreatureLocomotion.IsGait(clip))
                state.normalizedTime = previousState != null
                    ? RoaCreatureLocomotion.TransferPhase(RoaCreatureLocomotion.For(enemy.Snapshot), previousClip, clip, previousPhase)
                    : 0f;
            enemy.Animation.CrossFade(clip, clip == "hurt" ? 0.08f : 0.12f);
        }

        private static bool IsMourner(Enemy enemy) => CreatureAttackClip(enemy.Snapshot, "borrowed_voice") == "lure";

        public static string CreatureAttackClip(JObject snapshot, string attackId)
        {
            return RoaCreatureAnimationCatalog.Resolve(snapshot, attackId).Clip;
        }

        private static float Value(JObject row, string key)
        {
            JToken token = row[key];
            return token != null ? token.ToObject<float>() : 0f;
        }

        private void Remove(string id)
        {
            Enemy enemy;
            if (!_enemies.TryGetValue(id, out enemy)) return;

            _meleePresentationHolds.Remove(id);
            if (enemy.Root != null) Destroy(enemy.Root);
            _enemies.Remove(id);
        }

        public void CollectMinimapMarkers(List<RoaMinimap.Marker> markers)
        {
            if (markers == null) return;
            foreach (Enemy enemy in _enemies.Values)
            {
                if (enemy == null || enemy.Dead || enemy.Root == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;
                bool tracked = RoaGameBootstrap.Active?.HudCanvas?.IsTrackedQuestNpc(enemy.Snapshot?.Value<string>("kromkaNamedNpcId")) == true;
                markers.Add(new RoaMinimap.Marker(tracked ? RoaMinimap.MarkerKind.Objective : ClassifyMinimapActor(enemy.Snapshot),
                                                   enemy.Root.transform.position, tracked: tracked));
            }
        }

        public static RoaMinimap.MarkerKind ClassifyMinimapActor(JObject snapshot)
        {
            bool hostile = ReadBoolean(snapshot?["hostileToPlayer"], true);
            if (hostile) return RoaMinimap.MarkerKind.Enemy;

            bool hasService = ReadBoolean(snapshot?["serviceAvailable"])
                || ReadBoolean(snapshot?["personalTrade"])
                || !string.IsNullOrWhiteSpace(snapshot?["traderProfile"]?.ToString())
                || !string.IsNullOrWhiteSpace(snapshot?["traderId"]?.ToString())
                || !string.IsNullOrWhiteSpace(snapshot?["tradeProfile"]?.ToString());
            return hasService
                ? RoaMinimap.MarkerKind.ServiceNpc
                : RoaMinimap.MarkerKind.FriendlyNpc;
        }

        public void CollectNameplates(List<RoaActorNameplates.Entry> rows, Vector3 origin, float maxDistance)
        {
            if (rows == null) return;
            float maxSq = maxDistance * maxDistance;
            foreach (KeyValuePair<string, Enemy> pair in _enemies)
            {
                Enemy enemy = pair.Value;
                if (enemy == null || enemy.Dead || enemy.Root == null || enemy.Snapshot == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;
                Vector3 delta = enemy.Root.transform.position - origin;

                delta.y = 0f;
                if (delta.sqrMagnitude > maxSq) continue;
                float scale = Mathf.Clamp(Value(enemy.Snapshot, "scale"), 0.75f, 1.25f);
                if (scale <= 0.01f) scale = 1f;
                bool canDialogue = ReadBoolean(enemy.Snapshot["canDialogue"]);
                bool important = RoaActorNameplates.IsImportantNpc(canDialogue,
                    enemy.Snapshot["role"]?.ToString(), enemy.Snapshot["encounterRole"]?.ToString());
                bool hostile = ReadBoolean(enemy.Snapshot["hostileToPlayer"], true);
                var plateEntry = new RoaActorNameplates.Entry
                {
                    Key = "npc:" + pair.Key,
                    Name = enemy.Snapshot["name"]?.ToString() ?? (important ? "Торговец" : "Враг"),
                    Tier = RoaActorNameplates.EquipmentTier(
                        enemy.Snapshot["equipment"] as JObject,
                        enemy.Snapshot["weapon"]?.ToString()),
                    Faction = NpcCombatFactionLine(
                        enemy.Snapshot["faction"]?.ToString(), hostile,
                        enemy.Snapshot["aiState"]?.ToString(),
                        enemy.ThreatActive && enemy.ThreatTargetsLocalPlayer,
                        enemy.ThreatRanged,
                        enemy.Snapshot["activityType"]?.ToString(),
                        enemy.Snapshot["activityPhase"]?.ToString()),
                    Hp = enemy.Hp,
                    MaxHp = Mathf.Max(1, enemy.Snapshot["maxHp"]?.ToObject<int>() ?? enemy.Hp),
                    World = enemy.Root.transform.position + Vector3.up * (enemy.NameplateLift * scale),
                    Hostile = hostile,
                    IsPlayer = false,
                    NameOnly = !string.IsNullOrEmpty(enemy.Snapshot["stationObjectId"]?.ToString())
                };
                if (!hostile) plateEntry.Name = RoaInteraction.DisplayNpcName(enemy.Snapshot);
                // Городская живность не враг, но её можно бить: табличка так и говорит.
                if (ReadBoolean(enemy.Snapshot["prey"]))
                    plateEntry.Faction = (enemy.Snapshot["aiState"]?.ToString() == "flee" ? "УДИРАЕТ" : "ДОБЫЧА")
                        + " · Городская живность";
                rows.Add(plateEntry);
            }
        }

        /// <summary>
        /// Active NPC speech from the authoritative enemy snapshot. Rendering
        /// belongs to RoaCombatFx so no canvas or texture is allocated per NPC.
        /// </summary>
        public void CollectSpeechBubbles(List<RoaCombatFx.SpeechBubble> bubbles)
        {
            if (bubbles == null) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (KeyValuePair<string, Enemy> entry in _enemies)
            {
                Enemy enemy = entry.Value;
                if (enemy == null || enemy.Root == null || enemy.Dead || enemy.Snapshot == null) continue;
                if (enemy.Gate != null && !enemy.Gate.IsVisible) continue;
                string speech = enemy.Snapshot["speechText"]?.ToString()?.Trim();
                if (string.IsNullOrEmpty(speech)) continue;
                long until = enemy.SpeechUntilMs;
                if (until <= now) continue;
                float opacity = Mathf.Clamp01((until - now) / 420f);
                float rawScale = Value(enemy.Snapshot, "scale");
                float scale = rawScale > 0.01f ? Mathf.Clamp(rawScale, 0.75f, 1.25f) : 1f;
                bubbles.Add(new RoaCombatFx.SpeechBubble
                {
                    Id = entry.Key,
                    Text = speech,
                    World = enemy.Root.transform.position + Vector3.up * (2.85f * scale),
                    Opacity = Mathf.Max(0.18f, opacity)
                });
            }
        }

        public void Clear()
        {
            foreach (Enemy enemy in _enemies.Values)
                if (enemy.Root != null) Destroy(enemy.Root);

            _enemies.Clear();
            _meleePresentationHolds.Clear();
            _dueMeleePresentationHolds.Clear();
        }
    }
}
