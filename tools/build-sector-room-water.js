#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { buildWaterMasks } = require('../src/server/sector-room-water');
const terrain = require('../src/server/sector-catalog').loadTerrain();
const catalog = require('../data/kromka/sector-surfaces.json');
const provenance = require('./sector-static-blockers');

const output = path.join(__dirname, '../data/kromka/sector-room-water.json');
const started = performance.now();
const inputs = provenance.inputs(catalog);
const document = buildWaterMasks(terrain, provenance.profiles(catalog), inputs);
assert.deepEqual(provenance.inputs(catalog), inputs, 'Water mask inputs changed during generation');
const contents = JSON.stringify(document) + '\n';
if (process.argv.includes('--check')) assert.equal(fs.readFileSync(output, 'utf8'), contents);
else fs.writeFileSync(output, contents);
console.log(`Room water masks: ${document.rows.length} wet sectors, ${Buffer.byteLength(contents)} bytes, ${Math.round(performance.now() - started)} ms.`);
