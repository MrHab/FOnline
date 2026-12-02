'use strict';
const assert=require('node:assert/strict');
const surface=require('../../src/server/sector-surface');
const {digest,frame}=require('./sector-authored-road-bypass');
const {buildCrossingRibbon,assertRibbonOwnerCoverage,assertRibbonWater}=require('./sector-crossing-ribbon');
const SCHEMA='roa.authoredDamCrestPolyline.v1';
const local=(p,w)=>({x:(w.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-w.y)/20*p.depth,h:(w.h-p.datum)*p.gain});
const inside=(p,w)=>w.x>=p.mapMinX-1e-8&&w.x<=p.mapMinX+20+1e-8&&w.y>=p.mapMinY-1e-8&&w.y<=p.mapMinY+20+1e-8;
const D=(a,b)=>Math.hypot(a.x-b.x,a.y-b.y);
const cross=(a,b,c)=>(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
function intersects(a,b,c,d){const on=(p,q,r)=>Math.abs(cross(p,q,r))<1e-11&&r.x>=Math.min(p.x,q.x)-1e-11&&r.x<=Math.max(p.x,q.x)+1e-11&&r.y>=Math.min(p.y,q.y)-1e-11&&r.y<=Math.max(p.y,q.y)+1e-11;return cross(a,b,c)*cross(a,b,d)<0&&cross(c,d,a)*cross(c,d,b)<0||on(a,b,c)||on(a,b,d)||on(c,d,a)||on(c,d,b);}
const products=new WeakMap();
const productsByRecipe=new WeakMap();
function damCrestSource(recipe,context){
 const {profiles,field,axisA,axisB,sourceSamples,landingAlongMap,landingHalfMap}=context;
 if(context.phase!==undefined){
  assert.equal(context.phase,'finalSavedCrossingRepair');assert(['dam','sluice'].includes(recipe.style)&&sourceSamples?.length>=2);
  const G=require('../../src/server/sector-ground-lattice');
  return{schema:'roa.finalSavedCrossingRepairSource.v1',phase:context.phase,recipeSHA256:digest(Object.fromEntries(Object.entries(recipe).filter(([k])=>k!=='deckProfile'))),fieldSHA256:digest(field),owners:[recipe.a,recipe.b].map(id=>{const p=profiles.find(p=>p.zoneId===id),b=p?.bridges.find(b=>b.id===recipe.id);assert(p&&b&&b.style===recipe.style&&Math.abs(b.halfWidth-recipe.halfWidthMap/20*p.width)<1e-9);return{zoneId:id,frame:frame(p),baseProfileSHA256:digest(G.baseProfile(p)),previousBridgeSHA256:digest(b),previousBridge:b,sourceWaterSHA256:digest({waterVertices:p.waterVertices,waterIndices:p.waterIndices,waterEdges:p.waterEdges})};}),axisA,axisB,sourceSamplesSHA256:digest(sourceSamples),landingAlongMap,landingHalfMap};
 }

 assert(['dam','sluice'].includes(recipe.style)&&sourceSamples?.length>=2,'Dam crest requires the actual ordinary dam producer');
 return{schema:'roa.authoredDamCrestSource.v1',recipeSHA256:digest(Object.fromEntries(Object.entries(recipe).filter(([k])=>k!=='deckProfile'))),fieldSHA256:digest(field),owners:[recipe.a,recipe.b].map(id=>{const p=profiles.find(p=>p.zoneId===id);assert(p);return{zoneId:id,frame:frame(p),profileSHA256:digest(p)};}),axisA,axisB,sourceSamplesSHA256:digest(sourceSamples),landingAlongMap,landingHalfMap};
}
function buildAuthoredDamCrestProfile(recipe,context){
 const design=recipe.deckProfile;if(design?.schema!==SCHEMA)return null;
 assert(Number.isFinite(recipe.halfWidthMap)&&recipe.halfWidthMap>0&&recipe.halfWidthMap<=1,'Invalid dam crest width');
 assert(['dam','sluice'].includes(recipe.style),'Authored crest must preserve a dam or sluice construction family');
 assert.equal(design.preserveSourceWater,true);assert.equal(design.maxSourceEarthworkMetres,8);
 assert.equal(digest(design.source),digest(damCrestSource(recipe,context)),'Stale authored dam source/ordinary producer/frame');
 const owners=[recipe.a,recipe.b].map(id=>context.profiles.find(p=>p.zoneId===id));assert(owners.every(Boolean)&&owners[0]!==owners[1]);
 const horizontal=owners[0].mapMinY===owners[1].mapMinY,edge=horizontal?Math.max(...owners.map(p=>p.mapMinX)):Math.max(...owners.map(p=>p.mapMinY));
 assert(horizontal?Math.abs(owners[0].mapMinX-owners[1].mapMinX)===20:owners[0].mapMinX===owners[1].mapMinX&&Math.abs(owners[0].mapMinY-owners[1].mapMinY)===20,'Dam crest owners must be actual adjacent source sectors');
 assert(owners.every(p=>p.width===p.depth&&p.mapSpan===20));
 const points=design.points;assert(Array.isArray(points)&&points.length>=3&&points.length<=10000&&points.every(v=>['x','y','h'].every(k=>Number.isFinite(v[k]))));
 assert(inside(owners[0],points[0])&&inside(owners[1],points.at(-1)),'Dam true ends leave their actual owners');
 const seam=design.seam;assert(seam&&Number.isFinite(seam.x)&&Number.isFinite(seam.y)&&Number.isFinite(seam.worldH)&&seam.halfRunMetres>=4.05&&Math.abs((horizontal?seam.x:seam.y)-edge)<1e-8&&owners.every(p=>inside(p,seam)),'Missing real paired dam landing');
 const sideA=horizontal?(owners[0].mapMinX<owners[1].mapMinX?'east':'west'):(owners[0].mapMinY<owners[1].mapMinY?'south':'north'),sideB={north:'south',south:'north',east:'west',west:'east'}[sideA];
 for(const[p,side]of[[owners[0],sideA],[owners[1],sideB]]){const gate=p.gates.find(g=>g.side===side);assert(gate?.boundary,'Dam paired source gate missing');const at=local(p,seam);assert(Math.hypot(at.x-gate.boundary.x,at.z-gate.boundary.z)<1e-6,'Dam crest changes actual paired gate XZ');}
 const lengths=[0];let seamIndex=-1,seamCrossings=0,peakGrade=0,peakRate=0,minRadius=Infinity;
 for(let i=0;i<points.length;i++){
  const b=points[i];assert(owners.some(p=>inside(p,b)),'Dam crest leaves its source owners');if(D(b,seam)<1e-8){assert(seamIndex<0);seamIndex=i;assert(Math.abs(b.h-seam.worldH)<1e-10,'Dam paired seam H differs from authored joint source');}
  if(!i)continue;const a=points[i-1],run=D(a,b);assert(run>1e-8);for(let j=1;j<i-1;j++)assert(!intersects(points[j-1],points[j],a,b),'Dam crest self-intersects');lengths.push(lengths.at(-1)+run);
  const da=(horizontal?a.x:a.y)-edge,db=(horizontal?b.x:b.y)-edge;assert(da*db>=-1e-12,'Dam segment skips exact paired seam');if(Math.abs(da)<1e-8&&Math.abs(db)>1e-8)seamCrossings++;
  const mid={x:(a.x+b.x)/2,y:(a.y+b.y)/2};
  for(const p of owners.filter(p=>inside(p,mid))){const grade=Math.abs(b.h-a.h)*p.gain/(run*p.width/20);assert(Number.isFinite(design.maxGradeByZone?.[p.zoneId])&&design.maxGradeByZone[p.zoneId]>0&&design.maxGradeByZone[p.zoneId]<=.15);peakGrade=Math.max(peakGrade,grade);assert(grade<=design.maxGradeByZone[p.zoneId]+1e-8,'Dam crest exceeds source grade');}
  if(i>1){const v=points[i-2],oldRun=D(v,a),cross=Math.abs((a.x-v.x)*(b.y-a.y)-(a.y-v.y)*(b.x-a.x));assert(cross>1e-14||(a.x-v.x)*(b.x-a.x)+(a.y-v.y)*(b.y-a.y)>0,'Dam crest backtracks');if(cross>1e-12){const radius=D(v,a)*D(a,b)*D(v,b)/(2*cross)*Math.min(...owners.map(p=>p.width))/20;minRadius=Math.min(minRadius,radius);assert(radius>=11-1e-5,'Dam crest requires R11 redesign');}
   for(const p of owners.filter(p=>inside(p,a))){const rate=Math.abs((b.h-a.h)/run-(a.h-v.h)/oldRun)*p.gain/(p.width/20)**2/((run+oldRun)/2);peakRate=Math.max(peakRate,rate);assert(rate<=design.maxGradeByZone[p.zoneId]/8.1+1e-8,'Dam crest exceeds source grade rate');}}
 }
 assert(seamIndex>0&&seamIndex<points.length-1&&seamCrossings===1,'Dam crest needs one real shared seam');
 const half=seam.halfRunMetres/Math.min(...owners.map(p=>p.width))*20,seamAlong=lengths[seamIndex],endHalf=4.05/Math.min(...owners.map(p=>p.width))*20;
 for(let i=1;i<points.length;i++){
  if(lengths[i]>seamAlong-half+1e-10&&lengths[i-1]<seamAlong+half-1e-10)assert(Math.abs(points[i].h-seam.worldH)<1e-9&&Math.abs(points[i-1].h-seam.worldH)<1e-9,'Dam paired vehicle landing is not flat');
  if(lengths[i-1]<endHalf-1e-10)assert(Math.abs(points[i].h-points[0].h)<1e-9,'Dam true first landing is not flat');
  if(lengths[i]>lengths.at(-1)-endHalf+1e-10)assert(Math.abs(points[i-1].h-points.at(-1).h)<1e-9,'Dam true final landing is not flat');
 }
 const ribbons=owners.map(p=>buildCrossingRibbon(p,points,{halfWidthMap:recipe.halfWidthMap}));assertRibbonOwnerCoverage(owners,ribbons);const water=owners.map((p,i)=>assertRibbonWater(p,context.field,ribbons[i]));
 const result={samples:structuredClone(points),report:{schema:SCHEMA,id:recipe.id,sourceSHA256:digest(design.source),geometrySHA256:digest(points),stylePreserved:recipe.style,peakGrade,peakRate,minRadius:Number.isFinite(minRadius)?minRadius:null,ribbonWater:water.map(({violations,...r})=>({...r,violations:violations.length})),requiresActualDamComposition:true,nativeAccepted:false,sourceAccepted:false}};
 products.set(result,{recipe:structuredClone(recipe),before:structuredClone(context.profiles),fieldSHA256:digest(context.field),geometrySHA256:digest(points)});productsByRecipe.set(recipe,result);return result;
}
function validateAuthoredDamCrestComposition(product,after,field,{validateNativeContacts,validateFourHulls}){
 const proof=products.get(product);assert(proof,'Missing actual dam constructor witness');assert.equal(digest(field),proof.fieldSHA256);assert.equal(digest(product.samples),proof.geometrySHA256,'Changed authored dam product');
 assert.equal(typeof validateNativeContacts,'function','Actual source/native contact composition callback required');assert.equal(typeof validateFourHulls,'function','Actual four vehicle/full two direction composition callback required');
 const ids=[proof.recipe.a,proof.recipe.b];let wetSamples=0,drySamples=0,maxWetBedDelta=0,maxEarthwork=0;
 for(const id of ids){const before=proof.before.find(p=>p.zoneId===id),p=after.find(p=>p.zoneId===id);assert(p&&digest(frame(p))===digest(frame(before))&&['waterVertices','waterIndices','waterEdges'].every(k=>digest(p[k]||[])===digest(before[k]||[])),'Dam composition changed source water/frame');const bridge=p.bridges.find(b=>b.id===proof.recipe.id);assert(bridge?.style===proof.recipe.style&&bridge.points?.length>=3,'Missing constructed actual dam crest');
  assert.equal(bridge.points.length,product.samples.length,'Constructed dam crest truncated/extended full source points');assert(Math.abs(bridge.halfWidth-proof.recipe.halfWidthMap/20*p.width)<=1e-9,'Constructed dam crest width differs from actual source');for(let i=0;i<product.samples.length;i++){const expected=local(p,product.samples[i]),actual=bridge.points[i];assert(['x','z','h'].every(k=>Math.abs(actual[k]-expected[k])<=2e-6),'Constructed dam crest point order/geometry differs from actual full source');}
  const axis=product.samples.map(w=>local(p,w)),margin=proof.recipe.halfWidthMap*p.width/20+8*p.gain/160+1,minX=Math.max(-p.width/2,Math.min(...axis.map(v=>v.x))-margin),maxX=Math.min(p.width/2,Math.max(...axis.map(v=>v.x))+margin),minZ=Math.max(-p.depth/2,Math.min(...axis.map(v=>v.z))-margin),maxZ=Math.min(p.depth/2,Math.max(...axis.map(v=>v.z))+margin),nx=Math.ceil((maxX-minX)/.25),nz=Math.ceil((maxZ-minZ)/.25);assert(nx*nz<=1500000,'Unbounded actual dam composition');
  for(let ix=0;ix<=nx;ix++)for(let iz=0;iz<=nz;iz++){const x=minX+(maxX-minX)*ix/nx,z=minZ+(maxZ-minZ)*iz/nz,w=surface.waterAt(before,x,z),old=surface.groundHeight(before,field,x,z,false,null,false),next=surface.groundHeight(p,field,x,z,false,null,false),delta=Math.abs(next-old);if((w.inside||w.distance<=1e-5)&&old<w.height+.02*p.gain/160){wetSamples++;maxWetBedDelta=Math.max(maxWetBedDelta,delta);}else{drySamples++;maxEarthwork=Math.max(maxEarthwork,delta);}}
 }
 assert(maxWetBedDelta<=1e-6,'Authored dam crest changes an actual wet bed');assert(maxEarthwork<=8+1e-6,'Authored dam crest exceeds source earthwork budget');
 const closure={beforeSHA256:digest(proof.before),afterSHA256:digest(after),fieldSHA256:digest(field),recipeSHA256:digest(proof.recipe),geometrySHA256:proof.geometrySHA256};
 const native=validateNativeContacts(proof.before,after,closure);assert(native?.passed===true&&native.closureSHA256===digest(closure),'Authored dam composition changes true source/native contacts');
 const hulls=validateFourHulls(proof.before,after,closure);assert(hulls?.passed===true&&hulls.closureSHA256===digest(closure)&&hulls.vehicleFamilies===4&&hulls.directions===2,'Authored dam requires all actual four hulls in both directions');
 return{schema:'roa.authoredDamCrestComposition.v1',closure,wetSamples,drySamples,maxWetBedDelta,maxEarthwork,nativeContacts:native,fourHulls:hulls,nativeAccepted:false,sourceAccepted:false,finalProductionNativeRequired:true};
}
function actualDamCrestProduct(recipe){const product=productsByRecipe.get(recipe);assert(product,'Missing actual dam producer invocation for this recipe');assert.equal(digest(recipe),digest(products.get(product).recipe),'Authored dam recipe changed after its actual construction');return product;}
module.exports={SCHEMA,damCrestSource,buildAuthoredDamCrestProfile,validateAuthoredDamCrestComposition,actualDamCrestProduct};
