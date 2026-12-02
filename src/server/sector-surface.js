'use strict';
const surveyedSoilGrading=require('./sector-soil-grading');
const stvorConcreteTraffic=require('./sector-stvor-concrete-traffic');
const {soilBridge: retainedSoilBridge}=require('./sector-retained-bridge-earthwork');

const { blendNaturalBanks } = require('./natural-bank-profile');
const { sampleBridgeRibbon } = require('./sector-bridge-ribbon');

// Geometry shared by authoring, navigation checks and authoritative movement.
// Profiles are immutable authored data, never samples of a modified map preview.
function clamp(x, a, b) { return Math.max(a, Math.min(b, x)); }
function smooth(a, b, x) { const t = clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
function segmentDistance(x, z, a, b) {
  const dx = b.x - a.x, dz = b.z - a.z;
  const t = clamp(((x - a.x) * dx + (z - a.z) * dz) / (dx * dx + dz * dz || 1), 0, 1);
  return { distance: Math.hypot(x - a.x - dx * t, z - a.z - dz * t), t };
}
function sampleField(field, x, y) {
  const u = clamp(x / field.width, 0, 1) * (field.samplesX - 1);
  const v = clamp(y / field.depth, 0, 1) * (field.samplesY - 1);
  const ix = Math.min(Math.floor(u), field.samplesX - 2), iy = Math.min(Math.floor(v), field.samplesY - 2);
  const f = u - ix, g = v - iy, h = field.heights, row = iy * field.samplesX + ix;
  return (h[row] * (1 - f) + h[row + 1] * f) * (1 - g)
    + (h[row + field.samplesX] * (1 - f) + h[row + field.samplesX + 1] * f) * g;
}
function mapPoint(profile, x, z) {
  return { x: profile.mapMinX + (x / profile.width + 0.5) * profile.mapSpan,
    y: profile.mapMinY + (0.5 - z / profile.depth) * profile.mapSpan };
}
function sourcePoint(x,y) {
  const distance=Math.hypot(Math.max(200-x,0,x-220),Math.max(200-y,0,y-220));
  return {x:x-4.2*(1-smooth(0,10,distance)),y};
}
function rawHeight(profile, field, x, z) {
  const mapped = mapPoint(profile, x, z), p=sourcePoint(mapped.x,mapped.y);
  return (sampleField(field, p.x, p.y) - profile.datum) * profile.gain;
}
const waterIndexes=new WeakMap();
const railIndexes=new WeakMap();
const portalApproachIndexes=new WeakMap();
function railIndex(profile) {
  let index=railIndexes.get(profile);
  if(index?.source===profile.railInfrastructure)return index;
  const size=16,cells=new Map();
  for(const route of profile.railInfrastructure||[])for(let i=1;i<(route.points?.length||0);i++) {
    const a=route.points[i-1],b=route.points[i],margin=Math.max(route.halfWidth+8,
      (a.earthworkHalfWidth??route.halfWidth)+(a.earthworkBlend??(a.kind==='tunnel'?2:8)),
      (b.earthworkHalfWidth??route.halfWidth)+(b.earthworkBlend??(b.kind==='tunnel'?2:8)));
    for(let ix=Math.floor((Math.min(a.x,b.x)-margin)/size);ix<=Math.floor((Math.max(a.x,b.x)+margin)/size);ix++)
      for(let iz=Math.floor((Math.min(a.z,b.z)-margin)/size);iz<=Math.floor((Math.max(a.z,b.z)+margin)/size);iz++) {
        const key=ix+','+iz;if(!cells.has(key))cells.set(key,[]);cells.get(key).push({route,a,b,segment:i});
      }
  }
  index={source:profile.railInfrastructure,size,cells};railIndexes.set(profile,index);return index;
}
function railAt(profile,x,z) {
  if(!profile.railInfrastructure?.length)return null;
  const index=railIndex(profile),key=Math.floor(x/index.size)+','+Math.floor(z/index.size);
  let nearest=null;
  for(const item of index.cells.get(key)||[]) {
    const sample=segmentDistance(x,z,item.a,item.b);
    const earthworkHalfWidth=(item.a.earthworkHalfWidth??item.route.halfWidth)
      +((item.b.earthworkHalfWidth??item.route.halfWidth)-(item.a.earthworkHalfWidth??item.route.halfWidth))*sample.t;
    const earthworkBlend=(item.a.earthworkBlend??(item.a.kind==='tunnel'?2:8))
      +((item.b.earthworkBlend??(item.b.kind==='tunnel'?2:8))-(item.a.earthworkBlend??(item.a.kind==='tunnel'?2:8)))*sample.t;
    if(sample.distance>Math.max(item.route.halfWidth+8,earthworkHalfWidth+earthworkBlend) || nearest&&sample.distance>=nearest.distance)continue;
    const t=sample.t;
    let civilWeight=null;
    if(item.route.civilEarthworkTransition!==undefined) {
      const civil=item.route.civilEarthworkTransition;
      if(!civil||!['roa.finiteRailCivilEarthworkTransition.v1','roa.finiteRailCivilEarthworkTransition.v2'].includes(civil.schema)||!Number.isFinite(civil.startMetres)||!Number.isFinite(civil.endMetres)||civil.endMetres<=civil.startMetres||!Number.isFinite(item.a.alongMetres)||!Number.isFinite(item.b.alongMetres))throw Error('Invalid finite rail civil transition');
      if(civil.schema==='roa.finiteRailCivilEarthworkTransition.v2'&&(![0,1].includes(civil.fromWeight)||![0,1].includes(civil.toWeight)||civil.fromWeight===civil.toWeight||Object.keys(civil).sort().join(',')!=='endMetres,fromWeight,schema,startMetres,toWeight'))throw Error('Invalid directional rail civil transition');
      const station=item.a.alongMetres+(item.b.alongMetres-item.a.alongMetres)*t;
      if(station>=civil.startMetres&&station<=civil.endMetres){const t=smooth(civil.startMetres,civil.endMetres,station);civilWeight=civil.schema==='roa.finiteRailCivilEarthworkTransition.v2'?civil.fromWeight+(civil.toWeight-civil.fromWeight)*t:t;}
    }
    nearest={distance:sample.distance,halfWidth:item.route.halfWidth,earthworkHalfWidth,earthworkBlend,civilWeight,
      h:item.a.h+(item.b.h-item.a.h)*t,
      surfaceH:item.a.surfaceH+(item.b.surfaceH-item.a.surfaceH)*t,
      kind:t<.5?item.a.kind:item.b.kind};
  }
  return nearest;
}
// A retained city approach is soil engineering, not an operating railway.
// Its finite original operands use the same arithmetic as the former grading;
// the adapter is private and never enters rendering, collision or rail walking.
const formerCivilProfiles=new WeakMap();
function formerRailCivilAt(profile,x,z) {
  const rows=profile.formerRailCivilEarthworks;if(rows===undefined||rows.length===0)return null;
  let cached=formerCivilProfiles.get(profile);
  if(!cached||cached.source!==rows){
    if(!Array.isArray(rows)||rows.length>2||!['z_14_10','z_15_10'].includes(profile.zoneId))throw Error('Invalid former rail civil owner');
    const ids=new Set();
    for(const r of rows){
      if(!r||r.schema!=='roa.formerRailCivilEarthwork.v1'||typeof r.id!=='string'||ids.has(r.id)||!/^relay_city_west_road_civil_[0-9]+$/.test(r.id)||typeof r.sourceRailId!=='string'||!r.sourceRailId.startsWith(profile.zoneId+'_ore_freight_rail_14__')||!/^[a-f0-9]{64}$/.test(r.sourceRowSHA256)||!Number.isFinite(r.halfWidth)||r.halfWidth<=0||r.halfWidth>3||!Array.isArray(r.points)||r.points.length<2||r.points.length>80)throw Error('Invalid finite former rail civil source');
      ids.add(r.id);const civil=r.civilEarthworkTransition;
      if(!civil||civil.schema!=='roa.finiteRailCivilEarthworkTransition.v2'||civil.fromWeight!==0||civil.toWeight!==1||!Number.isFinite(civil.startMetres)||!Number.isFinite(civil.endMetres)||civil.endMetres<=civil.startMetres)throw Error('Invalid former rail soil transition');
      for(let i=0;i<r.points.length;i++){const q=r.points[i];if(!q||!['viaduct','fill'].includes(q.kind)||!['x','z','h','surfaceH','alongMetres','earthworkHalfWidth','earthworkBlend'].every(k=>Number.isFinite(q[k]))||q.earthworkHalfWidth<=0||q.earthworkHalfWidth>12||q.earthworkBlend<=0||q.earthworkBlend>24||q.alongMetres<6412||q.alongMetres>6551||(i&&q.alongMetres<=r.points[i-1].alongMetres))throw Error('Former rail civil soil leaves its finite original approach');}
    }
    cached={source:rows,profile:{railInfrastructure:rows}};formerCivilProfiles.set(profile,cached);
  }
  return railAt(cached.profile,x,z);
}
// Explicit underground support. Outdoor/walking defaults still describe the
// mountain above it; callers select this floor rather than raising the actor.
function boreSample(item,x,z,radius,bodyHeight,referenceFeet=NaN){
  const {a,b,route}=item,dx=b.x-a.x,dz=b.z-a.z,den=dx*dx+dz*dz;
  if(den<1e-12)return null;
  const t=((x-a.x)*dx+(z-a.z)*dz)/den;if(t<0||t>1)return null;
  const distance=Math.hypot(x-a.x-dx*t,z-a.z-dz*t);
  if(distance+radius>route.halfWidth+1e-6)return null;
  const floor=a.h+(b.h-a.h)*t,hasBore=a.kind==='tunnel'||b.kind==='tunnel';
  let ceiling=Infinity;
  if(hasBore){
    const width=route.halfWidth+.85,edge=distance+radius,clearance=route.tunnelClearanceHeight;
    if(!(clearance>1.1)||edge>width)return null;
    // Match the sixteen planar faces of the actual native arch, rather than
    // treating its curved cross section as a rectangular 4.5-metre opening.
    for(let j=8;j<16;j++){
      const u=j*Math.PI/16,v=(j+1)*Math.PI/16,ux=-width*Math.cos(u),vx=-width*Math.cos(v);
      if(edge>vx+1e-9)continue;
      const uy=1.1+(clearance-1.1)*Math.sin(u),vy=1.1+(clearance-1.1)*Math.sin(v);
      ceiling=floor+uy+(vy-uy)*clamp((edge-ux)/(vx-ux),0,1);break;
    }
    if(ceiling-floor<bodyHeight+.05)return null;
    if(Number.isFinite(referenceFeet)&&(referenceFeet<floor-2||referenceFeet+bodyHeight>ceiling+.252))return null;
  }
  return{routeId:route.id,spanId:a.kind==='tunnel'?a.spanId:b.kind==='tunnel'?b.spanId:null,
    floor,ceiling,distance,t,segment:item.segment,kind:hasBore?'tunnel':t<.5?a.kind:b.kind};
}
function tunnelAt(profile,x,z,radius=.48,bodyHeight=1.8,referenceFeet=NaN){
  if(!profile?.railInfrastructure?.length||!Number.isFinite(x)||!Number.isFinite(z)||!(radius>=0)||!(bodyHeight>0))return null;
  const index=railIndex(profile),items=index.cells.get(Math.floor(x/index.size)+','+Math.floor(z/index.size))||[];
  let nearest=null;
  for(const item of items){
    if(item.a.kind!=='tunnel'&&item.b.kind!=='tunnel')continue;
    const hit=boreSample(item,x,z,radius,bodyHeight,referenceFeet);
    if(hit&&(!nearest||hit.distance<nearest.distance))nearest=hit;
  }return nearest;
}
// The native portal producer excavates only this authored twelve-metre apron.
// Select its walking support explicitly; the raw/outdoor mountain is unchanged.
function portalApproaches(profile){
  let cached=portalApproachIndexes.get(profile);if(cached?.source===profile.railInfrastructure)return cached.corridors;
  const corridors=[],seen=new Set();
  for(const route of profile.railInfrastructure||[])for(const span of route.spans||[]){
    if(span.kind!=='tunnel')continue;
    for(const [present,index,into]of [[span.portalStart,span.fromIndex,1],[span.portalEnd,span.toIndex,-1]]){
      if(!present)continue;const mouth=route.points[index],key=Math.round(mouth.x*1000)+'/'+Math.round(mouth.z*1000);if(seen.has(key))continue;seen.add(key);
      if(Math.abs(mouth.x)>profile.width/2+18||Math.abs(mouth.z)>profile.depth/2+18)continue;
      const at=station=>{
        const points=route.points;if(station<points[0].alongMetres-.001||station>points.at(-1).alongMetres+.001)throw Error('Portal apron leaves actual railway source');
        let a=0,b=points.length-1;while(b-a>1){const m=(a+b)>>1;if(station<=points[m].alongMetres)b=m;else a=m;}
        const t=clamp((station-points[a].alongMetres)/(points[b].alongMetres-points[a].alongMetres),0,1);return{x:points[a].x+(points[b].x-points[a].x)*t,z:points[a].z+(points[b].z-points[a].z)*t,h:points[a].h+(points[b].h-points[a].h)*t};
      },sections=[];
      for(let i=0;i<=12;i++){
        const outside=12-i,station=mouth.alongMetres-into*outside,centre=at(station),lo=at(Math.max(route.points[0].alongMetres,station-.25)),hi=at(Math.min(route.points.at(-1).alongMetres,station+.25));
        let a=i===12?route.points[Math.max(0,index-1)]:lo,b=i===12?route.points[Math.min(route.points.length-1,index+1)]:hi;
        // Golden's complementary terrain clip uses the one-sided portal
        // tangent. Its apron must reach that exact mouth plane as well.
        if(i===12&&profile.legacyDam){a=into===1?mouth:route.points[index-1];b=into===1?route.points[index+1]:mouth;}
        const run=Math.hypot(b.x-a.x,b.z-a.z),sx=-(b.z-a.z)/run,sz=(b.x-a.x)/run,half=route.halfWidth+.85+1.5*outside/12;
        sections.push({centre,station,left:{x:centre.x-sx*half,z:centre.z-sz*half},right:{x:centre.x+sx*half,z:centre.z+sz*half}});
      }
      corridors.push({route,spanId:span.globalId||mouth.spanId,sections,polygon:[...sections.map(s=>s.left),...sections.map(s=>s.right).reverse()],start:Math.min(sections[0].station,mouth.alongMetres),end:Math.max(sections[0].station,mouth.alongMetres)});
    }
  }
  portalApproachIndexes.set(profile,{source:profile.railInfrastructure,corridors});return corridors;
}
function portalApproachAt(profile,x,z,radius=.48){
  if(!profile?.railInfrastructure?.length||!Number.isFinite(x)||!Number.isFinite(z)||!(radius>=0))return null;
  let nearest=null;
  for(const corridor of portalApproaches(profile)){
    const {sections,polygon,route}=corridor;let inside=false;
    for(let i=0,j=polygon.length-1;i<polygon.length;j=i++){const a=polygon[j],b=polygon[i];if((a.z>z)!==(b.z>z)&&x<(b.x-a.x)*(z-a.z)/(b.z-a.z)+a.x)inside=!inside;}
    if(!inside)continue;
    let clearance=segmentDistance(x,z,sections[0].left,sections[0].right).distance;
    // Internal section joins are not walls. Only the two real sides and the
    // finite outer end constrain a capsule; the mouth joins the open bore.
    for(let i=1;i<sections.length;i++)for(const side of ['left','right'])clearance=Math.min(clearance,segmentDistance(x,z,sections[i-1][side],sections[i][side]).distance);
    if(clearance+1e-6<radius)continue;
    for(const item of railIndex(profile).cells.get(Math.floor(x/16)+','+Math.floor(z/16))||[]){
      if(item.route!==route||item.a.kind==='viaduct'||item.b.kind==='viaduct')continue;
      const dx=item.b.x-item.a.x,dz=item.b.z-item.a.z,den=dx*dx+dz*dz,t=((x-item.a.x)*dx+(z-item.a.z)*dz)/den;if(t<0||t>1)continue;
      const station=item.a.alongMetres+(item.b.alongMetres-item.a.alongMetres)*t;if(station<corridor.start-1e-6||station>corridor.end+1e-6)continue;
      const distance=Math.hypot(x-item.a.x-dx*t,z-item.a.z-dz*t);
      if(!nearest||distance<nearest.distance)nearest={routeId:route.id,spanId:corridor.spanId,floor:item.a.h+(item.b.h-item.a.h)*t,ceiling:Infinity,distance,t,segment:item.segment,kind:'portalApproach'};
    }
  }return nearest;
}
function tunnelPathSupport(profile,field,ax,az,bx,bz,radius=.48,bodyHeight=1.8){
  const distance=Math.hypot(bx-ax,bz-az);if(!(distance>0)||distance>8||!profile?.railInfrastructure?.length)return null;
  const count=Math.max(1,Math.ceil(distance/.2)),points=[];let bore=null;
  for(let i=0;i<=count;i++){
    const x=ax+(bx-ax)*i/count,z=az+(bz-az)*i/count,hit=tunnelAt(profile,x,z,radius,bodyHeight)||portalApproachAt(profile,x,z,radius);
    if(hit&&!bore)bore=hit;points.push({x,z});
  }
  if(!bore)return null;
  const route=profile.railInfrastructure.find(r=>r.id===bore.routeId),index=railIndex(profile),samples=[];
  for(const point of points){
    const items=index.cells.get(Math.floor(point.x/index.size)+','+Math.floor(point.z/index.size))||[];let selected=portalApproachAt(profile,point.x,point.z,radius);
    if(selected&&(selected.routeId!==bore.routeId||selected.spanId!==bore.spanId))selected=null;
    for(const item of selected?[]:items){
      if(item.route!==route||item.a.kind==='viaduct'||item.b.kind==='viaduct')continue;
      const hit=boreSample(item,point.x,point.z,radius,bodyHeight);
      if(hit&&(!selected||hit.distance<selected.distance))selected=hit;
    }
    if(!selected||['tunnel','portalApproach'].includes(selected.kind)&&selected.spanId!==bore.spanId)return null;
    // The short open approach must have a real matching walking support.
    // This prevents selecting an arbitrary rail height through nearby soil.
    if(!['tunnel','portalApproach'].includes(selected.kind)&&Math.abs(groundHeight(profile,field,point.x,point.z,true)-selected.floor)>.3)return null;
    if(samples.length){const previous=samples.at(-1),run=Math.hypot(point.x-previous.x,point.z-previous.z);if(Math.abs(selected.floor-previous.height)>run*.25+.252)return null;}
    samples.push({...point,height:selected.floor});
  }
  return{routeId:bore.routeId,spanId:bore.spanId,samples};
}
function waterIndex(profile) {
  let index=waterIndexes.get(profile);
  if(index && index.vertices===profile.waterVertices && index.edgesSource===profile.waterEdges)return index;
  const edges=new Map(),triangles=new Map(),wetCells=new Map(),boundaryEdges=new Map(),size=16;
  const add=(table,row,minX,maxX,minZ,maxZ)=>{
    for(let x=Math.floor(minX/size);x<=Math.floor(maxX/size);x++)for(let z=Math.floor(minZ/size);z<=Math.floor(maxZ/size);z++) {
      const key=x+','+z;if(!table.has(key))table.set(key,[]);table.get(key).push(row);
    }
  };
  const wide=(profile.hydroCuts||[]).some(c=>c.maxX+c.blend>=profile.mapMinX && c.minX-c.blend<=profile.mapMinX+profile.mapSpan && c.maxY+c.blend>=profile.mapMinY && c.minY-c.blend<=profile.mapMinY+profile.mapSpan);
  const margin=Math.max((wide?128:32)*profile.gain/160+1,...(profile.waterEdges||[]).map(e=>Math.max(e.bankProfile?.blendReach||0,e.bankProfile?.runA||0,e.bankProfile?.runB||0)));
  for(const e of profile.waterEdges||[]) {
    const reach=Math.max(margin,e.bankProfile?.runA||0,e.bankProfile?.runB||0);
    add(edges,e,Math.min(e.a.x,e.b.x)-reach,Math.max(e.a.x,e.b.x)+reach,Math.min(e.a.z,e.b.z)-reach,Math.max(e.a.z,e.b.z)+reach);
    const pad=1e-5+64*Number.EPSILON*(1+Math.abs(e.a.x)+Math.abs(e.a.z)+Math.abs(e.b.x)+Math.abs(e.b.z));
    add(wetCells,true,Math.min(e.a.x,e.b.x)-pad,Math.max(e.a.x,e.b.x)+pad,Math.min(e.a.z,e.b.z)-pad,Math.max(e.a.z,e.b.z)+pad);
    add(boundaryEdges,e,Math.min(e.a.x,e.b.x)-pad,Math.max(e.a.x,e.b.x)+pad,Math.min(e.a.z,e.b.z)-pad,Math.max(e.a.z,e.b.z)+pad);
  }
  const v=profile.waterVertices||[],ids=profile.waterIndices||[];
  for(let i=0;i<ids.length;i+=3){const row=[v[ids[i]],v[ids[i+1]],v[ids[i+2]]];add(triangles,row,Math.min(...row.map(p=>p.x))-1e-5,Math.max(...row.map(p=>p.x))+1e-5,Math.min(...row.map(p=>p.z))-1e-5,Math.max(...row.map(p=>p.z))+1e-5);}
  for(const key of triangles.keys())wetCells.set(key,true);
  index={edges,triangles,wetCells,boundaryEdges,size,vertices:profile.waterVertices,edgesSource:profile.waterEdges};waterIndexes.set(profile,index);return index;
}
// A rejection only: surviving distances and tie order use the original math.
// The guard is padded for every finite clamped projection's rounding; extreme
// or nonfinite bounds fall through to the unchanged calculation.
function outsideSegmentReach(x,z,a,b,reach,axis='z'){
 const az=a[axis],bz=b[axis],minX=Math.min(a.x,b.x),maxX=Math.max(a.x,b.x),minZ=Math.min(az,bz),maxZ=Math.max(az,bz);
 if(!(x<minX-reach||x>maxX+reach||z<minZ-reach||z>maxZ+reach))return false;
 const pad=64*Number.EPSILON*(1+Math.abs(x)+Math.abs(z)+Math.abs(a.x)+Math.abs(b.x)+Math.abs(az)+Math.abs(bz)+Math.abs(reach));
 if(!Number.isFinite(pad))return false;
 return x<minX-reach-pad||x>maxX+reach+pad||z<minZ-reach-pad||z>maxZ+reach+pad;
}
function waterAt(profile, x, z) {
  const index=waterIndex(profile),key=Math.floor(x/index.size)+','+Math.floor(z/index.size);
  let nearest = Infinity, height = 0, inside = false, bankX=x,bankZ=z,bankHeight=0,bankProfile=null,bankT=0;
  for (const edge of index.edges.get(key) || []) {
    if(nearest<Infinity&&outsideSegmentReach(x,z,edge.a,edge.b,nearest))continue;
    const d = segmentDistance(x,z,edge.a,edge.b);
    if (d.distance < nearest) { nearest=d.distance; height=edge.a.h+(edge.b.h-edge.a.h)*d.t;bankHeight=height;bankX=edge.a.x+(edge.b.x-edge.a.x)*d.t;bankZ=edge.a.z+(edge.b.z-edge.a.z)*d.t;bankProfile=edge.bankProfile||null;bankT=d.t; }
  }
  for(const [a,b,c] of index.triangles.get(key) || []) {
    const den=(b.z-c.z)*(a.x-c.x)+(c.x-b.x)*(a.z-c.z);
    if(Math.abs(den)<1e-9) continue;
    const u=((b.z-c.z)*(x-c.x)+(c.x-b.x)*(z-c.z))/den;
    const w=((c.z-a.z)*(x-c.x)+(a.x-c.x)*(z-c.z))/den;
    if(u>=-1e-7 && w>=-1e-7 && u+w<=1.0000001) { inside=true; height=u*a.h+w*b.h+(1-u-w)*c.h; break; }
  }
  return {inside,distance:nearest,height,bankX,bankZ,bankHeight,bankProfile,bankT};
}
// A dry-point rejection only. Nearest-bank blending can inspect many distant
// edges, but a wet point must be in a triangle or touch an actual water edge.
// Surviving points still use the complete original water/ground computation.
function possibleWaterPoint(index,x,z) {
  const key=Math.floor(x/index.size)+','+Math.floor(z/index.size);
  for(const [a,b,c] of index.triangles.get(key)||[]) {
    const den=(b.z-c.z)*(a.x-c.x)+(c.x-b.x)*(a.z-c.z);
    if(Math.abs(den)<1e-9)continue;
    const u=((b.z-c.z)*(x-c.x)+(c.x-b.x)*(z-c.z))/den;
    const w=((c.z-a.z)*(x-c.x)+(a.x-c.x)*(z-c.z))/den;
    if(u>=-1e-7&&w>=-1e-7&&u+w<=1.0000001)return true;
  }
  for(const edge of index.boundaryEdges.get(key)||[]) {
    if(outsideSegmentReach(x,z,edge.a,edge.b,0.00001))continue;
    if(segmentDistance(x,z,edge.a,edge.b).distance<=0.00001)return true;
  }
  return false;
}
function bridgeAt(profile, x, z, radius = 0) {
  return (profile.bridges || []).find(b => {
    if(b.style!=='legacyDam'&&b.points?.length>=2)return sampleBridgeRibbon(b,x,z,radius)!==null;
    const points=b.points?.length?b.points:[b.a,b.b];
    return points.some((point,i)=>{
      if(!i)return false;
      const a=points[i-1],dx=point.x-a.x,dz=point.z-a.z;
      const t=((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz||1);
    return t>=-1e-6&&t<=1+1e-6&&segmentDistance(x,z,a,point).distance+radius<=b.halfWidth+1e-6;
    });
  }) || null;
}
function bridgeHeight(bridge,x,z) {
  if(bridge.style==='legacyDam')return -.05+(.0734173+.05)*clamp((18-Math.abs(x+104.755))/3,0,1)+.06*(1-clamp((Math.abs(z+106)-1.5)/.6,0,1));
  if(!bridge.points?.length)return bridge.height;
  const ribbon=sampleBridgeRibbon(bridge,x,z);
  if(ribbon)return ribbon.height;
  const indexed=orderedPolylineNearest(bridge.points,x,z);
  if(indexed){const a=bridge.points[indexed.index-1],b=bridge.points[indexed.index];return a.h+(b.h-a.h)*indexed.t;}
  let nearest=Infinity,height=bridge.height;
  for(let i=1;i<bridge.points.length;i++) {
    const a=bridge.points[i-1],b=bridge.points[i],p=segmentDistance(x,z,a,b);
    if(p.distance<nearest){nearest=p.distance;height=a.h+(b.h-a.h)*p.t;}
  }
  return height;
}
function isWaterAt(profile, x, z, radius = 0, field = null) {
  if(!profile.waterIndices?.length && !profile.waterEdges?.length)return false;
  const index=waterIndex(profile);
  // Reject only wholly dry grid buckets. Bank influence extends far inland
  // for height blending, but that influence cannot make dry ground wet.
  // Every surviving query retains the original bridge and nine-point test.
  if(Number.isFinite(x)&&Number.isFinite(z)&&Number.isFinite(radius)&&radius<=32) {
    const r=Math.max(0,radius),s=index.size;
    let possible=false;
    for(let ix=Math.floor((x-r)/s);ix<=Math.floor((x+r)/s)&&!possible;ix++)
      for(let iz=Math.floor((z-r)/s);iz<=Math.floor((z+r)/s);iz++)
        if(index.wetCells.has(ix+','+iz)){possible=true;break;}
    if(!possible)return false;
  }
  if(bridgeAt(profile,x,z,radius))return false;
  field ||= require('../../data/kromka/sector-surfaces.json').relief;
  const wet=(px,pz)=>{
    if(!possibleWaterPoint(index,px,pz))return false;
    const water=waterAt(profile,px,pz);
    return (water.inside || water.distance<=0.00001) && groundHeight(profile,field,px,pz,false,water)<water.height+0.02*profile.gain/160;
  };
  if(wet(x,z))return true;
  for(let i=0;i<8 && radius>0;i++)if(wet(x+radius*Math.cos(i*Math.PI/4),z+radius*Math.sin(i*Math.PI/4)))return true;
  return false;
}
// Earthworks fade continuously into an open channel. Testing only whether a
// point is inside the native polygon creates a vertical wall at its boundary;
// testing only a bed-height threshold creates another wall inside the river.
function engineeringDryWeight(profile,water,height) {
  const scale=profile.gain/160;
  const above=smooth(.02*scale,.5*scale,height-water.height);
  // An interior index bucket can have no nearby shore edges. That sentinel
  // describes distance availability, not whether an open water bed is dry.
  if(!Number.isFinite(water.distance))return water.inside?above:1;
  return water.inside?above:Math.max(above,smooth(0,3*scale,water.distance));
}
function bridgeFootingWeight(profile,x,z) {
  const scale=profile.gain/160;let weight=0;
  for(const actualBridge of profile.bridges||[]) {
    const bridge=retainedSoilBridge(actualBridge,profile);
    if(['legacyDam','railViaduct','metalService'].includes(bridge.style))continue;
    const points=bridge.points?.length?bridge.points:[bridge.a,bridge.b];
    for(const [a,b] of [[points[0],points[1]],[points.at(-1),points.at(-2)]]) {
      const dx=b.x-a.x,dz=b.z-a.z,length=Math.hypot(dx,dz);if(length<.001)continue;
      const along=Math.abs(((x-a.x)*dx+(z-a.z)*dz)/length);
      const across=Math.abs(((z-a.z)*dx-(x-a.x)*dz)/length);
      const distance=Math.hypot(Math.max(0,along-.75*scale),Math.max(0,across-bridge.halfWidth*.75));
      weight=Math.max(weight,1-smooth(0,2*scale,distance));
    }
  }
  return weight;
}
function bridgeOpenSpanWeight(profile,x,z,water,naturalBank,edgeWet,cut) {
  const scale=profile.gain/160;
  const wet=Math.max(edgeWet,cut,water.inside?smooth(0,3*scale,water.distance):0);
  const low=1-smooth(.5*scale,2*scale,naturalBank-water.height);
  if(wet===0||low===0)return 0;
  let closest=null;
  for(const actualBridge of profile.bridges||[]) {
    const bridge=retainedSoilBridge(actualBridge,profile);
    if(['legacyDam','railViaduct','metalService'].includes(bridge.style))continue;
    const points=bridge.points?.length?bridge.points:[bridge.a,bridge.b];
    const lengths=points.slice(1).map((b,i)=>Math.hypot(b.x-points[i].x,b.z-points[i].z));
    const total=lengths.reduce((sum,length)=>sum+length,0);if(total<.001)continue;
    let along=0;
    for(let i=1;i<points.length;i++) {
      const sample=segmentDistance(x,z,points[i-1],points[i]);
      if(!closest||sample.distance-bridge.halfWidth<closest.distance-closest.bridge.halfWidth)
        closest={bridge,distance:sample.distance,along:along+sample.t*lengths[i-1],total};
      along+=lengths[i-1];
    }
  }
  if(!closest)return 0;
  const ends=smooth(0,3*scale,Math.min(closest.along,closest.total-closest.along));
  const radial=1-smooth(closest.bridge.halfWidth+2.5*scale,closest.bridge.halfWidth+8*scale,closest.distance);
  if(ends===0||radial===0)return 0;
  const footing=1-bridgeFootingWeight(profile,x,z);
  if(footing===0)return 0;
  if(closest.bridge.dryRoadProtectionEnvelopes?.length) {
    let protection=0;
    for(const road of closest.bridge.dryRoadProtectionEnvelopes) {
      let distance=Infinity;
      for(let i=1;i<road.points.length;i++)distance=Math.min(distance,segmentDistance(x,z,road.points[i-1],road.points[i]).distance);
      const core=1-smooth(road.halfWidth,road.halfWidth+road.blend,distance);
      protection=Math.max(protection,core*smooth(closest.bridge.halfWidth-road.margin,closest.bridge.halfWidth,closest.distance));
    }
    return ends*footing*radial*wet*low*(1-protection);
  }
  // A dry road can enter from the side of a raised deck. Preserve its full
  // capsule footprint outside the deck, fading continuously on either side
  // of the junction; the channel beneath the deck stays open.
  const margin=.705; // radius .48 + skin .075 + outside clearance .15 metres
  let roadCore=0;
  // Visual rerouting must not move the already accepted retaining earthwork.
  for(const road of (profile.physicalEarthworkRoads===undefined?profile.roads:profile.physicalEarthworkRoads)||[]) {
    if(road.blocked||!['track','road'].includes(road.type))continue;
    const points=road.points?.length?road.points:[road.a,road.b];
    let distance=Infinity;
    for(let i=1;i<points.length;i++)distance=Math.min(distance,segmentDistance(x,z,points[i-1],points[i]).distance);
    roadCore=Math.max(roadCore,1-smooth(road.halfWidth+margin,road.halfWidth+margin+2*scale,distance));
  }
  const roadProtection=roadCore*smooth(closest.bridge.halfWidth-margin,closest.bridge.halfWidth,closest.distance);
  return ends*footing*radial*wet*low*(1-roadProtection);
}
function roadBankWeight(profile,x,z) {
  let weight=0;
  for(const treatment of profile.roadBankTreatments||[]) {
    const distance=Math.max(treatment.minX-x,0,x-treatment.maxX,treatment.minZ-z,z-treatment.maxZ);
    weight=Math.max(weight,1-smooth(0,treatment.blend,distance));
  }
  if(weight===0)return 0;
  const scale=profile.gain/160;let core=0;
  for(const road of (profile.physicalEarthworkRoads===undefined?profile.roads:profile.physicalEarthworkRoads)||[]) {
    if(road.blocked||!['track','road'].includes(road.type))continue;
    const points=road.points?.length?road.points:[road.a,road.b];let distance=Infinity;
    for(let i=1;i<points.length;i++)distance=Math.min(distance,segmentDistance(x,z,points[i-1],points[i]).distance);
    core=Math.max(core,1-smooth(road.halfWidth+.705,road.halfWidth+.705+.25*scale,distance));
  }
  if(core===1)return 0;
  let footing=bridgeFootingWeight(profile,x,z);
  for(const f of profile.foundations||[])footing=Math.max(footing,1-smooth(0,2*scale,foundationDistance(f,x,z)));
  return weight*(1-core)*(1-footing);
}
function legacyDamBedPolicy(profile) {
  if(profile.legacyDamRegionalApronBlend!==undefined&&(profile.legacyDamRegionalApronBlend!==32||!['z_09_10','z_09_11','z_10_11'].includes(profile.zoneId)))throw Error('Invalid explicit Golden regional apron');
  const policy=profile.legacyDamGroundPolicy;
  if(policy===undefined&&profile.legacyDamApronBlend===undefined)return false;
  if(policy!=='roa.legacyDamBedPlusLocalRail.v1'||profile.zoneId!=='z_10_10'||profile.legacyDam!==true||profile.width!==320||profile.depth!==320||profile.gain!==160||profile.legacyDamApronBlend!==32)throw Error('Invalid explicit Golden legacy bed policy');
  const pads=(profile.foundations||[]).filter(p=>!p.foreign&&p.x===-82&&p.z===-106&&p.halfX===70&&p.halfZ===30&&p.height===0&&!p.afterHydro&&!p.afterRoads);
  if(pads.length!==1||pads[0].blend!==profile.legacyDamApronBlend)throw Error('Golden bed policy requires its exact canonical apron');
  return true;
}
function groundHeight(profile, field, x, z, walking = false, waterSample = null, applyRail = true, railWalking = false, naturalSubstrate = false, outdoorTerrain = false) {
  let height = ungradedGroundHeight(profile, field, x, z, walking, waterSample, applyRail, railWalking, naturalSubstrate, outdoorTerrain);
  const excavation = require('./stvor-dam-excavation');
  if (!naturalSubstrate && excavation.active(profile)) height = excavation.apply(profile,x,z,height,waterSample || waterAt(profile,x,z));
  return naturalSubstrate || !walking ? height : require('./stvor-warehouse-parking').apply(profile.locationId, x, z, height);
}
function ungradedGroundHeight(profile, field, x, z, walking = false, waterSample = null, applyRail = true, railWalking = false, naturalSubstrate = false, outdoorTerrain = false) {
  if(typeof outdoorTerrain!=='boolean'||outdoorTerrain&&walking)throw Error('Outdoor terrain is an explicit nonwalking layer');
  const legacyBed=legacyDamBedPolicy(profile);
  let h = rawHeight(profile, field, x, z);
  const water = waterSample || waterAt(profile,x,z);
  const bankIndex=waterIndex(profile),bankKey=Math.floor(x/bankIndex.size)+','+Math.floor(z/bankIndex.size);
  const fineBank=water.inside?null:blendNaturalBanks(bankIndex.edges.get(bankKey)||[],x,z,h);
  const mapped=mapPoint(profile,x,z);
  // The original river domain also covers high, dry ground. Only a genuinely
  // wet source edge creates a natural bank outside that domain. Both sides
  // converge to the same lip; dry edges retain the original relief.
  const edgeWet=Number.isFinite(water.distance)?smooth(.005*profile.gain/160,.5*profile.gain/160,water.bankHeight-rawHeight(profile,field,water.bankX,water.bankZ)):0;
  let cut=0;
  for(const c of profile.hydroCuts || []) {
    const d=Math.hypot(Math.max(c.minX-mapped.x,0,mapped.x-c.maxX),Math.max(c.minY-mapped.y,0,mapped.y-c.maxY));
    cut=Math.max(cut,1-smooth(0,c.blend,d));
  }
  if (water.inside) {
    const bed=water.height+0.04*profile.gain/160-1.84*profile.gain/160*smooth(0,3*profile.gain/160,water.distance);
    const blend=smooth(0.005*profile.gain/160,0.5*profile.gain/160,water.height-h);
    h=h*(1-blend)+Math.min(h,bed)*blend;
    const shore=edgeWet*(1-smooth(0,3*profile.gain/160,water.distance));
    h=h*(1-shore)+bed*shore;
    h=h*(1-cut)+bed*cut;
    const point=mapPoint(profile,x,z),distance=Math.hypot(Math.max(200-point.x,0,point.x-220),Math.max(200-point.y,0,point.y-220));
    const canal=1-smooth(0,5,distance);
    h=h*(1-canal)+bed*canal;
  }
  else if(fineBank!==null) {
    h=fineBank;
  }
  else if(Number.isFinite(water.distance) && edgeWet>0) {
    const slope=Math.min((32+96*cut)*profile.gain/160,Math.max(12*profile.gain/160,(h-water.height)*3.2+6*profile.gain/160));
    if(water.distance<slope) {
      const crest=Math.max(h,water.height+0.23*profile.gain/160),crestAt=slope*.62;
      const bank=water.distance<crestAt ? water.height+0.04*profile.gain/160+(crest-water.height-0.04*profile.gain/160)*smooth(0,crestAt,water.distance) : crest+(h-crest)*smooth(crestAt,slope,water.distance);
      h=h*(1-edgeWet)+bank*edgeWet;
    }
  }
  if(legacyBed)h=legacyNativeHeight(field,x,z,undefined,profile.legacyDamApronBlend);
  for (const p of profile.foundations || []) {
    if(legacyBed&&!p.foreign&&p.x===-82&&p.z===-106&&p.halfX===70&&p.halfZ===30&&p.height===0&&!p.afterHydro&&!p.afterRoads)continue;
    if(p.afterHydro || p.afterRoads)continue;
    const d = foundationDistance(p,x,z);
    const weight=(1-smooth(0,p.blend,d))*(p.waterBlend?(water.inside?0:smooth(0,p.waterBlend,water.distance)):1);
    h += (p.height-h)*weight;
  }
  // A neighbouring city's approach fill cannot dam a continuous river. The
  // authored hydraulic cut takes priority over that fill, including its banks.
  if(cut>0&&!legacyBed) {
    if(water.inside) {
      const bed=water.height+.04*profile.gain/160-1.84*profile.gain/160*smooth(0,3*profile.gain/160,water.distance);
      h=h*(1-cut)+bed*cut;
    } else if(fineBank!==null) {
      // Reapply the same natural surface after early fills. A hydraulic cut
      // must not restore the former short bank and its dry-side depression.
      h=h*(1-cut)+fineBank*cut;
    } else if(Number.isFinite(water.distance)) {
      const run=Math.min(128*profile.gain/160,Math.max(12*profile.gain/160,(h-water.height)*3.2+6*profile.gain/160));
      const bank=water.height+.04*profile.gain/160+(h-water.height-.04*profile.gain/160)*smooth(0,run,water.distance);
      h=h*(1-cut)+bank*cut;
    }
  }
  // A hydraulic bank treatment must not erode the already engineered dry
  // bridge footing. Its fill stays outside the source channel.
  // Every earthwork uses the same natural bank. Earlier fill must not make a
  // neighbouring fill eligible to raise the channel a second time.
  if(naturalSubstrate)return h;
  const naturalBank=h,roadDryWeight=engineeringDryWeight(profile,water,h);
  let protectedFillWater=false;
  for(const p of profile.foundations || [])if(p.afterHydro && !p.afterRoads) {
    if(p.urbanSupport)continue;
    const level=p.levelPoints?.length?bridgeHeight({points:p.levelPoints,height:p.height},x,z):p.height;
    // Cut a dry hillside as a broad soil slope. Retaining fill at the river
    // keeps its narrow contact with the native concrete quay.
    const transition=p.dryCutBlend>0&&h>level&&!water.inside?p.dryCutBlend:p.blend;
    const blend=smooth(0,transition,foundationDistance(p,x,z));
    const dry=p.fillWater?1:roadDryWeight;
    if(p.fillWater&&blend<1)protectedFillWater=true;
    h=dry===1?level+(h-level)*blend:h+(level-h)*(1-blend)*dry;
  }
  const urban=urbanFoundationLevel(profile,x,z);
  if(urban)h+=(urban.height-h)*urban.influence*roadDryWeight;
  // Broad abutment halos are soil slopes. Keep the actual concrete contact,
  // explicit causeway fill and natural relief; limit only extra side fill.
  if(!protectedFillWater&&h>naturalBank&&Number.isFinite(water.distance)) {
    const cap=Math.max(naturalBank,water.height+.04*profile.gain/160+.65*water.distance);
    if(h>cap)h+=(cap-h)*Math.max(edgeWet,cut)*(1-bridgeFootingWeight(profile,x,z));
  }
  // The bridge deck carries traffic over the natural low bank and bed. Its
  // approach fill ends continuously at the actual endpoint footing; do not
  // extend road earthworks beneath the entire elevated span.
  const openSpan=protectedFillWater?0:bridgeOpenSpanWeight(profile,x,z,water,naturalBank,edgeWet,cut);
  if(openSpan>0&&h>naturalBank)h=openSpan===1?naturalBank:h+(naturalBank-h)*openSpan;
  let roadLevel=0,roadWeight=0,roadInfluence=0;
  const channelBed=water.inside && h<water.height+.02*profile.gain/160;
  if(roadDryWeight>0) {
    let closest=null;
    for(const actualBridge of profile.bridges||[]) {
    const bridge=retainedSoilBridge(actualBridge,profile);
    if(bridge.style==='legacyDam'||bridge.style==='railViaduct'||bridge.style==='metalService')continue;
      const points=bridge.points?.length?bridge.points:[bridge.a,bridge.b];
      const distance=Math.min(...points.slice(1).map((v,i)=>segmentDistance(x,z,points[i],v).distance));
      if(!closest||distance-bridge.halfWidth<closest.distance-closest.bridge.halfWidth)closest={bridge,distance};
    }
    if(closest) {
      const {bridge,distance}=closest,scale=profile.gain/160;
      const weight=(1-smooth(bridge.halfWidth+2.5*scale,bridge.halfWidth+8*scale,distance))*roadDryWeight*(1-openSpan);
      h=h*(1-weight)+bridgeHeight(bridge,x,z)*weight;
    }
  }
  const beforeRoadSoil=h;
  for(const corridor of roadDryWeight>0?profile.corridors || []:[]) {
    let nearest=Infinity,level=h,formationIndex=1,formationParameter=0;
    const earthworkPoints=corridor.earthworkPoints||corridor.points;
    for(let i=1;i<earthworkPoints.length;i++) {
      const a=earthworkPoints[i-1],b=earthworkPoints[i],sample=segmentDistance(x,z,a,b);
      if(sample.distance<nearest){nearest=sample.distance;level=a.h+(b.h-a.h)*sample.t;if(corridor.formationEndBlend!=null){formationIndex=i;formationParameter=sample.t;}}
    }
    let influence=1-smooth(corridor.halfWidth,corridor.halfWidth+corridor.blend,nearest);
    const kernel=1-smooth(0,corridor.halfWidth+corridor.blend,nearest);let weight=kernel*kernel;
    if(corridor.formationEndBlend!=null){const descriptor=corridor.formationEndBlend,keys=Object.keys(descriptor).sort(),stations=finiteFormationStations(earthworkPoints),total=stations.at(-1),blend=descriptor.run;if(keys.length!==2||keys[0]!=='run'||keys[1]!=='schema'||descriptor.schema!=='roa.finiteRoadFormationEndBlend.v1'||!Number.isFinite(blend)||blend<=0||blend>total)throw new Error('Invalid finite road formationEndBlend');const nearestStation=stations[formationIndex-1]+(stations[formationIndex]-stations[formationIndex-1])*formationParameter,fade=1-smooth(total-blend,total,nearestStation);influence*=fade;weight*=fade;}
    roadLevel+=level*weight;roadWeight+=weight;roadInfluence=Math.max(roadInfluence,influence);
  }
  if(roadWeight>1e-12){roadInfluence*=roadDryWeight*(1-openSpan);h=h*(1-roadInfluence)+roadLevel/roadWeight*roadInfluence;}
  let roadCutSoilInfluence=roadWeight>1e-12?roadInfluence:0;
  // A raised service road is retained by concrete at its protected shoulder.
  // Beyond it, remove only additional corridor fill, keeping the natural bank,
  // previous foundations, actual road footprint and all open water beds.
  if(!protectedFillWater&&h>beforeRoadSoil&&h>naturalBank) {
    const cap=Math.max(beforeRoadSoil,naturalBank);
    const weight=Math.max(water.inside?1:0,edgeWet,cut)*roadBankWeight(profile,x,z);
    if(weight>0)h+=(cap-h)*weight;
  }
  // Continuous authored floors and rail aprons keep one supporting plane
  // after road grading. The dry-only default preserves the open water bed.
  let hasLatePavement=false;
  for(const p of profile.foundations || [])if(p.afterRoads && !p.nativePadSupport && (!water.inside || p.fillWater || p.cutOnly)) {
    if(p.dryApproachPavementSubbase){hasLatePavement=true;continue;}
    const level=p.levelPoints?.length?bridgeHeight({points:p.levelPoints,height:p.height},x,z):p.height;
    const weight=resourceFootingWeight(p,foundationDistance(p,x,z))*(p.waterBlend?smooth(0,p.waterBlend,water.distance):1);
    if(p.solvedCrossingDryFormation||p.dryApproachPavementSubbase&&!water.inside&&!p.fillWater&&!p.cutOnly)roadCutSoilInfluence=Math.max(roadCutSoilInfluence,weight);
    const treated=h*(1-weight)+level*weight;
    h=p.cutOnly?Math.min(h,treated):treated;
  }
  const canonical=mapPoint(profile,x,z),distance=Math.hypot(Math.max(202.5-canonical.x,0,canonical.x-207.25),Math.max(215.625-canonical.y,0,canonical.y-217.625));
  if(distance<12&&!legacyBed) {
    const datum=sampleField(field,200.675,216.625);
    const old=legacyNativeHeight(field,(canonical.x-210)*16,(210-canonical.y)*16,datum,profile.legacyDamRegionalApronBlend??24)/160+datum;
    const blend=1-smooth(0,12,distance);
    h=h*(1-blend)+(old-profile.datum)*profile.gain*blend;
  }
  // Typed pavement subgrade is constructed after ordinary excavation and the
  // regional soil blend. Actual native cores keep their later priority.
  if(hasLatePavement)for(const p of profile.foundations||[])if(p.afterRoads&&p.dryApproachPavementSubbase&&!p.nativePadSupport&&!water.inside){
    if(p.fillWater||p.cutOnly)throw new Error('Pavement subbase cannot be a water fill or excavation mask');
    const level=p.levelPoints?.length?bridgeHeight({points:p.levelPoints,height:p.height},x,z):p.height;
    const weight=(1-smooth(0,p.blend,foundationDistance(p,x,z)))*(p.waterBlend?smooth(0,p.waterBlend,water.distance):1);
    roadCutSoilInfluence=Math.max(roadCutSoilInfluence,weight);h=h*(1-weight)+level*weight;
  }
  // A current measured native footing seats on the finished legacy transition.
  // Apply its complete smooth earthwork here, so neither its core nor its edge
  // gets distorted by that regional blend. The producer protects the outpost.
  let hasTypedNativeSoil=false;
  for(const p of profile.foundations||[])if(p.nativePadSupport&&p.afterRoads&&!water.inside){
    if(p.roadCutCompatibleSoil){hasTypedNativeSoil=true;continue;}
    const weight=1-smooth(0,p.blend,foundationDistance(p,x,z));h+=(p.height-h)*weight;
  }
  if(hasTypedNativeSoil){const soil=typedNativeSoilLevel(profile,x,z,roadCutSoilInfluence);if(soil)h+=(soil.height-h)*soil.influence;}
  // A dry road that joins a sloped bridge from the side needs the bank soil
  // to meet the actual deck plane across the whole wheel track. This narrow
  // authored landing never fills a water triangle beneath the bridge.
  if(!water.inside)for(const actualBridge of profile.bridges||[]) {
    const bridge=retainedSoilBridge(actualBridge,profile);if(!(bridge.dryLandingBlend>0))continue;
    const points=bridge.points?.length?bridge.points:[bridge.a,bridge.b];
    let nearest=Infinity;
    for(let i=1;i<points.length;i++)nearest=Math.min(nearest,segmentDistance(x,z,points[i-1],points[i]).distance);
    let weight=1-smooth(bridge.halfWidth,bridge.halfWidth+bridge.dryLandingBlend,nearest);
    if(bridge.dryLandingCorridorIds!==undefined) {
      const ids=bridge.dryLandingCorridorIds;
      if(!Array.isArray(ids)||!ids.length||new Set(ids).size!==ids.length)throw new Error("Invalid finite bridge landing corridors");
      let entryWeight=0;
      for(const id of ids) {
        const matches=(profile.corridors||[]).filter(c=>c.id===id);
        if(typeof id!=="string"||matches.length!==1)throw new Error("Missing finite bridge landing corridor "+id);
        const c=matches[0],source=c.earthworkPoints||c.points;
        if(!(c.halfWidth>0&&c.blend>0)||!Array.isArray(source)||source.length<2)throw new Error("Invalid finite bridge landing corridor geometry "+id);
        let d=Infinity,fi=1,ft=0;for(let i=1;i<source.length;i++){const sample=segmentDistance(x,z,source[i-1],source[i]);if(sample.distance<d){d=sample.distance;fi=i;ft=sample.t;}}
        let influence=1-smooth(c.halfWidth,c.halfWidth+c.blend,d);
        if(c.formationEndBlend!=null){const descriptor=c.formationEndBlend,keys=Object.keys(descriptor).sort(),stations=finiteFormationStations(source),total=stations.at(-1),blend=descriptor.run;if(keys.length!==2||keys[0]!=='run'||keys[1]!=='schema'||descriptor.schema!=='roa.finiteRoadFormationEndBlend.v1'||!Number.isFinite(blend)||blend<=0||blend>total)throw new Error('Invalid finite road formationEndBlend');const station=stations[fi-1]+(stations[fi]-stations[fi-1])*ft;influence*=1-smooth(total-blend,total,station);}
        entryWeight=Math.max(entryWeight,influence);
      }
      weight*=entryWeight;
    }
    if(weight>0)h=h*(1-weight)+bridgeHeight(bridge,x,z)*weight;
  }
  // Authored finite cut/fill preserves the existing source when its depth is zero.
  h=surveyedSoilGrading.apply(profile,x,z,h);
  const former=formerRailCivilAt(profile,x,z);
  if(former&&!channelBed&&!(water.inside&&h<water.height+.02*profile.gain/160)){
    const viaduct=former.kind==='viaduct'||former.h-former.surfaceH>8;
    if(!viaduct||former.civilWeight!==null){let weight=1-smooth(former.earthworkHalfWidth,former.earthworkHalfWidth+former.earthworkBlend,former.distance);if(former.civilWeight!==null)weight*=former.civilWeight;h=h*(1-weight)+former.h*weight;}
  }
  const naturalBeforeRail=h;
  // The legacy dam bed is applied after the initial channelBed decision.
  // Recheck the finished natural surface so rail formation cannot fill the
  // open channel beneath the authored bridge.
  const openChannel=water.inside && naturalBeforeRail<water.height+.02*profile.gain/160;
  let railFloor=null,railRoof=null;
  if(applyRail) {
    const rail=railAt(profile,x,z);
    if(rail) {
      // A viaduct has its own deck and supports. Keep the riverbed or valley
      // visible under it. Cut/fill and tunnel bores change only the narrow
      // earthwork around the railway; the mountain cover is a separate shell.
      const viaduct=rail.kind==='viaduct'||rail.h-rail.surfaceH>8;
      if(walking && !railWalking && (rail.kind==='tunnel'||viaduct))railRoof=naturalBeforeRail;
      else if(walking && rail.distance<=rail.halfWidth)railFloor=rail.h;
      if((!viaduct || rail.civilWeight!==null) && !channelBed && !openChannel && !(outdoorTerrain&&rail.kind==='tunnel')) {
        let weight=1-smooth(rail.earthworkHalfWidth,rail.earthworkHalfWidth+rail.earthworkBlend,rail.distance);
        if(rail.civilWeight!==null)weight*=rail.civilWeight;
        h=h*(1-weight)+rail.h*weight;
        if(rail.civilWeight!==null&&viaduct&&walking&&!railWalking)railRoof=h;
      }
    }
  }
  // An explicitly measured native bearing finish is constructed after the rail
  // shoulder. Its complete finite influence is authored clear of track bodies.
  // Existing profiles without this dual native classification are unchanged.
  if(!water.inside)for(const footing of profile.foundations||[])if(footing.nativeRoot&&footing.nativePadSupport&&footing.afterRoads){
    const weight=1-smooth(0,footing.blend,foundationDistance(footing,x,z));
    if(weight>0){h+=(footing.height-h)*weight;if(railRoof!==null)railRoof=h;}
  }
  if (walking) {
    if(railFloor!==null)return railFloor;
    if(railRoof!==null)return railRoof;
    const b = bridgeAt(profile, x, z);
    const bridgeLevel=b&&(b.style!=='railViaduct'||railWalking)?bridgeHeight(b,x,z):null;
    const concreteLevel=profile.stvorConcreteTraffic===undefined?null:stvorConcreteTraffic.heightAt(profile,x,z);
    if(concreteLevel!==null)return Math.max(h,concreteLevel,bridgeLevel===null?-Infinity:bridgeLevel);
    if(bridgeLevel!==null)return bridgeLevel;
  }
  return h;
}
// Explicit exposed terrain retains the mountain over an internal tunnel bore.
// Ordinary cut/fill and all existing nonwalking/walking defaults stay distinct.
function outdoorGroundHeight(profile,field,x,z,waterSample=null) {
  return groundHeight(profile,field,x,z,false,waterSample,true,false,false,true);
}
function typedNativeSoilLevel(profile,x,z,roadInfluence){
  let count=0,sum=0,weight=0,minimum=Infinity,influence=0,onlyHeight=0,onlyInfluence=0,coreMin=Infinity,coreMax=-Infinity;const scale=profile.gain/160;
  for(const f of profile.foundations||[])if(f.nativePadSupport&&f.afterRoads&&f.roadCutCompatibleSoil){
    if(!(Number.isFinite(f.roadCutGuardBand)&&f.roadCutGuardBand>0))throw new Error('Typed native soil needs an actual positive road-cut guard band');
    const d=foundationDistance(f,x,z),a=(1-smooth(0,f.blend,d))*(1-clamp(roadInfluence,0,1)*smooth(0,f.roadCutGuardBand,d));if(a<=0)continue;
    count++;onlyHeight=f.height;onlyInfluence=a;influence=Math.max(influence,a);
    if(d<=1e-7*scale){coreMin=Math.min(coreMin,f.height);coreMax=Math.max(coreMax,f.height);continue;}
    if(d<minimum){const factor=Number.isFinite(minimum)?(d/minimum)**2:0;sum*=factor;weight*=factor;minimum=d;}
    const w=a*a*(minimum/d)**2;sum+=f.height*w;weight+=w;
  }
  if(!count)return null;
  for(const f of profile.foundations||[])if(f.nativeRoot||f.nativePadSupport&&f.afterRoads){
    const d=foundationDistance(f,x,z);if(d<=1e-7*scale){coreMin=Math.min(coreMin,f.height);coreMax=Math.max(coreMax,f.height);continue;}
    if(f.nativePadSupport&&f.afterRoads&&f.roadCutCompatibleSoil)continue;
    const collar=Math.max(f.blend||0,profile.width/(profile.terrainSegments===256?256:128)*.25),a=1-smooth(0,collar,d);if(a<=0)continue;
    count++;if(d<minimum){const factor=Number.isFinite(minimum)?(d/minimum)**2:0;sum*=factor;weight*=factor;minimum=d;}
    const w=a*a*(minimum/d)**2;sum+=f.height*w;weight+=w;
  }
  if(coreMin!==Infinity){if(!Number.isFinite(coreMin)||!Number.isFinite(coreMax)||coreMax-coreMin>.0001*scale)throw new Error('Incompatible typed native soil cores '+profile.zoneId);return{height:coreMin,influence:1};}
  if(count===1)return{height:onlyHeight,influence:onlyInfluence};
  return weight>0?{height:sum/weight,influence}:null;
}
function urbanFoundationLevel(profile,x,z){
  const scale=profile.gain/160;let core=null,sum=0,weight=0,remaining=1,minimum=Infinity;
  for(const f of profile.foundations||[])if(f.urbanSupport&&f.afterHydro&&!f.afterRoads){
    const d=foundationDistance(f,x,z);
    if(d<=1e-7*scale){if(core!==null&&Math.abs(core-f.height)>.0001*scale)throw new Error('Incompatible urban footing cores '+profile.zoneId);core=f.height;continue;}
    const a=1-smooth(0,f.blend,d);if(a<=0)continue;
    if(d<minimum){const factor=Number.isFinite(minimum)?(d/minimum)**2:0;sum*=factor;weight*=factor;minimum=d;}
    const w=a*a*(minimum/d)**2;sum+=f.height*w;weight+=w;remaining*=1-a;
  }
  if(core!==null)return{height:core,influence:1};
  return weight>0?{height:sum/weight,influence:1-remaining}:null;
}
function resourceFootingWeight(p,d) {
  if(p.featherMode===undefined&&p.featherK===undefined)return 1-smooth(0,p.blend,d);
  if(p.featherMode!=='graded-rational'||!p.resourceObjectId||!p.afterRoads||p.nativePadSupport||!Number.isFinite(p.blend)||p.blend<=0||!Number.isFinite(p.featherK)||p.featherK<=0||p.featherK>8)
    throw new Error('Invalid graded rigid resource footing');
  if(d<=0)return 1;if(d>=p.blend)return 0;
  const t=d/p.blend;return (1-t)/(1+p.featherK*t);
}
function foundationDistance(p,x,z) {
  if(p.shape==='polygon') {
    let inside=false,nearest=Infinity;
    for(let i=0,j=p.points.length-1;i<p.points.length;j=i++) {
      const a=p.points[j],b=p.points[i];nearest=Math.min(nearest,segmentDistance(x,z,a,b).distance);
      if((a.z>z)!==(b.z>z) && x<(b.x-a.x)*(z-a.z)/(b.z-a.z)+a.x)inside=!inside;
    }
    return inside?0:nearest;
  }
  return p.shape==='ellipse'?Math.max(0,(Math.hypot((x-p.x)/p.halfX,(z-p.z)/p.halfZ)-1)*Math.min(p.halfX,p.halfZ)):Math.hypot(Math.max(0,Math.abs(x-p.x)-p.halfX),Math.max(0,Math.abs(z-p.z)-p.halfZ));
}
function legacyNativeHeight(field,x,z,datum=sampleField(field,200.675,216.625),apronBlend=24) {
  const profile=require('../../data/kromka/dam-road-river-profile.json');
  const apron=Math.hypot(Math.max(0,Math.abs(x+82)-70),Math.max(0,Math.abs(z+106)-30));
  const land=(sampleField(field,205.8+x/16,210-z/16)-datum)*160*smooth(0,apronBlend,apron);
  const index=clamp((z/320+.5)*256,0,256),low=Math.min(255,Math.floor(index)),t=index-low;
  const center=profile.centers[low]*(1-t)+profile.centers[low+1]*t,half=profile.halfWidths[low]*(1-t)+profile.halfWidths[low+1]*t,d=Math.abs(x-center);
  const canal=smooth(-160,-140,z)*(1-smooth(-72,0,z));
  const water=z< -140?-.15+(-140-z)*.007:z<=-72?-.15-(z+140)*.0005:z+72<24?-.184-.0175*(z+72)*(z+72)/48:-.184-.0175*(z+60);
  const inner=3.2+(0.35-3.2)*canal,bank=Math.max(20,Math.max(0,land-water)*3.2+6)*(1-canal)+2.6*canal,lip=water+.015,bed=water-1.65;
  if(d<=half-inner)return bed;
  if(d<half)return bed+(lip-bed)*smooth(half-inner,half,d);
  if(d>=half+bank)return land;
  const crest=Math.max(land,water+.23),crestAt=half+bank*.62;
  return d<crestAt?lip+(crest-lip)*smooth(half,crestAt,d):crest+(land-crest)*smooth(crestAt,half+bank,d);
}
function crossesWater(profile, ax, az, bx, bz, radius = 0, field = null) {
  const steps = Math.max(1, Math.ceil(Math.hypot(bx - ax, bz - az) / 0.4));
  for (let i = 1; i <= steps; i++) {
    if (isWaterAt(profile, ax + (bx - ax) * i / steps, az + (bz - az) * i / steps, radius, field)) return true;
  }
  return false;
}
module.exports = { clamp, smooth, segmentDistance, sampleField, mapPoint, sourcePoint, rawHeight, waterAt,tunnelAt,portalApproachAt,tunnelPathSupport,
  bridgeAt, bridgeHeight, isWaterAt, groundHeight, outdoorGroundHeight, legacyNativeHeight, crossesWater, foundationDistance };

// An ordered nearest search. All actual distances and interpolation parameters
// still come from the original segmentDistance implementation.
const orderedPolylineIndexes=new WeakMap();
function orderedPolylineNearest(points,x,z){
  if(points.length<16||!Number.isFinite(x)||!Number.isFinite(z)||Math.abs(x)>1e150||Math.abs(z)>1e150)return null;
  let entry=orderedPolylineIndexes.get(points),changed=!entry||entry.xy.length!==points.length*2;
  for(let i=0;i<points.length;i++){
    const p=points[i];
    if(!p||!Number.isFinite(p.x)||!Number.isFinite(p.z)||Math.abs(p.x)>1e150||Math.abs(p.z)>1e150)return null;
    if(!changed&&(p.x!==entry.xy[i*2]||p.z!==entry.xy[i*2+1]))changed=true;
  }
  if(changed){
    const xy=new Float64Array(points.length*2),segments=[];
    for(let i=0;i<points.length;i++){xy[i*2]=points[i].x;xy[i*2+1]=points[i].z;if(!i)continue;const a=points[i-1],b=points[i];segments.push({i,minX:Math.min(a.x,b.x),maxX:Math.max(a.x,b.x),minZ:Math.min(a.z,b.z),maxZ:Math.max(a.z,b.z)});}
    function build(rows){
      const box={minX:Infinity,maxX:-Infinity,minZ:Infinity,maxZ:-Infinity};
      for(const r of rows){box.minX=Math.min(box.minX,r.minX);box.maxX=Math.max(box.maxX,r.maxX);box.minZ=Math.min(box.minZ,r.minZ);box.maxZ=Math.max(box.maxZ,r.maxZ);}
      if(rows.length<=8)return{...box,segments:rows.map(r=>r.i).sort((a,b)=>a-b)};
      const axis=box.maxX-box.minX>=box.maxZ-box.minZ?'X':'Z';rows.sort((a,b)=>(a['min'+axis]+a['max'+axis])-(b['min'+axis]+b['max'+axis])||a.i-b.i);
      const half=Math.floor(rows.length/2);return{...box,left:build(rows.slice(0,half)),right:build(rows.slice(half))};
    }
    entry={xy,tree:build(segments)};orderedPolylineIndexes.set(points,entry);
  }
  let distance=Infinity,index=Infinity,t=0;
  const lower=box=>Math.hypot(Math.max(box.minX-x,0,x-box.maxX),Math.max(box.minZ-z,0,z-box.maxZ));
  const stack=[{node:entry.tree,lower:lower(entry.tree)}];
  while(stack.length){
    const next=stack.pop(),node=next.node;
    const slack=128*Number.EPSILON*Math.max(1,Math.abs(x),Math.abs(z),Math.abs(node.minX),Math.abs(node.maxX),Math.abs(node.minZ),Math.abs(node.maxZ),Number.isFinite(distance)?distance:0);
    if(next.lower>distance+slack)continue;
    if(node.segments){for(const i of node.segments){const sample=segmentDistance(x,z,points[i-1],points[i]);if(sample.distance<distance||sample.distance===distance&&i<index){distance=sample.distance;index=i;t=sample.t;}}}
    else{const a={node:node.left,lower:lower(node.left)},b={node:node.right,lower:lower(node.right)};if(a.lower<=b.lower){stack.push(b,a);}else stack.push(a,b);}
  }
  return Number.isFinite(index)?{distance,index,t}:null;
}

const finiteFormationStationCache=new WeakMap();
function finiteFormationStations(points){let out=finiteFormationStationCache.get(points);if(!out||out.x.length!==points.length||points.some((p,i)=>p.x!==out.x[i]||p.z!==out.z[i])){const x=[],z=[],along=[0];if(points.length<2)throw new Error('Invalid finite formation polyline');for(let i=0;i<points.length;i++){const p=points[i];if(!Number.isFinite(p.x)||!Number.isFinite(p.z))throw new Error('Nonfinite formation XY');x.push(p.x);z.push(p.z);if(i){const run=Math.hypot(x[i]-x[i-1],z[i]-z[i-1]);if(run<=1e-8)throw new Error('Repeated formation XY');along.push(along.at(-1)+run);}}out={x,z,along};finiteFormationStationCache.set(points,out);}return out.along;}
