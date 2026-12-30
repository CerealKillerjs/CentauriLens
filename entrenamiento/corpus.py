import re,glob,json,html,collections,pickle
R={'Cyrillic':[(0x400,0x52f)],'Greek':[(0x370,0x3ff),(0x1f00,0x1fff)],'Hangul':[(0xac00,0xd7a3)],'CJK':[(0x3040,0x30ff),(0x4e00,0x9fff)],
'Arabic':[(0x600,0x6ff),(0x750,0x77f)],'Hebrew':[(0x590,0x5ff)],'Armenian':[(0x530,0x58f)],'Georgian':[(0x10a0,0x10ff)],'Devanagari':[(0x900,0x97f)],
'Bengali':[(0x980,0x9ff)],'Gurmukhi':[(0xa00,0xa7f)],'Gujarati':[(0xa80,0xaff)],'Oriya':[(0xb00,0xb7f)],'Tamil':[(0xb80,0xbff)],'Telugu':[(0xc00,0xc7f)],
'Kannada':[(0xc80,0xcff)],'Malayalam':[(0xd00,0xd7f)],'Sinhala':[(0xd80,0xdff)],'Thai':[(0xe00,0xe7f)],'Lao':[(0xe80,0xeff)],'Tibetan':[(0xf00,0xfff)],
'Myanmar':[(0x1000,0x109f),(0xaa60,0xaa7f)],'Ethiopic':[(0x1200,0x137f)],'Khmer':[(0x1780,0x17ff)],'Thaana':[(0x780,0x7bf)],'Canadian_Aboriginal':[(0x1400,0x167f)],
'sat':[(0x1c50,0x1c7f)],'mni':[(0xabc0,0xabff),(0xaae0,0xaaff)],'Tifinagh':[(0x2d30,0x2d7f)],'Nko':[(0x7c0,0x7ff)],'Latin':[(0x41,0x5a),(0x61,0x7a),(0xc0,0x24f),(0x1e00,0x1eff)]}
CLASSES=['Latin','CJK']+[k for k in R if k not in('Latin','CJK')]
def sc(c):
    o=ord(c)
    for k,v in R.items():
        for a,b in v:
            if a<=o<=b:return k
def script(w):
    c=collections.Counter(filter(None,map(sc,w)))
    if not c:return None
    return c.most_common(1)[0][0] if len(c)==1 else ('CJK' if set(c)<={'CJK'} else None)
if __name__=='__main__':
    T=collections.defaultdict(list)
    def feed(t,fid):
        by=collections.defaultdict(list)
        for w in t.split():
            s=script(w)
            if s: by[s].append(w)
        for s,ws in by.items(): T[s].append(ws)
    for f in glob.glob('/tmp/m/npm/udhr*/package/declaration/*.html'):
        feed(html.unescape(re.sub('<[^>]+>',' ',open(f,encoding='utf8').read())),f)
    def walk(o):
        if isinstance(o,dict):
            for v in o.values(): yield from walk(v)
        elif isinstance(o,str): yield o
    for f in glob.glob('/tmp/m/npm/cldr-*/package/main/*/*.json'):
        feed(' '.join(walk(json.load(open(f,encoding='utf8')))),f)
    # frases cortas consecutivas; se reparte por documento para no ahogar lenguas pequeñas
    pickle.dump(dict(T),open('corpus.pkl','wb'))
    for k in CLASSES: print(k,len(T.get(k,[])),sum(map(len,T.get(k,[]))))
