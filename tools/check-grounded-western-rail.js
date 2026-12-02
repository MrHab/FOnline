'use strict';
const fs=require('node:fs'),assert=require('node:assert/strict'),M=require('../src/server/sector-mesh-patches');
const c=JSON.parse(fs.readFileSync('data/kromka/sector-surfaces.json')),plan=JSON.parse(fs.readFileSync('data/kromka/grounded-western-rail.json'));let stations=0,maxError=0,unownedOuterSamples=0;
for(const row of plan.rows){
  const p=c.profiles.find(p=>p.zoneId===row.zoneId);assert(!p.railSupports.some(s=>s.globalId==='ore_span_3'));assert(!p.railInfrastructure.some(r=>/^ore_freight_rail_[1-5]$/.test(r.sourceRoadId)));
  for(const r of p.railInfrastructure.filter(r=>r.sourceComponentId==='ore_grounded_west'&&!r.foreign)){
    assert(r.spans.every(s=>['cut','fill','atGrade'].includes(s.kind)),'New western line cannot contain a viaduct/tunnel');
    for(let i=1;i<r.points.length;i++){
      const a=r.points[i-1],b=r.points[i],length=Math.hypot(b.x-a.x,b.z-a.z);if(length<1e-7)continue;assert(Math.abs(b.h-a.h)/length<=.04001);
      const dx=(b.x-a.x)/length,dz=(b.z-a.z)/length;
      for(const lane of[-2.5,0,2.5]){
        let x=(a.x+b.x)/2-dz*lane,z=(a.z+b.z)/2+dx*lane,owner=p;
        if(Math.abs(x)>p.width/2||Math.abs(z)>p.depth/2){const mx=p.mapMinX+(x/p.width+.5)*p.mapSpan,my=p.mapMinY+(.5-z/p.depth)*p.mapSpan;owner=c.profiles.find(q=>mx>=q.mapMinX&&mx<=q.mapMinX+q.mapSpan&&my>=q.mapMinY&&my<=q.mapMinY+q.mapSpan);if(!owner){assert(i===1&&x < -p.width/2&&x>=-p.width/2-2.5,'Missing internal formation owner');unownedOuterSamples++;continue;}x=((mx-owner.mapMinX)/owner.mapSpan-.5)*owner.width;z=(.5-(my-owner.mapMinY)/owner.mapSpan)*owner.depth;}
        const hit=M.sample(owner,x,z,()=>{throw Error('Native lattice required');});assert(hit,'Missing native formation triangle '+owner.zoneId);
        const h=(owner.datum+hit.height/owner.gain-p.datum)*p.gain,error=Math.abs(h-(a.h+b.h)/2);maxError=Math.max(maxError,error);assert(error<=.3,'Rail formation is not on native ground '+p.zoneId);stations++;
      }
    }
  }
}
for(const row of plan.propRepair.rows){const p=c.profiles.find(p=>p.zoneId===row.zoneId),d=JSON.parse(fs.readFileSync('data/zones/authored/'+p.zoneId+'.json'));for(const q of row.placements){const o=d.objects.find(o=>o.id===q.id);assert(o);assert(Math.hypot(o.position.x-q.x,o.position.z-q.z)<.001,'Saved prop position differs');}for(const a of row.interactionApproaches){const o=d.objects.find(o=>o.id===a.id);assert(Math.hypot(o.position.x-a.target.x,o.position.z-a.target.z)<.001);assert(Math.hypot(a.x-a.target.x,a.z-a.target.z)<=3.2);}}
console.log(JSON.stringify({pass:true,nativeFormationStations:stations,unownedOuterSamples,maximumNativeGroundError:maxError,propAndResourceTargets:true}));

