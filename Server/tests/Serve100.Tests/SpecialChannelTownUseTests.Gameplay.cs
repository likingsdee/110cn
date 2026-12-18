using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialChannelTownUseTests
{
    private static readonly string Hash=new('A',64);

    private sealed class CloneCatalog:ILocalAvatarCloneCatalog
    {
        private readonly Dictionary<uint,LocalAvatarCloneTemplate> _rows=new()
        {
            [100]=new(100,Hash,0,false),
            [201]=new(201,Hash,0,true)
        };
        public LocalAvatarCloneTemplate? Get(uint id)=>_rows.GetValueOrDefault(id);
    }

    private sealed class AuraCatalog:ILocalAuraSkinCatalog
    {
        public LocalItemTemplate? Source {get;}=new(LocalAuraSkinRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash);
        public LocalItemTemplate? PetSource(uint id)=>id==490703887
            ?new(490703887,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash){PvfGiftItem=true}
            :null;
    }

    private sealed class SortCatalog:ILocalInventorySortCatalog
    {
        public LocalInventorySortMetadata? Get(LocalInventorySortSource source)=>new((int)(source.TemplateId%10),"equipment");
    }

    private sealed class ExperienceCatalog(LocalBattlePassExperienceItemDefinition item):ILocalBattlePassExperienceItemCatalog,ILocalItemTemplates
    {
        public LocalBattlePassExperienceItemDefinition? GetBattlePassExperienceItem(uint id)=>id==item.Template.TemplateId?item:null;
        public LocalItemTemplate? Get(uint id)=>id==10?Potion:id==item.Template.TemplateId?item.Template:null;
    }

    private sealed class SpecialTownRoutes:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }

    private static async Task ExecuteSqliteAsync(string path,string sql)
    {
        await using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path}.ToString());
        await db.OpenAsync();
        await using var cmd=db.CreateCommand();
        cmd.CommandText=sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task SeedSqliteCharacterAsync(LocalGmGameTests.Fixture f,SqliteStateStore store,LocalCharacter character)
    {
        string gameplayJson=System.Text.Json.JsonSerializer.Serialize(character.Gameplay);
        await using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path}.ToString());
        await db.OpenAsync();
        await using var cmd=db.CreateCommand();
        cmd.CommandText="UPDATE local_entry_characters SET level=$level,town=$town,area=$area,x=$x,y=$y,direction=$dir,gameplay_json=$gp WHERE id=$id; UPDATE local_entry_accounts SET phase=2 WHERE account='local';";
        cmd.Parameters.AddWithValue("$level",character.Level);
        cmd.Parameters.AddWithValue("$town",character.Town);
        cmd.Parameters.AddWithValue("$area",character.Area);
        cmd.Parameters.AddWithValue("$x",character.X);
        cmd.Parameters.AddWithValue("$y",character.Y);
        cmd.Parameters.AddWithValue("$dir",character.Direction);
        cmd.Parameters.AddWithValue("$gp",gameplayJson);
        cmd.Parameters.AddWithValue("$id",character.Id);
        await cmd.ExecuteNonQueryAsync();
        f.Account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await store.ReadAssetsAsync(f.Account,default);
    }

    private static async Task<(LocalGmGameTests.Fixture F,SqliteStateStore Store)> CreateSqliteSpecialLobbyAsync(
        string name,ushort channelId,byte level=100)
    {
        var f=await LocalGmGameTests.New(name,weight:60000);
        var store=(SqliteStateStore)f.EntryStore;
        var definition=LocalSpecialChannelRules.Find(channelId)!;
        var cleared=ImmutableDictionary<ushort,byte>.Empty.SetItem(3149,1);
        if(definition.RequiredQuest!=0)cleared=cleared.SetItem(definition.RequiredQuest,1);
        var character=f.Account.Selected! with
        {
            Level=level,Town=38,Area=1,X=500,Y=330,Direction=5,
            Gameplay=f.Account.Selected.Gameplay with
            {
                Initialized=true,
                Quests=LocalQuestState.Empty with {Cleared=cleared},
                Progression=f.Account.Selected.Gameplay.Progression with {Hp=1000,Mp=500}
            }
        };
        await SeedSqliteCharacterAsync(f,store,character);
        return(f,store);
    }

    private static async Task SpecialLobbySpecialAssetsAndClones()
    {
        var (f,store)=await CreateSqliteSpecialLobbyAsync("special-lobby-avatars",54,level:95);
        await using var cleanup=f;
        var savedPoint=LocalTownRules.Point(f.Account.Selected!);
        var normalAvatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,0,100) with
            {Template=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,0,100) with {MinimumLevel=100}};
        var cloneAvatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,1,201);
        var talisman=RuneEquipmentTests.Item() with {Location=3,Slot=34};
        var stone=RuneEquipmentTests.Stone(80,10605201,1,9);
        var seeded=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with
            {Progression=f.Account.Selected.Gameplay.Progression with {GrowType=0x11},
                SpecialAssets=new([normalAvatar,cloneAvatar,talisman,stone])}};
        await SeedSqliteCharacterAsync(f,store,seeded);

        var clones=new CloneCatalog();
        var executor=new LocalSpecialAssetsExecutor(store,new FoundationExecutor(),clones);
        var definition=LocalSpecialChannelRules.Find(54)!;
        var channel=Channel(definition,definition.LobbyArea,generation:3);
        LocalSpecialMoveReplay? replay=null;

        CommandContext BuildContext(LocalChannelState? ch=null,params IModuleState[] extra)
        {
            var states=new List<IModuleState>{f.Account,f.Assets,ch??channel};
            if(replay is not null)states.Add(replay);
            states.AddRange(extra);
            return new(f.Account.OwnerGuid,new(true,0,null,states.ToImmutableDictionary(s=>s.GetType())));
        }

        async Task<LocalSpecialAssetsOutcome> Run(SessionCommand cmd,LocalSpecialAssetsStatus expected,CommandContext? ctx=null)
        {
            var effect=await executor.ExecuteAsync(cmd,ctx??BuildContext(),default);
            using var prepared=effect.Prepared;
            var committed=prepared is null?effect:prepared.Commit()??prepared.Success;
            var outcome=(LocalSpecialAssetsOutcome)committed.Outcome!;
            Check.True(outcome.Result==expected,$"Expected {expected}, got {outcome.Result}: {outcome.Reason}");
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;if(outcome.Replay is not null)replay=outcome.Replay;}
            return outcome;
        }

        // Level 95 character cannot equip a level 100 avatar without an active conqueror contract.
        var equipNormal=new LocalAssetMove(10,1,0,100,1,3,0,0,0,uint.MaxValue,0,0);
        await Run(new LocalSpecialAssetsMoveCommand(equipNormal),LocalSpecialAssetsStatus.Rejected);

        long future=DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        await ExecuteSqliteAsync(f.Path,$"INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',{LocalPremiumRules.Conqueror},{future})");
        f.Account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await store.ReadAssetsAsync(f.Account,default);

        // Duel channels still forbid conqueror level bonus, while special lobbies permit it.
        var duel=new LocalChannelState(LocalChannelKind.FreeDuel,true,new(10,0,474,234,5));
        await Run(new LocalSpecialAssetsMoveCommand(equipNormal),LocalSpecialAssetsStatus.Rejected,BuildContext(duel));
        await Run(new LocalSpecialAssetsMoveCommand(equipNormal),LocalSpecialAssetsStatus.Moved);
        long revAfterNormal=f.Assets.Revision;
        await Run(new LocalSpecialAssetsMoveCommand(equipNormal),LocalSpecialAssetsStatus.Replayed);
        Check.Equal(revAfterNormal,f.Assets.Revision);

        // SelectionGeneration change isolates immediate replay.
        channel=channel with {SelectionGeneration=4};
        var equipClone=new LocalAssetMove(11,1,1,201,1,3,0,100,1,uint.MaxValue,0,0);
        await Run(new LocalSpecialAssetsMoveCommand(equipClone),LocalSpecialAssetsStatus.Moved);
        var wornClone=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==cloneAvatar.InstanceId);
        Check.Equal((byte)3,wornClone.Location);Check.Equal((ushort)0,wornClone.Slot);
        Check.Equal(100u,wornClone.Avatar!.Option);

        // Rune stone equip and unequip in special lobby.
        await Run(new LocalRuneEquipCommand(12,320,80,stone.Template.TemplateId),LocalSpecialAssetsStatus.Moved);
        Check.Equal((ushort)320,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==stone.InstanceId).Slot);
        await Run(new LocalRuneUnequipCommand(13,320),LocalSpecialAssetsStatus.Moved);
        Check.Equal((ushort)80,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==stone.InstanceId).Slot);

        // Unplaced lobby and active dungeon reject special moves.
        await Run(new LocalSpecialAssetsMoveCommand(equipNormal with {Sequence=14}),LocalSpecialAssetsStatus.Rejected,
            BuildContext(channel with {PendingPlacement=true}));
        var activeRun=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,LocalDungeonPhase.Ready,244,[],null,0);
        await Run(new LocalSpecialAssetsMoveCommand(equipNormal with {Sequence=15}),LocalSpecialAssetsStatus.Rejected,
            BuildContext(extra:activeRun));

        // Phase mutation in DB fences in-flight clone/townScene preparation.
        var staleCtx=BuildContext();
        await ExecuteSqliteAsync(f.Path,"UPDATE local_entry_accounts SET phase=4 WHERE account='local'");
        var swapBack=new LocalAssetMove(16,1,1,100,1,3,0,201,1,uint.MaxValue,0,0);
        await Run(new LocalSpecialAssetsMoveCommand(swapBack),LocalSpecialAssetsStatus.LeaseLost,staleCtx);
        await ExecuteSqliteAsync(f.Path,"UPDATE local_entry_accounts SET phase=2 WHERE account='local'");

        var cold=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,cold.Phase);
        Check.Equal(savedPoint,LocalTownRules.Point(cold.Selected!));
    }

    private static async Task SpecialLobbyDungeonMovesAndSeriaCargoSorting()
    {
        var (f,store)=await CreateSqliteSpecialLobbyAsync("special-lobby-dungeon-cargo",73,level:100);
        await using var cleanup=f;
        long future=DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        await ExecuteSqliteAsync(f.Path,$"UPDATE local_entry_accounts SET cargo_capacity=16 WHERE account='local'; INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',{LocalPremiumRules.Conqueror},{future});");
        f.Account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await store.ReadAssetsAsync(f.Account,default);

        var savedPoint=LocalTownRules.Point(f.Account.Selected!);
        var ringA=new LocalItemTemplate(99010,LocalItemKind.Equipment,9,64,21,1,0,100,ushort.MaxValue,Hash){WornSlotIsNative=true};
        var ringB=new LocalItemTemplate(99012,LocalItemKind.Equipment,9,64,21,1,0,95,ushort.MaxValue,Hash){WornSlotIsNative=true};
        var avatarA=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,2,305);
        var avatarB=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,0,301);
        var withAvatars=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {SpecialAssets=new([avatarA,avatarB])}};
        await SeedSqliteCharacterAsync(f,store,withAvatars);
        var nextItems=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(ringA,1,new(111,0)),new LocalAssetGrant(ringB,1,new(222,0)));
        using(var seed=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,nextItems,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}

        var guarded=new LocalPartyDungeonGuardExecutor(new LocalAssetsExecutor(store,new FoundationExecutor(),sortCatalog:new SortCatalog()));
        var definition=LocalSpecialChannelRules.Find(73)!;
        var lobby=Channel(definition,area:0,generation:5);

        CommandContext BuildContext(LocalChannelState ch,params IModuleState[] extra)
            =>new(f.Account.OwnerGuid,new(true,0,null,new IModuleState[]{f.Account,f.Assets,ch}.Concat(extra).ToImmutableDictionary(s=>s.GetType())));

        async Task<LocalAssetsOutcome> Exec(SessionCommand cmd,LocalAssetsStatus expected,CommandContext ctx)
        {
            var effect=await guarded.ExecuteAsync(cmd,ctx,default);
            using var prepared=effect.Prepared;
            var committed=prepared is null?effect:prepared.Commit()??prepared.Success;
            var outcome=(LocalAssetsOutcome)committed.Outcome!;
            Check.True(outcome.Result==expected,$"Expected {expected}, got {outcome.Result}: {outcome.Reason}");
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}
            return outcome;
        }

        // 1) Seria room (Area=0) in channel 73 permits personal cargo (2), account cargo (12), and sorting.
        var toPersonalCargo=new LocalAssetMove(1,0,9,99010,1,2,0,0,0,uint.MaxValue,0,0);
        await Exec(new LocalAssetsMoveCommand(toPersonalCargo),LocalAssetsStatus.Moved,BuildContext(lobby));
        await Exec(new LocalAssetsMoveCommand(toPersonalCargo),LocalAssetsStatus.Replayed,BuildContext(lobby));
        var toAccountCargo=new LocalAssetMove(2,0,10,99012,1,12,1,0,0,uint.MaxValue,0,0);
        await Exec(new LocalAssetsMoveCommand(toAccountCargo),LocalAssetsStatus.Moved,BuildContext(lobby));
        await Exec(new LocalInventorySortCommand(20,0){List=12},LocalAssetsStatus.Sorted,BuildContext(lobby));
        Check.Equal((ushort)0,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==99012).Slot);

        // Outdoor lobby (Area=1) in channel 73 rejects cargo moves and cargo sorting, while allowing bag/avatar sorting.
        var outdoor=Channel(definition,area:definition.LobbyArea,generation:5);
        var fromPersonalOutdoor=new LocalAssetMove(3,2,0,99010,1,0,9,0,0,uint.MaxValue,0,0);
        await Exec(new LocalAssetsMoveCommand(fromPersonalOutdoor),LocalAssetsStatus.Rejected,BuildContext(outdoor));
        await Exec(new LocalInventorySortCommand(20,0){List=2},LocalAssetsStatus.Rejected,BuildContext(outdoor));
        await Exec(new LocalInventorySortCommand(8,0){List=1},LocalAssetsStatus.Sorted,BuildContext(outdoor));
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==avatarB.InstanceId).Slot);
        Check.Equal((ushort)1,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==avatarA.InstanceId).Slot);

        // Withdraw both rings back to bag in Seria room, then sort bag by grade.
        await Exec(new LocalAssetsMoveCommand(fromPersonalOutdoor with {Sequence=4}),LocalAssetsStatus.Moved,BuildContext(lobby));
        await Exec(new LocalAssetsMoveCommand(new(5,12,0,99012,1,0,10,0,0,uint.MaxValue,0,0)),LocalAssetsStatus.Moved,BuildContext(lobby));
        await Exec(new LocalInventorySortCommand(1,1){List=0},LocalAssetsStatus.Sorted,BuildContext(outdoor));
        Check.Equal(99012u,LocalItemRules.All(f.Assets).Single(x=>x.Location==0&&x.Slot==9).Template.TemplateId);
        Check.Equal(99010u,LocalItemRules.All(f.Assets).Single(x=>x.Location==0&&x.Slot==10).Template.TemplateId);

        // 2) Active special-channel solo Weiyang dungeon (Selected + Ready) permits 0<->0/3 moves and immediate replay, while missing ChannelEntrance is rejected.
        var room=new LocalDungeonRoom(0,0,901,[new(11,1,0)]);
        var dngDef=new LocalDungeonDefinition(400000187,100,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        var wySource=new LocalWeiyangDungeonSource("synthetic.dgn",Hash);var soloRunId=Guid.NewGuid();
        var wyCompassTemplate=new LocalWeiyangCompassTemplate(490015175,dngDef.Id,1,0,1,[],wySource);
        var wyDngRes=new LocalWeiyangDungeonResource(dngDef.Id,"miang devil palace",100,100,0,1,1,1,0,1,true,[],
            ImmutableDictionary<string,int>.Empty,ImmutableDictionary<string,ImmutableArray<uint>>.Empty,[],wySource,Hash);
        var wyRunRes=new LocalWeiyangRunResources(Hash,wyCompassTemplate,new(1,0,0,0,[],[wyCompassTemplate],[],wySource,wySource),wyDngRes,[]);
        var wyRunPlan=new LocalWeiyangRunPlan("synthetic",soloRunId,77,wyRunRes,wyCompassTemplate,new(0,[]),dngDef,[],[],Hash);
        var wyCompass=new LocalItemAsset(Guid.NewGuid(),new(490015175,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash)
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"",1,dngDef.Id)},1,48,0,
            new(0,0){WeiyangCompass=new()},ImmutableArray.Create(new byte[119]),[]);
        var weiyangChannel=Channel(LocalSpecialChannelRules.Find(69)!,area:2,generation:6);
        var soloRun=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,LocalDungeonPhase.Ready,246,[dngDef.Id],dngDef,77)
            {RunId=soloRunId,Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),
                WeiyangEntry=new(wyRunPlan,wyCompass,0,DateTimeOffset.UnixEpoch,"synthetic"){ChannelEntrance=new(126,2,600,300,5)}};
        var equipInDungeon=new LocalAssetMove(6,0,9,99012,1,3,21,0,0,uint.MaxValue,0,0);
        await Exec(new LocalAssetsMoveCommand(equipInDungeon),LocalAssetsStatus.Rejected,BuildContext(weiyangChannel,soloRun with {WeiyangEntry=null}));
        await Exec(new LocalAssetsMoveCommand(equipInDungeon),LocalAssetsStatus.Moved,BuildContext(weiyangChannel,soloRun));
        long dngRev=f.Assets.Revision;
        await Exec(new LocalAssetsMoveCommand(equipInDungeon),LocalAssetsStatus.Replayed,BuildContext(weiyangChannel,soloRun));
        Check.Equal(dngRev,f.Assets.Revision);
        Check.Equal((byte)3,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==99012).Location);

        // 3) Active Black Purgatory shared party dungeon with valid RunIdentity permits 0<->3 swap, while unverified shared run is rejected.
        var bpDng=new LocalDungeonDefinition(100000521,100,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        Guid runId=Guid.NewGuid(),partyGen=Guid.NewGuid();
        var sharedRun=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,LocalDungeonPhase.Ready,-73,[100000521],bpDng,88)
            {RunId=runId,RequestedDungeon=100000521,ActorFirst=402,Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),
                SharedPartyGeneration=partyGen,PartyMemberCount=1,
                BlackPurgatoryEntry=new(Guid.NewGuid(),runId,partyGen,0,100000521,0,Hash,Hash,88,402,0,0,901,[f.Account.Selected.Id])};
        var swapInDungeon=new LocalAssetMove(7,0,10,99010,1,3,21,99012,1,uint.MaxValue,0,0);
        await Exec(new LocalAssetsMoveCommand(swapInDungeon),LocalAssetsStatus.Rejected,BuildContext(outdoor,sharedRun with {BlackPurgatoryEntry=null}));
        await Exec(new LocalAssetsMoveCommand(swapInDungeon),LocalAssetsStatus.Moved,BuildContext(outdoor,sharedRun));
        Check.Equal((byte)3,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==99010).Location);

        // Cargo moves, inventory sorting, and loading phase are rejected inside the dungeon.
        await Exec(new LocalAssetsMoveCommand(new(8,0,10,99012,1,2,0,0,0,uint.MaxValue,0,0)),LocalAssetsStatus.Rejected,BuildContext(lobby,sharedRun));
        await Exec(new LocalInventorySortCommand(1,0){List=0},LocalAssetsStatus.Rejected,BuildContext(outdoor,sharedRun));
        await Exec(new LocalAssetsMoveCommand(new(9,0,10,99012,1,0,11,0,0,uint.MaxValue,0,0)),LocalAssetsStatus.Rejected,
            BuildContext(outdoor,sharedRun with {Phase=LocalDungeonPhase.Loading}));

        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
        Check.Equal(savedPoint,LocalTownRules.Point(f.Account.Selected));
    }

    private static async Task SpecialLobbyProgressionAndCosmetics()
    {
        var (f,store)=await CreateSqliteSpecialLobbyAsync("special-lobby-progression",73,level:100);
        await using var cleanup=f;
        var clock=DateTimeOffset.UtcNow;
        long now=clock.ToUnixTimeSeconds();
        var bpSeason=BattlePassMissionTests.Definition() with
        {
            Schedule=new(now-86400,now+30*86400),
            Rewards=ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty.Add(1,[new(10,2,0)])
        };
        store.BindBattlePassDefinition(bpSeason,()=>clock);
        await ExecuteSqliteAsync(f.Path,$"INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',{LocalPremiumRules.Crystal},{now+7200})");
        f.Account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await store.ReadAssetsAsync(f.Account,default);

        var crystalTemplate=new LocalItemTemplate(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,Hash);
        var fontDef=LocalDamageFontTests.Definition();
        var auraCatalog=new AuraCatalog();
        var petTicket=auraCatalog.PetSource(490703887)!;
        var expItemTemplate=new LocalItemTemplate(490709901,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        var expDef=new LocalBattlePassExperienceItemDefinition(expItemTemplate,500,["seria room"]);
        var ringTemplate=new LocalItemTemplate(99015,LocalItemKind.Equipment,9,64,21,1,0,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        var bpInitial=LocalBattlePassMissionRules.Refresh(new(Season:bpSeason.ResourceHash,Certificate:true,Level:2),bpSeason,clock,new Random(3));
        bpInitial=LocalBattlePassMissionRules.Apply(bpInitial,bpSeason,new(11,1),clock);
        string bpJson=System.Text.Json.JsonSerializer.Serialize(bpInitial).Replace("'","''",StringComparison.Ordinal);
        await ExecuteSqliteAsync(f.Path,$"INSERT INTO local_account_battle_pass(account,state_json) VALUES('local','{bpJson}')");
        f.Account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await store.ReadAssetsAsync(f.Account,default);

        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            new LocalAssetGrant(crystalTemplate,5,new(0,0)),
            LocalGiftBoxRules.Grant(fontDef.Template,1,clock),
            new LocalAssetGrant(auraCatalog.Source!,1,new(0,0)),
            LocalGiftBoxRules.Grant(petTicket,1,clock),
            LocalGiftBoxRules.Grant(expItemTemplate,2,clock),
            new LocalAssetGrant(ringTemplate,1,new(123,0)));
        using(var seed=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}

        var savedPoint=LocalTownRules.Point(f.Account.Selected!);
        var channelDef=LocalSpecialChannelRules.Find(73)!;
        var loadingLobby=Channel(channelDef,area:0,generation:8) with {PendingPlacement=true};
        var placedSeria=loadingLobby with {PendingPlacement=false};
        var placedOutdoor=Channel(channelDef,area:channelDef.LobbyArea,generation:8);

        var towns=new SpecialTownRoutes();
        var fontCatalog=new LocalDamageFontTests.Catalog(fontDef);
        var expCatalog=new ExperienceCatalog(expDef);
        ICommandExecutor chain=new FoundationExecutor();
        chain=new LocalBuffRegistrationExecutor(store,new LocalGameplayRulesTests.SkillsCatalog(),chain,()=>clock);
        chain=new LocalCrystalContractExecutor(store,chain,()=>clock);
        chain=new LocalDamageFontExecutor(store,store,fontCatalog,towns,chain,()=>clock.ToUnixTimeSeconds());
        chain=new LocalAuraSkinExecutor(store,auraCatalog,chain,()=>clock.ToUnixTimeSeconds());
        chain=new LocalBattlePassExecutor(store,bpSeason,expCatalog,chain,()=>clock,expCatalog,towns);

        LocalBattlePassExperienceItemReplay? bpExpReplay=null;
        CommandContext Ctx(LocalChannelState ch)
        {
            var states=new List<IModuleState>{f.Account,f.Assets,ch};
            if(bpExpReplay is not null)states.Add(bpExpReplay);
            return new(f.Account.OwnerGuid,new(true,0,null,states.ToImmutableDictionary(s=>s.GetType())));
        }
        async Task<IModuleOutcome> Submit(SessionCommand cmd,LocalChannelState ch)
        {
            var effect=await chain.ExecuteAsync(cmd,Ctx(ch),default);
            using var prepared=effect.Prepared;
            var committed=prepared is null?effect:prepared.Commit()??prepared.Success;
            var outcome=committed.Outcome!;
            foreach(var state in outcome.StateChanges)switch(state)
            {
                case LocalAccountSnapshot acc:f.Account=acc;break;
                case LocalAssetsSnapshot ass:f.Assets=ass;break;
                case LocalBattlePassExperienceItemReplay rep:bpExpReplay=rep;break;
            }
            return outcome;
        }

        // 1) Loading special lobby (PendingPlacement=true): permits unchanged crystal echo & built-in SkillCutIn 30000, rejects mutations.
        var crystalEcho=(LocalCrystalSelectionOutcome)await Submit(new LocalCrystalSelectionCommand(1,byte.MaxValue),loadingLobby);
        Check.Equal(LocalCrystalSelectionStatus.Replay,crystalEcho.Result);
        var crystalChangeDenied=(LocalCrystalSelectionOutcome)await Submit(new LocalCrystalSelectionCommand(0,0),loadingLobby);
        Check.Equal(LocalCrystalSelectionStatus.Rejected,crystalChangeDenied.Result);

        var cutInSync=(LocalDamageFontOutcome)await Submit(new LocalDamageFontSelectCommand(1,30000,LocalSkinSelectionKind.SkillCutIn),loadingLobby);
        Check.Equal(LocalDamageFontStatus.Unchanged,cutInSync.Result);
        var buffDenied=(LocalGameplayOutcome)await Submit(new LocalBuffRegistrationCommand(12,38,49,ushort.MaxValue),loadingLobby);
        Check.Equal(LocalGameplayStatus.Rejected,buffDenied.Result);
        var auraDenied=(LocalAuraSkinOutcome)await Submit(new LocalAuraSkinCommand(2,121,11),loadingLobby);
        Check.Equal(LocalAuraSkinStatus.Rejected,auraDenied.Result);
        var bpDenied=(LocalBattlePassOutcome)await Submit(new LocalBattlePassShopVisitCommand(),loadingLobby);
        Check.Equal("Rejected",bpDenied.Status);

        // 2) Placed special lobby: BUFF registration, Crystal Contract change, Damage Font 203 & selection, Aura/Pet skin unlock, Battle Pass!
        var ringSlot=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==99015).Slot;
        Check.Equal(LocalGameplayStatus.Accepted,((LocalGameplayOutcome)await Submit(new LocalBuffRegistrationCommand(12,38,49,ushort.MaxValue),placedOutdoor)).Result);
        Check.Equal(LocalGameplayStatus.Accepted,((LocalGameplayOutcome)await Submit(new LocalBuffRegistrationCommand(12,21,0,ringSlot),placedOutdoor)).Result);
        Check.Equal((ushort)12,f.Account.Selected!.Gameplay.BuffRegistration!.Skill);

        Check.Equal(LocalCrystalSelectionStatus.Selected,((LocalCrystalSelectionOutcome)await Submit(new LocalCrystalSelectionCommand(0,0),placedOutdoor)).Result);
        Check.Equal((byte)0,f.Account.Selected.Gameplay.CrystalContractSelection);

        // Damage font definition allows "village" only: Seria room (Area=0) rejects, outdoor lobby (Area=1) accepts!
        var fontSlot=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==fontDef.Template.TemplateId).Slot;
        Check.Equal(LocalDamageFontStatus.Rejected,((LocalDamageFontOutcome)await Submit(new LocalDamageFontUseCommand(3,fontSlot),placedSeria)).Result);
        Check.Equal(LocalDamageFontStatus.Used,((LocalDamageFontOutcome)await Submit(new LocalDamageFontUseCommand(4,fontSlot),placedOutdoor)).Result);
        Check.Equal(LocalDamageFontStatus.Selected,((LocalDamageFontOutcome)await Submit(new LocalDamageFontSelectCommand(5,fontDef.Skin),placedOutdoor)).Result);
        Check.Equal(fontDef.Skin,LocalDamageFontRules.State(f.Account.Selected.Gameplay).Selected);

        var auraSlot=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==LocalAuraSkinRules.Ticket).Slot;
        var petSkinSlot=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==490703887).Slot;
        Check.Equal(LocalAuraSkinStatus.Used,((LocalAuraSkinOutcome)await Submit(new LocalAuraSkinCommand(6,auraSlot,11),placedOutdoor)).Result);
        Check.Equal(LocalAuraSkinStatus.Used,((LocalAuraSkinOutcome)await Submit(new LocalAuraSkinCommand(7,petSkinSlot,33),placedOutdoor)).Result);
        Check.True(f.Account.Selected.Gameplay.AuraSkinUnlocked&&f.Account.Selected.Gameplay.PetSkinUnlocked);

        // Battle Pass shop visit, mission claim, reward claim, and Seria-room experience item use.
        Check.Equal("ShopVisited",((LocalBattlePassOutcome)await Submit(new LocalBattlePassShopVisitCommand(),placedOutdoor)).Status);
        Check.Equal("MissionClaimed",((LocalBattlePassOutcome)await Submit(new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Daily,2),placedOutdoor)).Status);
        Check.Equal("Claimed",((LocalBattlePassOutcome)await Submit(new LocalBattlePassClaimCommand(new(0,0,1)),placedOutdoor)).Status);
        Check.Equal(2u,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==10).Count);

        var expSlot=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==expItemTemplate.TemplateId).Slot;
        // Experience item allows "seria room" only: outdoor lobby rejects, Seria room accepts and replays!
        Check.Equal(LocalBattlePassExperienceItemStatus.Rejected,((LocalBattlePassExperienceItemOutcome)await Submit(new LocalBattlePassExperienceItemCommand(8,expSlot,0),placedOutdoor)).Result);
        Check.Equal(LocalBattlePassExperienceItemStatus.Used,((LocalBattlePassExperienceItemOutcome)await Submit(new LocalBattlePassExperienceItemCommand(9,expSlot,0),placedSeria)).Result);
        Check.Equal(LocalBattlePassExperienceItemStatus.Replay,((LocalBattlePassExperienceItemOutcome)await Submit(new LocalBattlePassExperienceItemCommand(9,expSlot,0),placedSeria)).Result);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==expItemTemplate.TemplateId).Count);

        // 3) Host entry projection wrappers emit N1361 (Buff), N889 (Crystal), and N1850/N1851/N1852 (Battle Pass) in SpecialLobby!
        await using var session=new GameSession(8,new ProjectionSeedExecutor(f.Account,f.Assets,placedOutdoor));
        await session.SubmitAsync(new ObserveFrameCommand("Seed"));
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes=[new(key,new NoopRoute())];
        routes=LocalBuffRegistrationModule.Routes(routes,()=>clock);
        routes=LocalCrystalContractModule.Routes(routes,()=>clock);
        routes=LocalBattlePassModule.Routes(routes,()=>bpSeason);
        var wrapped=routes.Single(r=>r.Key==key).Value;
        var emitted=new List<ushort>();
        var routeCtx=new RouteContext(session,(raw,_)=>{emitted.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Opcode);return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        await wrapped.HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,1,[]),TransportKind.Game,PacketDirection.ClientToServer),routeCtx,default);
        Check.True(emitted.Contains((ushort)1361),"SpecialLobby missed N1361 buff restore");
        Check.True(emitted.Contains((ushort)889),"SpecialLobby missed N889 crystal restore");
        Check.True(emitted.Contains((ushort)1850)&&emitted.Contains((ushort)1851),"SpecialLobby missed N1850/N1851 Battle Pass restore");

        var cold=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,cold.Phase);
        Check.Equal(savedPoint,LocalTownRules.Point(cold.Selected!));
    }

    private sealed class ProjectionSeedExecutor(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelState channel):ICommandExecutor
    {
        private sealed record SeedOutcome(ImmutableArray<IModuleState> StateChanges):IModuleOutcome {public string Status=>"Seed";}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var owned=account with {OwnerGuid=context.SessionId};
            var ownedAssets=assets with {Owner=context.SessionId};
            return ValueTask.FromResult(new CommandEffect("Seed",new SeedOutcome([owned,ownedAssets,channel])));
        }
    }

    private sealed class NoopRoute:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Noop"));
    }

    private static async Task SpecialLobbyMySqlIntegration()
    {
        await using var fixture=await Fixture.Create(73);
        var f=fixture.F;
        var definition=LocalSpecialChannelRules.Find(73)!;
        var character=f.Account.Selected!;
        await f.Save(character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Cleared=character.Gameplay.Quests.Cleared.SetItem(definition.RequiredQuest,1)}}});
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cargo_capacity=16 WHERE account='local'");
        f.Account=await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);

        var ring=new LocalItemTemplate(99021,LocalItemKind.Equipment,9,64,21,1,0,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(ring,1,new(111,0)));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}

        var saved=LocalTownRules.Point(f.Account.Selected!);
        var executor=new LocalPartyDungeonGuardExecutor(new LocalAssetsExecutor(f.AssetsStore,new FoundationExecutor(),sortCatalog:new SortCatalog()));
        var slot=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==99021).Slot;

        // Seria room account cargo deposit & withdraw, followed by active dungeon equip!
        fixture.Channel=Channel(definition,0);
        var toAccount=new LocalAssetMove(1,0,slot,99021,1,12,0,0,0,uint.MaxValue,0,0);
        var effect1=await executor.ExecuteAsync(new LocalAssetsMoveCommand(toAccount),fixture.Context(),default);
        using(var p1=effect1.Prepared){var out1=(LocalAssetsOutcome)(p1!.Commit()??p1.Success).Outcome!;Check.Equal(LocalAssetsStatus.Moved,out1.Result);f.Account=out1.Account;f.Assets=out1.Assets!;}

        var back=new LocalAssetMove(2,12,0,99021,1,0,slot,0,0,uint.MaxValue,0,0);
        var effect2=await executor.ExecuteAsync(new LocalAssetsMoveCommand(back),fixture.Context(),default);
        using(var p2=effect2.Prepared){var out2=(LocalAssetsOutcome)(p2!.Commit()??p2.Success).Outcome!;Check.Equal(LocalAssetsStatus.Moved,out2.Result);f.Account=out2.Account;f.Assets=out2.Assets!;}

        fixture.Channel=Channel(definition,definition.LobbyArea);
        var room=new LocalDungeonRoom(0,0,901,[new(11,1,0)]);
        var dng=new LocalDungeonDefinition(100000521,100,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        Guid runId=Guid.NewGuid(),partyGen=Guid.NewGuid();
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,-73,[100000521],dng,99)
            {RunId=runId,RequestedDungeon=100000521,ActorFirst=402,Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),
                SharedPartyGeneration=partyGen,PartyMemberCount=1,
                BlackPurgatoryEntry=new(Guid.NewGuid(),runId,partyGen,0,100000521,0,Hash,Hash,99,402,0,0,901,[f.Account.Selected.Id])};
        var ctx=fixture.Context();
        var dngCtx=ctx with {Snapshot=ctx.Snapshot with {Modules=ctx.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}};
        var equip=new LocalAssetMove(3,0,slot,99021,1,3,21,0,0,uint.MaxValue,0,0);
        var effect3=await executor.ExecuteAsync(new LocalAssetsMoveCommand(equip),dngCtx,default);
        using(var p3=effect3.Prepared){var out3=(LocalAssetsOutcome)(p3!.Commit()??p3.Success).Outcome!;Check.Equal(LocalAssetsStatus.Moved,out3.Result);f.Account=out3.Account;f.Assets=out3.Assets!;}

        var cold=await f.ColdMySqlStoreAsync();
        var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,restored.Phase);
        Check.Equal(saved,LocalTownRules.Point(restored.Selected!));
        Check.Equal((byte)3,LocalItemRules.All(await cold.ReadAssetsAsync(restored,default)).Single(x=>x.Template.TemplateId==99021).Location);
    }
}
