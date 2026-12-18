using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed partial class LocalEvildomChallengeCoordinator
{
    private async Task<LocalEvildomChallengeResult> CombatAsync(LocalPartyIdentity sender,LocalDungeonDeathCommand report,
        LocalEvildomChallengeRuntime runtime,Participant[] participants,List<SessionReservation> held,SessionReservation owner,
        LocalEvildomChallengeWorldState state,CancellationToken token)
    {
        var reporter=participants.Single(p=>p.Member.Identity==sender);var run=reporter.Run;
        if(run.Phase==LocalDungeonPhase.Ready&&run.Scene is {} loaded&&run.InitializedRooms.Contains((loaded.X,loaded.Y))
            &&LocalDungeonCombatRules.BodyMatches(report)&&report.ActorKey==0&&report.ReportedOwnerKey==ushort.MaxValue
            &&report.CompleteBody.Length==74&&report.CompleteBody[30]==0&&report.CompleteBody.AsSpan(6,24).IndexOfAnyExcept((byte)0)<0)
            return new(true,"ScriptRemovalObserved",null,runtime.Roster,[],runtime);
        if(!clientCombatEnabled||run.Phase!=LocalDungeonPhase.Ready||run.Scene is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))
            ||run.Death is not null||report.GmAuthorized||!LocalDungeonCombatRules.BodyMatches(report)
            ||report.ActorKey is 0 or >=ushort.MaxValue||!runtime.Entry!.Members.Any(m=>m.CharacterId==report.ReportedOwnerKey))
            return Rejected(runtime.Roster,"CN combat needs the actual loaded living reporter and complete attributed native body");
        ushort actor=checked((ushort)report.ActorKey);ushort first=LocalDungeonNavigation.ActorBase(run);int index=actor-first;
        if(index<0||index>=room.Monsters.Length||room.Monsters[index].AiScriptIndex is not null)
            return Rejected(runtime.Roster,"CN death is outside the actual reporter's generated resource actors");
        var monster=room.Monsters[index];string key=LocalEvildomChallengeCombatProof.DeathKey(run.RunId,actor);
        var before=ImmutableArray.CreateBuilder<LocalAssetsSnapshot>();
        foreach(var p in participants)before.Add(await assetsStore.ReadAssetsAsync(p.Account!,p.Snapshot.Get<LocalAssetsSnapshot>(),token));
        if(run.DeadActors.Contains(actor))
        {
            try
            {
                for(int i=0;i<participants.Length;i++)
                {
                    var saved=before[i].Receipts[key];
                    var input=JsonSerializer.Deserialize<LocalEvildomChallengeDeathInput>(saved.Input)!;
                    if(saved.Revision<=0||saved.Revision>before[i].Revision||input.Policy!=LocalEvildomChallengeCombatProof.Policy
                        ||input.CompleteBody!=Convert.ToBase64String(report.CompleteBody.AsSpan())||input.Context.RunId!=run.RunId
                        ||input.Actor!=actor||input.X!=room.X||input.Y!=room.Y||input.MapId!=room.MapId)
                        throw new InvalidDataException("CN replay differs from its permanent complete native report");
                }
            }
            catch(KeyNotFoundException){return Rejected(runtime.Roster,"CN canonical death lacks its durable cohort receipt");}
            catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
            return new(true,"CombatReplay",null,runtime.Roster,participants.Select((p,i)=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Replay,p.Account!,before[i],p.Run,actor))).ToImmutableArray(),runtime);
        }
        if(run.DungeonCleared)return Rejected(runtime.Roster,"The native CN terminal clear is already committed");
        var dead=run.DeadActors.Add(actor);
        bool clear=room.Monsters.Select((m,i)=>(m,i)).All(row=>!row.m.BlocksRoom||dead.Contains(checked((ushort)(first+row.i))));
        bool terminal=clear&&room.X==runtime.Definition.BossX&&room.Y==runtime.Definition.BossY
            &&monster is {Code:407000556,Type:3}&&runtime.Definition.EvildomClearCondition==new LocalEvildomClearCondition(false,407000556,1);
        uint elapsed=terminal?checked((uint)Math.Min(uint.MaxValue,Math.Max(0,_clock.GetElapsedTime(run.StartedAtTimestamp,_clock.GetTimestamp()).TotalMilliseconds))):0;
        var facts=participants.Select(p=>new LocalEvildomChallengeSceneFact(p.Account!.OwnerGuid,p.Account.Epoch,p.Account.Selected!.Id,
            p.Member.Identity.SelectionGeneration,p.Run.Phase,p.Run.Scene?.X??0,p.Run.Scene?.Y??0,p.Run.Scene?.MapId??0,
            p.Run.Phase==LocalDungeonPhase.Ready&&p.Run.Scene is {} actual&&p.Run.InitializedRooms.Contains((actual.X,actual.Y)))).ToImmutableArray();
        var inputSource=new LocalEvildomChallengeDeathInput(LocalEvildomChallengeCombatProof.Policy,runtime.Entry!,sender.Owner,sender.Character,
            room.X,room.Y,room.MapId,actor,monster.Code,Convert.ToBase64String(report.CompleteBody.AsSpan()),facts);
        string inputText=JsonSerializer.Serialize(inputSource),result=JsonSerializer.Serialize(new LocalEvildomChallengeDeathResult(clear,terminal,0,0));
        var plans=ImmutableArray.CreateBuilder<LocalEvildomChallengeCombatMember>();var nextRuns=runtime.Runs.ToBuilder();
        try
        {
            LocalItemTemplate? material=terminal?item(LocalEvildomChallengeCombatProof.Material):null;
            if(terminal&&(material is null||material.TemplateId!=LocalEvildomChallengeCombatProof.Material||material.Kind!=LocalItemKind.Stackable
                ||material.StackLimit<3))throw new InvalidDataException("CN clear requires its actual prepared three-material template");
            for(int i=0;i<participants.Length;i++)
            {
                var p=participants[i];var account=p.Account!;var assets=before[i];
                _=LocalEvildomChallengeEntryRules.Committed(account,assets,runtime.Definition,runtime.Entry!,p.Member.Identity.SelectionGeneration);
                var changed=p.Run.Phase==LocalDungeonPhase.Idle?p.Run:p.Run with {DeadActors=dead,ClearedRooms=clear?p.Run.ClearedRooms.Add((room.X,room.Y)):p.Run.ClearedRooms,
                    DungeonCleared=terminal,ClearElapsedMilliseconds=elapsed};
                var character=LocalQuestsRules.AdvanceDungeon(account.Selected!,assets,new(key,400000105,LocalQuestDungeonEventKind.MonsterKilled,
                    checked((int)monster.Code),MonsterKind:1,MapId:room.MapId,Difficulty:2),quests);
                // Quest credit consumes the authenticated reporter's actual
                // room facts. It never substitutes that scene for a recipient.
                if(clear)character=LocalDungeonCombatRules.AdvanceRoom(character,assets,run,room,quests);
                if(terminal)character=LocalQuestsRules.AdvanceDungeon(character,assets,new($"dungeon-clear:{run.RunId:N}",400000105,
                    LocalQuestDungeonEventKind.DungeonCleared,MapId:room.MapId,Difficulty:2),quests);
                var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new LocalRewardReceipt(key,inputText,result){NoAssetGrants=true},character);
                if(terminal)
                {
                    var grant=LocalGiftBoxRules.Grant(material!,3,_clock.GetUtcNow());
                    var materialReceipt=new LocalRewardReceipt(LocalEvildomChallengeCombatProof.MaterialKey(run.RunId),
                        JsonSerializer.Serialize(new LocalEvildomChallengeMaterialReceipt(LocalEvildomChallengeCombatProof.MaterialPolicy,
                            run.RunId,runtime.Definition.ResourceHash,key,LocalEvildomChallengeCombatProof.Material,3,material!.ResourceHash,grant.Attributes.ExpiresAt)),"granted");
                    planned=LocalAssetMutations.PlanChange(account,planned,[],[grant],new(),materialReceipt,character);
                }
                var proof=new LocalEvildomChallengeCombatProof(account,assets,p.Run,changed,run,room,report,inputSource,character,planned,clear,terminal);
                var bp=new LocalBattlePassCombatProof(p.Run,changed,room,actor,quests){EvildomChallenge=proof};
                var outcome=new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,planned,changed,actor,
                    QuestChanged:!LocalItemRules.SameProfile(account.Selected!.Gameplay,character.Gameplay),Apply:true)
                    {DungeonClearCommitted=terminal,ProvenanceVersion=LocalEvildomChallengeCombatProof.Policy,QuestItemsChanged=terminal};
                plans.Add(LocalEvildomChallengeCombatMember.Freeze(new(account,assets,character,planned,outcome,bp,proof)));
                nextRuns[p.Member.Identity.Session.Id]=changed;
            }
            LocalEvildomChallengeCombatMember.ValidateMembers(plans.ToImmutable());
        }
        catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
        IPreparedLocalPartyDungeonWrite write;
        try{write=await store.PrepareCombatAsync(plans.ToImmutable(),token);}
        catch(LocalEntryPersistenceException){return Rejected(runtime.Roster,"CN whole-cohort combat preparation rolled back");}
        using(write)
        {
            if(write.ProposedMembers.Length!=participants.Length)throw new InvalidDataException("CN combat writer omitted a real member");
            var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
            for(int i=0;i<participants.Length;i++)
            {
                var p=participants[i];var plan=plans[i];var actual=write.ProposedMembers[i];
                LocalPreparedGameplayProof.Validate(new Proposed(actual),plan.Expected,plan.Before,plan.Character,plan.Assets);
                plan.Proof.ValidateMaterialized(plan.Expected,plan.Before,actual.Assets);
                projections.Add(new(p.Member.Identity,plan.Outcome with {Account=actual.Account,Assets=actual.Assets}));
            }
            var next=runtime with {Runs=nextRuns.ToImmutable()};
            if(!Publish(held,owner,state with {Runs=state.Runs.SetItem(runtime.Roster.Generation,next)},projections.ToImmutable(),write,token))
                return Rejected(runtime.Roster,"CN whole-cohort combat commit rolled back");
            return new(true,terminal?"Cleared":"CombatAccepted",null,runtime.Roster,projections.ToImmutable(),next);
        }
    }
}
