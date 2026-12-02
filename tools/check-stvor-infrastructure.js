'use strict';

// Structural acceptance consumes the saved author's layout and a fresh native
// geometry export. It cannot replace movement or independent visual review.
const assert=require('node:assert/strict');
const {isDeepStrictEqual}=require('node:util');
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..');
const read=file=>JSON.parse(fs.readFileSync(file,'utf8'));
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const blueprintFile=path.join(root,'data/kromka/stvor-infrastructure-layout.json');
const cityFile=path.join(root,'data/locations/sluiceCity.json');
const nativeFile=path.resolve(process.env.STVOR_INFRASTRUCTURE_NATIVE||'D:/FOnline-work-runtime/stvor-infrastructure/native-built.json');
const epsilon=1e-5;
const distance=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z);
const rect=b=>[{x:b.minX,z:b.minZ},{x:b.maxX,z:b.minZ},{x:b.maxX,z:b.maxZ},{x:b.minX,z:b.maxZ}];
function pointIn(poly,p){
 let inside=false;
 for(let i=0,j=poly.length-1;i<poly.length;j=i++){
  const a=poly[i],b=poly[j];
  const dx=b.x-a.x,dz=b.z-a.z,length2=dx*dx+dz*dz;
  const t=length2?Math.max(0,Math.min(1,((p.x-a.x)*dx+(p.z-a.z)*dz)/length2)):0;
  if(Math.hypot(p.x-a.x-dx*t,p.z-a.z-dz*t)<epsilon)return true;
  if((a.z>p.z)!==(b.z>p.z)&&p.x<(b.x-a.x)*(p.z-a.z)/(b.z-a.z)+a.x)inside=!inside;
 }
 return inside;
}
function overlap(a,b){
 // Each individually measured blocking collider has a convex footprint;
 // touching edges are allowed, a positive-width obstruction is not.
 for(const poly of[a,b])for(let i=0;i<poly.length;i++){
  const q=poly[i],r=poly[(i+1)%poly.length],nx=-(r.z-q.z),nz=r.x-q.x;
  const project=p=>p.map(v=>nx*v.x+nz*v.z);
  const x=project(a),y=project(b);
  if(Math.max(...x)<=Math.min(...y)+epsilon||Math.max(...y)<=Math.min(...x)+epsilon)return false;
 }
 return true;
}
function nearestSegment(p,a,b){
 const dx=b.x-a.x,dz=b.z-a.z,den=dx*dx+dz*dz;
 const t=den?Math.max(0,Math.min(1,((p.x-a.x)*dx+(p.z-a.z)*dz)/den)):0;
 return Math.hypot(p.x-a.x-dx*t,p.z-a.z-dz*t);
}
function segmentDistance(a,b,c,d){
 const cross=(p,q,r)=>(q.x-p.x)*(r.z-p.z)-(q.z-p.z)*(r.x-p.x);
 if(cross(a,b,c)*cross(a,b,d)<=0&&cross(c,d,a)*cross(c,d,b)<=0){
  const ranges=(u,v,w,x)=>Math.max(Math.min(u,v),Math.min(w,x))<=Math.min(Math.max(u,v),Math.max(w,x))+epsilon;
  if(ranges(a.x,b.x,c.x,d.x)&&ranges(a.z,b.z,c.z,d.z))return 0;
 }
 return Math.min(nearestSegment(a,c,d),nearestSegment(b,c,d),nearestSegment(c,a,b),nearestSegment(d,a,b));
}
function routeDistance(a,b){
 let best=Infinity;
 for(let i=1;i<a.points.length;i++)for(let j=1;j<b.points.length;j++)
  best=Math.min(best,segmentDistance(a.points[i-1],a.points[i],b.points[j-1],b.points[j]));
 return best;
}
function routeSamples(route){
 const samples=[];
 for(let i=1;i<route.points.length;i++){
  const a=route.points[i-1],b=route.points[i],steps=Math.max(1,Math.ceil(distance(a,b)/.5));
  for(let j=0;j<=steps;j++){const t=j/steps;samples.push({x:a.x+(b.x-a.x)*t,z:a.z+(b.z-a.z)*t});}
 }
 return samples;
}
const finitePoint=p=>p&&Number.isFinite(p.x)&&Number.isFinite(p.z);
const validPolygon=poly=>Array.isArray(poly)&&poly.length>=3&&poly.every(finitePoint);
function polygonDistance(poly,p){
 if(pointIn(poly,p))return 0;
 return Math.min(...poly.map((a,i)=>nearestSegment(p,a,poly[(i+1)%poly.length])));
}
function pedestrianNetwork(routes){
 const nodes=[],errors=[];
 for(const route of routes){
  const segmented=Object.hasOwn(route,'segments');
  if(segmented&&(!Array.isArray(route.segments)||!route.segments.length))errors.push('route has no independent concrete legs: '+route.id);
  const legs=segmented?(route.segments||[]):[{id:route.id,points:route.points,width:route.width}];
  for(const leg of legs){
   const node={...leg,id:leg.id||route.id,width:leg.width??route.width,routeId:route.id,surface:route.surface,connects:route.connects||[]};
   if(!Array.isArray(node.points)||node.points.length<2||!node.points.every(finitePoint)||node.width<1.8){errors.push('pedestrian leg is too narrow, empty or invalid: '+node.id);continue;}
   nodes.push(node);
  }
  for(const crossing of route.crossingLinks||[]){
   if(crossing.surface!=='existing-ground'||crossing.concrete!==false||!Array.isArray(crossing.points)||crossing.points.length<2||!crossing.points.every(finitePoint)){
    errors.push('crossing must explicitly use existing ground without concrete: '+crossing.id);continue;
   }
   nodes.push({...crossing,width:crossing.width??1.8,routeId:route.id,existingGroundCrossing:true,connects:[]});
  }
 }
 const adjacency=nodes.map(()=>[]);
 for(let i=0;i<nodes.length;i++)for(let j=i+1;j<nodes.length;j++)
  if(routeDistance(nodes[i],nodes[j])<=(nodes[i].width+nodes[j].width)/2-.05){adjacency[i].push(j);adjacency[j].push(i);}
 const reached=new Set(nodes.length?[0]:[]),queue=[...reached];
 for(const at of queue)for(const next of adjacency[at])if(!reached.has(next)){reached.add(next);queue.push(next);}
 if(reached.size!==nodes.length)errors.push('pedestrian legs are disconnected even with declared existing-ground crossings');
 for(let i=0;i<nodes.length;i++)if(nodes[i].existingGroundCrossing&&adjacency[i].length<2)
  errors.push('existing-ground crossing does not join two actual route legs: '+nodes[i].id);
 return{nodes,errors};
}
function check({city,blueprint,native,graph,surface,civic}){
 const errors=[],requirement=(condition,message)=>{if(!condition)errors.push(message);};
 const expectedPlots=Array.from({length:32},(_,i)=>'plot_'+i);
 requirement(JSON.stringify(city.cityPlan.plots.map(p=>p.id).sort())===JSON.stringify(expectedPlots.sort()),'32 protected plot IDs changed');
 requirement(city.cityPlan.plots.every(p=>p.open&&p.half===3),'plot extents or availability changed');
 const stationTypes=['weapon_bench','ammo_bench','tool_bench','energy_bench','chem_station','cooking_station'];
 requirement(JSON.stringify(city.cityPlan.publicStations.map(p=>p.station).sort())===JSON.stringify(stationTypes.sort()),'six public workshop types changed');
 requirement(city.cityPlan.publicStations.every(p=>p.buildingTier===5),'public workshop tier is not T5');
 const actors=city.objects.filter(o=>o.entity?.kind==='npc');
 requirement(actors.length===15,'authored NPC count changed');
 const expectedActors=['marina_velskaya','faction_registrar','auctioneer','medic','repairman',
  ...['north','south','west','east','office','technical'].map(key=>'stvor_guard_'+key),
  ...['workshop','technical','courtyard_a','courtyard_b'].map(key=>'stvor_resident_'+key)];
 requirement(JSON.stringify(actors.map(row=>row.id).sort())===JSON.stringify(expectedActors.sort()),'protected NPC IDs changed');
 const publicBindings={plot_14:'weapon_bench',plot_15:'ammo_bench',plot_16:'tool_bench',
  plot_17:'energy_bench',plot_19:'chem_station',plot_22:'cooking_station'};
 requirement(city.cityPlan.publicStations.every(row=>publicBindings[row.plotId]===row.station),'public workshop plot bindings changed');
 requirement(new Set(city.objects.map(o=>o.id)).size===city.objects.length,'duplicate authored object IDs');
 for(const type of['medic','repair','auction','registrar'])requirement(actors.filter(o=>o.entity.service===type).length===1,'service changed: '+type);
 requirement(actors.some(o=>o.id==='marina_velskaya'&&o.entity.npcId==='marina_velskaya'),'Marina quest identity changed');
 const nativeIds=new Set(),solids=[];
 for(const artifact of native.artifacts){
  requirement(!nativeIds.has(artifact.id),'duplicate native artifact ID: '+artifact.id);
  nativeIds.add(artifact.id);
  requirement(typeof artifact.passable==='boolean','native artifact lacks collision classification: '+artifact.id);
  requirement(validPolygon(artifact.footprintXZ),'native artifact lacks a finite measured footprint: '+artifact.id);
  // Renderer hulls include roofs, raised platforms and gaps inside multipart
  // objects. Only the independently exported blocking colliders prove an
  // obstruction at ground level; never substitute the aggregate visual hull.
  requirement(Array.isArray(artifact.solidFootprintsXZ),'native artifact lacks blocking collider geometry: '+artifact.id);
  requirement(artifact.passable!==false||artifact.solidFootprintsXZ?.length>0,
   'solid native artifact has no measured blocking colliders: '+artifact.id);
  for(const [index,poly] of (artifact.solidFootprintsXZ||[]).entries()){
   requirement(validPolygon(poly),'invalid native blocking polygon: '+artifact.id+' collider '+index);
   if(validPolygon(poly))solids.push({id:artifact.id,collider:index,polygon:poly});
  }
  for(const poly of [...(artifact.walkTrianglesXZ||[]),...(artifact.walkFootprintsXZ||[])])
   requirement(validPolygon(poly),'invalid native walking surface: '+artifact.id);
 }
 const nativeSources=new Set(native.artifacts.map(a=>a.sourceId||a.id));
 const activeWalls=blueprint.walls.filter(row=>!Array.isArray(row.spans)||row.spans.length>0);
 const retiredWalls=blueprint.walls.filter(row=>Array.isArray(row.spans)&&row.spans.length===0);
 for(const row of retiredWalls){
  const saved=city.objects.find(object=>object.id===row.id);
  requirement(saved?.collision==='none'&&saved?.urbanPlacement?.active===false,
   'retired gate span remains active in saved city: '+row.id);
  requirement(!nativeSources.has(row.id),'retired gate span still has saved native geometry: '+row.id);
 }
 for(const row of [...activeWalls,...blueprint.towers,...blueprint.artifacts])
  requirement(nativeSources.has(row.id),'authored infrastructure has no saved native geometry: '+row.id);
 const zone=graph.zones.find(z=>z.city===city.id);
 const directions=['north','south','west','east'];
 for(const direction of directions){
  const gate=blueprint.gates.find(g=>g.direction===direction);
  requirement(gate&&gate.to===zone.edges[direction]?.to&&zone.edges[direction]?.open,'existing open gate target changed: '+direction);
  if(!gate)continue;
  requirement(gate.clearWidth===(['north','east'].includes(direction)?16:14),'gate opening width changed: '+direction);
  const road=surface.roads.find(r=>r.id==='gate_'+direction);
  requirement(road,'missing current gate road: '+direction);
  if(!road)continue;
  const endpoint=(road.points||[road.a,road.b]).at(-1);
  const offset=['north','south'].includes(direction)?Math.abs(gate.center.x-endpoint.x):Math.abs(gate.center.z-endpoint.z);
  requirement(offset<.001,'new gate is not on the real road axis: '+direction);
  for(const solid of solids)requirement(!overlap(solid.polygon,rect(gate.corridor)),
   'native blocking collider obstructs '+direction+' corridor: '+solid.id+' collider '+solid.collider);
 }
 for(const placement of blueprint.guards){
  const actor=actors.find(o=>o.id===placement.id);
  requirement(actor,'missing protected guard: '+placement.id);
  if(!actor)continue;
  requirement(distance(actor.position,placement)<.001,'saved guard is not in its infrastructure pocket: '+placement.id);
  requirement(actor.entity.stationary===true&&actor.entity.canDialogue===false&&actor.entity.tradeEnabled===false,
   'guard gained an invented service, dialogue or patrol: '+placement.id);
  for(const solid of solids)requirement(polygonDistance(solid.polygon,actor.position)>=.48,
   'native blocking collider overlaps guard capsule '+placement.id+': '+solid.id+' collider '+solid.collider);
  for(const gate of blueprint.gates){
   const p=actor.position,r=gate.corridor;
   const separation=Math.hypot(p.x-Math.max(r.minX,Math.min(r.maxX,p.x)),p.z-Math.max(r.minZ,Math.min(r.maxZ,p.z)));
   requirement(separation>=.48,'guard capsule overlaps clear gate corridor: '+placement.id);
  }
 }
 for(const plot of city.cityPlan.plots){
  const x=2*plot.tx-city.map.width/2+1,z=2*plot.tz-city.map.depth/2+1,h=plot.half*2;
  const protectedPlot=blueprint.protected?.plots?.find(row=>row.id===plot.id+'_ground');
  requirement(protectedPlot&&distance(protectedPlot.center,{x,z})<.001
   &&protectedPlot.halfX>=h&&protectedPlot.halfZ>=h,'protected plot geometry changed: '+plot.id);
  const hx=protectedPlot?.halfX||h,hz=protectedPlot?.halfZ||h;
  const polygon=rect({minX:x-hx,maxX:x+hx,minZ:z-hz,maxZ:z+hz});
  requirement(city.objects.some(o=>o.id===plot.id+'_ground'),'plot ground removed: '+plot.id);
  for(const solid of solids)requirement(!overlap(solid.polygon,polygon),
   'new permanent blocking collider occupies '+plot.id+': '+solid.id+' collider '+solid.collider);
 }
 const routes=blueprint.pedestrianRoutes;
 requirement(Array.isArray(routes)&&routes.length>0,'no pedestrian route geometry');
 for(const route of routes){
  if(route.surface==='existing-ground'&&route.nativeMarkerRetired===true){
   const row=city.objects.find(object=>object.id===route.id);
   requirement(row?.collision==='none'&&row?.urbanPlacement?.active===false,'existing-ground route retains an active physical pavement: '+route.id);
   requirement(!nativeSources.has(route.id),'retired pavement still exports native active geometry: '+route.id);
   requirement(route.concrete===false,'existing-ground route promises constructed paving: '+route.id);
  }
  requirement(route.connects?.length>=1,'pedestrian route has no declared destinations: '+route.id);
 }
 const network=pedestrianNetwork(routes);for(const error of network.errors)requirement(false,error);
 const connectedIds=new Set(routes.flatMap(r=>r.connects||[]));
 for(const direction of directions)requirement(connectedIds.has('gate_'+direction),'gate has no connected pedestrian branch: '+direction);
 for(const station of city.cityPlan.publicStations)requirement(connectedIds.has('station_'+station.plotId),'public T5 workshop has no pedestrian branch: '+station.plotId);
 const buildings=new Set(civic.buildings.map(b=>b.id));
 for(const npc of civic.npcs){
  if(!npc.building||!buildings.has(npc.building))continue;
  const binding=(blueprint.serviceConnections||[]).find(c=>c.npcId===npc.id);
  requirement(connectedIds.has(npc.id)||(binding&&connectedIds.has(binding.routeNodeId))||connectedIds.has(npc.building),
   'service building has no pedestrian connection: '+npc.id);
 }
 requirement(connectedIds.has('conductor')||connectedIds.has(civic.conductor.building),'conductor service has no pedestrian connection');
 for(const id of ['auctioneer','repairman']){
  const binding=(blueprint.serviceConnections||[]).find(row=>row.npcId===id);
  requirement(city.objects.some(row=>row.id===id)&&binding&&connectedIds.has(binding.routeNodeId),
   'existing warehouse service has no pedestrian connection: '+id);
 }
 // The retired chest/machine were scenery, not the storage service. The real
 // capital_storage_<faction> is created by the server from this unchanged plan.
 requirement(isDeepStrictEqual(city.cityPlan.bank,{door:{tx:51.5,tz:62},storage:{tx:63.5,tz:57},
  auction:{tx:53.5,tz:67},rect:[51.5,55,65.5,69]}),'authoritative city bank/capital-storage plan changed');
 for(const leg of network.nodes){
  // Crossing movement belongs to the native controller/server acceptance.
  // It does not promise or require a concrete strip across the carriageway.
  if(leg.surface==='existing-ground')continue;
  const saved=native.artifacts.filter(a=>(a.sourceId||a.id)===leg.routeId);
  // A stairwalk is a mixed root: outside safety posts can block while its
  // explicitly exported walking floor remains traversable. Never discard it
  // merely because artifact.passable is false.
  const triangles=saved.flatMap(a=>a.walkTrianglesXZ||[]).filter(validPolygon);
  const polygons=saved.flatMap(a=>a.walkFootprintsXZ||[]).filter(validPolygon);
  requirement(triangles.length+polygons.length>0,'pedestrian leg lacks its own saved native walking surface: '+leg.id);
  if(!triangles.length&&!polygons.length)continue;
  for(const point of routeSamples(leg))requirement([...triangles,...polygons].some(poly=>pointIn(poly,point)),
   'native paving has a gap at '+point.x.toFixed(2)+','+point.z.toFixed(2)+' on '+leg.id);
 }
 for(const artifact of native.artifacts){
  if(!artifact.prefab&&!artifact.sourcePrefab)continue;
  requirement(artifact.nativeScale&&artifact.authoredScale,'imported asset scale evidence missing: '+artifact.id);
  if(artifact.nativeScale&&artifact.authoredScale)requirement(['x','y','z'].every(axis=>Math.abs(artifact.nativeScale[axis]-artifact.authoredScale[axis])<1e-6),
   'imported model resized: '+artifact.id);
 }
 const turning=blueprint.protected?.truckTurningCandidate;
 if(turning?.solidGeometryForbidden)for(const solid of solids)
  requirement(polygonDistance(solid.polygon,turning)>=turning.radius,
   'new blocking collider occupies the reserved truck turning candidate: '+solid.id+' collider '+solid.collider);
 assert.equal(errors.length,0,errors.slice(0,40).join('\n')+(errors.length>40?'\n... '+errors.length+' defects':''));
 return {plots:32,workshops:6,npcs:15,gates:4,guards:blueprint.guards.length,routes:routes.length,
  pavementLegs:network.nodes.filter(n=>n.surface!=='existing-ground').length,
  existingGroundCrossings:network.nodes.filter(n=>n.surface==='existing-ground').length,
  artifacts:native.artifacts.length,blockingColliders:solids.length};
}
function main(){
 assert(fs.existsSync(blueprintFile),'BLOCKED: infrastructure blueprint is not saved.');
 assert(fs.existsSync(nativeFile),'BLOCKED: actual saved native infrastructure geometry is required.');
 const city=read(cityFile),blueprint=read(blueprintFile),native=read(nativeFile);
 assert.equal(native.status,'SAVED','Native evidence must come from reloaded saved geometry.');
 assert.equal(native.blueprintSHA256,sha(blueprintFile),'Native export predates the current blueprint.');
 assert.equal(native.locationSHA256,sha(cityFile),'Native export predates the current city definition.');
 assert(Array.isArray(native.artifacts)&&native.artifacts.length,'Actual native artifacts are missing.');
 const graph=read(path.join(root,'data/kromka/zone-graph.json'));
 const surface=read(path.join(root,'data/kromka/sector-surfaces.json')).profiles.find(p=>p.locationId===city.id);
 const civic=read(path.join(root,'data/kromka/stvor-civic-layout.json'));
 const result=check({city,blueprint,native,graph,surface,civic});
 console.log('PASS saved native infrastructure structural contract: '+JSON.stringify(result)+'; controller movement and independent critic acceptance remain separate.');
}
module.exports={check,pointIn,overlap,segmentDistance,pedestrianNetwork};
if(require.main===module)try{main();}catch(error){console.error(error.message);process.exitCode=1;}
