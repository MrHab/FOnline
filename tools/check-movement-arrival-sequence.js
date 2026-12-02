'use strict';
const assert = require('node:assert/strict');
const { SPAN, MAX_BASE, initial, advance, accepts } = require('../src/server/movement-arrival-sequence');
const { SharedMovementMailbox, compactMovement } = require('../src/server/shared-movement-mailbox');
const binary = require('../src/server/player-frame-binary');
const p = { movementSequenceVersion: 1, movementSequenceBase: initial(1) };
const packet = seq => ({seq,x:1,z:2,vx:0,vz:0,angle:0,moving:false,crouching:false,turning:false});
assert.equal(initial(0), 0);
assert.equal(accepts({}, 1), true);
assert.equal(advance({}), 0);
for (const seq of [0, SPAN, SPAN-1, SPAN*2, NaN, Infinity, SPAN+.5]) assert.equal(accepts(p,seq),false);
assert.equal(accepts(p,SPAN+1),true);
const delayed=SPAN+10000;
assert.equal(accepts(p,delayed),true);
advance(p);
assert.equal(accepts(p,delayed),false);
assert.equal(accepts(p,p.movementSequenceBase+1),true);
assert.equal(p.lastAcceptedMovementSeq,p.movementSequenceBase);
assert.equal(p.movementSeq,p.movementSequenceBase);
// The existing compact worker path must preserve the full sequence exactly.
const mailbox=new SharedMovementMailbox(1);
for(const seq of [p.movementSequenceBase+1,MAX_BASE+SPAN-1]){
  const data=packet(seq);assert.equal(compactMovement(data),true);
  mailbox.write(0,1,1,seq,data);
  assert.deepEqual(mailbox.read(0,1,1).data,data);
  const row=[1,seq,1,2,0,0,0,0];
  assert.deepEqual(binary.decodeRows(binary.encodeRows([row],id=>id)),[row]);
}
const last={movementSequenceVersion:1,movementSequenceBase:MAX_BASE};
assert.equal(accepts(last,Number.MAX_SAFE_INTEGER),true);
assert.throws(()=>advance(last),RangeError);
assert.equal(last.movementSequenceBase,MAX_BASE);
console.log('Movement arrival sequence PASS: delayed/future/missing sequences rejected, current accepted, compact mailbox exact up to max safe integer, legacy preserved.');
