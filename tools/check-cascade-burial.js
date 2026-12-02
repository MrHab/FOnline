'use strict';
const fs=require('node:fs'),assert=require('node:assert/strict');
const P=require('./lib/cascade-trunk-plan'),S=require('../src/server/sector-surface'),{utilityBlockers}=require('../src/server/sector-utilities');
const c=JSON.parse(fs.readFileSync('data/kromka/sector-surfaces.json')),plan=JSON.parse(fs.readFileSync('data/kromka/cascade-trunk-burial.json'));
assert.equal(fs.readFileSync('unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json','utf8'),fs.readFileSync('data/kromka/sector-surfaces.json','utf8'));
assert.equal(plan.rows.length,9);let points=0,terminals=0;
for(const row of plan.rows){
  const p=c.profiles.find(p=>p.zoneId===row.zoneId),r=p.processPipes.find(r=>r.id===row.id);assert.equal(P.digest(r),row.resultSHA256);assert.equal(r.supports.length,0);
  for(let i=0;i<r.points.length;i++){
    const q=r.points[i],ground=S.groundHeight(p,c.relief,q.x,q.z);
    if(q.h+r.halfWidth>ground-1.1998){
      assert(i===0||i===r.points.length-1,'Only terminal may emerge '+row.zoneId+'/'+row.id+'/'+i);
      const next=r.points[i===0?1:i-1];assert(Math.hypot(q.x-next.x,q.z-next.z)<.001,'Terminal must descend vertically');assert(next.h+r.halfWidth<=ground-1.1998);terminals++;
    }else points++;
  }
  const bodies=utilityBlockers(p,c.relief).filter(b=>b.objectId===r.id);
  for(const body of bodies){
    const endpoints=[r.points[0],r.points.at(-1)];
    assert(endpoints.some(q=>Math.hypot(body.x-q.x,body.z-q.z)<.001),'Underground trunk still blocks walking');
    assert(Math.abs(body.halfX-r.halfWidth)<.001&&Math.abs(body.halfZ-r.halfWidth)<.001,'Surface riser collision exceeds actual diameter');
  }
  const isolated={profiles:[{zoneId:p.zoneId,processPipes:[structuredClone(r)]}]},single={...plan,rows:[row]};P.apply(isolated,single);assert.equal(P.digest(isolated.profiles[0].processPipes[0]),row.resultSHA256);
  isolated.profiles[0].processPipes[0].halfWidth+=.01;assert.throws(()=>P.apply(isolated,single),/source changed/);
}
assert.equal(terminals,4);console.log(JSON.stringify({pass:true,buriedSlices:plan.rows.length,buriedStations:points,retainedTerminalRisers:terminals,authority:'only surface risers block movement'}));
