'use strict';
// The source catalogue and saved terrain already own this field. Preserve the
// Unity resource identity while removing its obsolete pre-world-rebuild samples.
const fs=require('node:fs'),assert=require('node:assert/strict'),path=require('node:path'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..'),target=path.join(root,'unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset'),work=process.env.ROA_ROAD_NETWORK_WORK||'D:/FOnline-work-runtime/road-network-oct25';
const hash=b=>crypto.createHash('sha256').update(b).digest('hex');
function sync(write=false){
 const c=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/sector-surfaces.json'))),field=c.relief,before=fs.readFileSync(target,'utf8'),meta=fs.readFileSync(target+'.meta');
 const preserved=fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/StvorGroundRelief.asset'));
 assert(field.heights.length===field.samplesX*field.samplesY&&field.heights.every(h=>Number.isFinite(h)&&Math.fround(h)===h));
 const head=before.slice(0,before.indexOf('  Heights:'));
 for(const[key,value]of[['SamplesX',field.samplesX],['SamplesY',field.samplesY],['WidthPoints',field.width],['HeightPoints',field.depth]])assert(new RegExp('  '+key+': '+value+'(?:\\r?\\n)').test(head),'Resource dimensions differ');
 const text=head+'  Heights:\n'+field.heights.map(h=>'  - '+h+'\n').join('');
 const parsed=text.slice(text.indexOf('  Heights:')).split(/\r?\n/).slice(1).filter(Boolean).map(l=>Number(l.trim().slice(2)));assert.deepEqual(parsed,field.heights);
 const native=fs.readFileSync(work+'/connection-ground.jsonl','utf8').trim().split('\n').map(JSON.parse),surface=require('../src/server/sector-surface'),proof=[];
 for(const id of ['z_15_02','z_08_08','z_04_12']){const p=c.profiles.find(p=>p.zoneId===id),packet=native.find(p=>p.zoneId===id);assert(!p.hasGroundLattice&&!p.surfacePatches?.length);let maximum=0;for(const v of packet.vertices)maximum=Math.max(maximum,Math.abs(surface.outdoorGroundHeight(p,field,v[0],v[2])-v[1]));assert(maximum<.0002,'Canonical field differs from installed native ground '+id);proof.push({zoneId:id,vertices:packet.vertices.length,maxSavedGroundDifference:maximum});}
 if(write&&text!==before){const backup=work+'/before-network/unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset';fs.mkdirSync(path.dirname(backup),{recursive:true});assert(!fs.existsSync(backup),'Inspect existing relief backup before replacing again');fs.writeFileSync(backup,before);fs.writeFileSync(target,text);}
 assert.equal(fs.readFileSync(target+'.meta').toString(),meta.toString(),'Resource GUID changed');assert.equal(hash(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/StvorGroundRelief.asset'))),hash(preserved));
 const report={schema:'roa.worldReliefResourceSync.v1',write,samples:parsed.length,sourceHash:c.sourceHash,canonicalFieldSHA256:hash(JSON.stringify(field)),resourceSHA256:hash(text),unchangedResourceIdentity:true,unchangedDedicatedStvorResource:true,proof};fs.writeFileSync(work+'/relief-resource-report.json',JSON.stringify(report,null,2));console.log(JSON.stringify(report,null,2));
}
if(require.main===module)sync(process.argv.includes('--write'));
module.exports={sync};
