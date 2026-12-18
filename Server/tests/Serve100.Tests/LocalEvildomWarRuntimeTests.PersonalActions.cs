using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEvildomWarRuntimeTests
{
    private static async Task PersonalActions()
    {
        await using var f=await Fixture.Create(2);await f.Run();await f.Select();await f.Enter();await f.Load();
        var player=f.Players[0];var snapshot=player.Session.Snapshot;var run=snapshot.Get<LocalDungeonState>()!;
        SessionCommand[] requests=[new LocalSkillMaterialConsumeCommand(1,0,0,1,[new(2,367,3037,1)]),
            new LocalEquipmentMaterialConsumeCommand(2,0,0,0,[new(3,367,3037,1)]),
            new LocalPotionUseCommand(3,65,0,0,100),
            new LocalSpecialAssetsReadCommand(),new LocalEquipmentDurabilityCommand(4,12),
            new LocalAssetsMoveCommand(new(0,0,9,0,1,3,12,0,0,uint.MaxValue,0,0))];
        var probe=new PersonalProbe();var guard=new LocalPartyDungeonGuardExecutor(probe);
        foreach(var request in requests)
        {
            var result=await guard.ExecuteAsync(request,new(player.Session.Id,snapshot),default);
            Check.Equal("PersonalOwnerReached",result.Name);
        }
        Check.Equal(requests.Length,probe.Calls);
        foreach(var invalid in new[]{run with {EvildomWarProof=null},
            run with {EvildomWarProof=run.EvildomWarProof! with {Owner=Guid.NewGuid()}},
            run with {EvildomWarProof=run.EvildomWarProof! with {SceneRunId=Guid.NewGuid()}}})
        {
            await player.Publish(invalid);
            foreach(var request in requests)
            {
                var result=await guard.ExecuteAsync(request,new(player.Session.Id,player.Session.Snapshot),default);
                Check.Equal("Rejected",result.Outcome!.Status);Check.True(result.Outcome.StateChanges.IsEmpty);
                Check.True(request switch
                {
                    LocalCommerceCommand=>result.Outcome is LocalCommerceOutcome,
                    LocalPotionUseCommand=>result.Outcome is LocalPotionOutcome,
                    LocalAssetsMoveCommand=>result.Outcome is LocalAssetsOutcome,
                    LocalSpecialAssetsReadCommand=>result.Outcome is LocalSpecialAssetsOutcome,
                    LocalEquipmentDurabilityCommand=>result.Outcome is LocalEquipmentDurabilityOutcome,
                    _=>false
                });
            }
        }
        Check.Equal(requests.Length,probe.Calls);
        await player.Publish(run,player.Channel with {SelectionGeneration=player.Channel.SelectionGeneration+1});
        foreach(var command in requests)
            Check.Equal("Rejected",(await guard.ExecuteAsync(command,new(player.Session.Id,player.Session.Snapshot),default)).Outcome!.Status);
        Check.Equal(requests.Length,probe.Calls);
        await player.Publish(run,snapshot.Get<LocalChannelState>()!);
        var owner=new LocalPartyDungeonGuardExecutor(new LocalCommerceExecutor(new PersonalRejectStore(),
            CommerceTests.FixtureCatalog(),new PersonalItems(),new FoundationExecutor()));
        var context=new CommandContext(player.Session.Id,player.Session.Snapshot);
        var rejected=await owner.ExecuteAsync(requests[0],context,default);
        Check.True(rejected.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected,Reason:"fixture read refusal"});
        Check.True(rejected.Outcome!.StateChanges.IsEmpty&&rejected.Prepared is null);
        foreach(SessionCommand independent in new SessionCommand[]{new LocalDungeonMoveCommand(1,0),
            new LocalDungeonDeathCommand(402,1,[]),new LocalDungeonFreeCardCommand()})
            Check.Equal("Rejected",(await guard.ExecuteAsync(independent,context,default)).Outcome!.Status);
        Check.Equal(requests.Length,probe.Calls);
        await using var cn=await LocalEvildomChallengeTests.Fixture.Create();await cn.Enter();
        for(int i=0;i<cn.Players.Count;i++)Check.True((await cn.Send(i,new LocalDungeonLoadedCommand())).Accepted);
        var native=cn.Players[0];
        foreach(var command in requests)
            Check.Equal("PersonalOwnerReached",(await guard.ExecuteAsync(command,new(native.Session.Id,native.Session.Snapshot),default)).Name);
        Check.Equal(requests.Length*2,probe.Calls);
        var cnChannel=native.Session.Snapshot.Get<LocalChannelState>()!;
        await native.Publish(cnChannel with {SelectionGeneration=cnChannel.SelectionGeneration+1});
        foreach(var command in requests)
            Check.Equal("Rejected",(await guard.ExecuteAsync(command,new(native.Session.Id,native.Session.Snapshot),default)).Outcome!.Status);
        Check.Equal(requests.Length*2,probe.Calls);
    }
    private static async Task PersonalRejectedActions()
    {
        await using var f=await Fixture.Create(2);await f.Run();await f.Select();await f.Enter();await f.Load();
        var player=f.Players[0];var probe=new PersonalProbe();var guard=new LocalPartyDungeonGuardExecutor(probe);
        var move=new LocalAssetMove(0,0,9,0,1,3,12,0,0,uint.MaxValue,0,0);
        SessionCommand[] requests=[new LocalAssetsMoveCommand(move with {DestinationList=2}),new LocalInventorySortCommand(0,0),
            new LocalSpecialAssetsMoveCommand(move),new LocalRuneUnequipCommand(7,0),new LocalMidsummer2021Command(8,0)];
        foreach(var command in requests)
        {
            var effect=await guard.ExecuteAsync(command,new(player.Session.Id,player.Session.Snapshot),default);
            Check.True(effect.Outcome?.Status=="Rejected");Check.True(effect.Prepared is null&&effect.Outcome!.StateChanges.IsEmpty);
            Check.True(command switch
            {
                LocalAssetsMoveCommand or LocalInventorySortCommand=>effect.Outcome is LocalAssetsOutcome,
                LocalSpecialAssetsMoveCommand or LocalRuneSocketCommand=>effect.Outcome is LocalSpecialAssetsOutcome,
                LocalMidsummer2021Command=>effect.Outcome is LocalMidsummer2021Outcome,
                _=>false
            });
        }
        Check.Equal(0,probe.Calls);
    }
    private static async Task PersonalServiceOwners()
    {
        await using var f=await Fixture.Create(2);await f.Run();await f.Select();await f.Enter();await f.Load();
        var player=f.Players[0];var snapshot=player.Session.Snapshot;
        var context=new CommandContext(player.Session.Id,snapshot);
        var run=snapshot.Get<LocalDungeonState>()!;var now=DateTimeOffset.UtcNow;
        var info=new LocalPartyDungeonGuardExecutor(new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates()));
        foreach(var member in f.Players)
        {
            var result=await info.ExecuteAsync(new LocalCharacterInfoCommand(),new(member.Session.Id,member.Session.Snapshot),default);
            Check.True(result.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.CharacterInfo}&&result.Prepared is null);
        }
        foreach(var invalid in new IModuleState[]{run with {Phase=LocalDungeonPhase.Loading},run with {EvildomWarProof=null},
            run with {InitializedRooms=[]},player.Channel with {SelectionGeneration=player.Channel.SelectionGeneration+1},
            new LocalTownRecovery(run.Owner,run.Epoch,run.CharacterId,run.RunId){RaidChannel=72}})
        {
            var changed=snapshot with {Modules=snapshot.Modules!.SetItem(invalid.GetType(),invalid)};
            var result=await info.ExecuteAsync(new LocalCharacterInfoCommand(),new(player.Session.Id,changed),default);
            Check.True(result.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.InvalidPhase}&&result.Prepared is null,invalid.GetType().Name);
        }
        var deadlines=LocalServiceDeadlines.Empty.With(3,now.AddDays(1).ToUnixTimeSeconds())
            .With(4,now.AddDays(1).ToUnixTimeSeconds()).With(6,now.AddDays(1).ToUnixTimeSeconds());
        var character=player.Account.Selected! with {Stats=AvatarServiceTestSeed.Empty().Account.Selected!.Stats};
        var premium=player.Account.Premium with {Services=deadlines};
        var account=player.Account with {Selected=character,Characters=[character],Premium=premium};
        var assets=snapshot.Get<LocalAssetsSnapshot>()! with {Premium=premium};
        var catalog=CommerceTests.FixtureCatalog();
        Check.Equal((byte)1,LocalSevenBuffRules.Plan(account,assets,run,now).Character.Gameplay.CharacterServices.Slot3);
        Check.Equal((uint)character.Stats.Get("hp_max"),LocalHpMpRecoveryRules.Plan(account,assets,run,now).Character.Gameplay.Progression.Hp);
        Check.True(LocalAutomaticRepairRules.Plan(account,assets,new(1),run,catalog,now).Targets.IsEmpty);
        Check.Equal(LocalPetClockMode.Spending,LocalPetCareRules.Mode(account,run));
        var noProof=run with {EvildomWarProof=null};
        Check.Throws<InvalidDataException>(()=>LocalSevenBuffRules.Plan(account,assets,noProof,now));
        Check.Throws<InvalidDataException>(()=>LocalHpMpRecoveryRules.Plan(account,assets,noProof,now));
        Check.Throws<InvalidDataException>(()=>LocalAutomaticRepairRules.Plan(account,assets,new(1),noProof,catalog,now));
        Check.Equal(LocalPetClockMode.Paused,LocalPetCareRules.Mode(account,noProof));
        var crystal=new LocalCrystalContractExecutor(f.Store,new FoundationExecutor());
        var request=new LocalCrystalSelectionCommand(1,byte.MaxValue);
        Check.Equal("Replay",(await crystal.ExecuteAsync(request,context,default)).Outcome!.Status);
        await player.Publish(noProof);
        Check.Equal("Rejected",(await crystal.ExecuteAsync(request,new(player.Session.Id,player.Session.Snapshot),default)).Outcome!.Status);
        await AssetsTests.VerifySharedEquipmentMove(snapshot);
    }
    private sealed class PersonalProbe:ICommandExecutor
    {
        public int Calls {get;private set;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new CommandEffect("PersonalOwnerReached"));}
    }
    private sealed class PersonalItems:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed class PersonalRejectStore:ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)
            =>throw new InvalidDataException("fixture read refusal");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("No write expected");
    }
}
