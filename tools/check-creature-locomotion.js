'use strict';
// Measure the shipped, in-place gaits. --write refreshes both presentation catalogs.
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const assert = require('assert/strict');
const ROOT = path.resolve(__dirname, '..');
const files = ['data/kromka/creature-locomotion.json', 'unity-client/Assets/Resources/RealmOfAshes/CreatureLocomotion.json'];
const median = values => values.slice().sort((a,b) => a-b)[Math.floor(values.length/2)];
const rounded = x => Math.round(x * 1e6) / 1e6;

async function main() {
  global.ProgressEvent ||= class {};
  global.self ||= global;
  global.createImageBitmap ||= async () => ({width:1, height:1, close(){}});
  const THREE = await import('three');
  const {GLTFLoader} = await import('three/examples/jsm/loaders/GLTFLoader.js');
  const mutants = JSON.parse(fs.readFileSync(path.join(ROOT,'data/mutants.json'))).types;
  const replacements = JSON.parse(fs.readFileSync(path.join(ROOT,'data/kromka/lair-presentation.json'))).creatures;
  const result = {schema:'kromka.creature-locomotion.v1', units:'native metres/second at clip speed 1', species:{}};
  for (const type of mutants) {
    const url = replacements.find(r => r.modelKey === type.modelKey)?.url
      || `/assets/models/wasteland/npc_${type.id === 'rat' ? 'rat' : 'kromka_'+type.id}.glb`;
    const bytes = fs.readFileSync(path.join(ROOT,'public',url));
    const gltf = await new Promise((ok,fail) => new GLTFLoader().parse(bytes.buffer.slice(bytes.byteOffset,bytes.byteOffset+bytes.length),'',ok,fail));
    const joints = new Set();
    gltf.scene.traverse(o => { if(o.isSkinnedMesh) o.skeleton.bones.forEach(b => joints.add(b)); });
    const feet = [...joints].filter(b => type.id === 'fold' ? /Knuckles|RearFoot/.test(b.name) : /foot|tarsus/i.test(b.name));
    assert(feet.length >= 2, `${type.id}: support feet missing`);
    const mixer = new THREE.AnimationMixer(gltf.scene), profiles = {};
    const row = {model:url, sha256:crypto.createHash('sha256').update(bytes).digest('hex'), feet:feet.map(b=>b.name)};
    for (const name of ['walk','run']) {
      const clip = gltf.animations.find(c => c.name === name);
      assert(clip?.duration > .1, `${type.id}: ${name} missing`);
      mixer.stopAllAction();
      const action = mixer.clipAction(clip); action.setLoop(THREE.LoopOnce,1); action.clampWhenFinished = true; action.reset().play();
      const N=600, samples=[];
      for(let i=0;i<=N;i++) { mixer.setTime(clip.duration*i/N); gltf.scene.updateMatrixWorld(true); samples.push(feet.map(b=>b.getWorldPosition(new THREE.Vector3()))); }
      const speeds=[], heights=[];
      for(let j=0;j<feet.length;j++) {
        const ys=samples.map(s=>s[j].y), floor=Math.min(...ys), lift=Math.max(...ys)-floor;
        assert(lift > .001, `${type.id}/${name}/${feet[j].name}: foot does not lift`);
        heights.push(ys.map(y=>(y-floor)/lift));
        // Core of the planted backward stroke. Turnaround/swing samples must
        // not cancel the stride or overestimate speed from the airborne foot.
        const threshold=floor+Math.max(.003,lift*.16);
        for(let i=1;i<=N;i++) if(samples[i-1][j].y<=threshold && samples[i][j].y<=threshold) {
          const v=-(samples[i][j].z-samples[i-1][j].z)/(clip.duration/N);
          if(v>.00001) speeds.push(v);
        }
      }
      assert(speeds.length > N/5, `${type.id}/${name}: insufficient stance samples`);
      const loopGap=Math.max(...feet.map((_,j)=>samples[0][j].distanceTo(samples[N][j])));
      assert(loopGap < .006, `${type.id}/${name}: broken loop (${loopGap}m)`);
      const speed=median(speeds);
      assert(Number.isFinite(speed) && speed>.02, `${type.id}/${name}: invalid native speed`);
      row[name]={speed:rounded(speed), seconds:rounded(clip.duration), phase:0};
      profiles[name]=heights;
    }
    assert(row.run.speed>row.walk.speed, `${type.id}: run slower than walk`);
    // Align every support limb, not just the first frame of unrelated cycles.
    let best=Infinity, phase=0;
    for(let shift=0;shift<600;shift++) {
      let error=0;
      for(let j=0;j<feet.length;j++) for(let i=0;i<600;i+=3)
        error+=(profiles.walk[j][i]-profiles.run[j][(i+shift)%600])**2;
      if(error<best) {best=error;phase=shift/600;}
    }
    row.run.phase=rounded(phase>.5?phase-1:phase);
    result.species[type.id]=row;
    mixer.stopAllAction();
    gltf.scene.traverse(o=>{o.geometry?.dispose();for(const m of o.material ? (Array.isArray(o.material)?o.material:[o.material]) : []) m.dispose();});
  }
  const json=JSON.stringify(result,null,2)+'\n';
  if(process.argv.includes('--write')) for(const file of files) fs.writeFileSync(path.join(ROOT,file),json);
  else for(const file of files) assert.deepEqual(JSON.parse(fs.readFileSync(path.join(ROOT,file),'utf8')),result,`${file}: gait calibration is stale; run node tools/check-creature-locomotion.js --write`);
  console.log(JSON.stringify({status:'PASS',species:Object.entries(result.species).map(([id,r])=>({id,walk:r.walk.speed,run:r.run.speed,runPhase:r.run.phase}))},null,2));
}
main().catch(e=>{console.error(e);process.exitCode=1;});
