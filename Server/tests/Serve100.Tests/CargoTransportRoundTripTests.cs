using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CargoTransportRoundTripTests
{
    private const uint Stone=600001,Equipment=600002;
    private const string SourceText="""
        [name]
        `Synthetic purchased cargo stone`
        [stackable type]
        `[etc]` 0
        [minimum level]
        1
        [usable job]
        `[all]`
        [/usable job]
        [stack limit]
        1000
        [attach type]
        `[account]`
        [action type]
        `[cargo transport stone]` 1
        [/action type]
        [action usable place]
        `[village]`
        [/action usable place]
        [need material]
        490709629 200
        [/need material]
        [daily purchase limit]
        `account` 3
        [explain alpha]
        `Synthetic display text`
        [additional effect ani]
        `Item/Effect/stone.ani`
        """;
    private const string DefinitionText="""
        [stone type]
        1
        [cargo transport stone grade]
        1 100 1
        [/cargo transport stone grade]
        [cargo transport stone rarity weight]
        4 1
        [/cargo transport stone rarity weight]
        [cargo transport stone enable equip type]
        `[coat]`
        [/cargo transport stone enable equip type]
        [/stone type]
        """;
    private const string EquipmentText="[equipment type]\n`[coat]`\n[rarity]\n4\n[minimum level]\n20\n";
    private sealed class Templates:ILocalItemTemplates
    {
        public LocalItemTemplate Target {get;}=new(Equipment,LocalItemKind.Equipment,9,64,14,1,50,20,ushort.MaxValue,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(EquipmentText)))){WornSlotIsNative=true};
        public LocalItemTemplate? Get(uint id)=>id==Equipment?Target:null;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte layer,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte layer)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte layer)=>null;
    }
    private sealed record Boot(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {
        public string Status=>"CargoRoundTripBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,new LocalChannelState(LocalChannelKind.Town)];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CargoRoundTripBoot"}
                ?ValueTask.FromResult(new CommandEffect("CargoRoundTripBoot",new Boot(fixture))):inner.ExecuteAsync(command,context,token);
    }
    internal static async Task Run()
    {
        var templates=new Templates();
        var catalog=LocalCargoTransportCatalog.Parse(new Dictionary<string,string>
            {{"etc/cargotransportstone.etc",DefinitionText},{"stackable/round-trip.stk",SourceText},{"equipment/round-trip.equ",EquipmentText}},
            new Dictionary<string,IReadOnlyDictionary<long,string>>
            {{"stackable",new Dictionary<long,string>{{Stone,"stackable/round-trip.stk"}}},{"equipment",new Dictionary<long,string>{{Equipment,"equipment/round-trip.equ"}}}},templates);
        Check.Equal(2,catalog.Prepare([Stone,Equipment]));
        var source=catalog.Source(Stone)!;Check.True(source is {Village:true,Seria:false,DailyLimit:-1});
        Check.Equal(1u,catalog.Definition(source.StoneType)!.RarityWeights[4]);
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();
        ushort sender=fixture.Account.Selected!.Id;
        fixture.Account=await Select(fixture.EntryStore,fixture.Account,null);
        using(var write=await fixture.EntryStore.PrepareCreateAsync(fixture.Account,"CargoRecv",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {write.Commit();fixture.Account=write.Proposed;}
        ushort receiver=fixture.Account.Characters.Single(row=>row.Id!=sender).Id;
        fixture.Account=await Select(fixture.EntryStore,fixture.Account,sender);
        await fixture.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=2");
        fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
        var grant=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,LocalGiftBoxRules.Grant(source.Template,2,DateTimeOffset.UtcNow),
            LocalGiftBoxRules.Grant(templates.Target,1,DateTimeOffset.UtcNow));
        using(var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,grant,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
        var target=LocalItemRules.All(fixture.Assets).Single(row=>row.Template.TemplateId==Equipment);
        var raw=target.Raw119.ToArray();raw[10]=12;raw[13]=1;raw[87]=5;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),700);
        target=target with {Attributes=target.Attributes with {Binding=1,Reinforcement=12,Forge=5,Enchantment=700},
            Raw119=raw.ToImmutableArray(),Detail=[0,255,1,128,17,0,254]};
        // Existing enhanced equipment is fixture input, preserving acquisition's ordinary-grant contract.
        await using(var db=await fixture.OpenMySqlAsync())
        {
            using var update=db.CreateCommand();update.CommandText="UPDATE local_item_assets SET attributes_json=@attributes,raw119=@raw,detail=@detail WHERE instance_id=@uid";
            update.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(target.Attributes));
            update.Parameters.AddWithValue("@raw",target.Raw119.ToArray());update.Parameters.AddWithValue("@detail",target.Detail.ToArray());
            update.Parameters.AddWithValue("@uid",target.InstanceId.ToString("N"));Check.Equal(1,await update.ExecuteNonQueryAsync());
        }
        fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
        var stone=LocalItemRules.All(fixture.Assets).Single(row=>row.Template.TemplateId==Stone);
        long initialAccountRevision=fixture.Assets.AccountRevision;int initialReceipts=fixture.Assets.Receipts.Count;
        await using(var owner=Owner(fixture,catalog))
        {
            await Reconnect(fixture,owner.Id,sender);await owner.SubmitAsync(new ObserveFrameCommand("CargoRoundTripBoot"));
            var effect=await owner.SubmitAsync(new LocalCargoTransportCommand(610,stone.Slot,target.Slot));
            var outcome=(LocalCargoTransportOutcome)effect.Outcome!;Check.Equal(LocalCargoTransportStatus.Transferred,outcome.Result);
            fixture.Account=outcome.Account;fixture.Assets=outcome.Assets!;
            Check.Equal(1u,outcome.Replay!.Remaining);Check.Equal(initialAccountRevision+1,fixture.Assets.AccountRevision);
            Check.Equal(initialReceipts+1,fixture.Assets.Receipts.Count);
            Same(target,LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==target.InstanceId),12);
            Check.Equal(1u,LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==stone.InstanceId).Count);
            await Position(fixture,target.InstanceId,null,12);
        }
        var cold=await fixture.ColdMySqlStoreAsync();
        var senderCold=await cold.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        Same(target,LocalItemRules.All(await cold.ReadAssetsAsync(senderCold,default)).Single(row=>row.InstanceId==target.InstanceId),12);
        await using(var owner=Owner(fixture,catalog))
        {
            await Reconnect(fixture,owner.Id,receiver);await owner.SubmitAsync(new ObserveFrameCommand("CargoRoundTripBoot"));
            var held=LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==target.InstanceId);Same(target,held,12);
            Check.True(LocalItemRules.All(fixture.Assets).All(row=>row.Location!=0||row.Slot!=9));
            var move=new LocalAssetMove(611,12,held.Slot,held.Template.TemplateId,1,0,9,0,0,uint.MaxValue,0,0);
            var outcome=(LocalAssetsOutcome)(await owner.SubmitAsync(new LocalAssetsMoveCommand(move))).Outcome!;
            Check.Equal(LocalAssetsStatus.Moved,outcome.Result);fixture.Account=outcome.Account;fixture.Assets=outcome.Assets!;
            Same(target,LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==target.InstanceId),0);
            Check.Equal(initialAccountRevision+2,fixture.Assets.AccountRevision);
            await Position(fixture,target.InstanceId,receiver,0);
        }
        cold=await fixture.ColdMySqlStoreAsync();
        var receiverCold=await cold.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        var received=await cold.ReadAssetsAsync(receiverCold,default);
        Same(target,LocalItemRules.All(received).Single(row=>row.InstanceId==target.InstanceId),0);
        Check.True(LocalItemRules.All(received).All(row=>row.Location!=12));
        fixture.Account=await Select(cold,receiverCold,sender);fixture.Assets=await cold.ReadAssetsAsync(fixture.Account,default);
        Check.True(LocalItemRules.All(fixture.Assets).All(row=>row.InstanceId!=target.InstanceId));
        Check.Equal(1u,LocalItemRules.All(fixture.Assets).Single(row=>row.InstanceId==stone.InstanceId).Count);
        Check.Equal(initialReceipts+1,fixture.Assets.Receipts.Count);Check.Equal(initialAccountRevision+2,fixture.Assets.AccountRevision);
    }
    private static GameSession Owner(QuestCinematicTests.Fixture fixture,ILocalCargoTransportCatalog catalog)
        =>new(8,new Bootstrap(fixture,new LocalCargoTransportExecutor(fixture.AssetsStore,catalog,new Towns(),
            new LocalAssetsExecutor(fixture.AssetsStore,new FoundationExecutor()))));
    private static async Task<LocalAccountSnapshot> Select(ILocalEntryStore store,LocalAccountSnapshot account,ushort? id)
    {
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {write.Commit();account=write.Proposed;}
        if(id is null)return account;
        using var selected=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(row=>row.Id==id),Phase=LocalEntryPhase.TownReady},false,default);
        selected.Commit();return selected.Proposed;
    }
    private static async Task Reconnect(QuestCinematicTests.Fixture fixture,Guid owner,ushort selected)
    {
        await fixture.EntryStore.ReleaseOwnerAsync(fixture.Account.OwnerGuid,default);
        using(var login=await fixture.EntryStore.PrepareLoginAsync(owner,default)){login.Commit();fixture.Account=login.Proposed;}
        fixture.Account=await Select(fixture.EntryStore,fixture.Account,selected);fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
    }
    private static void Same(LocalItemAsset original,LocalItemAsset actual,byte location)
    {
        Check.Equal(location,actual.Location);Check.Equal((byte)1,actual.Attributes.Binding);
        Check.True(LocalItemRules.Same(original,actual with {Location=original.Location,Slot=original.Slot}));
    }
    private static async Task Position(QuestCinematicTests.Fixture fixture,Guid uid,ushort? owner,byte location)
    {
        await using var db=await fixture.OpenMySqlAsync();using var read=db.CreateCommand();
        read.CommandText="SELECT character_id,location FROM local_item_assets WHERE instance_id=@uid";read.Parameters.AddWithValue("@uid",uid.ToString("N"));
        await using var rows=await read.ExecuteReaderAsync();Check.True(await rows.ReadAsync());
        if(owner is null)Check.True(rows.IsDBNull(0));else Check.Equal((long)owner.Value,rows.GetInt64(0));
        Check.Equal((long)location,rows.GetInt64(1));Check.True(!await rows.ReadAsync());
    }
}
