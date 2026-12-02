'use strict';

// A receipt proves a completed corpse -> bag transfer. It is not another
// wallet. Legacy bags without this joint world/saves proof keep migrating.
const record = value => value !== null && typeof value === 'object' && !Array.isArray(value);
const id = value => typeof value === 'string' && value.length > 0 && value.length <= 160
  && !/[\u0000-\u001f\u007f]/u.test(value);
const amount = value => Number.isSafeInteger(value) && value >= 0;

function normalizeReceipts(raw) {
  if (raw === undefined) return {};
  if (!record(raw)) throw new TypeError('Invalid NPC loot bag transfer receipts');
  for (const [epoch, row] of Object.entries(raw)) {
    if (!id(epoch) || !record(row) || row.version !== 1 || !id(row.actorId)
      || !id(row.bagId) || !id(row.roomId) || !amount(row.silver)
      || !Number.isSafeInteger(row.createdAt) || row.createdAt <= 0)
      throw new TypeError('Invalid NPC loot bag transfer receipt');
  }
  return raw;
}

function provenBags(saves, world, migration, now = Date.now()) {
  const receipts = normalizeReceipts(world.npcLootBagTransfers), bags = [];
  const bagCounts = new Map(), epochCounts = new Map(), actors = new Map();
  for (const [roomId, rows] of Object.entries(saves.lootBags || {})) {
    if (!Array.isArray(rows)) continue;
    for (const bag of rows) {
      bags.push({ roomId, bag });
      bagCounts.set(bag?.id, (bagCounts.get(bag?.id) || 0) + 1);
      const epoch = bag?.npcCurrencySource?.walletEpoch;
      if (epoch) epochCounts.set(epoch, (epochCounts.get(epoch) || 0) + 1);
    }
  }
  function actor(row, holding = false) {
    const epoch = holding ? row?.epoch : row?.monetaryWalletEpoch;
    if (!receipts[epoch]) return;
    const rows = actors.get(epoch) || []; rows.push({ row, holding }); actors.set(epoch, rows);
  }
  for (const branch of [world, world.retiredWorldSites]) {
    for (const party of Object.values(branch?.parties || {}))
      for (const row of party?.actorSnapshots || []) actor(row);
    for (const zone of branch?.worldZones || [])
      for (const row of zone?.details?.actors || []) actor(row);
  }
  for (const [epoch, row] of Object.entries(world.monetaryLifecycle?.holdings || {}))
    actor({ ...row, epoch }, true);
  const originKey = origin => JSON.stringify([origin.kind, origin.roomId, origin.sourceId, origin.epoch]);
  const reserved = new Set(Object.values(migration?.receipts || {})
    .filter(row => row?.origin?.kind === 'bag').map(row => originKey(row.origin)));
  const quarantined = new Set(Object.values(migration?.quarantineReceipts || {})
    .map(row => JSON.stringify(row.ownerPath)));
  const result = new Set();
  for (const { roomId, bag } of bags) {
    const source = bag?.npcCurrencySource, receipt = receipts[source?.walletEpoch];
    if (bag?.sourceType !== 'npc' || !record(source) || !receipt || !Array.isArray(bag.loot)
      || source.actorId !== receipt.actorId || receipt.roomId !== roomId
      || receipt.bagId !== bag.id || receipt.createdAt !== bag.createdAt
      || receipt.createdAt > now
      || bagCounts.get(bag.id) !== 1 || epochCounts.get(source.walletEpoch) !== 1) continue;
    let silver = 0;
    for (const row of bag.loot) if (row?.id === 'silver') {
      if (!amount(row.qty) || !Number.isSafeInteger(silver + row.qty)) { silver = NaN; break; }
      silver += row.qty;
    }
    if (!amount(silver) || silver > receipt.silver) continue;
    const origin = { kind: 'bag', roomId, sourceId: bag.id, epoch: bag.createdAt };
    const ownerPath = ['saves', 'lootBags', roomId, `id:${bag.id}`];
    if (reserved.has(originKey(origin)) || quarantined.has(JSON.stringify(ownerPath))) continue;
    if ((actors.get(source.walletEpoch) || []).some(({ row, holding }) =>
      (holding ? row.ownerId : row.id || row.actorId) !== source.actorId
      || row.looted !== true || row.corpseLootPrepared !== true || row.lootBagId !== bag.id
      || !Array.isArray(row.loot) || row.loot.length !== 0
      || (holding ? row.silver !== 0 || row.status === 'frozen'
        : row.dead !== true || !Array.isArray(row.inventory) || row.inventory.length !== 0))) continue;
    const disposed = world.monetaryLifecycle?.disposed?.[source.walletEpoch];
    if (disposed && disposed.silver !== 0) continue;
    result.add(bag);
  }
  return result;
}

module.exports = { normalizeReceipts, provenBags };
