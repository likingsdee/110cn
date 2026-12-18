using System.Text.Json;
using System.Collections.Immutable;
using Serve100.Infrastructure.Storage;
using System.Diagnostics;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalGmWeiyangMailTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("GM custom Weiyang intent preserves complete value equality and ordinary JSON", IntentContract);
        yield return ("GM custom Weiyang rules expose executable native template metadata", MetadataContract);
        yield return ("GM custom Weiyang rejects missing extra holes color zero unknown and out of range options", Rejections);
        yield return ("GM custom Weiyang CLI options reach the mailbox owner and bind receipt replay", MailOwner);
        yield return ("GM custom Weiyang creates 100 complete individual native grants without random sampling", Grants);
    }

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return ("GM custom Weiyang MySQL online mail preserves options independent UIDs and exact replay", Online);
        yield return ("GM custom Weiyang MySQL offline 100 attachments rollback cold read busy and replay", Offline);
        yield return ("GM custom Weiyang MySQL unknown commit preserves original exception and recovers one mail", UnknownCommit);
    }

    private static async Task Online()
    {
        var catalog=new WeiyangOddPlannerTests.Fixture();var assets=new AssetCatalog(catalog);
        var rules=new LocalGmWeiyangMailRules(catalog,assets);
        await using var f=await LocalGmGameTests.NewMySql();
        var executor=new LocalGmExecutor(f.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),assets.Get,
            new LocalGmPolicy(["local"]),new FoundationExecutor(),weiyangMail:rules);
        var command=Intent(count:2) with {Character=f.Account.Selected!.Id};
        async Task<LocalGmOutcome> Run(LocalGmMailGrantCommand value)=>
            (LocalGmOutcome)f.Apply(await executor.ExecuteAsync(value,f.Context,default)).Outcome!;
        var result=await Run(command);
        Check.True(result.Result==LocalGmStatus.Granted,result.Result+": "+result.Reason);
        var mail=f.Account.Selected.Gameplay.Mailbox.Mails.Single();
        Check.Equal(2,mail.Attachments.Length);Check.Equal(0,f.Assets.Items.Length);
        Check.Equal(2,mail.Attachments.Select(a=>a.Asset.InstanceId).Distinct().Count());
        Check.True(mail.Attachments.All(a=>a.Asset.InstanceId!=Guid.Empty&&a.Asset.Count==1
            &&a.Asset.Attributes.WeiyangOdd==command.Weiyang!.State));
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(command with {Weiyang=new(command.Weiyang!.State with {First=new(6,-2,0)})})).Result);
        await f.ColdUnchanged(f.Assets);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var store=BoundStore(f,rules);
        var replay=await store.GrantMailAsync(command,assets.Get(command.TemplateId)!,default);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,replay.Status);Check.True(replay.ReadBack);
        Check.Equal(1,replay.Account!.Selected!.Gameplay.Mailbox.Mails.Length);
    }

    private static MySqlStateStore BoundStore(LocalGmGameTests.Fixture fixture,LocalGmWeiyangMailRules rules)
    {
        var store=new MySqlStateStore(fixture.Lease!);store.BindGmWeiyangMailRules(rules);return store;
    }

    private static async Task Offline()
    {
        var catalog=new WeiyangOddPlannerTests.Fixture();var assets=new AssetCatalog(catalog);
        var rules=new LocalGmWeiyangMailRules(catalog,assets);
        await using var f=await LocalGmGameTests.NewMySql();var store=BoundStore(f,rules);
        var command=Intent(204,100) with {Character=f.Account.Selected!.Id,Weiyang=new(new(new(6,99,1),new(29,50,1)))};
        var template=assets.Get(command.TemplateId)!;
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await new MySqlStateStore(f.Lease!).GrantMailAsync(command,template,default)).Status);
        Check.Equal(LocalGmOfflineGrantStatus.Busy,(await store.GrantMailAsync(command,template,default)).Status);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await LocalGmGameTests.ExecuteMySql(f,"CREATE TRIGGER fail_custom_mail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='custom mail rollback'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(()=>store.GrantMailAsync(command,template,default));
        await LocalGmGameTests.ExecuteMySql(f,"DROP TRIGGER fail_custom_mail");
        await using(var db=await f.OpenMySqlAsync())
        {
            using var sql=db.CreateCommand();sql.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry";
            Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync()));
        }
        var result=await store.GrantMailAsync(command,template,default);
        Check.True(result.Status==LocalGmOfflineGrantStatus.Granted,result.Status+": "+result.Reason);Check.True(result.ReadBack);
        var attachments=result.Account!.Selected!.Gameplay.Mailbox.Mails.Single().Attachments;
        Check.Equal(100,attachments.Length);Check.Equal(100,attachments.Select(a=>a.Asset.InstanceId).Distinct().Count());
        Check.True(attachments.All(a=>a.Asset.InstanceId!=Guid.Empty&&a.Asset.Count==1&&a.Asset.Attributes.WeiyangOdd==command.Weiyang!.State));
        Check.Equal(0,result.Assets!.Items.Length);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,(await BoundStore(f,rules).GrantMailAsync(command,template,default)).Status);
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await store.GrantMailAsync(command with {Count=99},template,default)).Status);
        Check.Equal(LocalGmOfflineGrantStatus.Rejected,(await store.GrantMailAsync(command with
            {Weiyang=new(command.Weiyang!.State with {Second=new(29,49,1)})},template,default)).Status);
        f.Account=MySqlLocalEntryTests.Commit(await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default));
        f.Account=MySqlLocalEntryTests.Commit(await f.EntryStore.PrepareSaveAsync(f.Account,
            f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default));
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var executor=new LocalGmExecutor(f.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),assets.Get,
            new LocalGmPolicy(["local"]),new FoundationExecutor(),weiyangMail:rules);
        var replay=f.Apply(await executor.ExecuteAsync(command,f.Context,default));
        Check.Equal(LocalGmStatus.Replay,((LocalGmOutcome)replay.Outcome!).Result);
    }

    private static async Task UnknownCommit()
    {
        var catalog=new WeiyangOddPlannerTests.Fixture();var assets=new AssetCatalog(catalog);
        var rules=new LocalGmWeiyangMailRules(catalog,assets);
        await using var f=await LocalGmGameTests.NewMySql();
        var command=Intent(count:2) with {Character=f.Account.Selected!.Id};var template=assets.Get(command.TemplateId)!;
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using var scope=new Activity("CustomMailCommitConfirmationLoss").SetIdFormat(ActivityIdFormat.W3C).Start();
        var trace=scope.TraceId;var sentinel=new IOException("synthetic custom mail COMMIT confirmation loss");int fired=0;
        using(var listener=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> options)=>options.TraceId==trace?ActivitySamplingResult.AllData:ActivitySamplingResult.None,
            ActivityStopped=activity=>
            {
                if(activity.TraceId!=trace)return;
                string? sql=(activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) as string;
                if((activity.OperationName=="Commit"||sql?.Trim().Equals("COMMIT",StringComparison.OrdinalIgnoreCase)==true)
                    &&Interlocked.CompareExchange(ref fired,1,0)==0)throw sentinel;
            }
        })
        {
            ActivitySource.AddActivityListener(listener);Exception? observed=null;
            try{await BoundStore(f,rules).GrantMailAsync(command,template,default);}catch(Exception error){observed=error;}
            Check.Equal(1,fired);Check.True(ReferenceEquals(sentinel,observed));
        }
        await Check.ThrowsAsync<InvalidOperationException>(()=>f.Lease!.BeginWriteAsync(default));
        await using var db=await f.OpenMySqlAsync();var state=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default);
        await using var recovered=await MySqlWriteLease.AcquireAsync(f.Database!.Factory,state!.DatabaseId,default);
        var store=new MySqlStateStore(recovered);store.BindGmWeiyangMailRules(rules);
        var result=await store.GrantMailAsync(command,template,default);
        Check.Equal(LocalGmOfflineGrantStatus.Replay,result.Status);Check.True(result.ReadBack);
        Check.Equal(1,result.Account!.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal(2,result.Account.Selected.Gameplay.Mailbox.Mails.Single().Attachments.Length);
    }

    private static Task IntentContract()
    {
        var ordinary = new LocalGmMailGrantCommand("local", 1, 110, 1,
            Guid.Parse("11111111-1111-1111-1111-111111111111"), "test");
        string json = JsonSerializer.Serialize(ordinary);
        Check.True(!json.Contains("Weiyang", StringComparison.Ordinal));
        string customJson = json[..^1] + ",\"Weiyang\":{\"State\":{\"First\":{\"TypeId\":1,\"Value\":-3,\"MountingId\":0},\"Second\":null,\"Third\":null,\"Fourth\":null}}}";
        var custom = JsonSerializer.Deserialize<LocalGmMailGrantCommand>(customJson)!;
        Check.True(custom != ordinary, "Specified native options must participate in durable intent equality");
        Check.Equal(custom, JsonSerializer.Deserialize<LocalGmMailGrantCommand>(JsonSerializer.Serialize(custom))!);
        Check.Equal(ordinary, JsonSerializer.Deserialize<LocalGmMailGrantCommand>(json)!);
        return Task.CompletedTask;
    }

    private static Task MetadataContract()
    {
        var catalog=new WeiyangOddPlannerTests.Fixture();
        var real=LocalGmWeiyangMailRules.Describe(catalog,101);
        Check.Equal((byte)3,real.Rarity);Check.Equal(2,real.Slots.Length);
        Check.True(real.Slots.All(slot=>slot.MountingId==0));
        Check.Equal(-30,real.Slots[0].Options.Single(option=>option.TypeId==6).Minimum);
        Check.Equal(30,real.Slots[0].Options.Single(option=>option.TypeId==6).Maximum);
        var repeated=LocalGmWeiyangMailRules.Describe(catalog,204);
        Check.True(repeated.Slots.Select(slot=>slot.MountingId).SequenceEqual(new byte[]{1,1}));
        var mixed=LocalGmWeiyangMailRules.Describe(catalog,203);
        Check.True(mixed.Slots.Select(slot=>slot.MountingId).SequenceEqual(new byte[]{3,2}));
        Check.Equal((byte)19,mixed.Slots[1].Options.Single().TypeId);
        Check.Equal(real.ResourceHash,LocalGmWeiyangMailRules.Describe(catalog,101).ResourceHash);
        catalog.Options=catalog.Options with {Source=catalog.Options.Source with {Hash=new('B',64)}};
        Check.True(real.ResourceHash!=LocalGmWeiyangMailRules.Describe(catalog,101).ResourceHash);
        Check.Throws<InvalidDataException>(()=>LocalGmWeiyangMailRules.Describe(catalog,999));
        return Task.CompletedTask;
    }

    internal sealed class AssetCatalog(ILocalWeiyangOddCatalog odd):ILocalWeiyangAssetCatalog
    {
        public LocalItemTemplate? Get(uint id)
        {
            if(odd.GetTemplate(id) is not {} template)return null;
            byte mask=template.MountingSlots.Aggregate((byte)0,(value,slot)=>
                LocalWeiyangOddNativeTypes.TryGetMounting(slot,out byte mounting)?(byte)(value|1<<mounting):value);
            return new(id,LocalItemKind.WeiyangOdd,template.SubType==0?(ushort)0:(ushort)100,
                template.SubType==0?(ushort)99:(ushort)199,ushort.MaxValue,1,0,1,ushort.MaxValue,template.Source.Hash)
                {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(template.SubType,template.Rarity,template.AttachType,MountingMask:mask)};
        }
    }
    internal static LocalGmMailGrantCommand Intent(uint id=101,uint count=1)=>new("local",1,id,count,Guid.NewGuid(),"custom test")
        {Weiyang=new(new(new(6,-3,0),new(19,7,0)))};

    private static Task Rejections()
    {
        var catalog=new WeiyangOddPlannerTests.Fixture();var rules=new LocalGmWeiyangMailRules(catalog,new AssetCatalog(catalog));
        var command=Intent();rules.Validate(command);
        var invalid=new[]{command with {Weiyang=null},command with {Count=0},command with {Count=101},
            command with {OperationId=Guid.Empty},command with {TemplateId=999},
            command with {Weiyang=new(new(new(6,-3,0)))},
            command with {Weiyang=new(new(null,new(19,7,0)))},
            command with {Weiyang=new(new(new(6,-3,0),new(19,7,0),new(6,1,0)))},
            command with {Weiyang=new(new(new(6,0,0),new(19,7,0)))},
            command with {Weiyang=new(new(new(6,-31,0),new(19,7,0)))},
            command with {Weiyang=new(new(new(6,31,0),new(19,7,0)))},
            command with {Weiyang=new(new(new(6,1,1),new(19,7,0)))},
            command with {Weiyang=new(new(new(255,1,0),new(19,7,0)))}};
        foreach(var input in invalid)Check.Throws<InvalidDataException>(()=>rules.CreateGrants(input));
        var mixed=Intent(203) with {Weiyang=new(new(new(110,1,3),new(19,200,2)))};
        rules.Validate(mixed);
        Check.Throws<InvalidDataException>(()=>rules.Validate(mixed with {Weiyang=new(new(mixed.Weiyang!.State.Second,mixed.Weiyang.State.First))}));
        Check.Throws<InvalidDataException>(()=>rules.Validate(mixed with {Weiyang=new(new(new(110,1,3),new(19,201,2)))}));
        return Task.CompletedTask;
    }

    private static async Task MailOwner()
    {
        var catalog=new WeiyangOddPlannerTests.Fixture();
        var rules=new LocalGmWeiyangMailRules(catalog,new AssetCatalog(catalog));
        var parsed=LocalGmWeiyangMailRules.ParseOptions(catalog,101,"6:-3,19:7");
        Check.Equal(Intent().Weiyang,parsed);
        Check.Throws<InvalidDataException>(()=>LocalGmWeiyangMailRules.ParseOptions(catalog,101,"6:0,19:7"));
        await using var fixture=await LocalGmGameTests.New("odd-mail-owner");
        var command=Intent() with {Character=fixture.Account.Selected!.Id,Weiyang=parsed};
        var executor=new LocalGmExecutor(fixture.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),
            _=>null,new LocalGmPolicy(["local"]),new FoundationExecutor(),weiyangMail:rules);
        async Task<LocalGmOutcome> Run(LocalGmMailGrantCommand intent)
            =>(LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(intent,fixture.Context,default)).Outcome!;
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);
        Check.Equal(parsed.State,fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Attributes.WeiyangOdd);
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);
        var changed=LocalGmWeiyangMailRules.ParseOptions(catalog,101,"6:-2,19:7");
        Check.Equal(LocalGmStatus.Rejected,(await Run(command with {Weiyang=changed})).Result);
    }

    private static Task Grants()
    {
        var catalog=new WeiyangOddPlannerTests.Fixture();var rules=new LocalGmWeiyangMailRules(catalog,new AssetCatalog(catalog));
        var command=Intent(count:100);var grants=rules.CreateGrants(command);
        Check.Equal(100,grants.Length);
        foreach(var grant in grants)
        {
            Check.Equal(1U,grant.Count);Check.Equal(command.Weiyang!.State,grant.Attributes.WeiyangOdd);
            Check.Equal(1U,grant.Attributes.QualitySeed);Check.Equal((byte)1,grant.Attributes.Binding);
            Check.Equal(119,grant.Raw119.Length);Check.Equal((byte)1,grant.Raw119[13]);Check.True(grant.Detail.IsEmpty);
            Check.True(LocalWeiyangAssetRules.SupportedNew(new(Guid.Empty,grant.Template,1,47,0,grant.Attributes,grant.Raw119,grant.Detail)));
        }
        Check.Equal(rules.ResourceHash(command),rules.ResourceHash(command with {OperationId=Guid.NewGuid()}));
        Check.True(rules.CreateGrants(command).Select(g=>g.Attributes).SequenceEqual(grants.Select(g=>g.Attributes)));
        return Task.CompletedTask;
    }
}
