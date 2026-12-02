'use strict';
const assert=require('node:assert/strict'),http=require('node:http');
const {Server}=require('socket.io'),{io:connect}=require('socket.io-client'),{Sender}=require('ws');
const {prepareMovementBroadcasts}=require('../src/server/prepared-movement-adapter');
const {encodeRows}=require('../src/server/player-frame-binary');
const parser=require('../src/server/player-frame-parser');
const ack=(socket,event,...args)=>new Promise((resolve,reject)=>socket.timeout(5000).emit(event,...args,(e,r)=>e?reject(e):resolve(r)));
async function check(mode,deflate=false) {
  const server=http.createServer((req,res)=>res.end('healthy'));
  const io=new Server(server,{parser:parser.serverParser,perMessageDeflate:deflate?{}:false});
  prepareMovementBroadcasts(io,mode);
  io.on('connection',s=>{s.on('join',(room,reply)=>{s.join(room);reply({ok:true});});s.on('barrier',reply=>reply({ok:true}));});
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const url='http://127.0.0.1:'+server.address().port,clients=[],captures=[];
  const original=Sender.prototype.sendFrame;
  Sender.prototype.sendFrame=function(parts,callback){
    if((parts[0][0]&15)===2&&(parts[0][1]&128)===0)captures.push({sender:this,parts});
    return original.call(this,parts,callback);
  };
  try {
    for(const transports of [['websocket'],['websocket'],['polling']]) {
      const socket=connect(url,{parser,transports,forceNew:true,reconnection:false});clients.push(socket);
      await new Promise((resolve,reject)=>{socket.once('connect',resolve);socket.once('connect_error',reject);});
      await ack(socket,'join','crowd');
    }
    const received=clients.map(()=>[]);
    if(deflate)assert(io.sockets.sockets.get(clients[0].id).conn.transport.socket.extensions.includes('permessage-deflate'),
      'Deflate fallback was not actually negotiated');
    clients.forEach((s,i)=>s.on('playerFrame',p=>received[i].push(p)));
    for(const count of [1,30,5000]) {
      const rows=Array.from({length:count},(_,i)=>['p'+i,123,1.234+i,-2.345,.5,-.25,.1234,3]);
      const payload={roomId:'crowd',t:123,reliable:true,playersBinary:encodeRows(rows,id=>Number(id.slice(1))+1)};
      const start=captures.length;
      io.to('crowd').emit('playerFrame',payload);
      await Promise.all(clients.map(s=>ack(s,'barrier')));
      const frames=captures.slice(start);
      assert.equal(frames.length,2,'Every WS receiver must get exactly one binary message');
      if(mode!=='off'&&!deflate) {
        assert.strictEqual(frames[0].parts,frames[1].parts,'Binary frame was rebuilt per recipient');
        assert.equal(frames[0].parts.length,mode==='merged'?1:2);
      }
      for(const list of received) {
        const last=list.at(-1);assert.equal(last.players.length,count);
        assert.deepEqual(last.players[0],[1,123,1.234,-2.345,.5,-.25,.1234,3]);
        assert.equal(last.players.at(-1)[0],count);
      }
    }
    const before=received.map(a=>a.length);
    io.to('crowd').except(clients[1].id).emit('playerFrame',{roomId:'crowd',t:456,reliable:true,
      playersBinary:encodeRows([['p0',124,2,3,0,0,0,0]],()=>1)});
    await Promise.all(clients.map(s=>ack(s,'barrier')));
    assert.deepEqual(received.map((a,i)=>a.length-before[i]),[1,0,1]);
    const ordinary=[];clients[0].on('ordinary',p=>ordinary.push(p));
    io.to(clients[0].id).emit('ordinary',{bytes:Buffer.from('ROA1 ordinary attachment'),text:'обычный пакет'});
    await ack(clients[0],'barrier');assert.equal(ordinary[0].text,'обычный пакет');
    assert.equal(ordinary[0].bytes.toString(),'ROA1 ordinary attachment');
    if(mode!=='off')assert.equal(io.of('/').adapter.preparedMovementMetrics.frames,4);
    console.log(`Prepared movement ${mode}, deflate=${deflate}: wire parity, 3 payload sizes, real WS/polling, exclusions, ACK and ordinary binary PASS.`);
  } finally {
    Sender.prototype.sendFrame=original;
    for(const s of clients)s.close();await new Promise(resolve=>io.close(resolve));
  }
}
(async()=>{for(const mode of ['off','shared','merged'])await check(mode);await check('merged',true);})().catch(e=>{console.error(e);process.exitCode=1;});
