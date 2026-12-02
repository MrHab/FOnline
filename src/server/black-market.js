'use strict';
// Compatibility surface: one book shared by hub, caravans, rewards and supplies.
const market = require('./reward-market');
const defaults = market.normalizeConfig();
function blackMarketUnitPrice(state, config, basePrice = 0, condition = 100, capShare = 0, itemId = '') {
  if (condition < 100) return 0;
  return itemId ? market.itemPrice(state, config, itemId, basePrice)
    : Math.max(1, Math.floor(basePrice * config.priceShare));
}
module.exports = {
  BLACK_MARKET_VERSION: market.VERSION,
  DEFAULT_BLACK_MARKET_CONFIG: defaults,
  normalizeBlackMarketConfig: market.normalizeConfig,
  normalizeBlackMarketState: market.normalizeState,
  serializeBlackMarketState: state => JSON.parse(JSON.stringify(state)),
  blackMarketUnitPrice,
  quoteBlackMarketSale: market.quoteSale,
  applyBlackMarketSale: market.applySale,
  fundBlackMarket: market.fund,
  takeBlackMarketLoot: market.takeLoot,
  decayBlackMarket: market.tick,
  blackMarketFatigueFactor: () => 1,
  publicBlackMarketState: market.publicState,
  bandIndex: () => 0
};
