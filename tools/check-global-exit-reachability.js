#!/usr/bin/env node
'use strict';
// Достижимость края мест: полоса у края места выводит в его зону мира.
//
// Главный игровой вопрос: может ли персонаж ДОЙТИ от точки спавна до полосы
// выхода пешком. Стена из авторских объектов,
// поставленная поперёк, запечатала бы выход, и ни одна статическая проверка
// этого бы не заметила. Повод написать эту: живой Unity-прогон, где персонаж
// у края локации упал за пределы мира — выяснилось, что край карты никто
// не проверял целиком.
//
// Метод: блокираторы авторских объектов и контакт окружности берутся из
// production location-collision. Тайл считается проходимым, если центр тайла
// с реальным радиусом игрока не попадает в блокиратор; от спавна идёт заливка.
// Полоса выхода — два крайних тайла игровой зоны с каждой стороны
// (WORLD_MAP_EXIT_BAND_TILES = 2, server.js:18485).

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const {
  createLocationCollision,
  circleBlockerPenalty
} = require('../src/server/location-collision');

const ROOT = path.resolve(__dirname, '..');
const TILE = 2;
// Сетка тайлов задаётся локацией (server.js locationTileDims): без явного
// map.width/depth остаётся 38×38, авторская сцена любого размера объявляет
// его в метрах. Значения переустанавливаются для каждой локации.
const DEFAULT_MAP_W = 38;
const DEFAULT_MAP_H = 38;
let MAP_W = DEFAULT_MAP_W;
let MAP_H = DEFAULT_MAP_H;
function locationTileDims(loc = {}) {
  const map = loc.map && typeof loc.map === 'object' ? loc.map : {};
  const widthMeters = Number(map.technicalWidth || map.width || 0);
  const depthMeters = Number(map.technicalDepth || map.depth || 0);
  return {
    w: widthMeters > 0 ? Math.max(1, Math.round(widthMeters / TILE)) : DEFAULT_MAP_W,
    h: depthMeters > 0 ? Math.max(1, Math.round(depthMeters / TILE)) : DEFAULT_MAP_H
  };
}
const EXIT_BAND_TILES = 2;
const PLAYER_RADIUS = 0.48;

// Авторские collisionParts, collisionSize и fallback footprint совпадают с сервером.
const {
  locationObjectBlocksMovement: objectBlocksMovement,
  locationObjectBlockers: objectBlockers
} = createLocationCollision({ tile: TILE });

function pointBlocked(x, z, blockers) {
  return blockers.some(blocker => circleBlockerPenalty(x, z, PLAYER_RADIUS, blocker) > 0);
}

function tileToWorld(tx, tz) {
  return { x: (tx - MAP_W / 2 + 0.5) * TILE, z: (tz - MAP_H / 2 + 0.5) * TILE };
}

// --- Сама проверка ---

const locationsDir = path.join(ROOT, 'data/locations');
const files = fs.readdirSync(locationsDir).filter(name => name.endsWith('.json'));
assert(files.length >= 25, `подозрительно мало локаций: ${files.length}`);

const failures = [];
let checked = 0;

for (const file of files.sort()) {
  const loc = JSON.parse(fs.readFileSync(path.join(locationsDir, file), 'utf8'));
  const objects = Array.isArray(loc.objects) ? loc.objects : [];
  const dims = locationTileDims(loc);
  MAP_W = dims.w;
  MAP_H = dims.h;

  const blockers = [];
  for (const row of objects) {
    if (!row || !objectBlocksMovement(row)) continue;
    blockers.push(...objectBlockers(row));
  }

  // Границы игровой зоны: у всех текущих локаций совпадают с картой,
  // но формула повторяет серверную normalizedLocationPlayableBounds.
  const raw = loc.playableBounds && typeof loc.playableBounds === 'object' ? loc.playableBounds : {};
  const width = Math.max(8, Math.min(MAP_W, Math.floor(Number(raw.width) || MAP_W)));
  const height = Math.max(8, Math.min(MAP_H, Math.floor(Number(raw.height) || MAP_H)));
  const minX = Math.max(0, Math.min(MAP_W - width, Math.floor(Number.isFinite(Number(raw.minX)) ? Number(raw.minX) : (MAP_W - width) / 2)));
  const minZ = Math.max(0, Math.min(MAP_H - height, Math.floor(Number.isFinite(Number(raw.minZ)) ? Number(raw.minZ) : (MAP_H - height) / 2)));
  const maxX = minX + width - 1;
  const maxZ = minZ + height - 1;

  const walkable = [];
  for (let tz = 0; tz < MAP_H; tz++) {
    walkable[tz] = [];
    for (let tx = 0; tx < MAP_W; tx++) {
      if (tx < minX || tz < minZ || tx > maxX || tz > maxZ) { walkable[tz][tx] = false; continue; }
      const point = tileToWorld(tx, tz);
      walkable[tz][tx] = !pointBlocked(point.x, point.z, blockers);
    }
  }

  const spawn = loc.spawn || {};
  const spawnTx = Number(spawn.tx);
  const spawnTz = Number(spawn.tz);
  if (!Number.isFinite(spawnTx) || !Number.isFinite(spawnTz)) {
    failures.push(`${loc.id}: нет точки спавна`);
    continue;
  }

  // Заливка от спавна. Спавн может стоять на краю коллайдера — стартуем
  // с ближайшего проходимого тайла в радиусе двух, как серверный respawn.
  const startTx = Math.round(spawnTx);
  const startTz = Math.round(spawnTz);
  const reached = new Set();
  const queue = [];
  outer:
  for (let r = 0; r <= 2; r++) {
    for (let dz = -r; dz <= r; dz++) {
      for (let dx = -r; dx <= r; dx++) {
        const tx = startTx + dx;
        const tz = startTz + dz;
        if (tx < 0 || tz < 0 || tx >= MAP_W || tz >= MAP_H) continue;
        if (walkable[tz][tx]) { queue.push([tx, tz]); reached.add(tz * MAP_W + tx); break outer; }
      }
    }
  }

  if (!queue.length) {
    failures.push(`${loc.id}: спавн (${spawnTx},${spawnTz}) заперт коллизией`);
    continue;
  }

  while (queue.length) {
    const [tx, tz] = queue.pop();
    for (const [dx, dz] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) {
      const nx = tx + dx;
      const nz = tz + dz;
      if (nx < 0 || nz < 0 || nx >= MAP_W || nz >= MAP_H) continue;
      const key = nz * MAP_W + nx;
      if (reached.has(key) || !walkable[nz][nx]) continue;
      reached.add(key);
      queue.push([nx, nz]);
    }
  }

  // Полоса выхода, которую видит игрок: два крайних тайла внутри игровой зоны
  // (серверный serverPlayerAtPlaceEdge принимает на тайл шире — отставание позиции).
  const inner = EXIT_BAND_TILES - 1;
  const sides = { north: false, south: false, west: false, east: false };
  let bandReached = 0;

  for (const key of reached) {
    const tx = key % MAP_W;
    const tz = Math.floor(key / MAP_W);
    let inBand = false;
    // Север локации — +Z (старшие tz), как у компаса.
    if (tz >= maxZ - inner) { sides.north = true; inBand = true; }
    if (tz <= minZ + inner) { sides.south = true; inBand = true; }
    if (tx <= minX + inner) { sides.west = true; inBand = true; }
    if (tx >= maxX - inner) { sides.east = true; inBand = true; }
    if (inBand) bandReached++;
  }

  const reachableSides = Object.entries(sides).filter(([, ok]) => ok).map(([name]) => name);
  // Сердцевина и лаборатории намеренно без выхода на глобальную карту:
  // спавн проверен выше, а выход идёт через платформу метро или лифт.
  if (loc.allowGlobalMapExit === false) {
    checked++;
    console.log(`  ${loc.id}: выход на глобальную карту закрыт авторски, проверен только спавн (${dims.w}×${dims.h})`);
    continue;
  }
  if (!reachableSides.length) {
    failures.push(`${loc.id}: полоса выхода недостижима от спавна (${spawnTx},${spawnTz}), блокираторов ${blockers.length}`);
    continue;
  }

  // Явный авторский выход тоже обязан быть достижим.
  if (loc.exit && Number.isFinite(Number(loc.exit.tx)) && Number.isFinite(Number(loc.exit.tz))) {
    const near = [];
    for (let dz = -1; dz <= 1; dz++) {
      for (let dx = -1; dx <= 1; dx++) {
        near.push((Number(loc.exit.tz) + dz) * MAP_W + (Number(loc.exit.tx) + dx));
      }
    }
    if (!near.some(key => reached.has(key))) {
      failures.push(`${loc.id}: авторский выход (${loc.exit.tx},${loc.exit.tz}) недостижим от спавна`);
      continue;
    }
  }

  checked++;
  if (reachableSides.length < 4) {
    console.log(`  ${loc.id}: достижимо сторон ${reachableSides.length}/4 (${reachableSides.join(', ')}), тайлов полосы ${bandReached}`);
  }
}

if (failures.length) {
  console.error('Global exit reachability FAILED:');
  for (const line of failures) console.error('  - ' + line);
  process.exit(1);
}

console.log(`Global exit reachability OK: ${checked} локаций, спавн и авторский выход достижимы, полоса выхода открыта хотя бы с одной стороны.`);
