using System;
using System.Buffers;
using System.IO;
using Newtonsoft.Json;

namespace RealmOfAshes.Net
{
    /// <summary>Read an owned packet from its JSON offset without copying its text.</summary>
    internal static class RoaJsonPacketReader
    {
        sealed class Characters:IArrayPool<char>
        {
            public char[] Rent(int minimumLength)=>ArrayPool<char>.Shared.Rent(minimumLength);
            public void Return(char[] array)=>ArrayPool<char>.Shared.Return(array);
        }
        static readonly Characters Pool=new Characters();
        sealed class Slice:TextReader
        {
            readonly string _text;int _at;
            public Slice(string text,int start){if(text==null||start<0||start>text.Length)throw new ArgumentOutOfRangeException(nameof(start));_text=text;_at=start;}
            public override int Peek()=>_at<_text.Length?_text[_at]:-1;
            public override int Read()=>_at<_text.Length?_text[_at++]:-1;
            public override int Read(char[] buffer,int index,int count)
            {
                if(buffer==null)throw new ArgumentNullException(nameof(buffer));
                if(index<0||count<0||index>buffer.Length-count)throw new ArgumentOutOfRangeException();
                int take=Math.Min(count,_text.Length-_at);_text.CopyTo(_at,buffer,index,take);_at+=take;return take;
            }
        }
        public static JsonTextReader Open(string text,int start)=>new JsonTextReader(new Slice(text,start)){ArrayPool=Pool};
    }
}
