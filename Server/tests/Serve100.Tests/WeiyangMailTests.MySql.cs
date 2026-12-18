using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class WeiyangMailTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return ("MySQL Weiyang mail reopens and claims intact unique odd UIDs while preserving old mail and unknown JSON",RoundTripMail);
        yield return ("MySQL Weiyang mail full dedicated bag and repeated claims leave escrow intact",FullBagMail);
        yield return ("MySQL Weiyang mail SQL failure rolls back claims receipt UID registry and allocation facts together",RollbackMail);
        yield return ("Weiyang mail real TCP native preview claim ACK inventory47 replay and writer restart preserve complete UIDs",CommerceIntegrationTests.WeiyangMailTcp);
    }
    private sealed class Templates:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private static LocalCommerceExecutor Executor(LocalGmGameTests.Fixture f)=>new(f.AssetsStore,CommerceTests.FixtureCatalog(),new Templates(),new FoundationExecutor());
    private static async Task<LocalCommerceOutcome> Run(LocalGmGameTests.Fixture f,LocalCommerceCommand command)
        =>(LocalCommerceOutcome)f.Apply(await Executor(f).ExecuteAsync(command,f.Context,default)).Outcome!;
    private static async Task Cold(LocalGmGameTests.Fixture f)
    {
        f.Account=await LocalGmGameTests.ColdAccount(f);
        f.Assets=await f.ReadColdAssets(f.Account);
    }
    private static async Task RoundTripMail()
    {
        await using var f=await LocalGmGameTests.NewMySql();
        var ordinary=new LocalItemAsset(Guid.Empty,new(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('B',64)),
            3,0,65,new(0,0),ImmutableArray.Create(new byte[119]),[]);
        Check.Equal(LocalCommerceStatus.MailDelivered,(await Run(f,new LocalSystemMailCommand("old-ordinary",Draft(ordinary),1))).Result);
        await LocalGmGameTests.ExecuteMySql(f,"UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.WeiyangMailOpaque',JSON_OBJECT('preserve',17))");
        await Cold(f);var beforeOrdinary=f.Account.Selected!.Gameplay.Mailbox.Mails.Single();
        var draft=Draft(Odd(),Odd(true));var command=new LocalSystemMailCommand("typed-odd",draft,2);
        Check.Equal(LocalCommerceStatus.MailDelivered,(await Run(f,command)).Result);
        var original=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.DeliveryKey=="typed-odd");
        Check.True(original.Attachments.All(a=>a.Asset.InstanceId!=Guid.Empty));
        Check.Equal(2,original.Attachments.Select(a=>a.Asset.InstanceId).Distinct().Count());
        var revision=f.Assets.Revision;
        Check.Equal(LocalCommerceStatus.MailDelivered,(await Run(f,command)).Result);Check.Equal(revision,f.Assets.Revision);
        await Cold(f);
        var ids=original.Attachments.Select(a=>a.ClaimId).ToImmutableArray();
        Check.Equal(LocalCommerceStatus.MailClaimed,(await Run(f,new LocalMailClaimCommand(1,ids))).Result);
        await Cold(f);
        foreach(var attachment in original.Attachments)
        {
            var row=f.Assets.Items.Single(r=>r.InstanceId==attachment.Asset.InstanceId);
            Check.True(LocalItemRules.Same(attachment.Asset,row));Check.Equal((byte)47,row.Location);
        }
        var history=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==original.MailId);
        Check.True(history.FullyClaimed);Check.Equal(2,f.Account.Selected.Gameplay.Mailbox.ClaimTransfers.Count);
        Check.True(LocalItemRules.SameProfile(LocalGameplayProfile.Empty with {Mailbox=new([beforeOrdinary],ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty)},
            LocalGameplayProfile.Empty with {Mailbox=new([f.Account.Selected.Gameplay.Mailbox.Mails.Single(m=>m.MailId==beforeOrdinary.MailId)],ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty)}));
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(f,new LocalMailClaimCommand(2,ids))).Result);
        Check.Equal(LocalCommerceStatus.MailDelivered,(await Run(f,command)).Result);Check.Equal(2,f.Assets.Items.Length);
        await using var db=await f.OpenMySqlAsync();using var sql=db.CreateCommand();
        sql.CommandText="SELECT JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.WeiyangMailOpaque.preserve') FROM local_entry_characters";
        Check.Equal("17",Convert.ToString(await sql.ExecuteScalarAsync())!);
    }
    private static async Task FullBagMail()
    {
        foreach(bool jade in new[]{false,true})
        {
            await using var f=await LocalGmGameTests.NewMySql();
            var filled=Enumerable.Range(0,100).Select(_=>Odd(jade)).ToArray();
            Check.Equal(LocalCommerceStatus.MailDelivered,(await Run(f,new LocalSystemMailCommand("fill",Draft(filled),1))).Result);
            var ids=f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Select(a=>a.ClaimId).ToImmutableArray();
            Check.Equal(LocalCommerceStatus.MailClaimed,(await Run(f,new LocalMailClaimCommand(1,ids))).Result);
            Check.Equal(100,f.Assets.Items.Length);
            Check.Equal(jade?(ushort)100:(ushort)0,f.Assets.Items.Min(a=>a.Slot));
            Check.Equal(jade?(ushort)199:(ushort)99,f.Assets.Items.Max(a=>a.Slot));
            Check.Equal(LocalCommerceStatus.MailDelivered,(await Run(f,new LocalSystemMailCommand("overflow",Draft(Odd(jade)),2))).Result);
            var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.DeliveryKey=="overflow");var before=f.Assets;
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(f,new LocalMailClaimCommand(2,[mail.Attachments.Single().ClaimId]))).Result);
            await Cold(f);Check.True(LocalItemRules.SameAssets(before,f.Assets));
            Check.True(!f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==mail.MailId).FullyClaimed);
        }
    }
    private static async Task<string> IdentityFacts(LocalGmGameTests.Fixture f)
    {
        await using var db=await f.OpenMySqlAsync();using var sql=db.CreateCommand();
        sql.CommandText="SELECT CONCAT((SELECT COUNT(*) FROM local_asset_uid_registry),':',(SELECT COUNT(*) FROM local_item_assets),':',(SELECT COUNT(*) FROM local_character_receipt_appends),':',(SELECT `next` FROM local_asset_sequences WHERE name='pet_serial'))";
        return Convert.ToString(await sql.ExecuteScalarAsync())!;
    }
    private static async Task RollbackMail()
    {
        await using var f=await LocalGmGameTests.NewMySql();string facts=await IdentityFacts(f);var before=f.Assets;
        await LocalGmGameTests.ExecuteMySql(f,"CREATE TRIGGER fail_odd_mail BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='odd mail rollback'");
        var command=new LocalSystemMailCommand("rollback",Draft(Odd(),Odd(true)),1);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(f,command)).Result);
        Check.Equal(facts,await IdentityFacts(f));await Cold(f);Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.IsEmpty);
        Check.True(LocalItemRules.SameAssets(before,f.Assets));
        await LocalGmGameTests.ExecuteMySql(f,"DROP TRIGGER fail_odd_mail");
        Check.Equal(LocalCommerceStatus.MailDelivered,(await Run(f,command)).Result);
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single();facts=await IdentityFacts(f);before=f.Assets;
        await LocalGmGameTests.ExecuteMySql(f,"CREATE TRIGGER fail_odd_claim BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='odd claim rollback'");
        var claim=new LocalMailClaimCommand(1,mail.Attachments.Select(a=>a.ClaimId).ToImmutableArray());
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(f,claim)).Result);
        Check.Equal(facts,await IdentityFacts(f));await Cold(f);Check.True(LocalItemRules.SameAssets(before,f.Assets));
        Check.True(!f.Account.Selected!.Gameplay.Mailbox.Mails.Single().FullyClaimed);Check.True(f.Account.Selected.Gameplay.Mailbox.ClaimTransfers.IsEmpty);
        await LocalGmGameTests.ExecuteMySql(f,"DROP TRIGGER fail_odd_claim");
        Check.Equal(LocalCommerceStatus.MailClaimed,(await Run(f,claim)).Result);await Cold(f);
        Check.Equal(2,f.Assets.Items.Length);Check.Equal(2,f.Account.Selected!.Gameplay.Mailbox.ClaimTransfers.Count);
    }
}
