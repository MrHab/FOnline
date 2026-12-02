'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const plugin = fs.readFileSync(path.resolve(__dirname, '../unity-client/Assets/Plugins/WebGL/RoaPerformanceDiagnostics.jslib'), 'utf8');
const library = {}, location = {search: '', hash: ''};
vm.runInNewContext(plugin, {
  URLSearchParams, window: {location}, LibraryManager: {library},
  mergeInto: (target, additions) => Object.assign(target, additions)
}, {timeout: 1000, filename: 'RoaPerformanceDiagnostics.jslib'});
const flags = library.RoaWebGl_DiagnosticFlags;
assert.equal(typeof flags, 'function');
const cases = [
  ['', '', 0], ['?roaperf=1', '', 1], ['', '#roaperf=1', 1],
  ['?roadebug=1', '', 2], ['', '#roadebug=1', 2], ['?roaperf=1', '#roadebug=1', 3],
  ['?roaperf=0', '#roaperf=1', 1], ['?roaperf=true&roadebug=false', '', 0],
  ['?xroaperf=1&roadebugger=1', '#section-roaperf=1', 0],
  ['?roaperf=10', '#roadebug=01', 0], ['?unrelated=roadebug%3D1', '', 0],
  ['', '', 0]
];
for (const [search, hash, expected] of cases) {
  location.search = search; location.hash = hash;
  assert.equal(flags(), expected, 'Live diagnostics flags: ' + search + hash);
}
console.log(JSON.stringify({status:'PASS_WEBGL_DIAGNOSTIC_FLAG_BEHAVIOUR', cases:cases.length,
  liveLocationChangesObserved:true, browserOrUnityFPSMeasured:false}));
