'use strict';
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const hash=bytes=>crypto.createHash('sha256').update(bytes).digest('hex');
// This is the seating/measurement implementation, independent of the historical
// unit-body supplement. Changes require a new actual native pose measurement.
const PROJECTION_FILES=Object.freeze([
 'data/kromka/municipal-catchment-source.json','tools/lib/sector-municipal-source-controls.js',
 'data/kromka/hydraulic-ecological-actions.json','tools/lib/sector-hydraulic-curation.js',
 'src/server/sector-stvor-concrete-traffic.js',
 'tools/lib/sector-stvor-concrete-traffic.js',
 'unity-client/Assets/Scripts/World/RoaStvorConcreteTraffic.cs',
 'unity-client/Assets/Scripts/World/RoaStvorConcreteTraffic.cs.meta',
 'unity-client/Assets/Scripts/World/RoaStvorHydraulicInfrastructure.cs',
 'src/server/sector-soil-grading.js','tools/lib/sector-soil-grading-producer.js',
 'tools/lib/sector-soil-publication-loader.js','tools/lib/sector-soil-plan-assembler.js',
 'unity-client/Assets/Scripts/World/RoaSurveyedSoilGrading.cs','unity-client/Assets/Scripts/World/RoaSurveyedSoilGrading.cs.meta',
 'src/server/sector-hydraulic-boundary.js',
 'src/server/sector-retained-bridge-earthwork.js',
 'tools/lib/sector-dry-road-physical-bindings.js',
 'tools/lib/sector-native-projection-bindings.js',
 'tools/lib/sector-retained-bridge-earthwork-producer.js',
 'tools/lib/sector-retaining-physical-bindings.js',
 'unity-client/Assets/Editor/RoaCanonicalSourceTransforms.cs',
 'unity-client/Assets/Editor/RoaCityAppearanceBaker.cs',
 'unity-client/Assets/Editor/RoaDryRoadNativePhysicalCapture.cs',
 'unity-client/Assets/Editor/RoaEcologicalNativePoseProbe.cs',
 'unity-client/Assets/Editor/RoaNativeBearingSemantics.cs',
 'unity-client/Assets/Editor/RoaSolvedAbutmentNativeStage.cs',
 'unity-client/Assets/Editor/RoaSolvedAbutmentRetainingProducer.cs',
 'unity-client/Assets/Editor/RoaSolvedDryRoadRetainingNativeStage.cs',
 'unity-client/Assets/Editor/RoaSolvedDryRoadRetainingProducer.cs',
 'unity-client/Assets/Scripts/Kromka/Authoring/KromkaPlacedObjectAuthoring.cs',
 'unity-client/Assets/Scripts/Kromka/Authoring/KromkaSpawnAuthoring.cs',
 'unity-client/Assets/Scripts/World/RoaCoords.cs',
 'unity-client/Assets/Scripts/World/RoaDamRoadRailProjection.cs',
 'unity-client/Assets/Scripts/World/RoaDamRoadWaterProjection.cs',
 'unity-client/Assets/Scripts/World/RoaDryApproachPavement.cs',
 'unity-client/Assets/Scripts/World/RoaFiniteRoadFormation.cs',
 'unity-client/Assets/Scripts/World/RoaGlobalMapRelief.cs',
 'unity-client/Assets/Scripts/World/RoaMeshSurfaceHeight.cs',
 'unity-client/Assets/Scripts/World/RoaNaturalBanks.cs',
 'unity-client/Assets/Scripts/World/RoaRetainedBridgeEarthwork.cs',
 'unity-client/Assets/Scripts/World/RoaRuntimeSectorCatalog.cs',
 'unity-client/Assets/Scripts/World/RoaSectorRailInfrastructure.cs',
 'unity-client/Assets/Scripts/World/RoaSectorSurface.cs',
 'unity-client/Assets/Scripts/World/RoaSectorWaterMesh.cs',
 'unity-client/Assets/Scripts/World/RoaSolvedAbutmentRetaining.cs',
 'unity-client/Assets/Scripts/World/RoaSolvedDryRoadRetaining.cs',
 'unity-client/Assets/Scripts/World/RoaSurfaceCellPatches.cs',
 'unity-client/Assets/Scripts/World/RoaTerrainPlacement.cs',
 'unity-client/Assets/Scripts/World/RoaUrbanGroundPresentation.cs',
 'unity-client/Assets/Scripts/World/RoaZoneReliefProjection.cs'
].sort());
function readProjectionBindings(root,{readBytes=file=>fs.readFileSync(path.join(root,file))}={}){
 const projectionBindings=PROJECTION_FILES.map(file=>({file,sha256:hash(readBytes(file))}));
 return {projectionBindings,projectionBindingsSHA256:hash(JSON.stringify(projectionBindings))};
}
function assertProjectionBindings(actual,expected){
 assert.deepEqual(actual.projectionBindings,expected.projectionBindings,'Stale/missing native projection dependency bindings');
 assert.equal(actual.projectionBindingsSHA256,expected.projectionBindingsSHA256,'Stale native projection dependency hash');
}
module.exports={PROJECTION_FILES,readProjectionBindings,assertProjectionBindings};
