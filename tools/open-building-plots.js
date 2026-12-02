#!/usr/bin/env node
'use strict';
// Deterministic authored-data repair; it never generates terrain or touches Unity.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const { plotFenceId, withoutPlotFences, edgeBoardOffset } = require('../src/server/city-open-plots');
const cities = ['settlement', 'caravanCamp', 'scrapTown', 'relayStation', 'sluiceCity', 'secondHaven'];
const root = path.resolve(__dirname, '..');
const work = 'D:/FOnline-work-runtime/open-building-plots';
const hash = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const clone = value => structuredClone(value);
const round = n => Math.round(n * 1e6) / 1e6;
const rect = (x,z,hx,hz) => ({minX:x-hx,maxX:x+hx,minZ:z-hz,maxZ:z+hz});
const overlap = (a,b) => a.minX < b.maxX-1e-6 && a.maxX > b.minX+1e-6 && a.minZ < b.maxZ-1e-6 && a.maxZ > b.minZ+1e-6;
function segmentHits(box,a,b,pad) {
  const dx=b.x-a.x,dz=b.z-a.z; let lo=0,hi=1;
  for(const [p,q] of [[-dx,a.x-box.minX+pad],[dx,box.maxX+pad-a.x],[-dz,a.z-box.minZ+pad],[dz,box.maxZ+pad-a.z]]) {
    if(Math.abs(p)<1e-10){if(q<0)return false;}else{const t=q/p;if(p<0)lo=Math.max(lo,t);else hi=Math.min(hi,t);}
  }return lo<=hi&&lo<=1&&hi>=0;
}
function distance(p,a,b) {const dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((p.x-a.x)*dx+(p.z-a.z)*dz)/(dx*dx+dz*dz||1)));return Math.hypot(p.x-a.x-t*dx,p.z-a.z-t*dz);}
function segments(rows,widthKey='halfWidth') {return rows.flatMap(r=>{const p=r.points?.length?r.points:[r.a,r.b];return p?.[0]&&p?.[1]?p.slice(1).map((b,i)=>({a:p[i],b,pad:Number(r[widthKey])||0,id:r.id})):[];});}
function boardBounds(row) {
  const c=Math.cos(row.rotation?.y||0),s=Math.sin(row.rotation?.y||0),sx=row.scale?.x||1,sz=row.scale?.z||1,points=[];
  for(const p of row.collisionParts||[])for(const dx of [-1,1])for(const dz of [-1,1]){let x=((p.center?.x||0)+dx*p.size.x/2)*sx,z=((p.center?.z||0)+dz*p.size.z/2)*sz;points.push({x:row.position.x+c*x+s*z,z:row.position.z-s*x+c*z});}
  if(!points.length)return rect(row.position.x,row.position.z,row.footprint.x/2,row.footprint.z/2);
  return {minX:Math.min(...points.map(p=>p.x)),maxX:Math.max(...points.map(p=>p.x)),minZ:Math.min(...points.map(p=>p.z)),maxZ:Math.max(...points.map(p=>p.z))};
}
function planCity(source,profile,infrastructure) {
  const result=clone(source),known=new Set(source.cityPlan.plots.map(p=>p.id));
  const removed=source.objects.filter(o=>plotFenceId(o));for(const o of removed)assert(known.has(plotFenceId(o)), 'Unknown fenced parcel '+o.id);
  result.objects=withoutPlotFences(result.objects);const ids=new Set(removed.map(o=>o.id));
  if(result.surfaceSource?.objectOrder)result.surfaceSource.objectOrder=result.surfaceSource.objectOrder.filter(id=>!ids.has(id));
  const roads=segments((profile.roads||[]).filter(r=>!r.blocked&&['road','track'].includes(r.type)));
  const walks=(infrastructure?.pedestrianRoutes||[]).filter(r=>r.surface!=='existing-ground').flatMap(r=>segments((r.segments||[r]).map(s=>({...s,halfWidth:(s.width||r.width)/2,id:r.id}))));
  const changes=[];
  for(const plot of source.cityPlan.plots) {
    const floor=source.objects.find(o=>o.id===plot.id+'_ground'),old=source.objects.find(o=>o.id===plot.id+'_board');assert(floor&&old,'Missing plot floor/board '+plot.id);
    const board=result.objects.find(o=>o.id===old.id),hx=floor.footprint.x/2,hz=floor.footprint.z/2,parcel=rect(floor.position.x,floor.position.z,hx,hz);
    const nativeWidth=Math.max(...old.collisionParts.map(p=>Math.abs(p.center?.x||0)+p.size.x/2))*2*(old.scale?.x||1);
    const nativeDepth=Math.max(...old.collisionParts.map(p=>Math.abs(p.center?.z||0)+p.size.z/2))*2*(old.scale?.z||1);
    const candidates=[];
    for(const face of [{dx:0,dz:-1},{dx:-1,dz:0},{dx:0,dz:1},{dx:1,dz:0}])for(const side of [1,-1]) {
      const offset=edgeBoardOffset(hx,hz,nativeWidth,nativeDepth,face),normal=face.dx?offset.x:offset.z,tangent=(face.dx?offset.z:offset.x)*side;
      const next=clone(old);next.position.x=round(floor.position.x+(face.dx?normal:tangent));next.position.z=round(floor.position.z+(face.dx?tangent:normal));next.rotation.y=face.dx?Math.PI/2:0;
      const bounds=boardBounds(next),approach=rect(next.position.x+face.dx*.9,next.position.z+face.dz*.9,.5,.5);
      if(bounds.minX<parcel.minX+.3||bounds.maxX>parcel.maxX-.3||bounds.minZ<parcel.minZ+.3||bounds.maxZ>parcel.maxZ-.3)continue;
      if([...roads,...walks].some(s=>segmentHits(bounds,s.a,s.b,s.pad+.15)||segmentHits(approach,s.a,s.b,s.pad+.15)))continue;
      const other=source.objects.filter(o=>o.id!==old.id&&!o.id.startsWith(plot.id+'_')&&o.collision==='solid'&&!plotFenceId(o)&&o.urbanPlacement?.active!==false&&o.footprint).map(o=>rect(o.position.x,o.position.z,o.footprint.x/2,o.footprint.z/2));
      if(other.some(b=>overlap(bounds,b)||overlap(approach,b)))continue;
      const edge={x:floor.position.x+face.dx*hx,z:floor.position.z+face.dz*hz};
      const roadDistance=Math.min(...roads.map(s=>distance(edge,s.a,s.b)-s.pad));
      candidates.push({next,bounds,approach,face,score:roadDistance+Math.hypot(next.position.x-old.position.x,next.position.z-old.position.z)*.01});
    }
    assert(candidates.length,source.id+'/'+plot.id+' has no clear native-size edge board position');candidates.sort((a,b)=>a.score-b.score);const choice=candidates[0];
    board.position=choice.next.position;board.rotation=choice.next.rotation;const b=choice.bounds;board.footprint={x:round(b.maxX-b.minX),z:round(b.maxZ-b.minZ)};
    if(board.surfaceSourcePosition){board.surfaceSourcePosition.x=board.position.x;board.surfaceSourcePosition.z=board.position.z;}
    changes.push({id:board.id,plotId:plot.id,from:clone(old.position),to:clone(board.position),rotation:clone(board.rotation),footprint:board.footprint,collisionParts:clone(board.collisionParts),nativeScale:clone(board.scale),bounds:choice.bounds,approach:choice.approach,face:choice.face,parcelBounds:parcel});
  }
  assert.deepEqual(result.cityPlan,source.cityPlan,'Plot identity/ownership plan changed');
  for(const o of source.objects)if(!ids.has(o.id)&&o.interactive?.kind!=='plotBoard')assert.deepEqual(result.objects.find(r=>r.id===o.id),o,'Unrelated authored row changed '+o.id);
  for(const b of changes){const old=source.objects.find(o=>o.id===b.id),now=result.objects.find(o=>o.id===b.id);assert.deepEqual(now.interactive,old.interactive);assert.deepEqual(now.scale,old.scale);assert.deepEqual(now.collisionParts,old.collisionParts);assert.equal(now.position.y,old.position.y);}
  return {definition:result,receipt:{cityId:source.id,sourceSHA256:hash(source),resultSHA256:hash(result),removedIds:removed.map(o=>o.id),boards:changes,cityPlanUnchanged:true,otherRowsUnchanged:true}};
}
function main() {
  const profiles=JSON.parse(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json'))).profiles;
  const infrastructure=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/stvor-infrastructure-layout.json')));
  const plans=cities.map(id=>{const file=path.join(root,'data/locations/'+id+'.json'),source=JSON.parse(fs.readFileSync(file));return {file,source,...planCity(source,profiles.find(p=>p.locationId===id),id==='sluiceCity'?infrastructure:null)};});
  const apply=process.argv.includes('--apply');fs.mkdirSync(work,{recursive:true});
  if(apply)for(const p of plans){const before=path.join(work,p.source.id+'.before.json');assert(!fs.existsSync(before),'Existing repair backup: refuse to overwrite '+before);fs.copyFileSync(p.file,before);}
  if(apply)for(const p of plans)fs.writeFileSync(p.file,JSON.stringify(p.definition,null,2)+'\n');
  const receipt={schema:'roa.openBuildingPlots.v1',status:apply?'AUTHORED_DATA_APPLIED_UNITY_PENDING':'PLANNED_NOT_APPLIED',cities:plans.map(p=>p.receipt),plots:plans.reduce((s,p)=>s+p.receipt.boards.length,0),removed:plans.reduce((s,p)=>s+p.receipt.removedIds.length,0)};
  fs.writeFileSync(path.join(work,apply?'receipt.json':'preflight.json'),JSON.stringify(receipt,null,2)+'\n');console.log(JSON.stringify({status:receipt.status,cities:plans.length,plots:receipt.plots,removed:receipt.removed}));
}
if(require.main===module)main();
module.exports={planCity,boardBounds,segmentHits};
