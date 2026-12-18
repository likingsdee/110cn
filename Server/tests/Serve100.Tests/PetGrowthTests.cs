using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetGrowthTests
{
    private static readonly string Hash=new('A',64);
    private const string Table="2 5 9 15 23 33 44 57 71 88 106 126 148 171 196 223 252 283 315 350 388 429 472 517 565 615 668 725 785 849 918 993 1073 1158 1245 1335 1430 1532 1642 1759 1879 2011 2151 2301 2464 2639 2829 3049 3294 3564 3879 4229 4629 5079 5579";
    private sealed class Catalog(bool isClient110=false):ILocalPetGrowthCatalog,ILocalPetCareCatalog
    {
        public bool IsClient110=>isClient110;
        public LocalPetCareDefinition Pet=new(100330838,Hash,258,Hash,1,20,1,20,60,360,100,10,Hash);
        public LocalPetGrowthDefinition Definition=>LocalPetGrowthCatalog.Parse(Pet,Table,Hash,isClient110);
        public LocalPetGrowthDefinition? Get(uint id)=>id==100330838?Definition:null;
        public LocalPetCareDefinition? GetPet(uint id)=>id==100330838?Pet:null;
        public LocalPetFeedDefinition? GetFeed(uint id)=>null;
    }
    private sealed class NoExperience:ILocalDungeonExperienceCatalog
    {public string Hash=>PetGrowthTests.Hash;public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet growth PVF cumulative level thresholds maximum20 and native N102 six-byte contract",Rules);
        yield return("Pet growth ValidateAndRestore admits Client110 non-ordinary dungeon clear and shared party planning store",SharedDungeonValidateAndRestore);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Pet growth first room clear shares death transaction rollback replay reconnect and native handler notification",Transaction);
        yield return("Pet growth dedicated proof rejects forged EXP fields death and unfed unknown pets",Proof);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF golden Bobi experience table55 maximum20 and native cumulative315 boundary",Actual);}
    private static LocalSpecialAsset Pet(LocalAccountSnapshot account)=>account.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C,LocalDungeonState Run)> Create()
    {
        var c=new Catalog();var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var character=f.Account.Selected!;
            var template=SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:100330838) with {ResourceHash=Hash};
            var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[LocalGiftSpecialRewards.Pet(template,DateTimeOffset.UtcNow,"Bobi")]);
            await f.Save(character with {Gameplay=profile});character=f.Account.Selected!;
            await f.Save(character with {Gameplay=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with {Items=[Pet(f.Account) with {Location=3,Slot=26}]}}});
            var care=LocalPetCareRules.Plan(f.Account,f.Assets,c,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),LocalPetClockMode.Spending,false);
            using(var write=await f.AssetsStore.PreparePetCareAsync(f.Account,f.Assets,care,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var room=new LocalDungeonRoom(0,0,76126,[new(1,5,0),new(2,5,0)]);
            var second=new LocalDungeonRoom(1,0,76127,[new(3,5,0)]);
            var definition=new LocalDungeonDefinition(3,1,1,2,0,room){Rooms=[room,second],ResourceHash=Hash};
            var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],definition)
            {RunId=Guid.NewGuid(),ActorFirst=402,RewardLevel=22,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            return(f,c,run);
        }
        catch { await f.DisposeAsync();throw; }
    }
    private static CommandContext Context(QuestCinematicTests.Fixture f,LocalDungeonState run)=>f.Context() with
        {Snapshot=f.Context().Snapshot with {Modules=f.Context().Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}};
    private static LocalDungeonCombatExecutor Executor(QuestCinematicTests.Fixture f,Catalog c)=>new(f.AssetsStore,f.Catalog,
        new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new FoundationExecutor(),true,petGrowth:c);
    private static LocalDungeonDeathCommand Death(QuestCinematicTests.Fixture f,ushort actor)
    {
        byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);
        return new(actor,f.Account.Selected.Id,body.ToImmutableArray());
    }
    private static async Task<LocalDungeonCombatOutcome> Apply(QuestCinematicTests.Fixture f,Catalog c,LocalDungeonState run,ushort actor)
    {
        var effect=await Executor(f,c).ExecuteAsync(Death(f,actor),Context(f,run),default);using var prepared=effect.Prepared;
        Check.True(prepared?.Commit() is null);var outcome=(LocalDungeonCombatOutcome)(prepared?.Success??effect).Outcome!;
        if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}return outcome;
    }
    private static Task Rules()
    {
        var d=new Catalog().Definition;
        foreach(var(exp,level) in new (uint,byte)[]{(0,1),(1,1),(2,2),(4,2),(5,3),(314,19),(315,20),(350,20),(uint.MaxValue,20)})
            Check.Equal(level,LocalPetGrowthRules.Level(d,exp));
        Check.Bytes(Convert.FromHexString("14003B010000"),LocalPetGrowthPackets.Experience(20,0,315));
        Check.Throws<ProtocolException>(()=>LocalPetGrowthPackets.Experience(20,1,315));
        Check.Throws<InvalidDataException>(()=>LocalPetGrowthCatalog.Parse(d.Pet,Table.Replace("2 5 9","2 2 9",StringComparison.Ordinal),Hash));
        Check.Throws<InvalidDataException>(()=>LocalPetGrowthCatalog.Parse(d.Pet with {MaximumLevel=50},Table,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPetGrowthCatalog.Parse(d.Pet,Table+" 6000",Hash));
        return Task.CompletedTask;
    }
    private sealed class ReadOnlyAssetsStore(LocalAssetsSnapshot assets):ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
    }
    private static async Task SharedDungeonValidateAndRestore()
    {
        var owner=Guid.NewGuid();var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var c=new Catalog(isClient110:true);
        var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet,id:100330838) with
        {
            Location=3,Slot=26,
            Pet=new(Guid.NewGuid(),1,"Lugaru",1,0,100,0,0,0,0,0)
            {
                SatietyClock=new LocalPetSatietyClock(owner,1,now,100,LocalPetClockMode.Spending,60,360,100,Hash)
            }
        };
        var avatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,bagSlot:0,id:100200001) with {Location=3,Slot=0};
        var stats=new LocalCharacterStats(new Dictionary<string,long>
        {
            ["hp_max"]=10000,["mp_max"]=8000,["strength"]=500,["vitality"]=500,["intelligence"]=500,["spirit"]=500,
            ["fire_resistance"]=10,["water_resistance"]=10,["dark_resistance"]=10,["light_resistance"]=10,
            ["inventory_limit"]=50000,["hp_regen_speed"]=10,["mp_regen_speed"]=10,["move_speed"]=1000,
            ["attack_speed"]=1000,["cast_speed"]=1000,["hit_recovery"]=500,["jump_power"]=100,["weight"]=1000
        }.ToImmutableDictionary());
        var profile=new LocalGameplayProfile(
            [new LocalLearnedSkill(1,1,0)],
            new LocalProgressionState(0,50,0,1,156,156,20261205,10000,8000),
            new LocalQuestState(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,ImmutableDictionary<ushort,byte>.Empty),
            Initialized:true)
        {
            SpecialAssets=new LocalSpecialAssetsState([pet,avatar])
        };
        var character=new LocalCharacter(1001,0,"Archer110",0,22,1700000000,1,stats,168,5,565,234,0,0,Hash)
        {
            Gameplay=profile
        };
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,1,[]);
        var room=new LocalDungeonRoom(0,0,100004029,[new(407000100,100,0)]);
        var nextRoom=new LocalDungeonRoom(1,0,100004030,[new(407000101,100,3)]);
        // UsesOrdinaryRewards=false mirrors Exile/BlackPurgatory/EvildomWar where 110CN enables pet growth.
        var definition=new LocalDungeonDefinition(100002665,1,0,2,0,room){Rooms=[room,nextRoom],ResourceHash=Hash,UsesOrdinaryRewards=false};
        var run=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Ready,2,[100002665u],definition)
        {
            RunId=Guid.NewGuid(),ActorFirst=402,RewardLevel=22,StartedAtTimestamp=Stopwatch.GetTimestamp(),
            Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))
        };
        var planning=new LocalPartyDungeonPlanningStore(new ReadOnlyAssetsStore(assets));
        var executor=new LocalDungeonCombatExecutor(planning,new LocalGameplayRulesTests.QuestCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new FoundationExecutor(),true,petGrowth:c);
        byte[] body=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body,402u);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),character.Id);
        var cmd=new LocalDungeonDeathCommand(402,character.Id,body.ToImmutableArray());
        var snapshot=new SessionSnapshot(true,1,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account)
            .Add(typeof(LocalAssetsSnapshot),assets)
            .Add(typeof(LocalDungeonState),run));
        var context=new CommandContext(owner,snapshot);

        // LocalPartyDungeonPlanningStore.Captured implements ILocalPreparedGameplayPlan;
        // ExecuteAsync invokes LocalPreparedGameplayProof.Validate internally.
        var effect=await executor.ExecuteAsync(cmd,context,default);
        using var prepared=effect.Prepared;
        var combatOutcome=effect.Outcome as LocalDungeonCombatOutcome;
        Check.True(prepared is not null,$"Shared planning store must pass LocalPreparedGameplayProof with pet growth (status={combatOutcome?.Result}, reason={combatOutcome?.Reason})");
        Check.True(planning.Plan is not null);
        Check.True(planning.PetGrowth is not null);
        var plan=planning.Plan!;
        var growth=planning.PetGrowth!;
        Check.Equal(1u,plan.Character.Gameplay.SpecialAssets.Items.Single(x=>x.InstanceId==pet.InstanceId).Pet!.Exp);

        // Without ValidateAndRestore, ValidateGameplayPlan rejects the pet EXP mutation (the Exile bug).
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,assets,plan.Character,plan.Assets));

        // With ValidateAndRestore, ValidateGameplayPlan succeeds.
        var verified=LocalPetGrowthRules.ValidateAndRestore(account,assets,plan.Character,growth);
        LocalAssetsRules.ValidateGameplayPlan(account,assets,verified,plan.Assets);

        // Unrelated special-asset tampering alongside a valid PetGrowth must still be rejected.
        var tamperedAvatar=avatar with {Avatar=avatar.Avatar! with {Option=999}};
        var tamperedChar=plan.Character with
        {
            Gameplay=plan.Character.Gameplay with
            {
                SpecialAssets=plan.Character.Gameplay.SpecialAssets with
                {
                    Items=plan.Character.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==avatar.InstanceId?tamperedAvatar:x).ToImmutableArray()
                }
            }
        };
        var tamperedVerified=LocalPetGrowthRules.ValidateAndRestore(account,assets,tamperedChar,growth);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,assets,tamperedVerified,plan.Assets));
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run):IModuleOutcome
    {public string Status=>"PetGrowthBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Run];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,Func<LocalDungeonState> run,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"PetGrowthBoot"}?ValueTask.FromResult(new CommandEffect("PetGrowthBoot",new Boot(f.Account,f.Assets,run()))):inner.ExecuteAsync(command,context,token);
    }
    private static Task RejectGrowthWrite(QuestCinematicTests.Fixture f,string receiptKey)=>f.ExecuteMySqlAsync($"""
        CREATE TRIGGER reject_pet_growth BEFORE UPDATE ON local_entry_characters FOR EACH ROW
        BEGIN
            IF NEW.gameplay_json<>OLD.gameplay_json AND EXISTS(
                SELECT 1 FROM local_character_receipt_appends WHERE character_id=OLD.id
                AND JSON_CONTAINS_PATH(CONVERT(receipts_json USING utf8mb4),'one','$."{receiptKey}"')
            ) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='pet growth rollback'; END IF;
        END
        """);
    private static async Task Transaction()
    {
        var(f,c,run)=await Create();await using var cleanup=f;
        ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;
        var original=Pet(f.Account);
        var first=await Apply(f,c,run,402);run=first.Run;Check.True(first.PetGrowth is null);Check.Equal(0u,Pet(f.Account).Pet!.Exp);
        string facts=await f.ReadFactsAsync();var final=Death(f,403);
        using(var discard=(await Executor(f,c).ExecuteAsync(final,Context(f,run),default)).Prepared!){Check.True(discard is not null);}
        Check.Equal(facts,await f.ReadFactsAsync());
        string firstGrowthKey=LocalPetGrowthRules.Key(run,run.Room!);
        await RejectGrowthWrite(f,firstGrowthKey);
        try
        {
            var rolled=await Executor(f,c).ExecuteAsync(final,Context(f,run),default);
            using(rolled.Prepared)Check.True(rolled.Prepared is null);
            var rejected=(LocalDungeonCombatOutcome)rolled.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Rejected,rejected.Result);Check.Equal("Preparation rolled back",rejected.Reason);
            Check.True(rejected.PetGrowth is null);
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_pet_growth");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(!f.Assets.Receipts.ContainsKey(firstGrowthKey));
        var cleared=await Apply(f,c,run,403);run=cleared.Run;
        Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet! with {Exp=1}},Pet(f.Account)));
        Check.Equal(new LocalPetGrowthNotification(1,0,1),cleared.PetGrowth);
        Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
        facts=await f.ReadFactsAsync();var replay=await Apply(f,c,run,403);Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.True(replay.PetGrowth is null);Check.Equal(facts,await f.ReadFactsAsync());
        // The next room's actual C39 handler commits before publishing N102.
        await using var active=new GameSession(8,new Bootstrap(f,()=>run,Executor(f,c)));
        await f.Reconnect(active.Id);var care=LocalPetCareRules.Plan(f.Account,f.Assets,c,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),LocalPetClockMode.Spending,false);
        using(var write=await f.AssetsStore.PreparePetCareAsync(f.Account,f.Assets,care,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        run=run with {Owner=f.Account.OwnerGuid,Epoch=f.Account.Epoch,Room=run.Definition!.Rooms[1],InitializedRooms=run.InitializedRooms.Add((1,0))};
        await active.SubmitAsync(new ObserveFrameCommand("PetGrowthBoot"));
        var frames=new List<WirePacket>();var observer=await f.ColdMySqlStoreAsync();
        string secondGrowthKey=LocalPetGrowthRules.Key(run,run.Room!);
        var route=new RouteContext(active,async(raw,token)=>
        {
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);frames.Add(frame);
            if(frame.Opcode!=102)return;
            var saved=await observer.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,token);
            Check.Equal(2u,Pet(saved).Pet!.Exp);Check.Equal(original.Pet!.NativeSerial,Pet(saved).Pet!.NativeSerial);
            Check.True((await observer.ReadAssetsAsync(saved,token)).Receipts.ContainsKey(secondGrowthKey));
        },(_,_)=>ValueTask.CompletedTask);
        var handler=LocalDungeonCombatModule.Routes([],f.Catalog).Single().Value;
        var request=Death(f,LocalDungeonNavigation.ActorBase(run));var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,39,9,request.CompleteBody.AsSpan()),TransportKind.Game,PacketDirection.ClientToServer);
        facts=await f.ReadFactsAsync();await RejectGrowthWrite(f,secondGrowthKey);
        try
        {
            await handler.HandleAsync(packet,route,default);
            Check.True(frames.All(x=>x.Opcode!=102));
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_pet_growth");}
        frames.Clear();
        await handler.HandleAsync(packet,route,default);
        Check.Bytes(Convert.FromHexString("020002000000"),frames.Single(x=>x.Opcode==102).Body);
        Check.Equal((ushort)38,frames[0].Opcode);Check.Equal(2u,Pet(active.Snapshot.Get<LocalAccountSnapshot>()!).Pet!.Exp);
        facts=await f.ReadFactsAsync();frames.Clear();await handler.HandleAsync(packet,route,default);Check.True(frames.All(x=>x.Opcode!=102));Check.Equal(facts,await f.ReadFactsAsync());
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
        var reopened=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var pet=Pet(reopened);
        Check.Equal((byte)2,pet.Pet!.Level);Check.Equal(2u,pet.Pet.Exp);
        Check.True(LocalSpecialAssetsRules.Same(original with {Pet=original.Pet! with {Level=2,Exp=2,Satiety=pet.Pet.Satiety,SatietyClock=pet.Pet.SatietyClock}},pet));
        Check.True((await cold.ReadAssetsAsync(reopened,default)).Receipts.ContainsKey(secondGrowthKey));
    }
    private static async Task Proof()
    {
        var(f,c,run)=await Create();await using var cleanup=f;var first=await Apply(f,c,run,402);run=first.Run;
        string before=await f.ReadFactsAsync();
        var raw=await new LocalDungeonCombatExecutor(f.AssetsStore,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new FoundationExecutor(),true)
            .ExecuteAsync(Death(f,403),Context(f,run),default);
        LocalDungeonCombatOutcome death;using(var prepared=raw.Prepared!){death=(LocalDungeonCombatOutcome)prepared.Success.Outcome!;}
        // Prepared storage materializes revision; restore candidate values for a new proof.
        string deathKey=LocalDungeonCombatRules.DeathKey(run,run.Room!,403);
        var next=death.Assets! with {Revision=f.Assets.Revision,Receipts=death.Assets!.Receipts.SetItem(deathKey,death.Assets.Receipts[deathKey] with {Revision=0})};
        var character=death.Account.Selected! with {Revision=f.Account.Selected!.Revision};
        var plan=LocalPetGrowthRules.Plan(f.Account,f.Assets,character,next,run,403,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),c)
            ??throw new InvalidDataException("Synthetic pet growth qualification was not prepared");
        LocalPetGrowthRules.ValidatePlan(f.Account,f.Assets,plan);
        foreach(var bad in new[]{plan with {Notification=plan.Notification with {Experience=99}},plan with {Actor=402},
            plan with {Assets=plan.Assets with {Receipts=plan.Assets.Receipts.Remove(deathKey)}}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PreparePetGrowthAsync(f.Account,f.Assets,bad,default);});
        var target=Pet(f.Account);var forged=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets with
            {Items=[target with {Pet=target.Pet! with {Exp=99,Name="Forged"}}]}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PreparePetGrowthAsync(f.Account,f.Assets,plan with {Character=forged},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,plan.Assets,default);});
        foreach(var pet in new[]{target.Pet! with {Level=20,Exp=315},target.Pet! with {ModeFlag=1},target.Pet! with {SatietyClock=target.Pet.SatietyClock! with {Baseline=0}},target.Pet! with {SatietyClock=null}})
        {
            var account=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {SpecialAssets=f.Account.Selected.Gameplay.SpecialAssets with {Items=[target with {Pet=pet}]}}}};
            Check.True(LocalPetGrowthRules.Plan(account,f.Assets,account.Selected,next,run,403,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),c) is null);
        }
        Check.Equal(before,await f.ReadFactsAsync());
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var care=new LocalPetCareCatalog(provider);care.Prepare();var growth=new LocalPetGrowthCatalog(provider,care);growth.Prepare();var definition=growth.Get(100330838)!;
        Check.Equal(55,definition.Thresholds.Length);Check.Equal(315u,definition.Thresholds[18]);Check.Equal((byte)20,LocalPetGrowthRules.Level(definition,315));Check.True(growth.Get(63023) is null);
        return Task.CompletedTask;
    }
}
