using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// Independent synthetic vectors for restored native U64 experience consumers.
/// These tests do not constitute a client capture or an observed game UI result.
/// </summary>
internal static class Level100ProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 noti37 independent U64 boundaries preserve reserved field SP TP and full tail",CharacterStateVectors);
        yield return("Level100 actor modes1 and3 retain U64 experience stat block and complete conditional tails",ActorVectors);
        yield return("Level100 noti37 mastery uses independent U32 level and raw U64 residual at59 and63",MasteryVector);
    }

    // Literal bytes are independent of PacketWriter and include both sides of U32.
    private static readonly (ulong Experience,string Bytes)[] ExperienceVectors=
    [
        (0UL,"0000000000000000"),
        (4_294_967_295UL,"FFFFFFFF00000000"),
        (4_294_967_296UL,"0000000001000000"),
        (5_317_313_722UL,"BAC4EF3C01000000")
    ];
    private static Task MasteryVector()
    {
        byte[] expected=new byte[91];
        Convert.FromHexString("64BAC4EF3C01000000000000003412341278567856").CopyTo(expected,0);
        Convert.FromHexString("300100000100000001000000").CopyTo(expected,59);
        Check.Bytes(expected,LocalDungeonPackets.Loaded(100,5317313722UL,0x1234,0x5678,304,4294967297UL));
        Check.Bytes(expected,LocalDungeonSettlementPackets.CharacterState(100,5317313722UL,0x1234,0x5678,304,4294967297UL));
        return Task.CompletedTask;
    }

    private static Task CharacterStateVectors()
    {
        foreach(var (experience,bytes) in ExperienceVectors)
        {
            // Native33FB3EB reads U64,33FB3F5 reads the independent U32;
            // four U16 consumers follow at13,15,17,19. Old70-byte tail remains.
            byte[] expected=new byte[91];
            Convert.FromHexString("64"+bytes+"000000003412341278567856").CopyTo(expected,0);
            Check.Bytes(expected,LocalDungeonPackets.Loaded(100,experience,0x1234,0x5678));
            Check.Bytes(expected,LocalDungeonSettlementPackets.CharacterState(100,experience,0x1234,0x5678));
        }
        return Task.CompletedTask;
    }

    private static Task ActorVectors()
    {
        var stats=new byte[92];Convert.FromHexString("0506070811121314").CopyTo(stats,0);stats[84]=100;
        foreach(var (experience,bytes) in ExperienceVectors)
        {
            var character=new LocalCharacterView(0x1234,"测试",0,100,0,1,stats,true,Experience:experience);
            foreach(byte mode in new byte[]{1,3})
            {
                byte[] body=mode==1?LocalEntryPackets.Mode1(character):LocalEntryPackets.Mode3(character);
                int experienceOffset=mode==1?23:15,statsLengthOffset=mode==1?31:23;
                Check.Equal(mode==1?168:177,body.Length);
                byte[] prefix=Convert.FromHexString((mode==1?"01":"03")+"01000000"
                    +new string('0',mode==1?32:16)+"3412"+bytes+"5C000000");
                Check.Bytes(prefix,body[..(statsLengthOffset+4)]);
                Check.Equal(experience,BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(experienceOffset)));
                Check.Bytes(stats,body.AsSpan(statsLengthOffset+4,92).ToArray());
                var actor=LocalEntryTests.WalkActor(body,mode);
                Check.Equal(experience,actor.Experience);Check.Equal(character.Id,actor.Id);Check.Bytes(stats,actor.Stats);
                Check.Throws<InvalidDataException>(()=>LocalEntryTests.WalkActor(body[..^1],mode));
                Check.Throws<InvalidDataException>(()=>LocalEntryTests.WalkActor([..body,0],mode));
            }
            Check.Equal(459,LocalEntryPackets.Mode0(character).Length);
        }
        return Task.CompletedTask;
    }
}
