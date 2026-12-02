'use strict';
// Publishes only reviewed source artifacts. Never generates world/runtime state.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..'),sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const lairs=[
 ['gari_pack','gari',[0,1.8],[0,4],[0,9],[[0,-3,2.5,1.8],[-2.4,0,.45,1.5],[2.4,0,.45,1.5]]],
 ['listener_pack','listener',[0,1.3],[0,3.5],[0,9],[[0,-1.8,2.8,.65],[-2.9,.1,.6,1.6],[2.9,.1,.6,1.6]]],
 ['rykhlyak_herd','rykhlyak',[0,0],[0,2.8],[0,8],[]],
 ['dustling_brood','dustling',[0,4.5],[0,7],[0,12.5],[[0,-3.8,4.5,1.8],[-4,.1,.75,2.1],[4,.1,.75,2.1]]],
 ['fold_cluster','fold',[0,1.4],[0,3.4],[0,9],[[0,-2.1,2.4,.3],[-2.4,0,.3,1.9],[2.4,0,.3,1.9]]],
 ['lantern_herd','lantern',[0,-1.5],[0,2.8],[0,8],[]],
 ['mourner_flock','mourner',[-1.15,-3.7],[-1.15,-5.6],[-1.15,-10.5],[[.38,.64,2.6,3.05],[-2,-3.5,.25,.85],[-.3,-3.5,.25,.85]]],
 ['burned_drifters','burned',[0,3.4],[0,6.3],[0,11.5],[[0,-3.4,3.7,.45],[-3.7,-.3,.35,2.7],[3.7,-.3,.35,2.7]]],
 ['raider_band','raider',[0,4.7],[0,7.3],[0,11.5],[[0,-3.7,2.6,1.5,2.5],[-3.4,0,.2,2.4,1.25],[3.4,0,.2,2.4,1.25]]]
];
const entries=[];
for(const [speciesId,id,mouth,spawn,guard,parts] of lairs){
 const dir=id==='mourner'?'art/models/mourner-pond-lair':'art/models/lairs/'+id+'/game-scale';
 const basename=id==='mourner'?'mourner-pond-lair.glb':id+'-lair.glb',source=path.join(root,dir,basename),report=JSON.parse(fs.readFileSync(path.join(root,dir,'technical-report.json')));
 if(sha(source)!==(report.sha256||report.glbSHA256))throw Error('Unverified source '+id);
 const destination='unity-client/Assets/Resources/RealmOfAshes/LairModels/'+id+'.glb';
 fs.mkdirSync(path.dirname(path.join(root,destination)),{recursive:true});fs.copyFileSync(source,path.join(root,destination));
 const xyz=report.boundsBlenderXYZ,bounds={min:[-xyz.max[0],xyz.min[2],-xyz.max[1]],max:[-xyz.min[0],xyz.max[2],-xyz.min[1]]};
 entries.push({speciesId,id,resource:'RealmOfAshes/LairModels/'+id,source:dir+'/'+basename,sha256:sha(source),bounds,
  emergenceIntervalMs:700,mouth:{x:mouth[0],z:mouth[1]},spawn:{x:spawn[0],z:spawn[1]},guard:{x:guard[0],z:guard[1]},
  patrolRadius:2.5,collisionParts:parts.map(([x,z,halfX,halfZ,height])=>({x,z,halfX,halfZ,height:height??(id==='mourner'?2:Math.max(2,bounds.max[1]))})),
  ...(id==='mourner'?{terrainCut:{x:-.2,z:.5,halfX:3,halfZ:3.5}}:{})});
}
const bodies=[['kromkaFold','fold','fold-reference'],['kromkaLantern','lantern','lantern-cow'],['kromkaBurned','burned','burned-bare']].map(([modelKey,species,id])=>{
 const dir='art/models/'+id,r=JSON.parse(fs.readFileSync(path.join(root,dir,'technical-report.json'))),source=path.join(root,dir,r.file);
 if(sha(source)!==r.sha256||!r.animations?.includes('idle'))throw Error('Unverified animated creature '+id);
 fs.copyFileSync(source,path.join(root,'public/assets/models/wasteland',r.file));
 return {modelKey,species,source:dir+'/'+r.file,report:dir+'/technical-report.json',file:r.file,url:'/assets/models/wasteland/'+r.file,sha256:r.sha256};
});
const data={schema:'kromka.lair-presentation.v1',units:'metres',coordinates:'Unity XZ; glTF X mirrored by glTFast; authored uniform size is baked',lairs:entries,creatures:bodies};
const encoded=JSON.stringify(data,null,2)+'\n';
fs.writeFileSync(path.join(root,'data/kromka/lair-presentation.json'),encoded);
fs.writeFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/LairPresentation.json'),encoded);
fs.copyFileSync(path.join(root,'data/kromka/lair-terrain-blend.json'),path.join(root,'unity-client/Assets/Resources/RealmOfAshes/LairTerrainBlend.json'));
console.log('Published '+entries.length+' Unity lairs and '+bodies.length+' animated creature bodies');
