"""Build review-only ragdoll profiles from frozen authored GLB anatomy.

python tools/blender/build_creature_ragdoll_profiles.py
Defaults to unity-client/Library/CreatureRagdolls.json and its audit. Explicit
--install also installs the validated JSON resource. No Blender/Unity process
is needed. This does not alter meshes, weights, or asset scale.
Radius estimates use weighted anatomical regions and authored flesh caps; they
do not enclose a renderer, claws, armour plates, throat sacs, or antennae.
"""
import argparse,hashlib,json,math,struct
from pathlib import Path
import numpy as np

ROOT=Path(__file__).resolve().parents[2]

class Glb:
    def __init__(self,path,square_root_node=None):
        raw=path.read_bytes()
        if raw[:4]!=b'glTF' or struct.unpack_from('<I',raw,4)[0]!=2:raise ValueError('Expected GLB2')
        self.data=None;self.binary=None;offset=12
        while offset<len(raw):
            size,kind=struct.unpack_from('<II',raw,offset);offset+=8;chunk=raw[offset:offset+size];offset+=size
            if kind==0x4e4f534a:self.data=json.loads(chunk)
            elif kind==0x004e4942:self.binary=chunk
        self.nodes=self.data['nodes'];self.parents={c:p for p,n in enumerate(self.nodes) for c in n.get('children',[])}
        self.world={};self.names={}
        for i,node in enumerate(self.nodes):
            if node.get('name') in self.names:raise ValueError('Duplicate node name: '+node['name'])
            self.names[node.get('name',str(i))]=i
        self.square_root_node=square_root_node
        self.frames={};points=[];weights=[];self.bone_names=[]
        for skin in self.data.get('skins',[]):
            for j in skin['joints']:
                name=self.nodes[j]['name']
                if name not in self.bone_names:self.bone_names.append(name)
        self.bone_indices={name:i for i,name in enumerate(self.bone_names)}
        s=np.diag([-1.,1.,1.,1.])
        for i,node in enumerate(self.nodes):
            if 'mesh' not in node or 'skin' not in node:continue
            skin=self.data['skins'][node['skin']];mesh_world=self.matrix(i)
            binds=self.accessor(skin['inverseBindMatrices']).reshape(-1,4,4).transpose(0,2,1)
            for j,invbind in zip(skin['joints'],binds):
                name=self.nodes[j]['name'];frame=s@mesh_world@np.linalg.inv(invbind)@s
                if name in self.frames and np.max(np.abs(self.frames[name]-frame))>1e-4:raise ValueError('Incompatible bind frames: '+name)
                self.frames[name]=frame
            for primitive in self.data['meshes'][node['mesh']]['primitives']:
                a=primitive['attributes'];v=self.accessor(a['POSITION'])
                p=(np.column_stack((v,np.ones(len(v))))@mesh_world.T)[:,:3];p[:,0]*=-1
                w=np.zeros((len(v),len(self.bone_names)))
                for suffix in ['0','1']:
                    if 'JOINTS_'+suffix not in a:continue
                    ids=self.accessor(a['JOINTS_'+suffix]).astype(int);values=self.accessor(a['WEIGHTS_'+suffix])
                    for k in range(ids.shape[1]):
                        global_ids=np.asarray([self.bone_indices[self.nodes[skin['joints'][j]]['name']] for j in ids[:,k]])
                        np.add.at(w,(np.arange(len(v)),global_ids),values[:,k])
                if np.max(np.abs(w.sum(1)-1))>1e-4:raise ValueError('Unnormalized source weights')
                points.append(p);weights.append(w)
        if not points:raise ValueError('No skinned primitives')
        self.points=np.concatenate(points);self.weights=np.concatenate(weights)

    def accessor(self,index):
        a=self.data['accessors'][index]
        if 'sparse' in a:raise ValueError('Sparse accessor requires explicit support')
        view=self.data['bufferViews'][a['bufferView']]
        if view.get('buffer',0)!=0:raise ValueError('External buffer')
        dtype={5120:'i1',5121:'u1',5122:'<i2',5123:'<u2',5125:'<u4',5126:'<f4'}[a['componentType']]
        count={'SCALAR':1,'VEC2':2,'VEC3':3,'VEC4':4,'MAT4':16}[a['type']];item=np.dtype(dtype)
        start=view.get('byteOffset',0)+a.get('byteOffset',0)
        result=np.ndarray((a['count'],count),dtype=item,buffer=self.binary,offset=start,strides=(view.get('byteStride',item.itemsize*count),item.itemsize)).copy()
        if a.get('normalized'):
            info=np.iinfo(item);result=np.maximum(-1,result.astype(float)/info.max)
        return result.astype(float) if a['componentType']==5126 else result

    def matrix(self,index):
        if index in self.world:return self.world[index]
        n=self.nodes[index]
        if 'matrix' in n:local=np.asarray(n['matrix'],dtype=float).reshape(4,4).T
        else:
            x,y,z,w=n.get('rotation',[0,0,0,1]);local=np.eye(4)
            local[:3,:3]=np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],[2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],[2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])@np.diag(n.get('scale',[1,1,1]))
            local[:3,3]=n.get('translation',[0,0,0])
        if n.get('name')==self.square_root_node:
            # Existing approved Unity import contract squares this stored scale.
            local[:3,:3]=local[:3,:3]@np.diag(n['scale'])
        self.world[index]=(self.matrix(self.parents[index])@local) if index in self.parents else local
        return self.world[index]

    def ancestors(self,name):
        i=self.names[name];result=[]
        while i in self.parents:
            i=self.parents[i];result.append(self.nodes[i].get('name',str(i)))
        return result

def build_profile(recipe,presets):
    path=ROOT/recipe['source'];actual=hashlib.sha256(path.read_bytes()).hexdigest()
    if actual!=recipe['sourceSHA256']:raise ValueError(recipe['id']+': source SHA changed')
    model=Glb(path,recipe.get('approvedRootScaleNode'));part_names=[p['bone'] for p in recipe['parts']]
    if len(set(part_names))!=len(part_names):raise ValueError('Duplicate physical bone')
    if recipe['rootBone'] not in model.names:raise ValueError('Missing rootBone')
    excluded=recipe['excludedSupportBones'];missing=set(excluded)-set(model.bone_names)
    if missing:raise ValueError('Missing excluded appendages: '+str(missing))
    if set(part_names)&set(excluded):raise ValueError('Appendage is a physical support')
    excluded_share=model.weights[:,[model.bone_indices[x] for x in excluded]].sum(1) if excluded else np.zeros(len(model.points))
    declared_parent={p['bone']:p.get('parentBone') for p in recipe['parts']}
    physical_parents={}
    for part in recipe['parts']:
        name=part['bone']
        if name not in model.frames:raise ValueError('Missing deform bone: '+name)
        parent=part.get('parentBone',next((a for a in model.ancestors(name) if a in part_names),None))
        if parent is not None and parent not in part_names:raise ValueError('Missing physical parent: '+str(parent))
        physical_parents[name]=parent
    for name in part_names:
        chain=set();current=name
        while current is not None:
            if current in chain:raise ValueError('Physical parent cycle: '+name)
            chain.add(current);current=physical_parents[current]
    total_share=sum(p['massShare'] for p in recipe['parts']);parts=[];audits=[];warnings=[];seen=set()
    for authored in recipe['parts']:
        name=authored['bone'];kind=authored['kind'];preset=presets[kind]
        if name not in model.frames:raise ValueError('Missing deform bone: '+name)
        physical_parent=physical_parents[name]
        if authored.get('parentBone') and (physical_parent not in part_names or physical_parent==name):raise ValueError('Invalid physical parent override: '+name)
        if physical_parent is not None and physical_parent not in seen:raise ValueError('Part before parent: '+name)
        if parts and physical_parent is None:raise ValueError('Disconnected physical root: '+name)
        seen.add(name);frame=model.frames[name];start=frame[:3,3]
        region_names=authored.get('regionBones',[name]);ids=[model.bone_indices[x] for x in region_names]
        share=model.weights[:,ids].sum(1)
        eligible=(share>=authored.get('minimumInfluence',.25))&(excluded_share<=.05)
        cloud=model.points[eligible]
        if len(cloud)<8:raise ValueError(name+': insufficient anatomical influence points')
        end=authored.get('end');terminal=not bool(end)
        if end:
            if end not in model.frames:raise ValueError('Missing endpoint: '+end)
            if name not in model.ancestors(end) and declared_parent.get(end)!=name:raise ValueError('Endpoint is not an anatomical descendant or explicit physical child: '+name+' -> '+end)
            direction=model.frames[end][:3,3]-start;length=float(np.linalg.norm(direction));axis=direction/length if length else direction
        else:
            axis=frame[:3,1]/np.linalg.norm(frame[:3,1]);projection=(cloud-start)@axis
            forward=projection[projection>0]
            if len(forward)<4:raise ValueError(name+': terminal influence region points behind its bind axis')
            raw=float(np.quantile(forward,authored.get('lengthQuantile',.8)))
            lo,hi=authored['lengthRange'];length=float(np.clip(raw,lo,hi))
            if raw<lo or raw>hi:warnings.append(name+': terminal length clamped by authored anatomical range')
        if not math.isfinite(length) or length<.005:raise ValueError('Degenerate segment: '+name)
        axial=(cloud-start)@axis
        low,high=authored.get('axialWindow',[.12,.78]);core=cloud[(axial>=length*low)&(axial<=length*high)]
        if len(core)<8:
            warnings.append(name+': narrow axial region; using local joint cloud within segment range')
            core=cloud[(axial>=-.1*length)&(axial<=1.1*length)]
        if len(core)<4:raise ValueError(name+': insufficient local flesh region')
        offsets=core-start;radial=np.linalg.norm(offsets-((offsets@axis)[:,None]*axis),axis=1)
        raw_radius=float(np.quantile(radial,authored.get('radiusQuantile',.5)))
        lo,hi=authored['radiusRange'];radius=float(np.clip(raw_radius,lo,hi))
        if not math.isfinite(radius) or not 0<lo<=hi:raise ValueError('Invalid anatomical radius range: '+name)
        if raw_radius<lo or raw_radius>hi:warnings.append(name+': radius clamped by authored flesh range; inspect silhouette/contact')
        mass=recipe['totalMass']*authored['massShare']/total_share
        if not math.isfinite(mass) or mass<=0:raise ValueError('Nonpositive mass')
        limits=authored.get('limits',preset['limits']);assert len(limits)==4
        if limits[0]>limits[1] or limits[2]<0 or limits[3]<0:raise ValueError('Invalid joint limits')
        part={'bone':name,**({'end':end} if end else {'length':round(length,6)}),'radius':round(radius,6),'mass':round(mass,6),
            'low':limits[0],'high':limits[1],'twist':limits[2],'side':limits[3]}
        for key in ['padding','centerForward','parentBone']:
            if key in authored:part[key]=authored[key]
        parts.append(part)
        audits.append({'bone':name,'physicalParent':physical_parent,'bindPositionUnity':start.tolist(),
            'bindFrameUnity':frame.reshape(-1).tolist(),'segmentLength':length,'rawRadius':raw_radius,
            'radius':radius,'regionBones':region_names,'eligibleVertices':int(eligible.sum()),'coreVertices':len(core),
            'sourceMaximumInfluence':float(share.max()),'sourceNonzeroInfluenceVertices':int(np.sum(share>1e-6))})
    profile={k:recipe[k] for k in ['id','rootBone','modelKeys','anatomicalMass']}
    profile.update(recipe['timing']);profile['parts']=parts
    evidence={'id':recipe['id'],'source':recipe['source'],'sourceSHA256':actual,'rigJoints':len(model.bone_names),
        'sourceBones':model.bone_names,'parts':audits,'totalMass':sum(p['mass'] for p in parts),
        'excludedSupportBones':excluded,'warnings':warnings,'knownGaps':recipe['knownGaps'],
        'partsBelowHalfKg':sum(p['mass']<.5 for p in parts),'minimumPartMass':min(p['mass'] for p in parts),
        'sourceInfluenceCounts':{b:int(np.sum(model.weights[:,i]>1e-6)) for i,b in enumerate(model.bone_names)}}
    return profile,evidence

def main():
    parser=argparse.ArgumentParser(description=__doc__,formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--recipe',type=Path,default=ROOT/'art/models/creature-ragdoll/profiles.json')
    parser.add_argument('--output',type=Path,default=ROOT/'unity-client/Library/CreatureRagdolls.json')
    parser.add_argument('--install',action='store_true',help='Explicitly install the validated deterministic catalog to the fixed runtime resource path; native physics acceptance is still separate')
    args=parser.parse_args();library=(ROOT/'unity-client/Library').resolve()
    if not args.output.resolve().is_relative_to(library):raise ValueError('Candidate output must remain inside unity-client/Library')
    source=json.loads(args.recipe.read_text(encoding='utf-8-sig'));profiles=[];audit=[]
    for recipe in source['profiles']:
        p,a=build_profile(recipe,source['presets']);profiles.append(p);audit.append(a)
        print(recipe['id'],len(p['parts']),'parts','mass',a['totalMass'],'warnings',len(a['warnings']),flush=True)
    args.output.parent.mkdir(parents=True,exist_ok=True)
    catalog={'schema':'roa.hybridRagdolls.v1',**source['budget'],'profiles':profiles}
    args.output.write_text(json.dumps(catalog,indent=2)+'\n',encoding='utf-8')
    result={'status':'CANDIDATE_NOT_NATIVE_VALIDATED','recipeSHA256':hashlib.sha256(args.recipe.read_bytes()).hexdigest(),
        'outputSHA256':hashlib.sha256(args.output.read_bytes()).hexdigest(),'profiles':audit,
        'limits':['No runtime skin or original GLB changes.','Capsules estimate flesh cores, not complete rigid horns/claws/armour contact.',
          'Joint axes, collision support, skin stretch and revival require native probes; these are not passing physics profiles.']}
    args.output.with_suffix('.audit.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
    if args.install:
        installed=install_catalog(args.output.read_bytes())
        print('INSTALLED_AUTHORING_VALIDATED_NOT_NATIVE_ACCEPTED',installed)
    print(result['status'],args.output,result['outputSHA256'])

def install_catalog(data):
    target=ROOT/'unity-client/Assets/Resources/RealmOfAshes/CreatureRagdolls.json'
    staging=ROOT/'unity-client/Library/CreatureRagdolls.install.tmp'
    target.parent.mkdir(parents=True,exist_ok=True);staging.parent.mkdir(parents=True,exist_ok=True)
    try:
        staging.write_bytes(data);staging.replace(target)
    finally:
        if staging.exists():staging.unlink()
    if target.read_bytes()!=data:raise ValueError('Installed catalog differs from validated output')
    return target

if __name__=='__main__':main()
