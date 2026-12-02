'use strict';
const fs=require('node:fs');
const path=require('node:path');
const crypto=require('node:crypto');
const root=path.resolve(__dirname,'..');
const round=value=>Number(value.toFixed(5));
function buildCatalog(measured,{existing,mergeSelection=false,mergeZones=null,surfaceCatalog=null}={}){
if(measured.schema!=='roa.sectorVisualEnvelopes.v1'||!Array.isArray(measured.profiles))throw new Error('Invalid native visual envelope measurement.');
if(new Set(measured.profiles.map(p=>p.locationId)).size!==measured.profiles.length)throw Error('Duplicate measured location.');
if(mergeSelection&&mergeZones!==null)throw Error('Choose one exact native envelope merge selection.');
if(mergeZones!==null){
 if(!Array.isArray(mergeZones)||!mergeZones.length||new Set(mergeZones).size!==mergeZones.length||mergeZones.some(id=>typeof id!=='string'||!id)||measured.profiles.length!==mergeZones.length
   ||new Set(measured.profiles.map(p=>p.zoneId)).size!==mergeZones.length||measured.profiles.some(p=>!mergeZones.includes(p.zoneId)))throw Error('Incomplete/unknown selected zone measurement.');
 if(existing?.schema!=='roa.sectorVisualBounds.v1'||existing.profiles?.length!==196||new Set(existing.profiles.map(p=>p.locationId)).size!==196)throw Error('Existing complete visual bounds catalogue required.');
 if(surfaceCatalog?.schema!=='roa.sectorSurfaces.v1'||surfaceCatalog.profiles?.length!==197||new Set(surfaceCatalog.profiles.map(p=>p.zoneId)).size!==197||new Set(surfaceCatalog.profiles.map(p=>p.locationId)).size!==197)throw Error('Complete actual sector/location mapping required.');
 const by=new Map(surfaceCatalog.profiles.map(p=>[p.locationId,p.zoneId]));
 for(const p of measured.profiles)if(by.get(p.locationId)!==p.zoneId||!existing.profiles.some(q=>q.locationId===p.locationId))throw Error('Measured zone cannot replace this location.');
 if(measured.selectedLocationIds&&(new Set(measured.selectedLocationIds).size!==mergeZones.length||measured.profiles.some(p=>!measured.selectedLocationIds.includes(p.locationId))))throw Error('Selected location header disagrees with zone selection.');
}else if(mergeSelection){
 const ids=measured.selectedLocationIds;
 if(!Array.isArray(ids)||!ids.length||new Set(ids).size!==ids.length||measured.profiles.length!==ids.length
    ||new Set(measured.profiles.map(p=>p.locationId)).size!==ids.length||measured.profiles.some(p=>!ids.includes(p.locationId))
    ||existing?.schema!=='roa.sectorVisualBounds.v1'||existing.profiles.length!==196||ids.some(id=>!existing.profiles.some(p=>p.locationId===id)))
  throw new Error('Incomplete/unknown selected native visual envelope measurement.');
}else if(measured.profiles.length!==196||measured.selectedLocationIds?.length)throw new Error('Incomplete native visual envelope measurement.');
let profiles=measured.profiles.map(p=>({locationId:p.locationId,objects:p.objects
  .filter(row=>row.role!=='terrain')
  .map(row=>({id:row.id,centerX:round(row.centerX),centerZ:round(row.centerZ),halfX:round(row.halfX),halfZ:round(row.halfZ),minY:round(row.minY),maxY:round(row.maxY)}))
  .sort((a,b)=>a.id.localeCompare(b.id))})).sort((a,b)=>a.locationId.localeCompare(b.locationId));
for(const p of profiles)for(const row of p.objects)
  if(!Object.values(row).every(v=>typeof v==='string'||Number.isFinite(v))||row.halfX<0||row.halfZ<0||row.maxY<row.minY)
    throw new Error('Invalid native visual bounds '+p.locationId+' '+row.id);
const catalog={schema:'roa.sectorVisualBounds.v1',profiles};
if(mergeSelection||mergeZones!==null){
 const replacements=new Map(profiles.map(p=>[p.locationId,p]));
 catalog.profiles=existing.profiles.map(p=>replacements.get(p.locationId)||p).sort((a,b)=>a.locationId.localeCompare(b.locationId));
}
catalog.sourceHash=crypto.createHash('sha256').update(JSON.stringify(catalog)).digest('hex');
return catalog;
}
function run(args=process.argv.slice(2)){
 const input=args[0];if(!input)throw new Error('Pass the JSON measured by RoaSectorVisualClearanceProbe.');
 const file=path.join(root,'data/kromka/sector-visual-bounds.json'),mergeSelection=args.includes('--merge-selection'),zoneArgs=args.filter(arg=>arg.startsWith('--merge=')),outArgs=args.filter(arg=>arg.startsWith('--out='));if(zoneArgs.length>1||outArgs.length>1)throw Error('Duplicate native bounds output/merge argument.');
 const mergeZones=zoneArgs.length?zoneArgs[0].slice(8).split(','):null,output=outArgs.length?path.resolve(outArgs[0].slice(6)):file;if(outArgs.length&&!outArgs[0].slice(6))throw Error('Missing native bounds output path.');
 const measured=JSON.parse(fs.readFileSync(input,'utf8')),catalog=buildCatalog(measured,{mergeSelection,mergeZones,existing:mergeSelection||mergeZones!==null?JSON.parse(fs.readFileSync(file,'utf8')):undefined,surfaceCatalog:mergeZones!==null?JSON.parse(fs.readFileSync(path.join(root,'data/kromka/sector-surfaces.json'),'utf8')):undefined});
 fs.writeFileSync(output,JSON.stringify(catalog)+'\n');
 console.log('Native visual envelopes: '+catalog.profiles.length+' sectors; refreshed '+measured.profiles.length+' from actual saved scenes.');return catalog;
}
if(require.main===module)run();
module.exports={buildCatalog,run};
