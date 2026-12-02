'use strict';
process.env.NODE_ENV='test';
process.env.KROMKA_TEST_TRAVEL='1';
const assert=require('node:assert/strict');
const fs=require('node:fs'),crypto=require('node:crypto');
const h=require('./check-combat-runtime');
const lattice=require('../src/server/sector-ground-lattice');
const catalog=require('../data/kromka/sector-surfaces.json');
const native=catalog.profiles.find(p=>p.zoneId==='z_10_05');
assert(native&&lattice.active(native),'The adjacent transfer must exercise a real installed native lattice sector.');
const fingerprint=()=>crypto.createHash('sha256').update(fs.readFileSync('data/kromka/sector-surfaces.json')).digest('hex');
const before=fingerprint();
let account;
async function main(){
 try{
  await h.startServer();
  assert.equal((await h.request('/health')).statusCode,200);
  account=await h.registerAccount('haven_datum',crypto.randomBytes(4).toString('hex'));
  await h.connectAndJoin(account);
  for(const id of ['sluiceCity','secondHaven','scrapTown',native.locationId]){
   const result=await h.socketAck(account.socket,'qaTravel',{to:id},25000);
   assert.equal(result.ok,true,`${id}: ${result.error||'transfer failed'}`);
   assert.equal(result.locationId,id);
   assert(Number.isFinite(result.x)&&Number.isFinite(result.z),`${id}: authoritative arrival coordinates missing`);
   const world=await h.socketAck(account.socket,'requestWorldState',{reason:'secondHavenDatumAcceptance'},15000);
   assert.equal(world.ok,true);
   assert.equal(world.state.roomId,result.roomId,'The real authoritative room must follow the accepted transfer.');
  }
  assert.equal((await h.request('/health')).statusCode,200);
  assert(!h.serverLogs().includes('Nonplanar shoreline patch seam'),'A hidden failed transfer must not be masked.');
  assert.equal(fingerprint(),before,'Transfer must not re-sign or rewrite protected terrain data.');
  console.log('PASS isolated real transfer: /health200 + Socket.IO, sluiceCity → secondHaven → scrapTown → native-lattice z_10_05; accepted spawn/world-state rooms, no seam exceptions, protected catalog unchanged.');
 }finally{
  if(account)h.closeSocket(account);
  await h.stopServer();
  h.cleanupSync();
 }
}
main().catch(error=>{console.error(error.stack||error.message);const logs=h.serverLogs();if(logs)console.error(logs.slice(-2200));process.exitCode=1;});
