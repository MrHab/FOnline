'use strict';
// Verify delivered GLBs and embedded texture bytes, independently of Blender.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const sharp = require('sharp');
const { parseGlb } = require('./lib/glb');
const hash = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');

function values(glb, index, width) {
  const accessor = glb.json.accessors[index];
  assert(accessor && !accessor.sparse && accessor.count > 0);
  const view = glb.json.bufferViews[accessor.bufferView];
  const size = { 5121: 1, 5123: 2, 5125: 4, 5126: 4 }[accessor.componentType];
  assert(size);
  return Array.from({ length: accessor.count }, (_, i) => Array.from({ length: width }, (_, k) => {
    const offset = (view.byteOffset || 0) + (accessor.byteOffset || 0)
      + i * (view.byteStride || width * size) + k * size;
    assert(offset + size <= glb.bin.length);
    const value = accessor.componentType === 5126 ? glb.bin.readFloatLE(offset)
      : accessor.componentType === 5125 ? glb.bin.readUInt32LE(offset)
        : accessor.componentType === 5123 ? glb.bin.readUInt16LE(offset) : glb.bin.readUInt8(offset);
    assert(Number.isFinite(value));
    return value;
  }));
}

async function verify(species) {
  assert(['burned', 'raider'].includes(species));
  const directory = path.resolve(__dirname, '../art/models/lairs', species);
  const file = path.join(directory, species + '-lair.glb');
  const report = JSON.parse(fs.readFileSync(path.join(directory, 'technical-report.json'), 'utf8'));
  assert.equal(hash(file), report.sha256);
  assert.equal(hash(path.join(directory, 'source/rodin-raw.glb')), report.sourceSHA256);
  const glb = parseGlb(file), document = glb.json;
  assert.equal(document.asset.version, '2.0');
  assert.equal((document.skins || []).length, 0);
  assert.equal((document.animations || []).length, 0);
  for (const node of document.nodes) {
    assert(!node.matrix);
    assert.deepEqual(node.scale || [1, 1, 1], [1, 1, 1]);
    assert.deepEqual(node.translation || [0, 0, 0], [0, 0, 0]);
    assert.deepEqual(node.rotation || [0, 0, 0, 1], [0, 0, 0, 1]);
  }
  let triangles = 0;
  const low = [Infinity, Infinity, Infinity], high = [-Infinity, -Infinity, -Infinity];
  for (const mesh of document.meshes) for (const primitive of mesh.primitives) {
    assert.equal(primitive.mode ?? 4, 4);
    const points = values(glb, primitive.attributes.POSITION, 3);
    const normals = values(glb, primitive.attributes.NORMAL, 3);
    const uv = values(glb, primitive.attributes.TEXCOORD_0, 2);
    const indices = values(glb, primitive.indices, 1).flat();
    assert.equal(points.length, normals.length);
    assert.equal(points.length, uv.length);
    assert.equal(indices.length % 3, 0);
    assert(indices.every(index => index >= 0 && index < points.length));
    triangles += indices.length / 3;
    for (let i = 0; i < points.length; i++) {
      assert(Math.abs(Math.hypot(...normals[i]) - 1) < .025);
      for (let axis = 0; axis < 3; axis++) {
        low[axis] = Math.min(low[axis], points[i][axis]);
        high[axis] = Math.max(high[axis], points[i][axis]);
      }
    }
    const material = document.materials[primitive.material];
    assert(material.pbrMetallicRoughness.baseColorTexture, 'Missing base color texture');
    assert(material.normalTexture, 'Missing normal texture');
  }
  assert.equal(triangles, report.triangles);
  assert(triangles > 30000 && triangles <= 150000);
  const expected = [report.dimensionsBlenderXYZ[0], report.dimensionsBlenderXYZ[2], report.dimensionsBlenderXYZ[1]];
  for (let axis = 0; axis < 3; axis++) assert(Math.abs(high[axis] - low[axis] - expected[axis]) < .0001);
  assert.deepEqual(report.nativeScale, [1, 1, 1]);
  assert.equal(report.rescaled, false);
  report.nativeDimensionsBlenderXYZ.forEach((size, axis) => assert(Math.abs(size - report.dimensionsBlenderXYZ[axis]) < .0001));
  for (const image of document.images) {
    assert(image.bufferView !== undefined && !image.uri, 'Texture must be embedded');
    const view = document.bufferViews[image.bufferView];
    const bytes = glb.bin.subarray(view.byteOffset || 0, (view.byteOffset || 0) + view.byteLength);
    const metadata = await sharp(bytes).metadata();
    assert(metadata.width >= 512 && metadata.height >= 512);
  }
  for (const material of document.materials) {
    const texture = document.textures[material.pbrMetallicRoughness.baseColorTexture.index];
    const view = document.bufferViews[document.images[texture.source].bufferView];
    const stats = await sharp(glb.bin.subarray(view.byteOffset || 0, (view.byteOffset || 0) + view.byteLength)).stats();
    assert(stats.channels.slice(0, 3).some(channel => channel.stdev > 2 && channel.max - channel.min > 25), 'Blank albedo');
  }
  const result = { species, status: 'pass', triangles, embeddedImages: document.images.length,
    dimensionsGltfXYZ: high.map((value, axis) => +(value - low[axis]).toFixed(5)),
    nativeScalePreserved: true, sourceSHA256: report.sourceSHA256, deliveredSHA256: report.sha256,
    scope: 'Geometry, UV, normals, textures, native size; not gameplay collision or Unity acceptance.' };
  fs.writeFileSync(path.join(directory, 'verification.json'), JSON.stringify(result, null, 2) + '\n');
  console.log(JSON.stringify(result));
}

(async () => {
  for (const species of process.argv.slice(2).length ? process.argv.slice(2) : ['burned', 'raider']) await verify(species);
})().catch(error => { console.error(error); process.exitCode = 1; });
