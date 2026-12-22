"""Reads the game's .Animation files (from Cities2_Data/Content/Game/*.cok, which are zip files). anim2.load(path) is the right decoder:
the elements are zstd, then byte-shuffled (12 planes), then byte-delta coded; found by checking which variant gives smooth motion."""
import struct, math, numpy as np
import compression.zstd as zstd
import anim, filt
def load(path, mode='shuf+bytedelta'):
    r=anim.R(open(path,'rb').read()); r.u('<H')
    hier=r.arr(); name=r.str(); typ=r.i32(); layer=r.i32(); shapes=r.arr(); bones=r.arr()
    fc=r.i32(); fr=r.i32(); pmin=r.u('<3f'); prng=r.u('<3f'); n=r.i32(); c=r.i32()
    raw=zstd.decompress(r.b[r.p:r.p+c])
    b=filt.variants(raw,n)[mode]
    els=[]
    for i in range(n):
        a,bb,cc=struct.unpack_from('<3I',b,i*12)
        pos=[pmin[k]+(x/65535)*prng[k] for k,x in enumerate((a&0xffff,a>>16,bb&0xffff))]
        els.append((np.array(pos),np.array(anim.unpackq((bb>>16,cc&0x7fff,(cc>>15)&0x7fff),cc>>30))))
    S=max(1,len(shapes))
    def sample(bone, frame=0, shape=0):
        return els[(frame*len(bones)+bone)*S+shape]
    return dict(hier=hier,name=name,type=typ,layer=layer,shapes=shapes,bones=bones,frames=fc,rate=fr,sample=sample,n=n)
def qmul(a,b):
    x1,y1,z1,w1=a; x2,y2,z2,w2=b
    return np.array([w1*x2+x1*w2+y1*z2-z1*y2, w1*y2-x1*z2+y1*w2+z1*x2, w1*z2+x1*y2-y1*x2+z1*w2, w1*w2-x1*x2-y1*y2-z1*z2])
def qrot(q,v):
    u=np.array(q[:3]); s=q[3]
    return 2*np.dot(u,v)*u+(s*s-np.dot(u,u))*np.array(v)+2*s*np.cross(u,v)
def fk(hier, local):
    W=[None]*len(hier)
    for i,p in enumerate(hier):
        pos,q=local[i]
        if p<0: W[i]=(pos,q)
        else:
            pp,pq=W[p]; W[i]=(pp+qrot(pq,pos), qmul(pq,q))
    return W
