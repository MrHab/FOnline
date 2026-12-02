'use strict';
const assert=require('node:assert/strict');
const {roundMovement}=require('../src/server/movement-rounding');
let checked=0,seed=17;const random=()=>((seed=(Math.imul(seed,1664525)+1013904223)>>>0)/4294967296);
function check(value,digits) {
  const expected=Number(value.toFixed(digits)),actual=roundMovement(value,digits);
  assert(Object.is(actual,expected),`${value} / ${digits}: ${actual} differs from ${expected}`);checked++;
}
const data=new DataView(new ArrayBuffer(8));
for(const digits of [3,4]) {
  for(const value of [0,-0,NaN,Infinity,-Infinity,Number.MIN_VALUE,-Number.MIN_VALUE,Number.MAX_VALUE,
    1.005,-1.005,1.0625,-1.0625,1e21,-1e21,Number.MAX_SAFE_INTEGER,1e-20,-1e-20])check(value,digits);
  const factor=10**digits;
  for(let n=-10000;n<10000;n++) {
    const tie=(n+.5)/factor;
    check(tie,digits);check(tie-Number.EPSILON*Math.max(1,Math.abs(tie)),digits);
    check(tie+Number.EPSILON*Math.max(1,Math.abs(tie)),digits);
  }
  for(let i=0;i<150000;i++) {
    // Game-scale values and unrestricted IEEE-754 bit patterns, including
    // signed zero, denormals and magnitudes beyond fixed decimal formatting.
    check((random()-.5)*20000,digits);
    data.setUint32(0,random()*4294967296,true);data.setUint32(4,random()*4294967296,true);
    check(data.getFloat64(0,true),digits);
  }
}
console.log(`Movement rounding PASS: ${checked} exact decimal-oracle comparisons, ties, adjacent doubles, signs, denormals and large values.`);
