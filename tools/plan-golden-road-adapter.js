'use strict';
// Nonpublishing source planner for the preserved Golden native scene. It does
// not grade terrain, move models, modify portals, or claim native acceptance.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const S=require('../src/server/sector-surface');
const {createLocationCollision,circleBlockerPenalty}=require('../src/server/location-collision');
const {sampler}=require('./lib/saved-road-ground');
const folder=process.argv[2]||'D:/FOnline-work-runtime/road-network-oct25';
const profile=JSON.parse(fs.readFileSync(path.join(folder,'movement-profiles.json'))).profiles.find(p=>p.zoneId==='z_10_10');
const field=JSON.parse(fs.readFileSync(path.join(folder,'canonical-relief.json')));
const definition=JSON.parse(fs.readFileSync(path.resolve(__dirname,'../data/zones/authored/z_10_10.json')));
assert(profile?.legacyDam&&profile.hub&&profile.bridges.some(b=>b.style==='legacyDam'),'Actual Golden source required');
const blockers=definition.objects.flatMap(createLocationCollision({tile:2}).locationObjectBlockers);
const hash=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex'),point=v=>({x:v.x,z:v.z}),distance=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z);
class Heap{constructor(){this.rows=[];}push(v){const a=this.rows;let i=a.length;a.push(v);while(i){const j=(i-1)>>1;if(a[j].f<=v.f)break;a[i]=a[j];i=j;}a[i]=v;}pop(){const a=this.rows,r=a[0],v=a.pop();if(a.length){let i=0;while(i*2+1<a.length){let j=i*2+1;if(j+1<a.length&&a[j+1].f<a[j].f)j++;if(a[j].f>=v.f)break;a[i]=a[j];i=j;}a[i]=v;}return r;}}
let nativeGround=null;
function nativeSource(){
 if(nativeGround)return nativeGround;
 const file=path.join(folder,'golden-native-ground.json'),bytes=fs.readFileSync(file),packet=JSON.parse(bytes);
 assert(packet.schema==='roa.goldenNativeRuntimeGround.v1'&&packet.zoneId==='z_10_10'&&packet.nativeRuntimePrepared===true,'Actual Golden native runtime packet required');
 assert.equal(packet.oldDefinitionCanonicalSHA256,hash(definition),'Native packet authored source changed');
 assert.equal(packet.oldDefinitionFileSHA256,crypto.createHash('sha256').update(fs.readFileSync(path.resolve(__dirname,'../data/zones/authored/z_10_10.json'))).digest('hex'),'Native packet authored bytes changed');
 assert.equal(packet.canonicalReliefAssetSHA256,crypto.createHash('sha256').update(fs.readFileSync(path.resolve(__dirname,'../unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset'))).digest('hex'),'Native packet relief resource changed');
 nativeGround={geometry:sampler(packet),proof:{file:'golden-native-ground.json',SHA256:crypto.createHash('sha256').update(bytes).digest('hex'),sourceSceneDependencyHash:packet.sourceSceneDependencyHash,canonicalReliefAssetSHA256:packet.canonicalReliefAssetSHA256,oldDefinitionFileSHA256:packet.oldDefinitionFileSHA256,oldDefinitionCanonicalSHA256:packet.oldDefinitionCanonicalSHA256}};return nativeGround;
}
function context(radius,grade,sourceStep=.5,native=null,crossfallLimit=null){
 const cache=new Map();let pointChecks=0;
 function at(v){const key=v.x.toFixed(6)+','+v.z.toFixed(6);if(cache.has(key))return cache.get(key);pointChecks++;
  let result=null;
  if(Math.abs(v.x)<=160+1e-7&&Math.abs(v.z)<=160+1e-7&&!S.isWaterAt(profile,v.x,v.z,radius,field)&&!blockers.some(b=>circleBlockerPenalty(v.x,v.z,radius+.075,b)>1e-7)){
   const h=native?native.geometry.height(v.x,v.z):S.groundHeight(profile,field,v.x,v.z,true);
   if(Number.isFinite(h)&&(!native||Array.from({length:8},(_,i)=>native.geometry.height(v.x+radius*Math.cos(i*Math.PI/4),v.z+radius*Math.sin(i*Math.PI/4))).every(Number.isFinite)))result={...point(v),h};
  }cache.set(key,result);return result;
 }
 function segment(a,b,step=sourceStep){const run=distance(a,b),n=Math.max(1,Math.ceil(run/step)),normal=run>1e-10?{x:-(b.z-a.z)/run,z:(b.x-a.x)/run}:null;let old=null,maxGrade=0,maxCrossfall=0;for(let i=0;i<=n;i++){
  const v=at({x:a.x+(b.x-a.x)*i/n,z:a.z+(b.z-a.z)*i/n});if(!v)return null;
  if(native&&normal&&crossfallLimit!==null){const left=native.geometry.height(v.x+normal.x*radius,v.z+normal.z*radius),right=native.geometry.height(v.x-normal.x*radius,v.z-normal.z*radius);if(!Number.isFinite(left)||!Number.isFinite(right))return null;const crossfall=Math.abs(left-right)/(2*radius);if(crossfall>crossfallLimit+1e-6)return null;maxCrossfall=Math.max(maxCrossfall,crossfall);}
  if(old){const g=Math.abs(v.h-old.h)/Math.max(1e-10,distance(v,old));if(g>grade+1e-6)return null;maxGrade=Math.max(maxGrade,g);}old=v;
 }return{maxGrade,maxCrossfall};}
 return {at,segment,radius,grade,get pointChecks(){return pointChecks;}};
}
function search(start,end,c,{gridStep=2,targets=null}={}){
 const goals=targets||[{id:null,point:end}],validGoals=goals.filter(g=>c.at(g.point)),heuristic=v=>Math.min(...validGoals.map(g=>distance(v,g.point)));
 if(!c.at(start)||!validGoals.length)return{failure:'endpoint blocked, wet, or missing support',start:c.at(start),end:c.at(end)};
 const half=Math.round(160/gridStep),width=2*half+1,size=width*width,key=(x,z)=>(z+half)*width+x+half,decode=k=>({x:(k%width-half)*gridStep,z:(Math.floor(k/width)-half)*gridStep});
 const costs=new Float64Array(size).fill(Infinity),parent=new Int32Array(size).fill(-2),open=new Heap();
 for(let x=Math.round(start.x/gridStep)-2;x<=Math.round(start.x/gridStep)+2;x++)for(let z=Math.round(start.z/gridStep)-2;z<=Math.round(start.z/gridStep)+2;z++){
  if(Math.abs(x)>half||Math.abs(z)>half)continue;const v={x:x*gridStep,z:z*gridStep};if(!c.segment(start,v))continue;const k=key(x,z),g=distance(start,v);costs[k]=g;parent[k]=-1;open.push({k,g,f:g+heuristic(v)});
 }
 let expanded=0,best=null;
 function finish(k,goal){const reverse=[point(goal.point)];while(k>=0){reverse.push(decode(k));k=parent[k];}reverse.push(point(start));const raw=reverse.reverse().filter((v,i,rows)=>!i||distance(v,rows[i-1])>1e-9),points=[raw[0]];
  for(let i=0;i<raw.length-1;){let next=i+1;for(let j=raw.length-1;j>i+1;j--)if(c.segment(raw[i],raw[j])){next=j;break;}points.push(raw[next]);i=next;}return{points,expanded,...(targets?{target:goal}:{} )};}
 while(open.rows.length){const q=open.pop();if(q.g!==costs[q.k])continue;expanded++;const a=decode(q.k);
  if(best&&q.f>=best.score-1e-9)break;
  for(const goal of validGoals)if(distance(a,goal.point)<=5){const hit=c.segment(a,goal.point);if(hit){if(!targets)return finish(q.k,goal);const score=q.g+distance(a,goal.point)*(1+hit.maxGrade**2*3);if(!best||score<best.score)best={k:q.k,goal,score};}}
  const x=a.x/gridStep,z=a.z/gridStep;
  for(const [dx,dz]of [[-1,0],[1,0],[0,-1],[0,1],[-1,-1],[-1,1],[1,-1],[1,1]]){
   const xx=x+dx,zz=z+dz;if(Math.abs(xx)>half||Math.abs(zz)>half)continue;const k=key(xx,zz),b={x:xx*gridStep,z:zz*gridStep},base=distance(a,b),cheap=q.g+base;if(cheap>=costs[k])continue;
   const hit=c.segment(a,b);if(!hit)continue;const g=q.g+base*(1+hit.maxGrade**2*3);if(g>=costs[k])continue;costs[k]=g;parent[k]=q.k;open.push({k,g,f:g+heuristic(b)});
  }
 }
 if(best)return{...finish(best.k,best.goal),sourceSearchCost:best.score,consideredAnchorCount:validGoals.length};
 return{failure:'No bounded source route at retained clearance and grade',expanded};
}
function acceptedAttachments(previous){
 const file=path.join(folder,'golden-candidates-native-report.json'),bytes=fs.readFileSync(file),report=JSON.parse(bytes),native=nativeSource().proof;
 for(const key of ['sourceSceneDependencyHash','oldDefinitionFileSHA256','canonicalReliefAssetSHA256'])assert.equal(report[key],native[key],'Accepted native road evidence source changed');
 const targets=[];
 for(const route of previous.routes.filter(r=>r.transport==='pedestrian')){
  const row=report.routes.find(r=>r.id==='golden_network_'+route.side);assert(row?.nativeAccepted===true&&row.points.length===route.points.length&&row.points.every((v,i)=>distance(v,route.points[i])<=1e-4),'Existing gate route lacks matching native movement proof');
  for(let i=1;i<route.points.length;i++)targets.push({id:i===route.points.length-1?'gate_'+route.side:'golden_network_'+route.side+'_'+i,point:route.points[i],proof:{kind:'accepted-gate-road-node',side:route.side,pointIndex:i,sourceRouteSHA256:hash(route),sourcePointsSHA256:hash(route.points),nativeMovementEvidence:row}});
 }
 const route=previous.auxiliaryRoutes.find(r=>r.from==='site_roadOutpost_west_7'),row=report.auxiliaryRoutes.find(r=>r.id==='golden_aux_site_roadOutpost_west_7__hub');
 assert(route&&row?.nativeAccepted===true&&row.points.length===route.points.length&&row.points.every((v,i)=>distance(v,route.points[i])<=1e-4),'Existing west site route lacks matching native proof');
 targets.push({id:route.from,point:route.points[0],proof:{kind:'accepted-site-road-node',sourceRouteSHA256:hash(route),sourcePointsSHA256:hash(route.points),pointIndex:0,nativeMovementEvidence:row}});
 const receipt={schema:'roa.goldenAcceptedAttachmentEvidence.v1',sourceReportFileSHA256:crypto.createHash('sha256').update(bytes).digest('hex'),nativeGround:native,targets};
 fs.writeFileSync(path.join(folder,'golden-s22-join-evidence.json'),JSON.stringify(receipt,null,2)+'\n');
 const receiptSHA256=crypto.createHash('sha256').update(fs.readFileSync(path.join(folder,'golden-s22-join-evidence.json'))).digest('hex');
 return targets.map(g=>({...g,proof:{...g.proof,evidenceFile:'golden-s22-join-evidence.json',evidenceFileSHA256:receiptSHA256}}));
}
function route(gate,transport){
 const radius=transport==='vehicle'?2.5:.48,limit=transport==='vehicle'?.18:.75,c=context(radius,limit);
 // The west route uses the existing bridge throat and avoids the railings at
 // z=-112. No new river crossing or guessed bridge deck is permitted.
 const via=[profile.hub,...(gate.side==='west'?[{x:-78,z:-106},{x:-132,z:-106}]:[]),gate.entry,gate.gate,gate.boundary],points=[];let expanded=0;
 for(let i=1;i<via.length;i++){const result=search(via[i-1],via[i],c);expanded+=result.expanded||0;if(result.failure)return{side:gate.side,transport,radius,gradeLimit:limit,failure:result.failure,failedLeg:[via[i-1],via[i]],expanded,pointChecks:c.pointChecks,nativeAccepted:false};points.push(...(points.length?result.points.slice(1):result.points));}
 let maxGrade=0,length=0;for(let i=1;i<points.length;i++){const check=c.segment(points[i-1],points[i],.25);assert(check,'Source route failed final quarter-metre dry/blocker/grade audit');maxGrade=Math.max(maxGrade,check.maxGrade);length+=distance(points[i-1],points[i]);}
 return{side:gate.side,transport,radius,gradeLimit:limit,points,length,maxGrade,expanded,pointChecks:c.pointChecks,sourceCollisionAndWaterPassed:true,nativeAccepted:false,vehicleHullSweepAccepted:false,curvatureAccepted:false};
}
function auxiliaryRoutes({previous,refreshFrom}={}){
 const dependencies=[['poi_s22','gate_west_turn'],['poi_s24','gate_south_turn'],['poi_s74','gate_east'],['site_roadOutpost_west_7','gate_west'],['landmark_s44','hub'],['poi_s27','place_roadOutpost'],['poi_s57','place_roadOutpost_turn']];
 return dependencies.map(([from,previousTarget])=>{
  const previousRow=previous?.find(r=>r.from===from);
  if(refreshFrom&&from!==refreshFrom&&previousRow){assert(previousRow.sourceCollisionAndWaterPassed===true&&!previousRow.failure,'Cannot reuse an unverified auxiliary '+from);return previousRow;}
  const n=definition.zone.nav.nodes.find(n=>n.id===from);assert(n,'Missing actual Golden functional node '+from);assert(definition.zone.nav.links.some(l=>l.includes(from)&&l.includes(previousTarget)),'Old functional link changed');
  const old={x:n.x??(n.tx-profile.width/4+.5)*2,z:n.z??(n.tz-profile.depth/4+.5)*2},native=nativeSource(),crossfallLimit=from==='poi_s22'?.45:null,c=context(.48,.4,.25,native,crossfallLimit);let start=old,anchorEvidence={kind:'retained-authored-functional-node',sourceNodeId:from,sourcePosition:old};
  if(from==='poi_s22'&&previousRow){start=previousRow.points?.[0]||previousRow.failedLeg?.[0];assert(start,'Missing retained watchtower start');anchorEvidence=previousRow.anchorEvidence;}
  else if(from==='poi_s24'||from==='poi_s22'||from==='poi_s57'){
   const stockyard=from==='poi_s24',resource=from==='poi_s57',prefix=stockyard?'s24_':resource?'s57_':'s22_',objects=definition.objects.filter(o=>o.id.startsWith(prefix));assert(objects.some(o=>o.id===(stockyard?'s24_g1':resource?'s57_r2':'s22_t1')),'Current native functional objects missing');
   const proposed=stockyard?{x:24,z:-34}:old,near=[];for(let x=-12;x<=12;x++)for(let z=-12;z<=12;z++)if(x*x+z*z<=144)near.push({x:proposed.x+x*.5,z:proposed.z+z*.5});near.sort((a,b)=>distance(a,proposed)-distance(b,proposed)||a.x-b.x||a.z-b.z);start=near.find(v=>c.at(v));
   if(!start)return{from,to:'hub',failure:'No dry unblocked current functional approach within 6m',nativeAccepted:false};
   const sourceFloorHeight=native.geometry.height(old.x,old.z);
   anchorEvidence={kind:stockyard?'current-authored-stockyard-approach':resource?'current-authored-resource-approach':'current-authored-watchtower-approach',sourceNodeId:from,sourcePosition:old,sourcePositionWet:S.isWaterAt(profile,old.x,old.z,.48,field),sourcePositionMissingNativeGround:sourceFloorHeight===null,sourceFloorHeight,sourcePositionRequiresNativeHeightBinding:resource&&Number.isFinite(sourceFloorHeight)&&(!Number.isFinite(n.y)||Math.abs(n.y-sourceFloorHeight-.1)>.2),sourcePositionBlockedBy:blockers.filter(b=>circleBlockerPenalty(old.x,old.z,.555,b)>1e-7).map(b=>b.objectId),proposedApproach:proposed,maximumSearchRadius:6,objects:objects.map(o=>({id:o.id,SHA256:hash(o),position:o.position,model:o.model})),reason:stockyard?'The old derived POI was left in the canal while its unchanged native stockyard objects occupy the current dry east-bank site.':resource?'Bind the old unbound resource POI to the actual native floor and the nearest supported dry approach to its unchanged authored cluster.':'The old derived POI was inside the actual watchtower blocker; use the nearest exterior approach without moving its native model.'};
  }
  const target=['landmark_s44','poi_s27','poi_s57'].includes(from)?definition.zone.nav.nodes.find(n=>n.id===previousTarget):null,end=target?{x:target.x??(target.tx-profile.width/4+.5)*2,z:target.z??(target.tz-profile.depth/4+.5)*2}:profile.hub;
  const attachments=from==='poi_s22'?acceptedAttachments({routes:JSON.parse(fs.readFileSync(path.join(folder,'golden-road-candidates.json'))).routes,auxiliaryRoutes:previous}):null;
  const result=search(start,end,c,{gridStep:from==='poi_s22'?1:2,targets:attachments}),common={from,sourceNodeId:from,to:result.target?.id||(target?previousTarget:'hub'),replaceLink:[from,previousTarget],anchorEvidence,transport:'pedestrian',radius:.48,gradeLimit:.4,...(crossfallLimit!==null?{crossfallLimit,gridStep:1}:{}),...(result.target?{joinProof:{...result.target.proof,nodeId:result.target.id,position:result.target.point},sourceSearchCost:result.sourceSearchCost,consideredAnchorCount:result.consideredAnchorCount}:{}),nativeGround:native.proof};
  if(result.failure)return{...common,failure:result.failure,failedLeg:[start,end],sourceEndpoint:{...start,wet:S.isWaterAt(profile,start.x,start.z,.48,field),blockers:blockers.filter(b=>circleBlockerPenalty(start.x,start.z,.555,b)>1e-7).map(b=>b.id)},nativeAccepted:false};
  let length=0,maxGrade=0,sourceCrossfall=0;for(let i=1;i<result.points.length;i++){const checked=c.segment(result.points[i-1],result.points[i],.25);assert(checked,'Auxiliary POI source path failed dry/blocker/grade audit');maxGrade=Math.max(maxGrade,checked.maxGrade);sourceCrossfall=Math.max(sourceCrossfall,checked.maxCrossfall||0);length+=distance(result.points[i-1],result.points[i]);}
  return{...common,points:result.points,length,maxGrade,...(crossfallLimit!==null?{sourceCrossfall}:{}),expanded:result.expanded,sourceCollisionAndWaterPassed:true,nativeAccepted:false};
 });
}
function main(){
 const auxiliaryOnly=process.argv.includes('--auxiliary-only');let rows=[],previous=null;
 if(auxiliaryOnly){previous=JSON.parse(fs.readFileSync(path.join(folder,'golden-road-candidates.json')));assert.equal(previous.profileSHA256,hash(profile));assert.equal(previous.definitionSHA256,hash(definition));assert.equal(previous.fieldSHA256,hash(field));rows=previous.routes;}
 else for(const gate of profile.gates){for(const transport of ['pedestrian','vehicle']){const row=route(gate,transport);rows.push(row);console.log(JSON.stringify({side:row.side,transport,failure:row.failure,length:row.length,maxGrade:row.maxGrade,controls:row.points?.length,expanded:row.expanded}));}}
 const refreshFrom=process.argv.find(a=>a.startsWith('--auxiliary-from='))?.slice('--auxiliary-from='.length),auxiliary=auxiliaryRoutes({previous:previous?.auxiliaryRoutes,refreshFrom});for(const row of auxiliary)console.log(JSON.stringify({auxiliaryFrom:row.from,failure:row.failure,length:row.length,maxGrade:row.maxGrade,sourceCrossfall:row.sourceCrossfall,controls:row.points?.length}));
 const output={schema:'roa.goldenRoadAdapterCandidates.v1',zoneId:profile.zoneId,profileSHA256:hash(profile),definitionSHA256:hash(definition),fieldSHA256:hash(field),preservesTerrainAndModels:true,preservesGateBoundaries:true,sourceHeightBasis:'canonical legacyDam bed + existing bridge; native-bound auxiliary rows use the actual saved runtime collider packet',routes:rows,auxiliaryRoutes:auxiliary,nativeGround:auxiliary.some(r=>r.nativeGround)?nativeSource().proof:undefined,nativeAccepted:false,applyAllowed:false};
 fs.writeFileSync(path.join(folder,'golden-road-candidates.json'),JSON.stringify(output,null,2)+'\n');
}
if(require.main===module)main();
module.exports={route,context,search,auxiliaryRoutes};
