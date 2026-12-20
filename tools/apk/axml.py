import sys,zipfile,struct
def parse(data):
    off=8; strings=[]; out=[]
    while off<len(data):
        t,hs,sz=struct.unpack_from("<HHI",data,off)
        if t==0x0001:
            n,_,flags,sstart,_=struct.unpack_from("<IIIII",data,off+8)
            offs=struct.unpack_from("<%dI"%n,data,off+28)
            base=off+sstart
            for o in offs:
                p=base+o
                if flags&0x100:
                    l=data[p]; p+=1
                    if l&0x80: l=((l&0x7f)<<8)|data[p]; p+=1
                    l2=data[p]; p+=1
                    if l2&0x80: l2=((l2&0x7f)<<8)|data[p]; p+=1
                    strings.append(data[p:p+l2].decode("utf-8","replace"))
                else:
                    l=struct.unpack_from("<H",data,p)[0]; p+=2
                    strings.append(data[p:p+l*2].decode("utf-16-le","replace"))
        elif t==0x0102:
            ns,line,cm,ns_i,name,astart,asz,ac=struct.unpack_from("<IIiiIHHH",data,off+8)[:8] if False else (None,)*8
            name=struct.unpack_from("<i",data,off+20)[0]; astart,asz,ac=struct.unpack_from("<HHH",data,off+24)
            attrs=[]
            for i in range(ac):
                a=off+16+astart+i*20
                an=struct.unpack_from("<i",data,a+4)[0]; raw=struct.unpack_from("<i",data,a+8)[0]; vt=data[a+15]; vd=struct.unpack_from("<I",data,a+16)[0]
                val=strings[raw] if raw>=0 else (("true" if vd else "false") if vt==0x12 else str(vd))
                attrs.append((strings[an],val))
            out.append((strings[name],attrs))
        off+=sz
    return out
z=zipfile.ZipFile(sys.argv[1]); tags=parse(z.read("AndroidManifest.xml"))
for n,a in tags:
    if n in("manifest","uses-permission","application","uses-sdk"):
        print(n, {k:v for k,v in a if k in("package","name","debuggable","extractNativeLibs","requestLegacyExternalStorage","targetSdkVersion","minSdkVersion","hasCode","compileSdkVersion")})
