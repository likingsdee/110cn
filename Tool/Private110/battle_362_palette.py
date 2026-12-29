"""Round-trip original 362 shader, filter and nested shake fields with Stage tokens."""
from collections import Counter
import csv
import re

from battle_362_exticion import Film, SKIP, origin, text, read, tokens, check

EXAMPLES = [
    (625453,'[SHADER EFFECT]','HSLCOLOURIZE',(3,6,0,0,0)),
    (650454,'[SHADER EFFECT]','GRAYCOLOURIZE',(3,6,0)),
    (636541,'[SHADER EFFECT]','GRAY',(3,6)),
    (1357321,'[TEX SAMPLER]','LINEAR',(3,6)),
    (634604,'[DAMAGE TYPE]','NORMAL',(3,6)),
    (620554,'[ONLY IN SCREEN]',0,(3,0))]


def fields(values):
    frame = -1
    for k, v in enumerate(values):
        if isinstance(v,str) and re.fullmatch(r'\[FRAME\d+\]',v):
            frame=int(v[6:-1])
        if v in SKIP:
            n = next(n for _, tag, mode, n in EXAMPLES if tag==v and mode==values[k+1])
            yield (frame, *values[k:k+len(n)])


class OriginalFilm(Film):
    omit=()

    def __init__(self,a):
        super().__init__(a)
        for i,tag,mode,types in EXAMPLES:
            t=tokens(a,i)
            item=read(a,i)
            j=next(j for j,v in enumerate(item) if v==tag and item[j+1]==mode and
                   tuple(x for x,_ in t[j:j+len(types)])==types)
            for k in (j,j+1):
                if t[k][0] in (3,6):
                    self.names[t[k][0],item[k]]=t[k]

    def validate(self,b,dest):
        lines=[]
        for i,(group,layer) in self.layers.items():
            key=origin(group,layer)
            # This pass parses the donor independently from render() and
            # compares actual results by frame and field, including arguments.
            source=[]
            for line in text(key).splitlines():
                line=line.strip()
                if line.startswith('['):
                    source.append(line)
                elif source and source[-1] in SKIP:
                    source.extend(t.strip(chr(96)) if t.startswith(chr(96)) else int(t)
                                  for t in line.split())
            target=list(fields(read(b,i)))
            check(target==list(fields(source)), '398 frame effects '+key)
            lines.extend([key,i,j,tag,' '.join(map(str,args))] for j,tag,*args in target)
        stats=Counter(v[3] for v in lines)
        check(stats==dict(zip(SKIP,[9,160,153,34])),stats)
        with (dest/'三觉逐帧特效.csv').open('w',encoding='utf-8-sig',newline='') as f:
            csv.writer(f).writerows([['原版动作','测试文件序号','帧','字段','参数'],*lines])
        print('PASS 398 native frame fields',stats)
        return dict(stats)
