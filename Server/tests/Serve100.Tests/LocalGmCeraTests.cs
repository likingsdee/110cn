using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalGmCeraTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("MySQL GM Wisdom supply exact grant fatigue rollback identity replay and cold load",WisdomSupply);
        yield return("MySQL GM CERA shared wallet exact receipt replay and reconnect never add twice",GrantReplay);
        yield return("MySQL GM CERA unauthorized targets overflow rollback and canceled plans leave wallet unchanged",Rejected);
        yield return("MySQL GM CERA current-user operator pipe submits existing owner and cold verifies committed result",OperatorPipe);
        yield return("MySQL GM wallet combined grant rollback overflow identity fences and exact persisted replay",WalletGrant);
        yield return("MySQL GM wallet current-user pipe grants both balances and cold verifies one receipt",WalletPipe);
    }
    private static LocalGmCeraGrantCommand Intent(long amount=10000000)=>new("local",1,amount,Guid.NewGuid(),"用户授权的独立测试点券发放");
    private static async Task<LocalGmOutcome> Grant(LocalGmGameTests.Fixture f,LocalGmCeraGrantCommand intent)=>
        (LocalGmOutcome)f.Apply(await f.Executor().ExecuteAsync(intent,f.Context,default)).Outcome!;
    private static async Task GrantReplay()
    {
        await using var f=await LocalGmGameTests.NewMySql();var before=f.Assets;var character=f.Account.Selected!;var intent=Intent();
        Check.Equal(LocalGmStatus.Granted,(await Grant(f,intent)).Result);
        Check.Equal(before.Cera+intent.Amount,f.Assets.Cera);Check.Equal(f.Assets.Cera,f.Account.Cera);
        Check.Equal(before.AccountRevision+1,f.Assets.AccountRevision);Check.Equal(before.Revision+1,f.Assets.Revision);
        Check.Equal(character.Gameplay,f.Account.Selected!.Gameplay);
        Check.True(LocalItemRules.SameAssets(before,f.Assets with {Cera=before.Cera,AccountRevision=before.AccountRevision,Receipts=before.Receipts}));
        string key=$"gm-cera:{intent.OperationId:N}";var receipt=f.Assets.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalGmCeraAuditInput>(receipt.Input)!;var result=JsonSerializer.Deserialize<LocalGmCeraAuditResult>(receipt.Result)!;
        Check.Equal(intent.OperationId,input.OperationId);Check.Equal(intent.Amount,result.Amount);Check.Equal(before.Cera,result.Before);
        Check.Equal(f.Assets.Cera,result.After);Check.Equal(character.Revision,result.CharacterRevision);Check.True(receipt.Grants.IsEmpty);
        var committed=f.Assets;var saved=await Facts(f);CheckStoredReceipts(committed,saved);
        Check.Equal(LocalGmStatus.Replay,(await Grant(f,intent)).Result);await f.ColdUnchanged(committed);
        Check.Equal(LocalGmStatus.Rejected,(await Grant(f,intent with {Amount=intent.Amount+1})).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Grant(f,intent with {Reason="different authorization"})).Result);await f.ColdUnchanged(committed);
        Check.Equal(saved,await Facts(f));
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.ReadColdAssets(f.Account);committed=f.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Grant(f,intent)).Result);await f.ColdUnchanged(committed);
        Check.Equal(intent.Amount,f.Assets.Cera);Check.Equal(receipt.Input,f.Assets.Receipts[key].Input);Check.Equal(receipt.Result,f.Assets.Receipts[key].Result);
        Check.Equal(saved,await Facts(f));
    }
    private static async Task Rejected()
    {
        await using var f=await LocalGmGameTests.NewMySql();var before=f.Assets;var intent=Intent();var saved=await Facts(f);
        var forbidden=await f.Executor(policy:new LocalGmPolicy([])).ExecuteAsync(intent,f.Context,default);
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)forbidden.Outcome!).Result);Check.True(forbidden.Prepared is null);
        foreach(var wrong in new[]{intent with {Character=2},intent with {Account="other"},intent with {Amount=0},intent with {Amount=-1},
            intent with {Amount=(long)int.MaxValue+1},intent with {OperationId=Guid.Empty},intent with {Reason=""},intent with {Reason="bad\nreason"}})
            Check.Equal(LocalGmStatus.Rejected,(await Grant(f,wrong)).Result);
        await f.ColdUnchanged(before);
        var plan=await f.Executor().ExecuteAsync(intent,f.Context,default);Check.True(plan.Prepared is not null);plan.Prepared!.Dispose();await f.ColdUnchanged(before);
        Check.Equal(saved,await Facts(f));
        await FailReceiptUpdate(f);
        CheckPrepareFailure(await Grant(f,intent));await f.ColdUnchanged(before);
        Check.Equal(saved,await Facts(f));
        await Sql(f,"DROP TRIGGER gm_receipt_fail");
        await f.Save(f.Account.Selected!,f.Assets with {Cera=int.MaxValue-10});before=f.Assets;
        Check.Equal(LocalGmStatus.Rejected,(await Grant(f,Intent(11))).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalGmStatus.Granted,(await Grant(f,Intent(10))).Result);Check.Equal((long)int.MaxValue,f.Assets.Cera);
        saved=await Facts(f);using(var takeover=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        Check.Equal(LocalGmStatus.LeaseLost,(await Grant(f,Intent(1))).Result);
        Check.Equal(saved,await Facts(f));
    }
    private sealed record Seed : SessionCommand;
    private sealed class WalletCarry : ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>10000;public long ItemWeight(uint template)=>0;}
    private static LocalGmWalletGrantCommand WalletIntent(ushort character=1)
    {
        byte[] bytes=Guid.NewGuid().ToByteArray();System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes,character);bytes[2]=0x57;bytes[3]=0x31;
        return new("local",character,10000000,1000000000,new Guid(bytes),"用户授权的独立测试组合钱包发放");
    }
    private static async Task WalletGrant()
    {
        await using var f=await LocalGmGameTests.NewMySql(carry:new WalletCarry());var intent=WalletIntent();var before=f.Assets;var saved=await Facts(f);
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanChange(f.Account,before,[],[],new(Gold:1000000000)));
        async Task<LocalGmOutcome> Run(LocalGmWalletGrantCommand command)=>
            (LocalGmOutcome)f.Apply(await f.Executor().ExecuteAsync(command,f.Context,default)).Outcome!;
        var disabled=await f.Executor(policy:new LocalGmPolicy([])).ExecuteAsync(intent,f.Context,default);
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)disabled.Outcome!).Result);
        foreach(var bad in new[]{intent with {Character=2},intent with {Account="other"},intent with {OperationId=Guid.NewGuid()},
            intent with {CeraAmount=-1},intent with {GoldAmount=(long)int.MaxValue+1},intent with {CeraAmount=0,GoldAmount=0},intent with {Reason=""}})
            Check.Equal(LocalGmStatus.Rejected,(await Run(bad)).Result);
        var plan=await f.Executor().ExecuteAsync(intent,f.Context,default);Check.True(plan.Prepared is not null);plan.Prepared!.Dispose();await f.ColdUnchanged(before);
        Check.Equal(saved,await Facts(f));
        await FailReceiptUpdate(f);
        CheckPrepareFailure(await Run(intent));await f.ColdUnchanged(before);
        Check.Equal(saved,await Facts(f));
        await Sql(f,"DROP TRIGGER gm_receipt_fail");
        Check.Equal(LocalGmStatus.Granted,(await Run(intent)).Result);
        Check.Equal(before.Cera+intent.CeraAmount,f.Assets.Cera);Check.Equal(before.Gold+intent.GoldAmount,f.Assets.Gold);
        Check.True(LocalItemRules.SameAssets(before,f.Assets with {Gold=before.Gold,Cera=before.Cera,AccountRevision=before.AccountRevision,Receipts=before.Receipts}));
        var actual=f.Assets;saved=await Facts(f);CheckStoredReceipts(actual,saved);
        Check.Equal(LocalGmStatus.Replay,(await Run(intent)).Result);await f.ColdUnchanged(actual);
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanChange(f.Account,actual,[],[],new(Gold:1)));
        var paid=LocalAssetMutations.PlanChange(f.Account,actual,[],[],new(Gold:-1));Check.Equal(actual.Gold-1,paid.Gold);
        Check.Equal(LocalGmStatus.Rejected,(await Run(intent with {GoldAmount=1})).Result);await f.ColdUnchanged(actual);
        Check.Equal(LocalGmStatus.Rejected,(await Run(WalletIntent() with {GoldAmount=int.MaxValue})).Result);await f.ColdUnchanged(actual);
        Check.Equal(saved,await Facts(f));
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.ReadColdAssets(f.Account);actual=f.Assets;
        Check.Equal(LocalGmStatus.Replay,(await Run(intent)).Result);await f.ColdUnchanged(actual);
        Check.Equal(saved,await Facts(f));
    }
    private static async Task WalletPipe()
    {
        if(!OperatingSystem.IsWindows())return;
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        await using var fixture=executor.Fixture=await LocalGmGameTests.NewMySql(owner.Id);
        var first=fixture.Account.Selected!;var template=new LocalCharacterTemplate(first.Job,first.Stats,first.StoredResourceHash){Gameplay=first.Gameplay};
        using(var list=await fixture.EntryStore.PrepareSaveAsync(fixture.Account,fixture.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();fixture.Account=list.Proposed;}
        foreach(string name in new[]{"WalletTwo","WalletThree"})
        {using var create=await fixture.EntryStore.PrepareCreateAsync(fixture.Account,name,template,1,default);create.Commit();fixture.Account=create.Proposed;}
        using(var select=await fixture.EntryStore.PrepareSaveAsync(fixture.Account,fixture.Account with {Phase=LocalEntryPhase.TownReady,Selected=fixture.Account.Characters.Single(c=>c.Id==3)},false,default))
        {select.Commit();fixture.Account=select.Proposed;}
        fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);await owner.SubmitAsync(new Seed());
        string root=System.IO.Path.Combine(Program.Work,"operator-wallet-"+Guid.NewGuid().ToString("N"));
        using var service=new LocalGmOperatorService(root,new LocalGmPolicy(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        service.Register(owner);await service.StartAsync(default);
        try
        {
            var intent=WalletIntent(3);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var reply=await LocalGmOperatorService.CallWalletAsync(root,intent,deadline.Token);
            Check.Equal("Granted",reply.Status);Check.True(reply.ReadBack);Check.Equal(intent.CeraAmount,reply.CurrentCera);
            Check.Equal(intent.GoldAmount,reply.CurrentGold);Check.Equal(0L,reply.WalletGrant!.GoldBefore);
            var saved=await Facts(fixture);
            var replay=await LocalGmOperatorService.CallWalletAsync(root,intent,deadline.Token);
            Check.Equal("Replay",replay.Status);Check.True(replay.ReadBack);Check.Equal(reply.CurrentGold,replay.CurrentGold);
            Check.Equal("Forbidden",(await LocalGmOperatorService.CallWalletAsync(root,intent with {Account="other"},deadline.Token)).Status);
            Check.Equal("Rejected",(await LocalGmOperatorService.CallWalletAsync(root,intent with {Character=2},deadline.Token)).Status);
            var actual=await fixture.ReadColdAssets(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token);
            Check.Equal(intent.CeraAmount,actual.Cera);Check.Equal(intent.GoldAmount,actual.Gold);Check.Equal(1,actual.Receipts.Count);
            CheckStoredReceipts(actual,saved);Check.Equal(saved,await Facts(fixture));
        }
        finally{await service.StopAsync(default);}
    }
    private sealed record SeedOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {public string Status=>"OperatorSeed";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Executor : ICommandExecutor
    {
        public LocalGmGameTests.Fixture Fixture=null!;
        public ICommandExecutor? Inner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is Seed
            ?ValueTask.FromResult(new CommandEffect("OperatorSeed",new SeedOutcome(Fixture.Account,Fixture.Assets)))
            :(Inner??Fixture.Executor()).ExecuteAsync(command,context,token);
    }
    private static async Task OperatorPipe()
    {
        if(!OperatingSystem.IsWindows())return;
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        await using var fixture=executor.Fixture=await LocalGmGameTests.NewMySql(owner.Id);await owner.SubmitAsync(new Seed());
        string root=System.IO.Path.Combine(Program.Work,"operator-"+Guid.NewGuid().ToString("N"));
        using var service=new LocalGmOperatorService(root,new LocalGmPolicy(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        service.Register(owner);await service.StartAsync(default);
        try
        {
            var intent=Intent();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var reply=await LocalGmOperatorService.CallAsync(root,intent,deadline.Token);
            Check.Equal("Granted",reply.Status);Check.True(reply.ReadBack);Check.Equal(intent.Amount,reply.CurrentCera);
            var saved=await Facts(fixture);
            var replay=await LocalGmOperatorService.CallAsync(root,intent,deadline.Token);
            Check.Equal("Replay",replay.Status);Check.True(replay.ReadBack);Check.Equal(reply.CurrentCera,replay.CurrentCera);
            var denied=await LocalGmOperatorService.CallAsync(root,intent with {Account="other"},deadline.Token);Check.Equal("Forbidden",denied.Status);
            var changed=await LocalGmOperatorService.CallAsync(root,intent with {Amount=1},deadline.Token);Check.Equal("Rejected",changed.Status);
            var current=owner.Snapshot.Get<LocalAccountSnapshot>()!;var actual=await fixture.ReadColdAssets(current,deadline.Token);
            Check.Equal(intent.Amount,actual.Cera);Check.Equal(1,actual.Receipts.Count);
            CheckStoredReceipts(actual,saved);Check.Equal(saved,await Facts(fixture));
        }
        finally{await service.StopAsync(default);}
    }

    private static Task FailReceiptUpdate(LocalGmGameTests.Fixture f)=>Sql(f,"""
        CREATE TRIGGER gm_receipt_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
        BEGIN
            IF NEW.receipts_json <> _binary '{}' THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic GM receipt rollback';
            END IF;
        END
        """);

    private static void CheckPrepareFailure(LocalGmOutcome outcome)
    {
        Check.Equal(LocalGmStatus.PersistenceFailure,outcome.Result);
        Check.Equal("AssetsPrepare",outcome.Reason);
        Check.True(!outcome.Apply);
    }

    private static async Task Sql(LocalGmGameTests.Fixture f,string text)
    {
        await using var db=await f.OpenMySqlAsync();using var command=db.CreateCommand();
        command.CommandText=text;await command.ExecuteNonQueryAsync();
    }

    private sealed record DurableFacts(long Gold,long Cera,long CharacterRevision,long AccountRevision,
        string GameplayHex,string LegacyReceiptHex,string BaseReceiptHex,string ReceiptHex,long ItemRows,long UidRows);

    private static async Task<DurableFacts> Facts(LocalGmGameTests.Fixture f)
    {
        await using var db=await f.OpenMySqlAsync();using var command=db.CreateCommand();
        command.CommandText="""
            SELECT c.gold,a.cera,c.revision,a.asset_revision,HEX(c.gameplay_json),HEX(c.receipts_json),HEX(r.receipts_json),
                (SELECT COUNT(*) FROM local_item_assets),(SELECT COUNT(*) FROM local_asset_uid_registry)
            FROM local_entry_characters c JOIN local_entry_accounts a ON a.account=c.account
            JOIN local_character_receipts r ON r.character_id=c.id WHERE c.id=@id
            """;
        command.Parameters.AddWithValue("@id",f.Account.Selected!.Id);
        await using var rows=await command.ExecuteReaderAsync();Check.True(await rows.ReadAsync());
        var facts=new DurableFacts(rows.GetInt64(0),rows.GetInt64(1),rows.GetInt64(2),rows.GetInt64(3),rows.GetString(4),rows.GetString(5),
            rows.GetString(6),"",rows.GetInt64(7),rows.GetInt64(8));
        await rows.DisposeAsync();
        return facts with {ReceiptHex=Convert.ToHexString(await ReceiptHistoryTestData.ReadAsync(db,f.Account.Selected!.Id))};
    }

    private static void CheckStoredReceipts(LocalAssetsSnapshot expected,DurableFacts saved)
    {
        var receipts=JsonSerializer.Deserialize<Dictionary<string,LocalRewardReceipt>>(Convert.FromHexString(saved.ReceiptHex))!;
        Check.Equal(expected.Receipts.Count,receipts.Count);
        foreach(var pair in expected.Receipts)Check.True(LocalItemRules.SameReceipt(pair.Value,receipts[pair.Key]));
    }
}
