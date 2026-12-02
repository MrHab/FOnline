'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const {readMarkerColliders,PLACED_OBJECT_SCRIPT_GUID}=require('./kromka-scene-markers');
const {colliderShapes,colliderFootprint,walkCollisionParts}=require('./kromka-walk-collision');
// Use the real saved procedural approach mesh. Tests alter only a temporary YAML
// scene, never the authored mesh/scene, Assets, or generated world data.
const mesh='{fileID: -4533885082931566190, guid: e75ab673537801c47b751e059c4357f4, type: 2}';
const floorGuid='40b748ce5d9f16a48989695c68d8627b',placementGuid='18410441316f4e2cbe4dd3d7685d3462';
const directory=fs.mkdtempSync(path.join(os.tmpdir(),'kromka-authored-floor-'));
const file=path.join(directory,'floor.unity');let cases=0;
function doc(type,id,body){return `--- !u!${type} &${id}\n${body}\n`;}
function scene({floor=true,floorEnabled=1,floorOwner=10,filter=true,filterRef=mesh,convex='0',height=0,offset=1,enabled=1,trigger=0,active=1,scaleX=2}={}){
  return '%YAML 1.1\n'+doc(1,1,'GameObject:\n  m_Name: Floor marker\n  m_IsActive: 1')
    +doc(4,2,`Transform:\n  m_GameObject: {fileID: 1}\n  m_LocalPosition: {x: 3, y: 1, z: 5}\n  m_LocalRotation: {x: 0, y: 0.7071067811865476, z: 0, w: 0.7071067811865476}\n  m_LocalScale: {x: ${scaleX}, y: 1, z: 3}\n  m_Father: {fileID: 0}`)
    +doc(114,3,`MonoBehaviour:\n  m_GameObject: {fileID: 1}\n  m_Script: {fileID: 11500000, guid: ${PLACED_OBJECT_SCRIPT_GUID}, type: 3}\n  _stableObjectId: approach\n  _role: structure\n  _blocksMovement: 0`)
    +doc(114,4,`MonoBehaviour:\n  m_GameObject: {fileID: 1}\n  m_Script: {fileID: 11500000, guid: ${placementGuid}, type: 3}\n  GroundOffset: ${offset}`)
    +doc(1,10,`GameObject:\n  m_Name: Physical authored floor\n  m_IsActive: ${active}`)
    +doc(4,11,`Transform:\n  m_GameObject: {fileID: 10}\n  m_LocalPosition: {x: 0, y: ${height}, z: 0}\n  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Father: {fileID: 2}`)
    +(filter?doc(33,12,`MeshFilter:\n  m_GameObject: {fileID: 10}\n  m_Mesh: ${filterRef}`):'')
    +(floor?doc(114,13,`MonoBehaviour:\n  m_GameObject: {fileID: ${floorOwner}}\n  m_Enabled: ${floorEnabled}\n  m_Script: {fileID: 11500000, guid: ${floorGuid}, type: 3}`):'')
    +doc(64,14,`MeshCollider:\n  m_GameObject: {fileID: 10}\n  m_Enabled: ${enabled}\n  m_IsTrigger: ${trigger}\n${convex===null?'':`  m_Convex: ${convex}\n`}  m_Mesh: ${mesh}`);
}
function read(options){fs.writeFileSync(file,scene(options));return readMarkerColliders(file).get('approach')||[];}
function reject(options,pattern){assert.throws(()=>read(options),pattern);cases++;}
try{
  const actual=read();assert.equal(actual.length,1);assert.equal(actual[0].kind,'authored-floor');assert(actual[0].vertices.length>=132);cases++;
  assert.deepEqual(colliderShapes(actual[0]),[]);assert.deepEqual(walkCollisionParts(actual,{position:{x:3,y:1,z:5}}),[]);cases++;
  assert.deepEqual(colliderFootprint(actual),{x:16.875,z:10.5});cases++;
  // Original world vertices, not a fabricated collider AABB, define the extent.
  assert(actual[0].vertices.every(v=>v[1]-actual[0].groundOffset<.2));cases++;
  for(const options of [{floor:false},{floorEnabled:0},{floorOwner:1},{filter:false},{filterRef:mesh.replace('-4533885082931566190','-4533885082931566191')},{filterRef:mesh.replace('e75ab673537801c47b751e059c4357f4','a75ab673537801c47b751e059c4357f4')},{convex:'1'},{convex:null},{convex:'bogus'}])reject(options,/mesh collider/);
  reject({height:.4},/wholly below/);reject({offset:0},/wholly below/);reject({offset:'NaN'},/invalid authored floor/);reject({scaleX:'1e309'},/finite|wholly below/);
  for(const options of [{enabled:0},{trigger:1},{active:0}]){assert.deepEqual(read(options),[]);cases++;}
  for(const invalid of [
    {vertices:[[0,.2,0]],groundOffset:0}, // Band boundary remains unsupported.
    {vertices:[[0,.3,0]],groundOffset:0},
    {vertices:[[0,Infinity,0]],groundOffset:0},
    {vertices:[[0,0,0]],groundOffset:NaN},
    {vertices:[],groundOffset:0}
  ])for(const consumer of [colliderShapes,s=>colliderFootprint([s])]){assert.throws(()=>consumer({kind:'authored-floor',...invalid}),/finite and wholly below/);cases++;}
  assert.throws(()=>colliderShapes({kind:'mesh'}),/no ground shape/);cases++;
  console.log(JSON.stringify({status:'PASS',cases,scope:'actual authored mesh + temporary scene binding, low floor physical support classification, exact transformed footprint, strict above-band/ordinary mesh rejection; no native Unity or saved mutations'}));
}finally{if(fs.existsSync(file))fs.unlinkSync(file);fs.rmdirSync(directory);}
