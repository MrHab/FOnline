'use strict';
// Inspect the actual delivered cow mesh, image data and attachment landmarks.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const sharp=require('sharp');
const {parseGlb,readAccessor}=require('./lib/glb');
const directory=path.join(__dirname,'../art/models/lantern-cow');
const report=JSON.parse(fs.readFileSync(path.join(directory,'technical-report.json'),'utf8'));
const file=path.join(directory,report.file),{json,bin}=parseGlb(file);
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
assert.equal(sha(file),report.sha256);assert.equal(sha(path.join(directory,'source/lantern-cow-raw.glb')),report.sourceSHA256);
assert.equal(json.asset.version,'2.0');assert.equal(json.meshes.length,1);
assert.equal((json.skins||[]).length,1);assert.deepEqual(json.animations.map(a=>a.name).sort(),['attack','death','hurt','idle','panic_kick','run','walk']);
const lo=[Infinity,Infinity,Infinity],hi=[-Infinity,-Infinity,-Infinity];let triangles=0;
const primitives=[];
function readUv(index){
  const a=json.accessors[index],v=json.bufferViews[a.bufferView];
  assert.equal(a.type,'VEC2');assert.equal(a.componentType,5126);
  const start=(v.byteOffset||0)+(a.byteOffset||0),stride=v.byteStride||8;
  return Array.from({length:a.count},(_,i)=>[bin.readFloatLE(start+i*stride),bin.readFloatLE(start+i*stride+4)]);
}
for(const node of json.nodes){
  assert((node.scale||[1,1,1]).every(v=>Math.abs(v-1)<1e-6));
  if(node.mesh==null)continue;
  assert.deepEqual(node.rotation||[0,0,0,1],[0,0,0,1]);assert(!node.matrix);
  for(const p of json.meshes[node.mesh].primitives){
    const positions=readAccessor({json,bin},p.attributes.POSITION),normals=readAccessor({json,bin},p.attributes.NORMAL),uv=readUv(p.attributes.TEXCOORD_0);
    assert.equal(positions.length,normals.length);assert.equal(positions.length,uv.length);
    const index=json.accessors[p.indices],view=json.bufferViews[index.bufferView],size={5121:1,5123:2,5125:4}[index.componentType];assert(size);
    assert.equal(index.count%3,0);triangles+=index.count/3;
    for(let i=0;i<index.count;i++){
      const at=(view.byteOffset||0)+(index.byteOffset||0)+i*(view.byteStride||size);
      const value=size===4?bin.readUInt32LE(at):size===2?bin.readUInt16LE(at):bin.readUInt8(at);
      assert(value<positions.length,'Valid vertex index');
    }
    for(let i=0;i<positions.length;i++){
      assert(positions[i].every(Number.isFinite));assert(uv[i].every(Number.isFinite));
      assert(Math.abs(Math.hypot(...normals[i])-1)<.02);
      for(let a=0;a<3;a++){
        const value=positions[i][a]+(node.translation?.[a]||0);lo[a]=Math.min(lo[a],value);hi[a]=Math.max(hi[a],value);
      }
    }
    primitives.push({positions,uv,p});
  }
}
assert.equal(triangles,report.topology.triangles);assert(triangles>=15000&&triangles<=60000);
assert(Math.abs(lo[1])<.005,'Native cow grounded');
for(const [a,b] of [[0,0],[1,2],[2,1]])assert(Math.abs(hi[a]-lo[a]-report.dimensionsBlenderXYZ[b])<.00001);
assert(report.materials.every(m=>m.sourceAlbedoUnchanged),'Cattle markings preserved');
const anchors=json.nodes.filter(n=>n.name?.startsWith('LanternPod.'));
assert.equal(anchors.length,3,'Exactly three attachment landmarks');
const THREE=require('three');
function visit(index,parent){
  const node=json.nodes[index],m=node.matrix?new THREE.Matrix4().fromArray(node.matrix):new THREE.Matrix4().compose(new THREE.Vector3(...(node.translation||[0,0,0])),new THREE.Quaternion(...(node.rotation||[0,0,0,1])),new THREE.Vector3(...(node.scale||[1,1,1])));
  m.premultiply(parent);if(anchors.includes(node))node.translation=new THREE.Vector3().setFromMatrixPosition(m).toArray();
  for(const child of node.children||[])visit(child,m);
}
for(const index of json.scenes[json.scene||0].nodes)visit(index,new THREE.Matrix4());
for(const node of anchors){
  assert(node.translation[1]>hi[1]*.55,'Pods above the head');
  for(const other of anchors)if(node!==other)assert(Math.hypot(...node.translation.map((n,i)=>n-other.translation[i]))>hi[1]*.08);
}
async function texture(ref){
  const image=json.images[json.textures[ref.index].source];assert(image.bufferView!=null&&!image.uri);
  const view=json.bufferViews[image.bufferView];
  return sharp(bin.subarray(view.byteOffset||0,(view.byteOffset||0)+view.byteLength)).removeAlpha().raw().toBuffer({resolveWithObject:true});
}
(async()=>{
  const emitting=[];
  for(const {positions,uv,p} of primitives){
    const m=json.materials[p.material],material=m.pbrMetallicRoughness;
    assert(material.baseColorTexture&&m.normalTexture&&m.emissiveTexture);
    assert((material.metallicFactor??1)===0&&(material.roughnessFactor??1)>=.80);
    assert(material.metallicRoughnessTexture&&m.extensions?.KHR_materials_transmission?.transmissionTexture,
      'Separate hide/membrane roughness and selective transmission maps');
    const albedo=await texture(material.baseColorTexture),emission=await texture(m.emissiveTexture);
    const roughness=await texture(material.metallicRoughnessTexture);
    const transmission=await texture(m.extensions.KHR_materials_transmission.transmissionTexture);
    assert(albedo.info.width>=1024&&albedo.info.height>=1024);
    assert.equal(roughness.info.width,albedo.info.width);assert.equal(transmission.info.width,albedo.info.width);
    let membranes=0,hide=0;
    for(let pixel=0;pixel<roughness.info.width*roughness.info.height;pixel++){
      const rough=roughness.data[pixel*roughness.info.channels+1]/255;
      const trans=transmission.data[pixel*transmission.info.channels]/255;
      if(trans>.03){assert(rough>.25&&rough<.40&&trans<.15,'Softer translucent pod membrane');membranes++;}
      else{assert(rough>.80&&trans<.01,'Hide remains matte and opaque');hide++;}
    }
    assert(membranes>100&&hide>membranes,'Transmission is restricted to pods');
    let glowing=0;const {width,height,channels}=emission.info;
    for(let i=0;i<emission.data.length;i+=channels)if(emission.data[i]>3||emission.data[i+1]>3||emission.data[i+2]>3)glowing++;
    const fraction=glowing/(width*height);assert(fraction>.0001&&fraction<.20,'Selective pod glow');
    for(let i=0;i<positions.length;i++){
      const x=Math.min(width-1,Math.max(0,Math.floor(uv[i][0]*width))),y=Math.min(height-1,Math.max(0,Math.floor(uv[i][1]*height)));
      const at=(y*width+x)*channels,r=emission.data[at],g=emission.data[at+1],b=emission.data[at+2];
      // Exported PNG is sRGB: linear-space 1.25 ratios compress after encoding.
      // Select nonblack cyan emission here, not the source mask's linear ratio.
      if(g>r+3&&b>r+3&&g>8&&b>8)emitting.push(positions[i]);
    }
    console.log(`Lantern cow texture PASS: ${width}x${height}, ${(fraction*100).toFixed(2)}% emissive texels`);
  }
  assert(emitting.length>20,'Actual emitting head surface exists');
  for(const node of anchors){
    const close=emitting.filter(p=>Math.hypot(...p.map((n,i)=>n-node.translation[i]))<(hi[0]-lo[0])*.20);
    assert(close.length>=3,`${node.name} is attached to actual emitting surface`);
  }
  console.log(`Lantern cow asset PASS: ${triangles} triangles; native size; three separated landmarks at actual cyan surfaces; animated standalone candidate`);
})().catch(e=>{console.error(e.stack);process.exitCode=1});
