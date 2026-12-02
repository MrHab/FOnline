'use strict';
// Proposed tools/lib/sector-authored-road-bypass.js. This external draft never
// writes authored data or starts a generator. Call with explicit engine tools.
const assert=require('node:assert/strict');
const crypto=require('node:crypto');
const fs=require('node:fs'),path=require('node:path');
const canonical=v=>v===undefined?'null':v===null||typeof v!=='object'?JSON.stringify(v):Array.isArray(v)?'['+v.map(canonical).join(',')+']':'{'+Object.keys(v).filter(k=>v[k]!==undefined).sort().map(k=>JSON.stringify(k)+':'+canonical(v[k])).join(',')+'}';
const digest=v=>crypto.createHash('sha256').update(canonical(v)).digest('hex');
const EPS=1e-8;
function canonicalObject(row){
 return {id:row.id,model:row.model,prefab:row.prefab,nativePrefab:row.nativePrefab,type:row.type,kind:row.kind,geometry:row.geometry,position:row.surfaceSourcePosition||row.position||{x:row.x,y:row.y,z:row.z},rotation:row.rotation,rotationY:row.rotationY,scale:row.scale,size:row.size,width:row.width,depth:row.depth,height:row.height,collision:row.collision,collisionParts:row.collisionParts,footprint:row.footprint};
}
function canonicalLayout(layout){
 return Object.fromEntries(['width','depth','center','entrance','site','clear','approach','foundationMode','foundationBlend','foundationWaterBlend','terrainSegments','earthworks','pipes','cables','objects','additions'].filter(k=>layout[k]!==undefined).map(k=>[k,['objects','additions'].includes(k)?layout[k].map(canonicalObject):layout[k]]));
}
function assertSourceGuards(binding,definition,layout){
 const rows=new Map((definition.objects||[]).map(row=>[row.id,row]));
 for(const expected of binding.sourceObjectGuards||[]){assert(rows.has(expected.id),'Missing protected native source prop '+expected.id);assert.equal(canonical(canonicalObject(rows.get(expected.id))),canonical(expected),'Meaningful authored native TRS/model/collision changed '+expected.id);}
 if(binding.sourceObjectsSHA256)assert.equal(digest([...rows.values()].map(canonicalObject).sort((a,b)=>a.id.localeCompare(b.id))),binding.sourceObjectsSHA256,'Meaningful authored object set changed');
 if(binding.layoutGuard)assert.equal(digest(canonicalLayout(layout)),binding.layoutGuard.SHA256,'Meaningful authored facility layout changed');
}
function frame(p){return {width:p.width,depth:p.depth,mapMinX:p.mapMinX,mapMinY:p.mapMinY,mapSpan:p.mapSpan,gain:p.gain,datum:p.datum};}
const installedBindings=new WeakMap();
const deckShape=b=>({id:b.id,type:b.type,style:b.style,a:b.a,b:b.b,points:b.points,halfWidth:b.halfWidth,height:b.height,...(b.retainedEarthwork===undefined?{}:{retainedEarthwork:b.retainedEarthwork})});
function anchors(p){
 const out=[];
 for(const f of p.foundations||[]){const key=f.worldKey||(!f.foreign&&f.id?p.zoneId+'_'+f.id:null);assert(key,'Structural foundation needs a stable owner key');out.push({key:'foundation:'+key,value:f});}
 for(const b of p.bridges||[]){assert(b.id,'Structural deck needs stable id');out.push({key:'deck:'+b.id,value:deckShape(b)});}
 assert.equal(new Set(out.map(v=>v.key)).size,out.length,'Duplicate structural source anchor');return out.sort((a,b)=>a.key.localeCompare(b.key));
}
function staticSource(p,field){return {schema:'roa.authoredRoadGeometrySource.v2',reliefSHA256:digest(field),frame:frame(p),kernel:anchors(p),lateProducts:[]};}
function connectedRailYardRecipes(document){
 const doc=document||JSON.parse(fs.readFileSync(path.resolve(__dirname,'../../data/kromka/solved-connected-rail.json'),'utf8'));
 assert.equal(doc.schema,'roa.solvedConnectedRailSource.v1');
 if(doc.enabled===false)return[];
 assert.equal(doc.enabled,true);const yard=doc.yard;
 assert(yard&&typeof yard.ownerZoneId==='string'&&typeof yard.id==='string'&&yard.nativeCore,'Missing typed connected freight yard source');
 return[{zone:yard.ownerZoneId,id:yard.id,sourceDocumentSHA256:digest(doc),yard}];
}
function pavementDocument(documents){return documents?.dryApproaches||JSON.parse(fs.readFileSync(path.resolve(__dirname,'../../data/kromka/world-dry-approaches.json'),'utf8'));}
function dryApproachRecipes(documents){
 const doc=pavementDocument(documents);assert.equal(doc.schema,'roa.worldDryApproachIntent.v1');if(doc.enabled===false)return[];assert.equal(doc.enabled,true);assert(Array.isArray(doc.components));const rows=[];
 for(const component of doc.components){assert(Array.isArray(component.designs));for(const design of component.designs){assert(typeof design.id==='string'&&typeof design.ownerZone==='string'&&design.source===undefined,'Invalid typed pavement source intent');for(const kind of['foundation','deck'])rows.push({zone:design.ownerZone,id:design.id+(kind==='foundation'?'_subbase':''),designId:design.id,productKind:kind,componentId:component.id,documentSHA256:digest(doc),componentSHA256:digest(component)});}}
 return rows;
}
function collectorDocument(documents){return documents?.connectedCollector||JSON.parse(fs.readFileSync(path.resolve(__dirname,'../../data/kromka/connected-collector-source.json'),'utf8'));}
function producerRecipes(engineering,producer,documents){
 if(producer==='connectedCollectors')return require('./sector-connected-collector-source').recipes(collectorDocument(documents));
 return producer==='connectedRailYards'?connectedRailYardRecipes(documents?.connectedRail):producer==='dryApproachPavements'?dryApproachRecipes(documents):engineering[producer]||[];
}
function assertConnectedRailYard(anchor,profile,recipe){
 const y=recipe.yard,ownerFrame=y.ownerFrame;
 assert(ownerFrame&&Object.values(ownerFrame).every(Number.isFinite),'Missing typed freight yard owner frame');
 if(profile.zoneId===recipe.zone)assert.equal(canonical(frame(profile)),canonical(ownerFrame),'Typed freight yard owner frame changed');
 assert([y.x,y.y,y.H160,y.halfXFullMetres,y.halfZFullMetres,y.blendFullMetres].every(Number.isFinite));
 assert(y.halfXFullMetres>0&&y.halfZFullMetres>0&&y.blendFullMetres>0);
 const expected={id:y.id,x:(y.x-ownerFrame.mapMinX-10)/20*ownerFrame.width,z:(ownerFrame.mapMinY+10-y.y)/20*ownerFrame.depth,
  halfX:y.halfXFullMetres*ownerFrame.width/320,halfZ:y.halfZFullMetres*ownerFrame.depth/320,blend:y.blendFullMetres*ownerFrame.width/320,
  height:(y.H160/160-ownerFrame.datum)*ownerFrame.gain,shape:'rectangle',afterRoads:true,fillWater:true,worldKey:recipe.zone+'_'+y.id};
 for(const key of['x','z','halfX','halfZ','blend','height'])assert(Math.abs(expected[key]-y.nativeCore[key])<1e-10,'Typed freight yard source frame changed '+key);
 let product={...expected,...y.nativeCore};
 if(profile.zoneId!==recipe.zone){
  const owner={zoneId:recipe.zone,...ownerFrame,foundations:[product]},target={zoneId:profile.zoneId,...frame(profile),foundations:[]};
  require('./sector-engineering').shareFoundations([owner,target]);
  assert.equal(target.foundations.length,1,'Late freight yard does not reach this owner');product=target.foundations[0];
 }
 assert.equal(canonical(anchor.value),canonical(product),'Late freight yard differs from actual typed source product');
}
function recipeOf(engineering,descriptor,documents){
 if(['connectedRailYards','dryApproachPavements','connectedCollectors'].includes(descriptor.producer)){
  const rows=producerRecipes(engineering,descriptor.producer,documents).filter(r=>r.zone===descriptor.ownerZone&&r.id===descriptor.recipeId);
  assert.equal(rows.length,1,'Late connected freight source must be unique');return rows[0];
 }
 const producerLists={bridgeGroundCuts:'bridgeGroundCuts',resourceFootings:'resourceFootings',cisternFootings:'cisternFootings',serviceWalkways:'serviceWalkways'};
 const list=producerLists[descriptor.producer];assert(list,'Unrecognized late structural producer '+descriptor.producer);
 const rows=(engineering[list]||[]).filter(r=>r.zone===descriptor.ownerZone&&r.id===descriptor.recipeId);assert.equal(rows.length,1,'Late structural recipe must be unique');return rows[0];
}
function geometryGuard(phaseProfile,finalProfile,field,engineering,{documents}={}){
 assert.equal(canonical(frame(phaseProfile)),canonical(frame(finalProfile)),'Phase witness frame changed');
 const guard=staticSource(phaseProfile,field),old=new Map(guard.kernel.map(v=>[v.key,v.value]));
 for(const anchor of anchors(finalProfile)){
  if(old.has(anchor.key)){assert.equal(canonical(anchor.value),canonical(old.get(anchor.key)),'Existing kernel structural anchor changed after phase8 '+anchor.key);old.delete(anchor.key);continue;}
  const kind=anchor.key.startsWith('foundation:')?'foundation':'deck',id=anchor.key.slice(kind.length+1),candidates=[];
  for(const producer of kind==='foundation'?['bridgeGroundCuts','resourceFootings','cisternFootings','connectedRailYards','dryApproachPavements','connectedCollectors']:['serviceWalkways','dryApproachPavements','connectedCollectors'])for(const recipe of producerRecipes(engineering,producer,documents)){
   if(producer==='dryApproachPavements'&&recipe.productKind!==kind)continue;
   if(producer==='connectedCollectors'?recipe.anchorKey!==anchor.key:(kind==='foundation'?recipe.zone+'_'+recipe.id:recipe.id)!==id)continue;
   if(producer==='connectedRailYards')assertConnectedRailYard(anchor,finalProfile,recipe);
   let constructorWitness;
   if(producer==='connectedCollectors')constructorWitness=require('./sector-connected-collector-source').validatedCollectorAnchor(finalProfile,anchor.key,collectorDocument(documents));
   if(producer==='dryApproachPavements'){constructorWitness=require('./sector-world-dry-approaches').validatedPavementAnchor(finalProfile,anchor.key,pavementDocument(documents));assert.equal(constructorWitness.ownerZone,recipe.zone);assert.equal(constructorWitness.recipeId,recipe.designId);assert.equal(constructorWitness.componentId,recipe.componentId);}
   candidates.push({producer,ownerZone:recipe.zone,recipeId:recipe.id,recipeSHA256:digest(recipe),key:anchor.key,value:anchor.value,...(constructorWitness?{constructorWitness}:{})});
  }
  assert.equal(candidates.length,1,'Late structural anchor has no unique typed producer/recipe proof: '+anchor.key);guard.lateProducts.push(candidates[0]);
 }
 assert.equal(old.size,0,'Kernel structural anchor removed after phase8');return guard;
}
function assertGeometryGuard(p,field,guard,engineering,{final=false,documents}={}){
 assert.equal(guard.schema,'roa.authoredRoadGeometrySource.v2');assert.equal(digest(field),guard.reliefSHA256,'Engineering road source geometry relief changed');assert.equal(canonical(frame(p)),canonical(guard.frame),'Engineering road source geometry frame changed');
 const actual=new Map(anchors(p).map(v=>[v.key,v.value]));
 for(const expected of guard.kernel){assert(actual.has(expected.key),'Missing kernel structural source anchor '+expected.key);assert.equal(canonical(actual.get(expected.key)),canonical(expected.value),'Engineering road source geometry structural anchor changed '+expected.key);actual.delete(expected.key);}
 for(const expected of guard.lateProducts){assert.equal(digest(recipeOf(engineering,expected,documents)),expected.recipeSHA256,'Late structural producer recipe changed');
  if(!actual.has(expected.key)){assert(!final,'Missing final late structural product '+expected.key);continue;}
  assert.equal(canonical(actual.get(expected.key)),canonical(expected.value),'Late structural product geometry changed '+expected.key);
  if(expected.producer==='connectedCollectors')assert.equal(canonical(require('./sector-connected-collector-source').validatedCollectorAnchor(p,expected.key,collectorDocument(documents))),canonical(expected.constructorWitness),'Actual collector constructor witness changed');
  if(expected.producer==='dryApproachPavements')assert.equal(canonical(require('./sector-world-dry-approaches').validatedPavementAnchor(p,expected.key,pavementDocument(documents))),canonical(expected.constructorWitness),'Actual pavement constructor witness changed');
  actual.delete(expected.key);
 }
 assert.equal(actual.size,0,'Undeclared structural source product');
}
function tailFromWorld(p,tail){
 assert.equal(tail.schema,'roa.authoredRoadTail.v1');assert.equal(tail.frame,'mapXZ-normalizedHeight');
 assert(Array.isArray(tail.points)&&tail.points.length>=2&&tail.points.length===tail.limits.length,'Invalid retained engineering tail');
 const span=p.mapSpan||20;
 const points=tail.points.map(v=>{assert(v.length===3&&v.every(Number.isFinite));return {x:(v[0]-p.mapMinX-span/2)/span*p.width,z:(p.mapMinY+span/2-v[1])/span*p.depth,h:(v[2]-p.datum)*p.gain};});
 const limits=tail.limits.map(v=>{assert(Number.isFinite(v)&&v>=0);return v*p.gain;});
 assert.equal(limits[0],0);return {points,limits};
}

const EARTH_SCHEMA='roa.indexedEarthworkTargetControlProfile.v1';
const EARTH_AUTHORITY={schema:'roa.municipalIndexedDrivingAuthority.v1',sourceControlsAreEarthworkTargets:true,actualIndexedDrivingGrade:.1498,actualIndexedDrivingComfortRate:.03,sourceCPGapNotDrivingFloorAcceptance:true,allFourNativeRigsAndRoadRibbonFloorRequired:true};
function earthworkDocument(reference){assert(reference&&reference.file==='data/kromka/municipal-catchment-source.json'&&/^[a-f0-9]{64}$/.test(reference.SHA256),'Explicit municipal earthwork source document required');const bytes=fs.readFileSync(path.resolve(__dirname,'../..',reference.file));assert.equal(crypto.createHash('sha256').update(bytes).digest('hex'),reference.SHA256,'Municipal earthwork document bytes changed');const doc=JSON.parse(bytes);assert.equal(doc.schema,'roa.municipalCatchmentSourceControls.v1');require('./sector-municipal-road-source').validate(doc);assert.deepEqual(doc.roadSourceAuthority,EARTH_AUTHORITY,'Earthwork target authority cannot waive final indexed/native gates');return doc;}
function validateEarthworkTargetProfile(c){assert.equal(c.schema,EARTH_SCHEMA);const doc=earthworkDocument(c.sourceDocument),routes=doc.routes.filter(r=>r.owner===c.ownerZone&&r.roadId===c.roadId);assert.equal(routes.length,1,'Earthwork target source route missing/duplicate');const row=routes[0];assert.equal(c.sourceRouteSHA256,digest(row),'Municipal earthwork route identity changed');assert.equal(c.limitsApplyTo,'retained-legacy-authoring-metadata');assert.deepEqual(c.drivingAuthority,EARTH_AUTHORITY);const expectedFrame=doc.frames.find(f=>f.zoneId===c.ownerZone);assert(expectedFrame);const actualFrame=Object.fromEntries(Object.keys(c.frame).map(k=>[k,expectedFrame[k]]));assert.equal(canonical(c.frame),canonical(actualFrame),'Earthwork target native source frame changed');assert.equal(c.halfWidth,row.halfWidth);assert.equal(c.blend,row.blend);assert(Number.isFinite(c.halfWidth)&&c.halfWidth>0&&Number.isFinite(c.blend)&&c.blend>=0);assert.deepEqual(c.points,row.points.map(v=>[v.x,v.z,v.h]),'Immutable solved earthwork source target changed');assert.deepEqual(c.limits,row.limits,'Indexed source limit metadata changed');assert.deepEqual(c.sourceControlBounds,c.points.map(v=>[v[2],v[2]]),'Fixed authored earthwork source bounds changed');assert.equal(canonical(c.formationEndBlend),canonical(row.formationEndBlend));assert(c.points.length>=2&&c.points.length===c.limits.length);assert.equal(c.limits[0],0);for(let i=0;i<c.points.length;i++){assert(c.points[i].length===3&&c.points[i].every(Number.isFinite));assert(Number.isFinite(c.limits[i])&&c.limits[i]>=0);if(i){const a=c.points[i-1],b=c.points[i],run=Math.hypot(b[0]-a[0],b[1]-a[1]);assert(run>1e-8);assert(c.limits[i]<=.55*run+1e-6,'Preserved legacy authoring limit cannot increase');}}if(c.formationEndBlend!==undefined)require('./sector-road-formation').validateEndBlend(c.formationEndBlend,c.points.map(([x,z,h])=>({x,z,h})));return row;}
function exportEarthworkTargetBinding(p,field,road,corridor,{sourceDocument,phase=8,radius=road.halfWidth+.5,purpose,sourceObjects=[]}={}){const doc=earthworkDocument(sourceDocument),rows=doc.routes.filter(r=>r.owner===p.zoneId&&r.roadId===road.id);assert.equal(rows.length,1);const row=rows[0],controlProfile={schema:EARTH_SCHEMA,frame:frame(p),ownerZone:p.zoneId,roadId:road.id,halfWidth:corridor.halfWidth,blend:corridor.blend,points:corridor.points.map(v=>[v.x,v.z,v.h]),limits:[...corridor.limits],sourceControlBounds:corridor.points.map(v=>[v.h,v.h]),sourceDocument:{...sourceDocument},sourceRouteSHA256:digest(row),limitsApplyTo:'retained-legacy-authoring-metadata',drivingAuthority:{...EARTH_AUTHORITY},...(corridor.formationEndBlend===undefined?{}:{formationEndBlend:{...corridor.formationEndBlend}})};validateEarthworkTargetProfile(controlProfile);const binding={zone:p.zoneId,road:road.id,phase,radius,preferredGrade:.49,landing:4,preserveControls:true,authoredRoute:true,deferCore:true,earthworkHalfWidth:corridor.halfWidth,purpose,route:corridor.points.map(v=>[v.x,v.z]),sourceGeometry:structuredClone(staticSource(p,field)),controlProfile};binding.sourceObjectGuards=sourceObjects.map(canonicalObject);binding.sourceObjectsSHA256=digest([...binding.sourceObjectGuards].sort((a,b)=>a.id.localeCompare(b.id)));return binding;}

function preserveRegisteredEarthworkOwnerValues(profiles){let routes=0,maximumProjectionRoundoff=0;for(const binding of installedBindings.get(profiles)?.values()||[]){const d=binding.controlProfile;if(d?.schema!==EARTH_SCHEMA&&d?.schema!=='roa.authoredRoadControlProfile.v1')continue;validateControlProfile(d);const p=profiles.find(p=>p.zoneId===binding.zone),c=p?.corridors?.find(c=>c.id===binding.zone+'_'+binding.road);if(!c)continue;assert.equal(c.points.length,d.points.length);assert.equal(c.limits.length,d.limits.length);for(let i=0;i<c.points.length;i++){for(const[j,key]of['x','z','h'].entries()){const error=Math.abs(c.points[i][key]-d.points[i][j]);assert(error<=EPS,'Native owner projection changed a solved earthwork control');maximumProjectionRoundoff=Math.max(maximumProjectionRoundoff,error);}assert(Math.abs(c.limits[i]-d.limits[i])<=EPS);}assert(Math.abs(c.halfWidth-d.halfWidth)<=EPS&&Math.abs(c.blend-d.blend)<=EPS);c.points=d.points.map(([x,z,h])=>({x,z,h}));c.limits=[...d.limits];c.halfWidth=d.halfWidth;c.blend=d.blend;routes++;}return{routes,maximumProjectionRoundoff,immutableOwnerValuesPreserved:true};}

function registeredEarthworkTarget(profiles,id){const binding=installedBindings.get(profiles)?.get(id);if(!binding||binding.controlProfile?.schema!==EARTH_SCHEMA)return null;validateEarthworkTargetProfile(binding.controlProfile);const p=profiles.find(p=>p.zoneId===binding.zone),c=p?.corridors?.find(c=>c.id===id);assert(c,'Registered immutable earthwork source corridor missing');assert.equal(canonical(frame(p)),canonical(binding.controlProfile.frame));assert.equal(canonical(c.points),canonical(binding.controlProfile.points.map(([x,z,h])=>({x,z,h}))),'Registered immutable earthwork source target was changed');assert.equal(canonical(c.limits),canonical(binding.controlProfile.limits));assert.equal(c.halfWidth,binding.controlProfile.halfWidth);assert.equal(c.blend,binding.controlProfile.blend);return binding;}

function validateControlProfile(profile){
 if(profile.schema===EARTH_SCHEMA)return validateEarthworkTargetProfile(profile);
 if(profile.schema==='roa.boundedRoadFormationControlProfile.v1')return require('./sector-road-formation').validateControlProfile(profile);
 if(profile.formationEndBlend!==undefined)require('./sector-road-formation').validateEndBlend(profile.formationEndBlend,profile.points.map(([x,z,h])=>({x,z,h}))); 
 assert.equal(profile.schema,'roa.authoredRoadControlProfile.v1');
 assert(profile.points.length>=2&&profile.points.length===profile.limits.length);
 for(const v of profile.points)assert(v.length===3&&v.every(Number.isFinite),'Nonfinite authored road control');
 assert(profile.limits.every(v=>Number.isFinite(v)&&v>=0));assert.equal(profile.limits[0],0);
 assert(Number.isFinite(profile.halfWidth)&&profile.halfWidth>0&&Number.isFinite(profile.blend)&&profile.blend>=0);
 for(let i=1;i<profile.points.length;i++){
  const a=profile.points[i-1],b=profile.points[i],run=Math.hypot(b[0]-a[0],b[1]-a[1]);
  // Junction solver uses limit+1e-6 and skips residuals below 1e-7.
  // Keep accepted native controls and limits exactly, including that existing
  // numerical allowance; this does not increase the authored physical limit.
  assert(run>1e-8&&Math.abs(b[2]-a[2])<=profile.limits[i]+1.1e-6,'Authored engineering height exceeds preserved physical grade limit');
  assert(profile.limits[i]<=.55*run+1e-6,'Authored control cannot relax global road grade');
 }
}
function assertTail(corridor,tail,start){
 assert.equal(corridor.points.length-start,tail.points.length,'Approved far tail count changed');
 for(let i=0;i<tail.points.length;i++)for(const key of ['x','z','h'])assert(Math.abs(corridor.points[start+i][key]-tail.points[i][key])<=EPS,'Approved far tail '+key+' changed');
 const actualLimits=[0,...corridor.limits.slice(start+1)];
 assert.equal(actualLimits.length,tail.limits.length);assert(actualLimits.every((v,i)=>Math.abs(v-tail.limits[i])<=EPS),'Approved far tail limits changed');
}
function validateRoute(p,field,road,binding,tools){
 assert(binding.authoredRoute===true&&binding.preserveControls===true,'Explicit engineering route must opt in to authored controls');
 const radius=binding.radius;
 assert(Number.isFinite(radius)&&radius>=road.halfWidth+.5,'Authored road clearance must cover the actual surface width');
 const points=binding.route.map(([x,z])=>{assert(Number.isFinite(x)&&Number.isFinite(z));return {x,z};});
 assert(points.length>=2);assert(Math.hypot(points[0].x-road.a.x,points[0].z-road.a.z)<=.01,'Fixed start anchor moved');assert(Math.hypot(points.at(-1).x-road.b.x,points.at(-1).z-road.b.z)<=.01,'Fixed end anchor moved');
 assert(!tools.routeHasCloseReturn(points,road.halfWidth),'Engineering contour returns into its own earthwork');
 for(let i=1;i<points.length;i++){
  const a=points[i-1],b=points[i],n=Math.max(1,Math.ceil(Math.hypot(b.x-a.x,b.z-a.z)/.25));
  assert(!tools.crossesWater(p,a.x,a.z,b.x,b.z,radius,field),'Explicit route crosses real water');
  for(let j=0;j<=n;j++)assert(!tools.blockedAt(p,a.x+(b.x-a.x)*j/n,a.z+(b.z-a.z)*j/n,radius+.125),'Full-width route collides with fresh native source geometry');
 }
 return points;
}
function buildAuthoredRoad(p,field,road,binding,tools){
 const root=tools.root||path.resolve(__dirname,'../..');
 const definition=tools.definition||require('./sector-source-definition').sectorSourceDefinition(JSON.parse(fs.readFileSync(path.join(root,p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json'),'utf8')));
 let layout=tools.layout;
 if(binding.layoutGuard&&!layout){assert(/^data\/kromka\/(facility|site)-layouts\/[\w-]+\.json$/.test(binding.layoutGuard.path),'Invalid authored layout path');layout=JSON.parse(fs.readFileSync(path.join(root,binding.layoutGuard.path),'utf8'));}
 assertSourceGuards(binding,definition,layout);
 if(binding.controlProfile?.schema==='roa.boundedRoadFormationControlProfile.v1'){
  const engineering=tools.engineering||(binding.sourceGeometry.lateProducts.length?JSON.parse(fs.readFileSync(path.join(root,'data/kromka/sector-engineering.json'),'utf8')):{});
  return require('./sector-road-formation').buildBoundedRoadFormation(p,field,road,binding,{...tools,engineering});
 }
 const points=validateRoute(p,field,road,binding,tools);
 const engineering=tools.engineering||(binding.sourceGeometry.lateProducts.length?JSON.parse(fs.readFileSync(path.join(root,'data/kromka/sector-engineering.json'),'utf8')):{});
 assertGeometryGuard(p,field,binding.sourceGeometry,engineering);
 let corridor;
 if(binding.controlProfile){
  validateControlProfile(binding.controlProfile);assert.equal(canonical(binding.controlProfile.frame),canonical(frame(p)),'Authored native control frame changed');
  corridor={id:p.zoneId+'_'+road.id,halfWidth:binding.controlProfile.halfWidth,blend:binding.controlProfile.blend,points:binding.controlProfile.points.map(([x,z,h])=>({x,z,h})),limits:[...binding.controlProfile.limits],...(binding.controlProfile.formationEndBlend!==undefined?{formationEndBlend:{...binding.controlProfile.formationEndBlend}}:{})};
  assert.equal(corridor.points.length,points.length,'Clearance route and physical control count differ');assert(corridor.points.every((v,i)=>Math.hypot(v.x-points[i].x,v.z-points[i].z)<=EPS),'Clearance route differs from physical authored controls');
  assert(corridor.halfWidth>=road.halfWidth,'Earthwork must support actual road width');
  assert(Math.hypot(corridor.points[0].x-road.a.x,corridor.points[0].z-road.a.z)<=.01&&Math.hypot(corridor.points.at(-1).x-road.b.x,corridor.points.at(-1).z-road.b.z)<=.01);
  // Rendering and earthwork use the same accepted XZ controls, not a separate A* route.
  road.points=corridor.points.map(({x,z})=>({x,z}));
 }else{
  assert(!binding.retainedTail,'Exact retainedTail replay requires the approved engineering controlProfile');
  road.points=points;corridor=tools.gradeRoad(p,field,road,binding.preferredGrade??.49,binding.landing??4,true,binding.bridgeLandingRun??0,true);
  if(binding.earthworkHalfWidth)corridor.halfWidth=Math.max(corridor.halfWidth,binding.earthworkHalfWidth);
 }
 for(const v of corridor.points){
  const actual=tools.bridgeAt(p,v.x,v.z);
  if(actual&&binding.controlProfile?.schema!==EARTH_SCHEMA)assert(Math.abs(v.h-tools.bridgeHeight(actual,v.x,v.z))<=1e-6,'Authored road conflicts with actual structural deck');
 }
 if(binding.retainedTail){
  const tail=tailFromWorld(p,binding.retainedTail),start=corridor.points.length-tail.points.length;
  assert(start>=1,'Retained far tail must leave a changed near-hub prefix');assertTail(corridor,tail,start);
 }
 if(binding.earthworkScope)require('./sector-road-earthwork-scope').attachEarthworkScope(p,road,binding,corridor);
 road.blocked=false;return corridor;
}
function registerAuthoredBindings(profiles,bindings){
 const registry=installedBindings.get(profiles)||new Map();
 for(const b of bindings||[])if(b.controlProfile){if(b.controlProfile.schema===EARTH_SCHEMA){validateEarthworkTargetProfile(b.controlProfile);const p=profiles.find(p=>p.zoneId===b.zone);assert(p);assert.equal(canonical(frame(p)),canonical(b.sourceGeometry.frame));const current=new Map(anchors(p).map(v=>[v.key,v.value]));for(const anchor of [...b.sourceGeometry.kernel,...(b.sourceGeometry.lateProducts||[])]){assert.equal(canonical(current.get(anchor.key)),canonical(anchor.value),'Earthwork construction kernel source changed');current.delete(anchor.key);}assert.equal(current.size,0,'Undeclared earthwork construction kernel source');}registry.set(b.zone+'_'+b.road,b);}
 installedBindings.set(profiles,registry);
}
function fixedOwnerControls(profiles,bindings){
 const pins=[];
 const all=new Map(installedBindings.get(profiles)||[]);for(const b of bindings||[])if(b.controlProfile)all.set(b.zone+'_'+b.road,b);
 for(const binding of all.values()){
  if(!binding.controlProfile)continue;
  const p=profiles.find(p=>p.zoneId===binding.zone),id=binding.zone+'_'+binding.road,c=p?.corridors?.find(c=>c.id===id);
  if(!c)continue;
  const design=binding.controlProfile;
  // No pins until the approved profile is actually installed by its own phase.
  if(c.points.length!==design.points.length||c.points.some((v,i)=>Math.hypot(v.x-design.points[i][0],v.z-design.points[i][1])>EPS))continue;
  for(let i=0;i<c.points.length;i++)pins.push({id,index:i,x:design.points[i][0],z:design.points[i][1],h:design.points[i][2]});
 }
 return pins;
}
function assertEarthworkDrivingAuthority(profiles,municipal){
 const typed=[...(installedBindings.get(profiles)||new Map()).values()].filter(b=>b.controlProfile?.schema===EARTH_SCHEMA);
 if(!typed.length)return{typedEarthworkRoutes:0,finalIndexedGateRequired:false};
 const actual=require('./sector-municipal-source-controls').active(profiles);
 assert(actual&&actual===municipal,'Registered earthwork targets require the genuine active municipal construction');
 assert.equal(actual.phase,'nativeSoilsCommitted','Earthwork targets require completed genuine native soil construction before the indexed driving gate');
 assert.deepEqual(actual.doc.roadSourceAuthority,EARTH_AUTHORITY,'Earthwork target final driving authority changed');
 const expected=new Map(actual.bindings.map(b=>[b.zone+'_'+b.road,b]));
 assert.equal(expected.size,actual.doc.routes.length,'Municipal target binding coverage is incomplete');
 assert.equal(typed.length,expected.size,'Registered earthwork target coverage differs from the genuine municipal construction');
 for(const b of typed){const id=b.zone+'_'+b.road;assert.equal(expected.get(id),b,'Earthwork target was not derived by the genuine municipal construction');assert.equal(registeredEarthworkTarget(profiles,id),b);assert.deepEqual(earthworkDocument(b.controlProfile.sourceDocument),actual.doc,'Active municipal source document changed');}
 return{typedEarthworkRoutes:typed.length,finalIndexedGateRequired:true,actualIndexedDrivingGrade:EARTH_AUTHORITY.actualIndexedDrivingGrade,actualIndexedDrivingComfortRate:EARTH_AUTHORITY.actualIndexedDrivingComfortRate,drivingSurfaceAccepted:false,nativeAccepted:false};
}
function assertFinalGeometrySources(profiles,field,engineering){
 for(const b of engineering.roadPhysicalBindings||[])if(b.controlProfile){const p=profiles.find(p=>p.zoneId===b.zone);assert(p);assertGeometryGuard(p,field,b.sourceGeometry,engineering,{final:true});}
}
function assertInstalledProfiles(profiles,bindings){
 for(const binding of bindings||[]){
  if(!binding.controlProfile)continue;
  const p=profiles.find(p=>p.zoneId===binding.zone),c=p?.corridors?.find(c=>c.id===binding.zone+'_'+binding.road),design=binding.controlProfile;
  assert(c,'Missing installed authored road profile');assert.equal(c.points.length,design.points.length);
  for(let i=0;i<c.points.length;i++)for(const [j,k]of ['x','z','h'].entries())assert(Math.abs(c.points[i][k]-design.points[i][j])<=EPS,'Junction solver changed approved engineering '+binding.road+'/'+i+'/'+k);
  assert.equal(canonical(c.limits),canonical(design.limits));assert.equal(c.halfWidth,design.halfWidth);assert.equal(c.blend,design.blend);
  assert.equal(canonical(c.formationEndBlend),canonical(design.formationEndBlend),'Installed finite formation fade changed');
  if(binding.retainedTail){const tail=tailFromWorld(p,binding.retainedTail);assertTail(c,tail,c.points.length-tail.points.length);}
 }
}
function exportBinding(p,field,road,corridor,{phase=8,radius=road.halfWidth+.5,retainedTailCount=0,purpose,sourceObjects=[],layout,layoutPath}={}){
 validateControlProfile({schema:'roa.authoredRoadControlProfile.v1',...corridor,points:corridor.points.map(v=>[v.x,v.z,v.h])});
 const row={zone:p.zoneId,road:road.id,phase,radius,preferredGrade:.49,landing:4,preserveControls:true,authoredRoute:true,deferCore:true,earthworkHalfWidth:corridor.halfWidth,purpose,route:corridor.points.map(v=>[v.x,v.z]),sourceGeometry:staticSource(p,field),controlProfile:{schema:'roa.authoredRoadControlProfile.v1',frame:frame(p),halfWidth:corridor.halfWidth,blend:corridor.blend,points:corridor.points.map(v=>[v.x,v.z,v.h]),limits:[...corridor.limits],...(corridor.formationEndBlend!==undefined?{formationEndBlend:{...corridor.formationEndBlend}}:{})}};
 row.sourceObjectGuards=sourceObjects.map(canonicalObject);row.sourceObjectsSHA256=digest([...row.sourceObjectGuards].sort((a,b)=>a.id.localeCompare(b.id)));if(layout)row.layoutGuard={path:layoutPath,SHA256:digest(canonicalLayout(layout))};
 if(retainedTailCount){
  assert(retainedTailCount>=2&&retainedTailCount<corridor.points.length);const span=p.mapSpan||20,start=corridor.points.length-retainedTailCount;
  row.retainedTail={schema:'roa.authoredRoadTail.v1',frame:'mapXZ-normalizedHeight',points:corridor.points.slice(start).map(v=>[p.mapMinX+span/2+v.x/p.width*span,p.mapMinY+span/2-v.z/p.depth*span,p.datum+v.h/p.gain]),limits:[0,...corridor.limits.slice(start+1).map(v=>v/p.gain)]};
 }
 return row;
}
module.exports={assertEarthworkDrivingAuthority,preserveRegisteredEarthworkOwnerValues,EARTH_SCHEMA,EARTH_AUTHORITY,earthworkDocument,validateEarthworkTargetProfile,exportEarthworkTargetBinding,registeredEarthworkTarget,canonical,digest,frame,staticSource,geometryGuard,assertGeometryGuard,assertFinalGeometrySources,canonicalObject,canonicalLayout,assertSourceGuards,tailFromWorld,validateControlProfile,validateRoute,buildAuthoredRoad,registerAuthoredBindings,fixedOwnerControls,assertInstalledProfiles,exportBinding};
