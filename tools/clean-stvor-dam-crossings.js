'use strict';

// Bounded authored cleanup. No world generator, native export or evidence
// promotion is performed. Changed soil profiles lose their native caches.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const ROOT=path.resolve(__dirname,'..');
const ZONES=['z_09_13','z_10_13','z_10_14'];
const BRIDGES=new Set(['shandor_service_bridge','cascade_inspection_bridge','stvor_shandor_crest_service_deck']);
const CLOSED={z_09_13:[],z_10_13:['south'],z_10_14:['north']};
const PAIRS=['z_10_13|z_10_14'];
const FILES=['data/kromka/sector-surfaces.json','unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json','data/kromka/sector-engineering.json','data/kromka/open-world-alife.json','data/kromka/zone-graph.json','data/kromka/zone-graph.overrides.json','unity-client/Assets/Resources/RealmOfAshes/WorldMapOverview.json',...ZONES.map(id=>`data/zones/authored/${id}.json`)];
const sha=x=>crypto.createHash('sha256').update(typeof x==='string'||Buffer.isBuffer(x)?x:JSON.stringify(x)).digest('hex');
const read=file=>fs.readFileSync(path.join(ROOT,file),'utf8');
const removedRoad=id=>typeof id==='string'&&id.startsWith('stvor_dam_crest_');
const closedNode=(id,sides)=>sides.some(s=>id===`gate_${s}`||id===`gate_${s}_turn`||id.startsWith(`surface_gate_${s}_`));
const closedCorridor=id=>Object.entries(CLOSED).some(([z,sides])=>sides.some(s=>id===`${z}_gate_${s}`));
function serialize(value,original){
 const match=/\r?\n( +)"/.exec(original),newline=original.includes('\r\n')?'\r\n':'\n';
 return (JSON.stringify(value,null,match?match[1].length:undefined)+'\n').replace(/\n/g,newline);
}
function auditBoundaries(before,after){
 const factory=require('./lib/sector-indexed-ground-authoring').createIndexedGroundAuthoringSampler;
 const surface=require('../src/server/sector-surface'),F=Math.fround;
 const add=(a,b)=>F(F(a)+F(b)),sub=(a,b)=>F(F(a)-F(b)),mul=(a,b)=>F(F(a)*F(b)),div=(a,b)=>F(F(a)/F(b));
 const sorted=c=>c.profiles.slice().sort((a,b)=>a.mapMinY-b.mapMinY||a.mapMinX-b.mapMinX),old=sorted(before),current=sorted(after);
 const xy=c=>factory({profiles:c.profiles.map(p=>({...p,hasGroundLattice:false,surfacePatches:[]}))});
 const oldXY=xy(before),newXY=xy(after),edges=new Map();
 for(const id of ZONES){const p=after.profiles.find(p=>p.zoneId===id);for(const [side,dx,dy,opposite]of [['north',0,-20,'south'],['south',0,20,'north'],['west',-20,0,'east'],['east',20,0,'west']]){edges.set(id+'/'+side,[id,side]);const q=after.profiles.find(q=>q.mapMinX===p.mapMinX+dx&&q.mapMinY===p.mapMinY+dy);if(q)edges.set(q.zoneId+'/'+opposite,[q.zoneId,opposite]);}}
 const height=(catalog,owners,p,x,z)=>{const wx=add(p.mapMinX,mul(add(div(x,p.width),.5),p.mapSpan)),wy=add(p.mapMinY,mul(sub(.5,div(z,p.depth)),p.mapSpan)),q=owners.find(q=>wx>=q.mapMinX-.00001&&wx<=q.mapMinX+q.mapSpan+.00001&&wy>=q.mapMinY-.00001&&wy<=q.mapMinY+q.mapSpan+.00001)||p,sx=mul(sub(div(sub(wx,q.mapMinX),q.mapSpan),.5),q.width),sz=mul(sub(.5,div(sub(wy,q.mapMinY),q.mapSpan)),q.depth);return surface.outdoorGroundHeight(q,catalog.relief,sx,sz)/q.gain+q.datum;};
 const report={method:'Shared server analytical outdoor soil at Float32 native XY, shoreline pinned; canonical boundary owner selection. No native export or bit acceptance.',samples:0,edges:[],nativeAccepted:false};
 for(const[id,side]of edges.values())for(const n of [128,256]){
  const a=before.profiles.find(p=>p.zoneId===id),b=after.profiles.find(p=>p.zoneId===id);let changed=0,maxWorldDelta=0;
  for(let i=0;i<=n;i++){
   const ix=side==='west'?0:side==='east'?n:i,iz=side==='south'?0:side==='north'?n:i;
   const v=oldXY.vertexXY({...a,terrainSegments:n},ix,iz),w=newXY.vertexXY({...b,terrainSegments:n},ix,iz);
   assert.deepEqual(v,w,'Boundary XY changed '+id+'/'+side);
   const delta=Math.abs(height(before,old,a,v.x,v.z)-height(after,current,b,w.x,w.z));report.samples++;
   if(delta>1e-10){changed++;maxWorldDelta=Math.max(maxWorldDelta,delta);assert(ZONES.includes(id),'Retained neighbour boundary source changed '+id+'/'+side);}
  }
  report.edges.push({zone:id,side,segments:n,samples:n+1,changed,maxWorldDelta});
 }
 return report;
}
function run({write=false,backupDir='D:/FOnline-work-runtime/dam-cleanup-oct24/data-before',reportFile='D:/FOnline-work-runtime/dam-cleanup-oct24/data-cleanup-report.json'}={}){
 const originals=new Map(FILES.map(f=>[f,read(f)]));
 if(write)for(const [file,text]of originals){const target=path.resolve(backupDir,file);assert(target.startsWith(path.resolve(backupDir)+path.sep));fs.mkdirSync(path.dirname(target),{recursive:true});if(!fs.existsSync(target))fs.writeFileSync(target,text);}
 assert.equal(originals.get(FILES[0]),originals.get(FILES[1]),'Server/Unity surface catalogues differ before cleanup');
 // Load placement against the validated current catalogue before editing its
 // shared objects. Its terrain map retains those objects, so all later queries
 // use the actual candidate, including removed bridge support and native caches.
 const placement=require('./lib/lair-placement');
 const catalog=require('../data/kromka/sector-surfaces.json');
 const preserveNative=require('./refine-stvor-dam-shores').verifyMarker(catalog);
 const lattice=require('../src/server/sector-ground-lattice'),surface=require('../src/server/sector-surface');
 const report={schema:'roa.stvorDamCleanup.v1',changedZones:ZONES,closedPairs:PAIRS,removedBridges:[],removedRoads:[],invalidatedSoil:[],retainedNativeEvidence:[],retainedSoilSourceBindings:[],writes:[]};
 const soil=require('./lib/sector-soil-grading-producer'),soilData=require('../src/server/sector-soil-grading');
 const soilProof=new Map(catalog.profiles.filter(p=>p.soilGrading).map(p=>[p.zoneId,{source:sha(soil.sourceProfile(p)),field:sha(catalog.relief),physical:sha(Object.fromEntries(Object.entries(p.soilGrading).filter(([k])=>!['parentSHA256','geometrySHA256'].includes(k))))}]));
 const physicalBase=p=>{const b={...lattice.baseProfile(p)};if(b.soilGrading)b.soilGrading=Object.fromEntries(Object.entries(b.soilGrading).filter(([k])=>!['parentSHA256','geometrySHA256'].includes(k)));return b;};
 const proof=new Map(catalog.profiles.map(p=>[p.zoneId,{base:sha(lattice.baseProfile(p)),vertices:p.groundLattice?.vertexBits&&sha(p.groundLattice.vertexBits),codeHash:p.groundLattice?.codeHash}]));
 const physicalProof=new Map(catalog.profiles.map(p=>[p.zoneId,sha(physicalBase(p))]));
 const priorBoundarySource={relief:catalog.relief,profiles:catalog.profiles.map(p=>({...p}))};
 for(const p of catalog.profiles){
  if(!ZONES.includes(p.zoneId))continue;
  for(const key of ['sharedHydraulicBoundary','collectorFiniteApproaches','soilGrading','bridgeBankRevetmentMeshes','solvedAbutmentRetainingMeshes','solvedDryRoadRetainingMeshes'])assert(!p[key]||Array.isArray(p[key])&&!p[key].length,`Native dependency needs a separate producer: ${p.zoneId}:${key}`);
  assert(!p.stvorConcreteTraffic,'Bound concrete ramp needs explicit retirement before removing its parent');
  const sides=CLOSED[p.zoneId];
  report.removedBridges.push(...p.bridges.filter(b=>BRIDGES.has(b.id)).map(b=>({zone:p.zoneId,id:b.id})));
  report.removedRoads.push(...p.roads.filter(r=>removedRoad(r.id)).map(r=>({zone:p.zoneId,id:r.id})));
  p.bridges=p.bridges.filter(b=>!BRIDGES.has(b.id));
  p.roads=p.roads.filter(r=>!removedRoad(r.id)&&!sides.some(s=>r.id===`gate_${s}`));
  p.gates=p.gates.filter(g=>!sides.includes(g.side));
  p.corridors=p.corridors.filter(r=>!closedCorridor(r.id));
  p.foundations=p.foundations.filter(f=>!BRIDGES.has((f.id||'').replace(/_abutment$/,''))&&f.id!=='shandor_full_width_deck_clearance_cut'&&!sides.some(s=>f.id===`gate_junction_${s}`));
  if(p.navigation){p.navigation.nodes=p.navigation.nodes.filter(n=>!closedNode(n.id,sides));p.navigation.sourceLinks=p.navigation.sourceLinks.filter(l=>!l.some(id=>closedNode(id,sides)));p.navigation.connections=p.navigation.connections.filter(r=>!closedNode(r.from,sides)&&!closedNode(r.to,sides)&&!r.points.slice(1).some((b,i)=>surface.crossesWater(p,r.points[i].x,r.points[i].z,b.x,b.z,.48,catalog.relief)));}
  if(!preserveNative){
   if(p.hasGroundLattice||p.surfacePatches?.length)report.invalidatedSoil.push({zone:p.zoneId,latticeVertexSHA256:proof.get(p.zoneId).vertices,patches:p.surfacePatches?.length||0,contactWalls:p.roadBankContactWalls?.length||0,contactFootings:p.roadBankContactFootings?.length||0});
   for(const key of ['groundLattice','hasGroundLattice','surfacePatches','physicalShore','roadBankContactWalls','hasRoadBankContactWalls','roadBankContactFootings','hasRoadBankContactFootings'])delete p[key];
  }
  p.useLocalGroundMaterialOnOverview=true;
  p.sourceReliefResource='RealmOfAshes/StvorGroundRelief';
 }
 catalog.gateBindings=catalog.gateBindings.filter(g=>!PAIRS.includes([g.a,g.b].sort().join('|')));
 if(!preserveNative)catalog.groundLatticeZones=catalog.groundLatticeZones.filter(id=>!ZONES.includes(id));
 report.boundaries=auditBoundaries(priorBoundarySource,catalog);
 if(soilProof.size){
  const bindings=soil.currentSourceBindings(catalog);
  for(const p of catalog.profiles)if(p.soilGrading){
   const before=soilProof.get(p.zoneId);assert(!ZONES.includes(p.zoneId));assert.equal(sha(soil.sourceProfile(p)),before.source,`Changed surveyed owner source ${p.zoneId}`);assert.equal(sha(catalog.relief),before.field);
   const d={...p.soilGrading,parentSHA256:bindings.parentSHA256};Object.assign(d,soilData.hashes(d));
   assert.equal(sha(Object.fromEntries(Object.entries(d).filter(([k])=>!['parentSHA256','geometrySHA256'].includes(k)))),before.physical,`Changed surveyed numerical source ${p.zoneId}`);
   p.soilGrading=d;report.retainedSoilSourceBindings.push({zone:p.zoneId,sourceProfileSHA256:before.source,fieldSHA256:before.field,numericalSourceSHA256:before.physical,parentSHA256:d.parentSHA256,sourceProfileUnchanged:true,numericalSourceUnchanged:true});
  }
  soil.assertSurveyedSoilSourceCurrent(catalog);
 }
 const geometryHash=lattice.geometryHash(catalog);
 for(const p of catalog.profiles)if(p.hasGroundLattice){
  assert(preserveNative||!ZONES.includes(p.zoneId));const before=proof.get(p.zoneId),base=sha(lattice.baseProfile(p)),vertices=sha(p.groundLattice.vertexBits);
  assert.equal(sha(physicalBase(p)),physicalProof.get(p.zoneId),`Changed retained native physical source ${p.zoneId}`);assert.equal(vertices,before.vertices,`Changed retained native vertices ${p.zoneId}`);assert.equal(p.groundLattice.codeHash,before.codeHash);
  p.groundLattice.geometryHash=geometryHash;p.groundLattice.profileGeometryHash=lattice.profileGeometryHash(p,geometryHash);
  report.retainedNativeEvidence.push({zone:p.zoneId,priorBaseProfileSHA256:before.base,baseProfileSHA256:base,physicalBaseProfileSHA256:physicalProof.get(p.zoneId),vertexBitsSHA256:vertices,codeHash:before.codeHash,baseProfileUnchanged:base===before.base,physicalBaseProfileUnchanged:true,vertexBitsUnchanged:true});
 }
 lattice.assertCatalog(catalog,{expectedZones:catalog.groundLatticeZones});
 const {sourceHash:unused,...source}=catalog;catalog.sourceHash=sha(source);
 const engine=JSON.parse(originals.get('data/kromka/sector-engineering.json'));
 engine.crossings=engine.crossings.filter(r=>!BRIDGES.has(r.id));
 engine.finalBridgeDryLandings=engine.finalBridgeDryLandings.filter(r=>!BRIDGES.has(r.bridge));
 engine.finalCrossingCuts=engine.finalCrossingCuts.filter(r=>!BRIDGES.has(r.crossingId));
 engine.finalCrossingRepairs=engine.finalCrossingRepairs.filter(r=>!BRIDGES.has(r.id));
 const graph=JSON.parse(originals.get('data/kromka/zone-graph.json')),overrides=JSON.parse(originals.get('data/kromka/zone-graph.overrides.json'));
 overrides.grounds={...overrides.grounds,...Object.fromEntries(ZONES.map(id=>[id,'river_loam']))};
 overrides.closedEdges=[...new Set([...(overrides.closedEdges||[]),...PAIRS])].sort();
 for(const z of graph.zones)if(ZONES.includes(z.id)){z.ground='river_loam';for(const side of CLOSED[z.id])z.edges[side].open=false;}
 const result=new Map();
 for(const id of ZONES){
  const file=`data/zones/authored/${id}.json`,def=JSON.parse(originals.get(file)),p=catalog.profiles.find(p=>p.zoneId===id),sides=CLOSED[id];
  def.ground.preset='river_loam';def.transitions=def.transitions.filter(t=>t.type!=='zoneGate'||!sides.includes(t.direction));def.zone.gates=def.zone.gates.filter(g=>!sides.includes(g.dir));
  for(const side of sides)delete def[`entryFrom${side[0].toUpperCase()+side.slice(1)}`];
  const nav=def.zone.nav;nav.nodes=nav.nodes.filter(n=>!closedNode(n.id,sides));const nodes=new Map(nav.nodes.map(n=>[n.id,n]));
  nav.links=nav.links.filter(l=>l.every(id=>nodes.has(id))&&!surface.crossesWater(p,nodes.get(l[0]).x,nodes.get(l[0]).z,nodes.get(l[1]).x,nodes.get(l[1]).z,.48,catalog.relief));
  def.surfaceSource.navLinks=def.surfaceSource.navLinks.filter(l=>!l.some(id=>closedNode(id,sides)));def.sectorSurfaceVersion=catalog.sourceHash;
  result.set(file,serialize(def,originals.get(file)));
 }
 // Keep the authored lair identity, species, cooldown semantics and all other
 // anchors. A stable location is checked in the changed indexed soil mesh.
 const alife=require('../data/kromka/open-world-alife.json'),anchor=alife.lairAnchors.find(a=>a.id==='lair_z_10_14_0');
 assert(anchor&&anchor.speciesId==='lantern_herd');if(!preserveNative)Object.assign(anchor,{x:95,z:7,tx:127,tz:83});
 const context=placement.context(anchor.locationId),others=alife.lairAnchors.filter(a=>a.locationId===anchor.locationId&&a.id!==anchor.id&&a.enabled!==false);
 assert.equal(placement.geometry(context,anchor,others,anchor.speciesId),'','New lair lacks dry native footprint or exit');assert(placement.habitat(context,anchor,anchor.speciesId),'New lair habitat mismatch');
 report.lair={...anchor,geometry:'',habitat:true,features:placement.features(context,anchor)};
 // Replace just this original object: this file also contains intentionally
 // compact authored rows whose formatting must not be changed.
 const originalAlife=originals.get('data/kromka/open-world-alife.json'),pattern=/\{\s*"id": "lair_z_10_14_0",[^}]*\}/;
 assert(pattern.test(originalAlife));const lairText=JSON.stringify(anchor,null,2).replace(/\n/g,'\n    ');
 result.set('data/kromka/open-world-alife.json',originalAlife.replace(pattern,lairText));
 const overviewFile='unity-client/Assets/Resources/RealmOfAshes/WorldMapOverview.json',overview=JSON.parse(originals.get(overviewFile));
 for(const z of overview.zones||[])if(ZONES.includes(z.id)){if(Object.hasOwn(z,'ground'))z.ground='river_loam';if(z.edges)for(const side of CLOSED[z.id])if(z.edges[side])z.edges[side].open=false;if(typeof z.gates==='string')z.gates=[...z.gates].filter(c=>!CLOSED[z.id].some(side=>side[0]===c)).join('');else if(z.gates)z.gates=z.gates.filter(g=>!CLOSED[z.id].includes(g.dir||g.side||g.direction));}
 result.set(overviewFile,serialize(overview,originals.get(overviewFile)));
 const surfaceText=JSON.stringify(catalog)+'\n';result.set(FILES[0],surfaceText);result.set(FILES[1],surfaceText);
 for(const [file,value]of [['data/kromka/sector-engineering.json',engine],['data/kromka/zone-graph.json',graph],['data/kromka/zone-graph.overrides.json',overrides]])result.set(file,serialize(value,originals.get(file)));
 for(const [file,text]of result)if(text!==originals.get(file)){report.writes.push(file);if(write)fs.writeFileSync(path.join(ROOT,file),text);}
 report.geometryHash=geometryHash;report.sourceHash=catalog.sourceHash;report.nativeAccepted=false;report.worldAccepted=false;report.mode=write?'applied':'check';
 if(write&&report.writes.length){fs.mkdirSync(path.dirname(reportFile),{recursive:true});fs.writeFileSync(reportFile,JSON.stringify(report,null,2)+'\n');}
 return report;
}
if(require.main===module){const report=run({write:process.argv.includes('--write')});console.log(JSON.stringify({mode:report.mode,writes:report.writes,lair:report.lair,retainedNativeEvidence:report.retainedNativeEvidence.length,invalidatedSoil:report.invalidatedSoil,report:'D:/FOnline-work-runtime/dam-cleanup-oct24/data-cleanup-report.json'},null,2));if(!process.argv.includes('--write')&&report.writes.length)process.exitCode=1;}
module.exports={run,auditBoundaries,ZONES,BRIDGES,PAIRS};
