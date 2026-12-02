#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Copies each complete profile verbatim, without allocating the world's token tree.</summary>
    public static class RoaSectorProfileSplit
    {
        // File callers can bound retained source text to one complete profile.
        // The string overload below remains unchanged for existing callers.
        public static IEnumerable<string> FileDocuments(string path)
        {
            using(var source=new StreamReader(path))
                foreach(string document in Documents(source))yield return document;
        }
        public static IEnumerable<string> Documents(TextReader source)
        {
            if(source==null)throw new ArgumentNullException(nameof(source));
            var input=new BufferedInput(source);
            int depth=0,keyLength=0;
            bool quoted=false,escaped=false,profileKey=false;
            const string key="profiles";
            int read;
            while((read=input.Read())>=0)
            {
                char c=(char)read;
                if(quoted)
                {
                    if(escaped){escaped=false;profileKey=false;keyLength++;continue;}
                    if(c=='\\'){escaped=true;profileKey=false;keyLength++;continue;}
                    if(c!='"')
                    {
                        if(keyLength>=key.Length||c!=key[keyLength])profileKey=false;
                        keyLength++;
                        continue;
                    }
                    quoted=false;
                    if(depth!=1||!profileKey||keyLength!=key.Length)continue;
                    input.SkipSpace();
                    if(input.Peek()!=':')continue;
                    input.Read();input.SkipSpace();
                    if(input.Read()!='[')throw new InvalidOperationException("Missing sector profile array");
                    while(true)
                    {
                        input.SkipSpace();
                        if(input.Peek()==']')yield break;
                        if(input.Peek()!='{')throw new InvalidOperationException("Malformed sector document");
                        var capture=new StringBuilder();
                        int nesting=0;bool text=false,escape=false;
                        while(true)
                        {
                            int next=input.Read();
                            if(next<0)throw new InvalidOperationException("Truncated sector document");
                            char value=(char)next;capture.Append(value);
                            if(text)
                            {
                                if(escape)escape=false;
                                else if(value=='\\')escape=true;
                                else if(value=='"')text=false;
                                continue;
                            }
                            if(value=='"')text=true;
                            else if(value=='{'||value=='[')nesting++;
                            else if((value=='}'||value==']')&&--nesting==0)break;
                        }
                        string document=capture.ToString();
                        capture=null;
                        yield return document;
                        document=null;
                        input.SkipSpace();
                        if(input.Peek()==','){input.Read();continue;}
                        if(input.Peek()==']')yield break;
                        throw new InvalidOperationException("Malformed sector separator");
                    }
                }
                if(c=='"'){quoted=true;keyLength=0;profileKey=depth==1;}
                else if(c=='{'||c=='[')depth++;
                else if(c=='}'||c==']')depth--;
            }
            throw new InvalidOperationException("Missing sector profiles");
        }
        private sealed class BufferedInput
        {
            private readonly TextReader source;
            private readonly char[] buffer=new char[16384];
            private int at,count;
            public BufferedInput(TextReader source){this.source=source;}
            public int Peek()
            {
                if(at==count){count=source.Read(buffer,0,buffer.Length);at=0;}
                return count==0?-1:buffer[at];
            }
            public int Read(){int value=Peek();if(value>=0)at++;return value;}
            public void SkipSpace(){int value;while((value=Peek())>=0&&char.IsWhiteSpace((char)value))Read();}
        }
        public static IEnumerable<string> Documents(string source)
        {
            int depth = 0, start = -1;
            bool quoted = false, escaped = false;
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                if (quoted)
                {
                    if (escaped) { escaped = false; continue; }
                    if (c == '\\') { escaped = true; continue; }
                    if (c != '"') continue;
                    quoted = false;
                    if (depth != 1 || i - start != 8 || string.CompareOrdinal(source, start, "profiles", 0, 8) != 0) continue;
                    int at = i + 1; SkipSpace(source, ref at);
                    if (at >= source.Length || source[at++] != ':') continue;
                    SkipSpace(source, ref at);
                    if (at >= source.Length || source[at++] != '[') throw new InvalidOperationException("Missing sector profile array");
                    while (true)
                    {
                        SkipSpace(source, ref at);
                        if (at < source.Length && source[at] == ']') yield break;
                        if (at >= source.Length || source[at] != '{') throw new InvalidOperationException("Malformed sector document");
                        int first = at, nesting = 0; bool text = false, escape = false;
                        for (; at < source.Length; at++)
                        {
                            char value = source[at];
                            if (text)
                            {
                                if (escape) escape = false;
                                else if (value == '\\') escape = true;
                                else if (value == '"') text = false;
                                continue;
                            }
                            if (value == '"') text = true;
                            else if (value == '{' || value == '[') nesting++;
                            else if ((value == '}' || value == ']') && --nesting == 0) { at++; break; }
                        }
                        if (nesting != 0 || text) throw new InvalidOperationException("Truncated sector document");
                        yield return source.Substring(first, at - first);
                        SkipSpace(source, ref at);
                        if (at < source.Length && source[at] == ',') { at++; continue; }
                        if (at < source.Length && source[at] == ']') yield break;
                        throw new InvalidOperationException("Malformed sector separator");
                    }
                }
                if (c == '"') { quoted = true; start = i + 1; }
                else if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
            }
            throw new InvalidOperationException("Missing sector profiles");
        }
        public static JObject Header(string source)
        {
            var fields = new HashSet<string>(new[] { "zoneId", "locationId", "mapMinX", "mapMinY", "mapSpan", "width", "depth", "gain", "datum" }, StringComparer.Ordinal);
            var header = new JObject();
            using (var text = new StringReader(source)) using (var reader = new JsonTextReader(text))
            {
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1) continue;
                    string name = (string)reader.Value;
                    if (!reader.Read()) throw new InvalidOperationException("Truncated sector header");
                    if (fields.Remove(name)) header[name] = JToken.ReadFrom(reader);
                    else reader.Skip();
                    if (fields.Count == 0) return header;
                }
            }
            throw new InvalidOperationException("Incomplete sector header");
        }
        private static void SkipSpace(string source, ref int at) { while (at < source.Length && char.IsWhiteSpace(source[at])) at++; }
    }
}
#endif
