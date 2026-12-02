'use strict';

// Geometry audit of the installed road strips. Utilities/rail stay separate.
const auto = r => ['road', 'track', 'service_tunnel'].includes(r.type) && !r.blocked;
const points = r => r.points?.length > 1 ? r.points : [r.a, r.b];
const distance = (a,b) => Math.hypot(a.x-b.x,a.z-b.z);
const cross = (a,b) => a.x*b.z-a.z*b.x;
const mix = (a,b,t) => ({x:a.x+(b.x-a.x)*t,z:a.z+(b.z-a.z)*t});
function project(p,a,b) {
 const dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((p.x-a.x)*dx+(p.z-a.z)*dz)/(dx*dx+dz*dz||1)));
 const q=mix(a,b,t);return {t,q,distance:distance(p,q)};
}
function closest(a,b,c,d) {
 const u={x:b.x-a.x,z:b.z-a.z},v={x:d.x-c.x,z:d.z-c.z},w={x:c.x-a.x,z:c.z-a.z},den=cross(u,v);
 if(Math.abs(den)>1e-12){const t=cross(w,v)/den,s=cross(w,u)/den;if(t>=0&&t<=1&&s>=0&&s<=1)return {a:mix(a,b,t),b:mix(c,d,s),t,u:s,distance:0};}
 const rows=[];
 for(const [p,t] of [[a,0],[b,1]]){const q=project(p,c,d);rows.push({a:p,b:q.q,t,u:q.t,distance:q.distance});}
 for(const [p,s] of [[c,0],[d,1]]){const q=project(p,a,b);rows.push({a:q.q,b:p,t:q.t,u:s,distance:q.distance});}
 return rows.sort((a,b)=>a.distance-b.distance)[0];
}
function sets(count){const parent=Array.from({length:count},(_,i)=>i);function root(i){while(parent[i]!==i){parent[i]=parent[parent[i]];i=parent[i];}return i;}return {root,join(a,b){parent[root(a)]=root(b);}};}
function audit(catalog,graph,{heightAt,joinMetres=.1}={}) {
 const routes=[],segments=[],buckets=new Map(),links=[],levelGaps=[],unpairedEnds=[];
 for(const p of catalog.profiles)for(const r of p.roads.filter(auto)){
  const row={index:routes.length,id:p.zoneId+'/'+r.id,zone:p.zoneId,road:r.id,location:p.locationId,type:r.type,p,r,points:points(r)};
  row.width=r.halfWidth/p.width*p.mapSpan;routes.push(row);
  for(let i=1;i<row.points.length;i++){
   const convert=v=>({x:p.mapMinX+(v.x/p.width+.5)*p.mapSpan,z:p.mapMinY+(.5-v.z/p.depth)*p.mapSpan});
   const a=convert(row.points[i-1]),b=convert(row.points[i]);if(distance(a,b)<1e-10)continue;
   const segment={index:segments.length,owner:row,a,b,localA:row.points[i-1],localB:row.points[i]};segments.push(segment);
   const radius=row.width+joinMetres/p.width*p.mapSpan;
   for(let x=Math.floor(Math.min(a.x,b.x)-radius);x<=Math.floor(Math.max(a.x,b.x)+radius);x++)for(let z=Math.floor(Math.min(a.z,b.z)-radius);z<=Math.floor(Math.max(a.z,b.z)+radius);z++){
    const key=x+','+z;if(!buckets.has(key))buckets.set(key,[]);buckets.get(key).push(segment);
   }
  }
 }
 const topology=sets(routes.length),physical=sets(routes.length),pairs=new Set(),joined=new Set();
 function support(s,t){const v=mix(s.localA,s.localB,t);return s.owner.p.datum+heightAt(s.owner.p,v,s.owner.r)/s.owner.p.gain;}
 for(const rows of buckets.values())for(let i=0;i<rows.length;i++)for(let j=i+1;j<rows.length;j++){
  let a=rows[i],b=rows[j];if(a.owner.index===b.owner.index||a.owner.zone!==b.owner.zone)continue;
  const key=a.index<b.index?a.index+':'+b.index:b.index+':'+a.index;if(pairs.has(key))continue;pairs.add(key);
  const ownerKey=[a.owner.id,b.owner.id].sort().join('|');if(joined.has(ownerKey))continue;
  const hit=closest(a.a,a.b,b.a,b.b),tolerance=a.owner.width+b.owner.width+Math.max(joinMetres/a.owner.p.width*a.owner.p.mapSpan,joinMetres/b.owner.p.width*b.owner.p.mapSpan);
  if(hit.distance>tolerance+1e-9)continue;
  topology.join(a.owner.index,b.owner.index);
  const h=heightAt?Math.abs(support(a,hit.t)-support(b,hit.u))*Math.max(a.owner.p.gain,b.owner.p.gain):0;
  if(h>.2){levelGaps.push({a:a.owner.id,b:b.owner.id,gapMetres:h,at:hit.a});continue;}
  physical.join(a.owner.index,b.owner.index);joined.add(ownerKey);
  links.push({a:a.owner.id,b:b.owner.id,kind:'local-road-strip',at:hit.a,gapMetres:h});
 }
 const byZone=new Map(catalog.profiles.map(p=>[p.zoneId,p])),byRoute=new Map(routes.map(r=>[r.id,r])),graphZones=new Map(graph.zones.map(z=>[z.id,z])),visited=new Set();
 const reverse={north:'south',south:'north',east:'west',west:'east'};
 for(const zone of graph.zones)for(const [side,edge] of Object.entries(zone.edges||{})){
  const back=graphZones.get(edge.to)?.edges?.[reverse[side]];
  if(!edge.open||!back?.open||back.to!==zone.id)continue;const key=[zone.id,edge.to].sort().join('|');if(visited.has(key))continue;visited.add(key);
  const a=byRoute.get(zone.id+'/gate_'+side),b=byRoute.get(edge.to+'/gate_'+reverse[side]);
  if(!a||!b){unpairedEnds.push({a:zone.id,b:edge.to,side,legacy:!!(byZone.get(zone.id)?.legacyDam||byZone.get(edge.to)?.legacyDam)});continue;}
  const convert=(r,v)=>({x:r.p.mapMinX+(v.x/r.p.width+.5)*r.p.mapSpan,z:r.p.mapMinY+(.5-v.z/r.p.depth)*r.p.mapSpan});
  const av=a.points.at(-1),bv=b.points.at(-1),gap=distance(convert(a,av),convert(b,bv));
  const h=heightAt?Math.abs(a.p.datum+heightAt(a.p,av,a.r)/a.p.gain-b.p.datum-heightAt(b.p,bv,b.r)/b.p.gain)*Math.max(a.p.gain,b.p.gain):0;
  if(gap>1e-5){unpairedEnds.push({a:a.id,b:b.id,gapMap:gap,gapMetres:h});continue;}
  topology.join(a.index,b.index);
  if(h>.2){unpairedEnds.push({a:a.id,b:b.id,gapMap:gap,gapMetres:h});continue;}
  physical.join(a.index,b.index);links.push({a:a.id,b:b.id,kind:'paired-open-gate',gapMetres:h});
 }
 function components(set){const groups=new Map();for(const r of routes){const k=set.root(r.index);if(!groups.has(k))groups.set(k,[]);groups.get(k).push(r.id);}return [...groups.values()].sort((a,b)=>b.length-a.length);}
 return {schema:'roa.installedRoadTopology.v1',heightChecked:!!heightAt,routes:routes.length,segments:segments.length,links,components:components(physical),planComponents:components(topology),levelGaps,unpairedGates:unpairedEnds,nativeMovementAccepted:false};
}
module.exports={audit,closest,project,points,auto};
