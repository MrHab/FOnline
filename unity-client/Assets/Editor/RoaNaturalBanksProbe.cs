using System;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaNaturalBanksProbe
    {
        public static void RunResourceImport()
        {
            try
            {
                const string path="Assets/Resources/RealmOfAshes/WorldNaturalBanks.json";
                string output=Environment.GetEnvironmentVariable("ROA_NATURAL_BANKS_RESOURCE_OUT"),expected=Environment.GetEnvironmentVariable("ROA_NATURAL_BANKS_RESOURCE_SHA"),field=Environment.GetEnvironmentVariable("ROA_NATURAL_BANKS_RESOURCE_FIELD_SHA");
                if(string.IsNullOrWhiteSpace(output)||string.IsNullOrWhiteSpace(expected)||string.IsNullOrWhiteSpace(field)||!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ROA_NATURAL_BANKS_INPUT")))
                    throw new InvalidOperationException("Saved natural bank resource bindings required");
                string absolute=Path.GetFullPath(Path.Combine(Application.dataPath,"..",path));
                string Hash(){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(absolute))).Replace("-","").ToLowerInvariant();}
                if(Hash()!=expected)throw new InvalidOperationException("Natural bank resource changed before native import");
                AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceUpdate);
                var catalog=RoaNaturalBanks.LoadRequired();
                if(catalog.sourceFieldSHA256!=field||Hash()!=expected)throw new InvalidOperationException("Natural bank import field/content mismatch");
                string guid=AssetDatabase.AssetPathToGUID(path);
                if(string.IsNullOrWhiteSpace(guid)||!File.Exists(absolute+".meta"))throw new InvalidOperationException("Missing native TextAsset importer metadata");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output,JsonConvert.SerializeObject(new {passed=true,scope="actual native import of finalized canonical shoreline resource; saved scene geometry remains separate",resource=path,resourceGuid=guid,fileSHA256=expected,catalog.sourceFieldSHA256,catalog.contentSHA256,edges=catalog.edges.Length,waterTriangles=catalog.waterTriangles.Length,scenesSaved=false},Formatting.Indented)+"\n");
                Debug.Log("[NATURAL BANK RESOURCE IMPORT] PASS");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
        }
        [Serializable] sealed class Field { public float width,depth;public int samplesX,samplesY;public float[] heights; }
        [Serializable] sealed class Sample { public int profile;public float x,z,expected;public bool waterInside; }
        [Serializable] sealed class GlobalSample { public float x,y,raw,expected; }
        [Serializable] sealed class Fixture
        {
            public string schema;public Field field;public RoaSectorSurface.Profile[] profiles;public Sample[] samples;
            public RoaNaturalBanks.Catalog globalBanks;public Field globalField;public GlobalSample[] globalSamples;
        }
        public static void Run()
        {
            RoaGlobalMapRelief relief=null,globalRelief=null;
            try
            {
                string input=Environment.GetEnvironmentVariable("ROA_NATURAL_BANKS_PROBE_INPUT"),output=Environment.GetEnvironmentVariable("ROA_NATURAL_BANKS_PROBE_OUT");
                if(string.IsNullOrWhiteSpace(input)||string.IsNullOrWhiteSpace(output))throw new InvalidOperationException("Natural bank probe paths required");
                // Missing optional reference fields must remain null. JsonUtility
                // can instantiate an absent Field as an empty object.
                var fixture=JsonConvert.DeserializeObject<Fixture>(File.ReadAllText(input));
                if(fixture==null||fixture.schema!="roa.naturalBankRuntimeProbe.v1"||fixture.samples==null||fixture.samples.Length<20)throw new InvalidOperationException("Incomplete natural bank behaviour fixture");
                relief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();
                relief.WidthPoints=fixture.field.width;relief.HeightPoints=fixture.field.depth;relief.SamplesX=fixture.field.samplesX;relief.SamplesY=fixture.field.samplesY;relief.Heights=fixture.field.heights;
                if(fixture.globalField!=null)
                {
                    globalRelief=ScriptableObject.CreateInstance<RoaGlobalMapRelief>();
                    globalRelief.WidthPoints=fixture.globalField.width;globalRelief.HeightPoints=fixture.globalField.depth;globalRelief.SamplesX=fixture.globalField.samplesX;globalRelief.SamplesY=fixture.globalField.samplesY;globalRelief.Heights=fixture.globalField.heights;
                    if(!globalRelief.Ready)throw new InvalidOperationException("Incomplete actual global height field");
                }
                float maximumError=0;
                foreach(Sample sample in fixture.samples)
                {
                    var p=fixture.profiles[sample.profile];
                    float actual=RoaSectorSurface.Height(p,relief,sample.x,sample.z);
                    float error=Math.Abs(actual-sample.expected);maximumError=Math.Max(maximumError,error);
                    if(error>.0005f||RoaSectorSurface.WaterAt(p,sample.x,sample.z).Inside!=sample.waterInside)
                        throw new InvalidOperationException("Native/server natural bank mismatch at "+sample.profile+":"+sample.x+" error="+error);
                }
                foreach(GlobalSample sample in fixture.globalSamples)
                {
                    Vector2 source=RoaSectorSurface.SourcePoint(new Vector2(sample.x,sample.y));
                    float raw=globalRelief==null?sample.raw:globalRelief.HeightAt(source.x,source.y);
                    if(Math.Abs(raw-sample.raw)>.00001f)throw new InvalidOperationException("Actual global source field mismatch at "+sample.x+","+sample.y);
                    float actual=RoaNaturalBanks.HeightAt(fixture.globalBanks,new Vector2(sample.x,sample.y),raw);
                    float error=Math.Abs(actual-sample.expected);maximumError=Math.Max(maximumError,error);
                    if(error>.00001f)throw new InvalidOperationException("Global natural bank/water-domain mismatch at "+sample.x+" error="+error);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output,JsonConvert.SerializeObject(new {passed=true,scope=globalRelief==null?"actual native runtime evaluation of provided local surface vectors; saved scene geometry remains separate":"actual native runtime evaluation of local surfaces and canonical global shores using the current source height field; saved scene geometry remains separate",actualGlobalField=globalRelief!=null,localSamples=fixture.samples.Length,globalSamples=fixture.globalSamples.Length,maximumError},Formatting.Indented)+"\n");
                Debug.Log("[NATURAL BANK RUNTIME] PASS");if(Application.isBatchMode)EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)EditorApplication.Exit(1);else throw;}
            finally{if(relief!=null)UnityEngine.Object.DestroyImmediate(relief);if(globalRelief!=null)UnityEngine.Object.DestroyImmediate(globalRelief);}
        }
    }
}
