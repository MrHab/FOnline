'use strict';
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const {processPipes}=require('./sector-process-pipes');
const {attachObstacles}=require('./sector-obstacles');
const {visibleShore}=require('./sector-shore');
const {buildSurfacePatches,buildPhysicalShore}=require('./sector-surface-refinements');
const {buildRetainedWetContour}=require('./sector-wet-retained');
const {fitRoadBankContactWalls,buildRoadBankContactFootings,buildBridgeBankRevetmentMeshes}=require('./sector-road-bank');
const groundLattice=require('../../src/server/sector-ground-lattice');
const {assertSurveyedSoilSourceCurrent}=require('./sector-soil-grading-producer');
const {assertNaturalBankDocument}=require('../../src/server/natural-bank-document');
const {planPlacements}=require('./sector-placement');
const {planHabitatPlacements,mergeHabitatPlacements}=require('./sector-habitat-placement');
const {planFunctional}=require('./sector-functional');
const {planNavigation}=require('./sector-navigation');
const {sectorSourceDefinition}=require('./sector-source-definition');
const {preserveSavedTransportRetirements}=require('./sector-saved-transport-roads');
const {writeAtomicJson}=require('./sector-finalization-io');
const {createEcologicalSession,applyEcologicalProfile,objectPoseSourceFingerprint}=require('./sector-ecological-context');
const root=path.resolve(__dirname,'../..');
const hash=value=>crypto.createHash('sha256').update(value).digest('hex');
// Dry structural support needs native indexed soil, independently of wet-bank refinement.
function requiredLatticeZones(catalog,engineering) {
  const present=new Map(catalog.profiles.map(p=>[p.zoneId,p]));
  if(present.size!==catalog.profiles.length)throw new Error('Duplicate native ground owner');
  const ids=new Set((engineering.surfaceRefinements||[]).filter(r=>r.nativeWetContour&&present.has(r.zone)).map(r=>r.zone));
  for(const crossing of engineering.crossings||[]) {
    if(crossing.deckProfile?.schema!=='roa.solvedCrossingPolyline.v1'||crossing.deckProfile.drySupport===undefined)continue;
    if(crossing.deckProfile.drySupport?.schema!=='roa.solvedCrossingDrySupport.v1')throw new Error('Malformed typed dry native support '+crossing.id);
    for(const id of [crossing.a,crossing.b]) {
      if(typeof id!=='string'||!/^z_\d{2}_\d{2}$/.test(id))throw new Error('Invalid typed native ground owner '+crossing.id);
      if(!present.has(id))continue;
      if(present.get(id).legacyDam)throw new Error('Typed retaining cannot alter preserved legacy ground '+id);
      ids.add(id);
    }
  }
  // Final road repairs propagate complete real corridors into adjacent native owners.
  const finalRoadIds=new Set();
  for(const row of engineering.finalRoadRealignments||[]) {
    const owner=present.get(row.zone),id=row.zone+'_'+row.road;
    if(typeof row.zone!=='string'||!/^z_\d{2}_\d{2}$/.test(row.zone)||typeof row.road!=='string'||!row.road||row.phase!==11||row.preserveControls!==true||!Array.isArray(row.route)||row.route.length<2||row.route.some(v=>!Array.isArray(v)||v.length!==2||!v.every(Number.isFinite))||!Number.isFinite(row.preferredGrade)||row.preferredGrade<=0||row.preferredGrade>.18||finalRoadIds.has(id))throw Error('Invalid declared final native road '+id);
    finalRoadIds.add(id);
    if(owner){const roads=owner.roads?.filter(r=>r.id===row.road);if(owner.legacyDam||roads?.length!==1||!['track','road'].includes(roads[0].type)||(owner.corridors||[]).filter(c=>c.id===id).length!==1)throw Error('Final native road is not actually installed '+id);}
  }
  for(const p of catalog.profiles)for(const id of finalRoadIds) {
    const rows=(p.corridors||[]).filter(c=>c.id===id);if(!rows.length)continue;
    if(rows.length!==1||p.legacyDam||!Array.isArray(rows[0].points)||rows[0].points.length<2||rows[0].points.some(v=>![v.x,v.z,v.h].every(Number.isFinite)))throw Error('Invalid installed final native corridor '+p.zoneId+'/'+id);
    ids.add(p.zoneId);
  }
  for(const p of catalog.profiles)if(p.dryRoadCutRetaining!==undefined){
    const recipe=p.dryRoadCutRetaining;if(recipe?.schema!=='roa.dryRoadCutRetaining.v1'||!Array.isArray(recipe.sourceRouteIds)||!recipe.sourceRouteIds.length||p.legacyDam)throw new Error('Malformed dry road native owner '+p.zoneId);
    for(const id of recipe.sourceRouteIds)if((p.roads||[]).filter(r=>r.id===id&&['road','track'].includes(r.type)).length!==1)throw new Error('Missing actual dry road native route '+p.zoneId+'/'+id);
    ids.add(p.zoneId);
  }
  return [...ids].sort();
}
function attachRequiredGroundLattice(profile,cache,geometryHash,codeHash) {
  const row=cache?.zones?.find(r=>r.zoneId===profile.zoneId);
  if(cache?.schema!==groundLattice.CACHE_SCHEMA||cache.geometryHash!==geometryHash||cache.codeHash!==codeHash||!row)
    throw new Error('Missing/stale canonical native ground cache '+profile.zoneId);
  if(row.geometryHash!==geometryHash||row.codeHash!==codeHash||row.profileGeometryHash!==groundLattice.profileGeometryHash(profile,geometryHash))
    throw new Error('Stale canonical ground lattice owner '+profile.zoneId);
  profile.groundLattice=row;profile.hasGroundLattice=true;groundLattice.decode(profile);
  return row;
}
function sharedSnapshot() {
  const directories=['tools/lib','src/server','data/kromka/site-layouts','data/kromka/facility-layouts','data/kromka/city-appearance-layouts'];
  const files=['data/kromka/municipal-catchment-source.json','data/kromka/connected-collector-source.json','data/kromka/solved-connected-rail.json','data/kromka/sector-engineering.json','data/kromka/sector-visual-bounds.json',
    'data/kromka/world-relief-source.json','data/kromka/world-geography.json','data/kromka/world-geographic-relief.json',
    'data/kromka/city-road-layouts.json','data/kromka/world-road-layouts.json','data/kromka/world-dry-approaches.json',
    'data/kromka/city-urban-layouts.json','data/kromka/city-urban-supports.json','data/kromka/hydraulic-ecological-actions.json','data/kromka/terrain-preserved-road-layouts.json'];
  for(const directory of directories)for(const entry of fs.readdirSync(path.join(root,directory),{withFileTypes:true}))
    if(entry.isFile()&&/\.(js|json)$/.test(entry.name))files.push(directory+'/'+entry.name);
  return hash(JSON.stringify(files.sort().map(file=>[file,hash(fs.readFileSync(path.join(root,file)))])));
}
function finalizeSectorCatalog(catalog,{collectPaths=false,collectFailures=false,checkpointDir,onProgress,selectedZones,placementPrefixOnly=false}={}) {
  assertSurveyedSoilSourceCurrent(catalog);
  if(catalog.naturalBanks!==undefined)assertNaturalBankDocument(catalog.naturalBanks,{field:catalog.relief});
  else if(catalog.profiles.some(p=>(p.waterEdges||[]).some(e=>e.bankProfile)))throw new Error('Finalization lost canonical natural bank document');
  if(placementPrefixOnly)delete catalog.sourceHash;
  const prefixGeometry=placementPrefixOnly?(catalog.profiles.length===197?groundLattice.geometryHash(catalog)
    :hash(JSON.stringify({relief:catalog.relief,profiles:catalog.profiles.map(groundLattice.baseProfile),...(catalog.naturalBanks?{naturalBanks:catalog.naturalBanks.contentSHA256}:{})}))):null;
  const selection=selectedZones&&new Set(selectedZones);
  if(selection&&(!selection.size||selection.size!==selectedZones.length
      ||selectedZones.some(id=>!catalog.profiles.some(p=>p.zoneId===id))))throw new Error('Invalid diagnostic finalization selection');
  const initialShared=sharedSnapshot(),fieldHash=hash(JSON.stringify(catalog.relief));
  const engineering=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/sector-engineering.json')));
  const hydraulicCuration=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/hydraulic-ecological-actions.json'))),curation=require('./sector-hydraulic-curation');
  const savedTransportPlan=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/terrain-preserved-road-layouts.json')));
  const latticeZones=requiredLatticeZones(catalog,engineering);
  const latticeZoneSet=new Set(latticeZones);
  const latticeFile=process.env.ROA_GROUND_LATTICE_CACHE||path.join(root,'data/kromka/sector-ground-lattices.json');
  const latticeBytes=latticeZones.length?fs.readFileSync(latticeFile):null;
  const latticeCache=latticeBytes?JSON.parse(latticeBytes):null;
  const latticeGeometry=latticeZones.length?groundLattice.geometryHash(catalog):null;
  const latticeCode=latticeZones.length?groundLattice.codeHash():null;
  if(latticeCache&&(latticeCache.schema!==groundLattice.CACHE_SCHEMA
      ||latticeCache.geometryHash!==latticeGeometry||latticeCache.codeHash!==latticeCode
      ||!Array.isArray(latticeCache.zones)||new Set(latticeCache.zones.map(row=>row.zoneId)).size!==latticeCache.zones.length
      ||latticeZones.some(id=>!latticeCache.zones.some(row=>row.zoneId===id))))
    throw new Error('Canonical ground lattice cache is missing, malformed or stale; regenerate with build-sector-ground-lattices');
  const sources=new Map(),prepared=new Map();
  for(const p of catalog.profiles) {
    try {
      if(!/^z_\d{2}_\d{2}$/.test(p.zoneId))throw new Error('Invalid checkpoint sector '+p.zoneId);
      const relative=p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json';
      const file=path.join(root,relative),content=fs.readFileSync(file);
      sources.set(file,hash(content));
      prepared.set(p.zoneId,{definition:{...sectorSourceDefinition(JSON.parse(content)),surfaceArrivalOverride:engineering.arrivalOverrides?.find(row=>row.zone===p.zoneId)}});
    } catch(error){prepared.set(p.zoneId,{error});}
  }
  // A native pose export precedes ecology and cannot consume poses from the
  // previous geometry epoch. Keep all other actual input/end guards active.
  const prefixConfiguration=placementPrefixOnly&&engineering.ecologicalPolicy
    ?{...engineering.ecologicalPolicy,nativePoses:null}:undefined;
  const ecology=createEcologicalSession({catalog,engineering,root,definitions:new Map([...prepared].filter(([,row])=>!row.error)),
    ...(prefixConfiguration?{configuration:prefixConfiguration}:{})});
  const ecologicalReports=[];
  if(checkpointDir&&!placementPrefixOnly)fs.mkdirSync(checkpointDir,{recursive:true});
  const paths=!placementPrefixOnly&&(collectPaths||checkpointDir)?[]:undefined;
  const failures=[];
  let completed=0;
  for(const p of catalog.profiles.filter(p=>!selection||selection.has(p.zoneId))) {
    delete p.interactionApproaches;delete p.functionalPlacements;delete p.navigation;
    delete p.surfacePatches;delete p.physicalShore;delete p.groundLattice;delete p.hasGroundLattice;
    delete p.roadBankContactWalls;delete p.hasRoadBankContactWalls;
    delete p.roadBankContactFootings;delete p.hasRoadBankContactFootings;
    const started=Date.now();let reused=false,failure=null,checkpointIssue=null;
    try {
    if(!/^z_\d{2}_\d{2}$/.test(p.zoneId))throw new Error('Invalid checkpoint sector '+p.zoneId);
    const source=prepared.get(p.zoneId);if(source.error)throw source.error;
    const definition=source.definition;
    const validationHash=hash(JSON.stringify({shared:initialShared,field:fieldHash,lattice:latticeBytes&&hash(latticeBytes),profile:p,definition,
      ...(ecology.enabled?{ecology:ecology.fingerprint}:{})}));
    const checkpointFile=!placementPrefixOnly&&checkpointDir&&path.join(checkpointDir,p.zoneId+'.json');
    let checkpoint=null;
    if(checkpointFile&&fs.existsSync(checkpointFile)) {
      try{checkpoint=JSON.parse(fs.readFileSync(checkpointFile));}
      catch(error){if(!(error instanceof SyntaxError))throw error;checkpointIssue='Unreadable checkpoint JSON; rebuilding';}
    }
    if(checkpoint?.schema==='roa.sectorFinalizationCheckpoint.v1'&&checkpoint.validationHash===validationHash &&
        checkpoint.profile?.zoneId===p.zoneId&&checkpoint.profile.locationId===p.locationId&&Array.isArray(checkpoint.paths) &&
        (!checkpoint.resultHash||checkpoint.resultHash===hash(JSON.stringify({profile:checkpoint.profile,paths:checkpoint.paths,
          ...(ecology.enabled?{ecology:checkpoint.ecology}:{})})))) {
      Object.assign(p,checkpoint.profile);paths.push(...checkpoint.paths);reused=true;
      if(checkpoint.ecology)ecologicalReports.push(checkpoint.ecology);
    } else {
      const routes=paths?[]:undefined;
      p.processPipes=processPipes(p,catalog.relief,definition,root,catalog.profiles);
      attachObstacles(p,definition,catalog.relief);
      p.visibleShore=visibleShore(p,catalog.relief);
      if(latticeZoneSet.has(p.zoneId))attachRequiredGroundLattice(p,latticeCache,latticeGeometry,latticeCode);
      const refinement=engineering.surfaceRefinements?.find(row=>row.zone===p.zoneId);
      if(refinement){
        const patches=buildSurfacePatches(p,catalog.relief,refinement);
        if(!patches.validation.ok)throw new Error('Invalid surface patches '+p.zoneId);
        p.surfacePatches=patches.cells;
        if(refinement.nativeWetContour){
          p.physicalShore=buildRetainedWetContour(p,catalog.relief).edges;
        } else if(refinement.shore){
          const shoreline=buildPhysicalShore(p,catalog.relief,refinement);
          // An old visual-shore anchor can be fully wet against a shared sector edge;
          // it has no dry/wet root. The neighbour's actual wet edge is audited separately.
          const nonBoundaryMissing=shoreline.missing.filter(v=>!v.alreadyWetSharedEdge);
          if(nonBoundaryMissing.length)throw new Error('Missing physical shoreline roots '+p.zoneId+': '+nonBoundaryMissing.length);
          p.physicalShore=shoreline.edges;
        }
      }
      if(p.roadBankWalls?.length){
        p.roadBankContactWalls=fitRoadBankContactWalls(p);p.hasRoadBankContactWalls=true;
        p.roadBankContactFootings=buildRoadBankContactFootings(p);p.hasRoadBankContactFootings=true;
      }
      if(p.bridgeBankRevetments?.length){
        p.bridgeBankRevetmentMeshes=buildBridgeBankRevetmentMeshes(p,catalog.relief);
        attachObstacles(p,definition,catalog.relief);
      }
      p.placements=planPlacements(p,catalog.relief,definition);
      const habitatRule=engineering.habitatPlacements?.find(row=>row.zone===p.zoneId);
      if(habitatRule){
        const habitat=planHabitatPlacements(p,catalog.relief,definition,habitatRule.groups,{forbiddenAreas:habitatRule.forbiddenAreas});
        if(habitat.blocked)throw new Error('Authored habitat native inputs HOLD '+p.zoneId+': '+habitat.diagnostics.filter(d=>d.reason.startsWith('hold-')).map(d=>d.id).join(','));
        p.placements=mergeHabitatPlacements(p.placements,habitat);
      }
      p.placements=curation.preserveAtFinalization(p,p.placements,hydraulicCuration,{definitionOf:()=>definition});
      p.placements=preserveSavedTransportRetirements(p,p.placements,savedTransportPlan,{definition});
      let ecological;
      if(!placementPrefixOnly){
        ecological=applyEcologicalProfile(ecology,p,catalog.relief,definition);
        if(ecology.enabled)ecologicalReports.push(ecological);
        curation.assertFinalPlacements(p,hydraulicCuration,{definitionOf:()=>definition});
        p.functionalPlacements=planFunctional(p,catalog.relief,definition,{interactionPaths:routes,runtimeActorBodies:ecology.functionalSupplement?.bodies});
        p.navigation=planNavigation(p,catalog.relief,definition);
      }
      curation.assertFinalPlacements(p,hydraulicCuration,{definitionOf:()=>definition});
      if(checkpointFile)writeAtomicJson(checkpointFile,{schema:'roa.sectorFinalizationCheckpoint.v1',validationHash,
        resultHash:hash(JSON.stringify({profile:p,paths:routes,...(ecology.enabled?{ecology:ecological}:{})})),profile:p,paths:routes,...(ecology.enabled?{ecology:ecological}:{})});
      if(paths)paths.push(...routes);
    }
    } catch(error) {
      if(!collectFailures)throw error;
      failure=error.message;failures.push({zoneId:p.zoneId,message:failure});
    }
    onProgress?.({zone:p.zoneId,completed:++completed,reused,milliseconds:Date.now()-started,paths:paths?.length||0,
      failure,failureCount:failures.length,...(checkpointIssue?{checkpointIssue}:{})});
  }
  // Check the live geological parent before either ordinary or prefix publication.
  assertSurveyedSoilSourceCurrent(catalog);
  let sourceError=null;
  try{ecology.verify();if(sharedSnapshot()!==initialShared||[...sources].some(([file,value])=>hash(fs.readFileSync(file))!==value)
      ||latticeBytes&&hash(fs.readFileSync(latticeFile))!==hash(latticeBytes))sourceError='Sector sources changed during finalization; no final catalogue can be published';}
  catch(error){sourceError='Sector sources cannot be verified after finalization: '+error.message;}
  if(sourceError) {
    const message=sourceError;
    if(!collectFailures)throw new Error(message);
    failures.push({zoneId:null,message});
  }
  // Diagnostic passes retain successful checkpoints but never publish a partial world.
  const ecologyResult={enabled:ecology.enabled,fingerprint:ecology.fingerprint,reason:ecology.reason,reports:ecologicalReports,
    failedReports:ecology.reports.filter(r=>r.protectedDependencyConflicts?.length||r.diagnostics?.some(d=>d.reason.startsWith('hold-')))};
  if(!selection&&!failures.length&&latticeZones.length){
    catalog.groundLatticeZones=latticeZones;
    groundLattice.assertCatalog(catalog,{expectedZones:latticeZones,expectedCodeHash:latticeCode});
  }
  if(placementPrefixOnly){
    const poseBinding={schema:'roa.ecologicalNativePoseBinding.v1',
      sourceGeometrySHA256:ecology.geometrySHA256||prefixGeometry,
      nativePhysicalGeometrySHA256:ecology.nativePhysicalGeometrySHA256||null,
      nativeBoundsFingerprint:ecology.nativeAssetFingerprint||null,projectionCodeSHA256:ecology.projectionCodeSHA256||null,
      projectionBindings:ecology.projectionBindings||null,projectionBindingsSHA256:ecology.projectionBindingsSHA256||null,
      zones:catalog.profiles.filter(p=>!selection||selection.has(p.zoneId)).filter(p=>!prepared.get(p.zoneId)?.error)
        .map(p=>({zoneId:p.zoneId,locationId:p.locationId,sourceObjectsFingerprint:objectPoseSourceFingerprint(prepared.get(p.zoneId).definition)}))};
    return {catalog:failures.length?null:catalog,failures,ecology:{...ecologyResult,...poseBinding},
      wholeWorldAccepted:false,stage:'placement-prefix-only',...(selection?{selectedZones:[...selection]}:{})};
  }
  if(failures.length)return {catalog:null,paths,failures,ecology:ecologyResult};
  catalog.schema='roa.sectorSurfaces.v1';delete catalog.sourceHash;
  catalog.sourceHash=hash(JSON.stringify(catalog));
  return {catalog,paths,ecology:ecologyResult,...(selection?{wholeWorldAccepted:false,selectedZones:[...selection]}:{})};
}
module.exports={finalizeSectorCatalog,sharedSnapshot,requiredLatticeZones,attachRequiredGroundLattice};
