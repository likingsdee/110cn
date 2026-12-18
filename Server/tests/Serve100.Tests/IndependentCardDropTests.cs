using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class IndependentCardDropTests
{
    private static readonly LocalItemTemplate Card=new(10154434,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('A',64))
        {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None};
    private static LocalDungeonState Run(byte level,byte difficulty)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(700,level,3)]);
        var definition=new LocalDungeonDefinition(901,100,0,0,0,room){Rooms=[room],Difficulty=difficulty,ResourceHash=new('D',64)};
        return new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[901],definition,123)
            {RunId=Guid.Parse("b7de3abe-f426-43e0-acb6-a9070b72ce64"),Room=room,ActorFirst=402};
    }
    private static string Wrap(string rows)=>"[independent drop]\n"+rows+"[/independent drop]";
    private static string Row(int flag,string probability,string quantity,string limits="0 0 -1")
        =>$"0 700 {(flag==3?Card.TemplateId:0)} {probability} {quantity} {limits} {flag}\n"
            +(flag==4?$"[list]\n{Card.TemplateId} 1\n[/list]\n":"");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Independent cards use solo attempts and cap with difficulty probability and saturation",DifficultyColumns);
        yield return("Independent card lists select each capped success after all probability trials",ListSampling);
        yield return("Independent cards preserve monster APC ownership and solo qualification",Ownership);
        yield return("Independent cards enforce lower upper and explicit difficulty constraints",Eligibility);
        yield return("Independent cards preserve duplicate records as separate repeatable draws",DuplicateRows);
        yield return("Independent card lists retain zero-weight source rows and all-zero outcomes without template loading",ZeroWeightLists);
        yield return("Independent card direct and list drops preserve prepared native acquisition through ground freezing",AcquisitionPolicy);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Independent cards actual PVF quantity columns do not multiply solo drops by difficulty",ActualQuantityColumns);}
    private static Task DifficultyColumns()
    {
        foreach(int flag in new[]{3,4})
        {
            var catalog=LocalIndependentCardDropCatalog.Parse(Wrap(Row(flag,"0 500000 1000001 2000000 1000000","7 0 99 65536 3")),[Card]);
            for(uint seed=0;seed<64;seed++)
            for(byte difficulty=0;difficulty<5;difficulty++)
            {
                var run=Run(100,difficulty) with {Seed=seed};var rows=catalog.Roll(run,402,run.Room!.Monsters[0]);
                uint chance=new uint[]{0,500000,1000001,2000000,1000000}[difficulty];
                uint expected=Math.Min(3U,(uint)Enumerable.Range(0,7).Count(i=>Choice(run,catalog.Hash,(uint)i,1_000_000)<chance));
                Check.Equal(expected==0?0:1,rows.Length);
                if(expected>0){Check.Equal(expected,rows[0].ItemCount);Check.Equal(Card.TemplateId,rows[0].Template!.TemplateId);LocalDungeonDropRules.ValidateReward(rows[0]);}
                Check.True(rows.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
            }
            foreach(string counts in new[]{"0 1 1 1 3","7 1 1 1 0","65536 1 1 1 3","7 1 1 1 65536"})
            {
                var inactive=LocalIndependentCardDropCatalog.Parse(Wrap(Row(flag,"1000000 1000000 1000000 1000000 1000000",counts)),[Card]);
                var run=Run(100,4);Check.True(inactive.Roll(run,402,run.Room!.Monsters[0]).IsEmpty);
            }
        }
        return Task.CompletedTask;
    }
    private static Task Eligibility()
    {
        foreach(var (minimum,maximum,difficulty) in new (int,int,int)[]{(0,99,-1),(100,0,-1),(99,100,-1),(0,0,2)})
        {
            var catalog=LocalIndependentCardDropCatalog.Parse(Wrap(Row(3,"1000000 1000000 1000000 1000000 1000000","1 1 1 1 1",$"{minimum} {maximum} {difficulty}")),[Card]);
            foreach(byte level in new byte[]{98,99,100,101})foreach(byte mode in new byte[]{0,2,4})
            {
                var run=Run(level,mode);bool eligible=(minimum==0||level>=minimum)&&(maximum==0||level<=maximum)&&(difficulty<0||mode==difficulty);
                Check.Equal(eligible?1:0,catalog.Roll(run,402,run.Room!.Monsters[0]).Length);
            }
        }
        return Task.CompletedTask;
    }
    private static Task DuplicateRows()
    {
        string row=Row(3,"1000000 1000000 1000000 1000000 1000000","1 2 3 4 4");
        var catalog=LocalIndependentCardDropCatalog.Parse(Wrap(row+row),[Card]);var run=Run(100,2);
        var first=catalog.Roll(run,402,run.Room!.Monsters[0]);Check.Equal(2,first.Length);
        Check.True(first.All(r=>r.ItemCount==1));Check.True(first.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
        return Task.CompletedTask;
    }
    private static Task ListSampling()
    {
        var other=Card with {TemplateId=10154436,ResourceHash=new('B',64)};
        string row=Row(4,"500000 500000 500000 500000 500000","7 14 21 28 3")
            .Replace($"{Card.TemplateId} 1",$"{Card.TemplateId} 1 {other.TemplateId} 3",StringComparison.Ordinal);
        var catalog=LocalIndependentCardDropCatalog.Parse(Wrap(row),[Card,other]);bool mixed=false;
        for(uint seed=0;seed<128;seed++)
        {
            var run=Run(100,4) with {Seed=seed};var expected=new Dictionary<uint,uint>();
            int hits=Math.Min(3,Enumerable.Range(0,7).Count(i=>Choice(run,catalog.Hash,(uint)i,1_000_000)<500000));
            for(uint i=0;i<hits;i++)
            {uint id=Choice(run,catalog.Hash,7+i,4)==0?Card.TemplateId:other.TemplateId;expected[id]=expected.GetValueOrDefault(id)+1;}
            var actual=catalog.Roll(run,402,run.Room!.Monsters[0]);mixed|=expected.Count==2;
            Check.Equal(expected.Count,actual.Length);Check.True(actual.Select(r=>r.Template!.TemplateId).SequenceEqual(expected.Keys));
            foreach(var reward in actual){Check.Equal(expected[reward.Template!.TemplateId],reward.ItemCount);LocalDungeonDropRules.ValidateReward(reward);}
        }
        Check.True(mixed);return Task.CompletedTask;
    }
    private static Task Ownership()
    {
        string row=Row(3,"1000000 1000000 1000000 1000000 1000000","1 1 1 1 1");
        var catalog=LocalIndependentCardDropCatalog.Parse(Wrap(row+row.Replace("0 700","1 700",StringComparison.Ordinal)),[Card]);
        var run=Run(100,4);Check.Equal(2,catalog.EntryCount);Check.Equal(1,catalog.Roll(run,402,run.Room!.Monsters[0]).Length);
        Check.True(catalog.Roll(run with {PartyMemberCount=2},402,run.Room.Monsters[0]).IsEmpty);
        var apc=run.Room.Monsters[0] with {AiScriptIndex=0};var room=run.Room with {Monsters=[apc]};
        Check.True(catalog.Roll(run with {Room=room},402,apc).IsEmpty);
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run with {RunId=Guid.Empty},402,run.Room.Monsters[0]));
        Check.Throws<InvalidDataException>(()=>LocalIndependentCardDropCatalog.Parse(Wrap(row.Replace("0 700","2 700",StringComparison.Ordinal)),[Card]));
        return Task.CompletedTask;
    }
    private static ulong Choice(LocalDungeonState run,string hash,uint counter,ulong bound)
    {
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
        {
            writer.Write(run.Seed);writer.Write(run.RunId.ToByteArray());writer.Write((ushort)402);
            var m=run.Room!.Monsters[0];writer.Write(m.Code);writer.Write(m.Level);writer.Write(m.Type);writer.Write(Convert.FromHexString(hash));
        }
        byte[] input=new byte[36];SHA256.HashData(stream.ToArray()).CopyTo(input,0);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(32),counter);
        ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
        Check.True(sample>=unchecked(0UL-bound)%bound);return sample%bound;
    }
    private static Task ActualQuantityColumns()
    {
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var catalog=LocalIndependentCardDropCatalog.Prepare(resources,new LocalPvfItemTemplates(resources));
        Check.Equal(605,catalog.EntryCount);
        string source=System.Text.RegularExpressions.Regex.Replace(resources.ReadText("etc/independent_drop_card.etc",1024*1024),@"\s+"," ");
        Check.True(source.Contains("0 58538 10154434 900 900 900 900 900 1 2 3 4 4 0 0 -1 3",StringComparison.Ordinal));
        var baseRun=Run(100,0);var room=baseRun.Room! with {Monsters=[new(58538,100,3)]};
        bool hit=false;
        for(uint seed=0;seed<16384&&!hit;seed++)
        {
            var run=baseRun with {Room=room,Definition=baseRun.Definition! with {Start=room,Rooms=[room]},Seed=seed};
            if(Choice(run,catalog.Hash,0,1_000_000)>=900)continue;
            for(byte difficulty=0;difficulty<5;difficulty++)
            {
                var result=catalog.Roll(run with {Definition=run.Definition! with {Difficulty=difficulty}},402,room.Monsters[0]);
                Check.Equal(1,result.Length);Check.Equal(10154434U,result[0].Template!.TemplateId);Check.Equal(1U,result[0].ItemCount);
            }
            hit=true;
        }
        Check.True(hit);return Task.CompletedTask;
    }
    private static Task AcquisitionPolicy()
    {
        foreach(int flag in new[]{3,4})
        {
            string source=Wrap(Row(flag,"1000000 1000000 1000000 1000000 1000000","2 2 2 2 2"));
            var plain=LocalIndependentCardDropCatalog.Parse(source,[Card]);
            var nativeCard=Card with {PvfGiftItem=true,FirstBagSlot=233,LastBagSlot=288};
            var prepared=LocalIndependentCardDropCatalog.Parse(source,[nativeCard]);
            Check.True(plain.Hash!=prepared.Hash,"Native acquisition metadata must bind the frozen rule identity");
            foreach(var catalog in new[]{plain,prepared})
            {
                var run=Run(100,4);var result=catalog.Roll(run,402,run.Room!.Monsters[0]);
                var reward=result.Single();Check.Equal(2U,reward.ItemCount);
                Check.Equal(catalog==prepared,reward.PvfDungeonReward);
                Check.Equal(catalog==prepared?nativeCard:Card,reward.Template!);
                var ground=LocalDungeonDropRules.Freeze(run,run.Room,402,1,result);
                Check.Equal(1,ground.Length);Check.Equal(reward,ground[0].Reward);
                Check.True(result.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
            }
        }
        return Task.CompletedTask;
    }
}
