#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const sharp = require('sharp');
const directory = path.resolve(__dirname, '../art/models/creatures-v1');
const species = ['listener', 'mourner', 'fold', 'gari', 'rykhlyak', 'dustling', 'lantern', 'burned'];

async function main() {
  const layers = [];
  for (let i = 0; i < species.length; i++) {
    const id = species[i];
    const report = JSON.parse(fs.readFileSync(path.join(directory, id, 'technical-report.json'), 'utf8'));
    const left = 16 + i % 4 * 416, top = 60 + Math.floor(i / 4) * 456;
    layers.push({ input: await sharp(path.join(directory, id, id + '-three-quarter.png')).resize(400, 400).png().toBuffer(), left, top });
    layers.push({ input: Buffer.from(`<svg width="400" height="40"><rect width="400" height="40" fill="#252d31"/><text x="12" y="26" font-family="Arial" font-size="21" fill="#e3dbc9">${report.label}</text><text x="388" y="26" text-anchor="end" font-family="Arial" font-size="14" fill="#aab5b7">${report.topology.triangles} трис.</text></svg>`), left, top: top + 400 });
  }
  layers.push({ input: Buffer.from('<svg width="1680" height="48"><text x="16" y="32" font-family="Arial" font-size="25" fill="#e3dbc9">КРОМКА · Модели существ v1 · рендеры реальных 3D-сеток</text></svg>'), left: 0, top: 0 });
  await sharp({ create: { width: 1680, height: 972, channels: 3, background: '#1b2125' } }).composite(layers).png().toFile(path.join(directory, 'overview.png'));
}
main().catch(e => { console.error(e); process.exitCode = 1; });
