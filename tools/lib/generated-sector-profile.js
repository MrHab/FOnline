'use strict';

const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const output = path.join(__dirname, '../../unity-client/Assets/Resources/RealmOfAshes/RuntimeSectors');
const digest = value => createHash('sha256').update(JSON.stringify(value)).digest('hex');

function verifyGeneratedSectorProfile(profile) {
  assert(/^[A-Za-z0-9_]+$/.test(profile.locationId), 'Invalid runtime sector location');
  const file = path.join(output, profile.locationId + '.json');
  // Unity generates this mirror locally. A clean checkout has the canonical input.
  if (fs.existsSync(file)) {
    const generated = JSON.parse(fs.readFileSync(file, 'utf8'));
    assert.equal(digest(generated), digest(profile), profile.locationId + ': generated Unity profile differs from its source');
  }
}

module.exports = { verifyGeneratedSectorProfile };
