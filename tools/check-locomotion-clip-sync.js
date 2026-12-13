'use strict';
// Синхронизация клипов локомоции с рантаймом.
//
// Рантайм Unity подгоняет темп клипа под скорость актёра по таблице
// «натуральных» скоростей (ClipNaturalSpeeds в RoaCharacterView.cs): сколько
// земли клип покрывает при единичном темпе. Если пин расходится с клипом,
// опорная стопа скользит — именно так и появлялись «глючащие ноги». Здесь
// скорость меряется прямо по GLB и сверяется с пином.
//
// Дополнительно проверяется механика: у здорового клипа ходьбы травел за цикл
// заметно больше размаха одной стопы (опорная нога метёт монотонно, а
// разворачивается в воздухе). Клип, нарисованный так, что нога разворачивается
// стоя на земле, даёт низкое отношение и гасит travel сам себя.
const assert = require('assert');
const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..');
const RUNTIME_FILE = path.join(ROOT, 'public', 'assets', 'models', 'characters', 'npc', 'npc_humanoid_animations.glb');
const CHARACTER_FILE = path.join(ROOT, 'public', 'assets', 'models', 'characters', 'base', 'character_male_medium.glb');
const UNITY_CHARACTER_SOURCE = path.join(ROOT, 'unity-client', 'Assets', 'Scripts', 'Game', 'RoaCharacterView.cs');

// Скорости, на которых рантайм реально играет эти клипы (скорость игрока 4.2,
// порог бега 3.4, присед 0.62 от базовой, шаг в приседе — до 1.6, боковой шаг —
// до 1.0, приставной — до 3.2). Темп = скорость / натуральная. axis — ось хода
// клипа: z вперёд, x влево (боковой шаг).
const CLIP_USAGE = {
  walk: { speed: 2.0, direction: 1 },
  run: { speed: 4.2, direction: 1 },
  walk_back: { speed: 1.3, direction: -1 },
  run_back: { speed: 3.8, direction: -1 },
  crouch_walk: { speed: 1.2, direction: 1 },
  crouch_walk_back: { speed: 1.0, direction: -1 },
  crouch_run: { speed: 3.0, direction: 1 },
  crouch_run_back: { speed: 2.6, direction: -1 },
  strafe_left: { speed: 0.8, direction: 1, axis: 'x' },
  strafe_right: { speed: 0.8, direction: -1, axis: 'x' },
  strafe_run_left: { speed: 2.0, direction: 1, axis: 'x', flight: true },
  strafe_run_right: { speed: 2.0, direction: -1, axis: 'x', flight: true }
};
const MAX_PIN_ERROR = 0.12;      // допуск пина к замеру
const MAX_TEMPO = 1.8;           // темп выше — клип выглядит суетливым
const MIN_TEMPO = 0.55;
const MIN_TRAVEL_RATIO = 1.25;   // травел за цикл / размах одной стопы
const MAX_LOOP_GAP = 0.006;      // замкнутость петли, м
const FAST_PHASE_OFFSET = -1 / 6;  // run/crouch опережают walk по контакту стоп
const MAX_PHASE_HEIGHT_RMS = 0.10;
const MAX_PHASE_STANCE_MISMATCH = 0.15;

function readPins(source) {
  const start = source.indexOf('ClipNaturalSpeeds =');
  const end = source.indexOf('};', start);
  assert(start >= 0 && end > start, 'RoaCharacterView: не найдена таблица ClipNaturalSpeeds');
  const pins = {};
  for (const row of source.slice(start, end).matchAll(/\{\s*"(\w+)",\s*([0-9.]+)f\s*\}/g)) pins[row[1]] = Number(row[2]);
  return pins;
}

async function main() {
  global.ProgressEvent = global.ProgressEvent || class ProgressEvent {};
  global.self = global.self || global;
  global.createImageBitmap = global.createImageBitmap || (async () => ({ width: 1, height: 1, close() {} }));
  const THREE = await import('three');
  const { GLTFLoader } = await import('three/examples/jsm/loaders/GLTFLoader.js');
  const loader = new GLTFLoader();
  const load = (file) => {
    const data = fs.readFileSync(file);
    const buffer = data.buffer.slice(data.byteOffset, data.byteOffset + data.byteLength);
    return new Promise((resolve, reject) => loader.parse(buffer, '', resolve, reject));
  };

  const unityCharacterSource = fs.readFileSync(UNITY_CHARACTER_SOURCE, 'utf8');
  const pins = readPins(unityCharacterSource);
  assert(
    unityCharacterSource.includes('FastGaitPhaseOffset = -1f / 6f')
      && unityCharacterSource.includes('SyncedLocomotionPhase(previous, clip')
      && unityCharacterSource.includes('LocomotionPhaseOffset(nextClip)')
      && unityCharacterSource.includes('- LocomotionPhaseOffset(previousClip)'),
    'Unity runtime no longer compensates the measured slow/fast gait phase offset'
  );
  const character = await load(CHARACTER_FILE);
  const donor = await load(RUNTIME_FILE);
  // RoaCharacterView replaces the body's embedded clips with the shared library.
  const clips = new Map(donor.animations.map(clip => [clip.name, clip]));

  const root = character.scene;
  const mixer = new THREE.AnimationMixer(root);
  const footL = root.getObjectByName('foot_l');
  const footR = root.getObjectByName('foot_r');
  const pelvis = root.getObjectByName('pelvis');
  assert(footL && footR && pelvis, 'в базовой модели нет костей стоп или таза');

  const reported = [];
  const phaseProfiles = new Map();
  for (const [name, usage] of Object.entries(CLIP_USAGE)) {
    const clip = clips.get(name);
    assert(clip, `клип локомоции отсутствует: ${name}`);
    assert(pins[name] !== undefined, `RoaCharacterView: нет пина натуральной скорости для ${name}`);

    mixer.stopAllAction();
    const action = mixer.clipAction(clip, root);
    // A looping mixer wraps t=duration to frame zero and hides broken seams.
    action.setLoop(THREE.LoopOnce, 1);
    action.clampWhenFinished = true;
    action.reset();
    action.play();

    const N = 240;
    const samples = [];
    const legs = ['thigh_l', 'calf_l', 'thigh_r', 'calf_r'].map(bone => root.getObjectByName(bone));
    const first = [];
    const last = [];
    for (let i = 0; i <= N; i++) {
      mixer.setTime(clip.duration * i / N);
      root.updateMatrixWorld(true);
      for (const [index, bone] of legs.entries()) {
        if (i === 0) first[index] = bone.quaternion.clone();
        if (i > 0) {
          const angle = last[index].angleTo(bone.quaternion) * 180 / Math.PI;
          assert(angle < 6, `${name}/${bone.name}: jump of ${angle.toFixed(2)}° at ${i}/${N}`);
        }
        last[index] = bone.quaternion.clone();
        if (i === N) assert(first[index].angleTo(last[index]) < 0.005,
          `${name}/${bone.name}: leg rotation discontinuity at loop boundary`);
      }
      samples.push({
        l: footL.getWorldPosition(new THREE.Vector3()),
        r: footR.getWorldPosition(new THREE.Vector3()),
        p: pelvis.getWorldPosition(new THREE.Vector3())
      });
    }

    phaseProfiles.set(name, samples.map(sample => sample.l.y - sample.r.y));

    // Травел: перемещение опорной стопы (той, что ниже) назад по оси хода.
    const axis = usage.axis || 'z';
    // У приставного шага (flight) обе стопы подолгу в воздухе: ход считается
    // только пока нижняя стопа у земли, и делится на это же время.
    const floor = Math.min(...samples.map(sample => Math.min(sample.l.y, sample.r.y)));
    let travel = 0;
    let grounded = 0;
    for (let i = 1; i <= N; i++) {
      const prev = samples[i - 1];
      const cur = samples[i];
      const side = (prev.l.y + cur.l.y) <= (prev.r.y + cur.r.y) ? 'l' : 'r';
      if (usage.flight && Math.min(prev[side].y, cur[side].y) > floor + 0.03) continue;
      travel += -(cur[side][axis] - prev[side][axis]);
      grounded += clip.duration / N;
    }
    const measured = travel / (usage.flight ? grounded : clip.duration);
    const pin = pins[name];

    let sweep = 0;
    for (const side of ['l', 'r']) {
      let min = Infinity;
      let max = -Infinity;
      for (const sample of samples) {
        const z = sample[side][axis] - sample.p[axis];
        min = Math.min(min, z);
        max = Math.max(max, z);
      }
      sweep = Math.max(sweep, max - min);
    }
    const loopGap = Math.max(
      samples[0].l.distanceTo(samples[N].l),
      samples[0].r.distanceTo(samples[N].r)
    );

    // Направление: клипы заднего хода обязаны ехать назад.
    assert(
      Math.sign(measured) === usage.direction,
      `${name}: клип едет не в ту сторону (замер ${measured.toFixed(2)} м/с, ожидалось направление ${usage.direction})`
    );
    const magnitude = Math.abs(measured);
    const pinError = Math.abs(magnitude - pin) / pin;
    assert(
      pinError <= MAX_PIN_ERROR,
      `${name}: пин натуральной скорости ${pin} расходится с клипом ${magnitude.toFixed(2)} м/с `
      + `на ${(pinError * 100).toFixed(0)}% — stride-sync даст скольжение стоп`
    );
    const tempo = usage.speed / pin;
    assert(
      tempo >= MIN_TEMPO && tempo <= MAX_TEMPO,
      `${name}: рантайм играет клип с темпом ${tempo.toFixed(2)} на скорости ${usage.speed} м/с `
      + `(допустимо ${MIN_TEMPO}..${MAX_TEMPO})`
    );
    const travelRatio = Math.abs(travel) / sweep;
    assert(
      travelRatio >= MIN_TRAVEL_RATIO,
      `${name}: травел за цикл (${Math.abs(travel).toFixed(2)} м) слишком мал против размаха стопы `
      + `(${sweep.toFixed(2)} м) — опорная нога разворачивается, стоя на земле`
    );
    assert(
      loopGap <= MAX_LOOP_GAP,
      `${name}: петля не замкнута, разрыв ${(loopGap * 1000).toFixed(1)} мм`
    );
    reported.push(`${name} ${magnitude.toFixed(2)}м/с темп ${tempo.toFixed(2)}`);
  }

  const phaseReports = [];
  // Сдвиг фазы пары — как в рантайме (LocomotionPhaseOffset): быстрые клипы UAL
  // опережают шаг на 1/6 цикла; укороченный ход назад идёт с шагом назад в фазе.
  for (const [slow, fast, pairOffset] of [
    ['walk', 'run', FAST_PHASE_OFFSET],
    ['walk', 'crouch_run', FAST_PHASE_OFFSET],
    ['walk_back', 'run_back', 0],
    ['walk_back', 'crouch_run_back', FAST_PHASE_OFFSET]
  ]) {
    const source = phaseProfiles.get(slow);
    const target = phaseProfiles.get(fast);
    assert(source?.length === target?.length && source.length > 0,
      `${slow}/${fast}: нет профиля высоты стоп`);
    const count = source.length;
    const offsetSteps = Math.round(pairOffset * count);
    let wrong = 0;
    let corrected = 0;
    let wrongSquare = 0;
    let correctedSquare = 0;
    for (let i = 0; i < count; i += 1) {
      const shifted = (i + offsetSteps + count) % count;
      const wrongDelta = source[i] - target[i];
      const correctedDelta = source[i] - target[shifted];
      wrongSquare += wrongDelta * wrongDelta;
      correctedSquare += correctedDelta * correctedDelta;
      if ((source[i] <= 0) !== (target[i] <= 0)) wrong += 1;
      if ((source[i] <= 0) !== (target[shifted] <= 0)) corrected += 1;
    }
    wrong /= count;
    corrected /= count;
    const wrongRms = Math.sqrt(wrongSquare / count);
    const correctedRms = Math.sqrt(correctedSquare / count);
    const stanceReliable = fast === 'crouch_run_back'
      || corrected <= MAX_PHASE_STANCE_MISMATCH;
    assert(
      correctedRms <= MAX_PHASE_HEIGHT_RMS
        && (pairOffset === 0 || correctedRms + 0.03 <= wrongRms)
        && stanceReliable,
      `${slow}->${fast}: сдвиг -1/6 не выровнял контактную фазу `
        + `(RMS ${wrongRms.toFixed(3)}→${correctedRms.toFixed(3)} м, `
        + `опора ${(wrong * 100).toFixed(0)}→${(corrected * 100).toFixed(0)}%)`
    );
    phaseReports.push(`${slow}/${fast} RMS ${wrongRms.toFixed(3)}→${correctedRms.toFixed(3)}м`);
  }

  console.log(`Locomotion clip sync OK: ${reported.join(', ')}; gait phase mismatch ${phaseReports.join(', ')}`);
}

main().catch(error => {
  console.error(error.message || error);
  process.exit(1);
});
