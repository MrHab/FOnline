'use strict';

// Bound transient strings to one owner row. The prepared buffers are immutable
// private snapshots, shared by the journal and component replacement writers.
// This retains the exact JSON document and transaction/recovery format.
function prepareJson(value, contextKey = '', { ownerCache, ownerVersion } = {}) {
  const chunks = [];
  let pending = '', bytes = 0;
  // Cached UTF-8 fragments avoid decoding/encoding the complete character
  // table again. Coalesce them to keep the vectored writer's buffer count
  // bounded, and copy into private output so callers cannot mutate the cache.
  let byteParts = [], partBytes = 0;
  const flushBytes = () => {
    if (!partBytes) return;
    chunks.push(Buffer.concat(byteParts, partBytes)); bytes += partBytes;
    byteParts = []; partBytes = 0;
  };
  const queueBytes = buffer => {
    if (partBytes && partBytes + buffer.length > 65536) flushBytes();
    byteParts.push(buffer); partBytes += buffer.length;
    if (partBytes >= 65536) flushBytes();
  };
  const flush = () => {
    if (!pending) return;
    const buffer = Buffer.from(pending, 'utf8');
    if (ownerCache) queueBytes(buffer);
    else { chunks.push(buffer); bytes += buffer.length; }
    pending = '';
  };
  const append = text => { pending += text; if (pending.length >= 65536) flush(); };
  const field = (key, row) => JSON.stringify({ [key]: row }).slice(1, -1);
  // Honor toJSON and non-object roots via the native serializer. Cycles and
  // BigInt fail before the writer receives any part of this snapshot.
  if (!value || Object.prototype.toString.call(value) !== '[object Object]' || typeof value.toJSON === 'function') {
    const fragment = field(contextKey, value);
    if (!fragment) throw new Error('Incomplete Kromka state journal');
    append(fragment.slice(JSON.stringify(contextKey).length + 1));
  } else {
    append('{'); let first = true;
    for (const key of Object.keys(value)) {
      const row = value[key];
      const partition = ['characters', 'accounts', 'users', 'sessions'].includes(key)
        && row && Object.prototype.toString.call(row) === '[object Object]' && typeof row.toJSON !== 'function';
      if (partition) {
        if (!first) append(','); first = false;
        append(JSON.stringify(key) + ':{'); let ownerFirst = true;
        for (const owner of Object.keys(row)) {
          const value = row[owner];
          const fragment = ownerCache && ownerVersion
            ? ownerCache.field(row, owner, value, ownerVersion(key, row, owner, value), () => field(owner, value), true)
            : field(owner, value);
          if (!fragment) continue;
          if (!ownerFirst) append(','); ownerFirst = false;
          if (Buffer.isBuffer(fragment)) { flush(); queueBytes(fragment); }
          else append(fragment);
        }
        append('}');
      } else {
        const fragment = field(key, row);
        if (!fragment) continue;
        if (!first) append(','); first = false; append(fragment);
      }
    }
    append('}');
  }
  flush();
  flushBytes();
  return { chunks, bytes, objectRoot: chunks[0]?.[0] === 123 };
}

function writeAllChunks(fs, fd, chunks) {
  // writevSync may legally complete only a prefix. Never publish a truncated
  // snapshot, including on filesystems which cap each vectored write.
  let index = 0, offset = 0;
  while (index < chunks.length) {
    const batch = chunks.slice(index, index + 256);
    if (offset) batch[0] = batch[0].subarray(offset);
    let written = fs.writevSync(fd, batch);
    if (!(written > 0)) throw new Error('State file write made no progress');
    while (index < chunks.length && written >= chunks[index].length - offset) {
      written -= chunks[index].length - offset; index++; offset = 0;
    }
    offset += written;
  }
}

module.exports = { prepareJson, writeAllChunks };
