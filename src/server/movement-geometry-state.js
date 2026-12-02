'use strict';
// One writer per table. A seqlock gives the other thread a coherent private
// snapshot; a paused or failed writer is always a cache miss, never a wait.
// Context a..g: fromX, fromZ, radius, acceptedSeq, requestedX, requestedZ, requestedSeq.
// Result a..g: fromX, fromZ, toX, toZ, radius, requestedSeq, candidate failure mask.
const CONTROL = 3, VALUES = 7;
class MovementGeometryState {
  constructor(capacity, buffers) {
    if(!Number.isInteger(capacity)||capacity<1||capacity>65536)throw new RangeError('Invalid geometry state capacity');
    this.capacity = capacity;
    this.control = new Int32Array(buffers?.control || new SharedArrayBuffer(capacity * CONTROL * 4));
    this.values = new Float64Array(buffers?.values || new SharedArrayBuffer(capacity * VALUES * 8));
    if (this.control.length !== capacity * CONTROL || this.values.length !== capacity * VALUES)
      throw new RangeError('Invalid geometry state capacity');
  }
  buffers() { return { control: this.control.buffer, values: this.values.buffer }; }
  write(slot, generation, token, a, b, c, d, e, f, g) {
    const at = slot * CONTROL, v = slot * VALUES;
    Atomics.add(this.control, at, 1);
    this.values[v] = a; this.values[v+1] = b; this.values[v+2] = c; this.values[v+3] = d;
    this.values[v+4] = e; this.values[v+5] = f; this.values[v+6] = g;
    Atomics.store(this.control, at+1, generation); Atomics.store(this.control, at+2, token);
    Atomics.add(this.control, at, 1);
  }
  read(slot) {
    const at = slot * CONTROL, v = slot * VALUES;
    for (let attempt=0; attempt<3; attempt++) {
      const stamp=Atomics.load(this.control,at); if(stamp&1)continue;
      const generation=Atomics.load(this.control,at+1),token=Atomics.load(this.control,at+2);
      const a=this.values[v],b=this.values[v+1],c=this.values[v+2],d=this.values[v+3],
        e=this.values[v+4],f=this.values[v+5],g=this.values[v+6];
      if(Atomics.load(this.control,at)===stamp)return {generation,token,a,b,c,d,e,f,g};
    }
    return null;
  }
}
module.exports={MovementGeometryState};
