'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {createResourceGroundPolicy}=require('../src/server/resource-ground-placement'),S=require('../src/server/sector-surface');
const c=require('../data/kromka/sector-surfaces.json');let resources=0,plots=0;const invalid=[];
for(const p of c.profiles){
 const file=path.join(__dirname,'..',p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json'),d=JSON.parse(fs.readFileSync(file));
 const policy=createResourceGroundPolicy({profile:p,definition:d,isWaterAt:(x,z,r)=>p.legacyDam?require('../src/server/dam-road-river').isWaterAt(x,z,r):S.isWaterAt(p,x,z,r,c.relief)}),moves=new Map((p.placements||[]).map(q=>[q.id,q]));
 for(const row of d.objects||[]){if(!(row.resourceType||row.resource)||moves.get(row.id)?.remove)continue;resources++;const at=moves.get(row.id)||row.surfacePlacement||row.position,r=Math.max(.4,Math.hypot(row.footprint?.x||1,row.footprint?.z||1)/2),reason=policy.reason(at.x,at.z,r,{objectId:row.id});if(reason)invalid.push({zone:p.zoneId,id:row.id,reason});}
 for(const plot of d.cityPlan?.plots||[]){plots++;assert(policy.reason((plot.tx+.5)*2-p.width/2,(plot.tz+.5)*2-p.depth/2,1.4),'City plot accepts resource '+d.id+'/'+plot.id);}
}
assert.deepEqual(invalid,[]);assert(resources>3800&&plots>0);const report={sectors:c.profiles.length,resources,plots,invalid};
if(process.env.ROA_RESOURCE_GROUND_WORK)fs.writeFileSync(process.env.ROA_RESOURCE_GROUND_WORK+'/world-final.json',JSON.stringify(report,null,2));console.log(JSON.stringify(report));
