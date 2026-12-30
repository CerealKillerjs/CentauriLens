import torch,torch.nn as nn,random,numpy as np,sys,time
from multiprocessing import Pool
from corpus import CLASSES
from data import *
H=32;W=224
def make(seed):
    r=random.Random(seed);np.random.seed(seed%2**32);X=[];Y=[]
    while len(X)<256:
        c=r.randrange(len(CLASSES)) if r.random()>.15 else r.choice([0,0,0,2,2,3,17,18,20,24,25,27])
        k=CLASSES[c]
        try:a=render(text(k,r),k,r,H)
        except Exception: continue
        if a is None: continue
        if a.shape[1]>W: o=r.randint(0,a.shape[1]-W);a=a[:,o:o+W]
        p=np.zeros((H,W),np.float32);p[:,:a.shape[1]]=a;X.append(p);Y.append((c,a.shape[1]))
    return np.stack(X),np.array(Y)
def b(i,o,s): return nn.Sequential(nn.Conv2d(i,i,3,s,1,groups=i,bias=False),nn.BatchNorm2d(i),nn.Hardswish(),nn.Conv2d(i,o,1,bias=False),nn.BatchNorm2d(o),nn.Hardswish())
def stream(p,q=12):
    from collections import deque
    d=deque(p.apply_async(make,(i,)) for i in range(5*10**6,5*10**6+q));i=5*10**6+q
    while True:
        yield d.popleft().get();d.append(p.apply_async(make,(i,)));i+=1
class Net(nn.Module):
    def __init__(s,n):
        super().__init__()
        s.f=nn.Sequential(nn.Conv2d(1,20,3,2,1,bias=False),nn.BatchNorm2d(20),nn.Hardswish(),b(20,40,2),b(40,64,1),b(64,96,(2,1)),b(96,128,1),b(128,192,(2,1)),b(192,256,1))
        s.o=nn.Conv2d(512,n,1)
    def forward(s,x):
        y=s.f(x); y=torch.cat([y[:,:, :1],y[:,:,1:]],1) # 2 filas -> canales
        return s.o(y).squeeze(2)      # logits por columna
if __name__=='__main__':
    torch.set_num_threads(2);torch.manual_seed(0)
    net=Net(len(CLASSES));net.load_state_dict(torch.load('cls.pt'));T_=float(sys.argv[1]);t0=time.time()
    opt=torch.optim.AdamW(net.parameters(),2e-3,weight_decay=1e-2);step=0
    def loss_acc(X,Y,tr=True):
        lo=net(torch.from_numpy(X)[:,None]);L=lo.shape[2];w=torch.from_numpy(Y[:,1]);m=(torch.arange(L)[None]*4<w[:,None]).float()
        z=(lo*m[:,None]).sum(2)/m.sum(1)[:,None];y=torch.from_numpy(Y[:,0]);return nn.functional.cross_entropy(z,y,label_smoothing=.03),z,y
    with Pool(1) as p:
        for X,Y in stream(p):
            for j in range(0,256,128):
                fr=min(1,(time.time()-t0)/T_);opt.param_groups[0]['lr']=2e-3*min(1,(step+1)/50)*(.02+.98*(1+np.cos(np.pi*fr))/2)
                l,z,y=loss_acc(X[j:j+128],Y[j:j+128]);opt.zero_grad();l.backward();opt.step();step+=1
            if step%100==0: print(step,int(time.time()-t0),round(l.item(),3),round((z.argmax(1)==y).float().mean().item(),3),flush=True)
            if time.time()-t0>T_: break
        p.terminate()
    net.eval();torch.save(net.state_dict(),'cls.pt')
    C=np.zeros((len(CLASSES),)*2,int)
    with torch.no_grad():
        for s in range(10**7,10**7+12):
            X,Y=make(s);_,z,y=loss_acc(X,Y)
            for a,q in zip(y,z.argmax(1)): C[a,q]+=1
    print('acc',np.trace(C)/C.sum());print({k:round(C[i,i]/max(1,C[i].sum()),2) for i,k in enumerate(CLASSES)})
    e=C.copy();np.fill_diagonal(e,0)
    print([(CLASSES[i//len(CLASSES)],CLASSES[i%len(CLASSES)],int(e.flat[i])) for i in e.flatten().argsort()[::-1][:10]])
    torch.onnx.export(net,torch.zeros(1,1,H,128),'script.onnx',input_names=['x'],output_names=['y'],dynamic_axes={'x':{3:'w'},'y':{2:'t'}},opset_version=17,dynamo=False)
