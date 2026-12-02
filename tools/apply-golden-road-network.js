'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const {digest,apply}=require('./lib/world-road-network-plan');
const work=process.env.ROA_ROAD_NETWORK_WORK||'D:/FOnline-work-runtime/road-network-oct25',root=path.resolve(__dirname,'..');
const read=f=>JSON.parse(fs.readFileSync(f)),fileSHA=f=>crypto.createHash('sha256').update(fs.readFileSync(f)).digest('hex');
const omit=(v,keys)=>Object.fromEntries(Object.entries(v).filter(([k])=>!keys.includes(k)));
function publish(write=false){
 const main=path.join(root,'data/kromka/sector-surfaces.json'),mirror=path.join(root,'unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json'),planFile=path.join(root,'data/kromka/world-road-network-plan.json'),defFile=path.join(root,'data/zones/authored/z_10_10.json');
 const guarded=[main,mirror,planFile,defFile,...['z_04_12','z_08_08','z_09_11','z_15_02'].map(id=>path.join(root,'data/zones/authored/'+id+'.json')),...['golden-road-candidates.json','golden-native-ground.json','golden-candidates-native-report.json','candidate-golden-definition.json'].map(f=>path.join(work,f)),path.join(root,'unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset')];
 const admitted=new Map(guarded.map(f=>[f,fileSHA(f)]));
 const c=read(main),plan=read(planFile),candidate=read(work+'/golden-road-candidates.json'),packet=read(work+'/golden-native-ground.json'),proof=read(work+'/golden-candidates-native-report.json'),definition=read(work+'/candidate-golden-definition.json');
 assert(!plan.legacyAdapter,'Legacy adapter already installed; inspect accepted publication');assert.equal(c.worldRoadNetwork.planSHA256,digest(plan));
 assert.equal(fs.readFileSync(main,'utf8'),fs.readFileSync(mirror,'utf8'));assert(proof.nativeAccepted&&proof.routes.length===4&&proof.auxiliaryRoutes.length===candidate.auxiliaryRoutes.length&&proof.auxiliaryRoutes.length>=4);
 assert.equal(proof.nativeGroundFileSHA256,fileSHA(work+'/golden-native-ground.json'),'Native support export changed after replay');
 for(const[key,file]of[['candidateFileSHA256',work+'/golden-road-candidates.json'],['candidateDefinitionFileSHA256',work+'/candidate-golden-definition.json'],['oldDefinitionFileSHA256',defFile],['canonicalReliefAssetSHA256',path.join(root,'unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset')]])assert.equal(proof[key],fileSHA(file),'Native Golden proof input changed '+key);
 assert.equal(packet.canonicalReliefAssetSHA256,proof.canonicalReliefAssetSHA256);assert.equal(packet.oldDefinitionFileSHA256,proof.oldDefinitionFileSHA256);assert.equal(candidate.fieldSHA256,digest(c.relief));
 const L=require('../src/server/sector-ground-lattice'),G=require('../src/server/sector-soil-grading'),soil=require('./lib/sector-soil-grading-producer'),refine=require('./refine-stvor-dam-shores'),surface=require('../src/server/sector-surface');
 L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(refine.verifyMarker(c));
 const p=c.profiles.find(p=>p.zoneId==='z_10_10'),before=structuredClone(p);assert.equal(digest(p),candidate.profileSHA256);assert.equal(digest(read(defFile)),candidate.definitionSHA256);
 const numericCaches=new Map(c.profiles.filter(p=>p.groundLattice).map(p=>[p.zoneId,digest(omit(p.groundLattice,['geometryHash','profileGeometryHash']))]));
 const numericSoils=new Map(c.profiles.filter(p=>p.soilGrading).map(p=>[p.zoneId,digest(omit(p.soilGrading,['parentSHA256','geometrySHA256']))]));
 const foreign=new Map(c.profiles.filter(q=>q!==p).map(q=>[q.zoneId,digest(omit(q,['groundLattice','soilGrading']))]));
 const roads=[...candidate.routes.filter(r=>r.transport==='pedestrian').map(r=>({...r,id:'gate_'+r.side})),...candidate.auxiliaryRoutes.map(r=>({...r,id:r.id||'golden_aux_'+r.from+'__'+r.to})),...proof.changedAdjacentLinks.map(r=>{assert(r.nativeAccepted);return{id:'golden_'+r.id,points:r.points,radius:r.radius};})].map(r=>({id:r.id,type:'track',halfWidth:r.radius,a:r.points[0],b:r.points.at(-1),points:r.points,blocked:false}));
 assert.equal(new Set(roads.map(r=>r.id)).size,roads.length);
 plan.legacyAdapter={zoneId:p.zoneId,transport:'pedestrian',sourceProfileSHA256:digest(p),sourceDefinitionSHA256:candidate.definitionSHA256,fieldSHA256:candidate.fieldSHA256,roads};
 const changes=apply(c.profiles,plan);let checked=0;const n=256;
 const same=(x,z)=>{assert.equal(surface.outdoorGroundHeight(before,c.relief,x,z),surface.outdoorGroundHeight(p,c.relief,x,z),'Golden road paint changes actual earth '+x+','+z);checked++;};
 for(let j=0;j<=n;j++)for(let i=0;i<=n;i++)same(Math.fround((i/n-.5)*p.width),Math.fround((j/n-.5)*p.depth));
 for(const v of packet.vertices)same(v[0],v[2]);
 const ground=require('./lib/saved-road-ground').sampler(packet),nav=definition.zone.nav,toPoint=node=>({x:node.x??(node.tx+.5)*2-160,z:node.z??(node.tz+.5)*2-160});
 p.navigation={sourceLinks:nav.links,nodes:nav.nodes.map(node=>{const v=toPoint(node),h=ground.height(v.x,v.z);assert(Number.isFinite(h));return{id:node.id,source:v,...v,y:h+.1};}),connections:nav.links.map(([from,to],id)=>({id,from,to,points:[toPoint(nav.nodes.find(n=>n.id===from)),toPoint(nav.nodes.find(n=>n.id===to))]}))};
 const bindings=soil.currentSourceBindings(c);
 for(const q of c.profiles)if(q.soilGrading){assert.equal(bindings.profiles.get(q.zoneId).profileSHA256,q.soilGrading.profileSHA256);q.soilGrading={...q.soilGrading,parentSHA256:bindings.parentSHA256};Object.assign(q.soilGrading,G.hashes(q.soilGrading));assert.equal(digest(omit(q.soilGrading,['parentSHA256','geometrySHA256'])),numericSoils.get(q.zoneId));}
 const geometryHash=L.geometryHash(c);
 for(const q of c.profiles)if(q.groundLattice){q.groundLattice={...q.groundLattice,geometryHash,profileGeometryHash:L.profileGeometryHash(q,geometryHash)};assert.equal(digest(omit(q.groundLattice,['geometryHash','profileGeometryHash'])),numericCaches.get(q.zoneId));}
 for(const row of c.stvorDamCleanupNativeRefinement.zones)row.fingerprint=refine.fingerprint(c.profiles.find(q=>q.zoneId===row.zoneId));c.stvorDamCleanupNativeRefinement.geometryHash=geometryHash;
 for(const q of c.profiles)if(q!==p)assert.equal(digest(omit(q,['groundLattice','soilGrading'])),foreign.get(q.zoneId),'Foreign authored source changed');
 L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(refine.verifyMarker(c));
 c.worldRoadNetwork.planSHA256=digest(plan);c.worldRoadNetwork.legacyAdapter={sourceProfileSHA256:candidate.profileSHA256,roads:roads.map(r=>r.id),unchangedOutdoorHeightSamples:checked,nativeSupportSHA256:digest(packet)};
 const{sourceHash:old,...body}=c;c.sourceHash=digest(body);definition.sectorSurfaceVersion=c.sourceHash;
 definition.surfaceSource.goldenRoadNavigation.nativeAccepted=true;
 const topology=require('./lib/road-network-topology').audit(c,read(path.join(root,'data/kromka/zone-graph.json')));assert.equal(topology.components.length,1);assert.equal(topology.unpairedGates.length,0);
 const updates=new Map([[main,JSON.stringify(c)+'\n'],[mirror,JSON.stringify(c)+'\n'],[planFile,JSON.stringify(plan,null,2)+'\n'],[defFile,JSON.stringify(definition,null,2)+'\n']]);
 for(const id of ['z_04_12','z_08_08','z_09_11','z_15_02']){const file=path.join(root,'data/zones/authored/'+id+'.json'),d=read(file);d.sectorSurfaceVersion=c.sourceHash;updates.set(file,JSON.stringify(d,null,2)+'\n');}
 if(write){for(const[file,sha]of admitted)assert.equal(fileSHA(file),sha,'Live input changed during road calculation: '+file);for(const[file]of updates)assert(!fs.existsSync(path.join(work,'before-golden',path.relative(root,file))),'Golden backup exists');for(const[file,text]of updates){const dst=path.join(work,'before-golden',path.relative(root,file));fs.mkdirSync(path.dirname(dst),{recursive:true});fs.copyFileSync(file,dst);fs.writeFileSync(file,text);}}
 fs.writeFileSync(work+'/movement-profiles.json',JSON.stringify({sourceHash:c.sourceHash,profiles:c.profiles.filter(q=>['z_04_12','z_08_08','z_09_11','z_15_02','z_10_10','z_10_09','z_09_10','z_10_11','z_11_10'].includes(q.zoneId))})+'\n');
 fs.writeFileSync(work+'/overview-road-profiles.json',JSON.stringify({profiles:c.profiles.map(q=>({zoneId:q.zoneId,width:q.width,depth:q.depth,gain:q.gain,roads:q.roads}))})+'\n');
 // Only the selected Golden cell is rebuilt. Other cells supply their exact
 // administrative frames; their saved geometry is retained by the partial baker.
 const frameKeys=['zoneId','locationId','region','width','depth','mapMinX','mapMinY','mapSpan','gain','datum'];
 fs.writeFileSync(work+'/golden-overview-input.json',JSON.stringify({sourceHash:c.sourceHash,selectedZone:p.zoneId,profiles:c.profiles.map(q=>Math.abs(q.mapMinX-p.mapMinX)<=p.mapSpan&&Math.abs(q.mapMinY-p.mapMinY)<=p.mapSpan?q:Object.fromEntries(frameKeys.map(k=>[k,q[k]])))})+'\n');
 const report={write,sourceHash:c.sourceHash,roads:topology.routes,components:topology.components.map(g=>g.length),unpairedGates:topology.unpairedGates,changes,unchangedGoldenTerrainSamples:checked,modelsAndOtherSourcePreserved:true};fs.writeFileSync(work+'/golden-publication-report.json',JSON.stringify(report,null,2));console.log(JSON.stringify(report,null,2));
}
if(require.main===module)publish(process.argv.includes('--write'));
module.exports={publish};
