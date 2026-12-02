'use strict';

const buildingTiers = require('./building-tiers');
const DEFAULT_CATALOG = require('../../data/kromka/clan-bases.json');
const CLAN_STATE_VERSION = 1;
const clean = (value = '', max = 80) => String(value || '').replace(/[^a-zA-Z0-9_:-]/g, '').slice(0, max);

function moduleTierState(base = {}, socketId = '') {
  const moduleId = base.modules?.[socketId], saved = base.moduleTiers?.[socketId];
  if (typeof moduleId !== 'string' || !moduleId) throw new TypeError('Missing clan module');
  if (saved && (saved.moduleId !== moduleId || saved.id !== `${base.id}:${socketId}`))
    throw new TypeError('Mismatched clan module tier');
  return { id: `${base.id}:${socketId}`, moduleId,
    ...buildingTiers.normalizeBuildingState(saved || {}, { legacyCraftMaxTier: moduleId === 'field_workshop' ? 5 : 0 }) };
}

function clanModuleEffects(base = {}, { policy = buildingTiers.DEFAULT_POLICY, catalog = DEFAULT_CATALOG } = {}) {
  let defenseBonus = 0, productionMultiplier = 1, craftMaxTier = 0;
  for (const [socketId, moduleId] of Object.entries(base.modules || {})) {
    const profile = (catalog.modules || []).find(row => row.id === moduleId);
    if (!profile?.allowedSockets?.includes(socketId) || !policy.types.clan?.[moduleId]) continue;
    const state = moduleTierState(base, socketId);
    const effect = buildingTiers.effectsFor(policy, { scope: 'clan', typeId: moduleId,
      tier: state.buildingTier, legacyCraftMaxTier: state.legacyCraftMaxTier });
    defenseBonus += Number(effect.defenseMultiplier || 1) - 1;
    productionMultiplier = Math.max(productionMultiplier, Number(effect.productionMultiplier || 1));
    if (moduleId === 'field_workshop') craftMaxTier = Math.max(craftMaxTier, Number(effect.craftMaxTier || 1));
  }
  return { defenseMultiplier: Number(Math.min(1.5, 1 + defenseBonus).toFixed(6)),
    productionMultiplier: Math.min(1.2, productionMultiplier), craftMaxTier };
}

function sanitizeClanStore(input = {}) {
  const store = input && typeof input === 'object' ? input : {};
  if (!store.clans || typeof store.clans !== 'object') store.clans = {};
  if (!store.bases || typeof store.bases !== 'object') store.bases = {};
  for (const clan of Object.values(store.clans)) {
    if (!clan || typeof clan !== 'object') continue;
    if (!clan.storage || typeof clan.storage !== 'object' || Array.isArray(clan.storage)) clan.storage = {};
    if (!clan.storageRuntime || typeof clan.storageRuntime !== 'object' || Array.isArray(clan.storageRuntime)) clan.storageRuntime = {};
    if (!clan.protectedRallyCooldowns || typeof clan.protectedRallyCooldowns !== 'object' || Array.isArray(clan.protectedRallyCooldowns)) clan.protectedRallyCooldowns = {};
  }
  for (const base of Object.values(store.bases)) {
    if (!base || typeof base !== 'object') continue;
    if (!base.modules || typeof base.modules !== 'object' || Array.isArray(base.modules)) base.modules = {};
    if (!base.moduleTiers || typeof base.moduleTiers !== 'object' || Array.isArray(base.moduleTiers)) base.moduleTiers = {};
    for (const socketId of Object.keys(base.moduleTiers)) if (!base.modules[socketId]) delete base.moduleTiers[socketId];
    for (const socketId of Object.keys(base.modules)) base.moduleTiers[socketId] = moduleTierState(base, socketId);
    if (!base.benefitCredits || typeof base.benefitCredits !== 'object' || Array.isArray(base.benefitCredits)) base.benefitCredits = {};
    if (!base.benefitOrderCooldowns || typeof base.benefitOrderCooldowns !== 'object' || Array.isArray(base.benefitOrderCooldowns)) base.benefitOrderCooldowns = {};
    if (!Array.isArray(base.history)) base.history = [];
  }
  store.version = CLAN_STATE_VERSION;
  return store;
}

function ensureClan(storeInput = {}, socialClan = {}, player = {}, now = Date.now()) {
  const store = sanitizeClanStore(storeInput);
  const id = clean(socialClan.id);
  if (!id || !String(socialClan.name || '').trim()) return null;
  if (!store.clans[id]) store.clans[id] = { id, name: String(socialClan.name).slice(0, 42), members: {}, storage: {}, storageRuntime: {}, modules: {}, baseId: '', log: [], createdAt: now, lastActiveAt: now };
  const clan = store.clans[id];
  if (!clan.storage || typeof clan.storage !== 'object' || Array.isArray(clan.storage)) clan.storage = {};
  if (!clan.storageRuntime || typeof clan.storageRuntime !== 'object' || Array.isArray(clan.storageRuntime)) clan.storageRuntime = {};
  const memberId = clean(player.characterId);
  if (memberId) {
    const current = clan.members[memberId] || {};
    clan.members[memberId] = { characterId: memberId, name: String(player.name || '').slice(0, 42), role: String(socialClan.role || current.role || 'Участник').slice(0, 28), joinedAt: Number(current.joinedAt || now), lastSeenAt: now };
  }
  clan.lastActiveAt = now;
  return clan;
}

function canManage(clan = {}, characterId = '') {
  const role = String(clan.members?.[clean(characterId)]?.role || '');
  return role === 'Основатель' || role === 'Офицер';
}

function ensureBaseStates(storeInput = {}, catalog = {}, now = Date.now()) {
  const store = sanitizeClanStore(storeInput);
  for (const profile of catalog.bases || []) {
    if (!store.bases[profile.id]) store.bases[profile.id] = { id: profile.id, ownerClanId: '', claimedAt: 0, lastUpkeepAt: now, lastWeeklyBenefitAt: 0, modules: {}, moduleTiers: {}, garrison: 0, benefitCredits: {}, benefitOrderCooldowns: {}, history: [] };
    const base = store.bases[profile.id];
    if (!base.modules || typeof base.modules !== 'object') base.modules = {};
    if (!base.benefitCredits || typeof base.benefitCredits !== 'object') base.benefitCredits = {};
    if (!base.benefitOrderCooldowns || typeof base.benefitOrderCooldowns !== 'object') base.benefitOrderCooldowns = {};
    if (!Array.isArray(base.history)) base.history = [];
  }
  return store.bases;
}

function claimBase(storeInput = {}, clanId = '', baseId = '', characterId = '', catalog = {}, now = Date.now()) {
  const store = sanitizeClanStore(storeInput); ensureBaseStates(store, catalog, now);
  const clan = store.clans[clean(clanId)]; const base = store.bases[clean(baseId)];
  if (!clan || !base) return { ok: false, error: 'Клан или база не найдены.' };
  if (!canManage(clan, characterId)) return { ok: false, error: 'Нужна роль основателя или офицера.' };
  if (clan.baseId && clan.baseId !== base.id) return { ok: false, error: 'Один клан может владеть только одной публичной базой.' };
  if (base.ownerClanId && base.ownerClanId !== clan.id) return { ok: false, error: 'База занята; её можно оспорить только в окно осады.' };
  if (base.ownerClanId === clan.id) return { ok: true, duplicate: true, base };
  base.ownerClanId = clan.id; base.claimedAt = now; base.lastUpkeepAt = now; base.lastWeeklyBenefitAt = 0;
  base.modules = {}; base.moduleTiers = {}; base.benefitCredits = {}; base.benefitOrderCooldowns = {};
  clan.baseId = base.id; clan.lastActiveAt = now;
  base.history.push({ type: 'claim', clanId: clan.id, at: now }); clan.log.push({ type: 'base_claim', baseId: base.id, at: now });
  return { ok: true, base };
}

function releaseInactiveBases(storeInput = {}, catalog = {}, now = Date.now()) {
  const store = sanitizeClanStore(storeInput); ensureBaseStates(store, catalog, now);
  const ttl = Number(catalog.inactiveReturnMs || 14 * 86400000); const released = [];
  for (const base of Object.values(store.bases)) {
    if (!base.ownerClanId) continue;
    const clan = store.clans[base.ownerClanId];
    if (clan && now - Number(clan.lastActiveAt || 0) < ttl && now - Number(base.lastUpkeepAt || 0) < ttl) continue;
    if (clan) clan.baseId = '';
    base.history.push({ type: 'npc_return', previousClanId: base.ownerClanId, at: now });
    base.ownerClanId = ''; base.modules = {}; base.moduleTiers = {}; base.lastWeeklyBenefitAt = 0;
    base.benefitCredits = {}; base.benefitOrderCooldowns = {}; released.push(base.id);
  }
  return released;
}

function installModule(storeInput = {}, clanId = '', baseId = '', socketId = '', moduleId = '', characterId = '', catalog = {}, now = Date.now()) {
  const store = sanitizeClanStore(storeInput); const clan = store.clans[clean(clanId)]; const base = store.bases[clean(baseId)];
  const profile = (catalog.modules || []).find(row => row.id === moduleId);
  if (!clan || !base || base.ownerClanId !== clan.id) return { ok: false, error: 'Эта база не принадлежит клану.' };
  if (!canManage(clan, characterId)) return { ok: false, error: 'Недостаточно прав.' };
  if (!profile || !(profile.allowedSockets || []).includes(socketId)) return { ok: false, error: 'Модуль не подходит к этой позиции.' };
  if (base.modules[socketId]) return { ok: false, error: 'Позиция уже занята.' };
  base.modules[socketId] = profile.id;
  base.moduleTiers[socketId] = { id: `${base.id}:${socketId}`, moduleId: profile.id, ...buildingTiers.normalizeBuildingState({}) };
  clan.lastActiveAt = now;
  return { ok: true, cost: { ...(profile.cost || {}) }, module: { socketId, moduleId: profile.id } };
}

function previewClanModuleUpgrade(store = {}, { clanId = '', baseId = '', socketId = '', characterId = '',
  catalog = DEFAULT_CATALOG, policy = buildingTiers.DEFAULT_POLICY, expectedFromTier } = {}) {
  const clan = store.clans?.[clean(clanId)], base = store.bases?.[clean(baseId)];
  if (!clan || !base || base.ownerClanId !== clan.id) return { ok: false, reason: 'ownership', error: 'Эта база не принадлежит клану.' };
  if (!canManage(clan, characterId)) return { ok: false, reason: 'permission', error: 'Недостаточно прав.' };
  const moduleId = base.modules?.[socketId], profile = (catalog.modules || []).find(row => row.id === moduleId);
  if (!profile?.allowedSockets?.includes(socketId)) return { ok: false, reason: 'module', error: 'Модуль не установлен в этой позиции.' };
  try {
    const quote = buildingTiers.previewUpgrade(moduleTierState(base, socketId), { policy, scope: 'clan', typeId: moduleId, expectedFromTier });
    return { ...quote, clanId: clan.id, baseId: base.id, socketId };
  } catch (_) { return { ok: false, reason: 'invalid-state', error: 'Повреждена история улучшений модуля.' }; }
}

function applyClanModuleUpgrade(store = {}, quote, { clanId = '', baseId = '', socketId = '', characterId = '',
  catalog = DEFAULT_CATALOG, policy = buildingTiers.DEFAULT_POLICY, paidCost, now = Date.now() } = {}) {
  if (quote?.clanId !== clanId || quote?.baseId !== baseId || quote?.socketId !== socketId)
    return { ok: false, reason: 'invalid-quote', error: 'Предложение относится к другой базе.' };
  const fresh = previewClanModuleUpgrade(store, { clanId, baseId, socketId, characterId, catalog, policy, expectedFromTier: quote?.fromTier });
  if (!fresh.ok) return fresh;
  const base = store.bases[baseId];
  const result = buildingTiers.applyUpgrade(moduleTierState(base, socketId), quote,
    { policy, scope: 'clan', typeId: fresh.typeId, paidCost });
  if (!result.ok) return result;
  const next = { ...base, modules: { ...base.modules }, moduleTiers: { ...base.moduleTiers, [socketId]: result.next },
    history: [...(base.history || []), { type: 'module_upgrade', socketId, moduleId: fresh.typeId,
      fromTier: result.fromTier, toTier: result.toTier, clanId, at: Number(now) }] };
  return { ...result, clanId, baseId, socketId, next };
}

function publicClanState(storeInput = {}, clanId = '', catalog = {}, policy = buildingTiers.DEFAULT_POLICY) {
  const store = sanitizeClanStore(storeInput); ensureBaseStates(store, catalog);
  const clan = store.clans[clean(clanId)] || null;
  return {
    clan: clan ? { id: clan.id, name: clan.name, members: Object.values(clan.members || {}), storage: { ...(clan.storage || {}) }, storageWeaponRuntime: Object.values(clan.storageRuntime || {}), baseId: clan.baseId, log: (clan.log || []).slice(-40) } : null,
    bases: (catalog.bases || []).map(profile => {
      const base = store.bases[profile.id];
      const moduleTiers = Object.fromEntries(Object.entries(base.modules || {}).map(([socketId, moduleId]) => {
        const state = moduleTierState(base, socketId);
        return [socketId, { ...state, effects: buildingTiers.effectsFor(policy, { scope: 'clan', typeId: moduleId,
          tier: state.buildingTier, legacyCraftMaxTier: state.legacyCraftMaxTier }),
          nextUpgrade: { ...buildingTiers.previewUpgrade(state, { policy, scope: 'clan', typeId: moduleId }), clanId: base.ownerClanId, baseId: base.id, socketId } }];
      }));
      return { ...profile, runtime: { ...base, modules: { ...base.modules }, moduleTiers,
        effects: clanModuleEffects(base, { policy, catalog }) }, ownerName: store.clans[base.ownerClanId]?.name || 'Нейтральный гарнизон' };
    }),
    moduleSockets: [...(catalog.moduleSockets || [])],
    modules: (catalog.modules || []).map(profile => ({ ...profile }))
  };
}

module.exports = { CLAN_STATE_VERSION, canManage, claimBase, ensureBaseStates, ensureClan, installModule,
  moduleTierState, clanModuleEffects, previewClanModuleUpgrade, applyClanModuleUpgrade,
  publicClanState, releaseInactiveBases, sanitizeClanStore };
