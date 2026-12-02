'use strict';
// Read-only authoring review: no game data, scenes or runtime state are written.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..'),out=path.join(root,'art/concepts/world-map/atlas');
const sources=new Map();
function read(file){const bytes=fs.readFileSync(path.join(root,file));sources.set(file,crypto.createHash('sha256').update(bytes).digest('hex'));return JSON.parse(bytes);}
const graph=read('data/kromka/zone-graph.json'),world=read('data/global-map.json'),alife=read('data/kromka/open-world-alife.json');
const anomaly=read('data/kromka/anomaly-clusters.json'),pve=read('data/kromka/pve-areas.json'),ecology=read('data/kromka/danger-ecology.json');
const outline=read('data/kromka/global-map-playable.json');
assert.equal(graph.zones.length,197);
const zones=new Map(graph.zones.map(z=>[z.id,z])),parents=new Map(),byLocation=new Map(),markers=[],seen=new Set(),unmapped=[];
for(const z of graph.zones){if(z.city)parents.set(z.city,{zone:z,x:(z.col+.5)*20,y:(z.row+.5)*20});for(const p of z.places||[])parents.set(p.locationId,{zone:z,x:(z.col+p.u)*20,y:(z.row+p.v)*20});}
for(const n of world.nodes)byLocation.set(n.locationId||n.id,n);
const species=Object.fromEntries(ecology.species.map(s=>[s.id,s.name]));
const chunkNames=new Map();
function point(d,a){
 if(Number.isFinite(a.x)&&Number.isFinite(a.z))return {x:a.x,z:a.z};
 if(Number.isFinite(a.position?.x)&&Number.isFinite(a.position?.z))return a.position;
 assert(Number.isFinite(a.tx)&&Number.isFinite(a.tz),'Missing local coordinate: '+d.id+'/'+a.id);
 const step=d.grid?.step||2;return {x:(a.tx+.5)*step-d.map.width/2,z:(a.tz+.5)*step-d.map.depth/2};
}
function local(location,x,z){
 if(zones.has(location)){const zone=zones.get(location);return {x:(zone.col+.5+x/320)*20,y:(zone.row+.5-z/320)*20,zoneId:zone.id,positionMode:'sector-local'};}
 const parent=parents.get(location),node=byLocation.get(location);
 if(!parent){unmapped.push(location);return null;}
 // Interior coordinates cannot be projected onto outdoor terrain: use its portal.
 return {x:node?.x??parent.x,y:node?.y??parent.y,zoneId:parent.zone.id,positionMode:'interior-portal',portalLocationId:location};
}
function add(kind,id,label,position,extra={}){
 if(!position)return;assert(Number.isFinite(position.x)&&Number.isFinite(position.y),id);
 assert(position.x>=0&&position.x<=380&&position.y>=0&&position.y<=300,id+' outside world');
 const key=kind+':'+id;if(seen.has(key))return;seen.add(key);markers.push({kind,id,label,...position,...extra});
}
for(const n of world.nodes){
 const location=n.locationId||n.id,parent=parents.get(location);if(n.hidden)continue;
 assert(parent,'World node without parent sector: '+location);
 const place=parent.zone.places?.find(p=>p.locationId===location);
 add('place',n.id,place?.name||(parent.zone.city===location?parent.zone.title:location),{x:n.x,y:n.y,zoneId:parent.zone.id,positionMode:'world-node'},{locationId:location,capital:!!n.capital,city:parent.zone.city===location,source:'data/global-map.json#'+n.id});
}
for(const zone of graph.zones){
 const location=zone.city||zone.id,file=zone.city?'data/locations/'+zone.city+'.json':'data/zones/authored/'+zone.id+'.json';
 const d=read(file);
 for(const n of d.zone?.nav?.nodes||[]){
  if(!/^(poi_|landmark_)/.test(n.id))continue;
  const match=n.id.match(/s(\d)(\d)/),slot=match?d.zone.chunks?.find(c=>c.slot[0]===+match[1]&&c.slot[1]===+match[2]):null;
  let name='Точка интереса';
  if(slot){if(!chunkNames.has(slot.chunk)){const f='data/zones/chunks/'+slot.chunk+'.json';chunkNames.set(slot.chunk,fs.existsSync(path.join(root,f))?read(f).name:slot.chunk);}name=chunkNames.get(slot.chunk);}
  const p=point(d,n);add('poi',location+':'+n.id,name,local(location,p.x,p.z),{locationId:location,localX:p.x,localZ:p.z,source:file+'#zone.nav.nodes/'+n.id});
 }
 for(const e of d.zone?.eventAnchors||[]){const p=point(d,e);add('event',location+':'+e.id,'Якорь события',local(location,p.x,p.z),{locationId:location,source:file+'#zone.eventAnchors/'+e.id});}
 for(const a of d.anomalyFields||[]){const p=point(d,a);add('field',location+':'+a.id,a.name||a.type||'Аномалия',local(location,p.x,p.z),{locationId:location,source:file+'#anomalyFields/'+a.id});}
}
for(const a of alife.lairAnchors)add('lair',a.id,'Логово: '+(species[a.speciesId]||a.speciesId),local(a.locationId,a.x,a.z),{locationId:a.locationId,speciesId:a.speciesId,enabled:a.enabled!==false,source:'data/kromka/open-world-alife.json#'+a.id});
function polygon(a,points){return points.map(p=>{const q=local(a.locationId,a.x+p[0],a.z+p[1]);assert(q&&q.positionMode==='sector-local');return [q.x,q.y];});}
for(const a of alife.huntingGrounds)add('hunt',a.id,a.displayName,local(a.locationId,a.x,a.z),{locationId:a.locationId,speciesId:a.speciesId,polygon:polygon(a,a.outline),population:a.maxPopulation,respawnSeconds:a.respawnSeconds,source:'data/kromka/open-world-alife.json#'+a.id});
for(const a of alife.outposts){const b=a.bounds;add('outpost',a.id,a.displayName,local(a.locationId,a.x,a.z),{locationId:a.locationId,configuredOwner:a.ownerFaction,boss:a.bossType,polygon:b?polygon(a,[[b.minX-a.x,b.minZ-a.z],[b.minX-a.x,b.maxZ-a.z],[b.maxX-a.x,b.maxZ-a.z],[b.maxX-a.x,b.minZ-a.z]]):null,source:'data/kromka/open-world-alife.json#'+a.id});}
for(const a of anomaly.clusters){
 add('cluster',a.id,a.displayName,local(a.locationId,a.x,a.z),{locationId:a.locationId,polygon:polygon(a,a.outline),fieldCount:a.fields.length,source:'data/kromka/anomaly-clusters.json#'+a.id});
 for(const f of a.fields)add('field',a.locationId+':'+f.id,f.type,local(a.locationId,f.x,f.z),{locationId:a.locationId,source:'data/kromka/anomaly-clusters.json#'+f.id});
}
for(const a of pve.areas){const n=byLocation.get(a.locationId),parent=parents.get(a.locationId);assert(n&&parent,a.id+' missing world entry');add('boss',a.id,a.displayName,{x:n.x,y:n.y,zoneId:parent.zone.id,positionMode:'world-entry'},{locationId:a.locationId,boss:a.boss.displayName,source:'data/kromka/pve-areas.json#'+a.id});}
assert.equal(unmapped.length,0,'Unmapped location IDs: '+unmapped.join(','));
assert.equal(markers.filter(m=>m.kind==='lair').length,239);assert.equal(markers.filter(m=>m.kind==='hunt').length,3);
for(const m of markers){assert(zones.has(m.zoneId));for(const p of m.polygon||[])assert(p.every(Number.isFinite));}
const routeSeen=new Set(),gates=[];
for(const z of graph.zones)for(const e of Object.values(z.edges||{}))if(e.open&&zones.has(e.to)){
 const key=[z.id,e.to].sort().join(':');if(routeSeen.has(key))continue;routeSeen.add(key);const q=zones.get(e.to);gates.push({from:z.id,to:q.id,points:[[(z.col+.5)*20,(z.row+.5)*20],[(q.col+.5)*20,(q.row+.5)*20]]});
}
const counts=Object.fromEntries([...new Set(markers.map(m=>m.kind))].map(k=>[k,markers.filter(m=>m.kind===k).length]));
const data={schema:'kromka.author-map-atlas.v1',widthKm:380,heightKm:300,sectors:graph.zones.map(z=>({id:z.id,title:z.title,col:z.col,row:z.row,tier:z.difficulty,mode:z.mode,region:z.region,city:z.city||null})),markers,counts,infrastructure:world.infrastructure.map(r=>({id:r.id,name:r.name,type:r.type,points:r.points.map(p=>[p.x,p.y])})),gates,outline:outline.points,sources:Object.fromEntries(sources),scope:'Read-only authoring coordinate atlas; not a Unity scene or server runtime snapshot',gaps:['Patrols/caravans and active events require live server state; no invented positions or timers','Interior lairs are anchored to the world entrance; private room floor plans are not outdoor terrain','Hidden exploration caches are deliberately excluded from map markers','Terrain redesign must preserve or explicitly reauthor these IDs, exits and coordinates']};
fs.mkdirSync(out,{recursive:true});fs.writeFileSync(path.join(out,'atlas.json'),JSON.stringify(data,null,2)+'\n');
const template=fs.readFileSync(path.join(__dirname,'templates/world-map-author-atlas.html'),'utf8');
fs.writeFileSync(path.join(out,'index.html'),template.replace('/*ATLAS_DATA*/',JSON.stringify(data).replace(/</g,'\\u003c')));
console.log(JSON.stringify({sectors:data.sectors.length,counts,totalMarkers:markers.length,openGateLinks:gates.length,unmapped:unmapped.length,sources:sources.size,output:path.relative(root,out)}));
