using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static partial class LocalGmCeraTests
{
    private static async Task WisdomSupply()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        await using var f=executor.Fixture=await LocalGmGameTests.NewMySql(owner.Id);
        var c=f.Account.Selected!;
        await f.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=84,FatigueLimit=156}}},f.Assets);
        var template=new LocalItemTemplate(LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('A',64));
        // The executor's ordinary synthetic template resolver does not own this ID.
        var command=new LocalGmWisdomSupplyCommand("local",1,1000,Guid.Parse("31530001-1234-5678-9876-123456789abc"),"用户授权测试补给");
        var game=new LocalGmExecutor(f.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),id=>id==LocalWisdomRules.Ticket?template:null,new(["local"]),new FoundationExecutor());
        async Task<LocalGmOutcome> Run(LocalGmWisdomSupplyCommand intent)=>
            (LocalGmOutcome)f.Apply(await game.ExecuteAsync(intent,f.Context,default)).Outcome!;
        var before=f.Assets;var beforeCharacter=f.Account.Selected!;var saved=await Facts(f);
        var forbidden=new LocalGmExecutor(f.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),_=>template,new([]),new FoundationExecutor());
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)(await forbidden.ExecuteAsync(command,f.Context,default)).Outcome!).Result);
        await f.ColdUnchanged(before);
        var discarded=await game.ExecuteAsync(command,f.Context,default);discarded.Prepared!.Dispose();await f.ColdUnchanged(before);
        Check.Equal(saved,await Facts(f));
        await Sql(f,"""
            CREATE TRIGGER fail_wisdom_supply BEFORE INSERT ON local_item_assets FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic Wisdom supply rollback'
            """);
        CheckPrepareFailure(await Run(command));await f.ColdUnchanged(before);
        Check.Equal((ushort)84,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(saved,await Facts(f));
        await Sql(f,"DROP TRIGGER fail_wisdom_supply");
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);var committed=f.Assets;
        Check.Equal((ushort)156,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(1000u,LocalItemRules.All(committed).Single(i=>i.Template.TemplateId==LocalWisdomRules.Ticket).Count);
        Check.Equal(before.Receipts.Count+1,committed.Receipts.Count);
        Check.Equal(beforeCharacter.Gameplay.Quests,f.Account.Selected.Gameplay.Quests);
        var granted=await Facts(f);CheckStoredReceipts(committed,granted);
        Check.Equal(saved.ItemRows+1,granted.ItemRows);Check.Equal(saved.UidRows+1,granted.UidRows);
        Check.Equal((ushort)156,JsonSerializer.Deserialize<LocalGameplayProfile>(Convert.FromHexString(granted.GameplayHex))!.Progression.Fatigue);
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);await f.ColdUnchanged(committed);
        foreach(var invalid in new[]{command with {StoneCount=999},command with {Character=2},command with {Reason="changed"},command with {OperationId=Guid.NewGuid()},command with {StoneCount=0},command with {StoneCount=10001}})
            Check.Equal(LocalGmStatus.Rejected,(await Run(invalid)).Result);
        await f.ColdUnchanged(committed);
        Check.Equal(granted,await Facts(f));
        await f.Save(f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with
            {Progression=f.Account.Selected.Gameplay.Progression with {Fatigue=148}}},f.Assets);
        saved=await Facts(f);Check.Equal(granted.ReceiptHex,saved.ReceiptHex);
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);Check.Equal((ushort)148,f.Account.Selected!.Gameplay.Progression.Fatigue);
        await f.ColdUnchanged(f.Assets);
        using(var login=await f.EntryStore.PrepareLoginAsync(owner.Id,default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.ReadColdAssets(f.Account);
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);Check.Equal((ushort)148,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(saved,await Facts(f));
        if(OperatingSystem.IsWindows())
        {
            executor.Inner=game;await owner.SubmitAsync(new Seed());
            string root=System.IO.Path.Combine(Program.Work,"operator-supply-"+Guid.NewGuid().ToString("N"));
            using var service=new LocalGmOperatorService(root,new(["local"]),NullLogger<LocalGmOperatorService>.Instance);
            service.Register(owner);await service.StartAsync(default);
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var next=command with {OperationId=Guid.Parse("31530001-2345-6789-9876-123456789abc"),StoneCount=5};
                var reply=await LocalGmOperatorService.CallWisdomSupplyAsync(root,next,deadline.Token);
                Check.Equal("Granted",reply.Status);Check.True(reply.ReadBack);Check.Equal((ushort)156,reply.CurrentFatigue);
                Check.Equal(5u,reply.WisdomSupply!.StoneCount);
                var supplied=await Facts(f);
                var replay=await LocalGmOperatorService.CallWisdomSupplyAsync(root,next,deadline.Token);
                Check.Equal("Replay",replay.Status);Check.True(replay.ReadBack);
                Check.Equal("Forbidden",(await LocalGmOperatorService.CallWisdomSupplyAsync(root,next with {Account="other"},deadline.Token)).Status);
                var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
                var actual=await f.ReadColdAssets(account,deadline.Token);
                Check.Equal(1005u,LocalItemRules.All(actual).Single(i=>i.Template.TemplateId==LocalWisdomRules.Ticket).Count);
                CheckStoredReceipts(actual,supplied);Check.Equal(supplied,await Facts(f));
                Check.Equal(saved.UidRows,supplied.UidRows);
            }
            finally{await service.StopAsync(default);}
        }
    }
}
