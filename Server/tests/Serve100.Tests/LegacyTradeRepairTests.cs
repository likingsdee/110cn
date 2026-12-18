using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LegacyTradeRepairTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Legacy finite trade repair uses an offline backup and atomic receipt then real PVF offers survive reconnect", Repair);
    }

    private static async Task Repair()
    {
        string dump=Environment.GetEnvironmentVariable("S9A1_TEST_MYSQLDUMP")
            ??throw new InvalidOperationException("Set S9A1_TEST_MYSQLDUMP to the isolated MySQL 8.4 mysqldump.");
        string repository=Path.GetFullPath(Path.Combine(Program.Root,".."));
        string script=Path.Combine(repository,"Tool","Tests","Test-LegacyItemTrade.py");
        string directory=Path.Combine(Program.Work,"legacy-trade-repair");Directory.CreateDirectory(directory);
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[490708579,490708587,490708591,490708011];
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare(ids);
        var policy=new LocalPlayerMailPolicy(resources,templates);policy.Prepare(ids);
        await using var database=await MySqlTestDatabase.CreateAsync();
        var fixture=await QuestCinematicTests.Fixture.CreateMySql(database:database);
        Guid databaseId;
        LocalItemAsset[] original;
        try
        {
            var account=fixture.Account;var assets=fixture.Assets;
            var grants=ids.Select(id=>LocalGiftBoxRules.Grant(policy.TradeTemplate(id)! with {TradePolicy=null},
                id==490708011?2U:1U,DateTimeOffset.UtcNow)).ToArray();
            var next=LocalAssetsRules.PlanGrant(account,assets,grants);
            using(var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(account,assets,account.Selected!,next,default))
            {write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;}
            original=fixture.Assets.Items.Where(row=>ids.Contains(row.Template.TemplateId)).ToArray();
            Check.Equal(4,original.Length);
            foreach(var row in original)
            {
                Check.True(row.Attributes.TradeState is null);
                LocalPlayerTradeRules.RequireOffer(row,1,policy,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            databaseId=new Guid((byte[])(await fixture.ReadMySqlScalarAsync("SELECT database_id FROM s9a1_storage_state WHERE singleton=1"))!);
            var (connection,_,_)=await MySqlTestDatabase.LoadProfileAsync();
            var builder=new MySqlConnectionStringBuilder(connection){Database=database.Schema};
            await File.WriteAllTextAsync(Path.Combine(directory,"profile.private.json"),JsonSerializer.Serialize(new{
                host=builder.Server,port=builder.Port,user=builder.UserID,password=builder.Password,database=database.Schema}));
            await File.WriteAllTextAsync(Path.Combine(directory,"seed.json"),JsonSerializer.Serialize(new{uids=original.Select(row=>row.InstanceId.ToString("N"))}));
            await Run("busy");
        }
        finally{await fixture.DisposeAsync();}
        await Run(null);
        await using var lease=await MySqlWriteLease.AcquireAsync(database.Factory,databaseId,default);
        var store=new MySqlStateStore(lease);LocalAccountSnapshot reconnected;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();reconnected=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(reconnected,reconnected with{Phase=LocalEntryPhase.TownReady,Selected=reconnected.Characters.Single()},false,default))
        {select.Commit();reconnected=select.Proposed;}
        var durable=await store.ReadAssetsAsync(reconnected,default);
        Check.True(durable.Receipts.Keys.Any(key=>key.StartsWith("maintenance-trade-state:",StringComparison.Ordinal)));
        foreach(var before in original)
        {
            var after=durable.Items.Single(row=>row.InstanceId==before.InstanceId);
            Check.Equal(before.Count,after.Count);Check.Equal(before.Attributes.ExpiresAt,after.Attributes.ExpiresAt);
            Check.Bytes(before.Raw119.ToArray(),after.Raw119.ToArray());Check.Bytes(before.Detail.ToArray(),after.Detail.ToArray());
            Check.Equal(0,after.Attributes.TradeState!.Completed);Check.Equal(1,after.Attributes.TradeState.Limit);
            LocalPlayerTradeRules.RequireOffer(after,1,policy,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var transferred=LocalItemTradeRules.AdvanceTransfer(after);
            Check.Equal(1,transferred.Attributes.TradeState!.Completed);
            Check.True(LocalPlayerTradeRules.OfferRejection(transferred,1,policy,DateTimeOffset.UtcNow.ToUnixTimeSeconds())?.Contains("次数已用完") == true);
        }

        async Task Run(string? mode)
        {
            var start=new ProcessStartInfo("python"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string argument in new[]{script,Path.Combine(directory,"profile.private.json"),Path.Combine(directory,"seed.json"),Path.Combine(directory,"audit"),dump})
                start.ArgumentList.Add(argument);
            if(mode is not null)start.ArgumentList.Add(mode);
            using var process=Process.Start(start)??throw new InvalidOperationException("Could not start offline repair regression");
            Task<string> stdout=process.StandardOutput.ReadToEndAsync(),stderr=process.StandardError.ReadToEndAsync();
            try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));}
            catch{if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}throw;}
            string output=await stdout,error=await stderr;
            Check.True(process.ExitCode==0,"Offline repair regression failed: "+error+output);
            using var result=JsonDocument.Parse(output);Check.True(result.RootElement.GetProperty("passed").GetBoolean());
            Console.WriteLine("LEGACY_TRADE_REPAIR "+output.Trim());
        }
    }
}
