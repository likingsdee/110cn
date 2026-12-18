using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MonsterTemplateDropTests
{
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Item(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,1,Hash);
    private static string Pool(string tag,string values)=>"["+tag+"]\n"+values+"\n[/"+tag+"]\n";
    private static LocalDungeonState Run(uint monster=1,byte type=0,uint seed=0)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(monster,5,type)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        return new(Guid.Parse("12dd0110-d109-403e-b14f-028bd2cc14b0"),1,1,LocalDungeonPhase.Ready,2,[3],definition,seed)
            {RunId=Guid.Parse("de1b8b22-8fb8-4f66-99d0-8439f1531a28"),Room=room,ActorFirst=402};
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Monster-local pools retain last sections and duplicate rows without normalization",Sections);
        yield return ("Monster-local per-row thresholds match independent draws and preserve misses",Thresholds);
        yield return ("Monster-local rank pools select the matching rank and reject invalid actors",Ranks);
        yield return ("Monster-local malformed data is refused and source changes bind hash",Malformed);
        yield return ("Monster-local old ordinary sources acquire complete cores with explicit subtype ownership",Acquisition);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return ("Actual PVF monster-local pools load independent materials and native repeated rank sections",Actual);}
    private static ImmutableArray<LocalDungeonDropReward> Roll(LocalMonsterTemplateDropCatalog catalog,LocalDungeonState run)
        =>catalog.Roll(run,402,run.Room!.Monsters[0]);
    private static Task Sections()
    {
        string source=Pool("item","10 10000")+Pool("item","11 10000 11 10000 12 0");
        var catalog=LocalMonsterTemplateDropCatalog.Parse([(1U,source)],[Item(10),Item(11),Item(12)]);
        Check.Equal(3,catalog.RowCount);Check.Equal(1,catalog.MonsterCount);
        var result=Roll(catalog,Run());Check.Equal(2,result.Length);
        Check.True(result.All(r=>r.Template!.TemplateId==11&&r.StackCount==1));
        var empty=LocalMonsterTemplateDropCatalog.Parse([(1U,source+Pool("item",""))],[Item(10),Item(11),Item(12)]);
        Check.True(Roll(empty,Run()).IsEmpty);
        var unsupported=LocalMonsterTemplateDropCatalog.Parse([(1U,Pool("item","999 10000 10 10000"))],[Item(10)]);
        Check.Equal(1,unsupported.UnsupportedItemCount);Check.Equal(1,Roll(unsupported,Run()).Length);
        foreach(var reward in Roll(unsupported,Run()))LocalDungeonDropRules.ValidateReward(reward);
        return Task.CompletedTask;
    }
    private static Task Thresholds()
    {
        var catalog=LocalMonsterTemplateDropCatalog.Parse([(1U,Pool("item","10 200 11 8000 12 10000"))],[Item(10),Item(11),Item(12)]);
        int low=0,high=0;
        for(uint seed=0;seed<512;seed++)
        {
            var run=Run(seed:seed);var result=Roll(catalog,run);var ids=result.Select(r=>r.Template!.TemplateId).ToArray();
            Check.Equal(Draw(run,catalog.Hash,0)<200,ids.Contains(10U));
            Check.Equal(Draw(run,catalog.Hash,1)<8000,ids.Contains(11U));Check.True(ids.Contains(12U));
            Check.True(result.SequenceEqual(Roll(catalog,run)));
            if(ids.Contains(10U))low++;if(ids.Contains(11U))high++;
        }
        Check.True(low>0&&low<high&&high<512);
        return Task.CompletedTask;
    }
    private static Task Ranks()
    {
        string source=Pool("item","10 10000")+Pool("common champion drop item","11 10000")
            +Pool("super champion drop item","12 10000")+Pool("super champion drop item","12 10000")+Pool("boss drop item","13 10000");
        var catalog=LocalMonsterTemplateDropCatalog.Parse([(1U,source)],[Item(10),Item(11),Item(12),Item(13)]);
        for(byte type=0;type<4;type++)
        {
            var result=Roll(catalog,Run(type:type));Check.Equal(type==0?1:2,result.Length);
            Check.Equal(10U,result[0].Template!.TemplateId);
            if(type>0)Check.Equal(10U+type,result[1].Template!.TemplateId);
        }
        var run=Run();Check.Throws<InvalidDataException>(()=>catalog.Roll(run,403,run.Room!.Monsters[0]));
        foreach(var monster in new[]{new LocalDungeonMonster(1,5,0,false),new LocalDungeonMonster(1,5,0){Dummy=true},new LocalDungeonMonster(1,5,0){AiScriptIndex=7}})
            Check.True(Roll(catalog,run with {Room=run.Room! with {Monsters=[monster]}}).IsEmpty);
        Check.True(Roll(catalog,run with {Definition=run.Definition! with {DisableDrops=true}}).IsEmpty);
        var restricted=LocalMonsterTemplateDropCatalog.Parse([(1U,source+"[drop restriction]\n`item` `gold`\n[/drop restriction]\n")],[Item(10),Item(11),Item(12),Item(13)]);
        Check.True(Roll(restricted,run).IsEmpty);
        return Task.CompletedTask;
    }
    private static Task Malformed()
    {
        foreach(string source in new[]{Pool("item","10"),Pool("item","-1 3"),Pool("item","10 -1"),Pool("item","10 10001"),"[item]\n10 10\n",Pool("item","10 x")})
            Check.Throws<InvalidDataException>(()=>LocalMonsterTemplateDropCatalog.Parse([(1U,source)],[Item(10)]));
        var first=LocalMonsterTemplateDropCatalog.Parse([(1U,Pool("item","10 200"))],[Item(10)]);
        var second=LocalMonsterTemplateDropCatalog.Parse([(1U,Pool("item","10 201"))],[Item(10)]);
        Check.True(first.Hash!=second.Hash);
        Check.Throws<InvalidDataException>(()=>LocalMonsterTemplateDropCatalog.Parse([(1U,""),(1U,"")],[]));
        return Task.CompletedTask;
    }
    private static ulong Draw(LocalDungeonState run,string hash,uint counter)
    {
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
        {
            writer.Write(run.Seed);writer.Write(run.RunId.ToByteArray());writer.Write((ushort)402);
            var monster=run.Room!.Monsters[0];writer.Write(monster.Code);writer.Write(monster.Level);writer.Write(monster.Type);
            writer.Write(Convert.FromHexString(hash));
        }
        var input=new byte[36];SHA256.HashData(stream.ToArray()).CopyTo(input,0);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(32),counter);ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
        Check.True(sample>=unchecked(0UL-10000UL)%10000UL);return sample%10000;
    }
    private static Task Acquisition()
    {
        string Script(string kind,int subtype)=>$"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[stack limit]\n100\n[stackable type]\n`[{kind}]` {subtype}\n";
        foreach(var (kind,subtype,first) in new[]{("material",2,121),("material",3,121),("material",4,121),("material",8,121),("material",10,121),("waste",1,65),("waste",3,65),("waste",4,65),("waste",5,65),("material expert job",1,233)})
        {
            string script=Script(kind,subtype);
            // Material2/4 also retain their independent intact-gift acquisition owner.
            // Other monster-only subtypes still require the explicit source flag.
            if(kind=="material"&&subtype is 2 or 4)
                Check.Equal((ushort)121,LocalPvfGiftItemTemplates.Parse(123,false,script,Hash).FirstBagSlot);
            else Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(123,false,script,Hash));
            var template=LocalPvfGiftItemTemplates.Parse(123,false,script,Hash,monsterTemplateSource:true);
            Check.Equal((ushort)first,template.FirstBagSlot);Check.True(template.PvfGiftItem&&LocalItemRules.ValidTemplate(template));
            LocalDungeonDropRules.ValidateReward(new(0,template){StackCount=1,PvfDungeonReward=true});
        }
        foreach(var (kind,subtype) in new[]{("waste",2),("material",9),("quest",3),("avatar emblem",8)})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(123,false,Script(kind,subtype),Hash,monsterTemplateSource:true));
        var timed=LocalPvfGiftItemTemplates.Parse(123,false,Script("waste",1)+"[usable period]\n14\n",Hash,monsterTemplateSource:true);
        var catalog=LocalMonsterTemplateDropCatalog.Parse([(1U,Pool("item","123 10000"))],[timed]);
        var run=Run();var now=DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var frozen=LocalDungeonDropRules.Freeze(run,run.Room!,402,1,Roll(catalog,run),now);
        Check.Equal(1701209600L,frozen.Single().Reward.ExpiresAt!.Value);
        Check.Equal(timed,frozen.Single().Reward.Template);
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var items=new LocalPvfItemTemplates(resources);var catalog=LocalMonsterTemplateDropCatalog.Prepare(resources,items);
        Check.True(catalog.MonsterCount>=597&&catalog.TemplateCount>=55&&catalog.RowCount>=900);
        Check.True(catalog.IsNamed(70142)&&!catalog.IsNamed(109011603)&&catalog.IsNamed(59101)&&catalog.IsNamed(59110));
        Check.True(!catalog.IsNamed(61457)&&!catalog.IsNamed(66480)&&!catalog.IsNamed(66481));
        Check.True(catalog.UnsupportedItemCount>=1); // Missing 50050650 remains an unsuccessful row, not a replacement draw.
        var guaranteed=Roll(catalog,Run(23));Check.Equal(1,guaranteed.Length);Check.Equal(7288U,guaranteed[0].Template!.TemplateId);
        int wins=0;
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(750,seed:seed);var result=Roll(catalog,run);
            Check.Equal(Draw(run,catalog.Hash,0)<5000,result.Length==1);
            if(result.Length>0){wins++;Check.Equal(3170U,result[0].Template!.TemplateId);LocalDungeonDropRules.ValidateReward(result[0]);}
            var champion=Run(200,2,seed);var rank=Roll(catalog,champion);
            Check.True(rank.Length<=1);Check.Equal(Draw(champion,catalog.Hash,0)<4000,rank.Length==1);
        }
        Check.True(wins>0&&wins<64);
        Console.WriteLine($"Monster-local PVF: monsters={catalog.MonsterCount}, rows={catalog.RowCount}, templates={catalog.TemplateCount}, unsupported={catalog.UnsupportedItemCount}, hash={catalog.Hash}");
        return Task.CompletedTask;
    }
}
