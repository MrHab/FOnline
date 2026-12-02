"""Author joint-limit skin-training poses after native frame validation.

No stress data is read here. The source fixture must export the actual PhysX
joint frame and neutral relative rotation; GLB bind frames alone are not a
replacement for the relaxed shoulder neutral used by humanoids.
"""
import numpy as np
from scipy.spatial.transform import Rotation
from scipy.stats import qmc

def rotation(matrix):
    u,_,vt=np.linalg.svd(matrix);result=u@vt
    if np.linalg.det(result)<0:u[:,-1]*=-1;result=u@vt
    return result

def decode(relative,frame,neutral):
    q=Rotation.from_matrix((frame.T@neutral.T@relative@frame).T).as_quat()
    if q[3]<0:q=-q
    flex=q.copy();flex[1:3]=0;flex/=np.linalg.norm(flex)
    swing=(Rotation.from_quat(q)*Rotation.from_quat(flex).inv()).as_quat()
    value=-np.degrees(2*np.arctan2([flex[0],swing[1],swing[2]],[flex[3],swing[3],swing[3]]))
    return (value+180)%360-180

def relative_for(flex,y,z,frame,neutral):
    swing=np.array([0.,-np.tan(np.radians(y)/2),-np.tan(np.radians(z)/2),1.]);swing/=np.linalg.norm(swing)
    connected=Rotation.from_quat(swing)*Rotation.from_rotvec([-np.radians(flex),0,0])
    return neutral@frame@connected.inv().as_matrix()@frame.T

def validate_frames(mesh,profile):
    if len(profile['parts'])!=len(mesh['bones']):raise ValueError('Profile/physical-part count mismatch')
    frames=Rotation.from_quat(np.asarray(mesh['jointFrames'])).as_matrix()
    neutral=Rotation.from_quat(np.asarray(mesh['neutralRelatives'])).as_matrix()
    initial=np.asarray(mesh['initialFrames'],float).reshape(-1,4,4);parents=mesh['parents'];worst=0.;rows=[]
    # Only normal poses calibrate the decomposition. Stress stays independent.
    for pose in mesh['normal']:
        matrices=np.asarray(pose['matrices'],float).reshape(-1,4,4)
        current=np.asarray([rotation(matrices[b,:3,:3]@initial[b,:3,:3]) for b in range(len(initial))])
        native={a['bone']:a for a in pose['jointAngles']}
        for b,parent in enumerate(parents):
            if parent<0:continue
            name=profile['parts'][b]['bone'];measured=decode(current[parent].T@current[b],frames[b],neutral[b])
            expected=np.array([native[name][k] for k in ('flexion','twist','side')]);error=(measured-expected+180)%360-180
            maximum=float(np.abs(error).max());worst=max(worst,maximum)
            rows.append({'scenario':pose['scenario'],'bone':name,'errorDegrees':maximum})
    if not rows:raise ValueError('No normal/native joint-angle observations')
    return {'maximumErrorDegrees':worst,'joints':rows}

def author_poses(mesh,profile,samples=32,seed=1942):
    validation=validate_frames(mesh,profile)
    if validation['maximumErrorDegrees']>.002:raise ValueError('Native joint-frame decomposition mismatch')
    if samples<16 or samples&(samples-1):raise ValueError('Use a predetermined power-of-two Sobol sample count >=16')
    initial=np.asarray(mesh['initialFrames'],float).reshape(-1,4,4);q=np.asarray(mesh['joints'],float);parents=mesh['parents']
    ir=np.asarray([rotation(frame[:3,:3]) for frame in initial]);frames=Rotation.from_quat(mesh['jointFrames']).as_matrix();neutral=Rotation.from_quat(mesh['neutralRelatives']).as_matrix()
    design=qmc.Sobol(d=3*(len(q)-1),scramble=True,seed=seed).random_base2(int(np.log2(samples)))
    result=[];parameters=[];maximumRoundtrip=0.;maximumAnchor=0.
    for sample in range(samples):
        matrices=np.tile(np.eye(4),(len(q),1,1));current=np.zeros((len(q),3,3));row=[]
        for b,parent in enumerate(parents):
            if parent<0:current[b]=ir[b];continue
            definition=profile['parts'][b];u=design[sample,(b-1)*3:b*3]
            t=float(u[0]) if sample%4 else float((sample//4+b)%2)
            low=definition['low']+4;high=definition['high']-4
            if low>high:raise ValueError('Authored flexion window narrower than runtime joint margins')
            flex=low+t*(high-low);radius=1. if sample%2==0 else np.sqrt(u[1]);phase=2*np.pi*u[2]
            ylimit=max(.5,definition.get('twist',0)-4) if definition.get('twist',0)>0 else 0.
            zlimit=max(.5,definition.get('side',0)-4) if definition.get('side',0)>0 else 0.
            y=np.degrees(2*np.arctan(np.tan(np.radians(ylimit)/2)*radius*np.cos(phase)))
            z=np.degrees(2*np.arctan(np.tan(np.radians(zlimit)/2)*radius*np.sin(phase)))
            relative=relative_for(flex,y,z,frames[b],neutral[b]);decoded=decode(relative,frames[b],neutral[b])
            maximumRoundtrip=max(maximumRoundtrip,float(np.abs(decoded-[flex,y,z]).max()))
            current[b]=current[parent]@relative;matrices[b,:3,:3]=current[b]@ir[b].T
            point=matrices[parent,:3,:3]@q[b]+matrices[parent,:3,3];matrices[b,:3,3]=point-matrices[b,:3,:3]@q[b]
            maximumAnchor=max(maximumAnchor,float(np.linalg.norm(matrices[b,:3,:3]@q[b]+matrices[b,:3,3]-point)))
            row.append([float(flex),float(y),float(z)])
        result.append({'scenario':'author-limit-%02d'%sample,'seconds':-1,'synthetic':True,'matrices':matrices.reshape(-1,16).tolist(),
            'vertices':mesh['vertices'],'rendered':mesh['vertices'],'joints':mesh['joints'],'parents':parents})
        parameters.append(row)
    return result,{'seed':seed,'samples':samples,'method':'Sobol3perJoint; quarterFlexStops; halfSwingConeBoundary',
        'nativeFrameErrorDegrees':validation['maximumErrorDegrees'],'maximumRoundtripDegrees':maximumRoundtrip,'maximumAnchorErrorMetres':maximumAnchor,
        'parameters':parameters,'holdoutPolicy':'Stress never read in frame validation or authoring.'}
