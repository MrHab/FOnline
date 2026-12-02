'use strict';
const {io}=require('socket.io-client');
const {performance}=require('node:perf_hooks');
process.on('message',m=>{
  if(m.type!=='go')return;
  process.send({type:'armed'});
  setTimeout(()=>{
  const start=performance.now(),socket=io(m.url,{transports:['websocket'],extraHeaders:{Origin:m.origin},
    forceNew:true,reconnection:false,timeout:4000});
  const startedAt=Date.now();
  const done=(ok,error)=>{socket.close();process.send({type:'result',ok,error,startedAt,ms:performance.now()-start},()=>process.exit(ok?0:1));};
  socket.once('connect',()=>done(true));socket.once('connect_error',e=>done(false,e.message));
  },50);
});
process.send({type:'ready'});
