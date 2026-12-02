#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Kromka.Authoring;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorStreetProfiles
    {
        const string Art="Assets/Art/Kromka/StvorStreetProfiles";
        static readonly HashSet<string> TargetIds=new HashSet<string>{"stvor_infra_walk_west","stvor_infra_walk_south","stvor_infra_walk_warehouse","stvor_infra_walk_factory_cross","stvor_infra_walk_factory_west","stvor_infra_walk_factory_east","stvor_infra_walk_factory_weapon"};
        sealed class Strip { public string id;public float width;public Vector2[] p;public float[] h,s,fade; }
        sealed class Bench
        {
            sealed class CandidateGroup {public Strip strip;public int[] indices;}
            readonly List<Strip> strips=new List<Strip>();readonly Dictionary<Vector2Int,List<(Strip,int)>> cells=new Dictionary<Vector2Int,List<(Strip,int)>>();
            readonly Dictionary<Vector2Int,CandidateGroup[]> queries=new Dictionary<Vector2Int,CandidateGroup[]>();
            readonly Dictionary<Vector2Int,List<Rect>> protectedCells=new Dictionary<Vector2Int,List<Rect>>();readonly Dictionary<Vector2,float> offsets=new Dictionary<Vector2,float>();
            readonly List<(Vector2 p,float h)> junctions=new List<(Vector2,float)>();
            readonly float[] roadDistance;readonly int roadWidth,roadHeight;
            readonly RoaMeshSurfaceHeight soil;readonly Texture2D mask;readonly List<Rect> foundations;readonly Rect parking=Rect.MinMaxRect(15.5f,28.5f,34.5f,35.1f);
            public readonly JArray Profiles=new JArray();
            public Bench(RoaMeshSurfaceHeight ground,JObject layout,JObject sector,Texture2D road,List<Rect> protectedBases)
            {
                soil=ground;mask=road;foundations=protectedBases;foreach(var r in foundations)for(int z=Cell(r.yMin-4);z<=Cell(r.yMax+4);z++)for(int x=Cell(r.xMin-4);x<=Cell(r.xMax+4);x++){var key=new Vector2Int(x,z);if(!protectedCells.TryGetValue(key,out var list))protectedCells[key]=list=new List<Rect>();list.Add(r);}
                roadWidth=road.width;roadHeight=road.height;roadDistance=new float[roadWidth*roadHeight];var pixels=road.GetPixels32();
                for(int i=0;i<roadDistance.Length;i++)roadDistance[i]=pixels[i].r>0?0:100000;
                for(int y=0;y<roadHeight;y++)for(int x=0;x<roadWidth;x++){int i=y*roadWidth+x;float d=roadDistance[i];if(x>0)d=Mathf.Min(d,roadDistance[i-1]+1);if(y>0){d=Mathf.Min(d,roadDistance[i-roadWidth]+1);if(x>0)d=Mathf.Min(d,roadDistance[i-roadWidth-1]+1.41421356f);if(x+1<roadWidth)d=Mathf.Min(d,roadDistance[i-roadWidth+1]+1.41421356f);}roadDistance[i]=d;}
                for(int y=roadHeight-1;y>=0;y--)for(int x=roadWidth-1;x>=0;x--){int i=y*roadWidth+x;float d=roadDistance[i];if(x+1<roadWidth)d=Mathf.Min(d,roadDistance[i+1]+1);if(y+1<roadHeight){d=Mathf.Min(d,roadDistance[i+roadWidth]+1);if(x>0)d=Mathf.Min(d,roadDistance[i+roadWidth-1]+1.41421356f);if(x+1<roadWidth)d=Mathf.Min(d,roadDistance[i+roadWidth+1]+1.41421356f);}roadDistance[i]=d;}
                float Height(Vector2 p){Need(soil.TryHeight(p.x,p.y,out float h),"Missing source grade");return h;}
                foreach(var route in layout["pedestrianRoutes"].OfType<JObject>().Where(r=>TargetIds.Contains(r.Value<string>("id")))){
                    var segments=route["segments"] as JArray??new JArray(new JObject{["points"]=route["points"].DeepClone()});
                    foreach(var segment in segments.OfType<JObject>()){
                        var raw=segment["points"].Select(p=>new Vector2(p.Value<float>("x"),p.Value<float>("z"))).ToArray();var path=new List<Vector2>();
                        for(int i=1;i<raw.Length;i++){float d=Vector2.Distance(raw[i-1],raw[i]);if(d<.001f)continue;int n=Mathf.Max(1,Mathf.CeilToInt(d/.45f));for(int j=0;j<n;j++){var p=Vector2.Lerp(raw[i-1],raw[i],j/(float)n);if(path.Count==0||Vector2.Distance(path[path.Count-1],p)>.01f)path.Add(p);}}path.Add(raw[raw.Length-1]);
                        var strip=new Strip{id=route.Value<string>("id"),width=segment.Value<float?>("width")??route.Value<float>("width"),p=path.ToArray()};strip.h=strip.p.Select(Height).ToArray();strip.s=new float[strip.p.Length];for(int i=1;i<strip.s.Length;i++)strip.s[i]=strip.s[i-1]+Vector2.Distance(strip.p[i],strip.p[i-1]);
                        var roadId=route.Value<string>("sourceRoad");var sourceRoad=sector["roads"].OfType<JObject>().FirstOrDefault(r=>r.Value<string>("id")==roadId);
                        if(sourceRoad!=null){var axis=sourceRoad["points"].Select(p=>new Vector2(p.Value<float>("x"),p.Value<float>("z"))).ToArray();for(int k=0;k<strip.h.Length;k++){float nearest=float.PositiveInfinity;var at=strip.p[k];for(int i=1;i<axis.Length;i++){var q=Closest(strip.p[k],axis[i-1],axis[i],out _);float d=(q-strip.p[k]).sqrMagnitude;if(d<nearest){nearest=d;at=q;}}strip.h[k]=Height(at);}}
                        else {var rawH=(float[])strip.h.Clone();for(int k=1;k<strip.h.Length-1;k++){float sum=0,weight=0;for(int j=0;j<rawH.Length;j++){float d=Mathf.Abs(strip.s[j]-strip.s[k]);if(d>3)continue;float w=1-d/3;sum+=rawH[j]*w;weight+=w;}strip.h[k]=sum/weight;}}
                        // Limit small vertical kinks while keeping both tie-in heights.
                        float grade=Mathf.Max(.10f,Mathf.Abs(strip.h[0]-strip.h[strip.h.Length-1])/strip.s[strip.s.Length-1]+.002f);
                        for(int pass=0;pass<40;pass++){for(int i=1;i<strip.h.Length-1;i++){float d=grade*(strip.s[i]-strip.s[i-1]);strip.h[i]=Mathf.Clamp(strip.h[i],strip.h[i-1]-d,strip.h[i-1]+d);}for(int i=strip.h.Length-2;i>0;i--){float d=grade*(strip.s[i+1]-strip.s[i]);strip.h[i]=Mathf.Clamp(strip.h[i],strip.h[i+1]-d,strip.h[i+1]+d);}}
                        strips.Add(strip);Profiles.Add(new JObject{["id"]=strip.id,["width"]=strip.width,["maximumLongitudinalGrade"]=grade,["stations"]=new JArray(strip.p.Select((p,i)=>new JObject{["x"]=p.x,["z"]=p.y,["height"]=strip.h[i]}))});
                        for(int i=1;i<strip.p.Length;i++){float r=strip.width/2+.6f;var a=strip.p[i-1];var b=strip.p[i];for(int z=Cell(Mathf.Min(a.y,b.y)-r);z<=Cell(Mathf.Max(a.y,b.y)+r);z++)for(int x=Cell(Mathf.Min(a.x,b.x)-r);x<=Cell(Mathf.Max(a.x,b.x)+r);x++){var key=new Vector2Int(x,z);if(!cells.TryGetValue(key,out var list))cells[key]=list=new List<(Strip,int)>();list.Add((strip,i));}}
                    }
                }
                // Choose the grade on the axis, once for the whole cross-section.
                // A vertex-local delta fade retains the original side slope and
                // twists the pavement beside lamps and other protected cores.
                foreach(var strip in strips){
                    strip.fade=new float[strip.p.Length];
                    for(int i=0;i<strip.p.Length;i++){
                        var tangent=strip.p[Mathf.Min(i+1,strip.p.Length-1)]-strip.p[Mathf.Max(0,i-1)];
                        var normal=new Vector2(-tangent.y,tangent.x).normalized;float fade=1;
                        for(int lateral=0;lateral<=8;lateral++)fade=Mathf.Min(fade,PointFade(strip.p[i]+normal*(strip.width*(lateral/8f-.5f))));
                        strip.fade[i]=fade;strip.h[i]=Mathf.Lerp(Height(strip.p[i]),strip.h[i],fade);
                    }
                }
                // Intersecting strips share one level landing. Without this,
                // nearest-strip selection can create a vertical seam at a junction.
                for(int a=0;a<strips.Count;a++)for(int b=a+1;b<strips.Count;b++){
                    var u=strips[a];var v=strips[b];if(u.id==v.id)continue;
                    for(int i=1;i<u.p.Length;i++)for(int j=1;j<v.p.Length;j++){
                        var d=u.p[i]-u.p[i-1];var e=v.p[j]-v.p[j-1];float cross=d.x*e.y-d.y*e.x;
                        if(Mathf.Abs(cross)<.3f*d.magnitude*e.magnitude)continue;
                        var r=v.p[j-1]-u.p[i-1];float t=(r.x*e.y-r.y*e.x)/cross;float s=(r.x*d.y-r.y*d.x)/cross;
                        if(t<0||t>1||s<0||s>1)continue;var p=u.p[i-1]+d*t;
                        if(junctions.Any(k=>Vector2.Distance(k.p,p)<2))continue;
                        junctions.Add((p,(Mathf.Lerp(u.h[i-1],u.h[i],t)+Mathf.Lerp(v.h[j-1],v.h[j],s))*.5f));
                    }
                }
                foreach(var u in strips)foreach(var v in strips.Where(v=>v.id!=u.id))foreach(int end in new[]{0,u.p.Length-1}){
                    float best=float.PositiveInfinity,h=0;var at=u.p[end];
                    for(int j=1;j<v.p.Length;j++){var q=Closest(u.p[end],v.p[j-1],v.p[j],out float t);float d=Vector2.Distance(q,u.p[end]);if(d<best){best=d;at=(q+u.p[end])*.5f;h=(Mathf.Lerp(v.h[j-1],v.h[j],t)+u.h[end])*.5f;}}
                    if(best<.5f&&!junctions.Any(k=>Vector2.Distance(k.p,at)<2))junctions.Add((at,h));
                }
                // Fit the landing into each longitudinal profile using a grade
                // envelope, rather than a radial height blend that adds its own
                // steep derivative along the route.
                Profiles.Clear();
                foreach(var strip in strips){
                    var anchors=new List<(float s,float h)>();
                    foreach(var junction in junctions){float best=float.PositiveInfinity,station=0;
                        for(int i=1;i<strip.p.Length;i++){var q=Closest(junction.p,strip.p[i-1],strip.p[i],out float t);float d=Vector2.Distance(q,junction.p);if(d<best){best=d;station=Mathf.Lerp(strip.s[i-1],strip.s[i],t);}}
                        if(best<.5f)anchors.Add((station,junction.h));
                    }
                    if(anchors.Count>0){
                        for(int i=0;i<strip.h.Length;i++){float lo=float.NegativeInfinity,hi=float.PositiveInfinity;
                            foreach(var anchor in anchors){float reach=.10f*Mathf.Max(0,Mathf.Abs(strip.s[i]-anchor.s)-3);lo=Mathf.Max(lo,anchor.h-reach);hi=Mathf.Min(hi,anchor.h+reach);}
                            Need(lo<=hi+.001f,"Incompatible street landing heights: "+strip.id);strip.h[i]=Mathf.Clamp(strip.h[i],lo,hi);
                        }
                    }
                    // The fade itself changes the longitudinal derivative. Clamp
                    // the completed axis, including strips without a junction.
                    for(int pass=0;pass<100;pass++){
                        for(int i=1;i<strip.h.Length;i++){float d=.10f*(strip.s[i]-strip.s[i-1]);strip.h[i]=Mathf.Clamp(strip.h[i],strip.h[i-1]-d,strip.h[i-1]+d);}
                        for(int i=strip.h.Length-2;i>=0;i--){float d=.10f*(strip.s[i+1]-strip.s[i]);strip.h[i]=Mathf.Clamp(strip.h[i],strip.h[i+1]-d,strip.h[i+1]+d);}
                    }
                    Profiles.Add(new JObject{["id"]=strip.id,["width"]=strip.width,["maximumLongitudinalGrade"]=.10f,["stations"]=new JArray(strip.p.Select((p,i)=>new JObject{["x"]=p.x,["z"]=p.y,["height"]=strip.h[i],["stationFade"]=strip.fade[i]}))});
                }
                foreach(var cell in cells)queries[cell.Key]=cell.Value.GroupBy(e=>e.Item1).Select(g=>new CandidateGroup{strip=g.Key,indices=g.Select(e=>e.Item2).ToArray()}).ToArray();
            }
            static int Cell(float p)=>Mathf.FloorToInt(p/4);
            static Vector2 Closest(Vector2 p,Vector2 a,Vector2 b,out float t){var d=b-a;t=d.sqrMagnitude>1e-8f?Mathf.Clamp01(Vector2.Dot(p-a,d)/d.sqrMagnitude):0;return a+d*t;}
            public bool Near(Vector3 a,Vector3 b,Vector3 c){for(int z=Cell(Mathf.Min(a.z,b.z,c.z));z<=Cell(Mathf.Max(a.z,b.z,c.z));z++)for(int x=Cell(Mathf.Min(a.x,b.x,c.x));x<=Cell(Mathf.Max(a.x,b.x,c.x));x++)if(cells.ContainsKey(new Vector2Int(x,z)))return true;return false;}
            bool ProtectedCore(Vector2 p)
            {
                if(Mathf.Abs(p.x)>74||Mathf.Abs(p.y)>74||parking.Contains(p)||mask.GetPixelBilinear((p.x+80)/160,(p.y+80)/160).r>.001f)return true;
                if(protectedCells.TryGetValue(new Vector2Int(Cell(p.x),Cell(p.y)),out var bases))foreach(var r in bases)if(r.Contains(p))return true;
                return false;
            }
            float PointFade(Vector2 p)
            {
                if(ProtectedCore(p))return 0;
                float Distance(Rect r)=>new Vector2(Mathf.Max(0,Mathf.Max(r.xMin-p.x,p.x-r.xMax)),Mathf.Max(0,Mathf.Max(r.yMin-p.y,p.y-r.yMax))).magnitude;
                float fade=Mathf.SmoothStep(0,1,(74-Mathf.Max(Mathf.Abs(p.x),Mathf.Abs(p.y)))/4);
                fade=Mathf.Min(fade,Mathf.SmoothStep(0,1,Distance(parking)/4));
                if(protectedCells.TryGetValue(new Vector2Int(Cell(p.x),Cell(p.y)),out var bases))foreach(var r in bases)fade=Mathf.Min(fade,Mathf.SmoothStep(0,1,Distance(r)/4));
                float px=Mathf.Clamp((p.x+80)/160*(roadWidth-1),0,roadWidth-1),pz=Mathf.Clamp((p.y+80)/160*(roadHeight-1),0,roadHeight-1);int ix=(int)px,iz=(int)pz,jx=Mathf.Min(ix+1,roadWidth-1),jz=Mathf.Min(iz+1,roadHeight-1);
                float distance=Mathf.Lerp(Mathf.Lerp(roadDistance[iz*roadWidth+ix],roadDistance[iz*roadWidth+jx],px-ix),Mathf.Lerp(roadDistance[jz*roadWidth+ix],roadDistance[jz*roadWidth+jx],px-ix),pz-iz)*160/roadWidth;
                return Mathf.Min(fade,Mathf.SmoothStep(0,1,distance/1.5f));
            }
            public float Height(float x,float z,float original)
            {
                var p=new Vector2(x,z);var key=new Vector2Int(Cell(x),Cell(z));if(!queries.TryGetValue(key,out var candidates))return original;
                if(offsets.TryGetValue(p,out float cached))return original+cached;
                if(ProtectedCore(p))return original;
                float target=original,strength=0,sum=0,weight=0;
                foreach(var group in candidates){
                    var s=group.strip;float nearest=float.PositiveInfinity,h=original,stationFade=1;
                    foreach(int i in group.indices){var q=Closest(p,s.p[i-1],s.p[i],out float t);float d=Vector2.Distance(p,q);if(d<nearest){nearest=d;h=Mathf.Lerp(s.h[i-1],s.h[i],t);stationFade=Mathf.Lerp(s.fade[i-1],s.fade[i],t);}}
                    float edge=Mathf.Max(0,nearest-s.width/2);if(edge>=.55f)continue;
                    float w=1-Mathf.SmoothStep(0,1,edge/.55f);
                    // The entire free paved width uses the absolute axis level.
                    // Only its outer soil shoulder fades toward protected cores.
                    if(edge>0)w=Mathf.Min(w,Mathf.Clamp01(PointFade(p)/Mathf.Max(.00001f,stationFade)));
                    strength=Mathf.Max(strength,w);sum+=h*w;weight+=w;
                }
                if(weight>0)target=sum/weight;
                float delta=(target-original)*strength;offsets[p]=delta;return original+delta;
            }
        }
        struct Vertex { public Vector3 p;public Vector2 uv;public Color c;public Vector3 n; }
        static Mesh Regrade(MeshFilter frame,Mesh source,Bench bench,RoaMeshSurfaceHeight soil,bool ground)
        {
            var v=source.vertices;var u=source.uv;var c=source.colors;var normals=source.normals;var ids=source.triangles;var output=new List<Vector3>();var uv=new List<Vector2>();var colors=new List<Color>();var ns=new List<Vector3>();var indices=new List<int>();var unique=new Dictionary<(Vector3,Vector2,Color,Vector3),int>();
            Vertex At(int i)=>new Vertex{p=frame.transform.TransformPoint(v[i]),uv=u.Length==v.Length?u[i]:Vector2.zero,c=c.Length==v.Length?c[i]:Color.white,n=normals.Length==v.Length?frame.transform.TransformDirection(normals[i]):Vector3.up};
            Vertex Mid(Vertex a,Vertex b)=>new Vertex{p=(a.p+b.p)/2,uv=(a.uv+b.uv)/2,c=(a.c+b.c)/2,n=(a.n+b.n).normalized};
            float Surface(float x,float z){Need(soil.TryHeight(x,z,out float h),"Street bench outside source ground");return bench.Height(x,z,h);}
            void Emit(Vertex a){float datum=ground?a.p.y:SurfaceOriginal(a.p.x,a.p.z);float graded=bench.Height(a.p.x,a.p.z,datum);a.p.y+=graded-datum;if(ground&&Mathf.Abs(graded-datum)>.0001f){const float e=.02f;a.n=new Vector3((Surface(a.p.x-e,a.p.z)-Surface(a.p.x+e,a.p.z))/(2*e),1,(Surface(a.p.x,a.p.z-e)-Surface(a.p.x,a.p.z+e))/(2*e)).normalized;}var local=frame.transform.InverseTransformPoint(a.p);var normal=frame.transform.InverseTransformDirection(a.n);var key=(local,a.uv,a.c,normal);if(!unique.TryGetValue(key,out int index)){index=output.Count;unique.Add(key,index);output.Add(local);uv.Add(a.uv);colors.Add(a.c);ns.Add(normal);}indices.Add(index);}
            float SurfaceOriginal(float x,float z){Need(soil.TryHeight(x,z,out float h),"Street pavement outside saved soil");return h;}
            void Triangle(Vertex a,Vertex b,Vertex d,int depth){if(depth<18&&bench.Near(a.p,b.p,d.p)){float ab=(a.p-b.p).sqrMagnitude,bd=(b.p-d.p).sqrMagnitude,da=(d.p-a.p).sqrMagnitude;if(Mathf.Max(ab,bd,da)>.25f){if(ab>=bd&&ab>=da){var m=Mid(a,b);Triangle(a,m,d,depth+1);Triangle(m,b,d,depth+1);}else if(bd>=da){var m=Mid(b,d);Triangle(a,b,m,depth+1);Triangle(a,m,d,depth+1);}else{var m=Mid(d,a);Triangle(a,b,m,depth+1);Triangle(m,b,d,depth+1);}return;}}Emit(a);Emit(b);Emit(d);}
            for(int i=0;i<ids.Length;i+=3)Triangle(At(ids[i]),At(ids[i+1]),At(ids[i+2]),0);
            var mesh=new Mesh{name=source.name+"_engineered_bench",indexFormat=IndexFormat.UInt32};mesh.SetVertices(output);mesh.SetUVs(0,uv);if(c.Length==v.Length)mesh.SetColors(colors);mesh.SetNormals(ns);mesh.SetTriangles(indices,0);if(!ground)mesh.RecalculateNormals();mesh.RecalculateBounds();return mesh;
        }
        // Native Texture2D assets are already decoded by Unity. Borrow readable
        // source pixels; never decode serialized .asset bytes as a PNG/JPEG.
        internal static Texture2D ReadSavedRoadMask(Texture source,out bool owned)
        {
            owned=false;Need(source!=null,"Saved road mask missing");
            if(source is Texture2D readable&&readable.isReadable)return readable;
            string path=AssetDatabase.GetAssetPath(source),extension=Path.GetExtension(path).ToLowerInvariant();
            Need(!string.IsNullOrEmpty(path)&&(extension==".png"||extension==".jpg"||extension==".jpeg"),"Saved road mask requires a readable native Texture2D or supported encoded image");
            var decoded=new Texture2D(2,2,TextureFormat.RGBA32,false,true);
            try{Need(decoded.LoadImage(File.ReadAllBytes(path)),"Saved road mask image decode failed");owned=true;return decoded;}
            catch{Object.DestroyImmediate(decoded);throw;}
        }
        [MenuItem("Realm of Ashes/Stvor/Grade sidewalk crossfalls (save)")]
        public static void Apply()
        {
            Need(!EditorApplication.isPlayingOrWillChangePlaymode,"Exit Play first");var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();Need(scene.path==CityScene&&!scene.isDirty,"Open clean Stvor scene");Directory.CreateDirectory(Work);
            var location=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<RoaUnityLocationScene>(true)).Single();var markers=location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);var ground=location.GroundRenderer.GetComponent<MeshFilter>();
            var source=location.GetComponent<RoaStreetProfileSource>();if(source==null){source=location.gameObject.AddComponent<RoaStreetProfileSource>();source.Targets=new[]{ground}.Concat(markers.Where(m=>TargetIds.Contains(m.StableObjectId)).SelectMany(m=>m.GetComponentsInChildren<MeshFilter>(true))).Where(f=>f.sharedMesh!=null).ToArray();source.Originals=source.Targets.Select(f=>f.sharedMesh).ToArray();source.Anchors=markers.Where(m=>!TargetIds.Contains(m.StableObjectId)).Select(m=>m.transform).ToArray();source.OriginalPositions=source.Anchors.Select(t=>t.position).ToArray();}
            // World-space mesh assemblies have an artificial origin at (0,0).
            // Restore our previous output before deriving another canonical grade.
            var city=JObject.Parse(File.ReadAllText("../data/locations/sluiceCity.json"));
            var previous=File.Exists(Work+"/saved.json")?JObject.Parse(File.ReadAllText(Work+"/saved.json"))["seatedObjects"].OfType<JObject>().ToDictionary(o=>o.Value<string>("id"),o=>o.Value<float>("dy")):new Dictionary<string,float>();
            for(int i=0;i<source.Anchors.Length;i++){
                var t=source.Anchors[i];if(t==null)continue;string id=t.GetComponent<KromkaPlacedObjectAuthoring>().StableObjectId;
                if(!previous.TryGetValue(id,out float dy)){source.OriginalPositions[i]=t.position;continue;}
                // Only undo our own last placement. Later authored edits belong to
                // the user and must not be reset to a historical city snapshot.
                var expected=source.OriginalPositions[i]+Vector3.up*dy;
                if(Vector3.Distance(t.position,expected)>.001f){source.OriginalPositions[i]=t.position;continue;}
                t.position=source.OriginalPositions[i];var placement=t.GetComponent<RoaTerrainPlacement>();if(placement!=null)placement.GroundOffset-=dy;
                var row=city["objects"].OfType<JObject>().SingleOrDefault(o=>o.Value<string>("id")==id);if(row!=null)row["position"]["y"]=t.position.y;
            }
            if(!AssetDatabase.IsValidFolder(Art))AssetDatabase.CreateFolder("Assets/Art/Kromka","StvorStreetProfiles");string path=Art+"/Geometry.asset";var bundle=AssetDatabase.LoadAssetAtPath<Mesh>(path);if(bundle==null){bundle=new Mesh{name="Stvor street engineering"};AssetDatabase.CreateAsset(bundle,path);}
            // Freeze the canonical sources inside this private bundle.
            for(int i=0;i<source.Originals.Length;i++)if(AssetDatabase.GetAssetPath(source.Originals[i])!=path){var copy=Object.Instantiate(source.Originals[i]);copy.name="Canonical_"+i;AssetDatabase.AddObjectToAsset(copy,bundle);source.Originals[i]=copy;}
            var soil=new RoaMeshSurfaceHeight(source.Originals[0].vertices.Select(ground.transform.TransformPoint).ToArray(),source.Originals[0].triangles);var layout=JObject.Parse(File.ReadAllText("../data/kromka/stvor-infrastructure-layout.json"));var sector=(JObject)JObject.Parse(File.ReadAllText("../data/kromka/sector-surfaces.json"))["profiles"].Single(p=>p.Value<string>("locationId")=="sluiceCity");
            bool ownsMask;var mask=ReadSavedRoadMask(location.GroundRenderer.sharedMaterial.GetTexture("_SurfaceMask"),out ownsMask);
            var protectedBases=new List<Rect>();foreach(var m in markers.Where(m=>!TargetIds.Contains(m.StableObjectId)&&m.BlocksMovement)){foreach(var col in m.GetComponentsInChildren<Collider>(true).Where(c=>c.enabled&&!c.isTrigger&&c.gameObject.activeInHierarchy)){var b=col.bounds;protectedBases.Add(Rect.MinMaxRect(b.min.x-.1f,b.min.z-.1f,b.max.x+.1f,b.max.z+.1f));}}
            try{var bench=new Bench(soil,layout,sector,mask,protectedBases);File.WriteAllText(Work+"/profiles.json",bench.Profiles.ToString());var meshes=new JArray();
                for(int i=0;i<source.Targets.Length;i++){var f=source.Targets[i];var generated=Regrade(f,source.Originals[i],bench,soil,i==0);string name="Engineered_"+i;var asset=AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().FirstOrDefault(m=>m.name==name);if(asset==null){asset=generated;asset.name=name;AssetDatabase.AddObjectToAsset(asset,bundle);}else{EditorUtility.CopySerialized(generated,asset);asset.name=name;Object.DestroyImmediate(generated);EditorUtility.SetDirty(asset);}f.sharedMesh=asset;foreach(var col in f.GetComponents<MeshCollider>())col.sharedMesh=asset;foreach(var floor in f.GetComponents<RoaAuthoredWalkFloor>())floor.Invalidate();meshes.Add(new JObject{["name"]=f.name,["owner"]=f.GetComponentInParent<KromkaPlacedObjectAuthoring>()?.StableObjectId,["vertices"]=asset.vertexCount});}
                var moved=new JArray();for(int i=0;i<source.Anchors.Length;i++){var t=source.Anchors[i];if(t==null||!t.gameObject.activeInHierarchy)continue;var p=source.OriginalPositions[i];if(Mathf.Abs(p.x)<.001f&&Mathf.Abs(p.z)<.001f)continue;var marker=t.GetComponent<KromkaPlacedObjectAuthoring>();var row=city["objects"].OfType<JObject>().SingleOrDefault(o=>o.Value<string>("id")==marker.StableObjectId);if(row?["urbanPlacement"]?.Value<bool?>("active")==false)continue;if(!soil.TryHeight(p.x,p.z,out float h))continue;float delta=bench.Height(p.x,p.z,h)-h;if(Mathf.Abs(delta)<.005f)continue;t.position=p+Vector3.up*delta;var placement=t.GetComponent<RoaTerrainPlacement>();if(placement!=null)placement.GroundOffset=t.position.y;if(row!=null)row["position"]["y"]=t.position.y;moved.Add(new JObject{["id"]=marker.StableObjectId,["dy"]=delta});}
                EditorUtility.SetDirty(source);AssetDatabase.SaveAssets();RoaSectorSurface.Project("sluiceCity",location.GroundRenderer);EditorSceneManager.MarkSceneDirty(scene);Need(EditorSceneManager.SaveScene(scene),"Could not save street profiles");File.WriteAllText("../data/locations/sluiceCity.json",city.ToString()+"\n");File.WriteAllText(Work+"/saved.json",new JObject{["status"]="SAVED_NOT_RUNTIME_ACCEPTED",["meshes"]=meshes,["seatedObjects"]=moved,["changedWalks"]=new JArray(TargetIds),["roadTextureUnchanged"]=true}.ToString());
            }finally{if(ownsMask)Object.DestroyImmediate(mask);}
        }
    }
}
#endif
