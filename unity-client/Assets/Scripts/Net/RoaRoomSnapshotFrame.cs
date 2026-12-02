using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace RealmOfAshes.Net
{
    /// <summary>Owned room DTOs, read once instead of through a second JSON tree.</summary>
    public static class RoaRoomSnapshotFrame
    {
        public sealed class Frame
        {
            [JsonProperty("roomId")] public string RoomId;
            [JsonProperty("players")] public List<PublicPlayer> Players;
        }
        [ThreadStatic] static JsonSerializer _serializer;
        const string Head="[\"snapshot\"";
        public static bool Matches(string text,int start)=>text.Length-start>=Head.Length&&string.CompareOrdinal(text,start,Head,0,Head.Length)==0;
        public static Frame Read(string text,int start)
        {
            _serializer??=JsonSerializer.CreateDefault();
            using(var reader=RoaJsonPacketReader.Open(text,start))
            {
                if(!reader.Read()||reader.TokenType!=JsonToken.StartArray||!reader.Read()||reader.Value as string!="snapshot"||!reader.Read())
                    throw new JsonSerializationException("Invalid snapshot envelope");
                var frame=_serializer.Deserialize<Frame>(reader);
                if(frame?.Players==null||!reader.Read())throw new JsonSerializationException("Invalid snapshot payload");
                while(reader.TokenType!=JsonToken.EndArray){reader.Skip();if(!reader.Read())throw new JsonSerializationException("Incomplete snapshot event");}
                if(reader.Read())throw new JsonSerializationException("Trailing snapshot data");
                return frame;
            }
        }
    }
}
