using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static IEnumerable<(string,Func<Task>)> CharacterInspectionCases()
    {
        yield return("C8 character inspection projects the requested online owner and self without changing state",CharacterInspectionPeers);
        yield return("C8 character inspection refuses unavailable ambiguous cross-channel and stale targets without dropping the caller",CharacterInspectionRefusals);
        yield return("C8 character inspection fences queued subject and requester owner epoch revision and selection",CharacterInspectionGuards);
        yield return("C8 character inspection keeps malformed modes and incomplete native fields invalid",CharacterInspectionMalformed);
        yield return("C8 character inspection uses the subject jade assets and permits shared dungeon read authorization",CharacterInspectionAssets);
        yield return("C8 character inspection permits placed special lobbies and ready dungeon runs while rejecting unplaced or loading scenes",CharacterInspectionSpecialLobby);
    }

    private sealed record InspectionSeed(LocalAccountSnapshot Account,LocalChannelState Channel) : SessionCommand;
    private sealed record InspectionState(IModuleState State) : SessionCommand;
    private sealed record InspectionSeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {public string Status=>"Seed";}
    private sealed class InspectionStore : ILocalEntryStore
    {
        public LocalAccountSnapshot Account=null!;
        public int Reads,Writes;
        public bool Stale;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {Reads++;if(Stale)throw new LocalEntryLeaseException();return Task.FromResult(Account);}
        private ValueTask<IPreparedLocalEntryWrite> UnexpectedWrite()
        {Writes++;throw new InvalidOperationException("Character inspection must never prepare a write");}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>UnexpectedWrite();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>UnexpectedWrite();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>UnexpectedWrite();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
    }
    private sealed class InspectionExecutor(InspectionStore store) : ICommandExecutor
    {
        private readonly ICommandExecutor _entry=new LocalPartyDungeonGuardExecutor(new LocalEntryExecutor(store,new SyntheticTemplates()));
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is InspectionState state)return ValueTask.FromResult(new CommandEffect("Seed",new InspectionSeedOutcome([state.State])));
            if(command is not InspectionSeed seed)return _entry.ExecuteAsync(command,context,token);
            store.Account=seed.Account;
            return ValueTask.FromResult(new CommandEffect("Seed",new InspectionSeedOutcome([seed.Account,seed.Channel])));
        }
    }
    private sealed class InspectionFixture : IAsyncDisposable
    {
        public readonly List<RouteContext> Peers=[];
        public readonly Dictionary<GameSession,InspectionStore> Stores=[];
        public readonly Dictionary<GameSession,List<WirePacket>> Frames=[];
        public readonly List<Func<bool>> Guards=[];
        public bool Hold;
        public async Task<RouteContext> Add(ushort id,int channel=19)
        {
            var store=new InspectionStore();var session=new GameSession(8,new InspectionExecutor(store));
            Stores.Add(session,store);Frames.Add(session,[]);
            var stats=new LocalCharacterStats(new Dictionary<string,long>
            {
                ["hp_max"]=100+id,["mp_max"]=80,["strength"]=10,["vitality"]=10,["intelligence"]=10,["spirit"]=10,
                ["fire_resistance"]=0,["water_resistance"]=0,["dark_resistance"]=0,["light_resistance"]=0,
                ["inventory_limit"]=10000,["hp_regen_speed"]=0,["mp_regen_speed"]=0,["move_speed"]=100,
                ["attack_speed"]=100,["cast_speed"]=100,["hit_recovery"]=0,["jump_power"]=100,["weight"]=0
            }.ToImmutableDictionary());
            var character=new LocalCharacter(id,0,"Viewer"+id,0,60,0,0,stats,38,1,100,100,0,0,new('A',64));
            var account=new LocalAccountSnapshot("cloud:"+id,session.Id,1,LocalEntryPhase.TownReady,[character],character);
            await session.SubmitAsync(new InspectionSeed(account,new(LocalChannelKind.Town,true)));
            ValueTask Send(byte[] raw,CancellationToken token)
            {Frames[session].Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}
            var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask)
            {
                ChannelId=channel,NativeChannelInformation=true,OnlinePeers=()=>Peers.ToArray(),
                TrySendBatch=(batch,guard)=>{Guards.Add(guard);if(!Hold&&guard())foreach(var frame in batch)Send(frame,default).GetAwaiter().GetResult();return true;}
            };
            Peers.Add(context);return context;
        }
        public async Task<RouteResult> Request(RouteContext context,byte[] body)
        {
            using var module=new LocalEntryModule(Stores[context.Session],[],()=>0);
            var handler=module.Routes().Single(row=>row.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,8)).Value;
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,8,9608,body),TransportKind.Game,PacketDirection.ClientToServer);
            return await handler.HandleAsync(packet,context,default);
        }
        public Task<RouteResult> Request(RouteContext context,ushort target)=>Request(context,[(byte)target,(byte)(target>>8),3]);
        public async Task Change(RouteContext context,Func<LocalAccountSnapshot,LocalAccountSnapshot> change)
            =>_ = await context.Session.SubmitAsync(new InspectionSeed(change(Stores[context.Session].Account),context.Session.Snapshot.Get<LocalChannelState>()!));
        public async ValueTask DisposeAsync(){foreach(var session in Stores.Keys)await session.DisposeAsync();}
    }
    private static async Task CharacterInspectionPeers()
    {
        await using var f=new InspectionFixture();var caller=await f.Add(16);var target=await f.Add(38);
        var before=target.Session.Snapshot.Get<LocalAccountSnapshot>();
        await f.Request(caller,38);
        var frame=f.Frames[caller.Session].Single();
        Check.Equal((byte)0,frame.Class);Check.Equal((ushort)2,frame.Opcode);Check.Equal((ushort)0,frame.Sequence);
        Check.Equal((byte)3,frame.Body[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(frame.Body.AsSpan(1)));
        Check.Equal((byte)19,frame.Body[4]);Check.Equal((ushort)38,BinaryPrimitives.ReadUInt16LittleEndian(frame.Body.AsSpan(13)));
        Check.Equal(138u,BinaryPrimitives.ReadUInt32LittleEndian(frame.Body.AsSpan(27)));
        Check.Equal(0,f.Frames[target.Session].Count);Check.True(ReferenceEquals(before,target.Session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(f.Stores[caller.Session].Reads>0&&f.Stores[target.Session].Reads>0);
        f.Frames[caller.Session].Clear();await f.Request(caller with {OnlinePeers=null},16);
        Check.Equal((ushort)16,BinaryPrimitives.ReadUInt16LittleEndian(f.Frames[caller.Session].Single().Body.AsSpan(13)));
        Check.Equal(0,f.Stores.Values.Sum(store=>store.Writes));Check.True(caller.Session.Snapshot.Active&&target.Session.Snapshot.Active);
    }
    private static async Task CharacterInspectionRefusals()
    {
        foreach(string scenario in new[]{"offline","ambiguous","channel","stale","phase"})
        {
            await using var f=new InspectionFixture();var caller=await f.Add(16);var target=await f.Add(38,scenario=="channel"?20:19);
            if(scenario=="offline")f.Peers.Remove(target);
            if(scenario=="ambiguous")await f.Add(38);
            if(scenario=="stale")f.Stores[target.Session].Stale=true;
            if(scenario=="phase")await f.Change(target,account=>account with {Phase=LocalEntryPhase.TownLoading});
            await f.Request(caller,38);
            Check.True(f.Frames[caller.Session].All(frame=>frame.Opcode==488),scenario);
            Check.True(f.Frames[caller.Session].Count>0,scenario);
            Check.True(caller.Session.Snapshot.Active,scenario);Check.Equal(0,f.Stores.Values.Sum(store=>store.Writes));
        }
        await using var staleCaller=new InspectionFixture();var owner=await staleCaller.Add(16);
        staleCaller.Stores[owner.Session].Stale=true;
        await Check.ThrowsAsync<LocalEntryLeaseException>(async ()=>await staleCaller.Request(owner,16));
        Check.Equal(0,staleCaller.Frames[owner.Session].Count);
        await using var notReady=new InspectionFixture();var loading=await notReady.Add(16);
        await notReady.Change(loading,account=>account with {Phase=LocalEntryPhase.TownLoading});
        await notReady.Request(loading,16);Check.Equal((ushort)488,notReady.Frames[loading.Session].Single().Opcode);
        Check.True(loading.Session.Snapshot.Active);Check.Equal(0,notReady.Stores[loading.Session].Writes);
    }
    private static async Task CharacterInspectionGuards()
    {
        foreach(string scenario in new[]{"owner","epoch","revision","selection","requester"})
        {
            await using var f=new InspectionFixture();var caller=await f.Add(16);var target=await f.Add(38);f.Hold=true;
            await f.Request(caller,38);var guard=f.Guards.Single();Check.True(guard(),scenario);
            await f.Change(scenario=="requester"?caller:target,account=>scenario switch
            {
                "owner"=>account with {OwnerGuid=Guid.NewGuid()},
                "epoch"=>account with {Epoch=account.Epoch+1},
                "selection"=>account with {Selected=null,Phase=LocalEntryPhase.CharacterList},
                _=>account with {Selected=account.Selected! with {Revision=account.Selected.Revision+1}}
            });
            Check.True(!guard(),scenario);Check.Equal(0,f.Frames[caller.Session].Count);
            Check.Equal(0,f.Stores.Values.Sum(store=>store.Writes));
        }
    }
    private static async Task CharacterInspectionMalformed()
    {
        await using var f=new InspectionFixture();var caller=await f.Add(16);
        foreach(byte[] body in new byte[][]{[],[38],[38,0],[38,0,3,0],[38,0,2],[255,255,5],[255,255,7,0,0,0,0]})
            await Check.ThrowsAsync<ProtocolException>(async ()=>await f.Request(caller,body));
        Check.Equal(0,f.Stores[caller.Session].Reads);Check.Equal(0,f.Stores[caller.Session].Writes);
    }

    private static async Task CharacterInspectionAssets()
    {
        await using var f=new InspectionFixture();var caller=await f.Add(16);var target=await f.Add(38);
        LocalAssetsSnapshot Assets(RouteContext context,uint templateId,int value)
        {
            var template=new LocalItemTemplate(templateId,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
                {Weiyang=new(0,2,"[trade]"),WeaponQualification=LocalWeaponQualification.None};
            var row=new LocalItemAsset(Guid.NewGuid(),template,1,47,200,
                new(1,0){WeiyangOdd=new(new(6,value,0))},ImmutableArray.Create(new byte[119]),[]);
            return new(context.Session.Id,1,context.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id,0,[]){Items=[row]};
        }
        var assets=Assets(target,400410174,31);
        await caller.Session.SubmitAsync(new InspectionState(Assets(caller,400410175,12)));
        await target.Session.SubmitAsync(new InspectionState(assets));
        await target.Session.SubmitAsync(new InspectionState(LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Ready,SharedPartyGeneration=Guid.NewGuid()}));
        await f.Request(caller,38);var body=f.Frames[caller.Session].Single().Body;
        Check.Equal((byte)1,body[125]);Check.Equal((byte)200,body[126]);
        Check.Equal(400410174u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(127)));
        Check.Equal((byte)6,body[131]);Check.Equal((byte)31,body[135]);
        f.Frames[caller.Session].Clear();f.Hold=true;await f.Request(caller,38);
        var guard=f.Guards.Last();Check.True(guard());
        await target.Session.SubmitAsync(new InspectionState(assets with {Revision=1}));Check.True(!guard());
        bool completionGuardChecked=false;
        var stale=await f.Request(caller with {SendCompletedAsync=async (frame,validate,token)=>
        {
            Check.True(validate is not null&&validate());
            await f.Change(target,account=>account with {Epoch=account.Epoch+1});
            completionGuardChecked=true;Check.True(!validate!());
            throw new LocalPlayerProjectionStaleException();
        }},38);
        Check.Equal("LocalCharacterInfoStale",stale.Outcome);
        Check.True(completionGuardChecked);Check.Equal(0,f.Frames[caller.Session].Count);Check.True(caller.Session.Snapshot.Active);
        Check.Equal(0,f.Stores.Values.Sum(store=>store.Writes));
    }

    private static async Task CharacterInspectionTcp()
    {
        await using var fixture=await Fixture.Create();
        using var client=await Open(fixture);
        await List(client,1);
        ushort id=await Create(client,"VIEWCHAR",2);
        await EnterTown(client,3,id);
        var session=fixture.Sessions.Single();
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        string rows=DatabaseRows(fixture.Database);
        // Source-derived target:U16/mode3 grammar; the identity and TCP frame are synthetic.
        await Send(client,8,[(byte)id,(byte)(id>>8),3],20);
        var view=await ReadExpected(client,0,2,0);
        Check.Equal((byte)3,view.Body[0]);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(view.Body.AsSpan(1)));
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(view.Body.AsSpan(13)));
        Check.Equal(92u,BinaryPrimitives.ReadUInt32LittleEndian(view.Body.AsSpan(23)));
        await Send(client,1715,[..new byte[13],0x78,0x56,0x34,0x12],21);
        var ping=await ReadExpected(client,1,1715,21);
        Check.True(ping.Body.Length>0);
        Check.True(session.Snapshot.Active);
        Check.True(ReferenceEquals(account,session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(rows,DatabaseRows(fixture.Database));
    }

    private static async Task CharacterInspectionSpecialLobby()
    {
        var definition=LocalSpecialChannelRules.Find(73)!;
        await using var f=new InspectionFixture();
        var caller=await f.Add(16,73);var target=await f.Add(38,73);
        foreach(var peer in new[]{caller,target})
        {
            var baseAccount=peer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var c=baseAccount.Selected! with {Level=100,Gameplay=LocalGameplayProfile.Empty with
                {Initialized=true,Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.SetItem(definition.RequiredQuest,1)}}};
            var selected=baseAccount with {Phase=LocalEntryPhase.Selected,Selected=c,Characters=[c]};
            var lobby=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(definition.Town,definition.LobbyArea,500,330,5))
                {SpecialChannelId=definition.Id,SelectionGeneration=3};
            await peer.Session.SubmitAsync(new InspectionSeed(selected,lobby));
        }
        f.Frames[caller.Session].Clear();
        Check.Equal("LocalCharacterInfoProjected",(await f.Request(caller,38)).Outcome);
        var frame=f.Frames[caller.Session].Single();
        Check.Equal((ushort)2,frame.Opcode);Check.Equal((byte)3,frame.Body[0]);
        Check.Equal((ushort)38,BinaryPrimitives.ReadUInt16LittleEndian(frame.Body.AsSpan(13)));
        f.Frames[caller.Session].Clear();
        Check.Equal("LocalCharacterInfoProjected",(await f.Request(caller,16)).Outcome);
        Check.Equal((ushort)16,BinaryPrimitives.ReadUInt16LittleEndian(f.Frames[caller.Session].Single().Body.AsSpan(13)));

        var targetAccount=target.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var targetLobby=target.Session.Snapshot.Get<LocalChannelState>()!;
        await target.Session.SubmitAsync(new InspectionSeed(targetAccount,targetLobby with {PendingPlacement=true}));
        f.Frames[caller.Session].Clear();
        Check.Equal("LocalCharacterInfoUnavailable",(await f.Request(caller,38)).Outcome);
        Check.Equal((ushort)488,f.Frames[caller.Session].Single().Opcode);

        await target.Session.SubmitAsync(new InspectionSeed(targetAccount,targetLobby));
        var callerAccount=caller.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var dungeon=new LocalPartyDungeonCoordinatorTests.DungeonCatalog().Definition with {Id=100002663,ResourceHash=new string('B',64)};
        var readyRun=new LocalDungeonState(callerAccount.OwnerGuid,callerAccount.Epoch,callerAccount.Selected!.Id,LocalDungeonPhase.Ready,-73,[dungeon.Id],dungeon,1)
            {RunId=Guid.NewGuid(),SharedPartyGeneration=Guid.NewGuid(),RequestedDungeon=dungeon.Id,Room=dungeon.Start,
             InitializedRooms=[(dungeon.Start.X,dungeon.Start.Y)]};
        await caller.Session.SubmitAsync(new InspectionState(readyRun));
        Check.Equal("LocalCharacterInfoUnavailable",(await f.Request(caller,38)).Outcome);
        readyRun=readyRun with {BlackPurgatoryEntry=new(readyRun.RunId,readyRun.RunId,readyRun.SharedPartyGeneration,6,
            dungeon.Id,dungeon.MazeIndex,dungeon.ResourceHash,dungeon.ResourceHash,readyRun.Seed,readyRun.ActorFirst,
            dungeon.Start.X,dungeon.Start.Y,dungeon.Start.MapId,[readyRun.CharacterId])};
        await caller.Session.SubmitAsync(new InspectionState(readyRun));
        f.Frames[caller.Session].Clear();
        Check.Equal("LocalCharacterInfoProjected",(await f.Request(caller,38)).Outcome);

        await caller.Session.SubmitAsync(new InspectionState(readyRun with {Phase=LocalDungeonPhase.Loading}));
        f.Frames[caller.Session].Clear();
        Check.Equal("LocalCharacterInfoUnavailable",(await f.Request(caller,38)).Outcome);
        Check.Equal(0,f.Stores.Values.Sum(store=>store.Writes));
    }
}
