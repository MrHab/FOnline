using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net;
using RealmOfAshes.World;
using Unity.Profiling;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>
    /// Другие игроки комнаты.
    ///
    /// Кадры playerFrame приходят ~20 Гц; обычное движение volatile.
    /// Поэтому между пакетами позиция интерполируется, а серверная скорость (vx, vz)
    /// продолжает движение, если следующий пакет задержался. Без этого удалённые
    /// игроки телепортируются рывками.
    /// </summary>
    public sealed class RoaRemotePlayers : MonoBehaviour
    {
        private static readonly ProfilerMarker UpdateMarker = new ProfilerMarker("ROA.RemotePlayers");
        private static readonly ProfilerMarker GroundMarker=new ProfilerMarker("ROA.RemoteGround");
        private static readonly ProfilerMarker StateMarker=new ProfilerMarker("ROA.RemoteState");
        [Tooltip("Время сглаживания к последней серверной позиции, сек.")]
        public float SmoothTime = 0.1f;

        [Tooltip("Сколько секунд продолжать движение по последней скорости, если пакетов нет.")]
        public float MaxExtrapolationSeconds = 0.25f;

        [Tooltip("Коррекция больше этой дистанции считается телепортом, а не рывком.")]
        public float SnapDistance = 3.4f;

        public RoaSocketClient Socket;

        [Tooltip("Origin сервера — отсюда грузятся модели персонажей.")]
        public string BaseUrl = "http://127.0.0.1:3000";

        [Tooltip("Туман войны. Пока не назначен, другие игроки видны всегда.")]
        public RoaFogOfWar Fog;
        public bool ForceMobilePresentation;
        public const int DesktopDetailedPoseBudget = 24;
        public const int MobileDetailedPoseBudget = 12;
        public bool LogPlayerLifecycle;

        private RoaMovementFx _movementFx;
        private Camera _worldCamera;

        private sealed class Remote
        {
            public GameObject Root;
            public Transform Transform;
            public Vector3 FramePosition;
            public string VehicleItemId = string.Empty;
            public Quaternion TargetRotation;
            public float RotationYaw = float.NaN;
            public string NameplateKey;
            public RoaVisibilityGate Gate;
            public RoaCharacterView View;
            public PublicPlayer Player;
            public Vector3 TargetPosition;
            public Vector3 Velocity;
            public Vector3 PresentationVelocity;
            public float TargetYawDeg;
            public float LastPacketTime;
            public long LastSeq;
            public Vector3 SmoothVelocity;
            public bool Moving;
            public bool PresentationMoving;
            public bool Crouching;
            /// <summary>Что игрок собирает (ore, wood…); пусто — не собирает.</summary>
            public string GatherType = string.Empty;
            public float GatherCycleSeconds = 2.5f;
            public Vector3 AimPoint;
            public float AimUntil;
            public RoaMovementFx.ActorStepState StepFx;
            public bool DetailedPose;
            public float PosePriority;
            public string AppliedWeapon;
            public JObject AppliedEquipment, AppliedWeaponVisuals;
            public int EquipmentRequest;
            public bool EquipmentApplied;
            public RoaRemotePresentationClock StateClock;
            public bool StateMoving,StateCrouching;
            public float StateYaw;
            public bool FrameSnapped;
            public bool FrameInView;
        }

        private const float DeathVisualLifetime = 3.2f;

        private sealed class DeathVisual
        {
            public GameObject Root;
            public float RemoveAt;
        }

        private readonly Dictionary<string, Remote> _remotes = new Dictionary<string, Remote>();
        private readonly List<DeathVisual> _deathVisuals = new List<DeathVisual>();
        private readonly List<Remote> _poseCandidates = new List<Remote>();
        private readonly List<Remote> _farStateCandidates = new List<Remote>();
        private RoaPresentationWorkBudget _stateBudget;
        private readonly Plane[] _viewPlanes=new Plane[6];
        public int LastFrameFarStateUpdates { get; private set; }
        private readonly Queue<Remote> _pendingVisuals = new Queue<Remote>();
        private int _visualLoadsInFlight;
        private int _visualGeneration;

        public int DeathVisualCount { get { return _deathVisuals.Count; } }
        public static float DeathVisualSeconds { get { return DeathVisualLifetime; } }

        public void ConfigureMovementFx(RoaMovementFx movementFx, Camera worldCamera)
        {
            _movementFx = movementFx;
            _worldCamera = worldCamera;
        }

        private void OnEnable()
        {
            if (Socket == null) return;
            Socket.OnJoined += HandleJoined;
            Socket.OnPlayerJoined += HandlePlayerJoined;
            Socket.OnPlayerLeft += HandlePlayerLeft;
            Socket.OnRemotePlayerMoved += HandleMoved;
            Socket.OnPlayerReloaded += HandleReloaded;
            Socket.OnShot += HandleAttackVisual;
            Socket.OnMelee += HandleAttackVisual;
            Socket.OnRoomSnapshot += HandleSnapshot;
            Socket.OnPlayerVitals += HandleVitals;
            Socket.OnPlayerRespawned += HandlePlayerRespawned;
            Socket.OnPlayerDamaged += HandlePlayerDamaged;
            Socket.OnPlayerHealed += HandlePlayerHealed;
            Socket.OnPlayerVehicle += HandlePlayerVehicle;
            Socket.OnPlayerGathering += HandlePlayerGathering;
        }

        private void OnDisable()
        {
            if (Socket == null) return;
            Socket.OnJoined -= HandleJoined;
            Socket.OnPlayerJoined -= HandlePlayerJoined;
            Socket.OnPlayerLeft -= HandlePlayerLeft;
            Socket.OnRemotePlayerMoved -= HandleMoved;
            Socket.OnPlayerReloaded -= HandleReloaded;
            Socket.OnShot -= HandleAttackVisual;
            Socket.OnMelee -= HandleAttackVisual;
            Socket.OnRoomSnapshot -= HandleSnapshot;
            Socket.OnPlayerVitals -= HandleVitals;
            Socket.OnPlayerRespawned -= HandlePlayerRespawned;
            Socket.OnPlayerDamaged -= HandlePlayerDamaged;
            Socket.OnPlayerHealed -= HandlePlayerHealed;
            Socket.OnPlayerVehicle -= HandlePlayerVehicle;
            Socket.OnPlayerGathering -= HandlePlayerGathering;
        }

        /// <summary>Другой игрок сел на транспорт или спешился (событие playerVehicle).</summary>
        private void HandlePlayerVehicle(JObject payload)
        {
            string id = payload?["id"]?.ToString();
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote) || remote.Player == null) return;
            remote.Player.Vehicle = payload["vehicle"] as JObject;
            ApplyRemoteVehicle(remote);
        }

        /// <summary>Другой игрок начал или закончил сбор: анимацию ведёт Update.</summary>
        private void HandlePlayerGathering(JObject payload)
        {
            string id = payload?["id"]?.ToString();
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote)) return;
            remote.GatherType = payload["type"]?.ToString() ?? string.Empty;
            float cycleMs = payload["cycleMs"]?.ToObject<float?>() ?? 0f;
            if (cycleMs > 0f) remote.GatherCycleSeconds = cycleMs / 1000f;
            if (!string.IsNullOrEmpty(remote.GatherType) && !remote.PresentationMoving)
                RoaInteraction.PlayGatherClip(remote.View, remote.GatherType, remote.GatherCycleSeconds + 0.4f);
            else if (string.IsNullOrEmpty(remote.GatherType)) remote.View?.StopGatherAction();
        }

        private void ApplyRemoteVehicle(Remote remote)
        {
            if (remote?.View == null) return;
            remote.VehicleItemId = RemoteVehicleItemId(remote);
            remote.View.SetVehicle(BaseUrl, RemoteVehicleItemId(remote));
            // Чужая машина твёрдая: сквозь её кузов не пройти и не проехать.
            if (remote.View.Riding && remote.View.Vehicle != null)
                remote.View.Vehicle.SetSolidHull(RoaVehicleCatalog.Hull.Parse(remote.Player?.Vehicle?["hull"] as JObject));
        }

        private static string RemoteVehicleItemId(Remote remote)
        {
            return remote?.Player?.Vehicle?["itemId"]?.ToString() ?? string.Empty;
        }

        /// <summary>
        /// Замах другого игрока. И выстрел, и ближняя атака приходят с полем
        /// shooterId — это чистый визуал, урон идёт отдельным авторитетным путём.
        /// </summary>
        private void HandleAttackVisual(Newtonsoft.Json.Linq.JObject payload)
        {
            string id = payload["shooterId"]?.ToString() ?? payload["id"]?.ToString();
            if (string.IsNullOrEmpty(id)) return;

            Remote remote;
            if (!_remotes.TryGetValue(id, out remote) || remote.View == null) return;

            if (payload["angle"] != null)
                remote.TargetYawDeg = RoaCoords.AngleToYawDeg(payload["angle"].ToObject<float>());

            Vector3 start;
            Vector3 end;
            if (RoaCombatFx.TryShotEndpoints(payload, out start, out end,
                RoaGameBootstrap.Active?.Loader?.SurfaceOverlay))
            {
                remote.AimPoint = end;
                remote.AimUntil = Time.time + 0.32f;
                remote.View.SetAim(end, true);
            }

            remote.View.PlayAttack();
        }

        /// <summary>
        /// Перезарядка другого игрока. Сервер шлёт только момент и оружие
        /// (server.js:20343), поэтому длительность берётся по умолчанию.
        /// </summary>
        private void HandleReloaded(Newtonsoft.Json.Linq.JObject payload)
        {
            string id = payload["shooterId"]?.ToString();
            if (string.IsNullOrEmpty(id)) return;

            Remote remote;
            if (!_remotes.TryGetValue(id, out remote) || remote.View == null) return;

            remote.View.StartReload(0f);
        }

        private void HandleJoined(JoinAck ack)
        {
            Clear();
            if (ack?.Players == null) return;

            foreach (PublicPlayer player in ack.Players) HandlePlayerJoined(player);
            Debug.Log("[ROA] В комнате других игроков: " + _remotes.Count);
        }

        private void HandlePlayerJoined(PublicPlayer player)
        {
            if (player == null || string.IsNullOrEmpty(player.Id)) return;
            if (_remotes.ContainsKey(player.Id)) return;

            var root = new GameObject("Remote:" + (string.IsNullOrEmpty(player.Name) ? player.Id : player.Name));
            root.transform.SetParent(transform, false);

            // Та же структура, что у локального игрока: корень несёт позицию
            // и поворот, дочерний View — только модель и анимацию.
            var viewGo = new GameObject("View");
            viewGo.transform.SetParent(root.transform, false);

            var view = viewGo.AddComponent<RoaCharacterView>();

            Vector3 position = RoaCoords.ToUnity(player.X, player.Z);
            root.transform.position = position;

            var remote = new Remote
            {
                Root = root,
                Transform = root.transform,
                FramePosition = position,
                StateClock = new RoaRemotePresentationClock(player.Id.GetHashCode()),
                NameplateKey = "player:" + player.Id,
                Gate = root.AddComponent<RoaVisibilityGate>(),
                View = view,
                Player = player,
                TargetPosition = position,
                TargetYawDeg = RoaCoords.AngleToYawDeg(player.Angle),
                LastPacketTime = Time.time,
                Velocity = Vector3.zero,
                PresentationVelocity = Vector3.zero,
                Moving = player.Moving,
                PresentationMoving = false,
                Crouching = player.Crouching,
                GatherType = player.Gathering ?? string.Empty
            };
            view.OnVisualChanged += remote.Gate.Invalidate;
            _remotes[player.Id] = remote;
            if (LogPlayerLifecycle) Debug.Log("[ROA] Другой игрок вошёл: "
                + (string.IsNullOrEmpty(player.Name) ? player.Id : player.Name)
                + "; в комнате: " + _remotes.Count);
            _pendingVisuals.Enqueue(remote);
            if (player.Downed) view.SetDead(true);
            else ApplyRemoteVehicle(remote);
            if (player.Dead || player.Hp <= 0) BeginRemoteDeath(player.Id, Time.unscaledTime);
        }

        private void HandleSnapshot(List<PublicPlayer> players)
        {
            if (players == null) return;
            foreach (PublicPlayer player in players)
            {
                if (player == null || string.IsNullOrEmpty(player.Id)) continue;
                if (player.Dead || player.Hp <= 0)
                {
                    BeginRemoteDeath(player.Id, Time.unscaledTime);
                    continue;
                }
                if (_remotes.TryGetValue(player.Id, out Remote remote))
                {
                    remote.Player = player;
                    // Invisible actors stay networked; hide only their model.
                    if (remote.Root != null) remote.Root.SetActive(!player.Invisible);
                    remote.GatherType = player.Gathering ?? string.Empty;
                    if (remote.View != null) remote.View.SetDead(player.Downed);
                    if (remote.View != null) remote.View.SetInjuries(player.Injuries);
                    if (!player.Downed) ApplyRemoteVehicle(remote);
                    if (remote.View != null && remote.View.Ready) _ = ApplyRemoteEquipment(remote);
                }
            }
        }

        private void HandleVitals(PlayerVitals state)
        {
            if (state == null || !_remotes.TryGetValue(state.Id,out Remote remote) || remote.Player == null) return;
            if (state.Dead || state.Hp<=0) { BeginRemoteDeath(state.Id,Time.unscaledTime); return; }
            var p = remote.Player;
            p.Hp=state.Hp; p.MaxHp=state.MaxHp; p.Ap=state.Ap; p.MaxAp=state.MaxAp;
            p.Dead=state.Dead; p.Downed=state.Downed; p.DownedUntil=state.DownedUntil; p.Invisible=state.Invisible;
            p.Gathering=state.Gathering; remote.GatherType=state.Gathering;
            if (remote.Root!=null) remote.Root.SetActive(!state.Invisible);
            remote.View?.SetDead(state.Downed);
        }

        /// <summary>
        /// Ближайший живой игрок для серверного socialAction. Серверный предел — 4.8 м;
        /// вызывающий код обычно передаёт 4.5 м, оставляя запас на сетевое движение.
        /// </summary>
        /// <summary>Сколько других игроков сейчас в локации (для плитки «В локации» PIP-ASH).</summary>
        public int Count
        {
            get
            {
                int count = 0;
                foreach (Remote remote in _remotes.Values) if (remote?.Player != null) count++;
                return count;
            }
        }

        public bool TryGetPosition(string id, out Vector3 position)
        {
            position = Vector3.zero;
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote)
                || remote?.Root == null) return false;
            position = remote.Root.transform.position;
            return true;
        }

        public bool TryGetShotOrigin(string id, string handSlot, out Vector3 position, out bool exactMuzzle)
        {
            position = Vector3.zero;
            exactMuzzle = false;
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote)
                || remote?.Root == null) return false;
            exactMuzzle = remote.View != null && remote.View.TryGetMuzzle(handSlot, out position);
            if (!exactMuzzle) position = remote.Root.transform.position + Vector3.up * 0.23f;
            return true;
        }

        /// <summary>Префикс id игрока в мобильном списке целей: id NPC двоеточий не содержат.</summary>
        public const string MobileTargetPrefix = "player:";

        /// <summary>
        /// Дописывает (не очищает) видимых живых игроков в мобильный список целей.
        /// Правила PvP решает вызывающий: сервер всё равно погасит запрещённый
        /// выстрел, но предлагать такую цель значит тратить патрон впустую.
        /// </summary>
        public void CollectMobileTargets(Vector3 origin, float maxDistance, List<RoaEnemies.MobileTarget> targets,
            System.Func<PublicPlayer, bool> allowed)
        {
            // Без правила PvP игроков не предлагаем: безопаснее пропустить цель, чем
            // навести прицел на союзника.
            if (targets == null || allowed == null) return;
            float maxSq = maxDistance * maxDistance;
            foreach (KeyValuePair<string, Remote> pair in _remotes)
            {
                Remote remote = pair.Value;
                if (!MobileTargetable(remote)) continue;
                if (!allowed(remote.Player)) continue;
                Vector3 position = remote.Root.transform.position;
                Vector3 delta = position - origin;
                delta.y = 0f;
                float sq = delta.sqrMagnitude;
                if (sq > maxSq) continue;
                targets.Add(new RoaEnemies.MobileTarget
                {
                    Id = MobileTargetPrefix + pair.Key,
                    Position = position,
                    Distance = Mathf.Sqrt(sq)
                });
            }
        }

        /// <summary>Игрок, по которому сейчас можно прицелиться: живой, стоящий, видимый.</summary>
        public bool TryGetTargetable(string id, out PublicPlayer player, out Vector3 position)
        {
            player = null;
            position = Vector3.zero;
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote) || !MobileTargetable(remote)) return false;
            player = remote.Player;
            position = remote.Root.transform.position;
            return true;
        }

        private static bool MobileTargetable(Remote remote)
        {
            return remote != null && remote.Root != null && remote.Player != null
                && !remote.Player.Dead && !remote.Player.Downed && !remote.Player.Invisible
                && (remote.Gate == null || remote.Gate.IsVisible);
        }

        public bool TryGetCharacterView(string id, out RoaCharacterView view)
        {
            view = null;
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote)
                || remote?.View == null) return false;
            view = remote.View;
            return true;
        }

        public bool TryGetNearest(Vector3 origin, float maxDistance, out PublicPlayer player, out float distance)
        {
            player = null;
            distance = float.PositiveInfinity;
            float maxSqr = maxDistance * maxDistance;

            foreach (Remote remote in _remotes.Values)
            {
                if (remote?.Root == null || remote.Player == null || remote.Player.Dead || remote.Player.Downed) continue;
                Vector3 delta = remote.Root.transform.position - origin;
                delta.y = 0f;
                float sqr = delta.sqrMagnitude;
                if (sqr > maxSqr || sqr >= distance * distance) continue;
                player = remote.Player;
                distance = Mathf.Sqrt(sqr);
            }

            return player != null;
        }

        public bool TryGetNearestDowned(Vector3 origin, float maxDistance, out PublicPlayer player, out float distance)
        {
            player = null;
            distance = float.PositiveInfinity;
            float maxSqr = maxDistance * maxDistance;
            foreach (Remote remote in _remotes.Values)
            {
                if (remote?.Root == null || remote.Player == null || !remote.Player.Downed) continue;
                Vector3 delta = remote.Root.transform.position - origin;
                delta.y = 0f;
                float sqr = delta.sqrMagnitude;
                if (sqr > maxSqr || sqr >= distance * distance) continue;
                player = remote.Player;
                distance = Mathf.Sqrt(sqr);
            }
            return player != null;
        }

        /// <summary>Живая видимая PvP-цель вокруг точки курсора.</summary>
        public bool TryFindTarget(Vector3 worldPoint, float maxDistance,
                                  out PublicPlayer player, out Vector3 position, out float cursorDistance)
        {
            player = null;
            position = Vector3.zero;
            cursorDistance = float.PositiveInfinity;
            float bestSqr = maxDistance * maxDistance;

            foreach (Remote remote in _remotes.Values)
            {
                if (remote?.Root == null || remote.Player == null || remote.Player.Dead || remote.Player.Downed) continue;
                if (remote.Gate != null && !remote.Gate.IsVisible) continue;
                Vector3 delta = remote.Root.transform.position - worldPoint;
                delta.y = 0f;
                float sqr = delta.sqrMagnitude;
                if (sqr > bestSqr) continue;
                bestSqr = sqr;
                player = remote.Player;
                position = remote.Root.transform.position;
                cursorDistance = Mathf.Sqrt(sqr);
            }

            return player != null;
        }

        /// <summary>Игрок под курсором: луч экрана пересекает модель.</summary>
        public bool TryFindTargetUnderCursor(Ray ray, out PublicPlayer player, out Vector3 position, out float rayDistance)
        {
            player = null;
            position = Vector3.zero;
            rayDistance = float.PositiveInfinity;
            foreach (Remote remote in _remotes.Values)
            {
                // The direct-click skill uses this resolver too; invisible actors cannot be selected.
                if (!MobileTargetable(remote)) continue;
                if (remote.Gate != null && !remote.Gate.IsVisible) continue;
                float distance;
                if (!RoaEnemies.RayHitsModel(remote.Root, ray, out distance) || distance >= rayDistance) continue;
                rayDistance = distance;
                player = remote.Player;
                position = remote.Root.transform.position;
            }
            return player != null;
        }

        /// <summary>
        /// Ближайший видимый игрок вдоль линии выстрела. Совпадает с
        /// <c>findRemotePlayerAlongRay</c> web-клиента: цель должна находиться
        /// впереди стрелка и не дальше заданного поперечного радиуса.
        /// </summary>
        public bool TryFindTargetAlongRay(Vector3 origin, Vector3 direction,
                                          float maxDistance, float hitRadius,
                                          out PublicPlayer player, out Vector3 position,
                                          out float projection, out float perpendicular)
        {
            player = null;
            position = Vector3.zero;
            projection = float.PositiveInfinity;
            perpendicular = float.PositiveInfinity;
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.0001f) return false;
            direction.Normalize();

            float bestProjection = maxDistance + 0.45f;
            foreach (Remote remote in _remotes.Values)
            {
                if (remote?.Root == null || remote.Player == null || remote.Player.Dead || remote.Player.Downed) continue;
                if (remote.Gate != null && !remote.Gate.IsVisible) continue;

                Vector3 delta = remote.Root.transform.position - origin;
                delta.y = 0f;
                float along = Vector3.Dot(delta, direction);
                if (along < 0.35f || along > maxDistance + 0.45f || along >= bestProjection) continue;
                float side = (delta - direction * along).magnitude;
                if (side > hitRadius) continue;

                bestProjection = along;
                player = remote.Player;
                position = remote.Root.transform.position;
                projection = along;
                perpendicular = side;
            }

            return player != null;
        }

        public void ApplyPublicPlayer(PublicPlayer player)
        {
            if (player == null || string.IsNullOrEmpty(player.Id)) return;
            if (!_remotes.TryGetValue(player.Id, out Remote remote)) return;
            remote.Player = player;
            if (remote.Root != null) remote.Root.SetActive(!player.Invisible);
            remote.GatherType = player.Gathering ?? string.Empty;
            if (remote.View != null) remote.View.SetDead(player.Downed);
            if (remote.View != null) remote.View.SetInjuries(player.Injuries);
            if (!player.Downed) ApplyRemoteVehicle(remote);
            if (remote.View != null && remote.View.Ready) _ = ApplyRemoteEquipment(remote);
            if (player.Dead || player.Hp <= 0) BeginRemoteDeath(player.Id, Time.unscaledTime);
        }

        private void HandlePlayerRespawned(JObject payload)
        {
            if (payload == null) return;
            PublicPlayer player = payload["player"]?.ToObject<PublicPlayer>();
            bool visibleHere = payload["visibleHere"]?.ToObject<bool>() ?? false;
            if (visibleHere && player != null)
            {
                HandlePlayerLeft(player.Id);
                HandlePlayerJoined(player);
                return;
            }

            string id = payload["id"]?.ToString();
            if (!string.IsNullOrEmpty(id)) HandlePlayerLeft(id);
        }

        private void HandlePlayerDamaged(JObject payload)
        {
            string id = payload?["playerId"]?.ToString() ?? payload?["targetId"]?.ToString();
            int damage = Mathf.Max(0,
                Mathf.RoundToInt(payload?["damage"]?.ToObject<float>() ?? 0f));
            bool critical = payload?["critical"]?.ToObject<bool>() == true;
            bool hasSource = TryDamageSource(payload, out Vector3 source);
            bool downed = payload?["downed"]?.ToObject<bool>() == true;
            if (downed)
            {
                if (!string.IsNullOrEmpty(id) && _remotes.TryGetValue(id, out Remote wounded)
                    && wounded.View != null && hasSource)
                    wounded.View.PrepareDeath(source);
                ApplyVitals(payload);
                if (!string.IsNullOrEmpty(id) && _remotes.TryGetValue(id, out wounded))
                {
                    wounded.Moving = false;
                    wounded.PresentationMoving = false;
                    wounded.Velocity = Vector3.zero;
                    wounded.PresentationVelocity = Vector3.zero;
                    wounded.View?.SetDead(true);
                }
                return;
            }
            bool fatal = payload?["killed"]?.ToObject<bool>() == true
                || (payload?["hp"] != null && payload["hp"].ToObject<int>() <= 0);
            if (fatal)
            {
                if (!string.IsNullOrEmpty(id) && _remotes.TryGetValue(id, out Remote killed)
                    && killed.View != null && hasSource)
                    killed.View.PrepareDeath(source);
                ApplyVitals(payload);
                BeginRemoteDeath(id, Time.unscaledTime);
                return;
            }
            if (!string.IsNullOrEmpty(id)
                && _remotes.TryGetValue(id, out Remote remote) && remote.View != null)
            {
                if (hasSource) remote.View.PlayHit(source, damage, critical);
                else remote.View.PlayHit();
            }
            ApplyVitals(payload);
        }

        private bool TryDamageSource(JObject payload, out Vector3 source)
        {
            source = Vector3.zero;
            if (payload?["sourceX"] != null && payload["sourceZ"] != null)
            {
                source = RoaCoords.ToUnity(payload["sourceX"].ToObject<float>(),
                                           payload["sourceZ"].ToObject<float>());
                return true;
            }

            string attackerId = payload?["attackerId"]?.ToString();
            if (!string.IsNullOrEmpty(attackerId)
                && _remotes.TryGetValue(attackerId, out Remote attacker)
                && attacker.Root != null)
            {
                source = attacker.Root.transform.position;
                return true;
            }
            return false;
        }

        private void HandlePlayerHealed(JObject payload)
        {
            ApplyVitals(payload);
        }

        private void ApplyVitals(JObject payload)
        {
            if (payload == null) return;
            string id = payload["playerId"]?.ToString() ?? payload["targetId"]?.ToString();
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote) || remote.Player == null) return;
            if (payload["hp"] != null) remote.Player.Hp = payload["hp"].ToObject<int>();
            if (payload["maxHp"] != null) remote.Player.MaxHp = payload["maxHp"].ToObject<int>();
            if (payload["downed"] != null)
            {
                remote.Player.Downed = payload["downed"].ToObject<bool>();
                if (remote.View != null) remote.View.SetDead(remote.Player.Downed);
            }
            if (payload["injuries"] is JObject injuries)
            {
                remote.Player.Injuries = (JObject)injuries.DeepClone();
                if (remote.View != null) remote.View.SetInjuries(remote.Player.Injuries);
            }
        }

        private bool BeginRemoteDeath(string id, float now)
        {
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote)) return false;
            _remotes.Remove(id);
            if (remote.Player != null)
            {
                remote.Player.Dead = true;
                remote.Player.Hp = 0;
            }
            remote.Moving = false;
            remote.PresentationMoving = false;
            remote.Velocity = Vector3.zero;
            remote.PresentationVelocity = Vector3.zero;
            remote.View?.SetDead(true);
            if (remote.Root == null) return true;

            remote.Root.name = "RemoteDeath:" + id;
            foreach (Collider collider in remote.Root.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;
            _deathVisuals.Add(new DeathVisual
            {
                Root = remote.Root,
                RemoveAt = now + DeathVisualLifetime
            });
            return true;
        }

        private void UpdateDeathVisuals(float now)
        {
            for (int i = _deathVisuals.Count - 1; i >= 0; i--)
            {
                DeathVisual visual = _deathVisuals[i];
                if (visual.Root != null && now < visual.RemoveAt) continue;
                if (visual.Root != null) DisposeRemoteRoot(visual.Root);
                _deathVisuals.RemoveAt(i);
            }
        }

        private static void DisposeRemoteRoot(GameObject root)
        {
            if (root == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying) Object.DestroyImmediate(root);
            else Object.Destroy(root);
#else
            Object.Destroy(root);
#endif
        }

        /// <summary>
        /// Модель, затем оружие: хвату нужны уже созданные кости.
        /// Оружие приходит в publicPlayer.weapon (server.js:18259).
        /// </summary>
        private async System.Threading.Tasks.Task LoadRemoteVisuals(Remote remote, int generation)
        {
            try
            {
                if (remote == null || remote.View == null || remote.Player == null) return;
                await remote.View.Load(BaseUrl, remote.Player.Appearance);
                await ApplyRemoteEquipment(remote);
            }
            catch (System.Exception error) { Debug.LogException(error); }
            finally { if (generation == _visualGeneration) _visualLoadsInFlight = Mathf.Max(0, _visualLoadsInFlight - 1); }
        }

        private async System.Threading.Tasks.Task ApplyRemoteEquipment(Remote remote)
        {
            if (remote == null || remote.View == null || !remote.View.Ready || remote.Player == null) return;
            remote.View.SetInjuries(remote.Player.Injuries);
            var player = remote.Player;
            bool weaponResolved = remote.View.WeaponReady || string.IsNullOrEmpty(player.Weapon) || player.Weapon == "fists";
            if (remote.EquipmentApplied && weaponResolved && !remote.View.PendingEquipmentVisuals
                && remote.AppliedWeapon == player.Weapon
                && JToken.DeepEquals(remote.AppliedEquipment,player.Equipment)
                && JToken.DeepEquals(remote.AppliedWeaponVisuals,player.WeaponVisuals)) return;
            int request = ++remote.EquipmentRequest;
            string weapon = player.Weapon;
            var equipment = player.Equipment != null ? (JObject)player.Equipment.DeepClone() : null;
            var visuals = player.WeaponVisuals != null ? (JObject)player.WeaponVisuals.DeepClone() : null;
            await System.Threading.Tasks.Task.WhenAll(
                remote.View.EquipWeapon(BaseUrl, weapon),
                remote.View.EquipItems(BaseUrl, equipment));
            if (remote.View==null || request!=remote.EquipmentRequest) return;
            remote.View.ApplyWeaponModifications(visuals);
            remote.AppliedWeapon=weapon; remote.AppliedEquipment=equipment; remote.AppliedWeaponVisuals=visuals;
            remote.EquipmentApplied=true;
        }

        private void HandlePlayerLeft(string id)
        {
            if (string.IsNullOrEmpty(id) || !_remotes.TryGetValue(id, out Remote remote)) return;

            if (remote.Root != null) Destroy(remote.Root);
            _remotes.Remove(id);
            if (LogPlayerLifecycle) Debug.Log("[ROA] Другой игрок вышел: " + id + "; в комнате: " + _remotes.Count);
        }

        private void HandleMoved(PlayerMovement movement)
        {
            if (string.IsNullOrEmpty(movement.Id)) return;
            if (!_remotes.TryGetValue(movement.Id, out Remote remote)) return;

            // Пакеты volatile и могут обгонять друг друга — устаревший игнорируем.
            if (movement.Seq != 0 && movement.Seq <= remote.LastSeq) return;
            remote.LastSeq = movement.Seq;

            Vector3 position = RoaCoords.ToUnity(movement.X, movement.Z);

            remote.TargetPosition = position;
            remote.Velocity = movement.Moving
                ? RoaCoords.VelocityToUnity(movement.Vx, movement.Vz)
                : Vector3.zero;
            remote.TargetYawDeg = RoaCoords.AngleToYawDeg(movement.Angle);
            remote.LastPacketTime = Time.time;
            remote.Moving = movement.Moving;
            remote.Crouching = movement.Crouching;
        }

        private void Update()
        {
            using (RoaFrameWorkTrace.Measure(RoaFrameWorkTrace.Stage.Remotes))
            using (UpdateMarker.Auto()) UpdateActors();
        }

        private void UpdateActors()
        {
            // Native prefabs can finish synchronously: do not instantiate 200
            // complete rigs inside a single join callback, even with warm caches.
            float loadStarted = Time.realtimeSinceStartup;
            int loadsStarted = 0;
            while (_pendingVisuals.Count > 0 && _visualLoadsInFlight < 2 && loadsStarted < 2
                && Time.realtimeSinceStartup - loadStarted < .002f)
            {
                Remote pending = _pendingVisuals.Dequeue();
                if (pending.Root == null || pending.Player == null
                    || !_remotes.TryGetValue(pending.Player.Id, out Remote current) || current != pending) continue;
                _visualLoadsInFlight++; loadsStarted++;
                _ = LoadRemoteVisuals(pending, _visualGeneration);
            }
            bool mobile = Application.isMobilePlatform || ForceMobilePresentation;
            bool reducedPoses = mobile || QualitySettings.GetQualityLevel() <= 1;
            int poseBudget = reducedPoses ? MobileDetailedPoseBudget : DesktopDetailedPoseBudget;
            bool hasCamera = _worldCamera != null;
            bool cullToView=hasCamera&&_worldCamera.isActiveAndEnabled;
            if(cullToView)GeometryUtility.CalculateFrustumPlanes(_worldCamera,_viewPlanes);
            Vector3 cameraPosition = hasCamera ? _worldCamera.transform.position : Vector3.zero;
            bool crowdMeshes=hasCamera&&_remotes.Count>32&&reducedPoses;
            float pixelHeight=hasCamera?Mathf.Abs(_worldCamera.projectionMatrix.m11)*_worldCamera.pixelHeight*1.1f:0;
            bool orthographic=hasCamera&&_worldCamera.orthographic;
            Vector3 cameraForward=hasCamera?_worldCamera.transform.forward:Vector3.forward;
            bool blocksWorld = RoaGameBootstrap.BlocksWorldHud;
            float now = Time.time, dt = Time.deltaTime;
            float latency = RoaNetworkActorMotion.OneWayLatencySeconds(Socket != null ? Socket.PingMs : -1f, MaxExtrapolationSeconds);
            float turnBlend = 1f - Mathf.Exp(-12f * dt);
            _poseCandidates.Clear();
            foreach (Remote remote in _remotes.Values)
            {
                remote.DetailedPose = false;
                if (remote.Root == null || remote.View == null) continue;
                Vector3 at = remote.FramePosition = remote.Transform.position;
                remote.FrameInView=!cullToView||RoaActorPresentationLod.IntersectsView(_viewPlanes,at,!string.IsNullOrEmpty(remote.VehicleItemId));
                Vector3 observer = hasCamera ? cameraPosition : at;
                bool visible = (remote.Gate == null || remote.Gate.IsVisible) && !blocksWorld && remote.FrameInView;
                if (RoaActorPresentationLod.Select(at, observer, visible, mobile, remote.View.PresentationTier) != RoaActorPresentationTier.Near) continue;
                float dx = at.x - observer.x, dz = at.z - observer.z;
                // Keep an existing detailed pose through small distance ties.
                remote.PosePriority = (dx * dx + dz * dz) * (remote.View.PresentationTier == RoaActorPresentationTier.Near ? .9f : 1f);
                OfferDetailedPose(remote, poseBudget);
            }
            foreach (Remote candidate in _poseCandidates) candidate.DetailedPose = true;
            _farStateCandidates.Clear();
            foreach (Remote remote in _remotes.Values)
            {
                if (remote.Root == null) continue;

                float sincePacket = now - remote.LastPacketTime + latency;
                Transform t = remote.Transform;
                bool riding = !string.IsNullOrEmpty(remote.VehicleItemId);
                RoaNetworkActorMotion.Sample motion = RoaNetworkActorMotion.Step(
                    remote.FramePosition, remote.TargetPosition, remote.Velocity, remote.Moving,
                    sincePacket, dt, SmoothTime,
                    MaxExtrapolationSeconds, SnapDistance, ref remote.SmoothVelocity,
                    riding ? RoaNetworkActorMotion.RidingSpeedCeiling : RoaNetworkActorMotion.WalkingSpeedCeiling);
                Vector3 presentedPosition = motion.Position;
                using(RoaFrameWorkTrace.Measure(RoaFrameWorkTrace.Stage.Ground))
                using(GroundMarker.Auto())presentedPosition = RoaNetworkActorMotion.GroundedPosition(presentedPosition, remote.FramePosition.y);
                remote.PresentationVelocity = motion.VisualVelocity;
                remote.PresentationMoving = motion.Moving;
                remote.FrameSnapped = motion.Snapped;
                if (motion.Snapped) remote.StepFx = default(RoaMovementFx.ActorStepState);

                if (remote.RotationYaw != remote.TargetYawDeg)
                {
                    remote.RotationYaw = remote.TargetYawDeg;
                    remote.TargetRotation = Quaternion.Euler(0f, remote.TargetYawDeg, 0f);
                }
                t.SetPositionAndRotation(presentedPosition, Quaternion.Slerp(t.rotation, remote.TargetRotation, turnBlend));
                remote.FramePosition = presentedPosition;

                // Локомоция берётся из серверной скорости: у удалённых игроков
                // своего ввода нет, а взгляд и путь так же независимы, как у своего.
                if (remote.View != null && remote.View.Ready)
                {
                    remote.View.SetAim(remote.AimPoint, now < remote.AimUntil);
                    if(remote.DetailedPose || riding)ApplyPresentationState(remote,now,reducedPoses,true);
                    else _farStateCandidates.Add(remote);
                }

                // Туман скрывает рендереры, но сеть, интерполяция и выбор клипа
                // продолжают обновляться. Сэмплинг костей для невидимого актёра
                // Unity отсекает отдельно через BasedOnRenderers.
                if (remote.Gate != null)
                    remote.Gate.SetVisible(Fog == null || Fog.IsVisible(presentedPosition, remote.Crouching));

                bool visible = remote.Gate == null || remote.Gate.IsVisible;
                bool presentationVisible = visible && !blocksWorld && remote.FrameInView;
                Vector3 observer = hasCamera ? cameraPosition : presentedPosition;
                if (remote.View != null)
                {
                    bool meshEligible=crowdMeshes&&remote.View.SupportsCrowdMesh;
                    float pixels=meshEligible?(orthographic?pixelHeight:pixelHeight/Mathf.Max(.1f,Vector3.Dot(presentedPosition-cameraPosition,cameraForward)-1.1f)):0;
                    remote.View.SetCrowdMeshDetail(RoaActorPresentationLod.UseCrowdMesh(meshEligible,remote.View.CrowdMeshDetail,pixels));
                    RoaActorPresentationTier tier = RoaActorPresentationLod.Select(
                        presentedPosition, observer, presentationVisible, mobile,
                        remote.View.PresentationTier);
                    if (tier == RoaActorPresentationTier.Near && !remote.DetailedPose) tier = RoaActorPresentationTier.Far;
                    remote.View.SetPresentationLod(tier);
                    remote.View.RemotePoseInterval = RoaActorPresentationLod.PoseInterval(tier, reducedPoses);
                }
                // Седок не шагает: вместо шагов пыль из-под колёс — без звука шагов.
                if (_movementFx != null && riding)
                {
                    RoaVehicleView vehicle = remote.View != null ? remote.View.Vehicle : null;
                    _movementFx.TrackWheels(ref remote.StepFx, presentedPosition, remote.PresentationVelocity,
                        remote.PresentationMoving, presentationVisible, observer,
                        vehicle != null ? vehicle.RearWheelOffset : RoaMovementFx.RearWheelOffset,
                        RoaGroundPrints.TwinTrack(remote.VehicleItemId));
                }
                else if (_movementFx != null)
                {
                    _movementFx.TrackActor(ref remote.StepFx, presentedPosition, remote.PresentationVelocity,
                        remote.PresentationMoving, presentationVisible, remote.Crouching, observer,
                        remote.Player != null ? remote.Player.MovementNoiseMultiplier : 1f);
                }
            }
            // A synchronized turn/stop must not evaluate all distant rigs in
            // one frame. Positions above remain current even for deferred rigs.
            _stateBudget.Begin(_farStateCandidates.Count,reducedPoses?64:96);
            LastFrameFarStateUpdates=0;
            while(_stateBudget.Next(out int stateIndex))
                if(ApplyPresentationState(_farStateCandidates[stateIndex],now,reducedPoses,false))
                { _stateBudget.Applied();LastFrameFarStateUpdates++; }
            UpdateDeathVisuals(Time.unscaledTime);
        }

        private bool ApplyPresentationState(Remote remote,float now,bool reduced,bool detailed)
        {
            bool urgent=remote.FrameSnapped || remote.StateMoving!=remote.PresentationMoving || remote.StateCrouching!=remote.Crouching
                || Mathf.Abs(Mathf.DeltaAngle(remote.StateYaw,remote.TargetYawDeg))>=15;
            if(!remote.StateClock.Due(now,detailed,urgent,reduced,out float stateDelta))return false;
            using(RoaFrameWorkTrace.Measure(RoaFrameWorkTrace.Stage.Locomotion))
            using(StateMarker.Auto())
            {
                remote.View.UpdateLocomotion(remote.PresentationVelocity,remote.TargetYawDeg,
                    remote.PresentationMoving,remote.Crouching,presentationDelta:stateDelta);
                remote.StateMoving=remote.PresentationMoving;remote.StateCrouching=remote.Crouching;remote.StateYaw=remote.TargetYawDeg;
                if(!string.IsNullOrEmpty(remote.GatherType)&&!remote.PresentationMoving)
                    RoaInteraction.PlayGatherClip(remote.View,remote.GatherType,remote.GatherCycleSeconds+.4f);
                else if(string.IsNullOrEmpty(remote.GatherType))remote.View.StopGatherAction();
            }
            return true;
        }

        // A bounded max-heap keeps the closest K actors in O(N log K), without
        // sorting the whole crowd or allocating a comparer each frame.
        private void OfferDetailedPose(Remote value, int capacity)
        {
            int index;
            if (_poseCandidates.Count < capacity)
            {
                index = _poseCandidates.Count; _poseCandidates.Add(value);
                while (index > 0)
                {
                    int parent = (index - 1) / 2;
                    if (_poseCandidates[parent].PosePriority >= value.PosePriority) break;
                    _poseCandidates[index] = _poseCandidates[parent]; index = parent;
                }
                _poseCandidates[index] = value;
                return;
            }
            if (capacity == 0 || value.PosePriority >= _poseCandidates[0].PosePriority) return;
            index = 0;
            while (index * 2 + 1 < _poseCandidates.Count)
            {
                int child = index * 2 + 1;
                if (child + 1 < _poseCandidates.Count && _poseCandidates[child + 1].PosePriority > _poseCandidates[child].PosePriority) child++;
                if (_poseCandidates[child].PosePriority <= value.PosePriority) break;
                _poseCandidates[index] = _poseCandidates[child]; index = child;
            }
            _poseCandidates[index] = value;
        }

        public void Clear()
        {
            _visualGeneration++; _visualLoadsInFlight = 0; _pendingVisuals.Clear();
            foreach (Remote remote in _remotes.Values)
                if (remote.Root != null) DisposeRemoteRoot(remote.Root);
            _remotes.Clear();

            for (int i = 0; i < _deathVisuals.Count; i++)
                if (_deathVisuals[i].Root != null) DisposeRemoteRoot(_deathVisuals[i].Root);
            _deathVisuals.Clear();
        }

        public void CollectMinimapMarkers(List<RoaMinimap.Marker> markers)
        {
            if (markers == null) return;
            foreach (Remote remote in _remotes.Values)
            {
                if (remote == null || remote.Root == null || remote.Player == null || remote.Player.Dead) continue;
                if (remote.Gate != null && !remote.Gate.IsVisible) continue;
                markers.Add(new RoaMinimap.Marker(RoaMinimap.MarkerKind.RemotePlayer,
                                                   remote.FramePosition));
            }
        }

        public void CollectCharacterViews(List<RoaCharacterView> views)
        {
            if (views == null) return;
            foreach (Remote remote in _remotes.Values)
                if (remote?.View != null) views.Add(remote.View);
        }

        public void CollectNameplates(List<RoaActorNameplates.Entry> rows, Vector3 origin, float maxDistance)
        {
            if (rows == null) return;
            float maxSq = maxDistance * maxDistance;
            foreach (KeyValuePair<string, Remote> pair in _remotes)
            {
                Remote remote = pair.Value;
                if (remote == null || remote.Root == null || remote.Player == null || remote.Player.Dead) continue;
                if (remote.Gate != null && !remote.Gate.IsVisible) continue;
                Vector3 delta = remote.FramePosition - origin;
                delta.y = 0f;
                if (delta.sqrMagnitude > maxSq) continue;
                rows.Add(new RoaActorNameplates.Entry
                {
                    Key = remote.NameplateKey,
                    Name = string.IsNullOrEmpty(remote.Player.Name) ? "Игрок" : remote.Player.Name,
                    Hp = remote.Player.Hp,
                    MaxHp = Mathf.Max(1, remote.Player.MaxHp),
                    Level = remote.Player.Level,
                    World = remote.FramePosition + Vector3.up * 2.05f,
                    Hostile = true,
                    IsPlayer = true
                });
            }
        }
    }
}
