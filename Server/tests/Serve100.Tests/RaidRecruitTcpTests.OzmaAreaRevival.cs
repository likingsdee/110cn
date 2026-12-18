using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    private static async Task CheckOzmaAreaRevival(Fixture f,Peer leader,LocalRaidDungeonCatalog layouts,LocalRaidStageCatalog stages)
    {
        var runtime=SharedTcpRuntime(f);
        Check.True(stages.TryGet(7,LocalRaidMode.Normal,out var normal));
        Check.True(normal.Stages.All(stage=>stage.CoinLimit is null));
        foreach(var dungeon in new uint[]{100000592,100000597,100000602,100000593})
        {
            Check.True(layouts.TryGet(7,LocalRaidMode.Normal,0,dungeon,out var area));
            Check.Equal<int?>(4,area.CoinLimit);
        }
        Check.True(layouts.TryGet(7,LocalRaidMode.Normal,1,100000610,out var throne));
        Check.Equal<int?>(4,throne.CoinLimit);
        Check.True(layouts.TryGet(7,LocalRaidMode.Guide,0,400001551,out var guide));
        Check.Equal<int?>(10,guide.CoinLimit);

        var run=runtime.Runs.Values.Single();ushort uid=run.Leader.Uid;
        var stock=await Stock();int before=leader.Mark;
        await leader.Send(40,new PacketWriter().U16(50).U16(50).U16(uid).Bytes(),601);
        await f.Until(()=>SharedTcpRuntime(f).Runs[run.PartyId].Members.Single().Life==LocalRaidSharedMemberLife.Dead);
        byte[] revive=new PacketWriter().U16(uid).Bytes();
        await leader.Send(41,revive,602);
        Check.Bytes(LocalRevivalPackets.Accepted(uid),(await leader.Wait(p=>p.Class==1&&p.Opcode==41&&p.Sequence==602,before)).Packet.Body);
        var revived=SharedTcpRuntime(f).Runs[run.PartyId];
        Check.Equal(LocalRaidSharedMemberLife.Ready,revived.Members.Single().Life);
        Check.Equal(4,revived.RevivalBudget!.Max);Check.Equal(1,revived.RevivalBudget.Used);
        await leader.Send(41,revive,603);
        await leader.Wait(p=>p.Class==1&&p.Opcode==41&&p.Sequence==603,before);
        var after=await Stock();
        Check.Equal(stock.Coin-1,after.Coin);
        Check.Equal(1,after.Receipts.Count(row=>row.Value.Result==LocalRaidSharedRevivalRules.Result));

        async Task<LocalAssetsSnapshot> Stock()
        {
            var owner=f.Account(PartyAccounts[0]);
            var account=await f.Store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,f.Token);
            return await f.Store.ReadAssetsAsync(account,f.Token);
        }
    }
}
