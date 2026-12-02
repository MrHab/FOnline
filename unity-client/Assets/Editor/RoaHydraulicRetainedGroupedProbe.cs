#if UNITY_EDITOR
using System;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
namespace RealmOfAshes.EditorTools
{
    // Optional build diagnostic only; no scene save or world acceptance.
    public static class RoaHydraulicRetainedGroupedProbe
    {
        private static string Sha(string path)
        { using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant(); }
        public static void Run()
        {
            try
            {
                string request=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_GROUP_REQUEST"), output=Environment.GetEnvironmentVariable("ROA_HYDRAULIC_GROUP_OUT");
                if(string.IsNullOrEmpty(request)||string.IsNullOrEmpty(output)||File.Exists(output)
                    ||Path.GetFullPath(request)!=Path.GetFullPath(Environment.GetEnvironmentVariable("ROA_GROUND_LATTICE_INPUT")??""))
                    throw new InvalidOperationException("Fresh explicit grouped request/output required");
                string digest=Sha(request);
                if(digest!=Environment.GetEnvironmentVariable("ROA_BOUND_UNITY_REQUEST_SHA256"))
                    throw new InvalidOperationException("Grouped request is not bound to actual invocation");
                var pavement=RoaCanonicalPavementSoilPhaseFixture.Validate();
                var retained=RoaRetainedBridgeEarthworkFixture.Validate();
                var result=new JObject{["schema"]="roa.hydraulicRetainedGroupedFixtures.v1",["requestSHA256"]=digest,["fixtureStatus"]="PASS",["pavement"]=pavement,["retained"]=retained,["worldAccepted"]=false};
                using(var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream))writer.Write(result.ToString());
                // Existing genuine exporter owns success/failure exit. Fixture
                // JSON alone does not establish regular capture success.
                RoaSectorGroundLatticeExport.Run();
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}
#endif
