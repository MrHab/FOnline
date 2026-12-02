'use strict';
const {circleBlockerPenalty}=require('./location-collision');
const {buildStaticCollisionSpatialIndex,queryStaticCollisionSpatialIndex}=require('./static-collision-spatial-index');
// Full step is clear; axis candidates were deliberately not calculated.
const FULL_STEP_ONLY=4096;
function roomGeometry(locationId,blockers){
  let index=null;try{index=buildStaticCollisionSpatialIndex(blockers,{cellSize:8});}catch{}
  return{locationId,blockers,index};
}
function penalty(room,x,z,radius){
  const reach=Math.max(.01,Math.max(0,Number(radius||0)));
  let blockers=room.blockers;
  if(room.index)try{blockers=queryStaticCollisionSpatialIndex(room.index,x-reach,z-reach,x+reach,z+reach);}catch{}
  let result=0;
  for(const blocker of blockers)result=Math.max(result,circleBlockerPenalty(x,z,radius,blocker));
  return result;
}
// Four failure bits per candidate: water crossing, wet endpoint, uphill,
// static collision. No actor state, rewards, clocks or target selection here.
function geometryMask(terrain,room,fromX,fromZ,toX,toZ,radius,deferClearAxes=false){
  let result=0,currentPenalty;
  for(let candidate=0;candidate<3;candidate++){
    const x=candidate===2?fromX:toX,z=candidate===1?fromZ:toZ;
    let bits=0;
    if(terrain.crossesWater(room.locationId,fromX,fromZ,x,z,radius))bits|=1;
    if(terrain.isWaterAt(room.locationId,x,z,radius))bits|=2;
    if(terrain.steepUphill(room.locationId,fromX,fromZ,x,z,radius))bits|=4;
    const next=penalty(room,x,z,radius);
    if(!(next<=.001)){
      currentPenalty??=penalty(room,fromX,fromZ,radius);
      if(!(currentPenalty>.001&&next<currentPenalty-.0005))bits|=8;
    }
    result|=bits<<(candidate*4);
    if(candidate===0&&bits===0&&deferClearAxes)return FULL_STEP_ONLY;
  }
  return result;
}
module.exports={roomGeometry,geometryMask,FULL_STEP_ONLY};
