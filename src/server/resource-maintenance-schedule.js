'use strict';
// Live server stores expose structural changes; field-changing gameplay paths
// call touch through updateResourceTile/emitResourceUpdate. Plain Map fixtures
// and external callers retain the uncached maintenance path.
class ResourceMap extends Map {
  constructor(entries){super(entries);this.revision=0;}
  touch(){this.revision=(this.revision||0)+1;}
  set(id,value){super.set(id,value);this.touch();return this;}
  delete(id){const removed=super.delete(id);if(removed)this.touch();return removed;}
  clear(){if(this.size){super.clear();this.touch();}}
}
class ResourceMaintenanceSchedule {
  constructor(){this.rows=new WeakMap();this.respawns=new WeakMap();this.stats={runs:0,reused:0,respawnRuns:0,respawnSkipped:0};}
  maintain(room,loc,tier,worldRevision,run){
    const resources=room.resources;
    if(!(resources instanceof ResourceMap))return run();
    const old=this.rows.get(room);
    if(old&&old.resources===resources&&old.revision===resources.revision&&old.map===room.map
      &&old.loc===loc&&old.version===loc.version&&old.objects===loc.objects&&old.seed===loc.seed
      &&old.environment===room.environmentVersion&&old.tier===tier&&old.worldRevision===worldRevision){this.stats.reused++;return false;}
    this.stats.runs++;
    const changed=run();
    if(changed)resources.touch();
    this.rows.set(room,{resources,revision:resources.revision,map:room.map,loc,version:loc.version,
      objects:loc.objects,seed:loc.seed,environment:room.environmentVersion,tier,worldRevision});
    return changed;
  }
  respawnDue(room,now){
    if(!(room.resources instanceof ResourceMap))return true;
    const row=this.respawns.get(room);
    const due=!row||row.resources!==room.resources||row.revision!==room.resources.revision||now>=row.nextAt;
    if(due)this.stats.respawnRuns++;else this.stats.respawnSkipped++;return due;
  }
  recordRespawns(room){
    if(!(room.resources instanceof ResourceMap))return;
    let nextAt=Infinity;
    for(const r of room.resources.values()) {
      const at=r?.carcass?Number(r.expiresAt||0)
        :r&&Number(r.maxHp||0)>0&&!(Number(r.hp||0)>0)?Number(r.respawnAt||0):Infinity;
      if(Number.isFinite(at))nextAt=Math.min(nextAt,at);
    }
    this.respawns.set(room,{resources:room.resources,revision:room.resources.revision,nextAt});
  }
  metrics(){return {...this.stats};}
}
module.exports={ResourceMap,ResourceMaintenanceSchedule};
