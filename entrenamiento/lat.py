import torch,torch.nn as nn,random,numpy as np,sys,time
from multiprocessing import Pool
from data import *
H=40;W=400
import unicodedata,collections
def nf(w): return unicodedata.normalize('NFC',w).replace('\u2019',"'").replace('\u2018',"'").replace('\u2010','-').replace('\u2011','-').replace('\u201c','"').replace('\u201d','"').replace('\u2014','-').replace('\u2013','-')
DOC=[[nf(w) for w in d] for d in T['Latin'] if len(d)>200]
_c=collections.Counter(c for d in DOC for w in d for c in w)
KEEP=set(chr(c) for c in list(range(33,127))+list(range(0xc0,0x250))+list(range(0x1e00,0x1eff))+list(range(0x250,0x2b0)))|set("\u0300\u0301\u0302\u0303\u0304\u0308\u0323\u0331\u030c\u02bc\u02bb\u00ab\u00bb\u00bf\u00a1\u2026\u00b7\ua78c\ua78b")
CH=sorted(c for c in KEEP if _c[c]>=15 or 33<=ord(c)<127)+[' ']
def ex(d): return sum(c>'\u0180' for w in d for c in w)/max(1,sum(map(len,d)))
XD=[d for d in DOC if ex(d)>.012]
def ltext(r):
    d=r.choice(XD) if r.random()<.75 else r.choice(DOC);n=r.choice([1,2,3,4,5,6,7]);i=r.randrange(len(d)-8);s=' '.join(d[i:i+n])
    if r.random()<.12: s=s.upper()
    if r.random()<.1: s+=' '+str(r.randint(0,2030))
    return s[:42]
IX={c:i+1 for i,c in enumerate(CH)}
def make(seed):
    r=random.Random(seed);np.random.seed(seed%2**32);X=[];Y=[]
    while len(X)<192:
        k='Latin';s=''.join(c for c in ltext(r) if c in IX)
        if not s.strip(): continue
        if r.random()<.2: s=s.strip()+r.choice('.,:!?') 
        try:a=render(s,k,r,H,rec=True)
        except Exception: continue
        if a is None: continue
        a,s=a
        if a.shape[1]>W: continue
        lab=[IX[c] for c in (s[::-1] if k=='Nko' else s)]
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
        s.f=nn.Sequential(nn.Conv2d(1,32,3,2,1,bias=False),nn.BatchNorm2d(32),nn.ReLU(),c(32,64,p=2),c(64,128,p=(2,1)),c(128,192,p=(5,1)))
        s.g=nn.LSTM(192,192,1,bidirectional=True,batch_first=True);s.o=nn.Linear(384,len(CH)+1)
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
    torch.set_num_threads(3);torch.manual_seed(0);net=Net();T_=float(sys.argv[1]);t0=time.time()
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
    net.eval();torch.save(net.state_dict(),'lat.pt');E={}
    with torch.no_grad():
        for s in range(10**7,10**7+4):
            X,Y=make(s);z=net(torch.from_numpy(X)[:,None])
            for q,(a,w,k) in zip(z,Y):
                e=E.setdefault(k,[0,0]);e[0]+=ed(dec(q[:w//4]),a);e[1]+=len(a)
    print({k:round(a/b,4) for k,(a,b) in E.items()})
    open('latin_ext_dict.txt','w',encoding='utf8').write('\n'.join(CH))
    torch.onnx.export(Out(net),torch.zeros(1,1,H,160),'latin_ext_rec.onnx',input_names=['x'],output_names=['y'],dynamic_axes={'x':{3:'w'},'y':{1:'t'}},opset_version=17,dynamo=False)
