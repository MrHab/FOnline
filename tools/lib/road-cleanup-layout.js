'use strict';

// Planning only. No source publication, terrain construction, cache rebinding,
// prop placement or native acceptance belongs in this module.
const crypto=require('node:crypto');
const clone=value=>structuredClone(value);
const digest=value=>crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const points=road=>road.points?.length>1?road.points:[road.a,road.b];
const auto=road=>!road.blocked&&['road','track','service_tunnel'].includes(road.type);
const distance=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z);
const xy=point=>({x:point.x,z:point.z});
const cross=(a,b)=>a.x*b.z-a.z*b.x;
const vector=(a,b)=>({x:b.x-a.x,z:b.z-a.z});
const same=(a,b,tolerance=1e-6)=>distance(a,b)<=tolerance;
function project(point,a,b){const d=vector(a,b),t=Math.max(0,Math.min(1,((point.x-a.x)*d.x+(point.z-a.z)*d.z)/(d.x*d.x+d.z*d.z||1)));return{point:{x:a.x+d.x*t,z:a.z+d.z*t},t,distance:distance(point,{x:a.x+d.x*t,z:a.z+d.z*t})};}
function segments(road){const ps=points(road),result=[];let station=0;for(let i=1;i<ps.length;i++){const length=distance(ps[i-1],ps[i]);if(length>1e-8)result.push({a:ps[i-1],b:ps[i],road,index:i,station,length});station+=length;}return result;}
function clean(ps){const result=[];for(const p of ps)if(!result.length||!same(result.at(-1),p))result.push(xy(p));return result;}
function nearest(point,segs){let best=null;for(const segment of segs){const hit=project(point,segment.a,segment.b);if(!best||hit.distance<best.distance)best={...hit,segment,station:segment.station+hit.t*segment.length};}return best;}
function intersect(a,b,c,d){const u=vector(a,b),v=vector(c,d),den=cross(u,v);if(Math.abs(den)<1e-10)return null;const w=vector(a,c),t=cross(w,v)/den,s=cross(w,u)/den;if(t<0||t>1||s<0||s>1)return null;return{point:{x:a.x+u.x*t,z:a.z+u.z*t},t,s};}
function traceOf(road,infrastructure){return infrastructure.find(t=>auto(t)&&(road.id===t.id||road.id.startsWith(t.id+'_')))||null;}
function masterComponents(roads,infrastructure){
 const masters=roads.filter(r=>auto(r)&&!r.id.startsWith('gate_')&&traceOf(r,infrastructure)),groups=new Map();
 for(const road of masters){const trace=traceOf(road,infrastructure);if(!groups.has(trace.id))groups.set(trace.id,[]);groups.get(trace.id).push(road);}
 const result=[];for(const[trace,rows]of groups){const pending=new Set(rows);while(pending.size){const seed=pending.values().next().value,component=[seed];pending.delete(seed);for(let i=0;i<component.length;i++)for(const road of [...pending]){const a=points(component[i]),b=points(road);if([a[0],a.at(-1)].some(p=>[b[0],b.at(-1)].some(q=>same(p,q,.1)))){component.push(road);pending.delete(road);}}result.push({trace,roads:component,segments:component.flatMap(segments)});}}return result;
}
function pathOnMaster(component,start,end){
 // Insert the two measured projections into their real source segment. This
 // is a graph of source controls, not a shortcut across the native terrain.
 const nodes=[],edges=[],keys=new Map();
 function node(p){const key=p.x.toFixed(6)+','+p.z.toFixed(6);if(keys.has(key))return keys.get(key);const id=nodes.length;nodes.push(xy(p));edges.push([]);keys.set(key,id);return id;}
 function edge(a,b){if(a===b)return;const length=distance(nodes[a],nodes[b]);edges[a].push({id:b,length});edges[b].push({id:a,length});}
 for(const s of component.segments){const cuts=[{t:0,p:s.a},{t:1,p:s.b}];if(s===start.segment)cuts.push({t:start.t,p:start.point});if(s===end.segment)cuts.push({t:end.t,p:end.point});cuts.sort((a,b)=>a.t-b.t);for(let i=1;i<cuts.length;i++)edge(node(cuts[i-1].p),node(cuts[i].p));}
 // Only endpoint gaps already below the source coalescing tolerance are linked.
 const ends=component.roads.flatMap(r=>[points(r)[0],points(r).at(-1)]);for(let i=0;i<ends.length;i++)for(let j=i+1;j<ends.length;j++)if(same(ends[i],ends[j],.1))edge(node(ends[i]),node(ends[j]));
 const from=node(start.point),to=node(end.point),cost=Array(nodes.length).fill(Infinity),parent=Array(nodes.length).fill(-1),remaining=new Set(nodes.map((_,i)=>i));cost[from]=0;
 while(remaining.size){let at=-1;for(const i of remaining)if(at<0||cost[i]<cost[at])at=i;if(!Number.isFinite(cost[at]))break;remaining.delete(at);if(at===to)break;for(const e of edges[at])if(cost[e.id]>cost[at]+e.length){cost[e.id]=cost[at]+e.length;parent[e.id]=at;}}
 if(!Number.isFinite(cost[to]))return null;const path=[];for(let i=to;i>=0;i=parent[i]){path.push(nodes[i]);if(i===from)break;}return path.reverse();
}
function feederAt(start,component,roads){
 const candidates=[];
 for(const road of roads.filter(auto)){const ps=points(road);if(!same(ps[0],start,.01))continue;for(const s of segments(road))for(const main of component.segments){const hit=intersect(s.a,s.b,main.a,main.b);if(!hit)continue;const at={...hit,segment:main,t:hit.s,station:main.station+hit.s*main.length},feederStation=s.station+hit.t*s.length;
   if(Math.abs(hit.point.x)>component.width/2-4||Math.abs(hit.point.z)>component.depth/2-4)continue;
   candidates.push({road,at,station:feederStation,points:clean([...ps.slice(0,s.index),hit.point]),kind:'existing-source-road-prefix'});
 }}
 // A hub already inside the main ribbon needs at most a short explicit join.
 const near=nearest(start,component.segments);if(near&&near.distance<=near.segment.road.halfWidth)candidates.push({road:null,at:near,station:near.distance,points:clean([start,near.point]),kind:'hub-inside-existing-master-ribbon'});
 candidates.sort((a,b)=>a.station-b.station||(a.road?.id||'').localeCompare(b.road?.id||''));return candidates[0]||null;
}
function physicalGuard(profile){return{mode:'immutable-baseline-no-height-overlay',operand:profile.physicalEarthworkRoads?'existing-physicalEarthworkRoads':'baseline-roads',SHA256:digest(profile.physicalEarthworkRoads||profile.roads)};}
function changedRoute(profile,road,after,reason){const ps=clean(after);ps[0]=xy(points(road)[0]);ps[ps.length-1]=xy(points(road).at(-1));return{zoneId:profile.zoneId,roadId:road.id,reason,sourceRoadSHA256:digest(road),sourcePointsSHA256:digest(points(road)),idUnchanged:true,type:road.type,halfWidth:road.halfWidth,a:clone(road.a),b:clone(road.b),points:ps,existingCorridorRetained:!!profile.corridors?.some(c=>c.id===profile.zoneId+'_'+road.id),nativeAccepted:false};}
function coalesce(profile,infrastructure){
 const candidates=[],operations=[],roads=profile.roads.filter(auto),claimed=new Set();
 for(const component of masterComponents(roads,infrastructure)){
  component.width=profile.width;component.depth=profile.depth;
  const gates=roads.filter(r=>r.id.startsWith('gate_')).map(road=>({road,end:nearest(points(road).at(-1),component.segments)})).filter(r=>r.end&&r.end.distance<=24);
  const starts=[];for(const gate of gates){let group=starts.find(rows=>same(points(rows[0].road)[0],points(gate.road)[0],.01));if(!group)starts.push(group=[]);group.push(gate);}
  for(const group of starts){const start=points(group[0].road)[0],feeder=feederAt(start,component,roads);if(!feeder)continue;const proposed=[];
   for(const gate of group){if(claimed.has(gate.road.id))continue;const chain=pathOnMaster(component,feeder.at,gate.end);if(!chain)continue;const next=clean([...feeder.points,...chain,points(gate.road).at(-1)]);const old=segments(gate.road),newSegments=segments({points:next});let maximumMoved=0,movedLength=0;for(const s of old){const n=Math.max(1,Math.ceil(s.length/3));for(let i=0;i<n;i++){const q={x:s.a.x+(s.b.x-s.a.x)*(i+.5)/n,z:s.a.z+(s.b.z-s.a.z)*(i+.5)/n},d=nearest(q,newSegments).distance;maximumMoved=Math.max(maximumMoved,d);if(d>1)movedLength+=s.length/n;}}
    if(maximumMoved<1||movedLength<5)continue;
    const operation=changedRoute(profile,gate.road,next,'share-existing-feeder-and-authored-arterial');operation.masterRoadIds=component.roads.map(r=>r.id);operation.feederRoadId=feeder.road?.id||null;operation.feederKind=feeder.kind;operation.masterJoin=xy(feeder.at.point);operation.boundaryConnectorLength=gate.end.distance;operation.oldLength=old.reduce((s,v)=>s+v.length,0);operation.newLength=newSegments.reduce((s,v)=>s+v.length,0);operation.maximumCentrelineMove=maximumMoved;operation.minimumMasterHalfWidth=Math.min(...component.roads.map(r=>r.halfWidth));operation.minimumFeederHalfWidth=feeder.road?.halfWidth||operation.minimumMasterHalfWidth;
    if(operation.minimumMasterHalfWidth<gate.road.halfWidth||operation.minimumFeederHalfWidth<gate.road.halfWidth){operation.designBlocked='source feeder/master is narrower than preserved functional route';}
    if(operation.newLength>operation.oldLength*1.65)operation.designBlocked='shared corridor creates excessive functional detour';
    operation.newGroundConnectorNeedsNativeProof=gate.end.distance>.5;
    proposed.push(operation);
   }
   if(!proposed.length)continue;for(const op of proposed)if(!op.designBlocked){operations.push(op);claimed.add(op.roadId);}
   candidates.push({zoneId:profile.zoneId,locationId:profile.locationId,kind:'star-arterial-loop',traceId:component.trace,masterRoadIds:component.roads.map(r=>r.id),functionalGateIds:group.map(g=>g.road.id),join:xy(feeder.at.point),feederRoadId:feeder.road?.id||null,feederKind:feeder.kind,operations:proposed.map(p=>p.roadId),designBlocked:proposed.filter(p=>p.designBlocked).map(p=>({roadId:p.roadId,reason:p.designBlocked})),intentionalDegree3Junction:true,physicalEarthworkRoads:physicalGuard(profile),state:'draft-needs-actual-native-width-objects-and-navigation-proof'});
  }
 }
 return{candidates,operations};
}
function fillet(a,b,c,radius){const incoming=vector(a,b),outgoing=vector(b,c),la=distance(a,b),lb=distance(b,c),u={x:incoming.x/la,z:incoming.z/la},v={x:outgoing.x/lb,z:outgoing.z/lb},angle=Math.acos(Math.max(-1,Math.min(1,u.x*v.x+u.z*v.z))),sign=Math.sign(cross(u,v));if(!sign||angle>=Math.PI-.01)return null;const cut=radius*Math.tan(angle/2),tin={x:b.x-u.x*cut,z:b.z-u.z*cut},centre={x:tin.x-u.z*sign*radius,z:tin.z+u.x*sign*radius},start=Math.atan2(tin.z-centre.z,tin.x-centre.x),count=Math.max(3,Math.ceil(angle*radius/.75)),ps=[];for(let i=0;i<=count;i++){const theta=start+sign*angle*i/count;ps.push({x:Number((centre.x+Math.cos(theta)*radius).toFixed(6)),z:Number((centre.z+Math.sin(theta)*radius).toFixed(6))});}return{points:ps,cut,angleDegrees:angle*180/Math.PI,radius};}
function corners(profile,excludedRoads){
 const candidates=[],operations=[];
 for(const road of profile.roads.filter(auto)){const ps=points(road),eligible=[];
  for(let i=1;i+1<ps.length;i++){const a=ps[i-1],b=ps[i],c=ps[i+1],la=distance(a,b),lb=distance(b,c);if(Math.min(la,lb)<1)continue;const u=vector(a,b),v=vector(b,c),angle=Math.acos(Math.max(-1,Math.min(1,(u.x*v.x+u.z*v.z)/(la*lb))))*180/Math.PI;if(angle<65)continue;
   const otherRoadJunction=profile.roads.filter(r=>auto(r)&&r!==road).some(r=>segments(r).some(s=>project(b,s.a,s.b).distance<.05));
   const bridgeNear=(profile.bridges||[]).some(bridge=>segments(bridge).some(s=>project(b,s.a,s.b).distance<bridge.halfWidth+8));
   const radius=Math.max(8,road.halfWidth*2),arc=fillet(a,b,c,radius);let blocked=null;
   if(profile.legacyDam||road.halfWidth<1.2)blocked='preserved authored pedestrian/legacy route; semantic review';
   else if(profile.locationId!==profile.zoneId)blocked='city/internal service layout; semantic review';
   else if(otherRoadJunction)blocked='existing degree3+ road junction, not an unjustified degree2 corner';
   else if(bridgeNear)blocked='bridge interface requires its own actual deck/landing review';
   else if(excludedRoads.has(road.id))blocked='coalescing owns this functional route; do not apply conflicting smoothing';
   else if(!arc||arc.cut>Math.min(la,lb)*.45)blocked='minimum8m radius does not fit bounded adjacent source runs';
   const row={zoneId:profile.zoneId,locationId:profile.locationId,kind:'internal-degree2-turn',roadId:road.id,index:i,point:xy(b),angleDegrees:angle,incomingMetres:la,outgoingMetres:lb,minimumRadiusMetres:radius,designBlocked:blocked,proposedArc:blocked?null:arc.points,physicalEarthworkRoads:physicalGuard(profile),state:'draft-needs-actual-native-width-and-protected-object-proof'};candidates.push(row);if(!blocked)eligible.push({index:i,arc,row});
  }
  // Nearby fillets cannot consume the same source segment twice.
  for(let i=1;i<eligible.length;i++){const a=eligible[i-1],b=eligible[i];if(b.index===a.index+1&&a.arc.cut+b.arc.cut>distance(ps[a.index],ps[b.index])*.9){a.row.designBlocked=b.row.designBlocked='adjacent fillet tangencies overlap';}}
  const usable=new Map(eligible.filter(r=>!r.row.designBlocked).map(r=>[r.index,r.arc]));if(usable.size){const next=[ps[0]];for(let i=1;i+1<ps.length;i++)next.push(...(usable.get(i)?.points||[ps[i]]));next.push(ps.at(-1));operations.push(changedRoute(profile,road,next,'bounded-internal-degree2-fillet'));}
 }
 return{candidates,operations};
}
function mathematicalGuard(profile,operation){const road=profile.roads.find(r=>r.id===operation.roadId),ps=operation.points,errors=[];if(!road||digest(road)!==operation.sourceRoadSHA256)errors.push('source-road-hash');if(!same(ps[0],points(road)[0],0)||!same(ps.at(-1),points(road).at(-1),0))errors.push('functional-endpoints');if(operation.halfWidth!==road.halfWidth||operation.type!==road.type)errors.push('width-or-transport');if(ps.length<2||ps.some(p=>!Number.isFinite(p.x)||!Number.isFinite(p.z)||Math.abs(p.x)>profile.width/2+1e-5||Math.abs(p.z)>profile.depth/2+1e-5))errors.push('finite-sector-centres');return{passed:errors.length===0,errors,nativeWidthGradeCrossfallObjectsCollision:'NOT_RUN',safeToApply:false};}
function jointHubCurve(profile,{radius=8}={}){
 const roads=profile.roads.filter(auto),reject=reason=>({zoneId:profile.zoneId,kind:'shared-degree2-hub-fillet',designBlocked:reason,operations:[],nativeAccepted:false});
 if(profile.locationId!==profile.zoneId||roads.length!==2||roads.some(r=>!r.id.startsWith('gate_'))||profile.roads.length!==2)return reject('requires precisely two rural automotive gate routes and no other road/utility branch');
 const hub=points(roads[0])[0];if(!same(hub,points(roads[1])[0],.000001))return reject('gate routes do not share the same immutable hub');
 // Collapse only genuinely collinear controls. Dense sampled source rays must
 // not shrink a feasible fillet to the first two-metre sampling interval.
 function runs(road){const ss=segments(road),result=[];for(const s of ss){const last=result.at(-1);if(last){const u=vector(last.a,last.b),v=vector(s.a,s.b);if(Math.abs(cross(u,v))<=1e-5*Math.hypot(u.x,u.z)*s.length&&u.x*v.x+u.z*v.z>0){last.b=s.b;last.endIndex=s.index;last.length+=s.length;continue;}}result.push({...s,endIndex:s.index});}return result;}
 const armRuns=roads.map(runs),choices=[];
 for(const left of armRuns[0].slice(0,2))for(const right of armRuns[1].slice(0,2)){
  const u=vector(left.a,left.b),v=vector(right.a,right.b),den=cross(u,v);if(Math.abs(den)<1e-8)continue;
  const w=vector(left.a,right.a),t=cross(w,v)/den,corner={x:left.a.x+u.x*t,z:left.a.z+u.z*t};if(distance(corner,hub)>6)continue;
  const arc=fillet(left.b,corner,right.b,radius);if(!arc||arc.angleDegrees<35||arc.angleDegrees>135)continue;
  const start=project(arc.points[0],left.a,left.b),end=project(arc.points.at(-1),right.a,right.b);if(start.distance>.00001||end.distance>.00001)continue;
  let joinIndex=0;for(let i=1;i<arc.points.length;i++)if(distance(hub,arc.points[i])<distance(hub,arc.points[joinIndex]))joinIndex=i;
  if(joinIndex===0||joinIndex===arc.points.length-1)continue;
  const join=arc.points[joinIndex],feederLength=distance(hub,join);if(feederLength>12)continue;
  choices.push({left,right,corner,arc,joinIndex,join,feederLength,start,end});
 }
 choices.sort((a,b)=>a.feederLength-b.feederLength||distance(a.corner,hub)-distance(b.corner,hub));if(!choices.length)return reject('bounded radius8m tangent points do not fit actual initial source runs');
 const c=choices[0],arcRoad={points:c.arc.points},arcSegments=segments(arcRoad),halfWidth=Math.max(...roads.map(r=>r.halfWidth));
 const nearSemantic=(profile.navigation?.nodes||[]).filter(n=>n.id!=='hub'&&!/^gate_|^surface_|^network_/.test(n.id)&&Number.isFinite(n.x)&&Number.isFinite(n.z)).find(n=>nearest(n,arcSegments).distance<=halfWidth+.48);
 if(nearSemantic)return reject('immutable semantic service/node intersects the proposed arc: '+nearSemantic.id);
 const nearBridge=(profile.bridges||[]).find(b=>segments(b).some(s=>arcSegments.some(a=>Math.min(project(a.a,s.a,s.b).distance,project(a.b,s.a,s.b).distance)<=halfWidth+(b.halfWidth||0)+.48)));if(nearBridge)return reject('bridge interface overlaps the bounded hub arc: '+nearBridge.id);
 const tailStarts=roads.map((road,i)=>{const run=i===0?c.left:c.right,hit=i===0?c.start:c.end,station=run.station+hit.t*run.length;let walked=0;const ps=points(road);for(let j=1;j<ps.length;j++){walked+=distance(ps[j-1],ps[j]);if(walked>station+1e-6)return j;}return ps.length-1;});
 const tails=roads.map((road,i)=>points(road).slice(tailStarts[i]));
 // Arc halves share an identical small feeder. The straight-through graph
 // follows the circle; hub remains a separate short access at the shared T.
 const halves=[c.arc.points.slice(0,c.joinIndex+1).reverse(),c.arc.points.slice(c.joinIndex)];
 const operations=roads.map((road,i)=>{const op=changedRoute(profile,road,[hub,...halves[i],...tails[i]],'shared-radius8-degree2-hub-arc-with-retained-hub-feeder');op.sharedHubCurve={radiusMetres:radius,hub:xy(hub),join:xy(c.join),feederLengthMetres:c.feederLength,virtualCorner:xy(c.corner),sourceTailFirstIndex:tailStarts[i],sourceTailSHA256:digest(tails[i]),publicArcDirection:i===0?'reverse-first-half':'forward-second-half'};op.mathematicalGuard=mathematicalGuard(profile,op);return op;});
 return{zoneId:profile.zoneId,kind:'shared-degree2-hub-fillet',gateIds:roads.map(r=>r.id),radiusMetres:radius,turnDegrees:c.arc.angleDegrees,hub:xy(hub),join:xy(c.join),virtualCorner:xy(c.corner),feederLengthMetres:c.feederLength,arc:c.arc.points,operations,physicalSource:physicalGuard(profile),actualObjectsAndFullWidthNative:'NOT_RUN',nativeAccepted:false,safeToApply:false};
}
function profileGuard(profile){return{zoneId:profile.zoneId,locationId:profile.locationId,sourceRoadsSHA256:digest(profile.roads),gatesSHA256:digest(profile.gates||[]),bridgesSHA256:digest(profile.bridges||[]),corridorsSHA256:digest(profile.corridors||[]),navigationSHA256:digest(profile.navigation||null),physicalSource:physicalGuard(profile)};}
function presentationPayload(sidecar){return{schema:sidecar.schema,sourceCatalogHash:sidecar.sourceCatalogHash,profiles:sidecar.profiles,groundedBridges:sidecar.groundedBridges||[]};}
function sealPresentationLayout(sidecar){sidecar.roadPresentationSHA=digest(presentationPayload(sidecar));return sidecar;}
function createPresentationLayout(catalog,operations,{runtimeProfileBindings={},groundedBridges=[]}={}){
 const profiles=[];
 for(const zoneId of [...new Set(operations.map(op=>op.zoneId))].sort()){
  const profile=catalog.profiles.find(p=>p.zoneId===zoneId);if(!profile)throw Error('Missing presentation owner '+zoneId);
  const routes=operations.filter(op=>op.zoneId===zoneId).map(op=>{const guard=mathematicalGuard(profile,op);if(!guard.passed)throw Error('Invalid proposed route '+zoneId+'/'+op.roadId+': '+guard.errors.join(','));return{roadId:op.roadId,sourceRoadSHA256:op.sourceRoadSHA256,points:clone(op.points),reason:op.reason};}).sort((a,b)=>a.roadId.localeCompare(b.roadId));
  if(new Set(routes.map(r=>r.roadId)).size!==routes.length)throw Error('Conflicting presentation edits '+zoneId);
  profiles.push({...profileGuard(profile),baseRuntimeProfileSHA256:runtimeProfileBindings[profile.locationId]||null,routes});
 }
 return sealPresentationLayout({schema:'roa.roadPresentationLayouts.v1',sourceCatalogHash:catalog.sourceHash,profiles,groundedBridges:clone(groundedBridges),approval:{state:'draft',nativeAccepted:false},roadPresentationSHA:''});
}
/** Pure accessor: the authoritative profile, roads and all native fingerprints
 * stay immutable. An absent overlay returns the exact original array. Never
 * pass this derived array/profile into physical terrain or native-proof code. */
function presentationRoads(profile,sidecar,sourceCatalogHash,{allowDraft=false}={}){
 if(!sidecar)return profile.roads;
 if(sidecar.schema!=='roa.roadPresentationLayouts.v1'||sidecar.sourceCatalogHash!==sourceCatalogHash)throw Error('Road presentation baseline mismatch');
 if(sidecar.roadPresentationSHA!==digest(presentationPayload(sidecar)))throw Error('Road presentation payload SHA mismatch');
 if(!allowDraft&&(sidecar.approval?.state!=='approved'||sidecar.approval.nativeAccepted!==true))throw Error('Road presentation is not approved');
 if(new Set(sidecar.profiles.map(p=>p.zoneId)).size!==sidecar.profiles.length)throw Error('Duplicate road presentation owner');
 const row=sidecar.profiles.find(p=>p.zoneId===profile.zoneId);if(!row)return profile.roads;
 const guard=profileGuard(profile);for(const key of Object.keys(guard))if(digest(row[key])!==digest(guard[key]))throw Error('Road presentation source guard mismatch '+profile.zoneId+'/'+key);
 const byId=new Map(row.routes.map(r=>[r.roadId,r]));if(byId.size!==row.routes.length)throw Error('Duplicate road presentation route');
 for(const route of row.routes){const base=profile.roads.find(r=>r.id===route.roadId);if(!base||digest(base)!==route.sourceRoadSHA256)throw Error('Road presentation route guard mismatch');const op={...route,type:base.type,halfWidth:base.halfWidth};if(!mathematicalGuard(profile,op).passed)throw Error('Invalid road presentation geometry');}
 return profile.roads.map(road=>{const edit=byId.get(road.id);return edit?{...clone(road),points:clone(edit.points)}:clone(road);});
}
module.exports={digest,points,auto,segments,project,masterComponents,coalesce,corners,jointHubCurve,mathematicalGuard,physicalGuard,profileGuard,createPresentationLayout,presentationRoads,presentationPayload,sealPresentationLayout};
