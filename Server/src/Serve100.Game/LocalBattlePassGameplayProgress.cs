using System.Collections.Immutable;

namespace Serve100.Game;

// Replayed against the original, validated gameplay plan before publishing COMMIT.
// This proof cannot authorize a change to the operation itself or unrelated premium facts.
public sealed record LocalBattlePassGameplayProgress(LocalBattlePassDefinition Definition,DateTimeOffset At,
    LocalBattlePassCombatProof? Combat=null,LocalSkillMaterialConsumePlan? SkillMaterial=null,
    ImmutableArray<LocalBattlePassMissionEvent> ExtraEvents=default)
{
    public LocalAssetsSnapshot Apply(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned)
    {
        if(Definition.Missions.IsEmpty||!Definition.Schedule.Active(At))return planned;
        var state=planned.Premium.BattlePass;

        // 110CN chn_battlepass.etc [cera consumption exp percentage] = 10：
        // 商城点券消费直接按比例增加战令经验（不占用每周任务上限 WeeklyGainedExp），
        // 即使玩家本周期尚未点开战令面板刷新任务，也可正常绑定赛季并累加点券消费经验。
        // 100 级战令 CeraConsumptionExpPercentage = 0，完全不受影响；
        // 购买豪华战令直升 50 级（Deluxe 从 false→true）不重复追加点券消费经验。
        if(Definition.CeraConsumptionExpPercentage>0&&before.Cera>planned.Cera
            &&!(!before.Premium.BattlePass.Deluxe&&planned.Premium.BattlePass.Deluxe)
            &&(state.Season.Length==0||state.Season==Definition.ResourceHash))
        {
            long spentCera=before.Cera-planned.Cera;
            int ceraExp=(int)Math.Min(int.MaxValue,spentCera*Definition.CeraConsumptionExpPercentage/100L);
            if(ceraExp>0)
                state=LocalBattlePassMissionRules.AddExperience(state,Definition,ceraExp);
        }

        // Period selection is an explicit owner command. A boundary race must not
        // reject an otherwise valid gameplay operation or reroll tasks in storage.
        if(state.Season!=Definition.ResourceHash||state.MissionState.DailyPeriod!=LocalBattlePassMissionRules.DailyPeriod(At)
            ||state.MissionState.WeeklyPeriod!=LocalBattlePassMissionRules.WeeklyPeriod(At))
            return state==planned.Premium.BattlePass?planned:planned with {Premium=planned.Premium with {BattlePass=state}};

        foreach(var fact in LocalBattlePassGameplayEvents.Events(account,before,character,planned))
            state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        if(!ExtraEvents.IsDefaultOrEmpty)
        {
            foreach(var fact in ExtraEvents)
                state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        }
        if(Combat is not null)
        {
            foreach(var fact in Combat.Events(account,before,planned))
                state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
            if(Definition.UsesRepeatMissions&&Combat.NextRun.DungeonCleared&&!Combat.BeforeRun.DungeonCleared)
            {
                state=LocalBattlePassMissionRules.Apply(state,Definition,new(0),At);
                state=LocalBattlePassMissionRules.Apply(state,Definition,new(6),At);
                state=ApplyClient110DungeonMissionEvents(state,Definition,Combat.BeforeRun.Definition?.Id,At);
            }
        }
        if(SkillMaterial is not null)foreach(var fact in SkillMaterial.Events(account,before,planned))
            state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        return state==planned.Premium.BattlePass?planned:planned with {Premium=planned.Premium with {BattlePass=state}};
    }

    internal static ImmutableArray<int> ResolveClient110DungeonMissionEventTypes(uint? dungeonId)=>dungeonId switch
    {
        null=>[],
        // 毁坏的寂静城 (eventType 78)
        100002627u=>[78],
        // 贵族机要（原版棋盘，eventType 79）
        >=400001974u and <=400002065u=>[79],
        // 机械七战神实验室（二阶段最终通关图，eventType 80）
        400001392u=>[80],
        // 贵族机要：暮色 (eventType 91)
        100003315u=>[91],
        // 风暴逆鳞（普通，eventType 77）
        100003295u or 100003296u or 100003297u=>[77],
        // 风暴逆鳞（每周，eventType 92 + 普通/任意难度风暴逆鳞 77）
        100003220u or 100003221u or 100003294u=>[92,77],
        // 代号：盖波加 (eventType 93)
        100003321u or 100003322u or 100003323u or 100003324u or 100003325u or 100003420u=>[93],
        // 白云溪谷 (eventType 94)
        100003312u=>[94],
        // 索利达里斯 (eventType 95)
        100003318u=>[95],
        // 失落之地：伊斯大陆（军团地下城 90 + 攻坚战/军团地下城 82）
        100002985u or 100002986u or 100002987u or 100002988u or 100003223u=>[90,82],
        // 大魔法师的次元回廊（军团地下城 90 + 攻坚战/军团地下城 82）
        100003180u or 100003185u or 100003190u or 100003195u or 100003200u or 100003213u=>[90,82],
        // 幽暗岛（幽暗岛 96 + 军团地下城 90 + 攻坚战/军团地下城 82）
        100003431u or 100003432u or 100003433u or 100003434u=>[96,90,82],
        // 机械崛起：开战（巴卡尔或开战 88 + 攻坚战/军团地下城 82）
        100003219u=>[88,82],
        // 机械崛起：巴卡尔攻坚战（爆龙王正殿 100003149 / 最后一击 100003165：巴卡尔 87 + 巴卡尔或开战 88 + 攻坚战/军团地下城 82）
        100003149u or 100003165u=>[87,88,82],
        _=>[]
    };

    private static LocalBattlePassState ApplyClient110DungeonMissionEvents(
        LocalBattlePassState state,LocalBattlePassDefinition definition,uint? dungeonId,DateTimeOffset at)
    {
        foreach(int eventType in ResolveClient110DungeonMissionEventTypes(dungeonId))
            state=LocalBattlePassMissionRules.Apply(state,definition,new(eventType),at);
        return state;
    }

    public static LocalAssetsSnapshot Normalize(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot planned)
        =>write.BattlePassProgress is {} proof?proof.Apply(account,before,character,planned):planned;
}
