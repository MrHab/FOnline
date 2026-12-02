'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const SCHEMA='roa.wholeNativeSoilBench.v1';
const digest=value=>crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const bounds=points=>({minX:Math.min(...points.map(v=>v.x)),maxX:Math.max(...points.map(v=>v.x)),minZ:Math.min(...points.map(v=>v.z)),maxZ:Math.max(...points.map(v=>v.z))});
const polygon=b=>[{x:b.minX,z:b.minZ},{x:b.maxX,z:b.minZ},{x:b.maxX,z:b.maxZ},{x:b.minX,z:b.maxZ}];
const expand=(b,d)=>({minX:b.minX-d,maxX:b.maxX+d,minZ:b.minZ-d,maxZ:b.maxZ+d});
function indexedCoreEnvelope(actualCore,coreEnvelope){if(coreEnvelope===undefined)return actualCore;assert.equal(coreEnvelope,'minimal-enclosing-indexed-rectangle','Unknown source native soil core envelope');const points=polygon(bounds(actualCore.polygon));return{...actualCore,polygon:points,geometrySHA256:digest({actualIndexedSourceGeometrySHA256:actualCore.geometrySHA256,coreEnvelope,points})};}
function constructWholeNativeSoilBenches(profiles,field,recipes,context){
 assert(Array.isArray(recipes),'Native soil recipes must be explicit');if(!recipes.length)return{schema:'roa.wholeNativeSoilBenchConstruction.v1',rows:[],unchanged:true,nativeAccepted:false};
 const {originalProfiles,urbanSupports,definitionOf,sourceTRSHash,actualIndexedCore,sourceRange,assertDryPolygon,shareFoundations,validateProtectedComposition,deriveRoadCutGuard,associatedBoundaryWalls}=context||{};
 for(const fn of [definitionOf,sourceTRSHash,actualIndexedCore,sourceRange,assertDryPolygon,shareFoundations,validateProtectedComposition,deriveRoadCutGuard])assert.equal(typeof fn,'function','Whole native soil requires actual source/indexed/wet/protected callbacks');
 assert(Array.isArray(originalProfiles)&&originalProfiles.length===profiles.length,'Native soil requires explicit genuine original pregrade profiles');
 const keys=new Set(recipes.map(r=>r.zone+'_'+r.id));assert.equal(keys.size,recipes.length,'Duplicate whole native soil recipe');
 const proposed=structuredClone(profiles);for(const p of proposed)p.foundations=(p.foundations||[]).filter(f=>!keys.has(f.worldKey||p.zoneId+'_'+f.id));
 const rows=[],associatedWallOwners=new Set();
 for(const recipe of recipes){
  const policy=recipe.wholeNativeSoilBench;assert.equal(policy?.schema,SCHEMA,'Unknown whole native soil contract');
  const p=proposed.find(p=>p.zoneId===recipe.zone);assert(p&&!p.legacyDam&&!p.hasGroundLattice&&!p.surfacePatches?.length,'Whole native soil needs genuine unbaked source');
  const original=originalProfiles.find(q=>q.zoneId===p.zoneId);assert(original&&!original.hasGroundLattice&&!original.surfacePatches?.length,'Missing original pregrade source owner');assert.equal(policy.originalProfileSHA256,digest(original),'Original pregrade soil source changed');
  assert.equal(policy.sourceFieldSHA256,digest(field),'Native soil source field changed');
  const groupRows=urbanSupports?.rows?.filter(r=>r.zoneId===p.zoneId&&r.supportGroupId===policy.supportGroupId),assemblies=urbanSupports?.assemblies?.filter(a=>a.zoneId===p.zoneId&&a.parentObjectId===policy.supportGroupId);
  assert(groupRows?.some(r=>r.objectId===policy.supportGroupId),'Unknown measured native whole group');
  assert.equal(policy.expectedGroupSHA256,digest({rows:groupRows,assemblies}),'Native whole group measurement/member source changed');
  const root=p.foundations.find(f=>!f.foreign&&f.nativeRoot&&f.objectId===policy.objectId);assert(root,'Native source root not committed');
  const measured=groupRows.find(r=>r.objectId===policy.objectId);assert(measured,'Native soil object leaves whole group');
  assert.equal(root.sourceTRSSHA256,measured.sourceTRSSHA256,'Committed native root source changed');
  const sourceObjects=definitionOf(p).objects;
  for(const member of groupRows.concat(assemblies)){const sourceRows=sourceObjects.filter(r=>r.id===member.objectId);assert.equal(sourceRows.length,1,'Native source member missing/duplicated');assert.equal(sourceTRSHash(sourceRows[0]),member.sourceTRSSHA256,'Canonical native source member TRS changed');}
  assert(Number.isFinite(recipe.height)&&Math.abs(recipe.height-root.height)<=2e-6,'Soil plane must match genuinely authored native whole plane');
  assert.equal(recipe.afterRoads,true);assert.equal(recipe.fillWater,false);assert(!recipe.nativeRoot&&!recipe.assemblyRoots,'Soil must not create runtime native parent');
  assert.equal(policy.maxEarthwork,8,'Native soil cannot widen reviewed earthwork bound');assert.equal(policy.maxShoulderGrade,.65,'Native soil shoulder contract changed');
  assert(Number.isFinite(policy.maximumBlend)&&policy.maximumBlend>0&&Number.isFinite(policy.originalBlend)&&policy.originalBlend>=0);
  let association=null,sourcePolygon=root.points;if(policy.associatedBoundaryWalls!==undefined){assert.equal(typeof associatedBoundaryWalls,'function','Explicit associated boundary soil needs actual source/native context');association=associatedBoundaryWalls(p,root,policy.associatedBoundaryWalls);assert(association?.actualSourceAndMeasuredGeometryChecked===true&&association.soilOnly===true&&association.sourcePolygon?.length>=3,'Missing source-bound associated soil geometry');for(const row of association.rows){const key=p.zoneId+'/'+row.objectId;assert(!associatedWallOwners.has(key),'Associated boundary wall duplicated in soil batch');associatedWallOwners.add(key);}sourcePolygon=association.sourcePolygon;}
  const actualCore=indexedCoreEnvelope(actualIndexedCore(p,sourcePolygon),policy.coreEnvelope);assert(actualCore?.polygon?.length>=3&&typeof actualCore.geometrySHA256==='string','Missing actual grid/triangle footing envelope');
  const body=bounds(sourcePolygon),core=bounds(actualCore.polygon),cell=p.width/(p.terrainSegments===256?256:128);
  assert(core.minX<=body.minX&&core.maxX>=body.maxX&&core.minZ<=body.minZ&&core.maxZ>=body.maxZ,'Indexed core misses real native footing');
  assert(body.minX-core.minX<=cell+1e-4&&core.maxX-body.maxX<=cell+1e-4&&body.minZ-core.minZ<=cell+1e-4&&core.maxZ-body.maxZ<=cell+1e-4,'Native soil core silently broadened');
  assert(core.minX>=-p.width/2&&core.maxX<=p.width/2&&core.minZ>=-p.depth/2&&core.maxZ<=p.depth/2,'Native soil core leaves owner');
  let blend=policy.originalBlend,earthwork=0,range,stable=false;
  for(let attempt=0;attempt<8;attempt++){
   assert(blend<=policy.maximumBlend,'Actual native soil shoulder needs redesign');const halo=polygon(expand(core,blend));
   assertDryPolygon(original,field,halo,{profiles:originalProfiles,phase:'original-pregrade'});range=sourceRange(original,field,halo,{profiles:originalProfiles,phase:'original-pregrade'});
   assert(range&&Number.isFinite(range.min)&&Number.isFinite(range.max)&&range.actualSourceProfileSHA256,'Missing exact source soil range');
   earthwork=Math.max(Math.abs(range.min-recipe.height),Math.abs(range.max-recipe.height));assert(earthwork<=8,'Native soil actual source cut/fill exceeds8');
   const next=Math.max(policy.originalBlend,1.5*earthwork/.65);if(next<=blend){stable=true;break;}blend=Math.ceil(next*100)/100;
  }
  assert(stable,'Native soil full shoulder did not converge');
  const roadCutGuard=deriveRoadCutGuard(p,actualCore.polygon,proposed,{nativeShoulderPolicy:policy.roadCutShoulderPolicy,maximumShoulderBlend:blend});
  const f={roadCutCompatibleSoil:true,roadCutGuardBand:roadCutGuard.guardBand,id:recipe.id,worldKey:p.zoneId+'_'+recipe.id,x:(core.minX+core.maxX)/2,z:(core.minZ+core.maxZ)/2,halfX:(core.maxX-core.minX)/2,halfZ:(core.maxZ-core.minZ)/2,shape:'polygon',points:actualCore.polygon,height:recipe.height,blend,afterHydro:true,afterRoads:true,fillWater:false,nativePadSupport:true,wholeNativeSoilSource:{schema:SCHEMA,ownerZoneId:p.zoneId,roadCutGeometrySHA256:roadCutGuard.actualGeometrySHA256,roadCutFinalCompositionRequired:true,supportGroupId:policy.supportGroupId,objectId:policy.objectId,groupSHA256:policy.expectedGroupSHA256,sourceFieldSHA256:policy.sourceFieldSHA256,sourceSoilProfileSHA256:range.actualSourceProfileSHA256,indexedGeometrySHA256:actualCore.geometrySHA256,actualEarthwork:earthwork,shoulderGradeBound:.65,nativeContactAccepted:false,...(policy.roadCutShoulderPolicy===undefined?{}:{roadCutShoulderPolicy:policy.roadCutShoulderPolicy}),...(policy.coreEnvelope!==undefined?{coreEnvelope:policy.coreEnvelope}:{}),...(association?{associatedBoundaryWalls:association}:{})}};
  p.foundations.push(f);rows.push({zone:p.zoneId,id:f.id,objectId:policy.objectId,height:f.height,blend,earthwork,core:actualCore.polygon});
 }
 shareFoundations(proposed);
 for(const row of rows){const p=proposed.find(p=>p.zoneId===row.zone),f=p.foundations.find(f=>f.id===row.id&&!f.foreign),range=sourceRange(p,field,f.points,{profiles:proposed,phase:'proposed-native-soil'});assert(range&&Number.isFinite(range.min)&&Number.isFinite(range.max)&&range.actualSourceProfileSHA256,'Missing complete composed indexed core range');assert(Math.max(Math.abs(range.min-f.height),Math.abs(range.max-f.height))<=.0399,'Actual composed native core is modified by another soil operator');}
 const final=validateProtectedComposition({before:profiles,proposed,field,rows});assert(final&&final.actualSourceCompositionChecked===true,'Mandatory actual protected/soil composition proof missing');
 // Mutation happens only after all source, measured identity, wet, earth, core
 // and protected-composition checks. Runtime roots remain the real urban roots.
 for(let i=0;i<profiles.length;i++)profiles[i].foundations=proposed[i].foundations;
 return{schema:'roa.wholeNativeSoilBenchConstruction.v1',rows,actualSourceConstructor:true,protectedComposition:final,nativeAccepted:false,finalGradedCompositionRequired:true};
}
module.exports={SCHEMA,digest,indexedCoreEnvelope,constructWholeNativeSoilBenches};
