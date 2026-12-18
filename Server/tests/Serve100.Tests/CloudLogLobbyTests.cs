using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CloudLogLobbyTests
{
    internal static async Task<LocalChannelState> Enter(QuestCinematicTests.Fixture f)
    {
        var definition=LocalSpecialChannelRules.Find(69)!;
        var character=f.Account.Selected!;
        await f.Save(character with {Level=100,Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Cleared=character.Gameplay.Quests.Cleared.SetItem(definition.RequiredQuest,1)}}});
        using var selected=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default);
        selected.Commit();f.Account=selected.Proposed;
        return new(LocalChannelKind.SpecialLobby,true,new(definition.Town,definition.LobbyArea,500,330,5))
            {SpecialChannelId=69,SelectionGeneration=7};
    }
    internal static CommandContext Context(QuestCinematicTests.Fixture f,LocalChannelState channel,params IModuleState[] extra)
        =>new(f.Account.OwnerGuid,new(true,0,null,new IModuleState[]{f.Account,f.Assets,channel}.Concat(extra).ToImmutableDictionary(s=>s.GetType())));
    internal static async Task Verify(QuestCinematicTests.Fixture f,LocalTownPoint saved)
    {
        var cold=await f.ColdMySqlStoreAsync();
        var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,restored.Phase);Check.Equal(saved,LocalTownRules.Point(restored.Selected!));
        Check.True(LocalAssetsRules.SameAccountFacts(f.Account,restored));
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(restored,default)));
    }
}

internal static partial class RuneReconfigurationTests
{
    private static async Task LobbyReroll()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var character=f.Account.Selected!;
        var template=new LocalSpecialTemplate(400400019,LocalSpecialItemKind.RuneTotem,34,0,1,1,Hash){Rune=new(0,1,3,2,9)};
        var grant=LocalGiftSpecialRewards.Create(new(template,ImmutableDictionary<byte,ushort>.Empty,0,0,0),0,
            DateTimeOffset.UtcNow,123456,new(template.TemplateId,1,2,3));
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[grant]);
        var source=LocalRuneReconfigurationCatalog.ParseSource(10317421,Resource,Hash);
        var inventory=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(source,2,DateTimeOffset.UtcNow));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,
            character with {Gameplay=profile with {Progression=profile.Progression with {GrowType=1}}},inventory,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        var channel=await CloudLogLobbyTests.Enter(f);var saved=LocalTownRules.Point(f.Account.Selected!);
        var target=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();var material=f.Assets.Items.Single();
        var request=new LocalTalismanRerollCommand(1,material.Slot,target.Slot,target.Template.TemplateId);
        var executor=new LocalRuneReconfigurationExecutor(f.AssetsStore,new Catalog(source),new FoundationExecutor());
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},channel with {Position=new(38,1,500,330,5)}})
        {
            var rejected=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,invalid),default);
            Check.Equal(LocalRuneReconfigurationStatus.Rejected,((LocalRuneReconfigurationOutcome)rejected.Outcome!).Result);
        }
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,LocalDungeonPhase.Loading,246,[],null,0);
        Check.True((await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,channel,run),default)).Prepared is null);
        var attempt=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,channel),default);
        Check.True(attempt.Prepared is not null,$"Ready lobby reroll was rejected: {(attempt.Outcome as LocalRuneReconfigurationOutcome)?.Reason}");
        attempt.Prepared!.Dispose();await CloudLogLobbyTests.Verify(f,saved);
        var effect=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,channel),default);
        using var prepared=effect.Prepared!;var committed=prepared.Commit()??prepared.Success;
        var result=(LocalRuneReconfigurationOutcome)committed.Outcome!;
        Check.Equal(LocalRuneReconfigurationStatus.Used,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        Check.Equal(1u,f.Assets.Items.Single().Count);
        var changed=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(target.InstanceId,changed.InstanceId);Check.Equal(target.Template,changed.Template);
        Check.Equal(changed.Rune!.First,changed.Core153[114]);Check.Equal(changed.Rune.Second,changed.Core153[115]);Check.Equal(changed.Rune.Third,changed.Core153[116]);
        var moved=channel with {Position=channel.Position! with {X=700,Y=340,Direction=3}};
        var replay=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,moved,result.Replay!),default);
        Check.Equal(LocalRuneReconfigurationStatus.Replay,((LocalRuneReconfigurationOutcome)replay.Outcome!).Result);
        var nextVisit=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,channel with {SelectionGeneration=8},result.Replay!),default);
        Check.True(nextVisit.Prepared is not null,"A new lobby visit reused the previous scene replay");nextVisit.Prepared!.Dispose();
        await CloudLogLobbyTests.Verify(f,saved);
    }
}

internal static partial class MythologyTransformTests
{
    internal static async Task LobbyHostPrepare()
    {
        await using var db=await MySqlTestDatabase.CreateAsync();
        await using var f=await EquipmentCraftTests.Seed("lobby-mythology-host",database:db);
        var catalog=new Catalog();var myth=new LocalMythologyState(catalog.Get(Input)!.MythologyHash!,3,1,2,3);
        var added=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new(catalog.Get(Input)!,1,new(4567,50){Mythology=myth},LocalMythologyRules.Raw(myth)),new(catalog.Get(Voucher)!,2,new(0,0)));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,added,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        LocalChannelState? channel=null;
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,catalog,new FoundationExecutor(),()=>0),()=>channel));
        await f.Reconnect(owner.Id);channel=await CloudLogLobbyTests.Enter(f);
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var target=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==Input);
        var source=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==Voucher);
        uint[] preparedIds=[];
        var handler=LocalEquipmentCraftModule.Routes(ids=>preparedIds=ids.ToArray()).Single(r=>r.Key.Opcode==1908).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var body=new PacketWriter(9).U8(0).U16(target.Slot).U32(Input).U16(source.Slot).Bytes();
        await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1908,11,false,body,[]),context,default);
        Check.True(preparedIds.Contains(Input)&&preparedIds.Contains(Voucher),"Selected lobby skipped owned equipment/source preparation");
        Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,13),(1,1908)}));
        Check.Bytes(LocalMythologyTransformPackets.Succeeded(target.Slot),frames[1].Body);
    }
    internal static async Task LobbyTransform()
    {
        await using var db=await MySqlTestDatabase.CreateAsync();
        await using var f=await EquipmentCraftTests.Seed("lobby-mythology",database:db);
        var catalog=new Catalog();var myth=new LocalMythologyState(catalog.Get(Input)!.MythologyHash!,3,1,2,3);
        var added=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new(catalog.Get(Input)!,1,new(4567,50){Mythology=myth},LocalMythologyRules.Raw(myth)),new(catalog.Get(Voucher)!,2,new(0,0)));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,added,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        var channel=await CloudLogLobbyTests.Enter(f);var saved=LocalTownRules.Point(f.Account.Selected!);
        var target=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==Input);
        var voucher=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==Voucher);
        var request=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.MythologyTransform,0,target.Slot,Input,SourceSlot:voucher.Slot);
        var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,catalog,new FoundationExecutor(),()=>0);
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},channel with {Position=new(38,1,500,330,5)}})
            Check.True((await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,invalid),default)).Prepared is null);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Loading,246,[],null,0);
        Check.True((await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,channel,run),default)).Prepared is null);
        var attempt=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,channel),default);
        Check.True(attempt.Prepared is not null,$"Ready lobby transformation was rejected: {(attempt.Outcome as LocalEquipmentCraftOutcome)?.Reason}");
        attempt.Prepared!.Dispose();await CloudLogLobbyTests.Verify(f,saved);
        var effect=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,channel),default);
        using var prepared=effect.Prepared!;var committed=prepared.Commit()??prepared.Success;
        var result=(LocalEquipmentCraftOutcome)committed.Outcome!;
        Check.True(result.Apply);f.Account=result.Account;f.Assets=result.Assets!;
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(r=>r.InstanceId==voucher.InstanceId).Count);
        Check.Equal(Output,LocalItemRules.All(f.Assets).Single(r=>r.InstanceId==target.InstanceId).Template.TemplateId);
        var moved=channel with {Position=channel.Position! with {X=700,Y=340,Direction=3}};
        var replay=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,moved,result.Replay!),default);
        Check.True(((LocalEquipmentCraftOutcome)replay.Outcome!).Replayed);
        var nextVisit=await executor.ExecuteAsync(request,CloudLogLobbyTests.Context(f,channel with {SelectionGeneration=8},result.Replay!),default);
        Check.True(!((LocalEquipmentCraftOutcome)nextVisit.Outcome!).Replayed);
        await CloudLogLobbyTests.Verify(f,saved);
    }
}
