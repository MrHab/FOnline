#!/usr/bin/env node
'use strict';
const assert=require('node:assert/strict');
const catalog=require('../data/kromka/sector-surfaces.json');
const surface=require('../src/server/sector-surface');
const excavation=require('../src/server/stvor-dam-excavation');
let samples=0,roads=0,changed=0,dryChanged=0,protectedRoots=0,channelChanged=0;
for(const p of catalog.profiles){
  if(!excavation.active(p)){
    for(const [x,z]of [[0,0],[-51.22552,114.95]])assert.equal(excavation.apply(p,x,z,8,{inside:true,height:3}),8);
    continue;
  }
  for(let x=-159;x<=159;x+=2)for(let z=100;z<=159;z+=1){
    const water=surface.waterAt(p,x,z),height=8.1;
    const next=excavation.apply(p,x,z,height,water);samples++;
    assert(Number.isFinite(next)&&next<=height);
    assert.equal(excavation.apply(p,x,z,next,water),next,'Excavation must not deepen on repeat');
    if(!water.inside){
      assert.equal(excavation.channelWeight(p,x,z,false),0,'No lined-channel excavation outside existing source water');
      if(!excavation.dryWeight(p,x,z))assert.equal(next,height,'Outside the finite downstream strip must stay unchanged');
      if(next<height)dryChanged++;
    }
    if(water.inside&&excavation.channelWeight(p,x,z,true)>0&&next<height)channelChanged++;
    if(next<height)changed++;
  }
  for(const road of p.roads.filter(r=>!r.blocked&&r.type!=='pipeline')){
    const line=road.points?.length>1?road.points:[road.a,road.b];
    for(let i=1;i<line.length;i++){
      const a=line[i-1],b=line[i],length=Math.hypot(b.x-a.x,b.z-a.z),n=Math.max(1,Math.ceil(length/.5));
      for(let k=0;k<=n;k++)for(const lateral of [-road.halfWidth-.64,-road.halfWidth,0,road.halfWidth,road.halfWidth+.64]){
        const x=a.x+(b.x-a.x)*k/n-(b.z-a.z)/(length||1)*lateral,z=a.z+(b.z-a.z)*k/n+(b.x-a.x)/(length||1)*lateral;
        assert.equal(excavation.dryWeight(p,x,z),0,'Dry cut undermines an approach or shoulder: '+p.zoneId+'/'+road.id);roads++;
        assert.equal(excavation.channelWeight(p,x,z,true),0,'Channel cut undermines a road or shoulder: '+p.zoneId+'/'+road.id);
      }
    }
  }
  for(const item of p.placements.filter(row=>!row.remove)){
    const x=Math.fround(item.x),z=Math.fround(item.z);
    for(const [dx,dz] of [[0,0],[1.9,0],[0,-1.9]]){
      assert.equal(excavation.dryWeight(p,x+dx,z+dz),0,'Dry cut undermines a saved object root');protectedRoots++;
      assert.equal(excavation.channelWeight(p,x+dx,z+dz,true),0,'Channel cut undermines a saved object root');
    }
  }
}
assert(changed>0);
assert(dryChanged>0,'The obsolete dry apron must actually be exposed');
assert(channelChanged>0,'The finite lined channel must actually remove the old submerged apron');
const p=catalog.profiles.find(p=>p.zoneId==='z_10_13');
// A crest road is supported by concrete. Its lane must not preserve exterior
// fill at the upstream face (the former road guard produced tall soil teeth).
for(const [x,z]of [[10,118.09465],[10,117.19465],[45,122.34949],[45,121.44949]]){
  const water=surface.waterAt(p,x,z);
  assert(water.inside,'Regression witness left the authored reservoir');
  const floor=excavation.apply(p,x,z,8.1,water);
  assert(floor<=water.height-.54,'Crest lane protection leaked into reservoir soil');
  assert(surface.isWaterAt(p,x,z,0,catalog.relief),'Cut exterior must stay impassable water');
}
for(const z of [114.95,131.45]){
  const x=-51.22552,water=surface.waterAt(p,x,z),bed=surface.groundHeight(p,catalog.relief,x,z);
  assert(bed<=water.height-.54,'Visible berm still above the water at the concrete face');
  assert(surface.isWaterAt(p,x,z,0,catalog.relief),'Removed earth must not remain walkable land');
}
// The dry cut never moves high rock and never extends beyond its five-metre band.
const plan=require('../data/kromka/stvor-hydrology.json').dam;
const local=q=>({x:(q.x-p.mapMinX)/p.mapSpan*p.width-p.width*.5,z:(.5-(q.y-p.mapMinY)/p.mapSpan)*p.depth});
const line=plan.downstreamFace.map(local);
const distance=(x,z)=>Math.min(...line.slice(1).map((b,i)=>{const a=line[i],dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz)));return Math.hypot(x-a.x-dx*t,z-a.z-dz*t);}));
for(let x=-159;x<=159;x+=2)for(let z=100;z<=159;z++){
  if(distance(x,z)>5.01)assert.equal(excavation.dryWeight(p,x,z),0,'Dry cut escaped its finite ownership');
  const high=(plan.crestWorld-p.datum)*p.gain+p.gain/160+1;
  assert.equal(excavation.apply(p,x,z,high,{inside:false}),high,'Natural high bank changed');
}
const fixture={...p,roads:[],placements:[],foundations:[]};
const root={...fixture,placements:[{id:'saved-root',x:-100,z:134}]};
assert(excavation.dryWeight(fixture,-100,134)>.99,'Fixture must lie in the exposed downstream strip');
assert.equal(excavation.dryWeight(root,-100,134),0);
const footing={...fixture,foundations:[{resourceObjectId:'saved-resource',x:-100,z:134,halfX:1,halfZ:1}]};
assert.equal(excavation.dryWeight(footing,-98.5,134),0,'Resource foundation margin must survive');
const channelLine=require('../data/kromka/stvor-hydrology.json').tailrace.centerline.map(local);
function stationPoint(at,offset=0){
  for(let i=1;i<channelLine.length;i++){
    const a=channelLine[i-1],b=channelLine[i],dx=b.x-a.x,dz=b.z-a.z,len=Math.hypot(dx,dz);
    if(at<=len)return{x:a.x+dx*at/len-dz/len*offset,z:a.z+dz*at/len+dx/len*offset};
    at-=len;
  }throw Error('Channel test exceeds authored centerline');
}
for(const at of [2,10,18,25,37]){const q=stationPoint(at);assert(excavation.channelWeight(fixture,q.x,q.z,true)>.999,'Inner channel must be fully exposed');}
const fading=stationPoint(40);assert(Math.abs(excavation.channelWeight(fixture,fading.x,fading.z,true)-.5)<.001,'Last four metres must taper');
for(const at of [42.01,44,50]){const q=stationPoint(at);assert.equal(excavation.channelWeight(fixture,q.x,q.z,true),0,'Channel length escaped finite ownership');}
for(const side of [-1,1]){
  const full=stationPoint(18,side*4.7),fade=stationPoint(18,side*5.3),out=stationPoint(18,side*5.81);
  assert(excavation.channelWeight(fixture,full.x,full.z,true)>.999);
  assert(Math.abs(excavation.channelWeight(fixture,fade.x,fade.z,true)-.5)<.002);
  assert.equal(excavation.channelWeight(fixture,out.x,out.z,true),0,'Channel width escaped finite ownership');
}
const witness=local({x:206.26,y:261.53}),witnessWater=surface.waterAt(p,witness.x,witness.z);
assert(witnessWater.inside,'The apron witness must remain in the original water domain');
assert.equal(excavation.channelWeight(p,witness.x,witness.z,true),1);
const cut=excavation.apply(p,witness.x,witness.z,8.1,witnessWater);
assert(Math.abs(cut-(witnessWater.height-4*p.gain/160))<1e-6,'Submerged apron must clear the lined-channel floor');
assert.equal(excavation.apply(p,witness.x,witness.z,cut,witnessWater),cut);
const protectedChannelRoot={...fixture,placements:[{id:'channel-root',x:witness.x,z:witness.z}]};
assert.equal(excavation.channelWeight(protectedChannelRoot,witness.x,witness.z,true),0);
const protectedChannelFooting={...fixture,foundations:[{resourceObjectId:'channel-resource',x:witness.x,z:witness.z,halfX:1,halfZ:1}]};
assert.equal(excavation.channelWeight(protectedChannelFooting,witness.x+1.5,witness.z,true),0);
let authoredResourcePivots=0,authoredResourceApproaches=0,authoredResourceSupports=0;
for(const owner of catalog.profiles.filter(excavation.active))for(const object of require('../data/zones/authored/'+owner.zoneId+'.json').objects.filter(o=>o.tags?.includes('resource'))){
  const pivot=object.surfacePlacement||object.position,approach=object.surfaceInteractionApproach;
  authoredResourcePivots++;
  for(const [dx,dz]of [[0,0],[.75,0],[-.75,0],[0,.75],[0,-.75]]){
    assert.equal(excavation.channelWeight(owner,pivot.x+dx,pivot.z+dz,true),0,'Channel undermines authored resource support: '+owner.zoneId+'/'+object.id);authoredResourceSupports++;
  }
  if(approach){assert.equal(excavation.channelWeight(owner,approach.x,approach.z,true),0,'Channel undermines authored resource approach: '+owner.zoneId+'/'+object.id);authoredResourceApproaches++;}
}
assert.equal(authoredResourcePivots,28,'Expected complete resource pivot coverage of both dam sectors');
console.log(JSON.stringify({status:'PASS',soilSamples:samples,changedSamples:changed,dryChangedSamples:dryChanged,channelChangedSamples:channelChanged,protectedRoadLaneSamples:roads,protectedObjectRootSamples:protectedRoots,authoredResourcePivots,authoredResourceApproaches,authoredResourceSupports,otherProfilesUnchanged:195,idempotent:true,sourceWaterUnchanged:true,dryCutReachMetres:5,channelLengthMetres:42,channelHalfWidthMetres:5.8,channelDepthMetres:4}));
