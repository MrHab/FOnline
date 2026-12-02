'use strict';

// Navigation overlays are independent of native soil profiles. Nothing is
// enabled until BOTH the matching road layout and navigation are approved.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const payload = data => ({ schema:data.schema,sourceCatalogHash:data.sourceCatalogHash,
  roadPresentationSHA:data.roadPresentationSHA,profiles:data.profiles });
let loaded = false;
let registry = null;
let resolved = new WeakMap();

function createRegistry(layout, navigation, { allowDraft = false } = {}) {
  const roadPayload={schema:layout.schema,sourceCatalogHash:layout.sourceCatalogHash,
    profiles:layout.profiles,groundedBridges:layout.groundedBridges||[]};
  if(layout.schema!=='roa.roadPresentationLayouts.v1'||digest(roadPayload)!==layout.roadPresentationSHA)
    throw Error('Road navigation layout payload mismatch');
  if(navigation.schema!=='roa.roadPresentationNavigation.v1'
    ||navigation.sourceCatalogHash!==layout.sourceCatalogHash
    ||navigation.roadPresentationSHA!==layout.roadPresentationSHA
    ||digest(payload(navigation))!==navigation.navigationPresentationSHA)
    throw Error('Road navigation presentation binding mismatch');
  if(!allowDraft&&[layout,navigation].some(data=>data.approval?.state!=='approved'||data.approval.nativeAccepted!==true))
    throw Error('Road navigation presentation is not approved');
  const byDigest=new Map();
  for(const row of navigation.profiles){
    const owner=layout.profiles.find(p=>p.zoneId===row.zoneId);
    if(!owner||owner.locationId!==row.locationId||owner.baseRuntimeProfileSHA256!==row.baseRuntimeProfileSHA256)
      throw Error('Road navigation owner mismatch');
    if(digest(row.nav)!==row.navSHA256||byDigest.has(row.baseZoneNavSHA256))
      throw Error('Road navigation content/duplicate baseline mismatch');
    const ids=new Set(row.nav.nodes.map(n=>n.id));
    if(ids.size!==row.nav.nodes.length||row.nav.links.some(l=>l.length!==2||l.some(id=>!ids.has(id))))
      throw Error('Road navigation has invalid graph references');
    byDigest.set(row.baseZoneNavSHA256,row);
  }
  return byDigest;
}

function load() {
  if(loaded)return;
  const folder=path.join(__dirname,'../../data/kromka');
  const roadFile=path.join(folder,'road-presentation-layouts.json');
  const navFile=path.join(folder,'road-presentation-navigation.json');
  if(!fs.existsSync(roadFile)){loaded=true;return;}
  const layout=JSON.parse(fs.readFileSync(roadFile,'utf8'));
  if(layout.approval?.state!=='approved'||layout.approval.nativeAccepted!==true){loaded=true;return;}
  if(!fs.existsSync(navFile))throw Error('Approved road presentation lacks its navigation overlay');
  registry=createRegistry(layout,JSON.parse(fs.readFileSync(navFile,'utf8')));loaded=true;
}

function resolveRoadNavigation(nav) {
  if(!nav||typeof nav!=='object')return nav;
  load();if(!registry)return nav;
  if(resolved.has(nav))return resolved.get(nav);
  const row=registry.get(digest(nav));
  const result=row?row.nav:nav;resolved.set(nav,result);return result;
}

// Explicit registry injection is for focused verification; production uses the
// approved, matching canonical pair only. Callers retain their original nav.
function setRegistryForVerification(value){registry=value;loaded=true;resolved=new WeakMap();}
function reset(){registry=null;loaded=false;resolved=new WeakMap();}
module.exports={resolveRoadNavigation,createRegistry,setRegistryForVerification,reset,digest,payload};
