using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FiniteTradeAccountTransferTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Actual exhausted account-bound trade item survives MySQL cargo character switches mail rollback claim and cold login",RoundTrip);
    }

    private static async Task RoundTrip()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare([490708011,490708579]);
        var policy=new LocalPlayerMailPolicy(resources,templates);policy.Prepare([490708011,490708579]);
        var template=policy.TradeTemplate(490708011)!;
        Check.True(template.TradePolicy is {Limit:1,AccountAfterTrade:true});
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();
        var store=(MySqlStateStore)fixture.AssetsStore;store.BindAssetCarryPolicy(policy);
        await fixture.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=8");
        fixture.Assets=await store.ReadAssetsAsync(fixture.Account,default);
        var next=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,LocalGiftBoxRules.Grant(template,2,DateTimeOffset.UtcNow)) with {Gold=10000};
        using(var write=await store.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,next,default))
        {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
        var source=fixture.Assets.Items.Single(row=>row.Template.TemplateId==490708011);
        // Explicit persisted post-trade fixture. The TCP trade test also calls the helper with its actually settled UID.
        var completed=LocalItemTradeRules.AdvanceTransfer(source);
        await using(var db=await fixture.OpenMySqlAsync())
        {
            using var update=db.CreateCommand();update.CommandText="UPDATE local_item_assets SET attributes_json=@attributes WHERE instance_id=@uid";
            update.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(completed.Attributes));
            update.Parameters.AddWithValue("@uid",source.InstanceId.ToString("N"));Check.Equal(1,await update.ExecuteNonQueryAsync());
        }
        await VerifyAfterTradeAsync(store,fixture.ColdMySqlStoreAsync,fixture.Account,source.InstanceId,policy,default,fixture.ExecuteMySqlAsync);
    }

    internal static Task VerifyAfterTradeAsync(MySqlStateStore store,Func<MySqlStateStore> coldStore,
        LocalAccountSnapshot durableAccount,Guid uid,ILocalPlayerMailPolicy policy,CancellationToken token)
        =>VerifyAfterTradeAsync(store,()=>Task.FromResult(coldStore()),durableAccount,uid,policy,token);

    internal static async Task VerifyAfterTradeAsync(MySqlStateStore store,Func<Task<MySqlStateStore>> coldStore,
        LocalAccountSnapshot durableAccount,Guid uid,ILocalPlayerMailPolicy policy,CancellationToken token,
        Func<string,Task>? sql=null)
    {
        var account=durableAccount;ushort first=account.Selected!.Id;
        store.BindAssetCarryPolicy(policy);
        LocalAssetsSnapshot assets=null!;
        await Reconnect(first);
        var original=LocalItemRules.All(assets).Single(row=>row.InstanceId==uid);
        Check.True(original.Attributes.TradeState is {Completed:1,Limit:1,AccountAfterTrade:true});
        Check.True(assets.AccountCargoCapacity>0);
        await Reconnect(first);Same(Find(),0);
        account=await Select(store,account,null,token);
        using(var create=await store.PrepareCreateAsync(account,"FiniteRecv",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,token))
        {create.Commit();account=create.Proposed;}
        ushort second=account.Characters.Single(row=>row.Name=="FiniteRecv").Id;
        account=await Select(store,account,first,token);assets=await store.ReadAssetsAsync(account,token);
        await Move(12);Same(Find(),12);
        await Reconnect(second);Same(Find(),12);
        await Move(0);Same(Find(),0);
        await Reconnect(first);Check.True(LocalItemRules.All(assets).All(row=>row.InstanceId!=uid));
        await Reconnect(second);Same(Find(),0);
        // The new sibling needs ordinary mail level/postage; this does not alter the carried instance.
        using(var funding=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=5},assets with {Gold=10000},token))
        {funding.Commit();account=funding.ProposedAccount;assets=funding.ProposedAssets;}
        Check.True(LocalItemRules.Stack(Find(),Find() with {InstanceId=Guid.NewGuid()}));
        Check.True(!LocalItemRules.Stack(Find(),Find() with {Attributes=Find().Attributes with
            {TradeState=Find().Attributes.TradeState! with {Completed=0}}}));
        if(original.Count>1)
        {
            // Partial mail gets a new UID, then a return mail merges into the
            // original stack. Both legs must retain the completed trade state.
            var part=await SendPart(first,uid,1);
            Check.True(part.Asset.InstanceId!=Guid.Empty && part.Asset.InstanceId!=uid);
            Check.Equal(original.Count-1,Find().Count);Payload(Find());Payload(part.Asset);
            await Reconnect(first);await ClaimPart(part.ClaimId);
            var split=LocalItemRules.All(assets).Single(item=>item.InstanceId==part.Asset.InstanceId);
            Check.Equal(1u,split.Count);Payload(split);
            await Reconnect(first);Payload(LocalItemRules.All(assets).Single(item=>item.InstanceId==part.Asset.InstanceId));
            using(var postage=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=5},assets with {Gold=10000},token))
            {postage.Commit();account=postage.ProposedAccount;assets=postage.ProposedAssets;}
            var returned=await SendPart(second,part.Asset.InstanceId,1);
            Check.Equal(part.Asset.InstanceId,returned.Asset.InstanceId);Payload(returned.Asset);
            await Reconnect(second);await ClaimPart(returned.ClaimId);
            Check.True(LocalItemRules.All(assets).All(item=>item.InstanceId!=part.Asset.InstanceId));
            Same(Find(),0);await Reconnect(second);Same(Find(),0);
        }
        var row=Find();var send=new LocalPlayerMailSendCommand(41,account.Characters.Single(c=>c.Id==first).Name,0,
            [new(0,row.Slot,row.Template.TemplateId,row.Count)],"finite account transfer");
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var foreign=account with {Account="cloud:987654"};
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.PlanToRecipient(account,assets,foreign,first,send,policy,now,Guid.NewGuid()));
        foreach(var invalid in new[]{row with {Attributes=row.Attributes with {TradeState=null}},
            row with {Attributes=row.Attributes with {TradeState=row.Attributes.TradeState! with {Completed=0}}}})
        {
            var input=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(item=>item.InstanceId==uid?invalid:item));
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,input,send,policy,now,Guid.NewGuid()));
        }
        if(row.Template.ResourceExpiration is {} fixedEnd)
        {
            var input=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(item=>item.InstanceId==uid?Deadline(row,fixedEnd+86400):item));
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,input,send,policy,now,Guid.NewGuid()));
        }
        if(policy.TradeTemplate(490708579) is {} timed)
        {
            Check.Equal(30u*86400,timed.RelativeLifetimeSeconds);
            var grant=LocalGiftBoxRules.Grant(timed,1,DateTimeOffset.FromUnixTimeSeconds(now));
            var coupon=new LocalItemAsset(row.InstanceId,timed,1,0,row.Slot,
                grant.Attributes with {TradeState=grant.Attributes.TradeState! with {Completed=1}},grant.Raw119,grant.Detail.IsDefault?[]:grant.Detail);
            var excessive=Deadline(coupon,now+31L*86400);
            var input=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(item=>item.InstanceId==uid?excessive:item));
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,input,
                send with {Attachments=[new(0,excessive.Slot,timed.TemplateId,1)]},policy,now,Guid.NewGuid()));
        }
        string before=await Facts();
        var plan=LocalPlayerMailRules.Plan(account,assets,send,policy,now,Guid.NewGuid());
        using(var abandoned=await store.PreparePlayerMailAsync(account,assets,plan,token)) { }
        Check.Equal(before,await Facts());
        if(sql is not null)
        {
            await sql("CREATE TRIGGER finite_mail_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='finite mail rollback'");
            try
            {
                await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
                {using var failed=await store.PreparePlayerMailAsync(account,assets,plan,token);failed.Commit();});
                Check.Equal(before,await Facts());
            }
            finally{await sql("DROP TRIGGER finite_mail_failure");}
        }
        using(var sent=await store.PreparePlayerMailAsync(account,assets,plan,token))
        {sent.Commit();account=sent.ProposedAccount;assets=sent.ProposedAssets;}
        Check.True(LocalItemRules.All(assets).All(item=>item.InstanceId!=uid));
        var escrow=account.Characters.Single(c=>c.Id==first).Gameplay.Mailbox.Mails.Single(m=>m.MailId==plan.MailId).Attachments.Single();
        Same(escrow.Asset,0);
        await Reconnect(first);
        var mail=account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==plan.MailId);
        Same(mail.Attachments.Single().Asset,0);
        var claim=LocalMailboxRules.ClaimIntoInventory(account,assets,[escrow.ClaimId]);
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,assets,
            account.Selected! with {Gameplay=account.Selected.Gameplay with {Mailbox=claim.Claim.Mailbox}},claim.Assets,token)) { }
        Check.True((await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token)).Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==plan.MailId).Attachments.All(a=>!a.Claimed));
        using(var claimed=await store.PrepareGameplayChangeAsync(account,assets,
            account.Selected! with {Gameplay=account.Selected.Gameplay with {Mailbox=claim.Claim.Mailbox}},claim.Assets,token))
        {claimed.Commit();account=claimed.ProposedAccount;assets=claimed.ProposedAssets;}
        Same(Find(),0);await Reconnect(first);Same(Find(),0);
        Check.True(account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==plan.MailId).FullyClaimed);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(account,assets,[escrow.ClaimId]));
        Check.True(LocalPlayerTradeRules.OfferRejection(Find(),1,policy,now) is not null);
        await Reconnect(second);Check.True(LocalItemRules.All(assets).All(item=>item.InstanceId!=uid));
        await Reconnect(first);Same(Find(),0);

        LocalItemAsset Find()=>LocalItemRules.All(assets).Single(item=>item.InstanceId==uid);
        void Payload(LocalItemAsset item)
        {
            Check.True(LocalItemRules.Same(original,item with {InstanceId=original.InstanceId,Count=original.Count,Location=original.Location,Slot=original.Slot}));
            Check.Equal((byte)1,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(item))[120]);
            Check.Equal(original.Raw119[13],item.Raw119[13]);
        }
        void Same(LocalItemAsset item,byte location)
        {Check.Equal(location,item.Location);Check.Equal(original.InstanceId,item.InstanceId);Check.Equal(original.Count,item.Count);Payload(item);}
        async Task<LocalMailAttachment> SendPart(ushort recipient,Guid sourceId,uint count)
        {
            var source=LocalItemRules.All(assets).Single(item=>item.InstanceId==sourceId);
            var request=new LocalPlayerMailSendCommand(42,account.Characters.Single(c=>c.Id==recipient).Name,0,
                [new(0,source.Slot,source.Template.TemplateId,count)],"split account transfer");
            var transfer=LocalPlayerMailRules.Plan(account,assets,request,policy,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),Guid.NewGuid());
            using var write=await store.PreparePlayerMailAsync(account,assets,transfer,token);
            write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
            return account.Characters.Single(c=>c.Id==recipient).Gameplay.Mailbox.Mails.Single(m=>m.MailId==transfer.MailId).Attachments.Single();
        }
        async Task ClaimPart(long id)
        {
            var transfer=LocalMailboxRules.ClaimIntoInventory(account,assets,[id]);
            using var write=await store.PrepareGameplayChangeAsync(account,assets,
                account.Selected! with {Gameplay=account.Selected.Gameplay with {Mailbox=transfer.Claim.Mailbox}},transfer.Assets,token);
            write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
        }
        async Task Reconnect(ushort id)
        {
            await store.ReleaseOwnerAsync(account.OwnerGuid,token);store=await coldStore();store.BindAssetCarryPolicy(policy);
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),account.Account,token)){login.Commit();account=login.Proposed;}
            account=await Select(store,account,id,token);assets=await store.ReadAssetsAsync(account,token);
        }
        async Task Move(byte location)
        {
            var source=Find();var request=new LocalAssetMove(40,source.Location,source.Slot,source.Template.TemplateId,source.Count,location,ushort.MaxValue,0,0,uint.MaxValue,0,0);
            var move=LocalAssetsRules.PlanContainerMove(account,assets,request);
            using var write=await store.PrepareAssetsAsync(account,assets,move.Next,token);
            write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
        }
        async Task<string> Facts()
        {
            var current=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
            return JsonSerializer.Serialize(new {current.Characters,Assets=await store.ReadAssetsAsync(current,token)});
        }
    }

    private static async Task<LocalAccountSnapshot> Select(ILocalEntryStore store,LocalAccountSnapshot account,ushort? id,CancellationToken token)
    {
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,token))
        {list.Commit();account=list.Proposed;}
        if(id is null)return account;
        using var selected=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single(c=>c.Id==id)},false,token);
        selected.Commit();return selected.Proposed;
    }

    private static LocalItemAsset Deadline(LocalItemAsset item,long end)
    {
        var raw=item.Raw119.ToArray();BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56,4),checked((int)end));
        return item with {Attributes=item.Attributes with {ExpiresAt=end},Raw119=raw.ToImmutableArray()};
    }
}
