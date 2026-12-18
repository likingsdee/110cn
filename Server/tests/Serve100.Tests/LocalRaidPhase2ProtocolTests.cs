using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalRaidPhase2ProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid C660 rejoin, C652 select card and N823 disconnect info match native wire lengths",RejoinAndSelectRewardCardDecodersMatchNativeWireLengths);
        yield return("Raid N2066 sanity, N588 result and N587 reward list match native consumer layouts",SanityResultAndRewardListNotificationsMatchNativeConsumerLayouts);
        yield return("Stage VM kernel executes ON KILL BOSS rule in Guide mode",StageKernelExecutesOnKillBossRuleInGuideMode);
    }

    private static Task RejoinAndSelectRewardCardDecodersMatchNativeWireLengths()
    {
        uint wireRaidId=LocalRaidPackets.ComposeId(7,52,3);
        byte[] rejoinBody=new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(rejoinBody,wireRaidId);
        Check.Equal(wireRaidId,LocalRaidPackets.ReadRejoin(rejoinBody));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadRejoin([1,2,3]));

        var select=LocalRaidPackets.ReadSelectRewardCard([1,2]);
        Check.Equal((byte)1,select.CardKindRaw);
        Check.Equal((byte)2,select.SlotRaw);
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSelectRewardCard([1]));

        byte[] disconn=LocalRaidPackets.DisconnectInfo(wireRaidId,7,285);
        Check.Equal(7,disconn.Length);
        Check.Equal(wireRaidId,BinaryPrimitives.ReadUInt32LittleEndian(disconn.AsSpan(0,4)));
        Check.Equal((byte)7,disconn[4]);
        Check.Equal((ushort)285,BinaryPrimitives.ReadUInt16LittleEndian(disconn.AsSpan(5,2)));
        return Task.CompletedTask;
    }

    private static Task SanityResultAndRewardListNotificationsMatchNativeConsumerLayouts()
    {
        byte[] sanity=LocalRaidStagePackets.SanityInfo([new(101,750,1000,0),new(102,0,900,1)]);
        Check.Equal(4+2*13,sanity.Length);
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(sanity.AsSpan(0,4)));
        Check.Equal(101u,BinaryPrimitives.ReadUInt32LittleEndian(sanity.AsSpan(4,4)));
        Check.Equal(750u,BinaryPrimitives.ReadUInt32LittleEndian(sanity.AsSpan(8,4)));
        Check.Equal(1000u,BinaryPrimitives.ReadUInt32LittleEndian(sanity.AsSpan(12,4)));
        Check.Equal((byte)0,sanity[16]);
        Check.Equal(102u,BinaryPrimitives.ReadUInt32LittleEndian(sanity.AsSpan(17,4)));
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(sanity.AsSpan(21,4)));
        Check.Equal(900u,BinaryPrimitives.ReadUInt32LittleEndian(sanity.AsSpan(25,4)));
        Check.Equal((byte)1,sanity[29]);

        byte[] result=LocalRaidStagePackets.Result(1,1,185);
        Check.Equal(10,result.Length);
        Check.Equal((byte)1,result[0]);
        Check.Equal((byte)1,result[1]);
        Check.Equal(185u,BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(2,4)));

        byte[] nameBytes=Encoding.UTF8.GetBytes("Adventurer");
        byte[] rewards=LocalRaidStagePackets.RewardList(1,[
            new(101,0,nameBytes,0,[new(0,490021380,1,1),new(0,490021193,20,0)])
        ]);
        var reader=new PacketReader(rewards);
        Check.Equal((byte)1,reader.U8());
        Check.Equal((byte)1,reader.U8());
        Check.Equal((ushort)101,reader.U16());
        Check.Equal((byte)0,reader.U8());
        Check.Bytes(nameBytes,reader.Block(255).ToArray());
        Check.Equal((byte)0,reader.U8());
        Check.Equal((byte)2,reader.U8());
        Check.Equal((byte)0,reader.U8());
        Check.Equal(490021380u,reader.U32());
        Check.Equal((ushort)1,reader.U16());
        Check.Equal((byte)1,reader.U8());
        Check.Equal(0u,reader.U32());
        Check.Equal(0u,reader.U32());
        Check.Equal((byte)0,reader.U8());
        Check.Equal(490021193u,reader.U32());
        Check.Equal((ushort)20,reader.U16());
        Check.Equal((byte)0,reader.U8());
        Check.Equal(0u,reader.U32());
        Check.Equal(0u,reader.U32());
        reader.End();
        return Task.CompletedTask;
    }

    private static Task StageKernelExecutesOnKillBossRuleInGuideMode()
    {
        var span=new StageSourceSpan("etc/raid/ozma.etc",1,10,new string('A',64));
        var sym=new StageSymbol(129,"SINGLE RAID TYPE");
        var dgn=new StageDungeonId(400001555);
        var stage=new StageDefinition(1,"SinglePhase2",new("ui/ozma.img",0),1,
            [new(dgn,"THRONE_OF_CHAOS",new(sym,100),StageDungeonState.Open,1,null,null,null,null,span)],
            [],[],
            [new(0,new StageBossKilledEvent(109010898,span),[],[new StageClearPhase(span)],span)],
            [],[0],ImmutableHashSet<StageMechanic>.Empty,span);
        var program=new StageProgram(7,
            new("etc/raid/ozma.etc",new('B',64),new('C',64),"etc/raid/symbol.etc",new('D',64),new('E',64)),
            ImmutableDictionary<string,StageSymbol>.Empty.Add(sym.Name,sym),
            new(2,[1800,1800],3600,300,30,[0,0],null,1,1,1,[98,2],300,[]),
            new(null,[],[],[],[],[]),[stage],ImmutableHashSet<StageMechanic>.Empty){Mode=LocalRaidMode.Guide};
        var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),7,1,1,StageRuntimeKernel.SourceIdentity(program));
        var before=StageRuntimeKernel.Create(program,scope);
        var deps=new StageRuntimeDependencies(null,null,[StageMechanic.AuthoritativeDungeonEvents]);
        Check.True(StageRuntimeKernel.Preflight(program,deps).Ready,"Guide mode ON KILL BOSS preflight failed");

        var kernel=new StageRuntimeKernel();
        var ignored=kernel.Plan(program,before,new(scope,0,100,Guid.NewGuid(),new StageOwnerBossKilled(109012570)),deps);
        Check.True(!ignored.After.Cleared,"Non-matching boss kill must not clear stage");

        var cleared=kernel.Plan(program,ignored.After,new(scope,1,200,Guid.NewGuid(),new StageOwnerBossKilled(109010898)),deps);
        Check.True(cleared.After.Cleared,"Matching boss kill must clear stage");
        return Task.CompletedTask;
    }
}
