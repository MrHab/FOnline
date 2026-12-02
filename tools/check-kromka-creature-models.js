#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
global.ProgressEvent ||= class ProgressEvent {};
global.self ||= global;
global.createImageBitmap ||= async () => ({ width: 1, height: 1, close() {} });
const root = path.resolve(__dirname, '..');
const allSpecies = ['listener', 'mourner', 'fold', 'gari', 'rykhlyak', 'dustling', 'lantern', 'burned'];
const selection = process.argv.find(v => v.startsWith('--species='));
const species = selection ? selection.slice('--species='.length).split(',') : allSpecies;
assert(species.every(id => allSpecies.includes(id)), 'Unknown creature species');
const customReport = process.argv.find(v => v.startsWith('--report='))?.slice('--report='.length);
assert(!customReport || species.length === 1, '--report requires one --species');
const actions = ['attack', 'death', 'hurt', 'idle', 'run', 'walk'];

async function main() {
  const THREE = await import('three');
  const { GLTFLoader } = await import('three/examples/jsm/loaders/GLTFLoader.js');
  const rows = [];
  for (const id of species) {
    const reportPath = customReport ? path.resolve(root, customReport) : path.join(root, 'art/models/creatures-v1', id, 'technical-report.json');
    const report = JSON.parse(fs.readFileSync(reportPath, 'utf8'));
    const file = customReport ? path.join(path.dirname(reportPath), report.file) : path.join(root, 'public/assets/models/wasteland', report.file);
    const bytes = fs.readFileSync(file);
    assert.equal(crypto.createHash('sha256').update(bytes).digest('hex'), report.sha256, `${id}: stale report`);
    const gltf = await new Promise((resolve, reject) => new GLTFLoader().parse(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength), '', resolve, reject));
    const document = JSON.parse(bytes.subarray(20, 20 + bytes.readUInt32LE(12)).toString('utf8'));
    assert.equal(document.meshes.length, 1, `${id}: one authored mesh`);
    assert.equal(document.skins.length, 1, `${id}: one shared skeleton`);
    if (id === 'burned') {
      const donorBytes = fs.readFileSync(path.join(root, 'public/assets/models/wasteland/npc_ghoul.glb'));
      const donor = JSON.parse(donorBytes.subarray(20, 20 + donorBytes.readUInt32LE(12)).toString('utf8'));
      const current = new Set(document.nodes.map(n => n.name));
      for (const index of donor.skins[0].joints)
        assert(current.has(donor.nodes[index].name), `burned: equipment joint lost: ${donor.nodes[index].name}`);
      assert(document.images?.length >= 1, 'burned: baked surface texture missing');
    }
    if (id === 'listener') {
      assert.equal(document.images?.length, 3, 'listener: albedo, normal and roughness required');
      for (const side of ['L', 'R']) {
        const node = document.nodes.findIndex(n => n.name === 'Hearing.' + side);
        assert(node >= 0 && document.skins[0].joints.includes(node), `listener: hearing skin joint ${side} lost`);
        for (const clip of document.animations)
          assert(clip.channels.some(c => c.target.node === node && c.target.path === 'rotation'),
            `listener/${clip.name}: pinna ${side} has no animation`);
      }
      assert(document.meshes[0].primitives.every(p => p.attributes.TEXCOORD_0 != null && p.attributes.TEXCOORD_1 == null),
        'listener: baked skin requires one unambiguous UV channel');
    }
    const locomotionFeet = [];
    if (id === 'fold' && report.rawSourceSHA256) {
      assert.equal(document.images?.length, 3, 'fold: albedo, normal and matte roughness required');
      assert(document.meshes[0].primitives.every(p => p.attributes.TEXCOORD_0 != null && p.attributes.TEXCOORD_1 == null),
        'fold: one unambiguous skin UV channel');
      for (const side of ['L', 'R']) {
        for (const part of ['Fold', 'Knuckles', 'FrontFoot', 'RearFoot'])
          assert(document.nodes.some(n => n.name === part + '.' + side), `fold: ${part}.${side} missing`);
        locomotionFeet.push('FrontFoot.' + side, 'RearFoot.' + side);
      }
    }
    if (id === 'dustling' && report.rawSourceSHA256) {
      assert.equal(document.images?.length, 3, 'dustling: textured shell, normal and roughness required');
      assert(document.meshes[0].primitives.every(p => p.attributes.TEXCOORD_0 != null && p.attributes.TEXCOORD_1 == null),
        'dustling: one unambiguous shell UV channel');
      for (const side of ['L', 'R']) {
        for (const part of ['Mandible', 'AntennaBase', 'AntennaTip'])
          assert(document.nodes.some(n => n.name === part + '.' + side), `dustling: ${part}.${side} lost`);
        for (const leg of ['Front', 'Middle', 'Rear']) {
          const name = leg + 'Tarsus.' + side;
          assert(document.nodes.some(n => n.name === name), `dustling: ${name} lost`);
          locomotionFeet.push(name);
        }
      }
    }
    if (['rykhlyak', 'gari', 'mourner'].includes(id) && report.rawSourceSHA256) {
      assert.equal(document.images?.length, 3, `${id}: albedo, normal and roughness required`);
      assert(document.meshes[0].primitives.every(p => p.attributes.TEXCOORD_0 != null && p.attributes.TEXCOORD_1 == null),
        'rykhlyak: one unambiguous UV channel');
      for (const side of ['L', 'R']) {
        assert(document.nodes.some(n => n.name === 'Ear.' + side), `rykhlyak: ear ${side} lost`);
        for (const leg of ['Front', 'Rear']) {
          const name = leg + 'Foot.' + side;
          assert(document.nodes.some(n => n.name === name), `rykhlyak: ${name} lost`);
          locomotionFeet.push(name);
        }
      }
      assert(document.nodes.some(n => n.name === 'Jaw'), 'rykhlyak: jaw lost');
    }
    const combat = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/creature-animations.json'))).species[id] || {};
    const support = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/creature-animations.json'))).supportClips?.[id] || [];
    const expectedActions = [...new Set([...actions, ...Object.values(combat).map(a => a.clip), ...support])].sort();
    assert.deepEqual(gltf.animations.map(a => a.name).sort(), expectedActions, `${id}: authored actions required`);
    const sacs = id === 'mourner' && report.rawSourceSHA256
      ? ['Throat.L', 'Throat.R'].map(name => {
        const bone = gltf.scene.getObjectByName(THREE.PropertyBinding.sanitizeNodeName(name));
        assert(bone, `${id}: ${name} missing`); return bone;
      }) : [];
    const meshes = [];
    gltf.scene.traverse(o => { if (o.isSkinnedMesh) meshes.push(o); });
    assert(meshes.length >= 1 && meshes.length <= 7, `${id}: unexpected material primitive count`);
    const mesh = meshes[0], geometry = mesh.geometry;
    const weights = geometry.getAttribute('skinWeight');
    assert(weights && mesh.skeleton.bones.length >= 12, `${id}: missing deforming rig`);
    for (let i = 0; i < weights.count; i++) {
      const sum = weights.getX(i) + weights.getY(i) + weights.getZ(i) + weights.getW(i);
      assert(Math.abs(sum - 1) < .0001, `${id}: unnormalized weights at ${i}`);
    }
    for (const attribute of Object.values(geometry.attributes))
      assert(Array.from(attribute.array).every(Number.isFinite), `${id}: non-finite geometry`);
    let changed = 0;
    const samples = {};
    const mixer = new THREE.AnimationMixer(gltf.scene);
    const vertex = new THREE.Vector3();
    for (const clip of gltf.animations) {
      assert(clip.duration > .3 && clip.tracks.length > 5, `${id}/${clip.name}: empty clip`);
      assert(clip.tracks.every(t => Array.from(t.values).every(Number.isFinite)), `${id}: invalid action`);
      const action = mixer.clipAction(clip); action.reset().play();
      let minY = Infinity, maxHeight = 0;
      const footMotion = new Map(locomotionFeet.map(name => [name, new THREE.Box3()]));
      const sacScales = sacs.map(() => new THREE.Box3());
      for (let sample = 0; sample <= 8; sample++) {
        mixer.setTime(clip.duration * sample / 8);
        gltf.scene.updateMatrixWorld(true);
        for (const [name, box] of footMotion)
          box.expandByPoint(gltf.scene.getObjectByName(THREE.PropertyBinding.sanitizeNodeName(name)).getWorldPosition(new THREE.Vector3()));
        sacs.forEach((bone, i) => sacScales[i].expandByPoint(bone.scale));
        if (['dustling', 'rykhlyak', 'gari', 'mourner', 'fold'].includes(id) && report.rawSourceSHA256 && clip.name === 'death' && sample === 7) {
          const up = new THREE.Vector3(0, 1, 0).transformDirection(gltf.scene.getObjectByName('Root').matrixWorld);
          assert(Math.abs(up.y) < .2, `${id}: death turns standing instead of falling sideways`);
        }
        const box = new THREE.Box3();
        for (const part of meshes) {
          part.skeleton.update();
          const positions = part.geometry.getAttribute('position');
          for (const index of new Set(part.geometry.index.array)) {
            vertex.fromBufferAttribute(positions, index);
            part.boneTransform(index, vertex);
            box.expandByPoint(vertex.applyMatrix4(part.matrixWorld));
          }
        }
        assert(!box.isEmpty() && box.max.y < 5 && box.min.y > -.005, `${id}/${clip.name}: broken deformation/ground ${box.min.y}..${box.max.y}`);
        minY = Math.min(minY, box.min.y); maxHeight = Math.max(maxHeight, box.max.y);
        assert(Number.isFinite(box.min.x + box.min.y + box.min.z));
      }
      if (['walk', 'run'].includes(clip.name))
        for (const [name, box] of footMotion)
          assert(box.getSize(new THREE.Vector3()).length() > .02, `${id}/${clip.name}: ${name} is frozen`);
      if (clip.name === 'lure')
        sacScales.forEach(box => assert(box.getSize(new THREE.Vector3()).length() > .2,
          'mourner: vocal bags must inflate during lure'));
      if (clip.tracks.some(t => { const size = t.getValueSize(); return t.values.some((v,i) => i >= size && Math.abs(v - t.values[i % size]) > .001); })) changed++;
      samples[clip.name] = { minY: +minY.toFixed(4), maxHeight: +maxHeight.toFixed(3) };
      action.stop();
    }
    assert.equal(changed, expectedActions.length, `${id}: a frozen action`);
    rows.push({ species: id, triangles: meshes.reduce((n,m) => n + m.geometry.index.count / 3, 0), joints: mesh.skeleton.bones.length, materialPrimitives: meshes.length, bytes: bytes.length, samples });
    gltf.scene.traverse(o => { if(o.geometry) o.geometry.dispose(); });
  }
  console.log('Kromka creature models PASS: ' + JSON.stringify(rows));
}
main().catch(e => { console.error(e.stack); process.exitCode = 1; });
