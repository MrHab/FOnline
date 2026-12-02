// Checks the saved indexed surface against its independent contour contract.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kromka;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaSurfacePatchActualProbe
    {
        public static void Run()
        {
            try{Audit();if(Application.isBatchMode)UnityEditor.EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);if(Application.isBatchMode)UnityEditor.EditorApplication.Exit(1);else throw;}
        }
        private static void Audit()
        {
            CheckNumericFixtures();
            string zone=Environment.GetEnvironmentVariable("ROA_SURFACE_PATCH_ZONE") ?? "z_12_03";
            string repository=Path.GetFullPath(Path.Combine(Application.dataPath,"../.."));
            string output=Environment.GetEnvironmentVariable("ROA_SHORE_ACTUAL_REPORT")
                ?? Path.Combine(repository,"Build/actual-shoreline.json");
            var profile=RoaSectorSurface.Find(zone)
                ??RoaSectorSurface.AllProfiles.FirstOrDefault(row=>row.zoneId==zone);
            if(profile?.surfacePatches==null || profile.surfacePatches.Length==0
                || profile.physicalShore==null || profile.physicalShore.Length==0)
                throw new InvalidOperationException("Preview shoreline patches/contour missing");
            string input=Environment.GetEnvironmentVariable("ROA_SURFACE_PREVIEW_INPUT");
            if(string.IsNullOrEmpty(input))throw new InvalidOperationException("Explicit candidate catalogue required");
            JObject candidate=JObject.Parse(File.ReadAllText(input));
            string definitionPath=Path.Combine(repository,profile.locationId==profile.zoneId
                ?"data/zones/authored/"+profile.locationId+".json":"data/locations/"+profile.locationId+".json");
            JObject definition=JObject.Parse(File.ReadAllText(definitionPath));
            if(definition.Value<string>("sectorSurfaceVersion")!=candidate.Value<string>("sourceHash"))
                throw new InvalidOperationException("Saved scene uses a different surface catalogue version");
            var authoredEdges=((candidate["profiles"] as JArray)?.OfType<JObject>()
                .FirstOrDefault(row=>row.Value<string>("zoneId")==zone)?["physicalShore"] as JArray)
                ?.OfType<JObject>().ToArray();
            if(authoredEdges==null||authoredEdges.Length!=profile.physicalShore.Length)
                throw new InvalidOperationException("Planned shoreline kind count mismatch");
            EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath(profile.locationId));
            var location=Object.FindFirstObjectByType<RoaUnityLocationScene>();
            var filter=location?.GroundRenderer?.GetComponent<MeshFilter>();
            var collider=location?.GroundRenderer?.GetComponent<MeshCollider>();
            if(filter?.sharedMesh==null || collider?.sharedMesh!=filter.sharedMesh || collider.convex)
                throw new InvalidOperationException("Saved ground collider does not use the indexed visual mesh");
            Mesh saved=filter.sharedMesh;
            if(saved.vertexCount<129*129 || saved.triangles.Length<=128*128*6)
                throw new InvalidOperationException("Saved shoreline remains the unpatched regular grid");
            Physics.SyncTransforms();
            var relief=Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
            if(relief==null)throw new InvalidOperationException("Missing authored global relief");
            float maxContactGap=0,maxDomainEdgeGap=0,maxDomainDistance=0,
                maxRayMeshDelta=0,maxRayPlaneDelta=0,maxExactSamplerDelta=0,maxRayTopDelta=0,
                maxColliderXZUlpRatio=0,maxHitTriangleOutsideUlpRatio=0,
                maxMeshAnalyticDelta=0,maxDomainWaterHeightError=0,
                maxDomainPlanHeightError=0,
                minRetainedWidth=float.PositiveInfinity,maxRetainedOffset=0;
            int roots=0,rayMisses=0,contactSamples=0,domainEdgeSamples=0,
                missingWaterSides=0,doubleWaterSides=0,narrowRetainedStrips=0,measuredWetSides=0;
            int subFloatWetSamples=0;
            double minSubFloatIntersection=double.PositiveInfinity;
            int numericalWaterSamples=0;
            double maxNumericalWaterWidth=0,maxNumericalBoundaryDistance=0,maxNumericalWaterHeightError=0;
            object worstContact=null,worstRay=null,worstHitOutside=null,worstRayXZ=null;
            float worstContactX=0,worstContactZ=0,worstRayX=0,worstRayZ=0;
            float worstHitX=0,worstHitZ=0,worstRayXZX=0,worstRayXZZ=0;
            var missingWaterExamples=new List<object>();
            var missingWaterRows=new List<object>();
            var cornerUnionRows=new List<object>();
            var domainCornerUnionRows=new List<object>();
            var adjacentEdgeRows=new List<object>();
            var boundaryRayAttributionRows=new List<object>();
            var junctionRayAttributionRows=new List<object>();
            var raySurfaceFailureRows=new List<object>();
            var missingWaterByEdge=new Dictionary<int,int>();
            float maxMissingEdgeLength=0,maxMissingExactGroundWaterGap=0;
            var worldVertices=saved.vertices.Select(filter.transform.TransformPoint).ToArray();
            var sampler=new RoaMeshSurfaceHeight(worldVertices,saved.triangles);
            var exactGround=new RetainedWaterCrossSection(worldVertices,saved.triangles);
            float rayOriginY=collider.bounds.max.y+10f,
                rayDistance=collider.bounds.size.y+20f;
            // Read the persisted visible water, so this gate also catches a
            // missing or stale saved mesh instead of rebuilding it for the test.
            var savedWaterFilters=location.GetComponentsInChildren<MeshFilter>(true)
                .Where(row=>row.name=="SectorWater").ToArray();
            if(savedWaterFilters.Length!=1 || savedWaterFilters[0].sharedMesh==null
                || !UnityEditor.AssetDatabase.Contains(savedWaterFilters[0].sharedMesh))
                throw new InvalidOperationException("Expected one persisted visible sector-water mesh");
            var savedWaterFilter=savedWaterFilters[0];
            if(!savedWaterFilter.gameObject.activeInHierarchy
                || savedWaterFilter.GetComponent<MeshRenderer>()?.enabled!=true)
                throw new InvalidOperationException("Persisted sector water is not visible");
            string savedWaterAsset=UnityEditor.AssetDatabase.GetAssetPath(savedWaterFilter.sharedMesh);
            Mesh savedWater=new Mesh {name="SavedWaterWorldAudit",indexFormat=savedWaterFilter.sharedMesh.indexFormat};
            savedWater.vertices=savedWaterFilter.sharedMesh.vertices.Select(savedWaterFilter.transform.TransformPoint).ToArray();
            savedWater.triangles=savedWaterFilter.sharedMesh.triangles;
            savedWater.RecalculateBounds();
            string meshDump=Environment.GetEnvironmentVariable("ROA_SHORE_MESH_DUMP");
            if(!string.IsNullOrEmpty(meshDump))
            {
                var waterVertices=savedWater.vertices;
                Directory.CreateDirectory(Path.GetDirectoryName(meshDump));
                File.WriteAllText(meshDump,JsonConvert.SerializeObject(new
                {
                    zoneId=zone,waterSource="persisted-visible-mesh",savedWaterAsset,
                    groundVertices=worldVertices.Select(v=>new[]{v.x,v.y,v.z}).ToArray(),
                    groundIndices=saved.triangles,
                    waterVertices=waterVertices.Select(v=>new[]{v.x,v.y,v.z}).ToArray(),
                    waterIndices=savedWater.triangles
                }));
            }
            var waterSampler=new RoaMeshSurfaceHeight(savedWater);
            var retainedArea=new RetainedWaterCrossSection(savedWater);
            var nativeBoundary=NativeWaterBoundary(profile);
            int numericalDomainEndpoints=0;
            for(int index=0;index<profile.physicalShore.Length;index++)
            {
              var edge=profile.physicalShore[index];
              string kind=authoredEdges[index].Value<string>("kind");
              if(kind!="contact"&&kind!="domainEdge")
                  throw new InvalidOperationException("Unknown planned shoreline kind "+index+":"+kind);
              JObject authoredA=authoredEdges[index]["a"] as JObject,
                  authoredB=authoredEdges[index]["b"] as JObject;
              if(authoredA==null||authoredB==null||
                  Mathf.Abs(authoredA.Value<float>("x")-edge.a.x)>.0001f||
                  Mathf.Abs(authoredA.Value<float>("z")-edge.a.z)>.0001f||
                  Mathf.Abs(authoredB.Value<float>("x")-edge.b.x)>.0001f||
                  Mathf.Abs(authoredB.Value<float>("z")-edge.b.z)>.0001f)
                  throw new InvalidOperationException("Preview shoreline order/geometry changed at "+index);
              float length=Vector2.Distance(new Vector2(edge.a.x,edge.a.z),new Vector2(edge.b.x,edge.b.z));
              int steps=Mathf.Max(4,Mathf.CeilToInt(length/.1f));
              for(int step=0;step<=steps;step++)
              {
                float t=step/(float)steps,x=Mathf.Lerp(edge.a.x,edge.b.x,t),z=Mathf.Lerp(edge.a.z,edge.b.z,t);
                var ray=new Ray(new Vector3(x,rayOriginY,z),Vector3.down);
                if(!collider.Raycast(ray,out RaycastHit hit,rayDistance)){rayMisses++;continue;}
                if(!sampler.TryHeight(x,z,out float sampled))throw new InvalidOperationException("Indexed height lookup hole");
                if(!exactGround.TryExactHeight(x,z,out double exactGroundHeight))
                    throw new InvalidOperationException("Saved ground triangles do not contain shoreline XZ: "+x+","+z);
                maxExactSamplerDelta=Mathf.Max(maxExactSamplerDelta,(float)Math.Abs(sampled-exactGroundHeight));
                int firstTriangle=hit.triangleIndex*3;
                if(firstTriangle<0||firstTriangle+2>=saved.triangles.Length)
                    throw new InvalidOperationException("Ground ray returned invalid triangle index "+hit.triangleIndex);
                Vector3 planeA=worldVertices[saved.triangles[firstTriangle]],
                    planeB=worldVertices[saved.triangles[firstTriangle+1]],
                    planeC=worldVertices[saved.triangles[firstTriangle+2]];
                if(!TrianglePlaneHeight(planeA,planeB,planeC,hit.point.x,hit.point.z,out double exactPlaneHeight))
                    throw new InvalidOperationException("Ground ray returned degenerate triangle: "+hit.triangleIndex);
                maxRayPlaneDelta=Mathf.Max(maxRayPlaneDelta,(float)Math.Abs(hit.point.y-exactPlaneHeight));
                float triangleUlpX=RetainedWaterCrossSection.Ulp(Mathf.Max(Mathf.Abs(planeA.x),
                    Mathf.Abs(planeB.x),Mathf.Abs(planeC.x))),
                    triangleUlpZ=RetainedWaterCrossSection.Ulp(Mathf.Max(Mathf.Abs(planeA.z),
                    Mathf.Abs(planeB.z),Mathf.Abs(planeC.z)));
                float outsideRatio=(float)TriangleBoxDistance(planeA,planeB,planeC,
                    hit.point.x,hit.point.z,triangleUlpX,triangleUlpZ);
                float rayXZRatio=Mathf.Max(Mathf.Abs(hit.point.x-x)/triangleUlpX,
                    Mathf.Abs(hit.point.z-z)/triangleUlpZ);
                if(outsideRatio>maxHitTriangleOutsideUlpRatio){maxHitTriangleOutsideUlpRatio=outsideRatio;
                    worstHitX=x;worstHitZ=z;
                    worstHitOutside=new {index,step,steps,x,z,point=new{x=hit.point.x,y=hit.point.y,z=hit.point.z},hit.triangleIndex,
                        planeA=new{x=planeA.x,y=planeA.y,z=planeA.z},planeB=new{x=planeB.x,y=planeB.y,z=planeB.z},planeC=new{x=planeC.x,y=planeC.y,z=planeC.z},triangleUlpX,triangleUlpZ,outsideRatio};}
                if(rayXZRatio>maxColliderXZUlpRatio){maxColliderXZUlpRatio=rayXZRatio;
                    worstRayXZX=x;worstRayXZZ=z;
                    worstRayXZ=new {index,step,steps,x,z,point=new{x=hit.point.x,y=hit.point.y,z=hit.point.z},hit.triangleIndex,
                        planeA=new{x=planeA.x,y=planeA.y,z=planeA.z},planeB=new{x=planeB.x,y=planeB.y,z=planeB.z},planeC=new{x=planeC.x,y=planeC.y,z=planeC.z},triangleUlpX,triangleUlpZ,rayXZRatio};}
                bool raySurfaceValid=ValidateRaySurface(exactGround,planeA,planeB,planeC,
                    new Vector2(x,z),hit.point,triangleUlpX,triangleUlpZ,
                    profile.width/2,profile.depth/2,hit.triangleIndex,
                    out object attribution,out object boundaryAttribution,out object junctionAttribution,
                    out double topError,out string rayFailure);
                if(!double.IsNaN(topError))maxRayTopDelta=Mathf.Max(maxRayTopDelta,(float)topError);
                if(!raySurfaceValid)raySurfaceFailureRows.Add(new {index,step,steps,x,z,
                    hit.triangleIndex,point=new{x=hit.point.x,y=hit.point.y,z=hit.point.z},
                    outsideRatio,rayXZRatio,topError,reason=rayFailure});
                else if(attribution!=null)adjacentEdgeRows.Add(new {index,step,steps,x,z,
                    hit.triangleIndex,outsideRatio,attribution});
                if(raySurfaceValid&&boundaryAttribution!=null)boundaryRayAttributionRows.Add(new {index,step,steps,x,z,
                    hit.triangleIndex,point=new{x=hit.point.x,y=hit.point.y,z=hit.point.z},
                    outsideRatio,rayXZRatio,attribution=boundaryAttribution});
                if(raySurfaceValid&&junctionAttribution!=null)junctionRayAttributionRows.Add(new {index,step,steps,x,z,
                    hit.triangleIndex,point=new{x=hit.point.x,y=hit.point.y,z=hit.point.z},
                    outsideRatio,rayXZRatio,attribution=junctionAttribution});
                var waterSample=RoaSectorSurface.WaterAt(profile,x,z);
                float water=waterSample.Height;
                float plannedDomainHeight=Mathf.Lerp(edge.a.h,edge.b.h,t);
                float analytic=RoaSectorSurface.Height(profile,relief,x,z,false);
                float rayWaterGap=(float)Math.Abs(exactGroundHeight-water);
                if(kind=="contact"){contactSamples++;
                    if(rayWaterGap>maxContactGap){maxContactGap=rayWaterGap;
                        worstContactX=x;worstContactZ=z;
                        worstContact=new {index,step,steps,x,z,hit=hit.point.y,hit.triangleIndex,
                            normalY=hit.normal.y,water,rayWaterGap,sampled,exactGroundHeight,
                            waterInside=waterSample.Inside};}}
                else {domainEdgeSamples++;maxDomainEdgeGap=Mathf.Max(maxDomainEdgeGap,rayWaterGap);
                    maxDomainDistance=Mathf.Max(maxDomainDistance,NativeBoundaryDistance(nativeBoundary,x,z));
                    maxDomainPlanHeightError=Mathf.Max(maxDomainPlanHeightError,
                        Mathf.Abs(plannedDomainHeight-NativeBoundaryHeight(nativeBoundary,x,z)));}
                if(kind=="contact"&&!waterSample.Inside)
                {
                    float distance=NativeBoundaryDistance(nativeBoundary,x,z);
                    if((step!=0&&step!=steps)||distance>.00002f)
                        throw new InvalidOperationException("Contact outside native water domain: "+index+" "+x+","+z+" d="+distance);
                    numericalDomainEndpoints++;
                }
                var delta=new Vector2(edge.b.x-edge.a.x,edge.b.z-edge.a.z).normalized;
                var section=retainedArea.Measure(x,z,-delta.y,delta.x);
                // At a polygon corner an incident normal may be tangent to
                // its wet fan. Require exact containment and a real interior
                // wet witness, rather than expanding the normal search.
                if(!section.found&&kind=="contact"&&(step==0||step==steps)
                    &&retainedArea.TryCornerWitness(profile,exactGround,x,z,out object corner))
                {
                    cornerUnionRows.Add(new {index,step,steps,kind,x,z,corner,
                        failedNormalGap=section.gap,section.nearbyIntervals});
                    roots++;continue;
                }
                if(!section.found&&kind=="domainEdge"
                    &&TryDomainCornerWitness(profile,nativeBoundary,retainedArea,exactGround,
                        step==0||step==steps,x,z,plannedDomainHeight,out object domainCorner,
                        out double domainDistance,out double domainPlanError,out double domainWaterError))
                {
                    maxDomainDistance=Mathf.Max(maxDomainDistance,(float)domainDistance);
                    maxDomainPlanHeightError=Mathf.Max(maxDomainPlanHeightError,(float)domainPlanError);
                    maxDomainWaterHeightError=Mathf.Max(maxDomainWaterHeightError,(float)domainWaterError);
                    domainCornerUnionRows.Add(new {index,step,steps,kind,x,z,domainCorner,
                        failedNormalGap=section.gap,section.nearbyIntervals});
                    roots++;continue;
                }
                if(!section.found){missingWaterSides++;
                    bool nativeExactWet=TryNativeWaterHeightExact(profile,x,z,out double nativeExactHeight);
                    missingWaterRows.Add(new {index,step,steps,kind,length,x,z,
                        exactGroundHeight,water,groundWaterGap=exactGroundHeight-water,
                        sectionGap=section.gap,section.nearbyIntervals,
                        savedFanAtPoint=retainedArea.Inspect(x,z),nativeExactWet,nativeExactHeight,
                        normal=new{x=-delta.y,z=delta.x},
                        nativeDistance=NativeBoundaryDistance(nativeBoundary,x,z)});
                    missingWaterByEdge[index]=missingWaterByEdge.TryGetValue(index,out int count)?count+1:1;
                    maxMissingEdgeLength=Mathf.Max(maxMissingEdgeLength,length);
                    maxMissingExactGroundWaterGap=Mathf.Max(maxMissingExactGroundWaterGap,
                        (float)Math.Abs(exactGroundHeight-water));
                    if(missingWaterExamples.Count<8)missingWaterExamples.Add(new {index,step,steps,kind,x,z,
                        hit=hit.point.y,water,sampled,exactGroundHeight,sectionGap=section.gap,
                        nativeDistance=NativeBoundaryDistance(nativeBoundary,x,z)});
                    continue;}
                measuredWetSides++;
                minRetainedWidth=Mathf.Min(minRetainedWidth,section.width);
                maxRetainedOffset=Mathf.Max(maxRetainedOffset,section.gap);
                if(section.width<.0001f)narrowRetainedStrips++;
                if(section.left>section.floatUlp*2 && section.right>section.floatUlp*2)
                {
                    doubleWaterSides++;
                    if(kind=="domainEdge")throw new InvalidOperationException("Domain edge has retained water on both sides: "+index+" "+x+","+z);
                }
                if(kind=="domainEdge")
                {
                    float sampleX=x-section.insideOffset*delta.y,
                        sampleZ=z+section.insideOffset*delta.x;
                    bool floatWet=waterSampler.TryHeight(sampleX,sampleZ,out float actualWetHeight);
                    var sampledCanonical=RoaSectorSurface.WaterAt(profile,sampleX,sampleZ);
                    bool floatInside=floatWet&&sampledCanonical.Inside;
                    bool exactInside=false;
                    double preciseActual=double.NaN,preciseNative=double.NaN,intersectionWidth=0;
                    bool numericalWater=false;
                    if(!floatInside&&section.width<4*section.floatUlp)
                        exactInside=TryExactRetainedNativeIntersection(profile,retainedArea,x,z,
                            -delta.y,delta.x,section,out preciseActual,out preciseNative,out intersectionWidth);
                    if(!floatInside&&!exactInside)
                    {
                        double preciseX=(double)x-(double)section.insideOffsetDouble*(double)delta.y,
                            preciseZ=(double)z+(double)section.insideOffsetDouble*(double)delta.x;
                        // The retained strip can be narrower than one representable float
                        // coordinate. Measure its authored boundary from the saved float
                        // vertices in double, before rounding the requested point to float.
                        double distance=NativeBoundaryDistanceExact(nativeBoundary,preciseX,preciseZ);
                        if(section.width>0 && section.width<section.floatUlp
                            && distance<=section.floatUlp
                            && retainedArea.TryExactHeight(preciseX,preciseZ,out preciseActual))
                        {
                            numericalWater=true;numericalWaterSamples++;
                            maxNumericalWaterWidth=Math.Max(maxNumericalWaterWidth,section.width);
                            maxNumericalBoundaryDistance=Math.Max(maxNumericalBoundaryDistance,distance);
                            preciseNative=NativeBoundaryHeightExact(nativeBoundary,preciseX,preciseZ);
                            maxNumericalWaterHeightError=Math.Max(maxNumericalWaterHeightError,
                                Math.Abs(preciseActual-preciseNative));
                        }
                        else throw new InvalidOperationException("Measured retained water has no authored-domain support: "+index+
                            " contour=("+x.ToString("R")+","+z.ToString("R")+") sample=("+
                            sampleX.ToString("R")+","+sampleZ.ToString("R")+") offset="+
                            section.insideOffset.ToString("R")+" interval=["+section.intervalLo.ToString("R")+
                            ","+section.intervalHi.ToString("R")+"] width="+section.width.ToString("R")+
                            " gap="+section.gap.ToString("R")+" ulp="+section.floatUlp.ToString("R")+
                            " floatBoundaryDistance="+distance.ToString("R")+
                            " exactBoundaryDistance="+NativeBoundaryDistanceExact(nativeBoundary,preciseX,preciseZ).ToString("R")+
                            " retainedExact="+retainedArea.TryExactHeight(preciseX,preciseZ,out double retainedExactHeight)+
                            " retainedHeight="+retainedExactHeight.ToString("R")+
                            " nativeExact="+TryNativeWaterHeightExact(profile,preciseX,preciseZ,out double nativeExactHeight)+
                            " nativeHeight="+nativeExactHeight.ToString("R")+
                            " nativeIntervals="+InspectNativeCrossSection(profile,x,z,-delta.y,delta.x,section)+
                            " nearbyIntervals="+section.nearbyIntervals+
                            " savedWaterBounds="+savedWater.bounds+
                            " retainedTriangle="+retainedArea.Inspect(sampleX,sampleZ)+
                            " floatWet="+floatWet+" floatNativeInside="+sampledCanonical.Inside);
                    }
                    float plannedHeight=Mathf.Lerp(edge.a.h,edge.b.h,t),
                        nativeHeight=NativeBoundaryHeight(nativeBoundary,x,z);
                    maxDomainPlanHeightError=Mathf.Max(maxDomainPlanHeightError,Mathf.Abs(plannedHeight-nativeHeight));
                    if(floatInside)
                        maxDomainWaterHeightError=Mathf.Max(maxDomainWaterHeightError,
                            Mathf.Abs(actualWetHeight-sampledCanonical.Height));
                    else if(exactInside)
                    {
                        subFloatWetSamples++;
                        minSubFloatIntersection=Math.Min(minSubFloatIntersection,intersectionWidth);
                        maxDomainWaterHeightError=Mathf.Max(maxDomainWaterHeightError,
                            (float)Math.Abs(preciseActual-preciseNative));
                    }
                    else if(numericalWater)
                        maxDomainWaterHeightError=Mathf.Max(maxDomainWaterHeightError,
                            (float)maxNumericalWaterHeightError);
                }
                maxMeshAnalyticDelta=Mathf.Max(maxMeshAnalyticDelta,(float)Math.Abs(exactGroundHeight-analytic));
                float rayMeshDelta=Mathf.Abs(hit.point.y-sampled);
                if(rayMeshDelta>maxRayMeshDelta){maxRayMeshDelta=rayMeshDelta;
                    worstRayX=x;worstRayZ=z;
                    worstRay=new {index,step,steps,kind,x,z,hit=hit.point.y,hit.triangleIndex,
                        normalY=hit.normal.y,sampled,rayMeshDelta,water};}
                roots++;
              }
            }
            // The authored water polygon can end above analytic ground. That
            // domain edge is a bank lip, not a missed terrain/water root.
            if(missingWaterRows.Count>0||raySurfaceFailureRows.Count>0||adjacentEdgeRows.Count>0
                ||boundaryRayAttributionRows.Count>0||junctionRayAttributionRows.Count>0||domainCornerUnionRows.Count>0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output+".diagnostic.json",JsonConvert.SerializeObject(new {
                    zoneId=zone,missingWaterSides,missingWaterByEdge,
                    maxMissingEdgeLength,maxMissingExactGroundWaterGap,
                    maxContactGap,maxExactSamplerDelta,maxRayPlaneDelta,maxColliderXZUlpRatio,
                    maxHitTriangleOutsideUlpRatio,worstHitOutside,worstRayXZ,
                    maxRayTopDelta,raySurfaceFailures=raySurfaceFailureRows.Count,raySurfaceFailureRows,
                    adjacentEdgeAttribution=adjacentEdgeRows.Count,adjacentEdgeRows,
                    boundaryRayAttribution=boundaryRayAttributionRows.Count,boundaryRayAttributionRows,
                    junctionRayAttribution=junctionRayAttributionRows.Count,junctionRayAttributionRows,
                    cornerUnionAccepted=cornerUnionRows.Count,cornerUnionRows,
                    domainCornerUnionAccepted=domainCornerUnionRows.Count,domainCornerUnionRows,
                    rows=missingWaterRows},Formatting.Indented));
            }
            // Ray/mesh calculations use float coordinates; allow only five micrometres of arithmetic error at the 3 cm contract.
            if(rayMisses>0 || roots<profile.physicalShore.Length*5
                || maxExactSamplerDelta>.0015f || maxRayPlaneDelta>.0015f
                || maxColliderXZUlpRatio>2f || maxRayTopDelta>.0015f || raySurfaceFailureRows.Count>0
                || maxContactGap>.030005f
                || maxDomainDistance>.00005f || maxDomainPlanHeightError>.00005f ||
                maxDomainWaterHeightError>.0015f || missingWaterSides>0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllText(output+".collider-comparison.json",JsonConvert.SerializeObject(
                    CompareIdentityCollider(worldVertices,saved.triangles,collider,
                        new[]{new Vector2(worstContactX,worstContactZ),new Vector2(worstRayX,worstRayZ),
                            new Vector2(worstHitX,worstHitZ),new Vector2(worstRayXZX,worstRayXZZ)},
                        worstHitOutside!=null,worstRayXZ!=null),
                    Formatting.Indented));
                throw new InvalidOperationException("Saved shoreline contact failed: roots="+roots+
                    " misses="+rayMisses+" rawRayMesh="+maxRayMeshDelta+" exactSampler="+maxExactSamplerDelta+
                    " rayPlane="+maxRayPlaneDelta+" rayXZUlp="+maxColliderXZUlpRatio+
                    " hitOutsideUlp="+maxHitTriangleOutsideUlpRatio+
                    " rayTop="+maxRayTopDelta+" raySurfaceFailures="+raySurfaceFailureRows.Count+
                    " adjacentEdgeAttribution="+adjacentEdgeRows.Count+
                    " boundaryRayAttribution="+boundaryRayAttributionRows.Count+
                    " junctionRayAttribution="+junctionRayAttributionRows.Count+
                    " contact="+maxContactGap+
                    " meshVsAnalytic="+maxMeshAnalyticDelta+" domainEdge="+maxDomainEdgeGap+
                    " domainDistance="+maxDomainDistance+" domainPlanHeight="+maxDomainPlanHeightError+
                    " domainWetHeight="+maxDomainWaterHeightError+
                    " missingWetSides="+missingWaterSides+
                    " worstContact="+JsonConvert.SerializeObject(worstContact)+
                    " worstRay="+JsonConvert.SerializeObject(worstRay)+
                    " colliderCooking="+collider.cookingOptions+
                    " contactTriangles="+InspectGroundTriangles(worldVertices,saved.triangles,worstContactX,worstContactZ)+
                    " rayTriangles="+InspectGroundTriangles(worldVertices,saved.triangles,worstRayX,worstRayZ)+
                    " missingEdges="+missingWaterByEdge.Count+
                    " maxMissingEdgeLength="+maxMissingEdgeLength+
                    " maxMissingGroundWaterGap="+maxMissingExactGroundWaterGap+
                    " missingEdgeCounts="+JsonConvert.SerializeObject(missingWaterByEdge.OrderByDescending(row=>row.Value)
                        .Take(12).Select(row=>new {row.Key,row.Value}))+
                    " missingExamples="+JsonConvert.SerializeObject(missingWaterExamples));
            }

            var allProfiles=RoaSectorSurface.AllProfiles.ToArray();
            var candidateProfiles=(candidate["profiles"] as JArray)?.OfType<JObject>().ToArray();
            if(candidateProfiles==null || candidateProfiles.Length!=197 || allProfiles.Length!=197 ||
                !candidateProfiles.Select(row=>row.Value<string>("zoneId")).OrderBy(id=>id,StringComparer.Ordinal)
                    .SequenceEqual(allProfiles.Select(row=>row.zoneId).OrderBy(id=>id,StringComparer.Ordinal)))
                throw new InvalidOperationException("Candidate/runtime sector inventory differs");
            var expectedNeighbors=candidateProfiles.Where(row=>row.Value<string>("zoneId")!=zone &&
                ((Mathf.Abs(row.Value<float>("mapMinX")+row.Value<float>("mapSpan")-profile.mapMinX)<.001f ||
                  Mathf.Abs(row.Value<float>("mapMinX")-profile.mapMinX-profile.mapSpan)<.001f)
                    && Mathf.Abs(row.Value<float>("mapMinY")-profile.mapMinY)<.001f ||
                 (Mathf.Abs(row.Value<float>("mapMinY")+row.Value<float>("mapSpan")-profile.mapMinY)<.001f ||
                  Mathf.Abs(row.Value<float>("mapMinY")-profile.mapMinY-profile.mapSpan)<.001f)
                    && Mathf.Abs(row.Value<float>("mapMinX")-profile.mapMinX)<.001f))
                .Select(row=>row.Value<string>("zoneId")).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
            var profiles=allProfiles.Where(q=>
                (Mathf.Abs(q.mapMinX+q.mapSpan-profile.mapMinX)<.001f ||
                 Mathf.Abs(q.mapMinX-profile.mapMinX-profile.mapSpan)<.001f)
                    && Mathf.Abs(q.mapMinY-profile.mapMinY)<.001f
                || (Mathf.Abs(q.mapMinY+q.mapSpan-profile.mapMinY)<.001f ||
                    Mathf.Abs(q.mapMinY-profile.mapMinY-profile.mapSpan)<.001f)
                    && Mathf.Abs(q.mapMinX-profile.mapMinX)<.001f).ToArray();
            if(!profiles.Select(row=>row.zoneId).OrderBy(id=>id,StringComparer.Ordinal).SequenceEqual(expectedNeighbors))
                throw new InvalidOperationException("Actual neighbors differ from candidate spatial inventory: expected="+
                    string.Join(",",expectedNeighbors)+" actual="+string.Join(",",profiles.Select(row=>row.zoneId)));
            int borderSamples=0,wetSamples=0,wetMismatches=0,waterHeightSamples=0;float maxSharedHeight=0,maxSharedWater=0;
            var seamMismatchRows=new List<object>();
            var pointJunctionRows=new List<object>();
            Mesh own=RoaWorldSurfaceGround.Build(profile,relief,RoaSectorRailInfrastructure.TerrainSegments(profile));
            var ownSampler=new RoaMeshSurfaceHeight(own);
            Mesh ownWater=RoaSectorWaterMesh.Build(profile,own.vertices,RoaSectorRailInfrastructure.TerrainSegments(profile),own.triangles);
            var ownWet=ownWater.vertexCount>0?new RoaMeshSurfaceHeight(ownWater):null;
            int expectedSamplesPerSide=RoaSectorRailInfrastructure.TerrainSegments(profile);
            var neighborSampleRows=new List<object>();
            foreach(var other in profiles)
            {
                int samplesBeforeNeighbor=borderSamples;
                Mesh neighbor=RoaWorldSurfaceGround.Build(other,relief,RoaSectorRailInfrastructure.TerrainSegments(other));
                var neighborSampler=new RoaMeshSurfaceHeight(neighbor);
                Mesh neighborWater=RoaSectorWaterMesh.Build(other,neighbor.vertices,RoaSectorRailInfrastructure.TerrainSegments(other),
                    other.surfacePatches?.Length>0?neighbor.triangles:null);
                var neighborWet=neighborWater.vertexCount>0?new RoaMeshSurfaceHeight(neighborWater):null;
                foreach(Vector3 v in own.vertices)
                {
                    bool sharedX=Mathf.Abs(Mathf.Abs(v.x)-profile.width/2)<.0001f
                        && Mathf.Abs(other.mapMinY-profile.mapMinY)<.001f;
                    bool sharedZ=Mathf.Abs(Mathf.Abs(v.z)-profile.depth/2)<.0001f
                        && Mathf.Abs(other.mapMinX-profile.mapMinX)<.001f;
                    if(!sharedX&&!sharedZ)continue;
                    Vector2 map=RoaSectorSurface.MapPoint(profile,v.x,v.z);
                    if(map.x<other.mapMinX-.0001f||map.x>other.mapMinX+other.mapSpan+.0001f
                        ||map.y<other.mapMinY-.0001f||map.y>other.mapMinY+other.mapSpan+.0001f)continue;
                    float ox=((map.x-other.mapMinX)/other.mapSpan-.5f)*other.width;
                    float oz=(.5f-(map.y-other.mapMinY)/other.mapSpan)*other.depth;
                    if(!ownSampler.TryHeight(v.x,v.z,out float a)||!neighborSampler.TryHeight(ox,oz,out float b))
                        throw new InvalidOperationException("Shared indexed terrain hole");
                    maxSharedHeight=Mathf.Max(maxSharedHeight,Mathf.Abs(profile.datum+a/profile.gain-other.datum-b/other.gain));
                    var aw=RoaSectorSurface.WaterAt(profile,v.x,v.z);
                    var bw=RoaSectorSurface.WaterAt(other,ox,oz);
                    bool ownHasWater=ownWet!=null&&ownWet.TryHeight(v.x,v.z,out _);
                    bool neighborHasWater=neighborWet!=null&&neighborWet.TryHeight(ox,oz,out _);
                    if(ownHasWater&&neighborHasWater)
                    {
                        ownWet.TryHeight(v.x,v.z,out float ownLevel);neighborWet.TryHeight(ox,oz,out float neighborLevel);
                        maxSharedWater=Mathf.Max(maxSharedWater,Mathf.Abs(profile.datum+ownLevel/profile.gain-other.datum-neighborLevel/other.gain));waterHeightSamples++;
                    }
                    // Ignore the mathematical shoreline itself, where either side
                    // can classify an edge vertex differently under float rounding.
                    if(Mathf.Abs(a-aw.Height)>.03f && Mathf.Abs(b-bw.Height)>.03f)
                    {
                        if(ownHasWater!=neighborHasWater)
                        {
                            if(TryPointOnlyWetCorner(profile,other,savedWater,ownWater,neighborWater,
                                retainedArea,exactGround,v.x,v.z,ox,oz,aw,bw,ownHasWater,neighborHasWater,
                                out object pointProof))
                                pointJunctionRows.Add(new {neighbor=other.zoneId,map=new{x=map.x,y=map.y},proof=pointProof});
                            else
                            {
                                wetMismatches++;
                                seamMismatchRows.Add(new{neighbor=other.zoneId,own=new{x=v.x,z=v.z,height=a,water=aw.Height,
                                    nativeInside=aw.Inside,wet=ownHasWater},mapped=new{x=ox,z=oz,height=b,water=bw.Height,
                                    nativeInside=bw.Inside,wet=neighborHasWater},map=new{x=map.x,y=map.y}});
                            }
                        }
                        wetSamples++;
                    }
                    borderSamples++;
                }
                int neighborSamples=borderSamples-samplesBeforeNeighbor;
                neighborSampleRows.Add(new {zoneId=other.zoneId,samples=neighborSamples});
                if(neighborSamples<expectedSamplesPerSide)
                    throw new InvalidOperationException("Actual shared boundary undersampled: neighbor="+other.zoneId+
                        " samples="+neighborSamples+" expectedAtLeast="+expectedSamplesPerSide);
                Object.DestroyImmediate(neighbor);Object.DestroyImmediate(neighborWater);
            }
            Object.DestroyImmediate(own);Object.DestroyImmediate(ownWater);
            if(borderSamples<profiles.Length*expectedSamplesPerSide || wetMismatches>0 || waterHeightSamples==0 || maxSharedHeight>.0001f || maxSharedWater>.0001f)
                throw new InvalidOperationException("Actual shared shoreline seam/water mismatch: samples="+borderSamples+" wetSamples="+wetSamples+" wetMismatches="+wetMismatches+" height="+maxSharedHeight+" water="+maxSharedWater+
                    " neighbors="+JsonConvert.SerializeObject(neighborSampleRows)+" rows="+JsonConvert.SerializeObject(seamMismatchRows)+
                    " pointJunctions="+JsonConvert.SerializeObject(pointJunctionRows));
            var report=new {schema="roa.actualIndexedShore.v1",zoneId=zone,
                waterSource="persisted-visible-mesh",savedWaterAsset,
                savedVertices=saved.vertexCount,savedTriangles=saved.triangles.Length/3,
                physicalContourEdges=profile.physicalShore.Length,roots,rayMisses,
                contactSamples,domainEdgeSamples,maxContactGap,maxDomainEdgeGap,
                maxDomainDistance,maxDomainPlanHeightError,maxDomainWaterHeightError,
                maxRayMeshDelta,maxRayPlaneDelta,maxExactSamplerDelta,maxColliderXZUlpRatio,
                maxHitTriangleOutsideUlpRatio,maxMeshAnalyticDelta,
                maxRayTopDelta,raySurfaceFailures=raySurfaceFailureRows.Count,raySurfaceFailureRows,
                adjacentEdgeAttribution=adjacentEdgeRows.Count,adjacentEdgeRows,
                boundaryRayAttribution=boundaryRayAttributionRows.Count,boundaryRayAttributionRows,
                junctionRayAttribution=junctionRayAttributionRows.Count,junctionRayAttributionRows,
                missingWaterSides,doubleWaterSides,measuredWetSides,narrowRetainedStrips,subFloatWetSamples,
                minSubFloatIntersection=subFloatWetSamples>0?minSubFloatIntersection:0,
                numericalWaterSamples,maxNumericalWaterWidth,maxNumericalBoundaryDistance,
                maxNumericalWaterHeightError,
                minRetainedWidth,maxRetainedOffset,numericalDomainEndpoints,
                cornerUnionAccepted=cornerUnionRows.Count,cornerUnionRows,
                domainCornerUnionAccepted=domainCornerUnionRows.Count,domainCornerUnionRows,
                neighbors=profiles.Select(p=>p.zoneId).ToArray(),borderSamples,wetSamples,wetMismatches,waterHeightSamples,
                pointJunctions=pointJunctionRows,
                maxSharedHeight,maxSharedWater};
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            File.WriteAllText(output,JsonConvert.SerializeObject(report,Formatting.Indented));
            Debug.Log("[SURFACE PATCH] "+JsonConvert.SerializeObject(report));
            Object.DestroyImmediate(savedWater);
        }
        // This does not waive a wet seam. It proves that the entire common
        // edge has zero positive-length wet interval on BOTH sides, and that
        // only the one saved/native positive fan touches its exact endpoint.
        private static bool TryPointOnlyWetCorner(RoaSectorSurface.Profile own,
            RoaSectorSurface.Profile neighbor,Mesh persistedWater,Mesh rebuiltWater,Mesh neighborWater,
            RetainedWaterCrossSection savedWet,RetainedWaterCrossSection savedGround,
            float x,float z,float nx,float nz,
            RoaSectorSurface.WaterSample ownNative,RoaSectorSurface.WaterSample neighborNative,
            bool ownWet,bool neighborWet,out object proof)
        {
            proof=null;
            if(!ownWet||neighborWet||!ownNative.Inside||neighborNative.Inside)return false;
            if(Mathf.Abs(x)!=own.width/2||Mathf.Abs(z)!=own.depth/2||
                Mathf.Abs(nx)!=neighbor.width/2||Mathf.Abs(nz)!=neighbor.depth/2)return false;
            bool vertical=Mathf.Abs(own.mapMinX-neighbor.mapMinX)>.001f;
            double ownLine=vertical?x:z,neighborLine=vertical?nx:nz;
            double ownCorner=vertical?z:x,neighborCorner=vertical?nz:nx;
            double ownHalf=vertical?own.depth/2:own.width/2;
            double neighborHalf=vertical?neighbor.depth/2:neighbor.width/2;
            var ownNativeVertices=own.waterVertices.Select(v=>v.Vector).ToArray();
            var neighborNativeVertices=neighbor.waterVertices.Select(v=>v.Vector).ToArray();
            if(!OnlyCornerWetTouch(ownNativeVertices,own.waterIndices,vertical,ownLine,
                    -ownHalf,ownHalf,ownCorner,out int ownNativeFaces)||ownNativeFaces==0 ||
                !OnlyCornerWetTouch(persistedWater.vertices,persistedWater.triangles,vertical,ownLine,
                    -ownHalf,ownHalf,ownCorner,out int ownPersistedFaces)||ownPersistedFaces==0 ||
                !OnlyCornerWetTouch(rebuiltWater.vertices,rebuiltWater.triangles,vertical,ownLine,
                    -ownHalf,ownHalf,ownCorner,out int ownRebuiltFaces)||ownRebuiltFaces==0 ||
                !OnlyCornerWetTouch(neighborNativeVertices,neighbor.waterIndices,vertical,neighborLine,
                    -neighborHalf,neighborHalf,neighborCorner,out int neighborNativeFaces)||neighborNativeFaces!=0 ||
                !OnlyCornerWetTouch(neighborWater.vertices,neighborWater.triangles,vertical,neighborLine,
                    -neighborHalf,neighborHalf,neighborCorner,out int neighborActualFaces)||neighborActualFaces!=0)
                return false;
            if(!savedWet.TryExactHeight(x,z,out double savedLevel)||
                Math.Abs(savedLevel-ownNative.Height)>.0015 ||
                !savedWet.TryCornerWitness(own,savedGround,x,z,out object interiorWitness))return false;
            proof=new {x,z,nx,nz,vertical,ownNativeFaces,ownPersistedFaces,ownRebuiltFaces,
                neighborNativeFaces,neighborActualFaces,ownNativeLevel=ownNative.Height,
                savedLevel,interiorWitness,wholeSharedEdgePositiveWetIntervals=0};
            return true;
        }

        // Intersect every retained positive-area fan with the COMPLETE side.
        // A single endpoint touch is admissible; any positive-length interval
        // or another isolated touch fails. Distances are computed on saved
        // Float32 vertices in double, with no epsilon widening.
        private static bool OnlyCornerWetTouch(Vector3[] vertices,int[] indices,bool vertical,
            double line,double sideMin,double sideMax,double corner,out int cornerFaces)
        {
            cornerFaces=0;
            for(int i=0;i<indices.Length;i+=3)
            {
                Vector3 a=vertices[indices[i]],b=vertices[indices[i+1]],c=vertices[indices[i+2]];
                double area=Math.Abs(((double)b.x-a.x)*(c.z-a.z)-((double)c.x-a.x)*(b.z-a.z));
                if(area<1e-7)continue; // Actual water fan cutoff, not a witness.
                Vector3[] tri={a,b,c};var cuts=new List<double>(6);
                for(int edge=0;edge<3;edge++)
                {
                    Vector3 u=tri[edge],v=tri[(edge+1)%3];
                    double du=(vertical?u.x:u.z)-line,dv=(vertical?v.x:v.z)-line;
                    double alongU=vertical?u.z:u.x,alongV=vertical?v.z:v.x;
                    if(du==0)cuts.Add(alongU);
                    if(du*dv<0)cuts.Add(alongU+(alongV-alongU)*(-du)/(dv-du));
                }
                if(cuts.Count==0)continue;
                double lo=Math.Max(sideMin,cuts.Min()),hi=Math.Min(sideMax,cuts.Max());
                if(hi<lo)continue;
                if(hi>lo || lo!=corner)return false;
                cornerFaces++;
            }
            return true;
        }
        private struct WetSection
        {
            public bool found;
            public float width,gap,left,right,insideOffset,floatUlp;
            public double intervalLo,intervalHi,insideOffsetDouble;
            public string nearbyIntervals;
        }
        private struct TopTriangle
        {
            public int id;
            public Vector3 a,b,c;
            public double height;
        }
        private struct CornerWitnessEvidence
        {
            public int triangle,nativeTriangle;
            public double twiceArea;
            public double[] endpointAreas;
            public double x,z,savedHeight,groundHeight,nativeHeight;
            public object Report=>new {triangle,twiceArea,endpointAreas,
                witness=new{x,z,savedHeight,groundHeight,nativeHeight},nativeTriangle};
        }
        private static bool TryDomainCornerWitness(RoaSectorSurface.Profile profile,
            List<RoaSectorSurface.Edge> nativeBoundary,RetainedWaterCrossSection retained,
            RetainedWaterCrossSection ground,bool endpoint,double x,double z,double plannedHeight,
            out object proof,out double distance,out double planError,out double waterError)
        {
            proof=null;distance=NativeBoundaryDistanceExact(nativeBoundary,x,z);
            double boundaryHeight=NativeBoundaryHeightExact(nativeBoundary,x,z);
            planError=Math.Abs(plannedHeight-boundaryHeight);waterError=double.NaN;
            if(!endpoint||distance>.00005||double.IsNaN(boundaryHeight)||planError>.0015)return false;
            if(!ground.TryExactTop(x,z,out double groundTop,out _)
                ||!retained.TryExactTop(x,z,out double savedHeight,out TopTriangle[] savedTop))return false;
            if(!retained.TryCornerWitnessEvidence(profile,ground,x,z,out CornerWitnessEvidence evidence,savedTop))return false;
            // The query itself is an exact positive saved fan. The witness
            // must also be strictly inside both saved and native wet fans,
            // with actual TOP ground below the saved water.
            if(!retained.TryExactTop(evidence.x,evidence.z,out double witnessSavedTop,out _))return false;
            bool nativeQueryInside=TryNativeWaterHeightExact(profile,x,z,out double nativeQueryHeight);
            double queryNative=nativeQueryInside?nativeQueryHeight:boundaryHeight;
            waterError=Math.Max(Math.Abs(savedHeight-boundaryHeight),Math.Max(Math.Abs(savedHeight-queryNative),
                Math.Abs(witnessSavedTop-evidence.nativeHeight)));
            if(waterError>.0015)return false;
            proof=new {query=new{x,z,groundTop,savedHeight,nativeQueryInside,nativeQueryHeight,boundaryHeight},
                distance,plannedHeight,planError,waterError,witnessSavedTop,corner=evidence.Report};
            return true;
        }
        private static bool SameXYZ(Vector3 a,Vector3 b)=>a.x==b.x&&a.y==b.y&&a.z==b.z;
        private static bool SharedXYZEdge(Vector3 a,Vector3 b,Vector3 c,TopTriangle top)
        {
            var shared=new List<Vector3>();
            foreach(Vector3 v in new[]{a,b,c})
                if(new[]{top.a,top.b,top.c}.Any(t=>SameXYZ(v,t))
                    &&!shared.Any(t=>SameXYZ(t,v)))shared.Add(v);
            return shared.Count>=2;
        }
        private static bool SameXYZFace(Vector3 a,Vector3 b,Vector3 c,TopTriangle top)=>
            new[]{a,b,c}.All(v=>new[]{top.a,top.b,top.c}.Any(t=>SameXYZ(v,t)))
            &&new[]{top.a,top.b,top.c}.All(v=>new[]{a,b,c}.Any(t=>SameXYZ(v,t)));
        // PhysX can round the point of a vertical boundary ray one float step
        // outside the sector. Only that outward coordinate is projected back
        // to the original rectangular boundary; all along-edge drift remains.
        private static bool TryBoundaryRayAttribution(RetainedWaterCrossSection ground,
            Vector3 a,Vector3 b,Vector3 c,Vector2 query,Vector3 hit,double ulpX,double ulpZ,
            float halfWidth,float halfDepth,double queryTop,TopTriangle[] queryTriangles,
            out object proof,out double topError,out string failure)
        {
            proof=null;topError=double.NaN;failure="no-exact-hit-TOP";
            if(!(halfWidth>0&&halfDepth>0)||query.x < -halfWidth||query.x > halfWidth
                ||query.y < -halfDepth||query.y > halfDepth)return false;
            if(Math.Abs((double)hit.x-query.x)/ulpX>2||Math.Abs((double)hit.z-query.y)/ulpZ>2)
            {failure="boundary-ray-XZ-coordinate-budget";return false;}
            bool projectX=hit.x < -halfWidth||hit.x > halfWidth,
                projectZ=hit.z < -halfDepth||hit.z > halfDepth;
            if(!projectX&&!projectZ)return false;
            if(projectX&&query.x!=(hit.x < -halfWidth ? -halfWidth : halfWidth)
                ||projectZ&&query.y!=(hit.z < -halfDepth ? -halfDepth : halfDepth))return false;
            float px=projectX?query.x:hit.x,pz=projectZ?query.y:hit.z;
            if(!ground.TryExactTop(px,pz,out double projectedTop,out TopTriangle[] projectedTriangles))
            {failure="boundary-no-exact-projected-TOP";return false;}
            var exactQuery=queryTriangles.Where(t=>SameXYZFace(a,b,c,t)).ToArray();
            var exactProjected=projectedTriangles.Where(t=>SameXYZFace(a,b,c,t)).ToArray();
            if(exactQuery.Length==0||exactProjected.Length==0)
            {failure="boundary-reported-face-not-exact-TOP";return false;}
            if(!TrianglePlaneHeight(a,b,c,query.x,query.y,out double reportedQuery)
                ||!TrianglePlaneHeight(a,b,c,px,pz,out double reportedProjected)
                ||!TrianglePlaneHeight(a,b,c,hit.x,hit.z,out double reportedHit))
            {failure="boundary-degenerate-reported-plane";return false;}
            topError=Math.Max(Math.Abs(hit.y-queryTop),Math.Max(Math.Abs(hit.y-projectedTop),Math.Abs(hit.y-reportedHit)));
            double queryPlaneDelta=Math.Abs(reportedQuery-queryTop),
                projectedPlaneDelta=Math.Abs(reportedProjected-projectedTop);
            if(topError>.0015||queryPlaneDelta>.0015||projectedPlaneDelta>.0015)
            {failure="boundary-plane-TOP-height";return false;}
            proof=new {rawHit=new{x=hit.x,y=hit.y,z=hit.z},
                rawOutsideBoxUlp=TriangleBoxDistance(a,b,c,hit.x,hit.z,ulpX,ulpZ),
                halfWidth,halfDepth,projectX,projectZ,projected=new{x=px,z=pz},
                queryTop,projectedTop,reportedQuery,reportedProjected,reportedHit,topError,
                queryPlaneDelta,projectedPlaneDelta,
                exactQueryTOP=exactQuery.Select(t=>t.id).ToArray(),
                exactProjectedTOP=exactProjected.Select(t=>t.id).ToArray()};
            failure=null;return true;
        }
        // The physical contact is checked against the TOP of the saved mesh.
        // A reported adjacent face is provenance only if its complete XYZ edge
        // is shared with the exact containing TOP at both requested and hit XZ.
        private static bool ValidateRaySurface(RetainedWaterCrossSection ground,
            Vector3 a,Vector3 b,Vector3 c,Vector2 query,Vector3 hit,double ulpX,double ulpZ,
            float halfWidth,float halfDepth,int reportedTriangleId,
            out object adjacentProof,out object boundaryProof,out object junctionProof,out double topError,out string failure)
        {
            adjacentProof=null;boundaryProof=null;junctionProof=null;topError=double.NaN;failure=null;
            if(!ground.TryExactTop(query.x,query.y,out double queryTop,out TopTriangle[] queryTriangles))
            {failure="no-exact-query-TOP";return false;}
            if(!ground.TryExactTop(hit.x,hit.z,out double hitTop,out TopTriangle[] hitTriangles))
                return TryBoundaryRayAttribution(ground,a,b,c,query,hit,ulpX,ulpZ,
                    halfWidth,halfDepth,queryTop,queryTriangles,out boundaryProof,out topError,out failure);
            topError=Math.Abs(hit.y-hitTop);
            if(topError>.0015){failure="hit-TOP-height";return false;}
            if(Math.Abs((double)hit.x-query.x)/ulpX>2||Math.Abs((double)hit.z-query.y)/ulpZ>2)
            {failure="ray-XZ-coordinate-budget";return false;}
            if(!TrianglePlaneHeight(a,b,c,query.x,query.y,out double reportedQuery)
                ||!TrianglePlaneHeight(a,b,c,hit.x,hit.z,out double reportedHit))
            {failure="degenerate-reported-plane";return false;}
            if(Math.Abs(hit.y-reportedHit)>.0015)
            {failure="reported-plane-height";return false;}
            double outside=TriangleBoxDistance(a,b,c,hit.x,hit.z,ulpX,ulpZ);
            if(outside<=2)return true;
            var queryAdjacent=queryTriangles.Where(t=>SharedXYZEdge(a,b,c,t)).ToArray();
            var hitAdjacent=hitTriangles.Where(t=>SharedXYZEdge(a,b,c,t)).ToArray();
            if(queryAdjacent.Length==0||hitAdjacent.Length==0)
            {
                if(ground.TryClosedIndexedStar(reportedTriangleId,a,b,c,query,hit,
                    queryTop,queryTriangles,hitTop,hitTriangles,out junctionProof))return true;
                failure="outside-reported-face-without-exact-shared-TOP-edge";return false;
            }
            double queryPlaneDelta=Math.Abs(reportedQuery-queryTop),hitPlaneDelta=Math.Abs(reportedHit-hitTop);
            if(queryPlaneDelta>.0015||hitPlaneDelta>.0015)
            {failure="adjacent-plane-TOP-disagreement";return false;}
            object Tri(TopTriangle t)=>new {triangle=t.id,height=t.height,
                a=new{x=t.a.x,y=t.a.y,z=t.a.z},b=new{x=t.b.x,y=t.b.y,z=t.b.z},c=new{x=t.c.x,y=t.c.y,z=t.c.z}};
            adjacentProof=new {rawOutsideBoxUlp=outside,queryTop,hitTop,hitTopError=topError,
                reportedQuery,reportedHit,queryPlaneDelta,hitPlaneDelta,
                reported=new {a=new{x=a.x,y=a.y,z=a.z},b=new{x=b.x,y=b.y,z=b.z},c=new{x=c.x,y=c.y,z=c.z}},
                exactQueryTOP=queryAdjacent.Select(Tri).ToArray(),exactHitTOP=hitAdjacent.Select(Tri).ToArray()};
            return true;
        }
        private static void CheckNumericFixtures()
        {
            var tiny=new RoaSectorSurface.Profile {gain=160,
                waterVertices=new[]{new RoaSectorSurface.Point{x=0,z=0,h=1},
                    new RoaSectorSurface.Point{x=.001f,z=0,h=1},
                    new RoaSectorSurface.Point{x=0,z=.0005f,h=1}},
                waterIndices=new[]{0,1,2},waterEdges=Array.Empty<RoaSectorSurface.Edge>()};
            var tinySample=RoaSectorSurface.WaterAt(tiny,.0002f,.0001f);
            if(!tinySample.Inside||Math.Abs(tinySample.Height-1)>1e-7)
                throw new InvalidOperationException("Small native water fan fixture failed");
            var vertices=new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(0,0,1)};
            var ids=new[]{0,1,2};
            var fan=new RetainedWaterCrossSection(vertices,ids);
            var ground=new RetainedWaterCrossSection(vertices.Select(v=>v+Vector3.down).ToArray(),ids);
            var native=new RoaSectorSurface.Profile {waterVertices=vertices.Select(v=>new RoaSectorSurface.Point{x=v.x,z=v.z,h=v.y}).ToArray(),waterIndices=ids};
            if(fan.Measure(0,0,1,-1).found||!fan.TryCornerWitness(native,ground,0,0,out _))
                throw new InvalidOperationException("Positive tangent-corner fixture failed");
            if(fan.TryCornerWitness(native,ground,-.0000001,0,out _))
                throw new InvalidOperationException("Outside corner fixture accepted");
            var dry=new RetainedWaterCrossSection(vertices.Select(v=>v+Vector3.up*.0001f).ToArray(),ids);
            if(fan.TryCornerWitness(native,dry,0,0,out _))
                throw new InvalidOperationException("Water under dry ground fixture accepted");
            var top=new RetainedWaterCrossSection(vertices.Select(v=>v+Vector3.down)
                .Concat(vertices.Select(v=>v+Vector3.up*.0001f)).ToArray(),new[]{0,1,2,3,4,5});
            if(fan.TryCornerWitness(native,top,0,0,out _))
                throw new InvalidOperationException("Lower overlapping ground fixture accepted");
            var line=new RetainedWaterCrossSection(new[]{vertices[0],vertices[1],new Vector3(2,0,0)},ids);
            if(line.TryCornerWitness(native,ground,0,0,out _))
                throw new InvalidOperationException("Line-only corner fixture accepted");
            native.waterVertices=native.waterVertices.Select(v=>new RoaSectorSurface.Point{x=v.x+2,z=v.z,h=v.h}).ToArray();
            if(fan.TryCornerWitness(native,ground,0,0,out _))
                throw new InvalidOperationException("Native-outside corner fixture accepted");
            var a=new Vector3(0,0,0);var b=new Vector3(10,0,0);var c=new Vector3(0,0,10);
            if(Math.Abs(TriangleBoxDistance(a,b,c,7,7,1,1)-2)>1e-12
                ||TriangleBoxDistance(a,b,c,8,8,1,1)<=2)
                throw new InvalidOperationException("Rectangular coordinate-budget fixture failed");
            CheckRaySurfaceFixtures();
            CheckDomainCornerFixtures();
            CheckPointOnlySeamFixtures();
        }
        private static void CheckPointOnlySeamFixtures()
        {
            var own=new RoaSectorSurface.Profile {zoneId="corner-own",width=2,depth=2,
                mapMinX=0,mapMinY=1,mapSpan=1,gain=160,waterEdges=Array.Empty<RoaSectorSurface.Edge>(),
                waterVertices=new[]{new RoaSectorSurface.Point{x=1,z=1,h=0},
                    new RoaSectorSurface.Point{x=1,z=.5f,h=0},
                    new RoaSectorSurface.Point{x=.9f,z=.5f,h=0}},waterIndices=new[]{0,1,2}};
            var neighbor=new RoaSectorSurface.Profile {zoneId="corner-neighbor",width=2,depth=2,
                mapMinX=0,mapMinY=0,mapSpan=1,gain=160,waterEdges=Array.Empty<RoaSectorSurface.Edge>(),
                waterVertices=Array.Empty<RoaSectorSurface.Point>(),waterIndices=Array.Empty<int>()};
            Mesh ownMesh=new Mesh(),neighborMesh=new Mesh(),floorMesh=new Mesh();
            try
            {
                ownMesh.vertices=own.waterVertices.Select(v=>v.Vector).ToArray();
                ownMesh.triangles=own.waterIndices;
                neighborMesh.vertices=Array.Empty<Vector3>();neighborMesh.triangles=Array.Empty<int>();
                floorMesh.vertices=new[]{new Vector3(-1,-1,-1),new Vector3(1,-1,-1),
                    new Vector3(1,-1,1),new Vector3(-1,-1,1)};
                floorMesh.triangles=new[]{0,1,2,0,2,3};
                var savedWet=new RetainedWaterCrossSection(ownMesh);
                var savedGround=new RetainedWaterCrossSection(floorMesh);
                bool Valid(RoaSectorSurface.Profile source,Mesh saved,Mesh rebuilt,float x,float z,
                    RoaSectorSurface.Profile other,Mesh dry)=>TryPointOnlyWetCorner(source,other,saved,rebuilt,dry,
                    new RetainedWaterCrossSection(saved),savedGround,x,z,1,-1,
                    RoaSectorSurface.WaterAt(source,x,z),RoaSectorSurface.WaterAt(other,1,-1),
                    true,false,out _);
                if(!Valid(own,ownMesh,ownMesh,1,1,neighbor,neighborMesh))
                    throw new InvalidOperationException("Point-only positive wet corner rejected");
                float beforeCorner=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(1f)-1);
                if(Valid(own,ownMesh,ownMesh,1,beforeCorner,neighbor,neighborMesh))
                    throw new InvalidOperationException("Off-corner seam mismatch accepted");
                var span=new Mesh();
                try
                {
                    span.vertices=new[]{new Vector3(1,0,1),new Vector3(1,0,.5f),new Vector3(.95f,0,1)};
                    span.triangles=new[]{0,1,2};
                    if(Valid(own,span,span,1,1,neighbor,neighborMesh))
                        throw new InvalidOperationException("Positive wet edge interval accepted as point-only");
                }
                finally{Object.DestroyImmediate(span);}
                var line=new Mesh();
                try
                {
                    line.vertices=new[]{new Vector3(1,0,1),new Vector3(.9f,0,1),new Vector3(.8f,0,1)};
                    line.triangles=new[]{0,1,2};
                    if(Valid(own,line,line,1,1,neighbor,neighborMesh))
                        throw new InvalidOperationException("Zero-area water fan accepted");
                }
                finally{Object.DestroyImmediate(line);}
                var shifted=new RoaSectorSurface.Profile {zoneId="wrong-native-corner",width=2,depth=2,
                    mapMinX=0,mapMinY=1,mapSpan=1,gain=160,waterEdges=Array.Empty<RoaSectorSurface.Edge>(),
                    waterVertices=own.waterVertices.Select(v=>new RoaSectorSurface.Point{x=v.x-1,z=v.z,h=v.h}).ToArray(),
                    waterIndices=new[]{0,1,2}};
                if(Valid(shifted,ownMesh,ownMesh,1,1,neighbor,neighborMesh))
                    throw new InvalidOperationException("Native/saved corner mismatch accepted");
            }
            finally{Object.DestroyImmediate(ownMesh);Object.DestroyImmediate(neighborMesh);Object.DestroyImmediate(floorMesh);}
        }
        private static void CheckDomainCornerFixtures()
        {
            var vertices=new[]{new Vector3(0,0,1),new Vector3(1,0,1),new Vector3(0,0,2)};
            var ids=new[]{0,1,2};
            var native=new RoaSectorSurface.Profile{waterVertices=vertices.Select(v=>
                new RoaSectorSurface.Point{x=v.x,z=v.z,h=v.y}).ToArray(),waterIndices=ids};
            var boundary=NativeWaterBoundary(native);
            var fan=new RetainedWaterCrossSection(vertices,ids);
            var ground=new RetainedWaterCrossSection(vertices.Select(v=>v+Vector3.down).ToArray(),ids);
            bool Valid(RoaSectorSurface.Profile profile,List<RoaSectorSurface.Edge> edges,
                RetainedWaterCrossSection saved,RetainedWaterCrossSection floor,bool endpoint,
                double x,double z,double height)=>TryDomainCornerWitness(profile,edges,saved,floor,
                    endpoint,x,z,height,out _,out _,out _,out _);
            if(fan.Measure(0,1,1,-1).found||!Valid(native,boundary,fan,ground,true,0,1,0))
                throw new InvalidOperationException("Positive domain tangent-corner fixture failed");
            if(Valid(native,boundary,fan,ground,false,0,1,0))
                throw new InvalidOperationException("Domain interior sample used endpoint fallback");
            if(Valid(native,boundary,fan,ground,true,-.0000001,1,0))
                throw new InvalidOperationException("Outside saved fan used domain corner fallback");
            var line=new RetainedWaterCrossSection(new[]{vertices[0],vertices[1],new Vector3(2,0,1)},ids);
            if(Valid(native,boundary,line,ground,true,0,1,0))
                throw new InvalidOperationException("Line fan used domain corner fallback");
            var outside=new RoaSectorSurface.Profile{waterVertices=native.waterVertices.Select(v=>
                new RoaSectorSurface.Point{x=v.x+2,z=v.z,h=v.h}).ToArray(),waterIndices=ids};
            if(Valid(outside,boundary,fan,ground,true,0,1,0))
                throw new InvalidOperationException("Native-outside witness used domain corner fallback");
            var dry=new RetainedWaterCrossSection(vertices.Select(v=>v+Vector3.up*.0001f).ToArray(),ids);
            if(Valid(native,boundary,fan,dry,true,0,1,0))
                throw new InvalidOperationException("Dry TOP used domain corner fallback");
            var stacked=new RetainedWaterCrossSection(vertices.Select(v=>v+Vector3.down)
                .Concat(vertices.Select(v=>v+Vector3.up*.0001f)).ToArray(),new[]{0,1,2,3,4,5});
            if(Valid(native,boundary,fan,stacked,true,0,1,0))
                throw new InvalidOperationException("Lower overlapping ground used domain corner fallback");
            var missing=new RetainedWaterCrossSection(vertices.Select(v=>v+Vector3.right*2).ToArray(),ids);
            if(Valid(native,boundary,fan,missing,true,0,1,0))
                throw new InvalidOperationException("Missing exact query TOP used domain corner fallback");
            if(Valid(native,boundary,fan,ground,true,.00006,1.00006,0))
                throw new InvalidOperationException("Domain distance over 50 micrometres accepted");
            if(Valid(native,boundary,fan,ground,true,0,1,.0016))
                throw new InvalidOperationException("Domain planned height error 1.6 mm accepted");
            var wrongWater=new RetainedWaterCrossSection(vertices.Select(v=>v+Vector3.up*.0016f).ToArray(),ids);
            if(Valid(native,boundary,wrongWater,ground,true,0,1,0))
                throw new InvalidOperationException("Domain saved water height error 1.6 mm accepted");
        }
        private static void CheckRaySurfaceFixtures()
        {
            var a=new Vector3(0,0,0);var b=new Vector3(-1,0,1);
            var c=new Vector3(0,0,1);var d=new Vector3(1,0,0);
            var vertices=new[]{a,b,c,d};var ids=new[]{0,1,2,0,2,3};
            var ground=new RetainedWaterCrossSection(vertices,ids);
            var q=new Vector2(.0001f,.5f);var hit=new Vector3(q.x,0,q.y);
            const double ulp=.000001;
            bool Valid(RetainedWaterCrossSection surface,Vector3 ra,Vector3 rb,Vector3 rc,
                Vector2 query,Vector3 point)=>ValidateRaySurface(surface,ra,rb,rc,query,point,
                    ulp,ulp,160,160,0,out _,out _,out _,out _,out _);
            if(!ValidateRaySurface(ground,a,b,c,q,hit,ulp,ulp,160,160,0,out object adjacent,out _,out _,out _,out _)
                ||adjacent==null)
                throw new InvalidOperationException("Exact adjacent TOP provenance fixture failed");
            if(Valid(ground,a+Vector3.left*2,b+Vector3.left*2,c+Vector3.left*2,q,hit))
                throw new InvalidOperationException("Disconnected coplanar reported face accepted");
            if(Valid(ground,a,b,c,new Vector2(2,2),new Vector3(2,0,2))
                ||Valid(ground,a,b,c,q,new Vector3(2,0,2)))
                throw new InvalidOperationException("Missing exact query/hit TOP accepted");
            var overlapping=new RetainedWaterCrossSection(vertices.Concat(vertices.Select(v=>v+Vector3.up*.01f)).ToArray(),
                ids.Concat(ids.Select(i=>i+vertices.Length)).ToArray());
            if(Valid(overlapping,a,b,c,q,hit))
                throw new InvalidOperationException("Lower overlapping surface accepted over TOP");
            if(Valid(ground,a,b,c,q,hit+Vector3.up*.0016f))
                throw new InvalidOperationException("1.6 mm ray height defect accepted");
            if(Valid(ground,a+Vector3.up*.00001f,b,c,q,hit))
                throw new InvalidOperationException("Cracked XYZ edge accepted as exact adjacency");
            if(Valid(ground,a,b,c,q,hit+Vector3.right*.000003f))
                throw new InvalidOperationException("Three ULP ray-coordinate drift accepted");
            CheckBoundaryRayFixtures();
            CheckJunctionRayFixtures();
        }
        private static void CheckBoundaryRayFixtures()
        {
            var a=new Vector3(160,0,-1);var b=new Vector3(160,0,1);var c=new Vector3(159,0,0);
            var ground=new RetainedWaterCrossSection(new[]{a,b,c},new[]{0,1,2});
            float ux=RetainedWaterCrossSection.Ulp(160),uz=RetainedWaterCrossSection.Ulp(1);
            var query=new Vector2(160,.25f);
            bool Valid(RetainedWaterCrossSection surface,Vector3 ra,Vector3 rb,Vector3 rc,
                Vector2 q,Vector3 hit)=>ValidateRaySurface(surface,ra,rb,rc,q,hit,ux,uz,
                    160,160,0,out _,out _,out _,out _,out _);
            foreach(int count in new[]{1,2})
            {
                var hit=new Vector3(160+count*ux,0,query.y+uz);
                if(!ValidateRaySurface(ground,a,b,c,query,hit,ux,uz,160,160,0,
                    out object adjacent,out object boundary,out _,out _,out _)
                    ||adjacent!=null||boundary==null)
                    throw new InvalidOperationException("Legitimate boundary ray "+count+" ULP fixture failed");
            }
            if(Valid(ground,a,b,c,query,new Vector3(160+3*ux,0,query.y)))
                throw new InvalidOperationException("Boundary three ULP drift accepted");
            if(Valid(ground,a,b,c,new Vector2(160-ux,.25f),new Vector3(160+ux,0,.25f)))
                throw new InvalidOperationException("Interior query accepted as boundary ray");
            if(Valid(ground,a,b,c,new Vector2(160,1),new Vector3(160,0,1+uz)))
                throw new InvalidOperationException("Wrong outward axis accepted as boundary ray");
            if(Valid(ground,a,b,c,new Vector2(160,1),new Vector3(160+ux,0,1+uz)))
                throw new InvalidOperationException("Missing exact projected TOP accepted");
            if(Valid(ground,a+Vector3.left,b+Vector3.left,c+Vector3.left,query,
                new Vector3(160+ux,0,query.y)))
                throw new InvalidOperationException("Wrong reported boundary face accepted");
            var lower=new[]{a+Vector3.down*.0001f,b+Vector3.down*.0001f,c+Vector3.down*.0001f};
            var overlapping=new RetainedWaterCrossSection(new[]{a,b,c}.Concat(lower).ToArray(),new[]{0,1,2,3,4,5});
            if(Valid(overlapping,lower[0],lower[1],lower[2],query,new Vector3(160+ux,-.0001f,query.y)))
                throw new InvalidOperationException("Lower boundary face accepted over TOP");
            if(Valid(ground,a,b,c,query,new Vector3(160+ux,.0016f,query.y)))
                throw new InvalidOperationException("Boundary 1.6 mm height defect accepted");
            if(Valid(ground,a+Vector3.up*.00001f,b,c,query,new Vector3(160+ux,0,query.y)))
                throw new InvalidOperationException("Cracked XYZ boundary face accepted");
        }
        private static void CheckJunctionRayFixtures()
        {
            // Four indexed faces form a closed star. The reported south face
            // and exact north TOP share only the central vertex, not an edge.
            var vertices=new[]{new Vector3(0,0,0),new Vector3(1,0,0),
                new Vector3(0,0,1),new Vector3(-1,0,0),new Vector3(0,0,-1)};
            var ids=new[]{0,1,2,0,2,3,0,3,4,0,4,1};
            var q=new Vector2(.0001f,.0001f);var hit=new Vector3(q.x,0,q.y);
            bool Valid(Vector3[] vs,int[] triangles,Vector2 query,Vector3 point,
                out object junction)
            {
                var surface=new RetainedWaterCrossSection(vs,triangles);
                int first=3*2;
                return ValidateRaySurface(surface,vs[triangles[first]],vs[triangles[first+1]],vs[triangles[first+2]],
                    query,point,.000001,.000001,160,160,2,out _,out _,out junction,out _,out _);
            }
            if(!Valid(vertices,ids,q,hit,out object proof)||proof==null)
                throw new InvalidOperationException("Closed indexed junction fixture failed");
            if(Valid(vertices,ids.Take(9).ToArray(),q,hit,out _))
                throw new InvalidOperationException("Open junction fan accepted");
            if(Valid(vertices,ids.Concat(new[]{0,1,2}).ToArray(),q,hit,out _))
                throw new InvalidOperationException("Nonmanifold radial edge accepted");
            // Break the index connection with a geometrically identical vertex.
            var duplicate=vertices.Concat(new[]{vertices[0]}).ToArray();
            var disconnected=(int[])ids.Clone();disconnected[6]=5;disconnected[9]=5;
            if(Valid(duplicate,disconnected,q,hit,out _))
                throw new InvalidOperationException("Disconnected duplicate XYZ junction accepted");
            var crackVertices=(Vector3[])duplicate.Clone();crackVertices[5]+=Vector3.up*.00001f;
            if(Valid(crackVertices,disconnected,q,hit,out _))
                throw new InvalidOperationException("Split full-XYZ indexed junction crack accepted");
            var whollyDisconnected=vertices.Concat(vertices).ToArray();
            var disjoint=ids.Concat(ids.Select(i=>i+vertices.Length)).ToArray();
            // Query the first star but report a duplicate south face in the
            // second, disconnected star: no common indexed anchor may be used.
            var separatedSurface=new RetainedWaterCrossSection(whollyDisconnected,disjoint);
            if(ValidateRaySurface(separatedSurface,whollyDisconnected[5],whollyDisconnected[8],whollyDisconnected[9],
                q,hit,.000001,.000001,160,160,6,out _,out _,out _,out _,out _))
                throw new InvalidOperationException("Wholly disconnected coplanar XYZ star accepted");
            var cracked=(Vector3[])vertices.Clone();
            cracked[0]=new Vector3(0,.002f,0);
            // A second north surface preserves TOP at the query while the
            // reported star has an incompatible anchor/continuation height.
            var upper=vertices.Select(v=>v+Vector3.up*.01f).ToArray();
            if(Valid(vertices.Concat(upper).ToArray(),ids.Concat(ids.Select(i=>i+5)).ToArray(),q,hit,out _))
                throw new InvalidOperationException("Lower overlapping junction surface accepted");
            var nearUpper=vertices.Select(v=>v+Vector3.up*.0001f).ToArray();
            if(Valid(vertices.Concat(nearUpper).ToArray(),ids.Concat(ids.Select(i=>i+5)).ToArray(),q,hit,out _))
                throw new InvalidOperationException("Non-TOP indexed anchor accepted");
            if(Valid(cracked,ids,q,hit,out _))
                throw new InvalidOperationException("Cracked junction height accepted");
            var steep=(Vector3[])vertices.Clone();steep[4]=new Vector3(0,20, -1);
            if(Valid(steep,ids,q,hit,out _))
                throw new InvalidOperationException("Junction continuation 1.6 mm disagreement accepted");
            if(Valid(vertices,ids,q,hit+Vector3.up*.0016f,out _))
                throw new InvalidOperationException("Junction 1.6 mm hit height defect accepted");
            if(Valid(vertices,ids,q,hit+Vector3.right*.000003f,out _))
                throw new InvalidOperationException("Junction three ULP ray drift accepted");
            var folded=(Vector3[])vertices.Clone();folded[3]=new Vector3(1,0,-1);
            var foldedSurface=new RetainedWaterCrossSection(folded,ids);
            if(foldedSurface.TryExactTop(q.x,q.y,out double foldedTop,out TopTriangle[] foldedTriangles)
                &&foldedSurface.TryClosedIndexedStar(2,folded[0],folded[3],folded[4],q,hit,
                    foldedTop,foldedTriangles,foldedTop,foldedTriangles,out _))
                throw new InvalidOperationException("Folded overlapping angular fan accepted as closed star");
            var remote=new[]{new Vector3(2,0,2),new Vector3(3,0,2),new Vector3(2,0,3)};
            if(Valid(vertices.Concat(remote).ToArray(),ids.Concat(new[]{5,6,7}).ToArray(),
                new Vector2(2.1f,2.1f),new Vector3(2.1f,0,2.1f),out _))
                throw new InvalidOperationException("Distant query outside closed fan accepted");
        }
        // The water mesh has already discarded fan triangles below the native
        // area threshold. Measure the positive wet interval in those actual
        // saved float triangles; a fixed +/-5 cm test misses real thin strips.
        private sealed class RetainedWaterCrossSection
        {
            private const double Cell=2;
            private readonly Vector3[] vertices;
            private readonly int[] indices;
            private readonly Dictionary<long,List<int>> cells=new Dictionary<long,List<int>>();
            private static long Key(int x,int z)=>((long)x<<32)^(uint)z;
            private static double Cross(Vector3 a,Vector3 b,double x,double z)=>
                ((double)b.x-a.x)*(z-a.z)-((double)b.z-a.z)*(x-a.x);
            public static float Ulp(float value)
            {
                float positive=Mathf.Abs(value);
                if(positive==0)return float.Epsilon;
                int bits=BitConverter.ToInt32(BitConverter.GetBytes(positive),0);
                return BitConverter.ToSingle(BitConverter.GetBytes(bits+1),0)-positive;
            }
            public RetainedWaterCrossSection(Mesh mesh):this(mesh.vertices,mesh.triangles){}
            public RetainedWaterCrossSection(Vector3[] vertices,int[] indices)
            {
                this.vertices=vertices;this.indices=indices;
                for(int i=0;i<indices.Length;i+=3)
                {
                    Vector3 a=vertices[indices[i]],b=vertices[indices[i+1]],c=vertices[indices[i+2]];
                    int x0=(int)Math.Floor((Math.Min(a.x,Math.Min(b.x,c.x))-.1)/Cell),
                        x1=(int)Math.Floor((Math.Max(a.x,Math.Max(b.x,c.x))+.1)/Cell),
                        z0=(int)Math.Floor((Math.Min(a.z,Math.Min(b.z,c.z))-.1)/Cell),
                        z1=(int)Math.Floor((Math.Max(a.z,Math.Max(b.z,c.z))+.1)/Cell);
                    for(int x=x0;x<=x1;x++)for(int z=z0;z<=z1;z++)
                    {
                        long key=Key(x,z);
                        if(!cells.TryGetValue(key,out var rows))cells[key]=rows=new List<int>();
                        rows.Add(i);
                    }
                }
            }
            public WetSection Measure(float x,float z,float nx,float nz)
            {
                var intervals=new List<(double lo,double hi)>();
                if(!cells.TryGetValue(Key((int)Math.Floor(x/Cell),(int)Math.Floor(z/Cell)),out var rows))
                    return new WetSection{found=false,gap=-2};
                foreach(int id in rows)
                {
                    Vector3[] t={vertices[indices[id]],vertices[indices[id+1]],vertices[indices[id+2]]};
                    double signed=Cross(t[0],t[1],t[2].x,t[2].z),sign=Math.Sign(signed);
                    if(sign==0)continue;
                    double lo=-.1,hi=.1;
                    for(int j=0;j<3;j++)
                    {
                        Vector3 a=t[j],b=t[(j+1)%3];
                        double f=sign*Cross(a,b,x,z),d=sign*(((double)b.x-a.x)*nz-((double)b.z-a.z)*nx);
                        if(Math.Abs(d)<1e-15){if(f<0){lo=1;break;}continue;}
                        double root=-f/d;
                        if(d>0)lo=Math.Max(lo,root);else hi=Math.Min(hi,root);
                        if(lo>=hi)break;
                    }
                    if(hi-lo>1e-12)intervals.Add((lo,hi));
                }
                intervals.Sort((a,b)=>a.lo.CompareTo(b.lo));
                var merged=new List<(double lo,double hi)>();
                foreach(var row in intervals)
                {
                    if(merged.Count>0&&row.lo<=merged[merged.Count-1].hi+1e-10)
                    {var old=merged[merged.Count-1];merged[merged.Count-1]=(old.lo,Math.Max(old.hi,row.hi));}
                    else merged.Add(row);
                }
                double ulp=Math.Max(Ulp(x),Ulp(z)),allowed=Math.Max(.00002,2*ulp),best=double.PositiveInfinity;
                (double lo,double hi) selected=default;
                var representable=merged.Where(row=>row.hi-row.lo>=4*ulp)
                    .OrderBy(row=>row.lo>0?row.lo:row.hi<0?-row.hi:0).ToArray();
                foreach(var row in representable)
                {
                    double gap=row.lo>0?row.lo:row.hi<0?-row.hi:0;
                    if(gap>allowed)break;
                    selected=row;best=gap;break;
                }
                if(double.IsPositiveInfinity(best))foreach(var row in merged)
                {
                    double gap=row.lo>0?row.lo:row.hi<0?-row.hi:0;
                    if(gap<best){best=gap;selected=row;}
                }
                if(best>allowed||selected.hi-selected.lo<=0)
                    return new WetSection{found=false,gap=double.IsInfinity(best)?-1:(float)best,
                        intervalLo=selected.lo,intervalHi=selected.hi,
                        nearbyIntervals=string.Join(";",merged.OrderBy(row=>row.lo>0?row.lo:row.hi<0?-row.hi:0)
                            .Take(8).Select(row=>"["+row.lo.ToString("R")+","+row.hi.ToString("R")+"]"))};
                double inside=selected.lo>0?(selected.lo+selected.hi)/2:
                    selected.hi<0?(selected.lo+selected.hi)/2:
                    selected.hi>=-selected.lo?selected.hi/2:selected.lo/2;
                return new WetSection{found=true,width=(float)(selected.hi-selected.lo),gap=(float)best,
                    left=(float)Math.Max(0,selected.hi),right=(float)Math.Max(0,-selected.lo),
                    insideOffset=(float)inside,insideOffsetDouble=inside,floatUlp=(float)ulp,
                    intervalLo=selected.lo,intervalHi=selected.hi,
                    nearbyIntervals=string.Join(";",merged.OrderBy(row=>row.lo>0?row.lo:row.hi<0?-row.hi:0)
                        .Take(6).Select(row=>"["+row.lo.ToString("R")+","+row.hi.ToString("R")+"]"))};
            }
            public string Inspect(double x,double z)
            {
                if(!cells.TryGetValue(Key((int)Math.Floor(x/Cell),(int)Math.Floor(z/Cell)),out var rows))
                    return "no spatial bucket";
                double best=double.NegativeInfinity,bestHeight=double.NaN;
                int bestIndex=-1,inside=0;
                foreach(int id in rows)
                {
                    Vector3 a=vertices[indices[id]],b=vertices[indices[id+1]],c=vertices[indices[id+2]];
                    double den=Cross(a,b,c.x,c.z);
                    if(Math.Abs(den)<1e-12)continue;
                    double u=Cross(b,c,x,z)/den,v=Cross(c,a,x,z)/den,w=Cross(a,b,x,z)/den;
                    double smallest=Math.Min(u,Math.Min(v,w));
                    if(smallest>=0)inside++;
                    if(smallest>best){best=smallest;bestIndex=id;bestHeight=u*a.y+v*b.y+w*c.y;}
                }
                return "inside="+inside+" closestTriangle="+bestIndex+
                    " smallestBarycentric="+best.ToString("R")+
                    " doubleHeight="+bestHeight.ToString("R");
            }
            public bool TryCornerWitness(RoaSectorSurface.Profile profile,
                RetainedWaterCrossSection ground,double x,double z,out object proof)
            {
                bool found=TryCornerWitnessEvidence(profile,ground,x,z,out CornerWitnessEvidence evidence);
                proof=found?evidence.Report:null;return found;
            }
            public bool TryCornerWitnessEvidence(RoaSectorSurface.Profile profile,
                RetainedWaterCrossSection ground,double x,double z,out CornerWitnessEvidence evidence,
                TopTriangle[] requiredQueryTOP=null)
            {
                evidence=default;
                if(!cells.TryGetValue(Key((int)Math.Floor(x/Cell),(int)Math.Floor(z/Cell)),out var rows))return false;
                foreach(int id in rows)
                {
                    if(requiredQueryTOP!=null&&!requiredQueryTOP.Any(t=>t.id==id/3))continue;
                    Vector3 a=vertices[indices[id]],b=vertices[indices[id+1]],c=vertices[indices[id+2]];
                    double den=Cross(a,b,c.x,c.z),sign=Math.Sign(den);
                    if(Math.Abs(den)<1e-7)continue;
                    double sa=sign*Cross(b,c,x,z),sb=sign*Cross(c,a,x,z),sc=sign*Cross(a,b,x,z);
                    if(sa<0||sb<0||sc<0)continue;
                    double cx=((double)a.x+b.x+c.x)/3,cz=((double)a.z+b.z+c.z)/3;
                    double distance=Math.Sqrt((cx-x)*(cx-x)+(cz-z)*(cz-z));
                    foreach(double fraction in new[]{.001,.01,.1,.5})
                    {
                        double t=distance>0?Math.Min(fraction,.05/distance):fraction;
                        double wx=x+(cx-x)*t,wz=z+(cz-z)*t;
                        double wa=sign*Cross(b,c,wx,wz),wb=sign*Cross(c,a,wx,wz),wc=sign*Cross(a,b,wx,wz);
                        if(wa<=0||wb<=0||wc<=0)continue;
                        double savedHeight=(wa*a.y+wb*b.y+wc*c.y)/Math.Abs(den);
                        if(!ground.TryExactHeight(wx,wz,out double groundHeight)||groundHeight>savedHeight)continue;
                        for(int native=0;native<profile.waterIndices.Length;native+=3)
                        {
                            Vector3 na=profile.waterVertices[profile.waterIndices[native]].Vector,
                                nb=profile.waterVertices[profile.waterIndices[native+1]].Vector,
                                nc=profile.waterVertices[profile.waterIndices[native+2]].Vector;
                            double nd=Cross(na,nb,nc.x,nc.z),ns=Math.Sign(nd);
                            if(Math.Abs(nd)<1e-12)continue;
                            double nua=ns*Cross(nb,nc,wx,wz),nub=ns*Cross(nc,na,wx,wz),nuc=ns*Cross(na,nb,wx,wz);
                            if(nua<=0||nub<=0||nuc<=0)continue;
                            double nativeHeight=(nua*na.y+nub*nb.y+nuc*nc.y)/Math.Abs(nd);
                            if(Math.Abs(savedHeight-nativeHeight)>.0015)continue;
                            evidence=new CornerWitnessEvidence {triangle=id/3,twiceArea=Math.Abs(den),
                                endpointAreas=new[]{sa,sb,sc},x=wx,z=wz,savedHeight=savedHeight,
                                groundHeight=groundHeight,nativeHeight=nativeHeight,nativeTriangle=native/3};
                            return true;
                        }
                    }
                }
                return false;
            }
            public bool TryExactHeight(double x,double z,out double height)
            {
                height=double.NegativeInfinity;
                if(!cells.TryGetValue(Key((int)Math.Floor(x/Cell),(int)Math.Floor(z/Cell)),out var rows))return false;
                bool found=false;
                foreach(int id in rows)
                {
                    Vector3 a=vertices[indices[id]],b=vertices[indices[id+1]],c=vertices[indices[id+2]];
                    if(!TriangleHeightExact(a,b,c,x,z,out double candidate))continue;
                    height=Math.Max(height,candidate);found=true;
                }
                return found;
            }
            public bool TryExactTop(double x,double z,out double height,out TopTriangle[] top)
            {
                height=double.NegativeInfinity;top=Array.Empty<TopTriangle>();
                if(!cells.TryGetValue(Key((int)Math.Floor(x/Cell),(int)Math.Floor(z/Cell)),out var rows))return false;
                var matches=new List<TopTriangle>();
                foreach(int id in rows)
                {
                    Vector3 a=vertices[indices[id]],b=vertices[indices[id+1]],c=vertices[indices[id+2]];
                    if(!TriangleHeightExact(a,b,c,x,z,out double value))continue;
                    if(value>height){height=value;matches.Clear();}
                    if(value==height)matches.Add(new TopTriangle{id=id/3,a=a,b=b,c=c,height=value});
                }
                top=matches.ToArray();return top.Length>0;
            }
            // Prove one complete indexed star, rather than admitting a face
            // merely because another coplanar triangle is spatially nearby.
            public bool TryClosedIndexedStar(int reportedId,Vector3 a,Vector3 b,Vector3 c,
                Vector2 query,Vector3 hit,double queryTop,TopTriangle[] queryTriangles,
                double hitTop,TopTriangle[] hitTriangles,out object proof)
            {
                proof=null;
                if(reportedId<0||reportedId>=indices.Length/3)return false;
                int offset=3*reportedId;
                if(!SameXYZ(a,vertices[indices[offset]])||!SameXYZ(b,vertices[indices[offset+1]])
                    ||!SameXYZ(c,vertices[indices[offset+2]]))return false;
                bool HasIndex(TopTriangle t,int vertex)=>indices[3*t.id]==vertex
                    ||indices[3*t.id+1]==vertex||indices[3*t.id+2]==vertex;
                var anchors=new[]{indices[offset],indices[offset+1],indices[offset+2]}
                    .Distinct().Where(v=>queryTriangles.Any(t=>HasIndex(t,v))
                        &&hitTriangles.Any(t=>HasIndex(t,v))).ToArray();
                foreach(int anchor in anchors)
                {
                    Vector3 center=vertices[anchor];
                    if(!TryExactTop(center.x,center.z,out double anchorTop,out TopTriangle[] anchorTriangles)
                        ||anchorTop!=center.y)continue;
                    var faces=new List<int>();
                    var radial=new Dictionary<int,List<int>>();
                    var links=new Dictionary<(int,int),List<int>>();
                    bool valid=true;int winding=0;
                    for(int id=0;id<indices.Length/3;id++)
                    {
                        var face=new[]{indices[3*id],indices[3*id+1],indices[3*id+2]};
                        if(!face.Contains(anchor))continue;
                        if(face.Distinct().Count()!=3){valid=false;break;}
                        Vector3 fa=vertices[face[0]],fb=vertices[face[1]],fc=vertices[face[2]];
                        double signed=Cross(fa,fb,fc.x,fc.z);
                        if(Math.Abs(signed)<1e-12){valid=false;break;}
                        int direction=Math.Sign(signed);
                        if(winding!=0&&winding!=direction){valid=false;break;}
                        winding=direction;faces.Add(id);
                        int[] other=face.Where(v=>v!=anchor).ToArray();
                        foreach(int vertex in other)
                        {
                            if(!radial.TryGetValue(vertex,out var adjacent))radial[vertex]=adjacent=new List<int>();
                            adjacent.Add(id);
                        }
                        var key=(Math.Min(other[0],other[1]),Math.Max(other[0],other[1]));
                        if(!links.TryGetValue(key,out var linked))links[key]=linked=new List<int>();
                        linked.Add(id);
                    }
                    if(!valid||faces.Count<3||radial.Count!=faces.Count
                        ||radial.Values.Any(rows=>rows.Count!=2)||links.Values.Any(rows=>rows.Count!=1))continue;
                    bool Upper(int v){Vector3 p=vertices[v];double dx=(double)p.x-center.x,dz=(double)p.z-center.z;
                        return dz>0||(dz==0&&dx>=0);}
                    double RayCross(int u,int v)=>((double)vertices[u].x-center.x)*((double)vertices[v].z-center.z)
                        -((double)vertices[u].z-center.z)*((double)vertices[v].x-center.x);
                    var ring=radial.Keys.ToList();
                    ring.Sort((u,v)=>Upper(u)!=Upper(v)?(Upper(u)?-1:1):
                        RayCross(u,v)>0?-1:RayCross(u,v)<0?1:u.CompareTo(v));
                    var cycle=new List<int>();
                    for(int i=0;i<ring.Count;i++)
                    {
                        int u=ring[i],v=ring[(i+1)%ring.Count];
                        // Positive cross means a nonzero angular sector smaller
                        // than pi. Exactly one indexed face must fill each
                        // consecutive sector, including the wrap at 360 degrees.
                        var key=(Math.Min(u,v),Math.Max(u,v));
                        if(RayCross(u,v)<=0||!links.TryGetValue(key,out var linked)||linked.Count!=1)
                        {valid=false;break;}
                        cycle.Add(linked[0]);
                    }
                    if(!valid||cycle.Distinct().Count()!=faces.Count||!cycle.Contains(reportedId)
                        ||queryTriangles.Any(t=>!cycle.Contains(t.id))||hitTriangles.Any(t=>!cycle.Contains(t.id))
                        ||faces.Any(id=>!anchorTriangles.Any(t=>t.id==id))
                        ||anchorTriangles.Any(t=>!cycle.Contains(t.id)))continue;
                    var planeRows=new List<object>();
                    double maxPlaneTopDelta=0,maxHitPlaneDelta=0;
                    foreach(int id in cycle)
                    {
                        Vector3 fa=vertices[indices[3*id]],fb=vertices[indices[3*id+1]],fc=vertices[indices[3*id+2]];
                        if(!TrianglePlaneHeight(fa,fb,fc,query.x,query.y,out double queryPlane)
                            ||!TrianglePlaneHeight(fa,fb,fc,hit.x,hit.z,out double hitPlane))
                        {valid=false;break;}
                        double delta=Math.Max(Math.Abs(queryPlane-queryTop),Math.Abs(hitPlane-hitTop)),
                            actualDelta=Math.Max(Math.Abs(hit.y-queryPlane),Math.Abs(hit.y-hitPlane));
                        maxPlaneTopDelta=Math.Max(maxPlaneTopDelta,delta);
                        maxHitPlaneDelta=Math.Max(maxHitPlaneDelta,actualDelta);
                        if(delta>.0015||actualDelta>.0015){valid=false;break;}
                        planeRows.Add(new {triangle=id,queryPlane,hitPlane,planeTopDelta=delta,hitPlaneDelta=actualDelta});
                    }
                    if(!valid||Math.Abs(hit.y-queryTop)>.0015||Math.Abs(hit.y-hitTop)>.0015)continue;
                    proof=new {anchorIndex=anchor,anchor=new{x=center.x,y=center.y,z=center.z},anchorTop,
                        reportedTriangle=reportedId,cycle=cycle.ToArray(),ringIndices=ring.ToArray(),
                        radialEdges=ring.Select(v=>new {a=anchor,b=v,faces=radial[v].ToArray()}).ToArray(),
                        exactQueryTOP=queryTriangles.Select(t=>t.id).ToArray(),
                        exactHitTOP=hitTriangles.Select(t=>t.id).ToArray(),queryTop,hitTop,
                        maxPlaneTopDelta,maxHitPlaneDelta,planeRows};
                    return true;
                }
                return false;
            }
        }
        private static bool TriangleHeightExact(Vector3 a,Vector3 b,Vector3 c,double x,double z,out double height)
        {
            height=double.NaN;
            double den=((double)b.x-a.x)*((double)c.z-a.z)-((double)b.z-a.z)*((double)c.x-a.x);
            if(Math.Abs(den)<1e-12)return false;
            double u=(((double)b.x-x)*((double)c.z-z)-((double)b.z-z)*((double)c.x-x))/den;
            double v=(((double)c.x-x)*((double)a.z-z)-((double)c.z-z)*((double)a.x-x))/den;
            // Compute the third oriented area directly. At an exact saved
            // boundary vertex/edge, 1-u-v can become -2.8e-17 even when the
            // signed edge area is exactly zero in the saved float geometry.
            double w=(((double)a.x-x)*((double)b.z-z)-((double)a.z-z)*((double)b.x-x))/den;
            if(u<0||v<0||w<0)return false;
            height=u*a.y+v*b.y+w*c.y;
            return true;
        }
        private static bool TrianglePlaneHeight(Vector3 a,Vector3 b,Vector3 c,double x,double z,out double height)
        {
            height=double.NaN;
            double den=((double)b.x-a.x)*((double)c.z-a.z)-((double)b.z-a.z)*((double)c.x-a.x);
            if(Math.Abs(den)<1e-12)return false;
            double u=(((double)b.x-x)*((double)c.z-z)-((double)b.z-z)*((double)c.x-x))/den;
            double v=(((double)c.x-x)*((double)a.z-z)-((double)c.z-z)*((double)a.x-x))/den;
            height=u*a.y+v*b.y+(1-u-v)*c.y;return true;
        }
        private static double TriangleDistanceXZ(Vector3 a,Vector3 b,Vector3 c,double x,double z)
        {
            if(TriangleHeightExact(a,b,c,x,z,out _))return 0;
            double nearest=double.PositiveInfinity;
            foreach(var edge in new[]{(a,b),(b,c),(c,a)})
            {
                double dx=(double)edge.Item2.x-edge.Item1.x,
                    dz=(double)edge.Item2.z-edge.Item1.z;
                double length=dx*dx+dz*dz;
                double t=length>0?Math.Max(0,Math.Min(1,((x-edge.Item1.x)*dx+(z-edge.Item1.z)*dz)/length)):0;
                nearest=Math.Min(nearest,Math.Sqrt(Math.Pow(x-edge.Item1.x-t*dx,2)
                    +Math.Pow(z-edge.Item1.z-t*dz,2)));
            }
            return nearest;
        }
        // The ray's coordinate budget is a rectangle, not a circle. In
        // particular, two ULPs on both axes remain inside that same budget.
        private static double TriangleBoxDistance(Vector3 a,Vector3 b,Vector3 c,
            double x,double z,double ulpX,double ulpZ)
        {
            if(TriangleHeightExact(a,b,c,x,z,out _))return 0;
            double best=double.PositiveInfinity;
            foreach(var edge in new[]{(a,b),(b,c),(c,a)})
            {
                double ax=(edge.Item1.x-x)/ulpX,az=(edge.Item1.z-z)/ulpZ,
                    dx=((double)edge.Item2.x-edge.Item1.x)/ulpX,
                    dz=((double)edge.Item2.z-edge.Item1.z)/ulpZ;
                void At(double t){if(t>=0&&t<=1)best=Math.Min(best,
                    Math.Max(Math.Abs(ax+dx*t),Math.Abs(az+dz*t)));}
                At(0);At(1);
                if(dx!=0)At(-ax/dx);if(dz!=0)At(-az/dz);
                if(dx!=dz)At((az-ax)/(dx-dz));
                if(dx!=-dz)At((-az-ax)/(dx+dz));
            }
            return best;
        }
        private static string InspectGroundTriangles(Vector3[] vertices,int[] indices,float x,float z)
        {
            var rows=new List<(int triangle,double height,double normalY,double minBarycentric,
                Vector3 a,Vector3 b,Vector3 c)>();
            for(int i=0;i<indices.Length;i+=3)
            {
                Vector3 a=vertices[indices[i]],b=vertices[indices[i+1]],c=vertices[indices[i+2]];
                if(x<Mathf.Min(a.x,b.x,c.x)-.0001f||x>Mathf.Max(a.x,b.x,c.x)+.0001f
                    ||z<Mathf.Min(a.z,b.z,c.z)-.0001f||z>Mathf.Max(a.z,b.z,c.z)+.0001f)continue;
                double cross=((double)b.x-a.x)*((double)c.z-a.z)-((double)b.z-a.z)*((double)c.x-a.x);
                if(Math.Abs(cross)<1e-12)continue;
                double u=(((double)b.x-x)*((double)c.z-z)-((double)b.z-z)*((double)c.x-x))/cross;
                double v=(((double)c.x-x)*((double)a.z-z)-((double)c.z-z)*((double)a.x-x))/cross;
                double w=1-u-v,min=Math.Min(u,Math.Min(v,w));
                if(min<-.00002)continue;
                double h=u*a.y+v*b.y+w*c.y;
                rows.Add((i/3,h,-cross,min,a,b,c));
            }
            return JsonConvert.SerializeObject(rows.OrderByDescending(row=>row.height).Take(8)
                .Select(row=>new {row.triangle,row.height,row.normalY,row.minBarycentric,
                    vertices=new[]{new {row.a.x,row.a.y,row.a.z},new {row.b.x,row.b.y,row.b.z},
                        new {row.c.x,row.c.y,row.c.z}}}));
        }
        private static bool TryNativeWaterHeightExact(RoaSectorSurface.Profile profile,double x,double z,out double height)
        {
            height=double.NegativeInfinity;bool found=false;
            for(int i=0;i<profile.waterIndices.Length;i+=3)
            {
                Vector3 a=profile.waterVertices[profile.waterIndices[i]].Vector,
                    b=profile.waterVertices[profile.waterIndices[i+1]].Vector,
                    c=profile.waterVertices[profile.waterIndices[i+2]].Vector;
                if(!TriangleHeightExact(a,b,c,x,z,out double candidate))continue;
                height=Math.Max(height,candidate);found=true;
            }
            return found;
        }
        private static bool TryExactRetainedNativeIntersection(RoaSectorSurface.Profile profile,
            RetainedWaterCrossSection retained,double x,double z,double nx,double nz,WetSection section,
            out double savedHeight,out double nativeHeight,out double overlapWidth)
        {
            savedHeight=double.NaN;nativeHeight=double.NaN;overlapWidth=0;
            for(int i=0;i<profile.waterIndices.Length;i+=3)
            {
                Vector3[] triangle={profile.waterVertices[profile.waterIndices[i]].Vector,
                    profile.waterVertices[profile.waterIndices[i+1]].Vector,
                    profile.waterVertices[profile.waterIndices[i+2]].Vector};
                double den=((double)triangle[1].x-triangle[0].x)*((double)triangle[2].z-triangle[0].z)
                    -((double)triangle[1].z-triangle[0].z)*((double)triangle[2].x-triangle[0].x);
                if(Math.Abs(den)<1e-12)continue;
                double sign=Math.Sign(den),lo=section.intervalLo,hi=section.intervalHi;
                for(int edge=0;edge<3;edge++)
                {
                    Vector3 a=triangle[edge],b=triangle[(edge+1)%3];
                    double dx=(double)b.x-a.x,dz=(double)b.z-a.z;
                    double f=sign*(dx*(z-a.z)-dz*(x-a.x));
                    double d=sign*(dx*nz-dz*nx);
                    if(Math.Abs(d)<1e-15){if(f<0){lo=1;break;}continue;}
                    double root=-f/d;
                    if(d>0)lo=Math.Max(lo,root);else hi=Math.Min(hi,root);
                    if(lo>=hi)break;
                }
                if(hi-lo<=1e-12)continue;
                double offset=(lo+hi)/2,px=x+nx*offset,pz=z+nz*offset;
                if(!retained.TryExactHeight(px,pz,out double saved)
                    ||!TriangleHeightExact(triangle[0],triangle[1],triangle[2],px,pz,out double native))continue;
                if(hi-lo<=overlapWidth)continue;
                overlapWidth=hi-lo;savedHeight=saved;nativeHeight=native;
            }
            return overlapWidth>0;
        }
        private static string NativeEdgeKey(RoaSectorSurface.Point a,RoaSectorSurface.Point b)
        {
            string first=Mathf.RoundToInt(a.x*10000)+","+Mathf.RoundToInt(a.z*10000),
                second=Mathf.RoundToInt(b.x*10000)+","+Mathf.RoundToInt(b.z*10000);
            return string.CompareOrdinal(first,second)<0?first+"|"+second:second+"|"+first;
        }
        private static List<RoaSectorSurface.Edge> NativeWaterBoundary(RoaSectorSurface.Profile profile)
        {
            var counts=new Dictionary<string,int>();var rows=new Dictionary<string,RoaSectorSurface.Edge>();
            for(int i=0;i<profile.waterIndices.Length;i+=3)
                for(int j=0;j<3;j++)
                {
                    var a=profile.waterVertices[profile.waterIndices[i+j]];
                    var b=profile.waterVertices[profile.waterIndices[i+(j+1)%3]];
                    string key=NativeEdgeKey(a,b);
                    counts[key]=counts.TryGetValue(key,out int count)?count+1:1;
                    rows[key]=new RoaSectorSurface.Edge{a=a,b=b};
                }
            return counts.Where(row=>row.Value==1).Select(row=>rows[row.Key]).ToList();
        }
        private static float NativeBoundaryDistance(List<RoaSectorSurface.Edge> edges,float x,float z)
        {
            float nearest=float.PositiveInfinity;
            foreach(var edge in edges)
            {
                float dx=edge.b.x-edge.a.x,dz=edge.b.z-edge.a.z;
                float t=Mathf.Clamp01(((x-edge.a.x)*dx+(z-edge.a.z)*dz)/(dx*dx+dz*dz));
                nearest=Mathf.Min(nearest,Vector2.Distance(new Vector2(x,z),
                    new Vector2(edge.a.x+t*dx,edge.a.z+t*dz)));
            }
            return nearest;
        }
        private static double NativeBoundaryDistanceExact(List<RoaSectorSurface.Edge> edges,double x,double z)
        {
            double nearest=double.PositiveInfinity;
            foreach(var edge in edges)
            {
                double dx=(double)edge.b.x-edge.a.x,dz=(double)edge.b.z-edge.a.z;
                double length=dx*dx+dz*dz;
                double t=length>0?Math.Max(0,Math.Min(1,((x-edge.a.x)*dx+(z-edge.a.z)*dz)/length)):0;
                double ex=x-edge.a.x-t*dx,ez=z-edge.a.z-t*dz;
                nearest=Math.Min(nearest,Math.Sqrt(ex*ex+ez*ez));
            }
            return nearest;
        }
        private static double NativeBoundaryHeightExact(List<RoaSectorSurface.Edge> edges,double x,double z)
        {
            double nearest=double.PositiveInfinity,height=double.NaN;
            foreach(var edge in edges)
            {
                double dx=(double)edge.b.x-edge.a.x,dz=(double)edge.b.z-edge.a.z;
                double length=dx*dx+dz*dz;
                double t=length>0?Math.Max(0,Math.Min(1,((x-edge.a.x)*dx+(z-edge.a.z)*dz)/length)):0;
                double ex=x-edge.a.x-t*dx,ez=z-edge.a.z-t*dz;
                double distance=ex*ex+ez*ez;
                if(distance>=nearest)continue;
                nearest=distance;height=edge.a.h+t*(edge.b.h-edge.a.h);
            }
            return height;
        }
        private static string InspectNativeCrossSection(RoaSectorSurface.Profile profile,
            double x,double z,double nx,double nz,WetSection section)
        {
            var rows=new List<(int triangle,double lo,double hi,double signedArea)>();
            for(int i=0;i<profile.waterIndices.Length;i+=3)
            {
                Vector3[] triangle={profile.waterVertices[profile.waterIndices[i]].Vector,
                    profile.waterVertices[profile.waterIndices[i+1]].Vector,
                    profile.waterVertices[profile.waterIndices[i+2]].Vector};
                double den=((double)triangle[1].x-triangle[0].x)*((double)triangle[2].z-triangle[0].z)
                    -((double)triangle[1].z-triangle[0].z)*((double)triangle[2].x-triangle[0].x);
                if(Math.Abs(den)<1e-12)continue;
                double sign=Math.Sign(den),lo=section.intervalLo-4*section.floatUlp,
                    hi=section.intervalHi+4*section.floatUlp;
                for(int edge=0;edge<3;edge++)
                {
                    Vector3 a=triangle[edge],b=triangle[(edge+1)%3];
                    double dx=(double)b.x-a.x,dz=(double)b.z-a.z;
                    double f=sign*(dx*(z-a.z)-dz*(x-a.x));
                    double d=sign*(dx*nz-dz*nx);
                    if(Math.Abs(d)<1e-15){if(f<0){lo=1;break;}continue;}
                    double root=-f/d;
                    if(d>0)lo=Math.Max(lo,root);else hi=Math.Min(hi,root);
                    if(lo>=hi)break;
                }
                if(hi-lo>1e-12)rows.Add((i/3,lo,hi,den/2));
            }
            return JsonConvert.SerializeObject(rows.OrderBy(row=>Math.Max(0,Math.Max(row.lo-section.intervalHi,
                section.intervalLo-row.hi))).Take(8).Select(row=>new {row.triangle,row.lo,row.hi,
                row.signedArea,overlap=Math.Max(0,Math.Min(row.hi,section.intervalHi)
                    -Math.Max(row.lo,section.intervalLo))}));
        }
        private static float NativeBoundaryHeight(List<RoaSectorSurface.Edge> edges,float x,float z)
        {
            float nearest=float.PositiveInfinity,height=float.NaN;
            foreach(var edge in edges)
            {
                float dx=edge.b.x-edge.a.x,dz=edge.b.z-edge.a.z;
                float t=Mathf.Clamp01(((x-edge.a.x)*dx+(z-edge.a.z)*dz)/(dx*dx+dz*dz));
                float distance=Vector2.Distance(new Vector2(x,z),
                    new Vector2(edge.a.x+t*dx,edge.a.z+t*dz));
                if(distance>=nearest)continue;
                nearest=distance;height=Mathf.Lerp(edge.a.h,edge.b.h,t);
            }
            return height;
        }
        private static object CompareIdentityCollider(Vector3[] worldVertices,int[] indices,
            MeshCollider savedCollider,Vector2[] points,bool hasWorstHit,bool hasWorstXZ)
        {
            var mesh=new Mesh{name="DiagnosticIdentityGround",
                indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};
            mesh.vertices=worldVertices;mesh.triangles=indices;mesh.RecalculateBounds();
            var go=new GameObject("DiagnosticIdentityGroundCollider");
            try
            {
                var identity=go.AddComponent<MeshCollider>();
                identity.cookingOptions=savedCollider.cookingOptions;
                identity.sharedMesh=mesh;
                Physics.SyncTransforms();
                var cases=new List<object>();
                foreach(Vector2 q in points.Distinct())
                {
                    float top=Mathf.Max(savedCollider.bounds.max.y,identity.bounds.max.y)+10f;
                    var origin=new Vector3(q.x,top,q.y);
                    var hits=Physics.RaycastAll(origin,Vector3.down,10000f);
                    object Inspect(MeshCollider target)
                    {
                        RaycastHit hit=hits.Where(row=>row.collider==target)
                            .OrderByDescending(row=>row.point.y).FirstOrDefault();
                        if(hit.collider==null)return new {found=false} as object;
                        int at=hit.triangleIndex*3;
                        bool valid=at>=0&&at+2<indices.Length;
                        double hitPlane=double.NaN,requestedPlane=double.NaN;
                        if(valid)
                        {
                            Vector3 a=worldVertices[indices[at]],b=worldVertices[indices[at+1]],
                                c=worldVertices[indices[at+2]];
                            TrianglePlaneHeight(a,b,c,hit.point.x,hit.point.z,out hitPlane);
                            TrianglePlaneHeight(a,b,c,q.x,q.y,out requestedPlane);
                        }
                        return new {found=true,hit=new{x=hit.point.x,y=hit.point.y,z=hit.point.z},hit.triangleIndex,
                            normal=new{x=hit.normal.x,y=hit.normal.y,z=hit.normal.z},
                            colliderScale=new{x=target.transform.lossyScale.x,y=target.transform.lossyScale.y,z=target.transform.lossyScale.z},
                            requestedXZ=new{x=q.x,z=q.y},hitPlane,requestedPlane,
                            planeError=hit.point.y-hitPlane,
                            xzDrift=Vector2.Distance(new Vector2(hit.point.x,hit.point.z),q)};
                    }
                    cases.Add(new {q=new{x=q.x,z=q.y},saved=Inspect(savedCollider),identity=Inspect(identity)});
                }
                return new {savedCollider.cookingOptions,
                    savedScale=new{x=savedCollider.transform.lossyScale.x,y=savedCollider.transform.lossyScale.y,z=savedCollider.transform.lossyScale.z},
                    identityBounds=new{min=new{x=identity.bounds.min.x,y=identity.bounds.min.y,z=identity.bounds.min.z},max=new{x=identity.bounds.max.x,y=identity.bounds.max.y,z=identity.bounds.max.z}},meshVertices=worldVertices.Length,
                    triangles=indices.Length/3,cases,
                    cookingAB=CompareCookingOptions(mesh,worldVertices,indices,savedCollider,
                        hasWorstHit?(Vector2?)points[2]:null,hasWorstXZ?(Vector2?)points[3]:null)};
            }
            finally{Object.DestroyImmediate(go);Object.DestroyImmediate(mesh);}
        }
        // Diagnostic copies only: neither the saved collider nor the validator's
        // cooking options or acceptance limits are changed by this comparison.
        private static object CompareCookingOptions(Mesh mesh,Vector3[] vertices,int[] indices,
            MeshCollider savedCollider,Vector2? worstHitPoint,Vector2? worstXZPoint)
        {
            var standard=MeshColliderCookingOptions.CookForFasterSimulation
                |MeshColliderCookingOptions.EnableMeshCleaning
                |MeshColliderCookingOptions.WeldColocatedVertices
                |MeshColliderCookingOptions.UseFastMidphase;
            var modes=new[] {
                (name:"standard",options:standard),
                (name:"without-weld",options:standard&~MeshColliderCookingOptions.WeldColocatedVertices),
                (name:"without-cleaning",options:standard&~MeshColliderCookingOptions.EnableMeshCleaning),
                (name:"without-fast-midphase",options:standard&~MeshColliderCookingOptions.UseFastMidphase),
                (name:"none",options:MeshColliderCookingOptions.None)
            };
            var queries=new[] {(label:"worstHitOutside",point:worstHitPoint),
                (label:"worstRayXZ",point:worstXZPoint)};
            float top=Mathf.Max(savedCollider.bounds.max.y,mesh.bounds.max.y)+10f;
            float distance=top-Mathf.Min(savedCollider.bounds.min.y,mesh.bounds.min.y)+10f;
            object Cases(MeshCollider target)=>queries.Select(q=>new {q.label,available=q.point.HasValue,
                result=q.point.HasValue?InspectCookingRay(target,vertices,indices,q.point.Value,top,distance):null}).ToArray();
            var rows=new List<object>();
            foreach(var mode in modes)
            {
                var go=new GameObject("DiagnosticCooking_"+mode.name);
                try
                {
                    var target=go.AddComponent<MeshCollider>();
                    target.convex=false;target.cookingOptions=mode.options;target.sharedMesh=mesh;
                    Physics.SyncTransforms();
                    rows.Add(new {mode=mode.name,options=(int)mode.options,cases=Cases(target)});
                }
                finally{Object.DestroyImmediate(go);}
            }
            return new {diagnosticOnly=true,meshSource="persisted-world-vertices",
                savedOptions=(int)savedCollider.cookingOptions,savedCases=Cases(savedCollider),variants=rows};
        }
        private static object InspectCookingRay(MeshCollider target,Vector3[] vertices,int[] indices,
            Vector2 requested,float top,float distance)
        {
            object StrictTriangles(double x,double z)
            {
                var rows=new List<object>();double highest=double.NegativeInfinity;
                for(int at=0;at<indices.Length;at+=3)
                {
                    Vector3 a=vertices[indices[at]],b=vertices[indices[at+1]],c=vertices[indices[at+2]];
                    if(x<Math.Min(a.x,Math.Min(b.x,c.x))||x>Math.Max(a.x,Math.Max(b.x,c.x))
                        ||z<Math.Min(a.z,Math.Min(b.z,c.z))||z>Math.Max(a.z,Math.Max(b.z,c.z)))continue;
                    if(!TriangleHeightExact(a,b,c,x,z,out double height))continue;
                    highest=Math.Max(highest,height);
                    rows.Add(new {triangle=at/3,height,
                        a=new{x=a.x,y=a.y,z=a.z},b=new{x=b.x,y=b.y,z=b.z},c=new{x=c.x,y=c.y,z=c.z}});
                }
                return new {count=rows.Count,topHeight=rows.Count>0?(double?)highest:null,triangles=rows};
            }
            var ray=new Ray(new Vector3(requested.x,top,requested.y),Vector3.down);
            object strictRequested=StrictTriangles(requested.x,requested.y);
            if(!target.Raycast(ray,out RaycastHit hit,distance))
                return new {found=false,requestedXZ=new{x=requested.x,z=requested.y},strictRequested};
            int first=hit.triangleIndex*3;object reported=null;
            if(first>=0&&first+2<indices.Length)
            {
                Vector3 a=vertices[indices[first]],b=vertices[indices[first+1]],c=vertices[indices[first+2]];
                TrianglePlaneHeight(a,b,c,hit.point.x,hit.point.z,out double hitPlane);
                TrianglePlaneHeight(a,b,c,requested.x,requested.y,out double requestedPlane);
                bool containsRequest=TriangleHeightExact(a,b,c,requested.x,requested.y,out double strictRequestHeight);
                bool containsHit=TriangleHeightExact(a,b,c,hit.point.x,hit.point.z,out double strictHitHeight);
                double ux=RetainedWaterCrossSection.Ulp(Mathf.Max(Mathf.Abs(a.x),Mathf.Abs(b.x),Mathf.Abs(c.x))),
                    uz=RetainedWaterCrossSection.Ulp(Mathf.Max(Mathf.Abs(a.z),Mathf.Abs(b.z),Mathf.Abs(c.z)));
                reported=new {triangle=hit.triangleIndex,
                    a=new{x=a.x,y=a.y,z=a.z},b=new{x=b.x,y=b.y,z=b.z},c=new{x=c.x,y=c.y,z=c.z},
                    hitPlane,requestedPlane,planeError=hit.point.y-hitPlane,
                    containsRequest,strictRequestHeight=containsRequest?(double?)strictRequestHeight:null,
                    containsHit,strictHitHeight=containsHit?(double?)strictHitHeight:null,
                    ulpX=ux,ulpZ=uz,xUlp=((double)hit.point.x-requested.x)/ux,
                    zUlp=((double)hit.point.z-requested.y)/uz,
                    outsideBoxUlp=TriangleBoxDistance(a,b,c,hit.point.x,hit.point.z,ux,uz)};
            }
            return new {found=true,requestedXZ=new{x=requested.x,z=requested.y},
                point=new{x=hit.point.x,y=hit.point.y,z=hit.point.z},hit.triangleIndex,
                normal=new{x=hit.normal.x,y=hit.normal.y,z=hit.normal.z},reported,
                strictRequested,strictHit=StrictTriangles(hit.point.x,hit.point.z)};
        }
    }
}
