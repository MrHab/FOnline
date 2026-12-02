'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
let plugin, pointer=100, closed=0;const allocations=new Set(), events=[];
const heap=new Uint8Array(1024*1024);
class WebSocket {
  constructor(url){this.url=url;this.readyState=1;this.bufferedAmount=0;WebSocket.last=this;}
  close(){closed++;} send(text){events.push(['sent',text]);}
}
const context={WebSocket,ArrayBuffer,Uint8Array,HEAPU8:heap,UTF8ToString:x=>x,
  lengthBytesUTF8:x=>Buffer.byteLength(x),stringToUTF8:()=>{},
  _malloc:size=>{const p=pointer;pointer+=size+16;allocations.add(p);return p;},_free:p=>{assert(allocations.delete(p));},
  autoAddDeps:()=>{},LibraryManager:{library:{}},mergeInto:(_,p)=>{plugin=p;}};
let source=fs.readFileSync(path.join(__dirname,'../unity-client/Assets/Plugins/WebGL/RoaWebSocket.jslib'),'utf8');
source=source.replace(/\{\{\{\s*makeDynCall\('[^']+', '([^']+)'\)\s*\}\}\}/g,'$1');
vm.runInNewContext(source,context);context.RoaWs=plugin.$RoaWs;
plugin.RoaWs_Init(()=>{},()=>events.push(['text']),()=>{},()=>events.push(['error']));
plugin.RoaWs_InitBinary((id,at,length)=>events.push(['binary',id,Buffer.from(heap.slice(at,at+length))]));
const id=plugin.RoaWs_Connect('ws://fixture');assert.equal(WebSocket.last.binaryType,'arraybuffer');
const fixture=require('./fixtures/player-frame-binary.json'),bytes=Buffer.from(fixture.packet,'base64');
WebSocket.last.onmessage({data:'42["notice",{}]'});
WebSocket.last.onmessage({data:Uint8Array.from(bytes).buffer});
WebSocket.last.onmessage({data:'43' + '1[{}]'});
assert.deepEqual(events.map(row=>row[0]),['text','binary','text']);assert.deepEqual(events[1][2],bytes);
assert.equal(allocations.size,0);
WebSocket.last.onmessage({data:new ArrayBuffer(262145)});assert.equal(events.at(-1)[0],'error');assert.equal(allocations.size,0);
plugin.RoaWs_Send(id,'42["state",{}]');assert.equal(events.at(-1)[0],'sent');
plugin.RoaWs_Close(id);assert.equal(closed,1);
console.log('Binary WebGL transport PASS: shipped plugin preserves text/binary/ACK order, exact bytes, size bounds and allocation cleanup.');
