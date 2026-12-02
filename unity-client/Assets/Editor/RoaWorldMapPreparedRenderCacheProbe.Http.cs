#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaWorldMapPreparedRenderCacheProbe
    {
        static LoopbackBundles _http;
        /// <summary>One disposable loopback-only server. It knows only explicit fixture files, never account/runtime data.</summary>
        sealed class LoopbackBundles : IDisposable
        {
            readonly TcpListener _listener;
            readonly Task _worker;
            readonly Dictionary<string, string> _files;
            readonly ManualResetEventSlim _releaseFirst = new ManualResetEventSlim(false);
            readonly object _gate = new object();
            TcpClient _client;
            volatile bool _stopped;
            string _failure;
            int _accepted, _served, _disconnected, _rejected;
            public string Origin { get; }
            public int Accepted => Volatile.Read(ref _accepted);
            public int Served => Volatile.Read(ref _served);
            public int Disconnected => Volatile.Read(ref _disconnected);
            public int Rejected => Volatile.Read(ref _rejected);
            public string Failure { get { lock (_gate) return _failure; } }
            public LoopbackBundles(string root, IEnumerable<string> names)
            {
                _files = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string name in names.Distinct(StringComparer.Ordinal))
                {
                    Need(!string.IsNullOrEmpty(name) && Path.GetFileName(name) == name && name.EndsWith(".bundle", StringComparison.Ordinal),
                        "Unsafe loopback fixture filename.");
                    string file = Path.GetFullPath(Path.Combine(root, name));
                    Need(File.Exists(file) && !new FileInfo(file).Attributes.HasFlag(FileAttributes.ReparsePoint), "Missing or redirected loopback fixture bundle.");
                    _files.Add("/" + name, file);
                }
                Need(_files.Count > 1 && _files.Count <= 257, "Loopback fixture file allowlist is invalid.");
                _listener = new TcpListener(IPAddress.Loopback, 0); _listener.Start(2);
                int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                Origin = "http://127.0.0.1:" + port;
                _worker = Task.Run(Serve);
            }
            public void ReleaseFirst() => _releaseFirst.Set();
            void Serve()
            {
                try
                {
                    while (!_stopped)
                    {
                        TcpClient client;
                        try { client = _listener.AcceptTcpClient(); }
                        catch (SocketException) when (_stopped) { break; }
                        catch (ObjectDisposedException) when (_stopped) { break; }
                        lock (_gate) { if (_stopped) { client.Dispose(); break; } _client = client; }
                        using (client)
                        {
                            client.ReceiveTimeout = client.SendTimeout = 5000;
                            try
                            {
                                var peer = client.Client.RemoteEndPoint as IPEndPoint;
                                if (peer == null || !IPAddress.IsLoopback(peer.Address)) throw new IOException("Non-loopback fixture peer rejected.");
                                using NetworkStream stream = client.GetStream();
                                var headers = new StringBuilder(512); int prior = 0;
                                while (headers.Length < 8192)
                                {
                                    int value = stream.ReadByte(); if (value < 0) throw new IOException("Incomplete fixture request.");
                                    headers.Append((char)value);
                                    prior = (prior << 8) | value;
                                    if (prior == 0x0d0a0d0a) break;
                                }
                                if (!headers.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) throw new IOException("Oversized fixture request.");
                                string[] first = headers.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None)[0].Split(' ');
                                int number = Interlocked.Increment(ref _accepted);
                                if (number > 32 || first.Length != 3 || first[0] != "GET" || !_files.TryGetValue(first[1], out string path))
                                {
                                    Interlocked.Increment(ref _rejected);
                                    byte[] denied = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                    stream.Write(denied, 0, denied.Length);
                                    if (number > 32) break;
                                    continue;
                                }
                                // The first real request stays pending until the owner has actually aborted it.
                                if (number == 1 && !_releaseFirst.Wait(10000)) throw new IOException("Owner did not release the bounded first HTTP response.");
                                if (_stopped) break;
                                using var file = File.OpenRead(path);
                                byte[] reply = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: "
                                    + file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                                stream.Write(reply, 0, reply.Length);
                                var buffer = new byte[65536]; int read;
                                while (!_stopped && (read = file.Read(buffer, 0, buffer.Length)) != 0) stream.Write(buffer, 0, read);
                                if (!_stopped) Interlocked.Increment(ref _served);
                            }
                            catch (IOException) { Interlocked.Increment(ref _disconnected); }
                            catch (SocketException) { Interlocked.Increment(ref _disconnected); }
                        }
                        lock (_gate) _client = null;
                    }
                }
                catch (Exception error) { if (!_stopped) lock (_gate) _failure = error.GetType().Name; }
            }
            public void Dispose()
            {
                if (_stopped) return; _stopped = true; _releaseFirst.Set(); _listener.Stop();
                lock (_gate) _client?.Close();
                Need(_worker.Wait(2000), "Owned loopback fixture worker did not stop within two seconds.");
                _releaseFirst.Dispose();
            }
        }
        static IEnumerator HttpCancellation()
        {
            var selected = _document.Chunks.First(value => value.Key == _keys[0]);
            string[] files = _document.Shared.Where(value => selected.SharedKeys.Contains(value.Key)).Select(value => value.File)
                .Concat(new[] { selected.Bundle.File }).ToArray();
            _http = new LoopbackBundles(_bundleRoot, files);
            var cache = New(root: _http.Origin); cache.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); cache.Pump();
            yield return Until(() => _http.Accepted == 1 || _http.Failure != null, "Actual loopback HTTP request was not accepted.");
            Need(_http.Failure == null && cache.InFlightStage == "bundle" && cache.AccountedBytes > 0,
                "HTTP cancellation did not begin from a real pending native request.");
            long oldReservation = cache.AccountedBytes;
            cache.Clear(); cache.SetSelection(new[] { _keys[0] }, Array.Empty<string>()); cache.Pump();
            Need(!cache.TryGetInstance(_keys[0], out _) && cache.TotalInstantiations == 0,
                "Aborted HTTP request exposed a stale live instance.");
            _http.ReleaseFirst(); yield return Ready(cache, _keys[0]); AssertInstance(cache, _keys[0]);
            Need(cache.IssueCount == 0 && _http.Failure == null && _http.Rejected == 0 && _http.Accepted >= 3,
                "Clear→same-key HTTP reopen was poisoned by the old abort callback or bypassed actual fresh requests.");
            cache.Dispose(); yield return Drain(cache);
            Row("actual-loopback-http-clear-abort-immediate-same-key-reopen-drains", new JObject {
                ["actualAcceptedRequests"] = _http.Accepted, ["servedResponses"] = _http.Served,
                ["abandonedConnections"] = _http.Disconnected, ["oldLogicalReservationBytes"] = oldReservation,
                ["state"] = State(cache), ["webGlBrowserOrCodecVerified"] = false });
            _http.Dispose(); _http = null;
        }
    }
}
#endif
