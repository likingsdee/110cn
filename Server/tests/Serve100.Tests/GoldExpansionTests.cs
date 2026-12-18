using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class GoldExpansionTests
{
    private sealed class Policy : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>400_000_000;
        public long ItemWeight(uint templateId)=>0;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Private110 eight paid steps and bag base for existing characters",PrivateLimits);
        yield return("Gold expansion native eight paid stages and base400M expanded1200M carrying boundaries",Limits);
        yield return("Gold expansion rejects level stage funds and forged shared transaction mutations",Guards);
        yield return("Gold expansion independent full14B request six/eight-byte972 replies and938 state vectors",Wire);
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Fixture(byte level=100,byte stage=0,long gold=50_000_000)
    {
        var character=new LocalCharacter(1,0,"GOLD",0,level,1,7,
            new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",1000)),38,0,100,100,0,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,GoldExpansion=stage}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),2,LocalEntryPhase.TownReady,[character],character,50);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Gold=gold,Cera=50,BagExpansion=0,CarryLimits=new(new Policy(),1000)};
        return(account,assets);
    }
    private static Task PrivateLimits()
    {
        bool old=LocalAssetCarryingRules.Private110;
        try
        {
            LocalAssetCarryingRules.Private110=true;
            for(byte stage=0;stage<=8;stage++)
            {
                var (account,assets)=Fixture(stage:stage);
                long cap=400_000_000+stage*200_000_000L;
                Check.Equal(cap,LocalGoldExpansionRules.CarryLimit(account.Selected!,assets.CarryLimits!.Policy));
                LocalAssetCarryingRules.ValidateTransition(account,assets,assets with {Gold=cap});
                Check.Throws<InvalidDataException>(()=>LocalAssetCarryingRules.ValidateTransition(account,assets,assets with {Gold=cap+1}));
                Check.Equal(5_000_000L,LocalAssetCarryingRules.MaximumWeight(account.Selected!,assets));
                Check.Equal(5_010_000L,LocalAssetCarryingRules.MaximumWeight(account.Selected!,assets with {BagExpansion=8}));
                Check.Equal(1000L,account.Selected!.Stats.Get("inventory_limit"));
            }
        }
        finally{LocalAssetCarryingRules.Private110=old;}
        return Task.CompletedTask;
    }
    private static Task Limits()
    {
        Check.Equal((byte)8,LocalGoldExpansionRules.MaximumStage);Check.Equal(5_000_000L,LocalGoldExpansionRules.Cost);
        var (account,assets)=Fixture();var policy=assets.CarryLimits!.Policy;
        Check.Equal(400_000_000L,LocalGoldExpansionRules.CarryLimit(account.Selected!,policy));
        var baseBefore=assets with {Gold=399_999_999};
        LocalAssetCarryingRules.ValidateTransition(account,baseBefore,baseBefore with {Gold=400_000_000});
        Check.Throws<InvalidDataException>(()=>LocalAssetCarryingRules.ValidateTransition(account,baseBefore,baseBefore with {Gold=400_000_001}));
        Check.Equal(1u,LocalQuestsRules.GoldReward(account.Selected!,baseBefore,5));
        for(byte stage=1;stage<=8;stage++)
        {
            var plan=LocalGoldExpansionRules.Plan(account,assets,stage);
            Check.Equal(stage,plan.Character.Gameplay.GoldExpansion);Check.Equal(50_000_000L-stage*5_000_000L,plan.Assets.Gold);
            Check.Equal(400_000_000L+stage*100_000_000L,LocalGoldExpansionRules.CarryLimit(plan.Character,policy));
            LocalGoldExpansionRules.ValidateTransition(account,assets,plan.Character,plan.Assets);
            Check.Equal(assets.Revision,plan.Assets.Revision);Check.Equal(assets.Cera,plan.Assets.Cera);Check.Equal(assets.Coin,plan.Assets.Coin);
            account=account with {Selected=plan.Character,Characters=[plan.Character]};assets=plan.Assets;
        }
        Check.Equal(10_000_000L,assets.Gold);
        var expandedBefore=assets with {Gold=1_199_999_999};
        LocalAssetCarryingRules.ValidateTransition(account,expandedBefore,expandedBefore with {Gold=1_200_000_000});
        Check.Throws<InvalidDataException>(()=>LocalAssetCarryingRules.ValidateTransition(account,expandedBefore,expandedBefore with {Gold=1_200_000_001}));
        Check.Equal(100_000_000u,LocalQuestsRules.GoldReward(account.Selected!,assets with {Gold=400_000_000},100_000_000));
        Check.Equal(1u,LocalQuestsRules.GoldReward(account.Selected!,expandedBefore,5));
        Check.Equal(0u,LocalQuestsRules.GoldReward(account.Selected!,assets with {Gold=1_200_000_000},5));
        // Historical excess stays readable and may decrease, including when paying the expansion fee.
        var excess=assets with {Gold=1_300_000_000};
        LocalAssetCarryingRules.ValidateTransition(account,excess,excess with {Gold=1_299_999_999});
        LocalAssetCarryingRules.ValidateTransition(account,excess,excess);
        Check.Throws<InvalidDataException>(()=>LocalAssetCarryingRules.ValidateTransition(account,excess,excess with {Gold=1_300_000_001}));
        return Task.CompletedTask;
    }
    private static Task Guards()
    {
        var (account,before)=Fixture();var plan=LocalGoldExpansionRules.Plan(account,before,1);
        foreach(byte target in new byte[]{0,2,8,9,255})
            Check.Throws<InvalidDataException>(()=>LocalGoldExpansionRules.Plan(account,before,target));
        var low=Fixture(level:59);Check.Throws<InvalidDataException>(()=>LocalGoldExpansionRules.Plan(low.Account,low.Assets,1));
        var sixty=Fixture(level:60,gold:5_000_000);Check.Equal(0L,LocalGoldExpansionRules.Plan(sixty.Account,sixty.Assets,1).Assets.Gold);
        var poor=Fixture(gold:4_999_999);Check.Throws<InvalidDataException>(()=>LocalGoldExpansionRules.Plan(poor.Account,poor.Assets,1));
        var maximum=Fixture(stage:8);Check.Throws<InvalidDataException>(()=>LocalGoldExpansionRules.Plan(maximum.Account,maximum.Assets,9));
        var invalid=Fixture(stage:9);Check.Throws<InvalidDataException>(()=>LocalGoldExpansionRules.CarryLimit(invalid.Account.Selected!,invalid.Assets.CarryLimits!.Policy));
        Check.Throws<LocalEntryLeaseException>(()=>LocalGoldExpansionRules.Plan(account,before with {Owner=Guid.NewGuid()},1));
        foreach(var next in new[]{before,plan.Assets with {Gold=plan.Assets.Gold+1},plan.Assets with {Coin=1},
            plan.Assets with {Cera=51},plan.Assets with {BagExpansion=8}})
            Check.Throws<InvalidDataException>(()=>LocalGoldExpansionRules.ValidateTransition(account,before,plan.Character,next));
        foreach(var character in new[]{plan.Character with {Level=99},plan.Character with {X=101},
            plan.Character with {Gameplay=plan.Character.Gameplay with {ClassReplacementCount=1}},
            plan.Character with {Gameplay=plan.Character.Gameplay with {GoldExpansion=2}}})
            Check.Throws<InvalidDataException>(()=>LocalGoldExpansionRules.ValidateTransition(account,before,character,plan.Assets));
        var upgraded=account with {Selected=plan.Character,Characters=[plan.Character]};
        Check.Throws<InvalidDataException>(()=>LocalGoldExpansionRules.ValidateTransition(upgraded,plan.Assets,account.Selected!,before));
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        // SourceDerived consumer layout; these fixed bytes are independent of the production packet builders.
        byte[] raw=Convert.FromHexString("00112233445566778899AABBCC01");
        var request=LocalGoldExpansionPackets.Read(raw);Check.Equal((byte)1,request.Stage);
        Check.Bytes(Convert.FromHexString("00112233445566778899AABBCC"),request.Opaque.ToArray());
        raw[0]=255;Check.Equal((byte)0,request.Opaque[0]);
        foreach(byte[] bad in new byte[][]{[],new byte[1],raw[..13],[..raw,0]})
            Check.Throws<ProtocolException>(()=>LocalGoldExpansionPackets.Read(bad));
        raw[13]=255;Check.Equal((byte)255,LocalGoldExpansionPackets.Read(raw).Stage);
        Check.Bytes(Convert.FromHexString("010100000000"),LocalGoldExpansionPackets.Accepted(1));
        Check.Bytes(Convert.FromHexString("010800000000"),LocalGoldExpansionPackets.Accepted(8));
        Check.Bytes(Convert.FromHexString("0004000004000000"),LocalGoldExpansionPackets.Rejected(0));
        Check.Bytes(Convert.FromHexString("0004000801000000"),LocalGoldExpansionPackets.Rejected(8,1));
        Check.Bytes(Convert.FromHexString("0004000278563412"),LocalGoldExpansionPackets.Rejected(2,0x12345678));
        Check.Bytes([0],LocalGoldExpansionPackets.State(0));Check.Bytes([8],LocalGoldExpansionPackets.State(8));
        return Task.CompletedTask;
    }
}
