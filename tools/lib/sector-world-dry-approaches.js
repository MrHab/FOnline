'use strict';
// Authored intent is not a reusable historical acceptance receipt. The live
// builder mints its exact profile guard only after this independent closure
// agrees, then rebuilds and measures the complete candidate atomically.
const assert=require('node:assert/strict');
const P=require('./sector-dry-approach-pavement');
const S=require('../../src/server/sector-surface');
const C=require('./city-road-layouts');
const O=require('./sector-obstacles');
const {digest,frame}=require('./sector-authored-road-bypass');
const {createLocationCollision}=require('../../src/server/location-collision');
const collision=createLocationCollision({tile:2});
const SCHEMA='roa.worldDryApproachIntent.v1';
// A late structural product is admitted only by this successful constructor.
// Serialized labels and a matching recipe alone cannot create this witness.
const constructionWitnesses=new WeakMap();
const strictContactOverride=Symbol('actual-verified-P-source-contact');
function validatedPavementAnchor(profile,key,document){
 const witness=constructionWitnesses.get(profile)?.get(key);assert(witness,'No successful current pavement constructor witness '+key);
 assert.equal(witness.documentSHA256,digest(document),'Pavement document changed after construction');
 const kind=key.startsWith('foundation:')?'foundation':'deck',id=key.slice(kind.length+1),rows=kind==='foundation'?(profile.foundations||[]).filter(f=>(f.worldKey||(!f.foreign&&f.id?profile.zoneId+'_'+f.id:null))===id):(profile.bridges||[]).filter(b=>b.id===id);
 assert.equal(rows.length,1,'Missing/duplicate actual pavement product '+key);assert.equal(digest(rows[0]),witness.fullProductSHA256,'Current pavement product changed after construction');return structuredClone(witness);
}
function sealConstructionWitnesses(profiles,candidate,document,products){
 const result=new Map();for(const profile of profiles){const actual=candidate.find(p=>p.zoneId===profile.zoneId),rows=new Map();for(const product of products){
  const source={documentSHA256:digest(document),ownerZone:product.ownerZone,recipeId:product.id,componentId:product.componentId,constructorSourceSHA256:product.sourceSHA256};
  const key=product.ownerZone+'_'+product.id+'_subbase';for(const f of actual.foundations||[])if((f.worldKey||(!f.foreign&&f.id?actual.zoneId+'_'+f.id:null))===key){assert(!rows.has('foundation:'+key),'Duplicate constructed pavement foundation');rows.set('foundation:'+key,{...source,key:'foundation:'+key,fullProductSHA256:digest(f)});}
  if(actual.zoneId===product.ownerZone)for(const b of actual.bridges||[])if(b.id===product.id){assert(b.dryApproachPavement===true&&b.pavementSourceSHA256===product.sourceSHA256,'Constructed pavement identity changed');assert(!rows.has('deck:'+b.id));rows.set('deck:'+b.id,{...source,key:'deck:'+b.id,fullProductSHA256:digest(b)});}
 }result.set(profile,rows);}return result;
}
const numericKeys=['legacyDam','foundations','facilities','hydroCuts','waterVertices','waterIndices','waterEdges','naturalWaterIndexCount','roads','bridges','corridors','railInfrastructure','roadBankTreatments'];
const distance=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z);
const world=(p,v)=>({x:p.mapMinX+(v.x/p.width+.5)*p.mapSpan,y:p.mapMinY+(.5-v.z/p.depth)*p.mapSpan,h:p.datum+v.h/p.gain});
function local(p,w){return{x:((w.x-p.mapMinX)/p.mapSpan-.5)*p.width,z:(.5-(w.y-p.mapMinY)/p.mapSpan)*p.depth};}
function routeOf(p,id){const c=(p.corridors||[]).find(c=>c.id===id);assert(c&&c.points?.length>=2,'Missing actual compound road '+id);return c;}
function closureProfiles(profiles,component){
 const worlds=component.roads.flatMap(r=>{const p=profiles.find(p=>p.zoneId===r.zoneId);assert(p);return routeOf(p,r.id).points.map(v=>world(p,v));});
 assert(worlds.length);const bounds={minX:Math.min(...worlds.map(v=>v.x))-1,minY:Math.min(...worlds.map(v=>v.y))-1,maxX:Math.max(...worlds.map(v=>v.x))+1,maxY:Math.max(...worlds.map(v=>v.y))+1};
 // One canonical map unit beyond every full road is larger than all four
 // current measured hulls and the ten metre formation envelope. No owner is
 // silently dropped at a sector edge; explicit coverage is checked below.
 return profiles.filter(p=>p.mapMinX<=bounds.maxX&&p.mapMinX+p.mapSpan>=bounds.minX&&p.mapMinY<=bounds.maxY&&p.mapMinY+p.mapSpan>=bounds.minY).sort((a,b)=>a.zoneId.localeCompare(b.zoneId));
}
function roadControls(profiles,component){const result=new Map();for(const r of component.roads){const p=profiles.find(p=>p.zoneId===r.zoneId),c=routeOf(p,r.id);if(!result.has(r.zoneId))result.set(r.zoneId,[]);result.get(r.zoneId).push({id:r.id,points:c.points.map(v=>world(p,v))});}return result;}
function actualClosure(profiles,field,component,context){
 assert.equal(typeof context.definitionOf,'function');assert.equal(context.vehicles?.length,4,'All four actual imported vehicle hulls required');assert(context.nativeBounds?.profiles);
 const closure=closureProfiles(profiles,component),zoneIds=closure.map(p=>p.zoneId);
 const profilesGeometry=closure.map(p=>({zoneId:p.zoneId,frame:frame(p),...Object.fromEntries(numericKeys.map(k=>[k,p[k]]))}));
 const crossings=component.crossingIds.map(id=>{const c=context.crossings.find(c=>c.id===id);assert(c?.deckProfile);return{id:c.id,a:c.a,b:c.b,style:c.style,halfWidthMap:c.halfWidthMap,deckProfile:c.deckProfile,drySupport:c.drySupport};});
 const definitions=closure.map(p=>({zoneId:p.zoneId,definition:context.definitionOf(p)}));
 for(const {zoneId,definition}of definitions)for(const row of definition.objects||[])if(row.entity?.kind==='npc'){
  const actor=(context.runtimeActors||[]).find(a=>a.zoneId===zoneId&&a.objectId===row.id);
  assert(actor&&actor.actualSourceObjectSHA256===digest(row),'Actual current runtime body/source binding required '+zoneId+'/'+row.id);
 }
 const bounds=closure.map(p=>{const b=context.nativeBounds.profiles.find(b=>b.locationId===p.locationId);assert(b,'Missing measured source bounds '+p.zoneId);return{zoneId:p.zoneId,bounds:b};});
 return{schema:'roa.worldDryApproachNumericClosure.v1',zoneIds,fieldSHA256:digest(field),profilesGeometrySHA256:digest(profilesGeometry),definitionsSHA256:digest(definitions),nativeBoundsSHA256:digest(bounds),crossingsSHA256:digest(crossings),roadControlsSHA256:digest([...roadControls(profiles,component)]),vehicleHullsSHA256:digest(context.vehicles),runtimeActorsSHA256:digest(context.runtimeActors||[]),benchGroupsSHA256:digest(component.benchGroups||[]),optionalRemovalsSHA256:digest(component.optionalRemovals||[]),policySHA256:digest(component.policy)};
}
function findAt(profiles,owner,x,z){const w=world(owner,{x,z,h:0}),p=profiles.find(q=>w.x>=q.mapMinX-1e-9&&w.x<=q.mapMinX+q.mapSpan+1e-9&&w.y>=q.mapMinY-1e-9&&w.y<=q.mapMinY+q.mapSpan+1e-9);assert(p,'Incomplete full hull neighbour profile');return{p,...local(p,w)};}
function blockerPoints(row){const points=[];for(const b of collision.locationObjectBlockers(row)){const hx=b.halfX||b.radius||0,hz=b.halfZ||b.radius||0,c=Math.cos(b.rotationY||0),s=Math.sin(b.rotationY||0);for(const x of[-hx,0,hx])for(const z of[-hz,0,hz])points.push({x:b.x+x*c-z*s,z:b.z+x*s+z*c});}return points;}
function contactReport(before,after,field,component,context){
 let samples=0,maxPavementDelta=0,maxNewBenchNativeBottom=0;const failures=[];
 const benches=new Set((component.benchGroups||[]).flatMap(g=>g.members.map(id=>g.zoneId+'/'+id))),removed=new Set((component.optionalRemovals||[]).map(r=>r.zoneId+'/'+r.id));
 for(const b of before){const a=after.find(p=>p.zoneId===b.zoneId);assert(a);const definition=context.definitionOf(a),native=context.nativeBounds.profiles.find(p=>p.locationId===a.locationId);assert(native);
  for(const row of definition.objects||[]){const key=a.zoneId+'/'+row.id;if(removed.has(key))continue;
   const actor=row.entity?.kind==='npc'&&row.urbanPlacement?.heightPolicy==='runtime-body-origin-on-final-support';if(actor)continue;
   const source=row.surfaceSourcePosition?{...row,position:row.surfaceSourcePosition}:row;
   for(const v of blockerPoints(source)){const delta=Math.abs(S.groundHeight(a,field,v.x,v.z,false)-S.groundHeight(b,field,v.x,v.z,false));samples++;maxPavementDelta=Math.max(maxPavementDelta,delta);if(delta>.04+1e-9&&failures.length<16)failures.push({zoneId:a.zoneId,id:row.id,kind:'actual-pavement-contact-delta',...v,delta});}
   if(benches.has(key)){const pos=source.position,bounds=native.objects.find(b=>b.id===row.id);assert(pos&&bounds&&Number.isFinite(bounds.minY),'Native bench requires actual measured AABB '+key);const root=S.groundHeight(a,field,pos.x,pos.z,false)+(pos.y||0);for(const dx of[-bounds.halfX,0,bounds.halfX])for(const dz of[-bounds.halfZ,0,bounds.halfZ]){const x=pos.x+bounds.centerX+dx,z=pos.z+bounds.centerZ+dz,error=Math.abs(root+bounds.minY-S.groundHeight(a,field,x,z,false));samples++;maxNewBenchNativeBottom=Math.max(maxNewBenchNativeBottom,error);if(error>.04+1e-9&&failures.length<16)failures.push({zoneId:a.zoneId,id:row.id,kind:'new-source-native-bottom',x,z,error});}}
  }
 }
 return{passed:!failures.length,samples,maxPavementDelta,maxNewBenchNativeBottom,failures,nativeAccepted:false,meaning:'Actual source collider samples and measured native AABB bottom design check; indexed native mesh replay remains required'};
}
function compoundReport(before,after,field,component,context){
 const closure=closureProfiles(after,component),closureIds=new Set(closure.map(p=>p.zoneId)),failures=[];let poses=0,hullSamples=0,supportSamples=0,maxGrade=0,maxDerivedRate=0,maxPavementEarthwork=0;
 const optional=new Set((component.optionalRemovals||[]).map(r=>r.zoneId+'/'+r.id));
 for(const p of closure){const definition=structuredClone(context.definitionOf(p));definition.objects=(definition.objects||[]).filter(r=>!optional.has(p.zoneId+'/'+r.id)).map(r=>r.surfaceSourcePosition?{...r,position:r.surfaceSourcePosition}:r);const actors=(context.runtimeActors||[]).filter(a=>a.zoneId===p.zoneId).map(({zoneId,...a})=>a);O.attachObstacles(p,definition,field,{prepared:true,additionalBlockers:actors});}
 for(const route of component.roads){const p=after.find(p=>p.zoneId===route.zoneId),points=routeOf(p,route.id).points;let previous=null,older=null;
  for(let i=0;i<points.length;i++){const point=points[i],a=points[Math.max(0,i-1)],b=points[Math.min(points.length-1,i+1)],pose={...point,yaw:Math.atan2(b.x-a.x,b.z-a.z)},co=Math.cos(pose.yaw),si=Math.sin(pose.yaw),supports=[];poses++;
   for(const vehicle of context.vehicles){assert(vehicle.hull);for(const v of C.hullSamples(pose,{...vehicle.hull,skin:.04,step:.25})){const at=findAt(after,p,v.x,v.z);assert(closureIds.has(at.p.zoneId),'Closure excludes actual hull neighbour');const water=S.waterAt(at.p,at.x,at.z),ground=S.groundHeight(at.p,field,at.x,at.z,true),blocked=O.blockedAt(at.p,at.x,at.z,.001),wet=(water.inside||water.distance<=1e-5)&&ground<water.height+.02*at.p.gain/160;hullSamples++;if((wet||blocked)&&failures.length<16)failures.push({route:route.id,station:i,zoneId:at.p.zoneId,x:at.x,z:at.z,wet,blocked});}
    for(const across of[-.5,0,.5])for(const along of[-.5,0,.5]){const h=vehicle.hull,dx=(h.offsetX||0)-(h.pivotX||0)+across*h.width,dz=(h.offsetZ||0)-(h.pivotZ||0)+along*h.length,v={x:point.x+dx*co+dz*si,z:point.z-dx*si+dz*co},at=findAt(after,p,v.x,v.z),height=(at.p.datum+S.groundHeight(at.p,field,at.x,at.z,true)/at.p.gain-p.datum)*p.gain;supports.push({...v,height});supportSamples++;}
   }
   if(previous)for(let n=0;n<supports.length;n++){const run=distance(supports[n],previous[n]);assert(run>1e-8);const grade=(supports[n].height-previous[n].height)/run;maxGrade=Math.max(maxGrade,Math.abs(grade));if(Math.abs(grade)>component.policy.maxGrade+1e-6&&failures.length<16)failures.push({route:route.id,station:i,track:n,kind:'compound-support-grade',grade});if(older){const oldRun=distance(previous[n],older[n]),oldGrade=(previous[n].height-older[n].height)/oldRun;maxDerivedRate=Math.max(maxDerivedRate,Math.abs(grade-oldGrade)/((run+oldRun)/2));}}
   older=previous;previous=supports;
  }
 }
 const contacts=context[strictContactOverride]||contactReport(closureProfiles(before,component),closure,field,component,context);
 for(const design of component.designs){const p=after.find(p=>p.zoneId===design.ownerZone),b=before.find(q=>q.zoneId===p.zoneId),product=p.foundations.find(f=>f.id===design.id+'_subbase');assert(b&&product);for(const v of product.points){const delta=Math.abs(S.groundHeight(p,field,v.x,v.z,false)-S.groundHeight(b,field,v.x,v.z,false));maxPavementEarthwork=Math.max(maxPavementEarthwork,delta);}}
 return{passed:failures.length===0&&contacts.passed&&maxPavementEarthwork<=8+1e-6,poses,hullSamples,supportSamples,maxGrade,maxDerivedRate,derivedRateIsDiagnostic:true,maxPavementEarthwork,contacts,failures,nativeAccepted:false,actualImportedWheelTraversalRequired:true};
}
// The live wrapper constructs this context from the current unbaked source.
// It is a source-only indexed core/halo context, not a historical native cache
// or a replacement for total-original earthwork and native body acceptance.
function currentIndexedSubbaseStage(profiles,field,component,context){
 if(!component.designs.some(d=>d.indexedSubbaseCore!==undefined))return null;
 assert.equal(context.phase,'afterRailAndFinalSoil','Indexed pavement requires its genuine late source phase');
 assert(!Object.hasOwn(context,'indexedSubbaseContext'),'The world wrapper constructs its own current indexed context');
 assert(context.urbanSupports?.schema==='roa.urbanSupports.v1'&&/^[a-f0-9]{64}$/.test(context.urbanSupports.sourceHash),'Actual current urban table is required for indexed pavement');
 assert.equal(context.nativeBounds?.schema,'roa.sectorVisualBounds.v1');
 assert(Array.isArray(profiles)&&profiles.length>0&&new Set(profiles.map(p=>p.zoneId)).size===profiles.length,'Missing/duplicate source owners');
 for(const p of profiles)assert(!p.hasGroundLattice&&!p.groundLattice&&!p.surfacePatches?.length,'Indexed pavement requires whole current unbaked source');
 for(const d of component.designs){const p=profiles.find(p=>p.zoneId===d.ownerZone);assert(p,'Missing indexed pavement owner');assert(!p.hasGroundLattice&&!p.groundLattice&&!p.surfacePatches?.length,'Indexed pavement requires genuine unbaked source');}
 const sourceProfilesSHA256=digest(profiles),fieldSHA256=digest(field),componentSHA256=digest(component);
 const actual=require('./sector-native-soil-context').createWholeNativeSoilContext({
  originalProfiles:structuredClone(profiles),sourceProfiles:profiles,field,surface:S,urbanSupports:context.urbanSupports,
  definitionOf:context.definitionOf,canonicalTRS:require('./sector-urban-supports').canonicalTRS,
  shareFoundations:require('./sector-engineering').shareFoundations,nativeCatalog:context.nativeBounds
 });
 return{context:actual,receipt:{schema:'roa.currentLatePavementIndexedSourceStage.v1',phase:context.phase,
  sourceProfilesSHA256,fieldSHA256,componentSHA256,urbanTableSourceHash:context.urbanSupports.sourceHash,
  urbanTableSHA256:digest(context.urbanSupports),nativeBoundsSourceHash:context.nativeBounds.sourceHash||null,nativeBoundsSHA256:digest(context.nativeBounds),
  currentSourceForIndexedCoreOnly:true,originalEarthworkBudgetRebased:false,totalOriginalEarthworkAccepted:false,nativeAccepted:false}};
}
function sourceStageDigest(profiles,field){return digest({profiles,relief:field});}
function sourceProvider(profiles,field,context,component){
 if(!Object.hasOwn(context,'sourceContactProvider'))return null;
 const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');let provider=context.sourceContactProvider;if(typeof provider==='function'){const input=structuredClone({profiles,relief:field,component}),before=digest(input);provider=provider(input);assert.equal(digest(input),before,'Strict P source provider factory mutated actual stage');}
 assert(provider&&typeof provider==='object'&&!Array.isArray(provider)&&typeof provider.validateProtectedContacts==='function'&&typeof provider.validateComposition==='function','Actual strict P source contact/compound provider required');const ref=provider.inventory;
 assert(ref&&path.isAbsolute(ref.file)&&/^[a-f0-9]{64}$/.test(ref.SHA256),'Actual strict P source inventory binding required');
 const verify=()=>{assert.equal(crypto.createHash('sha256').update(fs.readFileSync(ref.file)).digest('hex'),ref.SHA256,'Actual strict P source inventory changed');return JSON.parse(fs.readFileSync(ref.file));},inventory=verify();assert.equal(inventory.sourceGeometrySHA256,sourceStageDigest(profiles,field),'Actual strict P source inventory belongs to another full197 stage');assert.equal(profiles.length,197);assert.equal(new Set(profiles.map(p=>p.zoneId)).size,197);
 return{provider,ref,verify};
}
function strictSourceCall(bound,method,args,before,proposed,field){
 bound.verify();const packet={beforeProfiles:before,proposedProfiles:proposed,relief:field,sourceInventory:bound.ref,sourceInventorySHA256:bound.ref.SHA256,actualBeforeGeometrySHA256:sourceStageDigest(before,field),actualProposedGeometrySHA256:sourceStageDigest(proposed,field)},isolated=structuredClone({args,packet}),hash=digest(isolated);
 const result=bound.provider[method](...isolated.args,isolated.packet);assert.equal(digest(isolated),hash,'Strict P source provider mutated its source/geometry inputs');bound.verify();
 assert(result&&result.passed===true&&result.actualSourceGeometryChecked===true,'Actual strict P source geometry check failed');assert(Number.isInteger(result.coveredBodies)&&result.coveredBodies>=0&&Number.isInteger(result.queriedSamples)&&result.queriedSamples>=0&&/^[a-f0-9]{64}$/.test(result.coverageSHA256),'Missing actual strict P native/body query coverage');assert(Array.isArray(result.unknownAffectedBodies)&&result.unknownAffectedBodies.length===0,'Unknown affected P source bodies remain HOLD');
 for(const k of['sourceInventorySHA256','actualBeforeGeometrySHA256','actualProposedGeometrySHA256'])assert.equal(result[k],packet[k],'Strict P source report is not bound to actual full source '+k);return result;
}
function actualProtectedStages(base,before,soil,geometry){
 assert(geometry&&geometry.bridge?.dryApproachPavement===true&&geometry.foundation?.pavementId===geometry.bridge.id&&geometry.mesh?.geometrySHA256===geometry.bridge.pavementGeometryHash&&geometry.mesh.indices?.length>0&&geometry.design?.id===geometry.bridge.id,'Missing actual constructed closed P geometry');
 assert((soil.foundations||[]).some(f=>digest(f)===digest(geometry.foundation)),'Actual proposed soil does not contain the constructed P foundation');const a=structuredClone(base),b=structuredClone(base),old=a.find(p=>p.zoneId===before.zoneId),next=b.find(p=>p.zoneId===soil.zoneId);assert(old&&next);Object.assign(old,structuredClone(before));Object.assign(next,structuredClone(soil));assert(!(next.bridges||[]).some(v=>v.id===geometry.bridge.id),'P floor is already present before guarded construction');next.bridges=[...(next.bridges||[]),structuredClone(geometry.bridge)];return{before:a,proposed:b};
}
function applyWorldDryApproaches(catalog,document,context){
 assert.equal(document.schema,SCHEMA);if(document.enabled===false)return{schema:SCHEMA,status:'DISABLED_AUTHORED_INTENT',nativeAccepted:false};
 assert.equal(document.enabled,true);assert.equal(context.phase,'afterRailAndFinalSoil');assert(Array.isArray(document.components)&&document.components.length>0);const candidate=structuredClone(catalog.profiles),receipts=[],products=[];
 for(const component of document.components){assert.equal(component.policy.maxGrade,.15);assert.equal(component.policy.maxSourceEarthworkMetres,8);assert.equal(component.policy.maxNativeBottomErrorMetres,.04);assert.equal(component.policy.nativeAcceptance,false);assert(component.designs.length>0);assert(component.roads.length>0);
  for(const removal of component.optionalRemovals||[]){const proof=context.approvedOptionalRemovalProofs?.find(p=>p.zoneId===removal.zoneId&&p.id===removal.id);assert(proof&&proof.reviewSHA256===removal.reviewSHA256&&proof.actualAuthoredSourceRetired===true&&proof.actualSourceDefinitionAbsent===true&&proof.archivedCanonicalSourcePreserved===true,'Actual authored source retirement/archive proof is required '+removal.id);}
  const actual=actualClosure(candidate,catalog.relief,component,context);assert.equal(digest(component.authoredClosure),digest(actual),'Authored dry approach geometry/source closure changed '+component.id);
  const strict=sourceProvider(candidate,catalog.relief,context,component),componentBefore=strict?structuredClone(candidate):null;
  const controls=roadControls(candidate,component),designs=component.designs.map(d=>{assert(d.source===undefined,'Historical sourceGuard is forbidden in authored intent');const p=candidate.find(p=>p.zoneId===d.ownerZone),crossing=context.crossings.find(c=>c.id===d.crossingId);assert(p&&crossing);return{...d,source:P.sourceGuard({profile:p,field:catalog.relief,crossing,roadControls:controls.get(p.zoneId)})};});
  const indexedStage=currentIndexedSubbaseStage(candidate,catalog.relief,component,context);
  const built=P.applyDryApproachPavements(candidate,catalog.relief,designs,{crossings:context.crossings,roadControlsByOwner:controls,...(indexedStage?{indexedSubbaseContext:indexedStage.context}:{}),validateProtectedContacts:(b,a,geometry)=>{if(!strict)return contactReport([b],[a],catalog.relief,component,context);const stages=actualProtectedStages(componentBefore,b,a,geometry);return strictSourceCall(strict,'validateProtectedContacts',[b,a,geometry],stages.before,stages.proposed,catalog.relief);},validateComposition:(b,a,products)=>{if(!strict)return compoundReport(b,a,catalog.relief,component,context);const body=strictSourceCall(strict,'validateComposition',[b,a,products],b,a,catalog.relief),actual=compoundReport(b,a,catalog.relief,component,{...context,[strictContactOverride]:body});assert(actual.passed,'Actual P road/wet/hull/compound gates failed');return{...actual,actualStrictSourceBodyProof:body,sourceInventory:strict.ref};}});
  for(const product of built.products)products.push({componentId:component.id,ownerZone:product.report.ownerZone,id:product.report.id,sourceSHA256:product.report.sourceSHA256});
  receipts.push({componentId:component.id,...(indexedStage?{indexedSubbaseStage:indexedStage.receipt}:{}),authoredClosureSHA256:digest(actual),liveGuards:designs.map(d=>({id:d.id,source:d.source,SHA256:digest(d.source)})),products:built.products.map(p=>p.report),composition:built.composition,nativeAccepted:false});
 }
 // No profile is published before every component and its full closure pass.
 const witnesses=sealConstructionWitnesses(catalog.profiles,candidate,document,products);
 for(const p of catalog.profiles){Object.assign(p,candidate.find(q=>q.zoneId===p.zoneId));constructionWitnesses.set(p,witnesses.get(p));}catalog.dryApproachConstruction={schema:SCHEMA,documentSHA256:digest(document),receipts,nativeAccepted:false};return catalog.dryApproachConstruction;
}
module.exports={SCHEMA,actualClosure,closureProfiles,roadControls,contactReport,compoundReport,applyWorldDryApproaches,validatedPavementAnchor,currentIndexedSubbaseStage};
