using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalEvildomWarRewardMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Evildom MySQL reward claims materialize complete talisman detail and ordinary grants for four real owners once",()=>Transaction(false));
        yield return("Evildom MySQL final death and all four complete rewards commit once before the movie and cold read together",()=>Transaction(true));
    }
    private static async Task Transaction(bool atomicFinal)
    {
        await using var f=await LocalEvildomWarAdmissionMySqlTests.Fixture.Create();var original=f.Plan();
        var mode=original[0].Mode;var room=new LocalDungeonRoom(0,0,500122,[new(42,95,3)]);
        var final=mode.Dungeons.Single(d=>d.RawFlag==1);var definition=final.Dungeon with {Start=room,Rooms=[room],UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false};
        mode=mode with {Dungeons=mode.Dungeons.SetItem(mode.Dungeons.IndexOf(final),final with {Dungeon=definition}),RewardGroupIds=[0],
            Rules=mode.Rules with {RewardGroups=[new(0,[ImmutableArray.Create(0,1,100,1,1),ImmutableArray.Create(1,0,201,5,1)])]}};
        LocalItemTemplate Item(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true};
        const string talisman="[name]\n`Synthetic talisman`\n[equipment type]\n`[talisman]` 16\n[grade]\n97\n[rarity]\n3\n[minimum level]\n95\n[usable job]\n`[swordman]`\n[/usable job]\n[useable growtype]\n1\n[/useable growtype]\n[rune skillIndex]\n9\n[attach type]\n`[trade]`\n[item category]\n`no random`\n[/item category]\n";
        var special=LocalPvfGiftSpecialResources.Parse(100400002,talisman,new('A',64));
        var box=new LocalGiftBoxDefinition(Item(100),-1,[new([new(100400002,1,null){SpecialProduct=special},new(200,3,Item(200))],[])]);
        var table=new LocalEvildomWarRewardTable(0,mode.SourceHash,[new(0,0,0,true,100,1,1,null){Container=box},new(0,1,1,false,201,5,1,new(201,1,Item(201)))]);
        var admission=original.Select(member=>
        {
            var bundle=LocalEvildomWarRewardRules.Freeze(table,member.Expected.Selected!,LocalEvildomWarAdmissionTests.Now,_=>0);
            var context=member.Context with {Rewards=bundle};
            return new LocalEvildomWarAdmissionMember(member.Expected,member.Before,context,mode,
                LocalEvildomWarAdmissionRules.Plan(member.Expected,member.Before,context,mode,LocalEvildomWarAdmissionTests.Now));
        }).ToImmutableArray();
        ImmutableArray<LocalPartyDungeonMemberResult> admitted;
        using(var entry=await f.Store.PrepareAdmissionAsync(admission,f.Token)){entry.Commit();admitted=entry.ProposedMembers;}
        var common=admission[0].Context;Guid scene=Guid.NewGuid();
        var progress=LocalEvildomWarProgressRules.StartLocalPolicy(mode,common.ChallengeId,common.Seed,0,1000);
        foreach(var kind in new[]{LocalEvildomWarDungeonAttribute.Key,LocalEvildomWarDungeonAttribute.Seal})
        {
            var route=progress.Dungeons.Single(d=>d.Attribute==kind);var id=Guid.NewGuid();
            progress=LocalEvildomWarProgressRules.Enter(progress,route.DungeonId,id,1000);
            progress=LocalEvildomWarProgressRules.Complete(progress,id,route.ActualDungeonId,"synthetic-qualified-route:"+id.ToString("N"),2000);
        }
        progress=LocalEvildomWarProgressRules.Enter(progress,final.DungeonId,scene,3000);
        byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,402);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),admitted[0].Account.Selected!.Id);
        var witness=new LocalEvildomWarCombatWitness(common.ChallengeId,common.PartyGeneration,common.PartyVersion,1,5,
            admitted[0].Account.OwnerGuid,admitted[0].Account.Selected!.Id,common.Members);
        var deaths=ImmutableArray.CreateBuilder<LocalEvildomWarCombatMember>();var quests=new Quests();
        for(int index=0;index<admitted.Length;index++)
        {
            var member=admitted[index];var account=member.Account;
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,154,[],definition,common.Seed)
                {RunId=scene,Room=room,ActorFirst=402,RewardLevel=100,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),
                    SharedPartyGeneration=common.PartyGeneration,PartyMemberCount=4,
                    EvildomWarProof=new(common.ChallengeId,common.PartyGeneration,account.OwnerGuid,account.Epoch,account.Selected.Id,
                        admission[index].Context.SelectionGeneration,scene,0,definition.ResourceHash)};
            var capture=new LocalPartyDungeonPlanningStore(f.Store);
            var executor=new LocalDungeonCombatExecutor(capture,quests,new Progression(),new Experience(),new FoundationExecutor(),enabled:true,enableServerQuestDropRolls:false);
            var snapshot=new SessionSnapshot(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
                .Add(typeof(LocalAssetsSnapshot),member.Assets).Add(typeof(LocalDungeonState),run));
            var effect=await executor.ExecuteAsync(new LocalDungeonDeathCommand(402,account.Selected.Id==witness.ReporterCharacter?account.Selected.Id:witness.ReporterCharacter,body.ToImmutableArray())
                {EvildomParty=witness},new(account.OwnerGuid,snapshot),f.Token);
            using var prepared=effect.Prepared??throw new InvalidOperationException("Synthetic final combat was not planned");
            var outcome=(LocalDungeonCombatOutcome)prepared.Success.Outcome!;var plan=capture.Plan!;
            deaths.Add(LocalEvildomWarCombatMember.Freeze(new(account,member.Assets,plan.Character,plan.Assets,outcome,capture.BattlePass,null)));
        }
        progress=LocalEvildomWarProgressRules.Complete(progress,scene,final.DungeonId,
            LocalDungeonCombatRules.DeathKey(deaths[0].Outcome.Run,room,402),4000);
        if(atomicFinal)
        {
            var combined=deaths.Select((member,index)=>LocalEvildomWarRewardClaimRules.CombineFinal(member,mode,progress,
                checked((byte)index),admission[index].Context.SelectionGeneration)).ToImmutableArray();
            string initialFacts=await f.Facts();using(var abandoned=await f.Store.PrepareCombatAsync(combined,f.Token)){}
            Check.Equal(initialFacts,await f.Facts());
            await f.Sql($"CREATE TRIGGER fail_final_reward BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={combined[^1].Expected.Selected!.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='final clear reward rollback'; END IF; END");
            try {await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await f.Store.PrepareCombatAsync(combined,f.Token);});Check.Equal(initialFacts,await f.Facts());}
            finally {await f.Sql("DROP TRIGGER fail_final_reward");}
            using var finalWrite=await f.Store.PrepareCombatAsync(combined,f.Token);finalWrite.Commit();var reader=new MySqlStateStore(f.Lease);
            var ids=new HashSet<Guid>();
            for(int index=0;index<combined.Length;index++)
            {
                var actual=await reader.ReadSocialParticipantAsync(finalWrite.ProposedMembers[index].Account,f.Token);var assets=actual.Assets!;
                var rune=actual.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
                Check.True(rune.InstanceId!=Guid.Empty&&LocalSpecialAssetsRules.DetailIdentity(rune)!=Guid.Empty);
                Check.True(rune.InstanceId!=LocalSpecialAssetsRules.DetailIdentity(rune)&&ids.Add(rune.InstanceId));
                Check.Equal(3U,assets.Items.Single(row=>row.Template.TemplateId==200).Count);Check.Equal(5U,assets.Items.Single(row=>row.Template.TemplateId==201).Count);
                var clear=assets.Receipts[LocalDungeonCombatRules.DeathKey(combined[index].Outcome.Run,room,402)];
                var reward=assets.Receipts[LocalEvildomWarRewardClaimRules.Key(common.ChallengeId)];
                Check.Equal(admitted[index].Assets.Revision+1,clear.Revision);Check.Equal(clear.Revision,reward.Revision);
                Check.True(clear.Grants.IsEmpty&&clear.SpecialGrants.IsDefaultOrEmpty);Check.Equal(2,reward.Grants.Length);Check.Equal(1,reward.SpecialGrants.Length);
                _=LocalEvildomWarRewardClaimRules.ReadCommitted(actual.Account,assets,mode,progress,combined[index].Outcome.Run,checked((byte)index),admission[index].Context.SelectionGeneration);
            }
            string finalFacts=await f.Facts();await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var repeated=await f.Store.PrepareCombatAsync(combined,f.Token);});
            Check.Equal(finalFacts,await f.Facts());return;
        }
        ImmutableArray<LocalPartyDungeonMemberResult> cleared;
        using(var death=await f.Store.PrepareCombatAsync(deaths.ToImmutable(),f.Token)){death.Commit();cleared=death.ProposedMembers;}
        var claims=cleared.Select((member,index)=>LocalEvildomWarRewardClaimRules.Plan(member.Account,member.Assets,mode,progress,
            deaths[index].Outcome.Run,checked((byte)index),admission[index].Context.SelectionGeneration)).ToImmutableArray();
        string before=await f.Facts();using(var abandoned=await f.Store.PrepareRewardClaimsAsync(claims,f.Token)){}
        Check.Equal(before,await f.Facts());
        await f.Sql($"CREATE TRIGGER fail_evildom_reward BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={claims[^1].Expected.Selected!.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='evildom reward rollback'; END IF; END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await f.Store.PrepareRewardClaimsAsync(claims,f.Token);});Check.Equal(before,await f.Facts());}
        finally{await f.Sql("DROP TRIGGER fail_evildom_reward");}
        using var awarded=await f.Store.PrepareRewardClaimsAsync(claims,f.Token);awarded.Commit();
        var cold=new MySqlStateStore(f.Lease);var allIds=new HashSet<Guid>();
        for(int index=0;index<claims.Length;index++)
        {
            var actual=await cold.ReadSocialParticipantAsync(awarded.ProposedMembers[index].Account,f.Token);
            var rune=actual.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
            Check.True(rune.InstanceId!=Guid.Empty&&LocalSpecialAssetsRules.DetailIdentity(rune)!=Guid.Empty);
            Check.True(rune.InstanceId!=LocalSpecialAssetsRules.DetailIdentity(rune));Check.True(allIds.Add(rune.InstanceId));
            Check.Equal(3U,actual.Assets!.Items.Single(row=>row.Template.TemplateId==200).Count);Check.Equal(5U,actual.Assets.Items.Single(row=>row.Template.TemplateId==201).Count);
            _=LocalEvildomWarRewardClaimRules.ReadCommitted(actual.Account,actual.Assets,mode,progress,claims[index].Run,checked((byte)index),claims[index].SelectionGeneration);
        }
        string committed=await f.Facts();await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var repeated=await f.Store.PrepareRewardClaimsAsync(claims,f.Token);});
        Check.Equal(committed,await f.Facts());
    }
    private sealed class Quests : ILocalQuestCatalog
    {public ImmutableArray<LocalQuestDefinition> All=>[];public LocalQuestDefinition? Get(ushort id)=>null;public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;}
    private sealed class Progression : ILocalProgressionCatalog
    {public long ThresholdForNext(byte level)=>long.MaxValue;public ushort SkillPointsAtLevel(byte level)=>0;public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;}
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;}
}
