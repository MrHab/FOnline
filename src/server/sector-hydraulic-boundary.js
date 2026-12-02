'use strict';
// Source identity and a shared, persistent construction edge. This module never
// substitutes an analytic height at runtime: consumers use serialized triangles.
const crypto=require('node:crypto'),schema='roa.pairedMaintainedHydraulicBoundarySource.v1',field='sharedHydraulicBoundary',worldKey='world_zero_collector_connected';
const digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex'),hex=v=>typeof v==='string'&&/^[a-f0-9]{64}$/.test(v),fail=m=>{throw Error('Hydraulic boundary: '+m);};
// The persistent table binds the unsurveyed source. A validated surveyed field has
// exactly zero raw-border depths, so it cannot change this owner-boundary table.
// Keep every other source field bound; do not refresh/retag an old document.
function sourceGeometrySHA256(profile){const copy={...profile};delete copy[field];if(copy.soilGrading!==undefined){require('./sector-soil-grading').validate(profile,copy.soilGrading);delete copy.soilGrading;}return digest({schema:'roa.hydraulicSourceProfileGeometry.v1',profile:require('./sector-ground-lattice').baseProfile(copy)});}
function canonical(doc){return{schema:doc.schema,id:doc.id,hydraulicOwnerId:doc.hydraulicOwnerId,sourceFieldSHA256:doc.sourceFieldSHA256,sourceOwners:doc.sourceOwners,commonKnots:doc.commonKnots};}
function assertDocument(doc){
 if(!doc||Object.keys(doc).sort().join(',')!=='commonKnots,contentSHA256,hydraulicOwnerId,id,schema,sourceFieldSHA256,sourceOwners'||doc.schema!==schema||doc.hydraulicOwnerId!=='zero_controlled_collector'||doc.id!=='zero_controlled_collector_shared_boundary'||!hex(doc.sourceFieldSHA256)||!Array.isArray(doc.sourceOwners)||doc.sourceOwners.length!==2||!Array.isArray(doc.commonKnots)||doc.commonKnots.length<2||!hex(doc.contentSHA256))fail('invalid source document');
 const owners=new Set();for(const row of doc.sourceOwners){if(!row||Object.keys(row).sort().join(',')!=='sourceGeometrySHA256,zoneId'||typeof row.zoneId!=='string'||!row.zoneId||owners.has(row.zoneId)||!hex(row.sourceGeometrySHA256))fail('invalid source owner');owners.add(row.zoneId);}
 if(doc.sourceOwners[0].zoneId>=doc.sourceOwners[1].zoneId)fail('source owner ordering');
 let prior=-Infinity;const y=doc.commonKnots[0].mapY;for(const q of doc.commonKnots){if(!q||Object.keys(q).sort().join(',')!=='mapX,mapY,worldH'||![q.mapX,q.mapY,q.worldH].every(Number.isFinite)||q.mapY!==y||q.mapX<=prior)fail('invalid shared horizontal source knot');prior=q.mapX;}
 if(digest(canonical(doc))!==doc.contentSHA256)fail('common source bytes changed');return doc;
}
function assertProfile(profile){
 const doc=profile?.[field];if(doc===undefined)return null;assertDocument(doc);const source=doc.sourceOwners.find(r=>r.zoneId===profile.zoneId);if(!source||sourceGeometrySHA256(profile)!==source.sourceGeometrySHA256)fail('actual source profile geometry changed '+profile.zoneId);
 const floors=(profile.foundations||[]).filter(f=>f.worldKey===worldKey);if(floors.length!==1||!floors[0].afterRoads||floors[0].fillWater||!Array.isArray(floors[0].levelPoints)||floors[0].levelPoints.length<2)fail('actual maintained source floor absent');
 if(profile.mapSpan!==20||![profile.width,profile.depth,profile.gain].every(v=>Number.isFinite(v)&&v>0)||![profile.datum,profile.mapMinX,profile.mapMinY].every(Number.isFinite))fail('unsupported actual source frame');
 const y=doc.commonKnots[0].mapY,side=Math.abs(y-profile.mapMinY)<1e-9?'north':Math.abs(y-profile.mapMinY-20)<1e-9?'south':null;if(!side)fail('shared table is not this owner boundary');
 return{schema:'roa.sharedHydraulicRefinementBoundary.v1',hydraulicOwnerId:doc.hydraulicOwnerId,ownerZoneId:profile.zoneId,pairedZones:doc.sourceOwners.map(o=>o.zoneId),sourceSHA256:doc.contentSHA256,edges:[{side,knots:doc.commonKnots.map(q=>({x:(q.mapX-profile.mapMinX-10)/20*profile.width,z:side==='north'?profile.depth/2:-profile.depth/2,h:(q.worldH-profile.datum)*profile.gain}))}]};
}
function assertCatalog(catalog){
 const active=catalog.profiles.filter(p=>p[field]!==undefined);if(!active.length)return{activeOwners:0};if(active.length!==2)fail('whole-catalogue paired source owner missing');const doc=assertDocument(active[0][field]);if(digest(catalog.relief)!==doc.sourceFieldSHA256)fail('actual source relief changed');
 if(active[1][field].contentSHA256!==doc.contentSHA256||JSON.stringify(canonical(assertDocument(active[1][field])))!==JSON.stringify(canonical(doc)))fail('paired source table differs');
 if(JSON.stringify(active.map(p=>p.zoneId).sort())!==JSON.stringify(doc.sourceOwners.map(r=>r.zoneId)))fail('paired source catalogue closure differs');for(const p of active)assertProfile(p);
 const views=active.map(assertProfile);if(views[0].edges[0].side===views[1].edges[0].side||active[0].mapMinX!==active[1].mapMinX)fail('source owners are not actual adjacent cuts');return{activeOwners:2,contentSHA256:doc.contentSHA256};
}
function createDocument(catalog,zoneIds,knots){const doc={schema,id:'zero_controlled_collector_shared_boundary',hydraulicOwnerId:'zero_controlled_collector',sourceFieldSHA256:digest(catalog.relief),sourceOwners:zoneIds.slice().sort().map(zoneId=>{const p=catalog.profiles.find(p=>p.zoneId===zoneId);if(!p)fail('missing source owner');return{zoneId,sourceGeometrySHA256:sourceGeometrySHA256(p)};}),commonKnots:knots.map(q=>({...q}))};doc.contentSHA256=digest(canonical(doc));return assertDocument(doc);}
module.exports={schema,field,sourceGeometrySHA256,assertDocument,assertProfile,assertCatalog,createDocument};
