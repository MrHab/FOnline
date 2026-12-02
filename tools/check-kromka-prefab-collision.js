'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const {readMarkerColliders,PLACED_OBJECT_SCRIPT_GUID}=require('./kromka-scene-markers');
const prefab=path.join(__dirname,'../unity-client/Assets/Prefabs/Kromka/RecoveredEnvironment/cargo_stack.prefab');
const text=fs.readFileSync(prefab,'utf8');
const root=text.split(/^--- !u!/m).find(d=>/^4 &/.test(d)&&/^  m_Father: \{fileID: 0\}\r?$/m.test(d));
assert(root,'Fixture requires a real source prefab root');
const transform=root.match(/^4 &(-?\d+)/)[1],gameObject=root.match(/m_GameObject: \{fileID: (-?\d+)\}/)[1];
const guid=fs.readFileSync(prefab+'.meta','utf8').match(/^guid: ([a-f0-9]+)\r?$/m)[1];
const parent=fs.realpathSync(os.tmpdir()),directory=fs.mkdtempSync(path.join(parent,'kromka-prefab-collision-'));
function scene({active=1,parentActive=1,enabled=1,trigger=0}={}) {
  const modifications=[];
  function override(id,key,value){modifications.push(`    - target: {fileID: ${id}, guid: ${guid}, type: 3}\n      propertyPath: ${key}\n      value: ${value}\n      objectReference: {fileID: 0}`);}
  for(const [key,value] of Object.entries({'m_LocalPosition.x':3,'m_LocalPosition.y':0,'m_LocalPosition.z':4,
    'm_LocalRotation.x':0,'m_LocalRotation.y':Math.SQRT1_2,'m_LocalRotation.z':0,'m_LocalRotation.w':Math.SQRT1_2,
    'm_LocalScale.x':2,'m_LocalScale.y':1,'m_LocalScale.z':3}))override(transform,key,value);
  override(gameObject,'m_IsActive',active);
  // A different target must not corrupt the root's translation.
  override('999999','m_LocalPosition.x',99);
  return `%YAML 1.1
--- !u!1 &1
GameObject:
  m_Name: Parent
  m_IsActive: ${parentActive}
--- !u!4 &2
Transform:
  m_GameObject: {fileID: 1}
  m_LocalPosition: {x: 10, y: 2, z: 20}
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_Father: {fileID: 0}
--- !u!1001 &3
PrefabInstance:
  m_Modification:
    m_TransformParent: {fileID: 2}
    m_Modifications:
${modifications.join('\n')}
  m_SourcePrefab: {fileID: 100100000, guid: ${guid}, type: 3}
--- !u!1 &4 stripped
GameObject:
  m_CorrespondingSourceObject: {fileID: ${gameObject}, guid: ${guid}, type: 3}
  m_PrefabInstance: {fileID: 3}
--- !u!4 &5 stripped
Transform:
  m_CorrespondingSourceObject: {fileID: ${transform}, guid: ${guid}, type: 3}
  m_PrefabInstance: {fileID: 3}
--- !u!114 &6
MonoBehaviour:
  m_GameObject: {fileID: 4}
  m_Script: {fileID: 11500000, guid: ${PLACED_OBJECT_SCRIPT_GUID}, type: 3}
  _stableObjectId: gate
  _role: scenery
  _blocksMovement: 1
--- !u!1 &7
GameObject:
  m_Name: Collision
  m_IsActive: 1
--- !u!4 &8
Transform:
  m_GameObject: {fileID: 7}
  m_LocalPosition: {x: 1, y: 0, z: 0}
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_Father: {fileID: 5}
--- !u!65 &9
BoxCollider:
  m_GameObject: {fileID: 7}
  m_Enabled: ${enabled}
  m_IsTrigger: ${trigger}
  m_Center: {x: 0, y: 1, z: 0}
  m_Size: {x: 2, y: 2, z: 4}
`;
}
try {
  const file=path.join(directory,'fixture.unity');
  fs.writeFileSync(file,scene());
  const colliders=readMarkerColliders(file);
  assert.equal(colliders.size,1);assert.equal(colliders.get('gate').length,1);
  const shape=colliders.get('gate')[0];
  const close=(actual,expected)=>assert(Math.abs(actual-expected)<1e-8,`${actual} != ${expected}`);
  shape.center.forEach((v,i)=>close(v,[13,3,22][i]));
  shape.scale.forEach((v,i)=>close(v,[2,1,3][i]));
  for(let axis=0;axis<3;axis++) {
    close(Math.min(...shape.corners.map(v=>v[axis])),[7,2,20][axis]);
    close(Math.max(...shape.corners.map(v=>v[axis])),[19,4,24][axis]);
  }
  for(const options of [{active:0},{parentActive:0},{enabled:0},{trigger:1}]) {
    fs.writeFileSync(file,scene(options));assert.equal(readMarkerColliders(file).size,0);
  }
  const surface=scene().replace('  _role: scenery','  _role: terrain')+`
--- !u!114 &10
MonoBehaviour:
  m_GameObject: {fileID: 4}
  _generatedRoot: {fileID: 12}
--- !u!1 &11
GameObject:
  m_Name: GeneratedTerrain
  m_IsActive: 1
--- !u!4 &12
Transform:
  m_GameObject: {fileID: 11}
  m_LocalPosition: {x: 0, y: 0, z: 0}
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_Father: {fileID: 2}
--- !u!65 &13
BoxCollider:
  m_GameObject: {fileID: 11}
  m_Enabled: 1
  m_IsTrigger: 0
  m_Center: {x: 0, y: 1, z: 0}
  m_Size: {x: 1, y: 2, z: 1}
`;
  fs.writeFileSync(file,surface);
  const terrain=readMarkerColliders(file);
  assert.equal(terrain.size,1);assert.equal(terrain.get('gate').length,2);
  terrain.get('gate')[1].center.forEach((v,i)=>close(v,[10,3,20][i]));
  // Real inherited colliders are absent from the scene YAML. Use two nested
  // instances of one source asset to prove per-instance identity and overrides.
  const assets=path.join(directory,'Assets');fs.mkdirSync(assets);
  const leafGuid='11111111111111111111111111111111',middleGuid='22222222222222222222222222222222',variantGuid='33333333333333333333333333333333';
  const doc=(kind,id,body)=>`--- !u!${kind} &${id}\n${body}\n`;
  const go=(id,name)=>doc(1,id,`GameObject:\n  m_Name: ${name}\n  m_IsActive: 1`);
  const tr=(id,owner,father)=>doc(4,id,`Transform:\n  m_GameObject: {fileID: ${owner}}\n  m_LocalPosition: {x: 0, y: 0, z: 0}\n  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Father: {fileID: ${father}}`);
  const bx=(id,owner)=>doc(65,id,`BoxCollider:\n  m_GameObject: {fileID: ${owner}}\n  m_Enabled: 1\n  m_IsTrigger: 0\n  m_Center: {x: 1, y: 0, z: 0}\n  m_Size: {x: 2, y: 2, z: 4}`);
  const override=(guid,id,property,value)=>`    - target: {fileID: ${id}, guid: ${guid}, type: 3}\n      propertyPath: ${property}\n      value: ${value}\n      objectReference: {fileID: 0}`;
  const inst=(id,guid,parent,mods=[],removed='',removedGo='')=>doc(1001,id,`PrefabInstance:\n  m_Modification:\n    m_TransformParent: {fileID: ${parent}}\n    m_Modifications:${mods.length?'\n'+mods.join('\n'):' []'}\n    m_RemovedComponents:${removed?'\n    - '+removed:' []'}\n    m_RemovedGameObjects:${removedGo?'\n    - '+removedGo:' []'}\n    m_AddedComponents: []\n    m_AddedGameObjects: []\n  m_SourcePrefab: {fileID: 100100000, guid: ${guid}, type: 3}`);
  const alias=(kind,id,source,guid,instance)=>`--- !u!${kind} &${id} stripped\n${kind===1?'GameObject':kind===4?'Transform':'BoxCollider'}:\n  m_CorrespondingSourceObject: {fileID: ${source}, guid: ${guid}, type: 3}\n  m_PrefabInstance: {fileID: ${instance}}\n`;
  const writePrefab=(name,guid,text)=>{const p=path.join(assets,name+'.prefab');fs.writeFileSync(p,text);fs.writeFileSync(p+'.meta','fileFormatVersion: 2\nguid: '+guid+'\n');};
  writePrefab('leaf',leafGuid,go(101,'NativeLeaf')+tr(102,101,0)+bx(103,101)
    +doc(64,104,'MeshCollider:\n  m_GameObject: {fileID: 101}\n  m_Enabled: 1\n  m_IsTrigger: 0\n  m_Mesh: {fileID: 0}'));
  let middle=go(201,'NativeMiddle')+tr(202,201,0)+bx(207,201);
  for(const [index,instanceId] of [[0,203],[1,213]]){
    middle+=inst(instanceId,leafGuid,202,[override(leafGuid,102,'m_LocalPosition.x',index===0?3:-3),override(leafGuid,102,'m_LocalPosition.z',index===0?4:-4),override(leafGuid,104,'m_Enabled',0)]);
    middle+=alias(1,301+index*10,101,leafGuid,instanceId)+alias(4,302+index*10,102,leafGuid,instanceId)+alias(65,304+index*10,103,leafGuid,instanceId);
    middle+=`--- !u!64 &${305+index*10} stripped\nMeshCollider:\n  m_CorrespondingSourceObject: {fileID: 104, guid: ${leafGuid}, type: 3}\n  m_PrefabInstance: {fileID: ${instanceId}}\n`;
  }
  writePrefab('middle',middleGuid,middle);
  writePrefab('variant',variantGuid,inst(401,middleGuid,0)+alias(1,403,201,middleGuid,401)+alias(4,404,202,middleGuid,401)+alias(65,405,304,middleGuid,401));
  const modelGuid='44444444444444444444444444444444',colliderModelGuid='55555555555555555555555555555555';
  for(const [name,guid,colliders] of [['visual',modelGuid,0],['physical',colliderModelGuid,1]]){
    fs.writeFileSync(path.join(assets,name+'.fbx'),'opaque fixture import');
    fs.writeFileSync(path.join(assets,name+'.fbx.meta'),`guid: ${guid}\nModelImporter:\n  meshes:\n    addColliders: ${colliders}\n`);
  }
  function inheritedScene({mods=[],removed='',removedGo='',parentActive=true,variant=false,added=false,fullOverlay=false}={}){
    const guid=variant?variantGuid:middleGuid,rootGo=variant?403:201,rootTr=variant?404:202;
    const rootMods=Object.entries({'m_LocalPosition.x':2,'m_LocalPosition.z':1,'m_LocalRotation.y':Math.SQRT1_2,'m_LocalRotation.w':Math.SQRT1_2,'m_LocalScale.x':2,'m_LocalScale.z':3}).map(([key,value])=>override(guid,rootTr,key,value));
    let text=go(1,'Parent').replace('m_IsActive: 1','m_IsActive: '+Number(parentActive))+tr(2,1,0).replace('m_LocalPosition: {x: 0, y: 0, z: 0}','m_LocalPosition: {x: 10, y: 2, z: 20}')+inst(3,guid,2,[...rootMods,...mods],removed,removedGo)
      +alias(1,4,rootGo,guid,3)+alias(4,5,rootTr,guid,3)+alias(65,8,variant?405:304,guid,3)
      +doc(114,7,`MonoBehaviour:\n  m_GameObject: {fileID: 4}\n  m_Script: {fileID: 11500000, guid: ${PLACED_OBJECT_SCRIPT_GUID}, type: 3}\n  _stableObjectId: inherited\n  _role: scenery\n  _blocksMovement: 1`);
    if(added)text+=bx(9,4);
    if(fullOverlay){
      text=text.replace(alias(65,8,304,guid,3),doc(65,8,`BoxCollider:\n  m_CorrespondingSourceObject: {fileID: 304, guid: ${guid}, type: 3}\n  m_PrefabInstance: {fileID: 3}\n  m_GameObject: {fileID: 6}\n  m_Enabled: 0\n  m_IsTrigger: 0\n  m_Center: {x: 1, y: 0, z: 0}\n  m_Size: {x: 2, y: 2, z: 4}`));
      text+=alias(1,6,301,middleGuid,3);
    }
    return text;
  }
  const inherited=options=>{fs.writeFileSync(file,inheritedScene(options));return readMarkerColliders(file,{assetRoot:assets}).get('inherited')||[];};
  const baseline=inherited();assert.equal(baseline.length,3);
  const near=(parts,expected)=>parts.find(p=>p.center.every((v,i)=>Math.abs(v-expected[i])<1e-8));
  assert(near(baseline,[24,2,13]));assert(near(baseline,[0,2,25]));assert(near(baseline,[12,2,19]));
  const leafPart=near(baseline,[24,2,13]);
  for(let axis=0;axis<3;axis++){close(Math.min(...leafPart.corners.map(v=>v[axis])),[18,1,11][axis]);close(Math.max(...leafPart.corners.map(v=>v[axis])),[30,3,15][axis]);}
  // Root and nested-source overrides must affect only their exact instance.
  for(const [target,property,value] of [[201,'m_IsActive',0],[301,'m_IsActive',0],[304,'m_Enabled',0],[304,'m_IsTrigger',1]]){
    const shapes=inherited({mods:[override(middleGuid,target,property,value)]});assert.equal(shapes.length,target===201?0:2);
    if(target!==201)assert(near(shapes,[0,2,25]),'Second native instance must stay enabled');
  }
  assert.equal(inherited({parentActive:false}).length,0);
  assert.equal(inherited({removed:`{fileID: 304, guid: ${middleGuid}, type: 3}`}).length,2);
  assert.equal(inherited({removedGo:`{fileID: 301, guid: ${middleGuid}, type: 3}`}).length,2);
  assert.equal(inherited({fullOverlay:true}).length,2);
  assert.equal(inherited({added:true}).length,4,'Added scene collider must not replace an inherited component');
  assert.equal(inherited({variant:true}).length,3,'Variant aliases must preserve nested collider ownership');
  const resized=near(inherited({mods:[override(middleGuid,304,'m_Size.x',6)]}),[24,2,13]);
  close(Math.min(...resized.corners.map(v=>v[2])),7);close(Math.max(...resized.corners.map(v=>v[2])),19);
  assert.throws(()=>inherited({mods:[override(middleGuid,305,'m_Enabled',1)]}),/mesh collider/, 'Enabled unsupported inherited collider must still fail loudly');
  const modelScene=inst(3,modelGuid,0)+alias(1,4,100000,modelGuid,3)+alias(4,5,400000,modelGuid,3);
  fs.writeFileSync(file,modelScene);assert.equal(readMarkerColliders(file,{assetRoot:assets}).size,0);
  fs.writeFileSync(file,modelScene+bx(9,4));assert.throws(()=>readMarkerColliders(file,{assetRoot:assets}),/no resolved transform/, 'Never invent an opaque imported transform for an added collider');
  fs.writeFileSync(file,modelScene+bx(9,4).replace('m_Enabled: 1','m_Enabled: 0'));assert.equal(readMarkerColliders(file,{assetRoot:assets}).size,0);
  fs.writeFileSync(file,inst(3,colliderModelGuid,0));assert.throws(()=>readMarkerColliders(file,{assetRoot:assets}),/collider-bearing imported/, 'An opaque import that adds native colliders cannot silently pass');
  console.log('Inherited prefab collision: nested instances/variant, source and parent TRS, component overrides/removals, active/disabled/trigger, added components and stripped/full duplicate avoidance PASS.');
  console.log('Prefab collision: source root, target-specific overrides, nested child, marker ownership, rotation/scale and inactive/disabled/trigger filtering PASS.');
} finally {
  const resolved=path.resolve(directory);
  assert(resolved.startsWith(parent+path.sep)&&path.basename(resolved).startsWith('kromka-prefab-collision-'));
  fs.rmSync(resolved,{recursive:true,force:true});
}
