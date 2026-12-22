import struct, sys, math
import compression.zstd as zstd
class R:
    def __init__(s,b): s.b=b; s.p=0
    def u(s,f): v=struct.unpack_from(f,s.b,s.p); s.p+=struct.calcsize(f); return v if len(v)>1 else v[0]
    def i32(s): return s.u('<i')
    def arr(s): n=s.i32(); return [s.i32() for _ in range(n)]
    def str(s):
        n=0; sh=0
        while True:
            c=s.b[s.p]; s.p+=1; n|=(c&0x7f)<<sh; sh+=7
            if c<0x80: break
        v=s.b[s.p:s.p+n].decode(); s.p+=n; return v
def unshuffle(raw, n, size, mode):
    if mode=='none': return raw
    if mode=='bytes':  # byte planes over the whole element
        out=bytearray(n*size)
        for k in range(size):
            out[k::size]=raw[k*n:(k+1)*n]
        return bytes(out)
def unpackq(p, idx):
    v=[]
    for x in p:
        x=(x & 0x3fff)-(x & 0x4000); v.append(x/16383*0.70710677)
    w=math.sqrt(max(0,1-sum(a*a for a in v)))
    x,y,z=v
    return {0:(w,x,y,z),1:(x,w,y,z),2:(x,y,w,z),3:(x,y,z,w)}[idx]
def load(path, mode='bytes'):
    r=R(open(path,'rb').read()); ver=r.u('<H')
    hier=r.arr(); name=r.str(); typ=r.i32(); layer=r.i32(); shapes=r.arr(); bones=r.arr()
    fc=r.i32(); fr=r.i32(); pmin=r.u('<3f'); prng=r.u('<3f'); n=r.i32(); csz=r.i32()
    raw=zstd.decompress(r.b[r.p:r.p+csz])
    raw=unshuffle(raw,n,12,mode)
    els=[]
    for i in range(n):
        a,b,c=struct.unpack_from('<3I',raw,i*12)
        pos=[pmin[k]+((x&0xffff)/65535)*prng[k] for k,x in enumerate((a&0xffff,a>>16,b&0xffff))]
        q=unpackq((b>>16,c&0x7fff,(c>>15)&0x7fff),c>>30)
        els.append((pos,q))
    return dict(hier=hier,name=name,type=typ,layer=layer,shapes=shapes,bones=bones,frames=fc,rate=fr,pmin=pmin,prange=prng,n=n,els=els,left=len(r.b)-r.p-csz)
if __name__=='__main__':
    for p in sys.argv[1:]:
        for mode in ('bytes','none'):
            d=load(p,mode)
            print('==',mode,{k:v for k,v in d.items() if k!='els'})
            for i,(pos,q) in enumerate(d['els'][:6]): print('  ',i,[round(x,4) for x in pos],[round(x,3) for x in q], round(sum(x*x for x in q),3))
