"""Partition only low, flat soil faces; retain all authored attribute buffers.

The original PBR atlas is shared by two slots. Walls, furniture, roof and
raised rubble remain on the native slot instead of receiving a soil shader.
"""
import copy
import json
import struct


def partition_soil(file, settings):
    raw = file.read_bytes()
    length = struct.unpack_from('<I', raw, 12)[0]
    doc = json.loads(raw[20:20+length])
    offset = 20+length
    binary = bytearray(raw[offset+8:offset+8+struct.unpack_from('<I', raw, offset)[0]])

    def values(index, width):
        accessor = doc['accessors'][index]
        view = doc['bufferViews'][accessor['bufferView']]
        fmt = {5126: 'f', 5125: 'I', 5123: 'H', 5121: 'B'}[accessor['componentType']]
        size = struct.calcsize(fmt)
        at = view.get('byteOffset', 0)+accessor.get('byteOffset', 0)
        return [struct.unpack_from('<'+fmt*width, binary, at+i*view.get('byteStride', size*width)) for i in range(accessor['count'])]

    def indices(data):
        binary.extend(b'\0' * (-len(binary) % 4))
        view = len(doc['bufferViews'])
        doc['bufferViews'].append({'buffer': 0, 'byteOffset': len(binary), 'byteLength': len(data)*4, 'target': 34963})
        binary.extend(struct.pack('<'+'I'*len(data), *data))
        index = len(doc['accessors'])
        doc['accessors'].append({'bufferView': view, 'componentType': 5125, 'count': len(data), 'type': 'SCALAR'})
        return index

    earth_count = native_count = 0
    for mesh in doc['meshes']:
        parts = []
        for primitive in mesh['primitives']:
            points = values(primitive['attributes']['POSITION'], 3)
            normals = values(primitive['attributes']['NORMAL'], 3)
            source = [i[0] for i in values(primitive['indices'], 1)]
            earth, native = [], []
            for at in range(0, len(source), 3):
                face = source[at:at+3]
                high = max(points[i][1] for i in face)
                up = sum(normals[i][1] for i in face)/3
                # Raised props and upright wood/brick faces stay native.
                soil = high <= settings['flatHeight'] and up >= .68
                soil |= high <= settings['edgeHeight']
                (earth if soil else native).extend(face)
            assert earth and native, 'Soil/native partition must both be populated'
            material = copy.deepcopy(doc['materials'][primitive['material']])
            material['name'] = 'Human camp earth contact'
            slot = len(doc['materials'])
            doc['materials'].append(material)
            for faces, mat in [(native, primitive['material']), (earth, slot)]:
                part = copy.deepcopy(primitive)
                part.update(indices=indices(faces), material=mat)
                parts.append(part)
            earth_count += len(earth)//3
            native_count += len(native)//3
        mesh['primitives'] = parts
    doc['buffers'][0]['byteLength'] = len(binary)
    encoded = json.dumps(doc, separators=(',', ':'), ensure_ascii=False).encode('utf8')
    encoded += b' ' * (-len(encoded) % 4)
    binary += b'\0' * (-len(binary) % 4)
    file.write_bytes(struct.pack('<5I', 0x46546c67, 2, 28+len(encoded)+len(binary), len(encoded), 0x4e4f534a)+encoded+struct.pack('<2I', len(binary), 0x004e4942)+binary)
    return {'method': 'Low flat soil and buried footing only; original attributes/PBR unchanged', 'earthTriangles': earth_count, 'nativeTriangles': native_count, **settings}
