using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class PlayerMailSealedTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private sealed class Policy : ILocalPlayerMailPolicy
    {
        public LocalMailAttachmentRule Rule=LocalMailAttachmentRule.Sealed;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>new(id,Hash,Rule);
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint id)=>1;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Player mail sealed equipment preserves complete crafting UID seal and deadline through send and claim",Sealed);
        yield return("Player mail resource sealing trade permission retains exact hash without accepting account binding",Resource);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Player mail sealed MySQL sender rollback recipient escrow cold claim and original UID",Stored);}
    private static Task Sealed()
    {
        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000));
        var sender=new LocalCharacter(1,0,"Sender",0,100,1,0,stats,39,0,100,100,0,0,Hash);
        var recipient=sender with {Id=2,StorageSlot=1,Name="Recipient"};
        var account=new LocalAccountSnapshot("sender",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[sender,recipient],sender);
        var template=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true,InitialSealed=true,RelativeLifetimeSeconds=3600};
        var now=DateTimeOffset.UtcNow;var grant=LocalGiftBoxRules.Grant(template,1,now,77);
        var source=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,grant.Attributes,grant.Raw119,[]);
        source=LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with
            {Reinforcement=12,Forge=8,AmplificationType=1,AmplificationValue=25,Enchantment=999});
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,sender.Id,0,[]){Gold=100000};
        var before=LocalItemRules.WithItems(empty,[source]);var policy=new Policy();
        var request=new LocalPlayerMailSendCommand(1,recipient.Name,0,[new(0,9,120,1)],"sealed");
        var plan=LocalPlayerMailRules.Plan(account,before,request,policy,now.ToUnixTimeSeconds(),Guid.NewGuid());
        LocalPlayerMailValidation.ValidatePlan(account,before,plan);
        var attachment=plan.Recipient.Gameplay.Mailbox.Mails.Single().Attachments.Single();
        Check.True(LocalItemRules.Same(source,attachment.Asset));Check.True(LocalItemRules.All(plan.Assets).IsEmpty);
        var recipientAccount=account with {Selected=plan.Recipient,Characters=[plan.Sender,plan.Recipient]};
        var inventory=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,recipient.Id,0,[]);
        var claim=LocalMailboxRules.ClaimIntoInventory(recipientAccount,inventory,[attachment.ClaimId]);
        var claimed=LocalItemRules.All(claim.Assets).Single();
        Check.True(LocalItemRules.Same(source with {Slot=claimed.Slot},claimed));
        Check.True(claim.Claim.Mailbox.Mails.Single().FullyClaimed);
        var otherAccount=account with {Account="recipient",Selected=recipient,Characters=[recipient]};
        var cross=LocalPlayerMailRules.PlanToRecipient(account,before,otherAccount,recipient.Id,request,policy,now.ToUnixTimeSeconds(),Guid.NewGuid());
        Check.True(LocalItemRules.Same(source,cross.Recipient.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset));
        foreach(var invalid in new[]{source with {Attributes=source.Attributes with {Binding=0},Raw119=source.Raw119.SetItem(13,0)},
            source with {Template=template with {InitialSealed=false}},source with {Attributes=source.Attributes with {Locked=true}},
            source with {Raw119=source.Raw119.SetItem(13,0)},source with {Attributes=source.Attributes with {Forge=7}},
            source with {Detail=[1]}})
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,LocalItemRules.WithItems(empty,[invalid]),request,policy,now.ToUnixTimeSeconds(),Guid.NewGuid()));
        policy.Rule=LocalMailAttachmentRule.Account;
        Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,before,request,policy,now.ToUnixTimeSeconds(),Guid.NewGuid()));
        return Task.CompletedTask;
    }
    private sealed class Templates(LocalItemTemplate template):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;}
    private static Task Resource()
    {
        string gold="[gold limit from level]\n"+string.Join('\n',Enumerable.Range(0,101).Select(i=>$"{i} 10000000"))+"\n[/gold limit from level]";
        foreach(var (attach,rule) in new[]{("sealing",LocalMailAttachmentRule.Sealed),("sealing trade",LocalMailAttachmentRule.Sealed),("account",LocalMailAttachmentRule.Account),("trade delete",LocalMailAttachmentRule.Unsupported)})
        {
            string definition="[weight]\n1\n[attach type]\n`["+attach+"]`\n";
            string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(definition)));
            var template=new LocalItemTemplate(130,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,hash){PvfGiftItem=true,InitialSealed=rule==LocalMailAttachmentRule.Sealed};
            var policy=LocalPlayerMailPolicy.Parse(new Dictionary<string,string>{{"etc/goldlimitbylevel.etc",gold},{"equipment/source.equ",definition}},
                new Dictionary<string,IReadOnlyDictionary<long,string>>{{"equipment",new Dictionary<long,string>{{130,"equipment/source.equ"}}},{"stackable",ImmutableDictionary<long,string>.Empty}},new Templates(template));
            policy.Prepare([130]);Check.Equal(rule,policy.Attachment(130)!.Rule);Check.Equal(hash,policy.Attachment(130)!.ResourceHash);
        }
        return Task.CompletedTask;
    }
    private static async Task Stored()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await PlayerMailTests.New(lease);var account=f.Account;var before=f.Assets;var now=DateTimeOffset.UtcNow;
        var template=new LocalItemTemplate(130,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true,InitialSealed=true,RelativeLifetimeSeconds=3600};
        var grant=LocalGiftBoxRules.Grant(template,1,now,77);
        grant=grant with {Attributes=grant.Attributes with {Reinforcement=12},Raw119=grant.Raw119.SetItem(10,12)};
        var next=LocalAssetsRules.PlanChange(account,before,[],[grant],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var source=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==130);
        f.Policy.Rule=LocalMailAttachmentRule.Sealed;f.Policy.Timed=true;
        var request=new LocalPlayerMailSendCommand(1,"MailReceiver",0,[new(0,source.Slot,130,1)],"sealed");
        var plan=LocalPlayerMailRules.Plan(account,before,request,f.Policy,now.ToUnixTimeSeconds(),Guid.NewGuid());
        using(var abandoned=await f.Store.PreparePlayerMailAsync(account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(account,default)));
        await using(var db=await database.Factory.OpenAsync(default))
        {
            using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER fail_sealed_mail BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.id=2 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='sealed rollback'; END IF; END";
            await sql.ExecuteNonQueryAsync();
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PreparePlayerMailAsync(account,before,plan,default);});
            sql.CommandText="DROP TRIGGER fail_sealed_mail";await sql.ExecuteNonQueryAsync();
        }
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(account,default)));
        using(var write=await f.Store.PreparePlayerMailAsync(account,before,plan,default)){write.Commit();account=write.ProposedAccount;}
        var loaded=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var recipient=loaded.Characters[1];var escrow=recipient.Gameplay.Mailbox.Mails.Single().Attachments.Single();
        Check.True(LocalItemRules.Same(source,escrow.Asset));
        using(var write=await f.Store.PrepareSaveAsync(loaded,loaded with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {write.Commit();loaded=write.Proposed;}
        using(var write=await f.Store.PrepareSaveAsync(loaded,loaded with {Phase=LocalEntryPhase.TownReady,Selected=loaded.Characters[1]},false,default))
        {write.Commit();loaded=write.Proposed;}
        var inventory=await f.Store.ReadAssetsAsync(loaded,default);
        var claim=LocalMailboxRules.ClaimIntoInventory(loaded,inventory,[escrow.ClaimId]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(loaded,inventory,loaded.Selected! with {Gameplay=loaded.Selected.Gameplay with {Mailbox=claim.Claim.Mailbox}},claim.Assets,default))
        {write.Commit();loaded=write.ProposedAccount;}
        var cold=await f.Store.ReadAssetsAsync(loaded,default);var received=LocalItemRules.All(cold).Single();
        Check.True(LocalItemRules.Same(source with {Slot=received.Slot},received));
    }
}
