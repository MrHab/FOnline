'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {utilityBlockers}=require('../src/server/sector-utilities');
const {circleBlockerPenalty}=require('../src/server/location-collision');
const {groundHeight,waterAt}=require('../src/server/sector-surface');
const data=JSON.parse(fs.readFileSync(process.env.ROA_SURFACE_INPUT||path.resolve(__dirname,'../data/kromka/sector-surfaces.json'),'utf8'));
let segments=0,supports=0,barriers=0,openTunnelMouths=0,terminalBuffers=0,terminalPlan=null;
if(data.straightEasternRail)terminalPlan=JSON.parse(fs.readFileSync(process.env.ROA_EAST_RAIL_PLAN||path.resolve(__dirname,'../data/kromka/straight-eastern-rail.json'),'utf8'));
const services=new Set();
for(const p of data.profiles) {
  if(p.legacyDam&&p.railInfrastructure?.length) {
    // A bridge carries its deck above water without turning the riverbed
    // into a solid earth embankment. Sample the actual authored crossing.
    for(const x of [-115,-110,-105,-100,-95]) {
      const water=waterAt(p,x,-106),natural=groundHeight(p,data.relief,x,-106,false,null,false);
      assert.ok(water.inside&&natural<water.height-.5,'Outpost17 crossing has no submerged riverbed');
      assert.ok(Math.abs(groundHeight(p,data.relief,x,-106)-natural)<.001,'rail grading fills the Outpost17 riverbed');
      assert.ok(groundHeight(p,data.relief,x,-106,true)>water.height+.2,'Outpost17 bridge deck is below water');
    }
  }
  const blockers=new Map(utilityBlockers(p,data.relief).map(b=>[b.id,b]));
  for(const r of p.railInfrastructure||[])for(let i=1;i<r.points.length;i++) {
    const a=r.points[i-1],b=r.points[i],length=Math.hypot(b.worldX-a.worldX,b.worldY-a.worldY)*16;
    if(length>1e-6)assert.ok(Math.abs(b.worldHeight-a.worldHeight)*160/length<=.04001,p.zoneId+' freight grade exceeds 4%');
    segments++;
  }
  for(const s of p.railSupports||[]) {
    assert.ok(s.g<s.h,p.zoneId+' pier has no physical depth');
    const shape=blockers.get(s.id);assert.ok(shape,p.zoneId+' pier absent from authority');
    assert.equal(shape.halfX,s.halfLength);assert.equal(shape.halfZ,s.halfWidth);
    assert.ok(circleBlockerPenalty(s.x,s.z,.4,shape)>0);supports++;
  }
  for(const g of p.railBarriers||[]) {
    if(g.kind==='tunnel'){assert.equal(blockers.has(g.id),false,'Open tunnel mouth is still a service gate');openTunnelMouths++;continue;}
    const shape=blockers.get(g.id);assert.ok(shape,p.zoneId+' service gate absent from authority');
    if(g.kind==='terminal'){
      if(!terminalPlan)terminalPlan=JSON.parse(fs.readFileSync(process.env.ROA_EAST_RAIL_PLAN||path.resolve(__dirname,'../data/kromka/straight-eastern-rail.json'),'utf8'));
      const producer=require('./lib/straight-eastern-rail'),terminal=terminalPlan.terminal,buffer=terminal?.buffer;
      assert(buffer,'Terminal barrier requires the published finite freight terminal');
      assert.equal(data.straightEasternRail?.planSHA256,producer.digest(terminalPlan),'Terminal plan differs from published railway authority');
      assert.equal(p.zoneId,buffer.ownerZoneId,'Terminal stop is in an unreviewed owner');assert.equal(g.id,buffer.id,'Unreviewed terminal barrier');assert.equal(g.globalId,terminalPlan.componentId);assert.equal(Boolean(g.foreign),false,'Terminal stop must be wholly owned');
      const expected=terminalPlan.rows.find(row=>row.zoneId===p.zoneId)?.railBarriers?.filter(row=>row.id===g.id);assert.equal(expected?.length,1,'Terminal stop missing or duplicated in source plan');assert.deepEqual(g,expected[0],'Terminal physical source differs from the reviewed plan');
      const x=(buffer.x-p.mapMinX-p.mapSpan/2)/p.mapSpan*p.width,z=(p.mapMinY+p.mapSpan/2-buffer.y)/p.mapSpan*p.depth,h=(buffer.H160/160-p.datum)*p.gain,forward=terminal.forwardUnitNativeXZ;
      assert(Math.abs(g.x-x)<1e-8&&Math.abs(g.z-z)<1e-8&&Math.abs(g.h-h)<1e-8&&Math.abs(g.g-h)<1e-8,'Terminal stop is displaced from its actual rail endpoint');
      assert(Math.abs(g.rotationY-Math.atan2(forward.z,forward.x))<1e-9,'Terminal stop faces away from its approach');assert(g.height>0&&g.height<=1,'Terminal stop height does not match a rail buffer');
      const endpoints=(p.railInfrastructure||[]).filter(r=>!r.foreign&&r.sourceComponentId===terminalPlan.componentId).map(r=>({r,end:r.points.at(-1),before:r.points.at(-2)})).filter(({end})=>Math.hypot(end.x-x,end.z-z)<1e-7);assert.equal(endpoints.length,1,'Terminal stop has no unique owned rail endpoint');
      const end=endpoints[0].end,before=endpoints[0].before,run=Math.hypot(end.x-before.x,end.z-before.z);assert(run>0&&Math.abs(end.h-h)<1e-8&&Math.abs(end.h-before.h)<1e-8,'Terminal buffer does not end a flat railway');assert((end.x-before.x)/run*forward.x+(end.z-before.z)/run*forward.z>1-1e-9,'Terminal endpoint tangent differs from its buffer');
      const alongX=Math.cos(g.rotationY),alongZ=Math.sin(g.rotationY);
      for(const radius of[.4,1.3])for(const lane of[-1.25,0,1.25]){assert(circleBlockerPenalty(g.x-alongZ*lane,g.z+alongX*lane,radius,shape)>0,'Terminal buffer admits a player or vehicle lane');assert.equal(circleBlockerPenalty(g.x-alongZ*(g.halfWidth+radius+.05),g.z+alongX*(g.halfWidth+radius+.05),radius,shape),0,'Terminal buffer blocks the outside loading-yard detour');}
      terminalBuffers++;continue;
    }
    assert.ok(g.halfWidth>=3.35,p.zoneId+' service gate only covers the gauge');
    const x=Math.cos(g.rotationY),z=Math.sin(g.rotationY);
    for(const radius of [.4,1.3])for(const lane of [-1.25,0,1.25]) {
      assert.ok(circleBlockerPenalty(g.x-z*lane,g.z+x*lane,radius,shape)>0,'gate admits player or vehicle lane');
      assert.equal(circleBlockerPenalty(g.x-z*(g.halfWidth+radius+.05),g.z+x*(g.halfWidth+radius+.05),radius,shape),0,'gate blocks the public outside detour');
    }
    const end=g.id.endsWith('_Start')?'Start':'End';
    assert.ok(p.railInfrastructure.some(r=>(r.spans||[]).some(s=>s.globalId===g.globalId&&(s['portal'+end]||s['service'+end]))),'a gate was invented at a sector edge');
    if(p.legacyDam)assert.ok(Math.hypot(g.x+105,g.z+106)>15,'freight gate closes the public Outpost17 bridge');
    services.add(g.id);barriers++;
  }
}
if(terminalPlan)assert.equal(terminalBuffers,1,'Finite freight terminal requires exactly one owned buffer');
console.log(JSON.stringify({pass:true,segments,supports,localGatePieces:barriers,globalServiceGates:services.size,openTunnelMouths,terminalBuffers}));
