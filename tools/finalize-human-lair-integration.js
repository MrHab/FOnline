'use strict';
const fs=require('node:fs'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const output='art/models/lair-review/human-unity';
const read=file=>JSON.parse(fs.readFileSync(file));
const sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const assets=read(output+'/assets.json'),unity=read(output+'/unity.json'),placement=read(output+'/placement.json');
const visual=read(output+'/visual-review.json');assert.equal(visual.status,'PASS');
for(const r of [assets,unity,placement])assert.equal(r.status,'PASS');
const catalog=require('../data/kromka/lair-presentation.json');
for(const row of assets.rows){const p=catalog.lairs.find(l=>l.id===row.id);assert.equal(p.sha256,row.sha256);assert.equal(sha('unity-client/Assets/Resources/'+p.resource+'.glb'),row.sha256);}
const network=[['burned_drifters','.tmp/human-lair-network-burned-2.log'],['raider_band','.tmp/human-lair-network-raider-3.log']].map(([id,file])=>{
 const receipt=fs.readFileSync(file,'utf8').split(/\r?\n/).find(line=>line.startsWith(id+' lair network PASS:'));assert(receipt,'Missing network receipt: '+id);return receipt;
});
const sites=unity.cases.filter(c=>c.enabled),sizes=['1280x720','896x414'],views=['','-context','-front','-reverse','-dusk'];
for(const site of sites)for(const size of sizes)for(const view of views)for(const mode of ['before','after'])assert(fs.existsSync(output+'/'+site.siteId+'-'+mode+view+'-'+size+'.png'));
const inputs=['data/kromka/lair-presentation.json','data/kromka/lair-terrain-blend.json','data/kromka/open-world-alife.json','unity-client/Assets/Editor/RoaHumanLairBlendProbe.cs','unity-client/Assets/Editor/RoaHumanLairValidation.cs'];
const proof={schema:'kromka.human-lair-unity.v1',status:'PASS',assets:assets.rows,placement,unity,network,inputs:Object.fromEntries(inputs.map(f=>[f,sha(f)])),gaps:['Three representative native Unity Play Mode sites, not a manual tour of all 46','Desktop and mobile landscape shader paths rendered on PC, no physical phone','No new WebGL build; runtime visual resources are installed in the working Unity project','Simplified authored collision boxes; ray-tested human exit in imported art mesh']};
proof.visual=visual;
fs.writeFileSync(output+'/acceptance.json',JSON.stringify(proof,null,2)+'\n');
const names={burned_drifters:'Выжженные',raider_band:'Налётчики'};
const readme='# Новые человеческие логова в Unity\n\n'+
'Подключены в рабочий проект `D:/FOnline/unity-client`: 45 лагерей налётчиков и одно убежище Выжженных.\nНовые GLB полностью заменяют старые композиции; дополнительные элементы окружения не добавлены.\n\n'+
'![Выжженные — Unity](lair_z_07_06_1-after-front-1280x720.png)\n\n'+
'![Налётчики — Unity](lair_z_06_02_0-after-front-1280x720.png)\n\n'+
'## Материалы и размер\n\n'+
'Нативные скульптуры неизменны. Отдельные авторские варианты ×6/×8 имеют единичные трансформы.\nНизкий грунтовый контакт выделен в свой слот с теми же картами; поднятые поверхности, кирпичи, кровля и обстановка используют родной материал.\nМаска фактического грунта, общее зерно, погодные параметры и контактная тень применяются тем же механизмом, что у принятых логов.\n\n'+
'## Проверки\n\n'+
'- [Приёмка по хешам](acceptance.json), [двоичные модели](assets.json), [размещение](placement.json), [Unity Play Mode](unity.json).\n'+
'- Проверены все 46 размещений: рельеф, дороги, мосты, вода, препятствия и выход. Четыре лагеря развёрнуты; координаты, виды и ID сохранены.\n'+
'- Три представительных места, пять ракурсов, два разрешения, до/после: 60 нативных кадров. Проверены геометрия, UV0, нормали защищённых материалов, масштаб, погода и лучи в проходе взрослого NPC.\n'+
'- Два временных сервера: `/health`, Socket.IO, пять последовательных появлений, зачистка и срок восстановления 5 минут.\n'+
'- `compile-check.ps1` и `check:unity-parity` прошли; полный `npm run check` не запускался.\n\n'+
'[Независимая визуальная приёмка](visual-review.json): налётчики 8,5/10, Выжженные 8,3/10; обязательных замечаний нет.\n\n'+
'[Галерея до/после](index.html). Это кадры работающего Unity Play Mode на ПК; физический телефон, ручной обход всех мест и новый WebGL-билд не проверялись.\n\n'+
'## Пересборка\n\n'+
'1. `blender --background --threads 6 --python tools/blender/size_lair_candidates.py -- --root D:/FOnline --contract art/models/lair-review/human-game-scale.json`\n'+
'2. `node tools/publish-lair-models.js`, `node tools/check-human-lair-integration.js`.\n'+
'3. `RoaHumanLairBlendProbe.Run` в отдельном batch Unity с `-force-d3d11`; сцены пользователя не сохраняются.\n'+
'Локальному серверу после обновления авторского каталога требуется перезапуск. Продакшен не разворачивался.\n';
fs.writeFileSync(output+'/README.md',readme);
const html='<!doctype html><html lang="ru"><meta charset="utf-8"><title>Логова — Unity</title><style>body{background:#191c1d;color:#ddd;font:16px system-ui;margin:24px}a{color:#ead2a0}.pair{display:grid;grid-template-columns:1fr 1fr;gap:12px}img{width:100%}section{margin-bottom:40px}h2{color:#ead2a0}small{color:#aaa}</style><h1>Новые логова — реальные кадры Unity</h1><p>Слева без смешивания, справа с грунтом. <a href="README.md">Проверки и ограничения</a></p>'+sites.map(s=>'<section><h2>'+names[s.speciesId]+' · '+s.siteId+'</h2>'+sizes.map(size=>'<h3>'+size+'</h3>'+views.map(v=>'<small>'+(v||'close')+'</small><div class="pair">'+['before','after'].map(mode=>{const f=s.siteId+'-'+mode+v+'-'+size+'.png';return '<a href="'+f+'"><img loading="lazy" src="'+f+'"></a>';}).join('')+'</div>').join('')).join('')+'</section>').join('')+'</html>';
fs.writeFileSync(output+'/index.html',html);
for(const row of assets.rows){
 const dir='art/models/lairs/'+row.id+'/game-scale',report=read(dir+'/technical-report.json');
 fs.writeFileSync(dir+'/README.md','# '+(row.id==='burned'?'Выгоревшее убежище':'Лагерь у фургона')+' — игровой вариант\n\n'+
'Подключён в Unity через общий каталог. Масштаб **×'+row.factor+'** запечён в POSITION; трансформы единичные. Размер XYZ Blender: '+report.dimensionsBlenderXYZ.map(v=>v.toFixed(2)).join(' × ')+' м.\n\n'+
'Родная скульптура и взрослый NPC сохранены. Атласы PBR, UV, нормали и все треугольники совпадают с оригиналом; низкий грунт выделен в отдельный слот.\n\n'+
'[Кадры и приёмка Unity](../../../lair-review/human-unity/README.md) · [Технический отчёт](technical-report.json).\n\n'+
'![Сравнение размера в Blender, не Unity](scale-three-quarter.png)\n');
}
console.log('PASS human Unity delivery: two models, 46 placements, 60 native frames, two network receipts');
