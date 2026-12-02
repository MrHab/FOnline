'use strict';
// One registry for every authored road/track/service/rail route. Diagnostics
// preserve intent and IDs; they do not create routes or accept native physics.
const {mapPoint,segmentDistance,groundHeight,bridgeAt,bridgeHeight}=require('../../src/server/sector-surface');
const {optimizeGrade,hullSamples,assertCityControlProfile,sampleFillets,bounded,cityGateControls}=require('./city-road-layouts');
const geometryGuards=require('./sector-authored-road-bypass');
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const newWorldPhases=new WeakMap();
const opposite={north:'south',south:'north',east:'west',west:'east'};
const distance=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z);
const group=type=>type==='railway'?'rail':['road','track','service_tunnel'].includes(type)?'auto':'utility';
const normalizedH=(p,h)=>p.datum+h/p.gain;
const polylineIndexes=new WeakMap();
function atPolyline(points,v){if(!points?.length)return null;let index=polylineIndexes.get(points);if(!index){index=new Map();for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i];for(let x=Math.floor((Math.min(a.x,b.x)-2)/16);x<=Math.floor((Math.max(a.x,b.x)+2)/16);x++)for(let z=Math.floor((Math.min(a.z,b.z)-2)/16);z<=Math.floor((Math.max(a.z,b.z)+2)/16);z++){const key=x+','+z;if(!index.has(key))index.set(key,[]);index.get(key).push(i);}}polylineIndexes.set(points,index);}const nearby=index.get(Math.floor(v.x/16)+','+Math.floor(v.z/16)),segments=nearby||Array.from({length:points.length-1},(_,i)=>i+1);let best=null;for(const i of segments){const a=points[i-1],b=points[i],hit=segmentDistance(v.x,v.z,a,b);if(!best||hit.distance<best.distance)best={distance:hit.distance,h:Number.isFinite(a.h)&&Number.isFinite(b.h)?a.h+(b.h-a.h)*hit.t:null,kind:a.kind||b.kind};}if(nearby&&best&&best.distance>2){for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i],hit=segmentDistance(v.x,v.z,a,b);if(hit.distance<best.distance)best={distance:hit.distance,h:Number.isFinite(a.h)&&Number.isFinite(b.h)?a.h+(b.h-a.h)*hit.t:null,kind:a.kind||b.kind};}}return best;}
function routeSource(p,r){const rail=r.type==='railway'?(p.railInfrastructure||[]).find(x=>!x.foreign&&(x.sourceRoadId===r.id||x.id===p.zoneId+'_'+r.id)):null;return rail?{points:rail.points,basis:'authored-rail-infrastructure'}:{points:r.points?.length?r.points:[r.a,r.b],basis:'road-controls'};}
function routeHeight(p,r,v,field,heightAt){const source=routeSource(p,r);if(r.type==='railway'){const hit=atPolyline(source.points,v),h=hit?.h;if(Number.isFinite(h))return{h,basis:source.basis,layer:hit.kind==='tunnel'?'rail-tunnel':hit.kind==='viaduct'?'rail-viaduct':'ground-rail'};}
 const c=(p.corridors||[]).find(c=>c.id===p.zoneId+'_'+r.id),own=c?atPolyline(c.points,v):null;
 if(own&&own.distance<=c.halfWidth+1e-6&&Number.isFinite(own.h)){const deck=bridgeAt(p,v.x,v.z);return{h:own.h,basis:'authored-own-corridor',layer:deck&&deck.style!=='railViaduct'&&Math.abs(bridgeHeight(deck,v.x,v.z)-own.h)<=.05?'auto-deck':'ground-auto'};}
 // A railway viaduct may be above the car. Never use its deck as auto support.
 const b=bridgeAt(p,v.x,v.z);if(b&&b.style!=='railViaduct'&&group(r.type)==='auto')return{h:bridgeHeight(b,v.x,v.z),basis:'authored-auto-deck',layer:'auto-deck',bridgeId:b.id};
 const h=heightAt?heightAt(p,v,r):groundHeight(p,field,v.x,v.z,true);
 return{h,basis:heightAt?'provided-terrain':'analytic-ground',layer:group(r.type)==='utility'?'utility':'ground-auto'};
}
function vehicles(catalog){return catalog.vehicles.map(v=>{const speed=Math.max(...v.tiers.map(t=>t.speed));return{id:v.itemId,kind:v.kind,hull:{...v.hull},maxSpeed:speed,turnFullDeg:v.turnFullDeg,sourceFullSteeringRadius:speed/(v.turnFullDeg*Math.PI/180)};});}
function createWorldRoadNetwork(catalog,{graph,globalMap={infrastructure:[]},vehicleCatalog={vehicles:[]},heightAt,autoReviewGrade=.18,railReviewGrade=.04,sampleStep=1,seamToleranceWorld=1e-5}={}){
 if(!Array.isArray(catalog.profiles)||!graph?.zones)throw new Error('World network needs actual profiles and zone graph');
 if(!(sampleStep>0))throw new Error('Invalid route sample step');const nodes=[],routes=[],defects=[],links=[],profileMap=new Map(catalog.profiles.map(p=>[p.zoneId,p])),routeMap=new Map(),nodeBuckets=new Map();
 function node(p,r,v,tag){const w=mapPoint(p,v.x,v.z),support=routeHeight(p,r,v,catalog.relief,heightAt),h=normalizedH(p,support.h),kind=group(r.type),key=kind+':'+w.x.toFixed(5)+':'+w.y.toFixed(5),peers=nodeBuckets.get(key)||[];const old=peers.find(n=>Math.abs(n.world.h-h)<=seamToleranceWorld);if(old){old.members.push({zone:p.zoneId,road:r.id,tag});return old.id;}const n={id:p.zoneId+'/'+r.id+'/'+tag,transport:kind,world:{...w,h},layer:support.layer,members:[{zone:p.zoneId,road:r.id,tag}]};nodes.push(n);peers.push(n);nodeBuckets.set(key,peers);return n.id;}
 for(const p of catalog.profiles)for(const r of p.roads||[]){const source=routeSource(p,r),points=source.points;if(!points||points.length<2){defects.push({type:'missing_route_geometry',zone:p.zoneId,road:r.id});continue;}
  let length=0,maxGrade=0,worst=null,previous=null,sourceBounds=0,samples=0,heading=null,minRadius=Infinity;const layerSegments=[];
  for(let i=0;i<points.length;i++)if(!points[i]||!Number.isFinite(points[i].x)||!Number.isFinite(points[i].z)||Math.abs(points[i].x)>p.width/2+1e-5||Math.abs(points[i].z)>p.depth/2+1e-5)sourceBounds++;
  for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i],run=distance(a,b),count=Math.max(1,Math.ceil(run/sampleStep));length+=run;for(let j=i===1?0:1;j<=count;j++){const v={x:a.x+(b.x-a.x)*j/count,z:a.z+(b.z-a.z)*j/count},support=routeHeight(p,r,v,catalog.relief,heightAt);samples++;if(layerSegments.at(-1)?.layer!==support.layer)layerSegments.push({layer:support.layer,local:{...v,h:support.h},basis:support.basis});if(previous){const ds=distance(v,previous);if(ds>1e-8){const grade=Math.abs(support.h-previous.h)/ds;if(grade>maxGrade){maxGrade=grade;worst={from:{x:previous.x,z:previous.z,h:previous.h},to:{...v,h:support.h},basis:support.basis};}}}previous={...v,h:support.h};}
   if(i>1){const old=points[i-2],u={x:a.x-old.x,z:a.z-old.z},v={x:b.x-a.x,z:b.z-a.z},cross=Math.abs(u.x*v.z-u.z*v.x),abc=distance(old,b);if(cross>1e-8)minRadius=Math.min(minRadius,distance(old,a)*distance(a,b)*abc/(2*cross));}
  }
  const trace=(globalMap.infrastructure||[]).find(t=>r.id===t.id||r.id.startsWith(t.id+'_'));
  const row={id:p.zoneId+'/'+r.id,zone:p.zoneId,road:r.id,type:r.type,purpose:r.purpose??null,sourceTrace:trace?.id??null,sourceTraceType:trace?.type??null,transport:group(r.type),start:node(p,r,points[0],'start'),end:node(p,r,points.at(-1),'end'),width:2*r.halfWidth,widthWorld:2*r.halfWidth/p.width*p.mapSpan,length,samples,maxGrade,worst,minControlRadius:Number.isFinite(minRadius)?minRadius:null,sourceBounds,pointsSource:source.basis,layerSegments,blocked:r.blocked===true,status:'diagnostic_not_native_acceptance'};
  routes.push(row);routeMap.set(row.id,row);if(sourceBounds)defects.push({type:'route_controls_outside_profile',route:row.id,count:sourceBounds});if(row.blocked)defects.push({type:'source_route_marked_blocked',route:row.id});
  const review=group(r.type)==='rail'?railReviewGrade:group(r.type)==='auto'?autoReviewGrade:null;if(review!==null&&maxGrade>review+1e-5)defects.push({type:'grade_needs_design_review',route:row.id,grade:maxGrade,reviewGrade:review,worst,meaning:'Project-quality review, not impassability or regulatory failure'});
  if(r.type==='railway'&&source.points.some(v=>v.kind==='tunnel')&&source.points.at(-1).kind==='tunnel'&&Math.abs(source.points.at(-1).x)<p.width/2-1&&Math.abs(source.points.at(-1).z)<p.depth/2-1)defects.push({type:'interior_tunnel_end_needs_functional_interface',route:row.id,end:source.points.at(-1)});
 }
 // Actual graph edges are paired once, using existing route endpoints on both
 // sides. We neither invent an edge nor average mismatching datum heights.
 const nativeAdapters=catalog.profiles.filter(p=>p.legacyDam).map(p=>({zone:p.zoneId,source:'legacyDam-native-scene',status:'requires_preserved_native_movement_adapter',gates:(p.gates||[]).map(g=>{const support=routeHeight(p,{id:'@native-gate-'+g.side,type:'track',a:g.entry,b:g.boundary},g.boundary,catalog.relief,heightAt);return{side:g.side,entry:g.entry,boundary:g.boundary,world:{...mapPoint(p,g.boundary.x,g.boundary.z),h:normalizedH(p,support.h)},heightBasis:support.basis};})}));
 const seen=new Set();for(const z of graph.zones)for(const[side,e]of Object.entries(z.edges||{})){if(!e.open)continue;const key=[z.id,e.to].sort().join('|');if(seen.has(key))continue;seen.add(key);const p=profileMap.get(z.id),q=profileMap.get(e.to),back=graph.zones.find(v=>v.id===e.to)?.edges?.[opposite[side]],a=routeMap.get(z.id+'/gate_'+side),b=routeMap.get(e.to+'/gate_'+opposite[side]);if(!p||!q||!a||!b||!back?.open||back.to!==z.id){defects.push({type:(p?.legacyDam||q?.legacyDam)?'legacy_native_gate_requires_adapter':'open_graph_gate_missing_pair',zone:z.id,side,to:e.to});continue;}const na=nodes.find(n=>n.id===a.end),nb=nodes.find(n=>n.id===b.end);const gapXZ=Math.hypot(na.world.x-nb.world.x,na.world.y-nb.world.y),gapH=Math.abs(na.world.h-nb.world.h);links.push({kind:'graph-gate',a:a.id,b:b.id,worldGapXZ:gapXZ,worldGapH:gapH,sourceOpen:true,status:gapXZ<=seamToleranceWorld&&gapH<=seamToleranceWorld?'source_seam_consistent':'requires_paired_seam_solve'});if(gapXZ>seamToleranceWorld||gapH>seamToleranceWorld)defects.push({type:'paired_gate_seam_mismatch',zone:z.id,to:e.to,gapXZ,gapH,a:na.world,b:nb.world});}
 // A route end may meet the middle of another road (facility/service branch).
 // Record only a compatible physical layer, leaving auto/rail crossings typed.
 for(const r of routes){const p=profileMap.get(r.zone),original=(p.roads||[]).find(x=>x.id===r.road),ends=[['start',routeSource(p,original).points[0]],['end',routeSource(p,original).points.at(-1)]];for(const[tag,v]of ends){const pointH=routeHeight(p,original,v,catalog.relief,heightAt).h;for(const other of p.roads||[]){if(other.id===r.road||group(other.type)!==r.transport)continue;const hit=atPolyline(routeSource(p,other).points,v);if(hit?.distance>1e-4||!hit)continue;const h=routeHeight(p,other,v,catalog.relief,heightAt).h;if(Math.abs(h-pointH)>seamToleranceWorld*p.gain)continue;const id=p.zoneId+'/'+other.id;if(!routeMap.has(id))continue;links.push({kind:'route-end-to-trunk',a:r.id,b:id,end:tag,local:{...v,h:pointH},status:'authored_source_join'});}}}
 const bridgeApproaches=[],overUnder=[];const bridgeSeen=new Set();
 for(const p of catalog.profiles)for(const b of p.bridges||[]){if(bridgeSeen.has(b.id))continue;bridgeSeen.add(b.id);const type=b.style==='railViaduct'?'rail':'auto';const ends=[b.points?.[0]||b.a,b.points?.at(-1)||b.b];for(let ei=0;ei<ends.length;ei++){const v=ends[ei],w=mapPoint(p,v.x,v.z),h=normalizedH(p,Number.isFinite(v.h)?v.h:bridgeHeight(b,v.x,v.z)),matches=[];for(const q of catalog.profiles){if(w.x<q.mapMinX-1e-6||w.x>q.mapMinX+q.mapSpan+1e-6||w.y<q.mapMinY-1e-6||w.y>q.mapMinY+q.mapSpan+1e-6)continue;const local={x:((w.x-q.mapMinX)/q.mapSpan-.5)*q.width,z:(.5-(w.y-q.mapMinY)/q.mapSpan)*q.depth};for(const r of q.roads||[]){if(group(r.type)!==type)continue;const hit=atPolyline(routeSource(q,r).points,local);if(!hit||hit.distance>r.halfWidth+.05)continue;const support=routeHeight(q,r,local,catalog.relief,heightAt);if(Math.abs(normalizedH(q,support.h)-h)<=.05/q.gain)matches.push({zone:q.zoneId,road:r.id,basis:support.basis});}}bridgeApproaches.push({bridgeId:b.id,end:ei,transport:type,world:{...w,h},matches,status:matches.length?'source_end_matches_route':'requires_end_approach_design'});}}
 for(const p of catalog.profiles)for(const rail of(p.railInfrastructure||[]).filter(r=>!r.foreign))for(let i=0;i<rail.points.length;i++){const v=rail.points[i];if(v.kind!=='viaduct')continue;for(const r of p.roads||[]){if(group(r.type)!=='auto')continue;const hit=atPolyline(routeSource(p,r).points,v);if(!hit||hit.distance>r.halfWidth)continue;const h=routeHeight(p,r,v,catalog.relief,heightAt);overUnder.push({zone:p.zoneId,rail:rail.sourceRoadId||rail.id,auto:r.id,local:{x:v.x,z:v.z},upperRailPlaneH:v.h,lowerAutoH:h.h,planeGapMetres:v.h-h.h,status:'requires_native_underside_support_and_full_vehicle_sweep'});}}
 const counts={profiles:catalog.profiles.length,routes:routes.length,nodes:nodes.length,links:links.length,types:{},defects:{}};for(const r of routes)counts.types[r.type]=(counts.types[r.type]||0)+1;for(const d of defects)counts.defects[d.type]=(counts.defects[d.type]||0)+1;
 return{schema:'roa.worldRoadNetwork.v1',sourceHash:catalog.sourceHash??null,heightBasis:heightAt?'caller-terrain-provider':'authored-corridors/rail and analytic terrain fallback',scope:'all_existing_profile_routes',counts,globalTraces:(globalMap.infrastructure||[]).map(t=>({id:t.id,type:t.type,name:t.name,points:t.points,walkable:t.walkable,allowCrossingsWith:t.allowCrossingsWith,localRouteCount:routes.filter(r=>r.sourceTrace===t.id).length,status:routes.some(r=>r.sourceTrace===t.id)?'represented_in_catalog':t.walkable?'requires_local_producer_intent_review':'nonwalkable_overview_trace'})),vehicles:vehicles(vehicleCatalog),nativeAdapters,bridgeApproaches,overUnder,nodes,routes,links,defects,applyAllowed:false,nativeMovement:false};
}
function assertWorldRecipeScope(layouts,network){if(layouts.schema!=='roa.worldRoadLayouts.v1'||typeof layouts.enabled!=='boolean'||!Array.isArray(layouts.replacements))throw new Error('Invalid world road layouts');if(!layouts.enabled)return;const byId=new Map(network.routes.map(r=>[r.id,r]));for(const r of layouts.replacements){const actual=byId.get(r.zone+'/'+r.road);if(!actual)throw new Error('World replacement cannot invent route '+r.zone+'/'+r.road);if(r.state!=='solved'||!r.sourceTraceGuard||!r.sourceGeometryGuard||!r.functionalEndsGuard||!r.controlProfile)throw new Error('Unsolved world road replacement '+r.zone+'/'+r.road);if(r.type!==actual.type)throw new Error('World road transport intent changed without reviewed migration');}}
module.exports={createWorldRoadNetwork,routeSource,routeHeight,vehicles,assertWorldRecipeScope,optimizeTerrainRoadChain:optimizeGrade,hullSamples,assertCityControlProfile};

function roadEngineeringSource(engineering,zone,road){
 const lists=['roadPhysicalBindings','roadTurns','roadInitialGrades','roadContourBindings','roadForceGrade','roadTrunkBindings','roadCorridorBindings','roadDryBindings','siteTrunkBindings'];
 return Object.fromEntries(lists.map(key=>[key,(engineering[key]||[]).filter(r=>r.zone===zone&&(r.road===road||key==='siteTrunkBindings'&&r.trunk===road))]));
}
function prepareWorldRoadEngineering(engineering,bindings){
 if(!bindings.length)return engineering;
 const ids=new Set();for(const b of bindings){
  const id=b.zone+'/'+b.road;if(ids.has(id))throw Error('Duplicate early world road '+id);ids.add(id);
  if(b.inputStage!=='pregrade-design'||b.deferCore!==true||b.authoredRoute!==true||b.strictCityGrade!==true||!b.controlProfile)throw Error('Early road requires reviewed strict controls '+id);
  if(b.sourceEngineeringGuard?.schema!=='roa.worldRoadEngineeringSource.v1'||b.sourceEngineeringGuard.SHA256!==geometryGuards.digest(roadEngineeringSource(engineering,b.zone,b.road)))throw Error('Early road engineering intent changed '+id);
  if((engineering.roadDryBindings||[]).some(r=>r.zone===b.zone&&r.road===b.road))throw Error('Early road dry owner requires explicit joint redesign '+id);
 }
 const next={...engineering};
 for(const key of ['roadPhysicalBindings','roadTurns','roadInitialGrades','roadContourBindings','roadForceGrade'])next[key]=(engineering[key]||[]).filter(r=>!ids.has(r.zone+'/'+r.road));
 const phase=Math.max(0,...(engineering.roadPhysicalBindings||[]).map(r=>r.phase||0))+1;
 next.roadPhysicalBindings=[...next.roadPhysicalBindings,...bindings.map(b=>({...b,phase}))];return next;
}
function worldPhysicalBindings(layouts,profiles,{graph,globalMap,field,engineering,inputStage='post-core',root=path.resolve(__dirname,'../..')}={}){
 const network={routes:profiles.flatMap(p=>(p.roads||[]).map(r=>({id:p.zoneId+'/'+r.id,type:r.type})))};
 assertWorldRecipeScope(layouts,network);if(!layouts.enabled)return[];
 for(const r of layouts.replacements)if(![undefined,'post-core','pregrade-design'].includes(r.inputStage))throw Error('Unrecognized world road input stage');
 return layouts.replacements.filter(r=>(r.inputStage||'post-core')===inputStage).map(r=>{const p=profiles.find(p=>p.zoneId===r.zone),road=p.roads.find(x=>x.id===r.road);
  if(inputStage==='pregrade-design'){
   if(p.legacyDam)throw Error('Early world road cannot replace legacy native owner');
   if(!engineering||r.sourceEngineeringGuard?.schema!=='roa.worldRoadEngineeringSource.v1'||r.sourceEngineeringGuard.SHA256!==geometryGuards.digest(roadEngineeringSource(engineering,r.zone,r.road)))throw Error('Early road engineering intent changed '+r.zone+'/'+r.road);
  }
  if(!['track','road'].includes(road.type))throw new Error('Rail/utility replacement requires its own reviewed typed producer '+r.zone+'/'+r.road);
  if(JSON.stringify(r.functionalEndsGuard)!==JSON.stringify({a:road.a,b:road.b}))throw new Error('World road functional endpoints changed '+r.zone+'/'+r.road);
  if(!r.sourceObjectsSHA256)throw new Error('World road lacks native/source guard '+r.zone+'/'+r.road);
  let sourceGeometry=r.sourceGeometry;
  if(r.sourceGeometryPolicy==='current-generation-typed-products'){
    if(!field||geometryGuards.digest(field)!==r.sourceFieldSHA256)throw new Error('Stale world road source field '+r.zone+'/'+r.road);
    const constraintInputs=r.constraintInputs||layouts.constraintInputs;
    if(r.constraintManifestSHA256!==geometryGuards.digest(constraintInputs))throw new Error('World constraint manifest changed');
    if(!Array.isArray(constraintInputs)||!constraintInputs.length)throw new Error('Missing actual world road constraint input guards');
    for(const expected of constraintInputs){const relative=expected.path;if(typeof relative!=='string'||path.isAbsolute(relative)||relative.split(/[\\/]/).includes('..'))throw new Error('Invalid constraint source path');const actual=crypto.createHash('sha256').update(fs.readFileSync(path.join(root,relative))).digest('hex');if(actual!==expected.SHA256)throw new Error('World road constraint source changed '+relative);}
    if(JSON.stringify(geometryGuards.frame(p))!==JSON.stringify(r.sourceFrame))throw new Error('World road candidate frame changed '+r.zone+'/'+r.road);
    sourceGeometry=geometryGuards.staticSource(p,field);
    if(r.sourceKernelSHA256!==geometryGuards.digest(sourceGeometry.kernel))throw new Error('World candidate structural terrain changed '+r.zone+'/'+r.road);
    const phases=newWorldPhases.get(profiles)||new Map();
    phases.set(r.zone+'/'+r.road,{zoneId:p.zoneId,...geometryGuards.frame(p),foundations:structuredClone(p.foundations||[]),bridges:structuredClone(p.bridges||[])});newWorldPhases.set(profiles,phases);
  }else if(!sourceGeometry)throw new Error('Missing reviewed world road structural source guard');
  const guard=r.sourceTraceGuard;
  if(guard.kind==='infrastructure'){const trace=globalMap?.infrastructure?.find(t=>t.id===guard.id);if(!trace||JSON.stringify({id:trace.id,type:trace.type,points:trace.points})!==JSON.stringify(guard.source))throw new Error('World global trace changed '+r.zone+'/'+r.road);}
  else if(guard.kind==='gate'){const edge=graph?.zones?.find(z=>z.id===r.zone)?.edges?.[guard.side];if(JSON.stringify(edge)!==JSON.stringify(guard.edge))throw new Error('World gate intent changed '+r.zone+'/'+r.road);}
  else if(guard.kind!=='facility')throw new Error('Unrecognized functional trace guard '+r.zone+'/'+r.road);
  assertCityControlProfile(p,r.controlProfile,r.targetGrade);
  return{...r,sourceGeometry,authoredRoute:true,strictCityGrade:true,preserveControls:true,...(inputStage==='pregrade-design'?{deferCore:true}:{}),preferredGrade:r.targetGrade,route:r.controlProfile.points.map(v=>v.slice(0,2))};
 });
}
function assertInstalledWorldLayouts(profiles,layouts,field){
 if(!layouts.enabled)return;for(const r of layouts.replacements){const p=profiles.find(p=>p.zoneId===r.zone),c=p?.corridors.find(c=>c.id===r.zone+'_'+r.road);if(!c)throw new Error('Missing installed world corridor '+r.zone+'/'+r.road);assertCityControlProfile(p,{points:c.points.map(v=>[v.x,v.z,v.h]),limits:c.limits},r.targetGrade);if(c.points.length!==r.controlProfile.points.length||c.points.some((v,i)=>Math.hypot(v.x-r.controlProfile.points[i][0],v.z-r.controlProfile.points[i][1],v.h-r.controlProfile.points[i][2])>1e-6))throw new Error('World road controls changed '+r.zone+'/'+r.road);}
 if(layouts.replacements.length&&!field)throw new Error('Installed world roads require actual final support field');
 // Late typed earthworks may be legitimate products while still obstructing
 // an automobile. Check their actual combined analytic support, not only the
 // preserved control array. Native full hull/contact acceptance remains later.
 for(const r of layouts.replacements){const p=profiles.find(p=>p.zoneId===r.zone),points=r.controlProfile.points;for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i],count=Math.max(1,Math.ceil(Math.hypot(b[0]-a[0],b[1]-a[1])/.5));for(let j=0;j<=count;j++){const t=j/count,x=a[0]+(b[0]-a[0])*t,z=a[1]+(b[1]-a[1])*t,expected=a[2]+(b[2]-a[2])*t,actual=groundHeight(p,field,x,z,true);if(!Number.isFinite(actual)||Math.abs(actual-expected)>.04)throw new Error('Final world road support differs from solved controls '+r.zone+'/'+r.road+' '+JSON.stringify({x,z,expected,actual}));}}}
}
module.exports.worldPhysicalBindings=worldPhysicalBindings;
module.exports.roadEngineeringSource=roadEngineeringSource;
module.exports.prepareWorldRoadEngineering=prepareWorldRoadEngineering;
function worldPortalOverrides(layouts,profiles,{graph,globalMap,field,definitionOf}={}){
 if(!layouts.enabled)return[];
 const overrides=[],used=new Set();
 for(const recipe of layouts.portalRelocations||[]){
  if(recipe.schema!=='roa.worldRoadPortalRelocation.v1'||!recipe.id||!Number.isFinite(recipe.along)||recipe.along<=0||recipe.along>=1)throw Error('Invalid reviewed portal relocation');
  const opposite={north:'south',south:'north',east:'west',west:'east'}[recipe.side];
  if(!opposite)throw Error('Invalid reviewed portal side');
  const source=recipe.source;
  if(source?.fieldSHA256!==geometryGuards.digest(field)||source.globalInfrastructureSHA256!==geometryGuards.digest(globalMap?.infrastructure))throw Error('Stale reviewed portal field/global trace source');
  const pair=[[recipe.a,recipe.side],[recipe.b,opposite]],owners=pair.map(([zone,side])=>{
   const p=profiles.find(p=>p.zoneId===zone),edge=graph?.zones?.find(z=>z.id===zone)?.edges?.[side],expected=source.edges?.find(e=>e.zone===zone&&e.side===side),frame=source.frames?.find(f=>f.zone===zone);
   if(!p||p.legacyDam||!edge?.open||edge.to!==(zone===recipe.a?recipe.b:recipe.a)||geometryGuards.digest(edge)!==geometryGuards.digest(expected?.edge)||geometryGuards.digest(geometryGuards.frame(p))!==geometryGuards.digest(frame?.frame))throw Error('Stale or unpaired reviewed portal owner '+zone+'/'+side);
   const key=zone+'/'+side;if(used.has(key))throw Error('Duplicate reviewed portal owner '+key);used.add(key);
   const binding=layouts.replacements.find(r=>r.zone===zone&&r.road==='gate_'+side);
   if(binding?.state!=='solved'||binding.inputStage!=='pregrade-design'||binding.portalRelocationId!==recipe.id||!binding.controlProfile)throw Error('Reviewed portal needs both solved paired roads '+key);
   const boundary=side==='east'||side==='west'?{x:(side==='east'?1:-1)*p.width/2,z:(recipe.along-.5)*p.depth}:{x:(recipe.along-.5)*p.width,z:(side==='north'?1:-1)*p.depth/2};
   const controls=binding.controlProfile.points,end=controls.at(-1),approach=recipe.approaches?.find(v=>v.zone===zone);
   if(!Array.isArray(controls)||controls.length<2||controls.some(v=>!Array.isArray(v)||v.length!==3||!v.every(Number.isFinite)))throw Error('Reviewed portal has nonfinite/invalid controls');
   const endpoint=binding.functionalEndsGuard?.b;
   if(!end||![endpoint?.x,endpoint?.z].every(Number.isFinite)||Math.hypot(end[0]-boundary.x,end[1]-boundary.z)>1e-6||Math.hypot(endpoint.x-boundary.x,endpoint.z-boundary.z)>1e-6)throw Error('Reviewed portal endpoint differs from paired controls');
   if(typeof definitionOf!=='function'||binding.sourceObjectsSHA256!==geometryGuards.digest((definitionOf(p).objects||[]).map(geometryGuards.canonicalObject).sort((a,b)=>a.id.localeCompare(b.id))))throw Error('Reviewed portal native/source objects changed '+zone);
   if(!approach||![approach.entry,approach.gate].every(v=>v&&[v.x,v.z].every(Number.isFinite)&&Math.abs(v.x)<p.width/2&&Math.abs(v.z)<p.depth/2))throw Error('Reviewed portal needs bounded entry/gate');
   const commonH=p.datum+end[2]/p.gain;if(!Number.isFinite(commonH)||!Number.isFinite(recipe.commonWorldH)||Math.abs(commonH-recipe.commonWorldH)>1e-8)throw Error('Reviewed portal paired boundary height differs');
   let run=0;for(let i=controls.length-1;i>0&&run<4.05-1e-7;i--){const a=controls[i-1],b=controls[i];run+=Math.hypot(b[0]-a[0],b[1]-a[1]);if(Math.abs((p.datum+a[2]/p.gain)-commonH)>1e-8)throw Error('Reviewed portal lacks common flat contact');}
   if(run<4.05-1e-7)throw Error('Reviewed portal flat contact too short');
   const before=controls.at(-2),dx=end[0]-before[0],dz=end[1]-before[1];
   if(side==='east'&&!(dx>0&&Math.abs(dz)<1e-7)||side==='west'&&!(dx<0&&Math.abs(dz)<1e-7)||side==='north'&&!(dz>0&&Math.abs(dx)<1e-7)||side==='south'&&!(dz<0&&Math.abs(dx)<1e-7))throw Error('Reviewed portal contact is not normal to shared boundary');
   const hits=[approach.entry,approach.gate].map(point=>{let nearest={distance:Infinity};for(let i=1;i<controls.length;i++){const hit=segmentDistance(point.x,point.z,{x:controls[i-1][0],z:controls[i-1][1]},{x:controls[i][0],z:controls[i][1]});if(hit.distance<nearest.distance)nearest={...hit,index:i};}if(nearest.distance>.05)throw Error('Reviewed portal entry/gate misses actual road controls');return nearest;});
   if(hits[0].index+hits[0].t>hits[1].index+hits[1].t)throw Error('Reviewed portal entry/gate order reversed');
   const path=[{...approach.entry},...controls.slice(hits[0].index).map(v=>({x:v[0],z:v[1]}))];
   return {p,side,boundary,world:mapPoint(p,boundary.x,boundary.z),...approach,path};
  });
  if(Math.hypot(owners[0].world.x-owners[1].world.x,owners[0].world.y-owners[1].world.y)>1e-8)throw Error('Reviewed portal owners do not share actual boundary');
  if(!Array.isArray(recipe.junctionProducts)||recipe.junctionProducts.length!==2)throw Error('Reviewed portal needs exact derived junction provenance');
  for(const owner of owners){const product=recipe.junctionProducts.find(v=>v.zone===owner.p.zoneId&&v.side===owner.side);if(!product)throw Error('Missing paired derived junction product');if(product.expected!==null&&(product.expected?.id!=='gate_junction_'+owner.side||product.expected.worldKey!==owner.p.zoneId+'_gate_junction_'+owner.side||Math.hypot(product.expected.x-owner.boundary.x,product.expected.z-owner.boundary.z)>1e-8))throw Error('Cannot retire non-derived/native portal foundation');}
  overrides.push({id:recipe.id,a:recipe.a,b:recipe.b,side:recipe.side,along:recipe.along,owners:owners.map(v=>({zone:v.p.zoneId,side:v.side,entry:{...v.entry},gate:{...v.gate},path:v.path})),junctionProducts:structuredClone(recipe.junctionProducts)});
 }
 return overrides;
}
function retireWorldPortalJunctions(profiles,overrides){
 const products=overrides.flatMap(v=>v.junctionProducts),keys=new Set(products.map(v=>v.zone+'_gate_junction_'+v.side));
 if(!products.length)return {removed:[]};
 const expectedProfiles=profiles.map(p=>({...p,foundations:[]}));
 for(const product of products){const key=product.zone+'_gate_junction_'+product.side,p=profiles.find(p=>p.zoneId===product.zone),rows=p.foundations.filter(f=>!f.foreign&&(f.worldKey||p.zoneId+'_'+f.id)===key);
  if(product.expected===null){if(rows.length)throw Error('Unexpected derived portal pad '+key);continue;}
  if(rows.length!==1||geometryGuards.digest(rows[0])!==geometryGuards.digest(product.expected))throw Error('Derived portal junction provenance changed '+key);
  expectedProfiles.find(p=>p.zoneId===product.zone).foundations.push(structuredClone(product.expected));
 }
 require('./sector-engineering').shareFoundations(expectedProfiles);
 const removed=[];
 for(const p of profiles){const actual=p.foundations.filter(f=>keys.has(f.worldKey||p.zoneId+'_'+f.id)),expected=expectedProfiles.find(q=>q.zoneId===p.zoneId).foundations;
  if(geometryGuards.digest(actual)!==geometryGuards.digest(expected))throw Error('Shared derived portal junction provenance changed '+p.zoneId);
  for(const f of actual)removed.push({zone:p.zoneId,worldKey:f.worldKey,foreign:!!f.foreign});
 }
 for(const p of profiles)p.foundations=p.foundations.filter(f=>!keys.has(f.worldKey||p.zoneId+'_'+f.id));
 return {removed,preserved:'all other native/site/structural/abutment foundations'};
}
module.exports.worldPortalOverrides=worldPortalOverrides;
module.exports.retireWorldPortalJunctions=retireWorldPortalJunctions;
module.exports.assertInstalledWorldLayouts=assertInstalledWorldLayouts;

function serviceTraceAdapter(route,layouts){
 if(route.type!=='service_tunnel')return route;
 const adapter=(layouts.serviceTraceAdapters||[]).find(a=>a.traceId===route.id&&a.enabled===true);
 if(!adapter)return null;
 if(adapter.supportMode!=='single-ground'||adapter.coveredPlayableFloor!==false||route.walkable!==true||!Number.isFinite(route.width)||route.width<=0)throw new Error('Service trace requires reviewed exposed single-ground adapter '+route.id);
 return{...route,type:'track',halfWidthMap:route.width/2,purpose:adapter.purpose};
}
module.exports.serviceTraceAdapter=serviceTraceAdapter;

// A bounded, nonpublishing pass over actual existing owners. The caller supplies
// the post-geography terrain and fixed-structure/water/full-hull constraints.
// Failed owners remain explicit dependencies; no fallback grade or new road ID.
function solveWorldRoadCandidates(catalog,layouts,{heightAt,allowedAt,fixedHeightAt,validateSolved,routeFilter=()=>true,maxCutFill=Infinity}={}){
 if(typeof heightAt!=='function'||typeof allowedAt!=='function'||typeof fixedHeightAt!=='function')throw new Error('World solve needs terrain, no-fill/full-hull and fixed-structure providers');
 const results=[];for(const p of catalog.profiles)for(const r of p.roads||[]){if(group(r.type)!=='auto'||!routeFilter(p,r))continue;const points=routeSource(p,r).points;if(!points||points.length<2){results.push({zone:p.zoneId,road:r.id,state:'missing_geometry',applyAllowed:false});continue;}
  const junctions=(p.roads||[]).filter(other=>other!==r&&group(other.type)==='auto').flatMap(other=>[other.a,other.b]).filter(v=>distance(v,r.a)>1e-5&&distance(v,r.b)>1e-5&&atPolyline(points,v)?.distance<1e-5);
  // A half-truck-length common landing at actual nodes prevents separately
  // valid owners from producing a sharp crest or incompatible planes where
  // their earthwork kernels overlap. This is a game-scale design choice.
  const landings=[r.a,r.b,...junctions].map(v=>({...v,commonH:p.datum+heightAt(p,v,r)/p.gain})),landingRadius=layouts.junctionLandingRun??4.05;
  const failures=[];let best=null;
  for(const family of boundedRoadFamilies(p,r,{radius:layouts.turnRadiusCandidate??11})){
   try{
    for(const anchor of junctions){let nearest=null;for(let i=1;i<family.points.length;i++){const hit=segmentDistance(anchor.x,anchor.z,family.points[i-1],family.points[i]);if(!nearest||hit.distance<nearest.distance)nearest={...hit,i};}if(!nearest||nearest.distance>1e-5)throw new Error('Existing functional T junction needs explicit joint redesign '+JSON.stringify(anchor));if(nearest.t>1e-6&&nearest.t<1-1e-6)family.points.splice(nearest.i,0,{...anchor});}
    for(let i=0;i<family.points.length;i++){const a=family.points[Math.max(0,i-1)],b=family.points[Math.min(family.points.length-1,i+1)];family.points[i].yaw=Math.atan2(b.x-a.x,b.z-a.z);}
    const chain={owner:p.zoneId,road:r.id,legs:[{zone:p.zoneId,road:r.id,points:family.points}],seams:[]};
    const candidate=optimizeGrade(chain,catalog.profiles,(profile,v)=>heightAt(profile,v,r),{target:layouts.defaultAutoTargetGrade??.15,cityRampRun:layouts.cityRampRun??36,maxCutFill,allowedAt:(profile,v)=>allowedAt(profile,v,r),fixedHeightAt:(profile,v)=>{const fixed=fixedHeightAt(profile,v,r);if(fixed!==null&&fixed!==undefined)return fixed;const nearby=landings.filter(a=>distance(a,v)<=landingRadius+1e-7);if(nearby.some(a=>Math.abs(a.commonH-nearby[0].commonH)>1e-7))throw new Error('Incompatible nearby junction landings require explicit joint relocation/earthwork');return nearby[0]?.commonH??null;}}),result=smoothRoadGrade(candidate,catalog.profiles,{maxCutFill});
    result.corridors[0].halfWidth=r.halfWidth;
    if(validateSolved)validateSolved(p,r,result);
    const run=family.points.slice(1).reduce((sum,v,i)=>sum+distance(v,family.points[i]),0),score=result.actualMaxCutFill+run*.0001;
    if(!best||score<best.score)best={kind:family.kind,result,score};
   }catch(error){failures.push({family:family.kind,code:error.code||'PRECONDITION',detail:error.message});}
  }
  results.push(best?{zone:p.zoneId,road:r.id,state:'bounded_geometry_candidate_requires_final_support_and_native',family:best.kind,result:best.result,failures,applyAllowed:false}:{zone:p.zoneId,road:r.id,state:'requires_route_or_terrain_redesign',failures,applyAllowed:false});
 }return{scope:'all_existing_auto_owners_after_shared_geography',routes:results,applyAllowed:false};
}
module.exports.solveWorldRoadCandidates=solveWorldRoadCandidates;

function finalizeWorldGeometryGuards(profiles,field,engineering){
 const phases=newWorldPhases.get(profiles)||new Map();for(const binding of engineering.roadPhysicalBindings||[]){if(binding.sourceGeometryPolicy!=='current-generation-typed-products')continue;const phase=phases.get(binding.zone+'/'+binding.road),p=profiles.find(p=>p.zoneId===binding.zone);if(!phase||!p)throw new Error('Missing new-world source phase witness');if(geometryGuards.digest(field)!==binding.sourceFieldSHA256)throw new Error('World candidate field changed after placement');binding.sourceGeometry=geometryGuards.geometryGuard(phase,p,field,engineering);}
}
module.exports.finalizeWorldGeometryGuards=finalizeWorldGeometryGuards;

function smoothRoadGrade(result,profiles,{windowMetres=8.1,passes=12,maxGradeRate=result.target/8.1,maxCutFill=Infinity}={}){
 const vars=[],references=[];let station=0;
 for(const c of result.corridors){const p=profiles.find(p=>p.zoneId===c.zone);for(let i=0;i<c.points.length;i++){const point=c.points[i];if(i)station+=distance(c.points[i-1],point)/p.gain;let item=vars.at(-1);if(!item||Math.abs(item.s-station)>1e-10){item={s:station,h:point.commonH,fixed:point.fixedHeight===true||vars.length===0,gain:p.gain,limit:i?c.limits[i]/p.gain:0};vars.push(item);}else item.fixed ||= point.fixedHeight===true;references.push({item,point,p,terrainH:point.h-point.cutFill});}}
 vars.at(-1).fixed=true;for(let pass=0;pass<passes;pass++){const old=vars.map(v=>v.h);for(let i=0;i<vars.length;i++){const v=vars[i];if(v.fixed)continue;const radius=windowMetres/v.gain;let sum=0,count=0;for(let j=i;j>=0&&v.s-vars[j].s<=radius;j--){sum+=old[j];count++;}for(let j=i+1;j<vars.length&&vars[j].s-v.s<=radius;j++){sum+=old[j];count++;}v.h=old[i]*.25+(sum/count)*.75;}
  for(let repair=0;repair<4;repair++){for(let i=1;i<vars.length;i++)if(!vars[i].fixed)vars[i].h=Math.max(vars[i-1].h-vars[i].limit,Math.min(vars[i-1].h+vars[i].limit,vars[i].h));for(let i=vars.length-2;i>=0;i--)if(!vars[i].fixed)vars[i].h=Math.max(vars[i+1].h-vars[i+1].limit,Math.min(vars[i+1].h+vars[i+1].limit,vars[i].h));}
 }
 // Project the actual second differences as well as segment grades. A box
 // average alone leaves a sharp corner against a fixed end or bridge anchor.
 // Each projection changes only free heights; fixed structure floors remain
 // exact. Failure to converge is a redesign dependency, never a relaxed guard.
 const project=(ids,coefficients,limit)=>{const value=ids.reduce((sum,id,j)=>sum+vars[id].h*coefficients[j],0),excess=Math.abs(value)-limit;if(excess<=1e-12)return;const norm=ids.reduce((sum,id,j)=>sum+(vars[id].fixed?0:coefficients[j]**2),0);if(norm===0)return;ids.forEach((id,j)=>{if(!vars[id].fixed)vars[id].h-=Math.sign(value)*excess*coefficients[j]/norm;});};
 for(let iteration=0;iteration<1200;iteration++){
  for(let i=1;i<vars.length;i++)project([i-1,i],[-1,1],vars[i].limit);
  for(let i=1;i<vars.length-1;i++){const before=vars[i].s-vars[i-1].s,after=vars[i+1].s-vars[i].s,run=(before*vars[i].gain+after*vars[i+1].gain)/2;project([i-1,i,i+1],[1/before,-1/before-1/after,1/after],maxGradeRate*run);}
 }
 let maxGrade=0,rate=0,lastSlope=null,lastRun=null,cut=0;for(let i=1;i<vars.length;i++){const a=vars[i-1],b=vars[i],ds=b.s-a.s,dh=b.h-a.h;if(Math.abs(dh)>b.limit+1e-7)throw new Error('Vertical smoothing cannot retain grade/fixed-anchor constraints');const slope=dh/ds,run=ds*b.gain;maxGrade=Math.max(maxGrade,Math.abs(slope));if(lastSlope!==null)rate=Math.max(rate,Math.abs(slope-lastSlope)/((run+lastRun)/2));lastSlope=slope;lastRun=run;}
 for(const ref of references){ref.point.commonH=ref.item.h;ref.point.h=(ref.item.h-ref.p.datum)*ref.p.gain;ref.point.cutFill=ref.point.h-ref.terrainH;cut=Math.max(cut,Math.abs(ref.point.cutFill));}
 if(rate>maxGradeRate+1e-5)throw new Error('Vertical curve needs longer approach '+JSON.stringify({rate,maxGradeRate}));if(cut>maxCutFill+1e-6)throw new Error('Smoothed road exceeds actual earthwork budget');const seams=result.seams.map((entry,i)=>({...entry,a:{...entry.a,h:result.corridors[i].points.at(-1).h},b:{...entry.b,h:result.corridors[i+1].points[0].h}}));return{...result,seams,peakGrade:maxGrade,maxGradeChangePerMeter:rate,actualMaxCutFill:cut,verticalSmoothingPasses:passes,status:'source_geometry_solved_requires_native_hull_and_drainage_acceptance',applyAllowed:false};
}
module.exports.smoothRoadGrade=smoothRoadGrade;

// A finite deterministic contour family, not a replacement route generator.
// Keep every owner/functional endpoint and endpoint tangent. Each actual
// terrain/water/structure/hull solve must still approve the whole candidate.
function boundedRoadFamilies(p,road,{radius=11,step=1,offsets=[12,24,48,72]}={}){
 const source=routeSource(p,road).points;
 if(!source||source.length<2)throw new Error('Missing original owner path');
 source.forEach(v=>bounded(p,v));const families=[],seen=new Set(),startAnchor=source[0],endAnchor=source.at(-1),anchorRun=distance(startAnchor,endAnchor),landing=Math.min(20,anchorRun*.15),startDirection=source.find(v=>distance(v,startAnchor)>1e-5),endDirection=[...source].reverse().find(v=>distance(v,endAnchor)>1e-5);
 if(!startDirection||!endDirection)return[];
 const startUnit={x:(startDirection.x-startAnchor.x)/distance(startDirection,startAnchor),z:(startDirection.z-startAnchor.z)/distance(startDirection,startAnchor)},endUnit={x:(endAnchor.x-endDirection.x)/distance(endDirection,endAnchor),z:(endAnchor.z-endDirection.z)/distance(endDirection,endAnchor)};
 if(/^gate_(north|south|east|west)$/.test(road.id)){const side=road.id.slice(5);endUnit.x=side==='east'?1:side==='west'?-1:0;endUnit.z=side==='north'?1:side==='south'?-1:0;}
 const tangentLead={x:startAnchor.x+startUnit.x*landing,z:startAnchor.z+startUnit.z*landing},tangentTail={x:endAnchor.x-endUnit.x*landing,z:endAnchor.z-endUnit.z*landing};
 const add=(kind,controls,preserveStart=true)=>{try{if(anchorRun>1e-5)controls=[startAnchor,...(preserveStart?[tangentLead]:[]),...controls.slice(1,-1).filter(v=>(!preserveStart||distance(v,startAnchor)>landing+1e-5)&&distance(v,endAnchor)>landing+1e-5),tangentTail,endAnchor];const points=sampleFillets(p,controls,radius,step),key=geometryGuards.digest(points);if(seen.has(key))return;seen.add(key);families.push({kind,controls,points,radius,owner:road.id});}catch(e){if(!['OUT_OF_PROFILE','RADIUS_SPACE','U_TURN'].includes(e.code))throw e;}};
 const simplify=(points,tolerance)=>{if(points.length<=2)return points;let at=-1,max=tolerance;for(let i=1;i<points.length-1;i++){const d=segmentDistance(points[i].x,points[i].z,points[0],points.at(-1)).distance;if(d>max){at=i;max=d;}}return at<0?[points[0],points.at(-1)]:[...simplify(points.slice(0,at+1),tolerance).slice(0,-1),...simplify(points.slice(at),tolerance)];};
 add('original-rounded',source);for(const tolerance of [1,3,6])add('existing-envelope-'+tolerance,simplify(source,tolerance));
 // A city redesign deliberately uses its existing authored street grid at the
 // unchanged hub, rather than locking in an old detour's erroneous bearing.
 if(p.foundations.some(f=>f.id==='city_platform')&&/^gate_(north|south|east|west)$/.test(road.id))add('city-street-grid',cityGateControls(p,road,road.id.slice(5)),false);
 const a=source[0],b=source.at(-1),length=distance(a,b);if(length>=50){const leadRun=Math.min(20,length*.15),start=source.find(v=>distance(v,a)>1e-5),end=[...source].reverse().find(v=>distance(v,b)>1e-5),su={x:(start.x-a.x)/distance(start,a),z:(start.z-a.z)/distance(start,a)},eu={x:(b.x-end.x)/distance(b,end),z:(b.z-end.z)/distance(b,end)};
  // A graph seam is crossed normal to the cut, including when the existing
  // near-seam source polyline accidentally approaches it diagonally.
  if(/^gate_(north|south|east|west)$/.test(road.id)){const side=road.id.slice(5);eu.x=side==='east'?1:side==='west'?-1:0;eu.z=side==='north'?1:side==='south'?-1:0;}
  const lead={x:a.x+su.x*leadRun,z:a.z+su.z*leadRun},tail={x:b.x-eu.x*leadRun,z:b.z-eu.z*leadRun},normal={x:-(b.z-a.z)/length,z:(b.x-a.x)/length};
  for(const offset of offsets)for(const sign of [-1,1]){const via=t=>({x:a.x+(b.x-a.x)*t+normal.x*offset*sign,z:a.z+(b.z-a.z)*t+normal.z*offset*sign});add('bounded-contour-'+(sign*offset),[a,lead,via(1/3),via(2/3),tail,b]);}
 }
 return families;
}
module.exports.boundedRoadFamilies=boundedRoadFamilies;
