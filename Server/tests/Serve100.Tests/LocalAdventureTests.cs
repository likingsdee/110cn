using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAdventureTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Adventure account and representative commands reach the native game routes",Routes);
        yield return ("Adventure public profile projects the online subject without private currencies or purchases",LocalEntryTests.AdventurePublicProfile);
        yield return ("Adventure challenge level changes publish the native delta for measured facts",LocalEntryTests.AdventureChallengeDelta);
        yield return ("Adventure level buffs reach the selected actor before naming and after leveling",LocalEntryTests.AdventureLevelBuff);
        yield return ("Permanent ring and room bonuses use the subject's actor fields in both town layouts",LocalEntryTests.PermanentMarriageProjection);
        yield return ("Adventure native request alignment accepts only exact zero tails",RequestAlignment);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Adventure TCP names persist across sessions and representative changes follow both characters",LocalEntryTests.AdventureRoundTrip);
        yield return ("Adventure challenge catalog reads native mission conditions and grants only completed categories",ChallengeCatalog);
        yield return ("Adventure roster challenges project the four native level 100 character targets",LocalEntryTests.AdventureRosterChallenges);
        yield return ("Arad recruitment gold capsules and level rewards survive replay and reconnect over TCP",LocalEntryTests.AradEconomyRoundTrip);
    }

    private static Task Routes()
    {
        using var entry=new LocalEntryModule(null!,[],()=>0);
        var opcodes=entry.Routes().Select(route=>route.Key.Opcode).ToHashSet();
        foreach(ushort opcode in new ushort[]{1395,1430,1436,1468,1469,1470,1723})
            Check.True(opcodes.Contains(opcode),"Missing adventure route "+opcode);
        return Task.CompletedTask;
    }

    private static Task RequestAlignment()
    {
        var name=new byte[]{1,0,0,0,65};
        Check.Equal("A",LocalAdventurePackets.ReadName(1436,[..name,0,0,0]));
        Check.Equal("A",LocalAdventurePackets.ReadName(1430,[..name,..new byte[11]]));
        Check.Equal((ushort)38,LocalAdventurePackets.ReadTarget([38,0,..new byte[14]]));
        Check.Equal(((byte)1,(byte)33),LocalAdventurePackets.ReadProfession([1,33,..new byte[14]]));
        Check.Equal(77u,LocalAdventurePackets.ReadRegistration([1,77,0,0,0,1,33,0]).Token);
        Check.Equal((ushort)3001,LocalAdventurePackets.ReadChallengeCategory([0xb9,11,0,0,0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadName(1436,[..name,0,0]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadProfession([1,33,0,0]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadChallengeCategory([0xb9,11,0,0,0,0,1,0]));
        return Task.CompletedTask;
    }

    private static Task ChallengeCatalog()
    {
        string data=Path.Combine(Program.Root,"Data","Pvf");
        using var provider=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var directory=LocalAdventureDirectoryCatalog.Read(provider);
        Check.Equal(100u,directory.DailyAradTokens);
        Check.Equal(178,directory.Challenges.Length);
        Check.Equal(81,directory.Challenges.Select(row=>row.Category).Distinct().Count());
        Check.True(directory.UnlockedCategories(29).Length==0);
        Check.True(directory.UnlockedCategories(35).SequenceEqual(new ushort[]{3001,3002}));
        Check.True(directory.UnlockedCategories(40).SequenceEqual(new ushort[]{3001,3002,3003}));
        Check.True(directory.Challenges.Single(row=>row.Id==57).RequiredAdventureLevel==null);
        var economy=LocalAradEconomyResources.Read(provider);
        Check.True(economy.Normal.Length>50&&economy.Normal.Length==economy.Special.Length);
        Check.Equal(11,economy.Choices[1].Results);Check.Equal(100000,economy.Choices[2].Cost);
        Check.Equal(50000u,economy.CapsuleExperience);Check.Equal(1u,economy.Level(28899));Check.Equal(2u,economy.Level(28900));
        var state=Serve100.Game.LocalAradEconomyRules.AddExperience(new(),10,0,economy.ExperienceTables[4][8],economy);
        var reward=Serve100.Game.LocalAradEconomyRules.ApplyLevelRewards(state,10,0,economy);
        Check.Equal(200u,reward.Tokens);Check.Equal(10u,reward.State.CharacterRewardLevel[10]);
        Check.Equal(0u,Serve100.Game.LocalAradEconomyRules.ApplyLevelRewards(reward.State,10,0,economy).Tokens);
        return Task.CompletedTask;
    }
}
