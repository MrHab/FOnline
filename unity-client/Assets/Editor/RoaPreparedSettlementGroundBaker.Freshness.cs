#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaPreparedSettlementGroundBaker
    {
        // This proof is deliberately Editor/build-only. The player checks the
        // small serialized binding and never hashes a 45 MB sector document.
        public static void ValidateFresh()
        {
            string receiptFile=ProofFullPath(ReceiptPath);
            if(!File.Exists(receiptFile)||new FileInfo(receiptFile).Length>1024*1024)
                throw Stale("missing or oversized receipt");
            JObject receipt;
            using(var stream=File.OpenRead(receiptFile))
            using(var reader=new StreamReader(stream))
            using(var json=new JsonTextReader(reader){MaxDepth=32})
                receipt=JObject.Load(json,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
            if((string)receipt["schema"]!=ReceiptSchema||(string)receipt["status"]!="SAVED_RELOADED_EQUIVALENT")
                throw Stale("receipt schema/status");
            var inputs=receipt["inputs"] as JObject;
            var outputs=receipt["outputs"] as JObject;
            var variants=receipt["variants"] as JArray;
            if(inputs==null||outputs==null||outputs.Count==0||outputs.Count>64
                ||variants==null||variants.Count!=2||variants.Any(row=>!(row is JObject)))
                throw Stale("incomplete receipt");
            var expectedOutputs=new[]{"desktop","mobile"}.SelectMany(label=>new[]{Folder+"/"+label+".mat"}
                .Concat(Maps.Select(property=>Folder+"/"+label+"-"+property.TrimStart('_')+".asset")))
                .SelectMany(path=>new[]{path,path+".meta"}).OrderBy(path=>path,StringComparer.Ordinal).ToArray();
            if(!outputs.Properties().Select(property=>property.Name).OrderBy(path=>path,StringComparer.Ordinal).SequenceEqual(expectedOutputs))
                throw Stale("incomplete or unexpected output set");
            foreach(string label in new[]{"desktop","mobile"})
            {
                var rows=variants.OfType<JObject>().Where(row=>row.Value<string>("label")==label).ToArray();
                if(rows.Length!=1||rows[0].Value<bool>("mobile")!=(label=="mobile")
                    ||rows[0].Value<int>("size")!=(label=="mobile"?512:1024))throw Stale("variant identity");
                var paths=rows[0]["paths"] as JObject;
                if(paths==null||paths.Count!=4||paths.Value<string>("material")!=Folder+"/"+label+".mat")throw Stale("variant output mapping");
                foreach(string property in Maps)
                    if(paths.Value<string>(property)!=Folder+"/"+label+"-"+property.TrimStart('_')+".asset")throw Stale("variant texture mapping");
            }
            if(receipt["uvMirror"]!=null&&receipt["uvMirror"].Type!=JTokenType.Null)
            {
            var mirror=receipt["uvMirror"] as JObject;
            if(mirror==null||mirror.Value<string>("algorithm")!="UnityEngine.Hash128/SpookyHashV2"||mirror.Value<string>("domain")!="roa.preparedUvMirrorGeometry.nativeHash128.v2"||mirror.Value<int?>("version")!=2||!LiteralUvHash128(mirror["geometryHash128"])
                ||mirror["mirrorX"]?.Type!=JTokenType.Boolean||mirror["mirrorZ"]?.Type!=JTokenType.Boolean
                ||mirror["meshIdentity"]?.Type!=JTokenType.String
                ||!System.Text.RegularExpressions.Regex.IsMatch((string)mirror["meshIdentity"],"^[0-9a-f]{32}:-?[0-9]+$")
                ||!(mirror["poses"] is JArray poses)||poses.Count==0)throw Stale("missing UV mirror binding");
            foreach(var row in variants.OfType<JObject>())
                if(row["legacyMirrorX"]?.Type!=JTokenType.Boolean||row["legacyMirrorZ"]?.Type!=JTokenType.Boolean
                    ||row.Value<bool>("legacyMirrorX")!=mirror.Value<bool>("mirrorX")||row.Value<bool>("legacyMirrorZ")!=mirror.Value<bool>("mirrorZ"))throw Stale("UV mirror producer disagreement");
            foreach(var pose in poses.OfType<JObject>())
            {
                if(pose["path"]?.Type!=JTokenType.String)throw Stale("invalid UV mirror pose path");
                foreach(string name in new[]{"positionBits","rotationBits","scaleBits"})
                    if(!(pose[name] is JArray bits)||bits.Count!=(name=="rotationBits"?4:3)
                        ||bits.Any(v=>v.Type!=JTokenType.Integer||(long)v<int.MinValue||(long)v>int.MaxValue))throw Stale("invalid UV mirror pose bits");
            }
            if(poses.Any(p=>!(p is JObject)))throw Stale("invalid UV mirror pose row");
            }
            if(!JToken.DeepEquals(inputs,InputHashes()))throw Stale("paint inputs changed");
            var outputPaths=new List<string>();
            foreach(var property in outputs.Properties())
            {
                string path=property.Name;
                if(!path.StartsWith(Folder+"/",StringComparison.Ordinal)
                    ||path==ReceiptPath||path==ReceiptPath+".meta"||!LiteralSha(property.Value))
                    throw Stale("invalid output entry");
                // Validate lexical/physical boundaries before reading a path
                // supplied by a receipt. FileHashes repeats this independently.
                ProofFullPath(path);
                outputPaths.Add(path);
            }
            if(!JToken.DeepEquals(outputs,FileHashes(outputPaths)))throw Stale("paint output changed");
            if(!LiteralSha(receipt["sceneSHA"])||(string)receipt["sceneSHA"]!=FileSha(ScenePath))
                throw Stale("saved scene changed");
        }

        internal static JObject InputHashes()
        {
            var paths=new HashSet<string>(StringComparer.Ordinal);
            Add("../data/locations/settlement.json");
            Add(ScenePath+".meta");
            // The runtime catalog loads this generated TextAsset by Resources path.
            // A clean checkout assigns a new importer GUID to the same JSON bytes.
            Add("Assets/Resources/RealmOfAshes/RuntimeSectors/settlement.json");
            foreach(string name in new[]{
                "RoaLocalTerrain","RoaPreparedGroundSurface","RoaGroundTextures","RoaLocationData","RoaCoords",
                "RoaSectorSurface","RoaGlobalMapRelief","RoaNaturalBanks","RoaStvorShoreSand","RoaRoadPresentation",
                "RoaPreparedConcreteRoadExclusion","RoaPreparedBridgeRoadExclusion","RoaMeshSurfaceHeight",
                "RoaFiniteRoadFormation","RoaRetainedBridgeEarthwork","RoaBridgeRibbon","RoaSurveyedSoilGrading",
                "RoaStvorConcreteTraffic","RoaDryApproachPavement","RoaWarehouseParkingGrade",
                "RoaRuntimeSectorCatalog","RoaZoneReliefProjection","RoaDamRoadWaterProjection",
                "RoaStvorHydraulicInfrastructure","RoaRoomSurface","RoaSurfaceCellPatches","RoaDamGroundExcavation"})
                Asset("Assets/Scripts/World/"+name+".cs");
            Asset("Assets/Editor/RoaPreparedSettlementGroundBaker.cs");
            Asset("Assets/Editor/RoaPreparedSettlementGroundBaker.Freshness.cs");
            // Height/decoder operators cross many small World helpers. A
            // conservative bounded source closure avoids an untracked helper
            // silently retaining old paint; it reads code, never world DOMs.
            const string world="Assets/Scripts/World";
            foreach(string file in Directory.GetFiles(ProofFullPath(world),"*.cs",SearchOption.AllDirectories))
                Asset(world+"/"+Path.GetRelativePath(ProofFullPath(world),file).Replace('\\','/'));
            foreach(string name in new[]{"RoadPresentationLayouts.json","WorldNaturalBanks.json","StvorHydrology.json",
                "GlobalMapRelief.asset","StvorGroundRelief.asset","KromkaGround.shader","RoomSurfaces.json"})
                Asset("Assets/Resources/RealmOfAshes/"+name);
            const string ground="Assets/Resources/RealmOfAshes/Ground";
            Asset(ground+"/ground-textures.json");
            string groundFull=ProofFullPath(ground);
            if(!Directory.Exists(groundFull))throw Stale("missing ground resources");
            // The catalog selects ground/path/mud sets and optional shore sand.
            // Hashing this one resource folder also detects added/replaced sets
            // without parsing profiles or depending on a mutable runtime cache.
            foreach(string file in Directory.GetFiles(groundFull,"*",SearchOption.AllDirectories))
                Add(ground+"/"+Path.GetRelativePath(groundFull,file).Replace('\\','/'));
            JObject hashes=FileHashes(paths);
            // Native ground/exclusion meshes can live in external FBX, prefab
            // or mixed .asset containers. Unity's imported dependency digest
            // covers their import settings and transitive sources without
            // rereading every large model on each Play admission.
            foreach(string dependency in AssetDatabase.GetDependencies(ScenePath,true).OrderBy(path=>path,StringComparer.Ordinal))
            {
                if(dependency==ScenePath||dependency==Folder||dependency.StartsWith(Folder+"/",StringComparison.Ordinal))continue;
                string extension=Path.GetExtension(dependency).ToLowerInvariant();
                if(extension!=".fbx"&&extension!=".obj"&&extension!=".prefab"&&extension!=".asset")continue;
                // Old paint textures are .asset too, but are outputs, not
                // native geometry. Their references disappear at publication.
                Type type=AssetDatabase.GetMainAssetTypeAtPath(dependency);
                if(type!=null&&typeof(Texture).IsAssignableFrom(type))continue;
                ProofFullPath(dependency);
                if(!File.Exists(ProofFullPath(dependency)))throw Stale("missing native source: "+dependency);
                hashes.Add("@assetDependency:"+dependency,AssetDatabase.GetAssetDependencyHash(dependency).ToString());
            }
            return new JObject(hashes.Properties().OrderBy(property=>property.Name,StringComparer.Ordinal)
                .Select(property=>new JProperty(property.Name,property.Value.DeepClone())));

            void Add(string path)
            {
                if(path==Folder||path.StartsWith(Folder+"/",StringComparison.Ordinal))throw Stale("circular input");
                ProofFullPath(path);paths.Add(path);
            }
            void Asset(string path){Add(path);Add(path+".meta");}
        }

        internal static JObject FileHashes(IEnumerable<string> paths)
        {
            if(paths==null)throw new ArgumentNullException(nameof(paths));
            var result=new JObject();
            foreach(string path in paths.Distinct(StringComparer.Ordinal).OrderBy(path=>path,StringComparer.Ordinal))
                result.Add(path,FileSha(path));
            return result;
        }

        internal static string FileSha(string relative)
        {
            string file=ProofFullPath(relative);
            if(!File.Exists(file))throw Stale("missing proof file: "+relative);
            using(var sha=SHA256.Create())
            using(var stream=File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
        }

        static string ProofFullPath(string relative)
        {
            if(string.IsNullOrEmpty(relative)||relative.IndexOf('\\')>=0||relative.IndexOf(':')>=0||Path.IsPathRooted(relative))
                throw Stale("invalid proof path");
            string root=Path.GetFullPath(Path.Combine(Application.dataPath,".."));
            string full=Path.GetFullPath(Path.Combine(root,relative));
            bool outside=relative=="../data/locations/settlement.json";
            if(!outside)
            {
                if(relative.Split('/').Any(part=>part.Length==0||part=="."||part=="..")
                    ||!full.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    throw Stale("proof path escapes project");
            }
            else if(full!=Path.GetFullPath(Path.Combine(root,"../data/locations/settlement.json")))
                throw Stale("unexpected external proof");
            // Reject junction/symlink traversal as well as lexical escapes. Do
            // not follow an arbitrary receipt path outside the named project.
            string cursor=full;
            while(!string.IsNullOrEmpty(cursor))
            {
                if((File.Exists(cursor)||Directory.Exists(cursor))
                    &&(File.GetAttributes(cursor)&FileAttributes.ReparsePoint)!=0)
                    throw Stale("proof path traverses a link");
                if(string.Equals(cursor,root,StringComparison.OrdinalIgnoreCase))break;
                cursor=Path.GetDirectoryName(cursor);
            }
            return full;
        }
        static bool LiteralUvHash128(JToken token)=>token!=null&&token.Type==JTokenType.String
            &&((string)token).Length==32&&((string)token).All(c=>(c>='0'&&c<='9')||(c>='a'&&c<='f'));
        static bool LiteralSha(JToken token)=>token!=null&&token.Type==JTokenType.String
            &&((string)token).Length==64&&((string)token).All(c=>(c>='0'&&c<='9')||(c>='a'&&c<='f'));
        static InvalidOperationException Stale(string reason)=>new InvalidOperationException(
            "Prepared Klyuchi ground is stale ("+reason+"). Run the focused prepared-ground bake before Play/build.");
    }
}
#endif
