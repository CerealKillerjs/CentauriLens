import subprocess,pickle,collections
from fontTools.ttLib import TTFont,TTCollection
from corpus import CLASSES,R,sc
T=pickle.load(open('corpus.pkl','rb'))
out=collections.defaultdict(list)
import random,glob
for l in subprocess.run(['fc-list','--format','%{file}|%{index}\n'],capture_output=True,text=True).stdout.split('\n'):
    if '|' not in l: continue
    f,i=l.split('|');i=int(i)
    if i>65535 or not f.lower().endswith(('ttf','otf','ttc')):continue
    try: cm=TTFont(f,fontNumber=i,lazy=True).getBestCmap()
    except Exception: continue
    if not cm or 'unifont' in f.lower() or 'LastResort' in f: continue
    for k in CLASSES:
        if k not in T: continue
        need={c for d in T[k][:3] for w in d[:300] for c in w}
        need={c for c in need if sc(c)==k}
        if need and sum(ord(c) in cm for c in need)/len(need)>.95: out[k].append((f,i))
rnd=random.Random(1)
out['mni']=[(f,0) for f in glob.glob('/usr/share/fonts/truetype/noto/NotoSansMeeteiMayek-*.ttf')]
for k in out: rnd.shuffle(out[k]); out[k]=out[k][:60]
pickle.dump(dict(out),open('fonts.pkl','wb'))
for k in CLASSES: print(k,len(out[k]),end='; ')
