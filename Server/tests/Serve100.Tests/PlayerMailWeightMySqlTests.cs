using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class PlayerMailWeightMySqlTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Player mail indexed lazy weight beyond32768 claims atomically in MySQL while overweight unknown and duplicate remain refused",Claim);
    }
    private const uint Indexed=33359,Missing=33360;
    private sealed class Templates(string hash):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is Indexed or Missing
            ?new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,hash):null;
    }
    private static async Task Claim()
    {
        const string ordinary="[weight]\n12\n[attach type]\n`[free]`\n";
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ordinary)));
        var templates=new Templates(hash);
        string gold="[gold limit from level]\n"+string.Join("\n",Enumerable.Range(0,101).Select(level=>$"{level} {level*1000}"))+"\n[/gold limit from level]";
        var policy=LocalPlayerMailPolicy.Parse(new Dictionary<string,string>
            {{"etc/goldlimitbylevel.etc",gold},{"stackable/ordinary.stk",ordinary}},
            new Dictionary<string,IReadOnlyDictionary<long,string>>
            {{"equipment",ImmutableDictionary<long,string>.Empty},{"stackable",Enumerable.Range(1,(int)Indexed).ToDictionary(id=>(long)id,_=>"stackable/ordinary.stk")}},templates);
        // Leave the mail's indexed ID cold after a legitimate startup catalog
        // already exceeds the removed fixed ceiling; no resource permission is added.
        Check.Equal(33358,policy.Prepare(Enumerable.Range(1,33358).Select(id=>(uint)id)));
        Check.True(policy.Attachment(Indexed) is null);
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var seed=await PlayerMailTests.New(lease);
        var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(policy);
        var account=await Select(store,seed.Account,1);var assets=await store.ReadAssetsAsync(account,default);
        Check.True(assets.Items.IsEmpty);Check.Equal((ushort)0,assets.BagExpansion);
        await Limit(23);
        var commerce=new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(equipment:true),templates,new FoundationExecutor());
        await Execute(new LocalSystemMailCommand("weight-indexed",new("System","indexed","body",0,
            [new(templates.Get(Indexed)!,1,new(0,0)),new(templates.Get(Indexed)!,1,new(0,0))]),1),LocalCommerceStatus.MailDelivered);
        await Execute(new LocalSystemMailCommand("weight-missing",new("System","unknown","body",0,
            [new(templates.Get(Missing)!,1,new(0,0))]),2),LocalCommerceStatus.MailDelivered);
        var mail=account.Selected!.Gameplay.Mailbox.Mails.Single(row=>row.DeliveryKey=="weight-indexed");
        var claims=mail.Attachments.Select(row=>row.ClaimId).ToImmutableArray();
        string facts=await Facts();
        var overweight=await Execute(new LocalMailClaimCommand(1,claims),LocalCommerceStatus.Rejected);
        Check.True(overweight.Reason!.Contains("weight",StringComparison.OrdinalIgnoreCase));Check.Equal(facts,await Facts());
        Check.True(account.Selected.Gameplay.Mailbox.Mails.Single(row=>row.MailId==mail.MailId).Attachments.All(row=>!row.Claimed));
        await Limit(24);facts=await Facts();
        await Sql("CREATE TRIGGER fail_weight_claim BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='claim rollback'");
        try
        {
            await Execute(new LocalMailClaimCommand(2,claims),LocalCommerceStatus.PersistenceFailure);
            Check.Equal(facts,await Facts());Check.True((await store.ReadAssetsAsync(account,default)).Items.IsEmpty);
        }
        finally{await Sql("DROP TRIGGER fail_weight_claim");}
        var abandoned=await commerce.ExecuteAsync(new LocalMailClaimCommand(3,claims),Context(),default);
        Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();Check.Equal(facts,await Facts());
        await Execute(new LocalMailClaimCommand(4,claims),LocalCommerceStatus.MailClaimed);
        Check.Equal(24L,LocalAssetCarryingRules.Weight(assets));Check.Equal(2U,assets.Items.Single().Count);
        Check.Equal(mail.Attachments[0].Asset.InstanceId,assets.Items.Single().InstanceId);
        Check.True(account.Selected!.Gameplay.Mailbox.Mails.Single(row=>row.MailId==mail.MailId).FullyClaimed);
        Check.Equal(2,account.Selected.Gameplay.Mailbox.ClaimTransfers.Count);Check.True(policy.Attachment(Indexed) is null);
        var saved=account;var savedAssets=assets;facts=await Facts();
        await Execute(new LocalMailClaimCommand(5,claims),LocalCommerceStatus.Rejected);Check.Equal(facts,await Facts());
        var missing=account.Selected.Gameplay.Mailbox.Mails.Single(row=>row.DeliveryKey=="weight-missing").Attachments.Single();
        var refused=await Execute(new LocalMailClaimCommand(6,[missing.ClaimId]),LocalCommerceStatus.Rejected);
        Check.True(refused.Reason!.Contains("authoritative weight",StringComparison.OrdinalIgnoreCase));Check.Equal(facts,await Facts());
        Check.True(!account.Selected.Gameplay.Mailbox.Mails.Single(row=>row.DeliveryKey=="weight-missing").FullyClaimed);
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        var cold=new MySqlStateStore(lease);cold.BindAssetCarryPolicy(policy);
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        account=await Select(cold,account,1);assets=await cold.ReadAssetsAsync(account,default);
        Check.Equal(savedAssets.Items.Single().InstanceId,assets.Items.Single().InstanceId);Check.Equal(2U,assets.Items.Single().Count);
        Check.Equal(JsonSerializer.Serialize(saved.Selected.Gameplay.Mailbox),JsonSerializer.Serialize(account.Selected!.Gameplay.Mailbox));
        var replay=new LocalCommerceExecutor(cold,CommerceTests.FixtureCatalog(equipment:true),templates,new FoundationExecutor());
        var repeated=await replay.ExecuteAsync(new LocalMailClaimCommand(7,claims),Context(),default);
        Check.True(repeated.Prepared is null);Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)repeated.Outcome!).Result);
        Check.Equal(2U,(await cold.ReadAssetsAsync(account,default)).Items.Single().Count);

        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets)));
        async Task<LocalCommerceOutcome> Execute(LocalCommerceCommand command,LocalCommerceStatus expected)
        {
            var effect=await commerce.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            var publication=prepared is null?effect:prepared.Commit()??prepared.Success;
            var outcome=(LocalCommerceOutcome)publication.Outcome!;Check.Equal(expected,outcome.Result);
            if(outcome.Apply){account=outcome.Account;assets=outcome.Assets!;}return outcome;
        }
        async Task Limit(long maximum)
        {
            var character=account.Selected! with {Stats=new(account.Selected!.Stats.Values.SetItem("inventory_limit",maximum))};
            using var write=await store.PrepareGameplayChangeAsync(account,assets,character,assets,default);
            write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
            Check.Equal(maximum,assets.CarryLimits!.MaximumWeight);
        }
        async Task Sql(string text)
        {
            await using var db=await database.Factory.OpenAsync(default);using var command=db.CreateCommand();
            command.CommandText=text;await command.ExecuteNonQueryAsync();
        }
        async Task<string> Facts()
        {
            var read=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            var inventory=await store.ReadAssetsAsync(read,default);
            return JsonSerializer.Serialize(new {CharacterRevision=read.Selected!.Revision,read.Selected.Gameplay.Mailbox,
                AssetRevision=inventory.Revision,inventory.Items,inventory.Gold,inventory.Cera});
        }
    }
    private static async Task<LocalAccountSnapshot> Select(ILocalEntryStore store,LocalAccountSnapshot account,int index)
    {
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();account=list.Proposed;}
        using var selected=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[index]},false,default);
        selected.Commit();return selected.Proposed;
    }
}
