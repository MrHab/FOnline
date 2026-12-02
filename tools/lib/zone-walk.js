'use strict';

// Общие помощники сетевых проверок зон мира: точка тайла зоны в метрах,
// собранный конструктором город, персонаж, сохранённый в зоне, и ходьба
// настоящими пакетами движения.

const fs = require('node:fs');
const path = require('node:path');
const { TILES } = require('../../src/server/zone-builder');
const { createZoneRuntime } = require('../../src/server/zone-runtime');

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const root = path.resolve(__dirname, '..', '..');
const readJson = file => JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
const cities = new Map();
let runtime = null;

/**
 * Город, собранный конструктором, — тот же, что отдаёт сервер. Позиции станков,
 * сервисов и квестовых вещей проверки берут отсюда: в авторском файле они лежат
 * там, где их поставил человек, а в игре город строится заново.
 */
function cityDefinition(locationId) {
  const id = String(locationId);
  if (!cities.has(id)) {
    if (!runtime) {
      runtime = createZoneRuntime({
        graph: readJson(path.join('data', 'kromka', 'zone-graph.json')),
        zonesDir: path.join(root, 'data', 'zones'),
        normalize: row => row
      });
    }
    cities.set(id, runtime.cityDefinition(id, readJson(path.join('data', 'locations', `${id}.json`))));
  }
  return cities.get(id);
}

/** Центр тайла зоны {tx, tz} в метрах сервера. */
function world(tile) {
  return { x: (tile.tx - TILES / 2 + 0.5) * 2, z: (tile.tz - TILES / 2 + 0.5) * 2 };
}

/** То же для города: он компактнее зоны, и половина карты у него своя. */
function cityWorld(locationId, tile) {
  const half = cityDefinition(locationId).map.width / 4;
  return { x: (tile.tx - half + 0.5) * 2, z: (tile.tz - half + 0.5) * 2 };
}

function cityArrivalNearGate(city, gate, entryKey, arrival) {
  const entry = city[entryKey];
  if (!entry || !gate) return false;
  const position = row => ({
    x: Number.isFinite(row.x) ? row.x : (row.tx + 0.5) * 2 - city.map.width / 2,
    z: Number.isFinite(row.z) ? row.z : (row.tz + 0.5) * 2 - city.map.depth / 2
  });
  const authored = position(entry);
  if (Math.hypot(arrival.x - authored.x, arrival.z - authored.z) <= 6) return true;
  // A safe landing can shift down the approach when the authored point is obstructed.
  const portal = position(gate);
  const longitudinal = gate.direction === 'north' || gate.direction === 'south';
  const inward = (gate.direction === 'north' || gate.direction === 'east' ? 1 : -1)
    * (longitudinal ? portal.z - arrival.z : portal.x - arrival.x);
  const across = Math.abs(longitudinal ? portal.x - arrival.x : portal.z - arrival.z);
  return inward > 0 && inward <= 14 && across <= Number(gate.radius || 5);
}

/** Записать в сохранение, что персонаж стоит в зоне (до запуска сервера). */
function placeInZone(h, accounts, role, locationId, point) {
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  const state = saves.characters[users.users[accounts[role].login].id][accounts[role].characterId].state;
  state.currentLocationId = locationId;
  state.player = { ...(state.player || {}), x: point.x, z: point.z };
  state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
  delete state.serverLocationContext;
  fs.writeFileSync(savesPath, JSON.stringify(saves));
}

/**
 * Довести персонажа до точки пакетами движения; state {x, z} обновляется по ответам сервера.
 * Номер пакета живёт на аккаунте: сервер отбрасывает пакеты не новее принятого,
 * и повторный вызов с номерами от 1 стоял бы на месте.
 */
async function driveTo(h, account, state, x, z, maxFrames = 160, arrivalRadius = 0.4) {
  for (let frame = 0; frame < maxFrames; frame += 1) {
    const dx = x - state.x;
    const dz = z - state.z;
    const length = Math.hypot(dx, dz);
    if (length <= arrivalRadius) return true;
    const result = await h.socketAck(account.socket, 'state', {
      seq: account.movementSeq = (account.movementSeq || 0) + 1, x, z, angle: Math.atan2(dx, dz), moving: true, turning: false, crouching: false,
      vx: 5.5 * dx / Math.max(0.001, length), vz: 5.5 * dz / Math.max(0.001, length)
    });
    const self = result?.self || result || {};
    if (Number.isFinite(Number(self.x))) state.x = Number(self.x);
    if (Number.isFinite(Number(self.z))) state.z = Number(self.z);
    await delay(58);
  }
  return false;
}

module.exports = { cityArrivalNearGate, cityDefinition, cityWorld, delay, driveTo, placeInZone, world };
