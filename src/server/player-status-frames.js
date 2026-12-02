'use strict';

const frequent = new Set(['x','z','vx','vz','angle','moving','crouching','turning',
  'hp','maxHp','ap','maxAp','dead','downed','downedUntil','invisible','gathering']);

// A room's reliable presentation changes accompany absolute compact vitals.
// No delta history is required for HP/AP, and join already supplies full actors.
class PlayerStatusFrames {
  constructor() { this.signatures = new Map(); }
  build(players) {
    const next = new Map(), changed = [], rows = [];
    for (const p of players) {
      const presentation = {};
      for (const key of Object.keys(p)) if (!frequent.has(key)) presentation[key] = p[key];
      const signature = JSON.stringify(presentation);
      next.set(p.id,signature);
      if (this.signatures.get(p.id)!==signature) changed.push(p);
      rows.push([p.id,p.hp,p.maxHp,p.ap,p.maxAp,
        (p.dead?1:0)|(p.downed?2:0)|(p.invisible?4:0),p.downedUntil,p.gathering]);
    }
    this.signatures = next;
    return { changed, rows };
  }
}

module.exports = { PlayerStatusFrames };
