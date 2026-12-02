'use strict';
const assert=require('node:assert/strict');
const crypto=require('node:crypto');
const {install}=require('./lib/road-network-navigation');
const {project}=require('./lib/road-network-topology');
const plan=require('../data/kromka/world-road-network-plan.json');
const pt=(x,z)=>({x,z}),same=(a,b)=>a.x===b.x&&a.z===b.z;
const road=(id,points,halfWidth=2.5)=>({id,type:'track',halfWidth,a:points[0],b:points.at(-1),points});
const height=(x,z)=>x*.02+z*.01;
function fixture(action){
 const p={zoneId:action.zoneId,locationId:action.zoneId,width:320,depth:320,roads:[],navigation:{nodes:[],sourceLinks:[],connections:[]}};
 const def={id:p.zoneId,grid:{step:2},zone:{nav:{nodes:[],links:[]}},surfaceSource:{navLinks:[]}};
 const add=(id,physical,source=physical)=>{p.navigation.nodes.push({id,source:{...source},...physical,y:height(physical.x,physical.z)+.1});def.zone.nav.nodes.push({id,tx:0,tz:0,surfaceSourcePoint:{...source},...physical,y:height(physical.x,physical.z)+.1});};
 if(p.zoneId==='z_15_02'){
  p.roads.push(road('zero_admin_access_1',[pt(-96,-64),pt(-160,-34.46154)],4));
  p.roads.push(road('zero_service_line_7',[pt(-160,-145.45455),pt(-145,-100),pt(-112,-70),pt(-96,-64)],4));
  p.roads.push(road('gate_west',[pt(17,-15),pt(-68.738612,24.642584),pt(-83.975716,28.622865),pt(-160,34.56)]));
  add('hub',pt(17,-15));add('gate_west',pt(-160,34.56),pt(-141,-35));add('gate_west_turn',pt(-68.738612,24.642584),pt(17,-35));
 }else{
  const target=action.route.b;
  p.roads.push(road('resource_south_trail',[pt(16,-69),pt(120,-75),pt(125,-105),pt(13,-133)],1.2));
  p.roads.push(road('gate_south',[pt(17,15),pt(16,-20),pt(target.x-8,target.z+4),pt(target.x+8,target.z-4),pt(-47.68,-160)]));
  // The reviewed rounded anchor lies on this bent fixture to source precision.
  p.roads[1].points.splice(3,0,{...target});
  add('hub',pt(17,15));add('gate_south',pt(-47.68,-160),pt(-47,-141));
 }
 add('unrelated_event',pt(110,100));
 const gate=p.zoneId==='z_15_02'?'gate_west':'gate_south';
 p.navigation.sourceLinks.push(['hub',gate],['hub','unrelated_event']);
 p.navigation.connections.push({id:71,from:'hub',to:'unrelated_event',points:[pt(17,p.zoneId==='z_15_02'?-15:15),pt(70,95),pt(110,100)]});
 def.zone.nav.links=structuredClone(p.navigation.sourceLinks);def.surfaceSource.navLinks=structuredClone(p.navigation.sourceLinks);
 p.roads.push(structuredClone(action.route));
 return {p,def,gate};
}
function reachable(links,a,b){const seen=new Set([a]),todo=[a];while(todo.length){const n=todo.pop();for(const l of links){const next=l[0]===n?l[1]:l[1]===n?l[0]:null;if(next&&!seen.has(next)){seen.add(next);todo.push(next);}}}return seen.has(b);}
let cases=0;
for(const action of plan.connect){
 const {p,def,gate}=fixture(action),before=structuredClone({p,def}),roadSHA=crypto.createHash('sha256').update(JSON.stringify(p.roads)).digest('hex'),result=install(p,def,action,height);
 assert(result.changed);assert(result.summary.addedConnections>0);
 assert.equal(crypto.createHash('sha256').update(JSON.stringify(p.roads)).digest('hex'),roadSHA,'Navigation cannot change road source or native-ground hashes');assert.deepEqual(p.roads,before.p.roads);
 for(const n of before.p.navigation.nodes)assert.deepEqual(p.navigation.nodes.find(v=>v.id===n.id),n,'Existing semantic node must retain actual and source coordinates');
 for(const n of before.def.zone.nav.nodes)assert.deepEqual(def.zone.nav.nodes.find(v=>v.id===n.id),n);
 for(const l of before.p.navigation.sourceLinks)assert(p.navigation.sourceLinks.some(v=>JSON.stringify(v)===JSON.stringify(l)));
 for(const l of before.def.zone.nav.links)assert(def.zone.nav.links.some(v=>JSON.stringify(v)===JSON.stringify(l)));
 assert.deepEqual(p.navigation.connections.find(c=>c.id===71),before.p.navigation.connections[0],'Existing non-road event path retained');
 assert.equal(new Set(p.navigation.connections.map(c=>c.id)).size,p.navigation.connections.length);
 const bound=p.roads.filter(r=>result.summary.roads.includes(r.id));
 for(const c of p.navigation.connections.filter(c=>c.id!==71)){
  const from=p.navigation.nodes.find(n=>n.id===c.from),to=p.navigation.nodes.find(n=>n.id===c.to);
  assert(same(c.points[0],from)&&same(c.points.at(-1),to),'New connection starts and ends at physical nodes');
  assert(same(c.points[0],c.points[1])||bound.some(r=>r.points.slice(1).some((b,i)=>project(c.points[0],r.points[i],b).distance<=1e-5&&project(c.points[1],r.points[i],b).distance<=1e-5)),'Every new segment follows an actual road segment, including bends');
 }
 for(const r of bound){
  for(const point of [r.points[0],r.points.at(-1)]){
   const n=p.navigation.nodes.find(n=>same(n.source||{},point)&&same(n,point));assert(n,'Full parent road endpoint represented');
   assert(reachable(p.navigation.sourceLinks,n.id,gate),r.id+' must reach existing gate');
   assert(reachable(def.zone.nav.links,n.id,gate),'Saved definition has the same route reachability');
  }
 }
 for(const point of [action.route.a,action.route.b])assert(p.navigation.nodes.some(n=>same(n.source||{},point)&&same(n,point)),'Exact connection anchor represented in split parent navigation');
 const after=structuredClone({p,def});assert.equal(install(p,def,action,height).changed,false,'Repeated installation is a no-op');assert.deepEqual({p,def},after);
 const broken=fixture(action),bad=structuredClone(action);bad.route.points[0]={x:100,z:100};bad.route.a=bad.route.points[0];broken.p.roads[broken.p.roads.length-1]=structuredClone(bad.route);const original=structuredClone(broken);
 assert.throws(()=>install(broken.p,broken.def,bad,height),/meet each parent|misses actual parent/);assert.deepEqual(broken,original,'Rejected off-road shortcut is atomic');
 const missing=fixture(action),old=structuredClone(missing);assert.throws(()=>install(missing.p,missing.def,action,()=>null),/Missing actual ground/);assert.deepEqual(missing,old,'Missing native ground cannot partially publish navigation');
 cases++;
}
console.log('Road network navigation PASS: '+cases+' reviewed links; complete bent parent paths, semantic gates, resource/service reachability, source parity, atomic failure and idempotency.');
