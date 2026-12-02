'use strict';
const fs=require('node:fs'),crypto=require('node:crypto'),assert=require('node:assert/strict'),sharp=require('sharp');
const catalog=require('../data/kromka/lair-presentation.json');
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const read=file=>JSON.parse(fs.readFileSync(file));
const output='art/models/lair-review/unity-integration';
const names={gari:'Гарь',listener:'Слухач',rykhlyak:'Рыхляк',dustling:'Пыльник',fold:'Складень',lantern:'Фонарник',mourner:'Плакальщик'};
(async()=>{
 fs.mkdirSync(output,{recursive:true});
 const lairs=read('unity-client/Library/LairIntegrationProbe/report.json');assert.equal(lairs.status,'PASS');
 const bodies=read('unity-client/Library/CreatureCombatAnimationProbe/report.json');assert.equal(bodies.status,'PASS');
 const receipts=[],tiles=[];
 for(const [i,row] of catalog.lairs.entries()){
  const proof=lairs.lairs.find(p=>p.id===row.id);assert(proof&&proof.status==='PASS'&&proof.sha256===row.sha256);
  assert.equal(sha('unity-client/Assets/Resources/'+row.resource+'.glb'),row.sha256);
  const receipt=fs.readFileSync('.tmp/native-lair-network-'+row.speciesId+'.log','utf8').split(/\r?\n/).find(line=>line.startsWith(row.speciesId+' lair network PASS:'));
  assert(receipt,'Missing current network receipt '+row.id);receipts.push(receipt);
  for(const size of ['1280x720','896x414'])fs.copyFileSync('unity-client/Library/LairIntegrationProbe/'+row.id+'-'+size+'.png',output+'/'+row.id+'-'+size+'.png');
  const label=Buffer.from('<svg width="640" height="36"><rect width="640" height="36" fill="#222"/><text x="12" y="25" font-family="Arial" font-size="20" fill="white">'+names[row.id]+' — Unity Play Mode</text></svg>');
  tiles.push({input:await sharp({create:{width:640,height:396,channels:3,background:'#222'}}).composite([{input:await sharp(output+'/'+row.id+'-1280x720.png').resize(640,360).png().toBuffer(),top:0,left:0},{input:label,top:360,left:0}]).png().toBuffer(),left:i%2*640,top:Math.floor(i/2)*396});
 }
 for(const row of catalog.creatures){
  const proof=bodies.models.find(p=>p.id===row.species);assert(proof&&proof.status==='PASS'&&proof.sha256===row.sha256);
  assert.equal(sha('public/assets/models/wasteland/'+row.file),row.sha256);
  fs.writeFileSync(output+'/'+row.species+'-animation.json',JSON.stringify(proof,null,2)+'\n');
  const clip=row.species==='lantern'?'panic_kick':row.species==='fold'?'fold_slam':'ragged_lunge';
  for(const size of ['1280x720','896x414'])fs.copyFileSync('unity-client/Library/CreatureCombatAnimationProbe/'+row.species+'-'+clip+'-65-'+size+'.png',output+'/'+row.species+'-attack-'+size+'.png');
 }
 const acceptance={schema:'kromka.lair-unity-integration.v1',status:'PASS',contractSHA256:sha('data/kromka/lair-presentation.json'),scope:'Seven runtime Resources lairs and three published animated bodies; isolated Unity PlayMode stage, desktop/mobile landscape on PC',lairs:lairs.lairs,creatures:bodies.models,network:receipts,iconSHA256:sha('unity-client/Assets/Resources/RealmUi/Lairs/lantern.png'),gaps:['Not a manual traversal of every world anchor','No physical mobile device or 100-player battle','Simplified authored box collision, not every triangle of the art mesh']};
 fs.writeFileSync(output+'/acceptance.json',JSON.stringify(acceptance,null,2)+'\n');
 await sharp({create:{width:1280,height:1584,channels:3,background:'#222'}}).composite(tiles).png().toFile(output+'/lairs-desktop.png');
 fs.writeFileSync(output+'/README.md','# Логова и новые внешности в Unity\n\n![Семь импортированных логов](lairs-desktop.png)\n\nПодключены семь GLB через Unity Resources; человеческие лагеря сохраняют Polygon-реквизит. Складень, корова-Фонарник и Выжженный без одежды выбираются по прежним ключам через `data/kromka/lair-presentation.json`.\n\n## Проверки\n\n- [Приёмка по SHA256](acceptance.json): реальное создание `RoaZoneLairDressing` в Unity Play Mode, размеры, масштаб 1, четыре поворота препятствий, активность/зачистка, отверстие под водой и горизонтальная вода.\n- Семь временных серверов: `/health`, Socket.IO, пять последовательных появлений, зачистка и пятиминутное восстановление.\n- Миграция сохраняет ID, вид, добычу и срок восстановления; проверен повторный запуск.\n- Три новых тела: 22 клипа, skin Bone4, атаки, поздние пакеты, смерть.\n- Кадры 1280×720 и 896×414 — работающие Unity-камеры на ПК в постановочной сцене.\n- Компиляция Unity и `check:unity-parity`; общая проверка репозитория не запускалась.\n\n## Публикация\n\n`node tools/publish-lair-models.js` копирует проверенные GLB и JSON. После пересборки тел сначала выполните `tools/blender/animate_creature_candidates.py`, затем публикацию. Изменения сервера требуют перезапуска локального `npm start`; продакшен не разворачивался.\n\n## Границы проверки\n\nПолный ручной обход каждого якоря, физический телефон и бой 100 игроков не проверялись. Используются общие упрощённые боксы, не коллизии каждой грани. Контакт с землёй корректирует низкую почву в пределах 0,8 м; сложные уклоны требуют адресной проверки.\n');
 for(const row of catalog.lairs.filter(r=>r.id!=='mourner')){
  const file='art/models/lairs/'+row.id+'/game-scale/README.md';
  fs.writeFileSync(file,fs.readFileSync(file,'utf8').replace('**В Unity не подключено:** нужны посадка на рельеф, коллизии, LOD и точки появления охраны.','**Подключено в Unity:** Resources `'+row.resource+'`, общие серверные боксы, точки выхода и дальнее отсечение. [Приёмка](../../../lair-review/unity-integration/README.md).').replace('Для Фонарника сохраняется ранее отмеченное ограничение топологии исходника.','Коллизии используют отдельные авторские боксы; manifold-топология арт-сетки этим не утверждается.'));
 }
 console.log('Finalized seven Unity lairs, three bodies, seven network receipts and desktop/mobile frames');
})().catch(e=>{console.error(e);process.exitCode=1;});
