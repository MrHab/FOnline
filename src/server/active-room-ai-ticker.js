'use strict';
const { createCooperativeTicker } = require('./cooperative-ticker');
const { PeriodicActorPhases } = require('./periodic-actor-phases');

// Every occupied room retains its own AI cadence. Work yields between complete
// room updates; the number of other active locations is not a global pass cap.
function createActiveRoomAiTicker({ rooms, isLive, run, intervalMs=200, maxDt=.25, floorDt=.05,
  clock=Date.now, onError=console.error, tickerOptions={} }) {
  const phases=new PeriodicActorPhases(intervalMs), counters=new WeakMap();
  const active=room=>{for(const id of room.sockets || [])if(isLive(id))return true;return false;};
  const ticker=createCooperativeTicker({ deadlineMs:intervalMs,...tickerOptions, intervalMs:Math.min(50,intervalMs), onError,
    run:async sweep=>{
      for(const room of rooms.values()) {
        if(sweep.due())await sweep.pause();
        if(rooms.get(room.id)!==room)continue;
        let state=counters.get(room);
        if(!active(room)){if(state)state.paused=true;continue;}
        const now=clock();
        if(!phases.due(room,now))continue;
        const previous=Number(room.lastActiveEnemyAiTickAt || now-intervalMs);
        const dt=Math.min(maxDt,Math.max(floorDt,(now-previous)/1000));
        room.lastActiveEnemyAiTickAt=now;
        const result=run(room,dt,now);
        if(result&&typeof result.then==='function')throw new TypeError('Room AI updates must finish synchronously');
        if(!state){state={updates:0,lastAt:0,lastIntervalMs:0,paused:true};counters.set(room,state);}
        state.lastIntervalMs=state.paused?0:now-state.lastAt;
        state.updates++;state.lastAt=now;state.paused=false;
      }
    }
  });
  return { tick:ticker.tick, close:ticker.close, metrics({includeRooms=false}={}) {
    const now=clock();let activeRooms=0,updates=0,minUpdates=Infinity,oldestUpdateAgeMs=0,maxLastIntervalMs=0;
    const details=includeRooms?[]:null;
    for(const room of rooms.values())if(active(room)) {
      activeRooms++;const state=counters.get(room),count=state?.updates||0;
      updates+=count;minUpdates=Math.min(minUpdates,count);
      if(state?.lastAt)oldestUpdateAgeMs=Math.max(oldestUpdateAgeMs,now-state.lastAt);
      maxLastIntervalMs=Math.max(maxLastIntervalMs,state?.lastIntervalMs||0);
      if(details)details.push({roomId:room.id,updates:count,lastAt:state?.lastAt||0});
    }
    return {...ticker.metrics(),intervalMs,activeRooms,updates,minUpdates:activeRooms?minUpdates:0,oldestUpdateAgeMs,maxLastIntervalMs,
      ...(details?{rooms:details}:{})};
  }};
}
module.exports={createActiveRoomAiTicker};
