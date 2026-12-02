'use strict';
const fs=require('node:fs'),path=require('node:path');
const {audit,project}=require('./lib/road-network-topology');
const catalog=require('../data/kromka/sector-surfaces.json'),graph=require('../data/kromka/zone-graph.json');
const nativeFile=process.argv.find(a=>a.startsWith('--native='))?.slice(9);
let heightAt;
if(nativeFile){
 const rows=fs.readFileSync(nativeFile,'utf8').trim().split('\n').map(l=>JSON.parse(l)),byId=new Map(rows.flatMap(z=>z.roads.map(r=>[z.zoneId+'/'+r.id,r])));
 if(rows.length!==catalog.profiles.length)throw new Error('Native survey does not cover the installed world');
 heightAt=(p,v,r)=>{
  const row=byId.get(p.zoneId+'/'+r.id);if(!row)throw new Error('Missing actual road '+p.zoneId+'/'+r.id);
  let best=null;for(let i=1;i<row.samples.length;i++){
   const a=row.samples[i-1],b=row.samples[i];if(a[2]===null||b[2]===null)continue;
   const hit=project(v,{x:a[0],z:a[1]},{x:b[0],z:b[1]});
   if(!best||hit.distance<best.distance)best={distance:hit.distance,h:a[2]+(b[2]-a[2])*hit.t};
  }
  if(!best||best.distance>.005)throw new Error('Native sample does not lie on road '+p.zoneId+'/'+r.id+' '+JSON.stringify({v,best}));
  return best.h;
 };
}
const report=audit(catalog,graph,{heightAt});
const out=process.argv[2]||'D:/FOnline-work-runtime/road-network-oct25/topology-before.json';
fs.mkdirSync(path.dirname(out),{recursive:true});fs.writeFileSync(out,JSON.stringify(report,null,2));
console.log(JSON.stringify({routes:report.routes,segments:report.segments,components:report.components.map(c=>({count:c.length,example:c.slice(0,6)})),unpairedGates:report.unpairedGates,output:out}));
