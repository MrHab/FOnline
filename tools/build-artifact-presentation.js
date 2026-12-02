#!/usr/bin/env node
'use strict';
// Assemble reproducible presentation assets from the exact shipped models.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const sharp = require('sharp');
const root = path.resolve(__dirname, '..');
const read = relative => JSON.parse(fs.readFileSync(path.join(root, relative), 'utf8'));
const hash = data => crypto.createHash('sha256').update(data).digest('hex');
const presentation = read('data/artifact-presentation.json');
const artifacts = read('data/artifacts.json');
const anomalies = read('data/anomalies.json');
const models = read(presentation.modelManifest);
const directory = path.join(root, 'docs/art/artifacts');
const escape = value => String(value).replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const relative = file => path.relative(directory, path.join(root, file)).replaceAll('\\','/');
function svg(text, width, height) { return Buffer.from(`<svg xmlns="http://www.w3.org/2000/svg" width="${width}" height="${height}">${text}</svg>`); }
async function main() {
  const clientPath=path.join(root,'unity-client/Assets/Scripts/Game/RoaItemModelCatalog.cs');
  const client=fs.readFileSync(clientPath,'utf8');
  const updated=client.replace(/ArtifactCatalogVersion = "[^"]+"/,`ArtifactCatalogVersion = "${models.version}"`);
  if(client!==updated)fs.writeFileSync(clientPath,updated);
  const cards = [], rows = [];
  for (const row of presentation.artifacts) {
    const type = artifacts.types.find(t => t.id === row.id);
    const model = models.files.find(m => m.id === row.itemId);
    if (hash(fs.readFileSync(path.join(root, row.model))) !== row.modelSha256) throw new Error(row.id + ': stale model reference');
    const location = path.dirname(path.join(root, row.reference));
    const render = read(path.relative(root,path.join(location,'render.json')));
    if (!render.authoredTransformsUnchanged || render.modelSha256 !== row.modelSha256) throw new Error(row.id + ': mismatched render');
    const dimensions = render.nativeBoundsBlender.max.map((v,i)=>(100*(v-render.nativeBoundsBlender.min[i])).toFixed(1));
    const title = `${type.displayName} · ${row.itemId}`;
    const labels = svg(`<style>text{font-family:Arial,sans-serif;fill:#e3e9ed}</style><text x="36" y="52" font-size="32">${escape(title)}</text>
      <text x="36" y="90" font-size="19" fill="#a9b6bf">Ракурсы игровой GLB · исходный размер ${dimensions.join(' × ')} см · масштаб модели сохранён</text>
      ${['Спереди','Сбоку','Сзади'].map((t,i)=>`<text x="${i*512+256}" y="671" text-anchor="middle" font-size="24">${t}</text>`).join('')}`,1536,710);
    await sharp({create:{width:1536,height:710,channels:4,background:'#20272d'}})
      .composite([...row.views.map((v,i)=>({input:path.join(root,v),left:i*512,top:118})),{input:labels,left:0,top:0}])
      .png().toFile(path.join(root,row.modelReference));
    // Match the object in the reference and in-world GLB, with genuine transparent alpha.
    await sharp(path.join(location,'hero.png')).resize(256,256).png().toFile(path.join(root,row.icon));
    const sourceIds = Object.entries(artifacts.anomalySources).filter(([,ids])=>ids.includes(row.id)).map(([id])=>id);
    const sourceNames = sourceIds.map(id=>anomalies.types.find(a=>a.id===id).displayName);
    const active = artifacts.activeAbilities[row.id];
    const sources = `Новая модель Hyper3D Rodin Gen-2.5 по оригинальному референсу imagegen. Старые GLB не используются. <a href="${escape(row.rodinResultUrl)}">Результат генерации в Rodin</a>.`;
    cards.push(`<article id="${row.id}"><header><img class="icon" src="${escape(relative(row.icon))}" alt="Иконка ${escape(type.displayName)}"><div><h2>${escape(type.displayName)}</h2><p class="sub">${escape(sourceNames.join(', '))} · Т1–Т5 · ${escape(artifacts.families[type.family].displayName)}</p></div></header>
      <a href="${row.id}/reference.png"><img class="reference" src="${row.id}/reference.png" alt="Новый визуальный референс ${escape(type.displayName)}" loading="lazy"></a><a href="${row.id}/model-reference.png"><img class="reference" src="${row.id}/model-reference.png" alt="Новая 3D-модель ${escape(type.displayName)} с трёх сторон" loading="lazy"></a>
      <p>${escape(row.description)}</p><dl><dt>Пассивный эффект · база Т2</dt><dd>${escape(type.benefit)}</dd><dt>Цена эффекта</dt><dd>${escape(type.cost)}</dd><dt>Активное умение</dt><dd>${escape(active.name)} · КД ${active.cooldownSeconds} с</dd><dt>Внешний вид</dt><dd>${escape(row.visualBrief)}</dd><dt>Модель</dt><dd>${model.triangles} треугольников · ${dimensions.join(' × ')} см · ${Math.ceil(model.bytes/1024)} КБ</dd></dl>
      <nav><a href="${escape(relative(row.icon))}" download>Иконка PNG</a><a href="${row.id}/reference.png" download>Референс PNG</a><a href="${escape(relative(row.model))}" download>3D-модель GLB</a></nav><details><summary>Происхождение модели</summary>${sources}<p>Новая геометрия и PBR-текстуры созданы Rodin. Исходные GLB, параметры генерации и Blender-файлы сохранены в source-assets/artifacts-rodin/. Размер 15–25 см задан при подготовке с разрешения автора проекта.</p></details></article>`);
    rows.push({...row, displayName:type.displayName, anomalyIds:sourceIds, activeAbility:active,
      triangles:model.triangles, bytes:model.bytes, dimensionsCm:dimensions.map(Number),
      referenceSha256:hash(fs.readFileSync(path.join(root,row.reference))), modelReferenceSha256:hash(fs.readFileSync(path.join(root,row.modelReference))), iconSha256:hash(fs.readFileSync(path.join(root,row.icon)))});
  }
  const html = `<!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Кромка · Артефакты</title><style>
  *{box-sizing:border-box}body{margin:0;background:#10161b;color:#e1e9ec;font:16px/1.55 system-ui,sans-serif}main{max-width:1440px;margin:auto;padding:40px 24px}h1{font-size:40px;line-height:1.15;margin:0 0 12px}a{color:#a8dbd8}h2{margin:0;font-size:25px}p{margin:12px 0}.intro{color:#a9bbc4;max-width:900px}.grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:24px;margin-top:30px}article{background:#1b252e;border:1px solid #35424d;border-radius:14px;padding:20px}header{display:flex;gap:16px;align-items:center}.icon{width:88px;height:88px;object-fit:contain;background:#111a21;border-radius:10px}.sub{font-size:14px;color:#a8bdc9;margin:4px 0}.reference{display:block;width:100%;height:auto;margin:16px 0;border-radius:7px}dl{margin:16px 0}dt{font-size:12px;text-transform:uppercase;letter-spacing:.06em;color:#a3bac8;margin-top:11px}dd{margin:2px 0;font-size:15px}nav{display:flex;flex-wrap:wrap;gap:10px}nav a{background:#263c47;padding:8px 12px;border-radius:6px;text-decoration:none}details{margin-top:16px;font-size:13px;color:#a8b9c6}summary{cursor:pointer}@media(max-width:800px){main{padding:24px 14px}.grid{grid-template-columns:1fr}h1{font-size:30px}}</style>
  <main><h1>Артефакты Кромки</h1><p class="intro">13 артефактов: описание, источник, референс с трёх сторон, собственная иконка и игровая GLB-модель. Для каждого артефакта создан новый визуальный референс и новая модель в Hyper3D Rodin Gen-2.5; старые GLB не используются. Иконки сняты с новых моделей.</p><p class="intro">Эффекты приведены относительно Т2; сила экземпляра зависит от тира Т1–Т5 и его свойств. КД берётся из каталога умений.</p><div class="grid">${cards.join('\n')}</div></main></html>`;
  fs.writeFileSync(path.join(directory,'index.html'),html);
  fs.writeFileSync(path.join(directory,'catalog.json'),JSON.stringify({schema:presentation.schema,version:presentation.version,artifacts:rows},null,2)+'\n');
  const thumbs = await Promise.all(rows.map(async(r,i)=>({input:await sharp(path.join(root,r.icon)).resize(160,160).toBuffer(),left:(i%5)*220+30,top:Math.floor(i/5)*220+12})));
  const names = svg(`<style>text{font-family:Arial,sans-serif;fill:#e1e9ec}</style>${rows.map((r,i)=>`<text x="${(i%5)*220+110}" y="${Math.floor(i/5)*220+202}" font-size="20" text-anchor="middle">${escape(r.displayName)}</text>`).join('')}`,1100,660);
  await sharp({create:{width:1100,height:660,channels:4,background:'#20272d'}}).composite([...thumbs,{input:names,left:0,top:0}]).png().toFile(path.join(directory,'overview.png'));
  console.log('Artifact presentation built: '+rows.length+' references, icons and linked GLBs; '+path.relative(root,path.join(directory,'index.html')));
}
main().catch(error=>{console.error(error);process.exitCode=1;});
