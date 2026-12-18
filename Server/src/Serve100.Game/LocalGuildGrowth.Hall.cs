using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGuildGuardianProgress(byte Level,long UpgradeEndsAt);
public sealed record LocalGuildHallTier(byte Level,byte Class,byte RequiredClass,byte RequiredLevel,uint Funds,uint Crystal,ushort UpgradeDays);
public sealed record LocalGuildHallNpcDefinition(uint Id,bool Contract,ImmutableArray<LocalGuildHallTier> Tiers);
public sealed record LocalGuildHallNpcView(uint Id,byte Level,long UpgradeEndsAt);
public sealed record LocalGuildHallView(byte Class,byte Level,uint Crystal,ImmutableArray<LocalGuildHallNpcView> Npcs);
public sealed record LocalGuildGuardianRequirements(byte CurrentClass,byte CurrentLevel,byte RequiredClass,byte RequiredLevel,
    uint CurrentFunds,uint RequiredFunds,uint CurrentCrystal,uint RequiredCrystal);
public sealed class LocalGuildGuardianRequirementException(string reason,LocalGuildGuardianRequirements requirements)
    :Exception(reason)
{
    public LocalGuildGuardianRequirements Requirements {get;}=requirements;
}

public static partial class LocalGuildGrowthRules
{
    public const uint GuildGuardianNpc=400001060;

    public static LocalGuildHallView Hall(LocalGuildProgressState progress,LocalGuildGrowthDefinition definition,DateTimeOffset now)
    {
        Validate(progress);
        if(progress.GuildCrystal>definition.HallCrystalLimit)
            throw new InvalidDataException("Guild hall crystal balance exceeds its resource limit");
        var guardian=CurrentGuardian(progress,definition,now.ToUnixTimeSeconds());
        byte guildClass=definition.HallNpcs.IsDefaultOrEmpty?(byte)0:GuardianTier(definition,guardian.Level).Class;
        byte level=HallLevel(definition,guildClass,progress.Experience);
        return new(guildClass,level,progress.GuildCrystal,[..definition.HallNpcs.OrderBy(npc=>npc.Id).Select(npc=>npc.Id==GuildGuardianNpc
            ?new LocalGuildHallNpcView(npc.Id,guardian.Level,guardian.UpgradeEndsAt)
            :new LocalGuildHallNpcView(npc.Id,1,0))]);
    }

    private static LocalGuildGrowthPlan UpgradeGuardian(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildSnapshot guild,
        LocalGuildProgressState progress,LocalGuildGrowthDefinition definition,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(assets,account);
        RequireMember(account,guild,progress);
        if(account.Selected!.Gameplay.Guild!.Grade!=1)
            throw new InvalidDataException("Guild guardian promotion requires the current master");
        var view=Hall(progress,definition,now);
        var guardian=view.Npcs.SingleOrDefault(npc=>npc.Id==GuildGuardianNpc)
            ??throw new InvalidDataException("Guild guardian upgrade resources are absent");
        if(guardian.UpgradeEndsAt!=0)
            throw new InvalidDataException("Guild guardian upgrade is already in progress");
        var tier=GuardianTier(definition,guardian.Level);
        if(tier.UpgradeDays==0)
            throw new InvalidDataException("Guild guardian upgrade is at maximum level");
        var requirements=new LocalGuildGuardianRequirements(view.Class,view.Level,tier.RequiredClass,tier.RequiredLevel,
            progress.PublicFunds,tier.Funds,progress.GuildCrystal,tier.Crystal);
        if(view.Class<tier.RequiredClass||view.Class==tier.RequiredClass&&view.Level<tier.RequiredLevel)
            throw new LocalGuildGuardianRequirementException("Guild guardian upgrade level requirement is unmet",requirements);
        if(progress.PublicFunds<tier.Funds||progress.GuildCrystal<tier.Crystal)
            throw new LocalGuildGuardianRequirementException("Guild guardian upgrade resources are insufficient",requirements);
        long until=checked(now.ToUnixTimeSeconds()+tier.UpgradeDays*86400L);
        if(until is <=0 or >int.MaxValue)
            throw new InvalidDataException("Guild guardian upgrade deadline cannot be represented by the client");
        var next=progress with
        {
            Revision=checked(progress.Revision+1),
            PublicFunds=progress.PublicFunds-tier.Funds,
            GuildCrystal=progress.GuildCrystal-tier.Crystal,
            Guardian=new(guardian.Level,until)
        };
        Validate(next);
        return new(account.Selected,assets,next);
    }

    private static LocalGuildGuardianProgress CurrentGuardian(LocalGuildProgressState progress,LocalGuildGrowthDefinition definition,long now)
    {
        var guardian=progress.Guardian??new(1,0);
        if(guardian.UpgradeEndsAt==0||guardian.UpgradeEndsAt>now)return guardian;
        var next=GuardianTier(definition,checked((byte)(guardian.Level+1)));
        return new(next.Level,0);
    }

    private static LocalGuildHallTier GuardianTier(LocalGuildGrowthDefinition definition,byte level)
        =>definition.HallNpcs.SingleOrDefault(npc=>npc.Id==GuildGuardianNpc)?.Tiers.SingleOrDefault(tier=>tier.Level==level)
            ??throw new InvalidDataException("Guild guardian level is missing from its resource");

    private static byte HallLevel(LocalGuildGrowthDefinition definition,byte guildClass,ulong experience)
    {
        string label=guildClass switch
        {
            0=>"low class",1=>"mid class",2=>"high class",3=>"guardian",4=>"conqueror",
            _=>throw new InvalidDataException("Unknown guild class")
        };
        byte level=1;
        foreach(var row in definition.LevelExperience)
        {
            if(row.Class==label&&row.Level==level&&level<10&&experience>=row.Experience)level++;
        }
        return level;
    }
}
