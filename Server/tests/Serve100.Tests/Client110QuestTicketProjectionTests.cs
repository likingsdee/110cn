using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110QuestTicketProjectionTests
{
    private static readonly string Hash = new('A',64);
    private static readonly LocalQuestTicketDefinition Ticket = new(9001,LocalQuestTicketKind.AnyQuest,Hash,1,110,
        ushort.MaxValue,["village"],0,[5000],false,130);
    private sealed class Catalog : ILocalQuestCatalog, ILocalQuestTicketCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>null;
        public ImmutableArray<LocalQuestDefinition> All=>[];
        public uint ExperienceReward(LocalQuestDefinition q,byte level)=>0;
        public ImmutableArray<LocalQuestTicketQuestDefinition> TicketQuests=>
            [new(5000,Hash,1,110,-1,-1,-1,"side",0,[],[],[],[],[],[]){ObjectiveType="unimplemented combat",RewardType="item"}];
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN owned quest coupon projects native precheck candidates without clearing quests",Candidates);
        yield return("110CN acquiring or removing a quest coupon refreshes N21 after committed inventory",InventoryRefresh);
        yield return("110CN coupon inventory projection waits for dungeon and town recovery barriers",SceneBarriers);
    }
    private static LocalCharacter Actor()=>new(1,0,"Coupon",0,110,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC")
        {Gameplay=new([],new(0,10,5,1,156,156,0,100,100),LocalQuestState.Empty,true)};
    private static LocalItemAsset Source()=>new(Guid.NewGuid(),new(9001,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,
        ushort.MaxValue,Hash){PvfGiftItem=true},1,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
    private static LocalQuestTicketDefinition? Lookup(uint id)=>id==9001?Ticket:null;
    private static Task Candidates()
    {
        var actor=Actor();var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[Source()]};var catalog=new Catalog();
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(actor,catalog,assets,Lookup).Contains((ushort)5000));
        Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor,false,catalog).Contains(5000u));
        Check.True(!Client110QuestsCommerceModule.BuildAvailableQuestIds(actor,catalog,assets with {Items=[]},Lookup).Contains((ushort)5000));
        var done=actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(5000,1)}}};
        Check.True(!Client110QuestsCommerceModule.BuildAvailableQuestIds(done,catalog,assets,Lookup).Contains((ushort)5000));
        Check.True(actor.Gameplay.Quests.Cleared.IsEmpty);
        return Task.CompletedTask;
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,
        LocalDungeonState? Dungeon=null,LocalTownRecovery? Recovery=null,LocalChannelState? Channel=null):SessionCommand;
    private sealed record Seeded(Seed Seed):IModuleOutcome
    {
        public string Status=>"SyntheticCommitted";
        public ImmutableArray<IModuleState> StateChanges=>[Seed.Account,Seed.Assets,Seed.Dungeon??LocalDungeonState.Empty,
            Seed.Recovery??LocalTownRecovery.Empty,Seed.Channel??new(LocalChannelKind.Town,true)];
    }
    private sealed class Executor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext ctx,CancellationToken t)
        {return ValueTask.FromResult(new CommandEffect("Seed",new Seeded((Seed)c)));}
    }
    private sealed class Handler(Func<RouteContext,Task> action):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t)
        {await action(c);return new("SyntheticCommitted");}
    }
    private static async Task InventoryRefresh()
    {
        await using var session=new GameSession(8,new Executor());var actor=Actor();
        var account=new LocalAccountSnapshot("local",session.Id,1,LocalEntryPhase.TownReady,[actor],actor);
        var empty=new LocalAssetsSnapshot(session.Id,1,1,0,[]);var owned=empty with {Items=[Source()]};
        await session.SubmitAsync(new Seed(account,empty));
        var sent=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>
            {sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
            {Client110Bridge=true};
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,160,10,false,[],[]);
        async Task Dispatch(LocalAssetsSnapshot next,bool expectNotice)
        {
            sent.Clear();var inner=new Handler(async c=>
            {
                Check.True(c.PreparedQuestTicket is not null,"Production route supplies the prepared lookup");
                await session.SubmitAsync(new Seed(account,next));
                await c.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,10,[0]),default);
            });
            await Client110QuestTicketProjection.Wrap(inner,new Catalog(),Lookup).HandleAsync(packet,context,default);
            Check.Equal(expectNotice?2:1,sent.Count);
            if(expectNotice){Check.Equal((ushort)13,sent[0].Opcode);Check.Equal((ushort)21,sent[1].Opcode);}
        }
        await Dispatch(owned,true);
        Check.Bytes(Client110QuestPackets.AvailableQuests(110,[5000]),sent[1].Body);
        await Dispatch(owned with {Gold=1},false);
        await Dispatch(empty,true);
        Check.Bytes(Client110QuestPackets.AvailableQuests(110,[]),sent[1].Body);
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared.IsEmpty);
    }

    private static async Task SceneBarriers()
    {
        await using var session=new GameSession(8,new Executor());var actor=Actor();
        var account=new LocalAccountSnapshot("local",session.Id,1,LocalEntryPhase.TownReady,[actor],actor);
        var empty=new LocalAssetsSnapshot(session.Id,1,1,0,[]);var owned=empty with {Items=[Source()]};
        var sent=new List<byte[]>();var context=new RouteContext(session,(raw,_)=>
            {sent.Add(raw);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,160,10,false,[],[]);
        var run=new LocalDungeonState(session.Id,1,1,LocalDungeonPhase.Ready,0,[]){RunId=Guid.NewGuid()};
        foreach(var next in new[]{new Seed(account,owned,run),
            new Seed(account,owned,Recovery:new(session.Id,1,1,Guid.NewGuid())),
            new Seed(account with {Phase=LocalEntryPhase.TownLoading},owned),
            new Seed(account,owned,Channel:new(LocalChannelKind.Town,false)),
            new Seed(account,owned,Channel:new(LocalChannelKind.SpecialLobby,true))})
        {
            await session.SubmitAsync(new Seed(account,empty));sent.Clear();
            var inner=new Handler(async _=>{await session.SubmitAsync(next);});
            await Client110QuestTicketProjection.Wrap(inner,new Catalog(),Lookup).HandleAsync(packet,context,default);
            Check.Equal(0,sent.Count);
        }
    }
}
