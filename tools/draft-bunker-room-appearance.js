'use strict';

// Adds the four enclosed underground interiors after the general room draft.
// The existing functional rows, native props, IDs, positions and rules are left
// to the room baker. This only replaces disposable dressing from that draft.
const fs = require('node:fs');
const path = require('node:path');
const ROOT = path.resolve(__dirname, '..');
const FOLDER = path.join(ROOT, 'data/kromka/room-appearance-layouts');
const PREFIX = 'Assets/Art/Kromka/BunkerInteriors/';
const ROOMS = Object.freeze({
  balanceBunker: ['Комитет: архив, регистратура и защищённые галереи', 'CommitteeArchive', 'numbered-archive-wings'],
  coreLabCenterResearch: ['Объект Ноль: герметичные исследовательские крылья', 'ResearchVault', 'research-bay-wings'],
  coreLabCenterService: ['Объект Ноль: защищённый служебный уровень', 'ServiceVault', 'checkpoint-stock-wings'],
  coreLabCenterReactor: ['Объект Ноль: реакторный машинный зал', 'ReactorVault', 'core-bowl-connections'],
});

// Native842 body-ray witnesses hit the bay front post, sleeve return/side,
// and the archive aisle girder. These are renderer names, not material names:
// the same concrete/steel materials also belong to opaque floors and furniture.
const CAMERA_RENDERER_PREFIX = 'camera-cutaway-renderer:';
function bayCameraRenderers(name) {
  return [-1, 1].flatMap(side => [`${name} side ${side}`, `${name} entry return ${side}`])
    .concat(`${name} vented header`);
}
const CAMERA_RENDERERS = Object.freeze({
  balanceBunker: {
    room_balanceBunker_chamber_shell: [
      ...bayCameraRenderers('West archive'), ...bayCameraRenderers('East archive'),
      'Cross ceiling girder -24',
    ],
    room_balanceBunker_archive_west: ['FrontPost-1'],
    landmark: ['FrontPost-1'],
  },
  coreLabCenterResearch: {
    room_coreLabCenterResearch_chamber_shell: [
      ...bayCameraRenderers('Research wing -1'), ...bayCameraRenderers('Research wing 1'),
    ],
    room_coreLabCenterResearch_west_research: ['FrontPost-1'],
    room_coreLabCenterResearch_east_research: ['FrontPost-1'],
  },
  coreLabCenterService: {
    room_coreLabCenterService_chamber_shell: [
      ...bayCameraRenderers('Stock wing -1'), ...bayCameraRenderers('Stock wing 1'),
    ],
    room_coreLabCenterService_service_stock_west: ['FrontPost-1'],
    room_coreLabCenterService_service_stock_east: ['FrontPost-1'],
  },
});

function cameraTags(roomId, row) {
  const names = CAMERA_RENDERERS[roomId]?.[row.id];
  if (!names) return row;
  const tags = (row.tags || []).filter(tag => tag !== 'camera-cutaway' && !tag.startsWith(CAMERA_RENDERER_PREFIX));
  return {...row, tags: [...tags, 'camera-cutaway', ...names.map(name => CAMERA_RENDERER_PREFIX + name)]};
}

function disposable(row) {
  return row.id.includes('_outer_side_') || row.id.includes('_outer_rear_') ||
    row.id.includes('_main_walk_') || row.id.includes('_work_cross_') ||
    row.id.includes('_floor_') || row.id.includes('_settler_floor_');
}

function draft(id, source) {
  const spec = ROOMS[id];
  if (!spec || source.id !== id || source.schema !== 'roa.roomAppearance.v1')
    throw new Error(`Invalid bunker room recipe ${id}`);
  const before = Array.isArray(source.additions) ? source.additions : [];
  const removed = before.filter(disposable).map(row => row.id);
  const additions = before.filter(row => !disposable(row) && !row.id.endsWith('_chamber_shell') && !row.id.endsWith('_chamber_roof'));
  additions.push({
    id: `room_${id}_chamber_shell`, prefab: `${PREFIX}Kromka_${spec[1]}Shell.prefab`,
    x: 0, y: 0, z: 0, role: 'structure', name: spec[0],
    tags: ['interior-shell', 'underground', 'room-kit', spec[2]], blocksMovement: true,
  });
  additions.push({
    id: `room_${id}_chamber_roof`, prefab: `${PREFIX}Kromka_${spec[1]}Roof.prefab`,
    x: 0, y: 0, z: 0, role: 'roof', name: `${spec[0]} — перекрытие`,
    tags: ['roof-cutaway', 'interior-ceiling', 'room-kit'], blocksMovement: false,
  });
  const remove = [...new Set([...(source.remove || []), ...removed])].sort();
  const replacements=structuredClone(source.replacements);
  if(id==='coreLabCenterReactor'){
    const core=replacements.find(row=>row.id==='reactor_core');
    if(!core)throw new Error('Missing authored reactor core replacement');
    core.prefab=PREFIX+'Kromka_ReactorProcessCore.prefab';
    for(const node of replacements.filter(row=>row.id.startsWith('shield_node_'))){
      node.prefab=PREFIX+'Kromka_ReactorShieldPylon.prefab';node.blocksVision=false;
    }
  }
  return {...source, theme: spec[0], remove,
    additions: additions.map(row => cameraTags(id, row)),
    replacements: replacements.map(row => cameraTags(id, row))};
}

function apply(options = {}) {
  const folder = options.folder || FOLDER;
  const write = options.write !== false;
  const report = [];
  for (const id of Object.keys(ROOMS)) {
    const file = path.join(folder, `${id}.json`);
    const old = JSON.parse(fs.readFileSync(file, 'utf8'));
    const next = draft(id, old);
    const text = `${JSON.stringify(next, null, 2)}\n`;
    const changed = fs.readFileSync(file, 'utf8') !== text;
    if (write) fs.writeFileSync(file, text);
    report.push({id, removedDressing: old.additions.filter(disposable).length,
      additions: next.additions.length, roofs: next.additions.filter(row => (row.tags || []).includes('roof-cutaway')).length,
      changed});
  }
  return report;
}

if (require.main === module) {
  if (process.argv.length !== 2 && !(process.argv.length === 3 && process.argv[2] === '--check'))
    throw new Error('Usage: node tools/draft-bunker-room-appearance.js [--check]');
  const check = process.argv[2] === '--check';
  const report = apply({write: !check});
  if (check && report.some(row => row.changed)) throw new Error('Bunker room recipes are stale');
  process.stdout.write(`${JSON.stringify(report, null, 2)}\n`);
}

module.exports = {apply, draft};
