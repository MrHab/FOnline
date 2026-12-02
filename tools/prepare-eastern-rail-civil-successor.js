'use strict';
// External-only authoring successor. The original authoring predecessor and
// the current publication CAS predecessor are deliberately separate receipts.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const P=require('./lib/straight-eastern-rail'),G=require('./build-sector-ground-lattices');
const root=path.resolve(__dirname,'..'),sha=b=>crypto.createHash('sha256').update(b).digest('hex');
function prepare(work,authoringFile){
 work=path.resolve(work);assert(!work.startsWith(root+path.sep),'Successor output must be external');fs.mkdirSync(work,{recursive:true});
 const currentFile=path.join(root,'data/kromka/sector-surfaces.json'),intentFile=path.join(root,'data/kromka/straight-eastern-rail.json'),current=fs.readFileSync(currentFile),oldIntent=fs.readFileSync(intentFile),original=fs.readFileSync(authoringFile),c=JSON.parse(original);
 assert.equal(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json'),'utf8'),current.toString(),'Current catalog mirrors differ');
 const plan=P.construct(c);P.apply(c,plan);P.assertSourceObjects(plan);
 const predecessor=JSON.parse(oldIntent);assert.deepEqual(plan.line,predecessor.line,'Accepted new railway axis changed');assert.deepEqual(plan.terminal,predecessor.terminal,'Accepted freight terminal changed');assert.deepEqual(plan.crossingApproaches,predecessor.crossingApproaches,'Accepted road approaches changed');
 const before=JSON.parse(original),bindings={schema:'roa.straightEasternRailAuthoringBindings.v1',sourceCatalogSHA256:sha(original),planSHA256:P.digest(plan),rows:plan.rows.map(row=>{const p=before.profiles.find(p=>p.zoneId===row.zoneId);assert.equal(P.digest(P.fields(p)),row.sourceSHA256,'Original authoring source row changed');return{zoneId:row.zoneId,sourceFullFieldsSHA256:row.sourceSHA256,sourceGeometrySHA256:P.digest(P.geometryFields(p))};})};
 for(const row of plan.rows){const p=c.profiles.find(p=>p.zoneId===row.zoneId);p.visibleShore=require('./lib/sector-shore').visibleShore(p,c.relief);for(const q of p.navigation?.nodes||[])q.y=+(require('../src/server/sector-surface').groundHeight(p,c.relief,q.x,q.z,true)+.1).toFixed(5);for(const q of p.functionalPlacements||[])q.y=+(require('../src/server/sector-surface').groundHeight(p,c.relief,q.x,q.z,true)+.1).toFixed(5);}
 const bytes=Buffer.from(JSON.stringify(c)),zones=plan.rows.map(r=>r.zoneId),request=G.requestFor(bytes,zones);
 const records={'before-catalog.json':current,'authoring-before-catalog.json':original,'plan.json':JSON.stringify(plan)+'\n','candidate.json':bytes,'source-bindings.json':JSON.stringify(bindings,null,2)+'\n','lattice-request.json':JSON.stringify(request),'selection.json':JSON.stringify({zoneIds:zones,componentId:P.COMPONENT}),'prepare.json':JSON.stringify({schema:'roa.easternRailPreparation.v1',sourceCatalogSHA256:sha(current),authoringSourceCatalogSHA256:sha(original),candidateSHA256:sha(bytes),planSHA256:P.digest(plan),intentBeforeSHA256:sha(oldIntent),nativeAccepted:false})};
 for(const[name,value]of Object.entries(records))fs.writeFileSync(path.join(work,name),value,{flag:'wx'});
 console.log(JSON.stringify({status:'CIVIL_SOURCE_SUCCESSOR_PREPARED_UNPUBLISHED',work,zones,candidateSHA256:sha(bytes),planSHA256:P.digest(plan),codeHash:request.codeHash,requestSHA256:sha(records['lattice-request.json'])}));return{plan,catalog:c,bindings,request};
}
if(require.main===module)prepare(process.argv[2]||'D:/tmp/kromka-rail-direct/prepared-civil-successor',process.argv[3]||'D:/tmp/kromka-rail-direct/prepared-terminal-final/before-catalog.json');
module.exports={prepare};
