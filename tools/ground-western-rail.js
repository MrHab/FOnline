'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const P=require('./lib/grounded-western-rail'),L=require('../src/server/sector-ground-lattice'),G=require('../src/server/sector-soil-grading');
const root=path.resolve(__dirname,'..'),work='D:/FOnline-work-runtime/grounded-rail';
const main='data/kromka/sector-surfaces.json',mirror='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json';
const read=file=>JSON.parse(fs.readFileSync(file)),digest=P.digest;
const omit=(o,keys)=>Object.fromEntries(Object.entries(o).filter(([k])=>!keys.includes(k)));
function prepare() {
  const bytes=fs.readFileSync(main),before=read(work+'/before-catalog.json'),c=JSON.parse(bytes),design=read(work+'/design.json');
  assert.equal(digest(c),digest(before),'Published world changed during design');assert.equal(fs.readFileSync(mirror,'utf8'),bytes.toString());
  assert.equal(require('node:crypto').createHash('sha256').update(bytes).digest('hex'),design.sourceCatalogSHA256);
  const plan=P.construct(c,design);P.authorSoilFormation(c,plan);P.apply(c,plan);
  const ids=plan.rows.map(r=>r.zoneId);
  const S=require('../src/server/sector-surface'),moved=[];
  for(const row of plan.rows) {
    const p=c.profiles.find(p=>p.zoneId===row.zoneId),d=read('data/zones/authored/'+p.zoneId+'.json');row.placementOverrides=[];
    for(const blocked of design.authoredCollisionReview.blockingObjects.filter(o=>o.owner===p.zoneId)) {
      const object=d.objects.find(o=>o.id===blocked.id);assert(object&&object.model===blocked.model&&!object.entity&&!object.resource&&!object.resourceType);
      row.placementOverrides.push({id:object.id,remove:true});
    }
    const rails=p.railInfrastructure.filter(r=>r.sourceComponentId==='ore_grounded_west');
    const gap=(x,z)=>Math.min(...rails.flatMap(r=>r.points.slice(1).map((b,i)=>S.segmentDistance(x,z,r.points[i],b).distance)));
    if(rails.length)for(const object of d.objects.filter(o=>o.resource||o.resourceType)) {
      const placed=p.placements.find(v=>v.id===object.id),origin=placed?.remove?null:placed||object.position;if(!origin)continue;
      const radius=Math.min(6,Math.max(1.5,require('./lib/sector-placement').placementRadius(object)));
      if(gap(origin.x,origin.z)>radius+4)continue;
      let found;
      for(let ring=4;ring<=64&&!found;ring+=2)for(let i=0;i<32;i++) {
        const x=origin.x+ring*Math.cos(i*Math.PI/16),z=origin.z+ring*Math.sin(i*Math.PI/16);
        if(Math.abs(x)+radius>154||Math.abs(z)+radius>154||gap(x,z)<radius+5||S.isWaterAt(p,x,z,radius+1,c.relief)||require('./lib/sector-placement').routeDistance(p,x,z)<radius+1)continue;
        const h=S.outdoorGroundHeight(p,c.relief,x,z),spread=Math.max(...[0,1,2,3].map(k=>Math.abs(S.outdoorGroundHeight(p,c.relief,x+radius*Math.cos(k*Math.PI/2),z+radius*Math.sin(k*Math.PI/2))-h)));
        if(spread>Math.max(.6,radius*.3))continue;
        found={id:object.id,x:+x.toFixed(5),z:+z.toFixed(5)};break;
      }
      assert(found,'No dry resource position away from new railway: '+p.zoneId+'/'+object.id);row.placementOverrides.push(found);moved.push({zoneId:p.zoneId,...found});
    }
  }
  P.apply(c,plan);fs.writeFileSync(work+'/moved-resources.json',JSON.stringify(moved));
  for(const p of c.profiles.filter(p=>ids.includes(p.zoneId))) {
    p.visibleShore=require('./lib/sector-shore').visibleShore(p,c.relief);
    for(const point of p.navigation?.nodes||[])point.y=+(require('../src/server/sector-surface').groundHeight(p,c.relief,point.x,point.z,true)+.1).toFixed(5);
    for(const point of p.functionalPlacements||[])point.y=+(require('../src/server/sector-surface').groundHeight(p,c.relief,point.x,point.z,true)+.1).toFixed(5);
    const file='data/zones/authored/'+p.zoneId+'.json';fs.copyFileSync(file,work+'/'+p.zoneId+'-before.json');
  }
  P.rebindSoil(c,plan);
  fs.writeFileSync(work+'/plan.json',JSON.stringify(plan)+'\n');fs.writeFileSync(work+'/candidate.json',JSON.stringify(c));
  fs.writeFileSync(work+'/selection.json',JSON.stringify({zoneIds:ids,physicalOwners:design.ownerIds}));
  const request=require('./build-sector-ground-lattices').requestFor(Buffer.from(JSON.stringify(c)),ids);
  fs.writeFileSync(work+'/lattice-request.json',JSON.stringify(request));
  console.log('Prepared grounded western freight line; native Unity export required. Zones: '+ids.join(','));
}
function publish() {
  const c=read(work+'/candidate.json'),before=read(work+'/before-catalog.json'),request=read(work+'/lattice-request.json'),plan=read(work+'/plan.json');
  assert.equal(digest(read(main)),digest(before),'Current world changed before publication');
  const tool=require('./build-sector-ground-lattices');tool.assertRequest(fs.readFileSync(work+'/candidate.json'),request);
  const cache=tool.cacheFor(request,read(work+'/lattice-export.json')),selected=new Set(plan.rows.map(r=>r.zoneId));
  for(const row of cache.zones){const p=c.profiles.find(p=>p.zoneId===row.zoneId);p.groundLattice=row;p.hasGroundLattice=true;}
  const geometryHash=L.geometryHash(c);
  for(const p of c.profiles)if(p.groundLattice) {
    const old=before.profiles.find(q=>q.zoneId===p.zoneId);
    p.groundLattice={...p.groundLattice,geometryHash,profileGeometryHash:L.profileGeometryHash(p,geometryHash)};
    if(!selected.has(p.zoneId)) {
      assert.equal(digest(omit(p,['groundLattice','soilGrading'])),digest(omit(old,['groundLattice','soilGrading'])),'Foreign profile changed');
      assert.deepEqual(p.groundLattice.vertexBits,old.groundLattice.vertexBits,'Foreign native mesh changed');
    }
  }
  const refine=require('./refine-stvor-dam-shores');
  for(const row of c.stvorDamCleanupNativeRefinement.zones)row.fingerprint=refine.fingerprint(c.profiles.find(p=>p.zoneId===row.zoneId));
  c.stvorDamCleanupNativeRefinement.geometryHash=geometryHash;assert(refine.verifyMarker(c));L.assertCatalog(c,{expectedZones:c.groundLatticeZones});
  c.groundedWesternRail={schema:plan.schema,planSHA256:digest(plan),nativeExportSHA256:digest(read(work+'/lattice-export.json'))};
  c.sourceHash=digest(omit(c,['sourceHash']));const bytes=JSON.stringify(c)+'\n';for(const file of [main,mirror])fs.writeFileSync(file,bytes);
  fs.copyFileSync(work+'/plan.json','data/kromka/grounded-western-rail.json');
  fs.writeFileSync(work+'/publication.json',JSON.stringify({status:'PASS',zoneIds:[...selected],unselectedGroundBitsUnchanged:true,sourceHash:c.sourceHash}));
  console.log('Published native grounded railway; unaffected world meshes retained.');
}
function sync() {
  const c=read(main),S=require('../src/server/sector-surface'),ids=read(work+'/selection.json').zoneIds;
  for(const id of ids) {
    const file='data/zones/authored/'+id+'.json',d=read(file),p=c.profiles.find(p=>p.zoneId===id);
    assert.equal(d.sectorSurfaceVersion,c.sourceHash,'Bake current native scene first: '+id);
    const reheight=point=>{if(point&&Number.isFinite(point.x)&&Number.isFinite(point.z))point.y=+(S.groundHeight(p,c.relief,point.x,point.z,true)+.1).toFixed(5);};
    for(const point of d.zone?.nav?.nodes||[])reheight(point);
    for(const key of ['entryFromNorth','entryFromSouth','entryFromEast','entryFromWest'])reheight(d[key]);
    for(const point of d.transitions||[])if(point.type==='zoneGate')reheight(point);
    for(const point of d.zone?.gates||[])reheight(point);
    fs.writeFileSync(file,JSON.stringify(d,null,2)+'\n');
  }
  console.log('Synchronized authored approach heights for '+ids.length+' saved sectors.');
}
function fixProps({write=true}={}) {
  const bytes=fs.readFileSync(main),c=JSON.parse(bytes),before=structuredClone(c),planFile='data/kromka/grounded-western-rail.json',planBytes=fs.readFileSync(planFile),plan=JSON.parse(planBytes);
  assert.equal(fs.readFileSync(mirror,'utf8'),bytes.toString());
  const definitions=new Map(plan.rows.map(r=>[r.zoneId,read('data/zones/authored/'+r.zoneId+'.json')]));
  const helper=require('./lib/grounded-rail-props'),proof=helper.prepare(c,plan,id=>definitions.get(id));
  for(const p of c.profiles){const old=before.profiles.find(q=>q.zoneId===p.zoneId);assert.equal(digest(omit(p,['placements','interactionApproaches'])),digest(omit(old,['placements','interactionApproaches'])),'Prop repair changed ground/base source');}
  c.groundedWesternRail={...c.groundedWesternRail,planSHA256:digest(plan)};c.sourceHash=digest(omit(c,['sourceHash']));
  for(const moved of proof.moved){const d=definitions.get(moved.zoneId),o=d.objects.find(o=>o.id===moved.id);o.surfacePlacement={x:moved.after.x,z:moved.after.z};o.position={x:moved.after.x,y:moved.after.y,z:moved.after.z};assert.deepEqual(o.scale,moved.before.scale);assert.equal(o.id,moved.before.id);}
  for(const row of plan.propRepair.rows)for(const approach of row.interactionApproaches){const o=definitions.get(row.zoneId).objects.find(o=>o.id===approach.id),p=c.profiles.find(p=>p.zoneId===row.zoneId),q=p.placements.find(q=>q.id===o.id);o.surfacePlacement={x:q.x,z:q.z};o.position={x:q.x,y:+require('../src/server/sector-surface').outdoorGroundHeight(p,c.relief,q.x,q.z).toFixed(5),z:q.z};o.surfaceInteractionApproach={x:approach.x,z:approach.z};}
  for(const d of definitions.values())d.sectorSurfaceVersion=c.sourceHash;
  const report={schema:'roa.groundedRailPropRepairProof.v1',beforeSourceHash:before.sourceHash,afterSourceHash:c.sourceHash,groundBaseUnchanged:true,nativeGroundCachesUnchanged:true,planSHA256:digest(plan),...proof};
  fs.writeFileSync(work+'/prop-repair-proof.json',JSON.stringify(report,null,2)+'\n');
  fs.writeFileSync(work+'/prop-repair-candidate-plan.json',JSON.stringify(plan)+'\n');
  if(!write){console.log(JSON.stringify({prepared:true,moved:proof.moved.length,interactionPaths:proof.interactionPaths.length}));return report;}
  assert.equal(fs.readFileSync(main,'utf8'),bytes.toString(),'Catalog changed during focused prop repair');assert.equal(fs.readFileSync(planFile,'utf8'),planBytes.toString(),'Rail plan changed during focused prop repair');
  fs.writeFileSync(work+'/prop-repair-before-catalog.json',bytes);fs.writeFileSync(work+'/prop-repair-before-plan.json',planBytes);
  for(const [id,d] of definitions){const file='data/zones/authored/'+id+'.json';fs.copyFileSync(file,work+'/prop-repair-'+id+'-before.json');fs.writeFileSync(file,JSON.stringify(d,null,2)+'\n');}
  fs.writeFileSync(planFile,JSON.stringify(plan)+'\n');fs.writeFileSync(work+'/plan.json',JSON.stringify(plan)+'\n');
  const output=JSON.stringify(c)+'\n';for(const file of [main,mirror])fs.writeFileSync(file,output);
  console.log(JSON.stringify({saved:true,moved:proof.moved.length,interactionPaths:proof.interactionPaths.length,sourceHash:c.sourceHash}));return report;
}
if(require.main===module){const mode=process.argv[2];if(mode==='prepare')prepare();else if(mode==='publish')publish();else if(mode==='sync')sync();else if(mode==='fix-props')fixProps({write:!process.argv.includes('--dry-run')});else throw Error('Expected prepare, publish, sync or fix-props');}
module.exports={prepare,publish,sync,fixProps};
