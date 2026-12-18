using Serve100.Game;

namespace Serve100.Tests;

// Synthetic reward policy shared by pure runtime tests; no database fixture.
    internal sealed class RaidSyntheticRewardCatalog(StageProgram program):ILocalRaidSourceRewardCatalog
    {
        internal static LocalItemTemplate RewardTemplate(uint id)=>new(id,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
        public LocalRaidRewardSource Get(byte type)=>new(type,program.Source,new('E',64),
            new("synthetic explicit policy","synthetic source evidence",1,2,6,DayOfWeek.Saturday,true,false),
            [new(0,1,LocalRaidRewardCountScope.Cumulative,[],[],
                [new("synthetic normal",LocalRaidRewardAudience.EveryEligibleMember,[new(0,"squad_item",-1,1,999,[],"synthetic")])],"synthetic evidence")],null)
            {Retry=new(501,1)};
        public LocalGiftBoxDefinition GetBooster(uint id)=>new(RewardTemplate(id),-1,[])
        {RandomUse=true,RandomPools=[new(1,[new(1,new(502,2,RewardTemplate(502))),new(1,new(503,3,RewardTemplate(503)))])]};
    }
