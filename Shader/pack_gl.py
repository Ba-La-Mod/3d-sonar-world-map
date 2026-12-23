# 把同一份 sonar.hlsl 自動翻成 GLSL 1.20，包成 Linux 版 MonoGame（OpenGL）認得的 MGFX 第 8 版。
# 著色器只維護 sonar.hlsl 一份：改完先跑 pack.dll（Windows），再跑這支（Linux）。認不得的寫法會直接報錯，不會悄悄翻錯。
# 用法：python pack_gl.py sonar.hlsl 輸出.mgfxo [放 GLSL 原文的資料夾]
import re,struct,sys,os
NAMES=["VP0","VP1","VP2","VP3","View","Sweep","Ping","Rad","RadColor","Boot","Cam","Px","Fog"]; TEX=["Tex","Tex2"]
pk=open(os.path.join(os.path.dirname(os.path.abspath(__file__)),'pack.cs'),encoding='utf-8').read()
TECH=[(a,b,c,int(d)) for a,b,c,d in re.findall(r'\("(\w+)","(\w+)","(\w+)",(\d)\)',pk)]; assert len(TECH)>=13        # 清單以 pack.cs 為準
assert re.findall(r'"(\w+)"',re.search(r'Names = \{(.*?)\}',pk).group(1))==NAMES
s=open(sys.argv[1],encoding='utf-8-sig').read().replace('\r','')
s=re.sub(r'/\*.*?\*/','',s,flags=re.S); s=re.sub(r'//[^\n]*','',s)
m=re.search(r'cbuffer Ba.*?\};',s,re.S); assert re.findall(r'\b[A-Z]\w*',re.sub(r'cbuffer Ba.*?\{','',m.group(),flags=re.S))==NAMES,'cbuffer 的順序跟 Names 不同'
s=s.replace(m.group(),''); s=re.sub(r'(Texture2D|SamplerState)[^\n]*\n','\n',s); s=re.sub(r'\[(branch|unroll)\]','',s)
def args(t,i):                                                   # t[i]=='('：回傳（各參數, 結尾位置）
    d=0;out=[];st=i+1
    for k in range(i,len(t)):
        c=t[k]
        if c in '([{': d+=1
        elif c in ')]}':
            d-=1
            if d==0: out.append(t[st:k].strip()); return out,k+1
        elif c==',' and d==1: out.append(t[st:k].strip()); st=k+1
def call(t,name,fn):                                             # 把每一個 name(...) 換成 fn(參數)
    p=0
    while True:
        q=re.compile(r'(?<![\w.])'+name+r'\s*\(').search(t,p)
        if not q: return t
        a,e=args(t,q.end()-1); r=fn(a); t=t[:q.start()]+r+t[e:]; p=q.start()+(len(r)-len(r.split('(',1)[1]) if '(' in r else len(r))
s=re.sub(r'(Tex2?)\.Sample\s*\(\s*Smp2?\s*,',r'texture2D(\1,',s)
s=call(s,'clip',lambda a:'if (('+a[0]+') < 0.0) discard')
s=call(s,'pow',lambda a:'Sq('+a[0]+')' if a[1]=='2' else 'pow('+a[0]+', '+a[1]+')')      # 底數可能是負的：GLSL 的 pow 沒定義
for a,b in (('float2','vec2'),('float3','vec3'),('float4','vec4'),('static const','const'),('lerp','mix'),('frac','fract'),('atan2','At2'),('rsqrt','inversesqrt'),('fmod','mod'),('ddx','dFdx'),('ddy','dFdy'),('saturate','Sat'),('smoothstep','Ss'),('Thin','Thin')): s=re.sub(r'\b'+a+r'\b',b,s)
def one(a,b):
    global s
    assert s.count(a)==1,('找不到要換的寫法',a,s.count(a)); s=s.replace(a,b)
s=re.sub(r'const vec3 (LOW|MID|HI)\[5\]\s*=\s*\{(.*?)\};',r'const vec3 \1[5] = vec3[5](\2);',s)
one('dot(hi, 0.333).xxx','vec3(dot(hi, vec3(0.333)))'); one('dot(c, vec3(0.3, 0.59, 0.11)).xxx','vec3(dot(c, vec3(0.3, 0.59, 0.11)))')
one('!(all(c >= 0) && all(c < 1e4))','!(all(greaterThanEqual(c, vec3(0.0))) && all(lessThan(c, vec3(1e4))))'); one('{ c = 0; }','{ c = vec3(0.0); }')
one('f >= k)','f >= float(k))'); one('f - k)','f - float(k))'); one('t * sp + n * 0.5','t * sp + float(n) * 0.5')
s=re.sub(r'\)\s*:\s*SV_TARGET',')',s); s=re.sub(r'\s*:\s*(POSITION|COLOR|TEXCOORD)\d|\s*:\s*SV_POSITION','',s)
# 整數常數補小數點；迴圈、陣列索引、which 比較維持整數
keep=[]
def hide(m): keep.append(m.group()); return '\x01%d\x02'%(len(keep)-1)
s=re.sub(r'for \(int[^;]*;[^;]*;[^)]*\)|\[[^\]]*\]|which == \d|Pal\(f, \d\)|int which',hide,s)
s=re.sub(r'(?<![\w.\x01])(?<!e-)(\d+)(?![\w.\x02])',r'\1.0',s)
s=re.sub('\x01(\\d+)\x02',lambda m:keep[int(m.group(1))],s)
# 拆成最上層的一塊一塊（常數、結構、函式），每支著色器只帶用得到的
items=[];i=0
while True:
    while i<len(s) and s[i].isspace(): i+=1
    if i>=len(s): break
    a=s.find(';',i); b=s.find('{',i)
    if b<0 or 0<=a<b: e=a+1
    else:
        d=0;k=b
        while True:
            d+={'{':1,'}':-1}.get(s[k],0); k+=1
            if d==0: break
        e=k+1 if s[k:k+1]==';' else k
    t=s[i:e]; i=e
    h=t[:t.find('{')] if '{' in t and not t.startswith('const') else t
    n=re.match(r'struct (\w+)',t) or re.match(r'\w+ (\w+)\s*\(',h)
    names=[n.group(1)] if n else re.findall(r'(\w+)(?:\[\d\])?\s*=',t); items.append((names,t))
own={n:k for k,(ns,_) in enumerate(items) for n in ns}
def need(e):
    seen=set();st=[own[e]]
    while st:
        k=st.pop()
        if k in seen: continue
        seen.add(k); st+=[own[w] for w in set(re.findall(r'\w+',items[k][1])) if w in own and own[w] not in seen]
    return '\n'.join(items[k][1] for k in sorted(seen))
def fields(st): return re.findall(r'(vec\d) (\w+)(?=;)',items[own[st]][1])
HELP='''float Sat(float x) { return clamp(x, 0.0, 1.0); } vec2 Sat(vec2 x) { return clamp(x, 0.0, 1.0); } vec3 Sat(vec3 x) { return clamp(x, 0.0, 1.0); }
float Sq(float x) { return x * x; }
float Ss(float a, float b, float x) { float t = clamp((x - a) / (b - a), 0.0, 1.0); return t * t * (3.0 - 2.0 * t); }
float At2(float y, float x) { return abs(x) + abs(y) < 1e-12 ? 0.0 : atan(y, x); }
'''
HEAD='#version 120\nuniform vec4 Ba[%d];\n'%len(NAMES)+''.join('#define %s Ba[%d]\n'%(n,k) for k,n in enumerate(NAMES))
ATTR={'Pos':('aPos','vec3',0),'Col':('aCol','vec4',1),'UV':('aUV','vec2',2)}      # 名稱、型別、用途（位置、顏色、貼圖座標）
def vs(e):
    h=re.match(r'(\w+) \w+\((\w+) i\)',items[own[e]][1]); o,inn=h.group(1),h.group(2); at=[f for _,f in fields(inn)]
    var=[(t,f) for t,f in fields(o) if f!='Pos']
    g=HEAD+'uniform vec4 posFixup;\n'+''.join('attribute %s %s;\n'%(ATTR[f][1],ATTR[f][0]) for f in at)+''.join('varying %s v%s;\n'%x for x in var)+HELP+need(e)
    g+='\nvoid main()\n{\n    %s i; %s\n    %s o = %s(i); %s\n    gl_Position = o.Pos;\n    gl_Position.y *= posFixup.y;                       // 畫到畫布時上下顛倒\n    gl_Position.z = gl_Position.z * 2.0 - gl_Position.w;   // 深度範圍：DirectX 0～1，OpenGL -1～1\n}\n'%(inn,' '.join('i.%s = %s;'%(f,ATTR[f][0]) for f in at),o,e,' '.join('v%s = o.%s;'%(f,f) for _,f in var))
    return g,[(ATTR[f][0],ATTR[f][2]) for f in at]
def ps(e,n):
    inn=re.match(r'\w+ \w+\((\w+) i\)',items[own[e]][1]).group(1); var=[(t,f) for t,f in fields(inn) if f!='Pos']
    g=HEAD+''.join('uniform sampler2D %s;\n'%TEX[k] for k in range(n))+''.join('varying %s v%s;\n'%x for x in var)+HELP+need(e)
    return g+'\nvoid main()\n{\n    %s i; i.Pos = vec4(0.0); %s\n    gl_FragColor = %s(i);\n}\n'%(inn,' '.join('i.%s = v%s;'%(f,f) for _,f in var),e)
def S(t): b=t.encode(); assert len(b)<128; return bytes([len(b)])+b
b=bytes([1])+S('Ba')+struct.pack('<hB',len(NAMES)*16,len(NAMES))+b''.join(struct.pack('<BH',k,k*16) for k in range(len(NAMES)))
b+=bytes([len(TECH)*2]); dump=sys.argv[3] if len(sys.argv)>3 else None; code=[]
for name,v,p,n in TECH:
    for stage in (0,1):
        if stage==1: n=max(n,sum(1 for q in TEX if re.search(r'\b'+q+r'\b',need(p))))   # 實際用到幾張貼圖（FloorSweep 在 Windows 是沿用前一支綁著的，OpenGL 一定要宣告）
        g,at=vs(v) if stage==0 else (ps(p,n),[])
        if dump: os.makedirs(dump,exist_ok=True); open(os.path.join(dump,name+('.vert' if stage==0 else '.frag')),'w',encoding='ascii',newline='\n').write(re.sub(r'[^\x00-\x7f]','',g))
        g=re.sub(r'//[^\n]*','',g); g=re.sub(r'\n\s*\n+','\n',g).encode('ascii'); code.append(g)
        b+=struct.pack('<?i',stage==0,len(g))+g; k=0 if stage==0 else n; b+=bytes([k])
        for q in range(k): b+=bytes([0,q,q,1, 1,1,1, 0,0,0,0, 0])+struct.pack('<iif',0,0,0.0)+S(TEX[q])+bytes([len(NAMES)+q])
        b+=bytes([1,0,len(at)])+b''.join(S(a)+struct.pack('<BBh',u,0,0) for a,u in at)
b+=bytes([len(NAMES)+len(TEX)])+b''.join(bytes([1,3])+S(n)+S('')+bytes([0,1,4,0,0])+struct.pack('<4f',0,0,0,0) for n in NAMES)+b''.join(bytes([3,7])+S(n)+S('')+bytes(5) for n in TEX)
b+=bytes([len(TECH)])+b''.join(S(t[0])+bytes([0,1])+S('P0')+bytes([0,k*2,k*2+1,0,0,0]) for k,t in enumerate(TECH))
def fnv(d):                                                       # MonoGame 的雜湊；程式快取的鍵是兩支的雜湊做 OR，不能撞在一起
    h=2166136261
    for x in d: h=((h^x)*16777619)&0xffffffff
    for f in (lambda h:h+(h<<13),lambda h:h^(h>>7),lambda h:h+(h<<3),lambda h:h^(h>>17),lambda h:h+(h<<5)): h=f(h)&0xffffffff
    return h
keys=[fnv(code[k*2])|fnv(code[k*2+1]) for k in range(len(TECH))]; assert len(set(keys))==len(keys),'程式快取的鍵撞了'
key=17
for x in b: key=(key*31+x)&0xffffffff
open(sys.argv[2],'wb').write(b'MGFX'+bytes([8,0])+struct.pack('<I',key)+b); print('OK',len(b)+10,'技術',len(TECH))
