'use strict';
// Checks the delivered binary asset, independently of the Blender build script.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { parseGlb, readAccessor } = require('./lib/glb');
const directory = path.join(__dirname, '../art/models/mourner-pond-lair');
const file = path.join(directory, 'mourner-pond-lair.glb');
const { json, bin } = parseGlb(file);
const report = JSON.parse(fs.readFileSync(path.join(directory, 'technical-report.json'), 'utf8'));
const sha = data => crypto.createHash('sha256').update(data).digest('hex');
assert.equal(sha(fs.readFileSync(file)), report.glbSHA256, 'Report belongs to delivered GLB');
assert.equal(sha(fs.readFileSync(path.join(directory, 'source/root-burrow-raw.glb'))), report.sourceSHA256);
assert.equal(json.asset.version, '2.0');
assert.equal((json.skins || []).length, 0, 'Static environment must not contain an actor rig');
assert.equal((json.animations || []).length, 0);
for (const node of json.nodes) {
  assert.deepEqual(node.scale || [1, 1, 1], [1, 1, 1], 'No slot-fitting scale');
  assert(!node.matrix, 'Expected explicit, auditable native transforms');
}
let triangles = 0, vertices = 0;
const minimum = [Infinity, Infinity, Infinity], maximum = [-Infinity, -Infinity, -Infinity];
function accessor(index, width, floating = true) {
  const a = json.accessors[index], v = json.bufferViews[a.bufferView];
  assert(a && v && a.count > 0);
  const sizes = { 5121: 1, 5123: 2, 5125: 4, 5126: 4 };
  const size = sizes[a.componentType]; assert(size);
  if (floating) assert.equal(a.componentType, 5126);
  assert((v.byteOffset || 0) + (a.byteOffset || 0) + (a.count - 1) * (v.byteStride || width * size) + width * size <= bin.length);
  const values = [];
  for (let i = 0; i < a.count; i++) {
    const row = [];
    for (let k = 0; k < width; k++) {
      const at = (v.byteOffset || 0) + (a.byteOffset || 0) + i * (v.byteStride || width * size) + k * size;
      row.push(a.componentType === 5126 ? bin.readFloatLE(at) : a.componentType === 5125 ? bin.readUInt32LE(at) : a.componentType === 5123 ? bin.readUInt16LE(at) : bin.readUInt8(at));
    }
    assert(row.every(Number.isFinite)); values.push(row);
  }
  return values;
}
let levelWater = false, rootChecked = false;
const earthPositions=new Map(),earthEdges=new Map();
for (const [meshIndex,mesh] of json.meshes.entries()) for (const p of mesh.primitives) {
  const node = json.nodes.find(n => n.mesh === meshIndex);
  assert(node, 'Delivered mesh is present in scene');
  const translation = node.translation || [0,0,0];
  assert.deepEqual(node.rotation || [0,0,0,1], [0,0,0,1]);
  assert.equal(p.mode ?? 4, 4);
  const positions = readAccessor({json,bin}, p.attributes.POSITION);
  const normals = readAccessor({json,bin}, p.attributes.NORMAL);
  const uv = accessor(p.attributes.TEXCOORD_0, 2);
  assert.equal(positions.length, normals.length); assert.equal(uv.length, positions.length);
  assert(uv.every(v => v.every(n => Math.abs(n) <= 64)), 'Finite atlas or tiled PBR coordinates');
  for (let i = 0; i < positions.length; i++) {
    assert(positions[i].every(Number.isFinite));
    assert(Math.abs(Math.hypot(...normals[i]) - 1) < .02, 'Finite unit normals');
    for (let axis = 0; axis < 3; axis++) {
      minimum[axis] = Math.min(minimum[axis], positions[i][axis]+translation[axis]);
      maximum[axis] = Math.max(maximum[axis], positions[i][axis]+translation[axis]);
    }
  }
  const indices = accessor(p.indices, 1, false).flat();
  assert.equal(indices.length % 3, 0);
  assert(indices.every(v => v >= 0 && v < positions.length), 'Indices reference actual vertices');
  triangles += indices.length / 3; vertices += positions.length;
  const m = json.materials[p.material];
  assert(m.pbrMetallicRoughness);
  assert(m.pbrMetallicRoughness.baseColorTexture || m.pbrMetallicRoughness.baseColorFactor);
  if (node.name==='MournerPond_ContinuousEarth') {
    assert(m.pbrMetallicRoughness.baseColorTexture);
    for(const v of positions){
      const x=v[0]+translation[0],y=-(v[2]+translation[2]);
      const {centerXY:c,radiiXY:r}=report.outline;
      assert(Math.hypot((x-c[0])/r[0],(y-c[1])/r[1])<=1.0001,'Entire earth and den stay inside the common oval');
    }
    const keys=positions.map(v=>{
      const key=v.map((n,i)=>Math.round((n+translation[i])*100000)).join(',');
      earthPositions.set(key,v.map((n,i)=>n+translation[i]));return key;
    });
    for(let i=0;i<indices.length;i+=3)for(let k=0;k<3;k++){
      const a=keys[indices[i+k]],b=keys[indices[i+(k+1)%3]];
      if(a===b)continue;
      const key=a<b?`${a}|${b}`:`${b}|${a}`;
      const edge=earthEdges.get(key)||{a,b,count:0,materials:new Set()};
      edge.count++;edge.materials.add(p.material);earthEdges.set(key,edge);
    }
    assert.equal(report.rootAuthorScale,2,'Explicit owner-requested enlargement');
    assert.equal(report.rootYawDegrees,180,'Entrance faces away from water');
    assert(report.rootBaseHeight<=0,'No raised platform under the den');
    rootChecked=true;
  }
  if (node.name === 'Pond_Water_Independent') {
    assert(positions.every(v=>Math.abs(v[1]+translation[1]-report.water.level)<.000001),'Water is truly level geometry');
    assert(m.pbrMetallicRoughness.roughnessFactor < .4);
    levelWater=true;
  }
}
assert(levelWater && rootChecked);
assert(report.outline.rootMaxNormalizedRadius<=.96,'Den has a margin inside the outside bank');
assert(!json.nodes.some(n=>['Pond flood driftwood','Pond floating leaf litter'].includes(n.name)), 'Water contains no driftwood or floating leaf meshes');
const adjacency=new Map([...earthPositions.keys()].map(k=>[k,new Set()]));
let sharedMaterials=0;
for(const edge of earthEdges.values()){
  adjacency.get(edge.a).add(edge.b);adjacency.get(edge.b).add(edge.a);
  if(edge.materials.size>1)sharedMaterials++;
}
const unvisited=new Set(earthPositions.keys());let spanningComponents=0;
while(unvisited.size){
  const first=unvisited.values().next().value;unvisited.delete(first);
  const pending=[first];let low=Infinity,high=-Infinity;
  while(pending.length){
    const key=pending.pop(),point=earthPositions.get(key);
    low=Math.min(low,point[1]);high=Math.max(high,point[1]);
    for(const next of adjacency.get(key))if(unvisited.delete(next))pending.push(next);
  }
  if(low<-.3&&high>1.5)spanningComponents++;
}
assert.equal(spanningComponents,1,'The delivered earth connects the basin to the upper root, not separate overlapping objects');
assert(sharedMaterials>100,'Root and bank materials meet on shared geometric edges');
assert(report.groundUnion.relaxedVertices>100 && report.groundUnion.boundaryEdges===0);
assert(report.stones.stones>0 && report.stones.surfaceSamples>=report.stones.stones*8);
assert(report.stones.maxAirGap<=-.005,'Stone footprint contacts the actual ground, not just its centre');
assert(triangles > 10000 && triangles <= 120000);
assert.equal(triangles, report.triangles);
assert.equal(vertices, report.exportedVertices);
const dimensions = maximum.map((n,i) => n-minimum[i]);
const native = report.dimensionsBlenderXYZ;
for (const [i,j] of [[0,0],[1,2],[2,1]]) assert(Math.abs(dimensions[i]-native[j]) < .00001, 'Source dimensions are preserved');
assert(minimum[1]<report.water.level && report.water.level<0,'Water lies inside a depression below bank grade');
for (const image of json.images) {
  assert.equal(image.uri, undefined, 'Portable GLB embeds textures');
  assert(['image/png', 'image/jpeg'].includes(image.mimeType));
  assert(json.bufferViews[image.bufferView].byteLength > 0);
}
assert(json.images.length >= 3);
console.log(`Mourner pond asset PASS: ${triangles} triangles, ${vertices} exported vertices, ${json.images.length} embedded textures, continuous basin/root geometry, ${sharedMaterials} shared material edges, separate level water`);
