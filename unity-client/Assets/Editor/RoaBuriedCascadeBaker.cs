using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Production presentation for the existing closed, nonwalkable Cascade main.
    // No profile/source export, river fill, new obstacle or imported-model change.
    public static class RoaBuriedCascadeBaker
    {
        const string OwnedRoot = "BuriedCascade_AUTHORED";
        const double Radius = .48 / 160, Cover = 1.2 / 160, Margin = .025 / 160, Bin = .05;
        const int Sides = 12;
        // Producer review budgets, not a claim about a universal pressure-main standard.
        const double MaximumGrade=.25, SmoothingHalfWindowEquivalentMetres=12.5, MaximumBurialReviewEquivalentMetres=40;
        static object AlignmentEvidence;
        static readonly List<object> EngineeringHolds=new List<object>();
        static readonly HashSet<string> Expected = new HashSet<string>(new[] {
            "z_10_03/cascade_canal_7","z_10_04/cascade_canal_7","z_11_04/cascade_canal_6","z_11_05/cascade_canal_6",
            "z_11_06/cascade_canal_5","z_11_06/cascade_canal_6","z_10_07/cascade_canal_5","z_11_07/cascade_canal_5",
            "z_10_08/cascade_canal_4","z_10_08/cascade_canal_5","z_10_09/cascade_canal_4","z_10_11/cascade_canal_2",
            "z_10_11/cascade_canal_3","z_10_12/cascade_canal_2","z_10_13/cascade_canal_1","z_10_13/cascade_canal_2","z_10_14/cascade_canal_1"
        }, StringComparer.Ordinal);
        // Exact ordinary source-cut contract derived from genuine StageA c8550718.
        // A missing internal owner cannot be relabeled an excluded legacy end.
        static readonly Dictionary<string,Vector2> ExpectedCutEndpoints = new Dictionary<string,Vector2>(StringComparer.Ordinal) {
            ["z_10_03/cascade_canal_7/south"] = new Vector2(21.2258053f,-8f),
            ["z_10_04/cascade_canal_7/east"] = new Vector2(22f,-9.60000038f),
            ["z_10_04/cascade_canal_7/north"] = new Vector2(21.2258053f,-8f),
            ["z_11_04/cascade_canal_6/south"] = new Vector2(22.0555553f,-10f),
            ["z_11_04/cascade_canal_6/west"] = new Vector2(22f,-9.60000038f),
            ["z_11_05/cascade_canal_6/south"] = new Vector2(22.333334f,-12f),
            ["z_11_05/cascade_canal_6/north"] = new Vector2(22.0555553f,-10f),
            ["z_11_06/cascade_canal_5/south"] = new Vector2(22.3153839f,-14f),
            ["z_11_06/cascade_canal_6/north"] = new Vector2(22.333334f,-12f),
            ["z_10_07/cascade_canal_5/south"] = new Vector2(21.8538475f,-16f),
            ["z_10_07/cascade_canal_5/east"] = new Vector2(22f,-15.3666677f),
            ["z_11_07/cascade_canal_5/west"] = new Vector2(22f,-15.3666677f),
            ["z_11_07/cascade_canal_5/north"] = new Vector2(22.3153839f,-14f),
            ["z_10_08/cascade_canal_4/south"] = new Vector2(21.4200001f,-18f),
            ["z_10_08/cascade_canal_5/north"] = new Vector2(21.8538475f,-16f),
            ["z_10_09/cascade_canal_4/south"] = new Vector2(21.0200005f,-20f),
            ["z_10_09/cascade_canal_4/north"] = new Vector2(21.4200001f,-18f),
            ["z_10_11/cascade_canal_2/south"] = new Vector2(21.3047352f,-24f),
            ["z_10_11/cascade_canal_3/north"] = new Vector2(21.0658779f,-22f),
            ["z_10_12/cascade_canal_2/south"] = new Vector2(21.5731583f,-26f),
            ["z_10_12/cascade_canal_2/north"] = new Vector2(21.3047352f,-24f),
            ["z_10_13/cascade_canal_1/south"] = new Vector2(21.8400002f,-28f),
            ["z_10_13/cascade_canal_2/north"] = new Vector2(21.5731583f,-26f),
            ["z_10_14/cascade_canal_1/east"] = new Vector2(22f,-29.2000008f),
            ["z_10_14/cascade_canal_1/north"] = new Vector2(21.8400002f,-28f),
        };
        static readonly string[][] ExpectedCutPairs = new[] {
            new[] {"z_10_03/cascade_canal_7/south","z_10_04/cascade_canal_7/north"},
            new[] {"z_10_04/cascade_canal_7/east","z_11_04/cascade_canal_6/west"},
            new[] {"z_11_04/cascade_canal_6/south","z_11_05/cascade_canal_6/north"},
            new[] {"z_11_05/cascade_canal_6/south","z_11_06/cascade_canal_6/north"},
            new[] {"z_11_06/cascade_canal_5/south","z_11_07/cascade_canal_5/north"},
            new[] {"z_10_07/cascade_canal_5/south","z_10_08/cascade_canal_5/north"},
            new[] {"z_10_07/cascade_canal_5/east","z_11_07/cascade_canal_5/west"},
            new[] {"z_10_08/cascade_canal_4/south","z_10_09/cascade_canal_4/north"},
            new[] {"z_10_11/cascade_canal_2/south","z_10_12/cascade_canal_2/north"},
            new[] {"z_10_12/cascade_canal_2/south","z_10_13/cascade_canal_2/north"},
            new[] {"z_10_13/cascade_canal_1/south","z_10_14/cascade_canal_1/north"},
        };
        static readonly string[] ExpectedScopeEnds = new[] {"z_10_09/cascade_canal_4/south","z_10_11/cascade_canal_3/north","z_10_14/cascade_canal_1/east"};
        static void ValidateSourceCuts(List<Row> rows)
        {
            var actual=new Dictionary<string,Vector2>(StringComparer.Ordinal);
            foreach(var row in rows)foreach(var endpoint in new[]{row.r.a,row.r.b})
            {
                string side=Math.Abs(endpoint.x+row.p.width/2)<.001?"west":Math.Abs(endpoint.x-row.p.width/2)<.001?"east":Math.Abs(endpoint.z+row.p.depth/2)<.001?"south":Math.Abs(endpoint.z-row.p.depth/2)<.001?"north":null;
                if(side==null)continue;string id=row.key+"/"+side;Need(!actual.ContainsKey(id),"Ambiguous source conduit cut "+id);actual.Add(id,Common(row.p,endpoint.x,endpoint.z));
            }
            Need(actual.Count==ExpectedCutEndpoints.Count&&actual.Keys.All(ExpectedCutEndpoints.ContainsKey),"Ordinary source conduit cut scope changed");
            foreach(var pair in actual){var expected=ExpectedCutEndpoints[pair.Key];Need(Vector2.Distance(pair.Value,expected)<=.001f/160,"Source conduit cut moved from canonical endpoint "+pair.Key+": actual "+pair.Value.ToString("R")+", expected "+expected.ToString("R"));}
        }
        sealed class Row { public RoaSectorSurface.Profile p; public RoaSectorSurface.Route r; public string key => p.zoneId+"/"+r.id; }
        sealed class Node { public Vector2 q; public double h=double.PositiveInfinity; public readonly List<Node> neighbors=new List<Node>(); public Vector3[] ring; public Node previous,next; }
        sealed class Edge { public Node a,b; public string key; }
        sealed class Cut { public string owner,zone,side; public Vector2 endpoint; public List<(Vector3 a,Vector3 b)> segments; }
        static readonly List<Cut> SavedCuts=new List<Cut>();
        sealed class FloorTriangle { public float minX,maxX,minZ,maxZ; public double minH; }
        sealed class Ground
        {
            public RoaSectorSurface.Profile p; public string stamp; public readonly Dictionary<string,List<FloorTriangle>> bins=new Dictionary<string,List<FloorTriangle>>();
            public double Minimum(Vector2 a,Vector2 b)
            {
                double x0=Math.Min(a.x,b.x)-Radius,x1=Math.Max(a.x,b.x)+Radius,z0=Math.Min(a.y,b.y)-Radius,z1=Math.Max(a.y,b.y)+Radius,low=double.PositiveInfinity;
                for(int x=(int)Math.Floor(x0/Bin);x<=(int)Math.Floor(x1/Bin);x++)for(int z=(int)Math.Floor(z0/Bin);z<=(int)Math.Floor(z1/Bin);z++)
                    if(bins.TryGetValue(x+","+z,out var list))foreach(var t in list)if(t.maxX>=x0&&t.minX<=x1&&t.maxZ>=z0&&t.minZ<=z1)low=Math.Min(low,t.minH);
                return low;
            }
        }
        static void Need(bool ok,string text) { if(!ok)throw new InvalidOperationException(text); }
        static string Hash(byte[] bytes) { using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant(); }
        static string HashFile(string file){using(var sha=SHA256.Create())using(var stream=File.OpenRead(file))return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
        static string SourceVersion(string file)
        {
            using(var stream=File.OpenText(file))using(var reader=new JsonTextReader(stream))
                while(reader.Read())if(reader.TokenType==JsonToken.PropertyName&&reader.Depth==1&&(string)reader.Value=="sourceHash"){reader.Read();return (string)reader.Value;}
            throw new InvalidOperationException("Catalog sourceHash missing");
        }
        static Vector2 Common(RoaSectorSurface.Profile p,float x,float z)=>new Vector2((p.mapMinX+(x/p.width+.5f)*p.mapSpan)*.1f,-(p.mapMinY+(.5f-z/p.depth)*p.mapSpan)*.1f);
        static Vector3 Local(RoaSectorSurface.Profile p,Vector3 v)=>new Vector3((v.x/.1f-p.mapMinX)/p.mapSpan*p.width-p.width/2,(v.y-p.datum)*p.gain,(p.mapMinY+ p.mapSpan/2+v.z/.1f)/p.mapSpan*p.depth);
        static Vector2 Quantize(Vector2 q)=>new Vector2((float)(Math.Round(q.x*1e6)/1e6),(float)(Math.Round(q.y*1e6)/1e6));
        static string Key(Vector2 q)=>q.x.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+q.y.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
        static string MeshStamp(Mesh mesh,Transform transform)=>Hash(System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new {
            v=mesh.vertices.Select(v=>new[]{v.x,v.y,v.z}),t=mesh.triangles,n=mesh.normals.Select(v=>new[]{v.x,v.y,v.z}),uv=mesh.uv.Select(v=>new[]{v.x,v.y}),matrix=Enumerable.Range(0,16).Select(i=>transform.localToWorldMatrix[i]) })));
        static string NativeStamp(RoaUnityLocationScene location)
        {
            var ground=location.GroundRenderer; var collider=ground.GetComponent<MeshCollider>();
            var water=location.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.name.StartsWith("SectorWater",StringComparison.Ordinal)||r.name.StartsWith("TesmaRiver",StringComparison.Ordinal)||(r.name.StartsWith("Pipeline_",StringComparison.Ordinal)&&!r.name.StartsWith("Pipeline_cascade_canal_",StringComparison.Ordinal))).OrderBy(r=>r.name,StringComparer.Ordinal)
                .Select(r=>new {r.name,r.enabled,mesh=MeshStamp(r.GetComponent<MeshFilter>().sharedMesh,r.transform)});
            return Hash(System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new {ground=MeshStamp(ground.GetComponent<MeshFilter>().sharedMesh,ground.transform),collision=MeshStamp(collider.sharedMesh,collider.transform),water})));
        }
        static RoaUnityLocationScene Open(RoaSectorSurface.Profile p)
        {
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(p.locationId));var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            Need(location?.GroundRenderer!=null&&location.GroundRenderer.GetComponent<RoaSectorSurface>()!=null,"Actual saved surface required "+p.locationId);
            var c=location.GroundRenderer.GetComponent<MeshCollider>();Need(c!=null&&c.enabled&&!c.isTrigger&&c.sharedMesh!=null&&AssetDatabase.Contains(c.sharedMesh),"Actual persisted ground collider required "+p.locationId);
            Need(Math.Abs(p.width/p.mapSpan/p.gain-.1)<1e-7&&Math.Abs(p.depth/p.mapSpan/p.gain-.1)<1e-7,"Unknown native/common metric transform "+p.locationId);
            return location;
        }
        static Ground Capture(RoaSectorSurface.Profile p)
        {
            var location=Open(p);var collider=location.GroundRenderer.GetComponent<MeshCollider>();var mesh=collider.sharedMesh;var vertices=mesh.vertices.Select(collider.transform.TransformPoint).ToArray();var ids=mesh.triangles;
            var g=new Ground {p=p,stamp=NativeStamp(location)};
            for(int i=0;i<ids.Length;i+=3)
            {
                var a=vertices[ids[i]];var b=vertices[ids[i+1]];var c=vertices[ids[i+2]];var aa=Common(p,a.x,a.z);var bb=Common(p,b.x,b.z);var cc=Common(p,c.x,c.z);
                if(Math.Abs((bb.x-aa.x)*(cc.y-aa.y)-(bb.y-aa.y)*(cc.x-aa.x))<1e-13)continue;
                var t=new FloorTriangle {minX=Mathf.Min(aa.x,bb.x,cc.x),maxX=Mathf.Max(aa.x,bb.x,cc.x),minZ=Mathf.Min(aa.y,bb.y,cc.y),maxZ=Mathf.Max(aa.y,bb.y,cc.y),minH=p.datum+Math.Min(a.y,Math.Min(b.y,c.y))/p.gain};
                for(int x=(int)Math.Floor(t.minX/Bin);x<=(int)Math.Floor(t.maxX/Bin);x++)for(int z=(int)Math.Floor(t.minZ/Bin);z<=(int)Math.Floor(t.maxZ/Bin);z++){string k=x+","+z;if(!g.bins.TryGetValue(k,out var list))g.bins[k]=list=new List<FloorTriangle>();list.Add(t);}
            }
            Need(g.bins.Count>0,"Empty actual native ground "+p.zoneId);return g;
        }
        static List<Edge> Network(List<Row> rows,out List<Node> nodes)
        {
            var all=new Dictionary<string,Node>();var edges=new Dictionary<string,Edge>();
            Node At(Vector2 p) {p=Quantize(p);string k=Key(p);if(!all.TryGetValue(k,out var n))all[k]=n=new Node {q=p};return n;}
            foreach(var group in rows.GroupBy(r=>r.r.id,StringComparer.Ordinal))
            {
                var pieces=group.SelectMany(r=>{var pts=r.r.points?.Length>1?r.r.points:new[]{r.r.a,r.r.b};return Enumerable.Range(1,pts.Length-1).Select(i=>(a:Common(r.p,pts[i-1].x,pts[i-1].z),b:Common(r.p,pts[i].x,pts[i].z)));}).ToArray();
                var origin=pieces[0].a;var direction=(pieces[0].b-origin).normalized;Need(direction.sqrMagnitude>.99f,"Empty conduit route");
                foreach(var piece in pieces)Need(Math.Abs(Vector2.Dot(piece.a-origin,new Vector2(-direction.y,direction.x)))<.00001f&&Math.Abs(Vector2.Dot(piece.b-origin,new Vector2(-direction.y,direction.x)))<.00001f,"Noncollinear typed conduit requires explicit plan "+group.Key);
                float Along(Vector2 p)=>Vector2.Dot(p-origin,direction);
                var cuts=pieces.SelectMany(v=>new[]{Along(v.a),Along(v.b)}).ToList();float lo=cuts.Min(),hi=cuts.Max();int count=Mathf.Max(1,Mathf.CeilToInt((hi-lo)/(.5f/160)));
                for(int i=0;i<=count;i++)cuts.Add(Mathf.Lerp(lo,hi,i/(float)count));var sorted=cuts.OrderBy(v=>v).Aggregate(new List<float>(),(list,v)=>{if(list.Count==0||v-list[list.Count-1]>.0000005f)list.Add(v);return list;});
                for(int i=1;i<sorted.Count;i++)
                {
                    float mid=(sorted[i-1]+sorted[i])/2;if(!pieces.Any(v=>mid>=Math.Min(Along(v.a),Along(v.b))-1e-7f&&mid<=Math.Max(Along(v.a),Along(v.b))+1e-7f))continue;
                    var a=At(origin+direction*sorted[i-1]);var b=At(origin+direction*sorted[i]);if(a==b)continue;string ka=Key(a.q),kb=Key(b.q),key=StringComparer.Ordinal.Compare(ka,kb)<0?ka+"/"+kb:kb+"/"+ka;
                    if(edges.ContainsKey(key))continue;edges[key]=new Edge {a=a,b=b,key=key};Need(a.next==null||a.next==b,"Inconsistent conduit forward direction");Need(b.previous==null||b.previous==a,"Inconsistent conduit reverse direction");a.next=b;b.previous=a;a.neighbors.Add(b);b.neighbors.Add(a);
                }
            }
            nodes=all.Values.ToList();Need(nodes.All(n=>n.neighbors.Count>=1&&n.neighbors.Count<=2),"Conduit branch needs explicit junction engineering");return edges.Values.ToList();
        }
        // Ceiling heights are common-H; arc stations are common-distance * 160.
        // Two passes compute the greatest lower Lipschitz envelope on a chain.
        // An exact box average, lowered by G*L/2, cannot exceed that envelope:
        // average(f(s+t))-f(s) <= average(G*abs(t)) = G*L/2.
        static double[] Align(double[] station,double[] ceiling)
        {
            Need(station.Length==ceiling.Length&&station.Length>=2,"Invalid alignment chain");
            int count=station.Length;double grade=MaximumGrade/160,window=SmoothingHalfWindowEquivalentMetres;var h=(double[])ceiling.Clone();
            for(int i=0;i<count;i++){Need(!double.IsNaN(h[i])&&!double.IsInfinity(h[i]),"Unknown conduit ceiling");if(i>0)Need(station[i]>station[i-1],"Nonincreasing conduit stations");}
            for(int i=1;i<count;i++)h[i]=Math.Min(h[i],h[i-1]+grade*(station[i]-station[i-1]));
            for(int i=count-2;i>=0;i--)h[i]=Math.Min(h[i],h[i+1]+grade*(station[i+1]-station[i]));
            var integral=new double[count];for(int i=1;i<count;i++)integral[i]=integral[i-1]+(h[i]+h[i-1])*.5*(station[i]-station[i-1]);
            double Primitive(double x)
            {
                if(x<=station[0])return (x-station[0])*h[0];
                if(x>=station[count-1])return integral[count-1]+(x-station[count-1])*h[count-1];
                int k=Array.BinarySearch(station,x);if(k>=0)return integral[k];k=(~k)-1;double dx=x-station[k],slope=(h[k+1]-h[k])/(station[k+1]-station[k]);return integral[k]+h[k]*dx+slope*dx*dx*.5;
            }
            var result=new double[count];for(int i=0;i<count;i++){result[i]=(Primitive(station[i]+window)-Primitive(station[i]-window))/(2*window)-grade*window*.5;Need(result[i]<=ceiling[i]+1e-10,"Alignment raised a native cover ceiling");}return result;
        }
        static (double grade,double gradeChange) AlignmentLimits(double[] station,double[] h)
        {
            double maximum=0,change=0,prior=0;for(int i=1;i<h.Length;i++){double ds=station[i]-station[i-1],g=(h[i]-h[i-1])*160/ds;maximum=Math.Max(maximum,Math.Abs(g));if(i>1)change=Math.Max(change,Math.Abs(g-prior)/((ds+station[i-1]-station[i-2])*.5));prior=g;}
            Need(maximum<=MaximumGrade+1e-7&&change<=MaximumGrade/SmoothingHalfWindowEquivalentMetres+1e-7,"Conduit alignment exceeds engineering grade/curvature budget");return (maximum,change);
        }
        static object AlignmentFixture()
        {
            var station=Enumerable.Range(0,201).Select(i=>i*.5).ToArray();var ceiling=new double[201];ceiling[100]=-10.0/160;
            var actual=Align(station,ceiling);var limits=AlignmentLimits(station,actual);double maximumLowering=ceiling.Zip(actual,(c,h)=>(c-h)*160).Max();
            Need(actual.Zip(ceiling,(h,c)=>h<=c+1e-10).All(v=>v)&&maximumLowering<15,"Isolated ceiling pit fixture lost cover or introduced unbounded excavation");
            return new {schema="roa.buriedCascadeAlignmentFixture.v1",passed=true,isolatedPitEquivalentMetres=10,spacingEquivalentMetres=.5,maximumGrade=limits.grade,maximumGradeChangePerEquivalentMetre=limits.gradeChange,maximumLoweringEquivalentMetres=maximumLowering,usesProductionAlignment=true};
        }
        // An optional focused behavioral entry point; does not open or modify a scene.
        public static void RunAlignmentFixture(){Debug.Log(JsonConvert.SerializeObject(AlignmentFixture(),Formatting.Indented));}
        static object Rings(List<Edge> edges,List<Node> nodes,List<Ground> grounds)
        {
            foreach(var edge in edges)
            {
                double floor=grounds.Min(g=>g.Minimum(edge.a.q,edge.b.q));Need(!double.IsInfinity(floor),"No native support under owned conduit span "+edge.key);
                double level=floor-Cover-Radius-Margin;edge.a.h=Math.Min(edge.a.h,level);edge.b.h=Math.Min(edge.b.h,level);
            }
            var visited=new HashSet<Node>();var chains=new List<object>();
            foreach(var start in nodes.Where(n=>n.previous==null))
            {
                var chain=new List<Node>();for(var n=start;n!=null;n=n.next){Need(visited.Add(n),"Conduit chain cycle or repeated node");chain.Add(n);}Need(chain.Count>=2,"Isolated conduit alignment");
                var station=new double[chain.Count];for(int i=1;i<chain.Count;i++)station[i]=station[i-1]+Vector2.Distance(chain[i-1].q,chain[i].q)*160;
                var ceiling=chain.Select(n=>n.h).ToArray();var aligned=Align(station,ceiling);var limits=AlignmentLimits(station,aligned);for(int i=0;i<chain.Count;i++)chain[i].h=aligned[i];
                chains.Add(new {start=Key(start.q),end=Key(chain[chain.Count-1].q),nodes=chain.Count,lengthEquivalentMetres=station[station.Length-1],maximumGrade=limits.grade,maximumGradeChangePerEquivalentMetre=limits.gradeChange,maximumAdditionalLoweringEquivalentMetres=ceiling.Zip(aligned,(c,h)=>(c-h)*160).Max()});
            }
            Need(visited.Count==nodes.Count,"Closed or ambiguously directed conduit alignment requires explicit engineering");
            foreach(var node in nodes)
            {
                Vector3 Position(Node n)=>new Vector3(n.q.x,(float)n.h,n.q.y);
                Vector3 tangent=node.previous!=null&&node.next!=null?(Position(node.next)-Position(node.previous)).normalized:node.next!=null?(Position(node.next)-Position(node)).normalized:(Position(node)-Position(node.previous)).normalized;
                var side=Vector3.Cross(Vector3.up,tangent).normalized;if(side.sqrMagnitude<.1f)side=Vector3.right;var up=Vector3.Cross(tangent,side).normalized;
                node.ring=Enumerable.Range(0,Sides).Select(i=>Position(node)+(side*Mathf.Cos(i*Mathf.PI*2/Sides)+up*Mathf.Sin(i*Mathf.PI*2/Sides))*(float)Radius).ToArray();
            }
            return new {method="lower-only Lipschitz envelope and exact lowered box average",maximumGradeBudget=MaximumGrade,maximumGradeChangeBudgetPerEquivalentMetre=MaximumGrade/SmoothingHalfWindowEquivalentMetres,smoothingHalfWindowEquivalentMetres=SmoothingHalfWindowEquivalentMetres,allCeilingsPreserved=true,chains};
        }
        static List<Vector3> Clip(List<Vector3> polygon,int axis,float value,bool less)
        {
            var result=new List<Vector3>();for(int i=0;i<polygon.Count;i++){var a=polygon[i];var b=polygon[(i+1)%polygon.Count];bool ia=less?a[axis]<=value:a[axis]>=value,ib=less?b[axis]<=value:b[axis]>=value;if(ia)result.Add(a);if(ia!=ib)result.Add(Vector3.Lerp(a,b,(value-a[axis])/(b[axis]-a[axis])));}return result;
        }
        static Mesh Tube(RoaSectorSurface.Profile p,List<Edge> edges)
        {
            var v=new List<Vector3>();var ids=new List<int>();
            void Triangle(Vector3 a,Vector3 b,Vector3 c)
            {
                var poly=new List<Vector3>{Local(p,a),Local(p,b),Local(p,c)};
                foreach(var cut in new[]{(axis:0,value:-p.width/2,less:false),(axis:0,value:p.width/2,less:true),(axis:2,value:-p.depth/2,less:false),(axis:2,value:p.depth/2,less:true)})poly=Clip(poly,cut.axis,cut.value,cut.less);
                for(int j=1;j<poly.Count-1;j++)foreach(var point in new[]{poly[0],poly[j],poly[j+1]}){ids.Add(v.Count);v.Add(point);}
            }
            foreach(var e in edges) { float x0=p.mapMinX*.1f,x1=(p.mapMinX+p.mapSpan)*.1f,z0=-(p.mapMinY+p.mapSpan)*.1f,z1=-p.mapMinY*.1f; if(Math.Max(e.a.q.x,e.b.q.x)+Radius<x0||Math.Min(e.a.q.x,e.b.q.x)-Radius>x1||Math.Max(e.a.q.y,e.b.q.y)+Radius<z0||Math.Min(e.a.q.y,e.b.q.y)-Radius>z1)continue; for(int i=0;i<Sides;i++){int j=(i+1)%Sides;Triangle(e.a.ring[i],e.b.ring[i],e.a.ring[j]);Triangle(e.a.ring[j],e.b.ring[i],e.b.ring[j]);}}
            Need(v.Count>0,"Missing owned buried mesh "+p.locationId);var mesh=new Mesh {name="BuriedCascadeConduit_"+p.zoneId,indexFormat=IndexFormat.UInt32};mesh.SetVertices(v);mesh.SetTriangles(ids,0);mesh.RecalculateNormals();mesh.RecalculateBounds();return mesh;
        }
        static Mesh Collar(float radius)
        {
            var vertices=new List<Vector3>();var ids=new List<int>();for(int i=0;i<16;i++){float a=i*Mathf.PI/8,b=(i+1)*Mathf.PI/8;int n=vertices.Count;vertices.Add(Vector3.zero);vertices.Add(new Vector3(Mathf.Cos(a)*radius,0,Mathf.Sin(a)*radius));vertices.Add(new Vector3(Mathf.Cos(b)*radius,0,Mathf.Sin(b)*radius));ids.AddRange(new[]{n,n+2,n+1});}var m=new Mesh {name="FlushCascadeInspectionCollar"};m.SetVertices(vertices);m.SetTriangles(ids,0);m.RecalculateNormals();return m;
        }
        static RaycastHit NativeRay(MeshCollider ground,float x,float z,out bool border)
        {
            var b=ground.bounds;var ray=new Ray(new Vector3(x,b.max.y+5,z),Vector3.down);if(ground.Raycast(ray,out var hit,b.size.y+15)){border=false;return hit;}
            // Only a saved outer boundary may need a 1 mm inward PhysX edge query.
            bool edge=Math.Abs(x-b.min.x)<.002||Math.Abs(x-b.max.x)<.002||Math.Abs(z-b.min.z)<.002||Math.Abs(z-b.max.z)<.002;Need(edge,"Actual native ray misses interior "+x+","+z);
            x=Mathf.Clamp(x,b.min.x+.001f,b.max.x-.001f);z=Mathf.Clamp(z,b.min.z+.001f,b.max.z-.001f);border=true;Need(ground.Raycast(new Ray(new Vector3(x,b.max.y+5,z),Vector3.down),out hit,b.size.y+15),"Actual native edge ray misses");return hit;
        }
        static object Bake(Ground captured,List<Row> rows,List<Edge> edges,string repo)
        {
            var p=captured.p;var location=Open(p);Need(NativeStamp(location)==captured.stamp,"Ground/water changed between measure and production "+p.zoneId);var ground=location.GroundRenderer.GetComponent<MeshCollider>();
            var parent=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="SectorSurface_AUTHORED");Need(parent.position==Vector3.zero&&parent.rotation==Quaternion.identity&&parent.lossyScale==Vector3.one,"Unknown generated root frame "+p.zoneId);
            foreach(var row in rows){var old=parent.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.name=="Pipeline_"+row.r.id&&r.transform.parent==parent).ToArray();Need(old.Length==1,"Missing/ambiguous exact ordinary pipeline "+row.key);Need(old[0].GetComponent<Collider>()==null,"Ordinary pipeline unexpectedly owns physics "+row.key);old[0].enabled=false;}
            var prior=parent.Find(OwnedRoot);if(prior!=null)Object.DestroyImmediate(prior.gameObject);var host=new GameObject(OwnedRoot);host.transform.SetParent(parent,false);
            string file="Assets/Art/Kromka/SectorSurfaces/"+p.locationId+"_BuriedCascade.asset";var asset=AssetDatabase.LoadAssetAtPath<Mesh>(file);
            if(asset==null){asset=new Mesh {name="BuriedCascadeAssets_"+p.locationId};AssetDatabase.CreateAsset(asset,file);}else foreach(var part in AssetDatabase.LoadAllAssetsAtPath(file))if(part!=asset)Object.DestroyImmediate(part,true);
            var tube=Tube(p,edges);AssetDatabase.AddObjectToAsset(tube,asset);var material=new Material(Shader.Find("Universal Render Pipeline/Lit")){name="BuriedCascadePressureMain",color=new Color(.22f,.24f,.21f)};AssetDatabase.AddObjectToAsset(material,asset);
            var pipe=new GameObject("BuriedCascadeConduit");pipe.transform.SetParent(host.transform,false);pipe.AddComponent<MeshFilter>().sharedMesh=tube;var pipeRenderer=pipe.AddComponent<MeshRenderer>();pipeRenderer.sharedMaterial=material;pipeRenderer.enabled=false;pipeRenderer.shadowCastingMode=ShadowCastingMode.Off;pipeRenderer.receiveShadows=false;
            var collar=Collar(.34f*p.gain/160);AssetDatabase.AddObjectToAsset(collar,asset);int collars=0;
            string source=Path.Combine(repo,"data/locations/"+p.locationId+".json");if(p.locationId==p.zoneId)source=Path.Combine(repo,"data/zones/authored/"+p.zoneId+".json");string sourceSHA=HashFile(source);var definition=JObject.Parse(File.ReadAllText(source));
            foreach(var row in rows) {var a=row.r.a;var b=row.r.b;float length=Vector2.Distance(new Vector2(a.x,a.z),new Vector2(b.x,b.z));int n=Math.Max(1,Mathf.FloorToInt(length/(48*p.gain/160)));for(int j=1;j<n;j++){
                float x=Mathf.Lerp(a.x,b.x,j/(float)n),z=Mathf.Lerp(a.z,b.z,j/(float)n);if(Math.Abs(x)>p.width/2-4||Math.Abs(z)>p.depth/2-4||RoaSectorSurface.IsWaterAt(p,x,z,2))continue;
                if((p.roads??Array.Empty<RoaSectorSurface.Route>()).Where(r=>r.type!="pipeline").Any(r=>{var pts=r.points?.Length>1?r.points:new[]{r.a,r.b};return Enumerable.Range(1,pts.Length-1).Any(i=>Distance(new Vector2(x,z),new Vector2(pts[i-1].x,pts[i-1].z),new Vector2(pts[i].x,pts[i].z))<r.halfWidth+2);}))continue;
                if(((JArray)definition["objects"]).OfType<JObject>().Any(r=>{var at=r["position"];return at!=null&&Mathf.Abs(at.Value<float>("x")-x)<3&&Mathf.Abs(at.Value<float>("z")-z)<3;}))continue;
                var hit=NativeRay(ground,x,z,out _);if(Vector3.Angle(hit.normal,Vector3.up)>10)continue;var position=hit.point+Vector3.up*(.015f*p.gain/160);var rotation=Quaternion.FromToRotation(Vector3.up,hit.normal);bool fitted=true;foreach(var v in collar.vertices){var point=position+rotation*v;var soil=NativeRay(ground,point.x,point.z,out _);if(Mathf.Abs(point.y-soil.point.y-.015f*p.gain/160)>.01f*p.gain/160){fitted=false;break;}}if(!fitted)continue;var mark=new GameObject("CascadeInspection_"+row.r.id+"_"+j);mark.transform.SetParent(host.transform,false);mark.transform.SetPositionAndRotation(position,rotation);mark.AddComponent<MeshFilter>().sharedMesh=collar;var collarRenderer=mark.AddComponent<MeshRenderer>();collarRenderer.sharedMaterial=material;collarRenderer.shadowCastingMode=ShadowCastingMode.Off;collarRenderer.receiveShadows=false;collars++;
            }}
            Need(host.GetComponentsInChildren<Collider>(true).Length==0,"Buried presentation introduced a movement obstacle");Need(NativeStamp(location)==captured.stamp,"Producer altered actual ground/water "+p.zoneId);
            PrefabUtility.SaveAsPrefabAsset(host,"Assets/Art/Kromka/SectorSurfaces/"+p.locationId+"_BuriedCascade.prefab");
            AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(location.gameObject.scene);Need(EditorSceneManager.SaveScene(location.gameObject.scene),"Could not save buried conduit "+p.zoneId);
            location=Open(p);Need(NativeStamp(location)==captured.stamp,"Saved buried conduit changed ground/water "+p.zoneId);ground=location.GroundRenderer.GetComponent<MeshCollider>();host=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name==OwnedRoot).gameObject;
            Need(host.GetComponentsInChildren<Collider>(true).Length==0,"Saved buried geometry has unexpected colliders");var saved=host.transform.Find("BuriedCascadeConduit").GetComponent<MeshFilter>().sharedMesh;Need(AssetDatabase.Contains(saved),"Buried conduit mesh not persisted");var savedRenderer=host.transform.Find("BuriedCascadeConduit").GetComponent<MeshRenderer>();Need(!savedRenderer.enabled&&savedRenderer.shadowCastingMode==ShadowCastingMode.Off&&!savedRenderer.receiveShadows,"Saved underground renderer entered draw/shadow passes");foreach(var r in host.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r!=savedRenderer))Need(r.enabled&&r.shadowCastingMode==ShadowCastingMode.Off&&!r.receiveShadows,"Saved inspection collar rendering changed");double minCover=double.PositiveInfinity,maxCover=double.NegativeInfinity;Vector3 deepestPoint=Vector3.zero,deepestGround=Vector3.zero;int rays=0,borderRays=0;
            foreach(var v in saved.vertices){var world=host.transform.TransformPoint(v);var hit=NativeRay(ground,world.x,world.z,out bool border);double cover=(hit.point.y-world.y)/p.gain;minCover=Math.Min(minCover,cover);if(cover>maxCover){maxCover=cover;deepestPoint=world;deepestGround=hit.point;}Need(cover>=Cover-1e-7,"Saved pipe insufficient native cover "+p.zoneId+" "+cover);rays++;if(border)borderRays++;}
            if(maxCover*160>MaximumBurialReviewEquivalentMetres)EngineeringHolds.Add(new {zoneId=p.zoneId,reason="Actual saved pipe burial exceeds the producer review budget; explicit excavation/bore review required",maximumPipeSurfaceBurialEquivalentMetres=maxCover*160,reviewBudgetEquivalentMetres=MaximumBurialReviewEquivalentMetres,deepestPipeNativeXYZ=new[]{deepestPoint.x,deepestPoint.y,deepestPoint.z},actualGroundNativeXYZ=new[]{deepestGround.x,deepestGround.y,deepestGround.z}});RecordCuts(p,rows,saved,host.transform);Need(HashFile(source)==sourceSHA,"Source definition changed during native-only pipe production "+p.zoneId);
            foreach(var row in rows)Need(!location.GetComponentsInChildren<MeshRenderer>(true).Single(r=>r.name=="Pipeline_"+row.r.id&&r.transform.parent?.name=="SectorSurface_AUTHORED").enabled,"Old floating ordinary pipe survived save");
            return new {zoneId=p.zoneId,locationId=p.locationId,routeIDs=rows.Select(r=>r.r.id).ToArray(),asset=file,assetSHA256=HashFile(Path.GetFullPath(Path.Combine(Application.dataPath,"../"+file))),sourceDefinitionSHA256=sourceSHA,unchangedNativeGroundWaterSHA256=captured.stamp,minimumCoverCommonH=minCover,minimumCoverNativeMetres=minCover*p.gain,minimumEquivalentMetres=minCover*160,maximumPipeSurfaceBurialCommonH=maxCover,maximumPipeSurfaceBurialNativeMetres=maxCover*p.gain,maximumPipeSurfaceBurialEquivalentMetres=maxCover*160,deepestPipeNativeXYZ=new[]{deepestPoint.x,deepestPoint.y,deepestPoint.z},actualGroundNativeXYZ=new[]{deepestGround.x,deepestGround.y,deepestGround.z},undergroundRendererDisabled=true,shadowsDisabled=true,rays,borderRays,collars,collidersAdded=0,groundAndWaterUnchanged=true};
        }
        static void RecordCuts(RoaSectorSurface.Profile p,List<Row> rows,Mesh mesh,Transform transform)
        {
            var vertices=mesh.vertices.Select(transform.TransformPoint).ToArray();var ids=mesh.triangles;
            Vector3 Canonical(Vector3 v){var q=Common(p,v.x,v.z);return new Vector3(q.x,p.datum+v.y/p.gain,q.y);}
            foreach(var row in rows)foreach(var endpoint in new[]{row.r.a,row.r.b})
            {
                string side=Math.Abs(endpoint.x+p.width/2)<.001?"west":Math.Abs(endpoint.x-p.width/2)<.001?"east":Math.Abs(endpoint.z+p.depth/2)<.001?"south":Math.Abs(endpoint.z-p.depth/2)<.001?"north":null;if(side==null)continue;
                int axis=side=="west"||side=="east"?0:2;float value=axis==0?endpoint.x:endpoint.z;var centre=Common(p,endpoint.x,endpoint.z);var cut=new Cut {owner=row.key,zone=p.zoneId,side=side,endpoint=centre,segments=new List<(Vector3 a,Vector3 b)>()};
                for(int i=0;i<ids.Length;i+=3){var tri=new[]{vertices[ids[i]],vertices[ids[i+1]],vertices[ids[i+2]]};var at=tri.Where(v=>Math.Abs(v[axis]-value)<.00015f).Select(Canonical).Where(v=>Vector2.Distance(new Vector2(v.x,v.z),centre)<Radius*3).ToArray();if(at.Length>=2&&Vector3.Distance(at[0],at[1])>1e-8f)cut.segments.Add((at[0],at[1]));}
                Need(cut.segments.Count>0,"Saved conduit cut has no actual circular boundary section "+row.key+"/"+side);SavedCuts.Add(cut);
            }
        }
        static object VerifyCuts()
        {
            double ToSegments(Vector3 point,List<(Vector3 a,Vector3 b)> segments)=>segments.Min(s=>{var d=s.b-s.a;return (double)Vector3.Distance(point,s.a+d*Mathf.Clamp01(Vector3.Dot(point-s.a,d)/Mathf.Max(d.sqrMagnitude,1e-20f)));});
            var byID=new Dictionary<string,Cut>(StringComparer.Ordinal);
            foreach(var cut in SavedCuts){string id=cut.owner+"/"+cut.side;Need(!byID.ContainsKey(id),"Duplicate saved conduit cut "+id);byID.Add(id,cut);}
            Need(byID.Count==ExpectedCutEndpoints.Count&&byID.Keys.All(ExpectedCutEndpoints.ContainsKey),"Saved conduit cut scope differs from exact ordinary source contract");
            var pairs=new List<object>();
            foreach(var expected in ExpectedCutPairs)
            {
                var cut=byID[expected[0]];var peer=byID[expected[1]];
                double a=cut.segments.SelectMany(v=>new[]{v.a,v.b}).Max(v=>ToSegments(v,peer.segments)),b=peer.segments.SelectMany(v=>new[]{v.a,v.b}).Max(v=>ToSegments(v,cut.segments));double error=Math.Max(a,b);
                Need(error<=.0015/160,"Actual saved conduit cut gap "+expected[0]+"|"+expected[1]+" common error "+error);
                pairs.Add(new {a=cut.owner,aSide=cut.side,b=peer.owner,bSide=peer.side,maximumCommonWorldGap=error,maximumEquivalentMetreGap=error*160,measuredSavedSection=true});
            }
            var unmodeled=ExpectedScopeEnds.Select(id=>{var cut=byID[id];return new {cut.owner,cut.side,reason="Exact source-bound excluded legacy/nonowned scope end; no native continuity claim outside the ordinary 17-owner contract"};}).ToArray();
            Need(pairs.Count==11&&unmodeled.Length==3,"Incomplete actual source-bound shared conduit cuts");
            return new {pairs,expectedInternalPairs=11,measuredInternalPairs=pairs.Count,unmodeledScopeEnds=unmodeled,completeFluidNetworkModeled=false};
        }
        static float Distance(Vector2 p,Vector2 a,Vector2 b)=>Vector2.Distance(p,Vector2.Lerp(a,b,Mathf.Clamp01(Vector2.Dot(p-a,b-a)/Mathf.Max((b-a).sqrMagnitude,1e-12f))));
        // A whole-world publication may change unrelated railway metadata. Prove
        // the saved native surface instead of accepting or rewriting its stamp.
        static void RequireCurrentGround(RoaSectorSurface.Profile profile)
        {
            var location=Open(profile);
            var proof=typeof(RoaWorldSurfaceBaker).GetMethod("SavedGeometryMatchesCurrent",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
            Need(proof!=null&&(bool)proof.Invoke(null,new object[]{profile,location.GroundRenderer}),"Saved Cascade ground differs from current native profile "+profile.zoneId);
        }
        internal static void RestorePersisted(RoaUnityLocationScene location,RoaSectorSurface.Profile profile)
        {
            if(!(profile.roads??Array.Empty<RoaSectorSurface.Route>()).Any(r=>r.type=="pipeline"&&r.id.StartsWith("cascade_canal_",StringComparison.Ordinal)))return;
            string file="Assets/Art/Kromka/SectorSurfaces/"+profile.locationId+"_BuriedCascade.prefab";
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(file);
            if(prefab==null)return; // Initial production is performed by Run.
            var parent=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="SectorSurface_AUTHORED");
            var ground=location.GroundRenderer.GetComponent<MeshCollider>();
            var pipe=prefab.transform.Find("BuriedCascadeConduit").GetComponent<MeshFilter>().sharedMesh;
            foreach(var vertex in pipe.vertices)
            {
                var hit=NativeRay(ground,vertex.x,vertex.z,out _);
                Need(hit.point.y-vertex.y>=(float)(Cover*profile.gain)-.0001f,"Recompute buried Cascade after changed terrain: "+profile.zoneId);
            }
            var old=parent.Find(OwnedRoot);if(old!=null)Object.DestroyImmediate(old.gameObject);
            PrefabUtility.InstantiatePrefab(prefab,parent);
            foreach(var row in profile.roads.Where(r=>r.type=="pipeline"&&r.id.StartsWith("cascade_canal_",StringComparison.Ordinal)))
                foreach(var renderer in parent.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.name=="Pipeline_"+row.id&&r.transform.parent==parent))renderer.enabled=false;
        }
        public static void Run()
        {
            string output=Environment.GetEnvironmentVariable("ROA_BURIED_CASCADE_REPORT");var results=new List<object>();string failure=null,catalogFile=null,catalogSHA=null;bool reportWritable=false;object fixture=null;
            try {
                Need(!string.IsNullOrWhiteSpace(output),"Set external ROA_BURIED_CASCADE_REPORT");Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT")),"Saved buried producer forbids preview regeneration");string repo=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));Need(Path.IsPathRooted(output)&&!Path.GetFullPath(output).StartsWith(repo+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.Exists(output),"Use a new external report file");reportWritable=true;EngineeringHolds.Clear();AlignmentEvidence=null;fixture=AlignmentFixture();catalogFile=Environment.GetEnvironmentVariable("ROA_BURIED_CASCADE_CATALOG")??Path.Combine(repo,"data/kromka/sector-surfaces.json");catalogSHA=HashFile(catalogFile);string version=SourceVersion(catalogFile);Need(HashFile(Path.Combine(Application.dataPath,"Resources/RealmOfAshes/SectorSurfaces.json"))==catalogSHA,"Installed complete final catalog mismatch");
                var rows=RoaSectorSurface.AllProfiles.Where(p=>!p.legacyDam).SelectMany(p=>(p.roads??Array.Empty<RoaSectorSurface.Route>()).Where(r=>r.type=="pipeline"&&r.id.StartsWith("cascade_canal_",StringComparison.Ordinal)).Select(r=>new Row {p=p,r=r})).ToList();Need(rows.Count==17&&Expected.SetEquals(rows.Select(r=>r.key)),"Ordinary 17-owner scope changed");
                foreach(var p in rows.Select(r=>r.p).Distinct())RequireCurrentGround(p);ValidateSourceCuts(rows);SavedCuts.Clear();var grounds=rows.Select(r=>r.p).Distinct().OrderBy(p=>p.zoneId,StringComparer.Ordinal).Select(Capture).ToList();var edges=Network(rows,out var nodes);AlignmentEvidence=Rings(edges,nodes,grounds);
                foreach(var g in grounds)results.Add(Bake(g,rows.Where(r=>r.p==g.p).ToList(),edges,repo));Need(HashFile(catalogFile)==catalogSHA,"Final catalog changed during buried producer");var seams=VerifyCuts();Need(EngineeringHolds.Count==0,"ENGINEERING_HOLD: actual saved pipe burial exceeds review budget; inspect explicit engineeringHolds in the failed report");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));File.WriteAllText(output,JsonConvert.SerializeObject(new {schema="roa.buriedCascadeNativeProduction.v1",passed=true,catalogFile,catalogSHA256=catalogSHA,sourceHash=version,routes=17,results,alignmentFixture=fixture,verticalAlignment=AlignmentEvidence,engineeringBurialReviewBudgetEquivalentMetres=MaximumBurialReviewEquivalentMetres,engineeringHolds=EngineeringHolds,coverPolicy=new {radiusCommonWorld=Radius,requiredCoverCommonWorld=Cover,additionalCoverMarginCommonWorld=Margin,minimumTriangleFootprintBound=true,allSavedVerticesNativeRayChecked=true,physicsEdgeQueryMaximumInwardNativeMetres=.001f},sharedStationConstruction="one canonical circular ring graph, clipped into native owner rectangles",canonicalNodeGeometrySHA256=Hash(System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(nodes.Select(n=>new {x=n.q.x,z=n.q.y,h=n.h})))),canonicalNodes=nodes.Count,canonicalEdges=edges.Count,actualSavedSharedCuts=seams,legacyExcluded=true,processPipesExcluded=true,sourceDefinitionsExported=false,terrainWaterMutated=false,collidersAdded=0,completeFluidNetworkModeled=false,visualAcceptance=false},Formatting.Indented)+"\n");
            } catch(Exception e){failure=e.ToString();if(reportWritable&&!File.Exists(output)){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));File.WriteAllText(output,JsonConvert.SerializeObject(new {schema="roa.buriedCascadeNativeProduction.v1",passed=false,catalogFile,catalogSHA256=catalogSHA,results,alignmentFixture=fixture,verticalAlignment=AlignmentEvidence,engineeringHolds=EngineeringHolds,failure},Formatting.Indented)+"\n");}Debug.LogException(e);}
            if(Application.isBatchMode)EditorApplication.Exit(failure==null?0:1);else Need(failure==null,failure);
        }
    }
}






