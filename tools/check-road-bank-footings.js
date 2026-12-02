'use strict';
const assert=require('node:assert/strict');
const {buildRoadBankContactFootings}=require('./lib/sector-road-bank');
const {sample}=require('../src/server/sector-mesh-patches');
const {waterAt}=require('../src/server/sector-surface');
const {utilityBlockers}=require('../src/server/sector-utilities');
const {circleBlockerPenalty}=require('../src/server/location-collision');

// A small, real indexed Ground lattice supplies the builder's sampled soil.
// The one remote patch makes this the same mixed regular/refined mesh path as
// an authored bank; the retaining wall itself sits on regular cells.
const view=new DataView(new ArrayBuffer(4));
function bits(value){view.setFloat32(0,value,true);return view.getUint32(0,true);}
const vertexBits=[];
for(let iz=0;iz<=128;iz++)for(let ix=0;ix<=128;ix++)
 vertexBits.push(bits(-4+ix/16),bits(0),bits(-4+iz/16));
const basePoints=[-2,0,2].map(x=>({x,z:0,outerX:x,outerZ:.2,top:5,bottom:-.1}));
const contactPoints=basePoints.map(q=>({...q,outerZ:.4}));
const profile={zoneId:'footing-fixture',width:8,depth:8,terrainSegments:128,
 mapMinX:0,mapMinY:0,mapSpan:20,gain:160,datum:0,
 hasGroundLattice:true,groundLattice:{schema:'roa.groundLattice.v1',zoneId:'footing-fixture',segments:128,
  geometryHash:'0'.repeat(64),profileGeometryHash:'0'.repeat(64),codeHash:'0'.repeat(64),vertexBits},
 surfacePatches:[{ix:0,iz:0,vertices:[{x:-4,z:-4,h:0},{x:-3.9375,z:-4,h:0},
  {x:-4,z:-3.9375,h:0},{x:-3.9375,z:-3.9375,h:0}],indices:[0,2,1,1,2,3]}],
 waterVertices:[{x:-4,z:.6,h:1.5},{x:4,z:.6,h:1.5},{x:-4,z:4,h:1.5},{x:4,z:4,h:1.5}],
 waterIndices:[0,2,1,1,2,3],waterEdges:[],hydroCuts:[],bridges:[],roads:[],corridors:[],foundations:[],
 roadBankWalls:[{id:'synthetic-bank',points:basePoints}],
 roadBankContactWalls:[{id:'synthetic-bank',points:contactPoints}],hasRoadBankContactWalls:true};
const soilBefore=sample(profile,0,.8,()=>{throw Error('Missing Ground fixture')});
assert.equal(soilBefore.height,0);
assert(waterAt(profile,0,.8).inside,'fixture outer toe must lie in native water');
const footings=buildRoadBankContactFootings(profile);
assert.equal(footings.length,1);
assert.equal(footings[0].points.length,basePoints.length,'the complete wall has one continuous footing');
assert.equal(footings[0].id,'synthetic-bank_foot_0');
for(const point of footings[0].points){
 assert.equal(point.top,4.75,'inner top follows the actual wall crest');
 assert.equal(point.outerTop,4.1,'outer top has a fixed 0.65 m drop');
 assert.equal(point.bottom,-.5,'the common toe is embedded 0.4 m below the lower wall base');
 assert(point.bottom<=soilBefore.height-.4,'the common toe is embedded below indexed Ground');
 assert.equal(point.outerZ,Math.fround(.8),'the outer XZ follows the existing 0.4 m footprint');
 const width=Math.hypot(point.outerX-point.x,point.outerZ-point.z);
 assert(Math.atan2(point.top-point.outerTop,width)*180/Math.PI>50,
  'the exposed crossfall over native water remains too steep to walk');
}
profile.roadBankContactFootings=footings;profile.hasRoadBankContactFootings=true;
const blockers=utilityBlockers(profile,{samplesX:2,samplesY:2,width:380,depth:300,heights:[0,0,0,0]});
assert.equal(blockers.filter(row=>row.modelRef==='authored-road-retaining-footing').length,2,
 'both joined concrete sections must be server blockers');
assert(blockers.some(b=>circleBlockerPenalty(0,.6,.05,b)>0),'the outer batter must block a real body');
assert(!blockers.some(b=>circleBlockerPenalty(0,-.3,.05,b)>0),'the road side stays clear');
assert.equal(sample(profile,0,.8,()=>{throw Error('Missing Ground after footing')}).height,soilBefore.height,
 'building concrete cannot alter authoritative Ground');
const malformed=structuredClone(profile);malformed.roadBankContactFootings[0].points.pop();
assert.throws(()=>utilityBlockers(malformed,{samplesX:2,samplesY:2,width:380,depth:300,heights:[0,0,0,0]}),
 /Discontinuous retaining footing/,'a missing concrete section must fail closed');
console.log('PASS: indexed-ground crest batter, constant nonwalkable wet slope, common embedded toe, actual server footprint and untouched Ground.');
