using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GuardianGemAcquisitionTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Actual guardian gift SQL and Host160 atomically open replay cold-restore receipts UID cores and both inventory38 partitions",ActualStorage);
    }
    private sealed record Seed(LocalSocialParticipant Participant):SessionCommand;
    private sealed class Executor:ICommandExecutor
    {
        internal ICommandExecutor? Commerce;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("GuardianGiftSeed",new LocalSocialOutcome("Seeded",
                [seed.Participant.Account,seed.Participant.Assets!,new LocalChannelState(LocalChannelKind.Town,true)])))
                :Commerce!.ExecuteAsync(command,context,token);
    }
    private static async Task ActualStorage()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);var templates=new LocalPvfItemTemplates(resources);
        catalog.PrepareGiftBoxes([GiftId],templates);templates.Prepare(catalog.GiftTemplateIds.Append(GiftId));
        var gift=catalog.FindGiftBox(GiftId)!;var executor=new Executor();await using var session=new GameSession(16,executor);
        await using var f=await LocalGuildGrowthMySqlTests.Fixture.Create(token,owner:session.Id);
        var legacy=new LocalItemTemplate(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
            {WeaponQualification=LocalWeaponQualification.None};
        var grants=new[]{LocalGiftBoxRules.Grant(gift.Template,2,Now),LocalGiftBoxRules.Grant(MedalDropTests.Template,1,Now),LocalGiftBoxRules.Grant(legacy,1,Now)};
        var seeded=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grants);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,token))
        {write.Commit();f.Participant=new(write.ProposedAccount,write.ProposedAssets);}
        var source=f.Assets.Items.Single(row=>row.Template.TemplateId==GiftId);
        var medal=f.Assets.Items.Single(row=>LocalMedalInventory.IsMedal(row.Template));
        var old=f.Assets.Items.Single(row=>row.Template==legacy);
        Check.Equal(1L,await f.Count("SELECT COUNT(*) FROM local_item_assets WHERE instance_id='"+old.InstanceId.ToString("N")+"' AND JSON_CONTAINS_PATH(CONVERT(template_json USING utf8mb4),'one','$.GuardianGem')=0"));
        executor.Commerce=new LocalCommerceExecutor(f.Store,catalog,templates,new FoundationExecutor(),clock:()=>Now);
        await session.SubmitAsync(new Seed(f.Participant),token);
        var frames=new List<WirePacket>();var context=LocalGuildGrowthHostTests.Context(session,frames);
        var handler=LocalCommerceModule.Routes().Single(row=>row.Key.Opcode==160).Value;
        byte[] body=new PacketWriter().U16(source.Slot).U32(2).U8(0).U8(0).Bytes();var packet=LocalGuildGrowthHostTests.Packet(160,70,body);
        string initial=await f.Facts();
        await f.Sql("CREATE TRIGGER guardian_gift_fail BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF JSON_EXTRACT(CONVERT(NEW.template_json USING utf8mb4),'$.GuardianGem')=true THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='guardian gift rollback'; END IF; END");
        try
        {
            await handler.HandleAsync(packet,context,token);
            Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{160,LocalServerNoticePackets.Opcode}));
            Check.Bytes(LocalCommercePackets.Rejected(0),frames[0].Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("礼盒开启结果保存失败，请稍后重试。"),frames[1].Body);
            Sync();Check.Equal(initial,await f.Facts());
        }
        finally{await f.Sql("DROP TRIGGER guardian_gift_fail");}
        frames.Clear();await handler.HandleAsync(packet,context,token);Sync();
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{160,13,13}));
        Check.Equal((byte)1,frames[0].Body[0]);Check.Equal((byte)0,frames[1].Body[0]);Check.Equal((byte)38,frames[2].Body[0]);
        var gems=f.Assets.Items.Where(row=>row.Template.GuardianGem).OrderBy(row=>row.Slot).ToArray();
        Check.True(gems.Length is 1 or 2);Check.Equal(2u,gems.Aggregate(0u,(sum,row)=>sum+row.Count));
        Check.True(gems.All(row=>row.Location==38&&row.Slot is >=56 and <=111&&row.InstanceId!=Guid.Empty&&LocalItemRules.OrdinaryNew(row)));
        Check.True(!f.Assets.Items.Any(row=>row.InstanceId==source.InstanceId));
        Check.True(LocalItemRules.Same(medal,f.Assets.Items.Single(row=>row.InstanceId==medal.InstanceId)));
        Check.True(LocalItemRules.Same(old,f.Assets.Items.Single(row=>row.InstanceId==old.InstanceId)));
        var receipt=f.Assets.Receipts.Values.Single(row=>row.Key.StartsWith("gift-batch:v1:",StringComparison.Ordinal));
        Check.True(receipt.Grants.All(grant=>gems.Any(row=>row.InstanceId==grant.InstanceId&&row.Template.TemplateId==grant.TemplateId)));
        Check.Equal(2u,receipt.Grants.Aggregate(0u,(sum,row)=>sum+row.Granted));
        string committed=await f.Facts();frames.Clear();await handler.HandleAsync(packet,context,token);Sync();
        Check.Equal(committed,await f.Facts());Check.Equal((byte)1,frames[0].Body[0]);
        foreach(string mutation in new[]{"slot=55","slot=112","`count`=1001",
            "template_json=JSON_SET(CONVERT(template_json USING utf8mb4),'$.GuardianGem',false)"})
            await Check.ThrowsAsync<MySqlException>(()=>f.Sql("UPDATE local_item_assets SET "+mutation+" WHERE instance_id='"+gems[0].InstanceId.ToString("N")+"'"));
        await Check.ThrowsAsync<MySqlException>(()=>f.Sql("UPDATE local_item_assets SET slot=110 WHERE instance_id='"+medal.InstanceId.ToString("N")+"'"));
        Check.Equal(committed,await f.Facts());
        await f.Database.Factory.ClearPoolAsync();var cold=new MySqlStateStore(f.Lease);
        var restored=await cold.ReadAssetsAsync(f.Account,token);
        Check.True(LocalItemRules.SameAssets(f.Assets,restored));
        Check.Equal(receipt.Result,restored.Receipts[receipt.Key].Result);
        Check.True(restored.Receipts[receipt.Key].Grants.SequenceEqual(receipt.Grants));
        Check.True(LocalItemRules.Same(old,restored.Items.Single(row=>row.InstanceId==old.InstanceId)));
        var gem=gems[0];ushort cargoSlot=Enumerable.Range(0,restored.PersonalCargoCapacity).Select(n=>(ushort)n)
            .First(slot=>restored.Items.All(row=>row.Location!=2||row.Slot!=slot));
        var move=new LocalAssetMove(71,38,gem.Slot,gem.Template.TemplateId,gem.Count,2,cargoSlot,0,0,uint.MaxValue,0,0);
        var moved=LocalAssetsRules.PlanContainerMove(f.Account,restored,move).Next;
        using(var write=await cold.PrepareAssetsAsync(f.Account,restored,moved,token))
        {write.Commit();f.Participant=new(write.ProposedAccount,write.ProposedAssets);}
        await f.Database.Factory.ClearPoolAsync();var transferred=await new MySqlStateStore(f.Lease).ReadAssetsAsync(f.Account,token);
        Check.True(LocalItemRules.Same(gem with{Location=2,Slot=cargoSlot},transferred.Items.Single(row=>row.InstanceId==gem.InstanceId)));
        Check.True(LocalItemRules.Same(medal,transferred.Items.Single(row=>row.InstanceId==medal.InstanceId)));
        void Sync()=>f.Participant=new(session.Snapshot.Get<LocalAccountSnapshot>()!,session.Snapshot.Get<LocalAssetsSnapshot>()!);
    }
}
