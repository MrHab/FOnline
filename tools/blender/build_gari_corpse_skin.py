"""Bake surface-geodesic weights for Gari without changing its GLB/geometry."""
import argparse
import hashlib
import heapq
import json
from pathlib import Path
import struct
import sys

import bpy
import numpy as np
from mathutils import Vector, kdtree


def accessor(doc, binary, index):
    a = doc['accessors'][index]
    view = doc['bufferViews'][a['bufferView']]
    size = {'SCALAR': 1, 'VEC3': 3, 'VEC4': 4}[a['type']]
    code = {5121: 'B', 5123: 'H', 5126: 'f'}[a['componentType']]
    offset = view.get('byteOffset', 0) + a.get('byteOffset', 0)
    stride = view.get('byteStride', size * struct.calcsize(code))
    return [struct.unpack_from('<' + code * size, binary, offset + i * stride) for i in range(a['count'])]


def build(root, contacts_only=False):
    source = root / 'public/assets/models/wasteland/npc_kromka_gari.glb'
    original = source.read_bytes()
    json_length = struct.unpack_from('<I', original, 12)[0]
    doc = json.loads(original[20:20 + json_length])
    binary = original[28 + json_length:]
    positions = accessor(doc, binary, doc['meshes'][0]['primitives'][0]['attributes']['POSITION'])
    profile = json.loads((root / 'unity-client/Assets/Resources/RealmOfAshes/HybridRagdolls.json').read_text('utf-8'))
    names = [p['bone'] for p in next(p for p in profile['profiles'] if p['id'] == 'gari')['parts']]
    bpy.ops.wm.open_mainfile(filepath=str(root / 'art/models/gari-rodin/gari-rodin.blend'))
    obj = bpy.data.objects['Gari_Reference_Surface']
    rig = next(o for o in bpy.data.objects if o.type == 'ARMATURE')
    tree = kdtree.KDTree(len(obj.data.vertices))
    authored = [obj.matrix_world @ v.co for v in obj.data.vertices]
    exported = [Vector((p[0], -p[2], p[1])) for p in positions]
    offset = Vector((0, 0, 0))
    for axis in range(3):
        lo, hi = min(v[axis] for v in authored), max(v[axis] for v in authored)
        elo, ehi = min(v[axis] for v in exported), max(v[axis] for v in exported)
        if abs((hi - lo) - (ehi - elo)) > .00002:
            raise RuntimeError('Accepted sculpt bounds changed')
        offset[axis] = (elo + ehi - lo - hi) * .5
    for v in obj.data.vertices:
        tree.insert(obj.matrix_world @ v.co, v.index)
    tree.balance()
    adjacency = [[] for _ in authored]
    for edge in obj.data.edges:
        a, b = edge.vertices
        length = (authored[a] - authored[b]).length
        adjacency[a].append((b, length))
        adjacency[b].append((a, length))
    # Derive weights from the corrected physical anatomy, not the obsolete
    # symmetric animation pivots. No height/side masks discard central toes.
    parts=next(p for p in profile['profiles'] if p['id']=='gari')['parts']
    heads={name:rig.data.bones[name].head_local.copy() for name in names}
    for part in parts:
        if 'skinPivot' in part:
            x,y,z=part['skinPivot'];heads[part['bone']]=Vector((-x,-z,y))
    points=np.array([list(point) for point in authored],dtype=np.float64)
    columns=[]
    for part in parts:
        name=part['bone'];head=heads[name]
        end=heads[part['end']] if part.get('end') else head+(rig.data.bones[name].tail_local-rig.data.bones[name].head_local)
        start=np.array(head);direction=np.array(end-head)
        if 'skinRadii' in part:
            # Authored anisotropic envelope: the low central throat flap is
            # attached to the neck, but must not absorb the lateral forelegs.
            x,y,z=part['skinRadii'];radii=np.array((x,z,y))
            scaled=(points-start)/radii;axis=direction/radii
            t=np.clip((scaled*axis).sum(axis=1)/(axis*axis).sum(),0,1)
            distance=np.maximum(0,np.linalg.norm(scaled-t[:,None]*axis,axis=1)-1)*.1
        else:
            t=np.clip(((points-start)*direction).sum(axis=1)/(direction*direction).sum(),0,1)
            distance=np.linalg.norm(points-start-t[:,None]*direction,axis=1)
            distance=np.maximum(0,distance-part.get('skinRadius',part['radius']))
        affinity=1/(distance+.05)**4
        if 'skinTaper' in part:
            low,high,narrow,wide=part['skinTaper']
            t=np.clip((points[:,2]-low)/(high-low),0,1);t=t*t*(3-2*t)
            width=narrow+(wide-narrow)*t
            affinity/=1+(abs(points[:,0])/width)**12
        columns.append(affinity)
    weights=np.array(columns).T
    anatomy=weights/weights.sum(axis=1,keepdims=True)
    # Nearby head/leg or opposite-leg surfaces are not anatomical neighbours.
    # A surface-distance prior prevents those spatial shortcuts.
    anchors=json.loads((root/'art/models/gari-rodin/corpse-skin-anchors.json').read_text('utf-8'))
    if anchors['sourceSHA256']!=hashlib.sha256(original).hexdigest() or anchors['vertices']!=len(authored):
        raise RuntimeError('Accepted mesh changed; review anatomical surface regions')
    for bone,name in enumerate(names):
        distances=[float('inf')]*len(authored);queue=[]
        for vertex in anchors['groups'][name]:
            distances[vertex]=0;heapq.heappush(queue,(0,vertex))
        while queue:
            distance,vertex=heapq.heappop(queue)
            if distance!=distances[vertex]:continue
            for other,length in adjacency[vertex]:
                candidate=distance+length
                if candidate<distances[other]:
                    distances[other]=candidate;heapq.heappush(queue,(candidate,other))
        weights[:,bone]*=np.exp(-np.array(distances)/.12)
    weights/=weights.sum(axis=1,keepdims=True)
    n,k=weights.shape
    neighbours=np.full((n,max(map(len,adjacency))),n,dtype=np.int32)
    factors=np.zeros_like(neighbours,dtype=np.float64)
    for vertex,row in enumerate(adjacency):
        for slot,(other,length) in enumerate(row):
            neighbours[vertex,slot]=other;factors[vertex,slot]=1/max(length,.001)
    factors/=factors.sum(axis=1,keepdims=True)
    for iteration in range(32):
        extended=np.vstack((weights,np.zeros((1,k))))
        weights=.5*weights+.5*(extended[neighbours]*factors[:,:,None]).sum(axis=1)
    # Surface diffusion must not carry throat weights down the forearm or
    # across the gap between legs. Reapply the smooth anatomical envelope.
    weights*=anatomy
    weights/=weights.sum(axis=1,keepdims=True)
    records, remap, unique = [], [], {}
    maximum_mapping_error = 0
    for position in positions:
        # glTF Y-up -> original Blender Z-up, retaining authored world units.
        coordinate = Vector((position[0], -position[2], position[1])) - offset
        _, vertex, distance = tree.find(coordinate)
        maximum_mapping_error = max(maximum_mapping_error, distance)
        if distance > .00002:
            raise RuntimeError(f'Accepted mesh mapping mismatch: {position}, distance={distance}')
        if vertex not in unique:
            ranked = sorted(enumerate(weights[vertex]), key=lambda pair:-pair[1])
            # A simple top-four cut drops a nonzero influence abruptly wherever
            # the fourth/fifth bones swap. Subtract their shared cutoff first:
            # each disappearing influence reaches zero at that boundary.
            cutoff = ranked[4][1]
            influences = [(bone, max(0, weight-cutoff)) for bone, weight in ranked[:4]]
            total = sum(w for _, w in influences)
            if total < 1e-12:
                raise RuntimeError(f'Ambiguous four-bone reduction at {vertex}')
            influences = [(bone, w / total) for bone, w in influences]
            influences += [(0, 0)] * (4 - len(influences))
            unique[vertex] = len(records)
            records.append((position, influences))
        remap.append(unique[vertex])
    if len(records) >= 65536:
        raise RuntimeError('Weight catalog exceeds ushort indexing')
    output = bytearray(b'ROAGSK1\0')
    output += hashlib.sha256(original).digest()
    output += struct.pack('<I', len(names))
    for name in names:
        encoded = name.encode('utf-8')
        output += struct.pack('<I', len(encoded)) + encoded
    output += struct.pack('<I', len(records))
    for p, weights in records:
        # glTFast reflects X into Unity. Positions verify the vertex mapping.
        output += struct.pack('<3f4H4f', -p[0], p[1], p[2],
                              *(bone for bone, _ in weights), *(w for _, w in weights))
    output += struct.pack('<I', len(remap)) + struct.pack('<' + 'H' * len(remap), *remap)
    destination = root / 'unity-client/Assets/Resources/RealmOfAshes/GariCorpseSkin.bytes'
    if not contacts_only:
        destination.write_bytes(output)
    contacts=bytearray(b'ROAGCT1\0')+hashlib.sha256(original).digest()+struct.pack('<I',len(names))
    for name in names:
        encoded=name.encode('utf-8');contacts+=struct.pack('<I',len(encoded))+encoded
    contacts+=struct.pack('<I',len(remap))
    owners=[records[index][1][0][0] for index in remap]
    # The accepted sculpture's hard cranial plates are animated by Ear.L/R.
    # Their physical parent is the head, not the nearby neck envelope. Keep
    # this authored anatomical assignment independent of fitted skin weights.
    attrs=doc['meshes'][0]['primitives'][0]['attributes']
    joints=accessor(doc,binary,attrs['JOINTS_0'])
    original_weights=accessor(doc,binary,attrs['WEIGHTS_0'])
    source_names=[doc['nodes'][node]['name'] for node in doc['skins'][0]['joints']]
    overrides=anchors.get('contactParents',{})
    overridden=0
    for vertex,(indices,influences) in enumerate(zip(joints,original_weights)):
        slot=max(range(len(influences)),key=lambda i:influences[i])
        name=source_names[indices[slot]]
        if name in overrides and influences[slot]>.5:
            owners[vertex]=names.index(overrides[name]);overridden+=1
    contacts+=struct.pack('<'+'H'*len(remap),*owners)
    (destination.parent/'GariCorpseContacts.bytes').write_bytes(contacts)
    assert source.read_bytes() == original
    print('GARI_SKIN=' + json.dumps({'vertices': len(remap), 'unique': len(records),
          'mappingError': maximum_mapping_error, 'bindOffset': list(offset), 'sourceSHA256': hashlib.sha256(original).hexdigest(),
          'bytes': len(output), 'contactsOnly':contacts_only,'contactOverrides':overridden,'output': str(destination)}))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--root', type=Path, required=True)
    parser.add_argument('--contacts-only',action='store_true')
    args = parser.parse_args(sys.argv[sys.argv.index('--') + 1:])
    build(args.root,args.contacts_only)
