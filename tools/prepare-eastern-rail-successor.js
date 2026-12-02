'use strict';
// Re-author a finite successor from the immutable original while retaining all
// current unrelated profiles and accepted concrete products.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const P=require('./lib/straight-eastern-rail'),G=require('./build-sector-ground-lattices');
const sha=b=>crypto.createHash('sha256').update(b).digest('hex');
const previous=path.resolve(process.argv[2]),work=path.resolve(process.argv[3]);
assert(!fs.existsSync(work),'Successor directory already exists');fs.mkdirSync(work,{recursive:true});
const originalBytes=fs.readFileSync(path.join(previous,'authoring-before-catalog.json')),original=JSON.parse(originalBytes);
const originalRows=original.profiles.map(p=>({zoneId:p.zoneId,sourceFullFieldsSHA256:P.digest(P.fields(p)),sourceGeometrySHA256:P.digest(P.geometryFields(p))}));
const plan=P.construct(original);P.apply(original,plan);
const beforeBytes=fs.readFileSync('data/kromka/sector-surfaces.json'),current=JSON.parse(beforeBytes),prior=JSON.parse(fs.readFileSync('data/kromka/straight-eastern-rail.json'));
assert.equal(fs.readFileSync('unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json','utf8'),beforeBytes.toString());
const selected=plan.rows.map(r=>r.zoneId),changed=[];
for(const row of plan.rows){const p=current.profiles.find(p=>p.zoneId===row.zoneId),old=prior.rows.find(q=>q.zoneId===row.zoneId),fresh=original.profiles.find(p=>p.zoneId===row.zoneId);assert(old);assert.equal(P.digest(P.fields(p)),old.resultSHA256,'Concurrent physical change '+row.zoneId);
 if(P.digest(P.fields(p))!==row.resultSHA256)changed.push(row.zoneId);
 for(const key of new Set([...Object.keys(P.fields(p)),...Object.keys(P.fields(fresh))]))if(Object.hasOwn(fresh,key))p[key]=structuredClone(fresh[key]);else delete p[key];
}
P.apply(current,plan);
// The retention authority explicitly starts from the immutable city snapshot.
current.profiles.find(p=>p.zoneId==='z_15_10').groundLattice=structuredClone(original.profiles.find(p=>p.zoneId==='z_15_10').groundLattice);
for(const id of selected){const p=current.profiles.find(p=>p.zoneId===id);p.visibleShore=require('./lib/sector-shore').visibleShore(p,current.relief);}
const candidate=Buffer.from(JSON.stringify(current)),request=G.requestFor(candidate,selected);
const bindings={schema:'roa.straightEasternRailAuthoringBindings.v1',sourceCatalogSHA256:sha(originalBytes),planSHA256:P.digest(plan),rows:selected.map(id=>originalRows.find(q=>q.zoneId===id))};
const files={'before-catalog.json':beforeBytes,'authoring-before-catalog.json':originalBytes,'candidate.json':candidate,'plan.json':JSON.stringify(plan)+'\n','source-bindings.json':JSON.stringify(bindings,null,2)+'\n','lattice-request.json':JSON.stringify(request),'selection.json':JSON.stringify({zoneIds:selected,physicallyChangedZoneIds:changed,componentId:P.COMPONENT}),'prepare.json':JSON.stringify({schema:'roa.easternRailPreparation.v1',sourceCatalogSHA256:sha(beforeBytes),candidateSHA256:sha(candidate),planSHA256:P.digest(plan),intentBeforeSHA256:sha(fs.readFileSync('data/kromka/straight-eastern-rail.json')),nativeAccepted:false})};
for(const [name,bytes]of Object.entries(files))fs.writeFileSync(path.join(work,name),bytes,{flag:'wx'});
fs.copyFileSync(path.join(previous,'native-road-before.json'),path.join(work,'native-road-before.json'),fs.constants.COPYFILE_EXCL);
fs.mkdirSync(path.join(work,'control'));for(const name of['lattice-request.json','lattice-export.json','selection.json'])fs.copyFileSync(path.join(previous,'control',name),path.join(work,'control',name),fs.constants.COPYFILE_EXCL);
assert.equal(JSON.parse(fs.readFileSync(path.join(work,'control/lattice-request.json'))).codeHash,request.codeHash,'Original actual control cannot be reused after code changes');
console.log(JSON.stringify({status:'PREPARED_UNPUBLISHED_SUCCESSOR',zoneIds:selected,physicallyChangedZoneIds:changed,actualOriginalControlReused:true,codeHash:request.codeHash}));
