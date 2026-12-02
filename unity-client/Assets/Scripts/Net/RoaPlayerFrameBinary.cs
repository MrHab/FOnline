using System;
using System.Buffers;
using System.Threading;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.Net
{
    // Version 1 custom Socket.IO movement frame. Other events/ACKs retain the
    // standard text protocol; no binary attachment can block a later action.
    public static class RoaPlayerFrameBinary
    {
        // Receive continuations can move between workers. Each worker owns its
        // duplicate-key scratch set; returned frames never reference this set.
        [ThreadStatic] static HashSet<long> _smallFrameKeys;
        public readonly struct Row
        {
            public readonly long Key, Seq;
            public readonly double X, Z, Vx, Vz, Angle;
            public readonly int Flags;
            public Row(long key, long seq, double x, double z, double vx, double vz, double angle, int flags)
            { Key = key; Seq = seq; X = x; Z = z; Vx = vx; Vz = vz; Angle = angle; Flags = flags; }
        }
        public sealed class Frame
        {
            public string RoomId;
            public long Time;
            public bool Reliable;
            public Row[] Rows;
            internal int RowCount=-1;
            internal int Pooled;
            public int Count=>RowCount>=0?RowCount:Rows?.Length??0;
        }
        internal static int BorrowedLeases;
        internal static void Release(Frame frame)
        {
            if(frame==null||Interlocked.Exchange(ref frame.Pooled,0)==0)return;
            ArrayPool<Row>.Shared.Return(frame.Rows);frame.Rows=null;frame.RowCount=0;
            Interlocked.Decrement(ref BorrowedLeases);
        }
        public const int MaxBytes = 256 * 1024;
        private const long MaxSafeInteger = 9007199254740991L;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private static long ReadUInt(byte[] bytes, ref int at)
        {
            long value = 0, factor = 1;
            for (int n = 0; n < 8; n++)
            {
                if (at >= bytes.Length) throw new FormatException();
                int b = bytes[at++];
                long part = (b & 127) * factor;
                if (part > MaxSafeInteger - value) throw new FormatException();
                value += part;
                if ((b & 128) == 0)
                { if (n > 0 && b == 0) throw new FormatException(); return value; }
                factor *= 128;
            }
            throw new FormatException();
        }

        private static double ReadFixed(byte[] bytes, ref int at, double scale)
        {
            long zig = ReadUInt(bytes, ref at);
            long value = (zig & 1) != 0 ? -(zig + 1) / 2 : zig / 2;
            if (value < int.MinValue || value > int.MaxValue) throw new FormatException();
            return value / scale;
        }

        public static bool TryRead(byte[] bytes,out Frame frame)=>TryReadCore(bytes,false,out frame);
        internal static bool TryReadBorrowed(byte[] bytes,out Frame frame)=>TryReadCore(bytes,true,out frame);
        private static bool TryReadCore(byte[] bytes,bool borrow,out Frame frame)
        {
            Row[] rows=null;bool rented=false,transferred=false;
            frame = null;
            if (bytes == null || bytes.Length < 17 || bytes.Length > MaxBytes
                || bytes[0] != 82 || bytes[1] != 79 || bytes[2] != 65 || bytes[3] != 49
                || bytes[6] > 1 || bytes[7] != 0) return false;
            try
            {
                int length = bytes[4] | bytes[5] << 8;
                if (length > 1024 || 16 + length >= bytes.Length) return false;
                double time = BitConverter.ToDouble(bytes, 8);
                if (double.IsNaN(time) || time < 0 || time > MaxSafeInteger || Math.Truncate(time) != time) return false;
                string room = Utf8.GetString(bytes, 16, length);
                int at = 16 + length;
                long count = ReadUInt(bytes, ref at);
                if (count > 32768 || count > (bytes.Length - at) / 8) return false;
                rented=borrow&&count>0&&count<=2048;
                rows=rented?ArrayPool<Row>.Shared.Rent((int)count):count==0?Array.Empty<Row>():new Row[(int)count];
                var keys = count<=1024 ? (_smallFrameKeys??=new HashSet<long>()) : new HashSet<long>();
                keys.Clear();
                for (int i = 0; i < count; i++)
                {
                    long key = ReadUInt(bytes, ref at), seq = ReadUInt(bytes, ref at);
                    if (key == 0 || !keys.Add(key)) return false;
                    double x = ReadFixed(bytes, ref at, 1000), z = ReadFixed(bytes, ref at, 1000),
                        vx = ReadFixed(bytes, ref at, 1000), vz = ReadFixed(bytes, ref at, 1000), angle = ReadFixed(bytes, ref at, 10000);
                    if (at >= bytes.Length || bytes[at] > 7) return false;
                    rows[i] = new Row(key, seq, x, z, vx, vz, angle, bytes[at++]);
                }
                if (at != bytes.Length) return false;
                frame = new Frame { RoomId = room, Time = (long)time, Reliable = bytes[6] != 0, Rows = rows,RowCount=(int)count,Pooled=rented?1:0 };
                transferred=true;if(rented)Interlocked.Increment(ref BorrowedLeases);
                return true;
            }
            catch (Exception error) when (error is FormatException || error is ArgumentException || error is OverflowException)
            { return false; }
            finally { if(rented&&!transferred)ArrayPool<Row>.Shared.Return(rows); }
        }

        public static JObject ToPayload(Frame frame)
        {
            var rows = new JArray();
            for(int i=0;i<frame.Count;i++){var row=frame.Rows[i];rows.Add(new JArray(row.Key,row.Seq,row.X,row.Z,row.Vx,row.Vz,row.Angle,row.Flags));}
            return new JObject { ["roomId"] = frame.RoomId, ["t"] = frame.Time, ["reliable"] = frame.Reliable, ["players"] = rows };
        }
        public static bool TryDecode(byte[] bytes, out JObject payload)
        {
            payload = null;
            if (!TryRead(bytes, out Frame frame)) return false;
            payload = ToPayload(frame); return true;
        }
    }
}
