'use strict';
const assert=require('node:assert/strict');
const H=require('../../src/server/sector-retained-bridge-earthwork');
const {canonical,hash,frame,validateGeometry,soilBridge}=H;
const digest=v=>hash(canonical(v));
const exact=(v,keys)=>v&&typeof v==='object'&&!Array.isArray(v)&&Object.keys(v).sort().join(',')===keys.slice().sort().join(',');
const hex=v=>typeof v==='string'&&/^[0-9a-f]{64}$/.test(v);
const projection=b=>({id:b.id,type:b.type,style:b.style,a:b.a,b:b.b,points:b.points,halfWidth:b.halfWidth,height:b.height});
function worldGeometry(g,p){const xy=v=>({x:p.mapMinX+(v.x/p.width+.5)*p.mapSpan,y:p.mapMinY+(.5-v.z/p.depth)*p.mapSpan});return{style:g.style,halfWidth:g.halfWidth/p.width*p.mapSpan,height:p.datum+g.height/p.gain,points:g.points.map(v=>({...xy(v),h:p.datum+v.h/p.gain}))};}
function equalWorld(a,b){assert(a.style===b.style&&a.points.length===b.points.length,'Retained cross-owner geometry coverage changed');for(const k of ['halfWidth','height'])assert(Math.abs(a[k]-b[k])<=2e-6,'Retained cross-owner scalar changed');for(let i=0;i<a.points.length;i++)for(const k of ['x','y','h'])assert(Math.abs(a.points[i][k]-b.points[i][k])<=2e-6,'Retained cross-owner transformed geometry changed');}
function attachRetainedEarthworks(profiles,field,recipes,context){
 assert(Array.isArray(recipes),'Retained earthwork recipe array required');
 if(!recipes.length)return{profiles,report:{active:0,unchanged:true,sourceAccepted:false,nativeAccepted:false,worldAccepted:false}};
 assert(context&&exact(context,['actualCurrentPrefixSHA256','validateActualComposition']),'Current prefix/source validator required');
 const prefix=digest(profiles),fieldSHA=digest(field);assert.equal(context.actualCurrentPrefixSHA256,prefix,'Current produced prefix changed');assert(typeof context.validateActualComposition==='function');
 const proposed=structuredClone(profiles),seen=new Set(),products=[];
 for(const r of recipes){
  assert(exact(r,['schema','id','crossingId','purpose','preserveSourceWater','maxSourceEarthworkMetres','source','owners']),'Unknown retained earthwork intent');
  assert(r.schema==='roa.retainedBridgeEarthworkIntent.v2'&&typeof r.id==='string'&&r.id&&typeof r.crossingId==='string'&&r.crossingId&&r.preserveSourceWater===true&&r.maxSourceEarthworkMetres===8&&typeof r.purpose==='string'&&r.purpose.trim().length>=16);
  assert(exact(r.source,['actualCurrentPrefixSHA256','fieldSHA256'])&&r.source.actualCurrentPrefixSHA256===prefix&&r.source.fieldSHA256===fieldSHA,'Wrong current source epoch/field');
  assert(Array.isArray(r.owners)&&r.owners.length===2,'Exactly two actual crossing owners required');let common=null;
  for(const o of r.owners){
   assert(exact(o,['zoneId','canonicalGeometryJSON','geometrySHA256','historicalAuthoringReference','source','retainedSoilOperators']),'Unknown retained owner intent');
   const key=o.zoneId+'/'+r.crossingId;assert(!seen.has(key),'Duplicate retained owner');seen.add(key);const p=proposed.find(p=>p.zoneId===o.zoneId),original=profiles.find(p=>p.zoneId===o.zoneId);assert(p&&original,'Unknown actual crossing owner');
   assert(exact(o.source,['actualProfileSHA256','frameSHA256','trafficDeckSHA256','retainedSoilOperatorsSHA256']));assert.equal(o.source.actualProfileSHA256,digest(original),'Current owner source changed');assert.equal(o.source.frameSHA256,digest(frame(p)),'Current owner source frame changed');
   const b=p.bridges.find(b=>b.id===r.crossingId);assert(b&&b.retainedEarthwork===undefined&&digest(projection(b))===o.source.trafficDeckSHA256,'Current actual traffic deck changed');
   assert(typeof o.canonicalGeometryJSON==='string'&&hex(o.geometrySHA256)&&hash(o.canonicalGeometryJSON)===o.geometrySHA256);const geometry=JSON.parse(o.canonicalGeometryJSON);validateGeometry(geometry);assert.equal(canonical(geometry),o.canonicalGeometryJSON,'Retained authored literal not canonical');
   const ref=o.historicalAuthoringReference;assert(exact(ref,['classification','sourceProfileSHA256','sourceGeometrySHA256','sourceReceiptSHA256'])&&ref.classification==='historical-authoring-reference-only'&&hex(ref.sourceProfileSHA256)&&hex(ref.sourceReceiptSHA256)&&ref.sourceGeometrySHA256===o.geometrySHA256,'Historical geometry is not genuine current prefix evidence');
   // Historical hashes document origin only. Every acceptance query must use
   // the CURRENT profile and mandatory actual composition callback below.
   const world=worldGeometry(geometry,p);if(common)equalWorld(common,world);else common=world;
   assert(Array.isArray(o.retainedSoilOperators)&&o.retainedSoilOperators.length>0&&digest(o.retainedSoilOperators)===o.source.retainedSoilOperatorsSHA256,'Missing explicit soil landform geometry');
   const keys=new Set();for(const f of o.retainedSoilOperators){assert(typeof f.worldKey==='string'&&f.worldKey&&!keys.has(f.worldKey));keys.add(f.worldKey);assert(f.nativeRoot!==true&&f.nativePadSupport!==true&&f.fillWater!==true&&f.cutOnly!==true&&!f.urbanSupport&&typeof f.id==='string'&&f.id&&Number.isFinite(f.height)&&Number.isFinite(f.blend)&&f.blend>0,'Retained landform cannot impersonate concrete/native support');const i=p.foundations.findIndex(v=>v.worldKey===f.worldKey);assert(i>=0,'Source landform identity is absent from genuine current prefix');p.foundations[i]=structuredClone(f);}
   const proof={actualCurrentPrefixSHA256:prefix,actualProfileSHA256:digest(original),fieldSHA256:fieldSHA,frameSHA256:digest(frame(p)),trafficDeckSHA256:digest(projection(b)),geometrySHA256:o.geometrySHA256,retainedSoilOperatorsSHA256:o.source.retainedSoilOperatorsSHA256,historicalReferenceSHA256:digest(ref)};
   b.retainedEarthwork={schema:H.SCHEMA,id:r.id,crossingId:r.crossingId,purpose:r.purpose,geometry,canonicalGeometryJSON:o.canonicalGeometryJSON,geometrySHA256:o.geometrySHA256,canonicalSourceFrameJSON:canonical(frame(p)),sourceFrameSHA256:digest(frame(p)),sourceProofSHA256:digest(proof)};soilBridge(b,p);products.push({zoneId:p.zoneId,crossingId:r.crossingId,proof});
  }
 }
 const closure={beforeSHA256:prefix,proposedSHA256:digest(proposed),fieldSHA256:fieldSHA,recipesSHA256:digest(recipes)};
 // ALL callback arguments are isolated. A throwing/mutating validator cannot
 // alter the caller's original profile, field or recipe graph.
 const args={before:structuredClone(profiles),proposed:structuredClone(proposed),field:structuredClone(field),recipes:structuredClone(recipes),closure:structuredClone(closure)},expected=digest(args),result=context.validateActualComposition(args);assert.equal(digest(args),expected,'Composition validator mutated isolated proof inputs');
 assert(result?.passed===true&&result.closureSHA256===digest(closure),'Retained source lacks genuine actual composition proof');assert(result.actualWetNativeVertices>0&&result.maximumWetNativeDelta<=1e-7&&result.maximumCanonicalOwnerEarth<=8&&result.vehicleFamilies===4&&result.directions===2&&result.actualBodyPoses>0&&result.actualNativeContactQueries>0&&Array.isArray(result.unknownSourceBodies)&&result.unknownSourceBodies.length===0,'Retained source physical coverage missing');
 assert.equal(digest(profiles),prefix);assert.equal(digest(field),fieldSHA);return{profiles:proposed,report:{active:products.length,products,closure,sourceAccepted:false,nativeAccepted:false,worldAccepted:false,finalProductionAndNativeRequired:true}};
}
module.exports={attachRetainedEarthworks,projection,worldGeometry};
