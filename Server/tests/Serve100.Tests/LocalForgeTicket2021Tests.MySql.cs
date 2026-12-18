using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalForgeTicket2021Tests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Forge8 ticket real MySQL rollback exact proof native430 publication replay and cold recovery",Storage);}
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"ForgeTicketBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"ForgeTicketBoot"}?ValueTask.FromResult(new CommandEffect("ForgeTicketBoot",new Boot(fixture.Account,fixture.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task Storage()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();await using var f=await EquipmentCraftTests.Seed("forge8",database:database);var catalog=Catalog();
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(TicketTemplate(),2,DateTimeOffset.UtcNow));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==Ticket);var target=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==EquipmentCraftTests.Weapon);
        var request=new LocalEquipmentCraftCommand(430,LocalEquipmentCraftMethod.Forge,0,target.Slot,target.Template.TemplateId,(short)source.Slot,Mode:1);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,request,catalog,Templates,99999);string facts=await f.ReadFactsAsync();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,plan.Assets with {Gold=plan.Assets.Gold+1},catalog,Templates,default);});
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_forge8 BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic forge8 late failure'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,plan.Assets,catalog,Templates,default);});
            Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_forge8");}
        var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,Templates,new FoundationExecutor(),()=>99999);
        await using var session=new GameSession(8,new Bootstrap(f,executor));await f.Reconnect(session.Id);await session.SubmitAsync(new ObserveFrameCommand("ForgeTicketBoot"));
        var bytes=new PacketWriter().U8(0).U16(target.Slot).U32(target.Template.TemplateId).U16(source.Slot).Block([]).U8(1).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,430,430,bytes),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalEquipmentCraftModule.Routes().Single(x=>x.Key.Opcode==430).Value;
        await handler.HandleAsync(packet,context,default);Check.Equal((ushort)430,frames[0].Opcode);Check.Equal(13,frames[0].Body.Length);
        Check.Bytes(LocalEquipmentCraftPackets.ForgedTicket(0,target.Slot,(short)source.Slot,1,0,8),frames[0].Body);
        f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((byte)8,LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==target.InstanceId).Attributes.Forge);Check.Equal(1u,LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==source.InstanceId).Count);
        Check.Equal(0,catalog.QuoteCalls);facts=await f.ReadFactsAsync();frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.Equal(facts,await f.ReadFactsAsync());Check.Bytes(LocalEquipmentCraftPackets.ForgedTicket(0,target.Slot,(short)source.Slot,1,0,8),frames[0].Body);
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal((byte)8,LocalItemRules.All(restored).Single(x=>x.InstanceId==target.InstanceId).Raw119[0x57]);
        Check.Equal(1u,LocalItemRules.All(restored).Single(x=>x.InstanceId==source.InstanceId).Count);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,restored,request,catalog,Templates,0));
    }
}
