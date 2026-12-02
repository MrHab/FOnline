'use strict';

// Session identities are assigned when the row is inserted. Touching timestamps
// or socket leases does not invalidate the login index. Replacing/deleting a
// session updates it immediately, including rollback and expired-session cleanup.
function createSessionIndex(input = {}) {
  const byLogin = new Map();
  const add = (token, row) => {
    if (!row || typeof row !== 'object') return;
    const login = row.login;
    if (!byLogin.has(login)) byLogin.set(login, new Set());
    byLogin.get(login).add(token);
  };
  const remove = (token, row) => {
    const tokens = byLogin.get(row?.login);
    if (tokens) { tokens.delete(token); if (!tokens.size) byLogin.delete(row.login); }
  };
  for (const token of Object.keys(input)) add(token, input[token]);
  const sessions = new Proxy(input, {
    set(target, token, value) {
      const previous = target[token], ok = Reflect.set(target, token, value);
      if (ok) { remove(token, previous); add(token, target[token]); }
      return ok;
    },
    deleteProperty(target, token) {
      const previous = target[token], ok = Reflect.deleteProperty(target, token);
      if (ok) remove(token, previous);
      return ok;
    },
    defineProperty(target, token, descriptor) {
      const previous = target[token], ok = Reflect.defineProperty(target, token, descriptor);
      if (ok) { remove(token, previous); add(token, target[token]); }
      return ok;
    }
  });
  return { sessions, entries(login = '') {
    if (!login) return Object.entries(input);
    return [...(byLogin.get(login) || [])].map(token => [token, input[token]]);
  } };
}

module.exports = { createSessionIndex };
