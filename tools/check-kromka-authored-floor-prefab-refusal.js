'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const Module=require('node:module');
// The optional first argument exercises the actual draft reader without writing
// tools/ while the owned Unity lane is running. Omit it after source adoption.
const readerPath=path.resolve(process.cwd(),'tools/kromka-scene-markers.js');
let reader;
if(process.argv[2]){
  const loaded=new Module(readerPath,module);loaded.filename=readerPath;loaded.paths=Module._nodeModulePaths(path.dirname(readerPath));
  loaded._compile(fs.readFileSync(process.argv[2],'utf8'),readerPath);reader=loaded.exports;
}else reader=require(readerPath);
const {readMarkerColliders,PLACED_OBJECT_SCRIPT_GUID}=reader;
const floorGuid='40b748ce5d9f16a48989695c68d8627b';
// A deliberately unresolved mesh proves prefab refusal precedes geometry reads.
const mesh='{fileID: 4300000, guid: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa, type: 2}';
const directory=fs.mkdtempSync(path.join(os.tmpdir(),'kromka-floor-prefab-refusal-'));
const assets=path.join(directory,'Assets');fs.mkdirSync(assets);
const sceneFile=path.join(directory,'fixture.unity'),files=[];let cases=0;
const doc=(type,id,text,stripped=false)=>`--- !u!${type} &${id}${stripped?' stripped':''}\n${text}\n`;
const go=(id,name='floor')=>doc(1,id,`GameObject:\n  m_Name: ${name}\n  m_IsActive: 1`);
const tr=(id,owner,parent=0)=>doc(4,id,`Transform:\n  m_GameObject: {fileID: ${owner}}\n  m_LocalPosition: {x: 0, y: 0, z: 0}\n  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Father: {fileID: ${parent}}`);
const marker=owner=>doc(114,90,`MonoBehaviour:\n  m_GameObject: {fileID: ${owner}}\n  m_Script: {fileID: 11500000, guid: ${PLACED_OBJECT_SCRIPT_GUID}, type: 3}\n  _stableObjectId: approach\n  _role: structure\n  _blocksMovement: 0`);
const floor=(owner,enabled=1)=>doc(33,13,`MeshFilter:\n  m_GameObject: {fileID: ${owner}}\n  m_Mesh: ${mesh}`)
 +doc(114,14,`MonoBehaviour:\n  m_GameObject: {fileID: ${owner}}\n  m_Enabled: 1\n  m_Script: {fileID: 11500000, guid: ${floorGuid}, type: 3}`)
 +doc(64,15,`MeshCollider:\n  m_GameObject: {fileID: ${owner}}\n  m_Enabled: ${enabled}\n  m_IsTrigger: 0\n  m_Convex: 0\n  m_Mesh: ${mesh}`);
const box=owner=>doc(65,16,`BoxCollider:\n  m_GameObject: {fileID: ${owner}}\n  m_Enabled: 1\n  m_IsTrigger: 0\n  m_Center: {x: 0, y: 1, z: 0}\n  m_Size: {x: 2, y: 2, z: 4}`);
const inst=(id,guid,mods=' []')=>doc(1001,id,`PrefabInstance:\n  m_Modification:\n    m_TransformParent: {fileID: 0}\n    m_Modifications:${mods}\n  m_SourcePrefab: {fileID: 100100000, guid: ${guid}, type: 3}`);
const alias=(type,id,source,guid,instance)=>doc(type,id,`${type===1?'GameObject':'Transform'}:\n  m_CorrespondingSourceObject: {fileID: ${source}, guid: ${guid}, type: 3}\n  m_PrefabInstance: {fileID: ${instance}}`,true);
function writePrefab(name,guid,text){const file=path.join(assets,name+'.prefab');fs.writeFileSync(file,text);fs.writeFileSync(file+'.meta',`guid: ${guid}\n`);files.push(file,file+'.meta');}
const floorPrefab='11111111111111111111111111111111',emptyPrefab='22222222222222222222222222222222',boxPrefab='33333333333333333333333333333333',variant='44444444444444444444444444444444',disabled='55555555555555555555555555555555';
writePrefab('floor',floorPrefab,go(101)+tr(102,101)+floor(101));
writePrefab('empty',emptyPrefab,go(101)+tr(102,101));
writePrefab('box',boxPrefab,go(101)+tr(102,101)+box(101));
writePrefab('variant',variant,inst(401,floorPrefab)+alias(1,403,101,floorPrefab,401)+alias(4,404,102,floorPrefab,401));
writePrefab('disabled',disabled,go(101)+tr(102,101)+floor(101,0));
function inherited(guid,{mods=' []',rootGo=101,rootTr=102,overlay=false}={}){
 return inst(3,guid,mods)+(overlay?doc(1,4,`GameObject:\n  m_CorrespondingSourceObject: {fileID: ${rootGo}, guid: ${guid}, type: 3}\n  m_PrefabInstance: {fileID: 3}\n  m_Name: overridden\n  m_IsActive: 1`):alias(1,4,rootGo,guid,3))+alias(4,5,rootTr,guid,3)+marker(4);
}
function read(text){fs.writeFileSync(sceneFile,'%YAML 1.1\n'+text);return readMarkerColliders(sceneFile,{assetRoot:assets}).get('approach')||[];}
function reject(text){assert.throws(()=>read(text),/unsupported prefab authored floor mesh collider/);cases++;}
try{
 reject(inherited(floorPrefab));
 reject(inherited(floorPrefab,{mods:`\n    - target: {fileID: 15, guid: ${floorPrefab}, type: 3}\n      propertyPath: m_Convex\n      value: 1\n      objectReference: {fileID: 0}\n    - target: {fileID: 15, guid: ${floorPrefab}, type: 3}\n      propertyPath: m_Mesh\n      value: \n      objectReference: {fileID: 4300001, guid: bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb, type: 2}`}));
 reject(inherited(emptyPrefab)+floor(4)); // Added components on an inherited GO.
 reject(inherited(emptyPrefab,{overlay:true})+floor(4)); // Full overlay retains provenance.
 reject(inherited(emptyPrefab)+go(10)+tr(11,10,5)+floor(10)); // Scene child below prefab ancestry.
 reject(inherited(variant,{rootGo:403,rootTr:404}));
 assert.deepEqual(read(inherited(disabled)),[]);cases++;
 const ordinary=read(inherited(boxPrefab));assert.equal(ordinary.length,1);assert.equal(ordinary[0].kind,'box');assert.deepEqual(ordinary[0].center,[0,1,0]);cases++;
 const plain=read(go(1)+tr(2,1)+marker(1)+box(1));assert.equal(plain.length,1);assert.equal(plain[0].kind,'box');cases++;
 console.log(JSON.stringify({status:'PASS',cases,scope:'real prefab document expansion, inherited/full-overlay/added/nested floor provenance refusal before mesh read; existing analytic prefab colliders retained; no Assets or native writes'}));
}finally{
 if(fs.existsSync(sceneFile))fs.unlinkSync(sceneFile);
 for(const file of files)fs.unlinkSync(file);
 fs.rmdirSync(assets);fs.rmdirSync(directory);
}
