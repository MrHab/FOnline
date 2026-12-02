using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
namespace RealmOfAshes.World
{
    // The collider of an abutment stays intact; only its duplicated visible cap is cut.
    public sealed class RoaDamSafetySource : MonoBehaviour
    {
        public Mesh OriginalGuards, PreparedGuards;
        public Mesh[] OriginalAbutments, PreparedAbutments;
        public Mesh OriginalCap;
        public string ZoneId, HydraulicSource, AuthoredAccess, RuntimeAccess;
        public int Revision;

        public static string AccessSignature(RoaSectorSurface.Profile p)
        {
            var routes=(p.roads??Array.Empty<RoaSectorSurface.Route>()).Where(r=>r!=null&&!r.blocked&&(r.type=="road"||r.type=="track"))
                .Concat((p.bridges??Array.Empty<RoaSectorSurface.Route>()).Where(r=>r!=null&&!r.blocked));
            string text=Newtonsoft.Json.JsonConvert.SerializeObject(new {revision=1,p.width,p.depth,p.mapSpan,p.mapMinX,p.mapMinY,
                routes=routes.Select(r=>new {r.id,r.type,r.halfWidth,points=(r.points!=null&&r.points.Length>1?r.points:new[]{r.a,r.b}).Select(v=>new {v.x,v.z,v.h}).ToArray()}).ToArray()});
            using var sha=SHA256.Create();return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();
        }

        // Keep the saved finish outside the hydraulic root: Ensure may replace
        // that root when the native access fingerprint differs after decoding.
        // Rebind only to the proven source/cap/access, never to changed terrain.
        public static void ApplyPrepared(Transform owner)
        {
            var stamp=owner!=null?owner.GetComponent<RoaDamSafetySource>():null;
            if(stamp==null)return;
            var dam=owner.GetComponentsInChildren<RoaStvorHydraulicInfrastructure>()
                .SingleOrDefault(d=>d.transform.parent==owner&&d.ZoneId==stamp.ZoneId);
            var root=dam!=null?dam.transform:null;
            var profile=RoaSectorSurface.Find(stamp.ZoneId);
            string access=profile!=null?AccessSignature(profile):null;
            if(stamp.Revision!=2||dam==null||dam.ZoneId!=stamp.ZoneId||dam.SourceFingerprint!=stamp.HydraulicSource
                ||(access!=stamp.AuthoredAccess&&access!=stamp.RuntimeAccess))throw new InvalidOperationException("Stale prepared dam safety source: "+stamp.ZoneId);
            var filters=root.GetComponentsInChildren<MeshFilter>();
            var cap=filters.Single(f=>f.name=="StvorDamCrestWalkSurface");
            var guard=filters.Single(f=>f.name=="StvorCrestGuards");
            var banks=filters.Where(f=>f.name.StartsWith("StvorAbutment_",StringComparison.Ordinal)).OrderBy(f=>f.name,StringComparer.Ordinal).ToArray();
            var expected=stamp.OriginalCap!=null?stamp.OriginalCap.vertices:null;var actual=cap.sharedMesh.vertices;
            if(expected==null||expected.Length!=actual.Length||!stamp.OriginalCap.triangles.SequenceEqual(cap.sharedMesh.triangles)
                ||expected.Where((v,i)=>(v-actual[i]).sqrMagnitude>1e-8f).Any()
                ||stamp.PreparedGuards==null||stamp.PreparedAbutments==null||banks.Length!=stamp.PreparedAbutments.Length
                ||stamp.PreparedAbutments.Any(m=>m==null))throw new InvalidOperationException("Prepared dam safety geometry differs from native cap: "+stamp.ZoneId);
            guard.sharedMesh=stamp.PreparedGuards;guard.GetComponent<MeshCollider>().sharedMesh=stamp.PreparedGuards;
            for(int i=0;i<banks.Length;i++)banks[i].sharedMesh=stamp.PreparedAbutments[i];
        }
    }
}
