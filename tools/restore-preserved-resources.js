'use strict';
const fs=require('node:fs'),cp=require('node:child_process'),path=require('node:path');
const root=path.resolve(__dirname,'..'),manifest=JSON.parse(fs.readFileSync(path.join(root,'data/kromka/world-rebuild-identities.json')));let count=0;
for(const source of manifest.definitions.filter(d=>d.file.startsWith('data/zones/'))) {
 const file=path.join(root,source.file),d=JSON.parse(fs.readFileSync(file));
 const missing=source.objects.filter(o=>o.payload.resourceType && !d.objects.some(r=>r.id===o.payload.id));
 const missingContainers=(source.flags.containers||[]).filter(c=>!(d.containers||[]).some(r=>r.id===c.id));if(!missing.length && !missingContainers.length)continue;
 const baseline=JSON.parse(cp.execFileSync('git',['show',manifest.sourceRef+':'+source.file],{cwd:root,encoding:'utf8',maxBuffer:20e6}));
 for(const row of missing){d.objects.push(baseline.objects.find(o=>o.id===row.payload.id));count++;console.log(source.id,row.payload.id);}
 for(const c of missingContainers){d.containers.push(c);console.log(source.id,'container',c.id);}
 d.objects.sort((a,b)=>a.id.localeCompare(b.id));fs.writeFileSync(file,JSON.stringify(d,null,2)+'\n');
}
console.log('Preserved resource roots restored:',count);
