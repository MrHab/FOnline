'use strict';
// Late authoring cleanup only: no pre-grading inputs or road constraints change.
// The generic cut rectangle also touched a dry west-bank approach. Limit its
// western edge to the complete river release section: changing nearest water
// planes there must not excavate a soil trench on the service road.
function stvorPrepareAccess(plan,profiles,engineering){
 if(plan?.schema!=='roa.stvorHydrology.v1')throw Error('Missing authored Stvor hydrology');
 const cross=plan.tailrace?.existingTesmaJoinCrossSection;
 if(!cross?.length||!cross.every(v=>Number.isFinite(v.x)))throw Error('Missing full Stvor release section');
 const minX=Math.floor(Math.min(...cross.map(v=>v.x))*10)/10;
 for(const p of profiles)for(const cut of p.hydroCuts||[])if(cut.id==='stvor_neck_and_tailrace_cut'){
  if(!(minX<cut.maxX))throw Error('Invalid Stvor release cut extent');
  cut.minX=minX;
 }
 const road=plan.engineering.serviceApproach.id+'_'+(plan.engineering.serviceApproach.points.length-1),zone='z_09_13';
 if(!profiles.find(p=>p.zoneId===zone)?.roads.some(r=>r.id===road))throw Error('Missing west Stvor bank approach '+zone+'/'+road);
 const rule={zone,road,preferredGrade:.4,landing:4,preserveControls:true};
 return {...engineering,roadInitialGrades:[...(engineering.roadInitialGrades||[]).filter(r=>r.zone!==zone||r.road!==road),rule]};
}
function stvorJunctionWaterTreatment(plan,profiles){
 if(plan?.schema!=='roa.stvorHydrology.v1'||!plan.engineering)throw Error('Missing authored Stvor hydrology');
 const affected=new Set((plan.affectedSectors||[]).map(r=>typeof r==='string'?r:r.zoneId||r.zone||r.locationId));
 const keys=new Set();
 for(const p of profiles.filter(p=>affected.has(p.zoneId)||affected.has(p.locationId)))
  for(const f of p.foundations||[])if(!f.foreign&&/^(arrival_junction|gate_junction_)/.test(f.id||''))
   keys.add(f.worldKey||p.zoneId+'_'+f.id);
 for(const p of profiles){
  if(!(p.gain>0))throw Error('Invalid Stvor junction profile scale '+p.zoneId);
  for(const f of p.foundations||[]){const key=f.worldKey||(!f.foreign&&f.id?p.zoneId+'_'+f.id:null);
   if(keys.has(key))f.waterBlend=6*p.gain/160;
  }
 }
 return [...keys].sort();
}

// Current canonical routing owns functional hubs and portals. A late service
// stage boundary is a control on that actual polyline, not a stale absolute Z.
function stvorCurrentGate(profiles,zone,side){
 const p=profiles.find(p=>p.zoneId===zone),rows=p?.gates?.filter(g=>g.side===side),roads=p?.roads?.filter(r=>r.id==='gate_'+side);if(rows?.length!==1||roads?.length!==1)throw Error('Missing actual Stvor canonical gate '+zone+'/'+side);
 const r=roads[0],hub=p.roadHub||p.hub,end=rows[0].boundary,points=r.points?.length?r.points:[r.a,r.b];if(!hub||!end||points.length<2||[hub,end,r.a,r.b,...points].some(q=>!q||!Number.isFinite(q.x)||!Number.isFinite(q.z))||Math.hypot(r.a.x-hub.x,r.a.z-hub.z)>.01||Math.hypot(r.b.x-end.x,r.b.z-end.z)>.01||Math.hypot(points[0].x-r.a.x,points[0].z-r.a.z)>.01||Math.hypot(points.at(-1).x-r.b.x,points.at(-1).z-r.b.z)>.01)throw Error('Actual Stvor route misses its canonical hub/portal '+zone+'/'+side);return r;
}
function stvorInsertX(points,x){
 const hits=[];for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i],dx=b.x-a.x;if(Math.abs(dx)<1e-10){if(Math.abs(x-a.x)<1e-8)throw Error('Ambiguous Stvor stage line follows source road');continue;}const t=(x-a.x)/dx;if(t< -1e-9||t>1+1e-9)continue;const q={x,z:a.z+(b.z-a.z)*t};if(!hits.some(h=>Math.hypot(h.point.x-q.x,h.point.z-q.z)<1e-8))hits.push({index:i,t,point:q});}if(hits.length!==1)throw Error('Stvor stage line must meet one actual source segment');const h=hits[0],out=points.map(v=>({...v}));let index;if(h.t<1e-9)index=h.index-1;else if(h.t>1-1e-9)index=h.index;else{index=h.index;out.splice(index,0,h.point);}return{points:out,index,point:{x:out[index].x,z:out[index].z}};
}
function stvorProjectJunction(points,target,maximumDistance){
 if(![8,9.11].includes(maximumDistance))throw Error('Invalid inspected Stvor source branch bound');
 let best=null,along=0,total=0;for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i],dx=b.x-a.x,dz=b.z-a.z,run=Math.hypot(dx,dz);if(run<1e-8)continue;const t=Math.max(0,Math.min(1,((target.x-a.x)*dx+(target.z-a.z)*dz)/(run*run))),point={x:a.x+dx*t,z:a.z+dz*t},distance=Math.hypot(point.x-target.x,point.z-target.z);if(!best||distance<best.distance)best={point,distance,station:along+t*run};along+=run;total=along;}if(best&&best.distance>maximumDistance)throw Error('Authored Stvor source branch left its inspected trunk');if(!best||best.station<1||best.station>total-1)throw Error('Stvor branch has no actual interior source junction');return best;
}
function stvorCurrentPhysicalJunctions(profiles,bindings){
 return bindings.map(v=>{if(v.zone!=='z_09_13'||!['gate_west','gate_north'].includes(v.trunk))return v;const p=profiles.find(p=>p.zoneId===v.zone),trunk=p?.corridors.find(c=>c.id===p.zoneId+'_'+v.trunk);if(!trunk?.points?.length)throw Error('Missing existing Stvor junction trunk at its physical phase');let controls=trunk.points;if(v.turn){let distance=0;controls=trunk.points.filter((point,i)=>{if(i)distance+=Math.hypot(point.x-trunk.points[i-1].x,point.z-trunk.points[i-1].z);return i>=5&&i+5<trunk.points.length&&distance>=2*v.turn.radius;});if(!controls.length)throw Error('Stvor bank turn lacks full-radius incoming run');}const point=controls.reduce((a,b)=>Math.hypot(a.x-v.branch.x,a.z-v.branch.z)<=Math.hypot(b.x-v.branch.x,b.z-v.branch.z)?a:b);if(Math.hypot(point.x-v.branch.x,point.z-v.branch.z)>(v.turn?9.11:8))throw Error('Stvor bank branch left its inspected junction');const branch={x:point.x,z:point.z};return{...v,branch,turn:v.turn?{...v.turn,...branch}:v.turn};});
}

// One physical bank approach, with retained authored road IDs as its stages.
// Intermediate stage boundaries are not separate height anchors or landings.
function stvorFinishAccess(plan,profiles,field,engineering){
 if(plan?.schema!=='roa.stvorHydrology.v1')throw Error('Missing authored Stvor hydrology');
 const {gradeRoad,shareCorridors,routeHasCloseReturn}=require('./sector-grading');
 const p=profiles.find(v=>v.zoneId==='z_09_13'),base=plan.engineering.serviceApproach.id;
 if(!p)throw Error('Missing Stvor west-bank profile');
 const roads=[1,2,3,4,5].map(i=>p.roads.find(r=>r.id===base+'_'+i));
 if(roads.some(r=>!r))throw Error('Missing authored Stvor service road IDs');
 const id=p.zoneId+'_'+base,obsolete=new Set([id,...[2,3,4,5].map(i=>p.zoneId+'_'+base+'_'+i)]);
 for(const q of profiles)q.corridors=(q.corridors||[]).filter(c=>!obsolete.has(c.id));
 const west=p.corridors.find(c=>c.id===p.zoneId+'_gate_west'),east=p.corridors.find(c=>c.id===p.zoneId+'_gate_east');
 if(!west?.points?.length||!east?.points?.length)throw Error('Missing physical Stvor bank roads');
 const local=({x,y})=>({x:(x-p.mapMinX-p.mapSpan/2)/p.mapSpan*p.width,z:(p.mapMinY+p.mapSpan/2-y)/p.mapSpan*p.depth});
 const mapX=v=>p.mapMinX+(v.x/p.width+.5)*p.mapSpan;
 stvorCurrentGate(profiles,p.zoneId,'west');stvorCurrentGate(profiles,p.zoneId,'east');
 const branch=east.points.findIndex(v=>mapX(v)>=194.35);
 if(branch<1)throw Error('Missing Shandor bank approach');
 const contact=local({x:197.4,y:261.85}),end=local(plan.engineering.serviceApproach.points.at(-1));
 const stage=stvorInsertX(west.points,roads[1].b.x),join=stvorInsertX(stage.points,roads[0].b.x);
 const route=[{...roads[0].b},...join.points.slice(0,join.index+1).reverse(),...east.points.slice(1,branch+1),
  local({x:195,y:263.8}),local({x:195.6,y:262.6}),contact,end].map(({x,z})=>({x,z}));
 if(routeHasCloseReturn(route,roads[1].halfWidth))throw Error('Stvor bank approach returns into its earthwork');
 const combined={id:base,type:'road',halfWidth:roads[1].halfWidth,a:route[0],b:route.at(-1),points:route};
 const corridor=gradeRoad(p,field,combined,.4,4,true,0,true);
 const closest=point=>{let index=-1,d=Infinity;for(let i=0;i<corridor.points.length;i++){const v=corridor.points[i],distance=Math.hypot(v.x-point.x,v.z-point.z);if(distance<d){d=distance;index=i;}}if(d>.1)throw Error('Stvor service stage misses common controls');return index;};
 const cuts=[0,closest(stage.point),closest(west.points[0]),closest(contact),corridor.points.length-1];
 for(let i=1;i<cuts.length;i++)if(cuts[i]<=cuts[i-1])throw Error('Stvor service stages are not consecutive');
 for(let i=0;i<4;i++){
  const road=roads[i+1];road.points=corridor.points.slice(cuts[i],cuts[i+1]+1).map(({x,z})=>({x,z}));
  road.a={...road.points[0]};road.b={...road.points.at(-1)};road.earthworkId=id;road.blocked=false;
 }
 const owners=new Map();for(const q of profiles)for(const c of q.corridors||[])if(c.id.startsWith(q.zoneId+'_'))owners.set(c.id,{p:q,c});
 owners.set(id,{p,c:corridor});shareCorridors(profiles,owners);
 const report={zone:p.zoneId,earthworkId:id,roadIds:roads.slice(1).map(r=>r.id),cuts,points:corridor.points.length};
 if(engineering){
  // The shared structural deck needs one level crossing at the sector edge.
  // Interpolate to unchanged outer controls, so repeat authoring is identical.
  const bridgeSurface=require('../../src/server/sector-surface');
  const copies=profiles.flatMap(q=>(q.bridges||[]).filter(b=>b.id==='shandor_service_bridge').map(b=>({p:q,b})));
  if(copies.length!==2)throw Error('Missing shared Shandor structural deck copies');
  const canonical=copies.find(v=>v.p.zoneId==='z_09_13');
  if(!canonical)throw Error('Missing Shandor structural deck owner');
  const maps=canonical.b.points.map(v=>({...bridgeSurface.mapPoint(canonical.p,v.x,v.z),height:canonical.p.datum+v.h/canonical.p.gain}));
  const boundary=canonical.b.boundaryEnds.find(v=>Math.abs(bridgeSurface.mapPoint(canonical.p,v.x,v.z).x-200)<1e-5);
  if(!boundary)throw Error('Missing fixed Shandor bridge boundary');
  const level=canonical.p.datum+boundary.h/canonical.p.gain;
  const left=maps.filter(v=>v.x<=198.5).at(-1),right=maps.find(v=>v.x>=201.5);
  if(!left||!right)throw Error('Shandor bridge lacks structural taper controls');
  for(const copy of copies){
   if(copy.b.points.length!==maps.length||Math.abs(copy.b.halfWidth/copy.p.gain-canonical.b.halfWidth/canonical.p.gain)>1e-8)
    throw Error('Shandor shared deck dimensions disagree');
   for(let i=0;i<maps.length;i++){
    const v=copy.b.points[i],m=bridgeSurface.mapPoint(copy.p,v.x,v.z),source=maps[i];
    if(Math.hypot(m.x-source.x,m.y-source.y)>1e-6||Math.abs(copy.p.datum+v.h/copy.p.gain-source.height)>1e-6)
     throw Error('Shandor shared control heights disagree');
    if(m.x<=left.x||m.x>=right.x)continue;
    let height=level;
    if(m.x<199.5)height=left.height+(level-left.height)*(m.x-left.x)/(199.5-left.x);
    if(m.x>200.5)height=level+(right.height-level)*(m.x-200.5)/(right.x-200.5);
    v.h=(height-copy.p.datum)*copy.p.gain;
   }
  }
  report.bridgeTransition={id:canonical.b.id,levelWorld:level,flatMinMapX:199.5,flatMaxMapX:200.5,outerControls:[left,right]};
  // The deck plateau is real source geometry. Rebuild the existing incoming
  // owner controls on it before the opposite dry road is constructed.
  const incomingRoad=p.roads.find(r=>r.id==='gate_east'),incomingId=p.zoneId+'_gate_east';
  if(!incomingRoad||incomingRoad.points.length!==east.points.length)throw Error('Missing paired Shandor incoming controls');
  const incomingXY=incomingRoad.points.map(({x,z})=>({x,z}));
  p.corridors=p.corridors.filter(c=>c.id!==incomingId);
  const incoming=gradeRoad(p,field,incomingRoad,.4,4,true,0,true);
  const nearestOriginal=v=>Math.min(...incomingXY.slice(1).map((b,i)=>require('../../src/server/sector-surface').segmentDistance(v.x,v.z,incomingXY[i],b).distance)); if(incoming.points.some(v=>nearestOriginal(v)>1e-8)||incomingXY.some(v=>!incoming.points.some(w=>Math.hypot(v.x-w.x,v.z-w.z)<1e-8)))throw Error('Paired Shandor source regrade moved actual polyline');
  p.corridors.push(incoming);
  report.pairedShandorIncoming={id:incomingId,points:incoming.points.length,actualDeckSource:true,sourceXZUnchanged:true};
  const city=profiles.find(v=>v.zoneId==='z_08_13'),gate=city?.roads.find(r=>r.id==='gate_east');
  const binding=engineering.roadPhysicalBindings?.find(v=>v.zone==='z_08_13'&&v.road==='gate_east');
  if(!gate||!binding?.route)throw Error('Missing authored Stvor city bridge approach');
  stvorCurrentGate(profiles,city.zoneId,'east');
  // Join the structural bridge axis before it climbs. The unchanged gate is
  // reached across its upper level deck, rather than beside the rising ramp.
  const route=gate.points.filter(v=>v.x<=76).map(({x,z})=>({x,z}));
  const upper=[{x:77.5,z:0},{x:79,z:1},{...gate.b}],surface=require('../../src/server/sector-surface');
  const decks=upper.map(v=>surface.bridgeAt(city,v.x,v.z));
  if(decks.some(b=>b?.id!=='stvor_east_service_approach'))throw Error('Stvor city gate lacks a continuous structural deck');
  const heights=upper.map((v,i)=>surface.bridgeHeight(decks[i],v.x,v.z));
  if(Math.max(...heights)-Math.min(...heights)>.01)throw Error('Stvor city gate return is not on a level deck');
  const bridge=decks[0],head=bridge.points?.[0]||bridge.a,landingId='stvor_east_bridgehead_soil_contact';
  // Nearby side-ramp blending must not leave a soil step at the concrete head.
  // This dry clearance only lowers the last 7 m of soil to its level deck.
  city.foundations=city.foundations.filter(f=>f.id!==landingId);
  city.foundations.push({id:landingId,worldKey:city.zoneId+'_'+landingId,x:head.x-1.75,z:head.z,
   halfX:1.75,halfZ:bridge.halfWidth,blend:4,height:head.h,afterRoads:true,cutOnly:true});
  route.push(...upper);
  const cityId=city.zoneId+'_'+gate.id;
  for(const q of profiles)q.corridors=q.corridors.filter(c=>c.id!==cityId);
  gate.points=route;
  const cityCorridor=gradeRoad(city,field,gate,binding.preferredGrade,binding.landing,true,0,true);
  const updated=new Map();for(const q of profiles)for(const c of q.corridors||[])if(c.id.startsWith(q.zoneId+'_'))updated.set(c.id,{p:q,c});
  updated.set(cityId,{p:city,c:cityCorridor});shareCorridors(profiles,updated);
  report.cityApproach={zone:city.zoneId,road:gate.id,points:cityCorridor.points.length,endpoint:{...gate.b},soilContact:landingId};
  const corrections=new Map([[binding.zone+'/'+binding.road,route.map(({x,z})=>[x,z])]]);
  const guardedRoad=(zone,name)=>{if(name.startsWith('gate_'))return stvorCurrentGate(profiles,zone,name.slice(5));const q=profiles.find(v=>v.zoneId===zone),r=q?.roads.find(v=>v.id===name),gate=stvorCurrentGate(profiles,zone,'west');if(name!=='tesma_service_road_1'||!r||Math.hypot(r.a.x+122.66667,r.a.z+160)>.01||Math.hypot(r.b.x-gate.b.x,r.b.z-gate.b.z)>.01)throw Error('Unexpected fixed Stvor service portal '+zone+'/'+name);return r;};
  guardedRoad('z_09_13','gate_west');
  // Use the already solved bank road, including the actual gate offset.
  corrections.set('z_09_13/gate_west',west.points.map(({x,z})=>[x,z]));
  const tesma=engineering.roadPhysicalBindings.find(v=>v.zone==='z_09_13'&&v.road==='tesma_service_road_1');
  guardedRoad('z_09_13','tesma_service_road_1');
  corrections.set('z_09_13/tesma_service_road_1',p.roads.find(r=>r.id==='tesma_service_road_1').points.map(({x,z})=>[x,z]));
  const south=engineering.roadPhysicalBindings.find(v=>v.zone==='z_08_13'&&v.road==='gate_south');
  guardedRoad('z_08_13','gate_south');
  corrections.set('z_08_13/gate_south',city.roads.find(r=>r.id==='gate_south').points.map(({x,z})=>[x,z]));
  const north=engineering.roadPhysicalBindings.find(v=>v.zone==='z_08_14'&&v.road==='gate_north');
  guardedRoad('z_08_14','gate_north');
  corrections.set('z_08_14/gate_north',profiles.find(p=>p.zoneId==='z_08_14').roads.find(r=>r.id==='gate_north').points.map(({x,z})=>[x,z]));
  guardedRoad('z_08_13','gate_north');
  corrections.set('z_08_13/gate_north',city.roads.find(r=>r.id==='gate_north').points.map(({x,z})=>[x,z]));
  const dry=engineering.roadDryBindings.find(v=>v.zone==='z_09_14'&&v.road==='gate_north');
  guardedRoad('z_09_14','gate_north');
  if(!dry?.route)throw Error('Missing Stvor dry bank contour');
  const shandor=profiles.find(v=>v.zoneId==='z_10_13'),shandorGate=shandor?.roads.find(v=>v.id==='gate_west');
  if(!shandorGate||Math.hypot(shandorGate.a.x+12,shandorGate.a.z-116)>.01||Math.hypot(shandorGate.b.x+160,shandorGate.b.z-107.225806)>.01)
   throw Error('Unexpected fixed Shandor gate');
  const arrival=shandor.foundations.find(f=>!f.foreign&&f.id==='arrival_junction'),deckId='stvor_shandor_crest_service_deck';
  if(!arrival||Math.hypot(arrival.x+12,arrival.z-116)>.01)throw Error('Missing structural Shandor landing');
  const crest=(plan.dam.crestWorld-shandor.datum)*shandor.gain;
  const deckPoints=[{x:-24,z:119,h:crest},{x:0,z:119,h:crest}];
  shandor.bridges=shandor.bridges.filter(b=>b.id!==deckId);
  shandor.bridges.push({id:deckId,type:'bridge',style:'dam',purpose:'Служебная площадка на верховой кромке плотины; опирается на её гребень.',
   halfWidth:8,a:deckPoints[0],b:deckPoints.at(-1),height:crest,points:deckPoints});
  const shandorBinding=engineering.roadDryBindings.find(v=>v.zone===shandor.zoneId&&v.road===shandorGate.id);
  if(!shandorBinding||!Number.isFinite(shandorBinding.radius)||shandorBinding.radius<=0)throw Error('Missing full-width Shandor source intent');
  const shandorBridge=shandor.bridges.find(b=>b.id==='shandor_service_bridge'),shandorHead=shandorBridge?.points?.at(-1);
  if(!shandorHead||Math.hypot(shandorHead.x+116,shandorHead.z-120)>.01||Math.abs(shandorBridge.halfWidth-7.2)>1e-8)throw Error('Unexpected Shandor structural bridge shandorHead');
  const axisStart=shandorBridge.points[0],axisX=shandorHead.x-axisStart.x;
  if(Math.abs(axisX)<1e-6)throw Error('Invalid Shandor structural approach axis');
  // Keep the full wheel band on the northern bearing terrace until it joins
  // the real bridge axis. The old direct chord clipped its southern soil face.
  const northControls=[shandorGate.a,{x:-40,z:124},{x:shandorHead.x+16,z:shandorHead.z+6},
   {x:shandorHead.x-2,z:shandorHead.z+4},{x:shandorHead.x-16,z:shandorHead.z-16*(shandorHead.z-axisStart.z)/axisX},shandorGate.b];
  const shandorPath=require('./city-road-layouts').sampleFillets(shandor,northControls,11,.35);
  const shandorRoute=shandorPath.map(({x,z})=>[x,z]);
  report.shandorNorthEntry={bridge:shandorBridge.id,head:{...shandorHead},controls:northControls,turnRadius:11,sourcePoints:shandorPath.length};
  report.structuralLanding={zone:shandor.zoneId,id:deckId,halfWidth:8,points:deckPoints};
  report.bindingCorrections=[...corrections.keys(),'z_09_14/gate_north','z_10_13/gate_west'];
  report.engineering={...engineering,
   roadDryBindings:engineering.roadDryBindings.map(v=>v===dry?{...v,route:[...v.route.slice(0,-1),[-112,160]]}:v.zone==='z_10_13'&&v.road==='gate_west'?{...v,route:shandorRoute}:v),
   roadPhysicalBindings:engineering.roadPhysicalBindings.map(v=>{
    if(v.zone==='z_09_13'&&['gate_west','gate_north'].includes(v.trunk)){
     const old=v.branch;if(!old)throw Error('Missing Stvor bank branch');
     if(v.turn&&(v.road!=='gate_south'||Math.hypot(old.x+20.803249995481565,old.z-13.568676645580126)>.01||v.turn.radius!==8))throw Error('Unexpected authored Stvor west-bank turn');
     const sourceRoad=stvorCurrentGate(profiles,p.zoneId,v.trunk.slice(5)),projection=stvorProjectJunction(sourceRoad.points,old,v.turn?9.11:8),branch=projection.point;
     (report.currentJunctionSources||(report.currentJunctionSources=[])).push({road:v.road,trunk:v.trunk,oldBranch:{...old},sourceBranch:{...branch},sourceProjectionDistance:projection.distance,sourceChainage:projection.station});
     return {...v,branch,turn:v.turn?{...v.turn,...branch}:v.turn};
    }
    return corrections.has(v.zone+'/'+v.road)?{...v,route:corrections.get(v.zone+'/'+v.road)}:v;
   })};
 }
 return report;
}
// Restore the exact existing north-stem landing after the tolerant network solve.
// No grade reserve, road control, fixed deck or endpoint is changed.
function stvorNormalizeNorthStem(profiles,field,engineering){
 const p=profiles.find(v=>v.zoneId==='z_09_13'),id='z_09_13_gate_north';
 const binding=engineering.roadPhysicalBindings.find(v=>v.zone===p?.zoneId&&v.road==='gate_east'&&v.trunk==='gate_north');
 const corridor=p?.corridors.find(c=>c.id===id);
 if(!binding||!corridor)throw Error('Missing shared Stvor north stem');
 const branch=corridor.points.findIndex(v=>Math.hypot(v.x-binding.branch.x,v.z-binding.branch.z)<.01);
 if(branch<1||branch>=corridor.points.length-1)throw Error('Missing actual Stvor stem branch');
 const old=corridor.points.map(v=>v.h),heights=old.slice(),surface=require('../../src/server/sector-surface');
 let maxDelta=0;
 for(let i=1;i<=branch;i++){
  const limit=corridor.limits[i];if(!Number.isFinite(limit)||limit<0)throw Error('Invalid fixed Stvor stem limit');
  heights[i]=Math.max(heights[i-1]-limit,Math.min(heights[i-1]+limit,heights[i]));
  const delta=Math.abs(heights[i]-old[i]);maxDelta=Math.max(maxDelta,delta);
  if(delta>1e-5||delta>1e-12&&surface.bridgeAt(p,corridor.points[i].x,corridor.points[i].z))
   throw Error('Stvor exact landing projection would change physical geometry');
 }
 const copies=[];
 for(const q of profiles)for(const copy of q.corridors||[])if(copy.id===id){
  if(copy.points.length!==corridor.points.length)throw Error('Stvor stem copy controls disagree');
  for(let i=0;i<heights.length;i++){
   const a=surface.mapPoint(p,corridor.points[i].x,corridor.points[i].z),b=surface.mapPoint(q,copy.points[i].x,copy.points[i].z);
   if(Math.hypot(a.x-b.x,a.y-b.y)>1e-6||Math.abs(q.datum+copy.points[i].h/q.gain-p.datum-old[i]/p.gain)>1e-8)
    throw Error('Stvor stem copy heights disagree');
  }
  copies.push(q.zoneId);
 }
 for(const q of profiles)for(const copy of q.corridors||[])if(copy.id===id)
  for(let i=1;i<=branch;i++)copy.points[i].h=q===p?heights[i]:(p.datum+heights[i]/p.gain-q.datum)*q.gain;
 return {id,branch,maxDelta,copies};
}
// Same dry/physical phase order as the generic finish, with one exact landing
// projection before the existing Stvor trunk is copied by its branch recipe.
function stvorResumeGradeAccess(profiles,field,engineering,{beforePhysicalPhase=()=>{}}={}){
 const gr=require('./sector-grading'),{reconcileJunctions}=require('./sector-junctions');
 const bindings=engineering.roadPhysicalBindings||[];
 gr.resumeGradeAccess(profiles,field,{...engineering,roadPhysicalBindings:[]});
 if(!bindings.length)return [];
 reconcileJunctions(profiles);
 const groups=[];
 for(const b of bindings){
  if(!Number.isInteger(b.phase)||b.phase<1)throw Error('Invalid physical road phase');
  if(!groups.length||groups.at(-1)[0].phase!==b.phase){
   if(groups.length&&b.phase!==groups.at(-1)[0].phase+1)throw Error('Physical road phases must be consecutive');
   groups.push([]);
  }
  groups.at(-1).push(b);
 }
 const receipts=[];
 for(let i=0;i<groups.length;i++){
  groups[i]=stvorCurrentPhysicalJunctions(profiles,groups[i]);
  const currentEngineering={...engineering,roadPhysicalBindings:groups.flat()};
  if(groups[i].some(v=>v.zone==='z_09_13'&&v.road==='gate_east'&&v.trunk==='gate_north'))
   receipts.push(stvorNormalizeNorthStem(profiles,field,currentEngineering));
  beforePhysicalPhase(groups[i][0].phase,{profiles,relief:field,engineering:currentEngineering});
  gr.applyRoadPhysicalBindings(profiles,field,groups[i]);
  if(i+1<groups.length)reconcileJunctions(profiles);
 }
 return receipts;
}
// Lower the dry soil shoulder to the existing inclined structural deck.
// Apply after final bank treatments, without changing any solved road controls.
function stvorFinalSoilContacts(profiles,field){
 const p=profiles.find(v=>v.zoneId==='z_09_13'),bridge=p?.bridges.find(b=>b.id==='stvor_east_service_approach');
 if(!bridge?.points?.length||Math.hypot(bridge.a.x+184,bridge.a.z)>.01||Math.hypot(bridge.b.x+136,bridge.b.z)>.01||Math.abs(bridge.halfWidth-8.8)>1e-8)
  throw Error('Unexpected structural Tesma bridge soil contact');
 const surface=require('../../src/server/sector-surface'),id='stvor_tesma_east_bridge_soil_contact';
 const pad={id,worldKey:p.zoneId+'_'+id,x:-147.5,z:-9.6,halfX:6,halfZ:2.1,blend:2,
  shape:'ellipse',height:surface.bridgeHeight(bridge,-147.5,0),afterRoads:true,cutOnly:true,
  levelPoints:bridge.points.map(v=>({...v}))};
 for(const x of [pad.x-pad.halfX-pad.blend,pad.x,pad.x+pad.halfX+pad.blend])
  for(const z of [pad.z-pad.halfZ-pad.blend,pad.z,pad.z+pad.halfZ+pad.blend])
   if(surface.waterAt(p,x,z,field).inside)throw Error('Tesma shoulder clearance would touch authored water');
 p.foundations=p.foundations.filter(f=>f.id!==id);p.foundations.push(pad);
 return {zone:p.zoneId,id,cutOnly:true,x:pad.x,z:pad.z,halfX:pad.halfX,halfZ:pad.halfZ,blend:pad.blend};
}

// Rebase the authored ore-bank walkway on its solved road, at the postgrade stage.
// Other recipes and the actual road/terrain profiles remain unchanged.
function stvorRebaseServiceWalkways(plan,profiles,field,engineering){
 const affected=new Set(plan.affectedSectors.map(v=>typeof v==='string'?v:v.zoneId));
 const surface=require('../../src/server/sector-surface'),receipts=[];
 const serviceWalkways=(engineering.serviceWalkways||[]).map(recipe=>{
  if(!affected.has(recipe.zone))return recipe;
  if(recipe.id!=='ore_bank_service_walkway'||recipe.zone!=='z_12_13'||recipe.road!=='gate_east'||recipe.track!=='resource_ore_walkway')
   throw Error('Unaudited Stvor service walkway '+recipe.id);
  const oldBranch=recipe.branch,end=recipe.controls.at(-1);
  if(!oldBranch||![oldBranch.x,oldBranch.z].every(Number.isFinite)||recipe.controls.length<2||recipe.controls.some(q=>![q.x,q.z].every(Number.isFinite)))throw Error('Missing authored ore-bank walkway controls');
  if(Math.abs(recipe.halfWidth-1.6)>1e-9||Math.abs(recipe.turnRadius-3.5)>1e-9||Math.hypot(end.x-73,end.z-14)>1e-9)
   throw Error('Ore-bank walkway authoring changed');
  const p=profiles.find(v=>v.zoneId===recipe.zone),road=p?.roads.find(v=>v.id===recipe.road&&!v.blocked);
  if(!road?.points?.length)throw Error('Missing solved ore-bank road');
  const branch=road.points.reduce((a,b)=>Math.hypot(a.x-oldBranch.x,a.z-oldBranch.z)<=Math.hypot(b.x-oldBranch.x,b.z-oldBranch.z)?a:b);
  const move=Math.hypot(branch.x-oldBranch.x,branch.z-oldBranch.z);
  if(move>12.12)throw Error('Ore-bank road moved beyond inspected corridor');
  const controls=[{x:branch.x,z:branch.z},...recipe.controls.slice(1).map(({x,z})=>({x,z}))];
  const h0=surface.groundHeight(p,field,branch.x,branch.z,false)+.1;
  const h1=surface.groundHeight(p,field,end.x,end.z,false)+.1;
  let length=0;const distances=[0];
  for(let i=1;i<controls.length;i++){length+=Math.hypot(controls[i].x-controls[i-1].x,controls[i].z-controls[i-1].z);distances.push(length);}
  if(length<1||Math.abs(h1-h0)/length>.9)throw Error('Ore-bank walkway cannot meet its dry landings');
  controls.forEach((q,i)=>{q.h=h0+(h1-h0)*distances[i]/length;});
  for(const q of controls)if(surface.isWaterAt(p,q.x,q.z,recipe.halfWidth,field))throw Error('Ore-bank walkway touches water');
  receipts.push({id:recipe.id,zone:recipe.zone,oldBranch,branch:{x:branch.x,z:branch.z},move,controls:controls.map(v=>({...v})),halfWidth:recipe.halfWidth,endpointGap:.1});
  return {...recipe,branch:{x:branch.x,z:branch.z},controls};
 });
 return {engineering:{...engineering,serviceWalkways},receipts};
}

module.exports={stvorRebaseServiceWalkways,stvorJunctionWaterTreatment,stvorPrepareAccess,stvorFinishAccess,stvorNormalizeNorthStem,stvorResumeGradeAccess,stvorFinalSoilContacts};

module.exports.stvorCurrentGate=stvorCurrentGate;
module.exports.stvorInsertX=stvorInsertX;
module.exports.stvorProjectJunction=stvorProjectJunction;
module.exports.stvorCurrentPhysicalJunctions=stvorCurrentPhysicalJunctions;
