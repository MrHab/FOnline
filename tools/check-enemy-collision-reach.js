'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const colliders = require('../src/server/model-colliders');
const facing = require('../src/server/actor-facing');
const { circleBlockerPenalty } = require('../src/server/location-collision');
const { buildRoomActorSpatialIndex, queryRoomActorSpatialIndex } = require('../src/server/room-actor-spatial-index');
const source = fs.readFileSync(require.resolve('../server'), 'utf8');
const catalog = colliders.loadModelColliderCatalog(require('node:path').resolve(__dirname,
  '../public/assets/models/wasteland/model-colliders.json'));

function production(name) {
  const at = source.indexOf('\nfunction ' + name + '(');
  assert(at >= 0, name);
  return source.slice(at + 1, source.indexOf('\n}', at) + 2);
}
function createRuntime() {
  const counts = { projections: 0 };
  const c = vm.createContext({ Math, Number, Object, ENEMY_BODY_RADIUS_CACHE: new WeakMap(),
    ENEMY_MOVEMENT_BLOCKERS_CACHE: new WeakMap(), SERVER_MODEL_COLLIDERS: catalog,
    serverEnemyModelKeyForIdentity: e => e?.modelKey || '', serverModelFileForRef: ref => ref,
    modelColliderRadius: colliders.modelColliderRadius,
    transformedModelBlockers: (...args) => { counts.projections++; return colliders.transformedModelBlockers(...args); },
    resolveActorFacingIntent: facing.actorFacingIntent, resolveActorFacingYaw: facing.actorFacingYaw });
  for (const name of ['enemyBodyRadius', 'enemyMovementCollisionRotation', 'enemyMovementCollisionBlockers', 'enemyCollisionReach'])
    vm.runInContext(production(name), c);
  c.counts = counts; return c;
}
function referenceReach(c, enemy) {
  const x = Number(enemy?.x || 0), z = Number(enemy?.z || 0);
  let reach = c.enemyBodyRadius(enemy);
  for (const b of c.enemyMovementCollisionBlockers(enemy)) reach = Math.max(reach,
    Math.hypot(Number(b.x || 0) - x, Number(b.z || 0) - z)
      + Math.hypot(Math.max(0, Number(b.halfX || 0)), Math.max(0, Number(b.halfZ || 0))));
  return reach;
}
function run() {
  const c = createRuntime(); let comparisons = 0, narrowComparisons = 0;
  const models = Object.keys(catalog);
  for (const modelKey of [...models, '', 'missing.glb']) for (const scale of [-2, .01, .5, 1, 3]) {
    const actor = { id: 'actor', modelKey, scale, x: 0, z: 0, vx: 0, vz: 1, hp: 100 };
    for (const [x, z] of [[0, 0], [-.001, 8], [160, -160], [1e8, -1e8], [1e14, -1e14]])
      for (let angle = 0; angle < 8; angle++) {
        Object.assign(actor, { x, z, vx: Math.sin(angle * .79), vz: Math.cos(angle * .79) });
        const previous = { ...actor }, old = referenceReach(c, previous), actual = c.enemyCollisionReach(actor);
        assert(actual >= old, `${modelKey}/${scale}/${x}/${angle}: broad phase shrank ${old} -> ${actual}`);
        assert.equal(actor.facingY, previous.facingY, 'reach calculation changed facing');
        const index = buildRoomActorSpatialIndex([actor]);
        // Probe actual oriented collider centres, faces and corners: an exact
        // nonzero penalty must never disappear from the conservative query.
        for (const b of c.enemyMovementCollisionBlockers(actor)) for (const t of [0, .5, 1]) {
          const px = b.x + b.halfX * t, pz = b.z + b.halfZ * t;
          if (circleBlockerPenalty(px, pz, .48, b) > 0)
            assert(queryRoomActorSpatialIndex(index, px, pz, actual + .48).includes(actor));
          narrowComparisons++;
        }
        comparisons++;
      }
  }
  const actor = { id: 'changing', modelKey: models[0], scale: 1, x: 0, z: 0, vx: 1, vz: 0 };
  c.enemyCollisionReach(actor); const warmed = c.counts.projections;
  for (let i = 0; i < 100; i++) { actor.x = i; actor.vx = Math.cos(i); actor.vz = Math.sin(i); c.enemyCollisionReach(actor); }
  assert.equal(c.counts.projections, warmed, 'moving/turning rebuilt the broad-phase collider');
  for (const mutate of [e => e.modelKey = models[1], e => e.scale = 3,
    e => e.scale = -.5, e => e.modelKey = 'missing.glb']) {
    mutate(actor); assert(c.enemyCollisionReach(actor) >= referenceReach(c, { ...actor }));
  }
  const at = { ...actor, modelKey: models[0], scale: 1, x: 9, z: -9 };
  c.enemyCollisionReach(at); const a = c.enemyMovementCollisionBlockers(at).map(b => ({ ...b }));
  at.x += 4; at.vx = -1; const b = c.enemyMovementCollisionBlockers(at);
  assert.notDeepEqual(JSON.parse(JSON.stringify(b)), a, 'exact narrow phase reused an obsolete position/yaw');
  for (const x of [Infinity, -Infinity]) {
    const invalid = { ...at, x }; assert.equal(c.enemyCollisionReach(invalid), referenceReach(c, { ...invalid }));
  }
  console.log(`Enemy collision reach PASS: ${comparisons} conservative envelopes, ${narrowComparisons} actual collider probes; all ${models.length} authored models, positions/yaw/scale, facing, invalidation and live narrow phase.`);
}
if (require.main === module) run();
module.exports = { createRuntime, referenceReach, models: Object.keys(catalog) };
