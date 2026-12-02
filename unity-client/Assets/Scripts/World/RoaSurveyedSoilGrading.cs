using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace RealmOfAshes.World
{
    // Authored source soil, not a derived native lattice or a mesh patch.
    public static class RoaSurveyedSoilGrading
    {
        public const string Schema="roa.surveyedSoilGrading.v1";
        
        [Serializable] public sealed class Frame {public float width,depth,gain,datum,mapMinX,mapMinY;}
        [Serializable] public sealed class Data
        {
            public string schema,id,ownerZoneId,parentSHA256,profileSHA256,fieldSHA256,constraintsSHA256,xzSHA256,boundarySHA256,geometrySHA256;
            public int segments;public Frame frame;public float[] xs,zs;public double[] cutFillDepths,boundaryDepths;
            [NonSerialized] internal Compiled compiled;
        }
        internal sealed class Compiled {public float[] xs,zs;public double[] cutFillDepths;public string id,owner,schema,geometry;public int segments;}
        public readonly struct Stencil
        {
            public readonly int a,b,c;public readonly double u,v,w,depth;
            internal Stencil(int a,int b,int c,double u,double v,double w,double depth){this.a=a;this.b=b;this.c=c;this.u=u;this.v=v;this.w=w;this.depth=depth;}
        }
        private static readonly string[] Keys={"schema","id","ownerZoneId","segments","frame","parentSHA256","profileSHA256","fieldSHA256","constraintsSHA256","xzSHA256","boundarySHA256","geometrySHA256","xs","zs","cutFillDepths","boundaryDepths"};
        private static void Require(bool value,string message){if(!value)throw new InvalidOperationException("Surveyed soil source: "+message);}
        private static bool Finite(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value);
        private static bool Hash(string value){if(value==null||value.Length!=64)return false;foreach(char c in value)if(!(c>='0'&&c<='9'||c>='a'&&c<='f'))return false;return true;}
        private static string Digest(Action<BinaryWriter> write){using(var stream=new MemoryStream()){using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))write(writer);using(var hash=SHA256.Create()){var bytes=hash.ComputeHash(stream.ToArray());return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}}}
        public static void ComputeDigests(Data d,out string xz,out string boundaryDepths,out string geometry)
        {
            int N=d.segments;
            xz=Digest(w=>{w.Write(Schema+"/xz");w.Write(N);foreach(float x in d.xs)w.Write(x);foreach(float z in d.zs)w.Write(z);});
            boundaryDepths=Digest(w=>{w.Write(Schema+"/raw-owner-boundary-delta");foreach(double h in d.boundaryDepths)w.Write(h);});
            string xzValue=xz,boundaryDepthsValue=boundaryDepths;
            geometry=Digest(w=>{w.Write(d.schema);w.Write(d.id);w.Write(d.ownerZoneId);w.Write(d.segments);w.Write(d.frame.width);w.Write(d.frame.depth);w.Write(d.frame.gain);w.Write(d.frame.datum);w.Write(d.frame.mapMinX);w.Write(d.frame.mapMinY);w.Write(d.parentSHA256);w.Write(d.profileSHA256);w.Write(d.fieldSHA256);w.Write(d.constraintsSHA256);w.Write(xzValue);w.Write(boundaryDepthsValue);foreach(double h in d.cutFillDepths)w.Write(h);});
        }
        private static void FrameMatches(RoaSectorSurface.Profile p,Data d)
        {
            Require(d.frame!=null&&d.frame.width==p.width&&d.frame.depth==p.depth&&d.frame.gain==p.gain&&d.frame.datum==p.datum&&d.frame.mapMinX==p.mapMinX&&d.frame.mapMinY==p.mapMinY,"owner frame changed");
        }
        public static void Validate(RoaSectorSurface.Profile p,Data d)
        {
            int N=d?.segments??0,Side=N+1,Count=Side*Side;
            Require(d!=null&&d.schema==Schema&&d.ownerZoneId==p.zoneId&&(N==128||N==256)&&(p.terrainSegments==0?128:p.terrainSegments)==N,"schema/owner/grid changed");
            Require(!string.IsNullOrEmpty(d.id),"missing physical owner ID");foreach(char c in d.id)Require(c>='a'&&c<='z'||c>='0'&&c<='9'||c=='_',"invalid physical owner ID");
            FrameMatches(p,d);Require(d.frame.width>0&&d.frame.depth>0&&d.frame.gain>0&&Finite(d.frame.width)&&Finite(d.frame.depth)&&Finite(d.frame.gain)&&Finite(d.frame.datum)&&Finite(d.frame.mapMinX)&&Finite(d.frame.mapMinY),"nonfinite frame");
            foreach(string h in new[]{d.parentSHA256,d.profileSHA256,d.fieldSHA256,d.constraintsSHA256,d.xzSHA256,d.boundarySHA256,d.geometrySHA256})Require(Hash(h),"malformed digest");
            Require(d.xs?.Length==Count&&d.zs?.Length==Side&&d.cutFillDepths?.Length==Count&&d.boundaryDepths?.Length==4*N,"incomplete source arrays");
            int border=0;for(int j=0;j<Side;j++){Require(d.zs[j]==(j/(float)N-.5f)*d.frame.depth,"Z source rows changed");for(int i=0;i<Side;i++){int at=j*Side+i;float x=d.xs[at],nominal=(i/(float)N-.5f)*d.frame.width;Require(Finite(x)&&Finite(d.cutFillDepths[at])&&Finite((float)d.cutFillDepths[at]),"nonfinite/unrepresentable vertex");Require(Math.Abs((double)x-nominal)<=d.frame.width/N*.50001,"snapped X escapes source cell");if(i>0)Require(x>d.xs[at-1],"inverted source row");if(i==0||i==N)Require(x==nominal,"exterior source X changed");if(i==0||j==0||i==N||j==N)Require(d.cutFillDepths[at]==0&&d.boundaryDepths[border++]==0,"raw owner source boundary correction nonzero");}}
            ComputeDigests(d,out string xz,out string boundaryDepths,out string geometry);Require(d.xzSHA256==xz&&d.boundarySHA256==boundaryDepths&&d.geometrySHA256==geometry,"stale source digest");
        }
        private static Compiled Compile(RoaSectorSurface.Profile p)
        {
            Data d=p.soilGrading;if(d==null)return null;FrameMatches(p,d);Require(d.ownerZoneId==p.zoneId&&d.segments==(p.terrainSegments==0?128:p.terrainSegments)&&d.schema==Schema,"cached owner/grid/schema changed");if(d.compiled!=null){Require(d.compiled.id==d.id&&d.compiled.owner==d.ownerZoneId&&d.compiled.schema==d.schema&&d.compiled.segments==d.segments&&d.compiled.geometry==d.geometrySHA256,"cached source identity changed");return d.compiled;}Validate(p,d);
            // Immutable private arrays isolate the published source from DTO edits.
            return d.compiled=new Compiled{id=d.id,owner=d.ownerZoneId,schema=d.schema,segments=d.segments,geometry=d.geometrySHA256,xs=(float[])d.xs.Clone(),zs=(float[])d.zs.Clone(),cutFillDepths=(double[])d.cutFillDepths.Clone()};
        }
        public static bool TryStencil(RoaSectorSurface.Profile p,float x,float z,out Stencil result)
        {
            result=default;int N=p.terrainSegments==256?256:128,Side=N+1;Compiled c=Compile(p);if(c==null)return false;Require(Finite(x)&&Finite(z),"nonfinite query");if(x<c.xs[0]||x>c.xs[N]||z<c.zs[0]||z>c.zs[N])return false;
            int j=Math.Min(N-1,Math.Max(0,(int)Math.Floor(((double)z/p.depth+.5)*N)));while(j>0&&z<c.zs[j])j--;while(j<N-1&&z>c.zs[j+1])j++;double v=((double)z-c.zs[j])/((double)c.zs[j+1]-c.zs[j]);
            double Edge(int i)=>c.xs[j*Side+i]+((double)c.xs[(j+1)*Side+i]-c.xs[j*Side+i])*v;
            int lo=0,hi=N;while(hi-lo>1){int mid=(lo+hi)>>1;if(Edge(mid)<=x)lo=mid;else hi=mid;}int a=j*Side+Math.Min(N-1,lo),b=a+1,cc=a+Side,dd=cc+1;
            bool Hit(int ia,int ib,int ic,out Stencil hit){double ax=c.xs[ia],az=c.zs[ia/Side],bx=c.xs[ib],bz=c.zs[ib/Side],cx=c.xs[ic],cz=c.zs[ic/Side],den=(bz-cz)*(ax-cx)+(cx-bx)*(az-cz),u=((bz-cz)*(x-cx)+(cx-bx)*(z-cz))/den,w=((cz-az)*(x-cx)+(ax-cx)*(z-cz))/den,t=1-u-w;hit=new Stencil(ia,ib,ic,u,w,t,u*c.cutFillDepths[ia]+w*c.cutFillDepths[ib]+t*c.cutFillDepths[ic]);return u>=-1e-10&&w>=-1e-10&&t>=-1e-10;}
            if(Hit(a,cc,b,out result)||Hit(b,cc,dd,out result))return true;throw new InvalidOperationException("Surveyed soil source: no actual b-c triangle");
        }
        public static float Apply(RoaSectorSurface.Profile p,float x,float z,float previous){if(p.soilGrading==null||!TryStencil(p,x,z,out var s)||s.depth==0)return previous;return(float)(previous+s.depth);}
        public static void RestorePresence(RoaSectorSurface.Profile p,JObject raw)
        {
            var property=raw.Property("soilGrading",StringComparison.Ordinal);if(property==null){p.soilGrading=null;return;}
            var document=property.Value as JObject;Require(document!=null&&document.Count==Keys.Length,"malformed explicit source object");foreach(string key in Keys)Require(document.Property(key,StringComparison.Ordinal)!=null,"missing source field "+key);
            var frame=document["frame"] as JObject;Require(frame!=null&&frame.Count==6,"malformed explicit source frame");foreach(string key in new[]{"width","depth","gain","datum","mapMinX","mapMinY"})Require(frame.Property(key,StringComparison.Ordinal)!=null,"unknown source frame");
            foreach(string key in new[]{"schema","id","ownerZoneId","parentSHA256","profileSHA256","fieldSHA256","constraintsSHA256","xzSHA256","boundarySHA256","geometrySHA256"})Require(document[key].Type==JTokenType.String,"source string token changed");
            Require(document["segments"].Type==JTokenType.Integer,"noninteger source segments");
            bool Numeric(JToken token)=>token!=null&&(token.Type==JTokenType.Integer||token.Type==JTokenType.Float);
            foreach(var propertyValue in frame.Properties())Require(Numeric(propertyValue.Value),"nonnumeric source frame");
            foreach(string key in new[]{"xs","zs","cutFillDepths","boundaryDepths"}){var values=document[key] as JArray;Require(values!=null,"source array absent");foreach(var value in values)Require(Numeric(value),"nonnumeric source vertex token");}
            Require(p.soilGrading!=null,"source object lost during decode");Validate(p,p.soilGrading);
        }

        // Newtonsoft/Mono and JsonUtility can both round JSON decimal doubles by
        // one ULP. Preserve the original tokens, then round the exact rational.
        private static int StringEnd(string json,int start){int at=start+1;while(at<json.Length){char c=json[at++];if(c=='"')return at;if(c=='\\'){Require(at<json.Length,"truncated source string");at++;}}throw new InvalidOperationException("Surveyed soil source: unterminated JSON string");}
        private static readonly System.Text.RegularExpressions.Regex NumberToken=new System.Text.RegularExpressions.Regex(@"-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        private static string QuoteSourceNumbers(string json,int start,out int end){var text=new StringBuilder();int braces=0,at=start;do{char c=json[at];if(c=='"'){int next=StringEnd(json,at);text.Append(json,at,next-at);at=next;continue;}if(c=='-'||c>='0'&&c<='9'){var match=NumberToken.Match(json,at);Require(match.Success&&match.Index==at,"invalid source numeric token");text.Append('"').Append(match.Value).Append('"');at+=match.Length;continue;}text.Append(c);at++;if(c=='{')braces++;else if(c=='}')braces--;}while(at<json.Length&&braces>0);Require(braces==0,"incomplete source object");end=at;return text.ToString();}
        private static int BitLength(System.Numerics.BigInteger value){byte[] b=value.ToByteArray();int n=b.Length;while(n>1&&b[n-1]==0)n--;int bits=(n-1)*8;byte top=b[n-1];while(top!=0){bits++;top>>=1;}return bits;}
        private static System.Numerics.BigInteger RoundedRatio(System.Numerics.BigInteger n,System.Numerics.BigInteger d,int shift){if(shift>=0)n<<=shift;else d<<=-shift;var q=System.Numerics.BigInteger.DivRem(n,d,out var remainder);int compare=(remainder<<1).CompareTo(d);if(compare>0||compare==0&&!q.IsEven)q++;return q;}
        private static ulong DecimalBits(string token,int precision,int minimumExponent,int maximumExponent,int bias){
            Require(!string.IsNullOrEmpty(token)&&NumberToken.Match(token).Value==token,"malformed exact source number");bool negative=token[0]=='-';int start=negative?1:0,eAt=token.IndexOfAny(new[]{'e','E'}),stop=eAt<0?token.Length:eAt;string mantissa=token.Substring(start,stop-start);int dot=mantissa.IndexOf('.'),fraction=dot<0?0:mantissa.Length-dot-1;string digits=mantissa.Replace(".","").TrimStart('0');ulong sign=negative?(precision==53?1UL<<63:1UL<<31):0;if(digits.Length==0)return sign;
            int exponent=0;if(eAt>=0)Require(int.TryParse(token.Substring(eAt+1),System.Globalization.NumberStyles.AllowLeadingSign,System.Globalization.CultureInfo.InvariantCulture,out exponent),"source exponent outside finite representation");long scale=(long)exponent-fraction,order=(long)digits.Length+scale;Require(order<=310,"overflowing exact source number");if(order<-400)return sign;Require(scale>=-10000&&scale<=10000,"source decimal scale outside finite representation");var n=System.Numerics.BigInteger.Parse(digits,System.Globalization.CultureInfo.InvariantCulture);var denominator=System.Numerics.BigInteger.One;if(scale>=0)n*=System.Numerics.BigInteger.Pow(10,(int)scale);else denominator=System.Numerics.BigInteger.Pow(10,(int)-scale);
            int e=BitLength(n)-BitLength(denominator);if(e>=0?n<(denominator<<e):(n<<-e)<denominator)e--;System.Numerics.BigInteger q;ulong encodedExponent;
            if(e<minimumExponent){q=RoundedRatio(n,denominator,precision-1-minimumExponent);if(q==(System.Numerics.BigInteger.One<<(precision-1)))encodedExponent=1;else encodedExponent=0;}
            else{q=RoundedRatio(n,denominator,precision-1-e);if(q==(System.Numerics.BigInteger.One<<precision)){q>>=1;e++;}Require(e<=maximumExponent,"source numeric overflow");encodedExponent=(ulong)(e+bias);}
            ulong fractionBits=(ulong)q;if(encodedExponent!=0)fractionBits-=(1UL<<(precision-1));return sign|(encodedExponent<<(precision-1))|fractionBits;
        }
        private static double ExactDouble(string token)=>BitConverter.Int64BitsToDouble(unchecked((long)DecimalBits(token,53,-1022,1023,1023)));
        private static float ExactFloat(string token)=>BitConverter.ToSingle(BitConverter.GetBytes((uint)DecimalBits(token,24,-126,127,127)),0);
        private static string ExactLiteral(double value){Require(Finite(value),"cannot encode nonfinite source");ulong bits=unchecked((ulong)BitConverter.DoubleToInt64Bits(value));bool negative=(bits>>63)!=0;int exponent=(int)((bits>>52)&2047);ulong fraction=bits&0xfffffffffffffUL;if(exponent==0&&fraction==0)return negative?"-0":"0";var n=new System.Numerics.BigInteger(exponent==0?fraction:fraction|(1UL<<52));int power=exponent==0?-1074:exponent-1023-52;while(power<0&&n.IsEven){n>>=1;power++;}string text;if(power>=0)text=(n<<power).ToString(System.Globalization.CultureInfo.InvariantCulture);else{int places=-power;string digits=(n*System.Numerics.BigInteger.Pow(5,places)).ToString(System.Globalization.CultureInfo.InvariantCulture);text=digits.Length>places?digits.Insert(digits.Length-places,"."):"0."+new string('0',places-digits.Length)+digits;}return negative?"-"+text:text;}
        private static readonly string[] RetainingHeaderNumbers={"requiredCutArea","coveredCutArea","requiredToeArea","coveredToeArea","requiredFillArea","coveredFillArea","surfaceDressingArea"};
        // Read only the seven root metrics from their original JSON number tokens.
        // Nested audit geometry and every other DTO field keep their existing decoder.
        private static System.Collections.Generic.Dictionary<string,string> RetainingHeaderTokens(string json,int start,out int end)
        {
            Require(start<json.Length&&json[start]=='{',"malformed retaining mesh object");
            var fields=new System.Collections.Generic.Dictionary<string,string>(StringComparer.Ordinal);int at=start+1,depth=1;
            while(at<json.Length&&depth>0)
            {
                char c=json[at];
                if(c=='"')
                {
                    int next=StringEnd(json,at),value=next;while(value<json.Length&&char.IsWhiteSpace(json[value]))value++;
                    if(depth==1&&value<json.Length&&json[value]==':')
                    {
                        string key=Newtonsoft.Json.JsonConvert.DeserializeObject<string>(json.Substring(at,next-at));
                        bool number=Array.IndexOf(RetainingHeaderNumbers,key)>=0;
                        if(number||key=="id"||key=="ownerZoneId")
                        {
                            Require(!fields.ContainsKey(key),"duplicate retaining header field "+key);value++;while(value<json.Length&&char.IsWhiteSpace(json[value]))value++;
                            if(number)
                            {
                                var match=NumberToken.Match(json,value);Require(match.Success&&match.Index==value,"nonnumeric retaining header "+key);int stop=value+match.Length;
                                Require(stop<json.Length&&(char.IsWhiteSpace(json[stop])||json[stop]==','||json[stop]=='}'),"malformed retaining header number "+key);fields.Add(key,match.Value);at=stop;continue;
                            }
                            Require(value<json.Length&&json[value]=='"',"nonstrings retaining identity");int stopString=StringEnd(json,value);
                            fields.Add(key,Newtonsoft.Json.JsonConvert.DeserializeObject<string>(json.Substring(value,stopString-value)));at=stopString;continue;
                        }
                    }
                    at=next;continue;
                }
                if(c=='{'||c=='[')depth++;else if(c=='}'||c==']'){depth--;if(depth==0)Require(c=='}',"malformed retaining object boundary");}at++;
            }
            Require(depth==0,"incomplete retaining mesh object");end=at;return fields;
        }
        private static void RestoreExactRetainingHeaders(RoaSectorSurface.Profile profile,string json,int start,out int end,System.Collections.Generic.HashSet<string> seen)
        {
            int at=start;if(at+4<=json.Length&&json.Substring(at,4)=="null"){end=at+4;return;}
            Require(at<json.Length&&json[at]=='[',"malformed retaining mesh array");at++;string arrayOwner=null;int count=0;
            while(true)
            {
                while(at<json.Length&&char.IsWhiteSpace(json[at]))at++;Require(at<json.Length,"incomplete retaining mesh array");if(json[at]==']'){at++;break;}
                var fields=RetainingHeaderTokens(json,at,out int next);at=next;
                fields.TryGetValue("ownerZoneId",out string owner);fields.TryGetValue("id",out string id);Require(!string.IsNullOrEmpty(owner)&&!string.IsNullOrEmpty(id),"missing retaining source identity");
                if(arrayOwner==null)arrayOwner=owner;Require(arrayOwner==owner&&profile!=null&&profile.zoneId==owner,"retaining owner differs from containing profile");var rows=profile.solvedDryRoadRetainingMeshes;
                Require(rows!=null&&count<rows.Length&&rows[count]!=null&&rows[count].id==id&&rows[count].ownerZoneId==owner&&seen.Add(owner+"/"+id),"retaining exact identity or coverage changed");var mesh=rows[count++];
                foreach(string key in RetainingHeaderNumbers)if(fields.TryGetValue(key,out string token))
                {
                    double value=ExactDouble(token);
                    switch(key){case "requiredCutArea":mesh.requiredCutArea=value;break;case "coveredCutArea":mesh.coveredCutArea=value;break;case "requiredToeArea":mesh.requiredToeArea=value;break;case "coveredToeArea":mesh.coveredToeArea=value;break;case "requiredFillArea":mesh.requiredFillArea=value;break;case "coveredFillArea":mesh.coveredFillArea=value;break;case "surfaceDressingArea":mesh.surfaceDressingArea=value;break;}
                }
                while(at<json.Length&&char.IsWhiteSpace(json[at]))at++;Require(at<json.Length,"incomplete retaining mesh array");if(json[at]==','){at++;continue;}Require(json[at]==']',"malformed retaining mesh separator");at++;break;
            }
            if(arrayOwner!=null)Require(profile.solvedDryRoadRetainingMeshes.Length==count,"retaining exact row coverage changed");end=at;
        }
        public static void RestoreExactNumbers(RoaSectorSurface.Profile profile,string json)=>RestoreExactNumbersCore(new[]{profile},json,false);
        public static void RestoreExactNumbers(RoaSectorSurface.Profile[] profiles,string json)=>RestoreExactNumbersCore(profiles,json,true);
        private static void RestoreExactNumbersCore(RoaSectorSurface.Profile[] profiles,string json,bool catalog){
            System.Collections.Generic.Dictionary<string,RoaSectorSurface.Profile> byOwner=null;var seen=new System.Collections.Generic.HashSet<string>();var retainingSeen=new System.Collections.Generic.HashSet<string>();int at=0,objectDepth=0,arrayDepth=0,profileIndex=-1,profileArrayStart=-1;bool inProfileArray=false;
            while(at<json.Length){if(json[at]!='"'){char container=json[at];if(container=='{'){if(catalog&&inProfileArray&&objectDepth==1&&arrayDepth==1){profileIndex++;Require(profileIndex<profiles.Length,"exact catalog profile coverage changed");}objectDepth++;}else if(container=='}')objectDepth--;else if(container=='['){if(catalog&&at==profileArrayStart)inProfileArray=true;arrayDepth++;}else if(container==']'){if(inProfileArray&&arrayDepth==1)inProfileArray=false;arrayDepth--;}at++;continue;}int next=StringEnd(json,at);string keyToken=json.Substring(at,next-at);bool sourceKey=keyToken=="\"soilGrading\""||(keyToken.IndexOf((char)92)>=0&&Newtonsoft.Json.JsonConvert.DeserializeObject<string>(keyToken)=="soilGrading");at=next;if(catalog&&objectDepth==1&&arrayDepth==0&&(keyToken=="\"profiles\""||(keyToken.IndexOf((char)92)>=0&&Newtonsoft.Json.JsonConvert.DeserializeObject<string>(keyToken)=="profiles"))){int probeAt=at;while(probeAt<json.Length&&char.IsWhiteSpace(json[probeAt]))probeAt++;if(probeAt<json.Length&&json[probeAt]==':'){probeAt++;while(probeAt<json.Length&&char.IsWhiteSpace(json[probeAt]))probeAt++;if(probeAt<json.Length&&json[probeAt]=='[')profileArrayStart=probeAt;}}bool retainingKey=keyToken=="\"solvedDryRoadRetainingMeshes\""||(keyToken.IndexOf((char)92)>=0&&Newtonsoft.Json.JsonConvert.DeserializeObject<string>(keyToken)=="solvedDryRoadRetainingMeshes");bool directProfile=catalog?inProfileArray&&objectDepth==2&&arrayDepth==1&&profileIndex>=0:objectDepth==1&&arrayDepth==0;if(!sourceKey&&!(retainingKey&&directProfile))continue;while(at<json.Length&&char.IsWhiteSpace(json[at]))at++;if(at>=json.Length||json[at]!=':')continue;at++;while(at<json.Length&&char.IsWhiteSpace(json[at]))at++;if(retainingKey&&directProfile){RestoreExactRetainingHeaders(profiles[catalog?profileIndex:0],json,at,out int retainingEnd,retainingSeen);at=retainingEnd;continue;}Require(at<json.Length&&json[at]=='{',"malformed explicit source object");string exactJson=QuoteSourceNumbers(json,at,out int end);at=end;var doc=JObject.Parse(exactJson);string owner=doc.Value<string>("ownerZoneId");if(byOwner==null){byOwner=new System.Collections.Generic.Dictionary<string,RoaSectorSurface.Profile>();foreach(var profile in profiles)if(profile!=null&&!string.IsNullOrEmpty(profile.zoneId))byOwner.Add(profile.zoneId,profile);}Require(owner!=null&&byOwner.ContainsKey(owner),"source exact owner missing");var p=byOwner[owner];Require(p.soilGrading!=null&&seen.Add(owner),"source exact owner coverage changed");var d=p.soilGrading;
                float[] Floats(string key){Require(doc[key] is JArray,"source exact float array absent");return((JArray)doc[key]).Select(v=>ExactFloat(v.Value<string>())).ToArray();}
                double[] Doubles(string key){Require(doc[key] is JArray,"source exact double array absent");return((JArray)doc[key]).Select(v=>ExactDouble(v.Value<string>())).ToArray();}
                d.xs=Floats("xs");d.zs=Floats("zs");d.cutFillDepths=Doubles("cutFillDepths");d.boundaryDepths=Doubles("boundaryDepths");var f=doc["frame"];Require(f is JObject,"source exact frame absent");d.frame=new Frame{width=ExactFloat(f.Value<string>("width")),depth=ExactFloat(f.Value<string>("depth")),gain=ExactFloat(f.Value<string>("gain")),datum=ExactFloat(f.Value<string>("datum")),mapMinX=ExactFloat(f.Value<string>("mapMinX")),mapMinY=ExactFloat(f.Value<string>("mapMinY"))};
            }

        }
        private static JObject ExactDocument(Data d){var result=new JObject{{"schema",d.schema},{"id",d.id},{"ownerZoneId",d.ownerZoneId},{"segments",d.segments}};var f=new JObject();foreach(string key in new[]{"width","depth","gain","datum","mapMinX","mapMinY"}){float value=key=="width"?d.frame.width:key=="depth"?d.frame.depth:key=="gain"?d.frame.gain:key=="datum"?d.frame.datum:key=="mapMinX"?d.frame.mapMinX:d.frame.mapMinY;f[key]=new JRaw(ExactLiteral(value));}result["frame"]=f;foreach(string key in new[]{"parentSHA256","profileSHA256","fieldSHA256","constraintsSHA256","xzSHA256","boundarySHA256","geometrySHA256"})result[key]=key=="parentSHA256"?d.parentSHA256:key=="profileSHA256"?d.profileSHA256:key=="fieldSHA256"?d.fieldSHA256:key=="constraintsSHA256"?d.constraintsSHA256:key=="xzSHA256"?d.xzSHA256:key=="boundarySHA256"?d.boundarySHA256:d.geometrySHA256;result["xs"]=new JArray(d.xs.Select(v=>(object)new JRaw(ExactLiteral(v))));result["zs"]=new JArray(d.zs.Select(v=>(object)new JRaw(ExactLiteral(v))));result["cutFillDepths"]=new JArray(d.cutFillDepths.Select(v=>(object)new JRaw(ExactLiteral(v))));result["boundaryDepths"]=new JArray(d.boundaryDepths.Select(v=>(object)new JRaw(ExactLiteral(v))));return result;}

        public static void WritePresence(RoaSectorSurface.Profile p,JObject raw){if(p.soilGrading==null)raw.Property("soilGrading")?.Remove();else{Validate(p,p.soilGrading);raw["soilGrading"]=ExactDocument(p.soilGrading);}}
    }
}
