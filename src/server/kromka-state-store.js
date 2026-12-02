'use strict';

const { randomUUID } = require('node:crypto');
const { isDeepStrictEqual } = require('node:util');
const path = require('node:path');
const { prepareJson } = require('./prepared-json');
const LEGACY_SCHEMA = 'kromka-state-transaction-v1';
const SCHEMA = 'kromka-state-transaction-v2';
const own = (value, key) => Object.prototype.hasOwnProperty.call(value, key);
const record = value => value !== null && typeof value === 'object' && !Array.isArray(value);
const uuid = value => typeof value === 'string'
  && /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(value);

function createKromkaStateStore(options = {}) {
  const fs = options.fs, writeJsonAtomic = options.writeJsonAtomic;
  // Optional byte-preserving writer, backed by the same atomic replacement
  // primitive. Object-only writers retain the original parsed-snapshot path.
  const writeSerializedJsonAtomic = options.writeSerializedJsonAtomic;
  const writePreparedJsonAtomic = options.writePreparedJsonAtomic;
  const ownerVersion = options.ownerJsonVersion;
  if (ownerVersion !== undefined && typeof ownerVersion !== 'function')
    throw new TypeError('ownerJsonVersion must be a function');
  const ownerCache = ownerVersion ? new (require('./owner-json-cache').OwnerJsonCache)({
    verify: options.verifyOwnerJsonCache === true }) : null;
  if (writePreparedJsonAtomic !== undefined && typeof writePreparedJsonAtomic !== 'function')
    throw new TypeError('writePreparedJsonAtomic must be a function');
  if (writeSerializedJsonAtomic !== undefined && typeof writeSerializedJsonAtomic !== 'function')
    throw new TypeError('writeSerializedJsonAtomic must be a function');
  const journalFile = String(options.journalFile || ''), usersFile = String(options.usersFile || '');
  const savesFile = String(options.savesFile || ''), worldFile = String(options.worldFile || '');
  const dangerEcologyFile = String(options.dangerEcologyFile || '');
  const durableIntent = options.durableIntent === true;
  const onDeferredWriteError = typeof options.onDeferredWriteError === 'function' ? options.onDeferredWriteError : null;
  if (!fs || typeof writeJsonAtomic !== 'function' || !journalFile || !usersFile || !savesFile)
    throw new TypeError('fs, writeJsonAtomic, journalFile, usersFile and savesFile are required');
  const files = [journalFile, usersFile, savesFile, ...(worldFile ? [worldFile] : []),
    ...(dangerEcologyFile ? [dangerEcologyFile] : [])]
    .map(file => process.platform === 'win32' ? path.resolve(file).toLowerCase() : path.resolve(file));
  if (new Set(files).size !== files.length) throw new TypeError('State store files must be distinct');

  let busy = false, pendingRecovery = fs.existsSync(journalFile);
  const stats = { commits: 0, recoveries: 0, errors: 0, deferredWrites: 0, recoveryErrors: 0,
    callbackErrors: 0, lastCommitMs: 0, maxCommitMs: 0, serializedCommits: 0, lastRecoveredAt: 0 };

  function refreshPending() {
    try { pendingRecovery = fs.existsSync(journalFile); }
    catch { pendingRecovery = true; }
    return pendingRecovery;
  }

  function validate(entry, encoded = null) {
    if (!record(entry) || ![LEGACY_SCHEMA, SCHEMA].includes(entry.schema))
      throw new Error('Unsupported Kromka state transaction journal');
    const allowed = new Set(['schema', 'transactionId', 'createdAt', 'scope', 'users', 'saves',
      ...(entry.schema === SCHEMA ? ['world', 'dangerEcology', 'components'] : [])]);
    if (Object.keys(entry).some(key => !allowed.has(key))) throw new Error('Unsupported Kromka journal field');
    const payload = ['world', 'dangerEcology', 'saves', 'users'].filter(key => own(encoded || entry, key));
    // `encoded` is private output of native JSON.stringify in commit, never
    // caller-supplied JSON. Its first byte proves the normalized root is an
    // object; syntax has already been produced by the JSON encoder. Disk input
    // always takes the ordinary full parse and validation path.
    if (!payload.length || payload.some(key => encoded
      ? (typeof encoded[key] === 'string' ? encoded[key][0] !== '{' : !encoded[key].objectRoot)
      : !record(entry[key])))
      throw new Error('Incomplete Kromka state journal');
    if (entry.schema === SCHEMA && !isDeepStrictEqual(entry.components, payload))
      throw new Error('Incomplete Kromka state journal components');
    if (payload.includes('world') && !worldFile) throw new Error('World snapshot requires a configured worldFile');
    if (payload.includes('dangerEcology') && !dangerEcologyFile)
      throw new Error('Ecology snapshot requires a configured dangerEcologyFile');
    if (entry.schema === SCHEMA && (!uuid(entry.transactionId)
      || !Number.isSafeInteger(entry.createdAt) || entry.createdAt < 0
      || typeof entry.scope !== 'string' || entry.scope.length > 64))
      throw new Error('Invalid Kromka state journal metadata');
    // Legacy journals can predate metadata, but malformed supplied metadata
    // is not silently accepted as an unrelated snapshot.
    if (entry.schema === LEGACY_SCHEMA && ((own(entry, 'transactionId')
      && (typeof entry.transactionId !== 'string' || !entry.transactionId.length))
      || (own(entry, 'createdAt') && (!Number.isSafeInteger(entry.createdAt) || entry.createdAt < 0))
      || (own(entry, 'scope') && (typeof entry.scope !== 'string' || entry.scope.length > 64))))
      throw new Error('Invalid legacy Kromka state journal metadata');
    return entry;
  }

  function writePrepared(file, value, serializedJson) {
    if (writePreparedJsonAtomic && serializedJson?.chunks)
      writePreparedJsonAtomic(file, serializedJson.chunks);
    else if (writeSerializedJsonAtomic && typeof serializedJson === 'string')
      writeSerializedJsonAtomic(file, serializedJson);
    else writeJsonAtomic(file, value, { serializedJson });
  }

  const componentFiles = [['world', worldFile], ['dangerEcology', dangerEcologyFile], ['saves', savesFile], ['users', usersFile]];
  function replay(entry, encoded = {}) {
    for (const [key, file] of componentFiles) if (own(entry, key) || own(encoded, key))
      writePrepared(file, entry[key], encoded[key]);
  }

  function removeJournal() {
    if (fs.existsSync(journalFile)) fs.unlinkSync(journalFile);
    pendingRecovery = false;
  }

  function recoverJournal() {
    if (!fs.existsSync(journalFile)) { pendingRecovery = false; return false; }
    pendingRecovery = true;
    const entry = validate(JSON.parse(fs.readFileSync(journalFile, 'utf8')));
    replay(entry);
    removeJournal();
    stats.recoveries++;
    stats.lastRecoveredAt = Date.now();
    return true;
  }

  function recover() {
    if (busy) throw new Error('Kromka state transaction is already in progress');
    busy = true;
    try { return recoverJournal(); }
    catch (error) { stats.errors++; stats.recoveryErrors++; refreshPending(); throw error; }
    finally { busy = false; }
  }

  function accepted(startedAt) {
    stats.commits++;
    stats.lastCommitMs = Math.max(0, Date.now() - startedAt);
    stats.maxCommitMs = Math.max(stats.maxCommitMs, stats.lastCommitMs);
    if (writeSerializedJsonAtomic || writePreparedJsonAtomic) stats.serializedCommits++;
    return true;
  }

  function commit(snapshot = {}, scope = 'runtime') {
    if (busy) throw new Error('Kromka state transaction is already in progress');
    if (!record(snapshot)) throw new TypeError('Kromka state snapshot must be an object');
    const payload = ['world', 'dangerEcology', 'saves', 'users'].filter(key => own(snapshot, key));
    if (!payload.length) return false;
    const startedAt = Date.now();
    let prepared = false, phase = 'recovery', entry;
    busy = true;
    try {
      // A blocked previous intent is never overwritten by a newer request.
      recoverJournal();
      phase = 'prepare';
      const raw = { schema: SCHEMA, transactionId: randomUUID(), createdAt: startedAt,
        scope: String(scope || 'runtime').slice(0, 64), components: payload };
      for (const key of payload) raw[key] = snapshot[key];
      // Freeze the full JSON representation before the commit point. Circular
      // or unserializable payloads fail before any durable intent is created.
      // Each component is encoded once, with the same toJSON(key) context as
      // the journal object. Reuse those immutable bytes for file replacement;
      // the immutable bytes freeze the complete snapshot before publication.
      const encoded = {}, fragments = [];
      for (const key of payload) {
        if (writePreparedJsonAtomic) {
          encoded[key] = prepareJson(raw[key], key, ownerCache ? { ownerCache,
            ownerVersion: (partitionKey, partition, owner, value) => ownerVersion(key, partitionKey, partition, owner, value) } : {});
          continue;
        }
        const fragment = JSON.stringify({ [key]: raw[key] }).slice(1, -1);
        if (!fragment) continue;
        encoded[key] = fragment.slice(JSON.stringify(key).length + 1);
        fragments.push(fragment);
      }
      const metadata = { schema: raw.schema, transactionId: raw.transactionId, createdAt: raw.createdAt,
        scope: raw.scope, components: raw.components };
      const serializedJson = writePreparedJsonAtomic ? { chunks: [
        Buffer.from(JSON.stringify(metadata).slice(0, -1)),
        ...payload.flatMap(key => [Buffer.from(',' + JSON.stringify(key) + ':'), ...encoded[key].chunks]),
        Buffer.from('}') ] }
        : JSON.stringify(metadata).slice(0, -1) + (fragments.length ? ',' + fragments.join(',') : '') + '}';
      entry = writeSerializedJsonAtomic || writePreparedJsonAtomic
        ? validate(metadata, encoded)
        : validate(JSON.parse(serializedJson));
      if (payload.some(key => !own(encoded, key))) throw new Error('Incomplete Kromka state journal');
      try {
        writePrepared(journalFile, entry, serializedJson);
        prepared = true;
        pendingRecovery = true;
      } catch (error) {
        // A writer can throw after its rename succeeded. Accept only this
        // exact UUID and complete validated snapshot, never just any journal.
        if (refreshPending()) {
          try {
            const disk = validate(JSON.parse(fs.readFileSync(journalFile, 'utf8')));
            prepared = disk.transactionId === entry.transactionId
              && isDeepStrictEqual(disk, writePreparedJsonAtomic
                ? validate(JSON.parse(Buffer.concat(serializedJson.chunks).toString('utf8')))
                : writeSerializedJsonAtomic ? validate(JSON.parse(serializedJson)) : entry);
          } catch { prepared = false; }
        }
        throw error;
      }
      phase = 'replay';
      replay(entry, encoded);
      removeJournal();
      return accepted(startedAt);
    } catch (error) {
      stats.errors++;
      if (phase === 'recovery') stats.recoveryErrors++;
      refreshPending();
      if (!durableIntent || !prepared) throw error;
      stats.deferredWrites++;
      if (onDeferredWriteError) {
        try {
          const notification = onDeferredWriteError(error, { transactionId: entry.transactionId, scope: entry.scope,
            pendingRecovery });
          if (notification && typeof notification.then === 'function')
            Promise.resolve(notification).catch(() => { stats.callbackErrors++; });
        }
        catch { stats.callbackErrors++; }
      }
      return accepted(startedAt);
    } finally {
      busy = false;
    }
  }

  // Packet guards read a cached flag; disk probing is confined to actual
  // commits/recovery, rather than every movement or interaction packet.
  function needsRecovery() { return pendingRecovery; }
  function metrics() { return { ...stats, pendingRecovery, busy,
    ...(ownerCache ? { ownerJsonCache: ownerCache.metrics() } : {}) }; }
  return { commit, metrics, recover, needsRecovery };
}

module.exports = { createKromkaStateStore };
