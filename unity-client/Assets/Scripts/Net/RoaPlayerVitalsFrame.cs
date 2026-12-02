using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace RealmOfAshes.Net
{
    /// <summary>Streaming reader for the existing compact playerVitals event.</summary>
    public static class RoaPlayerVitalsFrame
    {
        public sealed class Frame
        {
            [JsonProperty("roomId")] public string RoomId;
            [JsonProperty("players")] public List<PlayerVitals> Players;
        }
        [ThreadStatic] static JsonSerializer _serializer;
        const string Head="[\"playerVitals\"";
        public static bool Matches(string text,int start)=>text.Length-start>=Head.Length&&string.CompareOrdinal(text,start,Head,0,Head.Length)==0;
        public static Frame Read(string text,int start)
        {
            if(_serializer==null)
            {
                _serializer=new JsonSerializer{DateParseHandling=DateParseHandling.None};
                _serializer.Converters.Add(new RowReader());
            }
            using(var reader=RoaJsonPacketReader.Open(text,start))
            {
                if(!reader.Read()||reader.TokenType!=JsonToken.StartArray||!reader.Read()||reader.Value as string!="playerVitals"||!reader.Read())
                    throw new JsonSerializationException("Invalid playerVitals envelope");
                var frame=_serializer.Deserialize<Frame>(reader);
                if(frame?.Players==null||!reader.Read())
                    throw new JsonSerializationException("Invalid playerVitals payload");
                while(reader.TokenType!=JsonToken.EndArray){reader.Skip();if(!reader.Read())throw new JsonSerializationException("Incomplete playerVitals event");}
                if(reader.Read())throw new JsonSerializationException("Trailing playerVitals data");
                return frame;
            }
        }
        sealed class RowReader:JsonConverter<PlayerVitals>
        {
            public override bool CanWrite=>false;
            public override void WriteJson(JsonWriter writer,PlayerVitals value,JsonSerializer serializer)=>throw new NotSupportedException();
            static object Next(JsonReader reader)
            {
                if(!reader.Read()||reader.TokenType==JsonToken.EndArray||reader.TokenType==JsonToken.StartArray||reader.TokenType==JsonToken.StartObject)
                    throw new JsonSerializationException("Invalid playerVitals row");
                return reader.Value;
            }
            public override PlayerVitals ReadJson(JsonReader reader,Type type,PlayerVitals existing,bool hasExisting,JsonSerializer serializer)
            {
                if(reader.TokenType!=JsonToken.StartArray)throw new JsonSerializationException("Expected a playerVitals row");
                try
                {
                    string id=Convert.ToString(Next(reader),System.Globalization.CultureInfo.InvariantCulture);
                    int hp=Convert.ToInt32(Next(reader),System.Globalization.CultureInfo.InvariantCulture),maxHp=Convert.ToInt32(Next(reader),System.Globalization.CultureInfo.InvariantCulture);
                    float ap=Convert.ToSingle(Next(reader),System.Globalization.CultureInfo.InvariantCulture);int maxAp=Convert.ToInt32(Next(reader),System.Globalization.CultureInfo.InvariantCulture),flags=Convert.ToInt32(Next(reader),System.Globalization.CultureInfo.InvariantCulture);
                    long until=Convert.ToInt64(Next(reader),System.Globalization.CultureInfo.InvariantCulture);string gathering=Convert.ToString(Next(reader),System.Globalization.CultureInfo.InvariantCulture)??string.Empty;
                    if(!reader.Read()||reader.TokenType!=JsonToken.EndArray||string.IsNullOrEmpty(id))throw new JsonSerializationException("Invalid playerVitals row length/id");
                    return new PlayerVitals{Id=id,Hp=hp,MaxHp=maxHp,Ap=ap,MaxAp=maxAp,Dead=(flags&1)!=0,Downed=(flags&2)!=0,Invisible=(flags&4)!=0,DownedUntil=until,Gathering=gathering};
                }
                catch(Exception error)when(error is FormatException||error is OverflowException||error is InvalidCastException)
                {throw new JsonSerializationException("Invalid playerVitals value",error);}
            }
        }
    }
}
