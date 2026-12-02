'use strict';
// Default is a proposal outside the repository. --apply copies reviewed changes
// to an explicit staging directory; publication to authored locations is separate.
const fs=require('node:fs'),path=require('node:path');
const housing=require('./lib/city-residential-relocation');
const root=path.resolve(__dirname,'..'),args=process.argv.slice(2);
const option=(name,fallback)=>{const i=args.indexOf(name);return i<0?fallback:args[i+1];};
const work='D:/FOnline-work-runtime/city-housing-relocation';
const inventoryFile=option('--inventory',path.join(work,'inventory.json'));
const planFile=option('--plan',path.join(work,'proposal.json'));
const read=file=>JSON.parse(fs.readFileSync(file,'utf8'));
if(args.includes('--normalize-published')){
  for(const id of housing.cities){const file=path.join(root,'data/locations',id+'.json'),source=read(file),next=housing.normalizeMunicipalRetirement(source);if(housing.digest(source)!==housing.digest(next))fs.writeFileSync(file,JSON.stringify(next,null,2)+'\n');}
  console.log('Normalized existing municipal retirement records without changing their IDs or poses.');
}else if(args.includes('--seal-native')){
  const plan=read(planFile);for(const city of plan.cities){const source=read(path.join(root,'data/locations',city.id+'.json'));city.acceptedNativePlotGuard=housing.digest(source.objects.filter(o=>o.id.startsWith('plot_')));}
  fs.writeFileSync(planFile,JSON.stringify(plan,null,2)+'\n');console.log('Recorded saved native plot descriptors for idempotent future application.');
}else if(args.includes('--apply')){
  const out=option('--out-dir',null);if(!out)throw Error('--apply requires an explicit --out-dir staging directory');
  if(path.resolve(out).toLowerCase()===path.join(root,'data/locations').toLowerCase())throw Error('Authoritative city publication belongs to the main integration step');
  const plan=read(planFile),guards={};fs.mkdirSync(out,{recursive:true});
  for(const city of plan.cities){const file=path.join(root,'data/locations',city.id+'.json'),source=read(file);guards[city.id]=require('node:crypto').createHash('sha256').update(fs.readFileSync(file)).digest('hex');const next=housing.apply(source,city);fs.writeFileSync(path.join(out,city.id+'.json'),JSON.stringify(next,null,2)+'\n');}
  fs.writeFileSync(path.join(out,'source-guards.json'),JSON.stringify(guards,null,2)+'\n');
  console.log('Staged residential changes in '+path.resolve(out));
}else{
  const inventory=read(inventoryFile),surfaces=read(path.join(root,'data/kromka/sector-surfaces.json'));
  const proposals=housing.cities.map(id=>housing.proposal(read(path.join(root,'data/locations',id+'.json')),inventory.cities.find(c=>c.id===id),surfaces.profiles.find(p=>p.locationId===id)));
  const result={schema:'roa.cityResidentialLayouts.v1',nativeInventorySHA256:housing.digest(inventory),cities:proposals,nativeAcceptance:false};
  fs.mkdirSync(path.dirname(planFile),{recursive:true});fs.writeFileSync(planFile,JSON.stringify(result,null,2)+'\n');
  console.log(JSON.stringify(proposals.map(c=>({city:c.id,moves:c.moves.map(m=>({id:m.id,x:m.to.x,z:m.to.z,relief:m.ground.range})),retire:c.retire.map(r=>r.id)})),null,2));
}
