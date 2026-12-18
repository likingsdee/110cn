using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class BattlePassChannelTownTests
{
    private static readonly DateTimeOffset Now=new(2026,11,18,7,0,0,TimeSpan.Zero);
    private static readonly LocalBattlePassDefinition Season=BattlePassMissionTests.Definition() with
    {
        Schedule=LocalBattlePassSchedule.Permanent,
        Rewards=ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty.Add(1,[new(10,2,0)])
    };
    private static readonly LocalBattlePassExperienceItemDefinition Experience=new(
        new(490709901,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new('B',64)){PvfGiftItem=true},
        500,["seria room"]);
    private sealed class Catalog:ILocalItemTemplates,ILocalBattlePassExperienceItemCatalog,ILocalTownRoutes
    {
        public LocalItemTemplate? Get(uint id)=>id==10?PotionTests.Template(10):id==Experience.Template.TemplateId?Experience.Template:null;
        public LocalBattlePassExperienceItemDefinition? GetBattlePassExperienceItem(uint id)=>id==Experience.Template.TemplateId?Experience:null;
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town is 85 or 59;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass native town guards identify preparation combat placement and resource rejection without asset IO",Guards);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("MySQL Battle Pass special Selected lobby keeps saved town through missions rewards XP rollback and reconnect",()=>Transactions(false));
        yield return("MySQL Battle Pass native raid TownReady lobby keeps saved town through missions rewards XP rollback and reconnect",()=>Transactions(true));
    }
    private sealed class ReadStore(LocalAssetsSnapshot assets):ILocalAssetsStore
    {
        public int Reads {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {Reads++;return Task.FromResult(assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new InvalidOperationException("A town guard must not prepare a write");
    }
    private static LocalCharacter Character()=>new(1,0,"BattlePassLobby",0,100,0,0,
        new(ImmutableDictionary<string,long>.Empty.Add("hp_max",1000).Add("mp_max",1000).Add("inventory_limit",60000)),
        39,0,2000,240,5,0,new('A',64))
    {
        Gameplay=LocalGameplayProfile.Empty with
        {
            Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100},
            Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3149,1).Add(8935,1).Add(12167,1).Add(12312,1).Add(12422,1)}
        }
    };
    private static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelState channel,params IModuleState[] extras)
        =>new(account.OwnerGuid,new(true,0,null,new IModuleState[]{account,assets,channel}.Concat(extras).ToImmutableDictionary(row=>row.GetType())));
    private static async Task Guards()
    {
        var character=Character();var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var channel=new LocalChannelState(LocalChannelKind.Prey,true,new(59,1,500,330,5)){SelectionGeneration=7};
        var raid=new LocalRaidState(account.OwnerGuid,account.Epoch,character.Id,7,Guid.NewGuid(),1,3,LocalRaidMode.Normal,
            LocalRaidPhase.Recruiting,[],1,character.Id,[character.Id],new('A',64));
        var store=new ReadStore(assets);var catalog=new Catalog();
        var executor=new LocalBattlePassExecutor(store,Season,catalog,new FoundationExecutor(),()=>Now);
        var action=new LocalBattlePassSocialReadCommand();
        foreach(var phase in new[]{LocalRaidPhase.Preparing,LocalRaidPhase.Running})
            await Rejected(Context(account,assets,channel,raid with {Phase=phase}),"raid="+phase);
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,character.Id,LocalDungeonPhase.Ready,1,[]){RunId=Guid.NewGuid()};
        await Rejected(Context(account,assets,channel,run),"dungeon=Ready");
        await Rejected(Context(account,assets,channel with {Ready=false}),"ready=False");
        await Rejected(Context(account,assets,channel with {PendingPlacement=true}),"pending=True");
        var dead=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=0}}};
        await Rejected(Context(account with {Selected=dead,Characters=[dead]},assets,channel),"hp=0");
        var oculusChannel=channel with {Kind=LocalChannelKind.Oculus,Position=new(81,1,500,330,5)};
        var party=new LocalOculusState(account.OwnerGuid,account.Epoch,character.Id,7,Guid.NewGuid(),1,0,LocalOculusPhase.Starting,0,[],0,new('A',64))
            {Members=[character.Id]};
        await Rejected(Context(account,assets,oculusChannel,party),"oculus=Starting");
        Check.Equal(0,store.Reads);
        var missing=new LocalBattlePassExecutor(store,null,catalog,new FoundationExecutor());
        var unavailable=(LocalBattlePassOutcome)(await missing.ExecuteAsync(action,Context(account,assets,channel),default)).Outcome!;
        Check.Equal("Battle Pass resources are unavailable",unavailable.Reason);Check.Equal(0,store.Reads);
        // Recruiting is a usable native town. Query-only social initialization
        // retains its explicit read contract even while a party starts.
        foreach(var input in new[]{(action,Context(account,assets,channel,raid)),
            (new LocalBattlePassSocialReadCommand(QueryOnly:true),Context(account,assets,channel,raid with {Phase=LocalRaidPhase.Preparing}))})
            Check.Equal("SocialRead",((LocalBattlePassOutcome)(await executor.ExecuteAsync(input.Item1,input.Item2,default)).Outcome!).Status);
        Check.Equal(2,store.Reads);
        async Task Rejected(CommandContext context,string reason)
        {
            var effect=await executor.ExecuteAsync(action,context,default);var outcome=(LocalBattlePassOutcome)effect.Outcome!;
            Check.Equal("Rejected",outcome.Status);Check.True(effect.Prepared is null&&outcome.StateChanges.IsEmpty);
            Check.True(outcome.Reason?.Contains(reason,StringComparison.Ordinal)==true,"Missing town guard detail "+reason+": "+outcome.Reason);
        }
    }
    private static async Task Transactions(bool native)
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var catalog=new Catalog();
        var character=f.Account.Selected!;
        await f.Save(character with {Level=100,Gameplay=character.Gameplay with
            {Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.SetItem(8935,1).SetItem(12392,1)}}});
        var granted=LocalAssetMutations.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(Experience.Template,2,Now));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        var phase=native?LocalEntryPhase.TownReady:LocalEntryPhase.Selected;
        if(f.Account.Phase!=phase)
        {
            using var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=phase},false,default);
            select.Commit();f.Account=select.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        }
        var special=LocalSpecialChannelRules.Find(73)!;
        var channel=new LocalChannelState(native?LocalChannelKind.Prey:LocalChannelKind.SpecialLobby,true,
            new(native?(ushort)59:special.Town,0,500,330,5)){SelectionGeneration=11,SpecialChannelId=native?(ushort)0:special.Id};
        ((MySqlStateStore)f.AssetsStore).BindBattlePassDefinition(Season,()=>Now);
        var executor=new LocalBattlePassExecutor(f.AssetsStore,Season,catalog,new FoundationExecutor(),()=>Now,catalog,catalog);
        var saved=LocalTownRules.Point(f.Account.Selected!);LocalBattlePassExperienceItemReplay? replay=null;
        CommandContext Ctx()=>Context(f.Account,f.Assets,channel,replay is null?[]:[replay]);
        async Task<IModuleOutcome> Execute(SessionCommand command)
        {
            var effect=await executor.ExecuteAsync(command,Ctx(),default);using var prepared=effect.Prepared;
            var result=(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            foreach(var state in result.StateChanges)switch(state)
            {case LocalAccountSnapshot next:f.Account=next;break;case LocalAssetsSnapshot next:f.Assets=next;break;case LocalBattlePassExperienceItemReplay next:replay=next;break;}
            Check.Equal(phase,f.Account.Phase);Check.Equal(saved,LocalTownRules.Point(f.Account.Selected!));return result;
        }
        Check.Equal("MissionsRefreshed",(await Execute(new LocalBattlePassMissionRefreshCommand())).Status);
        for(int i=0;i<2;i++)Check.Equal("ShopVisited",(await Execute(new LocalBattlePassShopVisitCommand())).Status);
        Check.Equal("MissionClaimed",(await Execute(new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Daily,2))).Status);
        string facts=await f.ReadFactsAsync();var premium=f.Account.Premium;
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_channel_pass BEFORE UPDATE ON local_account_battle_pass FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='channel pass rollback'");
        try{Check.Equal("PersistenceFailure",(await Execute(new LocalBattlePassClaimCommand(new(0,0,1)))).Status);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_channel_pass");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.Equal(premium,f.Account.Premium);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        Check.Equal("Claimed",(await Execute(new LocalBattlePassClaimCommand(new(0,0,1)))).Status);
        Check.Equal(2U,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).Count);
        var request=new LocalBattlePassExperienceItemCommand(25,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==Experience.Template.TemplateId).Slot,0);
        Check.Equal("Used",(await Execute(request)).Status);Check.Equal("Replay",(await Execute(request)).Status);
        Check.Equal(700,f.Account.Premium.BattlePass.Experience);
        Check.Equal(1U,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==Experience.Template.TemplateId).Count);
        var previousAccount=f.Account;var previousAssets=f.Assets;
        var scene=LocalChannelTownScene.CaptureTown(Ctx(),f.Account)!;
        var oldPlan=LocalBattlePassMissionRules.PlanShopVisit(f.Account,f.Assets,Season,Now,scene);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(previousAccount.Premium,f.Account.Premium);Check.Equal(saved,LocalTownRules.Point(f.Account.Selected!));
        Check.True(LocalBattlePassRules.Claimed(f.Account.Premium.BattlePass,1,0));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var stale=await f.AssetsStore.PrepareBattlePassMissionAsync(previousAccount,previousAssets,oldPlan,default);});
        Check.Equal(700,f.Account.Premium.BattlePass.Experience);
    }
}
