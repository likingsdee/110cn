using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class WeiyangGroundRewardTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("MySQL Weiyang revival freezes native member cap and preserves wallet replay rollback blessing",()=>Transaction(revival:true));
        yield return("MySQL Weiyang two real players consume one shared revival budget",()=>TwoPlayerRun(revival:true));
        yield return("Actual MySQL Weiyang solo compares plain and affixed compass spawns and drops",()=>ActualCompassAffixes(party:false));
        yield return("Actual MySQL Weiyang two players compare plain and affixed leader compass for each recipient",()=>ActualCompassAffixes(party:true));
        yield return("MySQL Weiyang two players spend one party compass, loot separately and settle once",()=>TwoPlayerRun());
        yield return("MySQL Weiyang party altar and statistics replays emit no N488 banner",()=>TwoPlayerRun(true));
        yield return("MySQL Weiyang admission death ground pickup preserves typed UID proof rollback replay and reload",()=>Transaction());
        yield return("MySQL Weiyang channel preview admission rollback loading drops exit and recovery retain ordinary saved town",()=>Transaction(channel:true));
        yield return("MySQL Weiyang completed backtracking preserves Boss proof ground result and town return",()=>Transaction(backtrack:true));
        yield return("MySQL Weiyang channel completed backtracking settles outside Boss room and restores lobby",()=>Transaction(channel:true,backtrack:true));
        yield return("MySQL Weiyang static native chest source commits qualified death gold rollback and replay",()=>Transaction(1));
        yield return("MySQL Weiyang altar observation commits with death restores from receipt and replays without capture",()=>Transaction(2));
    }
    private sealed class EmptyQuests:ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>null;
        public ImmutableArray<LocalQuestDefinition> All=>[];
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    private sealed class Progression:ILocalProgressionCatalog
    {
        public long ThresholdForNext(byte level)=>long.MaxValue;
        public ushort SkillPointsAtLevel(byte level)=>0;
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;
    }
    private sealed class Experience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>0;
    }
    private static LocalDungeonDropCatalog NativeChest(LocalDungeonDefinition definition)
    {
        const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        string ground="[drop prob count]\n1\n[drop prob]\n1 100 10000 0 0 0 0\n[basis of rarity dicision]\n"
            +string.Join('\n',Enumerable.Repeat(rarity,4))+"\n[party member drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))
            +"\n[dungeon difficulty drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",25))
            +"\n[monster type drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))+"\n[item drop ref table]\n100 0 1\n";
        var template=new LocalItemTemplate(6001,LocalItemKind.Stackable,65,176,ushort.MaxValue,99,0,1,ushort.MaxValue,new('F',64));
        return LocalDungeonDropCatalog.Parse("[gold drop ref table]\n100 123 0\n",ground,
            [new(6001,100,1,0,1,new('F',64),template,false)],[definition]);
    }
    private static async Task Transaction(int scenario=0,bool channel=false,bool backtrack=false,bool revival=false)
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        var schema=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
        await using(var db=await fixture.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText="""
                INSERT INTO local_entry_accounts(account,phase) VALUES('local',5);
                INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',0);
                INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
                UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1
                """;await command.ExecuteNonQueryAsync();
        }
        await using var lease=await MySqlWriteLease.AcquireAsync(fixture.Factory,schema.DatabaseId,default);
        var store=new MySqlStateStore(lease);Guid owner=Guid.NewGuid();LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
        var characterTemplate=new LocalCharacterTemplate(0,new(keys.ToImmutableDictionary(k=>k,k=>k=="hp_max"?100L:k=="mp_max"?80L:1L)),new('C',64))
        {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(8718,1)},true)};
        using(var write=await store.PrepareCreateAsync(account,"WeiyangGround",characterTemplate,1,default)){write.Commit();account=write.Proposed;}
        ushort savedTown=channel?(ushort)1:(ushort)125;ushort savedArea=channel?(ushort)0:(ushort)1;
        var selected=account.Characters.Single() with {Town=savedTown,Area=savedArea};
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=channel?LocalEntryPhase.Selected:LocalEntryPhase.TownReady,Selected=selected},false,default)){write.Commit();account=write.Proposed;}
        await using(var db=await fixture.Factory.OpenAsync(default))
        {
            using var seedLevel=db.CreateCommand();seedLevel.CommandText="UPDATE local_entry_characters SET level=100,town=@town,area=@area WHERE id=@id";
            seedLevel.Parameters.AddWithValue("@town",savedTown);seedLevel.Parameters.AddWithValue("@area",savedArea);
            seedLevel.Parameters.AddWithValue("@id",account.Selected!.Id);await seedLevel.ExecuteNonQueryAsync();
        }
        account=await store.ReadLocalEntryAsync(owner,account.Epoch,default);
        var dungeons=new Dungeon{Altar=scenario==2,CommonCount=backtrack?0:21,CoinLimit=revival?100:null,RevivalBuff=revival?(byte)143:null};var runtime=new Runtime{Chest=scenario==1,Altar=scenario==2};var odd=new Odd();var templates=new Templates();var rules=new LocalWeiyangGroundRules(dungeons,runtime,odd,templates);
        var compassTemplate=templates.Get(501)!;var compassState=LocalWeiyangCompassPlanner.Generate(dungeons,501,_=>0).State;
        Guid compassUid=Guid.NewGuid();var core=new byte[119];
        // Deliberate isolated-fixture inventory seed. Production admission below
        // consumes this full registered instance through its actual store proof.
        await using(var db=await fixture.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText="""
                INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
                INSERT INTO local_asset_position_registry(account,location,slot) VALUES('local',48,0);
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES('local',NULL,@instance,@template,1,48,0,@attributes,@core,X'')
                """;
            command.Parameters.AddWithValue("@uid",compassUid.ToByteArray());command.Parameters.AddWithValue("@instance",compassUid.ToString("N"));
            command.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(compassTemplate));
            command.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(new LocalItemAttributes(0,0){WeiyangCompass=compassState}));
            command.Parameters.AddWithValue("@core",core);await command.ExecuteNonQueryAsync();
        }
        var assets=await store.ReadAssetsAsync(account,default);var body=new byte[18];body[13]=2;
        Check.Equal(channel?LocalEntryPhase.Selected:LocalEntryPhase.TownReady,account.Phase);Check.Equal((byte)100,account.Selected!.Level);
        Check.True(account.Selected.Gameplay.Initialized);Check.True(account.Selected.Gameplay.Progression.Hp>0);
        Check.Equal(savedTown,account.Selected.Town);Check.Equal(savedArea,account.Selected.Area);
        Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)8718));
        var entrance=new LocalTownPoint(126,2,600,300,5);
        var lobby=new LocalChannelState(LocalChannelKind.SpecialLobby,true,entrance){SpecialChannelId=69};
        var admission=LocalWeiyangEntryRules.Plan(account,assets,0,body.ToImmutableArray(),dungeons,runtime,odd,templates,Guid.NewGuid(),7,DateTimeOffset.UtcNow,bound=>scenario==2&&bound==2?1:0,channel?entrance:null);
        if(channel)
        {
            var executor=new LocalWeiyangEntryExecutor(store,new ChannelTowns(),dungeons,runtime,odd,templates,new FoundationExecutor(),true,random:_=>0);
            LocalDungeonState active=LocalDungeonState.Empty;
            CommandContext EntryContext()=>new(owner,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalChannelState),lobby).Add(typeof(LocalDungeonState),active)));
            var command=new LocalWeiyangDungeonCommand(9,2,0,body.ToImmutableArray());
            var preview=await executor.ExecuteAsync(command with {Operation=0,Body=command.Body.SetItem(13,0)},EntryContext(),default);
            Check.Equal(LocalWeiyangDungeonStatus.Previewed,((LocalWeiyangDungeonOutcome)preview.Outcome!).Result);
            var removed=await executor.ExecuteAsync(command with {Operation=1,Body=command.Body.SetItem(13,1)},EntryContext(),default);
            Check.True(removed.Prepared is null);Check.Equal(LocalWeiyangDungeonStatus.Cancelled,((LocalWeiyangDungeonOutcome)removed.Outcome!).Result);
            Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));
            var afterRemoval=await store.ReadLocalEntryAsync(owner,account.Epoch,default);
            Check.Equal(account.Selected!.Gameplay.Progression,afterRemoval.Selected!.Gameplay.Progression);
            var rolled=await executor.ExecuteAsync(command,EntryContext(),default);
            Check.True(rolled.Prepared is not null,(rolled.Outcome as LocalWeiyangDungeonOutcome)?.Reason??"Channel admission was not prepared");
            rolled.Prepared!.Dispose();Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));
            var admitted=await executor.ExecuteAsync(command,EntryContext(),default);
            Check.True(admitted.Prepared is not null,(admitted.Outcome as LocalWeiyangDungeonOutcome)?.Reason??"Channel admission was not prepared");
            using(admitted.Prepared!)
            {
                var outcome=(LocalWeiyangDungeonOutcome)admitted.Prepared!.Success.Outcome!;Check.True(admitted.Prepared.Commit() is null);
                account=outcome.Account;assets=outcome.Assets!;active=outcome.Run;admission=admission with {Entry=active.WeiyangEntry!};
            }
            Check.True(active.Current(account));Check.Equal(LocalEntryPhase.Selected,account.Phase);
            Check.Equal(LocalWeiyangDungeonStatus.Replayed,((LocalWeiyangDungeonOutcome)(await executor.ExecuteAsync(command,EntryContext(),default)).Outcome!).Result);
            Check.Equal(LocalWeiyangDungeonStatus.Rejected,((LocalWeiyangDungeonOutcome)(await executor.ExecuteAsync(command with {Body=command.Body.SetItem(0,1)},EntryContext(),default)).Outcome!).Result);
            Check.Equal(LocalWeiyangDungeonStatus.Rejected,((LocalWeiyangDungeonOutcome)(await executor.ExecuteAsync(command with {Operation=0,Body=command.Body.SetItem(13,0)},EntryContext(),default)).Outcome!).Result);
            var loader=new LocalDungeonExecutor(store,new ChannelTowns(),new ChannelNoDungeons(),new FoundationExecutor(),store);
            var loaded=(LocalDungeonOutcome)(await loader.ExecuteAsync(new LocalDungeonLoadedCommand(),EntryContext(),default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded,loaded.Result);Check.Equal(LocalDungeonPhase.Ready,loaded.Run.Phase);
            Check.True(LocalPotionRules.CanUse(account,loaded.Run,null,null));
        }
        else using(var write=await store.PrepareWeiyangEntryAsync(account,assets,admission,dungeons,runtime,odd,templates,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.True(assets.Items.IsEmpty);Check.True(assets.Receipts.ContainsKey(admission.Entry.ReceiptKey));
        var definition=admission.Entry.RunPlan.Definition;var room=definition.Rooms.Single(r=>scenario==0?r.X==definition.BossX&&r.Y==definition.BossY:r.X==1&&r.Y==(scenario==2?1:0));
        var run=new LocalDungeonState(owner,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,246,[],definition,admission.Entry.RunPlan.Seed)
        {RunId=admission.Entry.RunPlan.RunId,WeiyangEntry=admission.Entry,Room=room,RewardLevel=100,InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
        var chestSources=scenario==1?new Chests(runtime.GetStaticProjection(201,0).Definition with {UsesOrdinaryRewards=true,UsesOrdinaryMonsterDrops=true}):null;
        ILocalDungeonDropCatalog inner=chestSources is null?new Inner():NativeChest(chestSources.PreparedStaticChestDefinitions.Single());
        int draws=0;var drops=new LocalWeiyangDropCatalog(inner,rules,bound=>{draws++;return 0;},chestSources);
        var combat=new LocalDungeonCombatExecutor(store,new EmptyQuests(),new Progression(),new Experience(),new FoundationExecutor(),true,drops);
        var pickups=new LocalDungeonPickupExecutor(store,new FoundationExecutor(),weiyang:rules);
        LocalDungeonSettlementState settlementState=LocalDungeonSettlementState.Empty;
        LocalTownRecovery recovery=LocalTownRecovery.Empty;
        var pendingConfirmation=LocalDungeonPendingConfirmationState.Empty;
        CommandContext Context()=>new(owner,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run).Add(typeof(LocalDungeonSettlementState),settlementState)
            .Add(typeof(LocalDungeonPendingConfirmationState),pendingConfirmation).Add(typeof(LocalTownRecovery),recovery).Add(typeof(LocalChannelState),channel?lobby:new(LocalChannelKind.Town))));
        if(revival){await RevivalBudget(fixture,store,account,assets,run);return;}
        var settlement=new LocalDungeonSettlementExecutor(store,store,new LocalRevivalExecutor(store,new FoundationExecutor()));
        async Task<LocalDungeonSettlementOutcome> Settle(SessionCommand command)
        {
            var effect=await settlement.ExecuteAsync(command,Context(),default);LocalDungeonSettlementOutcome outcome;
            if(effect.Prepared is {} prepared)
            {
                using(prepared){outcome=(LocalDungeonSettlementOutcome)prepared.Success.Outcome!;Check.True(prepared.Commit() is null);}
            }
            else outcome=(LocalDungeonSettlementOutcome)effect.Outcome!;
            foreach(var state in outcome.StateChanges)
                switch(state)
                {
                    case LocalAccountSnapshot next:account=next;break;
                    case LocalAssetsSnapshot next:assets=next;break;
                    case LocalDungeonState next:run=next;break;
                    case LocalDungeonSettlementState next:settlementState=next;break;
                    case LocalDungeonPendingConfirmationState next:pendingConfirmation=next;break;
                    case LocalTownRecovery next:recovery=next;break;
                    case LocalChannelState next:lobby=next;break;
                }
            return outcome;
        }

        var navigator=new LocalDungeonExecutor(store,new ChannelTowns(),new ChannelNoDungeons(),new FoundationExecutor(),store,new EmptyQuests(),true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
        {
            var effect=await navigator.ExecuteAsync(command,Context(),default);LocalDungeonOutcome outcome;
            if(effect.Prepared is {} prepared)
            {using(prepared){outcome=(LocalDungeonOutcome)prepared.Success.Outcome!;Check.True(prepared.Commit() is null);}}
            else outcome=(LocalDungeonOutcome)effect.Outcome!;
            if(outcome.Apply){account=outcome.Account;assets=outcome.Assets??assets;run=outcome.Run;}
            return outcome;
        }
        bool deferredResultQueued=false;
        bool resultDrained=false;
        async Task MoveRoom(byte x)
        {
            var moved=await Navigate(new LocalDungeonMoveCommand(x,0));
            Check.Equal(LocalDungeonStatus.RoomStarted,moved.Result);Check.True(moved.Apply);
            Check.Equal(LocalDungeonPhase.Loading,run.Phase);
            Check.Equal(LocalDungeonStatus.RoomReplay,(await Navigate(new LocalDungeonMoveCommand(x,0))).Result);
            if(backtrack&&channel&&run.DungeonCleared&&!deferredResultQueued)
            {
                var body=new byte[42];body[^1]=0xA5;var report=new LocalDungeonPlayResultCommand(0,body.ToImmutableArray());
                var deferred=await Settle(report);Check.Equal("ResultDeferred",deferred.Result.ToString());Check.True(deferred.Apply);
                Check.True(!settlementState.ResultSent);
                deferred=await Settle(report);Check.Equal("ResultDeferred",deferred.Result.ToString());Check.True(!deferred.Apply);
                Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Settle(report with {CompleteBody=report.CompleteBody.SetItem(41,1)})).Result);
                Check.Equal((ushort)0,pendingConfirmation.WeiyangResult!.Sequence);
                Check.Equal(LocalDungeonSettlementStatus.ConfirmationSkipped,(await Settle(new LocalDungeonDrainWeiyangResultCommand(Guid.NewGuid()))).Result);
                deferredResultQueued=true;
            }
            if(backtrack&&!channel&&run.DungeonCleared&&!deferredResultQueued)
            {
                ushort boss=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=room})));
                var body=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(body,account.Selected!.Id);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),boss);
                var report=new LocalDungeonBossConfirmationCommand(boss,account.Selected.Id,body.ToImmutableArray()){Sequence=51};
                Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Settle(report)).Result);
                Check.Equal((ushort)51,pendingConfirmation.Confirmations.Single().Sequence);
                Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Settle(report)).Result);
                deferredResultQueued=true;
            }
            if(run.DungeonCleared&&settlementState.ResultSent)
            {
                Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Settle(new LocalDungeonCardScrollCommand())).Result);
                Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Settle(new LocalDungeonCardLayoutCommand())).Result);
            }
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            Check.Equal(LocalDungeonPhase.Ready,run.Phase);
            if(pendingConfirmation.WeiyangResult is not null)
            {
                var valid=pendingConfirmation;pendingConfirmation=valid with {ResourceHash=new('0',64)};
                Check.Equal(LocalDungeonSettlementStatus.ConfirmationSkipped,(await Settle(new LocalDungeonDrainWeiyangResultCommand(run.RunId))).Result);
                pendingConfirmation=valid;
                var completed=await Settle(new LocalDungeonDrainWeiyangResultCommand(run.RunId));
                Check.Equal(LocalDungeonSettlementStatus.WeiyangCompleted,completed.Result);Check.True(completed.Apply);
                Check.True(pendingConfirmation==LocalDungeonPendingConfirmationState.Empty);resultDrained=true;
            }
        }
        if(backtrack)
        {
            run=run with {Room=definition.Start,Phase=LocalDungeonPhase.Loading,InitializedRooms=[]};
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            await MoveRoom(1);await MoveRoom(2);
        }
        ushort actor=LocalDungeonNavigation.ActorBase(run);var deathBody=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(deathBody,actor);BinaryPrimitives.WriteUInt16LittleEndian(deathBody.AsSpan(4),account.Selected.Id);
        var death=new LocalDungeonDeathCommand(actor,account.Selected.Id,deathBody.ToImmutableArray());
        var confirmationBody=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmationBody,account.Selected!.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmationBody.AsSpan(2),actor);
        var confirmation=new LocalDungeonBossConfirmationCommand(actor,account.Selected.Id,confirmationBody.ToImmutableArray());

        if(scenario==1)Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,(await Settle(confirmation)).Result);
        if(scenario==0&&!channel)
        {
            Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Settle(confirmation)).Result);
            Check.True(pendingConfirmation.Current(account,run));
            Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Settle(confirmation)).Result);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Settle(confirmation with {CompleteBody=confirmation.CompleteBody.SetItem(38,1)})).Result);
            Check.Equal(LocalDungeonSettlementStatus.ConfirmationSkipped,(await Settle(new LocalDungeonTryConfirmPendingCommand())).Result);
            Check.True(!run.DungeonCleared);Check.True(!assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,actor)));
        }
        if(scenario==2)
        {
            var rolled=await combat.ExecuteAsync(death,Context(),default);Check.True(rolled.Prepared is not null,(rolled.Outcome as LocalDungeonCombatOutcome)?.Reason??"Altar death was not prepared");
            Check.True(((LocalDungeonCombatOutcome)rolled.Prepared!.Success.Outcome!).Run.WeiyangAltarObservations.ContainsKey(actor));
            rolled.Prepared.Dispose();Check.True(run.WeiyangAltarObservations.IsEmpty);
            Check.True(!(await store.ReadAssetsAsync(account,default)).Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,actor)));
        }
        var effect=await combat.ExecuteAsync(death,Context(),default);
        Check.True(effect.Prepared is not null,(effect.Outcome as LocalDungeonCombatOutcome)?.Reason??"Death was not prepared");
        using(effect.Prepared!)
        {
            var outcome=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;Check.True(effect.Prepared.Commit() is null);
            account=outcome.Account;assets=outcome.Assets!;run=outcome.Run;
        }
        Check.Equal(scenario==1?1:2,run.GroundDrops.Count);Check.Equal(0,assets.Items.Length);int committedDraws=draws;
        if(backtrack)
        {
            var clear=run;long beforeMove=assets.Revision;ushort fatigue=account.Selected!.Gameplay.Progression.Fatigue;
            if(channel)Check.Equal(LocalDungeonSettlementStatus.Entered,(await Settle(confirmation)).Result);
            await MoveRoom(1);
            Check.Equal(actor,LocalWeiyangCompletion.RequireClear(account,assets,run));
            Check.Equal(clear.RunId,run.RunId);Check.Equal(clear.Seed,run.Seed);Check.Equal(clear.ClearElapsedMilliseconds,run.ClearElapsedMilliseconds);
            Check.True(clear.MonsterExperienceTotals.SequenceEqual(run.MonsterExperienceTotals));
            Check.True(clear.DeadActors.SetEquals(run.DeadActors));Check.Equal(clear.GroundDrops,run.GroundDrops);
            Check.Equal(beforeMove,assets.Revision);Check.Equal(fatigue,account.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(99,0))).Result);
            var known=run;run=run with {InitializedRooms=run.InitializedRooms.Remove((0,0))};
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(0,0))).Result);run=known;
            run=run with {ClearedRooms=run.ClearedRooms.Remove((0,0))};
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(0,0))).Result);run=known;
            var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)];
            assets=assets with {Receipts=assets.Receipts.Remove(receipt.Key)};
            Check.Throws<InvalidDataException>(()=>LocalWeiyangCompletion.RequireClear(account,assets,run));
            assets=assets with {Receipts=assets.Receipts.Add(receipt.Key,receipt)};
            await MoveRoom(2);Check.True(!run.CreateCurrentRoom);
        }
        if(scenario==0)
        {
            Check.Equal(actor,LocalWeiyangCompletion.RequireClear(account,assets,run));
            Check.Throws<InvalidDataException>(()=>LocalWeiyangCompletion.RequireClear(account,assets,run with {ClearElapsedMilliseconds=run.ClearElapsedMilliseconds+1}));
            Check.Throws<InvalidDataException>(()=>LocalWeiyangCompletion.RequireClear(account,assets,run with {DeadActors=run.DeadActors.Add(65534)}));
        }
        if(scenario==2)
        {
            Check.True(run.WeiyangAltarObservations.ContainsKey(actor));
            run=run with {WeiyangAltarObservations=ImmutableDictionary<ushort,LocalWeiyangAltarObservation>.Empty};
        }
        var repeated=await combat.ExecuteAsync(death,Context(),default);Check.Equal(backtrack&&channel?LocalDungeonCombatStatus.Accepted:LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)repeated.Outcome!).Result);Check.Equal(committedDraws,draws);
        if(!backtrack||!channel)
        {
            var statsBody=death.CompleteBody.ToArray();statsBody[18]=7;statsBody[^1]^=0x5A;
            var statsReplay=await combat.ExecuteAsync(death with {CompleteBody=statsBody.ToImmutableArray()},Context(),default);
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)statsReplay.Outcome!).Result);
            Check.True(statsReplay.Prepared is null);Check.Equal(committedDraws,draws);
            var wrongOwnerBody=statsBody.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(wrongOwnerBody.AsSpan(4),999);
            var wrongOwner=await combat.ExecuteAsync(new LocalDungeonDeathCommand(actor,999,wrongOwnerBody.ToImmutableArray()),Context(),default);
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)wrongOwner.Outcome!).Result);
        }
        var changedDeath=await combat.ExecuteAsync(death with {CompleteBody=death.CompleteBody.SetItem(death.CompleteBody.Length-1,1)},Context(),default);
        Check.Equal(backtrack&&channel?LocalDungeonCombatStatus.Accepted:LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)changedDeath.Outcome!).Result);Check.Equal(committedDraws,draws);
        var ground=run.GroundDrops.Values.OrderBy(g=>g.ObjectKey).ToArray();
        LocalDungeonPickupCommand Pickup(uint key)
        {var bytes=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(bytes,key);return new(key,bytes.ToImmutableArray());}
        var first=Pickup(ground[0].ObjectKey);
        if(scenario!=1)
        {
        var unconfigured=await new LocalDungeonPickupExecutor(store,new FoundationExecutor()).ExecuteAsync(first,Context(),default);
        Check.Equal(LocalDungeonPickupStatus.Rejected,((LocalDungeonPickupOutcome)unconfigured.Outcome!).Result);
        var planned=LocalAssetMutations.PlanChange(account,assets,[],[LocalWeiyangGroundRewards.ToGrant(ground[0].Reward)],new(),preferQuickSlots:false);
        ushort plannedSlot=LocalAssetMutations.Granted(assets,planned).Single().Slot;
        string pickupKey=LocalDungeonDropRules.PickupKey(run,room,first.ObjectKey);
        var deathReceipt=assets.Receipts[ground[0].DeathKey];
        string pickupInput=LocalDungeonDropRules.PickupInput(account,run,room,ground[0],drops.Hash,deathReceipt,first);
        planned=LocalAssetMutations.PlanChange(account,planned,[],[],new(),new(pickupKey,pickupInput,JsonSerializer.Serialize(new LocalDungeonPickupReceiptResult(ground[0],plannedSlot))));
        rules.ValidatePickup(account,assets,account.Selected!,planned,new(run,first));
        Check.Throws<InvalidDataException>(()=>rules.ValidatePickup(account,assets with {Receipts=assets.Receipts.Remove(admission.Entry.ReceiptKey)},account.Selected!,planned,new(run,first)));
        var forgedGround=ground[0] with {Reward=ground[0].Reward with {QualitySeed=99}};
        Check.Throws<InvalidDataException>(()=>rules.ValidatePickup(account,assets,account.Selected!,planned,new(run with {GroundDrops=run.GroundDrops.SetItem(first.ObjectKey,forgedGround)},first)));
        }
        var rollback=await pickups.ExecuteAsync(first,Context(),default);
        Check.True(rollback.Prepared is not null,(rollback.Outcome as LocalDungeonPickupOutcome)?.Reason??"Pickup was not prepared");
        var proposed=((LocalDungeonPickupOutcome)rollback.Prepared!.Success.Outcome!).Assets!;
        rollback.Prepared.Dispose();
        Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));Check.Equal(committedDraws,draws);
        if(scenario!=1)await Check.ThrowsAsync<InvalidDataException>(async()=>{using var bypass=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,proposed,default);});
        foreach(var drop in ground)
        {
            var command=Pickup(drop.ObjectKey);var pending=await pickups.ExecuteAsync(command,Context(),default);
            Check.True(pending.Prepared is not null,(pending.Outcome as LocalDungeonPickupOutcome)?.Reason??"Pickup retry was not prepared");
            using(pending.Prepared!)
            {
                var outcome=(LocalDungeonPickupOutcome)pending.Prepared!.Success.Outcome!;Check.True(pending.Prepared.Commit() is null);
                account=outcome.Account;assets=outcome.Assets!;run=outcome.Run;
            }
            var replay=await pickups.ExecuteAsync(command,Context(),default);Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);
            var conflicting=await pickups.ExecuteAsync(command with {CompleteBody=command.CompleteBody.SetItem(6,1)},Context(),default);
            Check.Equal(LocalDungeonPickupStatus.Rejected,((LocalDungeonPickupOutcome)conflicting.Outcome!).Result);
        }
        Check.Equal(scenario==1?0:2,assets.Items.Length);Check.True(assets.Items.All(r=>r.InstanceId!=Guid.Empty));Check.Equal(scenario==1?0:2,assets.Items.Select(r=>r.InstanceId).Distinct().Count());
        if(scenario!=1)
        {
            Check.Equal(1,assets.Items.Count(r=>r.Location==47&&r.Attributes.WeiyangOdd is not null));
            Check.Equal(1,assets.Items.Count(r=>r.Location==48&&r.Attributes.WeiyangCompass is not null));
        }
        else Check.Equal(123L,assets.Gold);
        Check.Equal(committedDraws,draws);
        Check.True(run.GroundDrops.IsEmpty);
        if(scenario==0)
        {
            if(backtrack)await MoveRoom(1);
            var resultBody=new byte[42];resultBody[^1]=0xA5;
            var play=new LocalDungeonPlayResultCommand(0,resultBody.ToImmutableArray());long revision=assets.Revision;
            var entered=await Settle(backtrack||channel?confirmation:new LocalDungeonTryConfirmPendingCommand());
            Check.Equal(backtrack&&channel?LocalDungeonSettlementStatus.EntryReplay:LocalDungeonSettlementStatus.Entered,entered.Result);
            Check.True(entered.Apply||backtrack&&channel);Check.True(pendingConfirmation.Confirmations.IsEmpty);Check.Equal(actor,entered.Settlement!.BossActor);Check.Equal(resultDrained,entered.Settlement.ResultSent);
            Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Settle(confirmation)).Result);
            Check.Equal(revision,assets.Revision);
            Check.True(!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(run)));
            var completed=await Settle(play);Check.Equal(LocalDungeonSettlementStatus.WeiyangCompleted,completed.Result);Check.Equal(!resultDrained,completed.Apply);
            Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Settle(confirmation)).Result);
            Check.True(settlementState.ResultSent);
            var replay=await Settle(play);Check.Equal(LocalDungeonSettlementStatus.WeiyangCompleted,replay.Result);Check.True(!replay.Apply);
            Check.Equal(revision,assets.Revision);
            Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Settle(new LocalDungeonCardScrollCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Settle(new LocalDungeonCardLayoutCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Settle(new LocalDungeonFreeCardCommand())).Result);
            if(backtrack)
            {
                await MoveRoom(0);
                Check.Equal(LocalDungeonSettlementStatus.WeiyangCompleted,(await Settle(play)).Result);
                Check.True(settlementState.ResultSent);Check.Equal(revision,assets.Revision);
            }
            var exit=new LocalDungeonSettlementExitCommand(1,2,ImmutableArray.Create((byte)1,(byte)2));
            Guid completedRun=run.RunId;
            Check.Equal(LocalDungeonSettlementStatus.Exited,(await Settle(exit)).Result);Check.Equal(LocalDungeonPhase.Idle,run.Phase);
            if(backtrack)Check.Equal(LocalDungeonSettlementStatus.ConfirmationSkipped,(await Settle(new LocalDungeonDrainWeiyangResultCommand(completedRun))).Result);
            revision=assets.Revision;Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Settle(exit)).Result);
            Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Settle(new LocalDungeonCardScrollCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Settle(new LocalDungeonCardLayoutCommand())).Result);
            Check.Equal(revision,assets.Revision);
            if(channel)
            {
                Check.True(recovery.WeiyangChannel&&recovery.Current(account));
                Check.True(lobby.PendingPlacement);
                var blocked=await new LocalWeiyangEntryExecutor(store,new ChannelTowns(),dungeons,runtime,odd,templates,new FoundationExecutor(),true)
                    .ExecuteAsync(new LocalWeiyangDungeonCommand(10,0,0,ImmutableArray.Create(new byte[18])),Context(),default);
                Check.Equal(LocalWeiyangDungeonStatus.Rejected,((LocalWeiyangDungeonOutcome)blocked.Outcome!).Result);
                var arrival=(LocalEntryOutcome)(await new LocalEntryExecutor(store,new ChannelNoCharacters(),new ChannelTowns())
                    .ExecuteAsync(new LocalPositionCommand(0,0,5),Context(),default)).Outcome!;
                Check.Equal(LocalEntryStatus.SpecialLobbyArrival,arrival.Status);
                Check.Equal(entrance,arrival.Channel!.Position!);Check.True(!arrival.Channel.PendingPlacement);
                lobby=arrival.Channel;
                var restoredTown=(LocalTownRecoveryOutcome)(await new LocalRevivalExecutor(store,new FoundationExecutor())
                    .ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),Context(),default)).Outcome!;
                Check.True(restoredTown.Restored);Check.Equal(LocalEntryPhase.Selected,account.Phase);
                Check.Equal(savedTown,account.Selected!.Town);Check.Equal(savedArea,account.Selected.Area);
                assets=restoredTown.Assets!;recovery=LocalTownRecovery.Empty;
            }
        }
        if(backtrack)return;
        if(scenario==0)
        {
            // Continue with the actual committed ground reward, not a separately
            // seeded jade. This connects pickup materialization to first-wear
            // unsealing and persisted equipment state across cold store reads.
            var picked=assets.Items.Single(row=>row.Location==47);
            var reward=ground.Single(drop=>drop.Reward.Template?.Kind==LocalItemKind.WeiyangOdd);
            var generated=LocalWeiyangGroundRewards.ToGrant(reward.Reward);
            Check.Equal(generated.Attributes.WeiyangOdd,picked.Attributes.WeiyangOdd);
            Check.Equal((byte)1,picked.Attributes.Binding);
            Guid identity=picked.InstanceId;ushort bagSlot=picked.Slot;
            long gold=assets.Gold,accountRevision=assets.AccountRevision;
            var receipts=assets.Receipts;
            var compass=assets.Items.Single(row=>row.Location==48);

            LocalWeiyangMovePlan Move(ushort destination)
            {
                var source=assets.Items.Single(row=>row.InstanceId==identity);
                return LocalWeiyangMoveRules.Plan(account,assets,
                    new(20,47,source.Slot,source.Template.TemplateId,1,47,destination,0,0,uint.MaxValue,0,0),
                    channel?LocalWeiyangAssetScene.Capture(Context(),account):null);
            }
            async Task<IPreparedLocalAssetsWrite> PrepareMove(LocalWeiyangMovePlan plan)
                =>channel?await store.PrepareWeiyangMoveAsync(account,assets,plan,default)
                    :await store.PrepareAssetsAsync(account,assets,plan.Assets,default);
            async Task CommitMove(LocalWeiyangMovePlan plan)
            {
                if(channel)
                {
                    var executor=new LocalWeiyangInventoryExecutor(store,new FoundationExecutor());
                    var effect=await executor.ExecuteAsync(new LocalAssetsMoveCommand(plan.Request),Context(),default);
                    Check.True(effect.Prepared is not null,(effect.Outcome as LocalAssetsOutcome)?.Reason??"Channel jade move was not prepared");
                    using var pending=effect.Prepared!;var outcome=(LocalAssetsOutcome)pending.Success.Outcome!;
                    Check.True(pending.Commit() is null);account=outcome.Account;assets=outcome.Assets!;
                }
                else
                {
                    using var pending=await PrepareMove(plan);pending.Commit();account=pending.ProposedAccount;assets=pending.ProposedAssets;
                }
            }
            async Task ReloadMoved()
            {
                await fixture.Factory.ClearPoolAsync();var reopened=new MySqlStateStore(lease);
                var freshAccount=await reopened.ReadLocalEntryAsync(owner,account.Epoch,default);
                var freshAssets=await reopened.ReadAssetsAsync(freshAccount,default);
                Check.True(LocalItemRules.SameAssets(assets,freshAssets));
                Check.Equal(gold,freshAssets.Gold);Check.Equal(accountRevision,freshAssets.AccountRevision);
                Check.Equal(receipts.Count,freshAssets.Receipts.Count);
                foreach(var receipt in receipts)
                    Check.Equal(JsonSerializer.Serialize(receipt.Value),JsonSerializer.Serialize(freshAssets.Receipts[receipt.Key]));
                Check.True(freshAssets.Items.Any(row=>LocalItemRules.Same(compass,row)));
                Check.Equal(channel?LocalEntryPhase.Selected:LocalEntryPhase.TownReady,freshAccount.Phase);
                Check.Equal(savedTown,freshAccount.Selected!.Town);Check.Equal(savedArea,freshAccount.Selected.Area);
                account=freshAccount;assets=freshAssets;
            }

            var beforeWear=assets;var wearing=Move(LocalWeiyangAssetRules.RealWear);
            using(var rolled=await PrepareMove(wearing))
            {
                var proposedWorn=rolled.ProposedAssets.Items.Single(row=>row.InstanceId==identity);
                Check.Equal(LocalWeiyangAssetRules.RealWear,proposedWorn.Slot);
                Check.Equal((byte)0,proposedWorn.Attributes.Binding);
                Check.Equal(picked.Attributes.WeiyangOdd,proposedWorn.Attributes.WeiyangOdd);
            }
            Check.True(LocalItemRules.SameAssets(beforeWear,await store.ReadAssetsAsync(account,default)));
            await CommitMove(wearing);
            await ReloadMoved();
            var equipped=assets.Items.Single(row=>row.InstanceId==identity);
            Check.Equal(LocalWeiyangAssetRules.RealWear,equipped.Slot);
            Check.Equal(picked.Attributes with {Binding=0},equipped.Attributes);
            Check.True(picked.Raw119.SetItem(13,0).AsSpan().SequenceEqual(equipped.Raw119.AsSpan()));
            Check.Throws<InvalidDataException>(()=>Move(LocalWeiyangAssetRules.VirtualWearFirst));

            var removing=Move(bagSlot);
            await CommitMove(removing);
            await ReloadMoved();
            var returned=assets.Items.Single(row=>row.InstanceId==identity);
            Check.Equal(bagSlot,returned.Slot);Check.Equal(equipped.Attributes,returned.Attributes);
            Check.True(returned.Raw119.AsSpan().SequenceEqual(equipped.Raw119.AsSpan()));
            Check.Equal(2,assets.Items.Length);
        }
        await fixture.Factory.ClearPoolAsync();var cold=new MySqlStateStore(lease);
        var restored=await cold.ReadLocalEntryAsync(owner,account.Epoch,default);var saved=await cold.ReadAssetsAsync(restored,default);
        Check.True(LocalItemRules.SameAssets(assets,saved));
        Check.Equal(savedTown,restored.Selected!.Town);Check.Equal(savedArea,restored.Selected.Area);
        foreach(var row in assets.Items)Check.True(saved.Items.Any(other=>LocalItemRules.Same(row,other)));
    }
}
