'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const S=require('../../src/server/sector-surface');
const {fragmentLine}=require('./sector-connected-rail-component');
const digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const fields=p=>({roads:p.roads,railInfrastructure:p.railInfrastructure,railSupports:p.railSupports,railBarriers:p.railBarriers,bridges:p.bridges});
function construct(catalog,design) {
  const source=new Map(catalog.profiles.map(p=>[p.zoneId,digest(fields(p))]));
  const end=design.replaceThroughOriginalMetres,origin=end-design.worldStations.at(-1).s,oldIds=new Set(),spanIds=new Set();
  for(const p of catalog.profiles)for(const r of p.railInfrastructure||[])if(r.points.at(-1).alongMetres<=end+1e-5&&r.points[0].alongMetres<end-1e-5){oldIds.add(r.sourceRoadId);for(const s of r.spans)spanIds.add(s.id+'_deck');}
  assert(oldIds.size>=5,'Missing original western freight prefix');
  for(const p of catalog.profiles) {
    p.roads=p.roads.filter(r=>r.type!=='railway'||!oldIds.has(r.id));
    p.railInfrastructure=p.railInfrastructure.filter(r=>!oldIds.has(r.sourceRoadId));
    p.bridges=p.bridges.filter(b=>!spanIds.has(b.id));
    p.railSupports=p.railSupports.filter(s=>s.alongMetres>end+1e-5);
    p.railBarriers=p.railBarriers.filter(s=>s.globalId!=='ore_span_3');
  }
  const natural=(x,y)=>{
    const p=catalog.profiles.find(p=>x>=p.mapMinX-1e-8&&x<=p.mapMinX+p.mapSpan+1e-8&&y>=p.mapMinY-1e-8&&y<=p.mapMinY+p.mapSpan+1e-8);
    assert(p,'Rail leaves playable owner closure');
    const lx=(x-p.mapMinX-p.mapSpan/2)/p.mapSpan*p.width,lz=(p.mapMinY+p.mapSpan/2-y)/p.mapSpan*p.depth;
    assert(!S.isWaterAt(p,lx,lz,3,catalog.relief),'Grounded rail enters water');
    return (p.datum+S.groundHeight(p,catalog.relief,lx,lz,false,null,false)/p.gain)*160;
  };
  const master=design.worldStations.map(q=>({...q,s:q.s+origin,H160:q.H160,kind:q.H160-natural(q.x,q.y)>1?'fill':q.H160-natural(q.x,q.y)<-1?'cut':'atGrade'}));
  const owned=[];
  for(const p of catalog.profiles) {
    let i=0;
    for(const points of fragmentLine(master,p)) {
      const id=p.zoneId+'_ore_grounded_west_'+i++,sourceRoadId='ore_grounded_west_'+(i-1);
      owned.push({owner:p,points,id,sourceRoadId});
      p.roads.push({id:sourceRoadId,type:'railway',halfWidth:2.5,a:{x:(points[0].x-p.mapMinX-10)*16,z:(p.mapMinY+10-points[0].y)*16},b:{x:(points.at(-1).x-p.mapMinX-10)*16,z:(p.mapMinY+10-points.at(-1).y)*16},points:points.map(q=>({x:(q.x-p.mapMinX-10)*16,z:(p.mapMinY+10-q.y)*16}))});
    }
  }
  function add(p,part,foreign) {
    const points=part.points.map(q=>{
      const surfaceH=(natural(q.x,q.y)/160-p.datum)*p.gain,h=(q.H160/160-p.datum)*p.gain;
      assert(Math.abs(h-surfaceH)<8.001,'Ground railway requires excessive earthwork');
      return {x:(q.x-p.mapMinX-10)*16,z:(p.mapMinY+10-q.y)*16,h,surfaceH,kind:q.kind,
        spanId:'ore_grounded_west',worldX:q.x,worldY:q.y,worldHeight:q.H160/160,alongMetres:q.s,
        differenceMetres:h-surfaceH,earthworkHalfWidth:6,earthworkBlend:24};
    });
    const spans=[];
    for(let i=0;i<points.length;i++)if(spans.at(-1)?.kind===points[i].kind)spans.at(-1).toIndex=i;else spans.push({id:part.id+'_span_'+spans.length,globalId:'ore_grounded_west',kind:points[i].kind,fromIndex:i,toIndex:i,portalStart:false,portalEnd:false,serviceStart:false,serviceEnd:false});
    p.railInfrastructure.push({id:part.id,sourceRoadId:part.sourceRoadId,sourceComponentId:'ore_grounded_west',...(foreign?{foreign:true}:{}),halfWidth:2.5,tunnelClearanceHeight:4.5,viaductSupportSpacing:12,points,spans});
  }
  for(const part of owned)for(const p of catalog.profiles)if(p===part.owner||fragmentLine(part.points,p,2).length)add(p,part,p!==part.owner);
  const rows=[];
  for(const p of catalog.profiles)if(source.get(p.zoneId)!==digest(fields(p))) {
    rows.push({zoneId:p.zoneId,sourceSHA256:source.get(p.zoneId),resultSHA256:digest(fields(p)),...structuredClone(fields(p))});
  }
  const previous=catalog.globalInfrastructureOverrides.ore_freight_rail;
  const globalOverride={...previous,points:[...master.map(q=>({x:q.x,y:q.y,H160:q.H160,stationMetres:q.s})),...previous.points.filter(q=>q.stationMetres>end+1e-5)]};
  const plan={schema:'roa.groundedWesternRail.v1',stationOriginMetres:origin,unchangedEasternJoinMetres:end,line:master,rows,
    globalSourceSHA256:digest(previous),globalResultSHA256:digest(globalOverride),globalOverride};
  catalog.globalInfrastructureOverrides.ore_freight_rail=globalOverride;
  return plan;
}
function apply(catalog,plan) {
  assert.equal(plan.schema,'roa.groundedWesternRail.v1');
  for(const row of plan.rows) {
    const p=catalog.profiles.find(p=>p.zoneId===row.zoneId);assert(p);
    if(digest(fields(p))!==row.resultSHA256) {
      assert.equal(digest(fields(p)),row.sourceSHA256,'Western rail source changed: '+p.zoneId);
      for(const key of Object.keys(fields(p)))p[key]=structuredClone(row[key]);
    }
    for(const placement of row.placementOverrides||[]) {
      const i=p.placements.findIndex(v=>v.id===placement.id);
      if(i<0)p.placements.push(structuredClone(placement));else p.placements[i]={...p.placements[i],...placement};
    }
    assert.equal(digest(fields(p)),row.resultSHA256);
  }
  const current=digest(catalog.globalInfrastructureOverrides.ore_freight_rail);
  if(current!==plan.globalResultSHA256) {
    assert.equal(current,plan.globalSourceSHA256,'Canonical rail overview source changed');
    catalog.globalInfrastructureOverrides.ore_freight_rail=structuredClone(plan.globalOverride);
  }
  rebindSoil(catalog,plan);
}
function rebindSoil(catalog,plan) {
  const producer=require('./sector-soil-grading-producer'),G=require('../../src/server/sector-soil-grading');
  const bindings=producer.currentSourceBindings(catalog);
  for(const row of plan.rows.filter(r=>r.soilCutFillDepths)) {
    const p=catalog.profiles.find(p=>p.zoneId===row.zoneId);assert(p.soilGrading);
    if(digest(p.soilGrading.cutFillDepths)===row.soilResultDepthsSHA256)continue;
    assert.equal(digest(p.soilGrading.cutFillDepths),row.soilSourceDepthsSHA256,'Rail soil source changed');
    const source={...catalog,profiles:catalog.profiles.map(p=>{const q={...p};for(const key of ['soilGrading','groundLattice','hasGroundLattice','surfacePatches'])delete q[key];return q;})};
    const profile=source.profiles.find(p=>p.zoneId===row.zoneId),domain=catalog.soilGradingSources.domains.find(d=>d.ownerZoneId===row.zoneId);
    const recipe={schema:'roa.surveyedSoilGradingRecipe.v1',zoneId:row.zoneId,id:domain.id,parentSHA256:bindings.parentSHA256,
      profileSHA256:bindings.profiles.get(row.zoneId).profileSHA256,fieldSHA256:bindings.fieldSHA256,
      constraintsSHA256:producer.constraintsHash(catalog.soilGradingSources,domain),cutFillDepths:row.soilCutFillDepths};
    p.soilGrading=producer.buildSurveyedSoilGrading(profile,source.relief,recipe,{catalog:source,registry:catalog.soilGradingSources}).document;
    assert.equal(digest(p.soilGrading.cutFillDepths),row.soilResultDepthsSHA256);
  }
  for(const p of catalog.profiles)if(p.soilGrading) {
    p.soilGrading={...p.soilGrading,parentSHA256:bindings.parentSHA256,profileSHA256:bindings.profiles.get(p.zoneId).profileSHA256};
    Object.assign(p.soilGrading,G.hashes(p.soilGrading));
  }
}
function authorSoilFormation(catalog,plan) {
  const G=require('../../src/server/sector-soil-grading');
  for(const row of plan.rows) {
    const p=catalog.profiles.find(p=>p.zoneId===row.zoneId),d=p.soilGrading;if(!d)continue;
    const rails=p.railInfrastructure.filter(r=>r.sourceComponentId==='ore_grounded_west');if(!rails.length)continue;
    const depths=d.cutFillDepths.map((v,i)=>{
      if(v===0)return v;const x=d.xs[i],z=d.zs[Math.floor(i/(d.segments+1))];
      let distance=Infinity;for(const r of rails)for(let j=1;j<r.points.length;j++)distance=Math.min(distance,S.segmentDistance(x,z,r.points[j-1],r.points[j]).distance);
      const result=v*S.smooth(6,30,distance);return result===0?0:result;
    });
    if(depths.every((v,i)=>v===d.cutFillDepths[i]))continue;
    row.soilSourceDepthsSHA256=digest(d.cutFillDepths);row.soilResultDepthsSHA256=digest(depths);row.soilCutFillDepths=depths;
  }
  rebindSoil(catalog,plan);
}
module.exports={construct,apply,digest,fields,authorSoilFormation,rebindSoil};
