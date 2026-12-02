'use strict';
// Exercise the narrow post-finalization operation without rebuilding terrain.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const P=require('./lib/straight-eastern-rail');
const file=process.env.ROA_EAST_RAIL_PLAN||path.resolve(__dirname,'../data/kromka/straight-eastern-rail.json'),plan=JSON.parse(fs.readFileSync(file));
assert.equal(plan.placementOverrides.length,8);P.assertSourceObjects(plan);
const owner='z_14_09',ids=plan.placementOverrides.map(q=>q.id),catalog={relief:{heights:[1,2,3]},profiles:[{zoneId:owner,roads:[{id:'untouched_road',points:[{x:1,z:2},{x:3,z:4}]}],groundLattice:{vertexBits:[1065353216,1073741824,1077936128]},placements:[{id:'unrelated_resource',x:19,z:21,remove:false},...ids.map((id,i)=>({id,x:i,z:-i,remove:false}))]},{zoneId:'z_15_09',placements:[{id:'foreign_object',x:8,z:9}]}]};
const geometry=()=>P.digest({relief:catalog.relief,profiles:catalog.profiles.map(p=>Object.fromEntries(Object.entries(p).filter(([key])=>key!=='placements')))}),beforeGeometry=geometry();
assert.throws(()=>P.assertPlacementOverrides(catalog,plan),/resurrected/);
assert.equal(P.preservePlacementOverrides(catalog,plan).retained,8);P.assertPlacementOverrides(catalog,plan);
// Simulate the generic finalizer replacing the whole array and omitting rows.
catalog.profiles[0].placements=[{id:'unrelated_resource',x:19,z:21,remove:false},...ids.slice(0,5).map((id,i)=>({id,x:i+7,z:-i-3,remove:false}))];
const unrelated=structuredClone(catalog.profiles[0].placements[0]),foreign=structuredClone(catalog.profiles[1]),finalizedPoses=structuredClone(catalog.profiles[0].placements.slice(1));
assert.throws(()=>P.assertPlacementOverrides(catalog,plan),/resurrected/);P.preservePlacementOverrides(catalog,plan);assert.equal(P.assertPlacementOverrides(catalog,plan).retained,8);
assert.deepEqual(catalog.profiles[0].placements[0],unrelated);assert.deepEqual(catalog.profiles[1],foreign);for(const pose of finalizedPoses)assert.deepEqual(catalog.profiles[0].placements.find(q=>q.id===pose.id),{...pose,remove:true});
const once=P.digest(catalog);P.preservePlacementOverrides(catalog,plan);assert.equal(P.digest(catalog),once);assert.equal(geometry(),beforeGeometry);
for(let i=0;i<8;i++){const stale=structuredClone(plan);stale.placementOverrides[i].sourceObjectSHA256='0'.repeat(64);assert.throws(()=>P.preservePlacementOverrides(catalog,stale),/prop changed/);assert.equal(P.digest(catalog),once,'Source failure mutated finalized placements');}
// Match the real baker: copy exact original rows to the existing source
// archive and remove them from the active saved scene definition.
const source=JSON.parse(fs.readFileSync(path.resolve(__dirname,'../data/zones/authored/'+owner+'.json'))),archived=structuredClone(source),originals=ids.map(id=>source.objects.find(o=>o.id===id)||source.surfaceSource?.removedObjects?.find(o=>o.id===id));assert(originals.every(Boolean));
archived.objects=archived.objects.filter(o=>!ids.includes(o.id));archived.surfaceSource={...archived.surfaceSource,removedObjects:[...(archived.surfaceSource?.removedObjects||[]).filter(o=>!ids.includes(o.id)),...structuredClone(originals)]};
P.assertSourceObjects(plan,{definitionOf:()=>archived});
for(let i=0;i<8;i++){const stale=structuredClone(archived),row=stale.surfaceSource.removedObjects.find(o=>o.id===ids[i]);row.model+='__changed';assert.throws(()=>P.assertSourceObjects(plan,{definitionOf:()=>stale}),/prop changed/);}
const activeShadow=structuredClone(archived);activeShadow.objects.push({...structuredClone(originals[0]),model:'changed_active_model'});assert.throws(()=>P.assertSourceObjects(plan,{definitionOf:()=>activeShadow}),/prop changed/,'An archive must not mask a changed active source');
const selected=P.digest(catalog);assert.equal(P.preservePlacementOverrides(catalog,plan,{selectedZones:['z_15_09']}).retained,0);assert.equal(P.digest(catalog),selected);
console.log('Eastern rail prop retention PASS:8 exact active/archive source guards; finalizer replacement restored; each stale active/archive object rejected; geometry and foreign placements unchanged.');
