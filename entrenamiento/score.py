import json,re,unicodedata,sys
G=json.load(open('bench/gt.json'));O=json.load(open('bench/out.json'))
def n(s): return re.sub(r'[\s\u200b-\u200f\u00ad]','',unicodedata.normalize('NFC',s))
def ed(a,b):
    d=list(range(len(b)+1))
    for i,x in enumerate(a,1):
        p,d[0]=d[0],i
        for j,y in enumerate(b,1): p,d[j]=d[j],min(d[j]+1,d[j-1]+1,p+(x!=y))
    return d[-1]
for k in G:
    g=n(' '.join(G[k]));o=n(O[k]['text']);print(f"{k:14} error {100*ed(o,g)/len(g):5.1f}%  {O[k]['ms']:5} ms  {O[k]['scripts']}")
