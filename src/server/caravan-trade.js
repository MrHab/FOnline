'use strict';

const TRADE_MS = 60000;
const COOLDOWN_MS = 60000;

function activeTrade(actor, now = Date.now()) {
  return !!actor?.caravanTradePlayerId && Number(actor.caravanTradeUntil || 0) > now;
}

function beginTrade(actor, playerId, now = Date.now()) {
  if (activeTrade(actor, now)) {
    if (actor.caravanTradePlayerId === playerId)
      return { ok: true, until: actor.caravanTradeUntil, resumed: true };
    return { ok: false, error: 'Караванщик уже торгует с другим игроком.' };
  }
  if (Number(actor?.caravanTradeCooldownUntil || 0) > now)
    return { ok: false, error: 'Караванщик продолжает путь. Подождите перед новой торговлей.' };
  actor.caravanTradePlayerId = playerId;
  actor.caravanTradeUntil = now + TRADE_MS;
  return { ok: true, until: actor.caravanTradeUntil, resumed: false };
}

function endTrade(actor, now = Date.now()) {
  if (!actor?.caravanTradePlayerId) return '';
  const playerId = actor.caravanTradePlayerId;
  actor.caravanTradePlayerId = '';
  actor.caravanTradeUntil = 0;
  actor.caravanTradeCooldownUntil = Math.max(Number(actor.caravanTradeCooldownUntil || 0), now + COOLDOWN_MS);
  return playerId;
}

module.exports = { TRADE_MS, COOLDOWN_MS, activeTrade, beginTrade, endTrade };
