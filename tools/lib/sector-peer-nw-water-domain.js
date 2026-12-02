'use strict';
// Whole owner-domain proof, using the actual S water/frame API. This is an
// exact empty-domain case, not a point-sampling substitute for wet constraints.
const assert=require('node:assert/strict'),crypto=require('node:crypto'),fs=require('node:fs'),path=require('node:path');
function fileHash(file){const fd=fs.openSync(file,'r'),chunk=Buffer.allocUnsafe(1048576),h=crypto.createHash('sha256');try{for(;;){const n=fs.readSync(fd,chunk,0,chunk.length,null);if(!n)break;h.update(chunk.subarray(0,n));}}finally{fs.closeSync(fd);}return h.digest('hex');}
const digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const KEYS=['waterVertices','waterIndices','waterEdges','hydroCuts'];
function segmentHitsBox(a,b,r){let lo=0,hi=1;for(const k of ['x','z']){const d=b[k]-a[k],mn=r['min'+k.toUpperCase()],mx=r['max'+k.toUpperCase()];if(d===0){if(a[k]<mn||a[k]>mx)return false;continue;}let u=(mn-a[k])/d,v=(mx-a[k])/d;if(u>v)[u,v]=[v,u];lo=Math.max(lo,u);hi=Math.min(hi,v);if(lo>hi)return false;}return true;}
function validateNoWetDomain({profiles,originalProfiles,surface,repoRoot}){
 assert(path.isAbsolute(repoRoot),'Actual repository root is required');const SURFACE=path.resolve(repoRoot,'src/server/sector-surface.js');assert(profiles.length===3&&new Set(profiles.map(p=>p.zoneId)).size===3);const actual=require(SURFACE);assert(surface.waterAt===actual.waterAt&&surface.mapPoint===actual.mapPoint,'Use the actual installed water and frame functions');const owners=[];
 for(const p of profiles){const old=originalProfiles.find(q=>q.zoneId===p.zoneId);assert(old,'Literal original owner water source is required');for(const k of KEYS)assert.deepEqual(p[k]||[],old[k]||[],'Original water geometry/source changed '+p.zoneId+'/'+k);assert.equal((p.waterIndices||[]).length,0,'Actual wet triangle volume requires finite overlay rows');assert.equal((p.waterVertices||[]).length,0,'Unindexed water vertices require producer classification');
  const corners=[{x:-p.width/2,z:-p.depth/2},{x:p.width/2,z:p.depth/2}],mapped=corners.map(q=>surface.mapPoint(p,q.x,q.z));assert.equal(mapped[0].x,p.mapMinX);assert.equal(mapped[0].y,p.mapMinY+p.mapSpan);assert.equal(mapped[1].x,p.mapMinX+p.mapSpan);assert.equal(mapped[1].y,p.mapMinY);
  // isWaterAt's exact edge test is distance<=1e-5 in OWNER-local units.
  const box={minX:-p.width/2-1e-5,maxX:p.width/2+1e-5,minZ:-p.depth/2-1e-5,maxZ:p.depth/2+1e-5};let edges=0;
  for(const e of p.waterEdges||[]){assert([e.a,e.b].every(v=>['x','z','h'].every(k=>Number.isFinite(v[k]))));assert(!segmentHitsBox(e.a,e.b,box),'Actual river edge intersects the owner domain: full wet-volume provider required');const x=(e.a.x+e.b.x)/2,z=(e.a.z+e.b.z)/2,w=surface.waterAt(p,x,z);assert(Number.isFinite(w.distance)&&w.distance<=1e-8,'Water edge coordinates do not match the actual owner-local water API');edges++;}
  for(const c of p.hydroCuts||[]){assert(['minX','maxX','minY','maxY','blend'].every(k=>Number.isFinite(c[k]))&&c.blend>=0);assert(c.maxX+c.blend<p.mapMinX||c.minX-c.blend>p.mapMinX+p.mapSpan||c.maxY+c.blend<p.mapMinY||c.minY-c.blend>p.mapMinY+p.mapSpan,'Actual map-space hydroCut intersects owner: full water-volume provider required');}
  owners.push({zoneId:p.zoneId,frame:{width:p.width,depth:p.depth,mapMinX:p.mapMinX,mapMinY:p.mapMinY,mapSpan:p.mapSpan},originalAndCurrentWaterSHA256:digest(KEYS.map(k=>[k,p[k]||[]])),waterTriangles:0,waterVertices:0,sourceEdges:edges,allSourceEdgesDisjointFromClosedOwnerDomain:true,hydroCuts:(p.hydroCuts||[]).length});
 }
 return{schema:'roa.peerNWExactEmptyWetDomain.v606',kind:'water.preservedActualVolume',linearRows:0,actualSourceWaterAPI:{file:SURFACE,SHA256:fileHash(SURFACE)},owners,method:'Original water fields byte-semantic exact; actual S.mapPoint corner identity and S.waterAt edge-local units; exact segment/expanded-owner intersection and complete map-space hydroCut exclusion',onlyOwnerInteriorSoilChangesSupported:true,nativeAccepted:false};
}
module.exports={segmentHitsBox,validateNoWetDomain};
