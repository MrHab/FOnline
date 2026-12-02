'use strict';
// Authoring adapters only. Runtime uses ordinary shared foundations and roads.
const clone=value=>JSON.parse(JSON.stringify(value));
function valid(plan){if(plan?.schema!=='roa.stvorHydrology.v1'||!plan.engineering)throw Error('Missing authored Stvor hydrology');return plan.engineering;}
function stvorCuts(plan,minX,minY){return valid(plan).appendHydroCuts.filter(c=>c.maxX+c.blend>=minX&&c.minX-c.blend<=minX+20&&c.maxY+c.blend>=minY&&c.minY-c.blend<=minY+20).map(clone);}
function stvorCityFoundation(plan,p){for(const r of valid(plan).existingFoundationOverrides.filter(r=>r.zoneId===p.zoneId)){
 const target=p.foundations.find(f=>f.id===r.id);if(!target)throw Error('Missing retained city foundation '+p.zoneId+'/'+r.id);
 if(!Number.isFinite(r.height))throw Error('Invalid retained city level '+r.id);
 for(const key of ['height','points','afterHydro','fillWater'])if(r[key]!==undefined)target[key]=clone(r[key]);
}}
function stvorFoundations(plan,profiles){const recipes=valid(plan).appendFoundations,dam=plan.dam;
 if(!dam||!Number.isFinite(dam.crestWorld)||!Array.isArray(dam.abutmentPolygons))throw Error('Missing Stvor world crest/abutments');
 // These three structural polygons support the native dam at its authored
 // world crest. Their legacy local heights belonged to a previous datum.
 // Preserve the exact footprints; a datum change must not move concrete XY.
 const ids=new Set(['stvor_dam_body_supported_crest',...dam.abutmentPolygons.map((_,i)=>'stvor_dam_abutment_'+i)]),pending=[];
 for(const recipe of recipes){const {zone,...r}=recipe,p=profiles.find(p=>p.zoneId===zone);
  if(!ids.delete(r.id)||!p||p.foundations.some(f=>f.id===r.id)||r.shape!=='polygon'||r.points?.length<3||!Number.isFinite(r.height)||!Number.isFinite(p.datum)||!Number.isFinite(p.gain)||p.gain<=0)throw Error('Invalid Stvor foundation '+zone+'/'+r.id);
  pending.push({p,r:{...clone(r),height:(dam.crestWorld-p.datum)*p.gain}});
 }
 if(ids.size)throw Error('Missing Stvor structural foundations: '+[...ids].join(','));
 for(const{p,r}of pending)p.foundations.push(r);
}
function stvorRoutes(plan){const r=valid(plan).serviceApproach,d=plan.dam;
 if(!r||r.points.length<2||!(r.widthMap>0))throw Error('Missing dry dam approach');
 return [{id:r.id,type:'road',engineeredStation:true,halfWidthMap:r.widthMap/2,points:clone(r.points)},
 {id:'stvor_dam_crest',type:'road',halfWidthMap:.22,points:d.upstreamFace.map((p,i)=>({x:(p.x+d.downstreamFace[i].x)/2,y:(p.y+d.downstreamFace[i].y)/2}))}];
}
module.exports={stvorCuts,stvorCityFoundation,stvorFoundations,stvorRoutes};
