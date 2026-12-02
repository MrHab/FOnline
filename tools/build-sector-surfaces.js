'use strict';
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const {planAccess,prepareUntrustedGateRouteHints}=require('./lib/sector-access');
const {createReviewedServiceTrackWitness}=require('./lib/sector-reviewed-service-tracks');
const {addFoundations,addNativePadFoundations,shareFoundations,addCrossings,addJunctions,addGateJunctions,shareBridgeRoadProtection}=require('./lib/sector-engineering');
const {addBridgeGroundCuts}=require('./lib/sector-bridge-clearance');
const {addServiceWalkways,assertServiceWalkwayLandings}=require('./lib/sector-service-walkways');
const {applyResourceFootings}=require('./lib/sector-resource-footings');
const {applyCisternFootings}=require('./lib/sector-cistern-footings');
const {sectorSourceDefinition}=require('./lib/sector-source-definition');
const {finalizeSectorCatalog,sharedSnapshot}=require('./lib/sector-finalization');
const {applyPublishedSurveyReference}=require('./lib/sector-soil-publication-loader');
const {addLocalCrossings}=require('./lib/sector-crossings');
const {gradeAccess,resumeGradeAccess,applyRoadPhysicalBindings}=require('./lib/sector-grading');
const {cityPhysicalBindings,assertInstalledCityLayouts}=require('./lib/city-road-layouts');
const {worldPhysicalBindings,prepareWorldRoadEngineering,worldPortalOverrides,retireWorldPortalJunctions,assertInstalledWorldLayouts,serviceTraceAdapter,finalizeWorldGeometryGuards}=require('./lib/world-road-network');
const {applyWorldLandforms,worldNaturalBankStructures}=require('./lib/sector-world-landforms');
const urbanSupports=require('./lib/sector-urban-supports');
const municipalSource=require('./lib/sector-municipal-source-controls');
const {prepareNaturalBanks,attachNaturalBanks}=require('./lib/sector-natural-banks');
const {stvorNaturalBankStructures,composeNaturalBankStructures,NATIVE_PRODUCER}=require('./lib/sector-stvor-natural-banks');
const {assertNaturalBankDocument}=require('../src/server/natural-bank-document');
const {naturalBankPublication,FILES:naturalBankFiles}=require('./lib/world-natural-bank-publication');
const {hash:geographyHash}=require('./lib/world-geography');
const {fixedOwnerControls,assertInstalledProfiles,assertFinalGeometrySources,digest}=require('./lib/sector-authored-road-bypass');
const {reconcileJunctions}=require('./lib/sector-junctions');
const {applyInfrastructureLayouts}=require('./lib/sector-infrastructure-layout');
const {planSiteAccess}=require('./lib/sector-site-access');
const {addSiteWater}=require('./lib/sector-site-water');
const {bindRoadEndpoints}=require('./lib/sector-road-bindings');
const {processPipes}=require('./lib/sector-process-pipes');
const {buildRailInfrastructure}=require('./build-sector-rail-infrastructure');
const {applySolvedConnectedRailSource}=require('./lib/sector-connected-rail-closed-street');
const {applyRailDecks}=require('./apply-sector-rail-infrastructure');
const {applyWorldDryApproaches}=require('./lib/sector-world-dry-approaches');
const {loadRoadPlanningInputs}=require('./lib/sector-road-planning-inputs');
const {planRailSupports}=require('./plan-sector-rail-supports');
const {applyRoadBankTreatments}=require('./lib/sector-road-bank');
const {stvorCuts,stvorCityFoundation,stvorFoundations,stvorRoutes}=require('./lib/sector-stvor-hydrology');
const {stvorPrepareAccess,stvorJunctionWaterTreatment,stvorFinishAccess,stvorResumeGradeAccess,stvorFinalSoilContacts,stvorRebaseServiceWalkways}=require('./lib/sector-stvor-final-hydrology');
const { sampleField, mapPoint, sourcePoint, waterAt, groundHeight, isWaterAt, crossesWater } = require('../src/server/sector-surface');
const root = path.resolve(__dirname, '..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const json = file => JSON.parse(read(file));
const round = x => Number(x.toFixed(5));
const sourcePhaseHandoff=Symbol('verified connected rail geometry phase');
function assertSourcePhaseRequest(stage,options={}) {
  const {phase='after',geometryOnly=false,geometryOutput,phaseBinding}=options;
  if(phase!=='before'&&phase!=='after')throw new Error('Invalid connected rail source phase');
  if(geometryOnly!==true&&geometryOnly!==false)throw new Error('Geometry-only phase option must be boolean');
  if(options[sourcePhaseHandoff]){
    const context=options[sourcePhaseHandoff];
    if(context.phase!==phase||context.sourceSnapshot!==sourceSnapshot())throw new Error('Geometry phase source epoch changed');
    return context;
  }
  if(phase==='before'&&geometryOnly!==true)throw new Error('BEFORE source phase requires explicit geometry-only request');
  if(!geometryOnly){if(geometryOutput!==undefined||phaseBinding!==undefined)throw new Error('Unbound geometry-only output/binding');return {phase,geometryOnly:false};}
  if(geometryOnly!==true||!geometryOutput||!path.isAbsolute(geometryOutput))throw new Error('Geometry phase requires an explicit absolute external output');
  const output=path.resolve(geometryOutput),relative=path.relative(root,output);
  if(!relative||(!relative.startsWith('..'+path.sep)&&!path.isAbsolute(relative))||fs.existsSync(output)||fs.existsSync(output+'.receipt.json'))throw new Error('Geometry phase output must be new and outside the repository');
  const epoch=sourceSnapshot(),inputSHA256=digest(stage);
  if(phaseBinding?.schema!=='roa.connectedRailGeometryPhaseRequest.v1'||phaseBinding.phase!==phase||phaseBinding.sourceSnapshot!==epoch||stage?.sourceSnapshot!==epoch||phaseBinding.inputSHA256!==inputSHA256)throw new Error('Unbound geometry phase input/source epoch');
  return Object.freeze({phase,geometryOnly:true,output,sourceSnapshot:epoch,inputSHA256});
}
function field(text, name) {
  const m = text.match(new RegExp('^\\s*' + name + ': ([^\\r\\n]+)', 'm'));
  if (!m) throw new Error('Missing ' + name);
  return m[1].trim();
}
function readRelief() {
  const derived=json('data/kromka/world-geographic-relief.json');
  if(derived.schema!=='roa.worldGeographyBuild.v1'||derived.planSHA256!==geographyHash(json('data/kromka/world-geography.json'))
      ||derived.sourceFileSHA256!==crypto.createHash('sha256').update(read('data/kromka/world-relief-source.json')).digest('hex'))
    throw new Error('Stale shared geographic relief; rebuild its reviewed source field before roads');
  const shared=derived.field;
  if(!shared||!Number.isInteger(shared.samplesX)||!Number.isInteger(shared.samplesY)||shared.heights?.length!==shared.samplesX*shared.samplesY||!shared.heights.every(Number.isFinite))throw new Error('Invalid shared geographic field');
  const actual=readOriginalRelief();
  if(['samplesX','samplesY','width','depth'].some(k=>actual[k]!==shared[k])||actual.heights.some((h,i)=>Math.fround(h)!==Math.fround(shared.heights[i])))throw new Error('Unity relief resource differs from reviewed geographic field');
  return actual;
}
function readOriginalRelief() {
  const text = read('unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset');
  const f = { samplesX: Number(field(text, 'SamplesX')), samplesY: Number(field(text, 'SamplesY')),
    width: Number(field(text, 'WidthPoints')), depth: Number(field(text, 'HeightPoints')),
    heights: text.slice(text.indexOf('  Heights:')).split(/\r?\n/).filter(s => /^\s*- [-\d.]/.test(s)).map(s => Math.fround(Number(s.trim().slice(2)))) };
  if (f.heights.length !== f.samplesX * f.samplesY) throw new Error('Invalid original relief field');
  return f;
}
function readRiver(fieldData) {
  const text = read('unity-client/Assets/Resources/RealmOfAshes/DamRoadRiverSource.asset');
  const bytes = Buffer.from(field(text, '_typelessdata'), 'hex'), indices = Buffer.from(field(text, 'm_IndexBuffer'), 'hex');
  const count = Number(field(text, 'm_VertexCount')), stride = bytes.length / count;
  if (stride !== 32) throw new Error('Unsupported original river vertex stride');
  const v = Array.from({ length: count }, (_, i) => ({ x: bytes.readFloatLE(i * stride) / 0.1 + fieldData.width / 2,
    y: fieldData.depth / 2 - bytes.readFloatLE(i * stride + 8) / 0.1, h: bytes.readFloatLE(i * stride + 4) }));
  return Array.from({ length: Number(field(text, 'indexCount')) / 3 }, (_, i) =>
    Array.from({ length: 3 }, (_, j) => v[indices.readUInt16LE((i * 3 + j) * 2)]));
}
function waterMesh(triangles,p) {
  const vertices=[],indices=[],lookup=new Map();
  const index=v=>{const key=v.x.toFixed(5)+','+v.y.toFixed(5);if(lookup.has(key))return lookup.get(key);const n=vertices.length;lookup.set(key,n);vertices.push({x:round(((v.x-p.mapMinX)/20-0.5)*p.width),z:round((0.5-(v.y-p.mapMinY)/20)*p.depth),h:round((v.h-p.datum)*p.gain)});return n;};
  for(const source of triangles) {
    let polygon=source;
    for(const [axis,value,less] of [['x',p.mapMinX,false],['x',p.mapMinX+20,true],['y',p.mapMinY,false],['y',p.mapMinY+20,true]]) {
      const result=[];
      for(let i=0;i<polygon.length;i++) {
        const a=polygon[i],b=polygon[(i+1)%polygon.length],inA=less?a[axis]<=value:a[axis]>=value,inB=less?b[axis]<=value:b[axis]>=value;
        if(inA) result.push(a);
        if(inA!==inB) {const t=(value-a[axis])/(b[axis]-a[axis]);result.push({x:a.x+(b.x-a.x)*t,y:a.y+(b.y-a.y)*t,h:a.h+(b.h-a.h)*t});}
      }
      polygon=result;
      if(!polygon.length) break;
    }
    for(let i=1;i<polygon.length-1;i++) {
      const ids=[index(polygon[0]),index(polygon[i]),index(polygon[i+1])];
      if(new Set(ids).size===3) indices.push(...ids);
    }
  }
  const edges=new Map();
  for(let i=0;i<indices.length;i+=3) for(let j=0;j<3;j++) {
    const a=indices[i+j],b=indices[i+(j+1)%3],key=[a,b].sort((a,b)=>a-b).join(',');
    if(edges.has(key))edges.delete(key);else edges.set(key,{a:vertices[a],b:vertices[b]});
  }
  // A cut through the sector border is a continuation of water, not a shore.
  const realEdges=[...edges.values()].filter(e=>!(['x','z'].some(axis=>Math.abs(e.a[axis]-e.b[axis])<1e-4 && Math.abs(Math.abs(e.a[axis])-p[axis==='x'?'width':'depth']/2)<1e-3)));
  return {waterVertices:vertices,waterIndices:indices,waterEdges:realEdges};
}
function clipLine(a, b, p) {
  let low = 0, high = 1;
  const dx = b.x-a.x, dy = b.y-a.y;
  for (const [n,q] of [[-dx,a.x-p.mapMinX],[dx,p.mapMinX+p.mapSpan-a.x],[-dy,a.y-p.mapMinY],[dy,p.mapMinY+p.mapSpan-a.y]]) {
    if (Math.abs(n) < 1e-8) { if (q < 0) return null; continue; }
    const t = q/n;
    if (n < 0) low = Math.max(low,t); else high = Math.min(high,t);
    if (low > high) return null;
  }
  return [low,high].map(t => ({x:round(((a.x+dx*t-p.mapMinX)/p.mapSpan-0.5)*p.width),
    z:round((0.5-(a.y+dy*t-p.mapMinY)/p.mapSpan)*p.depth)}));
}
function applyLegacyDamRegionalApronIntent(profiles,engineering) {
  const intent=engineering.legacyDamGround;if(intent===undefined)return;
  if(JSON.stringify(Object.keys(intent).sort())!==JSON.stringify(['apronBlend','owner','schema'])||intent.schema!=='roa.legacyDamBedPlusLocalRail.v1'||intent.owner!=='z_10_10'||intent.apronBlend!==32)throw Error('Invalid explicit Golden legacy bed source intent');
  for(const p of profiles)if(['z_09_10','z_09_11','z_10_11'].includes(p.zoneId)){
    if(p.legacyDamRegionalApronBlend!==undefined||p.width!==320||p.depth!==320||p.gain!==160)throw Error('Stale Golden regional apron source');p.legacyDamRegionalApronBlend=intent.apronBlend;
  }
}
function applyLegacyDamGroundIntent(profiles,engineering) {
  const intent=engineering.legacyDamGround;if(intent===undefined)return {applied:false};
  if(JSON.stringify(Object.keys(intent).sort())!==JSON.stringify(['apronBlend','owner','schema'])||intent.schema!=='roa.legacyDamBedPlusLocalRail.v1'||intent.owner!=='z_10_10'||intent.apronBlend!==32)throw Error('Invalid explicit Golden legacy bed source intent');
  const owners=profiles.filter(p=>p.zoneId===intent.owner);if(owners.length!==1)throw Error('Golden legacy bed needs its single actual source owner');const p=owners[0];
  if(!p.legacyDam||p.width!==320||p.depth!==320||p.gain!==160||p.legacyDamGroundPolicy!==undefined||p.legacyDamApronBlend!==undefined)throw Error('Stale Golden legacy bed source frame or policy');
  const pads=(p.foundations||[]).filter(f=>!f.foreign&&f.x===-82&&f.z===-106&&f.halfX===70&&f.halfZ===30&&f.height===0&&!f.afterHydro&&!f.afterRoads);
  if(pads.length!==1||pads[0].blend!==24)throw Error('Stale Golden canonical apron predecessor');
  applyLegacyDamRegionalApronIntent(profiles,engineering);
  pads[0].blend=intent.apronBlend;p.legacyDamGroundPolicy=intent.schema;p.legacyDamApronBlend=intent.apronBlend;
  return {applied:true,owner:p.zoneId,policy:intent.schema,apronBlendBefore:24,apronBlendAfter:intent.apronBlend,canonicalForeignCopiesRequireShareFoundations:true,sourceHeightQueries:0};
}
function sourceSnapshot() {
    const files=['data/kromka/municipal-catchment-source.json','data/kromka/connected-collector-source.json','tools/build-sector-surfaces.js','data/kromka/solved-connected-rail.json','data/global-map.json','data/kromka/zone-graph.json',
      'data/kromka/dam-road-river-profile.json','data/kromka/dam-road-rail.json','data/kromka/vehicles.json','data/kromka/stvor-hydrology.json',
      'data/kromka/city-road-layouts.json','tools/lib/city-road-layouts.js',
      'data/kromka/world-dry-approaches.json','data/kromka/hydraulic-ecological-actions.json',
      'data/kromka/world-road-layouts.json','tools/lib/world-road-network.js','data/kromka/reservoir-road-junction.json','tools/relocate-reservoir-road-junction.js','data/kromka/river133-crossing.json','data/kromka/grounded-western-rail.json','data/kromka/cascade-trunk-burial.json',
      'data/kromka/rail-tunnel-curves.json','tools/lib/rail-tunnel-curves.js','tools/lib/straight-eastern-rail.js','tools/lib/eastern-rail-city-ground-retention.js',
      'tools/lib/sector-access.js','tools/lib/sector-road-formation.js','tools/lib/sector-road-junction-source.js','tools/lib/sector-road-earthwork-scope.js','tools/lib/sector-contained-road-bench.js',
      'data/kromka/world-relief-source.json','data/kromka/world-geography.json','data/kromka/world-geographic-relief.json',
      'data/kromka/city-urban-layouts.json','data/kromka/city-urban-supports.json','tools/lib/city-urban-layouts.js','tools/lib/sector-urban-supports.js',
      'unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset',
      'unity-client/Assets/Resources/RealmOfAshes/DamRoadRiverSource.asset'];
    if(fs.existsSync(path.join(root,'data/kromka/straight-eastern-rail.json')))files.push('data/kromka/straight-eastern-rail.json');
    if(fs.existsSync(path.join(root,'data/kromka/straight-eastern-rail-source-bindings.json')))files.push('data/kromka/straight-eastern-rail-source-bindings.json');
    if(fs.existsSync(path.join(root,'data/kromka/straight-eastern-rail-city-ground-retention.json')))files.push('data/kromka/straight-eastern-rail-city-ground-retention.json');
    if(fs.existsSync(path.join(root,'data/kromka/straight-eastern-rail-road-approaches.json')))files.push('data/kromka/straight-eastern-rail-road-approaches.json');
    for(const directory of ['data/zones/authored','data/locations'])
      for(const name of fs.readdirSync(path.join(root,directory)).filter(name=>name.endsWith('.json')).sort())
        files.push(directory+'/'+name);
    return crypto.createHash('sha256').update(JSON.stringify({shared:sharedSnapshot(),nativeGroundCodeSHA256:require('../src/server/sector-ground-lattice').codeHash(root),
      files:files.map(file=>[file,crypto.createHash('sha256').update(read(file)).digest('hex')])})).digest('hex');
}
function applyAuthoredTerrainDetail(profile,definition){
  const detail=definition.map?.terrainSegments;if(detail===undefined)return profile;
  if(detail!==128&&detail!==256)throw new Error('Unsupported authored native terrain detail '+definition.id);
  profile.terrainSegments=Math.max(profile.terrainSegments||128,detail);return profile;
}
function dryApproachSourceOptions(options){
 if(!Object.hasOwn(options,'dryApproachSourceContactProvider'))return{};
 const p=options.dryApproachSourceContactProvider;if(!(typeof p==='function'||p&&typeof p==='object'&&!Array.isArray(p)))throw new Error('Actual dry approach source contact provider/factory required');return{dryApproachSourceContactProvider:p};
}
function applyFinalWalkGeometryRepairs(catalog,engineering,{definitionOf,nativeBounds}={}) {
  const profiles=catalog.profiles,field=catalog.relief,keys=new Set(),digest=value=>crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
  if(!Array.isArray(profiles)||profiles.length!==197||!field)throw new Error('Complete current source required for final walk geometry');
  for(const row of engineering.finalBridgeDryLandings||[]) {
    const key=row.zone+'/'+row.bridge;if(keys.has(key))throw new Error('Duplicate final dry bridge landing '+key);keys.add(key);
    const p=profiles.find(p=>p.zoneId===row.zone),matches=p?.bridges?.filter(b=>b.id===row.bridge);
    if(matches?.length!==1||matches[0].style!==row.style||matches[0].halfWidth!==row.halfWidth||!(Number.isFinite(row.dryLandingBlend)&&row.dryLandingBlend>0))throw new Error('Invalid final dry bridge landing '+key);
    if(matches[0].dryLandingBlend!==undefined&&matches[0].dryLandingBlend!==row.dryLandingBlend)throw new Error('Final dry bridge landing differs '+key);
    matches[0].dryLandingBlend=row.dryLandingBlend;
    if(row.dryLandingCorridorIds!==undefined) {
      const ids=row.dryLandingCorridorIds;
      if(!Array.isArray(ids)||!ids.length||new Set(ids).size!==ids.length||ids.some(id=>typeof id!=="string"||p.corridors.filter(c=>c.id===id).length!==1))throw new Error("Invalid final finite landing corridors "+key);
      if(matches[0].dryLandingCorridorIds!==undefined&&digest(matches[0].dryLandingCorridorIds)!==digest(ids))throw new Error("Final finite landing corridors differ "+key);
      matches[0].dryLandingCorridorIds=ids.slice();
    }
  }
  const A=require('./lib/sector-authored-road-bypass'),G=require('./lib/sector-grading'),O=require('./lib/sector-obstacles');
  for(const row of engineering.finalRoadEarthworks||[]) {
    const key=row.zone+'/'+row.road;if(keys.has(key))throw new Error('Duplicate final road earthwork '+key);keys.add(key);
    const p=profiles.find(p=>p.zoneId===row.zone),road=p?.roads?.find(r=>r.id===row.road);
    if(!road||digest(road)!==row.sourceRoadSHA256||!['road','track'].includes(road.type)||(!row.finiteBench&&p.corridors.some(c=>c.id===p.zoneId+'_'+row.road)))throw new Error('Final road earthwork source changed '+key);
    const definition=definitionOf?definitionOf(p):require('./lib/sector-source-definition').sectorSourceDefinition(json(p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json'));
    const bounds=(nativeBounds||json('data/kromka/sector-visual-bounds.json')).profiles.find(r=>r.locationId===p.locationId);
    if(row.finiteBench){
      require('./lib/sector-contained-road-bench').applyGateWestBenches(p,field,row,definition,bounds);
      continue;
    }
    if(A.digest(definition.objects.map(A.canonicalObject).sort((a,b)=>a.id.localeCompare(b.id)))!==row.sourceObjectTRSSHA256)throw new Error('Final road native source TRS changed '+key);
    if(digest(bounds)!==row.nativeBoundsSHA256)throw new Error('Final road native bounds changed '+key);
    if(row.targetGrade!==.18||!(row.halfWidth>=road.halfWidth&&row.blend>0&&row.boundaryMargin>row.halfWidth+row.blend))throw new Error('Invalid contained road landscape '+key);
    const route=row.route.map(([x,z])=>({x,z}));if(route.length<2||route.some(q=>![q.x,q.z].every(Number.isFinite))||Math.hypot(route[0].x-road.a.x,route[0].z-road.a.z)>1e-8||Math.hypot(route.at(-1).x-road.b.x,route.at(-1).z-road.b.z)>1e-8)throw new Error('Final road endpoints changed '+key);
    if(row.crossing){
      const x=row.crossing;if(digest(require('../src/server/sector-ground-lattice').baseProfile(p))!==row.sourceProfileSHA256||x.preserveControls!==true||x.clearance!==.9||x.maxGrade!==.18||x.source.id!==row.road+'_canal_road_bridge'||x.source.halfWidth!==4.4||x.source.style!=='concrete'||p.bridges.some(b=>b.id===x.source.id))throw new Error('Final road crossing source changed '+key);
      const bridge=require('./lib/sector-bridge-deck').clearBridge(p,x.source,{clearance:x.clearance,maxGrade:x.maxGrade,preserveControls:true});if(digest(bridge)!==x.actualExpectedBridgeSHA256)throw new Error('Final road crossing differs from original bounded design '+key);p.bridges.push(bridge);
    }
    road.points=route;road.blocked=false;O.attachObstacles(p,definition,field);
    const c=G.gradeRoad(p,field,road,row.targetGrade,0,true,0,true);
    for(let i=1;i<c.points.length;i++)if(Math.abs(c.points[i].h-c.points[i-1].h)>row.targetGrade*Math.hypot(c.points[i].x-c.points[i-1].x,c.points[i].z-c.points[i-1].z)+1e-7)throw new Error('Final road source missed its actual design grade '+key);
    c.halfWidth=row.halfWidth;c.blend=row.blend;
    const inside=q=>Math.abs(q.x)<=p.width/2-row.boundaryMargin&&Math.abs(q.z)<=p.depth/2-row.boundaryMargin;
    let first=c.points.findIndex(inside),last=c.points.length-1;while(last>=0&&!inside(c.points[last]))last--;
    if(first<1||last<=first||last>=c.points.length-1||c.points.slice(first,last+1).some(q=>!inside(q)))throw new Error('Final road earthwork is not one contained interior bench '+key);
    c.points=c.points.slice(first,last+1);c.limits=[0,...c.limits.slice(first+1,last+1)];
    // The rounded finite corridor caps feather into the actual shallow native approaches.
    // Its entire 6m bench plus 6m radial blend stays inside this owner's source rectangle.
    p.corridors.push(c);
  }
  // Explicit current-saved source domain; ordinary pre-crossing fingerprints stay strict.
  for(const recipe of engineering.finalCrossingRepairs||[]) {
    const C=require('./lib/sector-authored-dam-crest'),A=require('./lib/sector-authored-road-bypass'),sourceDigest=A.digest,owners=[recipe.a,recipe.b].map(id=>profiles.find(p=>p.zoneId===id));
    if(owners.some(p=>!p)||recipe.deckProfile?.source?.schema!=='roa.finalSavedCrossingRepairSource.v1')throw Error('Unbound final crossing repair');
    const source=recipe.deckProfile.source,samples=recipe.deckProfile.points,round=n=>Number(n.toFixed(6));
    if(source.fieldSHA256!==sourceDigest(field)||source.recipeSHA256!==sourceDigest(Object.fromEntries(Object.entries(recipe).filter(([k])=>k!=='deckProfile'))))throw Error('Final crossing field/recipe changed');
    const project=p=>{const proof=source.owners.find(v=>v.zoneId===p.zoneId);if(!proof||sourceDigest(proof.previousBridge)!==proof.previousBridgeSHA256||sourceDigest(A.frame(p))!==sourceDigest(proof.frame)||sourceDigest({waterVertices:p.waterVertices,waterIndices:p.waterIndices,waterEdges:p.waterEdges})!==proof.sourceWaterSHA256)throw Error('Invalid bound previous crossing/frame/water');const prior=proof.previousBridge,local=w=>({x:round((w.x-p.mapMinX-10)/20*p.width),z:round((p.mapMinY+10-w.y)/20*p.depth),h:round((w.h-p.datum)*p.gain)}),full=samples.map(local),points=[];
      if(prior.style!==recipe.style||Math.abs(prior.halfWidth-recipe.halfWidthMap/20*p.width)>1e-9)throw Error('Final crossing construction family/width changed');
      for(let i=1;i<samples.length;i++){const start=samples[i-1],end=samples[i];let low=0,high=1;for(const[axis,min]of[['x',p.mapMinX],['y',p.mapMinY]]){const d=end[axis]-start[axis];if(Math.abs(d)<1e-9){if(start[axis]<min-1e-6||start[axis]>min+20+1e-6){low=1;high=0;}continue;}const u=(min-start[axis])/d,v=(min+20-start[axis])/d;low=Math.max(low,Math.min(u,v));high=Math.min(high,Math.max(u,v));}if(low>high+1e-9)continue;for(const t of[low,high]){const v=local({x:start.x+(end.x-start.x)*t,y:start.y+(end.y-start.y)*t,h:start.h+(end.h-start.h)*t});if(points.length&&Math.hypot(points.at(-1).x-v.x,points.at(-1).z-v.z)<1e-5)continue;points.push(v);}}
      if(points.length<2)throw Error('Final crossing misses actual owner');return{...prior,a:full[0],b:full.at(-1),points:full,height:full[0].h,boundaryEnds:[points[0],points.at(-1)]};};
    const expected=owners.map(project),already=owners.every((p,i)=>{const actual=p.bridges.find(b=>b.id===recipe.id),wanted={...expected[i]};if((engineering.finalCrossingCuts||[]).some(c=>c.crossingId===recipe.id&&c.owners.includes(p.zoneId)&&c.suppressDryLanding===true)&&actual?.dryLandingBlend===undefined)delete wanted.dryLandingBlend;return sourceDigest(actual)===sourceDigest(wanted);});
    if(already)continue;
    const old=owners[0].bridges.find(b=>b.id===recipe.id);if(!old||old.style!==recipe.style)throw Error('Missing original final crossing');
    const world=(p,v)=>({x:p.mapMinX+10+v.x/p.width*20,y:p.mapMinY+10-v.z/p.depth*20,h:p.datum+v.h/p.gain});
    const sourceSamples=(old.points||[old.a,old.b]).map(v=>world(owners[0],{...v,h:v.h??old.height})),axisA={x:sourceSamples[0].x,y:sourceSamples[0].y},axisB={x:sourceSamples.at(-1).x,y:sourceSamples.at(-1).y};
    const context={phase:'finalSavedCrossingRepair',profiles,field,axisA,axisB,sourceSamples,landingAlongMap:null,landingHalfMap:0},product=C.buildAuthoredDamCrestProfile(recipe,context);
    if(!product)throw Error('Original authored crossing producer did not return a product');
    if(sourceDigest(product.samples)!==sourceDigest(samples))throw Error('Authored producer changed design points');for(let i=0;i<owners.length;i++)owners[i].bridges[owners[i].bridges.findIndex(b=>b.id===recipe.id)]=expected[i];
  }
  // Final authored access uses the original road/footing operators after saved source replay.
  if(engineering.finalRoadRealignments?.length) {
    const rows=engineering.finalRoadRealignments;
    if(rows.some(r=>r.phase!==11||!r.preserveControls||!Array.isArray(r.route)||r.route.length<2||!Number.isFinite(r.preferredGrade)||r.preferredGrade<=0||r.preferredGrade>.18))throw Error('Invalid final road realignment');
    // Regrade only declared roads against the unchanged accepted corridor context.
    // The whole-network solver would re-solve unrelated saved source owners.
    const changed=new Set(),owners=new Map(),beforeUnbound=profiles.map(p=>digest((p.corridors||[]).filter(c=>!rows.some(r=>c.id===r.zone+'_'+r.road))));
    for(const row of rows) {
      const p=profiles.find(p=>p.zoneId===row.zone),road=p?.roads.find(r=>r.id===row.road),id=row.zone+'_'+row.road;
      if(!p||!road||road.blocked||!['track','road'].includes(road.type)||changed.has(id)||row.authoredRoute||row.trunk||row.turn||row.bridgeLandingRun)throw Error('Unsupported/duplicate final road realignment '+id);
      const route=row.route.map(([x,z])=>({x,z}));
      if(route.some(q=>![q.x,q.z].every(Number.isFinite))||Math.hypot(route[0].x-road.a.x,route[0].z-road.a.z)>.01||Math.hypot(route.at(-1).x-road.b.x,route.at(-1).z-road.b.z)>.01)throw Error('Final realignment moved a fixed endpoint '+id);
      const candidate={...road,points:route},working={...p,roads:p.roads.map(r=>r===road?candidate:r),corridors:p.corridors.filter(c=>c.id!==id)};
      const c=G.gradeRoad(working,field,candidate,row.preferredGrade,row.landing??12,true,0,true);
      for(let i=1;i<c.points.length;i++)if(Math.abs(c.points[i].h-c.points[i-1].h)>row.preferredGrade*Math.hypot(c.points[i].x-c.points[i-1].x,c.points[i].z-c.points[i-1].z)+1e-7)throw Error('Final road exceeded its authored grade '+id);
      if(row.earthworkHalfWidth!==undefined){if(!Number.isFinite(row.earthworkHalfWidth)||row.earthworkHalfWidth<road.halfWidth)throw Error('Invalid final road earthwork width '+id);c.halfWidth=Math.max(c.halfWidth,row.earthworkHalfWidth);}
      p.roads[p.roads.indexOf(road)]=candidate;p.corridors=p.corridors.filter(v=>v.id!==id);p.corridors.push(c);changed.add(id);owners.set(id,{p,c});
    }
    // The original world-frame propagation retains every real neighbouring copy.
    const carriers=profiles.map(p=>({...p,corridors:[]}));G.shareCorridors(carriers,owners);
    const reached=[],retainedForeign=[];
    const localInfluence=(p,c)=>{
      if(!c)return{segments:[]};
      const points=c.earthworkPoints||c.points,reach=c.halfWidth+c.blend,segments=[];
      if(c.formationEndBlend!==undefined)return null; // finite station fades depend on the entire route
      for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i];if(Math.max(a.x,b.x)+reach< -p.width/2||Math.min(a.x,b.x)-reach>p.width/2||Math.max(a.z,b.z)+reach< -p.depth/2||Math.min(a.z,b.z)-reach>p.depth/2)continue;segments.push([a,b]);}
      if(!segments.length)return{segments};
      const metadata={...c};delete metadata.points;delete metadata.earthworkPoints;delete metadata.limits;
      return{metadata,segments};
    };
    for(let i=0;i<profiles.length;i++) {
      const p=profiles[i],copies=carriers[i].corridors.filter(c=>changed.has(c.id)),old=p.corridors,own=Array.from(owners.values()).filter(v=>v.p===p),by=new Map(copies.map(c=>[c.id,c]));
      for(const {c} of own)by.set(c.id,c);
      // Whole-route foreign rows may change outside this owner's entire terrain rectangle.
      // Preserve the accepted row only when every potentially influential segment is literal.
      for(const id of changed)if(owners.get(id).p!==p){const prior=old.find(c=>c.id===id),next=by.get(id),a=localInfluence(p,prior),b=localInfluence(p,next);if(a&&b&&digest(a)===digest(b)){if(prior)by.set(id,prior);else by.delete(id);if(digest(prior??null)!==digest(next??null))retainedForeign.push({zoneId:p.zoneId,roadId:id,reason:a.segments.length?'all-influential-segments-and-metadata-literal':'old-and-new-influence-outside-entire-owner'});}}
      const merged=[],used=new Set();for(const c of old){if(!changed.has(c.id)){merged.push(c);continue;}if(by.has(c.id)){merged.push(by.get(c.id));used.add(c.id);}}
      for(const [id,c] of by)if(!used.has(id))merged.push(c);
      if(digest(old)!==digest(merged))reached.push(p.zoneId);p.corridors=merged;
      if(digest(p.corridors.filter(c=>!changed.has(c.id)))!==beforeUnbound[i])throw Error('Final road altered an unbound corridor '+p.zoneId);
    }
    console.log(JSON.stringify({phase:'final-road-corridor-propagation',roadIds:[...changed],corridorOwners:reached,retainedForeign,unboundCorridorsLiteral:true,wholeNetworkReconciled:false}));
  }
  const finalCuts=engineering.finalCrossingCuts||[];
  if(finalCuts.length) {
    const carriers=profiles.map(p=>({...p,foundations:[]}));
    for(const row of finalCuts) {
      const f=row.foundation;
      if(!row.crossingId||!Array.isArray(row.owners)||row.owners.length!==2||new Set(row.owners).size!==2||row.suppressDryLanding!==true||!f||f.afterRoads!==true||f.cutOnly!==true||f.fillWater!==false||f.shape!=='polygon'||!Array.isArray(f.points)||f.points.length!==4||!Array.isArray(f.levelPoints)||f.levelPoints.length<2||!Number.isFinite(f.height)||f.blend<=0||f.blend>2||!row.owners.includes(f.zone))throw Error('Invalid finite crossing cut');
      for(const id of row.owners){const p=profiles.find(p=>p.zoneId===id),b=p?.bridges.find(b=>b.id===row.crossingId);if(!b||b.style!==row.style||b.halfWidth!==row.halfWidth)throw Error('Final crossing source differs');delete b.dryLandingBlend;}
      addFoundations(carriers,field,{foundations:[f]});
    }
    shareFoundations(carriers);
    for(let i=0;i<profiles.length;i++)for(const f of carriers[i].foundations){const existing=profiles[i].foundations.filter(q=>q.worldKey===f.worldKey||f.id&&q.id===f.id);if(existing.length){if(existing.length!==1||A.digest(existing[0])!==A.digest(f))throw Error('Changed existing final crossing cut');}else profiles[i].foundations.push(f);}
  }
  // A separate authored access fixture; historical Saved deck bytes above remain exact.
  for(const recipe of engineering.serviceWalkways||[])if(recipe.entryBarrier!==undefined){
    const p=profiles.find(p=>p.zoneId===recipe.zone),b=p?.bridges?.find(b=>b.id===recipe.id),g=recipe.entryBarrier;
    if(recipe.zone!=='z_12_13'||recipe.id!=='ore_bank_service_walkway'||!b||b.style!=='metalService'||b.halfWidth!==1.6||p.width!==320||p.depth!==320||p.gain!==160||JSON.stringify(g)!==JSON.stringify({"schema":"roa.oreWalkwayEntryBarrier.v1","track":"resource_ore_walkway","station":3,"clearWidth":1.4,"depth":0.3,"height":1.1}))throw Error('Unknown authored ore entry barrier');
    if(b.entryBarrier!==undefined)throw Error('Duplicate ore entry barrier');b.entryBarrier={...g};
    require('../src/server/sector-utilities').bridgeEntryBlockers(p);
  }
  return {dryBridgeLandings:(engineering.finalBridgeDryLandings||[]).length,roadEarthworks:(engineering.finalRoadEarthworks||[]).length};
}

function mergeSelectedCatalog(published,fresh,selectedZones,graph,baseProfile){
  const selection=new Set(selectedZones),zones=new Set(graph.zones.map(z=>z.id));
  if(!selection.size||selection.size!==selectedZones.length||selectedZones.some(id=>!zones.has(id)))throw Error('Invalid --only sector selection');
  for(const catalog of [published,fresh])if(catalog.schema!=='roa.sectorSurfaces.v1'||catalog.profiles.length!==zones.size||new Set(catalog.profiles.map(p=>p.zoneId)).size!==zones.size||catalog.profiles.some(p=>!zones.has(p.zoneId)))throw Error('Selected publication requires complete source and published catalogues');
  for(const key of ['relief','gateBindings','naturalBanks'])if(JSON.stringify(published[key])!==JSON.stringify(fresh[key]))throw Error('Selected publication changed global '+key+'; construct the complete world');
  const by=new Map(fresh.profiles.map(p=>[p.zoneId,p]));
  for(const old of published.profiles)if(!selection.has(old.zoneId)&&JSON.stringify(baseProfile(old))!==JSON.stringify(baseProfile(by.get(old.zoneId))))throw Error('Selected publication changed an unselected source/stencil owner '+old.zoneId+'; include affected neighbours');
  return{...fresh,profiles:published.profiles.map(p=>selection.has(p.zoneId)?by.get(p.zoneId):p)};
}
function buildSelected(options){
  const selectedZones=options.selectedZones,ordinary={...options};delete ordinary.selectedZones;
  if(!Array.isArray(selectedZones)||!selectedZones.length||process.argv.includes('--stage-only')||process.argv.includes('--check'))throw Error('Invalid selected source construction request');
  const graph=json('data/kromka/zone-graph.json'),published=json('data/kromka/sector-surfaces.json'),snapshot=sourceSnapshot(),argv=process.argv.slice();let fresh;
  // Retain all genuine whole197 U/road/B/survey constructors and body gates.
  // Selected publication is conservative; this does not promise a partial build.
  if(!process.argv.includes('--geometry-only'))process.argv.push('--geometry-only');
  try{fresh=build(ordinary);}finally{process.argv.splice(0,process.argv.length,...argv);}
  const merged=mergeSelectedCatalog(published,fresh,selectedZones,graph,require('../src/server/sector-ground-lattice').baseProfile),untouched=new Map(published.profiles.filter(p=>!selectedZones.includes(p.zoneId)).map(p=>[p.zoneId,JSON.stringify(p)]));
  if(sourceSnapshot()!==snapshot)throw Error('Selected publication source epoch changed');
  if(process.env.ROA_SURFACE_PREFINALIZE_OUT){const output=path.resolve(process.env.ROA_SURFACE_PREFINALIZE_OUT);if(output.startsWith(root+path.sep)||fs.existsSync(output))throw Error('Selected prefinalization requires new external output');fs.mkdirSync(path.dirname(output),{recursive:true});fs.writeFileSync(output,JSON.stringify({schema:'roa.sectorSurfacePrefinalization.v1',selectedZones,sourceSnapshot:snapshot,catalog:merged})+'\n',{flag:'wx'});return merged;}
  if(process.argv.includes('--geometry-only')){delete merged.sourceHash;merged.sourceHash=crypto.createHash('sha256').update(JSON.stringify(merged)).digest('hex');return merged;}
  finalizeSectorCatalog(merged,{selectedZones});
  if(fs.existsSync(path.join(root,'data/kromka/straight-eastern-rail.json')))require('./lib/straight-eastern-rail').preservePlacementOverrides(merged,json('data/kromka/straight-eastern-rail.json'),{selectedZones});
  for(const p of merged.profiles)if(untouched.has(p.zoneId)&&JSON.stringify(p)!==untouched.get(p.zoneId))throw Error('Selected finalization changed unselected profile '+p.zoneId);
  if(sourceSnapshot()!==snapshot)throw Error('Selected publication source epoch changed');
  return merged;
}

function build(options={}) {
  if(Array.isArray(options))return buildSelected({selectedZones:options});
  if(Object.hasOwn(options,'selectedZones'))return buildSelected(options);
  const dryApproachSource=dryApproachSourceOptions(options);
  const hintReference=options.untrustedGateRouteCandidates;
  let untrustedGateRouteHints=null;
  const checkHint=()=>{if(hintReference){if(!path.isAbsolute(hintReference.file)||!/^[a-f0-9]{64}$/.test(hintReference.SHA256)
    ||crypto.createHash('sha256').update(fs.readFileSync(hintReference.file)).digest('hex')!==hintReference.SHA256)throw Error('Untrusted gate candidate bytes changed');}};
  if(hintReference){checkHint();untrustedGateRouteHints=prepareUntrustedGateRouteHints(JSON.parse(fs.readFileSync(hintReference.file,'utf8')));}
  const initialSources=sourceSnapshot();
  const verifySources=()=>{
    checkHint();
    if(sourceSnapshot()!==initialSources)
      throw new Error('World source files changed during geometry generation; no catalog can be published');
  };
  const graph = json('data/kromka/zone-graph.json'), map = json('data/global-map.json'), relief = readRelief();
  const engineering=json('data/kromka/sector-engineering.json');
  const municipalDocument=municipalSource.loadSourceDocument(engineering.municipalCatchmentSource,root);
  const worldRoadLayouts=municipalSource.withJunctionOverrides(json('data/kromka/world-road-layouts.json'),municipalDocument);
  const reviewedServiceTracks=createReviewedServiceTrackWitness({globalMap:map,layouts:worldRoadLayouts,sourcePoint,clipLine});
  const hydrology=json('data/kromka/stvor-hydrology.json');
  let river = readRiver(relief);
  const damDatum=sampleField(relief,200.675,216.625);
  const waterLevel=y=>{
    const z=(210-y)*16;
    let h=z < -140 ? -0.15+(-140-z)*0.007 : z<=-72 ? -0.15-(z+140)*0.0005 : z+72<24 ? -0.184-0.0175*(z+72)*(z+72)/48 : -0.184-0.0175*(z+60);
    return damDatum+h/160;
  };
  for(const point of new Set(river.flat())) {
    const sourceX=point.x;
    for(let i=0;i<20;i++) point.x=sourceX+(point.x-sourcePoint(point.x,point.y).x);
    const distance=Math.hypot(Math.max(200-point.x,0,point.x-220),Math.max(200-point.y,0,point.y-220));
    const t=Math.min(1,distance/5),blend=1-t*t*(3-2*t);
    point.h=point.h*(1-blend)+waterLevel(point.y)*blend;
  }
  // Reframe the authored spillway into its canonical cell. Both neighbouring
  // water cuts sample these same banks; there is no overlapping legacy cutout.
  const originalRiver=river,dam=json('data/kromka/dam-road-river-profile.json');
  const rowBanks=y=>{
    let left=Infinity,right=-Infinity;
    for(const tri of originalRiver)for(let i=0;i<3;i++) {
      const a=tri[i],b=tri[(i+1)%3];
      if((a.y-y)*(b.y-y)>0||Math.abs(a.y-b.y)<1e-8)continue;
      const x=a.x+(b.x-a.x)*(y-a.y)/(b.y-a.y);
      if(x<180||x>240)continue;
      left=Math.min(left,x);right=Math.max(right,x);
    }
    return {left,right};
  };
  const rowCache=new Map();
  const banks=y=>{const key=y.toFixed(7);if(!rowCache.has(key))rowCache.set(key,rowBanks(y));return rowCache.get(key);};
  const clipY=(poly,y,less)=>{
    const out=[];
    for(let i=0;i<poly.length;i++) {
      const a=poly[i],b=poly[(i+1)%poly.length],ia=less?a.y<=y:a.y>=y,ib=less?b.y<=y:b.y>=y;
      if(ia)out.push({...a});
      if(ia!==ib){const t=(y-a.y)/(b.y-a.y);out.push({x:a.x+(b.x-a.x)*t,y,h:a.h+(b.h-a.h)*t});}
    }
    return out;
  };
  const transformBank=v=>{
    if(v.x<180||v.x>240)return v;
    const original=banks(v.y);if(!Number.isFinite(original.left)||original.right-original.left<1e-6)return v;
    const z=Math.max(-160,Math.min(160,(210-v.y)*16)),index=(z/320+.5)*dam.segments,low=Math.min(Math.floor(index),dam.segments-1),t=index-low;
    const center=dam.centers[low]*(1-t)+dam.centers[low+1]*t,half=dam.halfWidths[low]*(1-t)+dam.halfWidths[low+1]*t;
    const left=200+(center-half+160)/16,right=200+(center+half+160)/16;
    const distance=Math.max(200-v.y,0,v.y-220),f=Math.min(1,distance/10),weight=1-f*f*(3-2*f);
    const u=(v.x-original.left)/(original.right-original.left);
    return {x:v.x*(1-weight)+(left+(right-left)*u)*weight,y:v.y,h:v.h*(1-weight)+waterLevel(v.y)*weight};
  };
  river=[];
  for(const triangle of originalRiver) {
    const min=Math.min(...triangle.map(v=>v.y)),max=Math.max(...triangle.map(v=>v.y));
    if(max<190||min>230||Math.max(...triangle.map(v=>v.x))<180||Math.min(...triangle.map(v=>v.x))>240){river.push(triangle);continue;}
    const polys=[clipY(triangle,190,true),clipY(triangle,230,false)];
    const step=20/dam.segments,start=Math.max(190,190+Math.floor((min-190)/step)*step),end=Math.min(230,max);
    for(let y=start;y<end-1e-8;y+=step)polys.push(clipY(clipY(triangle,y,false),y+step,true).map(transformBank));
    for(const poly of polys)for(let i=1;i<poly.length-1;i++)river.push([poly[0],poly[i],poly[i+1]]);
  }
  const globalEdges=new Map();
  const key=v=>v.x.toFixed(5)+','+v.y.toFixed(5);
  for(const triangle of river) for(let i=0;i<3;i++) {
    const a=triangle[i],b=triangle[(i+1)%3],k=[key(a),key(b)].sort().join('|');
    if(globalEdges.has(k))globalEdges.delete(k);else globalEdges.set(k,{a,b});
  }
  // Prepare the complete canonical world after the real spillway transform,
  // before any cell clipping can remove a neighbouring shoreline or water body.
  const shaFile=file=>crypto.createHash('sha256').update(fs.readFileSync(path.join(root,file))).digest('hex');
  const structuralBanks=stvorNaturalBankStructures(hydrology,{sourceFile:'data/kromka/stvor-hydrology.json',sourceSHA256:shaFile('data/kromka/stvor-hydrology.json'),nativeProducerSHA256:shaFile(NATIVE_PRODUCER)});
  const canonicalEdges=[...globalEdges.values()];
  const preparedTerrainBanks=worldNaturalBankStructures(json('data/kromka/world-geography.json'),{sourceFile:'data/kromka/world-geography.json',sourceSHA256:shaFile('data/kromka/world-geography.json'),globalEdges:canonicalEdges,waterTriangles:river});
  const combinedStructures=composeNaturalBankStructures(structuralBanks,preparedTerrainBanks);
  // The existing physical Outpost 17 footprint is the only retained reach.
  // The producer splits actual shoreline at these exact polygon boundaries.
  const retainedSource=[{id:'outpost17-native-footprint',points:[{x:202.5,y:215.625},{x:207.25,y:215.625},{x:207.25,y:217.625},{x:202.5,y:217.625}],
    sourceBindings:['src/server/sector-surface.js','unity-client/Assets/Scripts/World/RoaSectorSurface.cs'].map(file=>({file,sha256:shaFile(file)}))}];
  const naturalBanks=prepareNaturalBanks([],relief,{globalEdges:canonicalEdges,waterTriangles:river,...combinedStructures,retainedSource,
    sourceWaterSHA256:crypto.createHash('sha256').update(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/DamRoadRiverSource.asset'))).digest('hex')});
  assertNaturalBankDocument(naturalBanks,{field:relief});
  const warpedInfrastructure=map.infrastructure.map(route=>({...route,points:route.points.map(point=>{let x=point.x;for(let i=0;i<20;i++)x=point.x+(x-sourcePoint(x,point.y).x);return {x,y:point.y};})}));
  const profiles = graph.zones.map(zone => {
    const locationId = zone.city || zone.id;
    const file = zone.city ? `data/locations/${locationId}.json` : `data/zones/authored/${zone.id}.json`;
    const definition = json(file);
    const p = { zoneId: zone.id, locationId, title: zone.title, region: zone.region,
      width: definition.map.width, depth: definition.map.depth, mapMinX: zone.col*20, mapMinY: zone.row*20,
      mapSpan: 20, gain: definition.map.width / 2, datum: 0, legacyDam: zone.id === 'z_10_10',
      foundations: [], facilities:definition.facilities||[], hydroCuts:[...(engineering.hydroCuts || []),...stvorCuts(hydrology,zone.col*20,zone.row*20)], waterVertices: [], waterIndices: [], waterEdges: [], roads: [], bridges: [] };
    applyAuthoredTerrainDetail(p,definition);
    applyLegacyDamRegionalApronIntent([p],engineering);
    if (Math.abs(p.width-p.depth)>0.001) throw new Error('Nonuniform sector scaling: '+locationId);
    const origin = mapPoint(p,p.legacyDam?-82:0,p.legacyDam?-106:0); p.datum = round(sampleField(relief,sourcePoint(origin.x,origin.y).x,origin.y));
    // Occupied sites and cities keep one coherent foundation; blend through the
    // surrounding terrain instead of individually tilting imported structures.
    for (const s of [...definition.sites||[],...definition.facilities||[]]) {
      const pos = mapPoint(p,s.x,s.z);
      const height=round((sampleField(relief,sourcePoint(pos.x,pos.y).x,pos.y)-p.datum)*p.gain);
      const layoutPath=['site-layouts','facility-layouts'].map(folder=>path.join(root,'data/kromka',folder,s.id+'.json')).find(file=>fs.existsSync(file));
      const layout=layoutPath?JSON.parse(fs.readFileSync(layoutPath,'utf8')):{};
      if(layout.terrainSegments){if(![128,256].includes(layout.terrainSegments))throw new Error('Unsupported native terrain detail '+s.id);p.terrainSegments=Math.max(p.terrainSegments||128,layout.terrainSegments);}
      if(layout.foundationMode!=='natural')p.foundations.push({id:'site_'+s.id+'_000_base',x:s.x,z:s.z,halfX:s.halfX,halfZ:s.halfZ,blend:layout.foundationBlend??24,height,...(layout.foundationWaterBlend?{waterBlend:layout.foundationWaterBlend}:{})});
      if(layoutPath) {
        const angle=layout.site?(layout.site.rotationY||0)*Math.PI/180:(s.rotationY||0);
        for(const cut of layout.earthworks||[]) {
          const x=s.x+cut.x*Math.cos(angle)+cut.z*Math.sin(angle),z=s.z-cut.x*Math.sin(angle)+cut.z*Math.cos(angle);
          // Rectangular cuts retain their authored orientation; a polygon also
          // supports arbitrary site rotation without changing imported models.
          const points=cut.shape==='rectangle'?[[ -cut.halfX,-cut.halfZ ],[cut.halfX,-cut.halfZ],[cut.halfX,cut.halfZ],[-cut.halfX,cut.halfZ]].map(([dx,dz])=>({x:x+dx*Math.cos(angle)+dz*Math.sin(angle),z:z-dx*Math.sin(angle)+dz*Math.cos(angle)})):undefined;
          const anchor=cut.heightAnchor;
          const anchorX=anchor?s.x+anchor.x*Math.cos(angle)+anchor.z*Math.sin(angle):x;
          const anchorZ=anchor?s.z-anchor.x*Math.sin(angle)+anchor.z*Math.cos(angle):z;
          const referenceProfile=anchor?.ignoreAfterRoads?{...p,foundations:p.foundations.filter(f=>!f.afterRoads)}:p;
          const reference=cut.heightMode==='existing'?groundHeight(referenceProfile,relief,anchorX,anchorZ):height;
          p.foundations.push({id:'site_'+s.id+'_100_'+cut.id,x:round(x),z:round(z),halfX:cut.halfX,halfZ:cut.halfZ,blend:cut.blend,height:round(reference+cut.height),shape:points?'polygon':cut.shape,points,...(cut.afterRoads?{afterRoads:true}:{})});
        }
      }
    }
    if (zone.city) {
      const wall=definition.zone?.cityWall;
      const minX=wall?.minX??-67,maxX=wall?.maxX??69,minZ=wall?.minZ??-67,maxZ=wall?.maxZ??69;
      const appearancePath=path.join(root,'data/kromka/city-appearance-layouts',locationId+'.json');
      const appearance=fs.existsSync(appearancePath)?JSON.parse(fs.readFileSync(appearancePath,'utf8')):{};
      // A concrete quay keeps its soil transition inside the native wall.
      // Other cities retain their authored sloping foundation by default.
      const blend=appearance.retainingBlend??2;
      if(!Number.isFinite(blend)||blend<=0||blend>2)throw new Error('Invalid city retaining blend '+locationId);
      if(appearance.retainingFinish!==undefined&&typeof appearance.retainingFinish!=='boolean')throw new Error('Invalid city retaining finish '+locationId);
      if(appearance.retainingFinish===true)p.retainingFinish=true;
      const dryCutBlend=appearance.dryCutBlend;
      if(dryCutBlend!==undefined&&(!Number.isFinite(dryCutBlend)||dryCutBlend<blend||dryCutBlend>64))throw new Error('Invalid city dry cut blend '+locationId);
      p.foundations.push({id:'city_platform',afterHydro:true,fillWater:true,x:(minX+maxX)/2,z:(minZ+maxZ)/2,halfX:(maxX-minX)/2+3,halfZ:(maxZ-minZ)/2+3,blend,height:0,shape:'polygon',points:[{x:minX-3,z:minZ+3},{x:minX+3,z:minZ-3},{x:maxX-3,z:minZ-3},{x:maxX+3,z:minZ+3},{x:maxX+3,z:maxZ-3},{x:maxX-3,z:maxZ+3},{x:minX+3,z:maxZ+3},{x:minX-3,z:maxZ-3}]});
      if(dryCutBlend!==undefined)p.foundations[p.foundations.length-1].dryCutBlend=dryCutBlend;
    }
    Object.assign(p,waterMesh(river,p));
    // Use the same original shoreline on both sides of every cut. A mesh
    // clipped to one cell cannot supply the closest bank of its neighbour.
    const margin=16;
    p.waterEdges=[...globalEdges.values()].filter(e=>Math.max(e.a.x,e.b.x)>=p.mapMinX-margin&&Math.min(e.a.x,e.b.x)<=p.mapMinX+20+margin&&Math.max(e.a.y,e.b.y)>=p.mapMinY-margin&&Math.min(e.a.y,e.b.y)<=p.mapMinY+20+margin)
      .map(e=>({a:{x:round((e.a.x-p.mapMinX-10)/20*p.width),z:round((p.mapMinY+10-e.a.y)/20*p.depth),h:round((e.a.h-p.datum)*p.gain)},b:{x:round((e.b.x-p.mapMinX-10)/20*p.width),z:round((p.mapMinY+10-e.b.y)/20*p.depth),h:round((e.b.h-p.datum)*p.gain)}}));
    attachNaturalBanks([p],naturalBanks);
    addSiteWater(p,definition,root);
    if(zone.city && p.waterVertices.length) {
      p.foundations[0].height=Math.max(0,...p.waterVertices.map(v=>v.h+0.4));
    }
    stvorCityFoundation(hydrology,p);
    if(p.legacyDam) {
      p.foundations=[{x:-82,z:-106,halfX:70,halfZ:30,blend:24,height:0}];
      applyLegacyDamGroundIntent([p],engineering);
      const d=json('data/kromka/dam-road-river-profile.json');
      p.waterVertices=[];p.waterIndices=[];p.waterEdges=[];
      for(let i=0;i<=d.segments;i++) {
        const z=(i/d.segments-0.5)*d.depth,h=(waterLevel(210-z/16)-p.datum)*p.gain;
        p.waterVertices.push({x:d.centers[i]-d.halfWidths[i],z,h:round(h)},{x:d.centers[i]+d.halfWidths[i],z,h:round(h)});
        if(i>0) {const n=i*2;p.waterIndices.push(n-2,n,n-1,n-1,n,n+1);p.waterEdges.push({a:p.waterVertices[n-2],b:p.waterVertices[n]},{a:p.waterVertices[n-1],b:p.waterVertices[n+1]});}
      }
      p.bridges=[{id:'outpost17_authored_rail_bridge',style:'legacyDam',halfWidth:3.6,height:.1334173,a:{x:-122.755,z:-106},b:{x:-86.755,z:-106}}];
    }
    for (const sourceRoute of [...warpedInfrastructure,...stvorRoutes(hydrology)]) {
      const route=serviceTraceAdapter(sourceRoute,worldRoadLayouts);
      if(!route)continue;
      for(let i=1;i<route.points.length;i++) {
        const clipped=clipLine(route.points[i-1],route.points[i],p);
        if(clipped && Math.hypot(clipped[1].x-clipped[0].x,clipped[1].z-clipped[0].z)>0.1)
          {const sourceRoad={id:route.id+'_'+i,type:route.type,halfWidth:route.halfWidthMap!==undefined?route.halfWidthMap/20*p.width:route.type==='railway'?3.6:route.type==='pipeline'?1.8:4,a:clipped[0],b:clipped[1],...(route.engineeredStation?{engineeredStation:true}:{}),...(route.purpose?{purpose:route.purpose}:{})};if(sourceRoute.type==='service_tunnel'&&route.type==='track')reviewedServiceTracks.register(p,sourceRoute,route,i,sourceRoad);p.roads.push(sourceRoad);}
      }
    }
    if(p.legacyDam) {
      const rail=json('data/kromka/dam-road-rail.json');
      p.roads=[{id:'ore_freight_rail_authored',type:'railway',halfWidth:2.1,a:rail.points[0],b:rail.points.at(-1),points:rail.points}];
    }
    // Retain every existing gate and connect it to the playable interior. These
    // access tracks also provide intended bridges where the river divides a zone.
    for (const [side,edge] of Object.entries(zone.edges).filter(([,e])=>e.open)) {
      const along=(edge.along-0.5)*p.width;
      const end=side==='north'?{x:along,z:p.depth/2}:side==='south'?{x:along,z:-p.depth/2}:side==='east'?{x:p.width/2,z:along}:{x:-p.width/2,z:along};
      p.roads.push({id:'gate_'+side,type:'track',halfWidth:2.5,a:{x:0,z:0},b:end});
    }
    if (!p.legacyDam) for (const road of p.roads.filter(r=>r.type!=='pipeline' && r.type!=='track'&&!r.id.startsWith('stvor_dam_crest_'))) {
      const length=Math.hypot(road.b.x-road.a.x,road.b.z-road.a.z), steps=Math.ceil(length/0.5);
      let first=-1;
      for(let i=0;i<=steps+1;i++) {
        const t=Math.min(1,i/steps), x=road.a.x+(road.b.x-road.a.x)*t,z=road.a.z+(road.b.z-road.a.z)*t;
        const wet=i<=steps && isWaterAt(p,x,z,0.8,relief);
        if(wet && first<0) first=i;
        if(!wet && first>=0) {
          const point=j=>({x:round(road.a.x+(road.b.x-road.a.x)*j/steps),z:round(road.a.z+(road.b.z-road.a.z)*j/steps)});
          const a=point(Math.max(0,first-24)),b=point(Math.min(steps,i+24));
          if(isWaterAt(p,a.x,a.z,1,relief)||isWaterAt(p,b.x,b.z,1,relief))continue;
          const h=Math.max(groundHeight(p,relief,a.x,a.z),groundHeight(p,relief,b.x,b.z),waterAt(p,x,z).height)+0.3;
          const length=Math.hypot(b.x-a.x,b.z-a.z),ramp=Math.min(12,length*.3),along=ramp/length;
          const points=[{...a,h:round(groundHeight(p,relief,a.x,a.z))},{x:round(a.x+(b.x-a.x)*along),z:round(a.z+(b.z-a.z)*along),h:round(h)},{x:round(b.x-(b.x-a.x)*along),z:round(b.z-(b.z-a.z)*along),h:round(h)},{...b,h:round(groundHeight(p,relief,b.x,b.z))}];
          p.bridges.push({id:road.id+'_bridge_'+first,a:points[0],b:points[3],points,halfWidth:road.halfWidth,height:round(h)});
          first=-1;
        }
      }
    }
    return p;
  });
  // Foundations are world features. Their blending must continue across adjacent
  // cuts with the neighbouring sector's own horizontal and vertical scale.
  applyInfrastructureLayouts(profiles,relief,engineering.infrastructureLayouts);
  addFoundations(profiles,relief,engineering);stvorFoundations(hydrology,profiles);
  const geography=json('data/kromka/world-geography.json');
  applyWorldLandforms(geography,profiles,relief);
  const definitionOf=p=>({...sectorSourceDefinition(json(p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json')),surfaceArrivalOverride:engineering.arrivalOverrides?.find(row=>row.zone===p.zoneId),roadJunctionOverride:worldRoadLayouts.junctionOverrides?.find(row=>row.zone===p.zoneId)});
  let urbanTable=null;
  if(geography.urbanIntegration?.retireCitywidePlatforms){
    if(geography.urbanIntegration.schema!=='roa.urbanTerrainIntegration.v1')throw new Error('Invalid authored urban terrain integration policy');
    const table=json('data/kromka/city-urban-supports.json');
    for(const b of table.bindings||[]){
      if(!b.file||path.isAbsolute(b.file)||b.file.includes('..'))throw new Error('Invalid urban support source dependency');
      if(crypto.createHash('sha256').update(read(b.file)).digest('hex')!==b.sha256)throw new Error('Urban support source changed: '+b.file);
    }
    if(table.bindings?.length!==7)throw new Error('Urban supports require six current source cities and measured native catalogue');
    // Diagnostics persist genuine inputs/results before expensive routing. They
    // grant no resume authority and never reconstruct private phase witnesses.
    const checkpoint=options.municipalSourceCheckpoint;
    if(checkpoint!==undefined){
      if(!municipalDocument||typeof checkpoint!=='string'||!path.isAbsolute(checkpoint))throw new Error('Municipal checkpoint requires an active source and absolute external directory');
      verifySources();municipalSource.writeSourceDiagnostic(path.join(checkpoint,'before-urban'),{
        'actual-source.json':{profiles,relief},'actual-engineering.json':engineering,'actual-urban-table.json':table,'actual-municipal-document.json':municipalDocument,
        'actual-canonical-inventory.json':{owners:municipalDocument.owners.map(zoneId=>{const p=profiles.find(p=>p.zoneId===zoneId);return{zoneId,locationId:p.locationId,definition:definitionOf(p)};})}
      },{schema:'roa.actualMunicipalReplayDiagnosticCheckpoint.v1',phase:'beforeUrbanConstructor',sourceSnapshot:initialSources,BCommitted:false,resumeAuthority:false});verifySources();
    }
    let assemblyPlanes=engineering.urbanAssemblyPlanes||[];
    if(municipalDocument){
      const diagnostic=options.municipalProvisionalOutput;
      const exportProvisionalNativeSoil=diagnostic?packet=>{
        verifySources();municipalSource.writeSourceDiagnostic(diagnostic,{'actual-pre-native-soil-parent.json':{profiles:packet.before,relief:packet.field},'actual-provisional-u-b-source.json':{profiles:packet.proposed,relief:packet.field},'actual-source-object-inventory.json':{schema:'roa.actualMunicipalCanonicalSourceInventory.v1',owners:municipalDocument.owners.map(zoneId=>{const p=profiles.find(p=>p.zoneId===zoneId);return{zoneId,locationId:p.locationId,definition:definitionOf(p)};})},'actual-u-b-construction-context.json':{...Object.fromEntries(Object.entries(packet).filter(([key])=>!['before','proposed','originalProfiles','field'].includes(key))),sourceSnapshot:initialSources}},{schema:'roa.actualProvisionalMunicipalNativeSoilCapture.v1',status:'HOLD_NATIVE_BODY_PROOF_REQUIRED',sourceSnapshot:initialSources,mandatoryActualBBodyGateReached:true,BCommitted:false});verifySources();
      }:undefined;
      const context={urbanSupports:table,nativeCatalog:json('data/kromka/sector-visual-bounds.json'),definitionOf,assertSourceInputs:bindings=>{for(const b of bindings){if(path.isAbsolute(b.file)||b.file.includes('..'))throw new Error('Invalid canonical municipal source dependency');if(crypto.createHash('sha256').update(read(b.file)).digest('hex')!==b.SHA256)throw new Error('Municipal source dependency changed '+b.file);}},protectOtherSourceBodies:options.municipalProtectOtherSourceBodies,exportProvisionalNativeSoil};
      const prepared=municipalSource.prepareBeforeUrban(profiles,relief,municipalDocument,context),keys=new Set(prepared.map(p=>p.zone+'/'+p.supportGroupId));assemblyPlanes=[...assemblyPlanes.filter(p=>!keys.has(p.zone+'/'+p.supportGroupId)),...prepared];
    }
    const urbanReport=urbanSupports.commitUrbanSupports(profiles,relief,table,{assemblyPlanes});
    if(municipalDocument)municipalSource.recordUrban(profiles,municipalDocument,urbanReport);
    if(checkpoint!==undefined){verifySources();const state=municipalSource.active(profiles);municipalSource.writeSourceDiagnostic(path.join(checkpoint,'after-urban'),{
      'actual-source.json':{profiles,relief},'actual-urban-constructor-report.json':urbanReport,'actual-assembly-planes.json':assemblyPlanes,'actual-phase-receipts.json':{phase:state.phase,receipts:state.receipts}
    },{schema:'roa.actualMunicipalReplayDiagnosticCheckpoint.v1',phase:'afterActualUrbanConstructor',sourceSnapshot:initialSources,BCommitted:false,resumeAuthority:false});verifySources();}
    if(municipalDocument&&options.municipalUrbanOutput){verifySources();municipalSource.writeSourceDiagnostic(options.municipalUrbanOutput,{'actual-u-source.json':{profiles,relief},'actual-u-constructor-report.json':urbanReport},{schema:'roa.actualMunicipalUrbanSourceCapture.v1',status:'HOLD_LATER_ROAD_AND_B_CONSTRUCTION_PENDING',sourceSnapshot:initialSources,BCommitted:false});verifySources();const stopped=new Error('Actual U diagnostic captured before road and B construction');stopped.code='MUNICIPAL_URBAN_SOURCE_CAPTURED';throw stopped;}
    urbanTable=table;
    if(process.env.ROA_URBAN_SUPPORT_REPORT)fs.writeFileSync(process.env.ROA_URBAN_SUPPORT_REPORT,JSON.stringify(urbanReport,null,2)+'\n');
  }
  if(engineering.foundations.some(f=>f.heightPolicy!==undefined)){
    let nativePadReport;
    try{nativePadReport=addNativePadFoundations(profiles,relief,engineering,{definitionOf,nativeCatalog:json('data/kromka/sector-visual-bounds.json'),urbanSupports:urbanTable});}
    catch(error){if(process.env.ROA_NATIVE_PAD_REPORT&&error.nativePadReport)fs.writeFileSync(process.env.ROA_NATIVE_PAD_REPORT,JSON.stringify(error.nativePadReport,null,2)+'\n');throw error;}
    if(process.env.ROA_NATIVE_PAD_REPORT)fs.writeFileSync(process.env.ROA_NATIVE_PAD_REPORT,JSON.stringify(nativePadReport,null,2)+'\n');
  }
  shareFoundations(profiles);
  const portalOverrides=worldPortalOverrides(worldRoadLayouts,profiles,{graph,globalMap:map,field:relief,definitionOf});
  planAccess(profiles,graph,relief,definitionOf,false,{portalOverrides,preserveSourceTrack:reviewedServiceTracks.preserves,portalClearanceBindings:engineering.roadDryBindings});
  addCrossings(profiles,relief,engineering);
  require('./remove-stvor-city-bridges').applyRetainedEarthworks(profiles,relief,engineering,'crossings');
  planAccess(profiles,graph,relief,definitionOf,false,{portalOverrides,preserveSourceTrack:reviewedServiceTracks.preserves,portalClearanceBindings:engineering.roadDryBindings});
  addLocalCrossings(profiles,relief,engineering);
  addJunctions(profiles,relief,engineering);
  const gateBindings=planAccess(profiles,graph,relief,definitionOf,true,{portalOverrides,preserveSourceTrack:reviewedServiceTracks.preserves,portalClearanceBindings:engineering.roadDryBindings,untrustedGateRouteHints});
  addGateJunctions(profiles,relief,engineering);
  retireWorldPortalJunctions(profiles,portalOverrides);
  bindRoadEndpoints(profiles,engineering.endpointBindings);
  planSiteAccess(profiles,relief,definitionOf,worldRoadLayouts.siteVehicleArrivals);
  for(const p of profiles)p.processPipes=processPipes(p,relief,definitionOf(p),root,profiles);
  if(untrustedGateRouteHints){verifySources();untrustedGateRouteHints.assertAfterRouting({profiles,relief,naturalBanks,gateBindings});}
  if(options.municipalSourceCheckpoint!==undefined){verifySources();const state=municipalSource.active(profiles);if(!state||state.phase!=='urbanCommitted')throw new Error('Pregrade checkpoint requires actual urban constructor state');municipalSource.writeSourceDiagnostic(path.join(options.municipalSourceCheckpoint,'after-routing'),{
    'actual-pregrade-source.json':{schema:'roa.sectorSurfaceStage.v1',sourceSnapshot:initialSources,gateBindings,relief,profiles,naturalBanks},'actual-engineering.json':engineering,'actual-phase-receipts.json':{phase:state.phase,receipts:state.receipts}
  },{schema:'roa.actualMunicipalReplayDiagnosticCheckpoint.v1',phase:'afterActualRoutingBeforeGrading',sourceSnapshot:initialSources,BCommitted:false,resumeAuthority:false});verifySources();}
  if(process.env.ROA_SURFACE_STAGE)fs.writeFileSync(process.env.ROA_SURFACE_STAGE,JSON.stringify({schema:'roa.sectorSurfaceStage.v1',sourceSnapshot:initialSources,gateBindings,relief,profiles,naturalBanks})+'\n');
  if(process.argv.includes('--stage-only')){verifySources();return {sourceSnapshot:initialSources,gateBindings,relief,profiles,naturalBanks};}
  return finishStage({sourceSnapshot:initialSources,gateBindings,relief,profiles,naturalBanks},engineering,{verifySources,...dryApproachSource,...(options.municipalSourceCheckpoint!==undefined?{municipalSourceCheckpoint:options.municipalSourceCheckpoint}:{})});
}
function finishStage(stage,engineering,options={}) {
  const {verifySources=()=>{},resumeCore=false}=options,construction=assertSourcePhaseRequest(stage,options);
  const {gateBindings,relief,profiles,naturalBanks}=stage;
  if(profiles?.length!==197||!relief||!Array.isArray(gateBindings))throw new Error('Incomplete source engineering stage');
  assertNaturalBankDocument(naturalBanks,{field:relief});
  const definitionOf=p=>({...sectorSourceDefinition(json(p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json')),surfaceArrivalOverride:engineering.arrivalOverrides?.find(row=>row.zone===p.zoneId)});
  const municipal=municipalSource.active(profiles);
  if(!municipal&&(engineering.roadPhysicalBindings||[]).some(b=>b.controlProfile?.schema==='roa.indexedEarthworkTargetControlProfile.v1'))
    throw new Error('Indexed earthwork target requires active municipal source and actual indexed driving validation');
  if(engineering.municipalCatchmentSource?.enabled===true&&!municipal)throw new Error('Active municipal source requires genuine current build/U phase, not an unbound stage resume');
  const worldLayouts=municipalSource.scopedLegacyLayout(json('data/kromka/world-road-layouts.json'),municipal?.doc);
  if(resumeCore&&worldLayouts.enabled&&worldLayouts.replacements.some(r=>r.inputStage==='pregrade-design'))
    throw Error('Pregrade world designs require exact source-stage replay, not an unbound core-stage resume');
  const earlyBindings=resumeCore?[]:worldPhysicalBindings(worldLayouts,profiles,{graph:json('data/kromka/zone-graph.json'),globalMap:json('data/global-map.json'),field:relief,engineering,inputStage:'pregrade-design'});
  let pregradedCorridors=[];
  if(earlyBindings.length){
    assertRoadDesignStage({...stage,schema:'roa.sectorSurfaceStage.v1'});
    engineering=prepareWorldRoadEngineering(engineering,earlyBindings);
    applyRoadPhysicalBindings(profiles,relief,earlyBindings.map(b=>({...b,phase:0})));
    const ids=new Set(earlyBindings.map(b=>b.zone+'_'+b.road));
    pregradedCorridors=profiles.flatMap(p=>p.corridors.filter(c=>ids.has(c.id)&&c.id.startsWith(p.zoneId+'_')));
  }
  engineering=stvorPrepareAccess(json('data/kromka/stvor-hydrology.json'),profiles,engineering);
  if(!resumeCore)gradeAccess(profiles,relief,engineering,{coreOnly:true,pregradedBindings:earlyBindings,pregradedCorridors,onCoreGraded:()=>{
    if(process.env.ROA_SURFACE_CORE_STAGE)fs.writeFileSync(process.env.ROA_SURFACE_CORE_STAGE,JSON.stringify({schema:'roa.sectorSurfaceCoreStage.v1',gateBindings,relief,profiles,naturalBanks})+'\n');
    console.log('Surface access core grading complete.');
  }});
  engineering=stvorFinishAccess(json('data/kromka/stvor-hydrology.json'),profiles,relief,engineering).engineering;
  const cityBindings=cityPhysicalBindings(municipalSource.scopedLegacyLayout(json('data/kromka/city-road-layouts.json'),municipal?.doc),profiles);
  const worldBindings=worldPhysicalBindings(municipalSource.scopedLegacyLayout(json('data/kromka/world-road-layouts.json'),municipal?.doc),profiles,{graph:json('data/kromka/zone-graph.json'),globalMap:json('data/global-map.json'),field:relief});
  const roadPhase=Math.max(0,...(engineering.roadPhysicalBindings||[]).map(b=>b.phase));
  if(cityBindings.length||worldBindings.length)engineering={...engineering,roadPhysicalBindings:[...(engineering.roadPhysicalBindings||[]),
    ...cityBindings.map(b=>({...b,phase:roadPhase+1})),...worldBindings.map(b=>({...b,phase:roadPhase+(cityBindings.length?2:1)}))]};
  if(municipal){const phase=Math.max(0,...(engineering.roadPhysicalBindings||[]).map(b=>b.phase))+1;const bindings=municipalSource.prepareRoadSource(profiles,relief,municipal.doc,{...municipal.context,phase});const ids=new Set(bindings.map(b=>b.zone+'/'+b.road));engineering={...engineering,roadPhysicalBindings:[...(engineering.roadPhysicalBindings||[]).filter(b=>!ids.has(b.zone+'/'+b.road)),...bindings]};}
  stvorResumeGradeAccess(profiles,relief,engineering,{beforePhysicalPhase:phase=>{
    if(phase!==8||!process.env.ROA_ROAD_PHASE_WITNESS_OUT)return;
    const output=path.resolve(process.env.ROA_ROAD_PHASE_WITNESS_OUT);
    if(output.startsWith(path.join(root,'data')+path.sep)||output.startsWith(path.join(root,'unity-client')+path.sep))
      throw new Error('Road phase witness must not overwrite authored or native data');
    verifySources();
    if(!stage.sourceSnapshot||stage.sourceSnapshot!==sourceSnapshot())throw new Error('Road phase witness has no current source epoch');
    const data=JSON.stringify({schema:'roa.roadPhaseInput.v1',stage:'beforeRoadPhysicalBindings',phase,sourceSnapshot:stage.sourceSnapshot,relief,profiles,engineering,naturalBanks});
    fs.mkdirSync(path.dirname(output),{recursive:true});fs.writeFileSync(output,data+'\n');
    fs.writeFileSync(output+'.receipt.json',JSON.stringify({schema:'roa.roadPhaseWitness.v1',stage:'beforeRoadPhysicalBindings',phase,
      input:output,fileSHA256:crypto.createHash('sha256').update(data+'\n').digest('hex')},null,2)+'\n');
  }});
  reconcileJunctions(profiles,{fixedOwnerControls:fixedOwnerControls(profiles,engineering.roadPhysicalBindings)});
  assertInstalledProfiles(profiles,engineering.roadPhysicalBindings);
  if(municipal)municipalSource.recordRoadSource(profiles,municipal.doc);
  if(options.municipalSourceCheckpoint!==undefined){
    verifySources();const state=municipalSource.active(profiles);
    if(!state||state.phase!=='roadsCommitted')throw new Error('Post-road checkpoint requires actual road constructor state');
    municipalSource.writeSourceDiagnostic(path.join(options.municipalSourceCheckpoint,'after-road-physical'),{
      'actual-post-road-source.json':{schema:'roa.sectorSurfaceStage.v1',sourceSnapshot:stage.sourceSnapshot,gateBindings,relief,profiles,naturalBanks},
      'actual-engineering.json':engineering,'actual-phase-receipts.json':{phase:state.phase,receipts:state.receipts}
    },{schema:'roa.actualMunicipalReplayDiagnosticCheckpoint.v1',phase:'afterActualRoadPhysicalBeforePostGrade',sourceSnapshot:stage.sourceSnapshot,BCommitted:false,resumeAuthority:false});
    verifySources();
  }
  return finishPostGradeStage({sourceSnapshot:stage.sourceSnapshot,gateBindings,relief,profiles,naturalBanks},engineering,{verifySources,...dryApproachSourceOptions(options),phase:construction.phase,...(construction.geometryOnly?{[sourcePhaseHandoff]:construction}:{} )});
}
function finishPostGradeStage(stage,engineering,options={}) {
  const {verifySources=()=>{}}=options,construction=assertSourcePhaseRequest(stage,options);
  const {gateBindings,relief,profiles,naturalBanks}=stage;
  if(profiles?.length!==197||!relief||!Array.isArray(gateBindings))throw new Error('Incomplete post-grade engineering stage');
  assertNaturalBankDocument(naturalBanks,{field:relief});
  const definitionOf=p=>({...sectorSourceDefinition(json(p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json')),surfaceArrivalOverride:engineering.arrivalOverrides?.find(row=>row.zone===p.zoneId)});
  addBridgeGroundCuts(profiles,engineering);
  require('./remove-stvor-city-bridges').applyRetainedEarthworks(profiles,relief,engineering,'bridge-clearance');
  shareFoundations(profiles);
  engineering=stvorRebaseServiceWalkways(json('data/kromka/stvor-hydrology.json'),profiles,relief,engineering).engineering;
  const serviceWalkwaySavedPlan=json('data/kromka/terrain-preserved-road-layouts.json');
  addServiceWalkways(profiles,relief,engineering,{savedTransportPlan:serviceWalkwaySavedPlan});
  // gradeAccess routes engineered stations together with their supporting
  // corridor. Keep that final route so road and earthwork rebuild identically.
  if(applyResourceFootings(profiles,relief,engineering,definitionOf).length)shareFoundations(profiles);
  if(applyCisternFootings(profiles,relief,engineering,definitionOf).length)shareFoundations(profiles);
  const catalog={schema:'roa.sectorSurfaces.v1',gateBindings,relief,profiles,naturalBanks};
  const assembledRail=buildRailInfrastructure(catalog);
  applySolvedConnectedRailSource(catalog,assembledRail,json('data/kromka/solved-connected-rail.json'),{surface:require('../src/server/sector-surface'),shareFoundations,globalMap:json('data/global-map.json'),phase:construction.phase});
  applyRailDecks(catalog);planRailSupports(catalog);
  applyRoadBankTreatments(profiles,relief,engineering);
  shareBridgeRoadProtection(profiles,engineering);
  stvorFinalSoilContacts(profiles,relief);
  stvorJunctionWaterTreatment(json('data/kromka/stvor-hydrology.json'),profiles);
  // Typed collector is derived from the current fully graded source before P/B.
  const collectorSource=require('./lib/sector-connected-collector-source'),collectorIntent=json('data/kromka/connected-collector-source.json');
  collectorSource.applyAuthoredCollectorSource(catalog,collectorIntent,{surface:require('../src/server/sector-surface')});
  collectorSource.applyCollectorApproachBindings(catalog,collectorIntent);
  // Explicit optional source poses exist before actual P/body/native construction.
  require('./lib/sector-hydraulic-curation').applyBeforeNative(catalog,json('data/kromka/hydraulic-ecological-actions.json'),{definitionOf});
  const dryApproachIntent=json('data/kromka/world-dry-approaches.json');
  const dryApproachInputs=dryApproachIntent.enabled===true?loadRoadPlanningInputs(process.env.ROA_ROAD_PLANNING_INPUTS_JSON,{repoRoot:root,profiles,definitionOf,document:dryApproachIntent}):{};
  applyWorldDryApproaches(catalog,dryApproachIntent,{
    phase:'afterRailAndFinalSoil',crossings:engineering.crossings,definitionOf,
    nativeBounds:json('data/kromka/sector-visual-bounds.json'),vehicles:json('data/kromka/vehicles.json').vehicles,
    ...dryApproachInputs,
    ...(dryApproachIntent.enabled===true?{urbanSupports:json('data/kromka/city-urban-supports.json')}:{}),
    ...(Object.hasOwn(options,'dryApproachSourceContactProvider')?{sourceContactProvider:options.dryApproachSourceContactProvider}:{})
  });
  const municipal=municipalSource.active(profiles);
  if(!municipal&&(engineering.roadPhysicalBindings||[]).some(b=>b.controlProfile?.schema==='roa.indexedEarthworkTargetControlProfile.v1'))
    throw new Error('Indexed earthwork target requires active municipal source and actual indexed driving validation');
  if(municipal){municipalSource.constructNativeSoils(profiles,relief,municipal.doc,municipal.context);municipalSource.finalizeSourceGuards(profiles,relief,municipal.doc);const actual=municipalSource.assertCompleteBeforeSurvey(profiles,relief,municipal.doc);if(process.env.ROA_MUNICIPAL_SOURCE_REPORT)fs.writeFileSync(process.env.ROA_MUNICIPAL_SOURCE_REPORT,JSON.stringify(actual)+'\n',{flag:'wx'});}
  // Canonical authored cut/fill follows the genuine complete ungraded source.
  require('./lib/sector-saved-transport-roads').applySavedTransportRoads(catalog,serviceWalkwaySavedPlan,{definitionOf,nativeBounds:json('data/kromka/sector-visual-bounds.json'),vehicles:json('data/kromka/vehicles.json').vehicles});
  // The declared pedestrian decks use the completed pre-survey ground.
  assertServiceWalkwayLandings(profiles,relief,engineering,{savedTransportPlan:serviceWalkwaySavedPlan});
  // Keep the reviewed installed network at the last pre-survey source stage.
  // Changed parent controls fail the plan's hashes instead of resurrecting old
  // clipping fragments or silently discarding the connecting service tracks.
  require('./lib/world-road-network-plan').apply(profiles,json('data/kromka/world-road-network-plan.json'));
  applyPublishedSurveyReference(catalog,engineering.soilSurvey);
  finalizeWorldGeometryGuards(profiles,relief,engineering);
  require('./lib/sector-saved-transport-roads').assertSavedFinalGeometrySources(profiles,relief,engineering,serviceWalkwaySavedPlan);
  applyFinalWalkGeometryRepairs(catalog,engineering,{definitionOf});
  assertInstalledCityLayouts(profiles,municipalSource.scopedLegacyLayout(json('data/kromka/city-road-layouts.json'),municipal?.doc));
  assertInstalledWorldLayouts(profiles,municipalSource.scopedLegacyLayout(json('data/kromka/world-road-layouts.json'),municipal?.doc),relief);
  require('./lib/sector-authored-road-bypass').assertEarthworkDrivingAuthority(profiles,municipal);
  if(municipal)municipalSource.assertIndexedDrivingSurface(profiles,relief,municipal.doc);
  municipalSource.applyMunicipalBoundaryWallFootings(catalog,engineering.municipalBoundaryWallFootings,{definitionOf});
  require('./lib/river133-crossing-plan').apply(catalog,json('data/kromka/river133-crossing.json'));
  require('./lib/grounded-western-rail').apply(catalog,json('data/kromka/grounded-western-rail.json'));
  // The final rail operator treats shared route junctions as one alignment.
  // Preserve the source stages above: their predecessor guards remain valid.
  const tunnelCurves=require('./lib/rail-tunnel-curves').apply(catalog,json('data/kromka/rail-tunnel-curves.json'));
  if(!tunnelCurves.report.gradePass)throw new Error('Tunnel curve vertical profile exceeds the freight grade');
  for(let i=0;i<profiles.length;i++){
    if(profiles[i].zoneId!==tunnelCurves.catalog.profiles[i].zoneId)throw new Error('Tunnel curve profile order changed');
    Object.assign(profiles[i],tunnelCurves.catalog.profiles[i]);
  }
  catalog.globalInfrastructureOverrides=tunnelCurves.catalog.globalInfrastructureOverrides;
  catalog.railTunnelCurves=tunnelCurves.catalog.railTunnelCurves;
  const easternRailIntent=path.join(root,'data/kromka/straight-eastern-rail.json');
  if(fs.existsSync(easternRailIntent))require('./lib/straight-eastern-rail').apply(catalog,json('data/kromka/straight-eastern-rail.json'));
  require('./lib/grounded-western-rail').rebindSoil(catalog,{rows:[]});
  verifySources();
  if(construction.geometryOnly){
    if(sourceSnapshot()!==construction.sourceSnapshot)throw new Error('Geometry phase source epoch changed before output');
    catalog.sourceConstructionPhase={schema:'roa.connectedRailGeometryPhaseResult.v1',phase:construction.phase,sourceSnapshot:construction.sourceSnapshot,inputSHA256:construction.inputSHA256,publishedFinalizerRun:false};
    catalog.sourceHash=crypto.createHash('sha256').update(JSON.stringify(catalog)).digest('hex');
    const bytes=JSON.stringify(catalog)+'\n';fs.mkdirSync(path.dirname(construction.output),{recursive:true});fs.writeFileSync(construction.output,bytes,{flag:'wx'});
    fs.writeFileSync(construction.output+'.receipt.json',JSON.stringify({schema:'roa.connectedRailGeometryPhaseCapture.v1',...catalog.sourceConstructionPhase,output:construction.output,outputSHA256:crypto.createHash('sha256').update(bytes).digest('hex'),profiles:profiles.length,nativeAccepted:false},null,2)+'\n',{flag:'wx'});
    return catalog;
  }
  if(process.argv.includes('--geometry-only')) {
    catalog.sourceHash=crypto.createHash('sha256').update(JSON.stringify(catalog)).digest('hex');
    return catalog;
  }
  const finalized=finalizeSectorCatalog(catalog,{collectPaths:!!process.env.ROA_INTERACTION_PATHS_OUT,
    checkpointDir:process.env.ROA_SURFACE_CHECKPOINTS,
    onProgress:process.env.ROA_SURFACE_CHECKPOINTS?row=>console.log(JSON.stringify(row)):undefined});
  // Preserve the bounded, physically reviewed rail-side props and resource
  // approach after ordinary placement/interaction finalization.
  require('./lib/grounded-rail-props').apply(catalog,json('data/kromka/grounded-western-rail.json'));
  if(fs.existsSync(path.join(root,'data/kromka/straight-eastern-rail.json')))require('./lib/straight-eastern-rail').preservePlacementOverrides(catalog,json('data/kromka/straight-eastern-rail.json'));
  require('./lib/cascade-trunk-plan').apply(catalog,json('data/kromka/cascade-trunk-burial.json'));
  if(fs.existsSync(path.join(root,'data/kromka/reservoir-road-junction.json')))require('./relocate-reservoir-road-junction').assertInstalled(catalog,json('data/kromka/reservoir-road-junction.json'));
  delete catalog.sourceHash;catalog.sourceHash=crypto.createHash('sha256').update(JSON.stringify(catalog)).digest('hex');
  verifySources();
  if(process.env.ROA_INTERACTION_PATHS_OUT) {
    const output=path.resolve(process.env.ROA_INTERACTION_PATHS_OUT);
    fs.mkdirSync(path.dirname(output),{recursive:true});
    fs.writeFileSync(output,JSON.stringify({schema:'roa.interactionPathDiagnostics.v1',sourceHash:catalog.sourceHash,rows:finalized.paths})+'\n');
  }
  return catalog;
}
if (require.main===module) {
  const geometryOnly=process.argv.includes('--geometry-only');
  if(geometryOnly && (!process.env.ROA_SURFACE_GEOMETRY_OUT
      || process.argv.includes('--stage-only') || process.argv.includes('--check')))
    throw new Error('--geometry-only requires ROA_SURFACE_GEOMETRY_OUT and cannot be combined with --stage-only or --check');
  const publicationFiles=['data/kromka/sector-surfaces.json','unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json'];
  if(geometryOnly && [...publicationFiles,...naturalBankFiles].some(file=>path.resolve(root,file).toLowerCase()
      ===path.resolve(process.env.ROA_SURFACE_GEOMETRY_OUT).toLowerCase()))
    throw new Error('Diagnostic geometry must not overwrite a published sector catalog');
  const onlyArg=process.argv.find(arg=>arg.startsWith('--only=')),selectedZones=onlyArg?onlyArg.slice(7).split(','):null;
  const data=JSON.stringify(build(selectedZones?{selectedZones}:{}))+'\n';
  if(selectedZones&&process.env.ROA_SURFACE_PREFINALIZE_OUT){console.log('Selected source prefinalization staged.');process.exit(0);}
  if(process.argv.includes('--stage-only')) {
    if(!process.env.ROA_SURFACE_STAGE)throw new Error('--stage-only requires ROA_SURFACE_STAGE');
    console.log('Surface engineering stage saved for geometric diagnostics.');
    process.exit(0);
  }
  if(geometryOnly) {
    const output=path.resolve(process.env.ROA_SURFACE_GEOMETRY_OUT);
    fs.mkdirSync(path.dirname(output),{recursive:true});fs.writeFileSync(output,data);
    console.log('Full source geometry saved for validation; '+JSON.parse(data).profiles.length+' sectors.');
    process.exit(0);
  }
  const banks=naturalBankPublication(JSON.parse(data));
  for (const f of publicationFiles) {
    const target=path.join(root,f);
    if(process.argv.includes('--check')) {if(!fs.existsSync(target)||fs.readFileSync(target,'utf8')!==data) throw new Error('Stale sector surfaces: '+f);}
    else fs.writeFileSync(target,data);
  }
  for(const file of banks.files){const target=path.join(root,file);if(process.argv.includes('--check')){if(!fs.existsSync(target)||fs.readFileSync(target,'utf8')!==banks.bytes)throw new Error('Stale canonical natural bank resource: '+file);}else{fs.mkdirSync(path.dirname(target),{recursive:true});fs.writeFileSync(target,banks.bytes);}}
  console.log('Sector surfaces: '+JSON.parse(data).profiles.length+'; original relief and water, deterministic server/client profile.');
}
function assertRoadDesignStage(stage,{snapshot=sourceSnapshot(),field=readRelief()}={}){
  if(stage.schema!=='roa.sectorSurfaceStage.v1'||stage.sourceSnapshot!==snapshot
    ||!Array.isArray(stage.profiles)||stage.profiles.length!==197
    ||new Set(stage.profiles.map(p=>p.zoneId)).size!==197||!Array.isArray(stage.gateBindings)
    ||digest(stage.relief)!==digest(field))throw Error('Stale or incomplete pregrade road design stage');
  assertNaturalBankDocument(stage.naturalBanks,{field});
  return {schema:'roa.roadDesignStageWitness.v1',sourceSnapshot:snapshot,fieldSHA256:digest(field),profiles:197,acceptedGeometry:false};
}
module.exports={applyFinalWalkGeometryRepairs,applyLegacyDamGroundIntent,applyAuthoredTerrainDetail,mergeSelectedCatalog,buildSelected,build,finishStage,finishPostGradeStage,waterMesh,clipLine,readRelief,sourceSnapshot,assertRoadDesignStage,assertSourcePhaseRequest};
