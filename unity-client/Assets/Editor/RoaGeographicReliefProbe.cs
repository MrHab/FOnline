#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Checks the saved generated resource actually consumed by Unity.</summary>
    public static class RoaGeographicReliefProbe
    {
        public static void Run()
        {
            string root=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string input=Path.Combine(root,"data/kromka/world-geographic-relief.json");
            string report=Environment.GetEnvironmentVariable("ROA_WORLD_GEOGRAPHY_REPORT");
            if(string.IsNullOrWhiteSpace(report))throw new InvalidOperationException("ROA_WORLD_GEOGRAPHY_REPORT is required");
            JObject result=new JObject { ["schema"]="roa.savedGeographicReliefProbe.v1",["status"]="FAIL" };
            try
            {
                byte[] bytes=File.ReadAllBytes(input);
                JObject data=JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
                JObject field=data["field"] as JObject ?? throw new InvalidOperationException("Missing geographic field");
                string assetPath="Assets/Resources/RealmOfAshes/GlobalMapRelief.asset";
                AssetDatabase.ImportAsset(assetPath,ImportAssetOptions.ForceUpdate);
                var resource=AssetDatabase.LoadAssetAtPath<RoaGlobalMapRelief>(assetPath);
                if(resource==null||!resource.Ready)throw new InvalidOperationException("Saved geographic relief resource is unavailable");
                if(resource.SamplesX!=field.Value<int>("samplesX")||resource.SamplesY!=field.Value<int>("samplesY")
                    ||Bits(resource.WidthPoints)!=Bits(field.Value<float>("width"))||Bits(resource.HeightPoints)!=Bits(field.Value<float>("depth")))
                    throw new InvalidOperationException("Saved relief extent differs from the generated field");
                JArray heights=field["heights"] as JArray ?? throw new InvalidOperationException("Missing geographic heights");
                if(heights.Count!=resource.Heights.Length)throw new InvalidOperationException("Saved relief sample count differs");
                for(int i=0;i<heights.Count;i++)
                {
                    float expected=heights[i].Value<float>();
                    if(float.IsNaN(expected)||float.IsInfinity(expected)||Bits(resource.Heights[i])!=Bits(expected))
                        throw new InvalidOperationException("Saved Float32 geographic sample differs at "+i);
                }
                // These independent expected samples can be emitted by the Node
                // producer; this exercises the public Unity HeightAt consumer.
                var probes=new JArray();
                foreach(JObject sample in (data["probeSamples"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    float actual=resource.HeightAt(sample.Value<float>("x"),sample.Value<float>("y"));
                    double expected=sample.Value<double>("height"),error=Math.Abs(actual-expected);
                    if(error>sample.Value<double>("tolerance"))throw new InvalidOperationException("Unity geographic interpolation mismatch");
                    probes.Add(new JObject { ["x"]=sample["x"],["y"]=sample["y"],["actual"]=actual,["error"]=error });
                }
                using(var digest=SHA256.Create())result["inputSHA256"]=BitConverter.ToString(digest.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
                result["resourceGuid"]=AssetDatabase.AssetPathToGUID(assetPath);
                result["samples"]=heights.Count;result["probes"]=probes;result["status"]="PASS";
                Debug.Log("[WORLD GEOGRAPHIC RELIEF] PASS: "+heights.Count+" saved Float32 samples match the generated source");
            }
            catch(Exception error){result["error"]=error.ToString();throw;}
            finally
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report)));
                File.WriteAllText(report,result.ToString(Newtonsoft.Json.Formatting.Indented)+"\n");
            }
        }
        private static int Bits(float value){return BitConverter.ToInt32(BitConverter.GetBytes(value),0);}
    }
}
#endif
