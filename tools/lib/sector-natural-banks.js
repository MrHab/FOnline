'use strict';

// Generation-only shoreline conditioning. Coordinates/heights in the returned
// document are canonical map XY / common world H, including outside zone cells.
// Water triangles and the shared relief are inputs, never modified outputs.
const crypto=require('node:crypto');
const {sampleField,sourcePoint}=require('../../src/server/sector-surface');
const {naturalBankHeight}=require('../../src/server/natural-bank-profile');
const clamp=(v,a,b)=>Math.max(a,Math.min(b,v));
const smooth=(a,b,v)=>{const t=clamp((v-a)/(b-a),0,1);return t*t*(3-2*t);};
const hash=value=>crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const vertexKey=v=>v.x.toFixed(9)+','+v.y.toFixed(9);
const edgeKey=e=>[vertexKey(e.a),vertexKey(e.b)].sort().join('|');
const interpolate=(a,b,t)=>({x:a.x+(b.x-a.x)*t,y:a.y+(b.y-a.y)*t,h:a.h+(b.h-a.h)*t});
function nearestShoreIndex(edges,margin){const size=4,cells=new Map();for(const e of edges)for(let y=Math.floor((Math.min(e.a.y,e.b.y)-margin)/size);y<=Math.floor((Math.max(e.a.y,e.b.y)+margin)/size);y++)for(let x=Math.floor((Math.min(e.a.x,e.b.x)-margin)/size);x<=Math.floor((Math.max(e.a.x,e.b.x)+margin)/size);x++){const key=x+','+y;if(!cells.has(key))cells.set(key,[]);cells.get(key).push(e);}return q=>{let best=null;for(const e of cells.get(Math.floor(q.x/size)+','+Math.floor(q.y/size))||[]){const dx=e.b.x-e.a.x,dy=e.b.y-e.a.y,t=clamp(((q.x-e.a.x)*dx+(q.y-e.a.y)*dy)/(dx*dx+dy*dy),0,1),distance=Math.hypot(q.x-e.a.x-t*dx,q.y-e.a.y-t*dy);if(!best||distance<best.distance)best={distance,h:e.a.h+(e.b.h-e.a.h)*t,edge:e};}return best;};}
function splitAtStructures(edge,structures){const ts=[0,1],dx=edge.b.x-edge.a.x,dy=edge.b.y-edge.a.y;for(const s of structures)for(let i=0;i<s.points.length;i++){const a=s.points[i],b=s.points[(i+1)%s.points.length],sx=b.x-a.x,sy=b.y-a.y,den=dx*sy-dy*sx;if(Math.abs(den)<1e-14)continue;const qx=a.x-edge.a.x,qy=a.y-edge.a.y,t=(qx*sy-qy*sx)/den,u=(qx*dy-qy*dx)/den;if(t>1e-10&&t<1-1e-10&&u>=-1e-10&&u<=1+1e-10)ts.push(t);}ts.sort((a,b)=>a-b);const unique=ts.filter((t,i)=>!i||t-ts[i-1]>1e-10);return unique.slice(1).map((t,i)=>({a:interpolate(edge.a,edge.b,unique[i]),b:interpolate(edge.a,edge.b,t)}));}
function insidePolygon(q,points){let inside=false;for(let i=0,j=points.length-1;i<points.length;j=i++){const a=points[j],b=points[i],dx=b.x-a.x,dy=b.y-a.y,t=clamp(((q.x-a.x)*dx+(q.y-a.y)*dy)/(dx*dx+dy*dy||1),0,1);if(Math.hypot(q.x-a.x-t*dx,q.y-a.y-t*dy)<1e-10)return true;if((a.y>q.y)!==(b.y>q.y)&&q.x<(b.x-a.x)*(q.y-a.y)/(b.y-a.y)+a.x)inside=!inside;}return inside;}
function indexedWater(triangles){
 const size=4,cells=new Map();
 for(const triangle of triangles){if(!Array.isArray(triangle)||triangle.length!==3||triangle.some(v=>!['x','y','h'].every(k=>Number.isFinite(v[k]))))throw Error('Natural banks require actual canonical water triangles');
  for(let y=Math.floor(Math.min(...triangle.map(v=>v.y))/size);y<=Math.floor(Math.max(...triangle.map(v=>v.y))/size);y++)for(let x=Math.floor(Math.min(...triangle.map(v=>v.x))/size);x<=Math.floor(Math.max(...triangle.map(v=>v.x))/size);x++){const key=x+','+y;if(!cells.has(key))cells.set(key,[]);cells.get(key).push(triangle);}}
 return q=>{for(const [a,b,c] of cells.get(Math.floor(q.x/size)+','+Math.floor(q.y/size))||[]){const den=(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);if(Math.abs(den)<1e-15)continue;const u=((b.x-q.x)*(c.y-q.y)-(b.y-q.y)*(c.x-q.x))/den,v=((c.x-q.x)*(a.y-q.y)-(c.y-q.y)*(a.x-q.x))/den,w=1-u-v;if(u>=-1e-10&&v>=-1e-10&&w>=-1e-10)return{inside:true,h:u*a.h+v*b.h+w*c.h};}return{inside:false};};
}
function bankPolicy(input={}){
 const p={maximumSegmentMap:.5,minimumRunMap:1.125,maximumRunMap:12,joinBlendMap:.5,safeBeyondMap:.5,rayStepMap:1/16,dryStartMap:6/16,toeOffsetWorld:.04/160,dryOffsetWorld:1/160,smoothMaximumWorld:.02/160,...input};
 if(Object.values(p).some(v=>!Number.isFinite(v)||v<=0)||p.joinBlendMap>=p.minimumRunMap||p.dryStartMap>=p.minimumRunMap-p.joinBlendMap||p.maximumRunMap<=p.minimumRunMap||p.toeOffsetWorld>=p.dryOffsetWorld)throw Error('Invalid natural bank profile policy');return p;
}
function prepareNaturalBanks(profiles,field,options={}){
 const {globalEdges,waterTriangles}=options;
 if(!Array.isArray(globalEdges)||!Array.isArray(waterTriangles))throw Error('Canonical globalEdges and transformed waterTriangles are required before profile slicing');
 if(!field||field.heights?.length!==field.samplesX*field.samplesY||!field.heights.every(Number.isFinite))throw Error('Invalid source relief for natural banks');
 const fieldSHA256=hash(field);if(options.expectedFieldSHA256&&options.expectedFieldSHA256!==fieldSHA256)throw Error('Natural bank source field hash mismatch');
 if(options.structuralJoinAt&&(!Array.isArray(options.structuralSource)||!options.structuralSource.length))throw Error('Structural bank joins require their canonical source footprint records for provenance');
 for(const row of [...options.structuralSource||[],...options.retainedSource||[]])if(!row.id||!Array.isArray(row.points)||row.points.length<3||row.points.some(v=>!Number.isFinite(v.x)||!Number.isFinite(v.y)))throw Error('Bank source exclusions require actual canonical polygon footprints');
 const policy=bankPolicy(options.policy),wet=indexedWater(waterTriangles),raw=q=>{const s=sourcePoint(q.x,q.y);return sampleField(field,s.x,s.y);},dedup=new Map(),edges=[],unresolved=[],excluded=[];
 const structural=q=>{const f=options.structuralJoinAt?.(q);if(!f)return null;if(f.insideCore!==true||!f.id||!Number.isFinite(f.heightWorld))throw Error('A structural bank join requires an actual named native core footprint and common height');return f;};
 const joinGround=q=>{const f=structural(q);return{h:f?Math.max(raw(q),f.heightWorld):raw(q),structure:f?.id||null};};
 for(const e of globalEdges){if(!e?.a||!e?.b||[e.a,e.b].some(v=>!['x','y','h'].every(k=>Number.isFinite(v[k]))))throw Error('Invalid canonical shoreline edge');const key=edgeKey(e),old=dedup.get(key);if(old&&[e.a,e.b].some(v=>![old.a,old.b].some(w=>Math.hypot(v.x-w.x,v.y-w.y)<1e-9&&Math.abs(v.h-w.h)<1e-10)))throw Error('Conflicting canonical shoreline copies');dedup.set(key,e);}
 const nearestShore=nearestShoreIndex([...dedup.values()],policy.maximumRunMap+policy.safeBeyondMap);
 const sourceSegments=[...dedup].sort(([a],[b])=>a.localeCompare(b)).flatMap(([sourceId,e])=>splitAtStructures(e,[...options.structuralSource||[],...options.retainedSource||[]]).map(source=>({sourceId,source})));
 for(const {sourceId,source} of sourceSegments){const length=Math.hypot(source.b.x-source.a.x,source.b.y-source.a.y);if(length<1e-10)throw Error('Degenerate canonical shoreline edge');const n={x:-(source.b.y-source.a.y)/length,y:(source.b.x-source.a.x)/length},middle=interpolate(source.a,source.b,.5),epsilon=Math.min(1e-4,length/16),left=wet({x:middle.x+n.x*epsilon,y:middle.y+n.y*epsilon}).inside,right=wet({x:middle.x-n.x*epsilon,y:middle.y-n.y*epsilon}).inside;
  const core=structural(middle),retained=(options.retainedSource||[]).find(r=>insidePolygon(middle,r.points)),classification=core?{mode:'structural',reason:'actual-source-native-core:'+core.id}:retained?{mode:'retained',reason:'actual-retained-native-footprint:'+retained.id}:options.classifyEdge?.(source)||{};
  let reason=classification.reason,mode=classification.mode;
  if(mode&&!['natural','structural','retained'].includes(mode))throw Error('Unknown natural bank edge classification '+mode);
  if(left===right){if(left){mode='structural';reason='interior-triangle-edge-no-exterior-domain';}else{unresolved.push({sourceId,reason:'shore-edge-has-no-adjacent-water',edge:source});continue;}}
  if(left){n.x=-n.x;n.y=-n.y;}
  if(!mode&&(['x','y'].some(axis=>Math.abs(source.a[axis]-source.b[axis])<1e-9&&(Math.abs(source.a[axis])<1e-7||Math.abs(source.a[axis]-(axis==='x'?field.width:field.depth))<1e-7)))){mode='structural';reason='open-water-world-boundary';}
  if(mode&&mode!=='natural'){if(!reason)throw Error('Excluded shoreline requires an actual structural/retained reason');excluded.push({sourceId,mode,reason});edges.push({a:{...source.a},b:{...source.b},bankProfile:{schema:'roa.naturalBankProfile.v1',mode,reason,blendReach:policy.maximumRunMap}});continue;}
  const nearStructure=(options.structuralSource||[]).some(s=>s.points.some(q=>Math.hypot(q.x-middle.x,q.y-middle.y)<4)),count=Math.max(1,Math.ceil(length/(nearStructure?Math.min(.125,policy.maximumSegmentMap):policy.maximumSegmentMap)));
  for(let k=0;k<count;k++){
   const a=interpolate(source.a,source.b,k/count),b=interpolate(source.a,source.b,(k+1)/count),id=edgeKey({a,b}),rays=[];let required=0,failed=false;
   for(const t of [.05,.5,.95]){const q=interpolate(a,b,t),samples=[];let safe=null,waterReturn=null,bounded=null;
    for(let d=0;d<=policy.maximumRunMap+policy.safeBeyondMap+1e-10;d+=policy.rayStepMap){const p={x:q.x+n.x*d,y:q.y+n.y*d};if(p.x<0||p.y<0||p.x>field.width||p.y>field.depth){bounded={distance:d,kind:'actual-world-boundary'};safe=Math.max(policy.minimumRunMap,d+policy.joinBlendMap+policy.safeBeyondMap);break;}const fixed=structural(p),w=wet(p);if(d>policy.rayStepMap/2&&w.inside&&!fixed){waterReturn={distance:d,reason:'outward-ray-reenters-source-water',waterHeight:w.h};break;}
     const near=nearestShore(p);if(near&&near.distance<d-1e-7&&Math.abs(near.h-q.h)<1e-8){bounded={distance:d,kind:'same-level-neighbour-bank-voronoi-domain'};safe=Math.max(policy.minimumRunMap,d+policy.joinBlendMap+policy.safeBeyondMap);break;}samples.push({distance:d,...joinGround(p)});
     if(fixed&&d>=policy.dryStartMap+policy.joinBlendMap){const coreTail=samples.filter(s=>s.distance>=d-policy.joinBlendMap-1e-10);if(coreTail.length>=Math.ceil(policy.joinBlendMap/policy.rayStepMap)&&coreTail.every(s=>s.structure&&s.h>=q.h+policy.dryOffsetWorld+policy.smoothMaximumWorld)){safe=d;bounded={distance:d,kind:'actual-structural-core-join',structureId:fixed.id};break;}}
     const run=d-policy.safeBeyondMap,join=run-policy.joinBlendMap;if(run+1e-10<policy.minimumRunMap)continue;const tail=samples.filter(s=>s.distance>=join-1e-10);if(tail.every(s=>s.h>=q.h+policy.dryOffsetWorld+policy.smoothMaximumWorld)){safe=run;break;}}
    if(safe===null){failed=true;unresolved.push({sourceId,id,reason:waterReturn?.reason||'no-safe-natural-ground-join',edge:{a,b},station:t,shore:q,outwardNormal:n,lastSample:samples.at(-1),waterReturn,maximumSearchMap:policy.maximumRunMap});}else required=Math.max(required,safe);
    rays.push({station:t,run:safe,bounded});
   }
   if(failed)continue;
   // One source segment supplies both ends. Identical canonical data are copied
   // across zone boundaries; no per-zone datum or rounded local Y is sampled.
   const profile={schema:'roa.naturalBankProfile.v1',mode:'natural',blendReach:policy.maximumRunMap,runA:required,runB:required,joinStartA:required-policy.joinBlendMap,joinStartB:required-policy.joinBlendMap,dryStartA:policy.dryStartMap,dryStartB:policy.dryStartMap,toeOffset:policy.toeOffsetWorld,dryOffset:policy.dryOffsetWorld,smoothMaximum:policy.smoothMaximumWorld};
   // The shared maximum run must itself have a dry join for every station.
   for(const ray of rays)if(!ray.bounded)for(let d=required-policy.joinBlendMap;d<=required+policy.safeBeyondMap+1e-10;d+=policy.rayStepMap){const q=interpolate(a,b,ray.station),p={x:q.x+n.x*d,y:q.y+n.y*d};if(wet(p).inside||raw(p)<q.h+policy.dryOffsetWorld+policy.smoothMaximumWorld){failed=true;unresolved.push({sourceId,id,reason:'shared-segment-join-is-not-dry',station:ray.station,distanceMap:d,map:p});break;}}
   for(const ray of rays)if(ray.bounded?.kind==='actual-structural-core-join')for(let d=required-policy.joinBlendMap;d<=required+1e-10;d+=policy.rayStepMap){const q=interpolate(a,b,ray.station),p={x:q.x+n.x*d,y:q.y+n.y*d},core=structural(p);if(!core||core.heightWorld<q.h+policy.dryOffsetWorld+policy.smoothMaximumWorld){failed=true;unresolved.push({sourceId,id,reason:'shared-segment-join-left-actual-structural-core',station:ray.station,distanceMap:d,map:p});break;}}
   if(rays.some(r=>r.bounded))profile.domainBounds=rays.filter(r=>r.bounded).map(r=>({station:r.station,...r.bounded}));
   if(!failed)edges.push({a,b,bankProfile:profile});
  }
 }
 const result={schema:'roa.naturalBanks.v1',coordinateSpace:'canonical-map-XY-common-world-H',sourceFieldSHA256:fieldSHA256,sourceWaterSHA256:options.sourceWaterSHA256||null,canonicalWaterSHA256:hash(waterTriangles),waterTriangles:waterTriangles.map(([a,b,c])=>({a:{...a},b:{...b},c:{...c}})),canonicalShorelineSHA256:hash([...dedup].sort(([a],[b])=>a.localeCompare(b)).map(([,e])=>e)),structuralSource:options.structuralSource||[],structuralSourceSHA256:hash(options.structuralSource||[]),retainedSource:options.retainedSource||[],retainedSourceSHA256:hash(options.retainedSource||[]),policy,edges,diagnostics:{sourceEdges:dedup.size,naturalEdges:edges.filter(e=>e.bankProfile.mode==='natural').length,excluded,unresolved,complete:unresolved.length===0}};
 result.contentSHA256=hash(result);
 if(profiles.length&&result.diagnostics.complete)attachNaturalBanks(profiles,result);
 if(options.strict!==false&&!result.diagnostics.complete){const error=Error('Natural bank source has '+unresolved.length+' unresolved shoreline samples');error.report=result;throw error;}return result;
}
function attachNaturalBanks(profiles,resource){
 if(resource.schema!=='roa.naturalBanks.v1'||!resource.diagnostics.complete)throw Error('Only complete canonical natural bank profiles may be installed');
 for(const p of profiles){if(p.legacyDam)continue;const margin=Math.max(16,resource.policy.maximumRunMap),sx=p.width/p.mapSpan,sz=p.depth/p.mapSpan;if(Math.abs(sx-sz)>1e-10)throw Error('Natural bank local distance requires the actual uniform map transform');const local=v=>({x:(v.x-p.mapMinX-p.mapSpan/2)*sx,z:(p.mapMinY+p.mapSpan/2-v.y)*sz,h:(v.h-p.datum)*p.gain});
  p.waterEdges=resource.edges.filter(e=>Math.max(e.a.x,e.b.x)>=p.mapMinX-margin&&Math.min(e.a.x,e.b.x)<=p.mapMinX+p.mapSpan+margin&&Math.max(e.a.y,e.b.y)>=p.mapMinY-margin&&Math.min(e.a.y,e.b.y)<=p.mapMinY+p.mapSpan+margin).map(e=>{const f=e.bankProfile;if(f.mode!=='natural')return{a:local(e.a),b:local(e.b),bankProfile:{...f,blendReach:f.blendReach*sx}};const profile={...f,blendReach:f.blendReach*sx};for(const key of['runA','runB','joinStartA','joinStartB','dryStartA','dryStartB'])profile[key]*=sx;for(const key of['toeOffset','dryOffset','smoothMaximum'])profile[key]*=p.gain;if(profile.domainBounds)profile.domainBounds=profile.domainBounds.map(v=>({...v,distance:v.distance*sx}));return{a:local(e.a),b:local(e.b),bankProfile:profile};});
 }return profiles;
}
module.exports={prepareNaturalBanks,attachNaturalBanks,naturalBankHeight,bankPolicy,indexedWater};
