using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class QuestCallbackReplayTests
{
    private sealed class CountedDirectory(ImmutableArray<LocalQuestDefinition> rows) : ILocalQuestCatalog
    {
        private readonly Dictionary<ushort,LocalQuestDefinition> byId=rows.ToDictionary(q=>q.Id);
        public int PrerequisiteReads {get;private set;}
        public ImmutableArray<LocalQuestDefinition> All=>rows;
        public LocalQuestDefinition? Get(ushort id)
        {
            if(id==9000)PrerequisiteReads++;
            return byId.GetValueOrDefault(id);
        }
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }

    private static async Task PopulatedProjection()
    {
        var quest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc);
        var rows=Enumerable.Range(100,1024).Select(id=>quest with {Id=(ushort)id,Required=[[9000]]})
            .Append(quest with {Id=9000}).Append(quest with {Id=2000,Required=[[119]]}).ToImmutableArray();
        var catalog=new CountedDirectory(rows);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var state=LocalQuestState.Empty with {Cleared=Enumerable.Range(9000,1024).ToImmutableDictionary(id=>(ushort)id,_=>(byte)1)};
        var actor=new LocalCharacter(1,0,"TASKS",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=state}};
        foreach(var q in rows.Take(19))actor=LocalQuestsRules.Accept(actor,assets,q,catalog);
        var module=new LocalQuestsModule(catalog,(_,_,_,_,_)=>ValueTask.CompletedTask);
        await using var session=new GameSession(8,new FoundationExecutor());
        var sent=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{
            sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var lookups=new List<int>();
        var encoder=new LocalQuestProjectionCache();
        var encodings=new int[3];
        (ushort Opcode,byte[] Body)[] prior=[];
        async Task Refresh(ushort sequence)
        {
            int before=catalog.PrerequisiteReads;
            sent.Clear();
            await module.ProjectAsync(context,sequence,actor,assets,default);
            lookups.Add(catalog.PrerequisiteReads-before);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,21,356}));
            var current=encoder.Build(actor,assets,catalog,false);
            for(int i=0;i<current.Length;i++)
            {
                if(prior.Length==0||!ReferenceEquals(prior[i].Body,current[i].Body))encodings[i]++;
                Check.Equal(current[i].Opcode==356?(ushort)0:sequence,sent[i].Sequence);
                Check.Bytes(current[i].Body,sent[i].Body);
            }
            prior=current;
            var ids=rows.Take(1024).Select(q=>q.Id).Where(id=>!actor.Gameplay.Quests.Cleared.ContainsKey(id));
            if(actor.Gameplay.Quests.Cleared.ContainsKey(119))ids=ids.Append((ushort)2000);
            Check.Bytes(LocalQuestsPackets.Available(actor.Level,ids.ToArray()),sent[1].Body);
            Check.Bytes(LocalQuestsPackets.Cleared(actor.Gameplay.Quests.Cleared),sent[2].Body);
        }
        await Refresh(1);
        actor=LocalQuestsRules.Accept(actor,assets,rows[19],catalog);
        await Refresh(2);
        actor=LocalQuestsRules.Trigger(actor,assets,rows[19],0,0,catalog);
        await Refresh(3);
        actor=LocalQuestsRules.MarkCompleted(actor,rows[19]);
        await Refresh(4);
        Check.True(LocalQuestsRules.AcceptanceIssue(actor,catalog.Get(2000)!,catalog) is null);
        Check.True(lookups[2]==0,"Progress-only refresh walked ordinary prerequisites. Entry/accept/progress/complete reads: "+string.Join('/',lookups));
        Check.True(encodings.SequenceEqual(new[]{4,2,2}),"N561/N21/N356 encodings: "+string.Join('/',encodings));
        // A failed send has no bearing on retry: all three bodies still get framed anew.
        var failing=context with {SendAsync=(_,_)=>ValueTask.FromException(new IOException("closed"))};
        await Check.ThrowsAsync<IOException>(async()=>await module.ProjectAsync(failing,5,actor,assets,default));
        await Refresh(6);
        Check.True(encodings.SequenceEqual(new[]{4,2,2}));
    }

    private static Task ProjectionInputs()
    {
        var collect=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","seeking")
            .Replace("100\n[/int data]","123 2\n[/int data]"));
        var branch=LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc) with {MinimumLevel=2,Answers=[(9000,1)]};
        var catalog=new CountedDirectory([collect,branch]);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var actor=new LocalCharacter(1,0,"BAG",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(9000,2)}}};
        actor=LocalQuestsRules.Accept(actor,assets,collect,catalog);
        var cache=new LocalQuestProjectionCache();
        void Verify(uint remaining,params ushort[] available)
        {
            var packets=cache.Build(actor,assets,catalog,false);
            Check.Bytes(LocalQuestsPackets.Active([new(100,remaining)]),packets[0].Body);
            Check.Bytes(LocalQuestsPackets.Available(actor.Level,available),packets[1].Body);
            Check.Bytes(LocalQuestsPackets.Cleared(actor.Gameplay.Quests.Cleared),packets[2].Body);
        }
        Verify(1,100);
        var template=new LocalItemTemplate(123,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,"SYNTHETIC");
        assets=assets with {Items=[new(Guid.NewGuid(),template,2,0,65,new(0,0),[],[])]};
        Verify(0,100);
        actor=actor with {Level=2};Verify(0,100,101);
        actor=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.SetItem(9000,1)}}};
        Verify(0,100);
        return Task.CompletedTask;
    }
}
