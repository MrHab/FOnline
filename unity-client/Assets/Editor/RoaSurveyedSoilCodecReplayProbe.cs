#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEditor;
using RealmOfAshes.World;
namespace RealmOfAshes.EditorTools {
 public static class RoaSurveyedSoilCodecReplayProbe {
  static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Exact soil codec fixture: "+message);}
  static string Hash(string file){using(var h=SHA256.Create())using(var s=File.OpenRead(file))return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
  static string Bound(JToken r){string file=r.Value<string>("file");Need(Hash(file)==r.Value<string>("SHA256"),"changed input "+file);return file;}
  static uint FBits(float v)=>BitConverter.ToUInt32(BitConverter.GetBytes(v),0);
  static ulong DBits(double v)=>unchecked((ulong)BitConverter.DoubleToInt64Bits(v));
  static long Check(RoaSurveyedSoilGrading.Data d,JObject row,byte[] binary){
   long count=0;foreach(JObject field in (JArray)row["fields"]){string key=field.Value<string>("key"),type=field.Value<string>("type");int offset=field.Value<int>("offset"),n=field.Value<int>("count");
    if(type=="f32"){var a=key=="xs"?d.xs:d.zs;Need((key=="xs"||key=="zs")&&a.Length==n,"float coverage");for(int i=0;i<n;i++){Need(FBits(a[i])==BitConverter.ToUInt32(binary,offset+4*i),row.Value<string>("zoneId")+"/"+key+"/"+i);count++;}}
    else{var a=key=="cutFillDepths"?d.cutFillDepths:d.boundaryDepths;Need(type=="f64"&&(key=="cutFillDepths"||key=="boundaryDepths")&&a.Length==n,"double coverage");for(int i=0;i<n;i++){Need(DBits(a[i])==BitConverter.ToUInt64(binary,offset+8*i),row.Value<string>("zoneId")+"/"+key+"/"+i);count++;}}
   }
   Need(d.xzSHA256==row["expected"].Value<string>("xzSHA256")&&d.boundarySHA256==row["expected"].Value<string>("boundarySHA256")&&d.geometrySHA256==row["expected"].Value<string>("geometrySHA256"),"declared actual digest changed");return count;
  }
  static int[] SoilRange(string json){var m=Regex.Match(json,"\"soilGrading\"\\s*:\\s*");Need(m.Success,"encoded source missing");int start=m.Index+m.Length,at=start,depth=0;bool quoted=false,escape=false;Need(json[start]=='{',"encoded source object");for(;at<json.Length;at++){char c=json[at];if(quoted){if(escape)escape=false;else if(c=='\\')escape=true;else if(c=='\"')quoted=false;continue;}if(c=='\"')quoted=true;else if(c=='{')depth++;else if(c=='}'&&--depth==0)return new[]{start,at+1};}throw new Exception("Incomplete encoded source");}
  static string EditSoil(string json,Func<string,string> edit){var r=SoilRange(json);return json.Substring(0,r[0])+edit(json.Substring(r[0],r[1]-r[0]))+json.Substring(r[1]);}
  static string NumberAt(string json,string key,int index,string value){var m=Regex.Match(json,"\""+key+"\"\\s*:\\s*\\[");Need(m.Success,"numeric array missing");int at=m.Index+m.Length;for(int i=0;;i++){while(char.IsWhiteSpace(json[at]))at++;int start=at;while(at<json.Length&&json[at]!=','&&json[at]!=']'&&!char.IsWhiteSpace(json[at]))at++;Need(at>start,"numeric token missing");if(i==index)return json.Substring(0,start)+value+json.Substring(at);while(char.IsWhiteSpace(json[at]))at++;Need(json[at++]==',',"array index missing");}}
  static void Reject(string json){bool rejected=false;try{RoaFiniteRoadFormation.DecodeProfile(json);}catch{rejected=true;}Need(rejected,"tampered source accepted");}
  public static void Run(){try{RunCore();EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}}
  static void RunCore(){
   string input=Environment.GetEnvironmentVariable("ROA_SOIL_CODEC_FIXTURE_INPUT"),output=Environment.GetEnvironmentVariable("ROA_SOIL_CODEC_FIXTURE_OUTPUT");Need(!string.IsNullOrEmpty(input)&&!string.IsNullOrEmpty(output)&&!File.Exists(output),"new input/output required");var request=JObject.Parse(File.ReadAllText(input,Encoding.UTF8));Need(request.Value<string>("schema")=="roa.actualExactSoilCodecFixtureInput.v1","schema");foreach(var r in (JArray)request["codecSources"])Bound(r);
   var packet=JObject.Parse(File.ReadAllText(Bound(request["diagnosticInput"]),Encoding.UTF8));string original=File.ReadAllText(Bound(packet["source"]),Encoding.UTF8);Bound(packet["plan"]);Bound(packet["producer"]);byte[] binary=File.ReadAllBytes(Bound(packet["binary"]));var profiles=RoaFiniteRoadFormation.DecodeCatalog(original);Need(profiles.Length==197,"original whole catalog coverage");long originalValues=0,roundtripValues=0;int owners=0,tamper=0;
   string encoded=null;foreach(JObject row in (JArray)packet["owners"]){var p=profiles.Single(v=>v.zoneId==row.Value<string>("zoneId"));RoaSurveyedSoilGrading.Validate(p,p.soilGrading);originalValues+=Check(p.soilGrading,row,binary);string text=RoaFiniteRoadFormation.EncodeProfile(p);var round=RoaFiniteRoadFormation.DecodeProfile(text);RoaSurveyedSoilGrading.Validate(round,round.soilGrading);roundtripValues+=Check(round.soilGrading,row,binary);if(encoded==null)encoded=text;owners++;}
   Need(owners==13&&originalValues==request.Value<long>("expectedSourceValues")&&roundtripValues==originalValues,"actual13 complete numeric coverage");
   Reject(EditSoil(encoded,s=>NumberAt(s,"cutFillDepths",0,"1")));tamper++;
   Reject(EditSoil(encoded,s=>Regex.Replace(s,"\"geometrySHA256\"\\s*:\\s*\"[a-f0-9]{64}\"","\"geometrySHA256\":\""+new string('9',64)+"\"")));tamper++;
   Reject(EditSoil(encoded,s=>s.Insert(1,"\"unknown\":true,")));tamper++;
   Reject(EditSoil(encoded,s=>"null"));tamper++;
   Reject(EditSoil(encoded,s=>NumberAt(s,"cutFillDepths",0,"\"0\"")));tamper++;
   var type=typeof(RoaSurveyedSoilGrading);var exactDouble=type.GetMethod("ExactDouble",BindingFlags.Static|BindingFlags.NonPublic);var exactFloat=type.GetMethod("ExactFloat",BindingFlags.Static|BindingFlags.NonPublic);var literal=type.GetMethod("ExactLiteral",BindingFlags.Static|BindingFlags.NonPublic);Need(exactDouble!=null&&exactFloat!=null&&literal!=null,"reviewed exact numeric methods missing");var edges=new JArray();int checkedEdges=0,rejectedEdges=0;
   foreach(JObject edge in (JArray)request["numericCases"]){string token=edge.Value<string>("token");int precision=edge.Value<int>("precision");bool mustReject=edge.Value<bool>("reject");object value=null;string error=null;try{value=(precision==24?exactFloat:exactDouble).Invoke(null,new object[]{token});}catch(TargetInvocationException e){error=e.InnerException.ToString();}if(mustReject){Need(error!=null,"malformed/overflow token accepted "+token);rejectedEdges++;}else{Need(error==null,"valid exact token rejected "+token);ulong expected=ulong.Parse(edge.Value<string>("bits"),NumberStyles.HexNumber,CultureInfo.InvariantCulture),actual=precision==24?FBits((float)value):DBits((double)value);Need(actual==expected,"numeric boundary bits "+edge.Value<string>("name"));string written=(string)literal.Invoke(null,new object[]{precision==24?(double)(float)value:(double)value});object reread=(precision==24?exactFloat:exactDouble).Invoke(null,new object[]{written});Need((precision==24?FBits((float)reread):DBits((double)reread))==expected,"exact literal roundtrip "+edge.Value<string>("name"));checkedEdges++;}edges.Add(new JObject{{"name",edge["name"]},{"precision",precision},{"rejected",error!=null}});}
   // A largest finite double is valid JSON but intentionally invalid as a native
   // source delta: the unchanged source validator requires F32 representability.
   Reject(EditSoil(encoded,s=>NumberAt(s,"cutFillDepths",0,"1.7976931348623157e308")));tamper++;
   foreach(var r in (JArray)request["codecSources"])Bound(r);Bound(request["diagnosticInput"]);Bound(packet["source"]);Bound(packet["binary"]);
   var result=new JObject{{"schema","roa.actualExactSoilCodecFixture.v1"},{"status","PASS"},{"input",new JObject{{"file",input},{"SHA256",Hash(input)}}},{"originalWholeCatalogProfiles",197},{"actualSourceOwners",owners},{"actualSourceValuesComparedBitExact",originalValues},{"roundtripValuesComparedBitExact",roundtripValues},{"originalDeclaredDigestsRetained",true},{"numericBoundaryCases",checkedEdges},{"malformedOverflowRejected",rejectedEdges},{"sourceTamperCasesRejected",tamper},{"edgeResults",edges},{"sourceHeightQueries",0},{"nativeMeshBuilds",0},{"sourceMetricsRegenerated",false},{"worldAccepted",false}};File.WriteAllText(output,result.ToString(Newtonsoft.Json.Formatting.Indented)+"\n",new UTF8Encoding(false));Debug.Log("EXACT_SOIL_CODEC_FIXTURE_COMPLETE "+output);
  }
 }
}
#endif
