"""Frozen numerical core for the authored geodesic8 corpse-skin recipe."""
import json,struct,time
import numpy as np

def read_catalog(path):
    data=path.read_bytes(); assert data[:8] in [b'ROAGSK1\0',b'ROAGSK2\0']
    influences=8 if data[:8]==b'ROAGSK2\0' else 4
    cur=40
    def integer():
        nonlocal cur
        x=struct.unpack_from('<I',data,cur)[0];cur+=4;return x
    names=[]
    for _ in range(integer()):
        n=integer();names.append(data[cur:cur+n].decode());cur+=n
    count=integer();positions=np.zeros((count,3));weights=np.zeros((count,len(names)))
    for i in range(count):
        row=struct.unpack_from(f'<3f{influences}H{influences}f',data,cur);cur+=12+6*influences
        positions[i]=row[:3]
        for bone,weight in zip(row[3:3+influences],row[3+influences:]):weights[i,bone]+=weight
    flat_count=integer();remap=np.frombuffer(data,dtype='<u2',count=flat_count,offset=cur).copy()
    assert cur+flat_count*2==len(data)
    return data[:40],names,positions,weights,remap

def write_catalog(path,header,names,positions,weights,remap,influences=4):
    assert influences in [4,8]
    out=bytearray((b'ROAGSK2\0' if influences==8 else b'ROAGSK1\0')+header[8:]);out+=struct.pack('<I',len(names))
    for name in names:
        encoded=name.encode();out+=struct.pack('<I',len(encoded))+encoded
    out+=struct.pack('<I',len(positions))
    for pos,row in zip(positions,weights):
        ids=np.argsort(-row,kind='stable')[:influences];vals=row[ids];vals/=vals.sum()
        out+=struct.pack(f'<3f{influences}H{influences}f',*pos,*ids,*vals)
    out+=struct.pack('<I',len(remap))+remap.astype('<u2').tobytes()
    path.write_bytes(out)

def simplex(x):
    u=np.sort(x,axis=1)[:,::-1];css=np.cumsum(u,axis=1)-1
    positive=u-css/np.arange(1,x.shape[1]+1)>0
    rho=positive.sum(1)-1; theta=css[np.arange(len(x)),rho]/(rho+1)
    return np.maximum(x-theta[:,None],0)

def pose_arrays(items,names,first,remap,edges,supports):
    rests=[]; targets=[]; lengths=[]; rendered=[];scenarios=[]
    for item in items:
        full=np.asarray(item['vertices'],dtype=float)
        rest=full[first]; matrix=np.asarray(item['matrices'],dtype=float).reshape(len(names),4,4)
        if len(supports.shape)==1:
            transformed=np.einsum('kij,nj->nki',matrix[:,:3,:3],rest)+matrix[None,:,:3,3]
        else:
            selected=matrix[supports]
            transformed=np.einsum('nkij,nj->nki',selected[:,:,:3,:3],rest)+selected[:,:,:3,3]
        rests.append(rest);targets.append(transformed)
        lengths.append(np.linalg.norm(rest[edges[:,1]]-rest[edges[:,0]],axis=1))
        rendered.append(np.asarray(item['rendered'],dtype=float)[first])
        scenarios.append(item.get('scenario',str(len(scenarios))))
        # Flat duplicates must carry the same positions, not merely the same IDs.
        error=np.max(np.linalg.norm(full-rest[remap],axis=1))
        if error>1e-5:raise ValueError(f'Incompatible weld: {scenarios[-1]} error={error}')
    return np.asarray(rests),np.asarray(targets),np.asarray(lengths),np.asarray(rendered),scenarios

def metrics(weights,targets,lengths,edges,scenarios):
    after=np.einsum('nk,pnkc->pnc',weights,targets); reports=[]
    for pose,name in enumerate(scenarios):
        distance=np.linalg.norm(after[pose,edges[:,1]]-after[pose,edges[:,0]],axis=1)
        ratios=distance/np.maximum(lengths[pose],1e-8)
        gate=lengths[pose]>=.02;indices=np.flatnonzero(gate)
        worst=indices[np.argmax(ratios[indices])]
        reports.append({'scenario':name,'maximum':float(ratios[worst]),
            'p99':float(np.quantile(ratios[gate],.99)),'over2':int(np.sum(ratios[gate]>=2)),
            'minimum':float(ratios[gate].min()),'p01':float(np.quantile(ratios[gate],.01)),
            'under0_3':int(np.sum(ratios[gate]<.3)),
            'worstEdge':edges[worst].tolist(),'rest':float(lengths[pose,worst])})
    return reports

def fit(initial,prior,targets,lengths,edges,incidence,target,iterations,lr,penalty,keep,tree=None,augmented=False,checkpoint=None,early_streak=0,projection_mask=None,resume=None):
    w=initial.copy();z=w.copy();acceleration=1.
    transpose=incidence.T.tocsr();best=w.copy();best_max=float('inf');best_score=(float('inf'),float('inf'));start=time.perf_counter()
    # Probe ignores edges <2cm; retain them with a 1cm numerical scale to avoid
    # making tiny sculpt triangles dominate the entire anatomical fit.
    scale=np.maximum(lengths,.01);normalizer=len(targets)
    dual=np.zeros_like(lengths)
    def evaluate(values,gradient=True):
        points=np.einsum('nk,pnkc->pnc',values,targets)
        grad=np.zeros_like(values) if gradient else None;loss=0.;maximum=0.
        for p in range(len(targets)):
            delta=incidence@points[p]; norm=np.linalg.norm(delta,axis=1)
            raw_violation=(norm-target*lengths[p])/scale[p]
            violation=np.maximum(raw_violation+(dual[p] if augmented else 0),0)
            if gradient:
                coefficient=violation/(scale[p]*np.maximum(norm,1e-10))
                gpoint=transpose@(delta*coefficient[:,None])
                grad+=np.einsum('nc,nkc->nk',gpoint,targets[p])/normalizer
            loss+=float(.5*np.sum(violation**2))/normalizer
            gate=lengths[p]>=.02
            maximum=max(maximum,float(np.max(norm[gate]/lengths[p,gate])))
        difference=values-prior
        if gradient:grad+=penalty*difference
        anatomy_loss=float(.5*np.sum(penalty*difference*difference))
        if tree is not None:
            subtree,coeff,supports,tree_weight=tree
            full=np.zeros((len(values),len(subtree)));np.put_along_axis(full,supports,values,axis=1)
            delta_q=incidence@(full@subtree)
            anatomy_loss+=float(.5*tree_weight*np.sum((coeff*delta_q)**2))
            if gradient:
                fullgrad=(transpose@(tree_weight*coeff*coeff*delta_q))@subtree.T
                grad+=np.take_along_axis(fullgrad,supports,axis=1)
        loss+=anatomy_loss
        return loss,grad,maximum,anatomy_loss
    lipschitz=1000.;feasible_streak=0;early_stopped=False;start_step=0
    if resume is not None:
        w=np.asarray(resume['w']).copy();z=np.asarray(resume['z']).copy();dual=np.asarray(resume['dual']).copy()
        best=np.asarray(resume['best']).copy();best_score=tuple(np.asarray(resume['bestScore']).tolist())
        acceleration=float(resume['acceleration']);lipschitz=float(resume['lipschitz']);start_step=int(resume['step'])
        feasible_streak=int(resume['feasibleStreak']);best_max=evaluate(best,False)[2]
        if start_step>=iterations:raise ValueError('Resume requires a larger total iteration limit')
        print('RESUME',start_step,'best',best_max,flush=True)
    for step in range(start_step+1,iterations+1):
        loss,grad,_,_=evaluate(z)
        while True:
            projected=z-grad/lipschitz
            if projection_mask is not None:projected=np.where(projection_mask,projected,-1e30)
            proposal=simplex(projected)
            if projection_mask is not None:proposal[~projection_mask]=0
            proposal[keep]=initial[keep]
            difference=proposal-z
            nextloss,_,maximum,anatomy_loss=evaluate(proposal,False)
            upper=loss+float(np.sum(grad*difference))+.5*lipschitz*float(np.sum(difference*difference))
            if nextloss<=upper+1e-8:break
            lipschitz*=2
        score=(max(maximum-(target+.15),0),anatomy_loss)
        if score<best_score:
            best_score=score;best_max=maximum;best=proposal.copy()
        nextacc=(1+np.sqrt(1+4*acceleration*acceleration))/2
        oldz=z
        z=proposal+(acceleration-1)/nextacc*(proposal-w)
        # Adaptive restart of accelerated projected gradient.
        if np.sum((oldz-proposal)*(proposal-w))>0:nextacc=1.;z=proposal.copy()
        w=proposal;acceleration=nextacc;lipschitz=max(1.,lipschitz*.98)
        feasible_streak=feasible_streak+1 if maximum<target+.15 else 0
        if augmented and step%200==0:
            current_points=np.einsum('nk,pnkc->pnc',w,targets)
            for p in range(len(targets)):
                violation=(np.linalg.norm(incidence@current_points[p],axis=1)-target*lengths[p])/scale[p]
                dual[p]=np.maximum(0,dual[p]+violation)
            z=w.copy();acceleration=1.
        if step==1 or step%100==0:
            print(json.dumps({'step':step,'loss':nextloss,'maxTraining':maximum,'best':best_max,'L':lipschitz,
                'seconds':time.perf_counter()-start}),flush=True)
        early_stopped=bool(early_streak and feasible_streak>=early_streak)
        if checkpoint and (step%100==0 or early_stopped):
            checkpoint(step,best,{'w':w,'z':z,'dual':dual,'acceleration':acceleration,'lipschitz':lipschitz,
                'bestScore':np.asarray(best_score),'feasibleStreak':feasible_streak})
        if early_stopped:
            print('TRAIN_EARLY_STOP',step,'consecutive',feasible_streak,'maximum',maximum,flush=True)
            break
    return best,{'bestTrainingMaximum':best_max,'seconds':time.perf_counter()-start,'augmented':augmented,
        'initialIteration':start_step,'iterationsCompleted':step,'earlyStopped':early_stopped,
        'selection':f'training feasibility below{target+.15}, then anatomy objective; no stress access'}

def tree_regularizer(items,first,edges,supports,weight):
    if not weight:return None
    parents=np.asarray(items[0]['parents'],dtype=int);k=len(parents);joints=np.flatnonzero(parents>=0)
    subtree=np.zeros((k,len(joints)))
    for bone in range(k):
        ancestor=bone
        while ancestor>=0:
            subtree[bone,joints==ancestor]=1;ancestor=parents[ancestor]
    coeff=np.zeros((len(edges),len(joints)));anchor_error=0.
    for item in items:
        rest=np.asarray(item['vertices'])[first];q=np.asarray(item['joints'])
        length=np.linalg.norm(rest[edges[:,1]]-rest[edges[:,0]],axis=1)
        midpoint=(rest[edges[:,0]]+rest[edges[:,1]])*.5
        coeff=np.maximum(coeff,(2*np.linalg.norm(midpoint[:,None,:]-q[None,joints,:],axis=2)+.01)/np.maximum(length[:,None],.01))
        matrices=np.asarray(item['matrices']).reshape(k,4,4)
        diff=matrices[joints,:3,:]-matrices[parents[joints],:3,:]
        gap=np.einsum('nij,nj->ni',diff,np.column_stack((q[joints],np.ones(len(joints)))))
        anchor_error=max(anchor_error,float(np.linalg.norm(gap,axis=1).max()))
    if anchor_error>.01:raise ValueError(f'Initial joint metadata does not match bindposes: {anchor_error}')
    print('TREE_REGULARIZER_ANCHOR_ERROR',anchor_error,flush=True)
    return subtree,coeff,supports,weight
