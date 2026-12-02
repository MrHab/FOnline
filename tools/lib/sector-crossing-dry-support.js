'use strict';
const assert=require('node:assert/strict');
const surface=require('../../src/server/sector-surface');
const {digest,frame}=require('./sector-authored-road-bypass');
const finite=v=>Number.isFinite(v);
const local=(p,w)=>({x:(w.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-w.y)/20*p.depth,h:(w.h-p.datum)*p.gain});
function keys(value,expected,label){assert(value&&typeof value==='object'&&!Array.isArray(value),label);assert.equal(Object.keys(value).sort().join(','),expected.slice().sort().join(','),label+' fields');}
function cutPolygon(polygon,limit,axis,sign){const out=[];if(!polygon.length)return out;let a=polygon.at(-1),da=limit-sign*a[axis];for(const b of polygon){const db=limit-sign*b[axis];if((da>=0)!==(db>=0)){const t=da/(da-db);out.push({x:a.x+(b.x-a.x)*t,z:a.z+(b.z-a.z)*t});}if(db>=0)out.push(b);a=b;da=db;}return out;}
function strip(points,width,p){const left=[],right=[];for(let i=0;i<points.length;i++){const before=points[Math.max(0,i-1)],v=points[i],after=points[Math.min(points.length-1,i+1)];let ax=v.x-before.x,az=v.z-before.z,bx=after.x-v.x,bz=after.z-v.z;if(i===0){ax=bx;az=bz;}if(i===points.length-1){bx=ax;bz=az;}const al=Math.hypot(ax,az),bl=Math.hypot(bx,bz);assert(al>0&&bl>0,'Repeated dry cut station');const na={x:-az/al,z:ax/al},nb={x:-bz/bl,z:bx/bl},length=Math.hypot(na.x+nb.x,na.z+nb.z);assert(length>1e-6,'Reversed dry cut axis');const nx=(na.x+nb.x)/length,nz=(na.z+nb.z)/length,cos=nx*na.x+nz*na.z;assert(cos>.5,'Dry cut corner requires redesign');left.push({x:v.x+nx*width/cos,z:v.z+nz*width/cos});right.push({x:v.x-nx*width/cos,z:v.z-nz*width/cos});}let polygon=left.concat(right.reverse());for(const [axis,limit]of[['x',p.width/2],['z',p.depth/2]])for(const sign of[-1,1])polygon=cutPolygon(polygon,limit,axis,sign);assert(polygon.length>=3,'Empty dry cut owner');return polygon;}
function sampleFootprint(p,f,visit){const shape=f.points?.length?f.points:[{x:f.x-f.halfX,z:f.z-f.halfZ},{x:f.x+f.halfX,z:f.z+f.halfZ}],minX=Math.max(-p.width/2,Math.min(...shape.map(v=>v.x))-f.blend),maxX=Math.min(p.width/2,Math.max(...shape.map(v=>v.x))+f.blend),minZ=Math.max(-p.depth/2,Math.min(...shape.map(v=>v.z))-f.blend),maxZ=Math.min(p.depth/2,Math.max(...shape.map(v=>v.z))+f.blend),nx=Math.max(1,Math.ceil((maxX-minX)/.25)),nz=Math.max(1,Math.ceil((maxZ-minZ)/.25));assert(nx*nz<=1000000,'Unbounded dry support sampling');for(let i=0;i<=nx;i++)for(let j=0;j<=nz;j++){const x=minX+(maxX-minX)*i/nx,z=minZ+(maxZ-minZ)*j/nz,d=surface.foundationDistance(f,x,z);if(d<=f.blend+1e-8)visit(x,z,d);}}
function sourceGuard(recipe,sourceProfiles,field){return{schema:'roa.solvedCrossingSource.v1',fieldSHA256:digest(field),owners:[recipe.a,recipe.b].map(id=>{const p=sourceProfiles.find(p=>p.zoneId===id);assert(p,'Missing dry support owner '+id);return{zoneId:id,frame:frame(p),profileSHA256:digest(p)};})};}

// Actual completed current producer signatures, never inferred from an ID or
// author-supplied flag. Set entries survive harmless structuredClone steps.
const completedFormationSignatures=new Set();
const formationKeys=["solvedCrossingDryFormation","crossingFormationRole","crossingOwnerZoneId","crossingFormationSourceSHA256","crossingFormationRecipeSHA256","crossingFormationGeometrySHA256"];
const geometryKeys=['id','x','z','halfX','halfZ','blend','height','shape','afterRoads','fillWater','cutOnly','points','levelPoints'];
const formationGeometry=f=>Object.fromEntries(geometryKeys.filter(k=>f[k]!==undefined).map(k=>[k,f[k]]));
const formationIdentity=(p,f)=>digest({frame:frame(p),foundation:f});
function stampFormation(f,role,recipe,guard,owner){
 Object.assign(f,{solvedCrossingDryFormation:true,crossingId:recipe.id,crossingFormationRole:role,crossingOwnerZoneId:owner.zoneId,crossingFormationSourceSHA256:digest(guard),crossingFormationRecipeSHA256:digest(recipe),crossingFormationGeometrySHA256:digest(formationGeometry(f))});return f;
}
function projectedFormation(owner,f,target){
 if(owner===target)return f;
 const at=v=>{const w=surface.mapPoint(owner,v.x,v.z);return{x:(w.x-target.mapMinX-10)/20*target.width,z:(target.mapMinY+10-w.y)/20*target.depth};};
 const out={worldKey:f.worldKey,foreign:true,...at(f),halfX:f.halfX/owner.width*target.width,halfZ:f.halfZ/owner.depth*target.depth,blend:f.blend/owner.width*target.width,height:(owner.datum+f.height/owner.gain-target.datum)*target.gain,shape:f.shape};
 for(const key of ['afterHydro','afterRoads','fillWater','cutOnly',...formationKeys,'crossingId'])if(f[key]!==undefined)out[key]=f[key];
 if(f.points)out.points=f.points.map(at);if(f.levelPoints)out.levelPoints=f.levelPoints.map(v=>({...at(v),h:(owner.datum+v.h/owner.gain-target.datum)*target.gain}));return out;
}
function sealSolvedCrossingFormations(profiles,solvedBatch){
 const pending=[];for(const product of solvedBatch)for(const row of [...product.abutments,...product.additionalFoundations]){
  const owner=profiles.find(p=>p.zoneId===row.zoneId),raw=row.foundation;if(!raw.solvedCrossingDryFormation)continue;
  assert.equal(raw.crossingOwnerZoneId,owner.zoneId);assert.equal(raw.crossingFormationGeometrySHA256,digest(formationGeometry(raw)),'Actual solved formation geometry changed before commit');
  for(const p of profiles)for(const f of p.foundations.filter(f=>f.worldKey===raw.worldKey)){
   assert.equal(digest(f),digest(projectedFormation(owner,raw,p)),'Solved formation projection/metadata changed');pending.push(formationIdentity(p,f));
  }
 }for(const value of pending)completedFormationSignatures.add(value);return pending.length;
}
function assertSolvedCrossingFormation(profile,foundation){
 assert.equal(foundation.solvedCrossingDryFormation,true);assert(['bearing-seat','dry-span-cut'].includes(foundation.crossingFormationRole),'Unknown solved formation role');
 assert(foundation.afterRoads===true&&!foundation.nativePadSupport&&!foundation.nativeRoot&&!foundation.assemblyRoots?.length,'Solved formation cannot relabel native support');
 for(const key of ['crossingId','crossingOwnerZoneId'])assert(typeof foundation[key]==='string'&&foundation[key],'Missing solved formation identity');
 for(const key of ['crossingFormationSourceSHA256','crossingFormationRecipeSHA256','crossingFormationGeometrySHA256'])assert(/^[a-f0-9]{64}$/.test(foundation[key]),'Missing solved formation source binding');
 assert(completedFormationSignatures.has(formationIdentity(profile,foundation)),'No successful actual solved-crossing producer/composition witness');return true;
}

function buildSolvedDrySupport(recipe,{sourceProfiles,field,samples}){
 const design=recipe.deckProfile,policy=design?.drySupport;
 if(policy===undefined){assert(design?.dryCut===undefined,'Dry cut needs an explicit dry support policy');return null;}
 assert.equal(design.schema,'roa.solvedCrossingPolyline.v1');assert.equal(recipe.style,'metalService');
 keys(policy,['schema','source','underDeckCoverCommonH','deckSoffitCommonH','maxSourceEarthworkMetres','sourceMustBeActuallyDry'],'Invalid dry support policy');
 assert.equal(policy.schema,'roa.solvedCrossingDrySupport.v1');assert.equal(policy.sourceMustBeActuallyDry,true);
 assert.equal(policy.underDeckCoverCommonH,.02/160);assert.equal(policy.deckSoffitCommonH,.12/160);assert.equal(policy.maxSourceEarthworkMetres,8);
 const guard=sourceGuard(recipe,sourceProfiles,field);assert.equal(digest(policy.source),digest(guard),'Stale dry support source');assert.equal(digest(design.source),digest(guard),'Dry support/crossing source disagreement');
 assert(Array.isArray(samples)&&samples.length>=3&&samples.every(v=>v&&['x','y','h'].every(k=>finite(v[k]))),'Invalid dry support deck samples');
 assert(Array.isArray(design.points)&&design.points.length>=3,'Missing dry support designed axis');
 for(const v of samples){let best=Infinity,h=0;for(let i=1;i<design.points.length;i++){const a=design.points[i-1],b=design.points[i],sample=surface.segmentDistance(v.x,v.y,{x:a.x,z:a.y},{x:b.x,z:b.y});if(sample.distance<best){best=sample.distance;h=a.h+(b.h-a.h)*sample.t;}}assert(best<1e-7&&Math.abs(v.h-h)<1e-9,'Dry support samples differ from reviewed deck');}
 for(const [a,b]of[[samples[0],design.points[0]],[samples.at(-1),design.points.at(-1)]])assert(Math.hypot(a.x-b.x,a.y-b.y)<1e-8&&Math.abs(a.h-b.h)<1e-9,'Dry support changed true bank ends');
 assert.equal(Object.keys(design.abutmentsByZone||{}).sort().join(','),[recipe.a,recipe.b].sort().join(','),'Dry support owner mismatch');
 const abutments=[],additionalFoundations=[],reports=[],seats=new Map();
 for(const [i,zone]of[recipe.a,recipe.b].entries()){
  const p=sourceProfiles.find(p=>p.zoneId===zone);assert(p&&!p.hasGroundLattice&&!p.surfacePatches?.length,'Dry support requires actual unbaked pre-crossing substrate');
  assert(!(p.bridges||[]).some(b=>b.id===recipe.id)&&!(p.foundations||[]).some(f=>f.id===recipe.id+'_abutment'),'Dry support source includes its own previous crossing');
  const spec=design.abutmentsByZone[zone];keys(spec,['halfX','halfZ','blend','shape'],'Invalid dry support footprint');
  assert(['ellipse','rectangle'].includes(spec.shape)&&['halfX','halfZ','blend'].every(k=>finite(spec[k])&&spec[k]>0&&spec[k]<=12),'Unbounded dry support footprint');
  assert.equal(spec.blend,.25*p.width/160,'Dry support shoulder lost common map scale');
  assert(Math.min(spec.halfX,spec.halfZ)>=recipe.halfWidthMap*p.width/20,'Dry support is narrower than the deck');
  const levels=samples.map(v=>{const q=local(p,v);return{...q,h:q.h-(policy.deckSoffitCommonH+policy.underDeckCoverCommonH)*p.gain};}),at=local(p,i?samples.at(-1):samples[0]),foundation={id:recipe.id+'_abutment',x:at.x,z:at.z,...spec,height:levels[i?levels.length-1:0].h,afterRoads:true,fillWater:true,levelPoints:levels};
  assert(Math.abs(at.x)+spec.halfX+spec.blend<=p.width/2+1e-8&&Math.abs(at.z)+spec.halfZ+spec.blend<=p.depth/2+1e-8,'Dry support shoulder leaves its true bank owner');
  let count=0,wet=0,maxEarthwork=0;sampleFootprint(p,foundation,(x,z,d)=>{const h=surface.groundHeight(p,field,x,z,false,null,false),water=surface.waterAt(p,x,z),level=surface.bridgeHeight({points:levels,height:foundation.height},x,z);if((water.inside||water.distance<=1e-5)&&h<water.height+.02*p.gain/160)wet++;maxEarthwork=Math.max(maxEarthwork,Math.abs(h-level));count++;});
  assert.equal(wet,0,'Guarded dry support touches actual source water');assert(maxEarthwork<=8+1e-7,'Guarded dry support exceeds source cut/fill budget');
  stampFormation(foundation,'bearing-seat',recipe,guard,p);abutments.push({zoneId:zone,foundation,maxEarthwork});seats.set(zone,{p,levels});reports.push({kind:'guarded-actually-dry-support',zoneId:zone,samples:count,actualSourceWetSamples:wet,maxEarthwork,soilSeatBelowDeckLocal:(policy.deckSoffitCommonH+policy.underDeckCoverCommonH)*p.gain});
 }
 const widths=abutments.map(v=>{const p=seats.get(v.zoneId).p;return{halfX:v.foundation.halfX/p.width,halfZ:v.foundation.halfZ/p.depth};});assert(Math.abs(widths[0].halfX-widths[1].halfX)<1e-10&&Math.abs(widths[0].halfZ-widths[1].halfZ)<1e-10,'Dry support core lost common map scale');
 if(design.dryCut!==undefined){const cut=design.dryCut;keys(cut,['schema','source','collarCommonMap','blendCommonMap','deckSoffitCommonH','underDeckCoverCommonH','maxSourceCutMetres'],'Invalid dry cut policy');assert.equal(cut.schema,'roa.solvedCrossingDryCut.v1');assert.equal(digest(cut.source),digest(guard),'Stale dry cut source');assert.equal(cut.collarCommonMap,.25/8);assert.equal(cut.blendCommonMap,.25/8);assert.equal(cut.deckSoffitCommonH,policy.deckSoffitCommonH);assert.equal(cut.underDeckCoverCommonH,policy.underDeckCoverCommonH);assert.equal(cut.maxSourceCutMetres,8);
  for(const zone of[recipe.a,recipe.b]){const{p,levels}=seats.get(zone),axis=samples.map(v=>local(p,v)),points=strip(axis,(recipe.halfWidthMap+cut.collarCommonMap)*p.width/20,p),minX=Math.min(...points.map(v=>v.x)),maxX=Math.max(...points.map(v=>v.x)),minZ=Math.min(...points.map(v=>v.z)),maxZ=Math.max(...points.map(v=>v.z)),foundation={id:recipe.id+'_drycut',shape:'polygon',points,x:(minX+maxX)/2,z:(minZ+maxZ)/2,halfX:(maxX-minX)/2,halfZ:(maxZ-minZ)/2,blend:cut.blendCommonMap*p.width/20,height:levels[0].h,levelPoints:levels,afterRoads:true,cutOnly:true,fillWater:false};
   let count=0,changedDry=0,sourceWet=0,maxCut=0,maxWetCut=0;sampleFootprint(p,foundation,(x,z,d)=>{const h=surface.groundHeight(p,field,x,z,false,null,false),water=surface.waterAt(p,x,z),level=surface.bridgeHeight({points:levels,height:foundation.height},x,z),amount=Math.max(0,h-level)*(1-surface.smooth(0,foundation.blend,d)),wet=(water.inside||water.distance<=1e-5)&&h<water.height+.02*p.gain/160;count++;maxCut=Math.max(maxCut,amount);if(wet){sourceWet++;maxWetCut=Math.max(maxWetCut,amount);}else if(amount>1e-7)changedDry++;});
   assert(maxCut<=8+1e-7,'Dry span cut exceeds source budget');assert(maxWetCut<=1e-7,'Dry span cut changes an actual wet bed');stampFormation(foundation,'dry-span-cut',recipe,guard,p);additionalFoundations.push({zoneId:zone,foundation});reports.push({kind:'dry-span-cut',zoneId:zone,samples:count,changedDrySamples:changedDry,sourceWetSamples:sourceWet,maxCut,maxWetCut});
  }
 }
 return{abutments,additionalFoundations,reports};
}
module.exports={buildSolvedDrySupport,sealSolvedCrossingFormations,assertSolvedCrossingFormation,formationKeys};
