'use strict';
// Addressed road-only authoring. --plan stages outside the repository; --write
// publishes only after the saved native mesh and unchanged terrain are proved.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..'),DEFAULT_WORK='D:/FOnline-work-runtime/reservoir-road-junction';
const main='data/kromka/sector-surfaces.json',mirror='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json';
const digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const fileHash=f=>crypto.createHash('sha256').update(fs.readFileSync(f)).digest('hex');
const read=f=>JSON.parse(fs.readFileSync(f,'utf8'));
const omit=(o,keys)=>Object.fromEntries(Object.entries(o).filter(([k])=>!keys.includes(k)));
const roadShape=r=>({id:r.id,type:r.type,halfWidth:r.halfWidth,a:r.a,b:r.b,points:r.points||null});
const IDS=['gate_north','gate_west','gate_south','stvor_dam_service_access_3','stvor_dam_service_access_4'];
function createPlan(c,native){
 const p=c.profiles.find(p=>p.zoneId==='z_09_13'),r=id=>p.roads.find(r=>r.id===id),hub={x:-48,z:24};
 const n=r('gate_north').points.find(q=>q.z>=72),w=r('gate_west').points.find(q=>q.x<=-81),s=r('gate_south').points.find(q=>q.z<=-111);
 const prefixes=[[hub,{x:-38,z:48},n],[hub,{x:-64,z:7.277777777777953},w],[hub,{x:-68,z:-46},s],[r(IDS[3]).a,hub],[hub,{x:-12,z:52},{x:25,z:73},{x:44,z:100},{x:72,z:124},r(IDS[4]).b]];
 const tails=[r(IDS[0]).points.filter(q=>q.z>n.z),r(IDS[1]).points.filter(q=>q.x<w.x),r(IDS[2]).points.filter(q=>q.z<s.z),[],[]];
 return {schema:'roa.reservoirRoadJunction.v1',zoneId:p.zoneId,sourceCatalogHash:c.sourceHash,hub,arrivalHub:structuredClone(p.hub),sourceGatesSHA256:digest(p.gates),nativeGroundSHA256:digest(native),sceneSHA256:native.sceneSHA256,meshAssetSHA256:native.meshAssetSHA256,
  limits:{stepMetres:.5,maxNewGrade:.25,maxNewCrossfall:.08,minDryClearanceMetres:.05,minOrdinaryShoreEdgeMetres:21,minDamApproachShoreEdgeMetres:15},
  roads:IDS.map((id,i)=>({id,beforeSHA256:digest(roadShape(r(id))),newSegmentCount:prefixes[i].length-1,points:[...prefixes[i],...tails[i]]})),
  intent:'Move the common junction inland; keep all boundary endpoints and the actual dam access. Preserve arrival, navigation, water, ground and engineering support.'};
}
function applyRoads(profiles,plan){
 assert.equal(plan.schema,'roa.reservoirRoadJunction.v1');assert.deepEqual(plan.roads.map(r=>r.id),IDS);
 const p=profiles.find(p=>p.zoneId===plan.zoneId);assert(p);assert.deepEqual(p.hub,plan.arrivalHub);assert.equal(digest(p.gates),plan.sourceGatesSHA256);if(!p.physicalEarthworkRoads)p.physicalEarthworkRoads=structuredClone(p.roads);
 for(const a of plan.roads){const r=p.roads.find(r=>r.id===a.id);assert(r);assert.equal(digest(roadShape(r)),a.beforeSHA256,'Road predecessor changed: '+a.id);assert(a.points.length>1);for(const q of a.points)assert(Number.isFinite(q.x)&&Number.isFinite(q.z));
  if(a.id==='stvor_dam_service_access_3')assert.deepEqual(a.points[0],r.a);else assert.deepEqual(a.points.at(-1),r.points.at(-1),'Boundary/dam endpoint changed '+a.id);
  if(a.id!=='stvor_dam_service_access_3')r.a=structuredClone(a.points[0]);else r.b=structuredClone(a.points.at(-1));r.points=structuredClone(a.points);
 }
 p.roadHub=structuredClone(plan.hub);return p;
}
// A full-world producer must not silently replace a surveyed, addressed road edit.
// Replay needs its measured physical source; fail before publication if absent.
function assertInstalled(catalog,plan){
 const p=catalog.profiles.find(p=>p.zoneId===plan.zoneId);assert(p,'Missing reviewed reservoir road owner');
 assert.deepEqual(p.roadHub,plan.hub,'Guarded reservoir junction requires addressed native replay before full-world publication');
 for(const entry of plan.roads){const road=p.roads.find(r=>r.id===entry.id);assert(road,'Missing reviewed reservoir road '+entry.id);assert.deepEqual(road.points,entry.points,'Guarded reservoir road changed '+entry.id);}
 assert(p.physicalEarthworkRoads,'Missing retained reservoir earthwork recipe');
 if(plan.physicalEarthworkRoadsSHA256)assert.equal(digest(p.physicalEarthworkRoads),plan.physicalEarthworkRoadsSHA256,'Retained reservoir earthwork changed');return true;
}
function segmentDistance(q,a,b){const dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((q.x-a.x)*dx+(q.z-a.z)*dz)/(dx*dx+dz*dz||1)));return Math.hypot(q.x-a.x-dx*t,q.z-a.z-dz*t);}
function inside(q,polygon){let odd=false;for(let i=0,j=polygon.length-1;i<polygon.length;j=i++){const a=polygon[i],b=polygon[j];if((a.z>q.z)!==(b.z>q.z)&&q.x<(b.x-a.x)*(q.z-a.z)/(b.z-a.z)+a.x)odd=!odd;}return odd;}
// Replace only navigation in the addressed owner. Semantic POI/source identities
// survive; actual road controls replace the obsolete shoreline gate chains.
function relocateNavigation(p,definition,packet,plan){
 const nativeHeight=require('./lib/saved-road-ground').sampler(packet).height,xz=q=>({x:q.x,z:q.z});
 const oldNodes=definition.zone.nav.nodes,oldEast=p.navigation.connections.find(c=>c.id===13).points;
 // The preserved final approach crosses the already authored concrete cap,
 // deliberately absent from the exported soil mesh. Reuse only its unchanged
 // exact source controls and measured definition heights, never a new point.
 function height(x,z){const h=nativeHeight(x,z);if(h!==null)return h;const same=q=>Math.abs(q.x-x)<1e-5&&Math.abs(q.z-z)<1e-5;if(!oldEast.some(same))return null;const n=oldNodes.find(same);return n?n.y-.1:null;}
 const navigation=structuredClone(p.navigation),nav=structuredClone(definition.zone.nav),by=new Map(navigation.nodes.map(n=>[n.id,n]));
 const gateRoads=['gate_north','gate_west','gate_south'],moved=new Map([['hub',plan.hub],...gateRoads.map(id=>[id+'_turn',p.roads.find(r=>r.id===id).points[1]])]);
 for(const[id,q]of moved){const n=by.get(id);assert(n);const y=height(q.x,q.z);assert(Number.isFinite(y));Object.assign(n,q,{y:y+.1});}
 const roads=id=>p.roads.find(r=>r.id===id).points.map(xz),connections=navigation.connections.filter(c=>![9,10,13].includes(c.id));
 const node=id=>xz(by.get(id)),east=[...roads('stvor_dam_service_access_4'),...roads('stvor_dam_service_access_5').slice(1),...roads('gate_east').slice(1)];
 connections.push({id:13,from:'hub',to:'gate_east',points:east});
 // Keep the service POI itself and join its approach to the closest new dam road.
 const poi=node('poi_s52'),route=roads('stvor_dam_service_access_4');let nearest=null;
 for(let i=1;i<route.length;i++){const a=route[i-1],b=route[i],dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((poi.x-a.x)*dx+(poi.z-a.z)*dz)/(dx*dx+dz*dz))),q={x:a.x+t*dx,z:a.z+t*dz},d=Math.hypot(q.x-poi.x,q.z-poi.z);if(!nearest||d<nearest.d)nearest={q,d,index:i};}
 connections.push({id:9,from:'poi_s52',to:'hub',points:[poi,nearest.q,...route.slice(0,nearest.index).reverse()]});
 connections.push({id:10,from:'poi_s34',to:'gate_north_turn',points:[node('poi_s34'),node('hub'),node('gate_north_turn')]});
 let nextId=Math.max(...connections.map(c=>c.id))+1;
 for(const id of gateRoads){const points=roads(id);connections.push({id:nextId++,from:id,to:id+'_turn',points:points.slice(1).reverse()});connections.push({id:nextId++,from:id+'_turn',to:'hub',points:[points[1],points[0]]});}
 navigation.connections=connections.sort((a,b)=>a.id-b.id);p.navigation=navigation;
 const semanticIds=new Set(navigation.nodes.map(n=>n.id));nav.nodes=nav.nodes.filter(n=>!n.id.startsWith('surface_'));nav.links=nav.links.filter(l=>semanticIds.has(l[0])&&semanticIds.has(l[1]));
 // Every source-link is represented by a real path below; remove direct links
// for those pairs so the server cannot choose the old straight shoreline chord.
 const pair=(a,b)=>[a,b].sort().join('\0'),pathPairs=new Set(connections.map(c=>pair(c.from,c.to)));nav.links=nav.links.filter(l=>!pathPairs.has(pair(...l)));
 const step=definition.grid?.step||2;
 function positioned(n,q){const y=height(q.x,q.z);assert(Number.isFinite(y),'Navigation lacks saved ground '+n.id);return{...n,x:q.x,z:q.z,y:y+.1,tx:Math.min(Math.round(p.width/step)-1,Math.max(0,Math.floor((q.x+p.width/2)/step))),tz:Math.min(Math.round(p.depth/step)-1,Math.max(0,Math.floor((q.z+p.depth/2)/step)))};}
 nav.nodes=nav.nodes.map(n=>moved.has(n.id)?positioned(n,moved.get(n.id)):n);
 let checked=0;const surface=require('../src/server/sector-surface');
 for(const c of connections){const ids=[c.from];for(let i=1;i<c.points.length-1;i++){const q=c.points[i],id='surface_reservoir_'+c.id+'_'+i;nav.nodes.push(positioned({id},q));ids.push(id);}ids.push(c.to);
  for(let i=1;i<ids.length;i++)nav.links.push([ids[i-1],ids[i]]);
  if([9,10,13].includes(c.id)||c.id>=14)for(let i=1;i<c.points.length;i++){if(c.id===13&&i>=roads('stvor_dam_service_access_4').length)continue;const a=c.points[i-1],b=c.points[i],n=Math.max(1,Math.ceil(Math.hypot(b.x-a.x,b.z-a.z)));for(let j=0;j<=n;j++){const q={x:a.x+(b.x-a.x)*j/n,z:a.z+(b.z-a.z)*j/n};assert(nativeHeight(q.x,q.z)!==null,'Navigation has missing support');assert(!surface.isWaterAt(p,q.x,q.z),'Navigation overlaps water '+c.id);checked++;}}
 }
 definition.zone.nav=nav;
 return{semanticNodes:navigation.nodes.length,definitionNodes:nav.nodes.length,connections:connections.length,dryPathSamples:checked,spawnAndGatesUnchanged:true};
}
function nativeAudit(p,packet,plan,hydro){
 const height=require('./lib/saved-road-ground').sampler(packet).height;
 const contour=hydro.reservoir.contour.map(q=>({x:(q.x-p.mapMinX-p.mapSpan/2)*p.width/p.mapSpan,z:(p.mapMinY+p.mapSpan/2-q.y)*p.depth/p.mapSpan}));
 const waterDistance=q=>Math.min(...contour.map((a,i)=>segmentDistance(q,a,contour[(i+1)%contour.length])));
 const surface=require('../src/server/sector-surface'),roads=[];
 for(const a of plan.roads){const r=p.roads.find(r=>r.id===a.id),row={id:r.id,samples:0,boundaryClipped:0,missing:0,wet:0,maximumNewGrade:0,maximumNewCrossfall:0,minimumShoreRibbonEdgeMetres:Infinity,blockerCandidates:[]};const blockers=new Set();
  for(let i=1;i<r.points.length;i++){const A=r.points[i-1],B=r.points[i],dx=B.x-A.x,dz=B.z-A.z,len=Math.hypot(dx,dz),steps=Math.max(1,Math.ceil(len/plan.limits.stepMetres));assert(len>1e-8,'Duplicate road control');let previous=null;
   for(let j=0;j<=steps;j++){const t=j/steps,q={x:A.x+dx*t,z:A.z+dz*t},heights=[];
    for(const side of [-1,-.5,0,.5,1]){const v={x:q.x-dz/len*r.halfWidth*side,z:q.z+dx/len*r.halfWidth*side};if(Math.abs(v.x)>p.width/2+1e-7||Math.abs(v.z)>p.depth/2+1e-7){row.boundaryClipped++;continue;}const h=height(v.x,v.z);row.samples++;if(h===null){row.missing++;continue;}heights.push(h);
     row.minimumShoreRibbonEdgeMetres=Math.min(row.minimumShoreRibbonEdgeMetres,waterDistance(v));if(inside(v,contour)||surface.isWaterAt(p,v.x,v.z))row.wet++;
     if(i<=a.newSegmentCount)for(let k=0;k<packet.blockers.length;k++){const b=packet.blockers[k];if(b.name==='SectorWaterBarrier')continue;if(v.x>=b.min[0]-.3&&v.x<=b.max[0]+.3&&v.z>=b.min[2]-.3&&v.z<=b.max[2]+.3&&b.max[1]>h+.12&&b.min[1]<h+1.8)blockers.add(k);}
    }
    if(i<=a.newSegmentCount&&heights.length===5){row.maximumNewCrossfall=Math.max(row.maximumNewCrossfall,Math.abs(heights[0]-heights[4])/(r.halfWidth*2));if(previous)for(let k=0;k<5;k++)row.maximumNewGrade=Math.max(row.maximumNewGrade,Math.abs(heights[k]-previous[k])/(len/steps));previous=heights;}
   }
  }
  row.blockerCandidates=[...blockers].map(i=>({index:i,...packet.blockers[i]}));
  assert.equal(row.missing,0,'Native support missing '+r.id);assert.equal(row.wet,0,'Road overlaps water '+r.id);assert(row.maximumNewGrade<=plan.limits.maxNewGrade,'New native road grade '+r.id+' '+row.maximumNewGrade);assert(row.maximumNewCrossfall<=plan.limits.maxNewCrossfall,'New native crossfall '+r.id+' '+row.maximumNewCrossfall);
  const shoreMin=r.id==='stvor_dam_service_access_4'?plan.limits.minDamApproachShoreEdgeMetres:plan.limits.minOrdinaryShoreEdgeMetres;assert(row.minimumShoreRibbonEdgeMetres>=shoreMin,'Road still within prohibited shore strip '+r.id);roads.push(row);
 }
 return {actualSavedGround:true,roads,blockerBoundsAreBroadphaseOnly:true,actualMaskAuditPending:true,runtimeMovementAccepted:false};
}
function proveHeights(before,after,field,packet){const surface=require('../src/server/sector-surface'),n=before.terrainSegments||128;let count=0;const same=(x,z)=>{assert.equal(surface.outdoorGroundHeight(before,field,x,z),surface.outdoorGroundHeight(after,field,x,z),'Physical terrain changed at '+x+','+z);count++;};
 for(let z=0;z<=n;z++)for(let x=0;x<=n;x++)same(Math.fround((x/n-.5)*before.width),Math.fround((z/n-.5)*before.depth));for(const v of packet.vertices)same(v[0],v[2]);return{unchangedOutdoorHeightSamples:count,actualColliderVertices:packet.vertices.length,exactEquality:true};}
function stage({work=DEFAULT_WORK,planPath=path.join(work,'reservoir-road-junction.candidate.json'),write=false,reuseNativeProof=null}={}){
 const bytes=fs.readFileSync(path.join(root,main)),c=JSON.parse(bytes),oldHash=c.sourceHash,packet=read(path.join(work,'saved-ground.json'));
 assert.equal(fs.readFileSync(path.join(root,mirror),'utf8'),bytes.toString(),'Client/server source differs');
 let plan;if(fs.existsSync(planPath))plan=read(planPath);else{assert(!write,'Reviewed authored plan required for publication');plan=createPlan(c,packet);fs.writeFileSync(planPath,JSON.stringify(plan,null,2)+'\n');}
 assert.equal(oldHash,plan.sourceCatalogHash,'Source changed since reviewed plan');if(!reuseNativeProof)assert.equal(packet.sourceHash,oldHash);assert.equal(digest(packet),plan.nativeGroundSHA256);assert(packet.actualSavedGround);assert.equal(fileHash(path.join(root,'unity-client',packet.scenePath)),plan.sceneSHA256,'Native scene changed');assert.equal(fileHash(path.join(root,'unity-client',packet.meshAssetPath)),plan.meshAssetSHA256,'Native mesh changed');
 const L=require('../src/server/sector-ground-lattice'),G=require('../src/server/sector-soil-grading'),soil=require('./lib/sector-soil-grading-producer'),refine=require('./refine-stvor-dam-shores');
 L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(refine.verifyMarker(c));
 const before=structuredClone(c.profiles.find(p=>p.zoneId===plan.zoneId));let reuse=null;
 if(reuseNativeProof){
  const receipt=read(reuseNativeProof), physical=p=>({...omit(p,['roads','roadHub','navigation','groundLattice','soilGrading','physicalEarthworkRoads']),earthworkRoads:p.physicalEarthworkRoads||p.roads});
  assert.equal(receipt.passed,true);const inherited=c.reservoirRoadJunction?.unchangedTerrain?.reusedNativeProof;if(receipt.candidateSourceHash!==oldHash){assert(inherited,'No retained native proof provenance');assert.equal(inherited.receiptSHA256,fileHash(reuseNativeProof),'Retained native proof changed');} assert.equal(receipt.sourceCatalogHash,packet.sourceHash);assert.equal(receipt.nativeGroundSHA256,digest(packet));assert.equal(receipt.nativeGroundAssetSHA256,fileHash(path.join(root,'unity-client',packet.meshAssetPath)));assert.equal(receipt.codeHash,L.codeHash());assert.equal(receipt.maxOutdoorHeightDelta,0);
  for(const[name,hash]of Object.entries(receipt.compiledSourceFiles))assert.equal(fileHash(path.join(root,'unity-client/Assets/Scripts/World',name)),hash,'Proven native height source changed');
  assert.deepEqual(physical(before),physical(packet.profile),'Native physical source differs from measured receipt');
  reuse={schema:'roa.literalNativeTerrainProofReuse.v1',originalNativeCandidateSourceHash:receipt.candidateSourceHash,receiptSHA256:fileHash(reuseNativeProof),directPredecessor:oldHash,originalPhysicalSHA256:digest(physical(packet.profile)),currentPhysicalSHA256:digest(physical(before)),sameNativeGroundAsset:true,sameCompiledHeightSources:true};
 }else assert.deepEqual(before,packet.profile,'Native export profile changed');
 const profilePayload=new Map(c.profiles.map(p=>[p.zoneId,digest(omit(p,['groundLattice','soilGrading']))]));
 const lattice=new Map(c.profiles.filter(p=>p.groundLattice).map(p=>[p.zoneId,digest(omit(p.groundLattice,['geometryHash','profileGeometryHash','codeHash']))]));
 const soils=new Map(c.profiles.filter(p=>p.soilGrading).map(p=>[p.zoneId,digest(omit(p.soilGrading,['parentSHA256','geometrySHA256']))]));
 const refinement=digest(omit(c.stvorDamCleanupNativeRefinement,['geometryHash','zones'])),refRows=new Map(c.stvorDamCleanupNativeRefinement.zones.map(r=>[r.zoneId,digest(omit(r,['fingerprint']))]));
 const p=applyRoads(c.profiles,plan);assert.deepEqual(omit(p,['roads','roadHub','physicalEarthworkRoads']),omit(before,['roads','roadHub','physicalEarthworkRoads']),'Foreign profile source changed');assert.deepEqual(p.physicalEarthworkRoads,before.physicalEarthworkRoads||before.roads);
 const heightProof=reuse?{exactEquality:true,reusedNativeProof:reuse}:proveHeights(before,p,c.relief,packet),native=nativeAudit(p,packet,plan,read(path.join(root,'data/kromka/stvor-hydrology.json'))),defPath='data/zones/authored/'+plan.zoneId+'.json',definition=read(path.join(root,defPath)),definitionSHA256=fileHash(path.join(root,defPath)),navigation=(()=>{if(reuse)p.navigation=structuredClone(packet.profile.navigation);return relocateNavigation(p,definition,packet,plan);})();
 const bindings=soil.currentSourceBindings(c);for(const p of c.profiles)if(p.soilGrading){assert.equal(bindings.profiles.get(p.zoneId).profileSHA256,p.soilGrading.profileSHA256,'Road edit changed accepted soil owner');p.soilGrading={...p.soilGrading,parentSHA256:bindings.parentSHA256};Object.assign(p.soilGrading,G.hashes(p.soilGrading));assert.equal(digest(omit(p.soilGrading,['parentSHA256','geometrySHA256'])),soils.get(p.zoneId));}
 const geometryHash=L.geometryHash(c),codeHash=L.codeHash();for(const p of c.profiles)if(p.groundLattice){p.groundLattice={...p.groundLattice,geometryHash,profileGeometryHash:L.profileGeometryHash(p,geometryHash),codeHash};assert.equal(digest(omit(p.groundLattice,['geometryHash','profileGeometryHash','codeHash'])),lattice.get(p.zoneId),'Native ground payload changed');}
 for(const r of c.stvorDamCleanupNativeRefinement.zones){assert.equal(digest(omit(r,['fingerprint'])),refRows.get(r.zoneId));r.fingerprint=refine.fingerprint(c.profiles.find(p=>p.zoneId===r.zoneId));}c.stvorDamCleanupNativeRefinement.geometryHash=geometryHash;assert.equal(digest(omit(c.stvorDamCleanupNativeRefinement,['geometryHash','zones'])),refinement);
 for(const p of c.profiles)if(p.zoneId!==plan.zoneId)assert.equal(digest(omit(p,['groundLattice','soilGrading'])),profilePayload.get(p.zoneId),'Foreign profile changed '+p.zoneId);
 L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(refine.verifyMarker(c));
 c.reservoirRoadJunction={schema:'roa.installedReservoirRoadJunction.v1',sourceCatalogHash:oldHash,planSHA256:digest(plan),zoneId:plan.zoneId,unchangedTerrain:heightProof,nativeMovementAccepted:false};const {sourceHash:unused,...body}=c;c.sourceHash=digest(body);
 definition.sectorSurfaceVersion=c.sourceHash;
 const output=JSON.stringify(c)+'\n',report={schema:'roa.reservoirRoadJunctionProof.v1',sourceCatalogHash:oldHash,candidateSourceHash:c.sourceHash,planSHA256:digest(plan),codeHash,write,heightProof,native,navigation,reboundNativeCaches:lattice.size,unchangedNativePayloads:lattice.size,reboundSoilParents:soils.size,canonicalPublication:false,runtimeMovementAccepted:false};
 fs.writeFileSync(path.join(work,'candidate-sector-surfaces.json'),output);fs.writeFileSync(path.join(work,'candidate-profile.json'),JSON.stringify({sourceHash:c.sourceHash,profile:p})+'\n');fs.writeFileSync(path.join(work,'source-proof.json'),JSON.stringify(report,null,2)+'\n');
 fs.writeFileSync(path.join(work,'native-equivalence-input.json'),JSON.stringify({schema:'roa.reservoirRoadJunctionNativeEquivalence.v1',sourceCatalogHash:oldHash,candidateSourceHash:c.sourceHash,nativeGroundSHA256:plan.nativeGroundSHA256,codeHash,checkedActualVertices:packet.vertices.length,checkedRegularVertices:((before.terrainSegments||128)+1)**2},null,2)+'\n');
 fs.writeFileSync(path.join(work,'candidate-definition.json'),JSON.stringify(definition,null,2)+'\n');
 if(write){if(!reuse){const receipt=read(path.join(work,'native-equivalence.json'));assert.equal(receipt.schema,'roa.reservoirRoadJunctionNativeEquivalence.v1');assert.equal(receipt.passed,true);assert.equal(receipt.sourceCatalogHash,oldHash);assert.equal(receipt.candidateSourceHash,c.sourceHash);assert.equal(receipt.nativeGroundSHA256,plan.nativeGroundSHA256);assert.equal(receipt.codeHash,codeHash);assert.equal(receipt.maxOutdoorHeightDelta,0);assert.equal(receipt.checkedActualVertices,packet.vertices.length);assert.equal(receipt.checkedRegularVertices,((before.terrainSegments||128)+1)**2);assert.equal(receipt.unchangedGeometry,true);}else{assert.equal(fileHash(reuseNativeProof),reuse.receiptSHA256);assert.equal(reuse.originalPhysicalSHA256,reuse.currentPhysicalSHA256);}assert.equal(read(path.join(root,main)).sourceHash,oldHash,'Live source changed during proof');assert.equal(fileHash(path.join(root,main)),crypto.createHash('sha256').update(bytes).digest('hex'));assert.equal(fs.readFileSync(path.join(root,mirror),'utf8'),bytes.toString());assert.equal(fileHash(path.join(root,defPath)),definitionSHA256,'Live definition changed during proof');
  const authored='data/kromka/reservoir-road-junction.json';for(const f of [main,mirror,defPath,...(fs.existsSync(path.join(root,authored))?[authored]:[])]){const backup=path.join(work,'before-publication',f);assert(!fs.existsSync(backup),'Publication backup exists');fs.mkdirSync(path.dirname(backup),{recursive:true});fs.copyFileSync(path.join(root,f),backup);}
  fs.writeFileSync(path.join(root,authored),JSON.stringify(plan,null,2)+'\n');for(const f of [main,mirror])fs.writeFileSync(path.join(root,f),output);fs.writeFileSync(path.join(root,defPath),JSON.stringify(definition,null,2)+'\n');
  report.canonicalPublication=true;fs.writeFileSync(path.join(work,'source-proof.json'),JSON.stringify(report,null,2)+'\n');
 }
 return report;
}
if(require.main===module){const args=process.argv.slice(2);assert(args.includes('--plan')!==args.includes('--write'),'Use exactly one of --plan or --write');const at=args.indexOf('--plan-file'),wi=args.indexOf('--work'),ri=args.indexOf('--reuse-native-proof');const report=stage({write:args.includes('--write'),...(ri>=0?{reuseNativeProof:args[ri+1]}:{}),...(at>=0?{planPath:args[at+1]}:{}),...(wi>=0?{work:args[wi+1]}:{})});console.log(JSON.stringify(report,null,2));}
module.exports={assertInstalled,createPlan,applyRoads,relocateNavigation,nativeAudit,proveHeights,stage,digest,roadShape};
