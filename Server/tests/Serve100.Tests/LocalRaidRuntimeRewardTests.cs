using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalRaidSharedPartyTests
{
    public static IEnumerable<(string,Func<Task>)> RuntimeRewardCases()
    {
        yield return("Shared actual run clear counts Ready and Dead participants, excludes Exited, retains pending offline result",RuntimeRewardParticipation);
        yield return("Shared reward opaque proof requires actual commit and retains uncertain outcome",RuntimeRewardUnknown);
        yield return("GuaranteedGoldCards always picks gold entries and MaterialMultiplier x10 scales materials with stack splitting",RuntimeRewardGuaranteedGoldAndMultiplier);
        yield return("Ozma normal phase2 party_card uses selector 3 honor boxes only at hard3 without applying MaterialMultiplier",RuntimeRewardOzmaHard3PartyCard);
    }
    private static async Task<(Fixture F,LocalPlayerIdentity[] Players,LocalRaidSharedRuntime Runtime)> ClearedRewardFixture()
    {
        var s=await RuntimeSetup();var f=s.F;s.Source.CompletePhaseOnClear=true;
        await RuntimeActivate(f,s.P[0]);var loaded=await RuntimeLoad(f,await RuntimeEnter(f,s.P[0]),3,1);
        var moved=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedMoveInput(RuntimeFence(loaded.Runtime!,loaded.Run!),1,0,4));
        var ready=await RuntimeLoad(f,moved,5,2);
        var dead=await f.Raids.SubmitRuntimeAsync(s.P[1],new LocalRaidSharedPlayerDeathInput(RuntimeFence(ready.Runtime!,ready.Run!),3));
        Check.Equal(LocalRaidSharedRuntimeStatus.PlayerDied,dead.Result);
        var exited=await f.Raids.SubmitRuntimeAsync(s.P[2],new LocalRaidSharedReturnInput(RuntimeFence(dead.Runtime!,dead.Run!),3));
        Check.Equal(LocalRaidSharedRuntimeStatus.Returned,exited.Result);
        var clear=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedMonsterDeathInput(RuntimeFence(exited.Runtime!,exited.Run!),exited.Run!.ActorFirst,6));
        Check.Equal(LocalRaidSharedRuntimeStatus.MonsterDied,clear.Result);Check.Equal(LocalRaidSharedRuntimePhase.Ended,clear.Runtime!.Phase);
        return(f,s.P,clear.Runtime);
    }
    private static async Task RuntimeRewardParticipation()
    {
        var s=await ClearedRewardFixture();await using var f=s.F;
        Check.Equal(1U,s.Runtime.Participation.Clears(s.Players[0].Uid,0,true));
        Check.Equal(1U,s.Runtime.Participation.Clears(s.Players[1].Uid,0,true));
        Check.Equal(0U,s.Runtime.Participation.Clears(s.Players[2].Uid,0,true));
        Check.Equal(1U,s.Runtime.Participation.Clears(s.Players[3].Uid,0,true));
        Check.Equal(1U,s.Runtime.Participation.DeathCounts[s.Players[1].Uid]);
        Check.Equal(1,s.Runtime.Participation.ClearEvidence.Count);
        Check.Equal(3,s.Runtime.Participation.ClearEvidence.Values.Single().Participants.Length);
        var captured=s.Runtime.CompletedPhases[0];Check.Equal(64,captured.EntropyHex.Length);
        foreach(var player in s.Players){f.Participants.Players.Remove(player.Session);await f.Raids.RetireAsync(player);}
        Check.True(f.Raids.Snapshot.Runtimes.ContainsKey(s.Runtime.RaidId));
        var pending=f.Raids.Snapshot.Runtimes[s.Runtime.RaidId];Check.True(ReferenceEquals(captured,pending.CompletedPhases[0]));
        var catalog=new RaidSyntheticRewardCatalog(pending.Reservation.Program);
        var request=new LocalRaidRewardCompletionRequest(pending,0);using var write=new RewardWrite(LocalRaidRewardRules.Complete(request,catalog));
        var proof=LocalRaidSharedCommittedReward.Commit(request,catalog,write);Check.Equal(1,write.Commits);
        var confirmed=await f.Raids.ConfirmRuntimeRewardAsync(pending.RaidId,proof);
        Check.Equal(LocalRaidSharedRuntimeStatus.RewardSettled,confirmed.Result);
        // This synthetic source ends after phase0; retain the attempt until its
        // independent permanent failure/retry close has also been confirmed.
        Check.True(f.Raids.Snapshot.Runtimes.ContainsKey(pending.RaidId));
        using var close=new RewardCloseWrite(confirmed.Runtime!);
        var closed=LocalRaidSharedClosedAttempt.Commit(confirmed.Runtime!,close);
        Check.Equal(LocalRaidSharedRuntimeStatus.AttemptClosed,(await f.Raids.ConfirmRuntimeAttemptCloseAsync(pending.RaidId,closed)).Result);
        Check.Equal(1,close.Commits);
        Check.True(!f.Raids.Snapshot.Runtimes.ContainsKey(pending.RaidId));
    }
    private static async Task RuntimeRewardUnknown()
    {
        var s=await ClearedRewardFixture();await using var f=s.F;var catalog=new RaidSyntheticRewardCatalog(s.Runtime.Reservation.Program);
        var request=new LocalRaidRewardCompletionRequest(s.Runtime,0);var original=new IOException("completion COMMIT result unknown");
        using var write=new RewardWrite(LocalRaidRewardRules.Complete(request,catalog)){Failure=original};
        try{LocalRaidSharedCommittedReward.Commit(request,catalog,write);throw new InvalidOperationException("Expected unknown commit");}
        catch(IOException error){Check.True(ReferenceEquals(original,error));}
        var pending=f.Raids.Snapshot.Runtimes[s.Runtime.RaidId];Check.True(pending.SettledRewardPhases.IsEmpty);
        Check.True(pending.AttemptCloseManifest is null);Check.True(ReferenceEquals(s.Runtime.CompletedPhases[0],pending.CompletedPhases[0]));
    }
    private sealed class GoldAndMaterialMultiplierCatalog(StageProgram program):ILocalRaidSourceRewardCatalog
    {
        public static readonly LocalItemTemplate MaterialItem=new(502,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new('C',64));
        public static readonly LocalItemTemplate RaidMaterial2=new(503,LocalItemKind.Stackable,121,176,ushort.MaxValue,10000,0,1,ushort.MaxValue,new('C',64));
        public static readonly LocalItemTemplate MonsterCardItem=new(509,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new('C',64)){MonsterCard=true};
        public static readonly LocalItemTemplate GoldEquip=new(7201,LocalItemKind.Weapon,9,64,12,1,45,100,ushort.MaxValue,new('D',64)){WeaponQualification=LocalWeaponQualification.None};
        public LocalRaidRewardSource Get(byte type)=>new(type,program.Source,new('F',64),
            new("synthetic gold x10","synthetic evidence",1,2,6,DayOfWeek.Saturday,true,false){GuaranteedGoldCards=true,MaterialMultiplier=10},
            [new(0,1,LocalRaidRewardCountScope.Cumulative,[],[],
            [
                new("party_card",LocalRaidRewardAudience.EveryEligibleMember,[new(0,"party_card",-1,99999,990,[],"mat"),new(1,"party_card",-1,1,991,[],"gold")]),
                new("squad_item",LocalRaidRewardAudience.EveryEligibleMember,[new(2,"squad_item",-1,1,992,[],"mat2")])
            ],"synthetic evidence")],null);
        public LocalGiftBoxDefinition GetBooster(uint id)=>id switch
        {
            990=>new(MaterialItem,-1,[]){RandomUse=true,RandomPools=[new(1,[new(1,new(502,15,MaterialItem))])]},
            991=>new(MaterialItem,-1,[]){RandomUse=true,RandomPools=[new(1,[new(99999,new(502,15,MaterialItem)),new(1,new(7201,1,GoldEquip)),new(1,new(509,1,MonsterCardItem))]),
                new(1,[new(1,new(502,15,MaterialItem))])]},
            _=>new(RaidMaterial2,-1,[]){RandomUse=true,RandomPools=[new(1,[new(1,new(503,50,RaidMaterial2))])]}
        };
    }
    private static async Task RuntimeRewardGuaranteedGoldAndMultiplier()
    {
        var s=await ClearedRewardFixture();await using var f=s.F;
        var catalog=new GoldAndMaterialMultiplierCatalog(s.Runtime.Reservation.Program);
        var request=new LocalRaidRewardCompletionRequest(s.Runtime,0);
        var completion=LocalRaidRewardRules.Complete(request,catalog);
        LocalRaidRewardRules.ValidatePrepared(request,catalog,completion);
        foreach(var member in completion.Members.Where(m=>m.Eligible))
        {
            // Must pick gold booster 991 (never pure-material booster 990), and gold pool yields equip or card (never plain material):
            Check.True(member.Reward.SourceBoosters.Contains(991u));
            Check.True(!member.Reward.SourceBoosters.Contains(990u));
            Check.True(member.Reward.Grants.Any(g=>g.Template.TemplateId is 7201 or 509));
            // Card/Equip count stays 1 (not x10):
            foreach(var g in member.Reward.Grants.Where(g=>g.Template.TemplateId is 7201 or 509))Check.Equal(1u,g.Count);
            // Material 502 (base 15 -> 150, stackCap 100 -> split into 100 + 50):
            var matGrants=member.Reward.Grants.Where(g=>g.Template.TemplateId==502).ToArray();
            Check.Equal(150L,matGrants.Sum(g=>(long)g.Count));
            Check.True(matGrants.All(g=>g.Count<=100u));
            // Material 503 (base 50 -> 500):
            Check.Equal(500L,member.Reward.Grants.Where(g=>g.Template.TemplateId==503).Sum(g=>(long)g.Count));
        }
    }
    private sealed class OzmaHard3PartyCardCatalog(StageProgram program):ILocalRaidSourceRewardCatalog
    {
        public static readonly LocalItemTemplate Coin=new(10308807,LocalItemKind.Stackable,121,176,ushort.MaxValue,4000,0,1,ushort.MaxValue,new('C',64));
        public static readonly LocalItemTemplate AuraBox=new(490023186,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64));
        public static readonly LocalItemTemplate FrameBox=new(490021199,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('B',64));
        public static readonly LocalItemTemplate BoosterTemplate=new(490021439,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('D',64));
        public LocalRaidSharedCurrencyPolicy SharedCurrencyPolicy {get;}=BuildCurrencyPolicy();
        private static LocalRaidSharedCurrencyPolicy BuildCurrencyPolicy()
        {
            var policy=new LocalRaidSharedCurrencyPolicy("SourceRewardV1:SharedRaidCurrency:Sat06Utc8",10308807,4000,650,6,DayOfWeek.Saturday,
                "etc/raid/raidrewardlimit.etc","CF1D9A87C4E52631D69854FE6951EDCB640AE3B6100BDC2167E231DE9116DDFA","");
            return policy with {Identity=LocalRaidRewardRules.CurrencyPolicyIdentity(policy)};
        }
        public LocalRaidRewardSource Get(byte type)=>new(type,program.Source,new('E',64),
            new("ozma-hard3","synthetic evidence",1,2,6,DayOfWeek.Saturday,true,false){GuaranteedGoldCards=true,MaterialMultiplier=10},
            [
                new(0,1,LocalRaidRewardCountScope.Cumulative,[],[],[],"p0"),
                new(1,1,LocalRaidRewardCountScope.Cumulative,[],[],
                [
                    new("party_card",LocalRaidRewardAudience.EveryEligibleMember,
                    [
                        new(0,"party_card",-1,100,490021439,[],"base"),
                        new(1,"party_card",3,93750,490021439,[],"hard3-base"),
                        new(2,"party_card",3,3125,490022011,[],"hard3-aura"),
                        new(3,"party_card",3,3125,490022012,[],"hard3-frame")
                    ])
                ],"p1")
            ],null){Mode=LocalRaidMode.Normal};
        public LocalGiftBoxDefinition GetBooster(uint id)=>id switch
        {
            490021439=>new(BoosterTemplate,-1,[]){RandomUse=true,RandomPools=[new(1,[new(1000,new(10308807,200,Coin))])]},
            490022011=>new(BoosterTemplate,-1,[]){RandomUse=true,RandomPools=[new(1,[new(1000,new(10308807,200,Coin))]),new(1,[new(1000,new(490023186,1,AuraBox))])]},
            490022012=>new(BoosterTemplate,-1,[]){RandomUse=true,RandomPools=[new(1,[new(1000,new(10308807,200,Coin))]),new(1,[new(1000,new(490021199,1,FrameBox))])]},
            _=>throw new InvalidDataException("Unexpected booster "+id)
        };
    }
    private static async Task RuntimeRewardOzmaHard3PartyCard()
    {
        var s=await ClearedRewardFixture();await using var f=s.F;
        var basePhase=s.Runtime.CompletedPhases[0];
        var ozmaProgram=s.Runtime.Reservation.Program with {RaidType=7,Mode=LocalRaidMode.Normal};
        var ozmaScope=basePhase.Stage.Scope with {RaidType=7,StageIndex=1};
        var catalog=new OzmaHard3PartyCardCatalog(ozmaProgram);
        var policy=catalog.SharedCurrencyPolicy;
        LocalRaidRewardCompletion RunWithHardCount(int hard,string entropyHex,long charBefore=0)
        {
            var stage=basePhase.Stage with {Scope=ozmaScope,Symbols=basePhase.Stage.Symbols.SetItem(201,hard)};
            var completed=basePhase with {Stage=stage,EntropyHex=entropyHex};
            var runtime=s.Runtime with
            {
                Reservation=s.Runtime.Reservation with {Program=ozmaProgram,Raid=s.Runtime.Reservation.Raid with {RaidType=7,Mode=LocalRaidMode.Normal}},
                Stage=stage,
                CompletedPhases=s.Runtime.CompletedPhases.SetItem(1,completed)
            };
            var req=new LocalRaidRewardCompletionRequest(runtime,1);
            var raw=LocalRaidRewardRules.Complete(req,catalog);
            long week=LocalRaidRewardRules.CurrencyWeek(policy,raw.CompletedAt);
            var clipped=raw with
            {
                Members=[..raw.Members.Select(m=>
                {
                    long reqCoin=LocalRaidRewardRules.CurrencyAmount(m.Reward,policy.Item);
                    if(!m.Eligible||reqCoin<=0)return m;
                    long granted=Math.Min(reqCoin,Math.Max(0,policy.CharacterWeeklyLimit-charBefore));
                    var clip=new LocalRaidSharedCurrencyClip(policy,week,reqCoin,granted,0,charBefore);
                    return m with {Reward=LocalRaidRewardRules.ClipCurrency(m.Reward,policy.Item,granted),CurrencyClip=clip};
                })]
            };
            var baseClipped=clipped with {Manifest=""};
            var prepared=baseClipped with {Manifest=LocalRaidRewardRules.Freeze(baseClipped)};
            LocalRaidRewardRules.ValidatePrepared(req,catalog,prepared);
            return prepared;
        }
        // 0/1/2牛: strictly draws selector -1 (490021439 only, never 490022011 or 490022012).
        foreach(int hard in new[]{0,1,2})
        {
            for(int seed=0;seed<40;seed++)
            {
                string hex=seed.ToString("X64");
                var comp=RunWithHardCount(hard,hex);
                foreach(var member in comp.Members.Where(m=>m.Eligible))
                {
                    Check.True(member.Reward.SourceBoosters.SequenceEqual([490021439u]));
                    Check.True(member.Reward.Grants.All(g=>g.Template.TemplateId==10308807));
                }
            }
        }
        // 3牛: draws from selector 3 with original probabilities even when GuaranteedGoldCards=true
        // (hits base 490021439 as well as 490022011 aura box and 490022012 frame box, each count strictly 1 despite x10 multiplier).
        bool sawBase=false,sawAura=false,sawFrame=false;
        string? auraHex=null,frameHex=null;
        for(int seed=0;seed<400&&!(sawBase&&sawAura&&sawFrame);seed++)
        {
            string hex=(seed+1000).ToString("X64");
            var comp=RunWithHardCount(3,hex);
            foreach(var member in comp.Members.Where(m=>m.Eligible))
            {
                if(member.Reward.SourceBoosters.SequenceEqual([490021439u]))sawBase=true;
                foreach(var g in member.Reward.Grants.Where(g=>g.Template.TemplateId is 490023186 or 490021199))
                {
                    Check.Equal(1u,g.Count);
                    if(g.Template.TemplateId==490023186){sawAura=true;auraHex??=hex;}
                    if(g.Template.TemplateId==490021199){sawFrame=true;frameHex??=hex;}
                }
            }
        }
        Check.True(sawBase&&sawAura&&sawFrame,"Ozma hard3 party_card selector 3 did not produce base, aura and frame honor boxes");
        // Even when shared weekly coin limit is exhausted (650/650), honor boxes remain intact with count 1.
        foreach(var (hex,expectedBox) in new[]{(auraHex!,490023186u),(frameHex!,490021199u)})
        {
            var capped=RunWithHardCount(3,hex,charBefore:650);
            var hit=capped.Members.First(m=>m.Eligible&&m.Reward.Grants.Any(g=>g.Template.TemplateId==expectedBox));
            Check.Equal(0L,LocalRaidRewardRules.CurrencyAmount(hit.Reward,10308807));
            Check.True(!hit.Reward.GrantChannels.IsDefault&&hit.Reward.GrantChannels.SequenceEqual(["party_card"]));
            var boxGrant=hit.Reward.Grants.Single(g=>g.Template.TemplateId==expectedBox);
            Check.Equal(1u,boxGrant.Count);
        }
    }
    private sealed class RewardWrite(LocalRaidRewardCompletion completion):IPreparedLocalRaidRewardCompletion
    {
        public LocalRaidRewardCompletion Completion=>completion;public bool Replay=>false;public int Commits;public Exception? Failure;
        public void Commit(){Commits++;if(Failure is {} error)throw error;}public void Dispose(){}
    }
    private sealed class RewardCloseWrite(LocalRaidSharedRuntime runtime):IPreparedLocalRaidAttemptClose
    {
        public Guid RaidId=>runtime.RaidId;public string Manifest=>LocalRaidRewardRules.FailureManifest(runtime);
        public bool Replay=>false;public int Commits;
        public void Commit()=>Commits++;public void Dispose(){}
    }
}
