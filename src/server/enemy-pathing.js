'use strict';

// Поиск пути врага по сетке тайлов комнаты. Модуль чистый: проходимость тайла и
// перевод тайла в мировые координаты даёт вызывающий, поэтому путь верен для
// комнаты любого размера — от двора 28×28 до зоны 160×160 тайлов.

const STEPS = Object.freeze([
  [1, 0, 1], [-1, 0, 1], [0, 1, 1], [0, -1, 1],
  [1, 1, 1.414], [1, -1, 1.414], [-1, 1, 1.414], [-1, -1, 1.414]
]);
const DEFAULT_MAX_ITERATIONS = 900;
const MAX_WORKSPACE_CELLS = 262144;
const workspaces = new Map();

function acquireWorkspace(width, height) {
  const cells = width * height;
  if (!Number.isInteger(width) || !Number.isInteger(height) || width < 1 || height < 1
    || !Number.isSafeInteger(cells) || cells > MAX_WORKSPACE_CELLS) return null;
  const key = `${width}:${height}`;
  let row = workspaces.get(key);
  // A callback may start a nested search. Never overwrite an in-use search.
  if (row?.busy) return null;
  if (!row) {
    if (workspaces.size >= 4) {
      const idle = [...workspaces].find(([, value]) => !value.busy);
      if (!idle) return null;
      workspaces.delete(idle[0]);
    }
    row = { busy: false, generation: 0, width, height,
      seen: new Uint32Array(cells), closed: new Uint32Array(cells),
      tileSeen: new Uint32Array(cells), tileOpen: new Uint8Array(cells),
      previous: new Int32Array(cells), scores: new Float64Array(cells) };
    workspaces.set(key, row);
  }
  row.generation = (row.generation + 1) >>> 0;
  if (!row.generation) {
    row.seen.fill(0); row.closed.fill(0); row.tileSeen.fill(0); row.generation = 1;
  }
  row.busy = true;
  return row;
}

function frontierBefore(left, right) {
  return left.f < right.f || (left.f === right.f && left.order < right.order);
}

function pushFrontier(heap, value) {
  let index = heap.length;
  heap.push(value);
  while (index > 0) {
    const parent = (index - 1) >>> 1;
    if (!frontierBefore(value, heap[parent])) break;
    heap[index] = heap[parent]; index = parent;
  }
  heap[index] = value;
}

function popFrontier(heap) {
  const first = heap[0], last = heap.pop();
  if (heap.length) {
    let index = 0;
    while (index * 2 + 1 < heap.length) {
      let child = index * 2 + 1;
      if (child + 1 < heap.length && frontierBefore(heap[child + 1], heap[child])) child++;
      if (!frontierBefore(heap[child], last)) break;
      heap[index] = heap[child]; index = child;
    }
    heap[index] = last;
  }
  return first;
}

function pathKey(tx, tz) { return `${tx},${tz}`; }

/** Ближайший проходимый тайл по кольцам вокруг точки; `null`, если в радиусе такого нет. */
function nearestOpenTile(isOpen, tx, tz, maxRadius = 8) {
  tx = Math.round(Number(tx || 0));
  tz = Math.round(Number(tz || 0));
  if (isOpen(tx, tz)) return { tx, tz };
  for (let r = 1; r <= maxRadius; r++) {
    let best = null;
    let bestD = Infinity;
    for (let dz = -r; dz <= r; dz++) {
      for (let dx = -r; dx <= r; dx++) {
        if (Math.max(Math.abs(dx), Math.abs(dz)) !== r) continue;
        if (!isOpen(tx + dx, tz + dz)) continue;
        const d = Math.hypot(dx, dz);
        if (d < bestD) { bestD = d; best = { tx: tx + dx, tz: tz + dz }; }
      }
    }
    if (best) return best;
  }
  return null;
}

// Запрещаем срезать угол между водой/деревом/камнем. Иначе моб визуально
// пытается протиснуться через диагональную щель и снова выглядит застрявшим.
function canUseDiagonalStep(isOpen, tx, tz, nx, nz) {
  const dx = nx - tx;
  const dz = nz - tz;
  if (Math.abs(dx) !== 1 || Math.abs(dz) !== 1) return true;
  return isOpen(tx + dx, tz) && isOpen(tx, tz + dz);
}

/**
 * A* по восьми направлениям. Возвращает точки пути без стартового тайла
 * (`[]`, если старт и цель совпали) или `null`, если путь не найден либо
 * исчерпан предел итераций.
 *
 * @param {object} options
 * @param {(tx:number, tz:number) => boolean} options.isOpen проходим ли тайл
 * @param {(tx:number, tz:number) => {x:number, z:number}} options.toWorld центр тайла в мире этой комнаты
 * @param {boolean} options.cacheOpen неизменная проходимость в течение этого синхронного поиска
 * @param {number} options.gridWidth вместе с gridHeight задаёт сетку с индексами от нуля
 * Рабочие массивы переиспользуются, но данные проходимости не живут между поисками.
 */
function findGridPath(options) {
  const workspace = options.cacheOpen ? acquireWorkspace(options.gridWidth, options.gridHeight) : null;
  try { return searchGridPath(options, workspace); }
  finally { if (workspace) workspace.busy = false; }
}

function searchGridPath({ isOpen: rawIsOpen, isStepOpen = null, toWorld, startTx, startTz, goalTx, goalTz,
  maxIterations = DEFAULT_MAX_ITERATIONS, startSnapRadius = 3, goalSnapRadius = 8, cacheOpen = false }, workspace) {
  const generation = workspace?.generation;
  let isOpen = rawIsOpen;
  if (cacheOpen) {
    const tiles = workspace ? null : new Map();
    isOpen = (x, z) => {
      if (workspace) {
        if (x < 0 || z < 0 || x >= workspace.width || z >= workspace.height) return false;
        const key = z * workspace.width + x;
        if (workspace.tileSeen[key] !== generation) {
          workspace.tileOpen[key] = rawIsOpen(x, z) ? 1 : 0;
          workspace.tileSeen[key] = generation;
        }
        return workspace.tileOpen[key] === 1;
      }
      const key = pathKey(x, z);
      if (!tiles.has(key)) tiles.set(key, rawIsOpen(x, z));
      return tiles.get(key);
    };
  }
  const start = nearestOpenTile(isOpen, startTx, startTz, startSnapRadius);
  const goal = nearestOpenTile(isOpen, goalTx, goalTz, goalSnapRadius);
  if (!start || !goal) return null;
  if (start.tx === goal.tx && start.tz === goal.tz) return [];
  const startKey = workspace ? start.tz * workspace.width + start.tx : pathKey(start.tx, start.tz);
  const goalKey = workspace ? goal.tz * workspace.width + goal.tx : pathKey(goal.tx, goal.tz);
  const open = [{ tx: start.tx, tz: start.tz, key: startKey, f: Math.hypot(goal.tx - start.tx, goal.tz - start.tz), order: 0 }];
  const cameFrom = workspace ? workspace.previous : new Map();
  const gScore = workspace ? workspace.scores : new Map([[startKey, 0]]);
  const closed = workspace ? workspace.closed : new Set();
  if (workspace) { workspace.seen[startKey] = generation; gScore[startKey] = 0; }
  let order = 0;
  let iterations = 0;
  while (open.length && iterations++ < maxIterations) {
    const current = popFrontier(open);
    if (workspace ? closed[current.key] === generation : closed.has(current.key)) continue;
    if (current.key === goalKey) {
      const out = [];
      let key = current.key;
      while (key !== undefined && key !== startKey) {
        let x, z;
        if (workspace) { x = key % workspace.width; z = Math.floor(key / workspace.width); }
        else [x, z] = key.split(',').map(Number);
        out.push({ tx: x, tz: z, ...toWorld(x, z) });
        key = workspace ? cameFrom[key] : cameFrom.get(key);
      }
      out.reverse();
      return out;
    }
    if (workspace) closed[current.key] = generation; else closed.add(current.key);
    const baseG = workspace ? gScore[current.key] : (gScore.get(current.key) ?? Infinity);
    for (const [dx, dz, cost] of STEPS) {
      const nx = current.tx + dx;
      const nz = current.tz + dz;
      // Geometry is unchanged during this synchronous search. A closed node
      // or a non-improving route cannot enter the frontier, so do not repeat
      // expensive water and authored-collision queries for those edges.
      if (workspace && (nx < 0 || nz < 0 || nx >= workspace.width || nz >= workspace.height)) continue;
      const key = workspace ? nz * workspace.width + nx : pathKey(nx, nz);
      if (workspace ? closed[key] === generation : closed.has(key)) continue;
      const nextG = baseG + cost;
      const previousG = workspace ? (workspace.seen[key] === generation ? gScore[key] : Infinity) : (gScore.get(key) ?? Infinity);
      if (nextG >= previousG) continue;
      if (!isOpen(nx, nz)) continue;
      if (!canUseDiagonalStep(isOpen, current.tx, current.tz, nx, nz)) continue;
      // Open centres can still have a narrow authored object between them.
      if (isStepOpen && !isStepOpen(current.tx, current.tz, nx, nz)) continue;
      if (workspace) {
        cameFrom[key] = current.key; gScore[key] = nextG; workspace.seen[key] = generation;
      } else { cameFrom.set(key, current.key); gScore.set(key, nextG); }
      pushFrontier(open, { tx: nx, tz: nz, key, f: nextG + Math.hypot(goal.tx - nx, goal.tz - nz), order: ++order });
    }
  }
  return null;
}

module.exports = {
  DEFAULT_MAX_ITERATIONS,
  canUseDiagonalStep,
  findGridPath,
  nearestOpenTile,
  pathKey
};
