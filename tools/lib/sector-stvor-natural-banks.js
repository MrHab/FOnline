'use strict';
const assert=require('node:assert/strict');
function closedPolygon(points,q){let inside=false;for(let i=0,j=points.length-1;i<points.length;j=i++){
 const a=points[j],b=points[i],dx=b.x-a.x,dy=b.y-a.y,t=Math.max(0,Math.min(1,((q.x-a.x)*dx+(q.y-a.y)*dy)/(dx*dx+dy*dy||1))),distance=Math.hypot(q.x-a.x-dx*t,q.y-a.y-dy*t);
 // Numerical boundary inclusion only. This is not a widening of the core.
 if(distance<=1e-10)return true;
 if((a.y>q.y)!==(b.y>q.y)&&q.x<(b.x-a.x)*(q.y-a.y)/(b.y-a.y)+a.x)inside=!inside;
 }return inside;}
const NATIVE_PRODUCER='unity-client/Assets/Scripts/World/RoaStvorHydraulicInfrastructure.cs';
const f=Math.fround,add=(a,b)=>({x:f(a.x+b.x),y:f(a.y+b.y)}),sub=(a,b)=>({x:f(a.x-b.x),y:f(a.y-b.y)}),mul=(a,s)=>({x:f(a.x*s),y:f(a.y*s)});
function outward(a,b,inside){const edge=sub(b,a),length=f(Math.sqrt(f(f(edge.y*edge.y)+f(edge.x*edge.x))));
 let n=length>f(.00001)?{x:f(-edge.y/length),y:f(edge.x/length)}:{x:0,y:0};
 const delta=sub(inside,mul(add(a,b),f(.5)));if(f(f(n.x*delta.x)+f(n.y*delta.y))>0)n={x:f(-n.x),y:f(-n.y)};return n;}
function nativeShellCover(upstreamA,upstreamB,downstreamA,downstreamB,crestWorld){
 const point=p=>({x:f(p.x),y:f(p.y)}),ua=point(upstreamA),ub=point(upstreamB),da=point(downstreamA),db=point(downstreamB);
 const un=outward(ua,ub,mul(add(da,db),f(.5))),dn=outward(da,db,mul(add(ua,ub),f(.5))),cover=f(f(.08)*f(1/16));
 return{points:[add(ua,mul(un,cover)),add(da,mul(dn,cover)),add(db,mul(dn,cover)),add(ub,mul(un,cover))],heightWorld:f(f(crestWorld)+f(f(.03)*f(1/160)))};
}
function stvorNaturalBankStructures(plan,{sourceFile,sourceSHA256,nativeProducerSHA256}={}){
 assert.equal(plan?.schema,'roa.stvorHydrology.v1');const d=plan.dam;
 assert(d&&Number.isFinite(d.crestWorld)&&d.upstreamFace?.length>=2&&d.downstreamFace?.length===d.upstreamFace.length&&d.abutmentPolygons?.length===2,'Missing exact Stvor native structural cores');
 assert.equal(sourceFile,'data/kromka/stvor-hydrology.json');assert(/^[a-f0-9]{64}$/.test(sourceSHA256||''),'Missing actual structural authoring source hash');
 assert(/^[a-f0-9]{64}$/.test(nativeProducerSHA256||''),'Missing actual Stvor native producer contract hash');
 const polygons=[{id:'stvor_dam_body_supported_crest',points:[...d.upstreamFace,...[...d.downstreamFace].reverse()]},...d.abutmentPolygons.map((points,i)=>({id:'stvor_dam_abutment_'+i,points}))];
 // Points()/Required() in the native producer reads canonical map coordinates
 // as System.Single before Local(). Match that physical core, retaining the
 // unrounded plan and producer bytes as provenance; never widen by an epsilon.
 const structuralSource=polygons.map(({id,points})=>{assert(points.length>=3&&points.every(p=>Number.isFinite(p.x)&&Number.isFinite(p.y)),'Invalid exact structural core '+id);return{id,kind:'native-collider-core',points:points.map(p=>({x:Math.fround(p.x),y:Math.fround(p.y)})),heightWorld:d.crestWorld,sourceFile,sourceSHA256,originalPlanPoints:points.map(p=>({x:p.x,y:p.y})),coordinateDerivation:'unity-float32-canonical-map-XY.v1',nativeProducer:{file:NATIVE_PRODUCER,sha256:nativeProducerSHA256}};});
 // Existing Generate() emits these physical deck quads over the enclosing
 // concrete walls. They are native collider covers, not enlarged soil cores.
 for(let i=1;i<d.upstreamFace.length;i++){
  const originalPlanPoints=[d.upstreamFace[i-1],d.downstreamFace[i-1],d.downstreamFace[i],d.upstreamFace[i]].map(p=>({x:p.x,y:p.y}));
  const cover=nativeShellCover(originalPlanPoints[0],originalPlanPoints[3],originalPlanPoints[1],originalPlanPoints[2],d.crestWorld);
  structuralSource.push({id:'source-native-wall-cover:'+i,kind:'native-collider-deck',...cover,sourceFile,sourceSHA256,originalPlanPoints,sourceCrestWorld:d.crestWorld,coordinateDerivation:'unity-float32-stvor-shell-cover.v1',supportKind:'native-collider-deck',coverMetres:.08,capMetres:.03,nativeProducer:{file:NATIVE_PRODUCER,sha256:nativeProducerSHA256},sourceAlgorithm:'Generate.Outward; shell.Quad+deck.Quad; Vector2 float32 operations'});
 }
 const nativeCap=structuralSource[3].heightWorld;
 const structuralJoinAt=q=>{const hits=structuralSource.filter(s=>closedPolygon(s.points,q));if(!hits.length)return null;
  const covers=hits.filter(s=>s.supportKind==='native-collider-deck'),base=hits.filter(s=>s.supportKind!=='native-collider-deck');
  assert(base.every(s=>Math.abs(s.heightWorld-d.crestWorld)<1e-12)&&covers.every(s=>s.heightWorld===nativeCap),'Incompatible structural join levels');
  const chosen=covers[0]||hits[0];return{id:chosen.id,heightWorld:chosen.heightWorld,insideCore:true};};
 return {structuralSource,structuralJoinAt};
}
function composeNaturalBankStructures(native,prepared){
 assert(Array.isArray(native?.structuralSource)&&Array.isArray(prepared?.structuralSource)&&typeof native.structuralJoinAt==='function'&&typeof prepared.structuralJoinAt==='function','Missing actual native/prepared bank source adapters');
 const structuralSource=[...native.structuralSource,...prepared.structuralSource];
 assert.equal(new Set(structuralSource.map(s=>s.id)).size,structuralSource.length,'Duplicate native/prepared bank structural source IDs');
 return{structuralSource,structuralJoinAt:q=>native.structuralJoinAt(q)||prepared.structuralJoinAt(q)};
}
module.exports={closedPolygon,stvorNaturalBankStructures,nativeShellCover,composeNaturalBankStructures,NATIVE_PRODUCER};
