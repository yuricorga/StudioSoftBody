import numpy as np,sys,glob
O=sys.argv[1]
for pr in sys.argv[2:]:
    x,y=pr.split(':')
    for at in ('18','6'):
        a=np.fromfile('%s/%s-%s.f32'%(O,x,at),'f4').reshape(-1,3); b=np.fromfile('%s/%s-%s.f32'%(O,y,at),'f4').reshape(-1,3)
        d=np.linalg.norm(a-b,axis=1)*1000; print('%-24s hand %2s mm out: moved >0.5 mm %5d rows, >1 mm %5d, >2 mm %5d, most %.1f mm, sum %.0f'%(pr,at,(d>.5).sum(),(d>1).sum(),(d>2).sum(),d.max(),d.sum()))
