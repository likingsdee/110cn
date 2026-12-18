using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    public static IEnumerable<(string,Func<Task>)> TrainingCases()
    {
        yield return("Training room5000 native C16 mode is scoped to its resource difficulty and preserves other option rejection",TrainingEntryOptions);
        yield return("Training room5000 real TCP native entry reaches loading with zero fatigue and rejects entry without selector",TrainingEntryLoop);
    }

    private static Task TrainingEntryOptions()
    {
        // Independent request vector for the pre-existing training Field8=1
        // contract. The matching DGN designates difficulty0; other modes stay closed.
        var request=RequestParser.Enter(Convert.FromHexString("881300000000000001FFFF00000000000000000000"));
        Check.Equal(5000U,request.Dungeon);Check.Equal((byte)1,request.Field8);
        Check.True(LocalDungeonPackets.SupportedOptions(request));
        Check.True(!LocalDungeonPackets.NormalOptions(request));
        foreach(var invalid in new[]{request with {Dungeon=3},request with {Dungeon=5001},
            request with {Difficulty=1},request with {Field5=1},request with {Field7=1},
            request with {Field8=2},request with {Field9=1},request with {Field11=1},
            request with {Field15=1},request with {Flag=1},request with {NativeExtension=1}})
            Check.True(!LocalDungeonPackets.SupportedOptions(invalid));
        return Task.CompletedTask;
    }

    private static async Task TrainingEntryLoop()
    {
        // Synthetic route isolates the formal Host C16 adapter from the native
        // gate102 resource lookup. No player storage or client process is used.
        var definition=new LocalDungeonDefinition(5000,1,0,0,0,new(0,0,36250,[]))
        {EntryFatigueCost=0,RoomFatigueCost=0,DisableDrops=true,DisableClearReward=true,
            DisableExperience=true,UsesOrdinaryRewards=false,ExperienceMultiplier=0};
        await using var f=await Fixture.Create(catalog:new EmptyNavigationCatalog(definition),
            templates:new InitializedTemplates(0,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)),assetsFactory:s=>s);
        using var socket=await f.Open();await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"TRAINING",2);await Ready(socket,3);await EntranceReady(socket,id);
        byte[] body=EntryBody(5000);body[8]=1;
        await LocalEntryTests.Send(socket,16,body,20);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,20)).Body);
        await LocalEntryTests.Send(socket,15,new byte[4],21);
        await LocalEntryTests.ReadExpected(socket,1,15,21);await LocalEntryTests.ReadExpected(socket,0,36,21);
        await LocalEntryTests.ReadExpected(socket,0,5,21);await LocalEntryTests.ReadExpected(socket,0,27,21);
        var before=f.Account.Selected!.Gameplay.Progression.Fatigue;Check.Equal((ushort)0,before);
        await LocalEntryTests.Send(socket,16,body,22);
        bool acknowledged=false;
        for(int i=0;i<20;i++)
        {
            var packet=await LocalEntryTests.Read(socket);
            if(packet.Class==1&&packet.Opcode==16){Check.Equal((byte)1,packet.Body[0]);acknowledged=true;}
            if(packet.Class==0&&packet.Opcode==28)Check.Equal(5000U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body));
            if(packet.Class==0&&packet.Opcode==120)break;
        }
        Check.True(acknowledged);var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(LocalDungeonPhase.Loading,run.Phase);Check.Equal(5000U,run.Definition!.Id);
        Check.Equal(before,f.Account.Selected!.Gameplay.Progression.Fatigue);
    }
}
