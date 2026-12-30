import torch,torch.nn as nn,random,numpy as np,sys,time
from multiprocessing import Pool
from data import *
H=40;W=400
P=list('.,:;!?()-/"«»+*')
CH=TL+['\u2d70','\u2d7f']+list('0123456789')+P+ND+NL+NM+[chr(c) for c in range(0x7f4,0x7fb)]+MT+MV+[chr(c) for c in range(0xabeb,0xabee)]+[chr(c) for c in range(0xabf0,0xabfa)]+[chr(c) for c in range(0x780,0x7b2)]+[chr(c) for c in list(range(0x1000,0x10a0))]+['\u060c','\u061b','\u061f']+[' ']
SHN=[d for d in T['Myanmar'] if sum('\u1075'<=c<='\u108f' for w in d for c in w)>.12*sum(map(len,d))]
print('shan',len(SHN),sum(map(len,SHN)))
def ctext(k,r):
    if k!='Shan': return text(k,r,True)
    d=r.choice(SHN);i=r.randrange(len(d));s=' '.join(d[i:i+r.randint(1,4)]);o=r.randrange(max(1,len(s)-24));s=s[o:o+r.randint(4,30)]
    while s and (s[0] in '\u102b\u102c\u102d\u102e\u102f\u1030\u1031\u1032\u1036\u1037\u1038\u1039\u103a\u103b\u103c\u103d\u103e' or '\u1082'<=s[0]<='\u108d'): s=s[1:]
    return s
import glob
F['Nko']=F['Nko']+[f for f in F['Nko'] if 'NotoSansNKo' in f[0]]*4
F['Tifinagh']=F['Tifinagh']+[f for f in F['Tifinagh'] if 'NotoSansTifinagh-' in f[0]]*6
SF=[f for f in F['Myanmar'] if all(ord(c) in cmap(*f) for c in '\u1075\u1078\u107c\u1086\u1087\u1088')]
print('fuentes shan',len(SF))
IX={c:i+1 for i,c in enumerate(CH)}
def make(seed):
    r=random.Random(seed);np.random.seed(seed%2**32);X=[];Y=[]
    while len(X)<192:
        k=r.choice(['Tifinagh','Tifinagh','Nko','mni','Thaana','Thaana','Shan','Shan'])
        s=''.join(c for c in ctext(k,r) if c in IX)
        if not s.strip(): continue
        if r.random()<.2: s=s.strip()+r.choice('.,:!?') 
        try:a=render(s,'Myanmar' if k=='Shan' else k,r,H,fonts=SF if k=='Shan' else None,rec=True)
        except Exception: continue
        if a is None: continue
        a,s=a
        if a.shape[1]>W: continue
        lab=[IX[c] for c in (s[::-1] if k in('Nko','Thaana') else s)]
        need=len(lab)+sum(a==b for a,b in zip(lab,lab[1:]))
        if not lab or a.shape[1]//4<need: continue
        p=np.zeros((H,W),np.float32);p[:,:a.shape[1]]=a;X.append(p);Y.append((lab,a.shape[1],k))
    return np.stack(X),Y
def c(i,o,s=1,p=None):
    l=[nn.Conv2d(i,o,3,1,1,bias=False),nn.BatchNorm2d(o),nn.ReLU()]
    if p:l.append(nn.MaxPool2d(p))
    return nn.Sequential(*l)
def stream(p,q=10):
    from collections import deque
    d=deque(p.apply_async(make,(i,)) for i in range(q));i=q
    while True:
        yield d.popleft().get();d.append(p.apply_async(make,(i,)));i+=1
class Net(nn.Module):
    def __init__(s):
        super().__init__()
        s.f=nn.Sequential(nn.Conv2d(1,24,3,2,1,bias=False),nn.BatchNorm2d(24),nn.ReLU(),c(24,48,p=2),c(48,96,p=(2,1)),c(96,144,p=(5,1)))
        s.g=nn.LSTM(144,112,1,bidirectional=True,batch_first=True);s.o=nn.Linear(224,len(CH)+1)
    def forward(s,x): return s.o(s.g(s.f(x).squeeze(2).transpose(1,2))[0])
class Out(nn.Module):
    def __init__(s,n): super().__init__();s.n=n
    def forward(s,x): return s.n(x).softmax(-1)
def dec(z):
    o=[];l=0
    for i in z.argmax(-1).tolist():
        if i and i!=l:o.append(i)
        l=i
    return o
def ed(a,b):
    d=list(range(len(b)+1))
    for i,x in enumerate(a,1):
        p,d[0]=d[0],i
        for j,y in enumerate(b,1): p,d[j]=d[j],min(d[j]+1,d[j-1]+1,p+(x!=y))
    return d[-1]
if __name__=='__main__':
    torch.set_num_threads(3);torch.manual_seed(0);net=Net();old=torch.load('rec.pt');new=net.state_dict();new.update({a:b for a,b in old.items() if new[a].shape==b.shape});net.load_state_dict(new);T_=float(sys.argv[1]);t0=time.time()
    opt=torch.optim.AdamW(net.parameters(),2e-3,weight_decay=1e-3);step=0
    with Pool(2) as p:
        for X,Y in stream(p):
            for j in range(0,192,64):
                y=Y[j:j+64];w=max(a for _,a,_ in y);w=(w+7)//8*8
                fr=min(1,(time.time()-t0)/T_);opt.param_groups[0]['lr']=2e-3*min(1,(step+1)/100)*(.02+.98*(1+np.cos(np.pi*fr))/2)
                lp=net(torch.from_numpy(X[j:j+64,:,:w])[:,None]).log_softmax(-1).transpose(0,1)
                l=nn.functional.ctc_loss(lp,torch.tensor([i for a,_,_ in y for i in a]),torch.tensor([a//4 for _,a,_ in y]),torch.tensor([len(a) for a,_,_ in y]),zero_infinity=True)
                opt.zero_grad();l.backward();nn.utils.clip_grad_norm_(net.parameters(),5);opt.step();step+=1
            if step%99==0: print(step,int(time.time()-t0),round(l.item(),3),flush=True)
            if time.time()-t0>T_: break
        p.terminate()
    net.eval();torch.save(net.state_dict(),'rare2.pt');E={}
    with torch.no_grad():
        for s in range(10**7,10**7+4):
            X,Y=make(s);z=net(torch.from_numpy(X)[:,None])
            for q,(a,w,k) in zip(z,Y):
                e=E.setdefault(k,[0,0]);e[0]+=ed(dec(q[:w//4]),a);e[1]+=len(a)
    print({k:round(a/b,4) for k,(a,b) in E.items()})
    open('rare_dict.txt','w',encoding='utf8').write('\n'.join(CH))
    torch.onnx.export(Out(net),torch.zeros(1,1,H,160),'rare_rec.onnx',input_names=['x'],output_names=['y'],dynamic_axes={'x':{3:'w'},'y':{1:'t'}},opset_version=17,dynamo=False)
