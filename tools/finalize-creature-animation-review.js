'use strict';
const fs=require('fs'),path=require('path'),crypto=require('crypto'),sharp=require('sharp');
const root=path.resolve(__dirname,'..'),audit=JSON.parse(fs.readFileSync(path.join(root,'art/models/creatures-v1/combat-animation-audit.json')));
const source=path.join(root,'unity-client/Library/CreatureCombatAnimationProbe'),out=path.join(root,'art/models/creatures-v1/animation-review');
const names={burned:'Выжженный',fold:'Складень',gari:'Гарь',rykhlyak:'Рыхляк',listener:'Слухач',mourner:'Плакальщик',lantern:'Фонарник',dustling:'Пыльник',rat:'Крысюк',
 'fold-reference':'Новый Складень','lantern-cow':'Корова-Фонарник','burned-bare':'Выжженный без одежды'};
const actions={ragged_lunge:'Выпад',fold_slam:'Тяжёлый удар',tissue_grab:'Захват',flank_bite:'Укус',bone_charge:'Таран',shallow_burrow:'Закапывание',echo_pounce:'Прыжок',borrowed_voice:'Крик',spillway_bite:'Укус',panic_kick:'Защитный удар',abrasive_cloud:'Облако',filter_burrow:'Жвалы'};
async function main(){
 fs.mkdirSync(out,{recursive:true});const rows=[],desktop=[],mobile=[];let line=0;
 for(const model of audit.models){
  const proof=JSON.parse(fs.readFileSync(path.join(source,model.id+'-report.json')));
  const sha=crypto.createHash('sha256').update(fs.readFileSync(path.join(root,model.file))).digest('hex');
  if(proof.status!=='PASS'||proof.sha256!==sha||model.sha256!==sha)throw Error('Missing/stale/failed Unity evidence: '+model.id);
  fs.writeFileSync(path.join(out,model.id+'-unity.json'),JSON.stringify(proof,null,2)+'\n');rows.push(proof);
  for(const attack of model.attacks){
   const label=names[model.id]+' · '+actions[attack.attack];
   for(const [suffix,layers,h] of [['1280x720',desktop,180],['896x414',mobile,148]]){
    const top=line*(h+32);layers.push({input:Buffer.from('<svg width="960" height="32"><rect width="960" height="32" fill="#242a2e"/><text x="10" y="22" font-family="Arial" font-size="17" fill="#eee">'+label+' — подготовка / контакт / завершение</text></svg>'),left:0,top});
    for(const [i,phase] of [25,65,90].entries()){
     const file=model.id+'-'+attack.clip+'-'+phase+'-'+suffix+'.png';
     fs.copyFileSync(path.join(source,file),path.join(out,file));
     layers.push({input:await sharp(path.join(out,file)).resize(320,h).png().toBuffer(),left:i*320,top:top+32});
    }
   }
   line++;
  }
 }
 await sharp({create:{width:960,height:line*212,channels:3,background:'#202628'}}).composite(desktop).png().toFile(path.join(out,'desktop-poses.png'));
 await sharp({create:{width:960,height:line*180,channels:3,background:'#202628'}}).composite(mobile).png().toFile(path.join(out,'mobile-poses.png'));
 fs.writeFileSync(path.join(out,'unity-acceptance.json'),JSON.stringify({status:'PASS',mode:'Unity PlayMode; actual GLTFast, Legacy player and runtime clip routing; desktop 1280x720 and mobile landscape 896x414',models:rows},null,2)+'\n');
 const count=rows.reduce((n,r)=>n+r.clips.length,0);
 fs.writeFileSync(path.join(out,'README.md'),'# Проверка анимаций существ\n\n'+rows.length+' сборок, '+count+' клипов, '+line+' маршрутов атак.\nПроверены восемь игровых боевых видов, небоевой Крысюк и три новых\nотдельных кандидата: Складень, корова-Фонарник, Выжженный без одежды.\n\n## Результаты\n\n| Сборка | Клипов | Приёмов | Unity |\n|---|---:|---:|---|\n'+rows.map(r=>'| '+names[r.id]+' | '+r.clips.length+' | '+r.attacks.length+' | [PASS]('+r.id+'-unity.json) |').join('\n')+'\n\n[Все фазы desktop](desktop-poses.png) · [Все фазы mobile landscape](mobile-poses.png)\n\nЭто кадры работающей постановочной сцены Unity Play Mode: настоящий\nGLTFast, Legacy Animation и runtime-плеер RoaEnemies. Между фазами\nпропускается игровой кадр, чтобы GPU обновил скелет; изображения не являются\nконцептами или Blender-рендерами. Проверяются реальные деформированные\nвершины, одноразовые атаки, смерть и момент контакта при поздних пакетах.\n\nОтдельные Node-проверки воспроизводят GLB и проверяют уникальное движение\nнужных суставов, направление тяжёлого удара и заднего защитного удара.\nСетевой сценарий подтверждает авторские attackId и окна замаха на настоящем\nизолированном сервере, включая /health и Socket.IO.\n\n## Воспроизведение\n\n```powershell\nnode tools/check-creature-combat-animations.js\n```\n\nМеню Unity: **Realm of Ashes → Checks → Creature combat animations in Play Mode**.\nДля адресного прогона можно перечислить ID сборок в\n`unity-client/Library/creature-animation-selection.json`; отсутствие файла\nозначает все сборки. После проверок:\n\n```powershell\nnode tools/finalize-creature-animation-review.js\n```\n\n## Границы проверки\n\nНовые три внешности анимированы как отдельные ассеты и пока не подменяют\nигровые модели. Их одежда/оборудование и публикация в мире этим этапом\nне принимаются. Бой 100 игроков и физическое мобильное устройство\nне проверялись; mobile landscape — камера Unity на 896×414.\n');
 const manifestFile=path.join(root,'public/assets/models/wasteland/kromka-creature-manifest.json'),manifest=JSON.parse(fs.readFileSync(manifestFile));
 manifest.models=manifest.models.map(m=>JSON.parse(fs.readFileSync(path.join(root,'art/models/creatures-v1',m.species,'technical-report.json'))));
 fs.writeFileSync(manifestFile,JSON.stringify(manifest,null,2)+'\n');
 console.log('Finalized '+rows.length+' Unity models, '+rows.reduce((n,r)=>n+r.clips.length,0)+' clips, '+line+' attack routes');
}
main().catch(e=>{console.error(e.stack);process.exitCode=1;});
