using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MonthlyGiftSourceTests
{
    // Ordinary asset debits also enforce the real wall-clock expiry. Keep this
    // synthetic October source ahead of that clock rather than ageing in 2026.
    private static readonly DateTimeOffset Now=new(DateTimeOffset.UtcNow.Year+1,10,26,22,0,0,TimeSpan.FromHours(8));
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Monthly gift source catalog accepts validated deletion flag and preserves expiry on opening",Source);
        yield return("Monthly gift intact reinforcement rewards retain lifetime binding and reject malformed use metadata",Tickets);
        yield return("Support gift intact upgrade buffs and stackable tickets reject unknown source metadata",SupportGiftTests.Sources);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Support gift fixed510 complete rewards rollback replay expiry locks and reconnect",CommerceIntegrationTests.SupportGiftsTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual four captured monthly gift sources open complete native160 pools while unsupported contract stays atomic",Actual);
        yield return("Actual golden and emerald monthly gift sources preserve complete30 and70 percent ticket rewards",ActualTicketSources);
        yield return("Support gift actual reinforcement and amplification packages open all six intact rewards",SupportGiftTests.Actual);
    }
    private static Task Tickets()
    {
        const string text="[stackable type]\n`[etc]` 1\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n1\n[trade limit]\n1 `[account]`\n[usable period]\n30\n[equipment reinforcement ticket]\n10 90 `fixed` -1\n";
        foreach(string field in new[]{"equipment reinforcement ticket","equipment amplify reinforcement ticket"})
        foreach(int probability in new[]{30,50,70,90,100})
        {
            string candidate=text.Replace("equipment reinforcement ticket",field).Replace("10 90",$"10 {probability}");
            var template=LocalPvfGiftItemTemplates.Parse(810050,false,candidate,new string('A',64));
            Check.True(template.AccountAfterFirstTrade);Check.Equal(2592000u,template.RelativeLifetimeSeconds);
            Check.Equal(Now.AddDays(30).ToUnixTimeSeconds(),LocalGiftBoxRules.Grant(template,1,Now).Attributes.ExpiresAt!.Value);
        }
        foreach(string invalid in new[]{text.Replace("10 90","10 101"),text.Replace("10 90","10 -1"),text.Replace("`fixed`","`random`"),
            text+"[equipment amplify reinforcement ticket]\n7 50 `fixed` -1\n",text+"[action type]\n`[unknown]`\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(810050,false,invalid,new string('A',64)));
        return Task.CompletedTask;
    }
    private static Task Source()
    {
        string text=CashGiftCatalogTests.Definition(CashGiftCatalogTests.Box).Replace("[stack limit]\n1\n","[stack limit]\n10\n")+"[fatiguetime monthly delete]\n";
        var catalog=CashGiftCatalogTests.Catalog(boxDefinition:text);
        var box=catalog.FindGiftBox(CashGiftCatalogTests.Box)??throw new Exception("Monthly source was rejected");
        Check.True(box.Template.FatigueTimeMonthlyDeletion);Check.True(box.RandomUse);
        Check.Equal(new DateTimeOffset(Now.Year,11,1,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),
            LocalGiftBoxRules.Grant(box.Template,2,Now).Attributes.ExpiresAt!.Value);
        VerifyOpen(box);
        foreach(string invalid in new[]{text+"[fatiguetime monthly delete]\n",text+"1\n",text+"[unknown use rule]\n1\n"})
        {
            var rejected=CashGiftCatalogTests.Catalog(boxDefinition:invalid);
            Check.True(rejected.FindGiftBox(CashGiftCatalogTests.Box) is null);
        }
        return Task.CompletedTask;
    }
    private static void VerifyOpen(LocalGiftBoxDefinition box)
    {
        var character=new LocalCharacter(1,0,"GIFT",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,box.Template.ResourceHash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        var grant=LocalGiftBoxRules.Grant(box.Template,2,Now);
        var source=new LocalItemAsset(Guid.NewGuid(),box.Template,2,0,74,grant.Attributes,grant.Raw119,[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source]};
        Check.True(box.RandomPools.Length>0);
        foreach(var reward in box.RandomPools.SelectMany(pool=>pool.Entries).Where(row=>row.Weight>0))
            Check.True(reward.Reward.UnavailableReason is null,"Monthly gift reward must be fully supported");
        var plan=LocalGiftBoxRules.Plan(account,before,74,[],box,Now,random:_=>0);
        var remaining=plan.Assets.Items.Single(row=>row.InstanceId==source.InstanceId);
        Check.Equal(1u,remaining.Count);Check.Equal(source.Attributes.ExpiresAt!.Value,remaining.Attributes.ExpiresAt!.Value);
        Check.True(plan.Rewards.Length>0);Check.Equal(2u,source.Count);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,74,[],box,
            DateTimeOffset.FromUnixTimeSeconds(source.Attributes.ExpiresAt!.Value),random:_=>0));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before with
            {Items=[source with {Attributes=source.Attributes with {Locked=true}}]},74,[],box,Now,random:_=>0));
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[490708565,490708088,490708124,490708562];
        var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            var box=catalog.Get(id)??throw new Exception($"Gift {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.True(box.Template.FatigueTimeMonthlyDeletion);Check.True(box.RandomUse);Check.Equal((ushort)160,box.RequestOpcode);
            VerifyOpen(box);
        }
        // Do not turn contract service rewards into inert ordinary items or drop them.
        catalog.Prepare([490708570]);var contract=catalog.Get(490708570)!;
        Check.True(contract is not null);
        Check.True(contract!.RandomPools.SelectMany(pool=>pool.Entries).Any(row=>row.Reward.UnavailableReason is not null));
        var character=new LocalCharacter(1,0,"GIFT",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,contract.Template.ResourceHash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        var grant=LocalGiftBoxRules.Grant(contract.Template,1,Now);
        var source=new LocalItemAsset(Guid.NewGuid(),contract.Template,1,0,74,grant.Attributes,grant.Raw119,[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,74,[],contract,Now,random:_=>0));
        Check.Equal(1u,before.Items.Single().Count);
        return Task.CompletedTask;
    }
    private static Task ActualTicketSources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[490708559,490708560,490708563,490708564];
        var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            var box=catalog.Get(id)??throw new Exception($"Gift {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.True(box.Template.FatigueTimeMonthlyDeletion);Check.True(box.RandomUse);Check.Equal((ushort)160,box.RequestOpcode);
            VerifyOpen(box);
        }
        return Task.CompletedTask;
    }
}
