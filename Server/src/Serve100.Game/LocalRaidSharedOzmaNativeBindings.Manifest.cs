using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidSharedOzmaNativeBindings
{
    public static ImmutableDictionary<uint,LocalRaidSharedOzmaNativeSourceInput> RequiredDungeonSources {get;}=ImmutableDictionary.CreateRange(new[]
    {
        KeyValuePair.Create<uint,LocalRaidSharedOzmaNativeSourceInput>(100000610,new("Contents/2021/Ozma_Raid/Dungeon/Raid/Phase2/100000610_Throne_1/100000610_Throne_1.dgn",4080,"82A8257CC2AFF598CAFA8DABF819CD0D3DC4F660C119DC10022652CAFC6AE1C2")),
        KeyValuePair.Create<uint,LocalRaidSharedOzmaNativeSourceInput>(100000611,new("Contents/2021/Ozma_Raid/Dungeon/Raid/Phase2/100000611_Throne_2/100000611_Throne_2.dgn",4080,"F47C2A13C78966BD002FDEE410FB55C695DBEB2421E5F8D9B0329FAF102C0927")),
        KeyValuePair.Create<uint,LocalRaidSharedOzmaNativeSourceInput>(100000612,new("Contents/2021/Ozma_Raid/Dungeon/Raid/Phase2/100000612_Throne_3/100000612_Throne_3.dgn",4080,"3386BC0823C760E518E7054D5DA1B79AC283CCD89A23A7BFE50D320D550EAA96")),
    });
    public static ImmutableArray<LocalRaidSharedOzmaNativeSourceInput> RequiredScriptSources {get;}=
    [
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/1p_BWHall_Start.act",810,"910422D9E64BD20CEB94E8BC15E323A8A860CCB32FCB215AB49383A2D4510B2A"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/1p_BWHall_END.act",1220,"A3E44F90DB01561A0A2E8742C4343DE7DDD71D1E34466D1C316964D6960F2CCD"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/1p_5_ChainMeteor_Start.act",815,"A499F14FFA1DB15C3C15CE3D34D0B85A041AF77FDE1E40F944765FD20C6715E1"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/1p_5_ChainMeteor_End.act",1650,"61EC8DB22D50F78B0DD055EA59B0265A6B5A20C150FB20E9D4FEB0F662127560"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/2p_Nocturnes_Start.act",550,"34063D75E7007FCCE214860F3F9BF539CE4F938D8B987E5495512C3F2F5246E2"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/2p_Nocturnes_Loop.act",1970,"E9DBD6B215144D1F4FA73D0C5F846A0A786B5F5780CF277E84502F9EA2245E52"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/2p_Nocturnes_End.act",790,"B6974A75CC0BFB36B6A7DAFB0692662DD814353560D28FC8FDD99AF85F704C17"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Ozma.mob",3925,"720F72514DBD2A6892E76B315744A0F7A9FEFB1FDB284B3A4465A812E385DA97"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/ai/Event.ai",20,"1463812D290D523CDFFF2435D5924323C92137A7008BE25FF9B5496F9D7C5CD0"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/ai/Action.ai",960,"40235CB0632FC2AA0FEB575B87F20756059D62632A401E6613D0A98DEAAB1F6F"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/1p_Proc.act",3435,"1BD7F683E5D3470825323E6D417F47B34FA46E71375F612A6EE690E8EA5104CC"),
    ];
    public static ImmutableDictionary<string,int> RequiredConstants {get;}=ImmutableDictionary.CreateRange(new[]
    {
        KeyValuePair.Create("c:1p_Attack_BWHall_Start",8),
        KeyValuePair.Create("c:1p_Attack_BWHall_END",9),
        KeyValuePair.Create("c:1p_5_ChainMeteor_Start",10),
        KeyValuePair.Create("c:1p_5_ChainMeteor_End",11),
        KeyValuePair.Create("c:2p_Attack_Nocturnes_Start",35),
        KeyValuePair.Create("c:2p_Attack_Nocturnes_Loop",36),
        KeyValuePair.Create("c:2p_Attack_Nocturnes_End",37),
        KeyValuePair.Create("c:kOzmaPattern_BWHall_Start",246),
        KeyValuePair.Create("c:kOzmaPattern_5Chain_Start",247),
        KeyValuePair.Create("c:kOzmaPattern_Alone_Start",248),
    });
}
