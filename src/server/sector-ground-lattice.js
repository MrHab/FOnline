'use strict';
// Native Float32 regular ground vertices are a derived, fingerprinted build
// input. Refined cells replace this lattice only after the regular mesh exists.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const hydraulicBoundary=require('./sector-hydraulic-boundary');
const {assertNaturalBankDocument}=require('./natural-bank-document');
const root=path.resolve(__dirname,'../..');
const sha=value=>crypto.createHash('sha256').update(value).digest('hex');
const SCHEMA='roa.groundLattice.v1';
const CACHE_SCHEMA='roa.groundLatticeCache.v1';
const REQUEST_SCHEMA='roa.groundLatticeRequest.v1';
const EXPORT_SCHEMA='roa.groundLatticeExport.v1';
// Fail closed when a new profile field is introduced: it might affect Height.
const BASE_FIELDS=[
 'zoneId','locationId','title','region','width','depth','mapMinX','mapMinY','mapSpan','gain','datum','legacyDam','legacyDamGroundPolicy','legacyDamApronBlend','legacyDamRegionalApronBlend',
 'soilGrading','foundations','facilities','hydroCuts','waterVertices','waterIndices','waterEdges','roads','physicalEarthworkRoads','bridges','stvorConcreteTraffic',
 'naturalWaterIndexCount','hub','roadHub','gates','corridors','railInfrastructure','railSupports','railBarriers','formerRailCivilEarthworks',
 'sharedHydraulicBoundary','collectorFiniteApproaches','dryRoadCutRetaining','spawnOverride','terrainSegments','waterPollution','roadBankTreatments','roadBankWalls','retainingFinish','bridgeBankRevetments'
];
const DERIVED_FIELDS=new Set(['sourceReliefResource','useLocalGroundMaterialOnOverview','boundaryWallFootings','roadTransportBindings','processPipes','visibleShore','surfacePatches','physicalShore','placements',
 'interactionApproaches','functionalPlacements','navigation','groundLattice','hasGroundLattice',
 'roadBankContactWalls','hasRoadBankContactWalls','roadBankContactFootings','hasRoadBankContactFootings','bridgeBankRevetmentMeshes',
 'solvedAbutmentRetainingMeshes','solvedDryRoadRetainingMeshes']);
const BASE_SET=new Set(BASE_FIELDS);
function baseProfile(profile){
 if(profile.soilGrading!==undefined)require('./sector-soil-grading').validate(profile);
 for(const key of Object.keys(profile))if(!BASE_SET.has(key)&&!DERIVED_FIELDS.has(key))
  throw new Error(`Unknown ground geometry field ${profile.zoneId||'?'}:${key}`);
 const result={};for(const key of BASE_FIELDS)if(profile[key]!==undefined)result[key]=profile[key];
 return result;
}
function geometryHash(catalog){
 require('../../tools/lib/sector-soil-grading-producer').assertSurveyedSoilSourceCurrent(catalog);
 if(!catalog||!Array.isArray(catalog.profiles)||catalog.profiles.length!==197||!catalog.relief)
  throw new Error('Ground lattice requires complete 197-profile relief catalogue');
 hydraulicBoundary.assertCatalog(catalog);
 const seen=new Set(),profiles=[];
 for(const p of catalog.profiles){
  if(!p||typeof p.zoneId!=='string'||seen.has(p.zoneId))throw new Error('Duplicate or missing ground lattice zone');
  seen.add(p.zoneId);profiles.push(baseProfile(p));
 }
 profiles.sort((a,b)=>a.zoneId<b.zoneId?-1:a.zoneId>b.zoneId?1:0);
 const naturalBanks=catalog.naturalBanks===undefined?undefined:assertNaturalBankDocument(catalog.naturalBanks,{field:catalog.relief});
 if(!naturalBanks&&catalog.profiles.some(p=>(p.waterEdges||[]).some(e=>e.bankProfile)))throw new Error('Inline natural banks have no canonical world document');
 return sha(JSON.stringify({schema:'roa.groundGeometryFingerprint.v1',relief:catalog.relief,profiles,naturalBanks,...(catalog.soilGradingSources===undefined?{}:{soilGradingSources:catalog.soilGradingSources})}));
}
function profileGeometryHash(profile,worldHash){
 if(!/^[0-9a-f]{64}$/.test(worldHash)||!Array.isArray(profile?.visibleShore))
  throw new Error(`Ground lattice needs prepared visibleShore ${profile?.zoneId||'?'}`);
 const segments=profile.terrainSegments===256?256:128;
 return sha(JSON.stringify({schema:'roa.groundProfileFingerprint.v1',geometryHash:worldHash,
  zoneId:profile.zoneId,segments,visibleShore:profile.visibleShore}));
}
const CODE_FILES=[
 'data/kromka/stvor-warehouse-parking.json','src/server/stvor-warehouse-parking.js',
 'unity-client/Assets/Scripts/World/RoaWarehouseParkingGrade.cs','unity-client/Assets/Resources/RealmOfAshes/StvorWarehouseParking.json',
 'data/kromka/municipal-catchment-source.json','tools/lib/sector-municipal-source-controls.js','tools/lib/sector-municipal-road-source.js',
 'data/kromka/hydraulic-ecological-actions.json','tools/lib/sector-hydraulic-curation.js',
 'src/server/sector-soil-grading.js','tools/lib/sector-soil-grading-producer.js',
 'tools/lib/sector-soil-publication-loader.js','tools/lib/sector-soil-plan-assembler.js','tools/lib/sector-peer-nw-water-domain.js',
 'unity-client/Assets/Scripts/World/RoaSurveyedSoilGrading.cs','unity-client/Assets/Scripts/World/RoaSurveyedSoilGrading.cs.meta',
 'data/kromka/stvor-hydrology.json','unity-client/Assets/Resources/RealmOfAshes/StvorHydrology.json',
 'src/server/sector-stvor-concrete-traffic.js','tools/lib/sector-stvor-concrete-traffic.js',
 'unity-client/Assets/Scripts/World/RoaStvorConcreteTraffic.cs','unity-client/Assets/Scripts/World/RoaStvorConcreteTraffic.cs.meta',
 'data/kromka/solved-connected-rail.json','tools/lib/sector-connected-rail-component.js','tools/lib/sector-connected-rail-closed-street.js','tools/lib/sector-rail-civil-source.js','tools/lib/sector-rail-tunnel-mouth.js','tools/lib/sector-rail-portal-civil.js',
 'data/kromka/rail-tunnel-curves.json','tools/lib/rail-tunnel-curves.js',
 'tools/lib/sector-road-formation.js','unity-client/Assets/Scripts/World/RoaFiniteRoadFormation.cs',
 'src/server/sector-hydraulic-boundary.js','src/server/sector-ground-lattice.js','src/server/sector-mesh-patches.js','src/server/sector-surface.js',
 'src/server/sector-bridge-ribbon.js',
 'src/server/sector-retained-bridge-earthwork.js','tools/lib/sector-retained-bridge-earthwork-producer.js',
 'unity-client/Assets/Scripts/World/RoaRetainedBridgeEarthwork.cs','unity-client/Assets/Scripts/World/RoaRetainedBridgeEarthwork.cs.meta',
 'src/server/sector-utilities.js','src/server/authored-object-state.js',
 'src/server/natural-bank-profile.js','src/server/natural-bank-document.js','tools/lib/sector-natural-banks.js',
 'tools/lib/sector-stvor-natural-banks.js',
 'src/server/sector-terrain.js','tools/lib/sector-access.js','tools/lib/sector-placement.js',
 'tools/lib/sector-road-earthwork-scope.js','tools/lib/sector-road-junction-source.js',
 'tools/lib/sector-shore.js','tools/lib/sector-finalization.js','tools/lib/sector-surface-refinements.js',
 'tools/lib/sector-wet-contour.js','tools/lib/sector-wet-retained.js','tools/build-sector-ground-lattices.js','tools/lib/eastern-rail-city-ground-retention.js',
 'tools/lib/sector-road-bank.js',
 'tools/lib/world-geography.js','tools/lib/sector-world-landforms.js',
 'tools/lib/sector-resource-footings.js','tools/lib/sector-engineering.js','tools/lib/sector-native-soil-bench.js','tools/lib/sector-native-soil-context.js','tools/lib/sector-road-compatible-soil.js','tools/lib/sector-indexed-ground-authoring.js','tools/lib/sector-finite-cap-indexed-queries.js','tools/lib/sector-crossing-profile.js','tools/lib/sector-authored-dam-crest.js',
 'tools/lib/sector-solved-crossing.js','tools/lib/sector-crossing-ribbon.js','tools/lib/sector-crossing-dry-support.js',
 'tools/lib/sector-retaining-physical-bindings.js',
 'tools/lib/sector-dry-road-physical-bindings.js',
 'tools/lib/sector-urban-supports.js',
 'tools/lib/city-urban-layouts.js','tools/lib/sector-native-projection-bindings.js',
 'tools/lib/city-road-layouts.js','tools/lib/world-road-network.js',
 'tools/lib/sector-ecological-policy.js','tools/lib/sector-ecological-context.js','tools/lib/sector-ecological-habitat.js',
 'tools/lib/sector-ecological-native-support.js',
 'tools/ecological-functional-inputs.js',
 'tools/lib/sector-dry-approach-pavement.js','tools/lib/sector-world-dry-approaches.js','tools/lib/sector-road-planning-inputs.js','tools/lib/sector-reviewed-service-tracks.js',
 'unity-client/Assets/Scripts/World/RoaRuntimeSectorCatalog.cs',
 'unity-client/Assets/Scripts/World/RoaSectorSurface.cs',
 'unity-client/Assets/Scripts/World/RoaBridgeRibbon.cs','unity-client/Assets/Scripts/World/RoaBridgeRibbon.cs.meta',
 'unity-client/Assets/Scripts/World/RoaMeshSurfaceHeight.cs',
 'unity-client/Assets/Scripts/World/RoaDryApproachPavement.cs',
 'unity-client/Assets/Scripts/World/RoaSolvedAbutmentRetaining.cs',
 'unity-client/Assets/Scripts/World/RoaSolvedDryRoadRetaining.cs',
 'unity-client/Assets/Editor/RoaSolvedDryRoadRetainingProducer.cs',
 'unity-client/Assets/Editor/RoaSolvedDryRoadRetainingNativeStage.cs',
 'unity-client/Assets/Editor/RoaDryRoadNativePhysicalCapture.cs',
 'unity-client/Assets/Editor/RoaNativeBearingSemantics.cs','unity-client/Assets/Editor/RoaCityAppearanceBaker.cs',
 'unity-client/Assets/Editor/RoaSolvedAbutmentRetainingProducer.cs',
 'unity-client/Assets/Editor/RoaSolvedAbutmentNativeStage.cs',
 'unity-client/Assets/Editor/RoaCanonicalSourceTransforms.cs',
 'unity-client/Assets/Scripts/World/RoaUrbanGroundPresentation.cs',
 'unity-client/Assets/Scripts/World/RoaNaturalBanks.cs',
 'unity-client/Assets/Scripts/World/RoaStvorHydraulicInfrastructure.cs',
 'unity-client/Assets/Scripts/World/RoaSurfaceCellPatches.cs',
 'unity-client/Assets/Scripts/World/RoaSectorWaterMesh.cs',
 'unity-client/Assets/Scripts/World/RoaSectorRailInfrastructure.cs',
 'unity-client/Assets/Scripts/World/RoaRailTunnelMouthAccess.cs',
 'unity-client/Assets/Scripts/World/RoaGlobalMapRelief.cs',
 'unity-client/Assets/Scripts/World/RoaDamRoadWaterProjection.cs','unity-client/Assets/Scripts/World/RoaZoneReliefProjection.cs',
 'unity-client/Assets/Editor/RoaWorldSurfaceGround.cs'
];
function codeHash(repo=root){
 const files=[...CODE_FILES];
 const editor=path.join(repo,'unity-client/Assets/Editor');
 for(const name of fs.readdirSync(editor))if(/GroundLattice.*\.cs$/i.test(name))
  files.push('unity-client/Assets/Editor/'+name);
 const rows=[...new Set(files)].sort().map(file=>[file,sha(fs.readFileSync(path.join(repo,file)))]);
 return sha(JSON.stringify(rows));
}
const decoded=new WeakMap();
const NATIVE_VERTEX_CACHE_LIMIT=4096;
function active(profile){
 const marker=profile?.hasGroundLattice,cache=profile?.groundLattice;
 if(marker!==undefined&&typeof marker!=='boolean')throw new Error(`Invalid ground lattice marker ${profile?.zoneId||'?'}`);
 if(marker===true){
  if(!cache||typeof cache!=='object'||Array.isArray(cache))throw new Error(`Missing marked ground lattice ${profile.zoneId}`);
  return true;
 }
 // Unity JsonUtility may instantiate an empty placeholder on a dry sector.
 // Any populated cache without the explicit marker remains a hard error.
 if(cache!==undefined&&cache!==null&&
    (typeof cache!=='object'||Array.isArray(cache)||Object.keys(cache).length))
  throw new Error(`Ground lattice data without marker ${profile?.zoneId||'?'}`);
 return false;
}
function preparedVertices(profile){
 if(!active(profile))return null;
 const lattice=profile.groundLattice,n=profile.terrainSegments===256?256:128;
 const saved=decoded.get(lattice);if(saved&&saved.profile===profile)return saved;
 if(lattice.schema!==SCHEMA||lattice.zoneId!==profile.zoneId||lattice.segments!==n||
  !/^[0-9a-f]{64}$/.test(lattice.geometryHash)||
  !/^[0-9a-f]{64}$/.test(lattice.profileGeometryHash)||
  !/^[0-9a-f]{64}$/.test(lattice.codeHash)||
  !Array.isArray(lattice.vertexBits)||lattice.vertexBits.length!==3*(n+1)*(n+1))
  throw new Error(`Malformed ground lattice ${profile.zoneId}`);
 const view=new DataView(new ArrayBuffer(4)),coordinates=new Float32Array(lattice.vertexBits.length);
 for(let i=0;i<coordinates.length/3;i++){
  for(let j=0;j<3;j++){
   const bits=lattice.vertexBits[i*3+j];
   if(!Number.isInteger(bits)||bits<0||bits>0xffffffff)throw new Error(`Invalid Float32 bits ${profile.zoneId}:${i}:${j}`);
   view.setUint32(0,bits,true);const value=view.getFloat32(0,true);
   if(!Number.isFinite(value))throw new Error(`Non-finite ground lattice vertex ${profile.zoneId}:${i}:${j}`);
   coordinates[i*3+j]=value;
  }
 }
 const result={profile,coordinates,vertices:new Map(),expanded:null};
 decoded.set(lattice,result);return result;
}
function cachedVertex(row,index){
 if(row.expanded)return row.expanded[index];
 let vertex=row.vertices.get(index);
 if(!vertex){
  const offset=index*3;
  vertex={x:row.coordinates[offset],h:row.coordinates[offset+1],z:row.coordinates[offset+2]};
  if(row.vertices.size>=NATIVE_VERTEX_CACHE_LIMIT)row.vertices.delete(row.vertices.keys().next().value);
  row.vertices.set(index,vertex);
 }
 return vertex;
}
// Explicit authoring callers still receive the original full array. Walking
// and startup validation retain packed Float32 values and visited points only.
function decode(profile){
 const row=preparedVertices(profile);if(!row)return null;
 if(!row.expanded){
  const vertices=new Array(row.coordinates.length/3);
  for(let i=0;i<vertices.length;i++)vertices[i]=row.vertices.get(i)||{
   x:row.coordinates[i*3],h:row.coordinates[i*3+1],z:row.coordinates[i*3+2]};
  row.expanded=vertices;row.vertices.clear();row.coordinates=null;
 }
 return row.expanded;
}
function regularVertex(profile,ix,iz,fallback){
 if(!active(profile))return fallback(ix,iz);
 const n=profile.terrainSegments===256?256:128;
 if(!Number.isInteger(ix)||!Number.isInteger(iz)||ix<0||iz<0||ix>n||iz>n)
  throw new Error(`Ground lattice vertex outside ${profile.zoneId}:${ix},${iz}`);
 return cachedVertex(preparedVertices(profile),iz*(n+1)+ix);
}
function assertCatalog(catalog,{expectedZones,expectedCodeHash}={}){
 for(const p of catalog.profiles)active(p);
 const zones=expectedZones||catalog.profiles.filter(p=>p.hasGroundLattice).map(p=>p.zoneId);
 const ids=[...new Set(zones)].sort();
 if(ids.length!==zones.length)throw new Error('Duplicate expected ground lattice zone');
 const worldHash=geometryHash(catalog);
 for(const id of ids){
  const p=catalog.profiles.find(row=>row.zoneId===id);
  if(!p||!active(p))throw new Error(`Missing ground lattice ${id}`);
  const lattice=p.groundLattice;
  if(lattice.geometryHash!==worldHash||lattice.profileGeometryHash!==profileGeometryHash(p,worldHash))
   throw new Error(`Stale ground lattice geometry ${id}`);
  if(expectedCodeHash&&lattice.codeHash!==expectedCodeHash)throw new Error(`Stale ground lattice code ${id}`);
  preparedVertices(p);
 }
 return {geometryHash:worldHash,zones:ids};
}
module.exports={SCHEMA,CACHE_SCHEMA,REQUEST_SCHEMA,EXPORT_SCHEMA,geometryHash,profileGeometryHash,
 codeHash,active,decode,regularVertex,assertCatalog,baseProfile};
