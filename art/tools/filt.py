import numpy as np
def variants(raw, n, size=12):
    a=np.frombuffer(raw,dtype=np.uint8)
    out={}
    # shuffled byte planes
    sh=a.reshape(size,n).T.copy()  # n x size
    nos=a.reshape(n,size).copy()
    for nm,m in (('shuf',sh),('noshuf',nos)):
        out[nm]=m
        out[nm+'+bytedelta']=np.cumsum(m.astype(np.uint64),axis=0).astype(np.uint8)
        u=m.view('<u4').reshape(n,size//4)
        out[nm+'+u32delta']=np.cumsum(u.astype(np.uint64),axis=0).astype(np.uint32).view(np.uint8).reshape(n,size)
        u2=m.view('<u2').reshape(n,size//2)
        out[nm+'+u16delta']=np.cumsum(u2.astype(np.uint64),axis=0).astype(np.uint16).view(np.uint8).reshape(n,size)
    return {k:v.tobytes() for k,v in out.items()}
