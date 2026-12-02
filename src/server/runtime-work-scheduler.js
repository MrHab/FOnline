'use strict';
const {performance}=require('node:perf_hooks');

// One event-loop wakeup for cooperative game work. Expired jobs rotate in
// arrival order; an overdue sweep cannot keep winning against other jobs.
class RuntimeWorkScheduler {
  constructor({now=()=>performance.now(),defer=setImmediate,cancel=clearImmediate,maxQueueWaitMs=10,onError=e=>{throw e;}}={}) {
    this.now=now;this.defer=defer;this.cancelWake=cancel;this.onError=onError;
    this.queue=[];this.wake=null;this.sequence=0;
    this.maxQueueWaitMs=maxQueueWaitMs;
    this.stats={completed:0,cancelled:0,deadlineMisses:0,maxWaitMs:0,maxSliceMs:0,executionMs:0};
  }
  enqueue(fn,{deadline=this.now()+50,label='runtime'}={}) {
    if(typeof fn!=='function'||!Number.isFinite(deadline))throw new TypeError('Invalid runtime job');
    const job={fn,deadline,label,queuedAt:this.now(),order:++this.sequence,cancelled:false};
    this.queue.push(job);this.schedule();return job;
  }
  cancel(job) {if(job&&!job.cancelled){job.cancelled=true;this.stats.cancelled++;}}
  schedule() {if(this.wake===null)this.wake=this.defer(()=>this.pump());}
  pump() {
    this.wake=null;this.queue=this.queue.filter(job=>!job.cancelled);
    if(!this.queue.length)return;
    const at=this.now(),score=job=>at-job.queuedAt>=this.maxQueueWaitMs?at:Math.max(at,job.deadline);
    let selected=0,best=score(this.queue[0]);
    for(let i=1;i<this.queue.length;i++) {
      const candidate=score(this.queue[i]);
      if(candidate<best||(candidate===best&&this.queue[i].order<this.queue[selected].order)){selected=i;best=candidate;}
    }
    const job=this.queue.splice(selected,1)[0];
    this.stats.maxWaitMs=Math.max(this.stats.maxWaitMs,at-job.queuedAt);
    if(at>job.deadline)this.stats.deadlineMisses++;
    try{job.fn();this.stats.completed++;}catch(error){this.onError(error);}
    finally{const ms=this.now()-at;this.stats.executionMs+=ms;this.stats.maxSliceMs=Math.max(this.stats.maxSliceMs,ms);
      if(this.queue.length)this.schedule();}
  }
  metrics(){return {...this.stats,queued:this.queue.filter(j=>!j.cancelled).length};}
}
const runtimeWorkScheduler=new RuntimeWorkScheduler();
module.exports={RuntimeWorkScheduler,runtimeWorkScheduler};
