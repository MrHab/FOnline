"""Reproduce the accepted 600-step Gari corpse skin, without writing Assets.

Python 3.12; install requirements-gari-corpse-skin.txt. From repository root:
  python tools/blender/build_gari_corpse_skin_author8.py --verify-inputs
  python tools/blender/build_gari_corpse_skin_author8.py --build
  python tools/blender/build_gari_corpse_skin_author8.py --verify-catalog PATH

The frozen authored training poses contain normal4, motion12, and32 joint-limit
samples (Sobol seed1942). Stress4 is a separate verifier fixture and is opened
only after fitting. No live Unity export or Library experiment is required.
The original GLB is identity-checked and never modified. Output is Library by
default; transfer to runtime is a separate, explicit integration step.
"""
import argparse,gzip,hashlib,json,tempfile
from pathlib import Path
import numpy as np
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import dijkstra
import gari_corpse_skin_fit as core

ROOT=Path(__file__).resolve().parents[2]
FIXTURE=ROOT/'art/models/gari-rodin/corpse-skin-author8'

def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest()

def load_poses(path,remap):
    with np.load(path,allow_pickle=False) as data:
        result=[]
        for p,name in enumerate(data['scenarios']):
            result.append({'scenario':str(name),'vertices':data['vertices'][p][remap],
                'rendered':data['rendered'][p][remap],'matrices':data['matrices'][p],
                'joints':data['joints'][p],'parents':data['parents'][p]})
        return result

def palettes(names,positions):
    top=np.load(FIXTURE/'topology.npz',allow_pickle=False)
    vertices=top['vertices'];edges=top['edges'];unity=np.column_stack((-vertices[:,0],vertices[:,2],-vertices[:,1]))
    # Catalog unique indices and authored Blender indices are the same contract.
    if not np.allclose(unity,positions,rtol=0,atol=2e-5):raise ValueError('Topology/catalog index mismatch')
    lengths=np.linalg.norm(vertices[edges[:,1]]-vertices[edges[:,0]],axis=1)
    if np.any(lengths<=0):raise ValueError('Degenerate topology edges')
    graph=coo_matrix((np.r_[lengths,lengths],(np.r_[edges[:,0],edges[:,1]],np.r_[edges[:,1],edges[:,0]])),shape=(len(vertices),len(vertices))).tocsr()
    anchors=json.loads((FIXTURE/'anchors.json').read_text(encoding='utf-8'))
    fields=np.asarray([dijkstra(graph,directed=False,indices=anchors['groups'][name],min_only=True) for name in names]).T
    if not np.isfinite(fields).all():raise ValueError('Disconnected anchor field')
    return np.argsort(fields,axis=1,kind='stable')[:,:8]

def validate_inputs():
    recipe=json.loads((FIXTURE/'recipe.json').read_text(encoding='utf-8'))
    for filename,expected in recipe['inputsSHA256'].items():
        if sha(FIXTURE/filename)!=expected:raise ValueError('Changed frozen input: '+filename)
    for filename,expected in recipe.get('toolsSHA256',{}).items():
        if sha(ROOT/filename)!=expected:raise ValueError('Changed recipe code: '+filename)
    if sha(ROOT/recipe['sourceGLB'])!=recipe['sourceGLBSHA256']:raise ValueError('Accepted Rodin GLB changed')
    if sha(ROOT/recipe['sourceBlend'])!=recipe['sourceBlendSHA256']:raise ValueError('Authored Blend topology source changed')
    return recipe

def main():
    parser=argparse.ArgumentParser(description=__doc__,formatter_class=argparse.RawDescriptionHelpFormatter)
    mode=parser.add_mutually_exclusive_group(required=True)
    mode.add_argument('--verify-inputs',action='store_true');mode.add_argument('--build',action='store_true')
    mode.add_argument('--verify-catalog',type=Path)
    parser.add_argument('--output',type=Path,default=ROOT/'unity-client/Library/GariCorpseSkin.author8-reproduced.bytes')
    parser.add_argument('--report',type=Path,default=ROOT/'unity-client/Library/gari-corpse-skin-author8-verification.json')
    parser.add_argument('--allow-candidate',action='store_true',help='Allow another catalog SHA for offline candidate evaluation; default verifies the accepted contract')
    args=parser.parse_args();recipe=validate_inputs()
    if 'assets' in [part.casefold() for part in args.report.resolve().parts]:raise ValueError('Verification report must stay outside Assets')
    if args.verify_inputs:
        print(json.dumps({'status':'PASS','inputs':len(recipe['inputsSHA256']),'sourceSHA256':recipe['sourceGLBSHA256']}));return
    with tempfile.TemporaryDirectory(prefix='gari-author8-') as temp:
        prior=Path(temp)/'prior.bytes';prior.write_bytes(gzip.decompress((FIXTURE/'prior.bytes.gz').read_bytes()))
        header,names,positions,current,remap=core.read_catalog(prior)
        if header[8:].hex()!=recipe['sourceGLBSHA256']:raise ValueError('Catalog source mismatch')
    geometry=np.load(FIXTURE/'geometry.npz',allow_pickle=False);edges=geometry['edges']
    if not np.array_equal(geometry['remap'],remap):raise ValueError('Fixture remap mismatch')
    first=np.zeros(len(current),dtype=int)
    for i in range(len(remap)-1,-1,-1):first[remap[i]]=i
    items=load_poses(FIXTURE/'train.npz',remap)
    assert len(items)==48
    if args.build:
        if 'assets' in [part.casefold() for part in args.output.resolve().parts]:raise ValueError('Generator output must be reviewed before copying into Assets')
        args.output.parent.mkdir(parents=True,exist_ok=True)
        supports=palettes(names,positions);dense=np.load(FIXTURE/'dense-prior.npz',allow_pickle=False)['weights']
        footmass=current[:,np.array(['Foot' in name for name in names])].sum(1);keep=footmass>.995
        initial=np.take_along_axis(dense,supports,axis=1);initial/=initial.sum(1,keepdims=True)
        initial[keep]=np.take_along_axis(current[keep],supports[keep],axis=1)
        initial[keep]/=initial[keep].sum(1,keepdims=True)
        arrays=core.pose_arrays(items,names,first,remap,edges,supports)
        n=len(edges);incidence=coo_matrix((np.tile([-1.,1.],n),(np.repeat(np.arange(n),2),edges.ravel())),shape=(n,len(current))).tocsr()
        penalty=np.full((len(current),1),.0002);penalty[footmass>.7]=.02
        tree=core.tree_regularizer(items,first,edges,supports,.0001)
        def checkpoint(step,best,state):
            weights=np.zeros_like(current);np.put_along_axis(weights,supports,best,axis=1)
            core.write_catalog(args.output.with_suffix('.checkpoint.bytes'),header,names,positions,weights,remap,influences=8)
            print('CHECKPOINT',step,flush=True)
        fitted,stats=core.fit(initial,initial,arrays[1],arrays[2],edges,incidence,1.5,600,.015,penalty,keep,tree,True,checkpoint,100)
        result=np.zeros_like(current);np.put_along_axis(result,supports,fitted,axis=1)
        core.write_catalog(args.output,header,names,positions,result,remap,influences=8)
        catalog=args.output
    else:catalog=args.verify_catalog;stats=None
    head2,names2,pos2,weights,remap2=core.read_catalog(catalog)
    if head2[8:]!=header[8:] or names2!=names or not np.array_equal(pos2,positions) or not np.array_equal(remap2,remap):raise ValueError('Catalog shape/source mismatch')
    if np.max(np.abs(weights.sum(1)-1))>1e-6 or np.any(weights<0) or np.any((weights>0).sum(1)>8):raise ValueError('Invalid weights')
    selected=np.arange(len(names));arrays=core.pose_arrays(items,names,first,remap,edges,selected)
    train=core.metrics(weights,arrays[1],arrays[2],edges,arrays[4])
    # First access to independent stress: fitting has finished, no selection follows.
    stress_items=load_poses(FIXTURE/'stress-verifier.npz',remap)
    holdout=core.pose_arrays(stress_items,names,first,remap,edges,selected)
    stress=core.metrics(weights,holdout[1],holdout[2],edges,holdout[4])
    baseline_error=0.
    for item in items[:16]+stress_items:
        a=core.pose_arrays([item],names,first,remap,edges,selected)
        baseline_error=max(baseline_error,float(np.linalg.norm(np.einsum('nk,pnkc->pnc',current,a[1])[0]-a[3][0],axis=1).max()))
    identical=sha(catalog)==recipe['expectedOutputSHA256']
    passed=all(p['maximum']<2 for p in train+stress) and (identical or args.allow_candidate)
    report={'status':'PASS' if passed else 'FAIL','scope':'offline stretch; not a universal volume or runtime proof',
        'outputSHA256':sha(catalog),'expectedSHA256':recipe['expectedOutputSHA256'],
        'byteIdenticalToAccepted600':identical,'candidateEvaluation':args.allow_candidate,
        'normal':train[:4],'motion':train[4:16],'synthetic':train[16:],'stress':stress,
        'baselineLBSMaximumErrorMeters':baseline_error,'solver':stats}
    args.report.parent.mkdir(parents=True,exist_ok=True)
    args.report.write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    print(json.dumps({'status':report['status'],'output':str(catalog),'SHA256':sha(catalog),
        'byteIdentical':report['byteIdenticalToAccepted600'],'trainMaximum':max(p['maximum'] for p in train),
        'stressMaximum':max(p['maximum'] for p in stress),'baselineLBSMaximumErrorMeters':baseline_error}),flush=True)
    if baseline_error>1e-5:raise SystemExit('FAIL: frozen native LBS mismatch')
    if not passed:raise SystemExit(1)

if __name__=='__main__':main()
