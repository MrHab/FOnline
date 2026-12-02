'use strict';

// Append navigation along the actual road controls. Splits are navigation-only:
// authored roads and their native-ground source hashes remain untouched.
const assert=require('node:assert/strict');
const {project}=require('./road-network-topology');
const same=(a,b)=>a.x===b.x&&a.z===b.z;
const xz=v=>({x:v.x,z:v.z});
const controls=r=>r.points?.length>1?r.points:[r.a,r.b];
const pair=(a,b)=>[a,b].sort().join('\0');

function install(profile,definition,action,heightAt){
 assert.equal(action.zoneId,profile.zoneId,'Road navigation owner mismatch');
 assert.equal(definition.id,profile.locationId||profile.zoneId,'Definition owner mismatch');
 assert.equal(typeof heightAt,'function','Actual ground height callback required');
 assert(action.route?.id&&action.anchors?.length>=2,'Missing reviewed road connection');
 assert(profile.navigation&&definition.zone?.nav,'Existing navigation required');
 const navigation=structuredClone(profile.navigation),nav=structuredClone(definition.zone.nav);
 navigation.nodes ||= [];navigation.sourceLinks ||= [];navigation.connections ||= [];
 nav.nodes ||= [];nav.links ||= [];
 const roadIds=[...new Set([...action.anchors.map(a=>a.roadId),...(profile.zoneId==='z_15_02'?['zero_service_line_7']:[]),action.route.id])];
 const roads=new Map(roadIds.map(id=>{const found=profile.roads.find(r=>r.id===id);assert(found,'Missing installed road '+id);return[id,structuredClone(found)];}));
 const summary={roads:roadIds,insertedControls:0,addedProfileNodes:0,addedDefinitionNodes:0,addedConnections:0,addedLinks:0};
 const valid=v=>{assert(v&&Number.isFinite(v.x)&&Number.isFinite(v.z),'Invalid road navigation point');assert(Math.abs(v.x)<=profile.width/2+1e-6&&Math.abs(v.z)<=profile.depth/2+1e-6,'Road navigation outside owner');};
 function insert(road,point,required){
  valid(point);const rows=controls(road);if(rows.some(v=>same(v,point)))return true;
  let hit=null;for(let i=1;i<rows.length;i++){const p=project(point,rows[i-1],rows[i]);if(!hit||p.distance<hit.distance)hit={...p,index:i};}
  if(!hit||hit.distance>1e-5){assert(!required,'Connection anchor misses actual parent polyline '+road.id);return false;}
  road.points=rows.map(v=>({...v}));road.points.splice(hit.index,0,xz(point));summary.insertedControls++;return true;
 }
 const connection=roads.get(action.route.id),linkPoints=controls(connection);linkPoints.forEach(valid);
 assert.deepEqual(linkPoints.map(xz),controls(action.route).map(xz),'Installed connection differs from reviewed route');
 for(const anchor of action.anchors){const parent=roads.get(anchor.roadId),matches=[linkPoints[0],linkPoints.at(-1)].filter(v=>{
  const p=controls(parent);return p.slice(1).some((b,i)=>project(v,p[i],b).distance<=1e-5);
 });assert(matches.length===1,'Connection must meet each parent at exactly one end '+parent.id);insert(parent,matches[0],true);}
 // Existing semantic nodes can have an old source location and a corrected
 // physical location. Keep both unchanged and attach only at their real XZ.
 const semantics=new Map(navigation.nodes.filter(n=>!n.id.startsWith('network_')).map(n=>[n.id,n]));
 for(const n of nav.nodes)if(!/^(surface_|network_)/.test(n.id)&&!semantics.has(n.id))semantics.set(n.id,{id:n.id,source:xz(n.surfaceSourcePoint||n),x:n.x,y:n.y,z:n.z});
 for(const n of semantics.values())if(Number.isFinite(n.x)&&Number.isFinite(n.z))for(const r of roads.values())insert(r,n,false);
 const pById=new Map(navigation.nodes.map(n=>[n.id,n])),dById=new Map(nav.nodes.map(n=>[n.id,n]));
 assert.equal(pById.size,navigation.nodes.length,'Duplicate profile nav ID');assert.equal(dById.size,nav.nodes.length,'Duplicate definition nav ID');
 const sourceIndex=new Map();for(const n of navigation.nodes)if(n.source&&same(n.source,n))sourceIndex.set(n.x+'\0'+n.z,n.id);
 function definitionNode(id,v,source){
  if(dById.has(id)){const old=dById.get(id);assert(Number.isFinite(old.x)&&Number.isFinite(old.z)&&Math.hypot(old.x-v.x,old.z-v.z)<=1e-5,'Profile/definition navigation endpoint disagrees '+id);return;}
  const y=heightAt(v.x,v.z);assert(Number.isFinite(y),'Missing actual ground for navigation '+id);
  const step=definition.grid?.step||2,n={id,tx:Math.max(0,Math.min(Math.round(profile.width/step)-1,Math.floor((v.x+profile.width/2)/step))),tz:Math.max(0,Math.min(Math.round(profile.depth/step)-1,Math.floor((v.z+profile.depth/2)/step))),surfaceSourcePoint:xz(source),x:v.x,y:y+.1,z:v.z};
  nav.nodes.push(n);dById.set(id,n);summary.addedDefinitionNodes++;
 }
 function node(road,index,v){
  const key=v.x+'\0'+v.z;let id=sourceIndex.get(key);
  if(!id){id='network_'+road.id+'_'+index;let old=pById.get(id);
   // A second reviewed branch may split a previously installed parent. Existing
   // IDs keep their meaning; allocate a new suffix for the newly inserted node.
   if(old&&!(same(old.source,v)&&same(old,v))){let suffix=0;while(pById.has('network_'+road.id+'_'+suffix))suffix++;id='network_'+road.id+'_'+suffix;old=pById.get(id);}
   if(!old){const y=heightAt(v.x,v.z);assert(Number.isFinite(y),'Missing actual ground for navigation '+id);const n={id,source:xz(v),x:v.x,z:v.z,y:y+.1};navigation.nodes.push(n);pById.set(id,n);summary.addedProfileNodes++;}
   sourceIndex.set(key,id);
  }definitionNode(id,v,v);return id;
 }
 const sourcePairs=new Set(navigation.sourceLinks.map(l=>pair(...l))),definitionPairs=new Set(nav.links.map(l=>pair(...l)));
 assert(navigation.connections.every(c=>Number.isInteger(c.id)),'Navigation connection IDs must be integers');
 let nextId=Math.max(-1,...navigation.connections.map(c=>c.id))+1;
 function edge(from,to,a,b){
  if(from===to)return;const key=pair(from,to);
  if(!sourcePairs.has(key)){navigation.sourceLinks.push([from,to]);sourcePairs.add(key);summary.addedLinks++;}
  if(!definitionPairs.has(key)){nav.links.push([from,to]);definitionPairs.add(key);summary.addedLinks++;}
  const exists=navigation.connections.some(c=>(c.from===from&&c.to===to&&c.points.length===2&&same(c.points[0],a)&&same(c.points[1],b))||(c.from===to&&c.to===from&&c.points.length===2&&same(c.points[0],b)&&same(c.points[1],a)));
  if(!exists){navigation.connections.push({id:nextId++,from,to,points:[xz(a),xz(b)]});summary.addedConnections++;}
 }
 for(const r of roads.values()){
  const rows=controls(r),ids=rows.map((v,i)=>node(r,i,v));for(let i=1;i<rows.length;i++)edge(ids[i-1],ids[i],rows[i-1],rows[i]);
  for(let i=0;i<rows.length;i++)for(const n of semantics.values())if(same(n,rows[i])&&n.id!==ids[i]){
   if(!pById.has(n.id)){navigation.nodes.push(structuredClone(n));pById.set(n.id,n);summary.addedProfileNodes++;}definitionNode(n.id,n,n.source||n);edge(n.id,ids[i],rows[i],rows[i]);
  }
 }
 const sourceNav=definition.surfaceSource?.navLinks?structuredClone(definition.surfaceSource.navLinks):null;
 if(sourceNav){const keys=new Set(sourceNav.map(l=>pair(...l)));for(const l of navigation.sourceLinks)if(!keys.has(pair(...l))){sourceNav.push(l.slice());keys.add(pair(...l));}}
 const changed=Boolean(JSON.stringify(profile.navigation)!==JSON.stringify(navigation)||JSON.stringify(definition.zone.nav)!==JSON.stringify(nav)||(sourceNav&&JSON.stringify(sourceNav)!==JSON.stringify(definition.surfaceSource.navLinks)));
 if(changed){profile.navigation=navigation;definition.zone.nav=nav;if(sourceNav)definition.surfaceSource.navLinks=sourceNav;}
 return {changed,summary};
}
module.exports={install};
