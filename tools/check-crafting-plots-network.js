#!/usr/bin/env node
'use strict';

// Сетевая проверка участков города (экономика v3, библия 14.5) на настоящем
// сервере. Город станков не ставит: у свободного участка стоит табличка торгов,
// станок появляется только у того, кто выиграл участок, купил материалы и
// построил его сам. Станок переживает смену владельца, но строителю город
// возвращает зафиксированную авторскую стоимость материалов — один раз; снос не возвращает
// ничего.
// Дальше — прежние правила участка: арендатор назначает плату и работает
// бесплатно, гость платит арендатору, устаревшая плата отклоняется, аренда и
// постройка переживают перезапуск. Премиум тратит фокус на заказ у станка.

const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const zoneWalk = require('./lib/zone-walk');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const auction = require('../src/server/faction-market');
const accounts = {};

const LOCATION = 'scrapTown';
const BUILD_COST = require('../data/kromka/economy.json').plots.stationCosts.weapon_bench;
const qty = require('./lib/authoritative-quantity');

(async () => {
  await h.bootstrapCharacters(accounts);
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  const stateFor = role => saves.characters[users.users[accounts[role].login].id][accounts[role].characterId].state;
  // Раздолье — город-сектор: участки размечает конструктор городов.
  const city = zoneWalk.cityDefinition(LOCATION);
  const plot = (city.cityPlan.plots || []).find(row => row.open && row.district === 'workshop');
  assert(plot, 'в квартале мастерских нет свободного участка');
  const PLOT_ID = `${LOCATION}__${plot.id}`;
  const STATION_OBJECT = `station_${plot.id}`;
  const spot = zoneWalk.cityWorld(LOCATION, plot);
  const plannedMaster = require('../src/server/city-builder').cityStationObjects(
    { cityId: LOCATION, plots: [plot] }, [{ plotId: plot.id, station: 'weapon_bench' }],
    require('../data/zones/kit.json').prefabs).find(row => row.id === `master_${plot.id}`);
  // Цены — из каталога во всех тирах, как у сервера.
  const tieredItems = readTieredCatalogs(path.join(__dirname, '..', 'data')).itemCatalog.items;
  const knifePrice = tieredItems.find(row => row.id === 'knife').basePrice;

  const place = (role, dx, builder = false) => {
    const state = stateFor(role);
    state.currentLocationId = LOCATION;
    state.serverLocationContext = { locationId: LOCATION };
    state.inventory.silver = 1000;
    // Нож T1 куют из железной болванки и грубых досок; T2 — из материалов второго тира.
    state.inventory.metalBar = 4;
    state.inventory.plank = 4;
    state.inventory.metalBarT2 = 1;
    state.inventory.plankT2 = 1;
    // Материалы ровно на одну мастерскую — из текущего авторского каталога.
    if (builder) {
      for (const [id, amount] of Object.entries(BUILD_COST)) state.inventory[id] = (state.inventory[id] || 0) + amount;
    }
    state.player = { ...(state.player || {}), x: plannedMaster.position.x + dx, z: plannedMaster.position.z + 1.5 };
  };
  // Будущий владелец участка и гость стоят на самом участке.
  place('trade', -1, true);
  place('harvest', 1);
  // Третий участник торгов.
  place('target', 0);
  delete saves.craftingPlots;
  // Гость с премиумом и полным запасом фокуса.
  const focusCap = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'data', 'kromka', 'economy.json'))).accountSin.focus;
  saves.accounts = {
    [users.users[accounts.harvest.login].id]: {
      sin: 0, premiumUntil: Date.now() + 7 * 86400000, focus: focusCap.cap, focusUpdatedAt: Date.now()
    }
  };
  fs.writeFileSync(savesPath, JSON.stringify(saves));

  let masterActorId = '';
  const craft = (role, fee, requestId, extra = {}) => h.socketAck(accounts[role].socket, 'craftingStationUsed', {
    requestId, recipeId: 'knifecraft', station: 'weapon_bench', fee, locationId: LOCATION, stationObjectId: STATION_OBJECT, craftingNpcId: masterActorId, ...extra
  });
  const plotAction = (role, data) => h.socketAck(accounts[role].socket, 'craftingPlotAction', data);
  const plotOf = state => (state.plots || []).find(row => row.plotId === PLOT_ID);
  const MASTER_OBJECT = `master_${plot.id}`;
  const cityNow = async () => (await (await fetch(`${h.baseUrl()}/api/locations/${LOCATION}`)).json()).location;
  // Застроенный участок, как в Albion: мастерская ремесла и живой мастер у входа.
  // Город отдаётся с новой ревизией, а мастер стоит в комнате и ведёт к станку.
  const expectWorkshop = async (notice, when) => {
    const loc = await cityNow();
    const station = loc.objects.find(row => row.id === STATION_OBJECT);
    assert(station, `${when}: мастерской нет в городе`);
    assert.equal(station.prefab, 'plot_workshop_weapon', `${when}: на участке оружейная мастерская`);
    assert.equal(station.model, 'craftStationWeapon', `${when}: мастерская — оружейный станок для сервера`);
    assert(!loc.objects.some(row => String(row.id).startsWith(`${plot.id}_edge`)), `${when}: у застроенного участка остался забор`);
    const masterRow = loc.objects.find(row => row.id === MASTER_OBJECT);
    assert(masterRow, `${when}: у мастерской нет мастера`);
    assert.equal(masterRow.entity?.stationObjectId, STATION_OBJECT, `${when}: мастер ведёт к своему станку`);
    assert.equal(station.interactive.kind, 'workshopDecoration');
    assert.equal(station.interactive.craftingStations, undefined);
    assert.deepEqual(masterRow.entity.craftingStations, ['weapon_bench']);
    const gap = Math.hypot(masterRow.position.x - station.position.x, masterRow.position.z - station.position.z);
    // Игрок у мастера должен дотянуться до станка: сервер меряет до мастерской не дальше 4,6 м.
    assert(gap < 3.5, `${when}: мастер стоит у мастерской, а не в ${gap.toFixed(1)} м`);
    if (notice) {
      assert.equal(notice.locationId, LOCATION);
      assert.equal(notice.revision, loc.revision, `${when}: ревизия в уведомлении совпадает с городом`);
    }
    h.closeSocket(accounts.target);
    await h.connectAndJoin(accounts.target);
    const actor = (accounts.target.join.worldState?.enemies || []).find(row => row.stationObjectId === STATION_OBJECT);
    masterActorId = actor?.id || '';
    assert(actor && actor.hostileToPlayer === false, `${when}: живого мастера нет в комнате: ` + JSON.stringify((accounts.target.join.worldState?.enemies || []).map(row => [row.id, row.name, row.service, row.stationObjectId, Math.round(row.x), Math.round(row.z)])));
    assert(Math.hypot(actor.x - masterRow.position.x, actor.z - masterRow.position.z) < 1,
      `${when}: мастер встал не на своё место`);
    return loc;
  };
  const expectNoWorkshop = async when => {
    const loc = await cityNow();
    assert(!loc.objects.some(row => row.id === STATION_OBJECT || row.id === MASTER_OBJECT), `${when}: мастерская осталась в городе`);
    assert(!loc.objects.some(row => String(row.id).startsWith(`${plot.id}_edge`)), `${when}: ограда перекрывает подход к свободному участку`);
    const board = loc.objects.find(row => row.id === `${plot.id}_board`);
    assert.equal(board?.interactive?.kind, 'plotBoard', `${when}: у свободного участка должна быть табличка торгов`);
    h.closeSocket(accounts.target);
    await h.connectAndJoin(accounts.target);
    assert(!(accounts.target.join.worldState?.enemies || []).some(row => row.stationObjectId === STATION_OBJECT),
      `${when}: мастер снесённой мастерской остался в комнате`);
  };

  await h.startServer();
  try {
    for (const role of ['trade', 'harvest', 'target']) await h.connectAndJoin(accounts[role]);

    // --- пустой участок: станка нет, и заказывать негде ------------------------------
    const first = await plotAction('trade', { action: 'state' });
    assert(first.ok, JSON.stringify(first));
    assert(first.plots.length >= 16, 'город размечен участками: ' + first.plots.length);
    const free = plotOf(first);
    assert(free, 'участок квартала мастерских есть в снимке: ' + JSON.stringify(first.plots).slice(0, 300));
    assert.equal(free.leased, false);
    assert.equal(free.station, '', 'на свободном участке станка нет');
    assert.equal(free.auction.open, true);
    assert(!JSON.stringify(first.plots).includes(accounts.trade.characterId), 'снимок участков не раскрывает id персонажей');
    const nothingToUse = await craft('harvest', 1, 'craft-empty');
    assert(!nothingToUse.ok, 'на пустом участке заказывать нечего: ' + JSON.stringify(nothingToUse).slice(0, 200));
    console.log('PASS an empty plot has no station and no orders');

    // --- торги --------------------------------------------------------------------
    const low = await plotAction('trade', { action: 'bid', plotId: PLOT_ID, amount: 50, requestId: 'bid-low' });
    assert(!low.ok && /не меньше 100/.test(low.error), JSON.stringify(low));
    const bidA = await plotAction('trade', { action: 'bid', plotId: PLOT_ID, amount: 100, requestId: 'bid-a' });
    assert(bidA.ok, JSON.stringify(bidA).slice(0, 300));
    assert.equal(qty(bidA.self, 'silver'), 900, 'ставка списана');
    assert.equal(plotOf(bidA).auction.leading, true);
    const bidC = await plotAction('target', { action: 'bid', plotId: PLOT_ID, amount: 105, requestId: 'bid-c' });
    assert(bidC.ok, JSON.stringify(bidC).slice(0, 300));
    const refunded = await plotAction('trade', { action: 'state' });
    assert.equal(qty(refunded.self, 'silver'), 1000, 'перебитая ставка вернулась');
    assert.equal(plotOf(refunded).auction.leading, false);
    // Перебитый участник вышел из игры: его возврат дождётся следующего входа.
    h.closeSocket(accounts.target);
    await new Promise(resolve => setTimeout(resolve, 300));
    const bidA2 = await plotAction('trade', { action: 'bid', plotId: PLOT_ID, amount: 120, requestId: 'bid-a2' });
    assert(bidA2.ok);
    const replay = await plotAction('trade', { action: 'bid', plotId: PLOT_ID, amount: 120, requestId: 'bid-a2' });
    assert(replay.ok && qty(replay.self, 'silver') === 880, 'повтор запроса не списывает второй раз');
    console.log('PASS lease auction bids and refunds');
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer();
  }

  // Торги закончились: переносим их конец в прошлое, как будто прошли сутки.
  const midway = JSON.parse(fs.readFileSync(savesPath));
  assert.equal(midway.craftingPlots.plots[PLOT_ID].bid.amount, 120, 'ставка сохранена');
  assert.equal(midway.craftingPlots.payouts?.[accounts.target.characterId], 105, 'возврат ушедшего игрока ждёт его');
  midway.craftingPlots.plots[PLOT_ID].auctionEndsAt = Date.now() - 1000;
  fs.writeFileSync(savesPath, JSON.stringify(midway));

  await h.startServer();
  try {
    for (const role of ['trade', 'harvest', 'target']) await h.connectAndJoin(accounts[role]);
    const refund = await plotAction('target', { action: 'state' });
    assert.equal(qty(refund.self, 'silver'), 1000, 'вернувшийся участник получил возврат ставки');

    // --- участок выигран: теперь на нём строят станок ------------------------------
    const leased = await plotAction('trade', { action: 'state' });
    const mine = plotOf(leased);
    assert.equal(mine.leased, true, 'победитель торгов стал владельцем участка');
    assert.equal(mine.mine, true);
    assert.equal(mine.feePct, 0.05);
    assert(mine.leaseEndsAt > Date.now() + 6 * 86400000);
    const strangerBuild = await plotAction('harvest', { action: 'build', plotId: PLOT_ID, station: 'weapon_bench', requestId: 'build-guest' });
    assert(!strangerBuild.ok && /другой игрок/.test(strangerBuild.error), 'чужой участок не застроить: ' + JSON.stringify(strangerBuild).slice(0, 200));
    const nonsense = await plotAction('trade', { action: 'build', plotId: PLOT_ID, station: 'pottery', requestId: 'build-bad' });
    assert(!nonsense.ok, 'строят только станки из списка');
    const poor = await plotAction('harvest', { action: 'state' });
    const price = poor.stationCosts.weapon_bench;
    assert(price && price.worth > 0, 'цена станка видна: ' + JSON.stringify(poor.stationCosts));
    assert.deepEqual(price.cost, BUILD_COST);
    assert.equal(poor.stationRefundPct, 0.5, 'город возвращает половину');
    const materialsBefore = (await plotAction('trade', { action: 'state' })).self;
    await expectNoWorkshop('до постройки');
    // Игрок в городе узнаёт о постройке сразу: клиент перечитает мастерские.
    const revisionNotice = new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('после постройки не пришёл locationRevision')), 5000);
      accounts.harvest.socket.once('locationRevision', payload => { clearTimeout(timer); resolve(payload); });
    });
    const built = await plotAction('trade', { action: 'build', plotId: PLOT_ID, station: 'weapon_bench', requestId: 'build-1' });
    assert(built.ok && plotOf(built).station === 'weapon_bench', 'станок построен: ' + JSON.stringify(built).slice(0, 300));
    for (const [id, amount] of Object.entries(BUILD_COST)) assert.equal(qty(built.self, id), qty(materialsBefore, id) - amount, 'постройка забрала ' + id);
    assert.equal(qty(built.self, 'weaponParts'), 0, 'постройка забрала оружейные части');
    assert.equal(plotOf(built).stationMine, true, 'станок числится за строителем');
    await expectWorkshop(await revisionNotice, 'после постройки');
    console.log('PASS the built plot gets a workshop and its master, and players in the city hear of it');
    const twice = await plotAction('trade', { action: 'build', plotId: PLOT_ID, station: 'tool_bench', requestId: 'build-2' });
    assert(!twice.ok && /уже стоит/.test(twice.error), 'второй станок на участок не ставят');
    const brokeBuild = await plotAction('harvest', { action: 'build', plotId: PLOT_ID, station: 'weapon_bench', requestId: 'build-poor' });
    assert(!brokeBuild.ok, 'чужой участок не застроить');
    console.log('PASS the plot owner pays materials and builds a station, nobody else does');

    // --- плата за работу у чужого станка ------------------------------------------
    const guestView = plotOf(await plotAction('harvest', { action: 'state' }));
    assert.equal(guestView.mine, false);
    assert.equal(guestView.lesseeName.length > 0, true);
    const stranger = await plotAction('harvest', { action: 'setFee', plotId: PLOT_ID, feePct: 0.1, requestId: 'fee-guest' });
    assert(!stranger.ok, 'чужой не назначает плату');
    const setFee = await plotAction('trade', { action: 'setFee', plotId: PLOT_ID, feePct: 0.2, requestId: 'fee-1' });
    assert(setFee.ok && plotOf(setFee).feePct === 0.2, JSON.stringify(setFee).slice(0, 300));
    const tooHigh = await plotAction('trade', { action: 'setFee', plotId: PLOT_ID, feePct: 0.5, requestId: 'fee-2' });
    assert(!tooHigh.ok);

    const own = await craft('trade', 0, 'craft-own');
    assert(own.ok && own.fee === 0, 'владелец работает бесплатно: ' + JSON.stringify(own).slice(0, 200));
    // Опыт профессии за изделие: по 20 за каждую единицу материала T1 (болванка + доски).
    assert.equal(own.profession?.id, 'craftMelee', 'нож качает кузнеца холодного оружия: ' + JSON.stringify(own.profession));
    assert.equal(own.profession?.gained, 40, 'опыт — по единицам тирового материала');
    // Нож T2 требует уровень 10 «Кузнеца холодного оружия»: материалы есть, навыка нет.
    const tierTwo = await craft('trade', 0, 'craft-tier-2', { recipeId: 'knifecraftT2' });
    assert(!tierTwo.ok && tierTwo.requiredBuildingTier === 2, 'станок T1 не выполняет рецепт T2: ' + JSON.stringify(tierTwo).slice(0, 200));
    assert.equal(qty(tierTwo.self || own.self, 'metalBarT2'), 1, 'отказ по навыку не тратит материалы');
    console.log('PASS crafting through the master grants profession xp; a T1 workshop refuses a T2 recipe');
    const ownerSilver = qty(own.self, 'silver');
    const lesseeFee = feeFor(knifePrice, 0.2);
    const stale = await craft('harvest', feeFor(knifePrice, 0.05), 'craft-stale');
    assert(!stale.ok && stale.requiredFee === lesseeFee, 'устаревшая плата отклоняется: ' + JSON.stringify(stale).slice(0, 200));
    const guest = await craft('harvest', lesseeFee, 'craft-guest', { useFocus: true });
    assert(guest.ok && guest.fee === lesseeFee, JSON.stringify(guest).slice(0, 300));
    const focusCost = Math.max(focusCap.minCost, Math.ceil(knifePrice * focusCap.costPerValue));
    assert.equal(guest.focusSpent, focusCost, 'премиум тратит фокус на заказ: ' + JSON.stringify(guest.self.account));
    const ownerAfter = await plotAction('trade', { action: 'state' });
    assert.equal(qty(ownerAfter.self, 'silver'), ownerSilver + lesseeFee, 'плата гостя дошла до владельца участка');
    console.log('PASS lessee fee paid to the plot owner (' + lesseeFee + ')');
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer();
  }

  const saved = JSON.parse(fs.readFileSync(savesPath)).craftingPlots.plots[PLOT_ID];
  assert.equal(saved.lessee.characterId, accounts.trade.characterId, 'аренда сохранена');
  assert.equal(saved.station, 'weapon_bench', 'построенный станок сохранён');
  assert.equal(saved.stationOwner.characterId, accounts.trade.characterId, 'строитель станка сохранён');
  assert.deepEqual(saved.stationCost, BUILD_COST, 'материалы станка сохранены');
  const basePrice = id => Number(tieredItems.find(row => row.id === id).basePrice);
  const buildingWorth = Object.entries(BUILD_COST).reduce((sum, [id, amount]) => sum + basePrice(id) * amount, 0);
  const refund = Math.floor(buildingWorth * 0.5);
  assert.equal(saved.stationRefund.version, 1);
  assert.equal(saved.stationRefund.amount, refund, 'компенсация фиксируется при реальной постройке');
  assert.equal(saved.stationRefund.source, 'builtAuthored');
  assert.deepEqual(saved.stationRefund.prices, Object.fromEntries(Object.keys(BUILD_COST).map(id => [id, basePrice(id)])));
  assert.match(saved.stationRefund.generation, /^[a-f0-9-]{36}$/);
  assert.equal(saved.feePct, 0.2);
  assert.equal(saved.earned, feeFor(knifePrice, 0.2));

  // --- участок ушёл другому: станок остался, строителю вернули половину ---------
  const handover = JSON.parse(fs.readFileSync(savesPath));
  const plotRow = handover.craftingPlots.plots[PLOT_ID];
  plotRow.leaseEndsAt = Date.now() - 1000;
  plotRow.bid = { characterId: accounts.harvest.characterId, name: 'Гость', amount: 500, at: Date.now() - 2000 };
  plotRow.auctionEndsAt = Date.now() - 1000;
  // A high, unexecuted order used to revalue every ingredient of the station.
  // This synthetic funded order stays entirely inside the isolated test save.
  const spoofBook = auction.normalizeMarketStore(handover.markets.books[LOCATION]);
  const spoof = auction.placeBuyOrder(spoofBook, { ownerCharacterId: accounts.target.characterId,
    ownerName: 'Bid fixture', itemId: 'scrap', qty: 1, price: 100000, durationMs: 86400000 });
  assert.equal(spoof.ok, true);
  assert.equal(auction.bestPrice(spoofBook, 'scrap', 'buy'), 100000);
  handover.markets.books[LOCATION] = spoofBook;
  fs.writeFileSync(savesPath, JSON.stringify(handover));

  await h.startServer();
  try {
    for (const role of ['trade', 'harvest']) await h.connectAndJoin(accounts[role]);
    // Постройка живёт в сохранениях: после перезапуска город собирается уже с ней.
    await expectWorkshop(null, 'после перезапуска');
    const builder = await plotAction('trade', { action: 'state' });
    assert.equal(builder.payout, refund, `строителю вернулась половина: ${refund}, пришло ${builder.payout}`);
    assert.equal(builder.stationCosts.weapon_bench.worth, buildingWorth,
      'неисполненный ордер не влияет на авторскую оценку сервера');
    const lost = plotOf(builder);
    assert.equal(lost.mine, false, 'участок больше не его');
    assert.equal(lost.station, 'weapon_bench', 'станок остался на участке');
    assert.equal(lost.stationMine, false, 'станок больше не числится за прежним строителем');
    const again = await plotAction('trade', { action: 'state' });
    assert.equal(again.payout, 0, 'возврат приходит один раз');

    const heir = plotOf(await plotAction('harvest', { action: 'state' }));
    assert.equal(heir.mine, true, 'участок у победителя торгов');
    assert.equal(heir.station, 'weapon_bench', 'станок достался ему даром');
    assert.equal(heir.stationMine, false, 'он за станок не платил');
    const scrapBeforeDemolish = qty((await plotAction('harvest', { action: 'state' })).self, 'scrap');
    const razed = await plotAction('harvest', { action: 'demolish', plotId: PLOT_ID, requestId: 'raze-1' });
    assert(razed.ok && plotOf(razed).station === '', 'станок снесён: ' + JSON.stringify(razed).slice(0, 300));
    assert.equal(qty(razed.self, 'scrap'), scrapBeforeDemolish, 'снос ничего не возвращает');
    await expectNoWorkshop('после сноса');
    const nothing = await plotAction('harvest', { action: 'demolish', plotId: PLOT_ID, requestId: 'raze-2' });
    assert(!nothing.ok && /нечего сносить/.test(nothing.error), 'сносить второй раз нечего');
    console.log('PASS the station outlives its builder, who gets half back once, and the heir razes it for nothing');
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer();
  }

  const razedSave = JSON.parse(fs.readFileSync(savesPath)).craftingPlots.plots[PLOT_ID];
  assert.equal(razedSave.station, '', 'снесённый станок не вернулся после перезапуска');
  assert.equal(razedSave.stationRefund, undefined, 'снос не сохраняет новое право компенсации');
  assert.equal(razedSave.lessee.characterId, accounts.harvest.characterId, 'участок остался за новым владельцем');
  h.cleanupSync();
  console.log('Crafting plots network OK: real paid construction freezes authored compensation; restart and unexecuted high bids cannot revalue it; handover pays once and demolition removes the entitlement. Lease, guest fees, workshop and master remain functional.');
})().catch(error => {
  console.error(error);
  console.error(h.serverLogs?.().slice(-3000));
  h.cleanupSync();
  process.exit(1);
});

// Плата участка — как на сервере: доля стоимости вверх, не меньше комиссии рецепта (1).
function feeFor(price, pct) {
  return Math.max(1, Math.ceil(Number((price * pct).toFixed(6))));
}
