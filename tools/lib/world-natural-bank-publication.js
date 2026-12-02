'use strict';
const {assertNaturalBankDocument,hashJSON}=require('../../src/server/natural-bank-document');
const assert=require('node:assert/strict');
const FILES=Object.freeze(['data/kromka/world-natural-banks.json','unity-client/Assets/Resources/RealmOfAshes/WorldNaturalBanks.json']);
function naturalBankPublication(catalog,{diagnostic,requireDiagnostic=false}={}){
 assert.equal(catalog?.schema,'roa.sectorSurfaces.v1');assert(catalog.profiles?.length===197&&new Set(catalog.profiles.map(p=>p.zoneId)).size===197,'Natural bank publication requires the complete world catalogue');
 const copy={...catalog};delete copy.sourceHash;assert.equal(catalog.sourceHash,hashJSON(copy),'Natural bank publication requires an unchanged finalized catalogue');
 assertNaturalBankDocument(catalog.naturalBanks,{field:catalog.relief});
 if(requireDiagnostic||diagnostic){assert.equal(diagnostic?.schema,'roa.interactionPathDiagnostics.v1');assert.equal(diagnostic.status,'PASS');assert.equal(diagnostic.sourceHash,catalog.sourceHash,'Natural bank publication diagnostic differs from finalized world');assert(Array.isArray(diagnostic.rows),'Missing actual finalization diagnostics');}
 return {files:FILES,bytes:JSON.stringify(catalog.naturalBanks)+'\n',contentSHA256:catalog.naturalBanks.contentSHA256};
}
module.exports={FILES,naturalBankPublication};
