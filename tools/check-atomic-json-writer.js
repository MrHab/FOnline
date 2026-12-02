'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const source = fs.readFileSync(require.resolve('../server'), 'utf8');
const start = source.indexOf('function writeJsonAtomic(');
const context = vm.createContext({ fs });
vm.runInContext(source.slice(start,source.indexOf('\nfunction ',start+1)),context);
const root = fs.mkdtempSync(path.join(os.tmpdir(),'kromka-atomic-json-'));
try {
  const target = path.join(root,'value.json');
  const value = { name:'Кромка 🛠', quote:'"\\\n', amount:1.125, missing:undefined, list:[null,true,-0] };
  const encoded = JSON.stringify(value);
  context.writeJsonAtomic(target,value,{serializedJson:encoded});
  assert.equal(fs.readFileSync(target,'utf8'),encoded);
  context.writeJsonAtomic(target,value,{pretty:true});
  assert.equal(fs.readFileSync(target,'utf8'),JSON.stringify(value,null,2));
  const old = fs.readFileSync(target,'utf8');
  const failing = vm.createContext({fs:{...fs,renameSync(){throw new Error('rename interrupted');}}});
  vm.runInContext(source.slice(start,source.indexOf('\nfunction ',start+1)),failing);
  assert.throws(()=>failing.writeJsonAtomic(target,{next:1},{serializedJson:'{"next":1}'}),/rename interrupted/);
  assert.equal(fs.readFileSync(target,'utf8'),old); assert(!fs.existsSync(target+'.tmp'));
  let prepared=0, encodedWrites=0;
  const files = { journalFile:path.join(root,'journal.json'),usersFile:path.join(root,'users.json'),savesFile:path.join(root,'saves.json'),worldFile:path.join(root,'world.json') };
  const snapshot = {world:{toJSON(key){return {sourceKey:key,name:'Створ 🛠'};}},users:{users:{u1:{name:'Марина'}}},saves:{characters:{u1:{wallet:17}}}};
  const store = createKromkaStateStore({fs,...files,writeJsonAtomic(file,data,options){
    if(options?.serializedJson!==undefined){encodedWrites++;assert.deepEqual(JSON.parse(options.serializedJson),data);}
    if(file===files.journalFile){assert.equal(typeof options?.serializedJson,'string');prepared++;assert.deepEqual(JSON.parse(options.serializedJson),data);}
    return context.writeJsonAtomic(file,data,options);
  }});
  assert.equal(store.commit(snapshot,'encoded-journal'),true); assert.equal(prepared,1);
  assert.equal(encodedWrites,4,'Normal commit re-encoded a frozen component');
  assert.deepEqual(JSON.parse(fs.readFileSync(files.worldFile)),{sourceKey:'world',name:'Створ 🛠'});
  assert.deepEqual(JSON.parse(fs.readFileSync(files.usersFile)),snapshot.users);
  assert.deepEqual(JSON.parse(fs.readFileSync(files.savesFile)),snapshot.saves);
  assert(!fs.existsSync(files.journalFile));
  assert.throws(()=>store.commit({saves:{toJSON(){return undefined;}}},'missing-component'),/Incomplete/);
  assert(!fs.existsSync(files.journalFile));
  console.log('Atomic JSON writer OK: prepared journal bytes, Unicode, pretty opt-in, interrupted rename and durable world/character intent.');
} finally {fs.rmSync(root,{recursive:true,force:true});}
