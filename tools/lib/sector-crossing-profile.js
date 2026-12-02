'use strict';
const assert=require('node:assert/strict');
const {digest,frame,staticSource}=require('./sector-authored-road-bypass');
const surface=require('../../src/server/sector-surface');
const local=(p,w)=>({x:(w.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-w.y)/20*p.depth});
function crossingProfileSource(recipe,{profiles,field,axisA,axisB,sourceSamples,landingAlongMap,landingHalfMap}) {
  const owners=[recipe.a,recipe.b].map(id=>{const p=profiles.find(p=>p.zoneId===id);assert(p,'Missing crossing owner '+id);return p;});
  return {fieldSHA256:digest(field),owners:owners.map(p=>({zone:p.zoneId,frame:frame(p),profileSHA256:digest(p),kernelSHA256:digest(staticSource(p,field).kernel)})),axisA,axisB,halfWidthMap:recipe.halfWidthMap,landingAlongMap,landingHalfMap,
    ends:owners.map((p,i)=>{const w=i?axisB:axisA,v=local(p,w);return {zone:p.zoneId,groundWorldH:p.datum+surface.groundHeight(p,field,v.x,v.z)/p.gain,sourceWorldH:sourceSamples[i?sourceSamples.length-1:0].h};})};
}
// Applied after the ordinary producer has checked its authored true banks.
// The guarded analytic curve replaces all stations, never just their heights.
function buildCrossingDeckProfile(recipe,context) {
  if(recipe.deckProfile===undefined)return null;
  const typed=recipe.deckProfile;
  if(typed.schema==='roa.authoredDamCrestPolyline.v1')return require('./sector-authored-dam-crest').buildAuthoredDamCrestProfile(recipe,context);
  assert.equal(typed.schema,'roa.crossingDeckProfile.v1','Unknown crossing profile');
  assert.equal(digest(crossingProfileSource(recipe,context)),digest(typed.source),'Stale crossing field, bank, frame, axis or structural source');
  const {profiles,field,axisA:a,axisB:b,landingAlongMap:seam,landingHalfMap:half}=context;
  const owners=[recipe.a,recipe.b].map(id=>profiles.find(p=>p.zoneId===id));
  const distance=Math.hypot(b.x-a.x,b.y-a.y),T=typed.transitionMetres;
  assert(Number.isFinite(T)&&T>0&&Number.isFinite(typed.flatWorldH),'Invalid crossing vertical design');
  assert(Number.isFinite(typed.maxGradeRate)&&typed.maxGradeRate>0&&typed.maxGradeRate<=.18/8.1,'Invalid reviewed crossing grade rate');
  assert(seam>half&&seam+half<distance,'Missing bounded crossing landing');
  const ends=typed.source.ends.map(v=>v.groundWorldH),flat=typed.flatWorldH;
  for(let i=0;i<2;i++)assert(Math.abs(ends[i]-typed.source.ends[i].sourceWorldH)<1e-9,'Original producer did not preserve actual dry bank');
  const spans=[seam-half,distance-seam-half],runs=spans.map((v,i)=>v/20*owners[i].width),deltas=[(flat-ends[0])*owners[0].gain,(ends[1]-flat)*owners[1].gain];
  const peaks=deltas.map((v,i)=>Math.abs(v)<1e-12?0:v/(runs[i]-T));
  for(let i=0;i<2;i++){
    const limit=typed.maxGradeByZone?.[owners[i].zoneId];
    assert(Number.isFinite(limit)&&limit>0&&limit<=.18,'Invalid reviewed crossing grade');
    assert(peaks[i]===0||runs[i]>=2*T,'Insufficient run for bank tangent transitions');
    assert(Math.abs(peaks[i])<=limit+1e-9,'Crossing grade exceeds design');
    assert(Math.abs(peaks[i])/T<=typed.maxGradeRate+1e-9,'Crossing grade rate exceeds design');
  }
  const rise=(x,L,delta,g)=>Math.abs(delta)<1e-12?0:x<T?g*x*x/(2*T):x>L-T?delta-g*(L-x)**2/(2*T):g*(x-T/2);
  const height=along=>along<spans[0]?ends[0]+rise(along/20*owners[0].width,runs[0],deltas[0],peaks[0])/owners[0].gain:along>seam+half?flat+rise((along-seam-half)/20*owners[1].width,runs[1],deltas[1],peaks[1])/owners[1].gain:flat;
  const maxWidth=Math.max(...owners.map(p=>p.width)),count=Math.ceil(distance/20*maxWidth/.25),stations=[0,distance,seam-half,seam,seam+half];
  for(let i=0;i<=count;i++)stations.push(distance*i/count);
  for(const v of [T/owners[0].width*20,spans[0]-T/owners[0].width*20,seam+half+T/owners[1].width*20,distance-T/owners[1].width*20])if(v>0&&v<distance)stations.push(v);
  const sorted=stations.sort((x,y)=>x-y).filter((v,i,all)=>!i||v-all[i-1]>1e-10);
  const normal={x:-(b.y-a.y)/distance,y:(b.x-a.x)/distance};let wetSamples=0,minWaterClearance=Infinity;
  const samples=sorted.map(along=>{
    const w={x:a.x+(b.x-a.x)*along/distance,y:a.y+(b.y-a.y)*along/distance,h:height(along)};
    const n=Math.ceil(recipe.halfWidthMap*2/20*maxWidth/.25);
    for(let j=0;j<=n;j++){
      const side=-recipe.halfWidthMap+2*recipe.halfWidthMap*j/n,point={x:w.x+normal.x*side,y:w.y+normal.y*side};
      const actualOwners=owners.filter(p=>point.x>=p.mapMinX-1e-8&&point.x<=p.mapMinX+20+1e-8&&point.y>=p.mapMinY-1e-8&&point.y<=p.mapMinY+20+1e-8);
      assert(actualOwners.length,'Full width crossing leaves guarded owners');
      for(const p of actualOwners){
        const {x,z}=local(p,point),water=surface.waterAt(p,x,z);
        if((water.inside||water.distance<=1e-5)&&surface.groundHeight(p,field,x,z,false,water)<water.height+.02*p.gain/160){
          wetSamples++;const clearance=(w.h-p.datum)*p.gain-water.height;minWaterClearance=Math.min(minWaterClearance,clearance);assert(clearance>=1-1e-6,'Typed crossing intersects actual full width water clearance');
        }
      }
    }
    return w;
  });
  return {samples,report:{schema:typed.schema,stations:samples.length,peakGradeByZone:Object.fromEntries(owners.map((p,i)=>[p.zoneId,Math.abs(peaks[i])])),maxGradeRate:Math.max(...peaks.map(v=>Math.abs(v)/T)),bankDerivative:[0,0],landingDerivative:0,wetSamples,minWaterClearance:Number.isFinite(minWaterClearance)?minWaterClearance:null,nativeMovement:false}};
}
module.exports={crossingProfileSource,buildCrossingDeckProfile};
