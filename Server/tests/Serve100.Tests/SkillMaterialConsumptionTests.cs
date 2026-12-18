using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SkillMaterialConsumptionTests
{
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==3037
            ?new(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('A',64)):null;
    }
    private sealed record Set(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run,
        ImmutableArray<IModuleState> Extra=default):SessionCommand;
    private sealed record SetOutcome(Set Value):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Value.Account,Value.Assets,Value.Run,..Value.Extra.IsDefault?[]:Value.Extra];
    }
    private sealed class Executor:ICommandExecutor
    {
        public ICommandExecutor Inner {get;set;}=new FoundationExecutor();
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Set set?ValueTask.FromResult(new CommandEffect("SyntheticOnly",new SetOutcome(set))):Inner.ExecuteAsync(command,context,token);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Potion and skill material scene refusals preserve ACK and send the specific Chinese notice",SceneRefusalNotices);
        yield return("Skill material captured native18 request and operation2 acknowledgement",Wire);
        yield return("Skill and equipment material 110CN allow trailing states 0..2 and multi-material ACK projection",Client110StatesAndProjection);
        yield return("Skill material passes the owner receipt candidate through the session command",ReceiptCandidate);
        yield return("Skill material allows loaded cinematic combat layers such as100000656 while rejecting unloaded layers",CinematicLayerGates);
    }
    private static async Task SceneRefusalNotices()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);
        await using var f=await QuestCinematicTests.Fixture.Create("scene-refusal-notices",session.Id);
        var probe=new CandidateStore();var account=f.Account;
        var room=new LocalDungeonRoom(1,0,100,[]);
        var dungeon=new LocalDungeonDefinition(10,1,0,1,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(session.Id,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        var recovery=new LocalTownRecovery(session.Id,account.Epoch,account.Selected.Id,Guid.NewGuid()){SelectorOnly=true};
        var settlement=new LocalDungeonSettlementState(session.Id,account.Epoch,account.Selected.Id,run.RunId,402);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        async Task Refusal(IFrameHandler handler,ushort opcode,byte[] body,string message,bool expectNotice=true)
        {
            frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,85,body),TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(packet,context,default);
            Check.Equal(message,result.Detail);
            ushort[] expectedOpcodes = expectNotice ? [opcode,488] : [opcode];
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(expectedOpcodes));
            Check.Bytes(opcode==44?LocalPotionPackets.Rejected(LocalPotionPackets.Read(body)):LocalInventoryDiscardPackets.Rejected(),frames[0].Body);
            if(expectNotice)
                Check.Bytes(LocalServerNoticePackets.Announcement(message),frames[1].Body);
            Check.True(probe.Candidate is null);
            Check.True(LocalItemRules.SameAssets(f.Assets,session.Snapshot.Get<LocalAssetsSnapshot>()!));
        }
        executor.Inner=new LocalPotionExecutor(probe,new PotionTests.Catalog(),new FoundationExecutor());
        var potion=LocalPotionModule.Routes().Single().Value;
        var use=Convert.FromHexString("040000CE3B00003C9E3F1D00000000");
        await session.SubmitAsync(new Set(account,f.Assets,LocalDungeonState.Empty,[recovery]));
        await Refusal(potion,44,use,"正在返回城镇，请等回城完成后再使用药水。");
        await session.SubmitAsync(new Set(account,f.Assets,run,[LocalTownRecovery.Empty,settlement]));
        await Refusal(potion,44,use,"副本已进入结算，当前无法使用药水。");
        executor.Inner=new LocalSkillMaterialConsumeExecutor(probe,new Items());
        var skill=LocalCommerceModule.Routes().Single(r=>r.Key.Opcode==18).Value;
        await Refusal(skill,18,Body(1),"副本已进入结算，本次未扣除技能材料。");
        var skill110=Client110AssetsSkillsModule.Routes([]).Single(r=>r.Key.Opcode==18).Value;
        await Refusal(skill110,18,Body(1),"副本已进入结算，本次未扣除技能材料。",expectNotice:false);
        await session.SubmitAsync(new Set(account,f.Assets,LocalDungeonState.Empty,[recovery,LocalDungeonSettlementState.Empty]));
        await Refusal(skill,18,Body(1),"正在返回城镇，本次未扣除技能材料。");
        await Refusal(skill110,18,Body(1),"正在返回城镇，本次未扣除技能材料。",expectNotice:false);
    }
    private static Task CinematicLayerGates()
    {
        var owner=Guid.NewGuid();
        var character=new LocalCharacter(73,0,"LAYER",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),78,0,0,0,0,1,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=1000}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var layer=new LocalDungeonRoom(2,0,100000656,[new(107002770,135,3)]);
        var baseRoom=new LocalDungeonRoom(2,0,100000485,[new(109010636,135,0)]){CinematicLayer=layer};
        var definition=new LocalDungeonDefinition(100000197,96,0,2,0,baseRoom){Rooms=[baseRoom],ResourceHash=new('B',64)};
        var run=new LocalDungeonState(owner,1,73,LocalDungeonPhase.Ready,182,[100000197],definition)
            {RunId=Guid.NewGuid(),Room=baseRoom,InCinematicLayer=true,InitializedRooms=ImmutableHashSet.Create(((byte)2,(byte)0))};
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRun(account,run));
        var loaded=run with {InitializedLayers=ImmutableHashSet.Create(((byte)2,(byte)0))};
        Check.Equal(layer,LocalSkillMaterialConsumeRules.RequireRun(account,loaded));
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRun(account,loaded with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty,InCinematicLayer=false}));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Skill material native route MySQL debit mission rollback replay rejection and reconnect",()=>Transaction());
        yield return("Skill material native54 shared guard MySQL debit rollback replay and reconnect",()=>Transaction(true));
        yield return("Skill material oversized receipt history reuses session publication across revision rollback generation and reconnect",OversizedReceiptHistory);
    }
    private static byte[] Body(byte count=2)=>Convert.FromHexString($"1000000010001A0A080210EF0218DD1720{count:X2}200001");
    private sealed class CandidateStore:ILocalAssetsStore
    {
        public LocalAssetsSnapshot? Candidate {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)
            =>ReadAssetsAsync(account,null,token);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot? previous,CancellationToken token)
        {Candidate=previous;throw new InvalidDataException("Synthetic stop after observing the real command read boundary");}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("Read interception must precede writes");
    }
    private static async Task ReceiptCandidate()
    {
        var executor=new Executor();await using var session=new GameSession(8,executor);
        await using var f=await QuestCinematicTests.Fixture.Create("skill-receipt-candidate",session.Id);
        var room=new LocalDungeonRoom(0,0,100,[]);
        var dungeon=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var probe=new CandidateStore();executor.Inner=new LocalSkillMaterialConsumeExecutor(probe,new Items());
        // Movement can advance the character revision without changing the persisted receipt generation.
        var previous=f.Assets with {Revision=f.Assets.Revision-1};
        await session.SubmitAsync(new Set(f.Account,previous,run));
        await session.SubmitAsync(new LocalSkillMaterialConsumeCommand(1,0,0,1,[new(2,367,3037,1)]));
        Check.True(ReferenceEquals(previous,probe.Candidate),"A same-owner stale revision must reach storage as the receipt candidate");
    }
    private static Task Wire()
    {
        var request=LocalInventoryDiscardPackets.Read(Body(1));
        Check.Equal(0u,request.List);Check.Equal(0u,request.Context);Check.Equal((byte)1,request.State);
        Check.Equal(new LocalDiscardRow(2,367,3037,1),request.Rows.Single());
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100118021800"),LocalInventoryDiscardPackets.SkillMaterialAccepted(request.Rows));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Accepted(request.Rows));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(1,367,3037,1)]));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,366,3037,1)]));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,367,3037,0)]));
        return Task.CompletedTask;
    }
    private static Task Client110StatesAndProjection()
    {
        foreach(byte state in new byte[]{0,1,2})
        {
            LocalSkillMaterialConsumeRules.RequireRequest(new(1,0,0,state,[new(2,367,3037,1)]){AllowClient110=true});
            LocalEquipmentMaterialConsumeRules.RequireRequest(new(1,0,0,state,[new(3,367,3037,1)]),allowClient110:true);
        }
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRequest(new(1,0,0,0,[new(2,367,3037,1)])));
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRequest(new(1,0,0,2,[new(2,367,3037,1)])));
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRequest(new(1,0,0,3,[new(2,367,3037,1)]){AllowClient110=true}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentMaterialConsumeRules.RequireRequest(new(1,0,0,2,[new(3,367,3037,1)]),allowClient110:false));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentMaterialConsumeRules.RequireRequest(new(1,0,0,3,[new(3,367,3037,1)]),allowClient110:true));
        var coloredAck=LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,363,3033,2),new(2,367,3037,1)],allowClient110Materials:true);
        Check.True(coloredAck.Length>5 && coloredAck[0]==1);
        var bagAck=LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,121,10001,3)],allowClient110Materials:true);
        Check.True(bagAck.Length>5 && bagAck[0]==1);
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,363,3033,2)],allowClient110Materials:false));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,363,3033,2),new(2,363,3033,1)],allowClient110Materials:true));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(1,363,3033,2)],allowClient110Materials:true));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([new(2,363,0,2)],allowClient110Materials:true));
        Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.SkillMaterialAccepted([],allowClient110Materials:true));
        return Task.CompletedTask;
    }
    private static async Task Transaction(bool sharedRaid=false)
    {
        var executor=new Executor();await using var session=new GameSession(16,executor);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(session.Id);
        var store=(MySqlStateStore)f.AssetsStore;var items=new Items();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(3037)!,5,new(0,0))],new());
        using(var write=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((ushort)367,LocalItemRules.All(f.Assets).Single().Slot);
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,5,200,15,"colorless skill",3037))};
        store.BindBattlePassDefinition(definition,()=>now);
        var refresh=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now);
        using(var write=await store.PrepareBattlePassMissionAsync(f.Account,f.Assets,refresh,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,100,[new(200,20,3)]);
        var dungeon=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        executor.Inner=new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),items,new FoundationExecutor());
        ImmutableArray<IModuleState> extra=[];
        if(sharedRaid)
        {
            using(var selected=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default))
            {selected.Commit();f.Account=selected.Proposed;}
            Guid generation=Guid.NewGuid(),challenge=Guid.NewGuid();
            run=run with {Gate=154,SharedPartyGeneration=generation,EvildomWarProof=new(challenge,generation,
                f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,1,run.RunId,2,dungeon.ResourceHash)};
            extra=[new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(67,2,468,208,0))
                {SpecialChannelId=54,SelectionGeneration=1},new LocalEvildomWarMemberState(challenge,generation,
                    f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,1)];
            executor.Inner=new LocalPartyDungeonGuardExecutor(executor.Inner);
        }
        await session.SubmitAsync(new Set(f.Account,f.Assets,run,extra));
        var handler=LocalCommerceModule.Routes().Single(r=>r.Key.Opcode==18).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        async Task Send(byte[] body,ushort seq)
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,18,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        }
        int Progress()=>f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress;
        var before=f.Assets;string facts=await f.ReadFactsAsync();
        var planned=LocalSkillMaterialConsumeRules.Plan(f.Account,before,new(89,0,0,1,[new(2,367,3037,2)]),run,items);
        using(var generic=await store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,planned.Assets,default))
        {Check.Equal(0,generic.ProposedAccount.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);}
        try
        {
            using var forged=await store.PrepareSkillMaterialConsumeAsync(f.Account,before,planned with {Assets=planned.Assets with {Cera=planned.Assets.Cera+1}},items,default);
            throw new InvalidOperationException("Forged skill wallet accepted");
        }
        catch(InvalidDataException){ }
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRun(f.Account,run with {Phase=LocalDungeonPhase.Loading}));
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRun(f.Account,run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty}));
        var dead=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Progression=f.Account.Selected.Gameplay.Progression with {Hp=0}}}};
        Check.Throws<InvalidDataException>(()=>LocalSkillMaterialConsumeRules.RequireRun(dead,run));
        Check.Equal(room,LocalSkillMaterialConsumeRules.RequireRun(f.Account,run with {DungeonCleared=true}));
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_skill_material BEFORE UPDATE ON local_account_battle_pass FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='skill material rollback'
            """);
        try
        {
            await Send(Body(),90);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames.Single().Body);
            Check.Equal(facts,await f.ReadFactsAsync());
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(f.Account,default)));Check.Equal(0,Progress());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_skill_material");}
        await Send(Body(),91);
        Check.Bytes(Convert.FromHexString("010D0000000800120708EF02100218021800"),frames[0].Body);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{18,13}));
        Check.Equal(3u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(1,Progress());
        var accepted=f.Assets;await Send(Body(),91);Check.True(LocalItemRules.SameAssets(accepted,f.Assets));Check.Equal(1,Progress());
        foreach(var invalid in new[]{Body(9),Body(0),Body()[..^1].Append((byte)0).ToArray(),
            Convert.FromHexString("1000000010021A0A080210EF0218DD172002200001"),
            Convert.FromHexString("1000000010001A0A080210EE0218DD172002200001")})
        {await Send(invalid,92);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames.Single().Body);Check.True(LocalItemRules.SameAssets(accepted,f.Assets));}
        await session.SubmitAsync(new Set(f.Account,f.Assets,run with {Phase=LocalDungeonPhase.Idle}));
        await Send(Body(),93);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames.Single().Body);
        var layer=new LocalDungeonRoom(0,0,100000656,[new(201,20,3)]);
        var layeredDungeon=dungeon with {Start=room with {CinematicLayer=layer},Rooms=[room with {CinematicLayer=layer}]};
        var layeredRun=run with {Definition=layeredDungeon,Room=layeredDungeon.Start,InCinematicLayer=true};
        await session.SubmitAsync(new Set(f.Account,f.Assets,layeredRun));
        await Send(Body(1),93);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames.Single().Body);
        await session.SubmitAsync(new Set(f.Account,f.Assets,layeredRun with {InitializedLayers=ImmutableHashSet.Create(((byte)0,(byte)0))},
            [..extra,new LocalDungeonSettlementState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,run.RunId,402)]));
        await Send(Body(1),93);Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{18,488}));
        Check.Bytes(LocalInventoryDiscardPackets.Rejected(),frames[0].Body);Check.True(LocalItemRules.SameAssets(accepted,f.Assets));
        await session.SubmitAsync(new Set(f.Account,f.Assets,layeredRun with {InitializedLayers=ImmutableHashSet.Create(((byte)0,(byte)0))},
            [..extra,LocalDungeonSettlementState.Empty]));
        await Send(Body(1),93);Check.Equal(2u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(2,Progress());
        await session.SubmitAsync(new Set(f.Account,f.Assets,run));
        await Send(Body(2),94);Check.Equal(0,LocalItemRules.All(f.Assets).Length);Check.Equal(3,Progress());
        var empty=f.Assets;await Send(Body(2),94);Check.True(LocalItemRules.SameAssets(empty,f.Assets));Check.Equal(3,Progress());
        Check.Equal(before.Gold,f.Assets.Gold);Check.Equal(before.Cera,f.Assets.Cera);
        var old=f.Account;var oldSnapshot=session.Snapshot;
        await f.Reconnect(Guid.NewGuid());Check.Equal(0,LocalItemRules.All(f.Assets).Length);Check.Equal(3,Progress());
        var stale=await executor.Inner.ExecuteAsync(new LocalSkillMaterialConsumeCommand(95,0,0,1,[new(2,367,3037,1)]),
            new(old.OwnerGuid,oldSnapshot),default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
    }
}
