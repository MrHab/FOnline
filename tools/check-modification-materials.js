'use strict';
// Материалы модификаций оружия должны быть добываемы игроком.
//
// Используем тот же развёрнутый каталог, что сервер: переработка руды в
// металлические слитки добавляется из семейств и тиров. Одних исходных
// полевых рецептов недостаточно. Рецепты экономики НПС не считаются источником.
const assert = require('assert');
const fs = require('fs');
const path = require('path');

const ROOT = path.resolve(__dirname, '..');
const read = (...parts) => fs.readFileSync(path.join(ROOT, ...parts), 'utf8');

const { recipeCatalog } = require('../src/server/kromka-tiers').readTieredCatalogs(path.join(ROOT, 'data'));
const loot = read('data', 'loot-tables.json');
const traders = read('data', 'traders.json');

// --- Что требуют модификации ---
const catalog = JSON.parse(read('data', 'generated', 'kromka', 'weapon-modifications.json'));
const required = new Map();
for (const mod of catalog.modifications) {
  for (const key of Object.keys(mod.cost || {})) required.set(key, (required.get(key) || 0) + 1);
}
assert(required.size > 0, 'у модификаций не осталось стоимости — проверьте каталог');

// --- Что игрок может получить ---
// Рецепты игрока после генерации переработки и вариантов по тирам.
const recipes = recipeCatalog.recipes;
assert(recipes.length > 0, 'список рецептов игрока не найден');
const crafted = new Set(recipes.map(row => row?.output?.id).filter(Boolean));
assert(recipes.some(row => row.output.id === 'metalBar' && row.station === 'tool_bench'
  && row.inputs.ore === 2 && row.output.qty === 1), 'у игрока нет переработки руды в металлический слиток');

const harvested = new Set();
const locationsDir = path.join(ROOT, 'data', 'locations');
for (const file of fs.readdirSync(locationsDir).filter(name => name.endsWith('.json'))) {
  const location = JSON.parse(fs.readFileSync(path.join(locationsDir, file), 'utf8'));
  for (const object of location.objects || []) {
    const raw = String(object.resourceType || object.resource || '').trim();
    if (!raw) continue;
    const key = raw.toLowerCase() === 'weaponparts' ? 'weaponParts'
      : raw.toLowerCase() === 'ammoparts' ? 'ammoParts'
        : raw;
    harvested.add(key);
  }
}

function sources(material) {
  const found = [];
  if (harvested.has(material)) found.push('добыча');
  if (crafted.has(material)) found.push('крафт игрока');
  if (loot.includes(`"${material}"`)) found.push('лут');
  if (traders.includes(`"${material}"`)) found.push('торговцы');
  return found;
}

const unreachable = [];
for (const material of required.keys()) {
  if (!sources(material).length) unreachable.push(material);
}
assert(unreachable.length === 0,
  `модификации требуют материалы, которых игроку негде взять: ${unreachable.join(', ')}`);

// --- Крафт деталей идёт на профильных станках ---
for (const [recipe, station] of [['weaponpartscraft', 'weapon_bench'], ['electronicscraft', 'energy_bench']]) {
  assert(recipes.find(row => row.id === recipe)?.station === station,
    `рецепт ${recipe} должен быть привязан к станку ${station}`);
}

// --- Цена совпадает с экономикой поселений ---
// Иначе игрок и НПС собирают одни и те же детали по разной цене.
const economy = JSON.parse(read('data', 'economy-recipes.json'));
const economyRows = Array.isArray(economy.recipes)
  ? economy.recipes
  : Object.entries(economy.recipes).map(([id, row]) => ({ id, ...row }));
for (const [recipeId, material] of [['weaponpartscraft', 'weaponParts'], ['electronicscraft', 'electronics']]) {
  const economyRow = economyRows.find(row => row.id === material);
  assert(economyRow, `в экономике поселений нет рецепта ${material}`);
  const playerRow = recipes.find(row => row.id === recipeId);
  assert(playerRow, `рецепт ${recipeId} не найден у игрока`);
  const playerCost = playerRow.inputs || {};
  for (const [key, value] of Object.entries(economyRow.inputs || {})) {
    assert(playerCost[key] === value,
      `${recipeId}: ${key} стоит ${playerCost[key]} у игрока и ${value} в экономике поселений`);
  }
}

const summary = [...required.entries()]
  .sort((a, b) => b[1] - a[1])
  .map(([material, count]) => `${material}×${count} (${sources(material).join(', ')})`)
  .join('; ');
console.log(`Modification materials OK: ${summary}.`);
