'use strict';
const fs=require('node:fs');
const path=require('node:path');
const {groundHeight}=require('../src/server/sector-surface');
const {buildFromData,serialize}=require('./build-zone-graph');
const root=path.resolve(__dirname,'..');
const catalog=require('../data/kromka/sector-surfaces.json');
const overridesFile=path.join(root,'data/kromka/zone-graph.overrides.json');
const overrides=JSON.parse(fs.readFileSync(overridesFile,'utf8'));
const check=process.argv.includes('--check');
const changes=[];
const writes=new Map();
function write(file,value,indent=2) {
  const text=JSON.stringify(value,null,indent)+'\n';
  if(fs.readFileSync(file,'utf8').replace(/\r\n/g,'\n')===text)return;
  changes.push(path.relative(root,file));writes.set(file,text);
}
// requiresCrossing records the pre-routing search (water OR an obstacle),
// not a final measurement. Revalidate the finished dry road and its arrival.
function assertFinalDryGate(catalog,binding,definitionOf) {
  const opposite={east:'west',west:'east',north:'south',south:'north'};
  const {createLocationCollision}=require('../src/server/location-collision');
  const {utilityBlockers}=require('../src/server/sector-utilities');
  const {sweep}=require('./lib/sector-structural-road-repair');
  const {locationObjectBlockers}=createLocationCollision({tile:2});
  const fail=reason=>{throw new Error('Cannot publish unresolved gate '+binding.a+'|'+binding.b+': '+reason);};
  if(!opposite[binding.side]||!Number.isFinite(binding.along))fail('invalid paired gate');
  for(const [zoneId,side] of [[binding.a,binding.side],[binding.b,opposite[binding.side]]]) {
    const p=catalog.profiles.find(p=>p.zoneId===zoneId);
    if(!p)fail('missing final profile '+zoneId);
    // This proof is deliberately restricted to profiles with no water layer.
    // Wet/bridge cases retain the HOLD until a separate physical proof exists.
    if(!Array.isArray(p.waterIndices)||p.waterIndices.length||(p.waterVertices?.length||0)||(p.waterEdges?.length||0))fail('water-bearing profile '+zoneId);
    if(p.processPipes?.length)fail('pipe height-band proof required '+zoneId);
    const g=p.gates?.find(g=>g.side===side),roads=p.roads?.filter(r=>r.id==='gate_'+side);
    if(!g||g.along!==binding.along||!Array.isArray(roads)||roads.length!==1)fail('missing paired final road '+zoneId);
    const road=roads[0],points=road.points?.length?road.points:[road.a,road.b];
    const finite=q=>q&&Number.isFinite(q.x)&&Number.isFinite(q.z);
    if(road.blocked||road.type!=='track'||!Number.isFinite(road.halfWidth)||road.halfWidth<1.8||!Array.isArray(points)||points.length<2||!points.every(finite)||![g.entry,g.gate,g.boundary].every(finite))fail('invalid final approach '+zoneId);
    // Mesh/control points are Unity float coordinates: 4 and
    // 4.0000000000000036 describe the identical physical boundary vertex.
    if(Math.fround(points.at(-1).x)!==Math.fround(g.boundary.x)||Math.fround(points.at(-1).z)!==Math.fround(g.boundary.z))fail('road does not reach paired boundary '+zoneId);
    const definition=definitionOf(p);
    if(definition.sectorSurfaceVersion!==catalog.sourceHash)fail('saved definition epoch '+zoneId);
    const blockers=(definition.objects||[]).filter(o=>!o.entity).flatMap(locationObjectBlockers).concat(utilityBlockers(p,catalog.relief));
    const distinct=rows=>rows.filter((q,i,a)=>!i||q.x!==a[i-1].x||q.z!==a[i-1].z);
    const clear=(rows,radius)=>{const route=distinct(rows);return route.length<2||sweep(route,{fleet:[],lateral:radius,longitudinal:radius},blockers).passed;};
    if(!clear(points,road.halfWidth))fail('blocked final road '+zoneId);
    if(!clear([g.gate,g.boundary],1.8))fail('blocked gate endpoint '+zoneId);
    if(!points.some((q,index)=>clear([g.entry,...points.slice(index)],1.8)))fail('arrival disconnected from final road '+zoneId);
  }
}
overrides.gatePositions=Object.fromEntries(catalog.gateBindings.map(g=>{
  if(g.requiresCrossing)assertFinalDryGate(catalog,g,p=>JSON.parse(fs.readFileSync(path.join(root,p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json'),'utf8')));
  return [[g.a,g.b].sort().join('|'),g.along];
}).sort(([a],[b])=>a.localeCompare(b)));
write(overridesFile,overrides);
const graph=buildFromData(overrides);
const graphFile=path.join(root,'data/kromka/zone-graph.json'),graphText=serialize(graph);
if(fs.readFileSync(graphFile,'utf8').replace(/\r\n/g,'\n')!==graphText){changes.push(path.relative(root,graphFile));writes.set(graphFile,graphText);}
const title=s=>s[0].toUpperCase()+s.slice(1);
const round=n=>Number(n.toFixed(5));
for(const p of catalog.profiles) {
  if(p.legacyDam)continue;
  const file=path.join(root,p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json');
  const definition=JSON.parse(fs.readFileSync(file,'utf8'));
  if(definition.sectorSurfaceVersion!==catalog.sourceHash)throw new Error('Bake the saved Unity scene first: '+p.locationId);
  const point=v=>({tx:Math.max(0,Math.min(p.width/2-1,Math.floor((v.x+p.width/2)/2))),tz:Math.max(0,Math.min(p.depth/2-1,Math.floor((v.z+p.depth/2)/2))),x:round(v.x),y:round(groundHeight(p,catalog.relief,v.x,v.z,true)+.1),z:round(v.z)});
  if(definition.zone) {
    const zone=graph.zones.find(z=>z.id===p.zoneId);
    Object.assign(definition.zone,{col:zone.col,row:zone.row,n:zone.n});
  }
  for(const placement of p.functionalPlacements||[]) {
    const list=placement.kind==='container'?definition.containers:placement.kind==='anomaly'?definition.anomalyFields:placement.kind==='transition'?definition.transitions:definition.zone?.[placement.kind];
    const row=list?.find(r=>r.id===placement.id);
    if(!row)throw new Error('Missing functional anchor '+p.zoneId+' '+placement.kind+' '+placement.id);
    row.surfaceSourcePoint ||= placement.source;
    Object.assign(row,point(placement),{y:placement.y});
  }
  for(const g of p.gates) {
    definition['entryFrom'+title(g.side)]={...definition['entryFrom'+title(g.side)],...point(g.entry)};
    for(const row of definition.transitions||[])if(row.type==='zoneGate' && row.direction===g.side)Object.assign(row,point(g.gate));
    for(const row of definition.zone?.gates||[])if(row.dir===g.side)Object.assign(row,point(g.gate));
  }
  const nav=definition.zone?.nav;
  if(nav) {
    // Retain named anchors used by events and sites; replace only gate paths.
    nav.nodes=nav.nodes.filter(n=>!/^surface_/.test(n.id));
    nav.links=p.navigation?[]:nav.links.filter(link=>!link.some(id=>/^surface_/.test(id)) && !link.every(id=>id==='hub'||/^gate_/.test(id)));
    const byId=new Map(nav.nodes.map(n=>[n.id,n]));
    if(p.navigation) {
      definition.surfaceSource ||= {};
      definition.surfaceSource.navLinks ||= p.navigation.sourceLinks;
      for(const placement of p.navigation.nodes) {
        const row=byId.get(placement.id);
        if(!row)throw new Error('Missing saved named nav node '+p.zoneId+' '+placement.id);
        row.surfaceSourcePoint ||= placement.source;
        Object.assign(row,point(placement));
      }
      for(const connection of p.navigation.connections) {
        const route=[connection.from];
        for(let i=1;i<connection.points.length-1;i++) {
          const id='surface_path_'+connection.id+'_'+i;
          nav.nodes.push({id,...point(connection.points[i])});route.push(id);
        }
        route.push(connection.to);
        for(let i=1;i<route.length;i++)nav.links.push([route[i-1],route[i]]);
      }
    }
    Object.assign(byId.get('hub')||{},point(p.hub));
    for(const road of p.roads.filter(r=>r.type==='track' && r.id.startsWith('gate_'))) {
      if(road.blocked)throw new Error('Unbuilt gate access '+p.zoneId+' '+road.id);
      const vertices=road.points?.length?road.points:[road.a,road.b],route=['hub'];
      for(let i=1;i<vertices.length;i++) {
        const id=i===vertices.length-1?road.id:'surface_'+road.id+'_'+i;
        const existing=byId.get(id);
        if(existing)Object.assign(existing,point(vertices[i]));else nav.nodes.push({id,...point(vertices[i])});
        route.push(id);
      }
      for(let i=1;i<route.length;i++)nav.links.push([route[i-1],route[i]]);
      const turn=byId.get(road.id+'_turn');
      if(turn){Object.assign(turn,point(vertices[Math.min(1,vertices.length-1)]));nav.links.push([turn.id,route[Math.min(1,route.length-1)]]);}
    }
  }
  if (p.zoneId==='z_10_09' && catalog.river133CrossingCleanup)
    require('./lib/river133-crossing-plan').synchronizeNavigation(definition,p,catalog.relief);
  if(p.zoneId==='z_10_13') {
    const {rebuildNavigation}=require('./repair-shandor-east-navigation');
    write(file,rebuildNavigation(p,definition,catalog.relief));
  }else write(file,definition);
}
console.log('Sector entries, shared gates and authored navigation: '+changes.length+' changed files.');
if(check && changes.length)throw new Error('Sector surface navigation is stale.');
if(!check)for(const [file,text] of writes)fs.writeFileSync(file,text);
