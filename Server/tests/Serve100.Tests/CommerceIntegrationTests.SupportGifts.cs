using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task SupportGiftsTcp()
    {
        string folder=Path.Combine(Program.Work,"support-gifts-tcp");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var catalog=SupportGiftTests.Catalog();var items=new SupportGiftTests.Items();
        var seedStore=(await path.OpenStoreAsync());LocalAccountSnapshot seedAccount;
        using(var login=await seedStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seedAccount=login.Proposed;}
        using(var select=await seedStore.PrepareSaveAsync(seedAccount,seedAccount with {Selected=seedAccount.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();seedAccount=select.Proposed;}
        var seedBefore=await seedStore.ReadAssetsAsync(seedAccount,default);
        var acquiredAt=DateTimeOffset.UtcNow;
        var grants=new[]{SupportGiftTests.Box,SupportGiftTests.OtherBox}.Select(id=>LocalGiftBoxRules.Grant(items.Get(id)!,1,acquiredAt)).ToImmutableArray();
        var seeded=LocalAssetMutations.PlanChange(seedAccount,seedBefore,[],grants,new());
        using(var write=await seedStore.PrepareGameplayChangeAsync(seedAccount,seedBefore,seedAccount.Selected!,seeded,default))
        {write.Commit();seedAccount=write.ProposedAccount;}
        using(var exit=await seedStore.PrepareSaveAsync(seedAccount,seedAccount with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        await using var f=await Fixture.Create(folder,path,commerce:catalog,items:items);
        LocalAssetsSnapshot saved;
        using(var socket=await f.Open())
        {
            await Enter(socket);
            foreach(uint boxId in new[]{SupportGiftTests.Box,SupportGiftTests.OtherBox})
            {
                var before=await f.Store.ReadAssetsAsync(f.Account,default);
                var source=before.Items.Single(r=>r.Template.TemplateId==boxId);
                byte[] body=new byte[3];BinaryPrimitives.WriteUInt16LittleEndian(body,source.Slot);
                var definition=catalog.FindGiftBox(boxId)!;
                Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(f.Account,before with {Items=before.Items.Select(r=>r.InstanceId==source.InstanceId?r with {Attributes=r.Attributes with {Locked=true}}:r).ToImmutableArray()},source.Slot,[],definition,SupportGiftTests.Now));
                Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(f.Account,before,source.Slot,[],definition,DateTimeOffset.FromUnixTimeSeconds(source.Attributes.ExpiresAt!.Value)));
                Sql(path,"CREATE TRIGGER reject_support_reward BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='support rollback'");
                await Send(socket,510,body,900);await GiftRefused(socket,510,900,"礼盒开启结果保存失败，请稍后重试。");await CashCartBarrier(socket,901);
                Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
                Sql(path,"DROP TRIGGER reject_support_reward");
                await Send(socket,510,body,902);Check.Bytes(new PacketWriter().U8(1).U16(source.Slot).Bytes(),(await Expected(socket,1,510,902)).Body);
                await Expected(socket,0,13,902);await CashCartBarrier(socket,903);
                saved=await f.Store.ReadAssetsAsync(f.Account,default);
                Check.True(saved.Items.All(r=>r.InstanceId!=source.InstanceId));Check.Equal(before.Cera,saved.Cera);Check.Equal(before.Gold,saved.Gold);
                var rewards=definition.Categories.Single().Rewards;
                foreach(var reward in rewards)
                {var row=saved.Items.Single(r=>r.Template.TemplateId==reward.TemplateId);Check.Equal(reward.Count,row.Count);Check.Equal(SupportGiftTests.Expiry,row.Attributes.ExpiresAt!.Value);Check.True(LocalItemRules.OrdinaryNew(row));}
                foreach(var unchanged in before.Items.Where(r=>r.InstanceId!=source.InstanceId))
                    Check.True(LocalItemRules.Same(unchanged,saved.Items.Single(r=>r.InstanceId==unchanged.InstanceId)));
                await Send(socket,510,body,902);await Expected(socket,1,510,902);await Expected(socket,0,13,902);await CashCartBarrier(socket,904);
                Check.True(LocalItemRules.SameAssets(saved,await f.Store.ReadAssetsAsync(f.Account,default)));
            }
            saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(6,saved.Items.Length);
        }
        using var reconnected=await f.Open();await Enter(reconnected);
        var restored=await f.Store.ReadAssetsAsync(f.Account,default);
        foreach(var row in saved.Items)Check.True(LocalItemRules.Same(row,restored.Items.Single(r=>r.InstanceId==row.InstanceId)));
    }
}
