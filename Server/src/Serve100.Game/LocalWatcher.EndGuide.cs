using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWatcherGaugeDebit(int Before,int Debit,int After);
public sealed record LocalWatcherRaidReward(byte Group,uint Total,uint Draw,uint Start,uint Weight,LocalDungeonDropReward Reward);

public static partial class LocalWatcherRules
{
    public const uint EndGuide=100002512,EndGuideGuardian=109013262,EndGuideTerminal=109013275;
    public const string EndGuidePolicy="TerminalGuide/PVF-maze-and-invasion-1e6;gauge100000;guaranteed-epic78;raid120;explicit-local-rules/v1";
    public static bool Supported(uint id)=>id is Dungeon or EndGuide;
    public static uint TerminalCode(uint dungeon)=>dungeon==EndGuide?EndGuideTerminal:Terminal;
    public static uint CombatBoss(uint dungeon,byte maze)=>dungeon==EndGuide?EndGuideGuardian:maze==3?109013263U:109013264U;
    public static ImmutableArray<LocalWatcherIntruder> EndGuideIntruders =>
        [new(109013266,0,10500),new(109013265,0,10500),new(109013267,0,10500),new(109013268,0,10500),new(109013269,0,10500),new(109013271,0,5500)];
    public static byte RaidGroup(uint monster)=>monster switch {109013265=>3,109013266=>4,109013267=>5,109013268=>6,109013269=>7,_=>0};
    // Explicit local binding backed by the corresponding names and all four PVF rows.
    public static ImmutableArray<uint> RaidItems(byte group)=>group switch
    {
        3=>[10316033,100322830,100345356,100140559],4=>[10316033,100322829,100345355,100130747],
        5=>[10316033,100322828,100345354,100120733],6=>[10316033,100322826,100345352,100100843],
        7=>[10316033,100322827,100345353,100110791],_=>[]
    };
    public static LocalWatcherIntruder? EndGuideIntrusion(uint draw)
    {
        if(draw>=Denominator)throw new InvalidDataException("Terminal Guide draw exceeds its local bound");
        uint end=0;foreach(var row in EndGuideIntruders){end+=row.Weight;if(draw<end)return row;}return null;
    }
    private static void ValidateEndGuide(LocalWatcherResources source,LocalWatcherReward plan)
    {
        if(plan.PrionBoost||!Hash(source.Hash)||source.RequiredGauge!=100000||source.MaximumGauge!=300000||source.Tickets.Count!=27
            ||source.Intruders.IsDefault||!source.Intruders.SequenceEqual(EndGuideIntruders)||plan.Policy!=EndGuidePolicy
            ||!Hash(plan.Hash)||plan.ResourceHash!=source.Hash||plan.Outcome>=Denominator)
            throw new InvalidDataException("Terminal Guide plan differs from its approved source");
        var expected=EndGuideIntrusion(plan.Outcome);
        if(plan.Intruder!=expected||plan.Guaranteed is not {Pool:2,Reward:{}} guaranteed)
            throw new InvalidDataException("Terminal Guide lacks its guaranteed epic or frozen intrusion");
        LocalOculusBossEquipmentRules.Validate(guaranteed);LocalDungeonDropRules.ValidateReward(guaranteed.Reward!);
        if(expected is null)
        {
            if(plan.Raid is not null||plan.Equipment is not null)throw new InvalidDataException("Terminal Guide without intrusion carries an extra reward");
            return;
        }
        if(expected.Code==109013271)
        {
            if(plan.Raid is not null||plan.Equipment is not {Pool:3,Reward:{}} mythology)
                throw new InvalidDataException("Terminal Guide mythology is incomplete");
            LocalOculusBossEquipmentRules.Validate(mythology);LocalDungeonDropRules.ValidateReward(mythology.Reward!);return;
        }
        byte group=RaidGroup(expected.Code);var ids=RaidItems(group);
        if(plan.Equipment is not null||plan.Raid is not {} raid||raid.Group!=group||raid.Total!=50000
            ||raid.Weight!=12500||raid.Draw>=raid.Total||raid.Start%12500!=0||raid.Draw<raid.Start||raid.Draw>=raid.Start+raid.Weight
            ||raid.Start/12500>=ids.Length||raid.Reward.Template?.TemplateId!=ids[(int)(raid.Start/12500)])
            throw new InvalidDataException("Terminal Guide raid reward differs from its four source intervals");
        LocalDungeonDropRules.ValidateReward(raid.Reward);
        if(raid.Reward.Template!.TemplateId==10316033
            ?raid.Reward.StackCount!=1||raid.Reward.Template.Kind!=LocalItemKind.Stackable
            :raid.Reward.StackCount!=0||raid.Reward.Template.Kind!=LocalItemKind.Equipment||raid.Reward.Template.MinimumLevel!=100)
            throw new InvalidDataException("Terminal Guide raid reward lacks its exact material or equipment kind");
    }
    public static LocalDungeonDropReward IntrusionReward(LocalWatcherReward plan)
        =>plan.Raid?.Reward??plan.Equipment?.Reward??throw new InvalidDataException("Watcher intrusion has no frozen reward");
}
