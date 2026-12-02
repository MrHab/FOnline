'use strict';
class MovementBatchContext {
  constructor(){this.entries=null;this.stats={prepared:0,reused:0,invalidated:0};}
  begin(){this.end();this.entries=new Map();}
  attach(room,prepare){
    if(!this.entries)return null;
    let entry=this.entries.get(room);
    if(!entry){
      let row=null;
      entry={read:()=>{
        if(row&&row.valid()){this.stats.reused++;return row.value;}
        if(row)this.stats.invalidated++;row=prepare();this.stats.prepared++;return row.value;
      }};
      this.entries.set(room,entry);room.movementContext=entry;
    }
    return entry.read();
  }
  end(){if(this.entries)for(const [room,entry]of this.entries)if(room.movementContext===entry)delete room.movementContext;
    this.entries=null;}
  metrics(){return {...this.stats};}
}
module.exports={MovementBatchContext};
