using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class IndependentDropTests
{
    private static string ExternalRow(string references,uint chance=100_000_000,uint attempts=1,uint cap=1)
        =>$"0 700 100140510 {chance} {chance} {chance} {chance} {chance} {attempts} 0 99 65536 {cap} 0 0 -1 2\n[list]\n{references}\n[/list]\n";
    private static (string Text,string Hash) ExternalFile(string body,char hash='A')
        =>("[list]\n"+body+"\n[/list]",new(hash,64));

    private static Task ExternalReferences()
    {
        // Native expansion: list0, list7, then list0 again. Nine weight points;
        // duplicate references retain separate intervals, not an ID set union.
        var lists=new Dictionary<uint,(string Text,string Hash)>
        {[0]=ExternalFile("6001 1 999 2"),[7]=ExternalFile("6002 3 6001 0",'B')};
        var catalog=LocalIndependentDropCatalog.Parse(Wrap(ExternalRow("0 7 0",50_000_000,7,3)),[Material(6001),Material(6002)],lists);
        bool empty=false,mixed=false,first=false,second=false;
        for(uint seed=0;seed<128;seed++)
        {
            var run=RunAt(100) with {Seed=seed};
            int hits=Math.Min(3,Enumerable.Range(0,7).Count(i=>Choice(run,catalog.Hash,(uint)i,100_000_000)<50_000_000));
            var expected=new Dictionary<uint,uint>();
            for(uint hit=0;hit<hits;hit++)
            {
                ulong point=Choice(run,catalog.Hash,7+hit,9);
                uint item=point is 0 or 6?6001U:point is >=3 and <=5?6002U:0;
                if(item==0){empty=true;continue;}
                expected[item]=expected.GetValueOrDefault(item)+1;
            }
            var actual=catalog.Roll(run,402,run.Room!.Monsters[0]);mixed|=expected.Count==2;
            first|=expected.ContainsKey(6001);second|=expected.ContainsKey(6002);
            Check.Equal(expected.Count,actual.Length);
            Check.True(actual.Select(row=>row.Template!.TemplateId).SequenceEqual(expected.Keys));
            foreach(var reward in actual)
            {Check.Equal(expected[reward.Template!.TemplateId],reward.StackCount);LocalDungeonDropRules.ValidateReward(reward);}
            Check.True(actual.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
        }
        Check.True(empty&&mixed&&first&&second);
        return Task.CompletedTask;
    }

    private static Task ExternalSourceIdentity()
    {
        string source=Wrap(ExternalRow("7"));
        var lists=new Dictionary<uint,(string Text,string Hash)>{[7]=ExternalFile("100140510 1")};
        var baseline=LocalIndependentDropCatalog.Parse(source,[External],lists);
        Check.Equal(baseline.Hash,LocalIndependentDropCatalog.Parse(source,[External],lists).Hash);
        foreach(var changed in new[]{ExternalFile("100140510 1",'B'),ExternalFile("100140510 1\n")})
            Check.True(baseline.Hash!=LocalIndependentDropCatalog.Parse(source,[External],new Dictionary<uint,(string,string)>{[7]=changed}).Hash);
        lists[8]=lists[7];
        Check.True(baseline.Hash!=LocalIndependentDropCatalog.Parse(Wrap(ExternalRow("8")),[External],lists).Hash);
        Check.True(LocalIndependentDropCatalog.Parse(Wrap(ExternalRow("7 8")),[External],lists).Hash
            !=LocalIndependentDropCatalog.Parse(Wrap(ExternalRow("8 7")),[External],lists).Hash);
        // No referenced external file means no new identity term or I/O.
        Check.Equal(LocalIndependentDropCatalog.Parse(Source,[Inline,Replacement,External]).Hash,
            LocalIndependentDropCatalog.Parse(Source,[Inline,Replacement,External],lists).Hash);
        foreach(string pool in new[]{"100140510 0","999 1","999 1 100140510 0"})
        {
            lists[7]=ExternalFile(pool);
            var inactive=LocalIndependentDropCatalog.Parse(source,pool.Contains("100140510",StringComparison.Ordinal)?[External]:[],lists);
            var run=RunAt(100);Check.True(inactive.Roll(run,402,run.Room!.Monsters[0]).IsEmpty);
            Check.True(inactive.HasSupportedEntries(700));
        }
        return Task.CompletedTask;
    }

    private static Task ExternalMalformed()
    {
        string source=Wrap(ExternalRow("7"));
        var list=new Dictionary<uint,(string Text,string Hash)>{[7]=ExternalFile("100140510 1")};
        Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(source,[External]));
        Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(Wrap(ExternalRow("8")),[External],list));
        foreach(string references in new[]{"","-1","7 x","7 100140510 1",string.Join(' ',Enumerable.Repeat("7",257))})
            Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(Wrap(ExternalRow(references)),[External],list));
        foreach(string file in new[]{"[list] 100140510 [/list]","[list] 100140510 -1 [/list]","[list] -1 1 [/list]",
            "[list] 100140510 1 [/list] trailing","[list] [list] 100140510 1 [/list] [/list]",
            "[list] 100140510 1", "[list] [/list]", "[other] 100140510 1 [/other]"})
        {
            list[7]=(file,new('A',64));
            Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(source,[External],list));
        }
        list[7]=("[list] 100140510 1 [/list]","bad");
        Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(source,[External],list));
        list[7]=ExternalFile(string.Join(' ',Enumerable.Repeat("100140510 1",4096)));
        Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(Wrap(ExternalRow("7 7")),[External],list));
        list[7]=ExternalFile(string.Join(' ',Enumerable.Repeat("100140510 1",4097)));
        Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(source,[External],list));
        return Task.CompletedTask;
    }

    private static Task ExternalPreparation()
    {
        // Synthetic NKPI only: production Prepare must connect its real PVF
        // index/file reader to intact template preparation, not just Parse.
        const string material="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[stack limit]\n100\n[stackable type]\n`[material]` 3\n";
        byte[] Bytes(string text)=>System.Text.Encoding.ASCII.GetBytes(text);
        string Prepare(int variant)
        {
            string selected=variant==1?"b.etc":"a.etc";
            string index=$"{(variant==4?8:7)} `independentdrop/{selected}`\n";
            string path=ResourceCacheTests.Write("independent-external-"+variant,
                ("etc/independent_drop.etc",Bytes(Wrap(ExternalRow("7 7",100_000_000,2,2))),0),
                ("etc/independentdrop.lst",Bytes(index),0),
                ("etc/independentdrop/a.etc",Bytes("[list]\n6001 "+(variant==2?2:1)+"\n[/list]"),0),
                ("etc/independentdrop/b.etc",Bytes("[list]\n6001 1\n[/list]"),0),
                ("etc/independentdrop/unused.etc",Bytes("[list]\n999 "+(variant==3?2:1)+"\n[/list]"),0),
                ("list/stackable.lst",Bytes("6001 `stackable/one.stk`"),0),
                ("list/equipment.lst",Bytes("120 `equipment/unused.equ`"),0),
                ("stackable/one.stk",Bytes(material),0));
            using var provider=new PvfResourceProvider(path);
            var items=new LocalPvfItemTemplates(provider);
            var catalog=LocalIndependentDropCatalog.Prepare(provider,items);
            Check.Equal(1,catalog.RecordCount);Check.Equal(1,catalog.SupportedRecordCount);Check.Equal(1,catalog.TemplateCount);
            var run=RunAt(100);var reward=catalog.Roll(run,402,run.Room!.Monsters[0]).Single();
            Check.Equal(6001U,reward.Template!.TemplateId);Check.Equal(2U,reward.StackCount);
            LocalDungeonDropRules.ValidateReward(reward);
            return catalog.Hash;
        }
        string baseline=Prepare(0);
        Check.True(baseline!=Prepare(1)); // Same content, changed indexed path.
        Check.True(baseline!=Prepare(2)); // Referenced file bytes changed.
        Check.Equal(baseline,Prepare(3)); // Unreferenced content is irrelevant.
        Check.Throws<InvalidDataException>(()=>Prepare(4));
        return Task.CompletedTask;
    }

    private static byte[] ExternalIndexRow(int id,int path,byte pathToken=6)
    {
        var row=new byte[10];BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(1),id);
        row[5]=pathToken;BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(6),path);return row;
    }
    private static Task ExternalNativeIndex()
    {
        var paths=new[]{"independentdrop\\raw_name.etc","etc/independentdrop/second.etc"};
        int calls=0;
        var index=PvfResourceProvider.DecodeIndependentDropIndex(
            ExternalIndexRow(0,0).Concat(ExternalIndexRow(7,1,8)).ToArray(),id=>{calls++;return paths[id];});
        Check.Equal(2,calls);Check.Equal(2,index.Count);
        Check.Equal("etc/independentdrop/raw_name.etc",index[0]);
        Check.Equal(paths[1],index[7]);
        Check.Equal(0,PvfResourceProvider.DecodeIndependentDropIndex([],id=>throw new Exception("Empty native index has no strings")).Count);
        foreach(byte[] raw in new[]{new byte[9],ExternalIndexRow(-1,0),ExternalIndexRow(7,0,5),
            ExternalIndexRow(7,0).Concat(ExternalIndexRow(7,1)).ToArray(),new byte[40970]})
            Check.Throws<InvalidDataException>(()=>PvfResourceProvider.DecodeIndependentDropIndex(raw,id=>paths[id]));
        byte[] wrongInteger=ExternalIndexRow(7,0);wrongInteger[0]=2;
        Check.Throws<InvalidDataException>(()=>PvfResourceProvider.DecodeIndependentDropIndex(wrongInteger,id=>paths[id]));
        foreach(string path in new[]{"../independentdrop/x.etc","independentdrop/../x.etc","independentdrop/./x.etc",
            "independentdrop//x.etc","equipment/x.equ","C:/independentdrop/x.etc","independentdrop/"})
            Check.Throws<InvalidDataException>(()=>PvfResourceProvider.DecodeIndependentDropIndex(ExternalIndexRow(7,0),_=>path));
        return Task.CompletedTask;
    }
}
