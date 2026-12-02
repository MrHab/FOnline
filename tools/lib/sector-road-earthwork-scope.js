'use strict';
const assert=require('node:assert/strict');
const surface=require('../../src/server/sector-surface');
const deckShape=b=>({id:b.id,type:b.type,style:b.style,a:b.a,b:b.b,points:b.points,halfWidth:b.halfWidth,height:b.height});
function attachEarthworkScope(profile,road,binding,corridor){
 const scope=binding.earthworkScope;if(scope===undefined)return corridor;
 const {digest}=require('./sector-authored-road-bypass');
 assert.equal(scope.schema,'roa.roadEarthworkScope.v1');assert.equal(scope.kind,'soil-prefix-before-typed-deck');
 assert.equal(scope.zone,profile.zoneId);assert.equal(scope.road,road.id);
 assert.equal(scope.functionalControlSHA256,digest(binding.controlProfile),'Functional road controls changed');
 const end=scope.lastEarthworkControlIndex,points=corridor.points;assert(Number.isInteger(end)&&end>0&&end<points.length-1,'Earthwork scope needs a real omitted deck suffix');
 const deck=profile.bridges?.find(b=>b.id===scope.deckId);assert(deck&&deck.style!=='railViaduct','Omitted road needs its actual automobile deck');
 assert.equal(scope.deckSHA256,digest(deckShape(deck)),'Earthwork scope structural deck changed');assert(['a','b'].includes(scope.deckEnd));
 const path=deck.points?.length?deck.points:[deck.a,deck.b],at=scope.deckEnd==='a'?path[0]:path.at(-1),v=points[end];
 assert(Math.hypot(v.x-at.x,v.z-at.z)<=1e-7,'Soil prefix must end at the true physical deck end');
 for(let i=end;i<points.length;i++){const v=points[i];assert(surface.bridgeAt({bridges:[deck]},v.x,v.z),'Omitted functional road leaves actual structural deck');assert(Math.abs(surface.bridgeHeight(deck,v.x,v.z)-v.h)<=1e-6,'Omitted functional controls disagree with actual deck support');}
 corridor.earthworkPoints=points.slice(0,end+1).map(v=>({...v}));
 corridor.earthworkScope={...scope,sourceBound:true,fullFunctionalPointsPreserved:points.length,earthworkPoints:corridor.earthworkPoints.length,nativeHullAcceptance:false};return corridor;
}
module.exports={attachEarthworkScope,deckShape};
