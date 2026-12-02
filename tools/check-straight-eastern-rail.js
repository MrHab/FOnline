'use strict';
const fs=require('node:fs'),assert=require('node:assert/strict');
const P=require('./lib/straight-eastern-rail'),M=require('../src/server/sector-mesh-patches');
const c=JSON.parse(fs.readFileSync(process.env.ROA_SURFACE_INPUT||'data/kromka/sector-surfaces.json'));
const plan=JSON.parse(fs.readFileSync(process.env.ROA_EAST_RAIL_PLAN||'data/kromka/straight-eastern-rail.json'));
let samples=0,maxGroundError=0,maxGrade=0;
for(const row of plan.rows){const p=c.profiles.find(p=>p.zoneId===row.zoneId);assert(p);assert.equal(P.digest(P.fields(p)),row.resultSHA256,'Rail producer output changed '+p.zoneId);
 assert(!(p.railSupports||[]).some(s=>s.alongMetres>plan.cutoff.stationMetres),'Old elevated tail support remains');
 for(const r of p.railInfrastructure||[]){if(r.sourceComponentId==='ore_freight_rail_14')assert(r.points.at(-1).alongMetres<=plan.cutoff.stationMetres+1e-7,'Old U tail remains');
  if(r.sourceComponentId!==P.COMPONENT||r.foreign)continue;
  assert(r.spans.every(s=>['cut','fill','atGrade'].includes(s.kind)),'Replacement is not a ground formation');
  for(let i=1;i<r.points.length;i++){const a=r.points[i-1],b=r.points[i],run=Math.hypot(b.x-a.x,b.z-a.z);if(run<1e-8)continue;maxGrade=Math.max(maxGrade,Math.abs(b.h-a.h)/run);assert(Math.abs(b.h-a.h)/run<=.04001,'New rail grade exceeds4%');
   const dx=(b.x-a.x)/run,dz=(b.z-a.z)/run;
   for(const t of[0,.5,1])for(const lane of[-2.5,0,2.5]){const lx=a.x+(b.x-a.x)*t-dz*lane,lz=a.z+(b.z-a.z)*t+dx*lane;
    const x=p.mapMinX+(lx/p.width+.5)*p.mapSpan,y=p.mapMinY+(.5-lz/p.depth)*p.mapSpan;
    const owner=c.profiles.find(q=>x>=q.mapMinX-1e-8&&x<=q.mapMinX+q.mapSpan+1e-8&&y>=q.mapMinY-1e-8&&y<=q.mapMinY+q.mapSpan+1e-8);assert(owner,'Missing native shoulder owner');
    const ox=((x-owner.mapMinX)/owner.mapSpan-.5)*owner.width,oz=(.5-(y-owner.mapMinY)/owner.mapSpan)*owner.depth;
    const hit=M.sample(owner,ox,oz,()=>{throw Error('Real native lattice required');});assert(hit,'Missing actual native triangle');
    const h=(owner.datum+hit.height/owner.gain-p.datum)*p.gain,error=Math.abs(h-(a.h+(b.h-a.h)*t));maxGroundError=Math.max(maxGroundError,error);
    assert(error<=.3,'Native soil does not support rail formation '+owner.zoneId+' '+error);samples++;
   }
  }
 }
}
assert(samples>100,'No actual replacement formation checked');
const crossings=[];
if(process.env.ROA_EAST_RAIL_BEFORE){
 const before=JSON.parse(fs.readFileSync(process.env.ROA_EAST_RAIL_BEFORE));
 function floor(catalog,p,x,z){const mx=p.mapMinX+(x/p.width+.5)*p.mapSpan,my=p.mapMinY+(.5-z/p.depth)*p.mapSpan;
  const owner=catalog.profiles.find(q=>mx>=q.mapMinX-1e-8&&mx<=q.mapMinX+q.mapSpan+1e-8&&my>=q.mapMinY-1e-8&&my<=q.mapMinY+q.mapSpan+1e-8);assert(owner);
  const hit=M.sample(owner,((mx-owner.mapMinX)/owner.mapSpan-.5)*owner.width,(.5-(my-owner.mapMinY)/owner.mapSpan)*owner.depth,()=>{throw Error('Actual road native triangles required');});assert(hit);
  return(owner.datum+hit.height/owner.gain-p.datum)*p.gain;
 }
 for(const [zone,id]of[['z_14_10','gate_west'],['z_14_09','gate_south'],['z_14_09','gate_east']]){
  const p=c.profiles.find(q=>q.zoneId===zone),old=before.profiles.find(q=>q.zoneId===zone),road=p.roads.find(q=>q.id===id);assert(road);const points=road.points?.length>1?road.points:[road.a,road.b];let maxBefore=0,maxAfter=0,count=0;
  for(const lane of[-2.5,0,2.5])for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i],run=Math.hypot(b.x-a.x,b.z-a.z);if(run<1e-7)continue;const dx=(b.x-a.x)/run,dz=(b.z-a.z)/run,n=Math.ceil(run/.25);let previous=null;
   for(let k=0;k<=n;k++){const x=a.x+(b.x-a.x)*k/n-dz*lane,z=a.z+(b.z-a.z)*k/n+dx*lane;if(Math.abs(x)>p.width/2-.02||Math.abs(z)>p.depth/2-.02){previous=null;continue;}
    const v={old:floor(before,old,x,z),next:floor(c,p,x,z)};if(previous){maxBefore=Math.max(maxBefore,Math.abs(v.old-previous.old)/(run/n));maxAfter=Math.max(maxAfter,Math.abs(v.next-previous.next)/(run/n));count++;}previous=v;
   }
  }
  crossings.push({zoneId:zone,roadId:id,nativeSamples:count,maxBefore,maxAfter});assert(maxAfter<=maxBefore+.002,'Native crossing became steeper '+zone+'/'+id+' '+maxAfter+' > '+maxBefore);
 }
}
console.log(JSON.stringify({status:'PASS',nativeFormationSamples:samples,maxGroundError,maxGrade,crossings,oldUTailRemoved:true,protectedResourceBatch:'HOLD',vehicleEngineeringAccepted:false}));
