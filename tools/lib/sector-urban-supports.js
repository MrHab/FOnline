'use strict';
// Generated, measured city footings. Geometry only: model/source TRS is never
// changed. The pure consumer samples current terrain, not an old city datum.
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const surface=require('../../src/server/sector-surface');
const CITIES=Object.freeze([{zoneId:'z_10_07',locationId:'settlement'},{zoneId:'z_07_02',locationId:'caravanCamp'},
 {zoneId:'z_03_08',locationId:'scrapTown'},{zoneId:'z_15_10',locationId:'relayStation'},
 {zoneId:'z_08_13',locationId:'sluiceCity'},{zoneId:'z_14_03',locationId:'secondHaven'}]);
const hash=x=>crypto.createHash('sha256').update(JSON.stringify(x)).digest('hex'),round=x=>Number(x.toFixed(6)),SHA=/^[a-f0-9]{64}$/;
const defaults={blend:3,maxBlend:16,maxShoulderGrade:.65,maxEarthwork:8,samplingStep:2,coreTolerance:.025};
const canonicalTRS=r=>({position:r.surfaceSourcePosition||r.position,rotation:r.rotation||{x:0,y:0,z:0},scale:r.scale||{x:1,y:1,z:1}});
const sourceTRSHash=d=>hash(d.objects.map(r=>({id:r.id,model:r.model,prefab:r.prefab,nativeSupport:!!r.nativeSupport,tags:r.tags,trs:canonicalTRS(r)})).sort((a,b)=>a.id.localeCompare(b.id)));
const bounds=p=>({minX:Math.min(...p.map(v=>v.x)),maxX:Math.max(...p.map(v=>v.x)),minZ:Math.min(...p.map(v=>v.z)),maxZ:Math.max(...p.map(v=>v.z))});
const rectangle=(x,z,hx,hz)=>[{x:x-hx,z:z-hz},{x:x+hx,z:z-hz},{x:x+hx,z:z+hz},{x:x-hx,z:z+hz}];
function inside(points,x,z){let yes=false;for(let i=0,j=points.length-1;i<points.length;j=i++){
 const a=points[j],b=points[i],cross=(x-a.x)*(b.z-a.z)-(z-a.z)*(b.x-a.x);
 if(Math.abs(cross)<1e-8&&x>=Math.min(a.x,b.x)-1e-8&&x<=Math.max(a.x,b.x)+1e-8&&z>=Math.min(a.z,b.z)-1e-8&&z<=Math.max(a.z,b.z)+1e-8)return true;
 if((a.z>z)!==(b.z>z)&&x<(b.x-a.x)*(z-a.z)/(b.z-a.z)+a.x)yes=!yes;
 }return yes;}
function selection(definition){
 assert(Array.isArray(definition.objects)&&Array.isArray(definition.cityPlan?.plots),'Missing active city/plot source');
 const objects=new Map(definition.objects.map(r=>[r.id,r]));assert.equal(objects.size,definition.objects.length,'Duplicate active city object');
 const floorIDs=['bank_ground',...definition.cityPlan.plots.map(p=>p.id+'_ground')];assert.equal(new Set(floorIDs).size,floorIDs.length,'Duplicate authored courtyard');
 const floors=floorIDs.map(id=>{const r=objects.get(id);assert(r?.nativeSupport&&!(r.tags||[]).includes('city-street'),'Missing active native courtyard floor '+id);return r;});
 const primaries=definition.objects.filter(r=>['wastelandShack','traderAwning','scrapWatchTower'].includes(r.model)&&(r.tags||[]).includes('city-kit')&&!(r.tags||[]).includes('city-roof'));
 const municipal=[];
 for(const r of definition.objects){const u=r.urbanPlacement;if(!u||u.active===false||r.entity)continue;
  if(u.support==='individual-native-footing'){
   assert(u.active===true&&!r.entity&&typeof r.model==='string'&&r.model.length>0,'Invalid independent native urban root '+r.id);
   assert(['municipal-object','gate-tower'].includes(u.kind),'Unknown independent urban support class '+r.id);
   if(!primaries.includes(r))municipal.push(r);
  }else if(['municipal-object','gate-tower'].includes(u.kind))assert.fail('Missing explicit independent municipal footing '+r.id);
 }
 const bearing=[...primaries,...municipal],selectedIDs=new Set([...floors,...bearing].map(r=>r.id)),assemblies=[];
 for(const r of definition.objects){const u=r.urbanPlacement;if(!u||u.active===false||r.entity||selectedIDs.has(r.id))continue;
  if(u.support==='local-bank-footing'){assert.equal(u.kind,'bank-assembly','Unknown bank assembly class '+r.id);assemblies.push({row:r,parentObjectId:'bank_ground'});}
  else if(u.support==='local-parcel-footing'){assert.equal(u.kind,'parcel-object','Unknown attached parcel class '+r.id);assert(typeof u.ownerParcel==='string'&&u.ownerParcel,'Unknown native parcel owner '+r.id);const parentObjectId=u.ownerParcel+'_ground';assert(floorIDs.includes(parentObjectId),'Missing parent courtyard '+r.id);assemblies.push({row:r,parentObjectId});}
  else assert(['actual-road-surface','individual-terrain-contact','authored-hazard-ground'].includes(u.support),'Unknown urban support contract '+r.id);
 }
 for(const r of definition.objects){
  if(r.nativeSupport&&!floorIDs.includes(r.id))assert((r.tags||[]).includes('city-street'),'Unclassified native support '+r.id);
  if(/^(home_\d+|market_awning_\d+|gate_tower_)/.test(r.id))assert(primaries.includes(r),'Unclassified primary city building '+r.id);
 }
 assert(primaries.length,'Primary city buildings are missing');
 return {floors,primaries:bearing,municipal,assemblies,runtimeEntities:definition.objects.filter(r=>r.entity),streets:definition.objects.filter(r=>r.nativeSupport&&(r.tags||[]).includes('city-street'))};
}
function validNative(b){return b&&['centerX','centerZ','halfX','halfZ','minY','maxY'].every(k=>Number.isFinite(b[k]))&&b.halfX>0&&b.halfZ>0&&b.minY<=b.maxY;}
function measuredTRS(row,native){
 const trs=canonicalTRS(row);assert(trs.position&&['x','y','z'].every(k=>Number.isFinite(trs.position[k])&&Number.isFinite(trs.rotation[k])&&Number.isFinite(trs.scale[k])&&trs.scale[k]>0),'Unknown canonical source TRS '+row.id);
 assert(native.sourceRotation&&native.sourceScale&&Number.isFinite(native.sourceY),'Native rotation/scale/Y evidence missing '+row.id);
 for(const axis of ['x','y','z']){const n=axis==='x'?native.sourceX:axis==='y'?native.sourceY:native.sourceZ;
  assert(Number.isFinite(n)&&Math.abs(n-trs.position[axis])<=.0001,'Native pivot differs from canonical source '+row.id);
  assert(Number.isFinite(native.sourceRotation[axis])&&Math.abs(Math.atan2(Math.sin(native.sourceRotation[axis]-trs.rotation[axis]),Math.cos(native.sourceRotation[axis]-trs.rotation[axis])))<=.00002,'Stale native source rotation '+row.id);
  assert(Number.isFinite(native.sourceScale[axis])&&Math.abs(native.sourceScale[axis]-trs.scale[axis])<=.00001,'Stale native source scale '+row.id);
 }return trs;
}
function buildUrbanSupportTable({definitions,nativeCatalog,measurement,measurementSHA256,bindings=[],settings={}}){
 assert.equal(nativeCatalog.schema,'roa.sectorVisualBounds.v1');assert.equal(nativeCatalog.sourceHash,hash({schema:nativeCatalog.schema,profiles:nativeCatalog.profiles}),'Native catalogue content changed');
 assert.equal(measurement.schema,'roa.sectorVisualEnvelopes.v1');assert.equal(measurement.sourceTransformSchema,'roa.nativeSourceTRS.v1','Need actual native world radians/scale evidence');assert(SHA.test(measurementSHA256||''));
 const config={...defaults,...settings};for(const k of Object.keys(defaults))assert(Number.isFinite(config[k])&&config[k]>0,'Invalid urban support setting '+k);assert(config.blend<=config.maxBlend);
 assert.equal(definitions.length,6);const cities=[],rows=[],assemblies=[];
 for(const expected of CITIES){const input=definitions.filter(d=>d.zoneId===expected.zoneId&&d.locationId===expected.locationId);assert.equal(input.length,1,'Missing/duplicate city support source '+expected.locationId);
  const {definition,sourceSHA256}=input[0];assert.equal(definition.id,expected.locationId);assert(SHA.test(sourceSHA256||''));
  const selected=selection(definition),nativeProfile=nativeCatalog.profiles.filter(p=>p.locationId===expected.locationId),measured=measurement.profiles.filter(p=>p.locationId===expected.locationId&&p.zoneId===expected.zoneId);
  assert.equal(nativeProfile.length,1);assert.equal(measured.length,1,'Missing fresh measured city '+expected.locationId);
  assert.equal(measured[0].sourceFile,'data/locations/'+expected.locationId+'.json','Unknown native city measurement source');
  assert.equal(measured[0].sourceSHA256,sourceSHA256,'Native city definition bytes changed after measurement '+expected.locationId);
  const nativeRows=new Map(nativeProfile[0].objects.map(r=>[r.id,r])),measuredRows=new Map(measured[0].objects.map(r=>[r.id,r]));
  assert.equal(nativeRows.size,nativeProfile[0].objects.length);assert.equal(measuredRows.size,measured[0].objects.length);
  const local=[];
  for(const r of [...selected.floors,...selected.primaries]){const n=nativeRows.get(r.id),m=measuredRows.get(r.id);assert(validNative(n)&&validNative(m),'Missing real native envelope '+expected.locationId+'/'+r.id);
   for(const k of ['centerX','centerZ','halfX','halfZ','minY','maxY'])assert(Math.abs(n[k]-m[k])<=.000006,'Catalogue differs from actual fresh measurement '+r.id);
   const trs=measuredTRS(r,m),points=rectangle(trs.position.x+n.centerX,trs.position.z+n.centerZ,n.halfX,n.halfZ).map(v=>({x:round(v.x),z:round(v.z)}));
   local.push({...expected,objectId:r.id,kind:selected.floors.includes(r)?'functional-courtyard':'primary-building',points,nativeBottom:n.minY,authoredRootOffset:0,
    seating:'native-bearing-bottom',renderClearance:selected.floors.includes(r)?.015:0,
    heightPolicy:'terrain-median',blend:config.blend,sourceTRS:structuredClone(trs),sourceTRSSHA256:hash(trs),supportGroupId:r.id,nativeEnvelope:structuredClone(n)});
  }
  const courts=local.filter(r=>r.kind==='functional-courtyard');
  for(const r of local.filter(r=>r.kind==='primary-building')){const owners=courts.filter(f=>r.points.every(v=>inside(f.points,v.x,v.z)));assert(owners.length<=1,'Ambiguous native courtyard ownership '+r.objectId);if(owners[0])r.supportGroupId=owners[0].objectId;}
  rows.push(...local.sort((a,b)=>a.objectId.localeCompare(b.objectId)));
  for(const attached of selected.assemblies){const r=attached.row,n=nativeRows.get(r.id),m=measuredRows.get(r.id);assert(validNative(n)&&validNative(m),'Missing real native assembly envelope '+expected.locationId+'/'+r.id);
   for(const k of ['centerX','centerZ','halfX','halfZ','minY','maxY'])assert(Math.abs(n[k]-m[k])<=.000006,'Native assembly envelope differs from fresh measurement '+r.id);
   const trs=measuredTRS(r,m),parent=local.find(p=>p.objectId===attached.parentObjectId);assert(parent?.kind==='functional-courtyard','Missing measured parent floor '+r.id);
   assert(inside(parent.points,trs.position.x,trs.position.z),'Attached native root leaves parent courtyard core '+expected.locationId+'/'+r.id);
   assemblies.push({...expected,objectId:r.id,parentObjectId:parent.objectId,seating:'parent-root-relative-sourceY',relativeY:round(trs.position.y-parent.sourceTRS.position.y),sourceTRS:structuredClone(trs),sourceTRSSHA256:hash(trs),nativeEnvelope:structuredClone(n),parentSourceTRSSHA256:parent.sourceTRSSHA256});
  }
  cities.push({...expected,width:definition.map.width,depth:definition.map.depth,sourceSHA256,sourceTRSHash:sourceTRSHash(definition),independentMunicipalIds:selected.municipal.map(r=>r.id).sort(),attachedObjectIds:selected.assemblies.map(r=>r.row.id).sort(),excludedRuntimeEntityIds:selected.runtimeEntities.map(r=>r.id).sort(),
   requiredObjectIds:local.map(r=>r.objectId).sort(),courtyardIds:courts.map(r=>r.objectId).sort(),excludedStreetIds:selected.streets.map(r=>r.id).sort()});
 }
 const table={schema:'roa.urbanSupports.v1',heightPolicy:'terrain-median',nativeCatalogSourceHash:nativeCatalog.sourceHash,nativeMeasurementSHA256:measurementSHA256,
  settings:config,cities,rows,assemblies:assemblies.sort((a,b)=>a.zoneId.localeCompare(b.zoneId)||a.objectId.localeCompare(b.objectId)),bindings:structuredClone(bindings),retainedQuays:[],nativeContactAccepted:false};table.sourceHash=hash(table);return table;
}
function assertUrbanSupportInputs(table,inputs){const rebuilt=buildUrbanSupportTable(inputs);assert.deepEqual(table,rebuilt,'Urban supports differ from current source/native TRS evidence');return true;}
function verifyTable(table){assert.equal(table.schema,'roa.urbanSupports.v1');const c={...table};delete c.sourceHash;assert.equal(table.sourceHash,hash(c),'Urban support table changed');
 assert.equal(table.cities.length,6);assert.equal(table.retainedQuays.length,0,'Retained quay needs separately authored hydraulic support; generic city platform is retired');
 const keys=new Set();for(const expected of CITIES){const city=table.cities.filter(c=>c.zoneId===expected.zoneId&&c.locationId===expected.locationId);assert.equal(city.length,1);const local=table.rows.filter(r=>r.zoneId===expected.zoneId);assert.deepEqual(local.map(r=>r.objectId).sort(),city[0].requiredObjectIds);
  for(const r of local){assert(!keys.has(r.zoneId+'/'+r.objectId)&&!city[0].excludedStreetIds.includes(r.objectId));keys.add(r.zoneId+'/'+r.objectId);assert.equal(r.heightPolicy,'terrain-median');assert.equal(r.sourceTRSSHA256,hash(r.sourceTRS));assert(validNative(r.nativeEnvelope));assert(r.points.length===4&&r.points.every(p=>Number.isFinite(p.x)&&Number.isFinite(p.z)));assert(Number.isFinite(r.nativeBottom));assert.equal(r.authoredRootOffset,0);assert.equal(r.seating,'native-bearing-bottom');assert.equal(r.renderClearance,r.kind==='functional-courtyard'?.015:0);}
 }assert.equal(keys.size,table.rows.length,'Unknown urban support owner');
 const attachedKeys=new Set();assert(Array.isArray(table.assemblies),'Explicit attached urban root coverage required');
 for(const city of table.cities){const attached=table.assemblies.filter(r=>r.zoneId===city.zoneId);assert.deepEqual(attached.map(r=>r.objectId).sort(),city.attachedObjectIds);
  for(const a of attached){const key=a.zoneId+'/'+a.objectId;assert(!keys.has(key)&&!attachedKeys.has(key),'Duplicate urban root support '+key);attachedKeys.add(key);const parent=table.rows.find(r=>r.zoneId===a.zoneId&&r.objectId===a.parentObjectId);
   assert(parent?.kind==='functional-courtyard','Unknown attached parent floor '+key);assert.equal(a.seating,'parent-root-relative-sourceY');assert.equal(a.sourceTRSSHA256,hash(a.sourceTRS));assert.equal(a.parentSourceTRSSHA256,parent.sourceTRSSHA256);
   assert.equal(a.relativeY,round(a.sourceTRS.position.y-parent.sourceTRS.position.y));assert(validNative(a.nativeEnvelope));assert(inside(parent.points,a.sourceTRS.position.x,a.sourceTRS.position.z),'Attached root outside parent core '+key);
  }
 }assert.equal(attachedKeys.size,table.assemblies.length,'Unknown attached urban zone');}
function samples(points,step){const b=bounds(points),nx=Math.max(2,Math.ceil((b.maxX-b.minX)/step)),nz=Math.max(2,Math.ceil((b.maxZ-b.minZ)/step));assert(nx*nz<=16384,'Urban footing unexpectedly large');
 const rows=[];for(let x=0;x<=nx;x++)for(let z=0;z<=nz;z++){const p={x:b.minX+(b.maxX-b.minX)*x/nx,z:b.minZ+(b.maxZ-b.minZ)*z/nz};if(inside(points,p.x,p.z))rows.push(p);}return rows;}
function supersededUrbanFooting(p,f,table){
 for(const r of table.rows)if(r.kind==='primary-building'){
  const id='native_shack_'+r.objectId+'_support_pad';
  if(p.zoneId===r.zoneId&&f.id===id||f.worldKey===r.zoneId+'_'+id)return r;
 }return null;
}
function urbanBaseProfiles(profiles,table){const zones=new Set(CITIES.map(c=>c.zoneId)),platformKeys=new Set([...zones].map(z=>z+'_city_platform'));
 // The fresh measured native root owns its footing. A legacy pad at the old
 // building position must not survive and deform a different courtyard.
 return profiles.map(p=>({...p,foundations:(p.foundations||[]).filter(f=>!(f.id==='city_platform'&&zones.has(p.zoneId)||platformKeys.has(f.worldKey)||zones.has(p.zoneId)&&(f.urbanSupport||String(f.id||'').startsWith('urban_support_'))||[...zones].some(z=>String(f.worldKey||'').startsWith(z+'_urban_support_'))||supersededUrbanFooting(p,f,table))).map(f=>({...f}))}));
}
function waterConflict(p,groupId,rows,v,height,water){if(!water.inside||height>=water.height+.02*p.gain/160)return null;
 return{zoneId:p.zoneId,locationId:p.locationId,groupId,objectIds:rows.map(r=>r.objectId),sample:{x:v.x,z:v.z},map:surface.mapPoint(p,v.x,v.z),groundHeight:height,waterHeight:water.height,submergence:water.height-height};}
function inspectUrbanWaterConflicts(profiles,field,table){verifyTable(table);const base=urbanBaseProfiles(profiles,table),conflicts=[];
 for(const city of table.cities){const p=base.find(p=>p.zoneId===city.zoneId);assert(p,'Missing city profile '+city.locationId);const local=table.rows.filter(r=>r.zoneId===city.zoneId);
  for(const owner of local.filter(r=>r.objectId===r.supportGroupId)){const rows=local.filter(r=>r.supportGroupId===owner.objectId);
   for(const v of samples(owner.points,table.settings.samplingStep)){const water=surface.waterAt(p,v.x,v.z);if(!water.inside)continue;const height=surface.groundHeight(p,field,v.x,v.z,true);assert(Number.isFinite(height),'Unknown terrain under urban support');const conflict=waterConflict(p,owner.objectId,rows,v,height,water);if(conflict)conflicts.push(conflict);}
  }
 }return{schema:'roa.urbanSupportWaterConflicts.v1',tableSourceHash:table.sourceHash,conflicts};
}

// Resolve the actual current pre-U median without pretending an old parent receipt is current.
function resolveAuthoredUrbanPlanes(profiles,field,table,targets){
 verifyTable(table);assert(Array.isArray(targets));const base=urbanBaseProfiles(profiles,table),seen=new Set();return targets.map(target=>{
  assert.equal(target.schema,'roa.authoredUrbanAssemblyPlane.v1');assert.equal(target.sourcePrecision,'finite-f64');assert.equal(target.expectedTableSourceHash,table.sourceHash);assert(Number.isFinite(target.height));const key=target.zone+'/'+target.supportGroupId;assert(!seen.has(key),'Duplicate target source group');seen.add(key);
  const p=base.find(p=>p.zoneId===target.zone),rows=table.rows.filter(r=>r.zoneId===target.zone&&r.supportGroupId===target.supportGroupId),assemblies=table.assemblies.filter(a=>a.zoneId===target.zone&&a.parentObjectId===target.supportGroupId),owner=rows.find(r=>r.objectId===target.supportGroupId);assert(p&&owner,'Unknown actual urban source owner');assert.equal(hash({rows,assemblies}),target.expectedGroupSHA256,'Actual measured group changed');
  const heights=samples(owner.points,table.settings.samplingStep).map(v=>{const water=surface.waterAt(p,v.x,v.z),height=surface.groundHeight(p,field,v.x,v.z,true);assert(Number.isFinite(height));assert(!waterConflict(p,target.supportGroupId,rows,v,height,water),'Authored native source intersects actual water');return height;}).sort((a,b)=>a-b),n=heights.length;assert(n);const median=n%2?heights[(n-1)/2]:(heights[n/2-1]+heights[n/2])/2;return{...structuredClone(target),baselineMedianHeight:round(median)};
 });
}

function applyUrbanSupports(profiles,field,table,{assemblyPlanes=[]}={}){
 verifyTable(table);assert(Array.isArray(assemblyPlanes),'Authored urban assembly planes must be an explicit array');const authoredPlanes=new Map(),consumedPlanes=new Set();for(const plane of assemblyPlanes){assert.equal(plane.schema,'roa.authoredUrbanAssemblyPlane.v1');if(plane.sourcePrecision!==undefined)assert.equal(plane.sourcePrecision,'finite-f64','Unknown authored native source height precision');assert(Number.isFinite(plane.height)&&Number.isFinite(plane.baselineMedianHeight)&&typeof plane.purpose==='string'&&plane.purpose.trim().length>0,'Invalid authored urban source target');assert.equal(plane.expectedTableSourceHash,table.sourceHash,'Authored assembly plane measured source table changed');if(plane.shoulderBlend!==undefined)assert(Number.isFinite(plane.shoulderBlend)&&plane.shoulderBlend>=table.settings.blend&&plane.shoulderBlend<=table.settings.maxBlend,'Authored urban shoulder outside measured engineering limits');const rows=table.rows.filter(r=>r.zoneId===plane.zone&&r.supportGroupId===plane.supportGroupId),assemblies=table.assemblies.filter(a=>a.zoneId===plane.zone&&a.parentObjectId===plane.supportGroupId);assert(rows.some(r=>r.objectId===plane.supportGroupId),'Unknown authored whole assembly support');assert.equal(plane.expectedGroupSHA256,hash({rows,assemblies}),'Authored assembly native/member source changed');const key=plane.zone+'/'+plane.supportGroupId;assert(!authoredPlanes.has(key),'Duplicate authored assembly plane');authoredPlanes.set(key,plane);}const zones=new Set(CITIES.map(c=>c.zoneId)),platformKeys=new Set(CITIES.map(c=>c.zoneId+'_city_platform'));
 const oldPlatform=(p,f)=>f.id==='city_platform'&&zones.has(p.zoneId)||platformKeys.has(f.worldKey);
 const result=urbanBaseProfiles(profiles,table);
 const byZone=new Map(result.map(p=>[p.zoneId,p])),report={schema:'roa.urbanSupportsApplied.v1',tableSourceHash:table.sourceHash,rows:[],assemblies:[],retiredPlatforms:[],retiredObjectFootings:[],nativeContactAccepted:false};
 for(const c of table.cities){const p=byZone.get(c.zoneId);assert(p&&!p.legacyDam&&p.locationId===c.locationId,'Missing city profile');assert.equal(p.width,c.width);assert.equal(p.depth,c.depth);assert(!p.hasGroundLattice&&!p.surfacePatches?.length,'Apply urban supports before native lattice/refinement export');}
 const pending=[];
 for(const city of table.cities){const p=byZone.get(city.zoneId),local=table.rows.filter(r=>r.zoneId===city.zoneId),groups=new Map();for(const r of local){if(!groups.has(r.supportGroupId))groups.set(r.supportGroupId,[]);groups.get(r.supportGroupId).push(r);}
  for(const [groupId,rows]of groups){const owner=local.find(r=>r.objectId===groupId);assert(owner,'Missing urban support group owner');const points=samples(owner.points,table.settings.samplingStep),heights=points.map(v=>{
    const water=surface.waterAt(p,v.x,v.z),height=surface.groundHeight(p,field,v.x,v.z,true);assert(Number.isFinite(height),'Unknown terrain under urban support');const conflict=waterConflict(p,groupId,rows,v,height,water);
    if(conflict)throw Object.assign(new Error('Urban native footing crosses actual open water '+p.locationId+'/'+groupId+' at '+v.x.toFixed(5)+','+v.z.toFixed(5)+'; ground='+height.toFixed(5)+' water='+water.height.toFixed(5)),{urbanWaterConflict:conflict});return height;});
   const ordered=[...heights].sort((a,b)=>a-b),baselineHeight=ordered.length%2?ordered[(ordered.length-1)/2]:(ordered[ordered.length/2-1]+ordered[ordered.length/2])/2,authored=authoredPlanes.get(p.zoneId+'/'+groupId);if(authored){assert(Math.abs(round(baselineHeight)-authored.baselineMedianHeight)<=1e-6,'Authored assembly source median changed '+p.zoneId+'/'+groupId);consumedPlanes.add(p.zoneId+'/'+groupId);(report.authoredAssemblyPlanes??=[]).push({zone:p.zoneId,supportGroupId:groupId,baselineHeight:round(baselineHeight),height:authored.height,deltaY:authored.height-baselineHeight,wholeAssemblyCanonicalRelativeTRSPreserved:true,nativeContactAccepted:false});}const height=authored?authored.height:baselineHeight;
   const earthwork=Math.max(...heights.map(h=>Math.abs(h-height)));assert(earthwork<=table.settings.maxEarthwork,'Urban terrace requires unsupported earthwork '+city.locationId+'/'+groupId);
   const requiredBlend=Math.max(table.settings.blend,earthwork*1.5/table.settings.maxShoulderGrade),blend=authored?.shoulderBlend===undefined?requiredBlend:authored.shoulderBlend;assert(blend>=requiredBlend,'Authored urban shoulder cannot carry actual source earthwork '+city.locationId+'/'+groupId);assert(blend<=table.settings.maxBlend,'Urban terrace shoulder needs redesign '+city.locationId+'/'+groupId);
   for(const r of rows){const b=bounds(r.points);assert(b.minX>=-p.width/2&&b.maxX<=p.width/2&&b.minZ>=-p.depth/2&&b.maxZ<=p.depth/2,'Native urban core leaves its city sector');
    pending.push({zoneId:p.zoneId,foundation:{id:'urban_support_'+r.objectId,objectId:r.objectId,supportGroupId:groupId,urbanSupport:true,nativeRoot:true,
     nativeBottom:r.nativeBottom,authoredRootOffset:0,seating:r.seating,renderClearance:r.renderClearance,sourceTRSSHA256:r.sourceTRSSHA256,
     assemblyRoots:table.assemblies.filter(a=>a.zoneId===p.zoneId&&a.parentObjectId===r.objectId).map(a=>({id:a.objectId,relativeY:a.relativeY})),
     x:round((b.minX+b.maxX)/2),z:round((b.minZ+b.maxZ)/2),halfX:round((b.maxX-b.minX)/2),halfZ:round((b.maxZ-b.minZ)/2),shape:'polygon',points:structuredClone(r.points),
     height:authored?.sourcePrecision==='finite-f64'?height:round(height),blend:round(blend),afterHydro:true,fillWater:false,worldKey:p.zoneId+'_urban_support_'+r.objectId},earthwork:round(earthwork)});
   }
  }
 }
 assert.equal(consumedPlanes.size,authoredPlanes.size,'Authored assembly plane was not consumed by the real urban producer');for(const row of pending)byZone.get(row.zoneId).foundations.push(row.foundation);
 // The existing sampler applies foundations sequentially. Fail if another
 // terrace's shoulder moves a measured core instead of hiding that defect.
 for(const row of pending){const p=byZone.get(row.zoneId),f=row.foundation;let error=0;for(const v of samples(f.points,table.settings.samplingStep))error=Math.max(error,Math.abs(surface.groundHeight(p,field,v.x,v.z,true)-f.height));
  assert(error<=table.settings.coreTolerance,'Urban footing core interfered by adjacent shoulder '+p.locationId+'/'+f.objectId+' ('+error.toFixed(4)+'m)');
  report.rows.push({zoneId:p.zoneId,objectId:f.objectId,supportGroupId:f.supportGroupId,height:f.height,blend:f.blend,earthwork:row.earthwork,maxCoreError:round(error),seating:f.seating,renderClearance:f.renderClearance,rootHeight:authoredPlanes.get(p.zoneId+'/'+f.supportGroupId)?.sourcePrecision==='finite-f64'?f.height-f.nativeBottom+f.renderClearance:round(f.height-f.nativeBottom+f.renderClearance)});
 }
 for(const a of table.assemblies){const p=byZone.get(a.zoneId),parent=p.foundations.find(f=>f.nativeRoot&&!f.foreign&&f.objectId===a.parentObjectId),point=a.sourceTRS.position;
  assert(parent&&inside(parent.points,point.x,point.z),'Attached root outside actual parent core '+a.objectId);
  const actual=surface.groundHeight(p,field,point.x,point.z,true),error=Math.abs(actual-parent.height);assert(Number.isFinite(actual)&&error<=table.settings.coreTolerance,'Attached root parent core was modified '+p.locationId+'/'+a.objectId);
  report.assemblies.push({zoneId:a.zoneId,objectId:a.objectId,parentObjectId:a.parentObjectId,seating:a.seating,relativeY:a.relativeY,rootInsideParentCore:true,parentSurfaceHeight:round(actual),parentCoreError:round(error),rootHeight:authoredPlanes.get(p.zoneId+'/'+parent.supportGroupId)?.sourcePrecision==='finite-f64'?parent.height-parent.nativeBottom+parent.renderClearance+a.relativeY:round(parent.height-parent.nativeBottom+parent.renderClearance+a.relativeY)});
 }
 for(const p of profiles)for(const f of p.foundations||[]){if(oldPlatform(p,f))report.retiredPlatforms.push({zoneId:p.zoneId,id:f.id,worldKey:f.worldKey||null});const owner=supersededUrbanFooting(p,f,table);if(owner)report.retiredObjectFootings.push({zoneId:p.zoneId,id:f.id||null,worldKey:f.worldKey||null,ownerZoneId:owner.zoneId,objectId:owner.objectId});}
 return {profiles:result,report};
}
function commitUrbanSupports(profiles,field,table,options){const result=applyUrbanSupports(profiles,field,table,options);for(let i=0;i<profiles.length;i++)profiles[i].foundations=result.profiles[i].foundations;return result.report;}
module.exports={resolveAuthoredUrbanPlanes,CITIES,selection,canonicalTRS,sourceTRSHash,buildUrbanSupportTable,assertUrbanSupportInputs,inspectUrbanWaterConflicts,applyUrbanSupports,commitUrbanSupports};
