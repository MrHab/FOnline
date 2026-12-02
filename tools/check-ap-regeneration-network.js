'use strict';
const h=require('./check-combat-runtime');
const accounts={};
(async()=>{
  try {
    await h.bootstrapCharacters(accounts);await h.startServer();
    await h.connectAndJoin(accounts.target);
    await h.assertStrictServerAp(accounts);
    console.log('AP regeneration network OK: real reload cost, strict rejection below the AP cap, refill and funded aimed shot.');
  } finally {
    for(const account of Object.values(accounts))h.closeSocket(account);
    await h.stopServer();h.cleanupSync();
  }
})().catch(error=>{console.error(error);console.error(h.serverLogs().slice(-3000));process.exitCode=1;});
