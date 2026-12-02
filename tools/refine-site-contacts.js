'use strict';
const fs=require('node:fs');
const path=require('node:path');
const root=path.resolve(__dirname,'..');
function edit(id,change) {
  const file=path.join(root,'data/kromka/site-layouts',id+'.json');
  const layout=JSON.parse(fs.readFileSync(file,'utf8'));change(layout);
  fs.writeFileSync(file,JSON.stringify(layout,null,2)+'\n');
}
edit('resourceTireDepot',layout=>{
  const prefix='canopy_frame_';
  layout.cables=(layout.cables||[]).filter(c=>!c.id.startsWith(prefix));
  const line=(id,a,b)=>layout.cables.push({id:prefix+id,radius:.07,points:[a,b]});
  for(const z of [-20.165,-16,-11.835])line('long_'+z,{x:5.66,y:2.6,z},{x:23.24,y:2.6,z});
  for(let i=0;i<=4;i++) {
    const x=5.66+4.3*i;
    line('cross_'+i,{x,y:2.6,z:-20.165},{x,y:2.6,z:-11.835});
  }
});
edit('resourceChemSpring',layout=>{
  const drain=layout.objects.find(o=>o.id==='drain_pipe');
  drain.tags=[...new Set([...(drain.tags||[]),'water','water-intake','canal'])];drain.y=-1;
  const filter=layout.objects.find(o=>o.id==='filter_remnant');filter.x=-2;filter.z=16;
  const link=layout.cables?.find(c=>c.id==='waste_outfall_link');
  if(link) {
    layout.pipes=(layout.pipes||[]).filter(p=>p.id!==link.id);
    layout.pipes.push({...link,points:link.points.map((p,i)=>({...p,...(i===link.points.length-1?{waterLevel:true,y:.14}:{})}))});
    layout.cables=layout.cables.filter(c=>c.id!==link.id);
  }
});
edit('scrapFoundry',layout=>{
  layout.objects=layout.objects.filter(o=>!['perimeter_0','perimeter_1','perimeter_36'].includes(o.id));
  layout.turningBay={purpose:'Северо-восточный служебный проём для общего южного подъезда и поворота грузового транспорта',removedSections:['perimeter_0','perimeter_1','perimeter_36']};
});
for(const id of ['resourceKlimQuarry','resourceIronMine','resourceSiliconRidge'])edit(id,layout=>{
  if(!layout.loadingContactRevision) {
    for(const row of layout.objects.filter(o=>o.id==='conveyor'||o.id==='aggregate_receiver'||o.id.startsWith('receiver_stock_'))){row.x+=5;row.z+=4;}
    layout.loadingContactRevision=1;
  }
  layout.objects=layout.objects.filter(o=>o.id!=='loading_osyp');
  layout.objects.push({id:'loading_osyp',prefab:'SM_Env_Rock_02',x:-18,z:14,y:0,rotY:0,centered:true,role:'structure',name:'Каменная осыпь забоя у загрузочного бункера'});
});
console.log('Native canopy frame and water-referenced chemical outfall contacts updated.');
