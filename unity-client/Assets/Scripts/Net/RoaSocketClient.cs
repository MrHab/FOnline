using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Net.SocketIo;
using UnityEngine;
using Unity.Profiling;

namespace RealmOfAshes.Net
{
    /// <summary>
    /// Realtime-канал к авторитетному серверу.
    ///
    /// Транспорт (RoaSocketIoConnection) работает в фоновых потоках, а Unity API
    /// доступен только из главного. Поэтому всё, что приходит из сети, складывается
    /// в очередь и разбирается в Update() — трогать Transform прямо в обработчике нельзя.
    ///
    /// Сервер авторитетен во всём: клиент только предлагает своё состояние событием
    /// state и применяет то, что вернулось. Никакой локальный расчёт урона, AP или
    /// коллизий не является истиной.
    /// </summary>
    public sealed class RoaSocketClient : MonoBehaviour
    {
        private static readonly ProfilerMarker InboxMarker = new ProfilerMarker("ROA.NetworkInbox");
        private static readonly ProfilerMarker PlayerFrameMarker = new ProfilerMarker("ROA.PlayerFrame");
        private static readonly ProfilerMarker PlayerVitalsMarker = new ProfilerMarker("ROA.PlayerVitals");
        /// <summary>Таймаут join. Значение из docs/wiki/SOCKET_EVENTS.md (v7.76.5): 5000 мс.</summary>
        public const float JoinTimeoutSeconds = 5f;

        /// <summary>Минимальный интервал между пакетами state: 50 мс = 20 Гц, как у web-клиента.</summary>
        public const float StateSendIntervalSeconds = 0.05f;

        /// <summary>
        /// Gameplay acknowledgements must always finish locally, even when a
        /// packet or the connection disappears. Otherwise the owning screen can
        /// remain locked in a pending state forever.
        /// </summary>
        public const float GameplayAckTimeoutSeconds = 10f;

        public enum ConnectionPhase
        {
            Disconnected,
            Connecting,
            Connected,
            Joining,
            Joined,
            Rejected
        }

        public ConnectionPhase Phase { get; private set; } = ConnectionPhase.Disconnected;
        public string LastError { get; private set; } = string.Empty;
        public JoinAck Session { get; private set; }
        public float PingMs { get; private set; } = -1f;
        public int ReconnectAttempt { get { return _reconnectAttempt; } }
        public bool ReconnectScheduled { get { return _reconnectScheduled; } }
        public float ReconnectDelayRemainingSeconds
        {
            get
            {
                return _reconnectScheduled
                    ? Mathf.Max(0f, _reconnectAt - Time.realtimeSinceStartup)
                    : 0f;
            }
        }

        // Игровые события, уже разложенные по главному потоку.
        public event Action<JoinAck> OnJoined;
        public event Action<string> OnRejected;
        public event Action<string> OnDisconnected;
        public event Action<PlayerMovement> OnRemotePlayerMoved;
        public event Action<PublicPlayer> OnPlayerJoined;
        public event Action<string> OnPlayerLeft;
        public event Action<JObject> OnAuthoritativeSelf;
        public event Action<EnemyFrameEvent> OnEnemyFrame;
        public event Action<JObject> OnEnemySnapshot;
        public event Action<JObject> OnEnemyActivityDelta;
        public event Action<JObject> OnWorldState;
        public event Action<JObject> OnAnomalyState;
        /// <summary>Погода комнаты (kromka.weather.v1): рассылка при заметной смене; при входе она же приходит в worldState.weather.</summary>
        public event Action<JObject> OnWeatherState;
        /// <summary>Локация комнаты изменилась на сервере (застроили или снесли участок).</summary>
        public event Action<JObject> OnLocationRevision;
        public event Action<JObject> OnBoltThrown;

        /// <summary>Игрок комнаты (в том числе свой) сел на транспорт или спешился: id, vehicle, reason.</summary>
        public event Action<JObject> OnPlayerVehicle;
        /// <summary>Другой игрок начал или закончил сбор ресурса (type пуст — закончил).</summary>
        public event Action<JObject> OnPlayerGathering;
        public event Action<JObject> OnArtifactState;
        public event Action<JObject> OnArtifactAbilityUsed;
        public event Action<JObject> OnPersonalBaseState;
        public event Action<JObject> OnKromkaClanState;
        public event Action<JObject> OnKromkaSiegeState;
        public event Action<JObject> OnTerritoryOutpostState;
        /// <summary>Версионированный полный снимок A-Life текущей локации.</summary>
        public event Action<JObject> OnAlifeUpdate;
        /// <summary>Small authoritative caravan positions for all map views.</summary>
        public event Action<JObject> OnCaravanPositions;
        public event Action<JObject> OnRaiderBaseSites;
        public event Action<JObject> OnPveAreaState;
        public event Action<JObject> OnDangerCellNotice;
        public event Action<JObject> OnPublicEventState;
        public event Action<JObject> OnWorldBossState;
        public event Action<JObject> OnLabHallState;
        public event Action<JObject> OnKromkaOnboardingState;
        public event Action<JObject> OnWorldActivityFeedChanged;
        public event Action<JObject> OnPlayerChatMessage;
        public event Action<JObject> OnSystemNotice;

        /// <summary>Полный снимок серверных контейнеров текущей комнаты.</summary>
        public event Action<JObject> OnWorldContainers;

        /// <summary>Точечное изменение одного серверного контейнера.</summary>
        public event Action<JObject> OnWorldContainerUpdated;

        /// <summary>Ассортимент/состояние NPC изменились после сделки или квеста.</summary>
        public event Action<JObject> OnEnemyTradeUpdated;
        public event Action<JObject> OnCaravanTradeClosed;

        /// <summary>Игрок спровоцировал мирную группу в случайной встрече.</summary>
        public event Action<JObject> OnEncounterFactionHostile;

        /// <summary>Точечное серверное изменение ресурсного узла после добычи или респауна.</summary>
        public event Action<JObject> OnResourceUpdated;

        public event Action<JObject> OnGroundItemPicked;
        public event Action<JObject> OnEnemyMelee;
        public event Action<JObject> OnEnemyAttack;
        public event Action<JObject> OnEnemyAttackMiss;
        public event Action<JObject> OnEnemyGrenadeTelegraph;
        public event Action<JObject> OnEnemyGrenadeDetonate;
        public event Action<JObject> OnEnemyKilled;
        public event Action<JObject> OnPlayerStatusEffect;

        /// <summary>Адресное предложение торговли, дружбы или вступления в клан.</summary>
        public event Action<JObject> OnSocialActionReceived;

        /// <summary>Серверное состояние безопасной сделки между двумя игроками.</summary>
        public event Action<JObject> OnPlayerTradeUpdated;

        /// <summary>Друзья, заявки и клан изменились в постоянном серверном состоянии.</summary>
        public event Action<JObject> OnSocialStateUpdated;

        /// <summary>Канонический блок combat из ack атаки, перезарядки или отказа.</summary>
        public event Action<JObject> OnCombatState;

        /// <summary>Другой игрок перезарядился — визуал движения рук.</summary>
        public event Action<JObject> OnPlayerReloaded;

        /// <summary>Выстрел в комнате: вспышка и замах у стрелявшего.</summary>
        public event Action<JObject> OnShot;

        /// <summary>Ближняя атака игрока — визуал замаха.</summary>
        public event Action<JObject> OnMelee;

        /// <summary>
        /// Состав и статус живых игроков комнаты, раз в секунду. Включает и
        /// самого игрока, поэтому отсюда берутся собственные HP, AP и уровень:
        /// в authoritativePlayerState их нет (server.js:21996).
        /// </summary>
        public event Action<List<PublicPlayer>> OnRoomSnapshot;
        public event Action<PlayerVitals> OnPlayerVitals;

        /// <summary>Авторитетный урон по игроку: HP, источник, эффекты.</summary>
        public event Action<JObject> OnPlayerDamaged;

        /// <summary>Авторитетный итог лечения любого игрока в комнате.</summary>
        public event Action<JObject> OnPlayerHealed;
        public event Action<JObject> OnMedicalConsentRequested;
        public event Action<JObject> OnMedicalConsentResolved;

        /// <summary>Другой игрок умер, сменил комнату или возродился в текущей.</summary>
        public event Action<JObject> OnPlayerRespawned;

        /// <summary>Сервер возродил локального игрока в поселении.</summary>
        public event Action<JObject> OnServerRespawn;

        /// <summary>Мировая симуляция адресно перенесла игрока в другую комнату.</summary>
        public event Action<JObject> OnServerWorldTransfer;

        /// <summary>
        /// Полный снимок предметов на земле. Сервер шлёт его не чаще 120 мс,
        /// но принудительно сразу после значимого действия, поэтому отдельные
        /// события появления и подбора клиенту не нужны.
        /// </summary>
        public event Action<JObject> OnGroundItems;

        private RoaSocketIoConnection _connection;
        private RoaAuthClient _auth;
        private string _characterId;
        private string _baseUrl;

        /// <summary>
        /// Адрес HTTP/Socket.IO-сервера без завершающего слеша. Клиентские системы
        /// используют тот же origin для загрузки статических GLB, что и браузер.
        /// </summary>
        public string ServerOrigin { get { return (_baseUrl ?? string.Empty).TrimEnd('/'); } }

        // Заполняется только при первом входе новым персонажем.
        private string _newCharacterName;
        private CharacterAppearance _newAppearance;
        private CharacterSpecial _newSpecial;
        private string[] _newTaggedSkills;
        private string[] _newTraits;

        private readonly ConcurrentQueue<Action> _mainThread = new ConcurrentQueue<Action>();
        private readonly JsonSerializer _serializer = JsonSerializer.CreateDefault();

        private sealed class PendingAckRequest
        {
            public long Id;
            public string EventName;
            public float Deadline;
            public Action<JObject> Callback;
            private const int Waiting = 0, Received = 1, TimedOut = 2;
            private int _completion;

            public bool TryReceiveResponse()
            {
                return System.Threading.Interlocked.CompareExchange(ref _completion, Received, Waiting) == Waiting;
            }
            public bool TryTimeout(float now)
            {
                return AckRequestExpired(now, Deadline)
                    && System.Threading.Interlocked.CompareExchange(ref _completion, TimedOut, Waiting) == Waiting;
            }
        }

        private readonly Dictionary<long, PendingAckRequest> _pendingAcks =
            new Dictionary<long, PendingAckRequest>();
        private long _nextAckRequestId;

        private long _stateSeq;
        private float _stateCooldown;
        private Task _stateSendTask;
        private RoaSocketIoConnection _stateSendConnection;
        private bool _lastSentMoving;
        private bool _lastSentCrouching;

        // enemyFrame — volatile: пакеты обгоняют друг друга, устаревший seq надо отбросить.
        private long _lastEnemyFrameSeq;

        private float _joinDeadline;
        private bool _joinPending;
        private bool _reconnectScheduled;
        private float _reconnectAt;
        private int _reconnectAttempt;
        private bool _rejoinScheduled;
        private float _rejoinAt;
        private int _rejoinAttempt;
        // Прошлый сокет отпускает сервер по ping-таймауту socket.io (около 45 с),
        // поэтому пяти попыток с ростом паузы хватает, чтобы перекрыть это окно.
        private const int MaxTemporaryRejoinAttempts = 5;
        private bool _shuttingDown;
        private bool _connectFailureLogged;

        private const float NetworkPingIntervalSeconds = 2f;
        private const float NetworkPingTimeoutSeconds = 3.5f;
        private float _nextNetworkPingAt;
        private float _networkPingDeadline;
        private float _networkPingStartedAt;
        private bool _networkPingPending;
        private int _networkPingRequestId;

        /// <summary>Войти существующим персонажем.</summary>
        public void Connect(string baseUrl, RoaAuthClient auth, string characterId)
        {
            ConnectInternal(baseUrl, auth, characterId);
        }

        /// <summary>Close a rejected/failed join so the character form can be corrected and submitted again.</summary>
        public void DisconnectForRetry()
        {
            _reconnectScheduled = false;
            _joinPending = false;
            ResetNetworkPing();
            FailPendingAcks(false, true);
            Phase = ConnectionPhase.Disconnected;
            Session = null;
            RoaSocketIoConnection connection = _connection;
            _connection = null;
            connection?.Dispose();
            _newCharacterName = null;
            _newAppearance = null;
            _newSpecial = null;
            _newTaggedSkills = null;
            _newTraits = null;
        }

        /// <summary>
        /// Войти, создав персонажа на лету. Сервер валидирует внешность, навыки
        /// и перки в newServerCharacterSelectionError() (server.js:6939) и отклоняет
        /// весь join, если что-то не из разрешённого набора.
        /// </summary>
        public void ConnectWithNewCharacter(string baseUrl, RoaAuthClient auth, string characterId,
                                            string name, CharacterAppearance appearance,
                                            CharacterSpecial special, string[] taggedSkills, string[] traits)
        {
            _newCharacterName = name;
            _newAppearance = appearance;
            _newSpecial = special;
            _newTaggedSkills = taggedSkills;
            _newTraits = traits;

            ConnectInternal(baseUrl, auth, characterId);
        }

        private void ConnectInternal(string baseUrl, RoaAuthClient auth, string characterId)
        {
            if (Phase != ConnectionPhase.Disconnected)
            {
                Debug.LogWarning("[ROA] Connect вызван при активном соединении — игнорирую.");
                return;
            }

            _auth = auth;
            _characterId = characterId;
            _baseUrl = baseUrl;
            _shuttingDown = false;
            _reconnectAttempt = 0;
            _reconnectScheduled = false;
            _rejoinAttempt = 0;
            _rejoinScheduled = false;
            _connectFailureLogged = false;
            LastError = string.Empty;

            BeginTransportConnection();
        }

        private void BeginTransportConnection()
        {
            if (_shuttingDown || _auth == null || string.IsNullOrEmpty(_baseUrl)) return;
            _reconnectScheduled = false;
            Phase = ConnectionPhase.Connecting;

            RoaSocketIoConnection previous = _connection;
            _connection = null;
            _stateSendTask = null;
            _stateSendConnection = null;
            FailPendingAcks(false, true);
            previous?.Dispose();

            // Уходит в socket.handshake.auth. Сервер читает отсюда clientInstanceId,
            // если он не пришёл в самом join (server.js:19118).
            var handshakeAuth = new
            {
                clientInstanceId = _auth.ClientInstanceId,
                deviceType = _auth.DeviceType,
                controlType = _auth.ControlType
            };

            var connection = new RoaSocketIoConnection(_baseUrl, handshakeAuth);
            _connection = connection;
            RegisterHandlers();

            connection.ConnectAsync().ContinueWith(task =>
            {
                if (!task.IsFaulted) return;

                string message = task.Exception?.GetBaseException().Message ?? "неизвестная ошибка";
                _mainThread.Enqueue(() =>
                {
                    if (_connection != connection || _shuttingDown) return;
                    Phase = ConnectionPhase.Disconnected;
                    LastError = "Не удалось подключиться: " + message;
                    ReportConnectFailureOnce(LastError);
                    ScheduleReconnect();
                });
            });
        }

        private void RegisterHandlers()
        {
            RoaSocketIoConnection registeredConnection = _connection;
            _connection.OnConnected += () => _mainThread.Enqueue(() =>
            {
                if (_connection != registeredConnection || _shuttingDown) return;
                Phase = ConnectionPhase.Connected;
                SendJoin();
            });

            _connection.OnDisconnected += reason => _mainThread.Enqueue(() =>
            {
                if (_connection != registeredConnection || _shuttingDown) return;
                bool rejected = Phase == ConnectionPhase.Rejected;
                // Игровой authority до нового успешного join считается потерянным.
                Phase = ConnectionPhase.Disconnected;
                Session = null;
                _joinPending = false;
                ResetNetworkPing();
                FailPendingAcks(false, true);
                ReportConnectFailureOnce("Соединение потеряно: " + reason);
                OnDisconnected?.Invoke(reason);
                if (!rejected) ScheduleReconnect();
            });

            _connection.OnConnectError += message => _mainThread.Enqueue(() =>
            {
                if (_connection != registeredConnection || _shuttingDown) return;
                Phase = ConnectionPhase.Disconnected;
                LastError = "Ошибка подключения: " + message;
                FailPendingAcks(false, true);
                ReportConnectFailureOnce(LastError);
                OnDisconnected?.Invoke(message);
                ScheduleReconnect();
            });

            _connection.OnError += error => _mainThread.Enqueue(() => Debug.LogException(error));

            _connection.On("sessionRejected", args => _mainThread.Enqueue(() =>
            {
                var rejected = First<SessionRejected>(args);
                _joinPending = false;
                // rejectJoin шлёт и ack, и это событие. Временный отказ обрабатывает
                // ветка ack: здесь достаточно не уводить сессию в окончательный отказ.
                if (ScheduleRejoinIfTemporary(rejected?.Code)) return;
                Phase = ConnectionPhase.Rejected;
                LastError = rejected?.Error ?? "Сессия отклонена сервером.";
                OnRejected?.Invoke(LastError);
            }));

            _connection.On("playerState", args => _mainThread.Enqueue(() =>
            {
                var evt = First<PlayerStateEvent>(args);
                if (evt?.Player == null || !IsForCurrentRoom(evt.RoomId)) return;
                OnRemotePlayerMoved?.Invoke(evt.Player.Value);
            }));

            var playerFrames = new RoaPlayerFrameInbox();
            var binaryFrames = new RoaBinaryPlayerFrameInbox();
            var binaryFrameRows = new List<RoaPlayerFrameBinary.Row>(256);
            _connection.OnBorrowedMovement += frame =>
            {
                if (_connection != registeredConnection || !IsForCurrentRoom(frame.RoomId) || !binaryFrames.Offer(frame)) return;
                _mainThread.Enqueue(() =>
                {
                    binaryFrames.Take(binaryFrameRows,out string room);
                    if (_connection == registeredConnection) ApplyBinaryPlayerFrameRows(room, binaryFrameRows);
                });
            };
            _connection.On("playerFrame", args =>
            {
                var payload = args?.Count > 0 ? args[0] as JObject : null;
                if (payload == null) return;
                RoaPlayerFrameCompression.ReadPlayers(payload, framePlayers =>
                {
                    if (_connection != registeredConnection || !IsForCurrentRoom(payload["roomId"]?.Value<string>())
                        || !playerFrames.Offer(payload["roomId"]?.Value<string>(), framePlayers)) return;
                    _mainThread.Enqueue(() =>
                    {
                        var rows = playerFrames.Take(out string roomId);
                        if (_connection == registeredConnection) ApplyPlayerFrameRows(roomId, rows);
                    });
                });
            });

            _connection.On("playerJoined", args => _mainThread.Enqueue(() =>
            {
                if (_connection != registeredConnection) return;
                var player = First<PublicPlayer>(args);
                RememberMovementIdentity(player);
                if (player != null) OnPlayerJoined?.Invoke(player);
            }));

            _connection.On("playerLeft", args => _mainThread.Enqueue(() =>
            {
                if (_connection != registeredConnection) return;
                var payload = First<JObject>(args);
                if (payload?["roomId"] != null && !IsForCurrentRoom(payload["roomId"].Value<string>())) return;
                string id = payload?["id"]?.ToString();
                ForgetMovementIdentity(id);
                if (!string.IsNullOrEmpty(id)) OnPlayerLeft?.Invoke(id);
            }));

            _connection.On("authoritativePlayerState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                ApplyAuthoritativeSelf(payload);
            }));

            _connection.On("enemyFrame", args => _mainThread.Enqueue(() =>
            {
                var frame = First<EnemyFrameEvent>(args);
                if (frame == null || !IsForCurrentRoom(frame.RoomId)) return;

                // Volatile-кадр мог прийти после более свежего — молча отбрасываем.
                if (frame.Seq <= _lastEnemyFrameSeq) return;
                _lastEnemyFrameSeq = frame.Seq;
                OnEnemyFrame?.Invoke(frame);
            }));

            _connection.On("enemyActivityDelta", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnEnemyActivityDelta?.Invoke(payload);
            }));

            _connection.On("enemySnapshot", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null) return;

                // Полный снимок задаёт состав сущностей заново, поэтому счётчик
                // volatile-кадров сбрасывается вместе с ним.
                _lastEnemyFrameSeq = 0;
                OnEnemySnapshot?.Invoke(payload);
            }));

            _connection.On("worldState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                // Broadcasts use { reason, state }, while join/request acknowledgements
                // contain the snapshot itself. Expose one shape to every Unity system.
                JObject state = payload?["state"] as JObject ?? payload;
                if (state != null && IsForCurrentRoom(state["roomId"]?.ToString()))
                    OnWorldState?.Invoke(state);
            }));

            _connection.On("locationRevision", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentRoom(payload["roomId"]?.ToString()))
                    OnLocationRevision?.Invoke(payload);
            }));

            _connection.On("anomalyState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                JObject state = payload?["state"] as JObject ?? payload;
                if (state != null && IsForCurrentRoom(state["roomId"]?.ToString()))
                    OnAnomalyState?.Invoke(state);
            }));

            _connection.On("weatherState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentRoom(payload["roomId"]?.ToString()))
                    OnWeatherState?.Invoke(payload["weather"] as JObject);
            }));

            _connection.On("boltThrown", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentRoom(payload["roomId"]?.ToString()))
                    OnBoltThrown?.Invoke(payload);
            }));

            _connection.On("playerVehicle", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentRoom(payload["roomId"]?.ToString()))
                    OnPlayerVehicle?.Invoke(payload);
            }));

            _connection.On("playerGathering", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentRoom(payload["roomId"]?.ToString()))
                    OnPlayerGathering?.Invoke(payload);
            }));

            _connection.On("artifactAbilityUsed", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentRoom(payload["roomId"]?.ToString()))
                    OnArtifactAbilityUsed?.Invoke(payload);
            }));

            _connection.On("artifactState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentRoom(payload["roomId"]?.ToString()))
                    OnArtifactState?.Invoke(payload);
            }));

            _connection.On("personalBaseState", args => _mainThread.Enqueue(() =>
            {
                if (_connection != registeredConnection) return;
                var payload = First<JObject>(args);
                JObject state = payload?["state"] as JObject ?? payload;
                if (state != null) OnPersonalBaseState?.Invoke(state);
            }));

            _connection.On("kromkaClanState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                JObject state = payload?["state"] as JObject ?? payload;
                if (state != null) OnKromkaClanState?.Invoke(state);
            }));

            _connection.On("kromkaSiegeState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnKromkaSiegeState?.Invoke(payload);
            }));

            // Аванпосты Сердцевины: владелец, состояние события, отсчёт,
            // прогресс захвата и гарнизон одинаковы для всех игроков.
            _connection.On("territoryOutpostState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnTerritoryOutpostState?.Invoke(payload);
            }));

            _connection.On("alife:update", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                string locationId = payload?["locationId"]?.ToString();
                if (payload != null && !string.IsNullOrEmpty(locationId)
                    && string.Equals(locationId, Session?.LocationId, StringComparison.Ordinal))
                    OnAlifeUpdate?.Invoke(payload);
            }));

            _connection.On("caravan:positions", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload?["sites"] is JArray) OnCaravanPositions?.Invoke(payload);
            }));
            _connection.On("raiderBase:sites", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload?["sites"] is JArray) OnRaiderBaseSites?.Invoke(payload);
            }));

            // PvE-области: состояние личной встречи (затишье, следы, группы)
            // приходит всей комнате после каждой серверной проверки.
            _connection.On("pveAreaState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnPveAreaState?.Invoke(payload);
            }));

            // A-Life опасных клеток: группа подходит к сцене или следует маршруту —
            // строка приходит всей комнате.
            _connection.On("dangerCellNotice", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnDangerCellNotice?.Invoke(payload);
            }));

            // Залы боковых лабораторий: шкала угрозы, объявленный удар и
            // готовность узлов приходят всей комнате после каждого изменения.
            _connection.On("labHallState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnLabHallState?.Invoke(payload);
            }));

            // Публичные события пустоши: предупреждение об истечении, зачистка,
            // отсчёт спорного сундука и принудительный выход после окончания.
            _connection.On("publicEventState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnPublicEventState?.Invoke(payload);
            }));

            // Мировой босс: фаза щита/уязвимости, телеграф импульса, поражение
            // и перерождение — одинаково для всех в комнате установки.
            _connection.On("worldBossState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnWorldBossState?.Invoke(payload);
            }));

            _connection.On("kromkaOnboardingState", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnKromkaOnboardingState?.Invoke(payload);
            }));

            _connection.On("worldActivityFeedChanged", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnWorldActivityFeedChanged?.Invoke(payload);
            }));

            _connection.On("playerChatMessage", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnPlayerChatMessage?.Invoke(payload);
            }));

            _connection.On("systemNotice", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnSystemNotice?.Invoke(payload);
            }));

            _connection.On("worldContainersSnapshot", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnWorldContainers?.Invoke(payload);
            }));

            _connection.On("worldContainerUpdated", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnWorldContainerUpdated?.Invoke(payload);
            }));

            _connection.On("enemyTradeUpdated", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnEnemyTradeUpdated?.Invoke(payload);
            }));

            _connection.On("caravanTradeClosed", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnCaravanTradeClosed?.Invoke(payload);
            }));

            _connection.On("encounterFactionHostile", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnEncounterFactionHostile?.Invoke(payload);
            }));

            _connection.On("resourceUpdated", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnResourceUpdated?.Invoke(payload);
            }));

            _connection.On("socialActionReceived", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnSocialActionReceived?.Invoke(payload);
            }));

            _connection.On("playerTradeUpdated", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnPlayerTradeUpdated?.Invoke(payload);
            }));

            _connection.On("socialStateUpdated", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null) return;
                OnSocialStateUpdated?.Invoke(payload);
            }));

            _connection.On("playerReloaded", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnPlayerReloaded?.Invoke(payload);
            }));

            _connection.OnTypedSnapshot += frame => _mainThread.Enqueue(() =>
            {
                if(_connection==registeredConnection)ApplyTypedRoomSnapshotFrame(frame);
            });
            _connection.On("snapshot", args => _mainThread.Enqueue(() =>
            {
                if (_connection != registeredConnection) return;
                var payload = First<JObject>(args);
                if (payload == null) return;
                if (!IsForCurrentRoom(payload["roomId"]?.ToString())) return;

                var players = payload["players"]?.ToObject<List<PublicPlayer>>();
                if (players != null) foreach (var player in players) RememberMovementIdentity(player);
                if (players != null) OnRoomSnapshot?.Invoke(players);
            }));
            _connection.OnTypedVitals += frame => _mainThread.Enqueue(() =>
            {
                if(_connection==registeredConnection)ApplyTypedPlayerVitalsFrame(frame);
            });
            _connection.On("playerVitals", args => _mainThread.Enqueue(() =>
            {
                if (_connection != registeredConnection) return;
                var payload = First<JObject>(args);
                if (payload != null) ApplyPlayerVitalsFrame(payload);
            }));

            _connection.On("playerDamaged", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                string targetId = payload["playerId"]?.ToString() ?? payload["targetId"]?.ToString();
                if (string.IsNullOrEmpty(targetId) || targetId == Session?.Id) MergeLocalVitals(payload);
                OnPlayerDamaged?.Invoke(payload);
            }));

            _connection.On("playerHealed", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                string targetId = payload["targetId"]?.ToString() ?? payload["playerId"]?.ToString();
                if (string.IsNullOrEmpty(targetId) || targetId == Session?.Id) MergeLocalVitals(payload);
                OnPlayerHealed?.Invoke(payload);
            }));

            _connection.On("medicalConsentRequested", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnMedicalConsentRequested?.Invoke(payload);
            }));

            _connection.On("medicalConsentResolved", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnMedicalConsentResolved?.Invoke(payload);
            }));

            _connection.On("playerRespawned", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnPlayerRespawned?.Invoke(payload);
            }));

            _connection.On("serverRespawn", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || payload["ok"]?.ToObject<bool>() != true) return;
                ApplyServerRoomTransfer(payload);
                OnServerRespawn?.Invoke(payload);
            }));

            _connection.On("serverWorldTransfer", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || payload["ok"]?.ToObject<bool>() != true) return;
                ApplyServerRoomTransfer(payload);
                OnServerWorldTransfer?.Invoke(payload);
            }));

            _connection.On("groundItemsSnapshot", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnGroundItems?.Invoke(payload);
            }));

            _connection.On("groundItemPicked", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload == null || !IsForCurrentRoom(payload["roomId"]?.ToString())) return;
                OnGroundItemPicked?.Invoke(payload);
            }));

            _connection.On("shot", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnShot?.Invoke(payload);
            }));

            _connection.On("melee", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnMelee?.Invoke(payload);
            }));

            _connection.On("enemyMelee", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentLocation(payload["locationId"]?.ToString()))
                    OnEnemyMelee?.Invoke(payload);
            }));

            _connection.On("enemyAttackMiss", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentLocation(payload["locationId"]?.ToString()))
                    OnEnemyAttackMiss?.Invoke(payload);
            }));

            _connection.On("enemyAttack", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentLocation(payload["locationId"]?.ToString()))
                {
                    MergeLocalVitals(payload);
                    OnEnemyAttack?.Invoke(payload);
                }
            }));

            _connection.On("enemyGrenadeTelegraph", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentLocation(payload["locationId"]?.ToString()))
                    OnEnemyGrenadeTelegraph?.Invoke(payload);
            }));

            _connection.On("enemyGrenadeDetonate", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null && IsForCurrentLocation(payload["locationId"]?.ToString()))
                    OnEnemyGrenadeDetonate?.Invoke(payload);
            }));

            _connection.On("playerStatusEffect", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null)
                {
                    MergeLocalVitals(payload);
                    OnPlayerStatusEffect?.Invoke(payload);
                }
            }));

            _connection.On("enemyKilled", args => _mainThread.Enqueue(() =>
            {
                var payload = First<JObject>(args);
                if (payload != null) OnEnemyKilled?.Invoke(payload);
            }));
        }

        private T First<T>(JArray args) where T : class
        {
            if (args == null || args.Count == 0) return null;
            // Raw JSON events already have the requested representation. Going
            // through a serializer copies the full tree on the Unity thread.
            if (args[0] is T ready) return ready;

            try
            {
                return args[0].ToObject<T>(_serializer);
            }
            catch (JsonException error)
            {
                Debug.LogWarning("[ROA] Не удалось разобрать пакет " + typeof(T).Name + ": " + error.Message);
                return null;
            }
        }

        /// <summary>
        /// Пакеты из чужой комнаты надо отбрасывать: во время перехода между локациями
        /// в полёте остаются сообщения предыдущей сцены.
        ///
        /// Отбрасывать можно только когда обе стороны знают свою комнату и они разные.
        /// Пустой roomId (сессия ещё без комнаты) трактовать как «не совпало» нельзя:
        /// тогда фильтр режет вообще весь трафик.
        /// Та же логика в web-клиенте: public/js/game/05_multiplayer_core_state.js:390.
        /// </summary>
        private bool IsForCurrentRoom(string roomId)
        {
            if (string.IsNullOrEmpty(roomId)) return true;

            string mine = Session != null ? Session.RoomId : null;
            if (string.IsNullOrEmpty(mine)) return true;

            return roomId == mine;
        }

        private bool IsForCurrentLocation(string locationId)
        {
            if (string.IsNullOrEmpty(locationId)) return true;
            string mine = Session != null ? Session.LocationId : null;
            return string.IsNullOrEmpty(mine) || locationId == mine;
        }

        private void SendJoin()
        {
            RoaSocketIoConnection joinConnection = _connection;
            if (joinConnection == null) return;
            var request = new JoinRequest
            {
                Token = _auth.Token,
                DeviceId = _auth.DeviceId,
                ClientInstanceId = _auth.ClientInstanceId,
                DeviceType = _auth.DeviceType,
                ControlType = _auth.ControlType,
                CharacterId = _characterId,
                EnemyFrameVersion = 1,
                PlayerFrameVersion = 1,
                PlayerFrameCompressionVersion = RoaPlayerFrameCompression.CapabilityVersion,
                PlayerSnapshotVersion = 1,

                // Для существующего персонажа остаются null и не сериализуются.
                Name = _newCharacterName,
                Appearance = _newAppearance,
                Special = _newSpecial,
                TaggedSkills = _newTaggedSkills,
                Traits = _newTraits
            };

            Phase = ConnectionPhase.Joining;
            _joinPending = true;
            _joinDeadline = Time.realtimeSinceStartup + JoinTimeoutSeconds;

            joinConnection.EmitAsync("join", request, args => _mainThread.Enqueue(() =>
            {
                if (_connection != joinConnection || _shuttingDown) return;
                // Просроченный callback игнорируется — соединение уже ушло
                // в reconnect и ждёт нового ack.
                if (!_joinPending) return;
                _joinPending = false;

                var ack = First<JoinAck>(args);
                if (ack == null || !ack.Ok)
                {
                    if (ScheduleRejoinIfTemporary(ack?.Code)) return;
                    _reconnectScheduled = false;
                    Phase = ConnectionPhase.Rejected;
                    LastError = ack?.Error ?? "Сервер отклонил вход в игру.";
                    OnRejected?.Invoke(LastError);
                    return;
                }
                _rejoinAttempt = 0;
                _rejoinScheduled = false;

                Session = ack;
                _stateSeq = Math.Max(ack.Self?.Value<long?>("movementSequenceBase") ?? 0,
                    ack.Self?.Value<long?>("movementSequenceAccepted") ?? 0);
                ResetMovementIdentities();
                Phase = ConnectionPhase.Joined;
                LastError = string.Empty;
                _lastEnemyFrameSeq = 0;
                _reconnectAttempt = 0;
                _reconnectScheduled = false;
                _connectFailureLogged = false;
                _nextNetworkPingAt = Time.realtimeSinceStartup + 0.25f;

                // Эти поля нужны только для первого создания. Повторный join после
                // обрыва обязан входить в уже существующего персонажа.
                _newCharacterName = null;
                _newAppearance = null;
                _newSpecial = null;
                _newTaggedSkills = null;
                _newTraits = null;
                OnJoined?.Invoke(ack);
            }));
        }

        /// <summary>
        /// Отказ временный: прошлый сокет игрока ещё числится живым, пока socket.io не
        /// словит ping-таймаут. Сервер сам помечает такие отказы и ждёт повтора.
        /// </summary>
        public static bool IsTemporaryJoinRejection(string code)
        {
            return code == "session-busy" || code == "character-busy";
        }

        public static float RejoinDelaySeconds(int attempt)
        {
            return Mathf.Min(16f, Mathf.Pow(2f, Mathf.Clamp(attempt, 1, 4)));
        }

        /// <summary>
        /// Повторяет вход по тому же живому сокету. Переподключать транспорт не нужно:
        /// отклонён join, а не соединение. Без этого смена сети на телефоне уводила
        /// игрока на экран «аккаунт уже в игре» без единой попытки повтора.
        /// </summary>
        private bool ScheduleRejoinIfTemporary(string code)
        {
            if (_shuttingDown || !IsTemporaryJoinRejection(code)) return false;
            if (_rejoinAttempt >= MaxTemporaryRejoinAttempts) return false;

            _rejoinAttempt++;
            float delay = RejoinDelaySeconds(_rejoinAttempt);
            _rejoinAt = Time.realtimeSinceStartup + delay;
            _rejoinScheduled = true;
            Phase = ConnectionPhase.Connected;
            LastError = "Прошлая сессия ещё закрывается. Повтор входа через "
                + delay.ToString("0") + " с.";
            return true;
        }

        private void ScheduleReconnect()
        {
            if (_shuttingDown || _reconnectScheduled || _auth == null) return;
            _reconnectAttempt++;
            float delay = Mathf.Min(15f, Mathf.Pow(2f, Mathf.Min(4, _reconnectAttempt - 1)));
            _reconnectAt = Time.realtimeSinceStartup + delay;
            _reconnectScheduled = true;
            LastError = "Повторное подключение через " + delay.ToString("0") + " с.";
        }

        public static bool ShouldReportConnectFailure(bool alreadyReported)
        {
            return !alreadyReported;
        }

        private void ReportConnectFailureOnce(string message)
        {
            if (!ShouldReportConnectFailure(_connectFailureLogged)) return;
            _connectFailureLogged = true;
            Debug.LogWarning("[ROA] " + message);
        }

        private void ResetNetworkPing()
        {
            PingMs = -1f;
            _networkPingPending = false;
            _networkPingRequestId++;
            _nextNetworkPingAt = 0f;
        }

        private void UpdateNetworkPing()
        {
            float now = Time.realtimeSinceStartup;
            if (_networkPingPending)
            {
                if (now <= _networkPingDeadline) return;
                _networkPingPending = false;
                PingMs = -1f;
                _nextNetworkPingAt = now + NetworkPingIntervalSeconds;
                return;
            }
            if (now < _nextNetworkPingAt) return;

            _networkPingPending = true;
            _networkPingStartedAt = now;
            _networkPingDeadline = now + NetworkPingTimeoutSeconds;
            int requestId = ++_networkPingRequestId;
            EmitWithAck("networkPing", new Dictionary<string, object>
            {
                ["clientTime"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            }, NetworkPingTimeoutSeconds, ack =>
            {
                if (!_networkPingPending || requestId != _networkPingRequestId) return;
                _networkPingPending = false;
                JToken pingOk = ack?["ok"];
                if (pingOk == null || pingOk.Type != JTokenType.Boolean || !pingOk.Value<bool>())
                {
                    PingMs = -1f;
                    _nextNetworkPingAt = Time.realtimeSinceStartup + NetworkPingIntervalSeconds;
                    return;
                }
                float sample = Mathf.Max(0f, (Time.realtimeSinceStartup - _networkPingStartedAt) * 1000f);
                PingMs = PingMs < 0f ? sample : Mathf.Lerp(PingMs, sample, 0.28f);
                _nextNetworkPingAt = Time.realtimeSinceStartup + NetworkPingIntervalSeconds;
            });
        }

        /// <summary>
        /// Отправить произвольное событие без подтверждения.
        /// Для визуальных реле вроде shoot и melee.
        /// </summary>
        public void Emit(string eventName, object payload)
        {
            if (Phase != ConnectionPhase.Joined || _connection == null) return;
            _connection.EmitAsync(eventName, payload);
        }

        /// <summary>
        /// Отправить событие и получить авторитетный ответ. Колбэк уже разложен
        /// в главный поток, поэтому из него можно трогать сцену.
        /// </summary>
        public void EmitWithAck(string eventName, object payload, Action<JObject> onAck)
        {
            EmitWithAck(eventName, payload, GameplayAckTimeoutSeconds, onAck);
        }

        /// <summary>
        /// Timeout-aware acknowledgement overload. Every request completes once:
        /// with the authoritative reply, a timeout, or a disconnect failure.
        /// Late replies are ignored after a local failure has already completed it.
        /// </summary>
        public void EmitWithAck(string eventName, object payload, float timeoutSeconds, Action<JObject> onAck)
        {
            if (Phase != ConnectionPhase.Joined || _connection == null)
            {
                onAck?.Invoke(AckFailure(eventName, false, true));
                return;
            }

            long requestId = ++_nextAckRequestId;
            var pending = new PendingAckRequest
            {
                Id = requestId,
                EventName = eventName ?? string.Empty,
                Deadline = Time.realtimeSinceStartup + Mathf.Max(0.1f, timeoutSeconds),
                Callback = onAck
            };
            _pendingAcks[requestId] = pending;

            _connection.EmitAsync(eventName, payload, args =>
            {
                // Receipt is independent of the main-thread scene/UI work ahead of this ACK.
                if (!pending.TryReceiveResponse()) return;
                _mainThread.Enqueue(() =>
                {
                    PendingAckRequest request;
                    if (!_pendingAcks.TryGetValue(requestId, out request)) return;
                    _pendingAcks.Remove(requestId);
                    var result = First<JObject>(args);
                    request.Callback?.Invoke(result ?? AckFailure(request.EventName, false, false));
                });
            });
        }

        public static bool AckRequestExpired(float now, float deadline)
        {
            return now >= deadline;
        }

        public static JObject AckFailure(string eventName, bool timeout, bool disconnected)
        {
            string error = disconnected
                ? "Нет соединения с сервером. Действие можно повторить после восстановления связи."
                : timeout
                    ? "Сервер не подтвердил действие вовремя. Повторите попытку."
                    : "Сервер вернул пустой ответ. Повторите попытку.";
            return new JObject
            {
                ["ok"] = false,
                ["error"] = error,
                ["eventName"] = eventName ?? string.Empty,
                ["timeout"] = timeout,
                ["disconnected"] = disconnected,
                ["empty"] = !timeout && !disconnected
            };
        }

        private void ExpirePendingAcks()
        {
            if (_pendingAcks.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            var expired = new List<PendingAckRequest>();
            foreach (PendingAckRequest request in _pendingAcks.Values)
                if (AckRequestExpired(now, request.Deadline)) expired.Add(request);
            foreach (PendingAckRequest request in expired)
            {
                if (!request.TryTimeout(now) || !_pendingAcks.Remove(request.Id)) continue;
                request.Callback?.Invoke(AckFailure(request.EventName, true, false));
            }
        }

        private void FailPendingAcks(bool timeout, bool disconnected)
        {
            if (_pendingAcks.Count == 0) return;
            var failed = new List<PendingAckRequest>(_pendingAcks.Values);
            _pendingAcks.Clear();
            foreach (PendingAckRequest request in failed)
                request.Callback?.Invoke(AckFailure(request.EventName, timeout, disconnected));
        }

        /// <summary>
        /// Addressed recovery for a missing room baseline. The client sends only a
        /// short reason; map, resources and other authority always flow server → client.
        /// Mirrors requestWorldStateFromServer() in the browser client.
        /// </summary>
        public void RequestWorldState(string reason, Action<JObject> onDone)
        {
            if (Phase != ConnectionPhase.Joined || _connection == null)
            {
                onDone?.Invoke(null);
                return;
            }

            string requestedRoomId = Session?.RoomId ?? string.Empty;
            EmitWithAck("requestWorldState", new Dictionary<string, object>
            {
                ["reason"] = (reason ?? "resync").Substring(0, Mathf.Min(32, (reason ?? "resync").Length))
            }, ack =>
            {
                JObject state = ack?["state"] as JObject;
                if (ack?["ok"]?.ToObject<bool>() != true || state == null
                    || (!string.IsNullOrEmpty(requestedRoomId)
                        && !string.Equals(requestedRoomId, Session?.RoomId ?? string.Empty, StringComparison.Ordinal))
                    || !IsForCurrentRoom(state["roomId"]?.ToString()))
                {
                    onDone?.Invoke(null);
                    return;
                }

                if (Session != null) Session.WorldState = state;
                OnWorldState?.Invoke(state);
                onDone?.Invoke(state);
            });
        }

        /// <summary>
        /// Применить канонический <c>self</c> из ack игрового действия. Все окна
        /// получают один и тот же снимок через OnAuthoritativeSelf, а Session
        /// остаётся пригодной для следующего запроса и перехода между комнатами.
        /// </summary>
        public void ApplyAuthoritativeSelf(JObject self)
        {
            if (self == null) return;
            if (Session != null) Session.Self = self;
            OnAuthoritativeSelf?.Invoke(self);
        }

        private void MergeLocalVitals(JObject payload)
        {
            if (payload == null || Session?.Self == null) return;
            JObject merged = (JObject)Session.Self.DeepClone();
            bool changed = false;
            foreach (string field in new[] { "hp", "maxHp" })
            {
                JToken value = payload[field];
                if (value == null) continue;
                merged[field] = value.DeepClone();
                changed = true;
            }

            if (payload["injuries"] is JObject injuries)
            {
                merged["injuries"] = injuries.DeepClone();
                changed = true;
            }

            if (!changed) return;
            ApplyAuthoritativeSelf(merged);
        }

        /// <summary>
        /// Разобрать общий ack игрового действия: self и combat публикуются
        /// независимо, потому что authoritative self намеренно не содержит магазин.
        /// </summary>
        public void ApplyGameplayAck(JObject ack)
        {
            if (ack == null) return;
            ApplyAuthoritativeSelf(ack["self"] as JObject);

            JArray combats = ack["combats"] as JArray;
            if (Session != null && combats != null) Session.Combats = (JArray)combats.DeepClone();

            JObject combat = ack["combat"] as JObject;
            if (combat == null) return;
            if (Session != null) Session.Combat = combat;
            OnCombatState?.Invoke(combat);
        }

        /// <summary>
        /// changeLocation возвращает тот же базовый снимок, что join, но без
        /// идентификаторов сессии. Объединяем его с текущей Session и публикуем
        /// OnJoined как новый комнатный baseline для HUD, врагов и игроков.
        /// </summary>
        public JoinAck ApplyLocationTransitionAck(JObject payload)
        {
            if (payload == null) return null;

            JoinAck update;
            try
            {
                update = payload.ToObject<JoinAck>(_serializer);
            }
            catch (JsonException error)
            {
                Debug.LogError("[ROA] Не удалось разобрать changeLocation ack: " + error.Message);
                return null;
            }

            if (update == null || !update.Ok) return null;
            _stateSeq = Math.Max(_stateSeq, update.Self?.Value<long?>("movementSequenceBase") ?? 0);
            if (Session == null) Session = update;
            else
            {
                if (!string.IsNullOrEmpty(update.Id)) Session.Id = update.Id;
                Session.RoomId = update.RoomId ?? string.Empty;
                Session.LocationId = update.LocationId ?? Session.LocationId;
                Session.LastVisitedSettlementId = update.LastVisitedSettlementId ?? Session.LastVisitedSettlementId;
                Session.X = update.X;
                Session.Z = update.Z;
                Session.Self = update.Self;
                Session.Combat = update.Combat ?? update.Self?["combat"] as JObject;
                if (update.Combats != null) Session.Combats = update.Combats;
                Session.Players = update.Players ?? new List<PublicPlayer>();
                Session.WorldState = update.WorldState;
                Session.ServerAuthoritativeEnemies = update.ServerAuthoritativeEnemies;
            }

            _lastEnemyFrameSeq = 0;
            ResetMovementIdentities();
            OnJoined?.Invoke(Session);
            return Session;
        }

        /// <summary>
        /// Возрождение и адресный перенос мировой симуляцией меняют комнату без join.
        /// Пакет не дублирует self/combat, поэтому сохраняем прежние до следующей
        /// authoritativePlayerState, но немедленно пересобираем локальный baseline через OnJoined.
        /// </summary>
        public JoinAck ApplyServerRoomTransfer(JObject payload)
        {
            if (payload == null) return null;
            _stateSeq = Math.Max(_stateSeq, payload.Value<long?>("movementSequenceBase") ?? 0);
            if (Session == null) Session = new JoinAck { Ok = true };

            Session.Ok = true;
            Session.RoomId = payload["roomId"]?.ToString() ?? Session.RoomId;
            Session.LocationId = payload["locationId"]?.ToString() ?? Session.LocationId;
            Session.LastVisitedSettlementId = payload["lastVisitedSettlementId"]?.ToString()
                ?? Session.LastVisitedSettlementId;
            Session.X = payload["x"]?.ToObject<float>() ?? Session.X;
            Session.Z = payload["z"]?.ToObject<float>() ?? Session.Z;
            Session.WorldState = payload["worldState"] as JObject;
            Session.Players = payload["players"]?.ToObject<List<PublicPlayer>>() ?? new List<PublicPlayer>();
            Session.ServerAuthoritativeEnemies = payload["serverAuthoritativeEnemies"]?.ToObject<bool>() ?? true;
            _lastEnemyFrameSeq = 0;
            ResetMovementIdentities();
            OnJoined?.Invoke(Session);
            return Session;
        }

        /// <summary>
        /// Предложить серверу собственное состояние. Вызывать каждый кадр — метод сам
        /// соблюдает частоту 20 Гц и не шлёт пакет, если ничего не изменилось.
        /// </summary>
        public void SendState(Vector3 unityPosition, float unityYawDeg, Vector3 unityVelocity,
                              bool moving, bool crouching, bool turning)
        {
            SendStateInternal(unityPosition, unityYawDeg, unityVelocity, moving, crouching, turning, false);
        }

        /// <summary>
        /// Reliable final position proposal before an action whose validation
        /// depends on the player's exact location (for example, leaving a map).
        /// </summary>
        public void SendStateImmediately(Vector3 unityPosition, float unityYawDeg,
                                         Vector3 unityVelocity, bool moving,
                                         bool crouching, bool turning, Action<JObject> onAck = null)
        {
            SendStateInternal(unityPosition, unityYawDeg, unityVelocity, moving, crouching, turning, true, onAck);
        }

        private void SendStateInternal(Vector3 unityPosition, float unityYawDeg,
                                       Vector3 unityVelocity, bool moving,
                                       bool crouching, bool turning, bool force, Action<JObject> onAck = null)
        {
            // Транспорт мог быть уничтожен раньше контроллера игрока — при выходе
            // из Play Mode порядок OnDestroy не определён. Проверять только Phase
            // недостаточно: она остаётся Joined до следующего кадра.
            if (Phase != ConnectionPhase.Joined || _connection == null)
            {
                onAck?.Invoke(AckFailure("state", false, true));
                return;
            }

            // A room acknowledgement changes the server position before the
            // destination is loaded and SpawnPlayer places the local body.
            // InputEnabled=false still sends idle state: those old coordinates
            // must not pull the player away from the authoritative arrival.
            // Use the actual lifecycle, including seamless loads without a veil.
            var game = RealmOfAshes.Game.RoaGameBootstrap.Active;
            if (game != null && game.Socket == this && !game.InGame)
            {
                onAck?.Invoke(new JObject { ["ok"] = false, ["eventName"] = "state",
                    ["loading"] = true, ["error"] = "Дождитесь завершения перехода в локацию." });
                return;
            }

            // Начало и остановка движения — надёжные переходы, их сервер должен
            // получить сразу, иначе персонаж «залипает» в беге у других игроков.
            bool isTransition = moving != _lastSentMoving || crouching != _lastSentCrouching;
            if (!force && !isTransition && _stateCooldown > 0f) return;
            // The transport serializes websocket writes. Never queue a new 20 Hz
            // movement frame behind an unfinished one: a slow connection would
            // otherwise accumulate old positions ahead of a location transition.
            if (!force && _stateSendConnection == _connection
                && _stateSendTask != null && !_stateSendTask.IsCompleted) return;
            // WebGL's SendAsync completes when bytes enter the browser's own
            // websocket buffer. Drop intermediate movement samples if that
            // buffer grows; the next free slot sends the current position.
            if (!force && _connection.BufferedBytes >= 8192) return;

            _stateCooldown = StateSendIntervalSeconds;
            _lastSentMoving = moving;
            _lastSentCrouching = crouching;

            World.RoaCoords.ToServer(unityPosition, out float serverX, out float serverZ);
            World.RoaCoords.ToServer(unityVelocity, out float serverVx, out float serverVz);

            var payload = new StateUpdate
            {
                Seq = ++_stateSeq,
                X = serverX,
                Z = serverZ,
                Angle = World.RoaCoords.YawDegToAngle(unityYawDeg),
                Vx = moving ? serverVx : 0f,
                Vz = moving ? serverVz : 0f,
                Moving = moving,
                Crouching = crouching,
                Turning = turning
            };

            _stateSendConnection = _connection;
            if (onAck != null)
                EmitWithAck("state", payload, onAck);
            else
                _stateSendTask = _connection.EmitAsync("state", payload);
        }

        /// <summary>
        /// Профильное предложение без координат. Сервер сам сверяет бюджет,
        /// требования и невозвратность очков, затем шлёт authoritativePlayerState.
        /// </summary>
        public void SendProgressionProfile(JObject skillRanks, JObject talentRanks, Action<JObject> onAck = null)
        {
            if (Phase != ConnectionPhase.Joined || _connection == null) return;

            var payload = new JObject
            {
                ["profileOnly"] = true,
                ["reason"] = "profile"
            };
            if (skillRanks != null) payload["skillRanks"] = skillRanks.DeepClone();
            if (talentRanks != null) payload["talentRanks"] = talentRanks.DeepClone();
            EmitWithAck("state", payload, ack =>
            {
                ApplyGameplayAck(ack);
                onAck?.Invoke(ack);
            });
        }

        private void ApplyPlayerFrame(PlayerFrameEvent frame)
        {
            if (frame?.Players == null || !IsForCurrentRoom(frame.RoomId)) return;
            var rows = new List<JArray>();
            foreach (JToken token in frame.Players) if (token is JArray row) rows.Add(row);
            ApplyPlayerFrameRows(frame.RoomId, rows);
        }

        private readonly Dictionary<long, string> _movementIdentities = new Dictionary<long, string>();
        private readonly Dictionary<string, long> _movementKeys = new Dictionary<string, long>();
        private void RememberMovementIdentity(PublicPlayer player)
        {
            if (player == null || string.IsNullOrEmpty(player.Id) || player.MovementWireId <= 0) return;
            ForgetMovementIdentity(player.Id);
            _movementIdentities[player.MovementWireId] = player.Id;
            _movementKeys[player.Id] = player.MovementWireId;
        }
        private void ForgetMovementIdentity(string id)
        {
            if (string.IsNullOrEmpty(id) || !_movementKeys.TryGetValue(id, out long key)) return;
            _movementKeys.Remove(id); _movementIdentities.Remove(key);
        }
        private void ResetMovementIdentities()
        {
            _movementIdentities.Clear(); _movementKeys.Clear();
            if (Session?.Players != null) foreach (var player in Session.Players) RememberMovementIdentity(player);
        }

        private void ApplyBinaryPlayerFrameRows(string roomId, IReadOnlyList<RoaPlayerFrameBinary.Row> rows)
        {
            if (Session == null || !IsForCurrentRoom(roomId)) return;
            using (PlayerFrameMarker.Auto())
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                if (!_movementIdentities.TryGetValue(row.Key, out string id) || id == Session.Id) continue;
                OnRemotePlayerMoved?.Invoke(new PlayerMovement { Id = id, Seq = row.Seq,
                    X = (float)row.X, Z = (float)row.Z, Vx = (float)row.Vx, Vz = (float)row.Vz, Angle = (float)row.Angle,
                    Moving = (row.Flags & 1) != 0, Crouching = (row.Flags & 2) != 0, Turning = (row.Flags & 4) != 0 });
            }
        }

        private void ApplyPlayerFrameRows(string roomId, List<JArray> rows)
        {
            if (Session == null || !IsForCurrentRoom(roomId)) return;
            using (PlayerFrameMarker.Auto())
            {
            foreach (JArray row in rows)
            {
                if (row.Count != 8) continue;
                string id;
                if (row[0].Type == JTokenType.Integer)
                {
                    if (!_movementIdentities.TryGetValue(row[0].Value<long>(), out id)) continue;
                }
                else id = row[0].Value<string>();
                if (string.IsNullOrEmpty(id) || id == Session?.Id) continue;
                int flags = row[7].Value<int>();
                OnRemotePlayerMoved?.Invoke(new PlayerMovement
                {
                    Id = id, Seq = row[1].Value<long>(), X = row[2].Value<float>(), Z = row[3].Value<float>(),
                    Vx = row[4].Value<float>(), Vz = row[5].Value<float>(), Angle = row[6].Value<float>(),
                    Moving = (flags & 1) != 0, Crouching = (flags & 2) != 0, Turning = (flags & 4) != 0
                });
            }
            }
        }

        private void ApplyTypedRoomSnapshotFrame(RoaRoomSnapshotFrame.Frame frame)
        {
            if(frame?.Players==null||!IsForCurrentRoom(frame.RoomId))return;
            foreach(var player in frame.Players)RememberMovementIdentity(player);
            OnRoomSnapshot?.Invoke(frame.Players);
        }
        private void ApplyTypedPlayerVitalsFrame(RoaPlayerVitalsFrame.Frame frame)
        {
            if(Session==null||frame?.Players==null||!IsForCurrentRoom(frame.RoomId))return;
            using(PlayerVitalsMarker.Auto())foreach(var player in frame.Players)OnPlayerVitals?.Invoke(player);
        }

        private void ApplyPlayerVitalsFrame(JObject payload)
        {
            if (Session == null || !IsForCurrentRoom(payload["roomId"]?.Value<string>())
                || !(payload["players"] is JArray rows)) return;
            using (PlayerVitalsMarker.Auto())
            {
            foreach (JToken token in rows)
            {
                if (!(token is JArray row) || row.Count != 8) continue;
                string id = row[0].Value<string>();
                if (string.IsNullOrEmpty(id)) continue;
                int flags = row[5].Value<int>();
                OnPlayerVitals?.Invoke(new PlayerVitals { Id=id,Hp=row[1].Value<int>(),MaxHp=row[2].Value<int>(),
                    Ap=row[3].Value<float>(),MaxAp=row[4].Value<int>(),Dead=(flags&1)!=0,Downed=(flags&2)!=0,
                    Invisible=(flags&4)!=0,DownedUntil=row[6].Value<long>(),Gathering=row[7].Value<string>()??string.Empty });
            }
            }
        }

        public int LastFrameNetworkActions { get; private set; }
        public int DeferredNetworkFrames { get; private set; }
        public int PendingMainThreadActions => _mainThread.Count;
        private static readonly Action<Action> ExecuteQueuedAction = action =>
        {
            try { action(); }
            catch (Exception error) { Debug.LogException(error); }
        };

        private void Update()
        {
            using (RealmOfAshes.Game.RoaFrameWorkTrace.Measure(RealmOfAshes.Game.RoaFrameWorkTrace.Stage.Network)) UpdateFrame();
        }

        private void UpdateFrame()
        {
            using (InboxMarker.Auto())
            {
            LastFrameNetworkActions = RoaFrameActionQueue.Drain(_mainThread, ExecuteQueuedAction);
            if (!_mainThread.IsEmpty) DeferredNetworkFrames++;
            }

            if (_stateCooldown > 0f) _stateCooldown -= Time.deltaTime;

            ExpirePendingAcks();

            if (Phase == ConnectionPhase.Joined) UpdateNetworkPing();

            if (_reconnectScheduled && Phase == ConnectionPhase.Disconnected
                && Time.realtimeSinceStartup >= _reconnectAt)
                BeginTransportConnection();

            if (_rejoinScheduled && Time.realtimeSinceStartup >= _rejoinAt)
            {
                _rejoinScheduled = false;
                if (_connection != null && Phase == ConnectionPhase.Connected) SendJoin();
            }

            if (_joinPending && Time.realtimeSinceStartup > _joinDeadline)
            {
                _joinPending = false;
                Phase = ConnectionPhase.Disconnected;
                LastError = "Сервер не ответил на join за " + JoinTimeoutSeconds + " с.";
                Debug.LogWarning("[ROA] " + LastError);
                RoaSocketIoConnection stale = _connection;
                _connection = null;
                stale?.Dispose();
                ScheduleReconnect();
            }
        }

        private void OnDestroy()
        {
            _shuttingDown = true;
            _reconnectScheduled = false;
            ResetNetworkPing();
            _pendingAcks.Clear();
            // Фазу надо снять до Dispose: иначе компоненты, которые уничтожаются
            // позже, увидят Joined и попытаются писать в закрытый транспорт.
            Phase = ConnectionPhase.Disconnected;
            Session = null;

            _connection?.Dispose();
            _connection = null;
        }
    }
}
