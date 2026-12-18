using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110QuestNpcPresenceTests
{
    private const string ObesHash="B90EFA5BCA1BB4D8E44B32FB0FEBFE506D4289003EA2DF16B0DF83EE87E892E6";
    private const string MasonHash="8A55C5C27FB51E93CC0D61E098DC00B378A289088EDC590C74864AC9483E3BB5";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN Chantri Obes recovery resets native completion cache without changing saved quests",ObesProjection);
        yield return ("110CN StormLane Mason recovery stays inside the original NPC scene and real alternative boundary",MasonVisibility);
        yield return ("110CN ordinary level100 refresh never grants future story completions or writes an unchanged owner",OrdinaryLevelRefresh);
        yield return ("110CN NPC recovery acceptance abandonment and scene exit restore full native quest projections",WindowTransitions);
    }

    private static LocalCharacter Actor(ushort town,ushort area,ushort active,string hash,params ushort[] cleared)
        =>new(1,0,"NpcRecovery",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),town,area,100,200,0,0,"SYNTHETIC")
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(active,new(hash,[1],[])),
                Cleared=cleared.ToImmutableDictionary(id=>id,_=>(byte)1)}}};
    private static LocalQuestDefinition Quest(ushort id,string hash,uint target)
        =>new(id,LocalQuestKind.MeetNpc,-1,[(int)target],hash,1,255,-1,-1,-1,"epic",0,[],[],[],[],[],[],[],[],null)
        {Client110Verified=true};
    private sealed class Catalog(ImmutableArray<LocalQuestDefinition> quests):ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>quests.FirstOrDefault(q=>q.Id==id);
        public ImmutableArray<LocalQuestDefinition> All=>quests;
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
        public bool TolerateCrossVersionActive=>true;
    }
    private sealed record Seed:SessionCommand;
    private sealed record SeedOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Synthetic";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Executor(LocalAccountSnapshot account,LocalAssetsSnapshot assets):ICommandExecutor
    {
        internal LocalAccountSnapshot Account=account;
        internal LocalAssetsSnapshot Assets=assets;
        internal LocalCharacter? Next;
        internal LocalQuestReply Reply=LocalQuestReply.FullProjection;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is LocalQuestAcceptCommand or LocalQuestAbandonCommand)
            {
                var next=Next!;Account=Account with {Selected=next,Characters=[next]};
                return ValueTask.FromResult(new CommandEffect("Synthetic",new LocalGameplayOutcome(
                    command is LocalQuestAcceptCommand?LocalGameplayStatus.Accepted:LocalGameplayStatus.Abandoned,
                    Account,Assets,QuestId:command is LocalQuestAcceptCommand accept?accept.Id:((LocalQuestAbandonCommand)command).Id,
                    Remaining:1,Apply:true){QuestReply=Reply}));
            }
            return ValueTask.FromResult(new CommandEffect("Synthetic",new SeedOutcome(Account,Assets)));
        }
    }

    private static async Task ObesProjection()
    {
        var actor=Actor(92,0,12360,ObesHash,12354,12359,12422);
        var original=actor.Gameplay.Quests;
        var catalog=new Catalog([Quest(12360,ObesHash,100000601)]);
        var account=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[actor],actor);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,actor.Id,actor.Revision,[]);
        await using var session=new GameSession(8,new Executor(account,assets));
        await session.SubmitAsync(new Seed(),default);
        var sent=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(context,7,actor,catalog,assets,default,true);
        Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,561,21,342}));
        Check.Bytes(new byte[12],sent[0].Body);
        Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(sent[1].Body));
        Check.Equal((ushort)12360,BinaryPrimitives.ReadUInt16LittleEndian(sent[1].Body.AsSpan(4)));
        // Independent native completed-map model: N342 adds entries, so omission
        // alone cannot repair the old 12422. An empty N561 must precede the rebuild.
        var native=new HashSet<uint>{12422,12361};
        foreach(var packet in sent)
        {
            if(packet.Opcode==561&&BinaryPrimitives.ReadUInt32LittleEndian(packet.Body)==0)native.Clear();
            if(packet.Opcode==342)
                for(int at=4;at<packet.Body.Length;at+=4)native.Add(BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(at)));
        }
        Check.True(native.Contains(12354)&&native.Contains(12359)&&!native.Contains(12422)&&!native.Contains(12361));
        Check.True(Visibility().Allows(actor,100000601));
        Check.True(!Visibility(false).Allows(actor,100000601),"100 catalog must keep its original visibility even for a matching110 objective hash");
        Check.True(ReferenceEquals(original,actor.Gameplay.Quests)&&original.Cleared.ContainsKey(12422));
        var done=actor with {Gameplay=actor.Gameplay with {Quests=original with {Active=original.Active.Clear()}}};
        Check.True(Client110QuestsCommerceModule.BuildClearedQuestIds(done,true,catalog).Contains(12422u));
        Check.True(!Visibility().Allows(done,100000601));
        var changed=actor with {Gameplay=actor.Gameplay with {Quests=original with
            {Active=original.Active.SetItem(12360,new("UNKNOWN",[1],[]))}}};
        Check.True(!Visibility().Allows(changed,100000601),"Unknown objective identity must not enable a recovery policy");
        Check.True(LocalQuestNpcProjection.SuppressedQuests(changed).IsEmpty,
            "An old 100 catalog objective with the same quest ID must not receive the exact 110 hash policy");
        var elsewhere=actor with {Town=39,Area=0};
        Check.True(Client110QuestsCommerceModule.BuildClearedQuestIds(elsewhere).Contains(12422u));
    }

    private static Task MasonVisibility()
    {
        var visibility=Visibility();
        var actor=Actor(39,2,12169,MasonHash,12168,21095,12354);
        var state=actor.Gameplay.Quests;
        Check.True(visibility.Allows(actor,310));
        Check.True(!Visibility(false).Allows(actor,310),"The scene recovery must not apply to a 100 catalog");
        Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor,true).Contains(12354u));
        var chantri=actor with {Town=92,Area=0};
        Check.True(!visibility.Allows(chantri,310)&&visibility.Allows(chantri,100000605));
        Check.True(Client110QuestsCommerceModule.BuildClearedQuestIds(chantri,true).Contains(12354u));
        var alternative=actor with {Gameplay=actor.Gameplay with {Quests=state with {Cleared=state.Cleared.Add(12361,1)}}};
        Check.True(!visibility.Allows(alternative,310));
        var noShow=actor with {Gameplay=actor.Gameplay with {Quests=state with {Cleared=state.Cleared.Remove(21095)}}};
        Check.True(!visibility.Allows(noShow,310));
        var absent=actor with {Gameplay=actor.Gameplay with {Quests=state with {Active=state.Active.Clear()}}};
        Check.True(!visibility.Allows(absent,310));
        Check.True(state.Cleared.ContainsKey(12354),"Scene recovery must retain real persisted move completion");
        return Task.CompletedTask;
    }

    private static async Task OrdinaryLevelRefresh()
    {
        var catalog=new Catalog([Quest(12167,"A",1),Quest(12301,"B",1),Quest(12422,"C",1)]);
        await using var f=await QuestCinematicTests.Fixture.Create("ordinary-level100-npc",catalog:catalog);
        foreach(byte level in new byte[]{99,100,110})
        {
            await f.Save(f.Account.Selected! with {Level=level});
            string before=await f.ReadFactsAsync();
            await f.Reject(new LocalDailyQuestRefreshCommand(),LocalGameplayStatus.Unchanged,catalog);
            Check.Equal(before,await f.ReadFactsAsync());
            Check.True(!f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(12422));
        }
    }

    private static async Task WindowTransitions()
    {
        var accepted=Actor(92,0,12360,ObesHash,12354,12359,12422);
        var prior=accepted with {Gameplay=accepted.Gameplay with {Quests=accepted.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty}}};
        var catalog=new Catalog([Quest(12360,ObesHash,100000601),Quest(12169,MasonHash,310),
            Quest(12366,"D118502153FA6E137A657C77735BE42111A3BA576535539890175DCFDBCACCB3",100000601)]);
        var initial=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[prior],prior);
        var executor=new Executor(initial,new(initial.OwnerGuid,initial.Epoch,prior.Id,prior.Revision,[]));
        await using var session=new GameSession(8,executor);
        executor.Account=initial with {OwnerGuid=session.Id};
        executor.Assets=new(session.Id,initial.Epoch,prior.Id,prior.Revision,[]);
        await session.SubmitAsync(new Seed(),default);
        var sent=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        var handlers=Client110QuestsCommerceModule.BuildCommandHandlers(catalog,true);
        foreach(ushort opcode in new ushort[]{31,32})
        {
            sent.Clear();executor.Next=opcode==31?accepted:prior;
            await handlers[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,9,false,
                new PacketWriter(4).U16(opcode).U16(12360).Bytes(),[]),context,default);
            var notices=sent.Where(p=>p.Class==0).ToArray();
            Check.True(notices.Select(p=>p.Opcode).SequenceEqual(opcode==31?new ushort[]{561,561,21,342}:new ushort[]{561,21,342}));
            var flags=ReadCleared(notices[^1]);
            Check.Equal(opcode==32,flags.Contains(12422u));
        }
        var mason=Actor(39,2,12169,MasonHash,12168,21095,12354);
        mason=mason with {Gameplay=mason.Gameplay with {Quests=mason.Gameplay.Quests with {Active=mason.Gameplay.Quests.Active
            .Add(12366,new("D118502153FA6E137A657C77735BE42111A3BA576535539890175DCFDBCACCB3",[1],[]))}}};
        Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(Client110DungeonModule.BuildActiveQuestsN561(mason,executor.Assets,catalog,false)));
        Check.True(!Client110QuestsCommerceModule.BuildAvailableQuestIds(mason,catalog).Contains((ushort)12366),
            "N21 must not republish the active move quest removed from N561");
        executor.Account=executor.Account with {Selected=mason,Characters=[mason]};
        await session.SubmitAsync(new Seed(),default);sent.Clear();executor.Next=mason;executor.Reply=LocalQuestReply.AckOnly;
        await handlers[31].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,31,9,false,
            new PacketWriter(4).U16(31).U16(12366).Bytes(),[]),context,default);
        Check.Bytes(LocalQuestsPackets.Rejected(7),sent.Single(p=>p.Class==1).Body);
        Check.True(sent.Where(p=>p.Class==0).Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,561,21,342}));
        Check.True(executor.Account.Selected!.Gameplay.Quests.Active.ContainsKey(12366));
        var before=executor.Account with {Selected=mason,Characters=[mason]};
        var chantri=mason with {Town=92,Area=0};
        executor.Account=before with {Selected=chantri,Characters=[chantri]};
        await session.SubmitAsync(new Seed(),default);sent.Clear();
        await Client110QuestNpcProjection.SceneChangedAsync(context,before,10,catalog,true,default);
        Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{561,561,21,342}));
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(sent[1].Body));
        Check.True(ReadCleared(sent[^1]).Contains(12354u),"Leaving the original scene restores the real move flag");
        Check.True(mason.Gameplay.Quests.Active.ContainsKey(12366),"The temporary scene projection must not abandon the real active quest");
    }

    private static HashSet<uint> ReadCleared(WirePacket packet)
    {
        var ids=new HashSet<uint>();
        for(int at=4;at<packet.Body.Length;at+=4)ids.Add(BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(at)));
        return ids;
    }

    private static TownCommerceVisibility Visibility(bool isClient110=true)
    {
        static string Action(uint npc,string action)=>$"[npc visibility]\n[npc]\n{npc}\n[/npc]\n[condition]\n`[clear]`\n[visibility]\n`[{action}]`\n[/npc visibility]\n";
        var texts=new Dictionary<string,string>
        {
            ["etc/hiddenNpc.etc"]="[hidden npc]\n310 100000601 100000605\n[/hidden npc]\n",
            ["q/21095"]=Action(310,"show"),
            ["q/12354"]=Action(310,"hide")+Action(100000601,"show")+Action(100000605,"show"),
            ["q/12361"]=Action(310,"hide"),["q/12422"]=Action(100000601,"hide")
        };
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        { ["quest"]=new long[]{21095,12354,12361,12422}.ToDictionary(id=>id,id=>"q/"+id),
            ["npc"]=new long[]{310,100000601,100000605}.ToDictionary(id=>id,id=>"npc/"+id)};
        var npcs=indices["npc"].ToDictionary(row=>(uint)row.Key,_=>"[role]\n[/role]\n");
        var gaps=new List<TownCommerceGap>();
        var result=TownCommerceVisibility.Read(new CommerceResourceTexts(texts,indices),npcs,gaps,isClient110);
        Check.Equal(0,gaps.Count);
        return result;
    }
}
