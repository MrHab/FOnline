'use strict';
const assert=require('node:assert/strict');
const {digest,frame}=require('./sector-authored-road-bypass');
const surface=require('../../src/server/sector-surface');
const {buildCrossingRibbon,assertRibbonOwnerCoverage,assertRibbonWater}=require('./sector-crossing-ribbon');
const {buildSolvedDrySupport}=require('./sector-crossing-dry-support');
const SCHEMA='roa.solvedCrossingPolyline.v1';
const local=(p,w)=>({x:(w.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-w.y)/20*p.depth});
const inside=(p,w)=>w.x>=p.mapMinX-1e-8&&w.x<=p.mapMinX+20+1e-8&&w.y>=p.mapMinY-1e-8&&w.y<=p.mapMinY+20+1e-8;
function intersects(a,b,c,d){
  const cross=(p,q,r)=>(q.x-p.x)*(r.y-p.y)-(q.y-p.y)*(r.x-p.x);
  const on=(p,q,r)=>Math.abs(cross(p,q,r))<1e-10&&r.x>=Math.min(p.x,q.x)-1e-10&&r.x<=Math.max(p.x,q.x)+1e-10&&r.y>=Math.min(p.y,q.y)-1e-10&&r.y<=Math.max(p.y,q.y)+1e-10;
  const u=cross(a,b,c),v=cross(a,b,d),w=cross(c,d,a),x=cross(c,d,b);
  return u*v<0&&w*x<0||on(a,b,c)||on(a,b,d)||on(c,d,a)||on(c,d,b);
}
function checkAbutmentContact(profile,field,foundation){
  const stepsX=Math.ceil(foundation.halfX*4),stepsZ=Math.ceil(foundation.halfZ*4);
  let error=0;
  for(let ix=0;ix<=stepsX;ix++)for(let iz=0;iz<=stepsZ;iz++){
    const x=foundation.x+(2*ix/stepsX-1)*foundation.halfX,z=foundation.z+(2*iz/stepsZ-1)*foundation.halfZ;
    if(surface.foundationDistance(foundation,x,z)>1e-8)continue;
    const expected=surface.bridgeHeight({points:foundation.levelPoints,height:foundation.height},x,z),actual=surface.groundHeight(profile,field,x,z);
    error=Math.max(error,Math.abs(expected-actual));
  }
  if(error>.025)throw Object.assign(new Error('Solved crossing abutment loses actual soil contact'),{maximumContactError:error,zoneId:profile.zoneId,foundationId:foundation.id});return error;
}

// A retained soil operator is not a native model footing. Classification is
// joined to the actual current authored plan AND exact owner/shared geometry.
// Missing, altered or unclassified foundations retain the normal .04m guard.
function createFootingSourcePolicy(plan,sourceProfiles){
  assert(plan&&Array.isArray(plan.foundations)&&Array.isArray(sourceProfiles),'Missing actual footing source classification inputs');
  const geometryKeys=['x','z','halfX','halfZ','blend','height','shape','afterHydro','afterRoads','fillWater','cutOnly','waterBlend','dryCutBlend','points','levelPoints'];
  const geometry=f=>Object.fromEntries(geometryKeys.filter(k=>f[k]!==undefined).map(k=>[k,f[k]]));
  const signatures=new Map(),worldKeys=new Set();
  for(const raw of plan.foundations){
    const bench=raw.sourceBench;if(bench?.schema!=='roa.retainedExistingBankSoilSource.v1')continue;
    const key=raw.zone+'_'+raw.id;
    assert(bench.concrete===false&&bench.exactOldLevelPointsPreserved===true&&bench.formerCanonicalWorldKey===key&&/^[a-f0-9]{64}$/.test(bench.historicalGeometrySHA256),'Invalid explicit retained-soil source '+key);
    assert(!raw.nativeRoot&&!raw.nativePadSupport&&!raw.urbanSupport&&!raw.objectId&&!raw.supportGroupId&&!raw.assemblyRoots?.length,'Retained soil cannot relabel native bearing '+key);
    assert(Number.isFinite(raw.height)&&raw.shape==='ellipse'&&Array.isArray(raw.levelPoints)&&raw.levelPoints.length>=2,'Unbound retained-soil geometry '+key);
    assert(!worldKeys.has(key),'Duplicate retained-soil source '+key);worldKeys.add(key);
    const owner=sourceProfiles.find(p=>p.zoneId===raw.zone);assert(owner,'Missing retained-soil source owner '+key);
    const originals=owner.foundations.filter(f=>!f.foreign&&f.id===raw.id&&f.worldKey===key);assert.equal(originals.length,1,'Missing/duplicate retained-soil operator '+key);
    assert.equal(digest(geometry(originals[0])),digest(geometry(raw)),'Retained-soil owner geometry differs from authored source '+key);
    for(const p of sourceProfiles)for(const f of p.foundations.filter(f=>f.worldKey===key)){
      assert(!f.nativeRoot&&!f.nativePadSupport&&!f.urbanSupport&&!f.objectId&&!f.supportGroupId&&!f.assemblyRoots?.length,'Actual retained soil carries a native bearing '+key);
      let expected=geometry(raw);
      if(p.zoneId!==owner.zoneId){
        assert.equal(f.foreign,true,'Soil foreign owner mismatch '+key);const w=surface.mapPoint(owner,raw.x,raw.z),at=v=>({x:(v.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-v.y)/20*p.depth});
        expected={...at(w),halfX:raw.halfX/owner.width*p.width,halfZ:raw.halfZ/owner.depth*p.depth,blend:raw.blend/owner.width*p.width,height:(owner.datum+raw.height/owner.gain-p.datum)*p.gain,shape:raw.shape};
        for(const k of ['afterHydro','afterRoads','fillWater','cutOnly'])if(raw[k]!==undefined)expected[k]=raw[k];
        if(raw.waterBlend)expected.waterBlend=raw.waterBlend/owner.width*p.width;if(raw.dryCutBlend)expected.dryCutBlend=raw.dryCutBlend/owner.width*p.width;
        if(raw.points)expected.points=raw.points.map(v=>at(surface.mapPoint(owner,v.x,v.z)));
        expected.levelPoints=raw.levelPoints.map(v=>({...at(surface.mapPoint(owner,v.x,v.z)),h:(owner.datum+v.h/owner.gain-p.datum)*p.gain}));
      }else assert(!f.foreign,'Soil original owner mismatch '+key);
      assert.equal(digest(geometry(f)),digest(expected),'Retained-soil shared projection differs from actual source '+key+'/'+p.zoneId);
      signatures.set(p.zoneId+'|'+key,digest(f));
    }
  }
  return Object.freeze({soilWorldKeys:[...worldKeys].sort(),isAuthoredSoil:(p,f)=>signatures.get(p.zoneId+'|'+f.worldKey)===digest(f)});
}

function checkProtectedFootings(before,after,field,footingSourcePolicy){
  let maximumDelta=0;
  for(const f of before.foundations||[]){
    if(footingSourcePolicy?.isAuthoredSoil(before,f))continue;
    const points=f.points?.length?f.points:Array.from({length:32},(_,i)=>{
      const angle=i/32*Math.PI*2;
      if(f.shape==='ellipse')return{x:f.x+Math.cos(angle)*f.halfX,z:f.z+Math.sin(angle)*f.halfZ};
      return{x:f.x+[-1,1,1,-1][Math.floor(i/8)]*f.halfX,z:f.z+[-1,-1,1,1][Math.floor(i/8)]*f.halfZ};
    });
    for(let i=0;i<points.length;i++)for(let j=0;j<4;j++){
      const a=points[i],b=points[(i+1)%points.length],x=a.x+(b.x-a.x)*j/4,z=a.z+(b.z-a.z)*j/4;
      const delta=Math.abs(surface.groundHeight(after,field,x,z)-surface.groundHeight(before,field,x,z));maximumDelta=Math.max(maximumDelta,delta);
    }
  }
  assert(maximumDelta<=.04,'Solved crossing changes protected footing support');return maximumDelta;
}

// Bind to the actual substrate before this crossing batch changes any owner.
// The caller supplies a stable snapshot, shared by all members of the batch.
function solvedCrossingSource(recipe,{sourceProfiles,field}) {
  const owners=[recipe.a,recipe.b].map(id=>{
    const p=sourceProfiles.find(p=>p.zoneId===id);assert(p,'Missing solved crossing source owner '+id);
    return {zoneId:id,frame:frame(p),profileSHA256:digest(p)};
  });
  return {schema:'roa.solvedCrossingSource.v1',fieldSHA256:digest(field),owners};
}

function buildSolvedCrossing(recipe,{sourceProfiles,field,footingSourcePolicy}) {
  const design=recipe.deckProfile;
  if(design?.schema!==SCHEMA)return null;
  assert.notEqual(recipe.a,recipe.b,'Solved crossing needs two different owners');
  const owners=[recipe.a,recipe.b].map(id=>sourceProfiles.find(p=>p.zoneId===id));
  assert(owners.every(Boolean),'Missing solved crossing owner');
  assert.equal(digest(solvedCrossingSource(recipe,{sourceProfiles,field})),digest(design.source),'Stale solved crossing substrate');
  assert.equal(recipe.style,'metalService','Solved crossing requires an explicit suspended deck');
  assert(Number.isFinite(recipe.halfWidthMap)&&recipe.halfWidthMap>0&&recipe.halfWidthMap<=1,'Invalid solved crossing width');
  assert(Array.isArray(design.points)&&design.points.length>=3&&design.points.length<=10000,'Invalid solved crossing stations');
  assert(design.points.every(v=>v&&['x','y','h'].every(k=>Number.isFinite(v[k]))),'Nonfinite solved crossing station');
  const points=design.points.map(v=>({x:v.x,y:v.y,h:v.h}));
  const seam=design.seam;
  assert(seam&&Number.isFinite(seam.x)&&Number.isFinite(seam.y)&&Number.isFinite(seam.halfRunMetres)&&seam.halfRunMetres>=4.05,'Missing full vehicle crossing landing');
  const [a,b]=owners;
  const horizontal=a.mapMinY===b.mapMinY;
  assert(horizontal?Math.abs(a.mapMinX-b.mapMinX)===20: a.mapMinX===b.mapMinX&&Math.abs(a.mapMinY-b.mapMinY)===20,'Crossing owners are not adjacent');
  const edge=horizontal?Math.max(a.mapMinX,b.mapMinX):Math.max(a.mapMinY,b.mapMinY);
  assert(Math.abs((horizontal?seam.x:seam.y)-edge)<1e-8&&owners.every(p=>inside(p,seam)),'Crossing landing misses the shared edge');
  assert(inside(a,points[0])&&inside(b,points.at(-1)),'True crossing ends changed owners');
  const maxWidth=Math.max(...owners.map(p=>p.width)),minWidth=Math.min(...owners.map(p=>p.width));
  assert(owners.every(p=>p.depth===p.width&&p.mapSpan===20&&p.width>0&&p.gain>0),'Unsupported crossing frame');
  for(const p of owners)assert(Number.isFinite(design.maxGradeByZone?.[p.zoneId])&&design.maxGradeByZone[p.zoneId]>0&&design.maxGradeByZone[p.zoneId]<=.18,'Invalid solved crossing grade limit');
  const lengths=[0];let peakGrade=0,peakGradeRate=0,seamIndex=-1,seamCrossings=0;
  for(let i=0;i<points.length;i++){
    const v=points[i];assert(owners.some(p=>inside(p,v)),'Solved crossing leaves its owners');
    if(Math.hypot(v.x-seam.x,v.y-seam.y)<1e-8){assert(seamIndex<0,'Repeated crossing seam');seamIndex=i;}
    if(!i)continue;
    const u=points[i-1],ds=Math.hypot(v.x-u.x,v.y-u.y);assert(ds>1e-9,'Repeated solved crossing station');lengths.push(lengths.at(-1)+ds);
    for(let j=1;j<i-1;j++)assert(!intersects(points[j-1],points[j],u,v),'Self-intersecting solved crossing');
    if(i>1){const previous=points[i-2],dx=u.x-previous.x,dy=u.y-previous.y;
      assert(Math.abs(dx*(v.y-u.y)-dy*(v.x-u.x))>1e-12||dx*(v.x-u.x)+dy*(v.y-u.y)>0,'Backtracking solved crossing');
      const before=lengths[i-1]-lengths[i-2];
      for(const p of owners.filter(p=>inside(p,u))){
        const rate=Math.abs((v.h-u.h)/ds-(u.h-previous.h)/before)*p.gain/(p.width/20)**2/((ds+before)/2);
        peakGradeRate=Math.max(peakGradeRate,rate);assert(rate<=design.maxGradeByZone[p.zoneId]/8.1+1e-8,'Solved crossing exceeds vertical grade rate');
      }
    }
    const ua=(horizontal?u.x:u.y)-edge,va=(horizontal?v.x:v.y)-edge;
    if(ua*va<0)throw Error('Solved crossing segment omits its exact seam station');
    if(Math.abs(ua)<1e-8&&Math.abs(va)>1e-8)seamCrossings++;
    const middle={x:(u.x+v.x)/2,y:(u.y+v.y)/2};
    for(const p of owners.filter(p=>inside(p,middle))){
      const grade=Math.abs(v.h-u.h)*p.gain/(ds*p.width/20);peakGrade=Math.max(peakGrade,grade);
      assert(grade<=design.maxGradeByZone[p.zoneId]+1e-8,'Solved crossing exceeds owner grade');
    }
  }
  assert(seamIndex>0&&seamIndex<points.length-1&&seamCrossings===1,'Solved crossing needs exactly one interior seam');
  const seamAlong=lengths[seamIndex],half=seam.halfRunMetres/minWidth*20;
  assert(seamAlong>=half&&lengths.at(-1)-seamAlong>=half,'Crossing landing exceeds the bridge');
  // Segment intersection with the landing matters even if no input station is inside it.
  for(let i=1;i<points.length;i++)if(lengths[i]>seamAlong-half+1e-10&&lengths[i-1]<seamAlong+half-1e-10)
    assert(Math.abs(points[i].h-points[i-1].h)<1e-9&&Math.abs(points[i].h-points[seamIndex].h)<1e-9,'Crossing vehicle landing is not flat');
  const samples=[];let wetSamples=0,minWaterClearance=Infinity;
  for(let i=1;i<points.length;i++){
    const u=points[i-1],v=points[i],ds=lengths[i]-lengths[i-1],n=Math.max(1,Math.ceil(ds/20*maxWidth/.25));
    const nx=-(v.y-u.y)/ds,ny=(v.x-u.x)/ds,across=Math.ceil(recipe.halfWidthMap*2/20*maxWidth/.25);
    for(let j=i===1?0:1;j<=n;j++){
      const t=j/n,w={x:u.x+(v.x-u.x)*t,y:u.y+(v.y-u.y)*t,h:u.h+(v.h-u.h)*t};
      for(let k=0;k<=across;k++){
        const side=recipe.halfWidthMap*(-1+2*k/across),q={x:w.x+nx*side,y:w.y+ny*side},touching=owners.filter(p=>inside(p,q));
        assert(touching.length,'Full solved crossing width leaves its owners');
        for(const p of touching){
          const at=local(p,q),water=surface.waterAt(p,at.x,at.z),ground=surface.groundHeight(p,field,at.x,at.z,false,water);
          if((water.inside||water.distance<=1e-5)&&ground<water.height+.02*p.gain/160){
            wetSamples++;const clearance=(w.h-p.datum)*p.gain-water.height;minWaterClearance=Math.min(minWaterClearance,clearance);
            assert(clearance>=1-1e-6,'Solved crossing intersects full width water clearance');
          }
        }
      }
      samples.push(w);
    }
  }
  assert.equal(Object.keys(design.abutmentsByZone||{}).sort().join(','),owners.map(p=>p.zoneId).sort().join(','),'Missing or extraneous solved crossing abutment');
  const ribbons=owners.map(p=>buildCrossingRibbon(p,samples,{halfWidthMap:recipe.halfWidthMap}));
  assertRibbonOwnerCoverage(owners,ribbons);
  const ribbonWater=owners.map((p,i)=>assertRibbonWater(p,field,ribbons[i]));
  const drySupport=buildSolvedDrySupport(recipe,{sourceProfiles,field,samples});
  const abutments=drySupport?.abutments||owners.map((p,i)=>{
    const spec=design.abutmentsByZone[p.zoneId],end=points[i?points.length-1:0],at=local(p,end);
    assert(Object.keys(spec).every(k=>['halfX','halfZ','blend','shape'].includes(k)),'Unexpected solved crossing abutment field');
    assert(['ellipse','rectangle'].includes(spec.shape)&&['halfX','halfZ','blend'].every(k=>Number.isFinite(spec[k])&&spec[k]>0),'Invalid solved crossing abutment');
    assert(spec.halfX<=12&&spec.halfZ<=12&&spec.blend<=12,'Unbounded solved crossing abutment');
    assert(Math.min(spec.halfX,spec.halfZ)>=recipe.halfWidthMap/20*p.width,'Abutment is narrower than the deck');
    const levelPoints=samples.map(v=>({...local(p,v),h:(v.h-p.datum)*p.gain}));
    const foundation={id:recipe.id+'_abutment',...at,...spec,height:(end.h-p.datum)*p.gain,afterHydro:true,fillWater:false,levelPoints};
    const step=.5,countX=Math.ceil((spec.halfX+spec.blend)*2/step),countZ=Math.ceil((spec.halfZ+spec.blend)*2/step);let maxEarthwork=0;
    for(let x=0;x<=countX;x++)for(let z=0;z<=countZ;z++){
      const pos={x:at.x+(x/countX*2-1)*(spec.halfX+spec.blend),z:at.z+(z/countZ*2-1)*(spec.halfZ+spec.blend)},d=surface.foundationDistance(foundation,pos.x,pos.z);
      if(d>=spec.blend)continue;
      assert(Math.abs(pos.x)<=p.width/2+1e-8&&Math.abs(pos.z)<=p.depth/2+1e-8,'Abutment shoulder leaves the true bank owner');
      const ground=surface.groundHeight(p,field,pos.x,pos.z),level=surface.bridgeHeight({points:levelPoints,height:foundation.height},pos.x,pos.z);
      if(d===0)assert(!surface.isWaterAt(p,pos.x,pos.z,.05,field),'Solved crossing abutment core is wet');
      maxEarthwork=Math.max(maxEarthwork,Math.abs(level-ground)*(1-surface.smooth(0,spec.blend,d)));
    }
    assert(maxEarthwork<=8+1e-6,'Solved crossing abutment exceeds actual cut/fill budget');
    return {zoneId:p.zoneId,foundation,maxEarthwork};
  });
  const additionalFoundations=drySupport?.additionalFoundations||[];
  for(const p of owners){
    const owned=[...abutments,...additionalFoundations].filter(r=>r.zoneId===p.zoneId);
    const proposed={...p,foundations:[...p.foundations,...owned.map(r=>r.foundation)].sort((a,b)=>(a.worldKey||p.zoneId+'_'+a.id).localeCompare(b.worldKey||p.zoneId+'_'+b.id))};
    for(const row of abutments.filter(r=>r.zoneId===p.zoneId))checkAbutmentContact(proposed,field,row.foundation);
    checkProtectedFootings(p,proposed,field,footingSourcePolicy);
  }
  return {samples,abutments,additionalFoundations,report:{schema:SCHEMA,stations:samples.length,peakGrade,peakGradeRate,wetSamples,minWaterClearance:Number.isFinite(minWaterClearance)?minWaterClearance:null,ribbonWater:ribbonWater.map(({violations,...r})=>({...r,violations:violations.length})),abutments:abutments.map(v=>({zoneId:v.zoneId,maxEarthwork:v.maxEarthwork})),drySupport:drySupport?.reports,nativeMovement:false}};
}
function validateSolvedCrossingComposition(profiles,field,sourceProfiles,solved,footingSourcePolicy){
  for(const value of solved)for(const row of value.abutments){
    const p=profiles.find(p=>p.zoneId===row.zoneId);checkAbutmentContact(p,field,row.foundation);
  }
  const ids=new Set(solved.flatMap(value=>[...value.abutments,...value.additionalFoundations].map(row=>row.foundation.id)));
  for(const p of profiles){
    const added=f=>ids.has(f.id)||[...ids].some(id=>String(f.worldKey||'').endsWith('_'+id));
    if(!p.foundations.some(added))continue;
    // Ordinary crossings also run in this batch. Compare their unchanged
    // final supports with/without only these new bounded abutments.
    const before={...p,foundations:p.foundations.filter(f=>!added(f))};checkProtectedFootings(before,p,field,footingSourcePolicy);
  }
}
module.exports={createFootingSourcePolicy,SCHEMA,solvedCrossingSource,buildSolvedCrossing,validateSolvedCrossingComposition};
