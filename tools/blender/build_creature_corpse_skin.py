"""Offline anatomical corpse binding candidates; never writes Unity Assets.

First inspect an exported profile/mesh and validate native LBS reconstruction:
  python tools/blender/build_creature_corpse_skin.py --fixture PATH --inspect
Anchors are explicit canonical-rest surface points/flat indices, independent of
source skin weights. --fit requires reviewed authored anchors. Stress is loaded
only for final verification and never enters fitting or palette construction.
"""
import argparse,hashlib,json,sys,struct
from pathlib import Path
import numpy as np
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components,dijkstra
import gari_corpse_skin_fit as core

ROOT=Path(__file__).resolve().parents[2]

def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest()

def topology(mesh):
    raw=np.asarray(mesh['vertices'],float)
    # Weld only identical rest positions within one micrometre. No proximity
    # links between limbs, and no changes to the displayed vertex topology.
    _,first,remap=np.unique(np.round(raw,6),axis=0,return_index=True,return_inverse=True)
    points=raw[first]
    if np.max(np.linalg.norm(raw-points[remap],axis=1))>2e-6:raise ValueError('Ambiguous surface weld')
    triangles=remap[np.asarray(mesh['triangles'],int).reshape(-1,3)]
    edges=np.sort(np.concatenate((triangles[:,[0,1]],triangles[:,[1,2]],triangles[:,[2,0]])),axis=1)
    edges=np.unique(edges[edges[:,0]!=edges[:,1]],axis=0)
    lengths=np.linalg.norm(points[edges[:,1]]-points[edges[:,0]],axis=1)
    graph=coo_matrix((np.r_[lengths,lengths],(np.r_[edges[:,0],edges[:,1]],np.r_[edges[:,1],edges[:,0]])),shape=(len(points),len(points))).tocsr()
    count,labels=connected_components(graph,directed=False)
    return points,first,remap,edges,graph,labels

def baseline(mesh,poses):
    binding=mesh['baselineBinding'];counts=np.asarray(binding['counts'],int);ids=np.asarray(binding['sourceBoneIndices'],int);values=np.asarray(binding['weights'],float)
    if len(counts)!=len(mesh['vertices']) or counts.sum()!=len(ids) or len(ids)!=len(values):raise ValueError('Baseline binding shape mismatch')
    rows=np.repeat(np.arange(len(counts)),counts);dense=np.zeros((len(counts),len(mesh['sourceBoneNames'])))
    np.add.at(dense,(rows,ids),values)
    if np.max(np.abs(dense.sum(1)-1))>2e-6 or np.any(dense<0):raise ValueError('Invalid baseline simplex')
    rest=np.asarray(mesh['vertices'],float);report=[]
    for pose in poses:
        matrices=np.asarray(pose['sourceMatrices'],float).reshape(-1,4,4)
        result=np.zeros_like(rest)
        for bone in range(len(matrices)):
            mask=dense[:,bone]>0
            result[mask]+=dense[mask,bone,None]*(rest[mask]@matrices[bone,:3,:3].T+matrices[bone,:3,3])
        error=np.linalg.norm(result-np.asarray(pose['rendered'],float),axis=1)
        report.append({'scenario':pose['scenario'],'seconds':pose['seconds'],'maximumMetres':float(error.max()),'rmsMetres':float(np.sqrt(np.mean(error**2)))})
    return dense,report

def inspection(fixture,mesh):
    points,first,remap,edges,graph,labels=topology(mesh)
    poses=mesh.get('normal',[])+mesh.get('motion',[])
    dense,reconstruction=baseline(mesh,poses)
    matrices=np.asarray([p['matrices'] for p in poses],float).reshape(-1,4,4)
    singular=np.linalg.svd(matrices[:,:3,:3],compute_uv=False) if len(matrices) else np.empty((0,3))
    parts=np.asarray(mesh['physicalSourceIndices'],int)
    return {'status':'DIAGNOSTIC','species':fixture['species'],'mesh':mesh['key'],'sourceSHA256':fixture['sourceSHA256'],
        'flatVertices':len(remap),'uniqueVertices':len(points),'edges':len(edges),'components':np.bincount(labels).tolist(),
        'normal':len(mesh.get('normal',[])),'motion':len(mesh.get('motion',[])),'stressHoldout':len(mesh.get('stress',[])),
        'baselineLBS':reconstruction,'skinMatrixSingularMinimum':float(singular.min()) if singular.size else None,'skinMatrixSingularMaximum':float(singular.max()) if singular.size else None,'baselineNonphysicalMassMaximum':float((1-dense[:,parts].sum(1)).max()),
        'physicalParts':mesh['bones'],'partBindSegments':mesh['partBindSegments']}

def map_source_frame(fixture,mesh,anchors):
    from build_creature_ragdoll_profiles import Glb
    import copy
    if not anchors.get('source'):raise ValueError('Source-frame mapping requires explicit approved GLB')
    source=ROOT/anchors['source']
    if sha(source)!=fixture['sourceSHA256'] or anchors['sourceSHA256']!=fixture['sourceSHA256']:raise ValueError('Approved source identity mismatch')
    model=Glb(source,anchors.get('approvedRootScaleNode'));authored=model.points;actual=np.asarray(mesh['vertices'],float)
    if authored.shape!=actual.shape:raise ValueError('Source vertex layout changed; explicit new mapping required')
    offset=np.median(actual-authored,axis=0);error=np.linalg.norm(actual-authored-offset,axis=1)
    if error.max()>2e-5:raise ValueError('Source/export mismatch exceeds one common translation; no automatic scale/rotation/nearest-point repair')
    mapped=copy.deepcopy(anchors)
    for seeds in mapped['groups'].values():
        for seed in seeds:
            index=seed['flatIndex']
            if np.linalg.norm(authored[index]-seed['point'])>2e-5:raise ValueError('Authored source anchor index/point mismatch')
            seed['sourcePoint']=seed['point'];seed['point']=actual[index].tolist()
    mapped['geometrySHA256']=mesh['geometrySHA256']
    mapped['sourceFrameMapping']={'translationMetres':offset.tolist(),'allVertexMaximumResidualMetres':float(error.max()),'verticesVerified':len(actual),'method':'Identity vertex indices plus one explicit common translation; source geometry/scale unchanged.'}
    return mapped

def palettes(mesh,anchors,points,remap,graph,labels):
    if (anchors.get('geometrySHA256') and anchors['geometrySHA256']!=mesh['geometrySHA256']) or anchors['profileId']!=mesh['profileId']:raise ValueError('Anchors belong to another source/profile')
    if anchors.get('sourceVertexCount',mesh['vertexCount'])!=mesh['vertexCount']:raise ValueError('Source/export vertex order requires a new explicit anchor mapping')
    names=mesh['bones'];fields=[];seed_report={}
    for name in names:
        authored=anchors['groups'].get(name)
        if not authored:raise ValueError('Missing authored surface anchors: '+name)
        seeds=[]
        for seed in authored:
            if 'flatIndex' in seed:
                flat=int(seed['flatIndex']);index=int(remap[flat])
                if 'point' in seed and np.linalg.norm(points[index]-seed['point'])>2e-5:raise ValueError('Anchor coordinate/index changed: '+name)
            else:
                position=np.asarray(seed['point'],float);index=int(np.argmin(np.linalg.norm(points-position,axis=1)))
                if np.linalg.norm(points[index]-position)>.025:raise ValueError('Anchor is not on the source surface: '+name)
            seeds.append(index)
        seeds=np.unique(seeds);seed_report[name]={'vertices':seeds.tolist(),'components':np.unique(labels[seeds]).tolist()}
        fields.append(dijkstra(graph,directed=False,indices=seeds,min_only=True))
    fields=np.asarray(fields).T
    if not np.isfinite(fields).any(1).all():raise ValueError('Surface component has no authored seed; no automatic cross-component bridge allowed')
    supports=np.argsort(fields,axis=1,kind='stable')[:,:min(8,len(names))]
    distance=np.take_along_axis(fields,supports,axis=1)
    # Surface distance prior; no source rig owners or Euclidean bone envelopes.
    scale=max(float(np.quantile(np.linalg.norm(points[graph.nonzero()[0]]-points[graph.nonzero()[1]],axis=1),.5))*4,.02)
    prior=np.exp(-(distance-distance[:,:1])/scale);prior[~np.isfinite(distance)]=0;prior/=prior.sum(1,keepdims=True)
    return supports,prior,seed_report,np.isfinite(distance)

def items(mesh,kind):
    return [dict(p,vertices=mesh['vertices'],joints=mesh['joints'],parents=mesh['parents']) for p in mesh.get(kind,[])]

def contact_labels(mesh):
    frozen=mesh.get('contactOwners',[])
    if frozen:
        if len(frozen)!=len(mesh['vertices']):raise ValueError('Contact topology mismatch')
        return np.asarray(frozen,dtype=np.uint16),mesh.get('_contactOwnerSource','native frozen owners')
    if mesh['profileId']=='human':return np.empty(0,np.uint16),'human has no anatomical contact override'
    # Pure reproduction of runtime AnatomicalOwners BEFORE smoothing/training.
    # These labels depend only on fixed original-bind segments and geometry.
    vertices=np.asarray(mesh['vertices'],np.float32);segments=mesh['partBindSegments'];distances=[]
    for part in segments:
        a=np.asarray(part['start'],np.float32);axis=np.asarray(part['end'],np.float32)-a
        t=np.clip(((vertices-a)*axis).sum(1)/max(np.dot(axis,axis),np.float32(1e-7)),0,1)
        delta=vertices-a-t[:,None]*axis;distances.append((delta*delta).sum(1))
    return np.argmin(np.asarray(distances),axis=0).astype(np.uint16),'reconstructed fixed nearest-bind-segment owners; compare next native export'

def write_catalog(path,mesh,dense,remap):
    names=mesh['bones'];out=bytearray(b'ROACSK1\0'+bytes.fromhex(mesh['geometrySHA256'])+bytes.fromhex(mesh['profileSHA256']))
    out+=struct.pack('<i',len(names))
    for name in names:
        encoded=name.encode('utf-8');out+=struct.pack('<i',len(encoded))+encoded
    out+=struct.pack('<i',len(dense))
    for row in dense:
        ids=np.argsort(-row,kind='stable')[:8];values=np.maximum(row[ids],0);values/=values.sum()
        if len(ids)<8:ids=np.pad(ids,(0,8-len(ids)));values=np.pad(values,(0,8-len(values)))
        out+=struct.pack('<8H8f',*ids,*values)
    out+=struct.pack('<i',len(remap))+remap.astype('<u4').tobytes()
    contacts,status=contact_labels(mesh);out+=struct.pack('<i',len(contacts))+contacts.astype('<u2').tobytes()
    path.write_bytes(out)
    return {'SHA256':sha(path),'contacts':len(contacts),'contactsStatus':status}

def read_catalog(path,mesh):
    data=path.read_bytes();offset=0
    def take(fmt):
        nonlocal offset
        value=struct.unpack_from(fmt,data,offset);offset+=struct.calcsize(fmt);return value
    if data[:8]!=b'ROACSK1\0':raise ValueError('Wrong generic catalog magic')
    offset=8
    if data[offset:offset+32].hex()!=mesh['geometrySHA256']:raise ValueError('Geometry fingerprint mismatch')
    offset+=32
    if data[offset:offset+32].hex()!=mesh['profileSHA256']:raise ValueError('Profile fingerprint mismatch')
    offset+=32;count=take('<i')[0];names=[]
    for i in range(count):
        length=take('<i')[0];names.append(data[offset:offset+length].decode('utf-8'));offset+=length
    if names!=mesh['bones']:raise ValueError('Physical bone order changed')
    unique=take('<i')[0];weights=np.zeros((unique,count))
    for i in range(unique):
        ids=take('<8H');values=take('<8f')
        if max(ids)>=count or min(values)<0 or abs(sum(values)-1)>1e-6 or any(values[j]<values[j+1] for j in range(7)):raise ValueError('Invalid sorted eight-weight simplex')
        np.add.at(weights[i],np.asarray(ids),values)
    flat=take('<i')[0];remap=np.frombuffer(data,dtype='<u4',count=flat,offset=offset).copy();offset+=flat*4
    contacts=take('<i')[0];owners=np.frombuffer(data,dtype='<u2',count=contacts,offset=offset).copy();offset+=contacts*2
    if flat!=mesh['vertexCount'] or remap.max()>=unique or contacts not in (0,flat) or (contacts and owners.max()>=count) or offset!=len(data):raise ValueError('Invalid catalog topology/contact payload')
    return weights,remap,owners

def main():
    parser=argparse.ArgumentParser(description=__doc__,formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--fixture',type=Path,required=True);parser.add_argument('--mesh',type=int,default=0)
    mode=parser.add_mutually_exclusive_group(required=True);mode.add_argument('--inspect',action='store_true');mode.add_argument('--fit',action='store_true');mode.add_argument('--validate-frames',action='store_true');mode.add_argument('--palettes-only',action='store_true');mode.add_argument('--contact-diagnostic',action='store_true')
    parser.add_argument('--anchors',type=Path);parser.add_argument('--iterations',type=int,default=600)
    parser.add_argument('--expected-normal',type=int,default=4,help='Explicit training coverage; final acceptance still needs all four environments per mesh')
    parser.add_argument('--allow-incomplete-training',action='store_true')
    parser.add_argument('--valid-natural-only',action='store_true',help='Exclude natural poses outside authored angular/anchor gates and report every exclusion')
    parser.add_argument('--geodesic-contacts',action='store_true',help='Freeze contact labels from reviewed nearest geodesic seed group before fitting')
    parser.add_argument('--map-source-frame',action='store_true',help='Verify all source GLB vertices and record an explicit common translation to the exported canonical frame')
    parser.add_argument('--author-samples',type=int,default=0);parser.add_argument('--author-seed',type=int,default=1942)
    parser.add_argument('--resume',type=Path,help='Resume the identical fixture/anchors/authoring objective from a saved optimizer state')
    parser.add_argument('--output',type=Path);args=parser.parse_args()
    fixture=json.loads(args.fixture.read_text(encoding='utf-8-sig'));mesh=fixture['meshes'][args.mesh]
    if fixture.get('source') and sha(ROOT/fixture['source'])!=fixture['sourceSHA256']:raise ValueError('Frozen source asset SHA changed')
    output=args.output or ROOT/'unity-client/Library'/('corpse-skin-'+fixture['species'])
    if 'assets' in [p.casefold() for p in output.resolve().parts]:raise ValueError('Candidate outputs must remain outside Assets')
    report=inspection(fixture,mesh);report['fixtureSHA256']=sha(args.fixture)
    output.parent.mkdir(parents=True,exist_ok=True)
    if args.validate_frames:
        import corpse_joint_authoring as author
        profile=mesh.get('profile',fixture.get('profile'))
        if profile is None:raise ValueError('Fixture lacks frozen profile limits')
        report['frameValidation']=author.validate_frames(mesh,profile)
        if report['frameValidation']['maximumErrorDegrees']>.002:raise ValueError('Native joint-frame decomposition mismatch')
    if args.fit or args.palettes_only or args.contact_diagnostic:
        if not args.anchors:raise ValueError('--fit requires reviewed authored --anchors')
        if max((p['maximumMetres'] for p in report['baselineLBS']),default=float('inf'))>1e-5:raise ValueError('Native LBS reconstruction mismatch; do not fit a broken frame contract')
        points,first,remap,edges,graph,labels=topology(mesh)
        anchors=json.loads(args.anchors.read_text(encoding='utf-8-sig'))
        if anchors['sourceSHA256']!=fixture['sourceSHA256']:raise ValueError('Anchors belong to another approved source asset')
        if args.map_source_frame:
            anchors=map_source_frame(fixture,mesh,anchors)
            Path(str(output)+'.anchors.json').write_text(json.dumps(anchors,indent=2)+'\n',encoding='utf-8')
        supports,prior,seeds,allowed=palettes(mesh,anchors,points,remap,graph,labels)
        if args.contact_diagnostic:
            flatWeights,unused=baseline(mesh,[]);dense=flatWeights[first][:,np.asarray(mesh['physicalSourceIndices'],int)]
            if np.max(np.abs(dense.sum(1)-1))>1e-6:raise ValueError('Diagnostic baseline has nonphysical influences; cannot claim unchanged skin')
            native=np.asarray(mesh.get('contactOwners',[]),int);geo=supports[remap,0].astype(int)
            fixed=dict(mesh,contactOwners=geo.tolist(),_contactOwnerSource='Reviewed nearest geodesic seed group; frozen before fitting')
            catalog=write_catalog(Path(str(output)+'.bytes'),fixed,dense,remap);decoded,decodedRemap,decodedOwners=read_catalog(Path(str(output)+'.bytes'),fixed)
            error=float(np.max(np.abs(decoded-dense)))
            if error>1e-6 or not np.array_equal(decodedRemap,remap) or not np.array_equal(decodedOwners,geo):raise ValueError('Contact-only diagnostic changed baseline skin/topology')
            report.update(status='CONTACT_DIAGNOSTIC_NOT_ACCEPTED',catalog=catalog,sourceFrameMapping=anchors.get('sourceFrameMapping'),
                baselineWeightMaximumDifference=error,contactOwnerMismatchesToNative=int(np.count_nonzero(geo!=native)),
                purpose='Only reviewed independent contact labels change; experimental baseline skin retained. Native acceptance is separate.')
            Path(str(output)+'.report.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
            print(json.dumps({'status':report['status'],'output':str(output)+'.bytes','SHA256':catalog['SHA256'],'baselineWeightMaximumDifference':error}),flush=True)
            return
        if args.palettes_only:
            geo=supports[remap,0].astype(np.uint16);native=np.asarray(mesh.get('contactOwners',[]),np.int32)
            np.savez_compressed(Path(str(output)+'.palettes.npz'),supports=supports.astype(np.int32),prior=prior.astype(np.float32),remap=remap.astype(np.uint32),
                physicalNames=np.asarray(mesh['bones']),geodesicContactOwners=geo,geometrySHA256=np.asarray(mesh['geometrySHA256']),profileSHA256=np.asarray(mesh['profileSHA256']))
            report.update(status='PALETTE_CANDIDATE',anchorConnectivity=seeds,sourceFrameMapping=anchors.get('sourceFrameMapping'),
                geodesicContactOwnerMismatchesToNative=int(np.count_nonzero(geo!=native)) if len(native)==len(geo) else None)
            Path(str(output)+'.report.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
            print(json.dumps({'status':report['status'],'output':str(output)+'.palettes.npz','contactOwnerMismatches':report['geodesicContactOwnerMismatchesToNative']}),flush=True)
            return
        normal=items(mesh,'normal');motion=items(mesh,'motion');excluded=[]
        if args.valid_natural_only:
            def valid(pose):
                excess=max((a.get('excess',0) for a in pose.get('jointAngles',[])),default=float('inf'))
                anchor=pose.get('maximumJointError',float('inf'))
                good=excess<1 and anchor<.01
                if not good:excluded.append({'scenario':pose['scenario'],'seconds':pose['seconds'],'angularExcessDegrees':excess,'anchorErrorMetres':anchor})
                return good
            normal=[p for p in normal if valid(p)];motion=[p for p in motion if valid(p)]
        if not normal and not motion:raise ValueError('No valid natural training observations')
        report['trainingCoverage']={'normalSource':len(mesh['normal']),'motionSource':len(mesh['motion']),'normalUsed':len(normal),'motionUsed':len(motion),
            'incompleteNaturalCoverage':len(normal)<4 or len(motion)<12,'excludedNaturalPoses':excluded}
        if args.geodesic_contacts and mesh['profileId']!='human':
            mesh=dict(mesh,contactOwners=supports[remap,0].astype(int).tolist(),_contactOwnerSource='Reviewed nearest geodesic seed group; frozen before fitting')
            report['contactOwnerSource']='Reviewed independent nearest geodesic seed group, frozen before fit'
        else:report['contactOwnerSource']='Original native frozen labels (or human none)'
        train=normal+motion
        author_metadata=None
        if args.author_samples:
            if report['skinMatrixSingularMinimum']<.999 or report['skinMatrixSingularMaximum']>1.001:raise ValueError('Native skin matrices are not rigid; resolve source scale/shear binding before rigid author-limit fitting')
            import corpse_joint_authoring as author
            profile=mesh.get('profile',fixture.get('profile'))
            if profile is None:raise ValueError('Fixture lacks frozen profile limits')
            generated,author_metadata=author.author_poses(mesh,profile,args.author_samples,args.author_seed)
            train+=generated
        if not args.allow_incomplete_training and (len(mesh.get('normal',[]))!=args.expected_normal or len(mesh.get('motion',[]))!=3*args.expected_normal):raise ValueError('Incomplete requested natural/motion fixture')
        arrays=core.pose_arrays(train,mesh['bones'],first,remap,edges,supports)
        incidence=coo_matrix((np.tile([-1.,1.],len(edges)),(np.repeat(np.arange(len(edges)),2),edges.ravel())),shape=(len(edges),len(points))).tocsr()
        penalty=np.full((len(points),1),.0002);keep=np.zeros(len(points),bool)
        tree=core.tree_regularizer(train,first,edges,supports,.0001)
        def write(path,weights):
            dense=np.zeros((len(points),len(mesh['bones'])));np.put_along_axis(dense,supports,weights,axis=1)
            np.savez_compressed(path,sourceVertices=np.asarray(mesh['sourceVertices'],np.float32),canonicalVertices=points.astype(np.float32),remap=remap.astype(np.int32),
                physicalNames=np.asarray(mesh['bones']),physicalSourceIndices=np.asarray(mesh['physicalSourceIndices'],np.int32),weights=dense.astype(np.float32),supports=supports.astype(np.int32),
                geometrySHA256=np.asarray(mesh['geometrySHA256']),profileSHA256=np.asarray(mesh['profileSHA256']),sourceSHA256=np.asarray(fixture['sourceSHA256']),contactOwners=np.asarray(mesh.get('contactOwners',[]),np.uint16))
            return dense
        def checkpoint(step,best,state):
            write(Path(str(output)+'.checkpoint.npz'),best)
            np.savez_compressed(Path(str(output)+'.optimizer.npz'),step=step,best=best,**state)
            print('CHECKPOINT',step,flush=True)
        resume=None
        if args.resume:
            suffix='.optimizer.npz'
            if not str(args.resume).endswith(suffix):raise ValueError('Resume must name a saved optimizer state')
            previous=json.loads(Path(str(args.resume)[:-len(suffix)]+'.report.json').read_text())
            if previous['fixtureSHA256']!=report['fixtureSHA256'] or previous['anchorsSHA256']!=sha(args.anchors) or previous.get('authoring')!=author_metadata or previous.get('trainingCoverage')!=report.get('trainingCoverage') or previous.get('contactOwnerSource')!=report.get('contactOwnerSource'):raise ValueError('Resume source/anchors/author sampling/valid coverage/contact labels differs')
            with np.load(args.resume,allow_pickle=False) as state:resume={key:state[key] for key in state.files}
            if resume['w'].shape!=prior.shape:raise ValueError('Resume palette shape differs')
        fitted,stats=core.fit(prior,prior,arrays[1],arrays[2],edges,incidence,1.5,args.iterations,.015,penalty,keep,tree,True,checkpoint,100,projection_mask=allowed,resume=resume)
        dense=write(Path(str(output)+'.npz'),fitted);catalog=write_catalog(Path(str(output)+'.bytes'),mesh,dense,remap)
        dense,serializedRemap,serializedOwners=read_catalog(Path(str(output)+'.bytes'),mesh)
        if not np.array_equal(serializedRemap,remap):raise ValueError('Serialized remap changed')
        allparts=np.arange(len(mesh['bones']))
        full=core.pose_arrays(train,mesh['bones'],first,remap,edges,allparts)
        report.update(status='CANDIDATE',catalog=catalog,sourceFrameMapping=anchors.get('sourceFrameMapping'),authoring=author_metadata,training=core.metrics(dense,full[1],full[2],edges,full[4]),solver=stats,anchorsSHA256=sha(args.anchors),anchorConnectivity=seeds)
        # First stress access after fit; no model/parameter selection follows.
        holdout=items(mesh,'stress')
        report['stress']=[]
        if holdout:
            test=core.pose_arrays(holdout,mesh['bones'],first,remap,edges,allparts);report['stress']=core.metrics(dense,test[1],test[2],edges,test[4])
        report['acceptance']='Not native accepted; requires independent stress, runtime surface/contact/revival checks and visual review.'
    Path(str(output)+'.report.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    print(json.dumps({'status':report['status'],'report':str(Path(str(output)+'.report.json')),'normal':report['normal'],'motion':report['motion'],'baselineLBSMax':max((r['maximumMetres'] for r in report['baselineLBS']),default=None)}),flush=True)

if __name__=='__main__':main()

