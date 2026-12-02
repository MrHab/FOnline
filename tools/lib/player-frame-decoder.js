'use strict';
const assert = require('node:assert/strict');
const { gunzipSync } = require('node:zlib');
function playerFrameRows(payload, identities) {
  if (Array.isArray(payload.players)) return identities ? payload.players.map(row => {
    if (typeof row[0] !== 'number') return row;
    const id = identities.get(row[0]); assert(id, 'Movement identity was not published');
    return [id, ...row.slice(1)];
  }) : payload.players;
  assert.equal(typeof payload.playersGzip, 'string', 'Movement frame has neither plain nor packed rows');
  const json = gunzipSync(Buffer.from(payload.playersGzip, 'base64'), { maxOutputLength: 256 * 1024 });
  assert.equal(json.length, payload.playersBytes, 'Movement frame decoded length differs');
  const rows = JSON.parse(json.toString('utf8'));
  assert(Array.isArray(rows), 'Movement frame must decode to an array');
  return rows;
}
module.exports = { playerFrameRows };
