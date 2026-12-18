using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class OculusSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus unlimited rewards grant every new completion and boss drop in one week while replay stays exact",Unlimited);
        yield return("Oculus card timeout starts after movie and layout and reveals eligible or exhausted shared cards once",CardTimeout);
        yield return("Oculus automatic free-card projection opens native exit UI after committed rewards and preserves the clear",AutomaticExitProjection);
        yield return("Oculus native movie close gates result handoff without a timer, duplicate notification or asset write",MovieHandoff);
        yield return("Oculus special count projects all three weekly aliases with five daily rows before and after the actual claim without writes",WeeklyCountDisplay);
        yield return("Oculus legacy reward templates without the false pet-consumable field retain weekly counts and reject incomplete or altered history",LegacyRewardTemplateHistory);
        yield return("Oculus claimed reward announcement reads zero after commit in all modes and does not repeat on claim replay",WeeklyClaimAnnouncement);
        yield return("Oculus formal two-room clear freezes independent resource rounds and claims one shared weekly reward with exact replays",Success);
        yield return("Oculus weekly reward exhaustion frozen empty card cross-week claim and clock rollback retain original qualification",Periods);
        yield return("Oculus reward history rejects orphan mirrors altered grants null shapes and a settlement entry before admission",Tampering);
        yield return("Oculus clear result and item claim SQL rejection and known commit-stage rollback preserve prior facts and one reserved draw",Rollback);
        yield return("Oculus uncertain result or reward COMMIT retires its owner and cold-reads only actual committed qualification and grants",UnknownCommit);
        yield return("Oculus real TCP result-board0 manual special card skips ordinary layout and projects actual items without paid gold",()=>Native(1));
        yield return("Oculus native town button option2 returns after free claim and completes the real town loading barrier",()=>Native(2));
        yield return("Oculus spent weekly reward returns through native empty guide card without a new grant or claim receipt",()=>Native(2,true,2));
        yield return("Oculus spent weekly reward returns through native empty single card after the guide mode consumed the shared allowance",()=>Native(2,true,6));
    }

    private static async Task Unlimited()
    {
        await using var f=await OculusPartyTests.Fixture.Create(fatigue:156,admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);OculusBossDropTests.Configure(f);
        f.WrapGameplay=inner=>new LocalDungeonSpecialRewardCountExecutor(f.AssetsStore,new DisplayDaily(),inner,
            new DisplayClock(f),f.Rewards,unlimitedRaidChallenges:true);
        await f.EnterOwner();uint previous=0;
        for(int i=0;i<3;i++)
        {
            if(i==1)f.Catalog.Modes=f.Catalog.Modes.Select(mode=>mode with {Rules=mode.Rules with {UnlimitedChallenges=true}}).ToImmutableArray();
            if(i!=0)await Reconnect(f);
            await Clear(f,i%2==0?(ushort)2:(ushort)6);
            var run=Run(f);var cold=await Cold(f);
            var death=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold.Assets,run,run.Room!,Actor(run));
            Check.True(death.OculusBossPolicy is not null,"Every new unlimited clear retains its dedicated Boss reward");
            Check.Equal(i==0?LocalOculusBossDropRules.Policy:LocalOculusBossDropRules.UnlimitedPolicy,death.OculusBossPolicy!.Policy);
            Check.True(!death.Drops.IsEmpty);var plan=await FreezeResult(f);
            Check.True(plan.Reward is not null,"Every legitimate new unlimited Oculus clear must retain a full special reward");
            await Layout(f);Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);
            var before=await Cold(f);uint quantity=checked((uint)LocalItemRules.All(before.Assets).Sum(row=>(long)row.Count));
            Check.True(quantity>previous);previous=quantity;long revision=before.Assets.Revision;
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);
            var repeated=await Cold(f);Check.Equal(revision,repeated.Assets.Revision);
            Check.Equal(quantity,checked((uint)LocalItemRules.All(repeated.Assets).Sum(row=>(long)row.Count)));
            var display=(LocalDungeonSpecialRewardCountOutcome)(await f.Owner.SubmitAsync(new LocalDungeonSpecialRewardCountCommand(),f.Token)).Outcome!;
            Check.True(display.OculusRows.All(row=>row.Remaining==1));
            Check.Bytes(new byte[22],LocalOculusModule.EntryCounters(display.OculusEntryCounts!.Value));
        }
    }
    private sealed class DisplayClock(OculusPartyTests.Fixture fixture):TimeProvider
    {public override DateTimeOffset GetUtcNow()=>fixture.Clock;}
    private sealed class DisplayDaily:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>6;
        public ImmutableArray<LocalDungeonSpecialRewardLimit> DailyLimits=>
            [new(100000002,6),new(100000176,3),new(100000177,3),new(100000178,2),new(100000179,2)];
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
            =>throw new InvalidOperationException("Count display must not plan a reward");
    }
    private static async Task WeeklyCountDisplay()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);f.Clock=new(2026,10,18,0,0,0,TimeSpan.Zero);
        f.WrapGameplay=inner=>new LocalDungeonSpecialRewardCountExecutor(f.AssetsStore,new DisplayDaily(),inner,
            new DisplayClock(f),oculusRewards:f.Rewards);
        await f.EnterOwner();
        byte[] unused=new byte[22];
        byte[] admitted=[1,0,1,0,0,0,1,1,0,1,0,0,0,1,0,0,0,0,0,0,0,0];
        byte[] nextDay=[0,0,0,0,0,0,0,1,0,1,0,0,0,1,0,0,0,0,0,0,0,0];
        async Task Verify(byte remaining,byte[] expectedEntries)
        {
            string before=await f.ReadMySqlImageAsync();long revision=f.Account.Selected!.Revision;
            var frames=new List<WirePacket>();
            var context=new RouteContext(f.Owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask);
            await LocalDungeonSpecialRewardsModule.ProjectAsync(context,77,f.Token);
            Check.Equal(2,frames.Count);Check.Equal((ushort)1734,frames[0].Opcode);
            Check.Equal((ushort)1769,frames[1].Opcode);Check.Bytes(expectedEntries,frames[1].Body);
            byte[] body=frames[0].Body;Check.Equal(41,body.Length);Check.Equal((byte)8,body[0]);
            var actual=Enumerable.Range(0,8).ToDictionary(i=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1+i*5)),i=>body[5+i*5]);
            Check.Equal((byte)6,actual[100000002]);Check.Equal((byte)3,actual[100000176]);Check.Equal((byte)3,actual[100000177]);
            Check.Equal((byte)2,actual[100000178]);Check.Equal((byte)2,actual[100000179]);
            foreach(uint id in new uint[]{100000007,400000389,100002669})Check.Equal(remaining,actual[id]);
            Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(before,await f.ReadMySqlImageAsync());
        }
        await Verify(1,unused);await Clear(f);await FreezeResult(f);await Layout(f);await Verify(1,admitted);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);await Verify(0,admitted);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);await Verify(0,admitted);
        f.Clock=f.Clock.AddDays(1);await Verify(0,nextDay); // Daily entry and weekly card have distinct periods.
        f.Clock=new(2026,10,22,0,0,0,TimeSpan.Zero);await Verify(1,unused);
        f.Clock=new(2026,10,19,0,0,0,TimeSpan.Zero);await Verify(0,nextDay);
    }
    private static async Task LegacyRewardTemplateHistory()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);f.WrapGameplay=inner=>new LocalDungeonSpecialRewardCountExecutor(f.AssetsStore,new DisplayDaily(),inner,
            new DisplayClock(f),oculusRewards:f.Rewards);
        await f.EnterOwner();await Clear(f);var plan=await FreezeResult(f);await Layout(f);await Send(f,Free());
        var good=(await Cold(f)).Assets;var run=Run(f);
        string result=LocalDungeonSettlementRules.ResultKey(run),free=LocalDungeonSettlementRules.FreeCardKey(run),
            counter=LocalOculusRewardEntitlements.Key(plan.Week,1);
        const string field=",\"PetConsumable\":false";
        Check.True(good.Receipts[result].Result.Contains(field)&&good.Receipts[free].Input.Contains(field));
        var legacy=good.Receipts.SetItem(result,good.Receipts[result] with {Result=good.Receipts[result].Result.Replace(field,"")});
        foreach(string key in new[]{free,counter})legacy=legacy.SetItem(key,legacy[key] with {Input=legacy[key].Input.Replace(field,"")});
        await SaveReceipts(f,legacy);string before=await f.ReadMySqlImageAsync();var cold=(await Cold(f)).Assets;
        Check.Equal((byte)1,LocalOculusRewardEntitlements.Used(cold,f.Clock));
        Check.True(LocalOculusRewardEntitlements.HasClaim(cold,run,plan));
        Check.True(ReferenceEquals(cold,LocalOculusRewardEntitlements.Claim(f.Account,cold,run,plan)));
        var count=await f.Owner.SubmitAsync(new LocalDungeonSpecialRewardCountCommand(),f.Token);
        var projected=(LocalDungeonSpecialRewardCountOutcome)count.Outcome!;
        Check.Equal(3,projected.OculusRows.Length);Check.True(projected.OculusRows.All(row=>row.Remaining==0));
        Check.Equal(before,await f.ReadMySqlImageAsync());
        void RejectResult(string value)=>Check.Throws<InvalidDataException>(()=>LocalOculusRewardEntitlements.Used(
            cold with {Receipts=legacy.SetItem(result,legacy[result] with {Result=value})},f.Clock));
        RejectResult(legacy[result].Result.Replace("\"CashPackage\":false,",""));
        RejectResult(legacy[result].Result.Replace("\"AccountCommonInventory\":false","\"AccountCommonInventory\":false,\"UnknownFlag\":false"));
        RejectResult(legacy[result].Result.Replace("\"Count\":3","\"Count\":4"));
        Check.Equal(before,await f.ReadMySqlImageAsync());
        Check.Equal((byte)1,LocalOculusRewardEntitlements.Used(good,f.Clock));
    }
    private const string Hash="EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE";
    private static async Task WeeklyClaimAnnouncement()
    {
        foreach(ushort mode in new ushort[]{0,2,6})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
            Configure(f);f.WrapGameplay=inner=>new LocalDungeonSpecialRewardCountExecutor(f.AssetsStore,new DisplayDaily(),inner,
                new DisplayClock(f),oculusRewards:f.Rewards);
            await f.EnterOwner();await Clear(f,mode);await FreezeResult(f);
            var handler=LocalDungeonSpecialRewardsModule.Routes(LocalDungeonSettlementModule.Routes([]))
                .Single(route=>route.Key.Opcode==71).Value;
            var frames=new List<WirePacket>();
            var context=new RouteContext(f.Owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask);
            for(int attempt=0;attempt<2;attempt++)
            {
                frames.Clear();long revision=f.Account.Selected!.Revision;
                await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,71,77,false,[0,0],[]),context,f.Token);
                Check.Equal((byte)1,LocalOculusRewardEntitlements.Used((await Capture(f)).Assets,f.Clock));
                var counts=Only(frames,0,1734).Body;
                foreach(uint dungeon in new uint[]{100000007,400000389,100002669})
                {
                    int row=Enumerable.Range(0,counts[0]).Single(i=>BinaryPrimitives.ReadUInt32LittleEndian(counts.AsSpan(1+i*5))==dungeon);
                    Check.Equal((byte)0,counts[5+row*5]);
                }
                var messages=frames.Where(frame=>frame.Class==0&&frame.Opcode==12).ToArray();
                Check.Equal(attempt==0?1:0,messages.Length);
                if(attempt==0)
                {
                    var reader=new PacketReader(messages[0].Body);Check.Equal((byte)0,reader.U8());Check.Equal((ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());
                    string expected=mode switch {0=>"复活圣殿地下城奖励还剩0次。",2=>"复活圣殿（引导）地下城奖励还剩0次。",_=>"复活圣殿（单人）地下城奖励还剩0次。"};
                    Check.Equal(expected,System.Text.Encoding.GetEncoding(936).GetString(reader.Block(200)));Check.Equal(0U,reader.U32());reader.End();
                }
                else Check.Equal(revision,f.Account.Selected.Revision);
            }
        }
    }
    private static uint Dungeon(ushort mode)=>mode switch {0=>100000007,2=>400000389,6=>100002669,_=>0};
    private static LocalDungeonState Run(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalDungeonState>()!;
    private static LocalDungeonSettlementState? State(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalDungeonSettlementState>();
    internal static void BindSoloRewards(OculusPartyTests.Fixture f)=>Configure(f,false);
    private static TrackingRewards Configure(OculusPartyTests.Fixture f,bool allowOneMemberNormal=true)
    {
        // A one-member normal mode is an explicit synthetic admission vector.
        // The two-room combat path does not assert native four-floor allocation.
        if(allowOneMemberNormal)
            f.Catalog.Modes=f.Catalog.Modes.Select(mode=>mode with {Rules=mode.Rules with {MinimumMembers=1}}).ToImmutableArray();
        string special="[dungeon special reward add]\n"+string.Concat(f.Catalog.Modes.Select(mode=>$"[dungeon]\n{mode.Dungeon.Id} 0 1 1\n"
            +"100 0 4 1 0 1 101 0 4 1 0 1 102 4 4 100 0 1\n[/dungeon]\n"))
            +"[/dungeon special reward add]\n[dungeon special reward count share]\n400000389 100000007 100002669 100000007\n[/dungeon special reward count share]\n"
            +"[double reward dungeon list]\n100000007 400000389 100002669\n[/double reward dungeon list]\n";
        var rewards=new TrackingRewards(LocalOculusRewardCatalog.Parse(special,f.Catalog.Modes.Select(mode=>mode.Dungeon),Source));
        f.Rewards=rewards;return rewards;
    }
    private static LocalOculusRewardCatalog.Source Source(uint id)=>id switch
    {
        100 or 101 or 102=>new(false,$"stackable/settlement-{id}.stk","[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 "
            +(id==100?"500 1 3":id==101?"501 1 5":"500 1 99")+"\n[/etc]\n[/booster info]\n",Hash),
        500 or 501=>new(false,$"stackable/material-{id}.stk","[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[material]` 0\n",Hash),
        _=>throw new InvalidDataException("Unexpected synthetic settlement template")
    };
    private sealed class TrackingRewards(ILocalOculusRewardCatalog actual):ILocalOculusRewardCatalog
    {
        public int Calls;public ImmutableArray<LocalOculusRewardPrepared> Prepared=>actual.Prepared;
        public LocalOculusRewardPrepared? Get(uint dungeon)=>actual.Get(dungeon);
        public LocalOculusRewardPlan Plan(LocalDungeonDefinition definition,LocalOculusRewardPoolKey pool,Func<uint,uint> random,DateTimeOffset now)
        {
            Calls++;Check.Equal(new LocalOculusRewardPoolKey(0,4),pool);
            var draws=new Queue<(uint Upper,uint Value)>(new (uint,uint)[]{(2,0),(1,0),(2,1),(1,0)});
            var plan=actual.Plan(definition,pool,upper=>{Check.True(draws.Count>0);var draw=draws.Dequeue();Check.Equal(draw.Upper,upper);return draw.Value;},now);
            Check.Equal(0,draws.Count);return plan;
        }
    }
    private static async Task Ready(OculusPartyTests.Fixture f,ushort mode=2)
    {
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        Check.Equal(LocalOculusStatus.StartArmed,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(Dungeon(mode)),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(Dungeon(mode),true,0){Difficulty=4},f.Token)).Outcome!).Result);
        await Load(f);
    }
    private static async Task Load(OculusPartyTests.Fixture f)
        =>Check.Equal(LocalDungeonStatus.Loaded,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token)).Outcome!).Result);
    private static ushort Actor(LocalDungeonState run)=>LocalDungeonNavigation.ActorBase(run);
    private static byte[] DeathBody(ushort actor,ushort owner)
    {var body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=1;return body;}
    private static async Task Kill(OculusPartyTests.Fixture f)
    {
        ushort actor=Actor(Run(f));var result=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(new LocalDungeonDeathCommand(actor,
            f.Account.Selected!.Id,DeathBody(actor,f.Account.Selected.Id).ToImmutableArray()),f.Token)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,result.Result);Check.True(result.Apply);
    }
    private static byte[] BossBody(LocalDungeonState run,ushort owner,byte opaque=0)
    {var body=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(body,owner);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),Actor(run));body[38]=opaque;return body;}
    private static LocalDungeonBossConfirmationCommand Boss(OculusPartyTests.Fixture f,byte opaque=0)
        =>new(Actor(Run(f)),f.Account.Selected!.Id,BossBody(Run(f),f.Account.Selected.Id,opaque).ToImmutableArray());
    private static byte[] PlayBody(byte opaque=0)
    {var body=new byte[53];body[10]=23;body[^1]=opaque;return body;}
    private static LocalDungeonPlayResultCommand Play(byte opaque=0)=>new(23,PlayBody(opaque).ToImmutableArray());
    private static LocalDungeonFreeCardCommand Free(bool automatic=false)=>new(0,automatic,automatic?[0]:[0,0]);
    private static async Task<LocalDungeonSettlementOutcome> Send(OculusPartyTests.Fixture f,SessionCommand command)
        =>(LocalDungeonSettlementOutcome)(await f.Owner.SubmitAsync(command,f.Token)).Outcome!;
    private static async Task Clear(OculusPartyTests.Fixture f,ushort mode=2)
    {
        await Ready(f,mode);await Kill(f);Check.True(!Run(f).DungeonCleared);
        Check.Equal(LocalDungeonStatus.RoomStarted,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonMoveCommand(1,0),f.Token)).Outcome!).Result);
        await Load(f);await Kill(f);Check.True(Run(f).DungeonCleared);Check.Equal(LocalOculusPhase.Cleared,f.Party.Phase);
    }
    private static async Task<LocalOculusClearRewardPlan> FreezeResult(OculusPartyTests.Fixture f)
    {
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Send(f,Boss(f))).Result);
        Check.Equal(LocalDungeonSettlementStatus.MovieCompleted,(await Send(f,new LocalOculusMovieCompletedCommand())).Result);
        var result=await Send(f,Play());Check.Equal(LocalDungeonSettlementStatus.Completed,result.Result);
        Check.True(State(f)?.EmptyCardRevealed==false);return result.Receipt!.OculusReward!;
    }
    private static async Task Layout(OculusPartyTests.Fixture f)
    {
        Check.Equal(LocalDungeonSettlementStatus.Scroll,(await Send(f,new LocalDungeonCardScrollCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Send(f,new LocalDungeonCardLayoutCommand())).Result);
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Cold(OculusPartyTests.Fixture f)
    {
        var store=await f.ColdMySqlStoreAsync();var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        return(account,await store.ReadAssetsAsync(account,f.Token));
    }
    private sealed record Prior(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run,
        LocalDungeonSettlementState? State,string Database);
    private static async Task<Prior> Capture(OculusPartyTests.Fixture f)
        =>new(f.Account,(await Cold(f)).Assets,Run(f),State(f),await f.ReadMySqlImageAsync());
    private static async Task Unchanged(OculusPartyTests.Fixture f,Prior prior,bool settlement=true)
    {
        Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,f.Account));Check.Equal(prior.Run,Run(f));
        if(settlement)Check.Equal(prior.State,State(f));
        Check.Equal(prior.Database,await f.ReadMySqlImageAsync());var cold=await Cold(f);
        Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,cold.Account));Check.True(LocalItemRules.SameAssets(prior.Assets,cold.Assets));
        Check.Equal(prior.Assets.Revision,cold.Assets.Revision);
    }
    private static void GrantFacts(LocalAssetsSnapshot assets,LocalDungeonState run,LocalOculusClearRewardPlan plan)
    {
        Check.Equal((byte)1,plan.Ordinal);Check.Equal((byte)2,plan.Reward!.RoundCount);
        Check.True(plan.Reward.Rounds.Select(round=>round.Container).SequenceEqual(new uint[]{100,101}));
        Check.True(plan.Reward.Items.Select(item=>item.Count).SequenceEqual(new uint[]{3,5}));
        Check.True(LocalOculusRewardEntitlements.HasClaim(assets,run,plan));
        var free=assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(run)];var counter=assets.Receipts[LocalOculusRewardEntitlements.Key(plan.Week,1)];
        Check.True(LocalItemRules.SameReceipt(free with {Key=counter.Key},counter));Check.True(free.Revision>assets.Receipts[LocalDungeonSettlementRules.ResultKey(run)].Revision);
        Check.Equal(2,free.Grants.Length);Check.True(free.Grants.All(grant=>grant.InstanceId!=Guid.Empty&&grant.Location==0));
        Check.Equal(3L,free.Grants.Where(grant=>grant.TemplateId==500).Sum(grant=>(long)grant.Granted));
        Check.Equal(5L,free.Grants.Where(grant=>grant.TemplateId==501).Sum(grant=>(long)grant.Granted));
        Check.Equal(2,free.Grants.Select(grant=>grant.InstanceId).Distinct().Count());
        Check.Equal(0L,assets.Gold);Check.Equal(0L,assets.Coin);
    }
    private static async Task Success()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        var rewards=Configure(f);await f.EnterOwner();await Clear(f);
        var cleared=await Capture(f);
        Check.Equal(LocalRevivalStatus.Ignored,((LocalRevivalOutcome)(await f.Owner.SubmitAsync(new LocalPlayerDeathCommand(0,0,0),f.Token)).Outcome!).Result);
        await Unchanged(f,cleared);
        var before=await Capture(f);Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,Play())).Result);await Unchanged(f,before);
        var plan=await FreezeResult(f);Check.Equal(1,rewards.Calls);Check.Equal((byte)0,LocalOculusRewardEntitlements.Used((await Cold(f)).Assets,f.Clock));
        var frozen=await Capture(f);Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Send(f,Boss(f))).Result);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Send(f,Play())).Result);await Unchanged(f,frozen);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,Play(1))).Result);await Unchanged(f,frozen);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,Free(true))).Result);await Unchanged(f,frozen);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,new LocalDungeonFreeCardCommand(0,false,[0,1]))).Result);await Unchanged(f,frozen);
        var beforeClaim=await Capture(f);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,new LocalDungeonFreeCardCommand(1))).Result);await Unchanged(f,beforeClaim);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);var granted=await Capture(f);
        Check.True(!State(f)!.LayoutSent); // Native Oculus manual path skips C70.
        GrantFacts(granted.Assets,Run(f),plan);Check.Equal(beforeClaim.Assets.Revision+1,granted.Assets.Revision);
        Check.Equal((byte)1,LocalOculusRewardEntitlements.Used(granted.Assets,f.Clock));Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free(true))).Result);Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Send(f,Play())).Result);
        await Unchanged(f,granted);Check.Equal(1,rewards.Calls);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,new LocalDungeonPaidCardCommand(0,[1,0]))).Result);
        await Unchanged(f,granted);Check.True(State(f)!.EmptyCardRevealed&&!State(f)!.PaidCardRevealed);
        Check.Equal((uint)8,LocalItemRules.All(granted.Assets).Aggregate(0U,(total,item)=>total+item.Count));
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Send(f,new LocalDungeonSettlementExitCommand(1,2,[1,2,1]))).Result);
        Check.Equal(LocalDungeonState.Empty,Run(f));Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()!.Current(f.Account));
        var returned=await Capture(f);
        Check.Equal(LocalRevivalStatus.Ignored,((LocalRevivalOutcome)(await f.Owner.SubmitAsync(new LocalPlayerDeathCommand(0,0,0),f.Token)).Outcome!).Result);
        await Unchanged(f,returned);
        Check.True(((LocalTownRecoveryOutcome)(await f.Owner.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),f.Token)).Outcome!).Restored);
        var recruit=(LocalEntryOutcome)(await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,1,990,328,5,81,2),f.Token)).Outcome!;
        Check.Equal(LocalEntryStatus.OculusAreaChanged,recruit.Status);await Unchanged(f,returned);
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusCreateCommand(6,8,[66],7,true),f.Token)).Outcome!).Result);
        Check.Equal(returned.Database,await f.ReadMySqlImageAsync());
    }
    internal static async Task ClaimAndReturnFromLayout(OculusPartyTests.Fixture f)
    {
        var plan=await FreezeResult(f);var run=Run(f);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);
        var granted=await Capture(f);GrantFacts(granted.Assets,run,plan);
        Check.Equal((byte)1,LocalOculusRewardEntitlements.Used(granted.Assets,f.Clock));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free(true))).Result);
        await Unchanged(f,granted);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Send(f,new LocalDungeonSettlementExitCommand(1,2,[1,2,1]))).Result);
        Check.Equal(LocalDungeonState.Empty,Run(f));
        Check.True(((LocalTownRecoveryOutcome)(await f.Owner.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),f.Token)).Outcome!).Restored);
        var cold=await Cold(f);
        Check.True(LocalOculusRewardEntitlements.HasClaim(cold.Assets,run,plan));
        Check.Equal((ushort)30,cold.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal((byte)1,LocalOculusEntryRules.Read(cold.Assets,f.Clock).DailyUsed);
    }
    private static async Task Reconnect(OculusPartyTests.Fixture f)
    {var old=f.Owner;await old.DisposeAsync();await f.EntryStore.ReleaseOwnerAsync(old.Id,f.Token);await f.EnterOwner();}
    private static async Task Periods()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        var rewards=Configure(f);await f.EnterOwner();await Clear(f);var first=await FreezeResult(f);await Layout(f);await Send(f,Free());
        f.Clock=f.Clock.AddDays(1);await Reconnect(f);await Clear(f,6);var empty=await FreezeResult(f);
        Check.Equal((byte)0,empty.Ordinal);Check.True(empty.Reward is null);Check.Equal(first.Week,empty.Week);Check.Equal(1,rewards.Calls);
        var prior=await Capture(f);f.Clock=new(2026,10,22,6,0,0,TimeSpan.FromHours(8));
        Check.Equal((byte)0,LocalOculusRewardEntitlements.Used(prior.Assets,f.Clock));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);await Unchanged(f,prior,settlement:false);
        Check.True(State(f)!.EmptyCardRevealed);
        Check.True(!LocalOculusRewardEntitlements.HasClaim(prior.Assets,Run(f),empty));
        Check.True(ReferenceEquals(prior.Assets,LocalOculusRewardEntitlements.Claim(f.Account,prior.Assets,Run(f),empty)));
        await Reconnect(f);await Clear(f,0);var future=await FreezeResult(f);Check.Equal(20261022L,future.Week);Check.Equal((byte)1,future.Ordinal);
        await Layout(f);f.Clock=f.Clock.AddDays(-7);Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);
        var cold=await Cold(f);GrantFacts(cold.Assets,Run(f),future);Check.Equal((byte)1,LocalOculusRewardEntitlements.Used(cold.Assets,f.Clock));
        Check.Equal(2,rewards.Calls);Check.Equal(2,cold.Assets.Receipts.Keys.Count(key=>key.StartsWith("oculus-reward:week:",StringComparison.Ordinal)));
    }
    private static async Task Tampering()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);await f.EnterOwner();await Clear(f);var before=await Cold(f);var run=Run(f);
        string death=LocalDungeonCombatRules.DeathKey(run,run.Room!,Actor(run));
        await SaveReceipts(f,before.Assets.Receipts.Remove(death));string damaged=await f.ReadMySqlImageAsync();
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,Boss(f))).Result);Check.Equal(damaged,await f.ReadMySqlImageAsync());
        await SaveReceipts(f,before.Assets.Receipts);var plan=await FreezeResult(f);await Layout(f);await Send(f,Free());var good=(await Cold(f)).Assets;
        string free=LocalDungeonSettlementRules.FreeCardKey(run),counter=LocalOculusRewardEntitlements.Key(plan.Week,1),result=LocalDungeonSettlementRules.ResultKey(run),entry=LocalDungeonSettlementRules.EntryKey(run);
        var receipts=good.Receipts;
        void Reject(ImmutableDictionary<string,LocalRewardReceipt> changed)=>Check.Throws<InvalidDataException>(()=>LocalOculusRewardEntitlements.Used(good with {Receipts=changed},f.Clock));
        Reject(receipts.Remove(counter));Reject(receipts.Remove(free));Reject(receipts.Remove(result));
        Reject(receipts.SetItem(result,receipts[result] with {Result="null"}));Reject(receipts.SetItem(result,null!));
        Reject(receipts.SetItem(free,receipts[free] with {Input=null!}));Reject(receipts.SetItem(counter,receipts[counter] with {Grants=default}));
        Reject(receipts.SetItem(entry,receipts[entry] with {Revision=receipts[LocalOculusEntryRules.RunKey(run.RunId)].Revision}));
        var altered=receipts[counter] with {Grants=receipts[counter].Grants.SetItem(0,receipts[counter].Grants[0] with {Granted=999})};
        Reject(receipts.SetItem(counter,altered).SetItem(free,altered with {Key=free}));
        altered=receipts[counter] with {Grants=receipts[counter].Grants.SetItem(0,receipts[counter].Grants[0] with {InstanceId=Guid.Empty})};
        Reject(receipts.SetItem(counter,altered).SetItem(free,altered with {Key=free}));
        var round=plan.Reward!.Rounds[0];var item=round.Items[0] with {Attributes=null!};
        Check.Throws<InvalidDataException>(()=>LocalOculusRewardEntitlements.Validate(plan with {Reward=plan.Reward with
            {Rounds=plan.Reward.Rounds.SetItem(0,round with {Items=round.Items.SetItem(0,item)})}}));
        Check.Throws<InvalidDataException>(()=>LocalOculusRewardEntitlements.HasClaim(good,run with {RunId=Guid.NewGuid()},plan));
        Check.Throws<InvalidDataException>(()=>LocalOculusRewardEntitlements.HasClaim(good,run with {Owner=Guid.NewGuid()},plan));
        var ordinary=run with {RunId=Guid.NewGuid()};string ordinaryResult=LocalDungeonSettlementRules.ResultKey(ordinary);
        var ordinaryInput=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipts[result].Input)! with {Version=LocalDungeonSettlementRules.Version,RunId=ordinary.RunId,Dungeon=100000002,Oculus=null};
        var ordinaryCard=new LocalDungeonCardRewardPlan("synthetic-old-gold",Hash,7);
        var oldResult=new LocalRewardReceipt(ordinaryResult,JsonSerializer.Serialize(ordinaryInput),JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(0,23,[0,0,0,0],FreeCardReward:ordinaryCard)),1);
        var oldFree=LocalDungeonSettlementRules.FreeCardReceipt(ordinary,ordinaryCard) with {Revision=2};
        var mixed=good with {Receipts=receipts.Add(ordinaryResult,oldResult).Add(oldFree.Key,oldFree)};
        Check.Equal((byte)1,LocalOculusRewardEntitlements.Used(mixed,f.Clock));
        var replacement=await f.ColdMySqlStoreAsync();
        using(var takeover=await replacement.PrepareLoginAsync(Guid.NewGuid(),f.Token))takeover.Commit();
        string replaced=await f.ReadMySqlImageAsync();Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Send(f,Free())).Result);Check.Equal(replaced,await f.ReadMySqlImageAsync());
    }

    private static SessionCommand Request(OculusPartyTests.Fixture f,string stage)=>stage switch
    {"entry"=>Boss(f),"result"=>Play(),_=>Free()};
    private static async Task Rollback()
    {
        foreach(string stage in new[]{"entry","result","claim"})foreach(string fault in new[]{"prepare","commit"})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
            var rewards=Configure(f);var faults=fault=="commit"?new FaultStore(f.AssetsStore):null;
            if(faults is not null)f.SettlementStore=faults;
            await f.EnterOwner();await Clear(f);
            if(stage!="entry")Check.Equal(LocalDungeonSettlementStatus.Entered,(await Send(f,Boss(f))).Result);
            if(stage!="entry")Check.Equal(LocalDungeonSettlementStatus.MovieCompleted,(await Send(f,new LocalOculusMovieCompletedCommand())).Result);
            if(stage=="claim"){Check.Equal(LocalDungeonSettlementStatus.Completed,(await Send(f,Play())).Result);await Layout(f);}
            if(fault=="prepare")await f.ExecuteMySqlAsync("""
                CREATE TRIGGER reject_oculus_settlement BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic settlement rollback'
                """);
            var prior=await Capture(f);
            if(faults is not null)faults.Next=Fault.KnownRollback;
            try
            {
                Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Send(f,Request(f,stage))).Result);await Unchanged(f,prior);
                Check.True(f.Owner.Snapshot.Active);Check.True(f.Owner.UncertainCommit is null);
                if(faults is not null)
                {
                    Check.Equal(1,faults.Calls);Check.Equal(1,faults.Disposals);Check.Equal(1,faults.KnownRollbacks);
                }
                if(stage=="result")
                {Check.Equal(1,rewards.Calls);Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Send(f,Boss(f))).Result);Check.Equal(1,rewards.Calls);}
            }
            finally
            {
                if(fault=="prepare")await f.ExecuteMySqlAsync("DROP TRIGGER reject_oculus_settlement");
            }
            var retried=await Send(f,Request(f,stage));Check.Equal(stage=="entry"?LocalDungeonSettlementStatus.Entered:stage=="result"?LocalDungeonSettlementStatus.Completed:LocalDungeonSettlementStatus.FreeCard,retried.Result);
            Check.Equal(stage=="entry"?0:1,rewards.Calls);
            if(stage=="claim")GrantFacts((await Cold(f)).Assets,Run(f),retried.Receipt!.OculusReward!);
        }
    }
    private enum Fault { None,Before,After,KnownRollback }
    private sealed class FaultStore(ILocalAssetsStore actual):ILocalAssetsStore
    {
        public Fault Next;public int Calls,Disposals,KnownRollbacks;public IOException Cause {get;}=new("Synthetic uncertain Oculus reward COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);
            var fault=Next;Next=Fault.None;
            return fault==Fault.None?write:new Write(this,write,fault);
        }
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault):IPreparedLocalAssetsWrite
        {
            private bool _disposed;public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit()
            {
                owner.Calls++;
                if(fault==Fault.Before)throw owner.Cause;
                if(fault==Fault.KnownRollback)
                {
                    Dispose();owner.KnownRollbacks++;
                    throw new LocalEntryPersistenceException("AssetsCommit",new IOException("Synthetic after known MySQL rollback"));
                }
                actual.Commit();
                if(fault==Fault.After)throw owner.Cause;
            }
            public void Dispose(){if(_disposed)return;_disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(string stage in new[]{"result","claim"})foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
            var rewards=Configure(f);var faults=new FaultStore(f.AssetsStore);f.SettlementStore=faults;await f.EnterOwner();await Clear(f);
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Send(f,Boss(f))).Result);
            Check.Equal(LocalDungeonSettlementStatus.MovieCompleted,(await Send(f,new LocalOculusMovieCompletedCommand())).Result);
            if(stage=="claim"){await Send(f,Play());await Layout(f);}
            var prior=await Capture(f);faults.Calls=0;faults.Disposals=0;faults.Next=fault;Exception? observed=null;
            try{await Send(f,Request(f,stage));}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(observed,faults.Cause));await f.Owner.Completion.WaitAsync(f.Token);
            Check.True(!f.Owner.Snapshot.Active);Check.True(ReferenceEquals(observed,f.Owner.UncertainCommit!.Cause));Check.Equal(1,faults.Calls);Check.Equal(1,faults.Disposals);
            Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,f.Account));Check.Equal(prior.Run,Run(f));Check.Equal(prior.State,State(f));
            var cold=await Cold(f);bool committed=fault==Fault.After;Check.Equal(prior.Assets.Revision+(committed?1:0),cold.Assets.Revision);
            string resultKey=LocalDungeonSettlementRules.ResultKey(prior.Run),freeKey=LocalDungeonSettlementRules.FreeCardKey(prior.Run);
            Check.Equal(stage=="claim"||committed,cold.Assets.Receipts.ContainsKey(resultKey));Check.Equal(stage=="claim"&&committed,cold.Assets.Receipts.ContainsKey(freeKey));
            Check.Equal(stage=="claim"&&committed?(byte)1:(byte)0,LocalOculusRewardEntitlements.Used(cold.Assets,f.Clock));
            if(stage=="claim"&&committed)GrantFacts(cold.Assets,prior.Run,JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(cold.Assets.Receipts[resultKey].Result)!.OculusReward!);
            else Check.True(LocalItemRules.All(cold.Assets).IsEmpty);
            if(!committed)Check.Equal(prior.Database,await f.ReadMySqlImageAsync());Check.Equal(1,rewards.Calls);
        }
    }
    internal sealed class Client(Socket socket)
    {
        private ushort _sequence=4; // EnterTcp uses the first three request numbers.
        public async Task<List<WirePacket>> Request(ushort opcode,byte[] body)
        {
            ushort sequence=_sequence;_sequence+=2;await LocalEntryTests.Send(socket,opcode,body,sequence);
            ushort barrier=checked((ushort)(sequence+1));await LocalEntryTests.Send(socket,63,[],barrier);var frames=new List<WirePacket>();
            while(true)
            {
                var packet=await LocalEntryTests.Read(socket);
                if(packet.Class==1&&packet.Opcode==63&&packet.Sequence==barrier)
                {Check.Bytes([1],packet.Body);await LocalEntryTests.ReadExpected(socket,0,53,barrier);return frames;}
                Check.Equal(sequence,packet.Sequence);frames.Add(packet);Check.True(frames.Count<128);
            }
        }
    }
    private static WirePacket Only(List<WirePacket> frames,byte kind,ushort opcode)=>frames.Single(frame=>frame.Class==kind&&frame.Opcode==opcode);
    private static async Task Native(byte option,bool spent=false,ushort mode=2)
    {
        await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        var rewards=Configure(f);
        if(spent)
        {
            // Spend the real shared allowance through its normal transaction,
            // then log in on the next day; never fabricate a counter mirror.
            await f.EnterOwner();await Clear(f);var initial=await FreezeResult(f);
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,Free())).Result);
            GrantFacts((await Capture(f)).Assets,Run(f),initial);
            var old=f.Owner;await old.DisposeAsync();await f.EntryStore.ReleaseOwnerAsync(old.Id,f.Token);
            f.Clock=f.Clock.AddDays(1);
        }
        var socket=await f.Open();await f.EnterTcp(socket);var client=new Client(socket);
        var create=Convert.FromHexString("08000300000041424301000000000500000006020007");
        BinaryPrimitives.WriteUInt16LittleEndian(create.AsSpan(create.Length-3),mode);await client.Request(12,create);
        await client.Request(36,Convert.FromHexString("5100000002BC020401055100000001000000000000"));await client.Request(1736,[]);
        var select=Convert.FromHexString("8585D7170000");BinaryPrimitives.WriteUInt32LittleEndian(select,Dungeon(mode));
        var enter=Convert.FromHexString("8585D7170400000000FFFF0000000000000000000000000000");BinaryPrimitives.WriteUInt32LittleEndian(enter,Dungeon(mode));
        await client.Request(15,select);await client.Request(16,enter);
        await client.Request(37,new byte[8]);await client.Request(39,DeathBody(Actor(Run(f)),f.Account.Selected!.Id));
        var move=new byte[64];move[0]=1;await client.Request(45,move);await client.Request(37,new byte[8]);
        await client.Request(39,DeathBody(Actor(Run(f)),f.Account.Selected!.Id));Check.True(Run(f).DungeonCleared);
        var entered=await client.Request(117,BossBody(Run(f),f.Account.Selected!.Id));
        Check.True(entered.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,1771),(0,115)}));
        var movie=await client.Request(1645,[1]);Check.Bytes([0],Only(movie,0,31).Body);Check.Equal(1,movie.Count);
        Check.Equal(0,(await client.Request(1645,[1])).Count);
        var result=await client.Request(46,PlayBody());Check.True(result.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,34),(0,37),(0,35),(0,36)}));
        var reward=Only(result,0,35).Body;Check.Equal(spent?269:277,reward.Length);Check.Equal(spent?(byte)1:(byte)2,reward[159]);
        if(spent)Check.Bytes(new byte[8],reward.AsSpan(160,8).ToArray());
        if(!spent)
        {
            Check.Equal(500U,BinaryPrimitives.ReadUInt32LittleEndian(reward.AsSpan(160)));Check.Equal(3U,BinaryPrimitives.ReadUInt32LittleEndian(reward.AsSpan(164)));
            Check.Equal(501U,BinaryPrimitives.ReadUInt32LittleEndian(reward.AsSpan(168)));Check.Equal(5U,BinaryPrimitives.ReadUInt32LittleEndian(reward.AsSpan(172)));
        }
        // The native [result board]0 state10 free-card input has no C70 guard.
        // Send the actual manual body immediately after N35; do not synthesize
        // the ordinary scroll/layout sequence to make this test pass.
        var beforeClaim=spent?await Capture(f):null;
        var claim=await client.Request(71,[0,0]);
        Check.True(claim.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(spent
            ?new (byte,ushort)[]{(1,71),(0,1771)}:new (byte,ushort)[]{(1,71),(0,14),(0,13),(0,1771)}));
        Check.Bytes(NativeExitBody(f),Only(claim,0,1771).Body);
        Check.Equal(LocalOculusPhase.Cleared,f.Party.Phase);
        // Empty rewards still acknowledge free ownership, which the native
        // card window remaps to its chosen slot before restoring the town exit.
        Check.Bytes(Convert.FromHexString("0100FF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000"),claim[0].Body);
        if(spent)await Unchanged(f,beforeClaim!,settlement:false);
        else
        {
            var bag=Only(claim,0,14).Body;Check.Equal(462,bag.Length);
            Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1)));Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(9)));
            Check.Equal(500U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(158)));Check.Equal(3U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(162)));
            Check.Equal(501U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(311)));Check.Equal(5U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(315)));
        }
        var cold=await Cold(f);var plan=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(cold.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(Run(f))].Result)!.OculusReward!;
        void RewardFacts(LocalAssetsSnapshot assets,LocalDungeonState run)
        {
            if(!spent){GrantFacts(assets,run,plan);return;}
            Check.Equal((byte)0,plan.Ordinal);Check.True(plan.Reward is null);
            Check.Equal((byte)1,LocalOculusRewardEntitlements.Used(assets,f.Clock));
            Check.True(!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(run)));
            Check.Equal(1,assets.Receipts.Keys.Count(key=>key.StartsWith("oculus-reward:week:",StringComparison.Ordinal)));
            Check.Equal(3L,LocalItemRules.All(assets).Where(item=>item.Template.TemplateId==500).Sum(item=>(long)item.Count));
            Check.Equal(5L,LocalItemRules.All(assets).Where(item=>item.Template.TemplateId==501).Sum(item=>(long)item.Count));
        }
        RewardFacts(cold.Assets,Run(f));var prior=await Capture(f);await client.Request(71,[0]);await Unchanged(f,prior);
        Check.Equal(0,(await client.Request(46,PlayBody())).Count);Check.Equal(1,rewards.Calls);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        Check.True(!State(f)!.LayoutSent);
        Check.Bytes([1,2,option],Only(await client.Request(72,[2,option,1]),1,72).Body);await Unchanged(f,prior);
        var exit=await client.Request(72,[1,option,1]);
        Check.True(exit.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,72),(0,23),(0,24)}));
        Check.Bytes([1,1,option],exit[0].Body);Check.Equal(LocalDungeonState.Empty,Run(f));
        Check.Equal((byte?)option,State(f)!.ExitOption);Check.Equal(option==2,f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)==true);
        var returned=await Capture(f);Check.Equal(0,(await client.Request(72,[1,3,1])).Count);await Unchanged(f,returned);
        RewardFacts((await Cold(f)).Assets,prior.Run);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        if(option==2)
        {
            var restored=await client.Request(35,LocalEntryTests.Position(990,328));
            Check.True(restored.Any(frame=>frame.Opcode==120));
            Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
            RewardFacts((await Cold(f)).Assets,prior.Run);Check.Equal(1,rewards.Calls);
        }
    }

    internal static async Task SaveReceipts(OculusPartyTests.Fixture f,ImmutableDictionary<string,LocalRewardReceipt> receipts)
    {
        await using var db=await f.OpenMySqlAsync();
        await using var transaction=await db.BeginTransactionAsync(f.Token);
        using var command=db.CreateCommand();command.Transaction=transaction;
        // Replace this isolated fixture's complete history, including appended chunks.
        command.CommandText="DELETE FROM local_character_receipt_appends WHERE character_id=1";
        await command.ExecuteNonQueryAsync(f.Token);
        command.CommandText="UPDATE local_character_receipts SET receipts_json=@json WHERE character_id=1";
        command.Parameters.AddWithValue("@json",JsonSerializer.SerializeToUtf8Bytes(receipts));
        Check.Equal(1,await command.ExecuteNonQueryAsync(f.Token));
        await transaction.CommitAsync(f.Token);
    }
}
