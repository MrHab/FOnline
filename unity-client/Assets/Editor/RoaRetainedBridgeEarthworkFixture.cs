#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
namespace RealmOfAshes.EditorTools
{
    // Explicit synthetic source/JSON capability fixture, never a saved-world
    // contact or Stvor geometry acceptance receipt.
    public static class RoaRetainedBridgeEarthworkFixture
    {
        private static void Need(bool ok,string text){if(!ok)throw new InvalidOperationException(text);}
        private static void Reject(JObject source,Action<JObject> mutate){var copy=(JObject)source.DeepClone();mutate(copy);bool rejected=false;try{RoaFiniteRoadFormation.DecodeProfile(copy.ToString(Newtonsoft.Json.Formatting.None));}catch{rejected=true;}Need(rejected,"Malformed retained source was accepted");}
        public static JObject Validate()
        {
            string input=Environment.GetEnvironmentVariable("ROA_RETAINED_EARTHWORK_FIXTURE_INPUT");Need(!string.IsNullOrEmpty(input),"Explicit current retained JSON fixture required");var source=JObject.Parse(File.ReadAllText(input));var raw=(JObject)source["profile"];
            var p=RoaFiniteRoadFormation.DecodeProfile(raw.ToString(Newtonsoft.Json.Formatting.None));Need(p.bridges.Length==1&&p.bridges[0].retainedEarthwork!=null,"Explicit retained native decode missing");
            var actual=RoaRetainedBridgeEarthwork.ForSoil(p,p.bridges[0]);Need(actual!=p.bridges[0]&&actual.halfWidth==4&&actual.points.Length==2&&actual.dryRoadProtectionEnvelopes.Length==1,"Actual soil-only route changed");Need(p.bridges[0].height==1&&actual.height==0,"Retained soil replaced traffic deck");
            var encoded=RoaFiniteRoadFormation.EncodeProfile(p);var round=RoaFiniteRoadFormation.DecodeProfile(encoded);Need(round.bridges[0].retainedEarthwork.canonicalGeometryJSON==p.bridges[0].retainedEarthwork.canonicalGeometryJSON,"Retained exact canonical bytes roundtrip changed");
            int rejected=0;Action<Action<JObject>> reject=f=>{Reject(raw,f);rejected++;};
            reject(v=>v["bridges"][0]["retainedEarthwork"]=JValue.CreateNull());
            reject(v=>v["bridges"][0]["retainedEarthwork"]["extra"]=true);
            reject(v=>v["bridges"][0]["retainedEarthwork"]["geometry"]["points"][0]["x"]="1");
            reject(v=>v["bridges"][0]["retainedEarthwork"]["geometry"]["points"][0]["unknown"]=1);
            reject(v=>v["bridges"][0]["retainedEarthwork"]["geometry"]["dryRoadProtectionEnvelopes"][0]["points"][1]=v["bridges"][0]["retainedEarthwork"]["geometry"]["dryRoadProtectionEnvelopes"][0]["points"][0].DeepClone());
            reject(v=>((JArray)v["bridges"][0]["retainedEarthwork"]["geometry"]["dryRoadProtectionEnvelopes"]).Add(v["bridges"][0]["retainedEarthwork"]["geometry"]["dryRoadProtectionEnvelopes"][0].DeepClone()));
            reject(v=>v["datum"]=(float)v["datum"]+.1f);reject(v=>v["zoneId"]="wrong_owner");reject(v=>v["bridges"][0]["retainedEarthwork"]["sourceFrameSHA256"]=new string('0',64));
            var absent=(JObject)raw.DeepClone();((JObject)absent["bridges"][0]).Property("retainedEarthwork").Remove();var no=RoaFiniteRoadFormation.DecodeProfile(absent.ToString(Newtonsoft.Json.Formatting.None));Need(object.ReferenceEquals(no.bridges[0],RoaRetainedBridgeEarthwork.ForSoil(no,no.bridges[0])),"Omitted descriptor changed legacy route");Need(JObject.Parse(RoaFiniteRoadFormation.EncodeProfile(no))["bridges"][0]["retainedEarthwork"]==null,"Native encoder wrote null optional descriptor");
            RoaGlobalMapRelief relief=null;float maximum=0;int queries=0;try{relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();relief.Heights=new float[4];foreach(var row in (JArray)source["queries"]){float x=(float)row["x"],z=(float)row["z"],expected=(float)row["height"];float h=RoaSectorSurface.GridHeight(p,relief,x,z,true);maximum=Mathf.Max(maximum,Mathf.Abs(h-expected));Need(Mathf.Abs(h-expected)<=.00001f,"Actual retained source JS/native height parity changed");queries++;}}finally{if(relief!=null)UnityEngine.Object.DestroyImmediate(relief);}
            return new JObject{["schema"]="roa.retainedEarthworkNativeCapabilityFixture.v321",["passed"]=true,["malformedRejects"]=rejected,["actualHeightQueries"]=queries,["maximumHeightDifference"]=maximum,["exactCanonicalRoundtrip"]=true,["sourceAccepted"]=false,["nativeWorldAccepted"]=false};
        }
    }
}
#endif
