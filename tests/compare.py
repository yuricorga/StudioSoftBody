import numpy as np,sys
O=sys.argv[1]
for h in ('hand4','hand3'):
    o=np.fromfile(O+'/%s-old.f32'%h,'f4').reshape(40,-1,3)
    for n in sys.argv[2:]:
        try: a=np.fromfile(O+'/%s-%s.f32'%(h,n),'f4').reshape(40,-1,3)
        except Exception as e: print(h,n,e); continue
        d=np.linalg.norm(a-o,axis=2)*1000; print('%s %-9s vs 0.4.11: max %.2f mm, rows off by >0.5 mm %d, >2 mm %d (avg per frame)'%(h,n,d.max(),(d>.5).sum()/40,(d>2).sum()/40))
