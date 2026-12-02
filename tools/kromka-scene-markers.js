'use strict';

// Reads the KromkaPlacedObjectAuthoring markers of a Kromka location scene.
// KromkaWorldSceneExporter turns these flags into the server's `collision` and
// `vision`, so the scene is authored data that checks pair with data/locations.

const fs = require('fs');
const path = require('path');
const { createHash } = require('node:crypto');
const {readMesh}=require('./lib/unity-authored-mesh');

const ROOT = path.resolve(__dirname, '..');
const PROJECT_ASSETS = path.join(ROOT, 'unity-client/Assets');
const PLACED_OBJECT_SCRIPT_GUID = 'da467f951bfa613fd5b8f17562a30404';
const TERRAIN_PLACEMENT_SCRIPT_GUID='18410441316f4e2cbe4dd3d7685d3462';
const AUTHORED_WALK_FLOOR_SCRIPT_GUID='40b748ce5d9f16a48989695c68d8627b';
// The collision modes locationObjectBlocksMovement() in server.js stops a player on.
const SERVER_BLOCKING_COLLISIONS = new Set(['solid', 'block', 'blocked', 'wall', 'resource']);

const CLASS_GAME_OBJECT = 1;
const CLASS_TRANSFORM = 4;
const CLASS_BOX_COLLIDER = 65;
const CLASS_SPHERE_COLLIDER = 135;
const CLASS_CAPSULE_COLLIDER = 136;
const CLASS_MONO_BEHAVIOUR = 114;
const CLASS_PREFAB_INSTANCE = 1001;
// Every Unity collider class. The scenes use the three analytic ones; any other
// (mesh, terrain, wheel) has no exact 2D shape here and must fail loudly.
const COLLIDER_CLASSES = new Map([
  [CLASS_BOX_COLLIDER, 'box'], [CLASS_SPHERE_COLLIDER, 'sphere'], [CLASS_CAPSULE_COLLIDER, 'capsule'],
  [64, 'mesh'], [154, 'terrain'], [146, 'wheel']
]);

function collisionBlocksMovement(collision) {
  return SERVER_BLOCKING_COLLISIONS.has(String(collision || '').trim().toLowerCase());
}

function locationScenePath(definition, root = ROOT) {
  const scene = String(definition?.unityScene || '').trim();
  return scene ? path.join(root, 'unity-client', scene) : '';
}

function sceneDocuments(scenePath) {
  return fs.readFileSync(scenePath, 'utf8').split(/^--- !u!/m).slice(1).map(text => {
    const header = /^(\d+) &(-?\d+)( stripped)?/.exec(text);
    if (!header) throw new Error(`${scenePath}: unreadable YAML document header`);
    return { classId: Number(header[1]), fileId: header[2], stripped: Boolean(header[3]), text };
  });
}

function fieldReader(text) {
  return name => (text.match(new RegExp(`^  ${name}:[ \\t]*(.*?)\\r?$`, 'm')) || [])[1];
}

function markerFromDocument(document, scenePath) {
  const field = fieldReader(document.text);
  const id = field('_stableObjectId') || '';
  if (!id) throw new Error(`${scenePath}: placed-object marker without _stableObjectId`);
  const tagBlock = document.text.match(/^  _gameplayTags:[ \t]*\r?\n((?:  - .*\r?\n)*)/m);
  return {
    id,
    gameObject: reference(field('m_GameObject')),
    archetype: field('_serverArchetypeId') || '',
    role: field('_role') || '',
    tags: tagBlock ? tagBlock[1].split(/\r?\n/).filter(Boolean).map(line => unquote(line.slice(4).trim())) : [],
    blocksMovement: field('_blocksMovement') === '1',
    blocksVision: field('_blocksVision') === '1',
    lowCover: field('_lowCover') === '1'
  };
}

function isMarkerDocument(document) {
  return document.classId === CLASS_MONO_BEHAVIOUR && document.text.includes(`guid: ${PLACED_OBJECT_SCRIPT_GUID}`);
}

function readPlacedObjectMarkers(scenePath) {
  const markers = new Map();
  for (const document of sceneDocuments(scenePath)) {
    if (!isMarkerDocument(document)) continue;
    const marker = markerFromDocument(document, scenePath);
    if (markers.has(marker.id)) throw new Error(`${scenePath}: duplicate placed-object marker ${marker.id}`);
    markers.set(marker.id, marker);
  }
  return markers;
}

function unquote(value) {
  const quoted = /^'(.*)'$/.exec(value) || /^"(.*)"$/.exec(value);
  return quoted ? quoted[1] : value;
}

function reference(value) {
  return (/fileID: (-?\d+)/.exec(String(value || '')) || [])[1] || '0';
}

function inlineVector(value, keys) {
  const result = {};
  for (const key of keys) {
    const match = new RegExp(`\\b${key}: (-?[0-9.eE+-]+)`).exec(String(value || ''));
    if (!match) return null;
    result[key] = Number(match[1]);
  }
  return result;
}

// Row-major 3x4 affine matrices: [linear 3x3 | translation].
function trsMatrix(position, rotation, scale) {
  const { x, y, z, w } = rotation;
  const r = [
    1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w),
    2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w),
    2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)
  ];
  return [
    r[0] * scale.x, r[1] * scale.y, r[2] * scale.z, position.x,
    r[3] * scale.x, r[4] * scale.y, r[5] * scale.z, position.y,
    r[6] * scale.x, r[7] * scale.y, r[8] * scale.z, position.z
  ];
}

function multiply(a, b) {
  const out = new Array(12);
  for (let row = 0; row < 3; row++) {
    for (let column = 0; column < 4; column++) {
      out[row * 4 + column] = a[row * 4] * b[column] + a[row * 4 + 1] * b[4 + column] + a[row * 4 + 2] * b[8 + column]
        + (column === 3 ? a[row * 4 + 3] : 0);
    }
  }
  return out;
}

function transformPoint(m, p) {
  return [
    m[0] * p[0] + m[1] * p[1] + m[2] * p[2] + m[3],
    m[4] * p[0] + m[5] * p[1] + m[6] * p[2] + m[7],
    m[8] * p[0] + m[9] * p[1] + m[10] * p[2] + m[11]
  ];
}

const IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0];
const prefabPathsByRoot = new Map();
const modelPathsByRoot = new Map();
const prefabDocuments = new Map();
const fallbackDocuments = new Map();
function sourcePrefabDocuments(guid, assetRoot = PROJECT_ASSETS) {
  const resolvedRoot = fs.realpathSync(assetRoot);
  if (!prefabPathsByRoot.has(resolvedRoot)) {
    const prefabPaths = new Map(), modelPaths = new Map(), visited = new Set();
    const walk = directory => {
      const real = fs.realpathSync(directory);
      if (visited.has(real)) return;
      visited.add(real);
      for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
        const file = path.join(directory, entry.name);
        if (entry.isDirectory() || entry.isSymbolicLink() && fs.statSync(file).isDirectory()) walk(file);
        else if (entry.name.endsWith('.prefab.meta') || entry.name.toLowerCase().endsWith('.fbx.meta')) {
          const key = fs.readFileSync(file, 'utf8').match(/^guid: ([a-f0-9]+)\r?$/m)?.[1];
          if (key) (entry.name.endsWith('.prefab.meta') ? prefabPaths : modelPaths).set(key, file.slice(0, -5));
        }
      }
    };
    walk(assetRoot);
    prefabPathsByRoot.set(resolvedRoot, prefabPaths);
    modelPathsByRoot.set(resolvedRoot, modelPaths);
  }
  const file = prefabPathsByRoot.get(resolvedRoot).get(guid);
  // The published project has the collision fields for licensed assets used by the scenes.
  // If the source package is installed, check its seal and read the complete source.
  const imported = path.resolve(assetRoot) === PROJECT_ASSETS
    ? require('./data/imported-prefab-collisions.json').sources[guid]
    : null;
  if (!file) {
    const model = modelPathsByRoot.get(resolvedRoot).get(guid);
    if (model) {
      const meta = fs.readFileSync(model + '.meta');
      if (!/^\s+addColliders: 0\r?$/m.test(meta.toString('utf8'))) {
        throw new Error('Unknown or collider-bearing imported source prefab ' + guid);
      }
      if (imported && createHash('sha256').update(meta).digest('hex') !== imported.sourceSHA256) {
        throw new Error('Imported collision model metadata changed: ' + model);
      }
    }
    if (model || imported?.collisionFreeModel) {
      const documents = new Map();
      documents.collisionFreeModel = true;
      return documents;
    }
    if (imported) {
      if (!fallbackDocuments.has(guid)) {
        const nodes = imported.documents.map(([classId, fileId, stripped, fields]) => [
          fileId, { classId, fileId, stripped, text: '\n' + fields.join('\n') + '\n' }
        ]);
        fallbackDocuments.set(guid, new Map(nodes));
      }
      return fallbackDocuments.get(guid);
    }
    throw new Error('Unknown or collider-bearing imported source prefab ' + guid);
  }
  if (!prefabDocuments.has(file)) {
    if (imported && createHash('sha256').update(fs.readFileSync(file)).digest('hex') !== imported.sourceSHA256) {
      throw new Error('Imported collision source changed. Regenerate its collision data: ' + imported.asset);
    }
    prefabDocuments.set(file, new Map(sceneDocuments(file).map(d => [d.fileId, d])));
  }
  return prefabDocuments.get(file);
}
function prefabDocument(guid, id) {
  const document = sourcePrefabDocuments(guid).get(id);
  if (!document) throw new Error('Missing source object ' + id + ' in prefab ' + guid);
  return document;
}

// Unity omits inherited components from scene YAML. Materialize a read-only
// document graph, including nested instances and their aliases, before reading
// colliders. Synthetic IDs remain strings: Unity's file IDs exceed JS integers.
function resolvedSceneDocuments(scenePath, assetRoot) {
  let serial = 0n;
  const nextId = () => String(-1000000000000000000000000n - serial++);
  const stack = new Set();
  const warnings = [];
  const refGuid = text => /guid: ([a-f0-9]+)/.exec(text || '')?.[1];
  const aliasesKey = (guid, id) => guid + '/' + id;
  function rewriteReferences(text, aliases) {
    return text.replace(/\{fileID: (-?\d+)([^}]*)\}/g, (all, id, tail) =>
      /\bguid:/.test(tail) || !aliases.has(id) ? all : `{fileID: ${aliases.get(id)}${tail}}`);
  }
  function setField(document, name, value) {
    const line = new RegExp(`^  ${name}:[ \\t]*.*?\\r?$`, 'm');
    if (line.test(document.text)) document.text = document.text.replace(line, `  ${name}: ${value}`);
    else document.text += `\n  ${name}: ${value}\n`;
  }
  function applyProperty(document, property, value, objectRef, aliases) {
    if (!/^(m_Local(Position|Rotation|Scale)(\.[xyzw])?|m_(Center|Size)(\.[xyz])?|m_(Name|IsActive|Enabled|IsTrigger|Radius|Height|Direction|Father|GameObject)|_[a-zA-Z]+|GroundOffset)$/.test(property)) return;
    const split = property.split('.'), field = fieldReader(document.text);
    if (split.length === 2) {
      const vector = field(split[0]);
      if (!vector) throw new Error(`${scenePath}: override of unreadable ${property}`);
      const changed = vector.replace(new RegExp(`(\\b${split[1]}:[ \\t]*)-?[0-9.eE+-]+`), (_, prefix) => prefix + value);
      if (changed === vector && !new RegExp(`\\b${split[1]}:`).test(vector)) throw new Error(`${scenePath}: unreadable vector override ${property}`);
      setField(document, split[0], changed);
    } else setField(document, property, ['m_Father', 'm_GameObject'].includes(property)
      ? rewriteReferences(objectRef, aliases) : value);
  }
  function removedReferences(instance, name) {
    const block = instance.text.match(new RegExp(`^    ${name}:[ \\t]*(.*?)\\r?\\n([\\s\\S]*?)(?=^    \\w|^  \\w|(?![\\s\\S]))`, 'm'));
    return block ? [...(block[1] + '\n' + block[2]).matchAll(/\{fileID: (-?\d+), guid: ([a-f0-9]+), type: \d+\}/g)].map(m => ({id:m[1],guid:m[2]})) : [];
  }
  function expand(documents, guid, instance) {
    const aliases = new Map(), nodes = new Map(), descendants = new Map(), children = new Map(), pending = [];
    const addAlias = (key, id) => { if (!descendants.has(key)) descendants.set(key, new Set()); descendants.get(key).add(id); };
    for (const document of documents) {
      const field = fieldReader(document.text);
      if (document.stripped || document.classId === CLASS_PREFAB_INSTANCE || reference(field('m_PrefabInstance')) !== '0' && reference(field('m_CorrespondingSourceObject')) !== '0') continue;
      const id = guid ? nextId() : document.fileId;
      aliases.set(document.fileId, id);
      nodes.set(id, {...document, fileId:id, stripped:false, fromPrefab:Boolean(guid)});
    }
    for (const document of documents.filter(d => d.classId === CLASS_PREFAB_INSTANCE && !d.stripped)) {
      const field = fieldReader(document.text), childGuid = refGuid(field('m_SourcePrefab'));
      // Older native assets serialize a Prefab asset descriptor with this class
      // ID; its GameObjects/components are ordinary documents, not an instance.
      if (!childGuid && field('m_IsPrefabParent') === '1' && reference(field('m_ParentPrefab')) === '0') continue;
      if (!childGuid || stack.has(childGuid)) throw new Error(`${scenePath}: missing/cyclic source prefab ${childGuid} in ${guid || 'scene'}/${document.fileId}: ${document.text.slice(-200)}`);
      stack.add(childGuid);
      const source=sourcePrefabDocuments(childGuid, assetRoot);
      const child = source.collisionFreeModel
        ? {nodes:new Map(),aliases:new Map(),descendants:new Map(),opaqueModel:true}
        : expand([...source.values()], childGuid, document);
      stack.delete(childGuid);
      children.set(document.fileId, child);
      for (const [id, node] of child.nodes) nodes.set(id, node);
      for (const [key, ids] of child.descendants) for (const id of ids) addAlias(key, id);
      pending.push({child, parent:reference((document.text.match(/^    m_TransformParent:[ \t]*(.*?)\r?$/m) || [])[1])});
    }
    // A stripped document names an inherited object; it is an alias, not a second
    // component. Full inherited documents, when serialized, override the same node.
    for (const document of documents) {
      if (document.classId === CLASS_PREFAB_INSTANCE) continue;
      const field = fieldReader(document.text), child = children.get(reference(field('m_PrefabInstance')));
      if (!child) continue;
      const id = child.aliases.get(reference(field('m_CorrespondingSourceObject')));
      if (!id && child.opaqueModel) {
        // No automatic colliders are imported. Keep opaque transform aliases so
        // any added collider depending on an unreadable FBX pose still fails,
        // rather than being placed at identity or silently omitted.
        const opaqueId=guid?nextId():document.fileId;
        aliases.set(document.fileId,opaqueId);nodes.set(opaqueId,{...document,fileId:opaqueId,fromPrefab:true});
        continue;
      }
      if (!id) throw new Error(`${scenePath}: missing inherited source for document ${document.fileId}`);
      aliases.set(document.fileId, id);
    }
    for (const document of documents.filter(d => !d.stripped && d.classId !== CLASS_PREFAB_INSTANCE)) {
      const id = aliases.get(document.fileId), node = nodes.get(id);
      if (!node) throw new Error(`${scenePath}: missing resolved document ${document.fileId}`);
      node.text = rewriteReferences(document.text, aliases);
      node.classId = document.classId;
    }
    for (const {child, parent} of pending) {
      const mapped = parent === '0' ? '0' : aliases.get(parent);
      if (!mapped) throw new Error(`${scenePath}: missing prefab parent ${parent}`);
      for (const node of child.nodes.values()) if (node.classId === CLASS_TRANSFORM && reference(fieldReader(node.text)('m_Father')) === '0')
        setField(node, 'm_Father', `{fileID: ${mapped}}`);
    }
    if (guid) for (const [id, mapped] of aliases) addAlias(aliasesKey(guid,id), mapped);
    const targetNode = (targetGuid, id) => {
      const direct = targetGuid === guid ? aliases.get(id) : null;
      const targets = direct ? [direct] : [...(descendants.get(aliasesKey(targetGuid,id)) || [])];
      if (targets.length > 1) throw new Error(`${scenePath}: ambiguous prefab override ${targetGuid}/${id}`);
      if (targets.length === 0) return null;
      return nodes.get(targets[0]);
    };
    if (instance) {
      const modifications = /- target: \{fileID: (-?\d+), guid: ([a-f0-9]+), type: \d+\}\r?\n\s+propertyPath: (\S+)\r?\n\s+value: ?(.*?)\r?\n\s+objectReference: (.*?)\r?$/gm;
      for (const m of instance.text.matchAll(modifications)) {
        // Ignore renderer/material or unknown-target visual overrides; all physics
        // fields must resolve exactly rather than silently losing a collider.
        if (!/^(m_Local|m_(Center|Size|Name|IsActive|Enabled|IsTrigger|Radius|Height|Direction|Father|GameObject)|_|GroundOffset)/.test(m[3])) continue;
        const direct = m[2] === guid && aliases.has(m[1]);
        const inherited = descendants.has(aliasesKey(m[2],m[1]));
        if (!direct && !inherited) {
          // Unity retains stale modification entries after a source component is
          // removed. They have no component to modify, so cannot affect physics.
          warnings.push({guid:m[2],fileId:m[1],property:m[3],reason:'source target absent'});
          continue;
        }
        const node = targetNode(m[2],m[1]);
        if (!node) { warnings.push({guid:m[2],fileId:m[1],property:m[3],reason:'source component removed'}); continue; }
        applyProperty(node, m[3], unquote(m[4].trim()), m[5], aliases);
      }
      for (const r of removedReferences(instance,'m_RemovedComponents')) { const node=targetNode(r.guid,r.id); if(node)nodes.delete(node.fileId); }
      for (const r of removedReferences(instance,'m_RemovedGameObjects')) { const node=targetNode(r.guid,r.id); if(node)setField(node,'m_IsActive','0'); }
    }
    return {nodes, aliases, descendants,
      opaqueModel:nodes.size===0&&children.size>0&&[...children.values()].every(c=>c.opaqueModel)};
  }
  const result = [...expand(sceneDocuments(scenePath), null, null).nodes.values()];
  result.prefabWarnings = warnings;
  return result;
}

// Resolve only the serialized transform chain needed by a scene collider.
// Overrides are keyed by source object, so a child's TRS cannot replace its root's.
function prefabPose(instance, sourceId) {
  const guid = /guid: ([a-f0-9]+)/.exec(fieldReader(instance.text)('m_SourcePrefab'))?.[1];
  if (!guid) throw new Error('Prefab instance has no source GUID');
  const overrides = new Map();
  const pattern = /- target: \{fileID: (-?\d+), guid: ([a-f0-9]+), type: \d+\}\r?\n\s+propertyPath: (\S+)\r?\n\s+value: ?(.*?)\r?$/gm;
  for (const match of instance.text.matchAll(pattern)) if (match[2] === guid)
    overrides.set(match[1] + '/' + match[3], unquote(match[4].trim()));
  const visiting = new Set();
  function pose(id) {
    if (id === '0') return { matrix: IDENTITY, active: true };
    if (visiting.has(id)) throw new Error('Cyclic source prefab transform ' + id);
    visiting.add(id);
    const document = prefabDocument(guid, id), field = fieldReader(document.text);
    if (document.classId !== CLASS_TRANSFORM || document.stripped)
      throw new Error('Unsupported nested source transform ' + guid + '/' + id);
    const vectors = [['m_LocalPosition', ['x','y','z']], ['m_LocalRotation', ['x','y','z','w']], ['m_LocalScale', ['x','y','z']]]
      .map(([name, keys]) => {
        const vector = inlineVector(field(name), keys);
        if (!vector) throw new Error('Unreadable source prefab TRS ' + guid + '/' + id);
        for (const key of keys) {
          const value = overrides.get(id + '/' + name + '.' + key);
          if (value !== undefined) vector[key] = Number(value);
          if (!Number.isFinite(vector[key])) throw new Error('Non-finite prefab TRS');
        }
        return vector;
      });
    const gameObject = reference(field('m_GameObject'));
    const gameField = fieldReader(prefabDocument(guid, gameObject).text);
    const activeOverride = overrides.get(gameObject + '/m_IsActive');
    const active = (activeOverride ?? gameField('m_IsActive')) !== '0';
    const parent = pose(reference(field('m_Father')));
    visiting.delete(id);
    return { matrix: multiply(parent.matrix, trsMatrix(...vectors)), active: parent.active && active, gameObject };
  }
  return pose(sourceId);
}

// Every enabled, non-trigger collider of the scene, grouped by the placed-object
// marker above it, with the world-space geometry the physics engine uses. Colliders
// under no marker are returned under the key '' (the ground is a marker of its own).
function readMarkerColliders(scenePath, { assetRoot = path.join(ROOT, 'unity-client/Assets'), externalMesh, poseIds } = {}) {
  const documents = resolvedSceneDocuments(scenePath, assetRoot);
  const gameObjects = new Map();
  const transforms = new Map();
  const transformOfGameObject = new Map();
  const prefabParents = new Map();
  const prefabInstances = new Map();
  const prefabGameObjects = new Map();
  const markerOfGameObject = new Map();
  const terrainOffsets=new Map();
  const surfaceRoots=new Set();
  const surfaceOwners=new Map();
  const walkFloors=new Map();
  const meshFilters=new Map();
  const prefabObjects=new Set();
  const colliders = [];

  for (const document of documents) {
    const field = fieldReader(document.text);
    if(document.fromPrefab)prefabObjects.add(document.classId===CLASS_GAME_OBJECT?document.fileId:reference(field('m_GameObject')));
    if (document.classId === CLASS_GAME_OBJECT) {
      gameObjects.set(document.fileId, {
        name: unquote(field('m_Name') || ''),
        active: document.stripped ? true : field('m_IsActive') !== '0',
        stripped: document.stripped
      });
      if (document.stripped) prefabGameObjects.set(reference(field('m_PrefabInstance')) + '/' + reference(field('m_CorrespondingSourceObject')), document.fileId);
    } else if (document.classId === CLASS_TRANSFORM) {
      const transform = { fileId: document.fileId, stripped: document.stripped, gameObject: reference(field('m_GameObject')) };
      if (document.stripped) {
        transform.prefabInstance = reference(field('m_PrefabInstance'));
        transform.sourceObject = reference(field('m_CorrespondingSourceObject'));
      }
      else {
        transform.position = inlineVector(field('m_LocalPosition'), ['x', 'y', 'z']);
        transform.rotation = inlineVector(field('m_LocalRotation'), ['x', 'y', 'z', 'w']);
        transform.scale = inlineVector(field('m_LocalScale'), ['x', 'y', 'z']);
        transform.father = reference(field('m_Father'));
        if (!transform.position || !transform.rotation || !transform.scale)
          throw new Error(`${scenePath}: transform ${document.fileId} has no readable TRS`);
      }
      transforms.set(document.fileId, transform);
      if (transform.gameObject !== '0') transformOfGameObject.set(transform.gameObject, transform);
    } else if (document.classId === CLASS_PREFAB_INSTANCE) {
      prefabParents.set(document.fileId, reference((document.text.match(/^    m_TransformParent:[ \t]*(.*?)\r?$/m) || [])[1]));
      prefabInstances.set(document.fileId, document);
    } else if(document.classId===33) {
      const go=reference(field('m_GameObject'));if(meshFilters.has(go))throw new Error(`${scenePath}: duplicate MeshFilter on ${go}`);
      meshFilters.set(go,field('m_Mesh'));
    } else if(document.classId===CLASS_MONO_BEHAVIOUR && /guid: ([a-f0-9]+)/.exec(field('m_Script')||'')?.[1]===AUTHORED_WALK_FLOOR_SCRIPT_GUID) {
      const go=reference(field('m_GameObject'));if(walkFloors.has(go))throw new Error(`${scenePath}: duplicate authored walk floor on ${go}`);
      walkFloors.set(go,field('m_Enabled')!=='0');
    } else if(document.classId===CLASS_MONO_BEHAVIOUR && field('_generatedRoot')) {
      const generated=reference(field('_generatedRoot'));
      surfaceRoots.add(generated);
      surfaceOwners.set(generated,reference(field('m_GameObject')));
    } else if(document.classId===CLASS_MONO_BEHAVIOUR && document.text.includes(`guid: ${TERRAIN_PLACEMENT_SCRIPT_GUID}`)) {
      terrainOffsets.set(reference(field('m_GameObject')),Number(field('GroundOffset')||0));
    } else if (isMarkerDocument(document)) {
      const marker = markerFromDocument(document, scenePath);
      markerOfGameObject.set(marker.gameObject, marker);
    } else if (COLLIDER_CLASSES.has(document.classId)) {
      const kind = COLLIDER_CLASSES.get(document.classId);
      const collider = {
        kind,
        gameObject: reference(field('m_GameObject')),
        enabled: field('m_Enabled') !== '0',
        trigger: field('m_IsTrigger') === '1',
        center: inlineVector(field('m_Center'), ['x', 'y', 'z']) || { x: 0, y: 0, z: 0 }
      };
      if (kind === 'box') collider.size = inlineVector(field('m_Size'), ['x', 'y', 'z']);
      if (kind === 'sphere' || kind === 'capsule') collider.radius = Number(field('m_Radius'));
      if(kind==='mesh'){collider.mesh=field('m_Mesh');collider.convex=field('m_Convex')!=='0';}
      if (kind === 'capsule') {
        collider.height = Number(field('m_Height'));
        collider.direction = Number(field('m_Direction'));
      }
      colliders.push(collider);
    }
  }

  const worldCache = new Map();
  function world(transform) {
    if (!transform) return { matrix: IDENTITY, active: true, marker: null,surface:false,fromPrefab:false };
    if (worldCache.has(transform.fileId)) return worldCache.get(transform.fileId);
    const gameObject = gameObjects.get(transform.gameObject);
    const ownMarker = markerOfGameObject.get(transform.gameObject) || null;
    let result;
    if (transform.stripped) {
      const instance = prefabInstances.get(transform.prefabInstance);
      if (!instance) throw new Error(`${scenePath}: missing prefab instance ${transform.prefabInstance}`);
      const pose = prefabPose(instance, transform.sourceObject);
      const sceneObject = prefabGameObjects.get(transform.prefabInstance + '/' + pose.gameObject);
      const prefabMarker = markerOfGameObject.get(sceneObject);
      const parent = world(transforms.get(prefabParents.get(transform.prefabInstance)));
      result = { matrix: multiply(parent.matrix, pose.matrix), active: parent.active && pose.active,
        marker: ownMarker || prefabMarker || parent.marker, surface: parent.surface,fromPrefab:true };
    } else {
      const parent = world(transforms.get(transform.father));
      result = {
        matrix: parent.matrix ? multiply(parent.matrix, trsMatrix(transform.position, transform.rotation, transform.scale)) : null,
        active: parent.active && (!gameObject || gameObject.active),
        // Generated terrain/water/bridge collision belongs to the ground whose
        // component holds this root, even though the generated root is a sibling.
        marker: ownMarker || markerOfGameObject.get(surfaceOwners.get(transform.fileId)) || parent.marker
        ,surface:parent.surface || surfaceRoots.has(transform.fileId),fromPrefab:parent.fromPrefab || prefabObjects.has(transform.gameObject)
      };
    }
    worldCache.set(transform.fileId, result);
    return result;
  }

  const byMarker = new Map();
  if (poseIds) {
    byMarker.worldPoses = new Map();
    for (const [gameObject, marker] of markerOfGameObject) {
      if (!poseIds.has(marker.id)) continue;
      const transform = transformOfGameObject.get(gameObject);
      if (!transform || byMarker.worldPoses.has(marker.id)) throw new Error(`${scenePath}: unresolved or duplicate pose ${marker.id}`);
      const pose = world(transform);
      if (!pose.matrix) throw new Error(`${scenePath}: unreadable saved pose ${marker.id}`);
      byMarker.worldPoses.set(marker.id, { active: pose.active, position: transformPoint(pose.matrix, [0,0,0]),
        groundOffset: terrainOffsets.get(gameObject)??0 });
    }
  }
  for (const collider of colliders) {
    if (!collider.enabled || collider.trigger) continue;
    const transform = transformOfGameObject.get(collider.gameObject);
    if (!transform) throw new Error(`${scenePath}: collider GameObject ${collider.gameObject} has no resolved transform (including imported model hierarchy)`);
    const placed = world(transform);
    if (!collider.enabled || collider.trigger || !placed.active) continue;
    const name = gameObjects.get(collider.gameObject)?.name || '';
    const owner = placed.marker ? placed.marker.id : '';
    const groundOffset=placed.marker?(terrainOffsets.get(placed.marker.gameObject)??0):0;
    if(collider.kind==='mesh'&&walkFloors.has(collider.gameObject)) {
      if(placed.fromPrefab)throw new Error(`${scenePath}: ${owner||name} has an unsupported prefab authored floor mesh collider`);
      const key=value=>{const id=/fileID: (-?\d+)/.exec(value||'')?.[1],guid=/guid: ([a-f0-9]{32})\b/.exec(value||'')?.[1];return id&&id!=='0'&&guid?guid+':'+id:null;};
      const meshKey=key(collider.mesh);
      if(!walkFloors.get(collider.gameObject)||collider.convex||!placed.matrix||!meshKey||key(meshFilters.get(collider.gameObject))!==meshKey||!Number.isFinite(groundOffset))
        throw new Error(`${scenePath}: ${owner||name} has an invalid authored floor mesh collider binding`);
      const mesh=readMesh(collider.mesh),vertices=mesh.vertices.map(v=>transformPoint(placed.matrix,v));
      if(!mesh.isReadable||!vertices.length||!mesh.indices.length||vertices.some(v=>v.some(n=>!Number.isFinite(n))||v[1]-groundOffset>=0.2))
        throw new Error(`${scenePath}: ${owner||name} authored floor mesh collider must be finite and wholly below the walking band`);
      if(!byMarker.has(owner))byMarker.set(owner,[]);
      byMarker.get(owner).push({kind:'authored-floor',vertices,groundOffset,meshKey});continue;
    }
    if(collider.kind==='mesh' && placed.matrix && (placed.marker?.role==='terrain' || placed.surface)) {
      const mesh=readMesh(collider.mesh),vertices=mesh.vertices.map(v=>transformPoint(placed.matrix,v));
      const min=[Infinity,Infinity,Infinity],max=[-Infinity,-Infinity,-Infinity];
      for(const v of vertices)for(let i=0;i<3;i++){min[i]=Math.min(min[i],v[i]);max[i]=Math.max(max[i],v[i]);}
      const corners=Array.from({length:8},(_,i)=>[0,1,2].map(axis=>i&(1<<axis)?max[axis]:min[axis]));
      if(!byMarker.has(owner))byMarker.set(owner,[]);
      byMarker.get(owner).push({kind:'surface-mesh',corners,vertices,indices:mesh.indices});continue;
    }
    if (collider.kind === 'mesh' && externalMesh?.({ name, owner, reference: collider.mesh, matrix: placed.matrix })) continue;
    if (!['box', 'sphere', 'capsule'].includes(collider.kind))
      throw new Error(`${scenePath}: ${owner || name} carries a ${collider.kind} collider; only box, sphere and capsule have an exported server shape`);
    if (!placed.matrix)
      throw new Error(`${scenePath}: collider ${name} of ${owner || 'no marker'} sits inside a prefab instance; its transform is not readable here (GameObject ${collider.gameObject}, Transform ${transform?.fileId})`);
    const m = placed.matrix;
    const axes = [0, 1, 2].map(column => [m[column], m[4 + column], m[8 + column]]);
    const lengths = axes.map(axis => Math.hypot(axis[0], axis[1], axis[2]));
    const shape = {
      kind: collider.kind,
      name,
      // Unit world directions of the collider's local X, Y, Z and the scale along each.
      axes: axes.map((axis, index) => axis.map(value => value / (lengths[index] || 1))),
      scale: lengths,
      center: transformPoint(m, [collider.center.x, collider.center.y, collider.center.z])
    };
    if (collider.kind === 'box') {
      const half = [collider.size.x / 2, collider.size.y / 2, collider.size.z / 2];
      shape.corners = [];
      for (let i = 0; i < 8; i++) {
        shape.corners.push(transformPoint(m, [
          collider.center.x + ((i & 1) ? half[0] : -half[0]),
          collider.center.y + ((i & 2) ? half[1] : -half[1]),
          collider.center.z + ((i & 4) ? half[2] : -half[2])
        ]));
      }
    } else {
      shape.radius = collider.radius;
      if (collider.kind === 'capsule') {
        shape.height = collider.height;
        shape.direction = collider.direction;
      }
    }
    shape.center[1]-=groundOffset;
    if(shape.corners)for(const corner of shape.corners)corner[1]-=groundOffset;
    if (shape.kind === 'box' && walkFloors.get(collider.gameObject)
      && shape.corners.every(corner => corner.every(Number.isFinite) && corner[1] < 0.2)) {
      shape.authoredWalkFloor = true;
    }
    if (!byMarker.has(owner)) byMarker.set(owner, []);
    byMarker.get(owner).push(shape);
  }
  byMarker.prefabWarnings = documents.prefabWarnings;
  return byMarker;
}

// Дружелюбные НПС сцены — экземпляры префаба KromkaNpc. Всё, что у них своё,
// лежит в переопределениях экземпляра: id якоря (_spawnId), место и поворот
// корня, облик. Мир — через родителя экземпляра (Npcs_EDITABLE и выше).
function readNpcPlacements(scenePath, prefabGuid) {
  const documents = sceneDocuments(scenePath);
  const transforms = new Map();
  for (const document of documents) {
    if (document.classId !== CLASS_TRANSFORM || document.stripped) continue;
    const field = fieldReader(document.text);
    transforms.set(document.fileId, {
      position: inlineVector(field('m_LocalPosition'), ['x', 'y', 'z']),
      rotation: inlineVector(field('m_LocalRotation'), ['x', 'y', 'z', 'w']),
      scale: inlineVector(field('m_LocalScale'), ['x', 'y', 'z']),
      father: reference(field('m_Father'))
    });
  }
  const worldCache = new Map();
  function world(fileId) {
    if (!fileId || fileId === '0') return IDENTITY;
    if (worldCache.has(fileId)) return worldCache.get(fileId);
    const transform = transforms.get(fileId);
    if (!transform) throw new Error(`${scenePath}: an NPC hangs under transform ${fileId} this reader cannot place`);
    const matrix = multiply(world(transform.father), trsMatrix(transform.position, transform.rotation, transform.scale));
    worldCache.set(fileId, matrix);
    return matrix;
  }

  const source = `guid: ${prefabGuid}`;
  const placements = [];
  for (const document of documents) {
    if (document.classId !== CLASS_PREFAB_INSTANCE) continue;
    const sourceLine = (document.text.match(/^  m_SourcePrefab:[ \t]*(.*?)\r?$/m) || [])[1] || '';
    if (!sourceLine.includes(source)) continue;
    const parent = reference((document.text.match(/^    m_TransformParent:[ \t]*(.*?)\r?$/m) || [])[1]);
    const values = {};
    const pattern = /- target: \{fileID: -?\d+, guid: [0-9a-f]+, type: \d+\}\r?\n\s+propertyPath: (\S+)\r?\n\s+value: ?(.*?)\r?$/gm;
    for (const match of document.text.matchAll(pattern)) values[match[1]] = unquote(match[2].trim());
    const number = (key, fallback) => (values[key] !== undefined && values[key] !== '' ? Number(values[key]) : fallback);
    const local = trsMatrix(
      { x: number('m_LocalPosition.x', 0), y: number('m_LocalPosition.y', 0), z: number('m_LocalPosition.z', 0) },
      { x: number('m_LocalRotation.x', 0), y: number('m_LocalRotation.y', 0), z: number('m_LocalRotation.z', 0),
        w: number('m_LocalRotation.w', 1) },
      { x: number('m_LocalScale.x', 1), y: number('m_LocalScale.y', 1), z: number('m_LocalScale.z', 1) });
    const matrix = multiply(world(parent), local);
    const position = transformPoint(matrix, [0, 0, 0]);
    placements.push({
      id: values._spawnId || '',
      x: position[0],
      z: position[2],
      // Поворот вокруг вертикали — как его пишет экспорт: eulerAngles.y в радианах.
      yaw: Math.atan2(matrix[2], matrix[10]),
      appearance: {
        sex: Number(values._sex || 0) === 1 ? 'female' : 'male',
        hairId: values._hairId || 'short_crop',
        hairColorId: `hair_0${number('_hairColor', 3)}`
      },
      equipment: {
        weapon: values._weapon || 'fists',
        armor: values._armor || '',
        helmet: values._helmet || '',
        boots: values._boots || '',
        backpack: values._backpack || ''
      }
    });
  }
  return placements;
}

module.exports = {
  PLACED_OBJECT_SCRIPT_GUID,
  collisionBlocksMovement,
  locationScenePath,
  sceneDocuments,
  fieldReader,
  reference,
  readMarkerColliders,
  readNpcPlacements,
  readPlacedObjectMarkers
};
