'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const SCHEMA='roa.retainedBridgeEarthwork.v2';
const canonical=v=>v===null||typeof v!=='object'?JSON.stringify(v):Array.isArray(v)?'['+v.map(canonical).join(',')+']':'{'+Object.keys(v).filter(k=>v[k]!==undefined).sort().map(k=>JSON.stringify(k)+':'+canonical(v[k])).join(',')+'}';
const hash=s=>crypto.createHash('sha256').update(s).digest('hex');
const hex=s=>typeof s==='string'&&/^[0-9a-f]{64}$/.test(s);
const keys=(v,names)=>v&&typeof v==='object'&&!Array.isArray(v)&&Object.keys(v).sort().join(',')===names.slice().sort().join(',');
function validateGeometry(g){
 assert(keys(g,['dryRoadProtectionEnvelopes','halfWidth','height','points','style']),'Unknown retained soil geometry field');
 assert(g&&['dam','sluice'].includes(g.style),'Retained soil must be an explicit existing dam/sluice earthwork');
 assert(Number.isFinite(g.halfWidth)&&g.halfWidth>0&&g.halfWidth<=32&&Number.isFinite(g.height));
 assert(Array.isArray(g.points)&&g.points.length>=2&&g.points.length<=10000);
 for(let j=0;j<g.points.length;j++){const p=g.points[j];assert(keys(p,['x','z','h'])&&['x','z','h'].every(k=>Number.isFinite(p[k])));if(j)assert(Math.hypot(p.x-g.points[j-1].x,p.z-g.points[j-1].z)>1e-8,'Degenerate retained earthwork source segment');}
 assert(Array.isArray(g.dryRoadProtectionEnvelopes)&&g.dryRoadProtectionEnvelopes.length>0&&g.dryRoadProtectionEnvelopes.length<=128,'Explicit original dry approach geometry is mandatory');
 const ids=new Set();for(const r of g.dryRoadProtectionEnvelopes){assert(keys(r,['id','halfWidth','blend','margin','points']));assert(typeof r.id==='string'&&r.id&&!ids.has(r.id));ids.add(r.id);assert([r.halfWidth,r.blend,r.margin].every(Number.isFinite)&&r.halfWidth>0&&r.blend>0&&r.margin>0);assert(Array.isArray(r.points)&&r.points.length>=2&&r.points.length<=10000&&r.points.every(p=>keys(p,['x','z'])&&Number.isFinite(p.x)&&Number.isFinite(p.z)));for(let i=1;i<r.points.length;i++)assert(Math.hypot(r.points[i].x-r.points[i-1].x,r.points[i].z-r.points[i-1].z)>1e-8,'Degenerate retained dry approach segment');}
 return g;
}
const cache=new WeakMap();
function freeze(v){if(v&&typeof v==='object'&&!Object.isFrozen(v)){for(const c of Object.values(v))freeze(c);Object.freeze(v);}return v;}
const FRAME_KEYS=['zoneId','width','depth','mapMinX','mapMinY','mapSpan','gain','datum'];
function frame(profile){const f=Object.fromEntries(FRAME_KEYS.map(k=>[k,profile[k]]));assert(typeof f.zoneId==='string'&&f.zoneId&&FRAME_KEYS.slice(1).every(k=>Number.isFinite(f[k]))&&f.width>0&&f.depth>0&&f.mapSpan>0&&f.gain>0,'Invalid retained source frame');return f;}
function boundFrame(e,profile){assert(profile,'Retained source profile frame required');const f=frame(profile);assert.equal(e.canonicalSourceFrameJSON,canonical(f),'Retained earthwork source frame changed');assert.equal(hash(e.canonicalSourceFrameJSON),e.sourceFrameSHA256,'Retained frame bytes changed');return f;}
function soilBridge(bridge,profile){
 const e=bridge.retainedEarthwork;if(e===undefined)return bridge;
 assert(e&&typeof e==='object'&&!Array.isArray(e),'Explicit null/malformed retained earthwork');
 assert(Object.keys(e).sort().join(',')==='canonicalGeometryJSON,canonicalSourceFrameJSON,crossingId,geometry,geometrySHA256,id,purpose,schema,sourceFrameSHA256,sourceProofSHA256','Unknown retained earthwork descriptor field');
 assert(e.schema===SCHEMA&&e.crossingId===bridge.id&&typeof e.id==='string'&&e.id&&typeof e.purpose==='string'&&e.purpose.trim().length>=16,'Invalid retained earthwork identity');
 assert(hex(e.geometrySHA256)&&hex(e.sourceProofSHA256)&&hex(e.sourceFrameSHA256),'Unbound retained soil source');
 boundFrame(e,profile);let prior=cache.get(e);if(prior){assert.equal(canonical(e),prior.sourceCanonical,'Retained source mutated after canonical binding');return prior.result;}
 const g=validateGeometry(e.geometry);assert.equal(e.canonicalGeometryJSON,canonical(g),'Retained earthwork canonical geometry changed');assert.equal(hash(e.canonicalGeometryJSON),e.geometrySHA256,'Retained earthwork geometry hash changed');
 // Freeze an isolated canonical clone: callers keep ownership of their source
 // objects; any later mutation is rejected rather than silently cached.
 const copy=structuredClone(g),result=freeze({id:bridge.id,type:'bridge',style:copy.style,points:copy.points,a:copy.points[0],b:copy.points.at(-1),height:copy.height,halfWidth:copy.halfWidth,dryRoadProtectionEnvelopes:copy.dryRoadProtectionEnvelopes});cache.set(e,{sourceCanonical:canonical(e),result});return result;
}
module.exports={SCHEMA,canonical,hash,validateGeometry,frame,boundFrame,soilBridge};
