namespace Serve100.Game;

// etc/chn_qqpcroompremium.etc [various buff index], guildreform.etc [npc benefit info]
// and variousbufflist.etc. The client supplies the effects, icons and dungeon restrictions.
public static class Client110CharacterBenefits
{
    public const uint PcRoomS = 1249;
    public const uint Trainer = 1281;
    public static ReadOnlySpan<uint> GuildIds => [1276, 1277, 1278, 1279, 1280, Trainer];

    public static bool PcRoomApplies(LocalAccountPremium premium, LocalChannelState? channel)
        => premium.Complimentary110Benefits && !LocalSkillBuilds.IsDuel(channel)
            && channel is not { Kind: LocalChannelKind.SpecialLobby, SpecialChannelId: 82 };

    public static uint Guardian(byte level) => level is >= 1 and <= 5
        ? GuildIds[level - 1] : throw new ArgumentOutOfRangeException(nameof(level));
}

public sealed record Client110GuildBenefits(ushort Character, uint Guild, uint Guardian, bool TrainerActive)
{
    public static Client110GuildBenefits From(Client110GuildRecord guild, Client110GuildMemberExtState member)
        => new(member.CharacterId, guild.GuildId,
            Client110CharacterBenefits.Guardian(Client110GuildStateStore.GuardianLevel(guild)),
            member.TrainerBuffStates.Contains((byte)3));
}
