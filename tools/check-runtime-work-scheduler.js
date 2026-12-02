'use strict';
const assert=require('node:assert/strict');
const {RuntimeWorkScheduler}=require('../src/server/runtime-work-scheduler');
const {createCooperativeTicker}=require('../src/server/cooperative-ticker');
(async()=>{
  let time=0;const wakes=[],events=[],errors=[];
  const scheduler=new RuntimeWorkScheduler({now:()=>time,defer:fn=>{wakes.push(fn);return fn;},onError:e=>errors.push(e.message)});
  scheduler.enqueue(()=>events.push('later'),{deadline:100});
  scheduler.enqueue(()=>events.push('movement'),{deadline:20});
  assert.equal(wakes.length,1,'Each job created a separate event-loop wake');
  wakes.shift()();assert.deepEqual(events,['movement']);
  wakes.shift()();assert.deepEqual(events,['movement','later']);
  time=100;
  scheduler.enqueue(()=>{events.push('AI');scheduler.enqueue(()=>events.push('AI-resume'),{deadline:1});},{deadline:1});
  scheduler.enqueue(()=>events.push('overdue-movement'),{deadline:20});
  while(wakes.length)wakes.shift()();
  assert.deepEqual(events.slice(-3),['AI','overdue-movement','AI-resume'],'An overdue sweep monopolized the queue');
  const cancelled=scheduler.enqueue(()=>events.push('cancelled'));scheduler.cancel(cancelled);
  scheduler.enqueue(()=>{throw new Error('injected');});scheduler.enqueue(()=>events.push('recovered'));
  while(wakes.length)wakes.shift()();assert(!events.includes('cancelled'));assert.deepEqual(errors,['injected']);
  let timer,running=0,max=0;
  const tick=createCooperativeTicker({intervalMs:50,workScheduler:scheduler,now:()=>time,
    schedule:fn=>{timer=fn;return 1;},cancel:()=>{},run:async sweep=>{
      running++;max=Math.max(max,running);
      for(let i=0;i<4;i++){if(sweep.due())await sweep.pause();events.push('actor-'+i);time+=2;}running--;
    }});
  timer();timer();assert.equal(tick.metrics().coalesced,1);assert.equal(running,0,'Timer bypassed shared scheduler');
  while(wakes.length){wakes.shift()();await Promise.resolve();}
  await Promise.resolve();assert.equal(max,1);assert.equal(tick.metrics().completed,1);
  timer();tick.close();while(wakes.length){wakes.shift()();await Promise.resolve();}
  assert.equal(tick.metrics().completed,1,'Closed ticker ran its queued start');
  assert.equal(scheduler.metrics().queued,0);
  let streamTime=0,aiAt=null;const streamWake=[];
  const fair=new RuntimeWorkScheduler({now:()=>streamTime,defer:fn=>{streamWake.push(fn);return fn;}});
  fair.enqueue(()=>{aiAt=streamTime;},{deadline:200});
  const movement=()=>{streamTime+=2;if(aiAt===null)fair.enqueue(movement,{deadline:streamTime+20});};
  fair.enqueue(movement,{deadline:20});
  for(let i=0;i<12&&aiAt===null;i++)streamWake.shift()();
  assert(aiAt!==null&&aiAt<=12,'A continuous movement stream starved queued AI');
  console.log('Runtime scheduler PASS: shared wake, deadlines, overdue fairness, cancellation, failure recovery and real cooperative-ticker integration without overlapping sweeps.');
})().catch(e=>{console.error(e);process.exitCode=1;});
