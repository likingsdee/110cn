using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ScriptTerminalTransactionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Awakening cinematic terminal SQLite rollback replay and historical town claim",()=>Lifecycle(false));
        yield return("Awakening ACT terminal requires three committed APC deaths before historical town claim",()=>Lifecycle(true));
        yield return("Awakening loaded layer shares terminal identity rollback replay and historical claim",()=>Lifecycle(true,layer:true));
        yield return("Awakening terminal exact death replay remains valid after same-run quest claim",()=>Lifecycle(false,true));
        yield return("Upper awakening6413 cinematic clears both actors with rollback replay and historical claim",()=>Lifecycle(false,upper:true));
        yield return("Upper awakening6413 reversed cinematic deaths allow same-run claim",()=>Lifecycle(false,true,upper:true));
        yield return("Aganzo spice terminal preserves statistics and commits objective with rollback replay and town claim",()=>Lifecycle(false,spice:true));
        yield return("Aganzo spice terminal allows same-run claim and rejects mismatched source",()=>Lifecycle(false,true,true));
        yield return("Aganzo player-owned terminal preserves zero rewards rollback replay and historical town claim",()=>Lifecycle(false,spice:true,playerReported:true));
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('E',64);
        public uint Reward(uint monsterLevel,uint characterLevel,uint type,decimal multiplier)=>throw new InvalidOperationException("Script and APC deaths cannot request EXP");
    }
    private static async Task Lifecycle(bool battle,bool claimInRun=false,bool spice=false,bool upper=false,bool layer=false,bool playerReported=false)
    {
        ushort id=upper?(ushort)6413:spice?(ushort)3213:battle?(ushort)6422:(ushort)12301;
        uint dungeon=upper?100000175U:spice?26U:battle?100000194U:100000325U;
        uint map=upper?100000443U:spice?53529U:battle?100000355U:100001118U,target=upper?map:spice?53529U:battle?100000442U:100001118U;
        byte x=spice?(byte)3:battle?(byte)1:(byte)0;
        var quest=LocalQuestCatalog.Parse(upper?(ushort)6414:id,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]",target+"\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n"+dungeon+" -1\n[/dungeon info]\n")
            with {Id=id,MinimumLevel=spice?(byte)30:(byte)95,MaximumLevel=100,AdvancementChain=spice?(byte)0:(byte)4};
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        string file=Path.Combine(Program.Work,"SCRIPT-TERMINAL-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0x21,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"TERMINAL",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var character=account.Selected! with {Level=100};character=LocalQuestsRules.Accept(character,assets,quest,quests);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,character,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var dummy=spice?new LocalDungeonMonster(2004,32,3){AiScriptIndex=0}:new LocalDungeonMonster(107009972,100,3){Dummy=true};
        ImmutableArray<LocalDungeonMonster> monsters=battle?[dummy,new(25437,95,0){AiScriptIndex=0},
            new(5449,95,0){AiScriptIndex=1},new(10456,95,0){AiScriptIndex=2}]:upper?[dummy,new(109011017,100,0)]:[dummy];
        var room=new LocalDungeonRoom(x,0,map,monsters){MapAliases=battle?ImmutableHashSet.Create(target):ImmutableHashSet<uint>.Empty,
            CinematicDestroys=upper?[new(0,13803,null,new('C',64)),new(1,13803,null,new('C',64))]:[]};
        if(layer)room=room with {CinematicLayer=new(x,0,100000442,[dummy],0)};
        var definition=new LocalDungeonDefinition(dungeon,spice?(byte)29:(byte)95,upper?(byte)1:spice?(byte)2:(byte)0,x,0,room)
            {Rooms=[room],ResourceHash=new('D',64),QuestConnections=ImmutableHashSet.Create(id),DisableDrops=battle,UsesOrdinaryRewards=spice};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,battle?186:185,[dungeon],definition)
            {RunId=Guid.NewGuid(),RewardLevel=100,Room=room,InitializedRooms=ImmutableHashSet.Create((x,(byte)0))};
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        var combat=new LocalDungeonCombatExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
        var questOwner=new LocalQuestsExecutor(store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        LocalDungeonDeathCommand Death(ushort actor,bool terminal)
        {
            ushort owner=terminal&&!battle&&!(spice&&playerReported)?ushort.MaxValue:account.Selected!.Id;byte[] body=new byte[spice?102:terminal?74:88];
            BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
            body[30]=spice?(byte)2:terminal?(byte)0:(byte)1;if(terminal)body[68+14*body[30]]=battle||spice?(byte)0:(byte)7;
            if(spice)
            {
                // Independent synthetic N2 grammar: actor/player statistics survive SET HP 0.
                // Deliberately not companion class F111 and not a reason at fixed offset68.
                Convert.FromHexString("11010100030000000000000002001101990101000000000000000100").CopyTo(body,31);
                body[68]=0x80;
            }
            return new(actor,owner,body.ToImmutableArray());
        }
        async Task Deny(LocalDungeonDeathCommand report)
        {
            var result=await combat.ExecuteAsync(report,Context(),default);Check.True(result.Prepared is null);
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)result.Outcome!).Result);
        }
        async Task CommitDeath(LocalDungeonDeathCommand report)
        {
            var effect=await combat.ExecuteAsync(report,Context(),default);Check.True(effect.Prepared is not null);
            using(effect.Prepared!)
            {
                var next=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;Check.True(effect.Prepared.Commit() is null);
                account=next.Account;assets=next.Assets!;run=next.Run;
            }
        }
        void Trigger(bool enabled)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false}.ToString());db.Open();using var sql=db.CreateCommand();
            sql.CommandText=enabled?"CREATE TRIGGER terminal_failure BEFORE UPDATE OF receipts_json ON local_character_receipts WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'terminal failure'); END;":"DROP TRIGGER terminal_failure";
            sql.ExecuteNonQuery();
        }
        var terminalReport=Death(402,true);var invalid=terminalReport.CompleteBody.ToArray();invalid[68+14*invalid[30]]=battle||spice?(byte)7:(byte)0;
        await Deny(terminalReport with {CompleteBody=invalid.ToImmutableArray()});
        if(upper)
        {
            // A plugin-style attributed kill cannot replace either cinematic report.
            await Deny(Death(402,false));
            var original=run;
            foreach(var noopRun in new[]{original with {Phase=LocalDungeonPhase.Loading},original with {Owner=Guid.NewGuid()},original with {Epoch=original.Epoch+1}})
            {run=noopRun;var noop=await combat.ExecuteAsync(terminalReport,Context(),default);Check.True(noop.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)noop.Outcome!).Result);}
            foreach(var wrong in new[]{original with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},
                original with {Definition=definition with {QuestConnections=ImmutableHashSet.Create((ushort)6412)}}})
            {run=wrong;await Deny(terminalReport);}
            run=original;
            // Native scene destroys dummy then Liangyue. Cover reverse delivery too.
            var first=claimInRun?Death(403,true):terminalReport;
            terminalReport=claimInRun?terminalReport:Death(403,true);
            await CommitDeath(first);Check.True(!run.DungeonCleared);
            Check.Equal(1U,account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);
            var early=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);
            Check.True(early.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)early.Outcome!).Result);
        }
        if(spice)
        {
            var originalRun=run;var originalAccount=account;
            // Keep the existing FFFF resource-scope matrix: a player-owned death
            // of a different normal APC belongs to ordinary combat, not this policy.
            var scopeBody=terminalReport.CompleteBody.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(scopeBody.AsSpan(4),ushort.MaxValue);
            var scopeReport=terminalReport with {ReportedOwnerKey=ushort.MaxValue,CompleteBody=scopeBody.ToImmutableArray()};
            foreach(var changedRoom in new[]{room with {MapId=53528},room with {X=2},room with {MapAliases=ImmutableHashSet.Create(53530U)},
                room with {Monsters=[dummy with {Code=2005}]},room with {Monsters=[dummy with {Level=31}]},
                room with {Monsters=[dummy with {AiScriptIndex=1}]},room with {Monsters=[dummy with {Dummy=true}]}})
            {
                run=originalRun with {Room=changedRoom,Definition=definition with {Start=changedRoom,Rooms=[changedRoom]},
                    InitializedRooms=ImmutableHashSet.Create((changedRoom.X,changedRoom.Y))};
                await Deny(scopeReport);
            }
            foreach(var changedRun in new[]{originalRun with {Definition=definition with {MazeIndex=1}},
                originalRun with {Definition=definition with {QuestConnections=[]}},originalRun with {Owner=Guid.NewGuid()},
                originalRun with {InitializedRooms=[]},originalRun with {Phase=LocalDungeonPhase.Loading}})
            {run=changedRun;await Deny(scopeReport);}
            run=originalRun;
            account=account with {Selected=account.Selected! with {Gameplay=account.Selected.Gameplay with {Quests=LocalQuestState.Empty}}};
            await Deny(terminalReport);account=originalAccount;
            var attributed=terminalReport.CompleteBody.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(attributed.AsSpan(4),account.Selected!.Id);
            // The 2026-10-25 real client capture reports an ordinary Aganzo kill
            // with the current player owner; both that and the uncredited FFFF
            // terminal are accepted, while any other owner stays rejected.
            using(var playerOwner=(await combat.ExecuteAsync(terminalReport with {ReportedOwnerKey=account.Selected.Id,CompleteBody=attributed.ToImmutableArray()},Context(),default)).Prepared)
                Check.True(playerOwner is not null);
            var wrongOwner=terminalReport.CompleteBody.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(wrongOwner.AsSpan(4),12345);
            await Deny(terminalReport with {ReportedOwnerKey=12345,CompleteBody=wrongOwner.ToImmutableArray()});
            BinaryPrimitives.WriteUInt16LittleEndian(attributed.AsSpan(4),0);
            await Deny(terminalReport with {ReportedOwnerKey=0,CompleteBody=attributed.ToImmutableArray()});
            var malformed=terminalReport.CompleteBody.ToArray();malformed[30]=1;
            await Deny(terminalReport with {CompleteBody=malformed.ToImmutableArray()});
            using(var abandoned=(await combat.ExecuteAsync(terminalReport,Context(),default)).Prepared!)
            {Check.True(abandoned is not null);}
            Check.True((await store.ReadAssetsAsync(account,default)).Receipts.IsEmpty);
        }
        var navigation=new LocalDungeonExecutor(store,null!,null!,new FoundationExecutor());
        var layerMove=new LocalDungeonMoveCommand(x,0){Layer=true,Sequence=17};
        if(layer)
        {
            var denied=(LocalDungeonOutcome)(await navigation.ExecuteAsync(layerMove,Context(),default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Rejected,denied.Result);Check.True(!denied.Apply);
        }
        if(battle)for(ushort actor=403;actor<=405;actor++)
        {
            await Deny(terminalReport);await CommitDeath(Death(actor,false));Check.True(!run.DungeonCleared);
            Check.Equal(1U,account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);
        }
        if(layer)
        {
            await Deny(terminalReport);
            var moved=(LocalDungeonOutcome)(await navigation.ExecuteAsync(layerMove,Context(),default)).Outcome!;
            Check.Equal(LocalDungeonStatus.RoomStarted,moved.Result);Check.True(moved.Apply);run=moved.Run;
            Check.Equal((byte)1,run.TransitionMode);Check.Equal(100000442U,run.Scene!.MapId);
            Check.True(run.CreateCurrentRoom);
            {var noop=await combat.ExecuteAsync(terminalReport,Context(),default);Check.True(noop.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)noop.Outcome!).Result);}
            var repeatedMove=(LocalDungeonOutcome)(await navigation.ExecuteAsync(layerMove,Context(),default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Rejected,repeatedMove.Result);
            var scene=run.Scene;
            var wire=LocalDungeonPackets.Start(new(definition.Id,0,x,0,x,0,scene.MapId,run.Seed,
                [new(dummy.Code,dummy.Level,dummy.Type)],LocalDungeonNavigation.SceneActorBase(run),true){TransitionMode=1});
            Check.Equal((byte)1,wire[2]);Check.Equal((byte)1,wire[13]);Check.Equal(100000442U,BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(14)));
            Check.Equal((byte)1,wire[18]);Check.Equal((ushort)402,BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(25)));
            var loaded=(LocalDungeonOutcome)(await navigation.ExecuteAsync(new LocalDungeonLoadedCommand(),Context(),default)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded,loaded.Result);run=loaded.Run;
            Check.Equal(LocalDungeonNavigation.ActorBase(run),LocalDungeonNavigation.SceneActorBase(run));
            await Deny(Death(403,false));
        }
        int before=assets.Receipts.Count;Trigger(true);await Deny(terminalReport);Trigger(false);
        Check.Equal(before,(await store.ReadAssetsAsync(account,default)).Receipts.Count);Check.True(!run.DungeonCleared);
        Check.Equal(1U,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Gameplay.Quests.Active[id].Remaining[0]);
        await CommitDeath(terminalReport);Check.True(run.DungeonCleared);Check.True(run.GroundDrops.IsEmpty);
        Check.Equal(0U,account.Selected!.Gameplay.Quests.Active[id].Remaining[0]);Check.Equal(0U,account.Selected.Gameplay.Progression.Experience);
        Check.True(assets.Items.IsEmpty);Check.True(run.MonsterExperienceTotals.All(value=>value==0));
        var committed=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,402);
        Check.True(committed.Drops.IsEmpty);Check.True(committed.QuestDrop is null);
        if(spice)
        {
            Check.True(committed.ScriptedRemoval);Check.True(!committed.UnattributedDeath);
            var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,402)];
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
            Check.Equal(LocalDungeonScriptTerminal.AganzoVersion,input.Version);
            Check.Bytes(terminalReport.CompleteBody.ToArray(),Convert.FromBase64String(input.Body));
            var changed=terminalReport.CompleteBody.ToArray();changed[35]++;
            await Deny(terminalReport with {CompleteBody=changed.ToImmutableArray()});
        }
        long revision=assets.Revision;var replay=await combat.ExecuteAsync(terminalReport,Context(),default);
        Check.True(replay.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
        Check.Equal(revision,((LocalDungeonCombatOutcome)replay.Outcome!).Assets!.Revision);
        if(claimInRun)
        {
            var inRunClaim=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);Check.True(inRunClaim.Prepared is not null);
            using(inRunClaim.Prepared!)
            {
                var next=(LocalGameplayOutcome)inRunClaim.Prepared!.Success.Outcome!;Check.True(inRunClaim.Prepared.Commit() is null);
                account=next.Account;assets=next.Assets!;
            }
            Check.True(!account.Selected!.Gameplay.Quests.Active.ContainsKey(id));
            var afterClaim=await combat.ExecuteAsync(terminalReport,Context(),default);
            Check.True(afterClaim.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)afterClaim.Outcome!).Result);
            Check.Equal(assets.Revision,((LocalDungeonCombatOutcome)afterClaim.Outcome!).Assets!.Revision);return;
        }
        Guid originRun=run.RunId;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        assets=await store.ReadAssetsAsync(account,default);run=LocalDungeonState.Empty;
        Check.Equal(originRun,LocalQuestsRules.RequireCompletedScriptTerminal(account.Selected!,assets,quest,quests,account));
        var missing=assets with {Receipts=assets.Receipts.Remove(assets.Receipts.Values.First(row=>row.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)
            &&(!upper||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(row.Result)!.RoomCleared)).Key)};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedScriptTerminal(account.Selected!,missing,quest,quests,account));
        Trigger(true);var failedClaim=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);Trigger(false);
        Check.True(failedClaim.Prepared is null);Check.True(!((await store.ReadAssetsAsync(account,default)).Receipts.ContainsKey("quest:"+id)));
        var claim=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);Check.True(claim.Prepared is not null);
        using(claim.Prepared!)
        {
            var next=(LocalGameplayOutcome)claim.Prepared!.Success.Outcome!;Check.True(claim.Prepared.Commit() is null);account=next.Account;assets=next.Assets!;
        }
        Check.True(account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0);
        var frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(assets.Receipts["quest:"+id].Result)!;Check.Equal(originRun,frozen.DungeonRunId);
        var repeated=await questOwner.ExecuteAsync(new LocalQuestCompleteCommand(id),Context(),default);
        Check.True(repeated.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)repeated.Outcome!).Result);
        Check.Equal(assets.Revision,((LocalGameplayOutcome)repeated.Outcome!).Assets!.Revision);
    }
}
