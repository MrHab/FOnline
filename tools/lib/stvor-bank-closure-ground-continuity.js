'use strict';
// Explicit one-change continuation of published physical authority. Never claims
// a new terrain replay, and never edits or reinterprets historical receipts.
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const ground=require('../../src/server/stvor-street-ground');
const sha=b=>crypto.createHash('sha256').update(b).digest('hex');
const priorGroundSHA='e236dff47fe5f6cf5748bc3db99816047bf568a919a1f00f22ecc92544a358af';
const priorRecipeSHA='79614d14d272136d90b4172442428cc331d056d85ffa40cd541b693062de599e';
const parts=[{center:{x:-1.825,z:-1.215},size:{x:1.139,z:.28}},{center:{x:1.825,z:-1.215},size:{x:1.139,z:.28}}];
function sceneDocuments(text){
 const map=new Map();
 for(const match of text.replaceAll('\r\n','\n').matchAll(/^--- !u!(\d+) &(-?\d+)\n([\s\S]*?)(?=^--- !u!|$(?![\s\S]))/gm)){
  assert(!map.has(match[2]),'duplicate scene identity');map.set(match[2],{id:match[2],type:+match[1],text:match[3]});
 }
 assert(map.size>1000,'complete authored scene required');return map;
}
function ref(row,key){const m=row.text.match(new RegExp('^  '+key+': \\{fileID: (-?\\d+)\\}$','m'));assert(m,'missing '+key);return m[1];}
function vector(row,key){
 const m=row.text.match(new RegExp('^  '+key+': \\{([^}]+)\\}$','m'));assert(m,'missing '+key);
 return Object.fromEntries(m[1].split(', ').map(p=>{const [k,v]=p.split(': ');assert(Number.isFinite(+v));return[k,+v];}));
}
function unique(rows,predicate,label){const found=rows.filter(predicate);assert.equal(found.length,1,label);return found[0];}
function gameObject(rows,name){return unique(rows,r=>r.type===1&&r.text.includes('  m_Name: '+name+'\n'),'unique '+name);}
function transform(rows,id){return unique(rows,r=>r.type===4&&ref(r,'m_GameObject')===id,'unique transform '+id);}
function noRotationOrScale(t){
 const r=vector(t,'m_LocalRotation'),s=vector(t,'m_LocalScale');assert(r.x===0&&r.y===0&&r.z===0&&r.w===1,'nonidentity rotation');assert(s.x===1&&s.y===1&&s.z===1,'nonidentity scale');
}
function identityPose(t){noRotationOrScale(t);const p=vector(t,'m_LocalPosition');assert(p.x===0&&p.y===0&&p.z===0,'nonidentity translation');}
function meshRef(row){const m=row.text.match(/^  m_Mesh: (\{[^}]+\})$/m);assert(m,'mesh reference absent');return m[1];}
function validateSceneDelta(beforeText,afterText,readMesh){
 const before=sceneDocuments(beforeText),after=sceneDocuments(afterText),rows=[...after.values()];
 const bank=gameObject(rows,'stvor_bank_entrance'),bankTransform=transform(rows,bank.id);
 const closure=gameObject(rows,'BankFacadeClosure'),closureTransform=transform(rows,closure.id);
 assert.equal(ref(closureTransform,'m_Father'),bankTransform.id);identityPose(closureTransform);
 const added=rows.filter(r=>!before.has(r.id));assert.equal(added.length,16,'exactly two separate facade renderers and two unchanged colliders required');
 const addedIds=new Set(added.map(r=>r.id));assert(addedIds.has(closure.id)&&addedIds.has(closureTransform.id));
 for(const [id,old]of before){
  const current=after.get(id);assert(current,'removed scene document '+id);assert.equal(current.type,old.type);
  if(id===bankTransform.id){
   const line='  - {fileID: '+closureTransform.id+'}\n';assert.equal(current.text.split(line).length,2);
   assert.equal(current.text.replace(line,''),old.text,'bank changed beyond one child reference');
  }else assert.equal(current.text,old.text,'existing scene document changed: '+id);
 }
 assert.deepEqual(added.map(r=>r.type).sort((a,b)=>a-b),[1,1,1,1,1,4,4,4,4,4,23,23,33,33,65,65]);
 for(const r of added){
  const go=r.type===1?r:after.get(ref(r,'m_GameObject'));assert(go&&addedIds.has(go.id));assert(go.text.includes('  m_IsActive: 1\n'));
  let t=transform(rows,go.id);const seen=new Set();
  while(t.id!==closureTransform.id){assert(!seen.has(t.id)&&addedIds.has(t.id));seen.add(t.id);t=after.get(ref(t,'m_Father'));assert(t&&t.type===4);}
 }
 const colliders=added.filter(r=>r.type===65),actual=[],nativeBounds=[];
 for(const c of colliders){
  assert.equal(ref(c,'m_GameObject'),after.get(ref(c,'m_GameObject')).id);
  assert(/^  m_Enabled: 1$/m.test(c.text)&&/^  m_IsTrigger: 0$/m.test(c.text));
  const t=transform(rows,ref(c,'m_GameObject'));assert.equal(ref(t,'m_Father'),closureTransform.id);noRotationOrScale(t);
  const center=vector(c,'m_Center'),size=vector(c,'m_Size'),pos=vector(t,'m_LocalPosition');
  assert(center.x===0&&center.y===0&&center.z===0&&size.x>0&&size.y>2.5&&size.z>0);
  const round=n=>Math.round(n*1000)/1000;actual.push({center:{x:round(pos.x),z:round(pos.z)},size:{x:round(size.x),z:round(size.z)}});
  nativeBounds.push({center:pos,size});
 }
 actual.sort((a,b)=>a.center.x-b.center.x);assert.deepEqual(actual,parts,'server collision parts differ from saved native facade bounds');
 // Separate tight bounds are the purpose of this scoped revision: an empty
 // doorway must not be part of one renderer's cutaway volume.
 assert.equal(typeof readMesh,'function','actual saved mesh reader required');
 const visualBounds=[];
 for(const renderer of added.filter(r=>r.type===23)){
  assert(/^  m_Enabled: 1$/m.test(renderer.text),'disabled facade renderer');
  const go=ref(renderer,'m_GameObject'),filter=unique(added,r=>r.type===33&&ref(r,'m_GameObject')===go,'separate facade meshfilter');
  let t=transform(rows,go),offset={x:0,y:0,z:0};
  while(t.id!==closureTransform.id){noRotationOrScale(t);const p=vector(t,'m_LocalPosition');for(const axis of ['x','y','z'])offset[axis]+=p[axis];t=after.get(ref(t,'m_Father'));}
  const mesh=readMesh(meshRef(filter));assert(mesh.vertices.length>0&&mesh.indices.length>0,'empty facade mesh');
  const min={x:Infinity,y:Infinity,z:Infinity},max={x:-Infinity,y:-Infinity,z:-Infinity};
  for(const v of mesh.vertices)for(const [i,axis]of ['x','y','z'].entries()){
   const value=v[i]+offset[axis];assert(Number.isFinite(value));min[axis]=Math.min(min[axis],value);max[axis]=Math.max(max[axis],value);
  }
  assert(max.x<-.5||min.x>.5,'facade renderer spans empty door opening');
  const side=max.x<0?-1:1,bounds=unique(nativeBounds,b=>Math.sign(b.center.x)===side,'matching physical facade');
  for(const axis of ['x','y','z']){
   assert(Math.abs(min[axis]-(bounds.center[axis]-bounds.size[axis]/2))<=.025,'facade render minimum differs from collider');
   assert(Math.abs(max[axis]-(bounds.center[axis]+bounds.size[axis]/2))<=.025,'facade render maximum differs from collider');
  }
  visualBounds.push({side,min,max,meshReference:meshRef(filter)});
 }
 assert.deepEqual(visualBounds.map(v=>v.side).sort(),[-1,1],'one renderer per facade side required');
 const go=gameObject(rows,'Ground_EDITABLE'),t=transform(rows,go.id);let parent=t;const lineage=[];
 while(parent){assert(!lineage.includes(parent.id));lineage.push(parent.id);identityPose(parent);const id=ref(parent,'m_Father');parent=id==='0'?null:after.get(id);if(parent)assert.equal(parent.type,4);}
 const filter=unique(rows,r=>r.type===33&&ref(r,'m_GameObject')===go.id,'ground meshfilter');
 const collider=unique(rows,r=>r.type===64&&ref(r,'m_GameObject')===go.id,'ground meshcollider');
 assert(/^  m_Enabled: 1$/m.test(collider.text)&&/^  m_IsTrigger: 0$/m.test(collider.text));
 return {unchangedExistingDocuments:before.size,addedDocuments:added.length,addedColliders:2,separateFacadeRenderers:visualBounds,groundTransformLineage:lineage,
  collisionReference:meshRef(collider),visibleReference:meshRef(filter),exactGroundIdentityFrame:true};
}
function meshBytes(mesh){
 const positions=Buffer.alloc(mesh.vertices.length*12),indices=Buffer.alloc(mesh.indices.length*4);
 mesh.vertices.forEach((v,i)=>v.forEach((n,a)=>{assert(Number.isFinite(n));positions.writeFloatLE(n,i*12+a*4);}));
 mesh.indices.forEach((n,i)=>indices.writeUInt32LE(n,i*4));return {positions,indices};
}
function qualify(input){
 const {priorGroundBytes,priorRecipeBytes,beforeCity,currentCity,beforeScene,currentScene,layout,parking,profile,readMesh}=input;
 assert.equal(sha(priorGroundBytes),priorGroundSHA,'unrecognised previously published authority');assert.equal(sha(priorRecipeBytes),priorRecipeSHA,'unrecognised previous recipe');
 const prior=JSON.parse(priorGroundBytes),recipe=JSON.parse(priorRecipeBytes);
 ground.requirePublishedAuthority(prior);ground.validateAuthoredInputs(prior,{layout,parking,definition:beforeCity});ground.createPositionIndex(prior,profile);
 assert.equal(prior.source.authoredRecipeSHA256,sha(priorRecipeBytes));
 assert.equal(input.meshAssetSHA256,recipe.meshAsset.sha256,'authored physical ground asset changed');assert.equal(input.profileResourceSHA256,recipe.profileResource.sha256,'profile file changed');
 const beforeBank=unique(beforeCity.objects,r=>r.id==='stvor_bank_entrance','before bank');
 const expected=structuredClone(beforeCity),bank=unique(expected.objects,r=>r.id==='stvor_bank_entrance','bank');
 assert.equal(beforeBank.collisionParts.length,6);bank.collisionParts.push(...parts);assert.deepEqual(currentCity,expected,'only two named bank facade collision parts may change');
 const scene=validateSceneDelta(beforeScene,currentScene,readMesh);assert.equal(scene.collisionReference,recipe.meshReference);
 const physical=meshBytes(readMesh(scene.collisionReference)),visible=meshBytes(readMesh(scene.visibleReference));
 const originalPositions=Buffer.from(prior.positionsFloat32LEBase64,'base64'),originalIndices=Buffer.from(prior.indicesUInt32LEBase64,'base64');
 for(const candidate of [physical,visible]){assert(candidate.positions.equals(originalPositions),'saved positions changed');assert(candidate.indices.equals(originalIndices),'saved indices changed');}
 assert.equal(sha(physical.positions),prior.positionBytesSHA256);assert.equal(sha(physical.indices),prior.indexBytesSHA256);
 return {schema:'roa.stvorBankFacadeUnchangedGroundContinuation.v1',status:'PASS_EXACT_UNCHANGED_GROUND_TWO_FACADE_COLLIDERS',
  priorGroundSHA256:sha(priorGroundBytes),priorRecipeSHA256:sha(priorRecipeBytes),originalAuthority:prior.authority,
  beforeSceneSHA256:sha(beforeScene),currentSceneSHA256:sha(currentScene),beforeLocationSHA256:ground.profileHash(beforeCity),currentLocationSHA256:ground.profileHash(currentCity),
  meshAssetSHA256:input.meshAssetSHA256,profileResourceSHA256:input.profileResourceSHA256,
  positionBytesSHA256:prior.positionBytesSHA256,indexBytesSHA256:prior.indexBytesSHA256,scene,
  scope:'Only two solid facade return colliders added under stvor_bank_entrance; existing saved physical ground and all prior scene documents preserved.',
  newNativeTerrainReplay:false,historicalReceiptsModified:false,bankVisualAccepted:false,globalMapOrWorldAccepted:false};
}
module.exports={qualify,validateSceneDelta,meshBytes,sha,parts};
