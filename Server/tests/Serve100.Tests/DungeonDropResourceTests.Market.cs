using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    private const string MarketControl="""
        [control of gold drop amount rate]
        1 2.5 4 6 8 0.95 0.93 0.90 0.86 0.82
        [control of gold drop amount rate per level]
        5 600 5 -50 95 550
        [/control of gold drop amount rate per level]
        [control of equipment drop prob]
        1.5 2 4 6 8 0.95 0.93 0.90 0.86 0.82
        [control of equipment drop prob per level range]
        0 1000 0 500 1000 1000 1000
        [/control of equipment drop prob per level range]
        [control of durability decrease rate]
        3 4 5 8 10 1.1 1.1 1.15 1.15 1.18
        """;
    private static Task MarketProfiles()
    {
        LocalDungeonSecondaryDropSource.ControlSnapshot Read(string text)=>LocalDungeonSecondaryDropSource.Parse(
            "etc/itemdropinfo_control.etc",text,DefinitionHash).Control!;
        var source=Read(MarketControl);
        Check.True(source.GoldMarket.Thresholds.SequenceEqual(new[]{1,2.5,4,6,8}));
        Check.True(source.GoldMarket.Rates.SequenceEqual(new[]{.95,.93,.90,.86,.82}));
        Check.True(source.EquipmentMarket.Thresholds.SequenceEqual(new[]{1.5,2,4,6,8}));
        Check.True(source.DurabilityMarket.Rates.SequenceEqual(new[]{1.1,1.1,1.15,1.15,1.18}));
        Check.True(source.GoldPartyKeys.IsEmpty&&source.EquipmentPartyKeys.IsEmpty&&source.GoldLevelRates.IsEmpty);
        Check.True(source.DurabilityKeys.SequenceEqual(new uint[]{3,4,5,8,10}));
        Check.Equal(3,source.NativeGoldLevels.Length);Check.Equal((byte)5,source.NativeGoldLevels[0].Level);
        Check.Equal(600,source.NativeGoldLevels[0].Coefficient);Check.Equal(-50,source.NativeGoldLevels[1].Coefficient);
        var integer=Read(MarketControl.Replace("2.5","2",StringComparison.Ordinal).Replace("1.5","1",StringComparison.Ordinal).Replace("5 -50","5 500",StringComparison.Ordinal));
        Check.True(integer.GoldPartyKeys.SequenceEqual(new uint[]{1,2,4,6,8}));
        Check.True(integer.GoldPartyRates.SequenceEqual(new[]{.95m,.93m,.90m,.86m,.82m}));
        Check.True(integer.GoldLevelRates.SequenceEqual(new uint[]{5,600,5,500,95,550}));
        var wide=Read(MarketControl.Replace("1 2.5 4 6 8","1e200 2.5 4 6 8",StringComparison.Ordinal)
            .Replace("0.95 0.93 0.90 0.86 0.82","1e-50 0.93 0.90 0.86 0.82",StringComparison.Ordinal));
        Check.Equal(1e200,wide.GoldMarket.Thresholds[0]);Check.Equal(1e-50,wide.GoldMarket.Rates[0]);
        Check.True(wide.GoldPartyKeys.IsEmpty&&wide.GoldPartyRates.IsEmpty);
        foreach(string bad in new[]{
            MarketControl.Replace("1 2.5 4 6 8 0.95 0.93 0.90 0.86 0.82","1 2.5 4 6 8 0.95 0.93 0.90 0.86",StringComparison.Ordinal),
            MarketControl.Replace("1 2.5 4 6 8","NaN 2.5 4 6 8",StringComparison.Ordinal),
            MarketControl.Replace("1 2.5 4 6 8","-1 2.5 4 6 8",StringComparison.Ordinal),
            MarketControl.Replace("1 2.5 4 6 8","1e999 2.5 4 6 8",StringComparison.Ordinal),
            MarketControl.Replace("5 600 5 -50 95 550","0 600",StringComparison.Ordinal),
            MarketControl.Replace("5 600 5 -50 95 550","201 600",StringComparison.Ordinal),
            MarketControl.Replace("5 600 5 -50 95 550","5 2147483648",StringComparison.Ordinal),
            MarketControl.Replace("5 600 5 -50 95 550","5",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Read(bad));
        return Task.CompletedTask;
    }
}
