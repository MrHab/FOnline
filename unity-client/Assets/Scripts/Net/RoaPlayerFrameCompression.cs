using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Net
{
    public static class RoaPlayerFrameCompression
    {
        public const int MaxDecodedBytes = 256 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static int CapabilityVersion
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return RoaFrame_CompressionSupported();
#else
                return 1;
#endif
            }
        }

        // WebGL uses the browser decoder: GZipStream traps in Unity's LTO build.
        // The room envelope and sequence checks also apply to delayed callbacks.
        public static void ReadPlayers(JObject payload, Action<JArray> completed)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (payload?["players"] is JArray plain) { completed(plain); return; }
            if (!TryGetPacked(payload, out string encoded, out int expected)) { completed(null); return; }
            int id = ++_nextRequest;
            Pending[id] = completed;
            RoaFrame_Inflate(encoded, expected, id, Decoded);
#else
            completed(TryReadPlayers(payload, out JArray rows) ? rows : null);
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private delegate void DecodeCallback(int id, IntPtr text);
        private static readonly Dictionary<int, Action<JArray>> Pending = new Dictionary<int, Action<JArray>>();
        private static int _nextRequest;
        [DllImport("__Internal")] private static extern int RoaFrame_CompressionSupported();
        [DllImport("__Internal")] private static extern void RoaFrame_Inflate(string encoded, int expected, int id, DecodeCallback callback);
        [AOT.MonoPInvokeCallback(typeof(DecodeCallback))]
        private static void Decoded(int id, IntPtr text)
        {
            if (!Pending.TryGetValue(id, out Action<JArray> completed)) return;
            Pending.Remove(id);
            JArray rows = null;
            try { if (text != IntPtr.Zero) rows = JArray.Parse(Marshal.PtrToStringUTF8(text)); }
            catch (JsonException) { }
            completed(rows);
        }
#endif

        private static bool TryGetPacked(JObject payload, out string encoded, out int expected)
        {
            encoded = null; expected = 0;
            if (payload?["playersGzip"]?.Type != JTokenType.String
                || payload["playersBytes"]?.Type != JTokenType.Integer) return false;
            try
            {
                if (!long.TryParse(payload["playersBytes"].ToString(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out long size)) return false;
                encoded = payload["playersGzip"].Value<string>();
                if (size <= 0 || size > MaxDecodedBytes || string.IsNullOrEmpty(encoded)
                    || encoded.Length > (MaxDecodedBytes + 2) / 3 * 4) return false;
                expected = (int)size;
                return true;
            }
            catch (Exception error) when (error is OverflowException || error is InvalidCastException) { return false; }
        }

        public static bool TryReadPlayers(JObject payload, out JArray players)
        {
            players = payload?["players"] as JArray;
            if (players != null) return true;
            if (!TryGetPacked(payload, out string encoded, out int expected)) return false;
#if UNITY_WEBGL && !UNITY_EDITOR
            return false; // Packed WebGL frames must use ReadPlayers.
#else
            try
            {
                byte[] packed = Convert.FromBase64String(encoded);
                using (var input = new MemoryStream(packed, false))
                using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                using (var decoded = new MemoryStream((int)expected))
                {
                    var buffer = new byte[4096];
                    int count;
                    while ((count = gzip.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        if (decoded.Length + count > expected) return false;
                        decoded.Write(buffer, 0, count);
                    }
                    if (decoded.Length != expected) return false;
                    players = JArray.Parse(Utf8.GetString(decoded.GetBuffer(), 0, (int)decoded.Length));
                    return true;
                }
            }
            catch (Exception error) when (error is FormatException || error is IOException
                || error is ArgumentException || error is JsonException || error is OverflowException
                || error is InvalidCastException)
            {
                players = null;
                return false;
            }
#endif
        }
    }
}
