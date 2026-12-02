'use strict';

// The final, finite centre-line operator. Historical construction steps retain
// their predecessor hashes; this operator consumes their completed rail result.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const SCHEMA = 'roa.railTunnelCurves.v1';
const hash = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const EPS = 1e-5;
const add = (a,b) => ({x:a.x+b.x,y:a.y+b.y});
const sub = (a,b) => ({x:a.x-b.x,y:a.y-b.y});
const mul = (v,s) => ({x:v.x*s,y:v.y*s});
const length = v => Math.hypot(v.x,v.y);
const unit = v => {const n=length(v);assert(n>1e-9,'Zero tangent');return mul(v,1/n);};
const dot = (a,b) => a.x*b.x+a.y*b.y;
const stationKey = s => s.toFixed(5);

function railSource(catalog) {
  return catalog.profiles.filter(p=>p.railInfrastructure?.length).map(p=>({zoneId:p.zoneId,
    width:p.width,depth:p.depth,mapMinX:p.mapMinX,mapMinY:p.mapMinY,mapSpan:p.mapSpan,gain:p.gain,datum:p.datum,
    routes:p.railInfrastructure}));
}
function records(catalog) {
  return catalog.profiles.flatMap(p=>(p.railInfrastructure||[]).map(r=>({p,r})));
}
function chain(catalog) {
  const source=new Map();
  for(const {r} of records(catalog))for(const q of r.points) {
    const key=stationKey(q.alongMetres),point={s:q.alongMetres,x:q.worldX*16,y:q.worldY*16,H:q.worldHeight*160,kinds:[q.kind]};
    const prior=source.get(key);
    if(prior){assert(Math.hypot(point.x-prior.x,point.y-prior.y)<.0001&&Math.abs(point.H-prior.H)<.0001,
      'Copies disagree at original station '+key);if(!prior.kinds.includes(q.kind))prior.kinds.push(q.kind);}
    else source.set(key,point);
  }
  const out=[...source.values()].sort((a,b)=>a.s-b.s);
  assert(out.length>2,'Actual connected rail source is absent');
  for(let i=1;i<out.length;i++)assert(out[i].s>out[i-1].s,'Unordered canonical source stations');
  return out;
}
function sample(points,s) {
  assert(s>=points[0].s-EPS&&s<=points.at(-1).s+EPS,'Window leaves actual line');
  let i=1;while(i<points.length-1&&points[i].s<s)i++;
  const a=points[i-1],b=points[i],t=(s-a.s)/(b.s-a.s);
  return {s,x:a.x+(b.x-a.x)*t,y:a.y+(b.y-a.y)*t,H:a.H+(b.H-a.H)*t};
}
function direction(points,s,side) {
  const a=sample(points,s+(side<0?-.02:0)),b=sample(points,s+(side>0?.02:0));
  return unit(sub(b,a));
}
function bezier(controls,t) {
  const u=1-t;
  return {x:u*u*u*controls[0].x+3*u*u*t*controls[1].x+3*u*t*t*controls[2].x+t*t*t*controls[3].x,
    y:u*u*u*controls[0].y+3*u*u*t*controls[1].y+3*u*t*t*controls[2].y+t*t*t*controls[3].y};
}
function derivatives(c,t) {
  const u=1-t;
  return {v:add(add(mul(sub(c[1],c[0]),3*u*u),mul(sub(c[2],c[1]),6*u*t)),mul(sub(c[3],c[2]),3*t*t)),
    a:add(mul(add(sub(c[2],mul(c[1],2)),c[0]),6*u),mul(add(sub(c[3],mul(c[2],2)),c[1]),6*t))};
}
function curveMetrics(c) {
  let minimum=Infinity,run=0,prior=bezier(c,0),minimumSpeed=Infinity;
  for(let i=0;i<=2048;i++) {
    const t=i/2048,{v,a}=derivatives(c,t),speed=length(v),cross=Math.abs(v.x*a.y-v.y*a.x);
    assert(speed>1e-7,'Cubic has a cusp or a hidden reversing duplicate');minimumSpeed=Math.min(minimumSpeed,speed);
    if(cross>1e-10)minimum=Math.min(minimum,speed*speed*speed/cross);
    const at=bezier(c,t);if(i)run+=length(sub(at,prior));prior=at;
  }
  return {minimumRadius:minimum,arcLength:run,minimumSpeed};
}
function tangentAngle(a,b) {return Math.acos(Math.max(-1,Math.min(1,dot(unit(a),unit(b)))))*180/Math.PI;}
function makeWindow(points,id,start,end,mode='tangentBlend',radius=42) {
  const a=sample(points,start),b=sample(points,end),incoming=direction(points,start,-1),outgoing=direction(points,end,1);
  let controls;
  if(mode==='circular') {
    const angle=tangentAngle(incoming,outgoing)*Math.PI/180;
    const handle=4/3*Math.tan(angle/4)*radius;
    controls=[{x:a.x,y:a.y},add(a,mul(incoming,handle)),sub(b,mul(outgoing,handle)),{x:b.x,y:b.y}];
  } else {
    const handle=length(sub(b,a))/3;
    controls=[{x:a.x,y:a.y},add(a,mul(incoming,handle)),sub(b,mul(outgoing,handle)),{x:b.x,y:b.y}];
  }
  return {id,startMetres:start,endMetres:end,mode,controls,sourceStart:a,sourceEnd:b,
    sourceEndpointTangentDegrees:tangentAngle(incoming,outgoing),metrics:curveMetrics(controls)};
}
function draft(catalog) {
  const points=chain(catalog),windows=[];
  const singles=[
    ['rail6_7',1932.6600351269033],['rail7_8',2284.6600351269035],
    ['rail8_9',2582.27723893071],['rail11_12',3248.299083635578],['rail12_13',3338.497193417287]
  ];
  for(const [id,s] of singles) {
    const angle=tangentAngle(direction(points,s,-1),direction(points,s,1))*Math.PI/180;
    const trim=42*Math.tan(angle/2);
    assert(trim>0&&trim<40,'Unexpected finite joint angle '+id);
    windows.push(makeWindow(points,id,s-trim,s+trim,'circular',42));
  }
  // These are short doglegs, not two independent bend sites. One cubic joins
  // the incoming and outgoing lines across both original connector endpoints.
  // The western window stops before the protected Golden bridge/apron pin.
  windows.push(makeWindow(points,'golden_west_short_connector',2823.7219911192105-65,2825.4099111192104+6));
  // Search a bounded explicit design family; retain only measured R >= 40 m.
  let east=null;
  for(const before of [28,34,42,50,58])for(const after of [25,30,36,42]) {
    const trial=makeWindow(points,'golden_east_short_connector',3166.3911753951156-before,3173.7313653951155+after);
    if(trial.metrics.minimumRadius>=40&&(!east||trial.endMetres-trial.startMetres<east.endMetres-east.startMetres))east=trial;
  }
  assert(east,'No bounded R40 design fits the eastern short connector');windows.push(east);
  windows.sort((a,b)=>a.startMetres-b.startMetres);
  for(let i=1;i<windows.length;i++)assert(windows[i].startMetres>windows[i-1].endMetres,'Finite windows overlap');
  return {schema:SCHEMA,sourceRailSHA256:hash(railSource(catalog)),minimumNewRadiusMetres:40,
    maximumGrade:.04,heightMode:'minimumContinuousGradeFeasible',windows,
    preservedNativeRollingStock:{prefab:'Kromka_ServiceMetroCar',bodyLength:10.3,bodyWidth:3.15,bogieCentres:6.6,
      bogieAxleBase:1.3,roofHeight:3.48,evidence:'unity-client/Assets/Editor/RoaSiteIndustryAssets.cs:591'},
    protectedGolden:{zoneId:'z_10_10',sourceRoadId:'ore_freight_rail_authored',localX:[-152,-12],localZ:-106}};
}
function apply(input,plan) {
  assert.equal(plan.schema,SCHEMA);assert.equal(hash(railSource(input)),plan.sourceRailSHA256,'Final rail predecessor changed');
  assert(['preserveEveryOriginalPoint','minimumContinuousGradeFeasible'].includes(plan.heightMode));assert.equal(plan.minimumNewRadiusMetres,40);
  const catalog=structuredClone(input),original=chain(input),newChain=[],windows=plan.windows;
  for(const window of windows) {
    assert(window.startMetres<window.endMetres&&window.controls.length===4);
    const a=sample(original,window.startMetres),b=sample(original,window.endMetres);
    assert(length(sub(a,window.controls[0]))<1e-6&&length(sub(b,window.controls[3]))<1e-6,'Actual finite end pin changed');
    assert(curveMetrics(window.controls).minimumRadius>=plan.minimumNewRadiusMetres,'New cubic tighter than R40');
    assert(tangentAngle(sub(window.controls[1],window.controls[0]),direction(original,window.startMetres,-1))<.0001,
      'Incoming tangent discontinuity');
    assert(tangentAngle(sub(window.controls[3],window.controls[2]),direction(original,window.endMetres,1))<.0001,
      'Outgoing tangent discontinuity');
  }
  // Constant-distance lookup prevents irregular source samples from producing a
  // sequence of equal positions. Each original station retains one unique point.
  const lookup=new Map(windows.map(w=>{
    const samples=[];let s=0,previous=bezier(w.controls,0);samples.push({t:0,s:0});
    for(let i=1;i<=4096;i++){const at=bezier(w.controls,i/4096);s+=length(sub(at,previous));samples.push({t:i/4096,s});previous=at;}
    return [w.id,{samples,total:s}];
  }));
  for(const point of original) {
    const window=windows.find(w=>point.s>w.startMetres&&point.s<w.endMetres);let next={...point};
    if(window) {
      const table=lookup.get(window.id),target=(point.s-window.startMetres)/(window.endMetres-window.startMetres)*table.total;
      let lo=0,hi=table.samples.length-1;while(lo+1<hi){const middle=(lo+hi)>>1;if(table.samples[middle].s<target)lo=middle;else hi=middle;}
      const a=table.samples[lo],b=table.samples[hi],t=a.t+(b.t-a.t)*(target-a.s)/(b.s-a.s);
      next={...next,...bezier(window.controls,t)};
    }
    newChain.push(next);
  }
  let station=original[0].s;for(let i=0;i<newChain.length;i++) {
    if(i){const distance=length(sub(newChain[i],newChain[i-1]));assert(distance>1e-6,'Duplicate canonical centre-line point');station+=distance;}
    newChain[i].actualStation=station;
  }
  const fixed=new Map([[stationKey(original[0].s),original[0].H],[stationKey(original.at(-1).s),original.at(-1).H]]);
  for(const {p,r} of records(input))if(p.zoneId===plan.protectedGolden.zoneId&&r.sourceRoadId===plan.protectedGolden.sourceRoadId)
    for(const q of r.points)if(q.x>=plan.protectedGolden.localX[0]&&q.x<=plan.protectedGolden.localX[1])
      fixed.set(stationKey(q.alongMetres),q.worldHeight*160);
  let vertical={maximumHeightDelta:0,preferredNonTunnelPinsFeasible:true,hardPins:fixed.size};
  if(plan.heightMode==='minimumContinuousGradeFeasible')vertical=solveHeights(original,newChain,fixed,plan.maximumGrade);
  const byStation=new Map(newChain.map(q=>[stationKey(q.s),q]));
  const changed=[],stationOnly=[],changedRecords=[],nativeZones=new Set(),nativeBounds={},groundRecutZones=new Set(),openFloorRecutZones=new Set();
  for(const {p,r} of records(catalog)) {
    const before=input.profiles.find(q=>q.zoneId===p.zoneId).railInfrastructure.find(q=>q.id===r.id);
    let moved=false;
    for(let i=0;i<r.points.length;i++) {
      const q=r.points[i],old=before.points[i],at=byStation.get(stationKey(old.alongMetres));assert(at,'Unmapped source station');
      if(Math.hypot(at.x/16-old.worldX,at.y/16-old.worldY)>1e-10) {
        q.worldX=at.x/16;q.worldY=at.y/16;
        q.x=((q.worldX-p.mapMinX)/p.mapSpan-.5)*p.width;
        q.z=(.5-(q.worldY-p.mapMinY)/p.mapSpan)*p.depth;moved=true;
      }
      if(Math.abs(at.H/160-old.worldHeight)>1e-12){q.worldHeight=at.H/160;q.h=(q.worldHeight-p.datum)*p.gain;moved=true;}
      q.alongMetres=at.actualStation;
      if(plan.heightMode==='preserveEveryOriginalPoint')assert(q.h===old.h&&q.worldHeight===old.worldHeight,'Vertical control changed');
      if(p.zoneId===plan.protectedGolden.zoneId&&r.sourceRoadId===plan.protectedGolden.sourceRoadId
        &&old.x>=plan.protectedGolden.localX[0]&&old.x<=plan.protectedGolden.localX[1])
        assert(q.x===old.x&&q.z===old.z&&q.h===old.h,'Golden bridge/apron pin moved');
    }
    assert.equal(r.points.length,before.points.length,'Point count changed');
    assert.equal(hash(r.spans),hash(before.spans),'Authored span identity/index changed');
    if(moved){
      let actualInfluence=false;
      for(let i=1;i<r.points.length;i++) {
        const oldA=before.points[i-1],oldB=before.points[i],a=r.points[i-1],b=r.points[i];
        if(a.x===oldA.x&&a.z===oldA.z&&b.x===oldB.x&&b.z===oldB.z&&a.h===oldA.h&&b.h===oldB.h)continue;
        const margin=Math.max(...[oldA,oldB,a,b].map(v=>(v.earthworkHalfWidth??r.halfWidth)+(v.earthworkBlend??8)))
          +Math.hypot(p.width/(p.terrainSegments===256?256:128),p.depth/(p.terrainSegments===256?256:128));
        const bounds={minX:Math.min(a.x,b.x,oldA.x,oldB.x)-margin,maxX:Math.max(a.x,b.x,oldA.x,oldB.x)+margin,
          minZ:Math.min(a.z,b.z,oldA.z,oldB.z)-margin,maxZ:Math.max(a.z,b.z,oldA.z,oldB.z)+margin};
        if(bounds.maxX< -p.width/2||bounds.minX>p.width/2||bounds.maxZ< -p.depth/2||bounds.minZ>p.depth/2)continue;
        actualInfluence=true;nativeZones.add(p.zoneId);
        if(a.x!==oldA.x||a.z!==oldA.z||b.x!==oldB.x||b.z!==oldB.z)groundRecutZones.add(p.zoneId);
        // A changed cut/fill/at-grade floor also moves its exposed soil bearing
        // surface. Retaining that old lattice can bury even the rail head.
        if((a.kind!=='tunnel'||b.kind!=='tunnel')&&Math.max(Math.abs(a.h-oldA.h),Math.abs(b.h-oldB.h))>.0001)
          openFloorRecutZones.add(p.zoneId);
        const current=nativeBounds[p.zoneId]||{minX:Infinity,maxX:-Infinity,minZ:Infinity,maxZ:-Infinity};
        current.minX=Math.min(current.minX,bounds.minX);current.maxX=Math.max(current.maxX,bounds.maxX);
        current.minZ=Math.min(current.minZ,bounds.minZ);current.maxZ=Math.max(current.maxZ,bounds.maxZ);nativeBounds[p.zoneId]=current;
      }
      changedRecords.push({zoneId:p.zoneId,id:r.id,foreign:!!r.foreign,actualInfluence});if(!changed.includes(p.zoneId))changed.push(p.zoneId);
    }
    else if(hash(r)!==hash(before)&&!stationOnly.includes(p.zoneId))stationOnly.push(p.zoneId);
  }
  // The overview consumes the same complete sampled line. Moving just its old
  // corner controls would replace an angular polyline with another angular
  // polyline and omit the new finite curves entirely.
  const global=catalog.globalInfrastructureOverrides?.ore_freight_rail;
  if(global?.points)global.points=newChain.map(q=>({x:q.x/16,y:q.y/16,H160:q.H,stationMetres:q.actualStation}));
  let maximumGrade=0,maximumNewXYGrade=0,minimumDiscreteRadius=Infinity,minimumChangedRadius=Infinity,duplicates=0;
  for(let i=1;i<newChain.length;i++) {
    const a=newChain[i-1],b=newChain[i],run=length(sub(b,a));if(run<=1e-6)duplicates++;
    maximumGrade=Math.max(maximumGrade,Math.abs(b.H-a.H)/Math.max(run,1e-12));
    if(length(sub(a,original[i-1]))>1e-9||length(sub(b,original[i]))>1e-9)
      maximumNewXYGrade=Math.max(maximumNewXYGrade,Math.abs(b.H-a.H)/Math.max(run,1e-12));
    if(i+1<newChain.length) {
      const c=newChain[i+1],ab=run,bc=length(sub(c,b)),ac=length(sub(c,a)),u=sub(b,a),v=sub(c,a),cross=Math.abs(u.x*v.y-u.y*v.x);
      if(cross>1e-7){const radius=ab*bc*ac/(2*cross);minimumDiscreteRadius=Math.min(minimumDiscreteRadius,radius);
        if(windows.some(w=>b.s>=w.startMetres-2&&b.s<=w.endMetres+2))minimumChangedRadius=Math.min(minimumChangedRadius,radius);}
    }
  }
  const rolling=plan.preservedNativeRollingStock,R=plan.minimumNewRadiusMetres;
  const inside=R-Math.sqrt(R*R-(rolling.bogieCentres*.5)**2);
  const outside=Math.sqrt((R+rolling.bodyWidth/2)**2+(rolling.bodyLength*.5)**2)-R-rolling.bodyWidth/2;
  const envelopeHalf=rolling.bodyWidth/2+Math.max(inside,outside)+.25;
  const physicalHalf=rolling.bodyWidth/2+Math.max(inside,outside);
  const archAtRoofCorner=1.1+(4.5-1.1)*Math.sqrt(1-(physicalHalf/3.35)**2);
  const report={schema:'roa.railTunnelCurvesCandidate.v1',sourceRailSHA256:plan.sourceRailSHA256,
    resultRailSHA256:hash(railSource(catalog)),newCurveMinimumRadius:Math.min(...windows.map(w=>curveMetrics(w.controls).minimumRadius)),
    entireLineMinimumDiscreteRadius:minimumDiscreteRadius,minimumChangedWindowSampleRadius:minimumChangedRadius,
    maximumGrade,maximumNewXYGrade,gradePass:maximumGrade<=plan.maximumGrade+.00001,
    pointDuplicates:duplicates,sourcePointCountsAndSpanIDsPreserved:true,vertical,
    allOriginalPointHeightsExact:vertical.maximumHeightDelta===0,
    goldenBridgeAndApronUnchanged:true,foreignCopiesShareCanonicalCurve:true,actualStationsRecomputed:true,
    changedGeometryZones:changed.sort(),stationMetadataOnlyZones:stationOnly.filter(z=>!changed.includes(z)).sort(),changedRecords,
    windows:windows.map(w=>({id:w.id,from:w.startMetres,to:w.endMetres,...curveMetrics(w.controls)})),
    rollingStock:{...rolling,minimumNewCurveRadius:R,innerCentreThrow:inside,outerCornerThrow:outside,
      sweptHalfWidthWithQuarterMetreMargin:envelopeHalf,tunnelHalfWidthAtSpringing:3.35,
      sideClearanceAtSpringing:3.35-envelopeHalf,
      trackRailHeadAboveFormation:.270,roofCornerClearance:archAtRoofCorner-(rolling.roofHeight+.270),
      minimumMeasuredExistingRadius:minimumDiscreteRadius,
      assetGaugeMismatch:{authoredWheelCentreSpacing:2.36,freightTrackGauge:1.52},
      evidenceScope:'Static native service-car body envelope only; no compatible working freight rolling stock or train controller found'},
    status:'CANDIDATE_REQUIRES_NATIVE_AND_VERTICAL_ACCEPTANCE',
    nativeGroundRequired:[...new Set([...groundRecutZones,...openFloorRecutZones])].sort(),
    nativeXYGroundRequired:[...groundRecutZones].sort(),nativeOpenFloorHeightGroundRequired:[...openFloorRecutZones].sort(),
    actualNativeGeometryZones:[...nativeZones].sort(),nativeInfluenceBounds:nativeBounds,
    sourceTerrainResurveyRequired:true,originalKindsRetainedPendingSurvey:true,
    blockersAndPortalsRebuildRequired:true};
  catalog.railTunnelCurves={schema:SCHEMA,planSHA256:hash(plan),sourceRailSHA256:plan.sourceRailSHA256};
  // RoaZoneReliefProjection's actual Golden producer always uses 256 segments.
  catalog.profiles.find(p=>p.zoneId===plan.protectedGolden.zoneId).terrainSegments=256;
  return {catalog,report,chain:newChain.map(q=>({x:q.x,y:q.y,H:q.H,s:q.actualStation,actualStation:q.actualStation,sourceStation:q.s}))};
}
module.exports={SCHEMA,hash,railSource,chain,sample,bezier,derivatives,curveMetrics,draft,apply};

// Minimise the largest rail-floor height correction, with genuine bridge and
// terminal pins immutable. A feasible cone is constructed in both directions;
// back-substitution clamps to the original elevation wherever that is possible.
function solveHeights(original,points,fixed,maximumGrade) {
  function reachAt(i) {
    const run=length(sub(points[i],points[i-1]));
    const oldGeometry=length(sub(points[i],original[i]))<1e-9&&length(sub(points[i-1],original[i-1]))<1e-9;
    // The installed F32-derived profile has microscopic pre-existing station
    // roundoff. Keep that original unchanged edge admissible exactly; new XY
    // edges receive the actual four-percent limit, never the old short run.
    return oldGeometry?Math.max(maximumGrade*run,Math.abs(original[i].H-original[i-1].H)):maximumGrade*run;
  }
  // First try to leave all non-tunnel source points unchanged. This can be
  // impossible when an entire already-4% interval has been shortened by fillets.
  // The caller is told explicitly when this preference had to be relaxed.
  const fixedOnly=(delta,pins,output=false)=>{
    const low=[],high=[];
    for(let i=0;i<points.length;i++) {
      const pin=pins.get(stationKey(points[i].s));
      let lo=pin===undefined?original[i].H-delta:pin,hi=pin===undefined?original[i].H+delta:pin;
      if(i){const reach=reachAt(i);lo=Math.max(lo,low[i-1]-reach);hi=Math.min(hi,high[i-1]+reach);}
      if(lo>hi+1e-9)return null;low.push(lo);high.push(hi);
    }
    if(!output)return {low,high};
    const solved=Array(points.length);solved[points.length-1]=Math.max(low.at(-1),Math.min(high.at(-1),original.at(-1).H));
    for(let i=points.length-2;i>=0;i--){const reach=reachAt(i+1),lo=Math.max(low[i],solved[i+1]-reach),hi=Math.min(high[i],solved[i+1]+reach);assert(lo<=hi+1e-8,'Grade cone back substitution failed');solved[i]=Math.max(lo,Math.min(hi,original[i].H));}
    return solved;
  };
  let hi=.25;while(!fixedOnly(hi,fixed)){hi*=2;assert(hi<=8,'Fixed real bridge/terminal heights do not admit a bounded 4% profile');}
  let lo=0;for(let i=0;i<60;i++){const mid=(lo+hi)*.5;if(fixedOnly(mid,fixed))hi=mid;else lo=mid;}
  const preferred=new Map(fixed),nonTunnel=original.map((q,i)=>({q,i})).filter(v=>v.q.kinds.some(k=>k!=='tunnel'));
  let preservedNonTunnelPins=0;
  const allPreferred=new Map(fixed);for(const {q} of nonTunnel)allPreferred.set(stationKey(q.s),q.H);
  const allPreferredFeasible=!!fixedOnly(hi+1e-7,allPreferred);
  // Keep as many existing outdoor controls fixed as their neighbour grade
  // cones permit; the complete maximum-height minimisation remains unchanged.
  for(const {q} of nonTunnel){const key=stationKey(q.s);if(preferred.has(key))continue;preferred.set(key,q.H);if(fixedOnly(hi+1e-7,preferred))preservedNonTunnelPins++;else preferred.delete(key);}
  const solved=fixedOnly(hi+1e-7,preferred,true),ranges=[];let max=0,changedOutdoor=0,maximumOutdoorDelta=0;
  for(let i=0;i<points.length;i++) {
    const delta=solved[i]-original[i].H;points[i].H=Math.abs(delta)<1e-9?original[i].H:solved[i];max=Math.max(max,Math.abs(delta));
    if(Math.abs(delta)>.0001){
      if(original[i].kinds.some(k=>k!=='tunnel')){changedOutdoor++;maximumOutdoorDelta=Math.max(maximumOutdoorDelta,Math.abs(delta));}
      const last=ranges.at(-1);if(last&&last.lastIndex===i-1){last.to=points[i].s;last.lastIndex=i;last.maximumDelta=Math.max(last.maximumDelta,Math.abs(delta));}else ranges.push({from:points[i].s,to:points[i].s,firstIndex:i,lastIndex:i,maximumDelta:Math.abs(delta)});
    }
  }
  for(const [s,H] of fixed){const at=points.find(p=>stationKey(p.s)===s);assert(at&&Math.abs(at.H-H)<1e-8,'Bridge/terminal vertical pin moved');at.H=H;}
  return {method:'minimumMaximumCorrectionReachableGradeCones',maximumHeightDelta:max,hardPins:fixed.size,
    unchangedOutsideRequiredGradeCones:true,changedRanges:ranges,preferredNonTunnelPinsFeasible:allPreferredFeasible,
    nonTunnelSourcePoints:nonTunnel.length,preservedNonTunnelPins,changedNonTunnelPoints:changedOutdoor,maximumNonTunnelHeightDelta:maximumOutdoorDelta,
    verticalSourcePointCount:points.length,maximumAllowedGrade:maximumGrade};
}
