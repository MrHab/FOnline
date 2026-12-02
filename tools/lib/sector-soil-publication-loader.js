'use strict';
// Candidate for tools/lib/. It reads only a locally approved source publication.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const producer=require('./sector-soil-grading-producer');
const soil=require('../../src/server/sector-soil-grading');
const lattice=require('../../src/server/sector-ground-lattice');
const ROOT=path.resolve(__dirname,'../..');
const REGISTRY='data/kromka/surveyed-soil-publications.json';
const PINNED_A7='525aa10c91e7f37b61e500de8a6015d9253f517f1468ed38e27c93ca2dd2be83';
const PINNED_NATIVE='93d28030fa02621bd39757b23db0a12db8861a51a537449618ace6dd690fe99d';
const H=x=>crypto.createHash('sha256').update(x).digest('hex');
const hash=x=>typeof x==='string'&&/^[0-9a-f]{64}$/.test(x);
function exactKeys(x,keys){assert(x&&typeof x==='object'&&!Array.isArray(x));assert.deepEqual(Object.keys(x).sort(),keys.slice().sort(),'Unexpected approval/reference fields');}
function safeReadRelative(rel){
 assert(typeof rel==='string'&&/^[a-zA-Z0-9_./-]+$/.test(rel)&&!rel.includes('..')&&!rel.startsWith('/')&&!rel.includes('\\'),'Invalid publication path');
 const absolute=path.resolve(ROOT,rel),base=path.resolve(ROOT)+path.sep;
 assert(absolute.toLowerCase().startsWith(base.toLowerCase()),'Publication escapes repository');
 let part=path.resolve(ROOT);for(const s of rel.split('/')){assert(s&&s!=='.');part=path.join(part,s);assert(!fs.lstatSync(part).isSymbolicLink(),'Symlink in publication path');}
 assert(fs.statSync(absolute).isFile(),'Publication is not a file');
 const canonical=fs.realpathSync.native(absolute);assert(canonical.toLowerCase().startsWith(base.toLowerCase()),'Publication realpath escapes repository');
 return fs.readFileSync(absolute);
}
function applyPublishedSurveyReference(catalog,reference){
 if(reference===undefined)return producer.applySurveyedSoilSourcePlan(catalog,undefined);
 exactKeys(reference,['schema','id']);assert.equal(reference.schema,'roa.publishedSurveyedSoilReference.v1');
 assert(typeof reference.id==='string'&&/^[a-z][a-z0-9_-]{0,63}$/.test(reference.id),'Invalid publication id');
 assert(catalog?.profiles?.length===197&&catalog.relief&&catalog.soilGradingSources===undefined,'A complete ungraded source catalog is required');
 for(const p of catalog.profiles)assert(p.soilGrading===undefined&&!p.hasGroundLattice&&!p.groundLattice&&!p.surfacePatches?.length,'Active source cannot be overlaid on derived profiles');
 const registry=JSON.parse(safeReadRelative(REGISTRY));exactKeys(registry,['schema','entries']);assert.equal(registry.schema,'roa.approvedSurveyedSoilPublications.v1');assert(Array.isArray(registry.entries));
 const ids=new Set();for(const e of registry.entries){exactKeys(e,['id','planPath','receiptPath','planSHA256','receiptSHA256','authoritySHA256','assemblerSHA256','producerModuleSHA256','soilModuleSHA256','groundCodeHash','parentSHA256']);assert(typeof e.id==='string'&&/^[a-z][a-z0-9_-]{0,63}$/.test(e.id)&&!ids.has(e.id),'Duplicate/invalid approved id');ids.add(e.id);for(const k of ['planSHA256','receiptSHA256','authoritySHA256','assemblerSHA256','producerModuleSHA256','soilModuleSHA256','groundCodeHash','parentSHA256'])assert(hash(e[k]),'Invalid approval digest '+k);const prefix='data/kromka/surveyed-soil-publications/'+e.id+'/';assert.equal(e.planPath,prefix+'plan.json');assert.equal(e.receiptPath,prefix+'receipt.json');}
 const approved=registry.entries.find(e=>e.id===reference.id);assert(approved,'Survey publication not approved');
 const currentParent=producer.currentSourceBindings(catalog).parentSHA256;assert.equal(currentParent,approved.parentSHA256,'Current complete source parent differs');
 assert.equal(H(safeReadRelative('tools/lib/sector-soil-grading-producer.js')),approved.producerModuleSHA256,'Producer implementation changed');
 assert.equal(H(safeReadRelative('src/server/sector-soil-grading.js')),approved.soilModuleSHA256,'Soil implementation changed');
 assert.equal(H(safeReadRelative('tools/lib/sector-soil-plan-assembler.js')),approved.assemblerSHA256,'Reviewed authoring assembler changed');
 assert.equal(lattice.codeHash(ROOT),approved.groundCodeHash,'Ground/code closure changed');
 const planBytes=safeReadRelative(approved.planPath),receiptBytes=safeReadRelative(approved.receiptPath);
 assert.equal(H(planBytes),approved.planSHA256,'Approved plan bytes changed');assert.equal(H(receiptBytes),approved.receiptSHA256,'Approved receipt bytes changed');
 const plan=JSON.parse(planBytes),receipt=JSON.parse(receiptBytes);
 assert.equal(receipt.schema,'roa.authoritativelyAssembledSurveyPlan.v1');assert.equal(receipt.planFileSHA256,approved.planSHA256);assert.equal(receipt.planSHA256,H(Buffer.from(JSON.stringify(plan))),'Plan and receipt contents differ');
 assert.equal(receipt.authority?.SHA256,approved.authoritySHA256);assert.equal(receipt.module?.SHA256,approved.assemblerSHA256);
 assert.equal(receipt.parentSHA256,currentParent);assert.equal(receipt.originals?.stage?.SHA256,PINNED_A7);assert.equal(receipt.originals?.native?.SHA256,PINNED_NATIVE);
 assert.equal(receipt.sourceOnly,true);assert.equal(receipt.nativeAccepted,false);assert.equal(receipt.worldAccepted,false);
 assert.equal(plan.schema,producer.PLAN);assert.equal(plan.registry?.schema,producer.REGISTRY);
 // All reads, provenance, and source checks precede this sole catalog mutation.
 return producer.applySurveyedSoilSourcePlan(catalog,plan);
}
module.exports={applyPublishedSurveyReference};
