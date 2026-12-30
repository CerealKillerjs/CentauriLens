# Una captura por alfabeto con texto real, y su texto esperado
import sys,re,html,json,os,pickle,random,subprocess
D='/tmp/m/npm/udhr-6.0.0/package/declaration/'
W='eng ibo yor ven lus ewe pol tur bam spa vie jpn cmn_hans kor rus ukr kaz ell_monotonic arb pes_1 urd uig_arab heb ydd hye kat hin ben pan guj tam tel kan mal sin tha lao bod mya shn amh tir khm div ike zgh'.split()
ONLY=sys.argv[1:]
os.makedirs('bench',exist_ok=True);G={}
for w in W:
    t=open(D+w+'.html',encoding='utf8').read()
    P=[' '.join(html.unescape(re.sub('<[^>]+>','',p)).split()) for p in re.findall(r'<p[^>]*>(.*?)</p>',t,re.S)]
    P=[p for p in P if 40<len(p)][8:12]
    G[w]=[p[:260].rsplit(' ',1)[0] for p in P] if w not in('jpn','cmn_hans') else [p[:120] for p in P]
G['amh']=[p.replace('፡',' ') for p in G['amh']]
T=pickle.load(open('corpus.pkl','rb'));r=random.Random(3)
def words(k,n): 
    d=[w for x in T[k] for w in x if '{' not in w and len(w)>2];return ' '.join(r.sample(d,n))
G['ori']=[words('Oriya',12) for _ in range(3)];G['nko']=[words('Nko',12) for _ in range(3)];G['sat']=[words('sat',12) for _ in range(3)]
from data import rword
G['mni']=[' '.join(rword('mni',r) for _ in range(12)) for _ in range(3)]
R={'arb','pes_1','urd','uig_arab','heb','ydd','div','nko'}
for w,P in G.items():
    if ONLY and w not in ONLY: continue
    open(f'bench/{w}.html','w',encoding='utf8').write('<meta charset=utf8><body style="font:16px/1.6 sans-serif;width:640px;margin:20px" dir=%s>'%('rtl' if w in R else 'ltr')+''.join(f'<p>{html.escape(p)}</p>' for p in P))
    subprocess.run(['google-chrome','--headless','--no-sandbox',f'--screenshot=bench/{w}.png','--window-size=690,560',f'bench/{w}.html'],capture_output=True)
json.dump(G,open('bench/gt.json','w'),ensure_ascii=False)
