using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private sealed class ExpiryTemplates(LocalItemTemplate template) : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;}
    private static async Task DailyExpiry()
    {
        await CalendarExpiry(false);await CalendarExpiry(true);
    }
    private static async Task CalendarExpiry(bool weekly)
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);var before=await store.ReadAssetsAsync(account,default);
        var now=DateTimeOffset.UtcNow;
        var template=new LocalItemTemplate(490709073,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,1,new string('B',64))
            {PvfGiftItem=true,DailyDeletion=!weekly,WeeklyDeletionDay=weekly?(byte)4:null,WeaponQualification=LocalWeaponQualification.None};
        var expired=LocalGiftBoxRules.Grant(template,1,now.AddDays(weekly?-8:-2));
        var valid=LocalGiftBoxRules.Grant(template,1,now);
        // Create legitimate instances at their acquisition times, then let the
        // injected clock cross the deadline. No online player database is used.
        var planned=LocalAssetsRules.PlanGrant(account,before,expired,valid);
        var saved=await Write(store,account,before,planned);account=saved.Account;before=saved.Assets;
        var catalog=new ExpiryTemplates(template);
        var next=LocalInventoryExpiryRules.Plan(account,before,catalog,now);
        Assert(next.Items.Length==1&&next.Items[0].Attributes.ExpiresAt>now.ToUnixTimeSeconds(),"Expiry removed a future instance or retained expired daily item");
        Assert(next.Receipts.Count==1&&next.Receipts.Single().Value.Input.Contains("Raw119"),"Retirement omitted full saved instance audit");
        using(var abandoned=await store.PrepareInventoryChangeAsync(account,before,account.Selected!,next,LocalInventoryAction.Expire,null,default)){}
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Abandoned retirement removed item");
        await using var db=await database.Factory.OpenAsync(default);
        using var audit=new MySqlCommand("""
            SELECT COUNT(*) FROM local_inventory_audit WHERE action='Expire'
                AND before_uid=UNHEX(@uid) AND before_template=@template AND before_count=1 AND after_count=0
            """,db);
        audit.Parameters.AddWithValue("@uid",before.Items.Single(item=>item.Attributes.ExpiresAt<=now.ToUnixTimeSeconds()).InstanceId.ToString("N"));
        audit.Parameters.AddWithValue("@template",template.TemplateId);
        Check.Equal(0L,Convert.ToInt64(await audit.ExecuteScalarAsync()));
        using var committed=await store.PrepareInventoryChangeAsync(account,before,account.Selected!,next,LocalInventoryAction.Expire,null,default);
        committed.Commit();account=committed.ProposedAccount;
        Check.Equal(1L,Convert.ToInt64(await audit.ExecuteScalarAsync()));
        var cold=new MySqlStateStore(lease);var restored=await cold.ReadAssetsAsync(account,default);
        Assert(LocalItemRules.SameAssets(committed.ProposedAssets,restored),"Retirement or its audit did not persist");
        Assert(ReferenceEquals(restored,LocalInventoryExpiryRules.Plan(account,restored,catalog,now)),"Repeated retirement changed saved state");
        var mismatched=new ExpiryTemplates(template with {ResourceHash=new string('C',64)});
        Assert(ReferenceEquals(before,LocalInventoryExpiryRules.Plan(saved.Account,before,mismatched,now)),"Changed resource retired a legacy instance");
    }
}
