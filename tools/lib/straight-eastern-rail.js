'use strict';
// A finite replacement of the visible eastern freight hairpin. Existing
// tunnel stations, portals, roads and all other rail components remain exact.
const assert=require('node:assert/strict'),crypto=require('node:crypto'),fs=require('node:fs'),path=require('node:path');
const S=require('../../src/server/sector-surface');
const {fragmentLine,fragmentHaloLine,trimPrefix}=require('./sector-connected-rail-component');
const digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const SCHEMA='roa.straightEasternGroundedRail.v1',COMPONENT='ore_grounded_east';
const FIELD_KEYS=['roads','railInfrastructure','railSupports','railBarriers','bridges','foundations','dryRoadCutRetaining','corridors','placements','formerRailCivilEarthworks'];
const fields=p=>Object.fromEntries(FIELD_KEYS.filter(k=>Object.hasOwn(p,k)).map(k=>[k,p[k]]));
function ground(c,x,y){
 const p=c.profiles.find(p=>x>=p.mapMinX-1e-8&&x<=p.mapMinX+p.mapSpan+1e-8&&y>=p.mapMinY-1e-8&&y<=p.mapMinY+p.mapSpan+1e-8);assert(p,'Eastern rail leaves playable ground');
 const lx=(x-p.mapMinX-p.mapSpan/2)/p.mapSpan*p.width,lz=(p.mapMinY+p.mapSpan/2-y)/p.mapSpan*p.depth;
 return {p,x:lx,z:lz,H160:(p.datum+S.groundHeight(p,c.relief,lx,lz,false,null,false)/p.gain)*160,wet:S.isWaterAt(p,lx,lz,.2,c.relief)};
}
function construct(c){
 const before=new Map(c.profiles.map(p=>[p.zoneId,structuredClone(fields(p))]));
 const start={x:282,y:207.75},old=c.profiles.flatMap(p=>(p.railInfrastructure||[]).filter(r=>!r.foreign&&r.sourceComponentId==='ore_freight_rail_14').flatMap(r=>r.points)).find(q=>Math.abs(q.worldX-start.x)<1e-9&&Math.abs(q.worldY-start.y)<1e-9);assert(old,'Missing exact eastern cutoff');
 const cutoff=old.alongMetres,H0=old.worldHeight*160,R=80,tangent=2,end={x:299.7,y:184},cx=start.x*16+R,cy=start.y*16-tangent,dx=end.x*16-cx,dy=end.y*16-cy;
 let lo=0,hi=Math.PI/2;for(let i=0;i<70;i++){const m=(lo+hi)/2;if(dx*Math.cos(m)+dy*Math.sin(m)>-R)lo=m;else hi=m;}
 const angle=(lo+hi)/2,arc=R*angle,tx=cx-R*Math.cos(angle),ty=cy-R*Math.sin(angle),straight=Math.hypot(end.x*16-tx,end.y*16-ty),parameterLength=tangent+arc+straight;
 const stations=[0,tangent,...Array.from({length:Math.floor(parameterLength/2)},(_,i)=>(i+1)*2),tangent+arc,22,parameterLength].filter(v=>v<=parameterLength).sort((a,b)=>a-b).filter((v,i,a)=>!i||v-a[i-1]>1e-8);
 let distance=0,previousPoint=null;
 const line=stations.map(t=>{let x,y;if(t<=tangent){x=start.x*16;y=start.y*16-t;}else if(t<=tangent+arc){x=cx-R*Math.cos((t-tangent)/R);y=cy-R*Math.sin((t-tangent)/R);}else{x=tx+(end.x*16-tx)*(t-tangent-arc)/straight;y=ty+(end.y*16-ty)*(t-tangent-arc)/straight;}x/=16;y/=16;
  if(previousPoint)distance+=Math.hypot(x-previousPoint.x,y-previousPoint.y)*16;previousPoint={x,y};const s=distance;
  // Preserve the first exact4% tangent, then integrate a smoothstep transition.
  const v=Math.max(0,s-tangent),u=Math.min(1,v/20),down=Math.min(1,v/200),H160=H0+.04*Math.min(s,tangent)+(v<=20?.04*v-.0005*20*(u*u*u-.5*u*u*u*u):.0395*v+.005)-2.5*down*down*(3-2*down),g=ground(c,x,y),difference=H160-g.H160;
  assert(!g.wet,'Ground railway crosses water');assert(Math.abs(difference)<8,'Excessive eastern rail centreline earthwork');
  return{x,y,H160,s:cutoff+s,sourceH160:g.H160,kind:difference>1?'fill':difference< -1?'cut':'atGrade'};
 });
 const length=line.at(-1).s-cutoff;
 for(const q of line){const u=Math.max(0,q.s-cutoff-(length-96));q.H160-=u<=80?.0395*u*u/160:.0395*(u-40);const difference=q.H160-q.sourceH160;assert(Math.abs(difference)<8,'Terminal easing needs excessive rail earthwork');q.kind=difference>1?'fill':difference< -1?'cut':'atGrade';}
 const removedSpans=new Set(),removedRoadIds=new Set();
 // Preserve the city's already constructed west-road soil after dismantling
 // its former track. Only the last finite approach becomes a soil source.
 for(const p of c.profiles)if(['z_14_10','z_15_10'].includes(p.zoneId)){
  const sources=(p.railInfrastructure||[]).filter(r=>r.sourceComponentId==='ore_freight_rail_14'&&r.points[0].alongMetres>=6412&&r.points.at(-1).alongMetres<=6551);
  assert.equal(sources.length,p.zoneId==='z_14_10'?2:1,'Former city approach source union changed');
  p.formerRailCivilEarthworks=sources.map((r,i)=>({schema:'roa.formerRailCivilEarthwork.v1',id:'relay_city_west_road_civil_'+i,sourceRailId:r.id,sourceRowSHA256:digest(r),halfWidth:r.halfWidth,points:r.points.map(q=>Object.fromEntries(['x','z','h','surfaceH','alongMetres','earthworkHalfWidth','earthworkBlend','kind'].map(k=>[k,q[k]]))),civilEarthworkTransition:structuredClone(r.civilEarthworkTransition||sources.find(q=>q.civilEarthworkTransition)?.civilEarthworkTransition)}));
 }
 for(const p of c.profiles){const keep=[];for(const r of p.railInfrastructure||[]){if(r.sourceComponentId!=='ore_freight_rail_14'||r.points.at(-1).alongMetres<=cutoff+1e-8){keep.push(r);continue;}
   removedRoadIds.add(r.sourceRoadId);for(const s of r.spans||[])if(r.points[s.toIndex]?.alongMetres>cutoff+1e-8)removedSpans.add(s.id);
   const points=trimPrefix(r.points,cutoff);if(points.length>=2){const spans=(r.spans||[]).filter(s=>s.fromIndex<points.length).map(s=>({...s,toIndex:Math.min(s.toIndex,points.length-1)}));keep.push({...r,points,spans});}
  }p.railInfrastructure=keep;
 }
 const removedGlobalSpans=new Set();for(const oldFields of before.values())for(const r of oldFields.railInfrastructure||[])for(const span of r.spans||[])if(removedSpans.has(span.id))removedGlobalSpans.add(span.globalId);
 for(const p of c.profiles){p.roads=(p.roads||[]).flatMap(r=>{if(!removedRoadIds.has(r.id))return[r];const retained=p.railInfrastructure.find(q=>!q.foreign&&q.sourceRoadId===r.id);if(!retained)return[];const points=retained.points.map(q=>({x:q.x,z:q.z}));return[{...r,points,a:points[0],b:points.at(-1),...(Object.hasOwn(r,'globalEndMetres')?{globalEndMetres:cutoff}:{})}];});
  p.bridges=(p.bridges||[]).filter(b=>!removedSpans.has(b.id.replace(/_deck$/,'')));
  p.railSupports=(p.railSupports||[]).filter(s=>s.alongMetres<cutoff-1e-8);
  // The earlier tunnel mouth closure is retained. Only removed tail globals go.
  p.railBarriers=(p.railBarriers||[]).filter(b=>!removedGlobalSpans.has(b.globalId)||b.kind==='tunnel');
  p.foundations=(p.foundations||[]).map(f=>f.worldKey==='z_14_10_relay_connected_daylight_freight_yard'?{...f,...(f.id?{id:'relay_city_west_road_foundation'}:{}),worldKey:'z_14_10_relay_city_west_road_foundation'}:f);
  if(p.zoneId==='z_14_10'){
   const stub=p.roads.find(r=>r.id==='relay_freight_service_access__s00000000');assert(stub&&stub.points.length===40&&stub.sourceGroupId==='relay_freight_service_access'&&stub.globalStartMetres===0&&Math.abs(stub.globalEndMetres-36.80957902039447)<1e-9,'Old yard-only road stub changed');
   p.roads=p.roads.filter(r=>r!==stub);if(p.dryRoadCutRetaining?.sourceRouteIds.includes(stub.id)){p.dryRoadCutRetaining={...p.dryRoadCutRetaining,sourceRouteIds:p.dryRoadCutRetaining.sourceRouteIds.filter(id=>id!==stub.id)};if(!p.dryRoadCutRetaining.sourceRouteIds.length)delete p.dryRoadCutRetaining;}
  }
  const add=(raw,id,foreign)=>{const points=raw.map(q=>{const g=ground(c,q.x,q.y),h=(q.H160/160-p.datum)*p.gain;return{x:(q.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-q.y)/20*p.depth,h,surfaceH:(g.H160/160-p.datum)*p.gain,kind:q.kind,spanId:COMPONENT,worldX:q.x,worldY:q.y,worldHeight:q.H160/160,alongMetres:q.s,differenceMetres:(q.H160-g.H160)*p.gain/160,earthworkHalfWidth:6*p.width/320,earthworkBlend:24*p.width/320};});
   const spans=[];for(let i=0;i<points.length;i++){if(spans.at(-1)?.kind===points[i].kind)spans.at(-1).toIndex=i;else spans.push({id:id+'_span_'+spans.length,globalId:COMPONENT,kind:points[i].kind,fromIndex:i,toIndex:i,portalStart:false,portalEnd:false,serviceStart:false,serviceEnd:false});}
   const sourceRoadId=id.slice(p.zoneId.length+1);p.railInfrastructure.push({id,sourceRoadId,sourceGroupId:'ore_freight_rail',sourceComponentId:COMPONENT,halfWidth:2.5*p.width/320,tunnelClearanceHeight:4.5*p.gain/160,viaductSupportSpacing:12,points,spans,...(foreign?{foreign:true}:{})});
   if(!foreign){const roadPoints=points.map(q=>({x:q.x,z:q.z}));p.roads.push({id:sourceRoadId,type:'railway',halfWidth:2.5*p.width/320,publicSourceGroupId:'ore_freight_rail',sourceComponentId:COMPONENT,globalStartMetres:raw[0].s,globalEndMetres:raw.at(-1).s,a:roadPoints[0],b:roadPoints.at(-1),points:roadPoints});}
  };
  let i=0;for(const raw of fragmentLine(line,p))add(raw,p.zoneId+'_'+COMPONENT+'_'+i++,false);
  i=0;for(const raw of fragmentHaloLine(line,p,30/16))add(raw,p.zoneId+'_'+COMPONENT+'_mirror_'+i++,true);
 }
 const crossingApproaches=authorCrossingApproaches(c),terminal=authorTerminal(c,line);
 const placementOverrides=[],decorOwner=c.profiles.find(p=>p.zoneId==='z_14_09'),definition=JSON.parse(fs.readFileSync(path.join(__dirname,'../../data/zones/authored/z_14_09.json')));
 for(const id of['s45_sc2_0','s54_sc0_1','s54_sc0_2','s54_sc0_3','s54_sc0_4','s63_k2','s63_t1','s71_sc1_0']){
  const object=definition.objects.find(o=>o.id===id)||(definition.surfaceSource?.removedObjects||[]).find(o=>o.id===id);assert(object&&!object.entity&&!object.resource&&!object.resourceType&&!object.interactive&&!object.questId,'Only reviewed noninteractive rail clutter may be removed');
  const prior=decorOwner.placements.find(q=>q.id===id);assert(!prior?.remove,'Reviewed rail prop source differs');placementOverrides.push({zoneId:decorOwner.zoneId,id,remove:true,sourceObjectSHA256:digest(object),sourcePlacementSHA256:prior?digest(prior):null});if(prior)Object.assign(prior,{remove:true});else decorOwner.placements.push({id,remove:true});
 }
 const previous=c.globalInfrastructureOverrides.ore_freight_rail,globalOverride={...previous,points:[...previous.points.filter(q=>q.stationMetres<cutoff-1e-8),...line.map(q=>({x:q.x,y:q.y,H160:q.H160,stationMetres:q.s}))]};
 const rows=c.profiles.filter(p=>digest(fields(p))!==digest(before.get(p.zoneId))).map(p=>({zoneId:p.zoneId,sourceSHA256:digest(before.get(p.zoneId)),resultSHA256:digest(fields(p)),...structuredClone(fields(p))}));
 const plan={schema:SCHEMA,componentId:COMPONENT,cutoff:{...start,H160:H0,stationMetres:cutoff},end:{...end,H160:line.at(-1).H160},maximumGrade:.04,operatingGrade:.0395,verticalTransitionMetres:20,groundedVerticalOffset:{metres:2.5,startMetres:2,transitionMetres:200},terminalGradeEase:{startFullMetres:length-96,lengthFullMetres:80,flatFullMetres:16,maximumGradeRate:.00049375},terminal,minimumRadiusMetres:80,lengthMetres:length,arcMetres:arc,line,rows,crossingApproaches,placementOverrides,globalSourceSHA256:digest(previous),globalResultSHA256:digest(globalOverride),globalOverride,removedSpanIds:[...removedSpans].sort(),relocatedRailOnlyYardId:'relay_connected_daylight_freight_yard',nativeAccepted:false};
 const finiteRoadFile=path.join(__dirname,'../../data/kromka/straight-eastern-rail-road-approaches.json');if(fs.existsSync(finiteRoadFile))applyFiniteRoadApproaches(c,plan,JSON.parse(fs.readFileSync(finiteRoadFile)),before);
 c.globalInfrastructureOverrides.ore_freight_rail=globalOverride;return plan;
}
function applyFiniteRoadApproaches(c,plan,recipe,sourceFields){
 assert.equal(recipe.schema,'roa.easternRailFiniteRoadApproaches.v1');assert.equal(recipe.authoringCatalogSHA256,'b34011388bbd233496d57196564a7b623509ccb3d583fd80905d603b74b0a722');assert.equal(digest(plan),recipe.baselinePlanSHA256,'Finite road recipe baseline plan changed');const owner=c.profiles.find(p=>p.zoneId===recipe.ownerZoneId);assert.equal(owner.zoneId,'z_14_09');assert.equal(digest(sourceFields.get(owner.zoneId)),recipe.authoringSourceFieldsSHA256);assert.equal(digest(geometryFields(owner)),recipe.baselineOwnerPhysicalFieldsSHA256,'Finite road operative source changed');assert.equal(digest(owner.railInfrastructure),recipe.sourceRailSHA256);
 for(const binding of recipe.sourceRoads)assert.equal(digest(owner.roads.find(q=>q.id===binding.id)),binding.sha256,'Finite road source alignment changed');assert.equal(recipe.corridors.length,6);assert.deepEqual(recipe.corridors.map(q=>q.id).sort(),recipe.sourceRoads.flatMap(q=>['','_left','_right'].map(s=>'eastern_rail_level_crossing_'+q.id+s)).sort());assert.equal(recipe.controlBindings.length,recipe.solutionDelta.length);assert.equal(new Set(recipe.controlBindings.map(q=>q.corridorId+'/'+q.pointIndex)).size,recipe.controlBindings.length);assert.equal(recipe.controlBindings.length,recipe.corridors.reduce((s,q)=>s+q.points.length,0));assert.equal(recipe.proof.constraintCount,recipe.inequalities.length);assert.equal(recipe.proof.protectedRailCoreSourceDelta,0);assert(recipe.proof.affineError<1e-10);assert.equal(recipe.proof.actualNativeAccepted,false);
 for(let j=0;j<recipe.controlBindings.length;j++){const b=recipe.controlBindings[j],delta=recipe.solutionDelta[j],corridor=recipe.corridors.find(q=>q.id===b.corridorId),point=corridor?.points[b.pointIndex],road=owner.roads.find(q=>q.id===b.sourceRoadId);assert(point&&road&&Number.isFinite(delta)&&delta>=b.lowerDelta-1e-6&&delta<=b.upperDelta+1e-6);assert.equal(corridor.halfWidth,3.5);assert.equal(corridor.blend,8);assert(Math.abs(point.h-b.initial-delta)<1e-8,'Finite road solved operand changed');const ss=[0];for(let i=1;i<road.points.length;i++)ss.push(ss.at(-1)+Math.hypot(road.points[i].x-road.points[i-1].x,road.points[i].z-road.points[i-1].z));assert(b.sourceStationMetres>=0&&b.sourceStationMetres<=ss.at(-1)+1e-7);assert([-2.5,0,2.5].includes(b.sourceLaneMetres));let i=1;while(i<ss.length-1&&ss[i]<b.sourceStationMetres)i++;const a=road.points[i-1],z=road.points[i],dx=z.x-a.x,dz=z.z-a.z,run=Math.hypot(dx,dz),t=(b.sourceStationMetres-ss[i-1])/run,x=a.x+dx*t-dz/run*b.sourceLaneMetres,Z=a.z+dz*t+dx/run*b.sourceLaneMetres;assert(Math.hypot(point.x-x,point.z-Z)<1e-7,'Finite road source position changed');}
 for(const q of recipe.inequalities){assert(Array.isArray(q.row)&&Number.isFinite(q.b));let value=0;for(const[j,k]of q.row){assert(Number.isInteger(j)&&j>=0&&j<recipe.solutionDelta.length&&Number.isFinite(k));value+=k*recipe.solutionDelta[j];}assert(value<=q.b+1e-6,'Finite road formation violates its saved native prediction constraints');}
 const removed=new Set(recipe.replacedCorridorIds);for(const p of c.profiles)p.corridors=p.corridors.filter(q=>!removed.has(q.id));owner.corridors.push(...structuredClone(recipe.corridors));const foreign=[];
 for(const corridor of recipe.corridors){const world=corridor.points.map(q=>({x:owner.mapMinX+(q.x/owner.width+.5)*20,y:owner.mapMinY+(.5-q.z/owner.depth)*20,H160:(owner.datum+q.h/owner.gain)*160}));for(const p of c.profiles){if(p===owner||!fragmentLine(world,p,(corridor.halfWidth+corridor.blend)/16).length)continue;p.corridors.push({...structuredClone(corridor),halfWidth:corridor.halfWidth*p.width/owner.width,blend:corridor.blend*p.width/owner.width,points:world.map(q=>({x:(q.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-q.y)/20*p.depth,h:(q.H160/160-p.datum)*p.gain}))});foreign.push({zoneId:p.zoneId,corridorId:corridor.id});}}
 plan.crossingApproaches=recipe.corridors.map(q=>({zoneId:owner.zoneId,roadId:q.id.includes('gate_south')?'gate_south':'gate_east',lane:q.id.endsWith('_left')?-2.5:q.id.endsWith('_right')?2.5:0,corridorId:q.id,controlCount:q.points.length,sourceRecipeSHA256:digest(recipe),foreignCopies:foreign.filter(r=>r.corridorId===q.id).map(r=>r.zoneId),nativeAccepted:false}));plan.finiteRoadApproaches={schema:recipe.schema,recipeSHA256:digest(recipe),baselinePlanSHA256:recipe.baselinePlanSHA256,prediction:structuredClone(recipe.proof)};plan.rows=c.profiles.filter(p=>digest(fields(p))!==digest(sourceFields.get(p.zoneId))).map(p=>({zoneId:p.zoneId,sourceSHA256:digest(sourceFields.get(p.zoneId)),resultSHA256:digest(fields(p)),...structuredClone(fields(p))}));
}
function assertSourceObjects(plan,{definitionOf=zoneId=>JSON.parse(fs.readFileSync(path.join(__dirname,'../../data/zones/authored/'+zoneId+'.json')))}={}){
 const definitions=new Map();for(const q of plan.placementOverrides||[]){if(!definitions.has(q.zoneId))definitions.set(q.zoneId,definitionOf(q.zoneId));const definition=definitions.get(q.zoneId),active=(definition.objects||[]).filter(o=>o.id===q.id);assert(active.length<=1,'Ambiguous active eastern rail source prop');const rows=active.length?active:(definition.surfaceSource?.removedObjects||[]).filter(o=>o.id===q.id);assert(rows.length<=1,'Ambiguous archived eastern rail source prop');const object=rows[0];assert(object&&!object.entity&&!object.resource&&!object.resourceType&&!object.interactive&&!object.questId,'Reviewed eastern rail clutter acquired gameplay meaning');assert.equal(digest(object),q.sourceObjectSHA256,'Reviewed eastern rail prop changed '+q.zoneId+'/'+q.id);}
}
function preservePlacementOverrides(c,plan,{selectedZones}={}){
 assert.equal(plan.schema,SCHEMA);assertSourceObjects(plan);const selected=selectedZones&&new Set(selectedZones);
 for(const q of plan.placementOverrides||[]){if(selected&&!selected.has(q.zoneId))continue;assert.equal(q.remove,true,'Eastern rail cleanup only removes its reviewed decorative clutter');const p=c.profiles.find(p=>p.zoneId===q.zoneId);assert(p&&Array.isArray(p.placements),'Missing finalized eastern rail placement owner');const matches=p.placements.filter(p=>p.id===q.id);assert(matches.length<=1,'Ambiguous finalized eastern rail placement');if(matches.length)matches[0].remove=true;else p.placements.push({id:q.id,remove:true});}
 return assertPlacementOverrides(c,plan,{selectedZones});
}
function assertPlacementOverrides(c,plan,{selectedZones}={}){
 const selected=selectedZones&&new Set(selectedZones);let retained=0;for(const q of plan.placementOverrides||[]){if(selected&&!selected.has(q.zoneId))continue;const p=c.profiles.find(p=>p.zoneId===q.zoneId),matches=p?.placements?.filter(p=>p.id===q.id);assert(matches?.length===1&&matches[0].remove===true,'Finalization resurrected reviewed eastern rail clutter '+q.zoneId+'/'+q.id);retained++;}return{retained};
}
const geometryFields=p=>Object.fromEntries(Object.entries(fields(p)).filter(([key])=>key!=='placements'));
function applyProfileRows(c,plan,{sourceBindings}={}){
 assert.equal(plan.schema,SCHEMA);assertSourceObjects(plan);
 // The actual early Builder has no placement field. Its six physical source
 // projections are independently pinned from the exact original full rows.
 // Existing/current placement arrays still require the original full guard.
 for(const row of plan.rows){const p=c.profiles.find(p=>p.zoneId===row.zoneId);assert(p);if(digest(fields(p))!==row.resultSHA256){
   if(!Object.hasOwn(p,'placements')){
    if(!sourceBindings)sourceBindings=JSON.parse(fs.readFileSync(path.join(__dirname,'../../data/kromka/straight-eastern-rail-source-bindings.json')));
    assert.equal(sourceBindings.schema,'roa.straightEasternRailAuthoringBindings.v1');assert.equal(sourceBindings.planSHA256,digest(plan),'Eastern early authoring plan changed');assert.equal(sourceBindings.rows.length,plan.rows.length);const bound=sourceBindings.rows.filter(q=>q.zoneId===row.zoneId);assert.equal(bound.length,1,'Missing/duplicate eastern early source owner');assert.equal(bound[0].sourceFullFieldsSHA256,row.sourceSHA256,'Eastern early source is not the original exact full row');assert.equal(digest(geometryFields(p)),bound[0].sourceGeometrySHA256,'Eastern early physical predecessor changed '+p.zoneId);
   }else assert.equal(digest(fields(p)),row.sourceSHA256,'Eastern railway predecessor changed '+p.zoneId);
   for(const key of FIELD_KEYS)if(Object.hasOwn(row,key))p[key]=structuredClone(row[key]);else delete p[key];
  }assert.equal(digest(fields(p)),row.resultSHA256);
 }
}
function apply(c,plan){if(plan.finiteRoadApproaches){const recipe=JSON.parse(fs.readFileSync(path.join(__dirname,'../../data/kromka/straight-eastern-rail-road-approaches.json')));assert.equal(digest(recipe),plan.finiteRoadApproaches.recipeSHA256,'Finite road canonical recipe changed without a new plan');}applyProfileRows(c,plan);
 retireObsoleteRetaining(c);
 const h=digest(c.globalInfrastructureOverrides.ore_freight_rail);if(h!==plan.globalResultSHA256){assert.equal(h,plan.globalSourceSHA256,'Eastern overview source changed');c.globalInfrastructureOverrides.ore_freight_rail=structuredClone(plan.globalOverride);}require('./grounded-western-rail').rebindSoil(c,plan);c.straightEasternRail={schema:SCHEMA,planSHA256:digest(plan)};
}
function retireObsoleteRetaining(c){
 const p=c.profiles.find(p=>p.zoneId==='z_14_10');if(!p||p.dryRoadCutRetaining!==undefined||!p.solvedDryRoadRetainingMeshes?.length)return;
 const rows=p.solvedDryRoadRetainingMeshes;assert.equal(rows.length,1,'Unexpected orphan retaining union');const m=rows[0];assert.equal(m.id,'z_14_10_relay_closed_street_cut');assert.equal(m.ownerZoneId,p.zoneId);assert.equal(m.bakedPieceCount,0,'Nonempty retaining must be regenerated, not retired');for(const key of['requiredCutArea','coveredCutArea','requiredToeArea','coveredToeArea','requiredFillArea','coveredFillArea','surfaceDressingArea'])assert.equal(m[key]??0,0,'Nonempty retaining counter '+key);assert(!(m.pieces?.length||m.surfaceDressing?.length||m.toeBeams?.length),'Orphan retaining has physical geometry');delete p.solvedDryRoadRetainingMeshes;
}
function authorCrossingApproaches(c){
 // Finite road approaches use the existing corridor operator before rail soil.
 // Limits retain the measured original road grades; this does not certify
 // historical roads for vehicles or turn their steep grades into new standards.
 const designs=[],specs=[['z_14_09','gate_south',.12170115843557562*.98],['z_14_09','gate_east',.16934850997210568*.98]];
 const sample=(points,ss,s)=>{let i=1;while(i<ss.length-1&&ss[i]<s)i++;const t=(s-ss[i-1])/(ss[i]-ss[i-1]);return{x:points[i-1].x+(points[i].x-points[i-1].x)*t,z:points[i-1].z+(points[i].z-points[i-1].z)*t};};
 for(const[zone,roadId,bound]of specs){const p=c.profiles.find(q=>q.zoneId===zone),road=p.roads.find(r=>r.id===roadId);assert(road,'Missing existing crossing road');const points=road.points||[road.a,road.b],ss=[0];for(let i=1;i<points.length;i++)ss.push(ss.at(-1)+Math.hypot(points[i].x-points[i-1].x,points[i].z-points[i-1].z));
  const rails=p.railInfrastructure.filter(r=>r.sourceComponentId===COMPONENT),near=q=>{let result=null;for(const r of rails)for(let i=1;i<r.points.length;i++){const a=r.points[i-1],b=r.points[i],v=S.segmentDistance(q.x,q.z,a,b);if(!result||v.distance<result.distance)result={distance:v.distance,h:a.h+(b.h-a.h)*v.t};}return result;};
  let cross=0,best=Infinity;for(let s=0;s<=ss.at(-1);s+=.25){const d=near(sample(points,ss,s)).distance;if(d<best){best=d;cross=s;}}
  const start=Math.max(0,cross-85),end=Math.min(ss.at(-1),cross+85),stations=[start,end,...ss.filter(s=>s>start&&s<end),...Array.from({length:Math.floor((end-start)*4)},(_,i)=>start+(i+1)/4)].filter(s=>s<=end).sort((a,b)=>a-b).filter((s,i,a)=>!i||s-a[i-1]>1e-8);
  const rows=stations.map(s=>{const q=sample(points,ss,s),rail=near(q),base=S.groundHeight(p,c.relief,q.x,q.z,false,null,false),w=1-S.smooth(6,30,rail.distance);return{...q,s,base,railH:rail.h,w,lo:rail.distance<=8?rail.h:w*rail.h+(1-w)*(base-8),hi:rail.distance<=8?rail.h:w*rail.h+(1-w)*(base+8)};});
  rows[0].lo=rows[0].hi=rows[0].base;rows.at(-1).lo=rows.at(-1).hi=rows.at(-1).base;
  for(let i=0;i<rows.length;i++){let lo=-Infinity,hi=Infinity;for(let j=0;j<rows.length;j++){lo=Math.max(lo,rows[j].lo-bound*Math.abs(rows[i].s-rows[j].s));hi=Math.min(hi,rows[j].hi+bound*Math.abs(rows[i].s-rows[j].s));}assert(lo<=hi+1e-8,'No bounded crossing approach '+roadId);rows[i].low=lo;rows[i].high=hi;}
  for(let i=0;i<rows.length;i++){const q=rows[i],lo=i?Math.max(q.low,rows[i-1].desired-bound*(q.s-rows[i-1].s)):q.low,hi=i?Math.min(q.high,rows[i-1].desired+bound*(q.s-rows[i-1].s)):q.high;q.desired=Math.max(lo,Math.min(hi,q.base));q.control=q.w>.99?q.railH:(q.desired-q.w*q.railH)/(1-q.w);}
  const corridor={id:'eastern_rail_level_crossing_'+roadId,halfWidth:road.halfWidth+1,blend:12,points:rows.map(q=>({x:q.x,z:q.z,h:q.control}))};assert(!p.corridors.some(q=>q.id===corridor.id));p.corridors.push(corridor);designs.push({p,roadId,bound,cross,start,end,rows,corridor,sourceRoadSHA256:digest(road)});
 }
 for(let iteration=0;iteration<32;iteration++){let peak=0;for(const d of designs)for(let i=0;i<d.rows.length;i++){const q=d.rows[i],actual=S.outdoorGroundHeight(d.p,c.relief,q.x,q.z),error=q.desired-actual;peak=Math.max(peak,Math.abs(error));if(q.w<.99)d.corridor.points[i].h+=error/(1-q.w);}if(peak<1e-7)break;assert(iteration<31,'Crossing approaches did not converge');}
 const proofs=[];
 for(const d of designs){let error=0,grade=0;for(let i=0;i<d.rows.length;i++){const q=d.rows[i],h=S.outdoorGroundHeight(d.p,c.relief,q.x,q.z);error=Math.max(error,Math.abs(h-q.desired));if(i){const a=d.rows[i-1],ah=S.outdoorGroundHeight(d.p,c.relief,a.x,a.z);grade=Math.max(grade,Math.abs(h-ah)/(q.s-a.s));}}assert(error<1e-5,'Crossing approach height mismatch');assert(grade<=d.bound+1e-5,'Crossing approach exceeds retained source grade');
  const world=d.corridor.points.map(q=>({x:d.p.mapMinX+(q.x/d.p.width+.5)*20,y:d.p.mapMinY+(.5-q.z/d.p.depth)*20,H160:(d.p.datum+q.h/d.p.gain)*160})),copies=[];
  for(const p of c.profiles){if(p===d.p||!fragmentLine(world,p,(d.corridor.halfWidth+d.corridor.blend)/16).length)continue;assert(!p.corridors.some(q=>q.id===d.corridor.id));p.corridors.push({...d.corridor,halfWidth:d.corridor.halfWidth*p.width/d.p.width,blend:d.corridor.blend*p.width/d.p.width,points:world.map(q=>({x:(q.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-q.y)/20*p.depth,h:(q.H160/160-p.datum)*p.gain}))});copies.push(p.zoneId);}
  proofs.push({zoneId:d.p.zoneId,roadId:d.roadId,corridorId:d.corridor.id,sourceRoadSHA256:d.sourceRoadSHA256,firstStation:d.start,lastStation:d.end,controlCount:d.rows.length,maximumSourceGrade:d.bound,maximumActualAnalyticGrade:grade,maximumTargetHeightError:error,foreignCopies:copies,nativeAccepted:false});
 }
 return proofs;
}
function authorTerminal(c,line){
 const end=line.at(-1),previous=line.at(-2),run=Math.hypot(end.x-previous.x,end.y-previous.y),axis={x:(end.x-previous.x)/run,y:(end.y-previous.y)/run},side={x:-axis.y,y:axis.x},centre={x:end.x-axis.x*8/16,y:end.y-axis.y*8/16},H160=end.H160;
 const owner=c.profiles.find(p=>p.zoneId==='z_14_09'),yardId='relay_connected_daylight_freight_yard',roadId='relay_freight_terminal_access',corners=[[-8,-8],[8,-8],[8,8],[-8,8]].map(([a,b])=>({x:centre.x+(axis.x*a+side.x*b)/16,y:centre.y+(axis.y*a+side.y*b)/16}));
 const yardOwners=[];for(const p of c.profiles){if(!fragmentLine([...corners,corners[0]],p,24/16).length)continue;assert(!(p.foundations||[]).some(f=>f.id===yardId),'Duplicate new freight terminal');const points=corners.map(q=>({x:(q.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-q.y)/20*p.depth})),x=(centre.x-p.mapMinX-10)/20*p.width,z=(p.mapMinY+10-centre.y)/20*p.depth;
  p.foundations.push({id:yardId,x,z,halfX:Math.max(...points.map(q=>Math.abs(q.x-x))),halfZ:Math.max(...points.map(q=>Math.abs(q.z-z))),blend:24*p.width/320,height:(H160/160-p.datum)*p.gain,shape:'polygon',points,afterRoads:true,fillWater:false,worldKey:owner.zoneId+'_'+yardId,...(p===owner?{}:{foreign:true})});yardOwners.push(p.zoneId);
 }
 const gate=owner.roads.find(r=>r.id==='gate_east').b,target={x:owner.mapMinX+(gate.x/owner.width+.5)*20,y:owner.mapMinY+(.5-gate.z/owner.depth)*20},start={x:centre.x+side.x*5.5/16,y:centre.y+side.y*5.5/16},length=Math.hypot(target.x-start.x,target.y-start.y)*16,finish=(owner.datum+S.outdoorGroundHeight(owner,c.relief,gate.x,gate.z)/owner.gain)*160;
 assert(Math.abs(target.x-300)<1e-8&&Math.abs(target.y-191.96)<1e-8,'Actual terminal access gate changed');
 const flat=8,fade=20,slope=(finish-H160)/(length-flat-fade);assert(slope<.12,'Terminal access needs excessive road grade');
 const stations=[0,length,...Array.from({length:Math.floor(length*4)},(_,i)=>(i+1)/4)].sort((a,b)=>a-b).filter((s,i,a)=>!i||s-a[i-1]>1e-8),rows=stations.map(s=>{const t=s/length,x=start.x+(target.x-start.x)*t,y=start.y+(target.y-start.y)*t,u=Math.max(0,s-flat),height=s<=flat?H160:u<=fade?H160+slope*u*u/(2*fade):s>=length-fade?finish-slope*(length-s)**2/(2*fade):H160+slope*(u-fade/2);return{s,x:(x-owner.mapMinX-10)*16,z:(owner.mapMinY+10-y)*16,worldX:x,worldY:y,h:(height/160-owner.datum)*owner.gain};});
 const corridor={id:roadId+'_formation',halfWidth:3.5,blend:12,points:rows.map(q=>({x:q.x,z:q.z,h:q.h}))};owner.corridors.push(corridor);
 const measure=()=>rows.map(q=>S.outdoorGroundHeight(owner,c.relief,q.x,q.z)),initial=measure();for(const q of corridor.points)q.h+=.1;const perturbed=measure();for(const q of corridor.points)q.h-=.1;
 for(let i=0;i<rows.length;i++){const q=rows[i],coefficient=(perturbed[i]-initial[i])/.1;q.coefficient=coefficient;q.lo=coefficient<.1?initial[i]:initial[i]-8*coefficient;q.hi=coefficient<.1?initial[i]:initial[i]+8*coefficient;}
 rows[0].lo=rows[0].hi=(H160/160-owner.datum)*owner.gain;rows.at(-1).lo=rows.at(-1).hi=(finish/160-owner.datum)*owner.gain;
 const bound=.1075;for(let i=0;i<rows.length;i++){let lo=-Infinity,hi=Infinity;for(let j=0;j<rows.length;j++){lo=Math.max(lo,rows[j].lo-bound*Math.abs(rows[i].s-rows[j].s));hi=Math.min(hi,rows[j].hi+bound*Math.abs(rows[i].s-rows[j].s));}assert(lo<=hi+1e-7,'No bounded finite terminal road');rows[i].low=lo;rows[i].high=hi;}
 for(let i=0;i<rows.length;i++){const q=rows[i],lo=i?Math.max(q.low,rows[i-1].desired-bound*(q.s-rows[i-1].s)):q.low,hi=i?Math.min(q.high,rows[i-1].desired+bound*(q.s-rows[i-1].s)):q.high;q.desired=Math.max(lo,Math.min(hi,q.h));if(q.coefficient>=.1)corridor.points[i].h+=(q.desired-initial[i])/q.coefficient;}
 let error=0,maximumGrade=0;const actual=measure();for(let i=0;i<rows.length;i++){error=Math.max(error,Math.abs(actual[i]-rows[i].desired));if(i){const a=rows[i-1],b=rows[i],middle=S.outdoorGroundHeight(owner,c.relief,(a.x+b.x)/2,(a.z+b.z)/2),run=(b.s-a.s)/2;maximumGrade=Math.max(maximumGrade,Math.abs(actual[i]-middle)/run,Math.abs(middle-actual[i-1])/run);}}assert(error<1e-5,'Terminal road operator response changed');assert(maximumGrade<.12,'Actual terminal road grade exceeds12%');
 const roadPoints=rows.map(q=>({x:q.x,z:q.z}));owner.roads.push({id:roadId,type:'road',halfWidth:2.5,sourceGroupId:'relay_freight_service_access',destinationLocationId:'relayStation',a:roadPoints[0],b:roadPoints.at(-1),points:roadPoints});
 const copies=[];for(const p of c.profiles){if(p===owner||!fragmentLine(rows.map(q=>({x:q.worldX,y:q.worldY})),p,15.5/16).length)continue;p.corridors.push({...corridor,halfWidth:corridor.halfWidth*p.width/320,blend:corridor.blend*p.width/320,points:corridor.points.map(q=>{const x=owner.mapMinX+(q.x/owner.width+.5)*20,y=owner.mapMinY+(.5-q.z/owner.depth)*20;return{x:(x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-y)/20*p.depth,h:(owner.datum+q.h/owner.gain-p.datum)*p.gain};})});copies.push(p.zoneId);}
 const bufferId='relay_freight_terminal_buffer',bufferX=(end.x-owner.mapMinX-10)*16,bufferZ=(owner.mapMinY+10-end.y)*16,bufferHeight=(H160/160-owner.datum)*owner.gain;assert(Math.abs(bufferX)+2.7<owner.width/2&&Math.abs(bufferZ)+2.7<owner.depth/2,'Terminal buffer needs an explicit foreign owner');owner.railBarriers.push({id:bufferId,kind:'terminal',globalId:COMPONENT,x:bufferX,z:bufferZ,h:bufferHeight,g:bufferHeight,height:.85,halfLength:.35,halfWidth:2.3,rotationY:Math.atan2(-axis.y,axis.x)});
 return{schema:'roa.finiteGroundedFreightTerminal.v1',yardId,connectorRoadId:roadId,frame:'mapXY; H160 is full-scale shared elevation',forwardUnitMapXY:axis,forwardUnitNativeXZ:{x:axis.x,z:-axis.y},buffer:{id:bufferId,ownerZoneId:owner.zoneId,x:end.x,y:end.y,H160,forwardUnitMapXY:axis},flatDeckCentre:{...centre,H160},flatDeckWidthMetres:16,flatDeckLengthMetres:16,foundationBlendMetres:24,foundationDry:true,yardOwners,connector:{start:{...start,H160},end:{...target,H160:finish},lengthMetres:length,halfWidthMetres:2.5,maximumActualAnalyticGrade:maximumGrade,maximumTargetHeightError:error,sourceRoadId:'gate_east',sourceRoadSHA256:digest(owner.roads.find(r=>r.id==='gate_east')),foreignCopies:copies},nativeAccepted:false};
}
module.exports={SCHEMA,COMPONENT,digest,fields,geometryFields,ground,construct,apply,applyProfileRows,assertSourceObjects,preservePlacementOverrides,assertPlacementOverrides,retireObsoleteRetaining,applyFiniteRoadApproaches};
