using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Net.SocketIo
{
    /// <summary>
    /// Клиент Socket.IO поверх IRoaWebSocketTransport (ClientWebSocket на
    /// Standalone, .jslib-мост к браузерному WebSocket на WebGL).
    ///
    /// Реализует Engine.IO v4 + Socket.IO v5 — именно этот протокол отдаёт
    /// socket.io@4.7.5, зафиксированный в package.json сервера.
    ///
    /// Класс намеренно не зависит от UnityEngine: на Standalone он работает в
    /// фоновых потоках, на WebGL — на главном; весь Unity-специфичный маршалинг
    /// живёт выше, в RoaSocketClient.
    ///
    /// Поддерживается только пространство имён по умолчанию ("/") и только
    /// текстовые пакеты — сервер бинарных вложений не шлёт.
    /// </summary>
    public sealed class RoaSocketIoConnection : IDisposable
    {
        // Engine.IO packet types — первый символ кадра.
        private const char EioOpen = '0';
        private const char EioClose = '1';
        private const char EioPing = '2';
        private const char EioPong = '3';
        private const char EioMessage = '4';

        // Socket.IO packet types — второй символ кадра (внутри EioMessage).
        private const char SioConnect = '0';
        private const char SioDisconnect = '1';
        private const char SioEvent = '2';
        private const char SioAck = '3';
        private const char SioConnectError = '4';
        private const char SioBinaryEvent = '5';
        private const char SioBinaryAck = '6';

        private readonly Uri _handshakeUri;
        private readonly object _auth;
        private readonly JsonSerializerSettings _jsonSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore
        };

        private IRoaWebSocketTransport _transport;
        private CancellationTokenSource _cancellation;

        // Отправка из нескольких потоков должна быть сериализована:
        // ClientWebSocket.SendAsync не допускает параллельных вызовов.
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);

        private readonly ConcurrentDictionary<string, Action<JArray>> _handlers =
            new ConcurrentDictionary<string, Action<JArray>>();

        private readonly ConcurrentDictionary<int, Action<JArray>> _pendingAcks =
            new ConcurrentDictionary<int, Action<JArray>>();

        private int _nextAckId;

        public string Sid { get; private set; } = string.Empty;
        public bool IsConnected { get; private set; }
        public int BufferedBytes { get { return _transport != null ? _transport.BufferedBytes : 0; } }

        /// <summary>Socket.IO CONNECT подтверждён — можно слать события.</summary>
        public event Action OnConnected;

        /// <summary>Соединение закрылось. Аргумент — человекочитаемая причина.</summary>
        public event Action<string> OnDisconnected;

        /// <summary>Сервер отклонил подключение пакетом CONNECT_ERROR.</summary>
        public event Action<string> OnConnectError;

        /// <summary>Сбой протокола или транспорта. Соединение при этом закрывается.</summary>
        public event Action<Exception> OnError;
        public event Action<RoaPlayerFrameBinary.Frame> OnBinaryMovement;
        // Synchronous internal sink: pooled rows are valid only during this callback.
        internal event Action<RoaPlayerFrameBinary.Frame> OnBorrowedMovement;
        internal event Action<RoaPlayerVitalsFrame.Frame> OnTypedVitals;
        internal event Action<RoaRoomSnapshotFrame.Frame> OnTypedSnapshot;
        private static readonly JsonLoadSettings PacketJson=new JsonLoadSettings{LineInfoHandling=LineInfoHandling.Ignore};

        /// <param name="baseUrl">Origin сервера, например http://127.0.0.1:3000</param>
        /// <param name="auth">Объект, уходящий в CONNECT — сервер читает его как socket.handshake.auth</param>
        public RoaSocketIoConnection(string baseUrl, object auth)
        {
            if (string.IsNullOrEmpty(baseUrl)) throw new ArgumentNullException(nameof(baseUrl));

            var origin = new Uri(baseUrl);
            string scheme = origin.Scheme == "https" ? "wss" : "ws";

            // Транспорт сразу websocket: long-polling для игрового hot-path не нужен,
            // поэтому фазы upgrade нет и апгрейд-пакеты не ожидаются.
            _handshakeUri = new Uri($"{scheme}://{origin.Authority}/socket.io/?EIO=4&transport=websocket");
            _auth = auth;
        }

        public void On(string eventName, Action<JArray> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            _handlers[eventName] = handler;
        }

        public async Task ConnectAsync(CancellationToken externalToken = default)
        {
            if (_transport != null) throw new InvalidOperationException("Соединение уже открыто.");

            _cancellation = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            _transport = RoaWebSocketTransportFactory.Create();
            _transport.OnMessage += HandleFrame;
            if (_transport is IRoaBinaryWebSocketTransport binary) binary.OnBinaryMessage += HandleBinaryFrame;
            _transport.OnClosed += Shutdown;
            _transport.OnError += error => OnError?.Invoke(error);

            await _transport.ConnectAsync(_handshakeUri, _cancellation.Token).ConfigureAwait(false);
        }

        /// <summary>Отправить событие без подтверждения.</summary>
        public Task EmitAsync(string eventName, object payload)
        {
            return EmitInternalAsync(eventName, payload, null);
        }

        /// <summary>
        /// Отправить событие с ack-колбэком. Колбэк вызывается в фоновом потоке —
        /// вызывающая сторона отвечает за маршалинг.
        /// Таймаут здесь не встроен намеренно: разные запросы протокола ждут по-разному
        /// (join — 5000 мс), и решение принимает игровой слой.
        /// </summary>
        public Task EmitAsync(string eventName, object payload, Action<JArray> ack)
        {
            return EmitInternalAsync(eventName, payload, ack);
        }

        private Task EmitInternalAsync(string eventName, object payload, Action<JArray> ack)
        {
            if (!IsConnected) throw new InvalidOperationException("Соединение не установлено.");

            var frame = new StringBuilder();
            frame.Append(EioMessage).Append(SioEvent);

            if (ack != null)
            {
                int ackId = Interlocked.Increment(ref _nextAckId);
                _pendingAcks[ackId] = ack;
                frame.Append(ackId);
            }

            // Payload Socket.IO — всегда массив: [имя события, аргумент...].
            var args = new JArray { eventName };
            if (payload != null) args.Add(JToken.FromObject(payload, JsonSerializer.Create(_jsonSettings)));

            frame.Append(args.ToString(Formatting.None));

            return SendRawAsync(frame.ToString());
        }

        private async Task SendRawAsync(string frame)
        {
            await _sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_transport == null || !_transport.IsOpen) return;
                await _transport.SendAsync(frame, _cancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private void HandleFrame(string frame)
        {
            if (string.IsNullOrEmpty(frame)) return;

            switch (frame[0])
            {
                case EioOpen:
                    HandleEngineOpen(frame.Substring(1));
                    break;

                case EioPing:
                    // EIO v4: пинги инициирует сервер, клиент обязан ответить сразу,
                    // иначе сервер разорвёт соединение по pingTimeout.
                    _ = SendRawAsync(EioPong.ToString());
                    break;

                case EioPong:
                    break;

                case EioClose:
                    Shutdown("сервер прислал close");
                    break;

                case EioMessage:
                    HandleSocketIoPacketAt(frame,1);
                    break;
            }
        }

        private void HandleEngineOpen(string json)
        {
            try
            {
                JObject open = JObject.Parse(json);
                Sid = open["sid"]?.ToString() ?? string.Empty;
            }
            catch (JsonException error)
            {
                OnError?.Invoke(error);
                return;
            }

            // Сразу за Engine.IO open клиент должен прислать Socket.IO CONNECT.
            // Полезная нагрузка становится socket.handshake.auth на сервере.
            string payload = _auth != null
                ? JsonConvert.SerializeObject(_auth, _jsonSettings)
                : string.Empty;

            _ = SendRawAsync($"{EioMessage}{SioConnect}{payload}");
        }

        private void HandleBinaryFrame(byte[] bytes)
        {
            bool borrowed=OnBorrowedMovement!=null&&OnBinaryMovement==null;
            RoaPlayerFrameBinary.Frame frame;
            bool valid=borrowed?RoaPlayerFrameBinary.TryReadBorrowed(bytes,out frame):RoaPlayerFrameBinary.TryRead(bytes,out frame);
            if(!valid){OnError?.Invoke(new FormatException("Invalid binary movement frame"));return;}
            try
            {
                OnBorrowedMovement?.Invoke(frame);
                if(OnBinaryMovement!=null)OnBinaryMovement(frame);
                else if(OnBorrowedMovement==null&&_handlers.TryGetValue("playerFrame",out Action<JArray> handler))handler(new JArray(RoaPlayerFrameBinary.ToPayload(frame)));
            }
            finally{if(borrowed)RoaPlayerFrameBinary.Release(frame);}
        }

        private void HandleSocketIoPacket(string packet)=>HandleSocketIoPacketAt(packet,0);
        private void HandleSocketIoPacketAt(string packet,int start)
        {
            if (string.IsNullOrEmpty(packet)||start>=packet.Length) return;

            char type = packet[start];

            switch (type)
            {
                case SioConnect:
                    IsConnected = true;
                    OnConnected?.Invoke();
                    break;

                case SioConnectError:
                    OnConnectError?.Invoke(ExtractErrorMessage(packet.Substring(start+1)));
                    break;

                case SioDisconnect:
                    Shutdown("сервер отключил сокет");
                    break;

                case SioEvent:
                    DispatchEventAt(packet,start+1);
                    break;

                case SioAck:
                    DispatchAck(packet.Substring(start+1));
                    break;

                case SioBinaryEvent:
                case SioBinaryAck:
                    // Протокол проекта бинарных вложений не использует. Молча
                    // проглотить такой пакет — значит потерять данные незаметно.
                    OnError?.Invoke(new NotSupportedException(
                        "Получен бинарный Socket.IO пакет, который клиент не разбирает."));
                    break;
            }
        }

        private static string ExtractErrorMessage(string body)
        {
            try
            {
                JToken parsed = JToken.Parse(body);
                return parsed["message"]?.ToString() ?? body;
            }
            catch (JsonException)
            {
                return body;
            }
        }

        private void DispatchEvent(string body)=>DispatchEventAt(body,0);
        private void DispatchEventAt(string body,int start)
        {
            // Формат: [ackId]["имя",аргумент...]. Числовой префикс до '[' — id подтверждения,
            // которое сервер ждёт от нас. Сервер в этом протоколе ack не запрашивает,
            // поэтому префикс только пропускается.
            int arrayStart = body.IndexOf('[',start);
            if (arrayStart < 0) return;

            if(OnTypedVitals!=null&&RoaPlayerVitalsFrame.Matches(body,arrayStart))
            {
                try{OnTypedVitals(RoaPlayerVitalsFrame.Read(body,arrayStart));}
                catch(JsonException error){OnError?.Invoke(error);}
                return;
            }
            if(OnTypedSnapshot!=null&&RoaRoomSnapshotFrame.Matches(body,arrayStart))
            {
                try{OnTypedSnapshot(RoaRoomSnapshotFrame.Read(body,arrayStart));}
                catch(JsonException error){OnError?.Invoke(error);}
                return;
            }
            JArray args;
            try
            {
                using(var reader=RoaJsonPacketReader.Open(body,arrayStart))
                {
                    args=JArray.Load(reader,PacketJson);
                    while(reader.Read()){}
                }
            }
            catch (JsonException error)
            {
                OnError?.Invoke(error);
                return;
            }

            if (args.Count == 0) return;

            string eventName = args[0]?.ToString() ?? string.Empty;
            if (!_handlers.TryGetValue(eventName, out Action<JArray> handler)) return;

            // This parsed tree belongs to this event alone. Adding its children
            // to another JArray clones every nested token because they already
            // have a parent. Consume the name and transfer the argument array.
            args.RemoveAt(0);
            handler(args);
        }

        private void DispatchAck(string body)
        {
            int arrayStart = body.IndexOf('[');
            if (arrayStart <= 0) return;

            if (!int.TryParse(body.Substring(0, arrayStart), out int ackId)) return;
            if (!_pendingAcks.TryRemove(ackId, out Action<JArray> callback)) return;

            try
            {
                callback(JArray.Parse(body.Substring(arrayStart)));
            }
            catch (JsonException error)
            {
                OnError?.Invoke(error);
            }
        }

        private void Shutdown(string reason)
        {
            if (!IsConnected && _transport == null) return;

            IsConnected = false;

            // Ожидающие ack никогда не придут — освобождаем, чтобы игровой слой
            // не завис в состоянии «жду ответа».
            _pendingAcks.Clear();

            OnDisconnected?.Invoke(reason);
        }

        public void Dispose()
        {
            try
            {
                _cancellation?.Cancel();
            }
            catch (Exception)
            {
            }
            finally
            {
                IsConnected = false;
                _transport?.Dispose();
                _transport = null;
                _cancellation?.Dispose();
                _cancellation = null;
                _sendLock.Dispose();
            }
        }
    }
}
