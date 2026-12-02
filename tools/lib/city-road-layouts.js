'use strict';
// Pure city-road geometry. No route search, filesystem writes or grade-limit fallback.
const EPS=1e-7,opposite={north:'south',south:'north',east:'west',west:'east'},inward={north:{x:0,z:-1},south:{x:0,z:1},west:{x:1,z:0},east:{x:-1,z:0}};
function fail(code,detail){const e=new Error(code+': '+detail);e.code=code;throw e;}
const dist=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z);
function actualFootingHeight(p,v){
 const {foundationDistance,bridgeHeight}=require('../../src/server/sector-surface');
 const cores=(p.foundations||[]).filter(f=>(f.urbanSupport||f.nativeRoot!==undefined||f.id==='city_platform')&&foundationDistance(f,v.x,v.z)<=EPS);
 if(!cores.length)return null;
 const levels=cores.map(f=>f.levelPoints?.length?bridgeHeight({points:f.levelPoints,height:f.height},v.x,v.z):f.height);
 if(levels.some(h=>!Number.isFinite(h)))fail('INVALID_NATIVE_SUPPORT',p.zoneId);
 if(levels.some(h=>Math.abs(h-levels[0])>EPS))fail('OVERLAPPING_SUPPORT_LEVEL_CONFLICT',p.zoneId+' '+JSON.stringify(v));
 return levels[0];
}
function bounded(p,v,margin=0){if(!v||![v.x,v.z].every(Number.isFinite)||Math.abs(v.x)>p.width/2-margin+EPS||Math.abs(v.z)>p.depth/2-margin+EPS)fail('OUT_OF_PROFILE',p.zoneId+' '+JSON.stringify(v));return v;}
function world(p,v){bounded(p,v);return{x:p.mapMinX+(v.x/p.width+.5)*p.mapSpan,y:p.mapMinY+(.5-v.z/p.depth)*p.mapSpan};}
function local(p,w){return bounded(p,{x:((w.x-p.mapMinX)/p.mapSpan-.5)*p.width,z:(.5-(w.y-p.mapMinY)/p.mapSpan)*p.depth});}
function commonH(p,h){if(!Number.isFinite(h)||!(p.gain>0))fail('INVALID_H',p.zoneId);return p.datum+h/p.gain;}
function localH(p,h){return(h-p.datum)*p.gain;}
function seam(p,a,q,b,ha,hb){const wa=world(p,a),wb=world(q,b);if(Math.hypot(wa.x-wb.x,wa.y-wb.y)>EPS)fail('SEAM_XZ_MISMATCH',p.zoneId+' '+q.zoneId);if(ha!==undefined&&Math.abs(commonH(p,ha)-commonH(q,hb))>EPS)fail('SEAM_H_MISMATCH',p.zoneId+' '+q.zoneId);return {world:wa,a:{zone:p.zoneId,...a,h:ha},b:{zone:q.zoneId,...b,h:hb}};}
function sampleFillets(p,controls,radius=11,step=.5){
 if(!(radius>0&&step>0)||controls.length<2)fail('INVALID_ROUTE',p.zoneId);controls.forEach(v=>bounded(p,v));
 const pts=controls.filter((v,i)=>!i||dist(v,controls[i-1])>EPS),corners=new Map();
 for(let i=1;i<pts.length-1;i++){const a=pts[i-1],b=pts[i],c=pts[i+1],ab=dist(a,b),bc=dist(b,c),u={x:(b.x-a.x)/ab,z:(b.z-a.z)/ab},v={x:(c.x-b.x)/bc,z:(c.z-b.z)/bc},theta=Math.acos(Math.max(-1,Math.min(1,u.x*v.x+u.z*v.z))),sign=Math.sign(u.x*v.z-u.z*v.x);if(theta<1e-6)continue;if(Math.PI-theta<1e-5)fail('U_TURN',p.zoneId+' '+i);const trim=radius*Math.tan(theta/2),start={x:b.x-u.x*trim,z:b.z-u.z*trim},end={x:b.x+v.x*trim,z:b.z+v.z*trim},center={x:start.x-u.z*sign*radius,z:start.z+u.x*sign*radius};corners.set(i,{trim,start,end,center,theta,sign});}
 for(let i=1;i<pts.length;i++)if((corners.get(i-1)?.trim||0)+(corners.get(i)?.trim||0)>dist(pts[i-1],pts[i])-EPS)fail('RADIUS_SPACE',p.zoneId+' segment'+i);
 const result=[{...pts[0]}];const line=end=>{const a=result.at(-1),n=Math.ceil(dist(a,end)/step);for(let i=1;i<=n;i++)result.push(bounded(p,{x:a.x+(end.x-a.x)*i/n,z:a.z+(end.z-a.z)*i/n}));};
 for(let i=1;i<pts.length-1;i++){const c=corners.get(i);if(!c){line(pts[i]);continue;}line(c.start);const angle=Math.atan2(c.start.z-c.center.z,c.start.x-c.center.x),n=Math.ceil(radius*c.theta/step);for(let j=1;j<=n;j++)result.push(bounded(p,{x:c.center.x+radius*Math.cos(angle+c.sign*c.theta*j/n),z:c.center.z+radius*Math.sin(angle+c.sign*c.theta*j/n)}));}
 line(pts.at(-1));return result;
}
function road(p,id){const r=p.roads.find(r=>r.id===id);if(!r||!['road','track'].includes(r.type))fail('MISSING_AUTO_ROAD',p.zoneId+'/'+id);return r;}
function existingGate(p,side){return road(p,'gate_'+side).b;}
function pair(g,p,q,side){const a=g.zones.find(z=>z.id===p.zoneId),b=g.zones.find(z=>z.id===q.zoneId);if(!a?.edges?.[side]?.open||a.edges[side].to!==q.zoneId||!b?.edges?.[opposite[side]]?.open||b.edges[opposite[side]].to!==p.zoneId)fail('GRAPH_EDGE_CLOSED',p.zoneId+' '+side+' '+q.zoneId);return seam(p,existingGate(p,side),q,existingGate(q,opposite[side]));}
function inside(p,v,side,run=20){const n=inward[side];return bounded(p,{x:v.x+n.x*run,z:v.z+n.z*run});}
function cityControls(p,r,side){const b=r.b;const mids={north:[{x:1,z:44},{x:1,z:56}],west:[{x:-12,z:24},{x:-32,z:1},{x:-56,z:1}],east:[{x:12,z:24},{x:32,z:1},{x:56,z:1}],south:[{x:-12,z:24},{x:-32,z:4},{x:-32,z:-8},{x:-8,z:-32},{x:1,z:-44},{x:1,z:-56}]};return[r.a,...mids[side],inside(p,b,side,6),b];}
function buildChain({profiles,graph,cityZone,side,continuations=1,radius=11,step=.5}){
 const owner=profiles.find(p=>p.zoneId===cityZone);if(!owner)fail('MISSING_PROFILE',cityZone);const r=road(owner,'gate_'+side),cityLeg={zone:cityZone,road:r.id,controls:cityControls(owner,r,side),protected:false};cityLeg.points=sampleFillets(owner,cityLeg.controls,radius,step);const legs=[cityLeg],seams=[];let current=owner;
 for(let n=0;n<continuations;n++){const id=graph.zones.find(z=>z.id===current.zoneId)?.edges?.[side]?.to,next=profiles.find(p=>p.zoneId===id);if(!next)fail('MISSING_PROFILE',String(id));seams.push(pair(graph,current,next,side));const entrySide=opposite[side],entry=existingGate(next,entrySide),last=n===continuations-1,controls=[entry,inside(next,entry,entrySide),next.roadHub||next.hub];if(!last){const end=existingGate(next,side);controls.push(inside(next,end,side),end);}const leg={zone:next.zoneId,road:'gate_'+entrySide,continuationRoad:last?null:'gate_'+side,controls,points:sampleFillets(next,controls,radius,step)};legs.push(leg);current=next;}
 return{owner:cityZone,road:r.id,side,legs,seams,radius,step};
}
function solveGrade(chain,profiles,height,{target=.15,landing=12,maxCutFill=Infinity,fixedHeightAt,allowedAt}={}){
 // Use the same actual footing cores and common-height constraints as the
 // coupled optimizer. A named old city pad never implies a flat whole leg.
 const solved=optimizeGrade(chain,profiles,height,{target,landing,maxCutFill,fixedHeightAt,allowedAt});
 const corridors=solved.corridors.map(c=>({...c,halfWidth:3,curveHalfWidth:3.5,blend:6,strictTarget:target}));
 return{...solved,corridors,commonStartH:corridors[0].points[0].commonH,commonEndH:corridors.at(-1).points.at(-1).commonH,maxAbsCutFill:Math.max(...corridors.flatMap(c=>c.points.map(p=>Math.abs(p.cutFill)))),status:'analytic_geometry_only_requires_native_footprint_and_authority_checks',applyAllowed:false};
}
function hullSamples(pose,{length=8.1,width=2.5,offsetX=0,offsetZ=0,pivotX=0,pivotZ=0,skin=.04,step=.75}={offsetX:.43,offsetZ:-1.17,pivotX:.43,pivotZ:-3.38}){const yaw=pose.yaw,c=Math.cos(yaw),s=Math.sin(yaw),pts=[];for(const a of Array.from({length:Math.ceil((width+2*skin)/step)+1},(_,i)=>-(width/2+skin)+(width+2*skin)*i/Math.ceil((width+2*skin)/step)))for(const b of Array.from({length:Math.ceil((length+2*skin)/step)+1},(_,i)=>-(length/2+skin)+(length+2*skin)*i/Math.ceil((length+2*skin)/step))){const x=offsetX-pivotX+a,z=offsetZ-pivotZ+b;pts.push({x:pose.x+x*c+z*s,z:pose.z-x*s+z*c});}return pts;}
function validateFootprint(chain,profiles,{blocked=()=>false,wet=()=>false}={}){let blockedCount=0,wetCount=0,outsideCount=0;const first=[];for(const leg of chain.legs){const p=profiles.find(p=>p.zoneId===leg.zone);for(let i=0;i<leg.points.length;i++){const a=leg.points[Math.max(0,i-1)],b=leg.points[Math.min(leg.points.length-1,i+1)],pose={...leg.points[i],yaw:Math.atan2(b.x-a.x,b.z-a.z)};for(const pt of hullSamples(pose)){if(Math.abs(pt.x)>p.width/2||Math.abs(pt.z)>p.depth/2){outsideCount++;continue;}const bl=blocked(p,pt),w=wet(p,pt);if(bl)blockedCount++;if(w)wetCount++;if((bl||w)&&first.length<12)first.push({zone:p.zoneId,...pt,blocked:bl,wet:w});}}}return{blockedCount,wetCount,acrossProfileHullSamples:outsideCount,first,meaning:'Sampled source 2D hull footprint, not continuous/native physics sweep. Cross-border hull must be transformed to actual adjacent profile before acceptance.'};}
module.exports={bounded,world,local,commonH,localH,seam,sampleFillets,pair,buildChain,solveGrade,hullSamples,validateFootprint};

// Minimax cut/fill in local metres over a chain with mixed datum/gain. City
// Only actual structural footprint cores fix road heights; streets between
// separate terraces follow the terrain and the bounded common-height solve.
function optimizeGrade(chain,profiles,height,{target=.15,cityRampRun=36,landing=8.1,maxCutFill=Infinity,transport='auto',startHeightWorld,fixedHeightAt,allowedAt}={}) {
 if(!(transport==='rail'?target>0&&target<=.04:target>=.12&&target<=.18)||!(cityRampRun>0)||!(landing>=0))fail('INVALID_CITY_TARGET',String(target));
 if(new Set(chain.legs.map(l=>l.zone)).size!==chain.legs.length)fail('REPEATED_PROFILE','Explicit chain must not overlap itself');
 const owner=profiles.find(p=>p.zoneId===chain.owner);if(!owner)fail('MISSING_PROFILE',chain.owner);
 const city=chain.legs[0],cityDistance=[0];for(let i=1;i<city.points.length;i++)cityDistance.push(cityDistance.at(-1)+dist(city.points[i-1],city.points[i]));
 const firstPoint=chain.legs[0].points[0],firstFooting=actualFootingHeight(owner,firstPoint),floorH=startHeightWorld??commonH(owner,firstFooting??height(owner,firstPoint)),nodes=[],limits=[];let commonDistance=0,outerDistance=0;
 if(firstFooting!==null&&startHeightWorld!==undefined&&Math.abs(commonH(owner,firstFooting)-startHeightWorld)>EPS)fail('FIXED_STRUCTURE_CONFLICT',owner.zoneId);
 for(let li=0;li<chain.legs.length;li++){const leg=chain.legs[li],p=profiles.find(p=>p.zoneId===leg.zone);for(let i=0;i<leg.points.length;i++){
  const v=leg.points[i],run=i?dist(leg.points[i-1],v):0;commonDistance+=run/p.gain;if(li)outerDistance+=run;
  const supportH=actualFootingHeight(p,v),protectedFloor=supportH!==null;
  if(allowedAt&&allowedAt(p,v)===false)fail('TERRAIN_CONSTRAINT_CONFLICT',p.zoneId+' '+JSON.stringify(v));
  const h=height(p,v);if(!Number.isFinite(h))fail('INVALID_H',p.zoneId);
  nodes.push({zone:p.zoneId,...v,gain:p.gain,terrainH:h,terrainCommonH:commonH(p,h),commonDistance,protectedFloor,supportCommonH:protectedFloor?commonH(p,supportH):null});
  limits.push(target*run/p.gain);
 }}
 if(nodes.length<2)fail('INVALID_ROUTE',chain.owner);
 const rampStart=nodes[0].commonDistance;
 if(landing>0)for(let i=1;i<nodes.length;i++){const from=Math.max(0,(nodes[i].commonDistance-rampStart)*nodes[i].gain),to=Math.max(0,(nodes.at(-1).commonDistance-nodes[i-1].commonDistance)*nodes[i].gain);limits[i]*=Math.min(1,from/landing,to/landing);}
 const fixed=new Map();nodes.forEach((n,i)=>{if(n.protectedFloor)fixed.set(i,n.supportCommonH);});fixed.set(0,floorH);const lastSupport=nodes.at(-1).supportCommonH;fixed.set(nodes.length-1,lastSupport??nodes.at(-1).terrainCommonH);
 if(fixedHeightAt)nodes.forEach((n,i)=>{const p=profiles.find(p=>p.zoneId===n.zone),h=fixedHeightAt(p,n);if(h!==null&&h!==undefined){if(!Number.isFinite(h))fail('INVALID_FIXED_H',p.zoneId);if(fixed.has(i)&&Math.abs(fixed.get(i)-h)>1e-7&&(n.protectedFloor||(i===0&&startHeightWorld!==undefined)))fail('FIXED_STRUCTURE_CONFLICT',p.zoneId);fixed.set(i,h);}});
 function intervals(budget){const ranges=[];for(let i=0;i<nodes.length;i++){const n=nodes[i],anchor=fixed.get(i),d=budget/n.gain;let lo=anchor??n.terrainCommonH-d,hi=anchor??n.terrainCommonH+d;if(i){lo=Math.max(lo,ranges[i-1][0]-limits[i]);hi=Math.min(hi,ranges[i-1][1]+limits[i]);}if(lo>hi+1e-10)return null;ranges.push([lo,hi]);}return ranges;}
 let hi=1;while(!intervals(hi)&&hi<4096)hi*=2;if(!intervals(hi))fail('TARGET_GRADE_INFEASIBLE',chain.owner+'/'+chain.road);let low=0;for(let i=0;i<36;i++){const mid=(low+hi)/2;if(intervals(mid))hi=mid;else low=mid;}
 if(hi>maxCutFill+1e-6)fail('EARTHWORK_BUDGET_EXCEEDED',JSON.stringify({owner:chain.owner,road:chain.road,minimumMaxCutFill:hi,maxCutFill}));
 const ranges=intervals(hi+1e-7),solution=[];for(let i=nodes.length-1;i>=0;i--){let[lo,high]=ranges[i];if(i<nodes.length-1){lo=Math.max(lo,solution[i+1]-limits[i+1]);high=Math.min(high,solution[i+1]+limits[i+1]);}solution[i]=Math.max(lo,Math.min(high,nodes[i].terrainCommonH));}
 const corridors=chain.legs.map(leg=>({zone:leg.zone,road:leg.road,continuationRoad:leg.continuationRoad,halfWidth:3,blend:6,points:[],limits:[0]}));let index=0,maxGrade=0,maxGradeRate=0,lastSlope=null;
 for(let li=0;li<chain.legs.length;li++){const p=profiles.find(p=>p.zoneId===chain.legs[li].zone),c=corridors[li];for(let j=0;j<chain.legs[li].points.length;j++,index++){const n=nodes[index],h=localH(p,solution[index]);c.points.push({x:n.x,z:n.z,h,commonH:solution[index],cutFill:h-n.terrainH,protectedFloor:n.protectedFloor,fixedHeight:fixed.has(index)});if(j){const a=c.points[j-1],run=dist(a,n),slope=(h-a.h)/run;maxGrade=Math.max(maxGrade,Math.abs(slope));if(lastSlope!==null)maxGradeRate=Math.max(maxGradeRate,Math.abs(slope-lastSlope)/Math.max(run,.01));lastSlope=slope;c.limits.push(limits[index]*p.gain);}}}
 const seams=chain.seams.map((entry,i)=>{const a=corridors[i].points.at(-1),b=corridors[i+1].points[0],p=profiles.find(p=>p.zoneId===entry.a.zone),q=profiles.find(p=>p.zoneId===entry.b.zone);return seam(p,a,q,b,a.h,b.h);});
 return{corridors,seams,target,peakGrade:maxGrade,minimumMaxCutFill:hi,maxGradeChangePerMeter:maxGradeRate,verticalTransitionRun:landing,status:'minimax_source_candidate_requires_vertical_curve_native_hull_and_footing_solve',applyAllowed:false};
}
function assertCityControlProfile(p,control,target){
 if(!(target>=.12&&target<=.18)||!Array.isArray(control.points)||control.points.length<2||control.points.length!==control.limits.length)fail('INVALID_CITY_CONTROL',p.zoneId);
 for(let i=0;i<control.points.length;i++){const v=control.points[i];if(!Array.isArray(v)||v.length!==3||!v.every(Number.isFinite))fail('INVALID_CITY_CONTROL',p.zoneId);bounded(p,{x:v[0],z:v[1]});if(!Number.isFinite(control.limits[i])||control.limits[i]<0)fail('INVALID_CITY_LIMIT',p.zoneId);if(i){const a=control.points[i-1],run=Math.hypot(v[0]-a[0],v[1]-a[1]);if(run<=EPS||control.limits[i]>target*run+1e-6||Math.abs(v[2]-a[2])>control.limits[i]+1e-6)fail('CITY_GRADE_EXCEEDED',p.zoneId+' '+i);}else if(control.limits[i]!==0)fail('INVALID_CITY_LIMIT',p.zoneId);}
}
// Recipes stay disabled while any required route remains unsolved. This avoids
// silently turning a candidate search into a generated road or touching Core.
function cityPhysicalBindings(layouts,profiles){
 if(layouts.schema!=='roa.cityRoadLayouts.v1'||typeof layouts.enabled!=='boolean'||!Array.isArray(layouts.routes))fail('INVALID_CITY_LAYOUTS','schema');
 if(!layouts.enabled)return[];const bindings=[];
 for(const route of layouts.routes){if(route.action==='preserve')continue;if(route.state!=='solved'||!route.controlProfile||!route.sourceGeometry||!route.sourceObjectsSHA256)fail('UNSOLVED_CITY_ROUTE',route.zone+'/'+route.road);
  if(route.zone==='z_09_07'||route.zone==='z_08_13')fail('PROTECTED_CITY_OWNER',route.zone);
  const p=profiles.find(p=>p.zoneId===route.zone);if(!p)fail('MISSING_PROFILE',route.zone);assertCityControlProfile(p,route.controlProfile,route.targetGrade);
  bindings.push({...route,authoredRoute:true,strictCityGrade:true,preserveControls:true,preferredGrade:route.targetGrade,route:route.controlProfile.points.map(v=>v.slice(0,2))});
 }return bindings;
}
module.exports.optimizeGrade=optimizeGrade;
module.exports.cityGateControls=cityControls;
module.exports.assertCityControlProfile=assertCityControlProfile;
module.exports.cityPhysicalBindings=cityPhysicalBindings;

function assertInstalledCityLayouts(profiles,layouts){
 if(!layouts.enabled)return;for(const r of layouts.routes){if(r.action==='preserve')continue;const p=profiles.find(p=>p.zoneId===r.zone),c=p?.corridors.find(c=>c.id===r.zone+'_'+r.road);if(!c)fail('MISSING_CITY_CORRIDOR',r.zone+'/'+r.road);assertCityControlProfile(p,{points:c.points.map(v=>[v.x,v.z,v.h]),limits:c.limits},r.targetGrade);if(c.points.length!==r.controlProfile.points.length||c.points.some((v,i)=>Math.hypot(v.x-r.controlProfile.points[i][0],v.z-r.controlProfile.points[i][1],v.h-r.controlProfile.points[i][2])>1e-6))fail('CITY_CONTROLS_CHANGED',r.zone+'/'+r.road);}
}
module.exports.assertInstalledCityLayouts=assertInstalledCityLayouts;
