"""Independent readback against the local 34.3.5.6 tree exports and C12."""
from collections import defaultdict
import re
from battle_ten import digest, tokens
from battle_eleven import decoded, path
from battle_thirteen_tree import SP, TP, PASSIVE, INDEX, SHIFT, span, CHINESE

LATE = {SP:('mage_sp.co.txt','426068688ccdb57b727c18493a53267b46df99a13a7bf9ff57d0096b05d56ef1'),
        TP:('mage_tp.co.txt','ca1d88d61355a98a808b25bd0a021b4bca94b52a76b8b34aa8a151056e35374e')}


def group(d):
    start,stop=span(d)
    rows={}
    while start<stop:
        assert d[start:start+2]==['[skill info]','[index]']
        k=d[start+2]
        end=d.index('[/skill info]',start)
        assert k not in rows and d[start+3] in ('[cell pos]','[icon pos]')
        rows[k]=tuple(d[start+3:end])
        start=end+1
    assert start==stop
    return rows


def verify(a,b,work):
    orig=decoded(a,INDEX)
    index=decoded(b,INDEX)
    j=index.index(416)
    assert index[:j]+index[j+2:]==orig and 'skill/'+index[j+1].lower()==path(b,PASSIVE)
    assert len(set(index[::2]))==332
    for rid,(file,sha) in LATE.items():
        data=(work/file).read_bytes()
        assert digest(data)==sha
        source=group([int(s) if s.isdigit() else s.strip(chr(96)) for s in re.findall(
            r'\[[^]\n]+\]|\x60[^\x60]*\x60|-?\d+', data.decode('utf8'))])
        old,new=decoded(a,rid),decoded(b,rid)
        p,q=span(old)
        x,y=span(new)
        assert tokens(a,rid)[:p]+tokens(a,rid)[q:]==tokens(b,rid)[:x]+tokens(b,rid)[y:]
        row=group(new)
        assert set(row)==set(group(old)) | set(source)
        assert all(row[k]==v for k,v in source.items())
        all_cells=defaultdict(list)
        for k,v in row.items():
            assert k in index[::2] and v[0]=='[cell pos]' and 0<=v[1]<11 and 0<=v[2]<16
            all_cells[v[1:3]].append(k)
            assert all(key=='[next skill]' for key in v[3::2]) and all(i in row for i in v[4::2])
        shared={tuple(sorted(ids)) for ids in all_cells.values() if len(ids)>1}
        assert shared==({(376,395),(381,398),(386,396)} if rid==SP else set())
        print('PASS',file,'late / preserved extras',len(source),len(row)-len(source),flush=True)
    t=decoded(b,PASSIVE)
    for tag,expected in [('type',['[passive]']),('purchase cost',[0]),('pre required skill',[3,1]),
                         ('required level',[15]),('growtype maximum level',[0,0,0,1,0,0]),
                         ('static data',[0,300,100,1,5000]),('level info',[3,5000,100,100])]:
        i=t.index('['+tag+']')+1
        assert t[i:i+len(expected)]==expected
    assert t[1]=='实战型替身草人'
    before,after=decoded(a,SHIFT),decoded(b,SHIFT)
    i=before.index('[grow type cool time]')
    assert after[i:i+7]==['[reference skill]','[index]',416,'[cool time]',25000,6000,'[/reference skill]']
    assert before[:i]+before[i+5:]==after[:i]+after[i+7:]
    for rid in (2978456,2978457,3551125,3550980,3551045,3551035,3551173,3551213,3551246,3551112,3550998):
        assert a.raw(rid)==b.raw(rid)
    labels=b.raw(CHINESE[0]).decode('utf-16le')
    assert all(key in labels for key in ['实战型替身草人','每轮最多减少40秒','附近的强敌','前方向键'])
    print('PASS 416 index, branch, CD reference, text, existing grants, SP/TP and native slots')


def replay(raw,b):
    from test_battle_thirteen_target import Selection, ENEMY
    from test_battle_thirteen_timer import verify as timer
    from test_chaser_eight import BASE, POWER, reg
    from test_battle_ten_one import dispatch, actor_slots, delayed
    from test_precencia_seven import dance, compare, input_paths
    import pefile

    class Rank(Selection):
        def step(self, cpu,address,size,user):
            super().step(cpu,address,size,user)
            if address-BASE==POWER:
                cpu.reg_write(reg.UC_X86_REG_RAX,int(self.row*self.scale))

    t=Rank(raw)
    skill=decoded(b,3551125)
    rows=skill[skill.index('[level info]')+2:skill.index('[/level info]'):7]
    assert len(rows)==70 and rows[0]==6865 and rows[-1]==54909
    for power in rows:
        for n in range(11):
            for direct in [True,False]:
                t.reset(n,hit=direct)
                t.row=power
                t.level[395]=1
                other=t.add(hpmax=1<<36)
                t.cast(ENEMY if direct else other)
                used=min(9,max(2,n))
                assert abs(t.scale-(18+used)/20)<1e-6
                assert t.fired[0][1:]==(used,int(power*t.scale)) and t.refills==max(0,2-n)
    print('PASS 123, 70 ranks x 11 orb counts x 2 target paths')
    dispatch(raw)
    actor_slots(raw)
    class Press(Selection):
        def reset(self,count=0):
            super().reset(count,hit=True)
            self.launches=self.fired
    delayed(Press(raw))
    timer(raw)
    pe=pefile.PE(data=raw,fast_load=True)
    assert dance(pe,True)==list(range(13))
    compare(pe,True,dance=True)
    input_paths(pe,True)
    print('PASS C7 input, all 13 dance phases, C8.3 empty press, C10.1 mastery')
