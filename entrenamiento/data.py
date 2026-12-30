import random,pickle,numpy as np
from PIL import Image,ImageDraw,ImageFont,ImageFilter
from corpus import CLASSES
T=pickle.load(open('corpus.pkl','rb'));F=pickle.load(open('fonts.pkl','rb'))
RTL={'Arabic','Hebrew','Nko','Thaana'}
MT=[chr(c) for c in range(0xabc0,0xabe3)];MV=[chr(c) for c in list(range(0xabe3,0xabeb))]
NL=[chr(c) for c in range(0x7ca,0x7eb)];NM=[chr(c) for c in range(0x7eb,0x7f4)];ND=[chr(c) for c in range(0x7c0,0x7ca)]
TL=[chr(c) for c in list(range(0x2d30,0x2d68))+[0x2d6f]]
from fontTools.ttLib import TTFont
from functools import lru_cache
@lru_cache(None)
def cmap(f,i): return frozenset(TTFont(f,fontNumber=i,lazy=True).getBestCmap())
def rword(k,r):
    n=r.randint(1,8)
    if k=='mni' and r.random()<.12: return ''.join(chr(0xabf0+r.randrange(10)) for _ in range(r.randint(1,5)))+r.choice(['','\uabeb'])
    if k=='mni': return ''.join(r.choice(MT)+(r.choice(MV) if r.random()<.5 else '') for _ in range(n))
    if k=='Nko':
        if r.random()<.2: return ''.join(r.choices(ND,k=r.randint(1,5)))
        return ''.join(r.choice(NL)+(r.choice(NM) if r.random()<.3 else '') for _ in range(n))
    if k=='Thaana': return ''.join(chr(r.randint(0x780,0x7a5))+chr(r.randint(0x7a6,0x7b0)) for _ in range(n))
    if k=='Tifinagh':
        if r.random()<.15: return ''.join(r.choices('0123456789',k=r.randint(1,5)))
        return ''.join(r.choices(TL,k=n))
def text(k,r,rec=False):
    n=r.choice([1,1,2,3,4,5,6])
    if k not in T: return ' '.join(rword(k,r) for _ in range(n))
    if rec and r.random()<.35: ws=[rword(k,r) for _ in range(n)]
    else:
        d=r.choice(T[k]);i=r.randrange(len(d));ws=d[i:i+n]
        ws=[w[:12] for w in ws] if k in('CJK','Thai','Lao','Khmer','Tibetan','Myanmar') else ws
    if not rec and k!='Latin' and r.random()<.12: ws.append(str(r.randint(1,2030)))
    if not rec and k in('Latin','Cyrillic','Greek','Armenian') and r.random()<.2: ws=[w.upper() for w in ws]
    s=' '.join(ws); return s[:40]
def render(s,k,r,H,fonts=None,rec=False):
    f,i=r.choice(fonts or F[k]);px=r.randint(13,40)
    cm=cmap(f,i);s=' '.join(''.join(c for c in s if c==' ' or ord(c) in cm).split())
    if not s: return None
    ft=ImageFont.truetype(f,px,index=i)
    kw=dict(direction='rtl') if k in RTL else {}
    x0,y0,x1,y1=ft.getbbox(s,**kw)
    if x1-x0<3 or y1-y0<3: return None
    m=max(1,int((y1-y0)*r.uniform(.03,.22)));mx=max(1,int((y1-y0)*r.uniform(.05,.35)))
    im=Image.new('L',(x1-x0+2*mx,y1-y0+2*m),0);ImageDraw.Draw(im).text((mx-x0,m-y0),s,font=ft,fill=255,**kw)
    if r.random()<.25:
        sh=r.uniform(-.22,.22);w,h=im.size;e=int(abs(sh)*h);im=im.transform((w+e,h),Image.AFFINE,(1,sh,-e if sh>0 else 0,0,1,0),Image.BILINEAR)
    if r.random()<.15 and px>20: im=im.filter(ImageFilter.MaxFilter(3))
    w=max(8,int(im.width*H/im.height*r.uniform(.85,1.15)))
    im=im.resize((w,H),r.choice([Image.BILINEAR,Image.BICUBIC,Image.LANCZOS]))
    if r.random()<.25: im=im.filter(ImageFilter.GaussianBlur(r.uniform(.2,.9)))
    a=np.asarray(im,np.float32)/255
    if r.random()<.4: a=a+np.random.normal(0,r.uniform(.01,.07),a.shape)
    a=np.abs(a-np.median(a)); a=a/max(a.max(),.05)
    return (a.astype(np.float32),s) if rec else a.astype(np.float32)
