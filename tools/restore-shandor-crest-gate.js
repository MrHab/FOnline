'use strict';
// Restore the existing concrete passage, without introducing a bridge or fill.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..'),work='D:/FOnline-work-runtime/shandor-repair';
const hash=v=>crypto.createHash('sha256').update(typeof v==='string'||Buffer.isBuffer(v)?v:JSON.stringify(v)).digest('hex');
const read=file=>JSON.parse(fs.readFileSync(path.join(root,file),'utf8'));
const omit=(v,keys)=>Object.fromEntries(Object.entries(v).filter(([k])=>!keys.includes(k)));
const ids=['z_09_13','z_10_13'],pair=ids.join('|'),along=.90625;
const main='data/kromka/sector-surfaces.json',mirror='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json';
function run(write=false){
 const bytes=fs.readFileSync(path.join(root,main));assert(bytes.equals(fs.readFileSync(path.join(root,mirror))));
 const c=JSON.parse(bytes),sourceHash=c.sourceHash;
 const graph=read('data/kromka/zone-graph.json'),overrides=read('data/kromka/zone-graph.overrides.json');
 if(c.gateBindings.some(g=>g.a===ids[0]&&g.b===ids[1])){assert(graph.zones.find(z=>z.id===ids[0]).edges.east.open);console.log('Shandor concrete gate already installed');return;}
 const packet=read('unity-client/Library/ShandorRepair/routes.json');
 const proof=read('unity-client/Library/ShandorRepair/walk-result.json');
 assert(proof.passed&&proof.routes.length===12,'Original native capsule must pass both directions and three lanes first');
 assert.equal(proof.inputSHA256,hash(fs.readFileSync(path.join(root,'unity-client/Library/ShandorRepair/routes.json'))),'Walk proof belongs to different paths');
 const L=require('../src/server/sector-ground-lattice'),surface=require('../src/server/sector-surface'),refinement=require('./refine-stvor-dam-shores');
 L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(refinement.verifyMarker(c));
 const retained=new Map(c.profiles.map(p=>[p.zoneId,hash(omit(p,['groundLattice','soilGrading']))]));
 const lattice=new Map(c.profiles.filter(p=>p.groundLattice).map(p=>[p.zoneId,hash(omit(p.groundLattice,['geometryHash','profileGeometryHash']))]));
 const definitions=new Map(),invariance=[];
 const {sampler}=require('./lib/saved-road-ground');
 for(const row of packet.routes){
  const id=row.zoneId,p=c.profiles.find(p=>p.zoneId===id),before=structuredClone(p),def=read('data/zones/authored/'+id+'.json');
  assert(ids.includes(id)&&!p.soilGrading);const side=id===ids[0]?'east':'west',sign=side==='east'?1:-1,other=ids.find(v=>v!==id);
  const survey=read('unity-client/Library/ShandorRepair/'+id+'.json');
  const supports=survey.meshes.filter(m=>!m.name.startsWith('SectorWater')).map(sampler);
  const height=(x,z)=>{const values=supports.map(s=>s.height(x,z)).filter(h=>h!==null);assert(values.length,'Missing saved ground');return Math.max(...values);};
  const point=v=>({tx:Math.max(0,Math.min(159,Math.floor((v.x+160)/2))),tz:Math.max(0,Math.min(159,Math.floor((v.z+160)/2))),x:v.x,y:height(v.x,v.z)+.1,z:v.z});
  const gate={side,along,entry:{x:sign*141,z:130},gate:{x:sign*151,z:130},boundary:{x:sign*160,z:130},requiresCrossing:false};
  p.gates.push(gate);
  const full=row.points.map(q=>({...q}));full[full.length-1]={...gate.boundary};
  // On the western side, use the already existing service road to its end.
  // Only its final concrete connection is a new road, not a duplicate route.
  const roadPoints=id===ids[0]?full.slice(-4):full;
  const road={id:'gate_'+side,type:'track',halfWidth:1.2,a:roadPoints[0],b:roadPoints.at(-1),points:roadPoints};
  assert(!p.roads.some(r=>r.id===road.id));p.roads.push(road);
  const named={id:road.id,source:{...gate.boundary},...gate.boundary,y:height(gate.boundary.x,gate.boundary.z)+.1};
  p.navigation.nodes.push(named);p.navigation.sourceLinks.push(['hub',road.id]);
  p.navigation.connections.push({id:Math.max(-1,...p.navigation.connections.map(r=>r.id))+1,from:'hub',to:road.id,points:full});
  let last='hub';
  for(let i=1;i<full.length;i++){
   const name=i===full.length-1?road.id:'surface_restored_'+side+'_'+i;
   def.zone.nav.nodes.push({id:name,...point(full[i])});def.zone.nav.links.push([last,name]);last=name;
  }
  def.surfaceSource.navLinks.push(['hub',road.id]);
  def['entryFrom'+side[0].toUpperCase()+side.slice(1)]=point(gate.entry);
  const target=graph.zones.find(z=>z.id===other),opposite=side==='east'?'West':'East';
  def.transitions.push({id:road.id,type:'zoneGate',auto:true,direction:side,label:target.title,to:other,entryKey:'entryFrom'+opposite,...point(gate.gate),radius:5,halfWidthTiles:3,targetMode:target.mode,road:true});
  def.zone.gates.push({dir:side,to:other,...point(gate.gate),halfWidthTiles:3,road:true});
  const edge=graph.zones.find(z=>z.id===id).edges[side];assert.equal(edge.to,other);Object.assign(edge,{open:true,along});
  // Gate/road metadata must not change the existing physical soil. Check every
  // actual saved vertex, including irregular shoreline refinement cells.
  let samples=0;
  for(const mesh of survey.meshes.filter(m=>m.name==='Ground_EDITABLE'))for(const v of mesh.vertices){
   assert.equal(surface.outdoorGroundHeight(before,c.relief,v[0],v[2]),surface.outdoorGroundHeight(p,c.relief,v[0],v[2]),'New gate changes the soil '+id);samples++;
  }
  assert.equal(hash(omit(before,['roads','gates','navigation'])),hash(omit(p,['roads','gates','navigation'])));
  invariance.push({zoneId:id,unchangedHeightSamples:samples});definitions.set(id,def);
 }
 c.gateBindings.push({a:ids[0],b:ids[1],side:'east',along,requiresCrossing:false});
 overrides.closedEdges=overrides.closedEdges.filter(v=>v!==pair);overrides.gatePositions[pair]=along;
 const soil=require('./lib/sector-soil-grading-producer'),G=require('../src/server/sector-soil-grading'),bindings=soil.currentSourceBindings(c);
 for(const p of c.profiles)if(p.soilGrading){assert.equal(bindings.profiles.get(p.zoneId).profileSHA256,p.soilGrading.profileSHA256);const numerical=hash(omit(p.soilGrading,['parentSHA256','geometrySHA256']));p.soilGrading={...p.soilGrading,parentSHA256:bindings.parentSHA256};Object.assign(p.soilGrading,G.hashes(p.soilGrading));assert.equal(hash(omit(p.soilGrading,['parentSHA256','geometrySHA256'])),numerical);}
 const geometryHash=L.geometryHash(c);
 for(const p of c.profiles)if(p.groundLattice){p.groundLattice={...p.groundLattice,geometryHash,profileGeometryHash:L.profileGeometryHash(p,geometryHash)};assert.equal(hash(omit(p.groundLattice,['geometryHash','profileGeometryHash'])),lattice.get(p.zoneId));}
 for(const row of c.stvorDamCleanupNativeRefinement.zones)row.fingerprint=refinement.fingerprint(c.profiles.find(p=>p.zoneId===row.zoneId));
 c.stvorDamCleanupNativeRefinement.geometryHash=geometryHash;L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(refinement.verifyMarker(c));
 for(const p of c.profiles)if(!ids.includes(p.zoneId))assert.equal(hash(omit(p,['groundLattice','soilGrading'])),retained.get(p.zoneId));
 const {sourceHash:unused,...body}=c;c.sourceHash=hash(body);
 // The adjacent reservoir scene shares the finish but retains its exact soil.
 definitions.set('z_10_14',read('data/zones/authored/z_10_14.json'));
 for(const def of definitions.values())def.sectorSurfaceVersion=c.sourceHash;
 const overviewFile='unity-client/Assets/Resources/RealmOfAshes/WorldMapOverview.json',overview=read(overviewFile);
 for(const z of overview.zones||[])if(ids.includes(z.id)){
  const side=z.id===ids[0]?'east':'west';if(z.edges?.[side])Object.assign(z.edges[side],{open:true,along});
  if(typeof z.gates==='string'&&!z.gates.includes(side[0]))z.gates+=side[0];
 }
 const outputs=new Map([[main,JSON.stringify(c)+'\n'],[mirror,JSON.stringify(c)+'\n'],['data/kromka/zone-graph.json',JSON.stringify(graph,null,2)+'\n'],['data/kromka/zone-graph.overrides.json',JSON.stringify(overrides,null,2)+'\n'],[overviewFile,JSON.stringify(overview)+'\n'],...[...definitions].map(([id,d])=>['data/zones/authored/'+id+'.json',JSON.stringify(d,null,2)+'\n'])]);
 fs.mkdirSync(work,{recursive:true});
 for(const[file,text]of outputs){const candidate=path.join(work,'candidate',file);fs.mkdirSync(path.dirname(candidate),{recursive:true});fs.writeFileSync(candidate,text);}
 const topology=require('./lib/road-network-topology').audit(c,graph);assert.equal(topology.components.length,1,'Road network disconnected');assert.equal(topology.unpairedGates.length,0,'New gate lacks a road partner');
 if(write){assert.equal(read(main).sourceHash,sourceHash);for(const[file,text]of outputs){const backup=path.join(work,'before-gate',file);fs.mkdirSync(path.dirname(backup),{recursive:true});assert(!fs.existsSync(backup),'Inspect previous publication before retrying');fs.copyFileSync(path.join(root,file),backup);fs.writeFileSync(path.join(root,file),text);}}
 fs.writeFileSync(work+'/gate-publication.json',JSON.stringify({written:write,sourceHash:c.sourceHash,invariance,components:topology.components.length,walkProofSHA256:hash(proof)},null,2));
 console.log(JSON.stringify({written:write,sourceHash:c.sourceHash,invariance,components:topology.components.length}));
}
if(require.main===module)run(process.argv.includes('--write'));
module.exports={run};
