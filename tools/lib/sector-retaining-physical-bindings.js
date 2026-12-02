'use strict';
// Derived concrete changes physical obstacles without changing the soil lattice.
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const sha=bytes=>crypto.createHash('sha256').update(bytes).digest('hex');
const FACES=[0,1,2,3,5,4,0,3,4,0,4,1,1,4,5,1,5,2,2,5,3,2,3,0];
const SCHEMA='roa.solvedAbutmentRetaining.v1';
function retainingGeometryHash(data){
 const parts=[],integer=v=>{assert(Number.isInteger(v)&&v>=-2147483648&&v<=2147483647);const b=Buffer.alloc(4);b.writeInt32LE(v);parts.push(b);},scalar=v=>{assert(Number.isFinite(v)&&Number.isFinite(Math.fround(v)),'Nonfinite retaining Float32');const b=Buffer.alloc(4);b.writeFloatLE(v);parts.push(b);};
 for(const key of ['schema','id','bridge','end','ownerZoneId','sourceGroundHash','sourceProfileHash']){assert(typeof data[key]==='string','Missing retaining '+key);const b=Buffer.from(data[key],'utf8');integer(b.length);parts.push(b);}
 scalar(data.thickness);scalar(data.cover);assert.equal(typeof data.bearingSeat,'boolean');parts.push(Buffer.from([data.bearingSeat?1:0]));
 for(const rows of [data.sourceVertices,data.vertices]){assert(Array.isArray(rows));integer(rows.length);for(const v of rows){scalar(v.x);scalar(v.z);scalar(v.h);}}
 for(const rows of [data.sourceTriangleIds,data.indices]){assert(Array.isArray(rows));integer(rows.length);for(const value of rows)integer(value);}
 return sha(Buffer.concat(parts));
}
function assertRetainingMeshes(profile){
 const rows=profile.solvedAbutmentRetainingMeshes??[];assert(Array.isArray(rows),'Malformed derived retaining table');
 assert(!profile.legacyDam||rows.length===0,'Legacy ground cannot acquire derived retaining concrete');
 const seen=new Set();
 for(const row of rows){
  assert(row&&row.schema===SCHEMA&&row.ownerZoneId===profile.zoneId&&typeof row.id==='string'&&row.id&&!seen.has(row.id),'Invalid/duplicate retaining owner');seen.add(row.id);
  const route=(profile.bridges||[]).find(b=>b.id===row.bridge);assert(route&&route.style==='metalService'&&['a','b'].includes(row.end),'Missing retaining bridge/end');
  assert(profile.hasGroundLattice&&row.sourceGroundHash===profile.groundLattice?.geometryHash&&row.sourceProfileHash===profile.groundLattice?.profileGeometryHash,'Stale retaining ground binding');
  assert(row.sourceVertices?.length>0&&row.sourceVertices.length%3===0&&row.vertices?.length===row.sourceVertices.length*2&&row.sourceTriangleIds?.length===row.sourceVertices.length/3&&row.indices?.length===row.sourceTriangleIds.length*24,'Incomplete retaining panel geometry');
  assert(new Set(row.sourceTriangleIds).size===row.sourceTriangleIds.length&&row.sourceTriangleIds.every(i=>Number.isInteger(i)&&i>=0),'Invalid/duplicate retaining triangle IDs');
  for(let i=0;i<row.sourceTriangleIds.length;i++)for(let j=0;j<24;j++)assert.equal(row.indices[i*24+j],i*6+FACES[j],'Unclosed retaining panel indices');
  for(const v of row.vertices)assert(['x','z','h'].every(k=>Number.isFinite(v[k]))&&Math.abs(v.x)<=profile.width/2+.0001&&Math.abs(v.z)<=profile.depth/2+.0001,'Retaining volume leaves owner');
  assert.equal(row.geometryHash,retainingGeometryHash(row),'Stale retaining mesh hash');
 }
 return rows;
}
function assertBoundaryWallFootings(profile){
 const rows=profile.boundaryWallFootings??[];assert(Array.isArray(rows),'Malformed native boundary wall concrete plans');if(!rows.length)return rows;
 if(profile.zoneId==='z_14_03'){assert.equal(profile.locationId,'secondHaven');assert.equal(sha(JSON.stringify(rows)),'86014d7a68feccc15336543b7656898e4d6808ad933d333eb980f5bcf1ab80fc','Unknown second haven native boundary wall concrete plan');return rows;}
 if(profile.zoneId==='z_08_13'){assert.equal(profile.locationId,'sluiceCity');assert.equal(sha(JSON.stringify(rows)),'7d156483fcd98a049f38bd61a6e773e3c84758841b1b7f2a6d73da91ddf41826','Unknown sluice native boundary wall concrete plan');return rows;}
 assert.equal(profile.zoneId,'z_10_07');assert.equal(profile.locationId,'settlement');assert.equal(sha(JSON.stringify(rows)),'ea631f350c56032b00405e545f165c0aff6ea40b3bbba2408ecd9c2171ed173f','Unknown finite native boundary wall concrete plans');return rows;
}
function retainingPhysicalManifest(catalog){
 assert(catalog&&Array.isArray(catalog.profiles),'Missing physical catalogue');
 const ids=new Set(),profiles=[];
 for(const p of catalog.profiles){assert(!ids.has(p.zoneId),'Duplicate physical catalogue owner');ids.add(p.zoneId);const meshes=assertRetainingMeshes(p),dry=require('./sector-dry-road-physical-bindings').assertDryRoadRetainingMeshes(p);const wallFootings=assertBoundaryWallFootings(p);if(meshes.length||dry.length||wallFootings.length)profiles.push({zoneId:p.zoneId,...(wallFootings.length?{boundaryWallFootings:wallFootings}:{}),meshes:meshes.slice().sort((a,b)=>a.id.localeCompare(b.id)).map(m=>({id:m.id,geometryHash:m.geometryHash})),...(dry.length?{dryRoadMeshes:dry.map(m=>({id:m.id,geometryHash:m.geometryHash}))}:{})});}
 profiles.sort((a,b)=>a.zoneId.localeCompare(b.zoneId));
 return {schema:'roa.retainingPhysicalGeometry.v1',profiles};
}
function retainingPhysicalGeometrySHA256(catalog){return sha(JSON.stringify(retainingPhysicalManifest(catalog)));}
module.exports={SCHEMA,assertBoundaryWallFootings,retainingGeometryHash,assertRetainingMeshes,retainingPhysicalManifest,retainingPhysicalGeometrySHA256};
