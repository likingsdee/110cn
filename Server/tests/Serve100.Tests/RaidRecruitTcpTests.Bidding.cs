using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    public static IEnumerable<(string,Func<Task>)> BiddingCases()
    {
        yield return("Raid bidding signed TLS C1901 projects complete native lots escrow replay reconnect and one-time credits",BiddingTcp);
        yield return("Raid bidding signed TLS uncertain bid retires owner and recovers original escrow before same UID replay",BiddingTcpUnknown);
    }
    private sealed class BiddingTime:TimeProvider
    {public DateTimeOffset Now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>Now;}
    private static async Task BiddingTcp()
    {
        var time=new BiddingTime();await using var f=await Fixture.Create(6,sharedTcp:new SharedTcpSource{Clock=time},bidding:true);
        var alice=await f.OpenReady("cloud:201");var bob=await f.OpenReady("cloud:202");
        var baseAuction=RaidBiddingRulesTests.Auction();
        var auction=baseAuction with {RaidType=6,CreatedAt=time.Now,DueAt=time.Now.AddSeconds(30),
            Members=[new("cloud:201",f.Uid("cloud:201"),"RecruitAlice",true),new("cloud:202",f.Uid("cloud:202"),"RecruitBob",true)]};
        // Independent synthetic durable ledger fixture; actual catalog and final
        // completion atomic creation are covered by their separate source/SQL cases.
        using(var db=OpenDatabase(f.Database))
        {
            using var insert=db.CreateCommand();insert.CommandText="INSERT INTO local_raid_bidding_auctions(raid_id,revision,phase,creation_json,auction_json) VALUES(@raid,0,0,@json,@json)";
            insert.Parameters.AddWithValue("@raid",auction.RaidId.ToString("N"));insert.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(auction));await insert.ExecuteNonQueryAsync(f.Token);
        }
        await f.Bidding!.ObserveCommittedCompletionAsync(auction.RaidId,f.Token);f.Delivery.Publish();
        var items=(await alice.Wait(packet=>packet.Class==0&&packet.Opcode==2068)).Packet;
        Check.Bytes(Convert.FromHexString("020000000B00000001000000000B0000000100000000"),items.Body);
        var joined=(await alice.Wait(packet=>packet.Class==0&&packet.Opcode==2069)).Packet;
        var joinReader=new PacketReader(joined.Body);Check.Equal(2u,joinReader.U32());Check.Equal(f.Uid("cloud:201"),joinReader.U16());Check.Equal((byte)1,joinReader.U8());
        Check.Equal(f.Uid("cloud:202"),joinReader.U16());Check.Equal((byte)1,joinReader.U8());joinReader.End();
        int mark=alice.Mark;time.Now=auction.DueAt;await f.Bidding.TickAsync(f.Token);f.Delivery.Publish();
        Check.Bytes(Convert.FromHexString("0B0000000000000064000000"),(await alice.Wait(packet=>packet.Class==0&&packet.Opcode==2067,mark)).Packet.Body);
        await bob.Wait(packet=>packet.Class==0&&packet.Opcode==2067);
        mark=alice.Mark;await alice.Send(1901,Convert.FromHexString("0064000000"),77);
        var accepted=(await alice.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Sequence==77,mark)).Packet;
        CheckBid(accepted.Body,f.Uid("cloud:201"),"RecruitAlice",0,100,0);
        CheckBid((await bob.Wait(packet=>packet.Class==1&&packet.Opcode==1901)).Packet.Body,f.Uid("cloud:201"),"RecruitAlice",0,100,0);
        Check.Equal(49900L,f.Owner("cloud:201").Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        long revision=f.Account("cloud:201").Selected!.Revision;
        mark=alice.Mark;await alice.Send(1901,Convert.FromHexString("0064000000"),77);
        CheckBid((await alice.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Sequence==77,mark)).Packet.Body,f.Uid("cloud:201"),"RecruitAlice",0,100,0);
        Check.Equal(revision,f.Account("cloud:201").Selected!.Revision);
        int bobMark=bob.Mark;await bob.Send(1901,Convert.FromHexString("0174270000"),78);
        CheckBid((await bob.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Sequence==78,bobMark)).Packet.Body,f.Uid("cloud:202"),"RecruitBob",0,10100,0);
        Check.Equal(39900L,f.Owner("cloud:202").Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        auction=f.Recruiting.Snapshot.Auctions[auction.RaidId];time.Now=auction.DueAt;
        bobMark=bob.Mark;await f.Bidding.TickAsync(f.Token);f.Delivery.Publish();
        CheckBid((await bob.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Body[^1]==1,bobMark)).Packet.Body,f.Uid("cloud:202"),"RecruitBob",0,10100,1);
        for(int n=0;n<2;n++)
        {
            time.Now=time.Now.AddSeconds(1);mark=alice.Mark;await alice.Send(120,[],checked((ushort)(80+n)));
            await alice.Wait(packet=>packet.Class==1&&packet.Opcode==120&&packet.Sequence==80+n,mark);
        }
        await f.Until(()=>f.Owner("cloud:201").Snapshot.Get<LocalAssetsSnapshot>()?.Gold==60100);
        time.Now=time.Now.AddSeconds(1);bobMark=bob.Mark;await bob.Send(120,[],82);
        await bob.Wait(packet=>packet.Class==1&&packet.Opcode==120&&packet.Sequence==82,bobMark);
        await f.Until(()=>f.Owner("cloud:202").Snapshot.Get<LocalAssetsSnapshot>()?.Items.Any(item=>item.Template.TemplateId==11)==true);
        Guid won=f.Owner("cloud:202").Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(item=>item.Template.TemplateId==11).InstanceId;
        Check.True(won!=Guid.Empty);bob.Disconnect();await f.Until(()=>!f.Players.TryGet(f.Owner("cloud:202"),out _));
        var replacement=await f.OpenReady("cloud:202");
        var reconnected=await f.Store.ReadAssetsAsync(f.Account("cloud:202"),f.Token);
        Check.Equal(won,reconnected.Items.Single(item=>item.Template.TemplateId==11).InstanceId);
        await replacement.Wait(packet=>packet.Class==0&&packet.Opcode==2068);
        await replacement.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Body[^1]==1);
        int replacementMark=replacement.Mark;mark=alice.Mark;
        auction=f.Recruiting.Snapshot.Auctions[auction.RaidId];time.Now=auction.DueAt;await f.Bidding.TickAsync(f.Token);f.Delivery.Publish();
        await replacement.Wait(packet=>packet.Class==0&&packet.Opcode==2067&&BinaryPrimitives.ReadUInt32LittleEndian(packet.Body)==11,replacementMark);
        await alice.Wait(packet=>packet.Class==0&&packet.Opcode==2067&&BinaryPrimitives.ReadUInt32LittleEndian(packet.Body)==11,mark);
        // Cross-lot identical native body has no new lot identity. It is refused,
        // even with a fresh sequence, and cannot charge a second deposit.
        mark=alice.Mark;await alice.Send(1901,Convert.FromHexString("0064000000"),90);
        Check.Bytes(Convert.FromHexString("001200"),(await alice.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Sequence==90,mark)).Packet.Body);
        Check.Equal(60100L,f.Owner("cloud:201").Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        replacementMark=replacement.Mark;await replacement.Send(1901,Convert.FromHexString("0174270000"),91);
        Check.Bytes(Convert.FromHexString("001200"),(await replacement.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Sequence==91,replacementMark)).Packet.Body);
        Check.Equal(39900L,(await f.Store.ReadAssetsAsync(f.Account("cloud:202"),f.Token)).Gold);
        Check.Equal(2,(await f.Store.ReadRaidBiddingAsync(auction.RaidId,f.Token))!.Intents.Length);
    }
    private static void CheckBid(byte[] body,ushort uid,string name,byte lot,uint price,byte outcome)
    {
        var reader=new PacketReader(body);Check.Equal((byte)1,reader.U8());Check.Equal(uid,reader.U16());
        Check.Bytes(Encoding.ASCII.GetBytes(name),reader.Block(31).ToArray());Check.Equal(lot,reader.U8());
        Check.Equal(0u,reader.U32());Check.Equal(0u,reader.U32());Check.Equal(price,reader.U32());Check.Equal(outcome,reader.U8());reader.End();
    }
    private static async Task BiddingTcpUnknown()
    {
        var time=new BiddingTime();await using var f=await Fixture.Create(6,sharedTcp:new SharedTcpSource{Clock=time},bidding:true,biddingFault:true);
        var alice=await f.OpenReady("cloud:201");await f.OpenReady("cloud:202");
        var auction=RaidBiddingRulesTests.Auction() with {RaidType=6,Phase=LocalRaidBiddingPhase.Active,Revision=1,CreatedAt=time.Now,DueAt=time.Now.AddMinutes(1),
            Members=[new("cloud:201",f.Uid("cloud:201"),"RecruitAlice",true),new("cloud:202",f.Uid("cloud:202"),"RecruitBob",true)]};
        using(var db=OpenDatabase(f.Database))
        {
            using var seed=db.CreateCommand();seed.CommandText="INSERT INTO local_raid_bidding_auctions(raid_id,revision,phase,creation_json,auction_json) VALUES(@raid,1,1,@json,@json)";
            seed.Parameters.AddWithValue("@raid",auction.RaidId.ToString("N"));seed.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(auction));await seed.ExecuteNonQueryAsync(f.Token);
        }
        await f.Bidding!.ObserveCommittedCompletionAsync(auction.RaidId,f.Token);f.Delivery.Publish();
        await alice.Wait(packet=>packet.Class==0&&packet.Opcode==2067);var originalOwner=f.Owner("cloud:201");
        await alice.Send(1901,Convert.FromHexString("0064000000"),77);
        await f.Until(()=>originalOwner.UncertainCommit is not null);
        Check.True(ReferenceEquals(f.BiddingFault!.Failure,originalOwner.UncertainCommit!.Cause));Check.True(!originalOwner.Snapshot.Active);
        Check.Equal(0u,f.Recruiting.Snapshot.Auctions[auction.RaidId].Current.HighestPrice);
        Check.Equal(1,f.Recruiting.Snapshot.BiddingPending.Count);
        await f.Bidding.TickAsync(f.Token);f.Delivery.Publish();
        Check.Equal(0,f.Recruiting.Snapshot.BiddingPending.Count);Check.Equal(100u,f.Recruiting.Snapshot.Auctions[auction.RaidId].Current.HighestPrice);
        alice.Disconnect();var replacement=await f.OpenReady("cloud:201");
        await replacement.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Body[^1]==0);
        var account=f.Account("cloud:201");var stock=await f.Store.ReadAssetsAsync(account,f.Token);Check.Equal(49900L,stock.Gold);
        int mark=replacement.Mark;await replacement.Send(1901,Convert.FromHexString("0064000000"),77);
        CheckBid((await replacement.Wait(packet=>packet.Class==1&&packet.Opcode==1901&&packet.Sequence==77,mark)).Packet.Body,f.Uid("cloud:201"),"RecruitAlice",0,100,0);
        Check.Equal(account.Selected!.Revision,f.Account("cloud:201").Selected!.Revision);
        var saved=(await f.Store.ReadRaidBiddingAsync(auction.RaidId,f.Token))!;Check.Equal(1,saved.Intents.Length);
        Check.Equal(originalOwner.Id,saved.Intents[0].Intent.Owner);Check.True(saved.Intents[0].Intent.Owner!=f.Owner("cloud:201").Id);
    }
    private sealed class BiddingFaultStore(ILocalRaidBiddingStore inner):ILocalRaidBiddingStore
    {
        public readonly Exception Failure=new IOException("Actual auction bid committed; response lost before owner publication");private int _failed;
        public ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingCreationAsync(LocalRaidBiddingCreation c,CancellationToken t)=>inner.PrepareRaidBiddingCreationAsync(c,t);
        public Task<LocalRaidBiddingAuction?> ReadRaidBiddingAsync(Guid id,CancellationToken t)=>inner.ReadRaidBiddingAsync(id,t);
        public Task<ImmutableArray<LocalRaidBiddingAuction>> ReadActiveRaidBiddingsPageAsync(Guid? id,CancellationToken t)=>inner.ReadActiveRaidBiddingsPageAsync(id,t);
        public async ValueTask<IPreparedLocalRaidBiddingBidWrite> PrepareRaidBiddingBidAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalRaidBiddingAuction e,LocalRaidBiddingIntent i,CancellationToken t)
            =>new Lost(this,await inner.PrepareRaidBiddingBidAsync(a,b,e,i,t));
        public ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingAdvanceAsync(LocalRaidBiddingAuction e,CancellationToken t)=>inner.PrepareRaidBiddingAdvanceAsync(e,t);
        public Task<bool> HasPendingRaidBiddingCreditAsync(LocalAccountSnapshot a,CancellationToken t)=>inner.HasPendingRaidBiddingCreditAsync(a,t);
        public Task<ImmutableArray<LocalRaidBiddingCredit>> ReadRaidBiddingCreditsPageAsync(LocalAccountSnapshot a,string? k,CancellationToken t)=>inner.ReadRaidBiddingCreditsPageAsync(a,k,t);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareRaidBiddingCreditClaimAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalRaidBiddingCredit c,CancellationToken t)=>inner.PrepareRaidBiddingCreditClaimAsync(a,b,c,t);
        private sealed class Lost(BiddingFaultStore owner,IPreparedLocalRaidBiddingBidWrite write):IPreparedLocalRaidBiddingBidWrite
        {
            public LocalRaidBiddingTransition Transition=>write.Transition;public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
            public LocalBattlePassGameplayProgress? BattlePassProgress=>write.BattlePassProgress;
            public void Commit(){write.Commit();if(Interlocked.CompareExchange(ref owner._failed,1,0)==0)throw owner.Failure;}
            public void Dispose()=>write.Dispose();
        }
    }
}
