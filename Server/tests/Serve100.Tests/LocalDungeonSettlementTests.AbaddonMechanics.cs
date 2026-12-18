using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<LocalDungeonCombatOutcome> AbaddonKill(Fixture fixture,ushort actor)
        =>(LocalDungeonCombatOutcome)fixture.Apply(await Combat(fixture,Death(actor,fixture.Account.Selected!.Id))).Outcome!;
    private static LocalAbaddonHpCommand AbaddonHp(uint actor,uint monster,long hp)
    {
        var body=new byte[18];BinaryPrimitives.WriteUInt16LittleEndian(body,1);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),actor);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6),monster);BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(10),hp);
        return new(1,actor,monster,hp,body.ToImmutableArray());
    }
    internal static async Task AbaddonMechanics()
    {
        await using var f=await AbaddonFixture("abaddon-clock");var clock=new CardClock();
        var executor=new LocalAbaddonMechanicsExecutor(f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()),clock);
        async Task<LocalAbaddonMechanicsOutcome> Submit(SessionCommand command)=>(LocalAbaddonMechanicsOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        Check.Equal("Rejected",(await Submit(new LocalAbaddonTimerCommand())).Status);
        await AbaddonExecute(f,new LocalDungeonEnterCommand(100000157,true,0));
        Check.Equal("Rejected",(await Submit(new LocalAbaddonTimerCommand())).Status);
        await AbaddonExecute(f,new LocalDungeonLoadedCommand());
        Check.Equal("Started",(await Submit(new LocalAbaddonTimerCommand())).Status);long revision=f.Assets.Revision;
        clock.Tick=10000;Check.Equal("Ignored",(await Submit(new LocalAbaddonTimerCommand())).Status);
        Check.Equal(10000U,LocalAbaddonMechanicsRules.Remaining(f.Run.AbaddonClock!,clock.Tick,1000));Check.Equal(revision,f.Assets.Revision);
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);
        Check.Equal("Rejected",(await Submit(AbaddonHp(actor+1U,1,100))).Status);
        Check.Equal("Rejected",(await Submit(AbaddonHp(actor,2,100))).Status);
        Check.Equal("Rejected",(await Submit(AbaddonHp(actor,1,-1))).Status);
        var hp=AbaddonHp(actor,1,750);Check.Equal("Rejected",(await Submit(hp with {Hp=749})).Status);
        Check.Equal("HpObserved",(await Submit(hp)).Status);Check.Equal(60000U,f.Run.AbaddonClock!.Remaining);
        clock.Tick=20000;Check.Equal("Ignored",(await Submit(hp)).Status);Check.Equal(50000U,LocalAbaddonMechanicsRules.Remaining(f.Run.AbaddonClock,clock.Tick,1000));
        Check.Equal(revision,f.Assets.Revision);
        var before=f.Run;var after=LocalAbaddonMechanicsRules.Killed(before,before,new(1,125,0),false,clock.Tick,1000);
        Check.Equal(51500U,after.AbaddonClock!.Remaining);
        var rules=before.Definition!.AbaddonMechanics! with {Symbols=[new(before.Room!.X,before.Room.Y,1)]};
        var symbolRun=before with {Definition=before.Definition with {AbaddonMechanics=rules}};
        Check.Equal((byte)1,LocalAbaddonMechanicsRules.Killed(symbolRun,symbolRun,new(1,125,0),true,clock.Tick,1000).AbaddonSymbols);
        await Sql(f,"CREATE TRIGGER abort_abaddon_timeout BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='timeout rollback'");
        Check.Equal("Rejected",(await Submit(new LocalAbaddonTimeoutCommand())).Status);Check.True(!LocalAbaddonMechanicsRules.Failed(f.Run));Check.Equal(revision,f.Assets.Revision);
        await Sql(f,"DROP TRIGGER abort_abaddon_timeout");
        clock.Tick=76999;Check.Equal("Ignored",(await Submit(new LocalAbaddonClockCommand(f.Run.RunId))).Status);
        clock.Tick=77000;Check.Equal("Failed",(await Submit(new LocalAbaddonClockCommand(f.Run.RunId))).Status);
        Check.True(LocalAbaddonMechanicsRules.Failed(f.Run));Check.Equal(revision+1,f.Assets.Revision);
        Check.Equal("Ignored",(await Submit(new LocalAbaddonTimeoutCommand())).Status);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await AbaddonKill(f,actor)).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await AbaddonExecute(f,new LocalDungeonMoveCommand(1,0))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
        clock.Tick=79999;Check.Equal("Ignored",(await Submit(new LocalAbaddonClockCommand(f.Run.RunId))).Status);
        clock.Tick=80000;var returned=(LocalRevivalOutcome)f.Apply(await executor.ExecuteAsync(new LocalAbaddonClockCommand(f.Run.RunId),f.Context,default)).Outcome!;
        Check.Equal(LocalRevivalStatus.Returned,returned.Result);Check.Equal(LocalDungeonState.Empty,f.Run);Check.True(f.Recovery is not null);
        var cold=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(1,cold.Receipts.Keys.Count(key=>key.StartsWith("abaddon-timeout:",StringComparison.Ordinal)));
        await AbaddonReturn(f);await AbaddonExecute(f,new LocalDungeonEnterCommand(100000157,true,0));await AbaddonExecute(f,new LocalDungeonLoadedCommand());
        long now=Stopwatch.GetTimestamp();var revival=new LocalRevivalExecutor(f.Store,new FoundationExecutor(),()=>now);long coins=f.Assets.Coin;
        f.Apply(await revival.ExecuteAsync(new LocalPlayerDeathCommand(1,1,0),f.Context,default));now+=(long)(3.5*Stopwatch.Frequency);
        Check.Equal(LocalRevivalStatus.Revived,((LocalRevivalOutcome)f.Apply(await revival.ExecuteAsync(new LocalCoinRevivalCommand(f.Account.Selected!.Id),f.Context,default)).Outcome!).Result);
        Check.Equal(coins,f.Assets.Coin);
        Check.Equal(LocalRevivalStatus.Replay,((LocalRevivalOutcome)f.Apply(await revival.ExecuteAsync(new LocalCoinRevivalCommand(f.Account.Selected!.Id),f.Context,default)).Outcome!).Result);
    }
    internal static async Task AbaddonMail()
    {
        await using var f=await AbaddonFixture("abaddon-floor-mail");await AbaddonExecute(f,new LocalDungeonEnterCommand(100000157,true,0));await AbaddonExecute(f,new LocalDungeonLoadedCommand());
        for(byte x=0;x<=5;x++)
        {
            if(x!=0){await AbaddonExecute(f,new LocalDungeonMoveCommand(x,0));await AbaddonExecute(f,new LocalDungeonLoadedCommand());}
            if(x<5)await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
        }
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);long revision=f.Assets.Revision;
        await Sql(f,"CREATE TRIGGER abort_abaddon_floor BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%abaddon-floor-mail:%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='floor rollback'; END IF; END");
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await AbaddonKill(f,actor)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.IsEmpty&&!f.Run.DeadActors.Contains(actor));
        await Sql(f,"DROP TRIGGER abort_abaddon_floor");
        Check.Equal(LocalDungeonCombatStatus.Accepted,(await AbaddonKill(f,actor)).Result);var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single();
        Check.Equal(490014289U,mail.Attachments.Single().Asset.Template.TemplateId);Check.Equal(10U,mail.Attachments.Single().Asset.Count);
        Check.True(mail.Attachments[0].Asset.InstanceId!=Guid.Empty);revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,(await AbaddonKill(f,actor)).Result);Check.Equal(revision,f.Assets.Revision);
        var saved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);var cold=await f.Store.ReadAssetsAsync(saved,default);
        Check.Equal(mail.Attachments[0].Asset.InstanceId,saved.Selected!.Gameplay.Mailbox.Mails.Single().Attachments[0].Asset.InstanceId);
        var history=(await f.Store.ReadAbaddonHistoryAsync(saved,default)).Single();
        var claim=LocalAbaddonMailRules.ReadFloor(history,cold.Receipts[LocalAbaddonMailRules.FloorKey(f.Run.AbaddonEntry!.Day,5)]);
        LocalAbaddonMailRules.RequireMail(saved.Selected!,claim.Mail);
        var transfer=LocalMailboxRules.ClaimIntoInventory(saved,cold,[mail.Attachments[0].ClaimId]);
        var character=saved.Selected! with {Gameplay=saved.Selected.Gameplay with {Mailbox=transfer.Claim.Mailbox}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(saved,cold,character,transfer.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(mail.Attachments[0].Asset.InstanceId,LocalItemRules.All(f.Assets).Single(item=>item.Template.TemplateId==490014289).InstanceId);
        LocalAbaddonMailRules.RequireMail(f.Account.Selected!,claim.Mail);
        await AbaddonReturn(f);await AbaddonExecute(f,new LocalDungeonEnterCommand(100000158,true,0));await AbaddonExecute(f,new LocalDungeonLoadedCommand());await AbaddonClear(f);
        Check.Equal(6,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);Check.Equal(6,f.Assets.Receipts.Keys.Count(key=>key.StartsWith("abaddon-floor-mail:",StringComparison.Ordinal)));
        Check.Equal(80U,f.Account.Selected.Gameplay.Mailbox.Mails.SelectMany(letter=>letter.Attachments).Aggregate(0U,(sum,a)=>sum+a.Asset.Count));
        await using var full=await AbaddonFixture("abaddon-full-mail");var mailbox=LocalMailboxState.Empty;
        for(int i=0;i<100;i++)mailbox=LocalMailboxRules.Deliver(full.Account.Selected!.Id,mailbox,"capacity:"+i,new("系统","容量","容量",0,[]),1).Next;
        var fullCharacter=full.Account.Selected! with {Gameplay=full.Account.Selected.Gameplay with {Mailbox=mailbox}};
        using(var write=await full.Store.PrepareGameplayChangeAsync(full.Account,full.Assets,fullCharacter,full.Assets,default))
        {write.Commit();full.Account=write.ProposedAccount;full.Assets=write.ProposedAssets;}
        await AbaddonExecute(full,new LocalDungeonEnterCommand(100000159,true,0));await AbaddonExecute(full,new LocalDungeonLoadedCommand());await AbaddonClear(full);
        await Execute(full,Confirmation(LocalDungeonNavigation.ActorBase(full.Run),full.Account.Selected!.Id));revision=full.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(full,Play())).Result);Check.Equal(revision,full.Assets.Revision);
        Check.True(!full.Assets.Receipts.ContainsKey(LocalAbaddonRules.RewardKey(full.Run.AbaddonEntry!.Day)));
    }
}
