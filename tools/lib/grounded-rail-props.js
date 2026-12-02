'use strict';
// Finite prop/interaction repair for the published western freight formation.
// All geometry, station controls, native dimensions and soil remain unchanged.
const assert=require('node:assert/strict');
const S=require('../../src/server/sector-surface');
const {createLocationCollision,circleBlockerPenalty}=require('../../src/server/location-collision');
const {placementRadius,routeDistance}=require('./sector-placement');
const {planFunctional}=require('./sector-functional');
const {locationObjectBlockers}=createLocationCollision({tile:2});
const round=n=>+n.toFixed(5),clone=v=>structuredClone(v);
function position(p,o){const q=p.placements.find(q=>q.id===o.id);return {...(o.surfaceSourcePosition||o.position),...(q&&!q.remove?{x:q.x,z:q.z}:{} )};}
function railGap(p,x,z){let d=Infinity;for(const r of p.railInfrastructure||[])for(let i=1;i<r.points.length;i++)d=Math.min(d,S.segmentDistance(x,z,r.points[i-1],r.points[i]).distance-r.halfWidth);return d;}
function apply(catalog,plan){
  const repair=plan.propRepair;if(!repair)return;
  assert.equal(repair.schema,'roa.groundedRailPropRepair.v1');
  for(const row of repair.rows){const p=catalog.profiles.find(p=>p.zoneId===row.zoneId);assert(p&&plan.rows.some(q=>q.zoneId===p.zoneId));
    for(const q of row.placements){const i=p.placements.findIndex(v=>v.id===q.id);if(i<0)p.placements.push(clone(q));else p.placements[i]={...p.placements[i],...clone(q)};}
    for(const q of row.interactionApproaches){const i=p.interactionApproaches.findIndex(v=>v.id===q.id);assert(i>=0);p.interactionApproaches[i]=clone(q);}
  }
}
function prepare(catalog,plan,definitionOf){
  assert(!plan.propRepair,'Prop repair already authored');const rows=[],proof={moved:[],interactionPaths:[]};
  for(const source of plan.rows){const p=catalog.profiles.find(p=>p.zoneId===source.zoneId),definition=definitionOf(p.zoneId),moves=[];
    const ids=source.placementOverrides.filter(q=>q.remove).map(q=>q.id);
    const occupancy=definition.objects.filter(o=>!ids.includes(o.id)&&!p.placements.some(q=>q.id===o.id&&q.remove)).flatMap(o=>locationObjectBlockers({...o,position:position(p,o)}));
    for(const id of ids){const o=definition.objects.find(o=>o.id===id);assert(o&&!o.entity&&!o.resourceType&&!o.resource&&!o.interactive,'Only decorative rail conflict may move');
      const origin=position(p,o),radius=Math.max(placementRadius(o),...locationObjectBlockers({...o,position:{x:0,z:0}}).map(b=>Math.hypot(b.x,b.z)+Math.hypot(b.halfX,b.halfZ))),safeRadius=Math.max(.8,radius);
      let target=null;
      for(let ring=6;ring<=100&&!target;ring+=2)for(let i=0;i<48;i++){
        const x=round(origin.x+ring*Math.cos(i*Math.PI/24)),z=round(origin.z+ring*Math.sin(i*Math.PI/24));
        if(Math.abs(x)+safeRadius>154||Math.abs(z)+safeRadius>154||railGap(p,x,z)<safeRadius+2||routeDistance(p,x,z)<safeRadius+1.5||S.isWaterAt(p,x,z,safeRadius+1,catalog.relief))continue;
        if(p.foundations.some(f=>S.foundationDistance(f,x,z)<safeRadius+1))continue;
        if(occupancy.some(b=>circleBlockerPenalty(x,z,safeRadius+.4,b)>1e-6))continue;
        const y=S.outdoorGroundHeight(p,catalog.relief,x,z),spread=Math.max(...[0,1,2,3].map(k=>Math.abs(S.outdoorGroundHeight(p,catalog.relief,x+safeRadius*Math.cos(k*Math.PI/2),z+safeRadius*Math.sin(k*Math.PI/2))-y)));
        if(spread>Math.max(.35,safeRadius*.3))continue;
        target={id,x,z,y:round(y)};break;
      }
      assert(target,'No safe prop position '+p.zoneId+'/'+id);const q={id,x:target.x,z:target.z,remove:false};moves.push(q);
      const index=p.placements.findIndex(v=>v.id===id);p.placements[index]=q;
      const planned=source.placementOverrides.find(v=>v.id===id);Object.assign(planned,q);
      occupancy.push(...locationObjectBlockers({...o,position:target}));
      proof.moved.push({zoneId:p.zoneId,id,before:clone(o),after:target,railEdgeClearance:railGap(p,target.x,target.z)-safeRadius,roadEdgeClearance:routeDistance(p,target.x,target.z)-safeRadius,scaleUnchanged:true});
    }
    if(moves.length)rows.push({zoneId:p.zoneId,placements:moves,interactionApproaches:[]});
  }
  const p=catalog.profiles.find(p=>p.zoneId==='z_02_12'),definition=definitionOf(p.zoneId),resource=definition.objects.find(o=>o.id==='s60_w3');assert(resource.resourceType==='wood');
  const focused=clone(definition);focused.containers=[];focused.transitions=[];focused.anomalyFields=[];focused.zone={};
  for(const o of focused.objects)if(o.id!=='s60_w3'){delete o.resourceType;delete o.resource;delete o.interactive;assert(o.entity?.kind!=='npc','Scoped resource approach has NPC body contract');}
  const temp=clone(p),paths=[];planFunctional(temp,catalog.relief,focused,{interactionPaths:paths});
  const approach=temp.interactionApproaches.find(q=>q.id==='s60_w3');assert(approach);const target=position(p,resource);
  assert.equal(approach.target.x,target.x);assert.equal(approach.target.z,target.z);assert(Math.hypot(approach.x-target.x,approach.z-target.z)<=3.2);
  let row=rows.find(r=>r.zoneId===p.zoneId);if(!row){row={zoneId:p.zoneId,placements:[],interactionApproaches:[]};rows.push(row);}row.interactionApproaches.push(approach);proof.interactionPaths=paths;
  plan.propRepair={schema:'roa.groundedRailPropRepair.v1',rows};apply(catalog,plan);return proof;
}
module.exports={prepare,apply,position,railGap};
