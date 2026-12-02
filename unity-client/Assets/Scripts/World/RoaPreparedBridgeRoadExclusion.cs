using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealmOfAshes.World
{
    /// <summary>
    /// Reads the current native bridge's visible, walkable upper faces. Excludes
    /// road decoration only when its actual elevation coincides with that deck.
    /// A lower road passing underneath a bridge remains a separate surface.
    /// Never changes the bridge, its collider, the terrain or authoritative data.
    /// </summary>
    public sealed class RoaPreparedBridgeRoadExclusion
    {
        public const float DefaultGuardMetres = .01f;
        public const float DefaultHeightTolerance = .10f;
        private const float CellSize = 8f;
        private readonly List<Face> _faces = new List<Face>();
        private readonly Dictionary<Vector2Int,List<int>> _cells = new Dictionary<Vector2Int,List<int>>();
        private readonly List<Face> _water = new List<Face>();
        private readonly Dictionary<Vector2Int,List<int>> _waterCells = new Dictionary<Vector2Int,List<int>>();
        public int TriangleCount => _faces.Count;
        public int DeckCount { get; private set; }

        private sealed class Face
        {
            public string owner;
            public Vector3 a,b,c;
            public Vector2[] footprint;
            public Rect bounds;
            public double denominator;
            public Dictionary<float,Vector2[]> expandedByGuard;
            public Dictionary<float,WetPiece[]> wetByGuard;
            public int wetRevision;
            public float Height(float x,float z)
            {
                double u = Turn(new Vector2(b.x,b.z),new Vector2(c.x,c.z),new Vector2(x,z))/denominator;
                double v = Turn(new Vector2(c.x,c.z),new Vector2(a.x,a.z),new Vector2(x,z))/denominator;
                return (float)(u*a.y+v*b.y+(1-u-v)*c.y);
            }
        }
        private sealed class WetPiece
        {
            public int water,minX,maxX,minZ,maxZ;
            public Vector2[] polygon;
        }

        public static RoaPreparedBridgeRoadExclusion Collect(Transform owner,Transform frame,Func<string,bool> includeDeck=null)
        {
            var result = new RoaPreparedBridgeRoadExclusion();
            if(owner == null || frame == null) return result;
            var location = owner.GetComponent<RoaUnityLocationScene>();
            var profile = location != null ? RoaSectorSurface.Find(location.LocationId) : null;
            if(profile?.bridges == null) return result;
            var current = new HashSet<string>();
            foreach(var bridge in profile.bridges)
                if(bridge != null && bridge.style != "railViaduct" && (includeDeck==null || includeDeck(bridge.id))) current.Add("SectorBridge_"+bridge.id);
            if(current.Count==0)return result;
            foreach(var filter in owner.GetComponentsInChildren<MeshFilter>(true))
            {
                if((filter.name=="SectorWater" || filter.name=="SectorWater_DamFaceJoin") && filter.gameObject.activeInHierarchy)
                {
                    var waterRenderer=filter.GetComponent<Renderer>();var waterMesh=filter.sharedMesh;
                    if(waterRenderer!=null&&waterRenderer.enabled&&waterMesh!=null)
                    {
                        if(!waterMesh.isReadable)throw new InvalidOperationException("Unreadable prepared water: "+filter.name);
                        var waterFrame=frame.worldToLocalMatrix*filter.transform.localToWorldMatrix;
                        var waterVertices=waterMesh.vertices;for(int i=0;i<waterVertices.Length;i++)waterVertices[i]=waterFrame.MultiplyPoint3x4(waterVertices[i]);
                        var waterIndices=waterMesh.triangles;
                        for(int i=0;i<waterIndices.Length;i+=3)result.AddWaterFace(filter.name,waterVertices[waterIndices[i]],waterVertices[waterIndices[i+1]],waterVertices[waterIndices[i+2]]);
                    }
                    continue;
                }
                if(!current.Contains(filter.name) || !filter.gameObject.activeInHierarchy) continue;
                var renderer = filter.GetComponent<Renderer>();
                var collider = filter.GetComponent<MeshCollider>();
                var mesh = filter.sharedMesh;
                if(renderer == null || !renderer.enabled || mesh == null) continue;
                // A decorative prop named like a bridge is not a movement deck.
                if(collider == null || !collider.enabled || collider.isTrigger || collider.sharedMesh != mesh)
                    throw new InvalidOperationException("Prepared bridge deck needs its real matching collider: "+filter.name);
                if(!mesh.isReadable) throw new InvalidOperationException("Unreadable prepared bridge: "+filter.name);
                var matrix = frame.worldToLocalMatrix*filter.transform.localToWorldMatrix;
                var source = mesh.vertices;
                for(int i=0;i<source.Length;i++) source[i] = matrix.MultiplyPoint3x4(source[i]);
                int previous = result.TriangleCount;
                int[] indices = mesh.triangles;
                for(int i=0;i<indices.Length;i+=3)
                    result.AddTopFace(filter.name,source[indices[i]],source[indices[i+1]],source[indices[i+2]]);
                if(result.TriangleCount > previous) result.DeckCount++;
            }
            return result;
        }

        // Public geometry input supports real producer probes without a scene,
        // and remains separate from Collect's strict saved-object provenance.
        public void AddTopFace(string owner,Vector3 a,Vector3 b,Vector3 c)
        {
            Vector3 normal = Vector3.Cross(b-a,c-a);
            float length = normal.magnitude;
            if(length <= 1e-10f || normal.y < Mathf.Cos(50*Mathf.Deg2Rad)*length) return;
            AddFace(owner,a,b,c,_faces,_cells);
        }
        public void AddWaterFace(string owner,Vector3 a,Vector3 b,Vector3 c)=>AddFace(owner,a,b,c,_water,_waterCells);
        private static void AddFace(string owner,Vector3 a,Vector3 b,Vector3 c,List<Face> faces,Dictionary<Vector2Int,List<int>> cells)
        {
            var pa = new Vector2(a.x,a.z); var pb = new Vector2(b.x,b.z); var pc = new Vector2(c.x,c.z);
            double denominator = Turn(pa,pb,pc);
            if(Math.Abs(denominator) < 1e-12) return;
            var face = new Face {owner=owner,a=a,b=b,c=c,denominator=denominator,
                footprint=denominator>0?new[]{pa,pb,pc}:new[]{pa,pc,pb},
                bounds=Rect.MinMaxRect(Mathf.Min(a.x,b.x,c.x),Mathf.Min(a.z,b.z,c.z),Mathf.Max(a.x,b.x,c.x),Mathf.Max(a.z,b.z,c.z))};
            int index = faces.Count; faces.Add(face);
            for(int z=Cell(face.bounds.yMin);z<=Cell(face.bounds.yMax);z++)
            for(int x=Cell(face.bounds.xMin);x<=Cell(face.bounds.xMax);x++)
            {
                var key = new Vector2Int(x,z);
                if(!cells.TryGetValue(key,out var values)) cells.Add(key,values=new List<int>());
                values.Add(index);
            }
        }

        /// <summary>Exact planar prerequisite for Contains, without querying the ground.</summary>
        public bool ContainsFootprint(float x,float z)
        {
            if(!_cells.TryGetValue(new Vector2Int(Cell(x),Cell(z)),out var values))return false;
            var at=new Vector2(x,z);
            foreach(int index in values)
            {
                var face=_faces[index];var t=face.footprint;
                if(x<face.bounds.xMin||x>face.bounds.xMax||z<face.bounds.yMin||z>face.bounds.yMax)continue;
                if(Turn(t[0],t[1],at)>=0&&Turn(t[1],t[2],at)>=0&&Turn(t[2],t[0],at)>=0)return true;
            }
            return false;
        }
        /// <summary>Exact footprint and coincident elevation, for ground paint.</summary>
        public bool Contains(float x,float surfaceY,float z,float heightTolerance=DefaultHeightTolerance)
        {
            Validate(0,heightTolerance);
            if(!_cells.TryGetValue(new Vector2Int(Cell(x),Cell(z)),out var values)) return false;
            var at = new Vector2(x,z);
            foreach(int index in values)
            {
                var face = _faces[index]; var t = face.footprint;
                if(x<face.bounds.xMin || x>face.bounds.xMax || z<face.bounds.yMin || z>face.bounds.yMax) continue;
                if(Turn(t[0],t[1],at)<0 || Turn(t[1],t[2],at)<0 || Turn(t[2],t[0],at)<0) continue;
                if(Mathf.Abs(surfaceY-face.Height(x,z))<=heightTolerance || IsSubmerged(x,surfaceY,z)) return true;
            }
            return false;
        }

        private bool IsSubmerged(float x,float y,float z)
        {
            if(!_waterCells.TryGetValue(new Vector2Int(Cell(x),Cell(z)),out var rows))return false;
            var at=new Vector2(x,z);
            foreach(int id in rows){var face=_water[id];var t=face.footprint;if(Turn(t[0],t[1],at)>=0&&Turn(t[1],t[2],at)>=0&&Turn(t[2],t[0],at)>=0&&face.Height(x,z)>y+.02f)return true;}
            return false;
        }

        /// <summary>
        /// Exact deck polygons coincident with ONE visible ground triangle.
        /// This does not use water or the submerged-road exception. Apply cuts
        /// to that triangle only; a materially lower underpass is retained.
        /// Both input and returned convex CCW polygons use Collect's frame.
        /// </summary>
        public Vector2[][] CoplanarGroundCutTrianglesForFace(Vector3 a,Vector3 b,Vector3 c,
            float guardMetres=0,float heightTolerance=.12f)
        {
            Validate(guardMetres,heightTolerance);
            if(guardMetres>.005f||heightTolerance>.12f)throw new ArgumentOutOfRangeException("Ground cut exceeds its reviewed visual envelope");
            var output=new List<Vector2[]>();var pa=new Vector2(a.x,a.z);var pb=new Vector2(b.x,b.z);var pc=new Vector2(c.x,c.z);
            double denominator=Turn(pa,pb,pc);if(Math.Abs(denominator)<1e-12)return output.ToArray();
            double GroundHeight(Vector2 at)
            {double u=Turn(pb,pc,at)/denominator,v=Turn(pc,pa,at)/denominator;return u*a.y+v*b.y+(1-u-v)*c.y;}
            float minX=Mathf.Min(a.x,b.x,c.x),maxX=Mathf.Max(a.x,b.x,c.x),minZ=Mathf.Min(a.z,b.z,c.z),maxZ=Mathf.Max(a.z,b.z,c.z);
            // Expanded uses a circumscribed 16-gon. Its conservative radius is
            // needed only by the broad phase; the actual triangle defines cuts.
            float padding=guardMetres==0?0:guardMetres/Mathf.Cos(Mathf.PI/16);
            var candidates=new HashSet<int>();
            for(int z=Cell(minZ-padding);z<=Cell(maxZ+padding);z++)
            for(int x=Cell(minX-padding);x<=Cell(maxX+padding);x++)
                if(_cells.TryGetValue(new Vector2Int(x,z),out var values))foreach(int id in values)candidates.Add(id);
            var ordered=new List<int>(candidates);ordered.Sort();
            foreach(int id in ordered)
            {
                var face=_faces[id];if(face.bounds.xMax+padding<minX||face.bounds.xMin-padding>maxX||face.bounds.yMax+padding<minZ||face.bounds.yMin-padding>maxZ)continue;
                var polygon=new List<Vector2>(ExpandedFace(face,guardMetres));
                polygon=Clip(polygon,p=>heightTolerance-(GroundHeight(p)-face.Height(p.x,p.y)));
                polygon=Clip(polygon,p=>heightTolerance+(GroundHeight(p)-face.Height(p.x,p.y)));
                if(polygon.Count>=3)output.Add(polygon.ToArray());
            }
            return output.ToArray();
        }

        /// <summary>Frozen literal upper-face geometry binding; excludes water and mutable caches.</summary>
        public string CoplanarDeckDigest()
        {
            using(var stream=new System.IO.MemoryStream())
            {
                using(var writer=new System.IO.BinaryWriter(stream,System.Text.Encoding.UTF8,true))
                {
                    writer.Write("roa.coplanarBridgeDecks.v1");writer.Write(_faces.Count);
                    foreach(var face in _faces){writer.Write(face.owner??string.Empty);foreach(var vertex in new[]{face.a,face.b,face.c}){writer.Write(vertex.x);writer.Write(vertex.y);writer.Write(vertex.z);}}
                }
                using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();
            }
        }

        /// <summary>
        /// Convex CCW cuts for ONE actual decorative road triangle in the same
        /// native frame. Apply these cuts to that triangle only: aggregating
        /// them globally would incorrectly delete a road below another deck.
        /// Height clipping follows both actual affine planes, not a midpoint.
        /// </summary>
        public Vector2[][] RoadCutTrianglesForFace(Vector3 a,Vector3 b,Vector3 c,
            float guardMetres=DefaultGuardMetres,float heightTolerance=DefaultHeightTolerance)
        {
            Validate(guardMetres,heightTolerance);
            var output = new List<Vector2[]>();
            var pa = new Vector2(a.x,a.z); var pb = new Vector2(b.x,b.z); var pc = new Vector2(c.x,c.z);
            double denominator = Turn(pa,pb,pc);
            if(Math.Abs(denominator)<1e-12) return output.ToArray();
            double Height(Vector2 at)
            {
                double u=Turn(pb,pc,at)/denominator,v=Turn(pc,pa,at)/denominator;
                return u*a.y+v*b.y+(1-u-v)*c.y;
            }
            var candidates = new HashSet<int>();
            float minX=Mathf.Min(a.x,b.x,c.x),maxX=Mathf.Max(a.x,b.x,c.x),minZ=Mathf.Min(a.z,b.z,c.z),maxZ=Mathf.Max(a.z,b.z,c.z);
            for(int z=Cell(minZ-guardMetres);z<=Cell(maxZ+guardMetres);z++)
            for(int x=Cell(minX-guardMetres);x<=Cell(maxX+guardMetres);x++)
                if(_cells.TryGetValue(new Vector2Int(x,z),out var values)) foreach(int id in values) candidates.Add(id);
            var ordered = new List<int>(candidates); ordered.Sort();
            foreach(int id in ordered)
            {
                var face = _faces[id];
                if(face.bounds.xMax+guardMetres<minX || face.bounds.xMin-guardMetres>maxX
                    || face.bounds.yMax+guardMetres<minZ || face.bounds.yMin-guardMetres>maxZ) continue;
                var polygon = new List<Vector2>(ExpandedFace(face,guardMetres));
                polygon = Clip(polygon,p=>heightTolerance-(Height(p)-face.Height(p.x,p.y)));
                polygon = Clip(polygon,p=>heightTolerance+(Height(p)-face.Height(p.x,p.y)));
                if(polygon.Count>=3) output.Add(polygon.ToArray());
                // A road painted on the submerged bed is not a lower dry
                // underpass. Remove that decoration too, using actual water
                // triangles and elevation, never a source-water bounding box.
                int waterMinZ=Cell(Mathf.Max(minZ,face.bounds.yMin)-guardMetres),waterMaxZ=Cell(Mathf.Min(maxZ,face.bounds.yMax)+guardMetres);
                int waterMinX=Cell(Mathf.Max(minX,face.bounds.xMin)-guardMetres),waterMaxX=Cell(Mathf.Min(maxX,face.bounds.xMax)+guardMetres);
                foreach(var piece in WetPieces(face,guardMetres))
                {
                    // AddFace indexes every cell of a water face's bounds.
                    // Integer rectangle overlap is exactly the old union's membership.
                    if(waterMinX>waterMaxX||waterMinZ>waterMaxZ||piece.maxX<waterMinX||piece.minX>waterMaxX||piece.maxZ<waterMinZ||piece.minZ>waterMaxZ)continue;
                    var wet=_water[piece.water];var wetPolygon=new List<Vector2>(piece.polygon);
                    wetPolygon=Clip(wetPolygon,p=>wet.Height(p.x,p.y)-Height(p)-.02f);
                    if(wetPolygon.Count>=3)output.Add(wetPolygon.ToArray());
                }
            }
            return output.ToArray();
        }

        // Collect snapshots are immutable. Cache only the road-independent
        // polygons; every road face still applies its original height clipping.
        private static Vector2[] ExpandedFace(Face face,float guard)
        {
            if(face.expandedByGuard==null)face.expandedByGuard=new Dictionary<float,Vector2[]>();
            if(!face.expandedByGuard.TryGetValue(guard,out var polygon))
            {polygon=Expanded(face.footprint,guard).ToArray();face.expandedByGuard.Add(guard,polygon);}
            return polygon;
        }
        private WetPiece[] WetPieces(Face face,float guard)
        {
            if(face.wetRevision!=_water.Count){face.wetByGuard=null;face.wetRevision=_water.Count;}
            if(face.wetByGuard==null)face.wetByGuard=new Dictionary<float,WetPiece[]>();
            if(face.wetByGuard.TryGetValue(guard,out var saved))return saved;
            var candidates=new HashSet<int>();
            for(int z=Cell(face.bounds.yMin-guard);z<=Cell(face.bounds.yMax+guard);z++)
            for(int x=Cell(face.bounds.xMin-guard);x<=Cell(face.bounds.xMax+guard);x++)
                if(_waterCells.TryGetValue(new Vector2Int(x,z),out var values))foreach(int id in values)candidates.Add(id);
            var ordered=new List<int>(candidates);ordered.Sort();var pieces=new List<WetPiece>();
            foreach(int waterId in ordered)
            {
                var wet=_water[waterId];var polygon=new List<Vector2>(ExpandedFace(face,guard));
                for(int edge=0;edge<3&&polygon.Count>0;edge++)
                {
                    var u=wet.footprint[edge];var v=wet.footprint[(edge+1)%3];
                    polygon=Clip(polygon,p=>Turn(u,v,p));
                }
                // Clip(empty) is empty for every road plane; omit only that exact case.
                if(polygon.Count==0)continue;
                pieces.Add(new WetPiece{water=waterId,polygon=polygon.ToArray(),minX=Cell(wet.bounds.xMin),maxX=Cell(wet.bounds.xMax),minZ=Cell(wet.bounds.yMin),maxZ=Cell(wet.bounds.yMax)});
            }
            saved=pieces.ToArray();face.wetByGuard.Add(guard,saved);return saved;
        }

        private static List<Vector2> Clip(List<Vector2> polygon,Func<Vector2,double> distance)
        {
            var output = new List<Vector2>();
            for(int i=0;i<polygon.Count;i++)
            {
                var a=polygon[i];var b=polygon[(i+1)%polygon.Count];double da=distance(a),db=distance(b);
                if(da>=0) output.Add(a);
                if((da<0)!=(db<0))
                {
                    double t=da/(da-db);
                    output.Add(new Vector2((float)(a.x+((double)b.x-a.x)*t),(float)(a.y+((double)b.y-a.y)*t)));
                }
            }
            return output;
        }

        private static List<Vector2> Expanded(Vector2[] triangle,float guard)
        {
            if(guard==0) return new List<Vector2>(triangle);
            const int sides=16;float radius=guard/Mathf.Cos(Mathf.PI/sides);
            var points=new List<Vector2>(sides*3);
            foreach(var vertex in triangle)for(int i=0;i<sides;i++)
            {
                float angle=i*(2*Mathf.PI/sides);
                points.Add(vertex+new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*radius);
            }
            points.Sort((a,b)=>{int v=a.x.CompareTo(b.x);return v!=0?v:a.y.CompareTo(b.y);});
            var hull=new List<Vector2>();
            foreach(var p in points){while(hull.Count>=2&&Turn(hull[hull.Count-2],hull[hull.Count-1],p)<=0)hull.RemoveAt(hull.Count-1);hull.Add(p);}
            int lower=hull.Count;
            for(int i=points.Count-2;i>=0;i--){var p=points[i];while(hull.Count>lower&&Turn(hull[hull.Count-2],hull[hull.Count-1],p)<=0)hull.RemoveAt(hull.Count-1);hull.Add(p);}
            hull.RemoveAt(hull.Count-1);return hull;
        }
        private static void Validate(float guard,float tolerance)
        {
            if(float.IsNaN(guard)||float.IsInfinity(guard)||guard<0 || guard>.1f)throw new ArgumentOutOfRangeException(nameof(guard));
            if(float.IsNaN(tolerance)||float.IsInfinity(tolerance)||tolerance<0 || tolerance>.25f)throw new ArgumentOutOfRangeException(nameof(tolerance));
        }
        private static int Cell(float value)=>Mathf.FloorToInt(value/CellSize);
        private static double Turn(Vector2 a,Vector2 b,Vector2 c)=>((double)b.x-a.x)*((double)c.y-a.y)-((double)b.y-a.y)*((double)c.x-a.x);
    }
}
