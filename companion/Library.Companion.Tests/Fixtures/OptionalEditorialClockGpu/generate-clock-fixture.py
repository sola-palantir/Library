import struct,hashlib,gzip,pathlib
from collections import Counter
src=pathlib.Path("raw.mkv").read_bytes()
counts=Counter(); digest=hashlib.sha256()
def vint(b,p,ident=False):
    n=next(i for i in range(1,9) if b[p]&(128>>(i-1)))
    return int.from_bytes(b[p:p+n],"big") if ident else int.from_bytes(b[p:p+n],"big")&((1<<(7*n))-1),n
def elements(b):
    p=0
    while p<len(b):
        k,kn=vint(b,p,True); l,ln=vint(b,p+kn)
        q=p+kn+ln; e=q+l
        if l==(1<<(7*ln))-1:e=len(b)
        assert e<=len(b),(hex(k),p,e,len(b))
        yield k,b[q:e];p=e
def elem(k,b):
    n=next(n for n in range(1,9) if len(b)<(1<<(7*n))-1)
    return k.to_bytes((k.bit_length()+7)//8,"big")+(len(b)|(1<<(7*n))).to_bytes(n,"big")+b
def rbsp(n):
    out=bytearray();zeros=0
    for x in n[1:]:
        if zeros==2 and x==3:zeros=0;continue
        out.append(x);zeros=zeros+1 if x==0 else 0
    return bytes(out)
def nal(h,b):
    out=bytearray([h]);z=0
    for x in b:
        if z==2 and x<=3:out.append(3);z=0
        out.append(x);z=z+1 if x==0 else 0
    return bytes(out)
def bits(b):return "".join(f"{x:08b}" for x in b)
def u(x,n):return f"{x & ((1<<n)-1):0{n}b}"
def pack(s):
    assert len(s)%8==0
    return int(s,2).to_bytes(len(s)//8,"big")
def sps(n):
    b=bits(rbsp(n)); assert b[166-8]=='0' and b[263-8:268-8]=='00000'
    return nal(n[0],pack(b[:158]+'1'+b[159:255]+'11000'+b[260:]))
def private(b):
    assert b[0]==1 and b[5]&31==1
    size=int.from_bytes(b[6:8],"big")
    n=sps(b[8:8+size]);return b[:6]+len(n).to_bytes(2,"big")+n+b[8+size:]
def offset(i):return [-8388608,8388607,-3,5,-17,101][i%6]
def sei(n,i):
    p=0;b=rbsp(n);out=bytearray()
    while p<len(b)-1:
        def var():
            nonlocal p
            v=0
            while b[p]==255:
                v+=255;p+=1
            v+=b[p];p+=1;return v
        t=var();l=var();v=b[p:p+l];p+=l
        if t==1:
            s=bits(v);assert s[17:22]=='00000'
            a=23*3600*24+59*60*24+59*24+20+i
            if i>=24:a+=123456
            a%=86400*24
            h,a=divmod(a,3600*24);m,a=divmod(a,60*24);sec,frame=divmod(a,24)
            off=offset(i)
            c=bytes([0,1,0,1,1,1,1,0,h,m,sec,frame])+struct.pack(">i",off) # canonical order confirmed below
            digest.update(c);counts['clocks']+=1
            s=s[:21]+'1'+u(0,2)+u(1,1)+u(1,5)+u(1,1)+u(1,1)+u(0,1)+u(frame,8)+u(sec,6)+u(m,6)+u(h,5)+u(off,24)
            if len(s)%8:s+='1'+'0'*(7-len(s)%8)
            v=pack(s)
        out.extend(b'\xff'*(t//255)+bytes([t%255])+b'\xff'*(len(v)//255)+bytes([len(v)%255])+v)
    assert b[p:]==b'\x80';return nal(n[0],bytes(out)+b'\x80')
def block(b,ts):
    if b[0]!=129:return b
    assert b[3]&6==0
    pts=ts+int.from_bytes(b[1:3],"big",signed=True)
    i=round(pts*24/1001)
    assert i>=0 and i<48,(pts,i)
    out=bytearray(b[:4]);p=4
    while p<len(b):
        size=int.from_bytes(b[p:p+4],"big");n=b[p+4:p+4+size];p+=4+size
        typ=n[0]&31
        if typ==7:n=sps(n)
        elif typ==6:n=sei(n,i)
        out.extend(len(n).to_bytes(4,"big")+n)
    assert p==len(b);counts['blocks']+=1;return bytes(out)
def rewrite(k,b,ts=0):
    if k==0x63a2 and len(b)>8 and b[0]==1:return private(b)
    if k==0x1f43b675:
        es=list(elements(b));ts=int.from_bytes(next(v for e,v in es if e==0xe7),"big")
        return b''.join(elem(e,rewrite(e,v,ts)) for e,v in es if e not in [0xbf,0xab,0xa7])
    if k in [0xa3,0xa1]:return block(b,ts)
    if k in [0x18538067,0x1654ae6b,0xae,0xa0]:
        return b''.join(elem(e,rewrite(e,v,ts)) for e,v in elements(b) if e not in [0xbf,0x114d9b74,0x1c53bb6b,0xec])
    if k in [0x1549a966,0x1043a770,0x1254c367]:
        return b''.join(elem(e,v) for e,v in elements(b) if e!=0xbf)
    return b
out=b''.join(elem(k,rewrite(k,b)) for k,b in elements(src))
assert counts=={'blocks':48,'clocks':48},counts
pathlib.Path('invented.mkv').write_bytes(out)
print(counts,digest.hexdigest(),len(out),hashlib.sha256(out).hexdigest())
