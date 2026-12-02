'use strict';
// Verify the delivered standalone body geometry and embedded PBR maps.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const crypto=require('node:crypto');
const sharp=require('sharp');
const {parseGlb,readAccessor}=require('./lib/glb');
const directory=path.join(__dirname,'../art/models/burned-bare');
const report=JSON.parse(fs.readFileSync(path.join(directory,'technical-report.json'),'utf8'));
const file=path.join(directory,report.file),{json,bin}=parseGlb(file);
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
assert.equal(sha(file),report.sha256);
assert.equal(sha(path.join(directory,'source/burned-bare-raw.glb')),report.sourceSHA256);
assert.equal(json.asset.version,'2.0');
assert.equal(json.meshes.length,1);
assert.equal((json.skins||[]).length,1,'Anatomical body skin');
assert.deepEqual(json.animations.map(a=>a.name).sort(),['attack','death','hurt','idle','ragged_lunge','run','walk']);
const lo=[Infinity,Infinity,Infinity],hi=[-Infinity,-Infinity,-Infinity];
let triangles=0;
function readUv(index){
  const a=json.accessors[index],v=json.bufferViews[a.bufferView];
  assert.equal(a.type,'VEC2');assert.equal(a.componentType,5126);
  const start=(v.byteOffset||0)+(a.byteOffset||0),stride=v.byteStride||8;
  return Array.from({length:a.count},(_,i)=>[bin.readFloatLE(start+i*stride),bin.readFloatLE(start+i*stride+4)]);
}
for(const node of json.nodes){
  assert((node.scale||[1,1,1]).every(v=>Math.abs(v-1)<(node.mesh==null?1e-5:1e-6)),'Native scale');
  if(node.mesh==null)continue;
  assert.deepEqual(node.rotation||[0,0,0,1],[0,0,0,1]);
  assert(!node.matrix);
  for(const p of json.meshes[node.mesh].primitives){
    const positions=readAccessor({json,bin},p.attributes.POSITION);
    const normals=readAccessor({json,bin},p.attributes.NORMAL);
    const uv=readUv(p.attributes.TEXCOORD_0);
    const indexAccessor=json.accessors[p.indices],view=json.bufferViews[indexAccessor.bufferView];
    const sizes={5121:1,5123:2,5125:4},size=sizes[indexAccessor.componentType];assert(size);
    const start=(view.byteOffset||0)+(indexAccessor.byteOffset||0),stride=view.byteStride||size;
    const indices=Array.from({length:indexAccessor.count},(_,i)=>{
      const at=start+i*stride;
      return size===4?bin.readUInt32LE(at):size===2?bin.readUInt16LE(at):bin.readUInt8(at);
    });
    assert.equal(positions.length,normals.length);assert.equal(uv.length,positions.length);
    assert(indices.every(i=>Number.isInteger(i)&&i>=0&&i<positions.length));
    assert.equal(indices.length%3,0);triangles+=indices.length/3;
    for(let i=0;i<positions.length;i++){
      assert(positions[i].every(Number.isFinite));assert(uv[i].every(Number.isFinite));
      assert(Math.abs(Math.hypot(...normals[i])-1)<.02);
      for(let a=0;a<3;a++){
        const n=positions[i][a]+(node.translation?.[a]||0);
        lo[a]=Math.min(lo[a],n);hi[a]=Math.max(hi[a],n);
      }
    }
  }
}
assert.equal(triangles,report.topology.triangles);assert(triangles>=15000&&triangles<=60000);
assert(Math.abs(lo[1])<.005,'Body grounded');
for(const [a,b] of [[0,0],[1,2],[2,1]])assert(Math.abs(hi[a]-lo[a]-report.dimensionsBlenderXYZ[b])<.00001);
assert(report.materials.every(m=>m.sourceAlbedoUnchanged),'Original skin retained');
assert(report.skinDetail.every(m=>m.sourceAlbedoUnchanged),'Authoring retains the immutable source albedo');
async function embedded(texture){
  const image=json.images[json.textures[texture.index].source];
  assert(image.bufferView!=null&&!image.uri,'Embedded portable image');
  const view=json.bufferViews[image.bufferView];
  return sharp(bin.subarray(view.byteOffset||0,(view.byteOffset||0)+view.byteLength)).removeAlpha().raw().toBuffer({resolveWithObject:true});
}
(async()=>{
  for(const m of json.materials){
    const p=m.pbrMetallicRoughness;
    assert(p.baseColorTexture&&m.normalTexture&&m.emissiveTexture,'Albedo, real normal and selective emission');
    assert((p.metallicFactor??1)===0&&p.roughnessFactor>=.80,'Matte nonmetallic skin');
    const albedo=await embedded(p.baseColorTexture),emission=await embedded(m.emissiveTexture);
    assert(albedo.info.width>=1024&&albedo.info.height>=1024);
    assert.equal(emission.info.width,albedo.info.width);assert.equal(emission.info.height,albedo.info.height);
    let glowing=0,black=0;const channels=emission.info.channels;
    for(let i=0;i<emission.data.length;i+=channels){
      if(emission.data[i]>3||emission.data[i+1]>3||emission.data[i+2]>3)glowing++;
      else black++;
    }
    const fraction=glowing/(black+glowing);
    assert(fraction>.00001&&fraction<.15,'Cracks glow selectively; skin stays unlit');
    const unique=new Set();
    for(let i=0;i<albedo.data.length;i+=albedo.info.channels*31)unique.add(albedo.data.subarray(i,i+3).toString('hex'));
    assert(unique.size>1000,'Skin texture is not a blank white material');
    console.log(`Burned bare body PASS: ${triangles} triangles, native dimensions, embedded ${albedo.info.width}x${albedo.info.height} textured skin, ${(fraction*100).toFixed(2)}% emissive texels; animated standalone candidate`);
  }
})().catch(e=>{console.error(e.stack);process.exitCode=1});
