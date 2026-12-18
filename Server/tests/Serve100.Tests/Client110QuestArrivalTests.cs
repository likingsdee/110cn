using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110QuestArrivalTests
{
    private const string Hash="F842CE3282BB2AAE2AE26E248E225C40F7228514E10DAD30956B6445A0C470DE";
    private static readonly LocalQuestDefinition Quest=new(3156,LocalQuestKind.ReachRange,1,[38,3,445,115,400,300],Hash,
        15,255,-1,-1,-1,"epic",0,[],[],[],[],[],[],[],[],null){Client110Verified=true};

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN range arrival publishes ACK33 after committed movement and suppresses repeats",ArrivalAfterMovement);
        yield return ("110CN range arrival restores persisted arrival and retries failed delivery",RecoveryAndSendFailure);
        yield return ("110CN range arrival rejects forged receipt failed motion and wrong scene",Guards);
        yield return ("110CN range arrival and real C33 handler preserve both callback orders",CallbackOrders);
    }

    private static async Task CallbackOrders()
    {
        await using var first=await Fixture.Create(arrived:true);
        await first.Trigger();
        Check.Equal(1,first.Sent.Count(p=>p.Class==1&&p.Opcode==33));
        await first.Move(35,700,292);
        Check.Equal(1,first.Sent.Count(p=>p.Class==1&&p.Opcode==33));
        await using var second=await Fixture.Create();
        await second.Trigger();
        Check.Bytes(LocalQuestsPackets.Triggered(3156,1),second.Sent.Single(p=>p.Class==1&&p.Opcode==33).Body);
        await second.Move(623,698,292);
        Check.Equal(2,second.Sent.Count(p=>p.Class==1&&p.Opcode==33));
        await second.Trigger();
        Check.Equal(3,second.Sent.Count(p=>p.Class==1&&p.Opcode==33));
        Check.Bytes(LocalQuestsPackets.Triggered(3156,0),second.Sent.Last(p=>p.Class==1&&p.Opcode==33).Body);
        await second.Move(35,700,292);
        Check.Equal(3,second.Sent.Count(p=>p.Class==1&&p.Opcode==33));
    }

    private static async Task ArrivalAfterMovement()
    {
        foreach(ushort opcode in new ushort[]{35,623,36,1418})
        {
            await using var f=await Fixture.Create();
            await f.Move(opcode,300,200);
            Check.True(f.Sent.Count==0,"Outside the real target range must not advance the client");
            await f.Move(opcode,698,292);
            Check.True(LocalQuestTownRange.HasArrival(f.Actor.Gameplay.Quests.Active[3156],Quest));
            Check.True(f.Sent.Count==1,"Missing arrival ACK leaves client waiting after its earlier C33 remaining=1");
            Check.Equal((byte)1,f.Sent[0].Class);
            Check.Equal((ushort)33,f.Sent[0].Opcode);
            Check.Bytes(LocalQuestsPackets.Triggered(3156,0),f.Sent[0].Body);
            Check.Equal((ushort)18,f.Sent[0].Sequence);
            await f.Move(opcode,700,292);
            Check.True(f.Sent.Count==1,"Walking inside a completed range must not replay the dialogue");
            Check.True(!f.Actor.Gameplay.Quests.Cleared.ContainsKey(3156),"Arrival cannot auto-claim rewards");
        }
    }

    private static async Task RecoveryAndSendFailure()
    {
        await using var f=await Fixture.Create(arrived:true);
        f.FailNextSend=true;
        bool failed=false;
        try{await f.Move(35,700,292);}catch(IOException){failed=true;}
        Check.True(failed,"An existing committed arrival must attempt the missing completion notification");
        Check.True(LocalQuestTownRange.HasArrival(f.Actor.Gameplay.Quests.Active[3156],Quest));
        await f.Move(35,701,292);
        Check.True(f.Sent.Count==1,"Failed sends must remain retryable without redoing quest progress");
        await f.Move(35,702,292);
        Check.Equal(1,f.Sent.Count);
        await f.Seed(f.Account with {Epoch=f.Account.Epoch+1});
        await f.Move(35,703,292);
        Check.True(f.Sent.Count==2,"A new owner epoch must not inherit delivery suppression");
        await f.Seed(f.Account with {Selected=f.Actor with {Gameplay=f.Actor.Gameplay with {Quests=LocalQuestState.Empty with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3156,new(Hash,[1],[]))}}}});
        await f.Move(35,704,292);
        Check.True(f.Sent.Count==3,"Fresh arrival after reacceptance must notify again");
    }

    private static async Task Guards()
    {
        await using var f=await Fixture.Create();
        f.FailMovement=true;
        await f.Move(35,698,292);
        Check.Equal(0,f.Sent.Count);
        Check.Equal(1u,f.Actor.Gameplay.Quests.Active[3156].Remaining[0]);
        f.FailMovement=false;
        var forged=f.Actor with {Gameplay=f.Actor.Gameplay with {Quests=f.Actor.Gameplay.Quests with
            {Active=f.Actor.Gameplay.Quests.Active.SetItem(3156,new(Hash,[0],[]))}}};
        await f.Seed(f.Account with {Selected=forged});
        await f.Move(35,300,200);
        Check.True(f.Sent.Count==0,"A zero counter without a valid arrival receipt must never notify");
        await f.Seed(f.Account with {Selected=Arrived(f.Actor)});
        await f.Move(35,700,292,client110:false);
        Check.True(f.Sent.Count==0,"100CN uses its separate existing range owner");
        await f.Seed(f.Account with {Phase=LocalEntryPhase.TownLoading});
        await f.Move(35,701,292);
        Check.Equal(0,f.Sent.Count);
        await f.Seed(f.Account with {Phase=LocalEntryPhase.TownReady,OwnerGuid=Guid.NewGuid()});
        await f.Move(35,702,292);
        Check.True(f.Sent.Count==0,"A different owner cannot receive this session's arrival");
    }

    private static LocalCharacter Arrived(LocalCharacter actor)
    {
        var active=actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3156,new(Hash,[1],[]))}}};
        return LocalQuestTownRange.Advance(active,active with {Town=38,Area=3,X=698,Y=292},[Quest]);
    }

    private sealed class Catalog:ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>id==3156?Quest:null;
        public ImmutableArray<LocalQuestDefinition> All=>[Quest];
        public uint ExperienceReward(LocalQuestDefinition q,byte level)=>0;
    }
    private sealed record SeedCommand(LocalAccountSnapshot Account):SessionCommand;
    private sealed record MoveCommand(ushort X,ushort Y):SessionCommand;
    private sealed record Outcome(LocalAccountSnapshot Account):IModuleOutcome
    {
        public string Status=>"SyntheticCommitted";
        public ImmutableArray<IModuleState> StateChanges=>[Account,new LocalChannelState(LocalChannelKind.Town,true)];
    }
    private sealed class Executor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var account=command is SeedCommand seed?seed.Account:context.Snapshot.Get<LocalAccountSnapshot>()!;
            if(command is MoveCommand move)
            {
                var before=account.Selected!;
                var after=LocalQuestTownRange.Advance(before,before with {X=move.X,Y=move.Y,Revision=before.Revision+1},[Quest]);
                account=account with {Selected=after,Characters=[after]};
            }
            if(command is LocalQuestTriggerCommand trigger)
            {
                var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]);
                var after=LocalQuestsRules.Trigger(account.Selected,assets,Quest,trigger.Trigger,trigger.Increment,new Catalog(),account:account);
                var updated=account with {Selected=after,Characters=[after]};
                return ValueTask.FromResult(new CommandEffect("SyntheticTriggered",new LocalGameplayOutcome(LocalGameplayStatus.Progressed,
                    updated,assets,QuestId:3156,Remaining:LocalQuestsRules.Remaining(after,assets,Quest,new Catalog()),Apply:true)));
            }
            return ValueTask.FromResult(new CommandEffect("SyntheticCommitted",new Outcome(account)));
        }
    }
    private sealed class Fixture:IAsyncDisposable
    {
        private readonly GameSession session=new(16,new Executor());
        public List<WirePacket> Sent {get;}=[];
        public bool FailNextSend {get;set;}
        public bool FailMovement {get;set;}
        public LocalAccountSnapshot Account=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalCharacter Actor=>Account.Selected!;
        public static async Task<Fixture> Create(bool arrived=false)
        {
            var f=new Fixture();
            var actor=new LocalCharacter(3,0,"SyntheticArrival",16,15,1,1,new(ImmutableDictionary<string,long>.Empty),38,3,267,154,5,0,"SYNTHETIC")
             {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
              {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3156,new(Hash,[1],[]))}}};
            if(arrived)actor=Arrived(actor);
            await f.Seed(new(LocalAccountSnapshot.LocalAccount,f.session.Id,1,LocalEntryPhase.TownReady,[actor],actor));
            return f;
        }
        public async Task Seed(LocalAccountSnapshot account)=>await session.SubmitAsync(new SeedCommand(account));
        public async Task Trigger()
        {
            var handler=Client110QuestsCommerceModule.BuildCommandHandlers(new Catalog())[33];
            var body=new PacketWriter(9).U16(33).U16(3156).U32(0).U8(0).Bytes();
            var ctx=new RouteContext(session,(raw,_)=>{Sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,33,21,false,body,body),ctx,CancellationToken.None);
        }
        public async Task Move(ushort opcode,ushort x,ushort y,bool client110=true)
        {
            var inner=new Handler(async()=>
            {
                if(FailMovement)return new("LocalEntryPersistenceFailure");
                await session.SubmitAsync(new MoveCommand(x,y));
                return new(opcode switch{35=>"LocalEntryPositionSaved",623=>"LocalEntryMotionSaved",36=>"LocalEntryTownAreaChanged",_=>"LocalEntryRoomReturned"});
            });
            var handler=Client110DungeonModule.WrapTownRecovery(inner,new Catalog());
            var ctx=new RouteContext(session,(raw,_)=>
            {
                if(FailNextSend){FailNextSend=false;throw new IOException("synthetic send failure");}
                Sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){Client110Bridge=client110};
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,18,false,[],[]),ctx,CancellationToken.None);
        }
        public ValueTask DisposeAsync()=>session.DisposeAsync();
    }
    private sealed class Handler(Func<Task<RouteResult>> run):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t)=>await run();
    }
}
