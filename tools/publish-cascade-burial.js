'use strict';
const fs=require('node:fs'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const P=require('./lib/cascade-trunk-plan'),L=require('../src/server/sector-ground-lattice');
const main='data/kromka/sector-surfaces.json',mirror='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json',work='D:/FOnline-work-runtime/cascade-burial';
const bytes=fs.readFileSync(main),c=JSON.parse(bytes),report=JSON.parse(fs.readFileSync(work+'/trunks.json'));
assert.equal(report.status,'PASS');assert.equal(report.catalogSHA256,crypto.createHash('sha256').update(bytes).digest('hex'),'Catalog changed since native pipe measurement');assert.equal(fs.readFileSync(mirror,'utf8'),bytes.toString());
const beforeGeometry=L.geometryHash(c),beforeBits=c.profiles.map(p=>p.groundLattice?.vertexBits),plan={schema:'roa.cascadeTrunkBurialPlan.v1',rows:[]};
for(const owner of report.results)for(const patch of owner.processPipesOverrides){
  assert(owner.minimumNativeCoverMetres>=1.1999&&owner.maximumNativeCoverMetres<=40);
  const profile=c.profiles.find(p=>p.zoneId===owner.zoneId),source=profile.processPipes.find(r=>r.id===patch.id);assert(source);
  const result={...source,style:'process',points:patch.points,supports:patch.supports};result.a=result.points[0];result.b=result.points.at(-1);
  plan.rows.push({zoneId:profile.zoneId,id:source.id,sourceSHA256:P.digest(source),resultSHA256:P.digest(result),result});
}
assert.equal(plan.rows.length,9);P.apply(c,plan);const once=P.digest(c);P.apply(c,plan);assert.equal(P.digest(c),once);
assert.equal(L.geometryHash(c),beforeGeometry,'Burial must not alter terrain');assert.deepEqual(c.profiles.map(p=>p.groundLattice?.vertexBits),beforeBits);
c.cascadeTrunkBurial={schema:plan.schema,planSHA256:P.digest(plan)};delete c.sourceHash;c.sourceHash=P.digest(c);
fs.writeFileSync(work+'/before-publication.json',bytes);fs.writeFileSync('data/kromka/cascade-trunk-burial.json',JSON.stringify(plan)+'\n');
const output=JSON.stringify(c)+'\n';for(const file of[main,mirror])fs.writeFileSync(file,output);
fs.writeFileSync(work+'/publication.json',JSON.stringify({status:'PASS',rows:9,terrainUnchanged:true,sourceHash:c.sourceHash})+'\n');console.log('Published nine actual native buried process-pipe slices; terrain unchanged.');
