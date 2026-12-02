'use strict';
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..'),work=process.env.ROA_RESOURCE_GROUND_WORK||'D:/FOnline-work-runtime/resource-ground-oct25';
const c=require('../data/kromka/sector-surfaces.json'),S=require('../src/server/sector-surface'),{createResourceGroundPolicy}=require('../src/server/resource-ground-placement');
const hash=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
function run(){
 const bounds=new Map(JSON.parse(fs.readFileSync(path.join(root,'data/kromka/sector-visual-bounds.json'))).profiles.map(p=>[p.locationId,new Map(p.objects.map(q=>[q.id,q]))]));
 const reports=[],requests=[];let resources=0;
 for(const p of c.profiles){
  const file=path.join(root,p.locationId===p.zoneId?'data/zones/authored/'+p.zoneId+'.json':'data/locations/'+p.locationId+'.json'),d=JSON.parse(fs.readFileSync(file));
  const policy=createResourceGroundPolicy({profile:p,definition:d,isWaterAt:(x,z,r)=>p.legacyDam?require('../src/server/dam-road-river').isWaterAt(x,z,r):S.isWaterAt(p,x,z,r,c.relief)}),moves=new Map((p.placements||[]).map(q=>[q.id,q]));
  const effective=o=>moves.get(o.id)||o.surfacePlacement||o.position;
  const reserved=[];
  for(const row of d.objects||[]){
   if(!(row.resourceType||row.resource)||moves.get(row.id)?.remove)continue;resources++;
   const at=effective(row),radius=Math.max(.4,Math.hypot(row.footprint?.x||1,row.footprint?.z||1)/2),reason=policy.reason(at.x,at.z,radius,{objectId:row.id});
   if(!reason)continue;
   const native=bounds.get(p.locationId)?.get(row.id),fullRadius=Math.max(radius,native?Math.hypot(native.halfX,native.halfZ)+Math.hypot(native.centerX,native.centerZ):0),candidates=[];
   for(let distance=2;distance<=128&&candidates.length<500;distance+=2){
    const count=Math.max(24,Math.ceil(distance*Math.PI));for(let i=0;i<count&&candidates.length<500;i++){
     const angle=2*Math.PI*i/count,x=Math.fround(at.x+distance*Math.cos(angle)),z=Math.fround(at.z+distance*Math.sin(angle));
     if(policy.reason(x,z,fullRadius+.3,{objectId:row.id}))continue;
     if(reserved.some(q=>Math.hypot(x-q.x,z-q.z)<fullRadius+q.radius+1))continue;
     if(d.objects.some(o=>o.id!==row.id&&(o.resourceType||o.resource)&&!moves.get(o.id)?.remove&&Math.hypot(x-effective(o).x,z-effective(o).z)<fullRadius+Math.max(.4,Math.hypot(o.footprint?.x||1,o.footprint?.z||1)/2)+.5))continue;
     const h=S.outdoorGroundHeight(p,c.relief,x,z),spread=Math.max(...[0,1,2,3].map(k=>Math.abs(S.outdoorGroundHeight(p,c.relief,x+radius*Math.cos(k*Math.PI/2),z+radius*Math.sin(k*Math.PI/2))-h)));
     if(spread>(row.model==='oilPumpJack'?.3:1.5))continue;candidates.push({x,z,distance});
    }
   }
   if(!candidates.length)throw Error('No soil candidates '+p.zoneId+'/'+row.id);
   reports.push({zoneId:p.zoneId,locationId:p.locationId,id:row.id,reason,original:at,radius,fullRadius,candidates:candidates.length});
   requests.push({zoneId:p.zoneId,locationId:p.locationId,id:row.id,model:row.model,definitionSHA256:hash(d),profileSHA256:hash(p),original:at,radius:fullRadius,candidates});reserved.push({...candidates[0],radius:fullRadius});
  }
 }
 fs.mkdirSync(work,{recursive:true});fs.writeFileSync(work+'/requests.json',JSON.stringify({sourceHash:c.sourceHash,requests},null,2));fs.writeFileSync(work+'/audit.json',JSON.stringify({sourceHash:c.sourceHash,sectors:c.profiles.length,resources,violations:reports},null,2));
 const affected=new Set(requests.map(r=>r.zoneId));const needed=p=>c.profiles.some(q=>affected.has(q.zoneId)&&Math.abs(q.mapMinX-p.mapMinX)<=q.mapSpan&&Math.abs(q.mapMinY-p.mapMinY)<=q.mapSpan);
 fs.writeFileSync(work+'/profiles.json',JSON.stringify({sourceHash:c.sourceHash,profiles:c.profiles.filter(needed)})+'\n');
 console.log(JSON.stringify({sectors:c.profiles.length,resources,violations:reports},null,2));
}
if(require.main===module)run();module.exports={run};
