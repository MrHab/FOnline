#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;
namespace RealmOfAshes.EditorTools
{
    /// <summary>Road separation is measured from the saved material mask, not an assumed centreline radius.</summary>
    public sealed class RoaStvorRoadsidePavement
    {
        readonly bool[,] forbidden;readonly int size;readonly float pixel;readonly List<Rect>[] clearRows;readonly List<Rect> plots=new List<Rect>(),gateCorridors=new List<Rect>();
        public readonly string MaskPath,MaskSHA256;public readonly float Clearance;
        readonly RoaStvorConformingPavement ground;readonly Func<float,float,float> height;
        readonly Vector2 turningCenter;readonly float turningRadius;
        public RoaStvorRoadsidePavement(Renderer renderer,Func<float,float,float> height,float clearance=.25f,JArray protectedPlots=null,JArray gates=null,JObject turning=null)
        {
            this.height=height;Clearance=clearance;
            foreach(var plot in protectedPlots??new JArray())
            {float x=plot["center"].Value<float>("x"),z=plot["center"].Value<float>("z"),hx=plot.Value<float>("halfX"),hz=plot.Value<float>("halfZ");plots.Add(Rect.MinMaxRect(x-hx,z-hz,x+hx,z+hz));}
            foreach(var gate in gates??new JArray()){var c=gate["corridor"];gateCorridors.Add(Rect.MinMaxRect(c.Value<float>("minX"),c.Value<float>("minZ"),c.Value<float>("maxX"),c.Value<float>("maxZ")));}
            if(turning?.Value<bool?>("solidGeometryForbidden")==true){turningCenter=new Vector2(turning.Value<float>("x"),turning.Value<float>("z"));turningRadius=turning.Value<float>("radius");}
            MaskPath=AssetDatabase.GetAssetPath(renderer.sharedMaterial.GetTexture("_SurfaceMask"));
            if(string.IsNullOrEmpty(MaskPath)||!File.Exists(MaskPath))throw new InvalidOperationException("Actual saved road material mask is missing");
            byte[] source=File.ReadAllBytes(MaskPath);using(var sha=SHA256.Create())MaskSHA256=BitConverter.ToString(sha.ComputeHash(source)).Replace("-","").ToLowerInvariant();
            var texture=new Texture2D(2,2,TextureFormat.RGBA32,false,true);
            try
            {
                if(!texture.LoadImage(source,false)||texture.width!=texture.height)throw new InvalidOperationException("Actual road mask must be a square readable PNG");
                size=texture.width;pixel=160f/(size-1);var raw=texture.GetPixels32();forbidden=new bool[size,size];
                int dilation=Mathf.CeilToInt((clearance+pixel*.5f)/pixel);
                for(int z=0;z<size;z++)for(int x=0;x<size;x++)if(raw[z*size+x].r>1)
                    for(int dz=-dilation;dz<=dilation;dz++)for(int dx=-dilation;dx<=dilation;dx++)
                    {float rx=Mathf.Max(0,Mathf.Abs(dx)-1)*pixel,rz=Mathf.Max(0,Mathf.Abs(dz)-1)*pixel;if(rx*rx+rz*rz>Mathf.Pow(clearance+pixel*.5f,2))continue;int u=x+dx,v=z+dz;if(u>=0&&u<size&&v>=0&&v<size)forbidden[u,v]=true;}
            }
            finally{Object.DestroyImmediate(texture);}
            clearRows=new List<Rect>[size];
            for(int z=0;z<size;z++)
            {
                clearRows[z]=new List<Rect>();int begin=-1;
                for(int x=0;x<=size;x++)
                {
                    bool clear=x<size&&!forbidden[x,z];if(clear&&begin<0)begin=x;
                    if(!clear&&begin>=0){clearRows[z].Add(Rect.MinMaxRect(Mathf.Max(-76,(begin-.5f)*pixel-80),Mathf.Max(-76,(z-.5f)*pixel-80),Mathf.Min(76,(x-.5f)*pixel-80),Mathf.Min(76,(z+.5f)*pixel-80)));begin=-1;}
                }
            }
            var mesh=renderer.GetComponent<MeshFilter>()??throw new InvalidOperationException("Saved ground mesh is missing");
            ground=new RoaStvorConformingPavement(mesh.sharedMesh,mesh.transform);
        }
        int Cell(float value)=>Mathf.Clamp(Mathf.FloorToInt((value+80)/pixel+.5f),0,size-1);
        static float Cross(Vector3 a,Vector3 b,Vector3 c)=>(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
        static List<Vector3> Cut(List<Vector3> input,Func<Vector3,float> side)
        {
            var output=new List<Vector3>();if(input.Count==0)return output;Vector3 previous=input[input.Count-1];float pd=side(previous);
            foreach(var current in input){float cd=side(current);if((pd>=0)!=(cd>=0))output.Add(Vector3.LerpUnclamped(previous,current,pd/(pd-cd)));if(cd>=0)output.Add(current);previous=current;pd=cd;}return output;
        }
        static List<Vector3> Clip(List<Vector3> input,Rect r)
        {
            input=Cut(input,p=>p.x-r.xMin);input=Cut(input,p=>r.xMax-p.x);input=Cut(input,p=>p.z-r.yMin);input=Cut(input,p=>r.yMax-p.z);
            // Store exact source texel boundaries, rather than a rounded lerp
            // just outside the clear cell that would look like a native leak.
            for(int i=0;i<input.Count;i++){var p=input[i];p.x=Mathf.Clamp(p.x,r.xMin,r.xMax);p.z=Mathf.Clamp(p.z,r.yMin,r.yMax);input[i]=p;}return input;
        }
        public bool ClearPolygon(IReadOnlyList<Vector3> polygon)
        {
            float low=polygon.Min(p=>p.z),high=polygon.Max(p=>p.z),lx=polygon.Min(p=>p.x),hx=polygon.Max(p=>p.x);
            for(int z=Cell(low);z<=Cell(high);z++)for(int x=Cell(lx);x<=Cell(hx);x++)if(forbidden[x,z])
            {
                var r=Rect.MinMaxRect((x-.5f)*pixel-80,(z-.5f)*pixel-80,(x+.5f)*pixel-80,(z+.5f)*pixel-80);
                var p=Clip(polygon.ToList(),r);if(p.Count<3)continue;
                for(int i=1;i<p.Count-1;i++)if(Mathf.Abs(Cross(p[0],p[i],p[i+1]))>1e-8f)return false;
            }
            return true;
        }
        void EmitOutside(Vector3 a,Vector3 b,Vector3 c,RoaStvorInfrastructureGeometry.Builder builder,Material material)
        {
            var triangle=new List<Vector3>{a,b,c};float lx=Mathf.Min(a.x,b.x,c.x),hx=Mathf.Max(a.x,b.x,c.x);
            for(int z=Cell(Mathf.Min(a.z,b.z,c.z));z<=Cell(Mathf.Max(a.z,b.z,c.z));z++)foreach(var rect in clearRows[z])
            {
                if(rect.width<=0||rect.height<=0||rect.xMax<lx||rect.xMin>hx)continue;var p=Clip(triangle,rect);
                for(int i=1;i<p.Count-1;i++)if(Mathf.Abs(Cross(p[0],p[i],p[i+1]))>1e-8f)builder.WorldTriangle(p[0],p[i],p[i+1],material);
            }
        }
        static Vector3 P(JToken p)=>new Vector3(p.Value<float>("x"),0,p.Value<float>("z"));
        public void GroundRoute(GameObject root,JObject route,RoaStvorInfrastructureGeometry.Materials m,Action<Object> save)
        {
            var builder=new RoaStvorInfrastructureGeometry.Builder(root,save);
            foreach(JObject segment in route["segments"])
            {
                float width=segment.Value<float?>("width")??route.Value<float>("width");var center=RoaStvorConformingPavement.Clean(segment["points"].Select(P).ToArray());
                var left=RoaStvorConformingPavement.Offset(center,width/2);var right=RoaStvorConformingPavement.Offset(center,-width/2);
                for(int i=1;i<center.Count;i++)ground.Clip(new[]{left[i-1],left[i],right[i],right[i-1]},.035f,(a,b,c)=>EmitOutside(a,b,c,builder,m.concrete));
            }
            foreach(var go in builder.Flush())go.AddComponent<RoaAuthoredWalkFloor>();
        }
        sealed class CellData { public float start,end,top,soilBottom;public int level;public bool landing,abutment;public Vector3[] footprint; }
        public JObject Stairwalk(GameObject root,JObject route,RoaStvorInfrastructureGeometry.Materials m,Action<Object> save)
        {
            var engineering=(JObject)route["engineering"];float width=route.Value<float>("width"),rise=engineering.Value<float>("rise"),tread=engineering.Value<float>("tread"),landing=engineering.Value<float>("landingLength");
            var points=route["segments"][0]["points"].Select(P).ToArray();var stations=new float[points.Length];for(int i=1;i<points.Length;i++)stations[i]=stations[i-1]+Vector3.Distance(points[i],points[i-1]);float length=stations[stations.Length-1];
            Vector3 At(float station){int i=1;while(i<stations.Length-1&&stations[i]<station)i++;return Vector3.Lerp(points[i-1],points[i],(station-stations[i-1])/(stations[i]-stations[i-1]));}
            Vector3 Normal(float station){var tangent=At(Mathf.Min(length,station+.02f))-At(Mathf.Max(0,station-.02f));return new Vector3(-tangent.z,0,tangent.x).normalized;}
            Vector3[] Footprint(float a,float c,float extra=0){var p=At(a);var q=At(c);var na=Normal(a)*(width/2+extra);var nc=Normal(c)*(width/2+extra);return new[]{p+na,q+nc,q-nc,p-na};}
            var cells=new List<CellData>();int index=0;float cursor=0;
            while(cursor<length-.001f)
            {
                bool abutment=index==0||cursor>=length-landing-.001f,isLanding=abutment||index%11==10;float end=index==0?landing:cursor>=length-landing-.001f?length:Mathf.Min(length-landing,cursor+(isLanding?landing:tread));var polygon=Footprint(cursor,end);var cell=new CellData{start=cursor,end=end,landing=isLanding,abutment=abutment,footprint=polygon};
                if(!ClearPolygon(Footprint(cursor,end,.13f)))throw new InvalidOperationException("Engineering stair/rail/support enters the actual road mask at station "+cursor);
                foreach(var plot in plots)
                {var intersection=Clip(Footprint(cursor,end,.13f).ToList(),plot);if(intersection.Count>=3&&Enumerable.Range(1,intersection.Count-2).Any(j=>Mathf.Abs(Cross(intersection[0],intersection[j],intersection[j+1]))>1e-8f))throw new InvalidOperationException("Engineering stairwalk occupies a protected plot at station "+cursor);}
                float highest=float.NegativeInfinity,lowest=float.PositiveInfinity;ground.Clip(polygon.Select(v=>new Vector2(v.x,v.z)).ToArray(),0,(a,b,c)=>{highest=Mathf.Max(highest,a.y,b.y,c.y);lowest=Mathf.Min(lowest,a.y,b.y,c.y);});
                foreach(var p in polygon){float h=height(p.x,p.z);highest=Mathf.Max(highest,h);lowest=Mathf.Min(lowest,h);}
                if(float.IsInfinity(highest))throw new InvalidOperationException("Stairwalk has no actual bank support");cell.level=Mathf.CeilToInt((highest+.20f)/rise);cells.Add(cell);cursor=end;index++;
                cell.soilBottom=lowest-.12f;
            }
            // Integer levels give .14 m risers. A landing is one indivisible
            // 1.8 m floor cell; no interpolation can turn it into a steep ramp.
            for(int i=1;i<cells.Count;i++)cells[i].level=Mathf.Max(cells[i].level,cells[i-1].level-(cells[i].landing?0:1));
            for(int i=cells.Count-2;i>=0;i--)cells[i].level=Mathf.Max(cells[i].level,cells[i+1].level-(cells[i+1].landing?0:1));
            var floor=new RoaStvorInfrastructureGeometry.Builder(root,save);var structure=new RoaStvorInfrastructureGeometry.Builder(root,save);var report=new JArray();float maxSupport=0;
            for(int i=0;i<cells.Count;i++)
            {
                var cell=cells[i];cell.top=cell.level*rise;
                Vector3 FloorPoint(Vector3 p)
                {
                    if(!cell.abutment)return new Vector3(p.x,cell.top,p.z);
                    Vector3 a=At(cell.start),c=At(cell.end),d=c-a;float t=Mathf.Clamp01(Vector3.Dot(new Vector3(p.x,0,p.z)-a,d)/d.sqrMagnitude);if(i==cells.Count-1)t=1-t;
                    p.y=Mathf.Lerp(height(p.x,p.z)+.035f,cell.top,t);return p;
                }
                var polygon=cell.footprint.Select(FloorPoint).ToArray();
                if(cell.abutment)ground.Clip(cell.footprint.Select(p=>new Vector2(p.x,p.z)).ToArray(),0,(a,b,c)=>floor.WorldTriangle(FloorPoint(a),FloorPoint(b),FloorPoint(c),m.concrete));
                else floor.WorldQuad(polygon[0],polygon[1],polygon[2],polygon[3],m.concrete);
                for(int edge=0;edge<4;edge++){var a=polygon[edge];var c=polygon[(edge+1)%4];structure.WorldQuad(a-Vector3.up*.16f,c-Vector3.up*.16f,c,a,m.darkConcrete);}
                float mid=(cell.start+cell.end)/2;var center=At(mid);var normal=Normal(mid);var tangent=Vector3.Cross(normal,Vector3.up);
                // Filled retaining volume, with no opening below the deck.
                // Visual walls do not export an XZ barrier underneath its top.
                for(int edge=0;edge<4;edge++)
                {
                    Vector3 a=polygon[edge]-Vector3.up*.16f,c=polygon[(edge+1)%4]-Vector3.up*.16f,lowA=new Vector3(a.x,cell.soilBottom,a.z),lowC=new Vector3(c.x,cell.soilBottom,c.z);
                    structure.WorldQuad(lowA,lowC,c,a,m.darkConcrete);maxSupport=Mathf.Max(maxSupport,a.y-cell.soilBottom,c.y-cell.soilBottom);
                }
                foreach(float side in new[]{-1f,1f})
                {
                    // Small posts and the continuous rails remain outside the
                    // 2.4 m walking band; they never project into carriageway.
                    if(!cell.abutment&&(i%6==0||cell.landing)){Vector3 post=center+normal*side*(width/2+.045f);post.y=cell.top+.55f;bool blocking=!gateCorridors.Any(g=>g.Overlaps(Rect.MinMaxRect(post.x-.05f,post.z-.05f,post.x+.05f,post.z+.05f)))&&(turningRadius<=0||Vector2.Distance(new Vector2(post.x,post.z),turningCenter)>=turningRadius+.05f);structure.WorldBox("Stairwalk safety post",post,new Vector3(.07f,1.1f,.07f),Vector3.right,m.metal,blocking,.005f);}
                    if(!cell.abutment){Vector3 ra=At(cell.start)+Normal(cell.start)*side*(width/2+.045f),rc=At(cell.end)+Normal(cell.end)*side*(width/2+.045f);ra.y=rc.y=cell.top+1.1f;structure.WorldBeam(ra,rc,.035f,m.metal);ra.y=rc.y=cell.top+.55f;structure.WorldBeam(ra,rc,.025f,m.metal);}
                }
                report.Add(new JObject{{"from",cell.start},{"to",cell.end},{"top",cell.top},{"landing",cell.landing},{"abutment",cell.abutment},{"soilBottom",cell.soilBottom},{"footprint",new JArray(polygon.Select(p=>new JObject{{"x",p.x},{"y",p.y},{"z",p.z}}))},{"riseFromPrevious",i==0?0:cell.top-cells[i-1].top}});
            }
            foreach(var go in floor.Flush())go.AddComponent<RoaAuthoredWalkFloor>();structure.Flush();
            return new JObject{{"construction","bank-supported-stairwalk"},{"rootTag","stvor-engineered-roadside-walkway"},{"width",width},{"rise",rise},{"tread",tread},{"landingLength",landing},{"railHeight",1.1f},{"maximumSupportHeight",maxSupport},{"cells",report}};
        }
        public JObject VerifySaved(IEnumerable<GameObject> roots,JObject construction)
        {
            var reports=new JArray();GameObject engineeringRoot=null;
            foreach(var root in roots)
            {
                int triangles=0;
                foreach(var filter in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if(filter.sharedMesh==null)continue;var vertices=filter.sharedMesh.vertices;var indices=filter.sharedMesh.triangles;
                    for(int i=0;i<indices.Length;i+=3)
                    {
                        var triangle=new[]{filter.transform.TransformPoint(vertices[indices[i]]),filter.transform.TransformPoint(vertices[indices[i+1]]),filter.transform.TransformPoint(vertices[indices[i+2]])};
                        if(!ClearPolygon(triangle))throw new InvalidOperationException("Saved native rendered geometry enters actual road mask: "+root.name);
                        triangles++;
                    }
                }
                foreach(var collider in root.GetComponentsInChildren<Collider>(true))
                {
                    if(!collider.enabled||collider.isTrigger)continue;
                    if(collider.name!="Stairwalk safety post")throw new InvalidOperationException("Support/floor created an XZ blocking volume below the walkway: "+collider.name);
                    var bounds=collider.bounds;var min=bounds.min;var max=bounds.max;
                    if(!ClearPolygon(new[]{new Vector3(min.x,0,min.z),new Vector3(max.x,0,min.z),new Vector3(max.x,0,max.z),new Vector3(min.x,0,max.z)}))throw new InvalidOperationException("Saved safety post enters carriageway");
                }
                if(root.name=="stvor_infra_walk_northeast")engineeringRoot=root;
                reports.Add(new JObject{{"id",root.name},{"nativeRenderedTrianglesOutsideMask",triangles},{"overlap",0}});
            }
            if(engineeringRoot==null||construction==null)throw new InvalidOperationException("Saved supported walkway evidence missing");
            var surfaces=engineeringRoot.GetComponentsInChildren<RoaAuthoredWalkFloor>(true).Select(f=>
            {var mesh=f.GetComponent<MeshFilter>().sharedMesh;return new RoaMeshSurfaceHeight(mesh.vertices.Select(f.transform.TransformPoint).ToArray(),mesh.triangles);}).ToArray();
            var actualVertices=engineeringRoot.GetComponentsInChildren<MeshFilter>(true).SelectMany(f=>f.sharedMesh.vertices.Select(f.transform.TransformPoint)).ToArray();
            bool ActualVertex(Vector3 p)=>actualVertices.Any(v=>(v-p).sqrMagnitude<.000004f);
            float previous=0,maxRise=0,minSupportEmbed=float.PositiveInfinity;int checkedCells=0,landings=0;bool previousAbutment=true;
            foreach(JObject cell in construction["cells"])
            {
                var polygon=cell["footprint"].Select(p=>new Vector3(p.Value<float>("x"),p.Value<float>("y"),p.Value<float>("z"))).ToArray();
                Vector3 center=(polygon[0]+polygon[1]+polygon[2]+polygon[3])/4;float actual=float.NegativeInfinity;
                foreach(var surface in surfaces)if(surface.TryHeight(center.x,center.z,out float h))actual=Mathf.Max(actual,h);
                bool abutment=cell.Value<bool>("abutment");if(float.IsInfinity(actual)||(!abutment&&Mathf.Abs(actual-cell.Value<float>("top"))>.002f))throw new InvalidOperationException("Saved actual tread/landing does not match its construction");
                if(!abutment&&!previousAbutment){maxRise=Mathf.Max(maxRise,Mathf.Abs(actual-previous));if(maxRise>.141f)throw new InvalidOperationException("Saved native riser exceeds .14 m");}
                foreach(var p in polygon)
                {
                    var low=new Vector3(p.x,cell.Value<float>("soilBottom"),p.z);
                    if(!ActualVertex(low))throw new InvalidOperationException("Actual saved retaining footing vertex missing");
                    float embed=height(p.x,p.z)-low.y;minSupportEmbed=Mathf.Min(minSupportEmbed,embed);if(embed<.119f)throw new InvalidOperationException("Saved retaining volume is not seated in the actual bank");
                }
                if(cell.Value<bool>("landing")&&!abutment){if(cell.Value<float>("to")-cell.Value<float>("from")<1.799f)throw new InvalidOperationException("Native landing is shorter than 1.8 m");landings++;}
                previous=actual;previousAbutment=abutment;checkedCells++;
            }
            return new JObject{{"status","PASS_NATIVE_GEOMETRY_NOT_MOVEMENT"},{"maskPath",MaskPath},{"maskSHA256",MaskSHA256},{"minimumMaskClearance",Clearance},{"roots",reports},{"nativeTreadsAndLandings",checkedCells},{"landings",landings},{"maximumActualRiser",maxRise},{"minimumActualFootingEmbed",minSupportEmbed},{"supportBlockingVolumes",0}};
        }
    }
}
#endif
