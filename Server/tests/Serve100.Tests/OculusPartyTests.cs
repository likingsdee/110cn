using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class OculusPartyTests
{
    private static readonly DateTimeOffset Now=new(2026,10,18,12,0,0,TimeSpan.FromHours(8));
    private static readonly byte[] NormalCreate=Convert.FromHexString("08000300000041424304000000000500000006000007");
    private static readonly byte[] GuideCreate=Convert.FromHexString("08000300000041424301000000000500000006020007");
    private static readonly byte[] SoloCreate=Convert.FromHexString("08000300000041424301000000000500000006060007");
    // Synthetic independent paired47-byte self branch: UID1, party indexes1/2,
    // N1/N2 identity0/0 and the currently supported fixed localized title style0.
    private static readonly byte[] NormalParty=Convert.FromHexString("01000F2701000000000000000000000000040000000005000000060000010001000000000000000000000000000000");
    private static readonly byte[] GuideParty=Convert.FromHexString("01000F2702000000000000000000000000010000000005000000060200010001000000000000000000000000000000");
    private static readonly byte[] Wait=Convert.FromHexString("5100000002BC020401055100000001000000000000");
    private static readonly byte[] Recruit=Convert.FromHexString("5100000001DE034801055100000002000000000000");

    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield break;}
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Ordinary party native TCP preset create replay reject leave and reselection keep the connection and MySQL intact",OrdinaryPartyTcp);
        yield return("Ordinary party native TCP updates settings and preserves custom title and advisory dungeon without granting entry",OrdinaryPartySettingsTcp);
        yield return("Party leave Oculus native TCP retires waiting membership replays recreates and refuses armed challenges",LeaveTcp);
        yield return("Oculus party actual one-member normal rejection and guide arm replays preserve independent MySQL",OwnerLifecycle);
        yield return("Oculus party rejects unsupported options other channels and insufficient fatigue without durable writes",OwnerRefusals);
        yield return("Oculus real TCP create N9 wait normal refusal guide arm repeated animation fail and reselection",NativeTcpLoop);
        yield return("Oculus native TCP fatigue refusal reports its reason and preserves entry assets across retries",NativeFatigueRefusal);
        yield return("Oculus real TCP single mode6 accepts one-slot creation and N9 then arms without admitting or charging",NativeSoloCreate);
        yield return("Oculus native party profile real TCP uses complete N9 and native town removals across replay cancel and reselection",NativePartyProfileTcp);
        yield return("Oculus real TCP lease loss closes the old owner without a late ACK or durable mutation",LeaseLoss);
        yield return("Oculus real TCP native C15 C16 commits one admission and replays only its entry ACK",NativeEntryTcp);
        yield return("Oculus real TCP first120 and143 restore completed quests skills bags and native profile once",CharacterBootstrap);
        yield return("Oculus completed native31 single120 projects the complete profile and reaches the recruiting lobby",NativeCompletedBootstrap);
        yield return("Oculus completed native31 queued zero35 retains the recruiting point and durable town across synchronization retries",NativeCompletedQueuedArrival);
    }

    private static LocalOculusCreateCommand Create(ushort mode=2)
        =>new(mode,8,[65,66,67],7,true);

    private static async Task OwnerLifecycle()
    {
        await using var f=await Fixture.Create(mySql:true);var owner=await f.EnterOwner();
        string baseline=await f.ReadMySqlImageAsync();var original=f.Account.Selected!;
        var created=await Party(owner,Create(0),LocalOculusStatus.Created);
        Check.Equal((ushort)1,created.Party!.PartyIndex);Check.Equal(1,created.Party.Members.Length);
        Check.Equal(original.Id,created.Party.Members[0]);Check.Equal(LocalOculusPhase.Recruiting,created.Party.Phase);
        var replay=await Party(owner,Create(0),LocalOculusStatus.CreateReplay);
        Check.Equal(created.Party.PartyId,replay.Party!.PartyId);
        await Party(owner,Create(2),LocalOculusStatus.Rejected);
        await Party(owner,new LocalOculusStartCommand(),LocalOculusStatus.Rejected);
        await Entry(owner,new LocalTownChangeCommand(81,2,700,260,5,81,1),LocalEntryStatus.OculusAreaChanged);
        await Party(owner,new LocalOculusStartCommand(),LocalOculusStatus.Rejected);
        Check.Equal(1,f.Party.Members.Length);Check.Equal(LocalOculusPhase.Recruiting,f.Party.Phase);
        await Entry(owner,new LocalTownChangeCommand(81,1,990,328,5,81,2),LocalEntryStatus.OculusAreaChanged);
        await Party(owner,new LocalOculusFailCommand(),LocalOculusStatus.Failed);
        await Party(owner,new LocalOculusFailCommand(),LocalOculusStatus.FailReplay);
        var guide=await Party(owner,Create(2),LocalOculusStatus.Created);
        Check.Equal((ushort)2,guide.Party!.PartyIndex);Check.True(guide.Party.PartyId!=created.Party.PartyId);
        await Entry(owner,new LocalTownChangeCommand(81,2,700,260,5,81,1),LocalEntryStatus.OculusAreaChanged);
        var armed=await Party(owner,new LocalOculusStartCommand(),LocalOculusStatus.StartArmed);
        Check.Equal(LocalOculusPhase.Starting,armed.Party!.Phase);Check.True(armed.Party.ArmedAtTimestamp>0);
        var repeated=await Party(owner,new LocalOculusStartCommand(),LocalOculusStatus.StartReplay);
        Check.Equal(armed.Party.ArmedAtTimestamp,repeated.Party!.ArmedAtTimestamp);
        Check.Equal(armed.Party.PartyId,repeated.Party.PartyId);
        var wrong=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(100000007))).Outcome!;
        Check.Equal(LocalDungeonStatus.Rejected,wrong.Result);
        var selected=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(400000389))).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,selected.Result);
        Check.Equal(LocalDungeonPhase.Selecting,selected.Run.Phase);Check.Equal(armed.Party.PartyId,selected.Run.RunId);
        Check.True(selected.Run.Permissions.SequenceEqual(new uint[]{400000389}));
        var selectedAgain=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(400000389))).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,selectedAgain.Result);Check.True(!selectedAgain.Apply);
        await Party(owner,new LocalOculusStartCommand(),LocalOculusStatus.StartReplay);
        var deferred=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(400000389,true,0){Difficulty=4})).Outcome!;
        Check.Equal(LocalDungeonStatus.Rejected,deferred.Result);Check.Equal(baseline,await f.ReadMySqlImageAsync());
        await Party(owner,new LocalOculusFailCommand(),LocalOculusStatus.Failed);
        Check.Equal(0L,f.Party.ArmedAtTimestamp);
        Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await Party(owner,new LocalOculusStartCommand(),LocalOculusStatus.Rejected);
        await Entry(owner,new LocalTownChangeCommand(81,2,700,260,5,81,2),LocalEntryStatus.InvalidPhase);
        await Entry(owner,new LocalTownChangeCommand(81,1,990,328,5,81,2),LocalEntryStatus.OculusAreaChanged);
        Check.Equal(baseline,await f.ReadMySqlImageAsync());
        Check.Equal(original.Gameplay.Progression,f.Account.Selected!.Gameplay.Progression);
        Check.Equal((ushort)60,f.Account.Selected.Gameplay.Progression.Fatigue);
        Check.Equal(original.Revision,f.Account.Selected.Revision);
        await Entry(owner,new LocalReturnCommand(),LocalEntryStatus.Returned);
        await Entry(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
        await Entry(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusLoading);
        await Entry(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusReady);
        Check.Equal(2L,owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        await Party(owner,new LocalOculusStartCommand(),LocalOculusStatus.Rejected);
        await Party(owner,new LocalOculusFailCommand(),LocalOculusStatus.Rejected);
        var fresh=await Party(owner,Create(6),LocalOculusStatus.Created);
        Check.Equal((ushort)3,fresh.Party!.PartyIndex);Check.Equal(2L,fresh.Party.SelectionGeneration);
        Check.True(fresh.Party.PartyId!=guide.Party.PartyId);Check.Equal(baseline,await f.ReadMySqlImageAsync());
    }

    private static async Task OwnerRefusals()
    {
        await using(var f=await Fixture.Create(mySql:true))
        {
            var owner=await f.EnterOwner();string baseline=await f.ReadMySqlImageAsync();
            foreach(var request in new[]{Create(1),Create() with {SupportedOptions=false},Create() with {OptionsRaw=8},
                Create() with {TitleBytes=default},Create() with {TitleBytes=ImmutableArray.CreateRange(new byte[129])}})
                await Party(owner,request,LocalOculusStatus.Rejected);
            // The durable8/2 scene deliberately has a working ordinary gate3.
            // Oculus projection must intercept both commands before that owner.
            foreach(var command in new SessionCommand[]{new LocalDungeonSelectCommand(0),new LocalDungeonSelectCommand(3),
                new LocalDungeonEnterCommand(3,true,0),new LocalDungeonEnterCommand(100000007,true,0){Difficulty=4}})
            {
                var rejected=(LocalDungeonOutcome)(await owner.SubmitAsync(command)).Outcome!;
                Check.Equal(LocalDungeonStatus.Rejected,rejected.Result);
                Check.Equal(LocalDungeonPhase.Idle,rejected.Run.Phase);Check.True(rejected.Run.Permissions.IsEmpty);
                Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
                Check.Equal(baseline,await f.ReadMySqlImageAsync());
            }
            Check.True(owner.Snapshot.Get<LocalOculusState>() is null);Check.Equal(baseline,await f.ReadMySqlImageAsync());
        }
        foreach(var kind in new[]{LocalChannelKind.Town,LocalChannelKind.FreeDuel,LocalChannelKind.RankedDuel})
        {
            await using var f=await Fixture.Create(mySql:true);var owner=await f.EnterOwner(kind);
            string baseline=await f.ReadMySqlImageAsync();
            await Party(owner,Create(),LocalOculusStatus.Rejected);
            await Party(owner,new LocalOculusFailCommand(),LocalOculusStatus.Rejected);
            if(kind==LocalChannelKind.Town)
            {
                var normal=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(3))).Outcome!;
                Check.Equal(LocalDungeonStatus.SelectorOpened,normal.Result);Check.True(normal.Run.Permissions.Contains(3U));
            }
            Check.Equal(baseline,await f.ReadMySqlImageAsync());
        }
        await using(var f=await Fixture.Create(fatigue:29,mySql:true))
        {
            var owner=await f.EnterOwner();string baseline=await f.ReadMySqlImageAsync();
            await Party(owner,Create(),LocalOculusStatus.Created);
            await Entry(owner,new LocalTownChangeCommand(81,2,700,260,5,81,1),LocalEntryStatus.OculusAreaChanged);
            await Party(owner,new LocalOculusStartCommand(),LocalOculusStatus.Rejected);
            Check.Equal(LocalOculusPhase.Recruiting,f.Party.Phase);Check.Equal(baseline,await f.ReadMySqlImageAsync());
        }
    }

    private static async Task NativeTcpLoop()
    {
        await using var f=await Fixture.Create(network:true,mySql:true);var socket=await f.Open();
        // A valid account still in its roster gets a complete business refusal,
        // including the1735 lock-release ACK, instead of losing the connection.
        await LocalEntryTests.Send(socket,1735,[],100);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1735,100)).Body);
        await LocalEntryTests.Send(socket,12,GuideCreate,101);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,12,101)).Body);await ReadFailureNotice(socket,101,"请先选择角色再创建洞察之眼队伍。");
        await f.EnterTcp(socket);
        string baseline=await f.ReadMySqlImageAsync();
        var unsupported=NormalCreate.ToArray();unsupported[^1]=0x80;
        await LocalEntryTests.Send(socket,12,unsupported,5);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,12,5)).Body);await ReadFailureNotice(socket,5,"当前洞察之眼模式或建队选项不可用。");await Barrier(socket,6);
        await LocalEntryTests.Send(socket,1735,[],7);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1735,7)).Body);await Barrier(socket,8);
        await LocalEntryTests.Send(socket,12,NormalCreate,10);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,10)).Body);
        Check.Bytes(NormalParty,(await LocalEntryTests.ReadExpected(socket,0,9,10)).Body);
        Guid normal=f.Party.PartyId;
        await LocalEntryTests.Send(socket,12,NormalCreate,11);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,11)).Body);
        Check.Bytes(NormalParty,(await LocalEntryTests.ReadExpected(socket,0,9,11)).Body);Check.Equal(normal,f.Party.PartyId);
        await Transfer(socket,Wait,12,2);
        await LocalEntryTests.Send(socket,1736,[],13);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1736,13)).Body);await ReadFailureNotice(socket,13,"队伍状态或人数不符合当前模式的入场要求。");
        await Barrier(socket,14);Check.Equal(1,f.Party.Members.Length);Check.Equal(LocalOculusPhase.Recruiting,f.Party.Phase);
        await Transfer(socket,Recruit,15,1);
        await LocalEntryTests.Send(socket,1735,[],16);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1735,16)).Body);
        Check.Bytes(Convert.FromHexString("050000000200000000020000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,16)).Body);
        await LocalEntryTests.Send(socket,12,GuideCreate,17);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,17)).Body);
        Check.Bytes(GuideParty,(await LocalEntryTests.ReadExpected(socket,0,9,17)).Body);
        await Transfer(socket,Wait,18,2);
        await LocalEntryTests.Send(socket,1736,[],19);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1736,19)).Body);
        Check.Bytes(Convert.FromHexString("010000000000000000060000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,19)).Body);
        long armed=f.Party.ArmedAtTimestamp;Check.True(armed>0);
        await LocalEntryTests.Send(socket,1736,[],20);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1736,20)).Body);
        await Barrier(socket,21);Check.Equal(armed,f.Party.ArmedAtTimestamp);
        // Native025CEBB0 emitsC15 thenC16 from its already prepared selector.
        // ACK15 must not appendN27 and reset that preparation.
        await LocalEntryTests.Send(socket,15,Convert.FromHexString("8585D7170000"),120);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,120)).Body);
        await Barrier(socket,121);
        Check.Equal(LocalDungeonPhase.Selecting,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(socket,1736,[],122);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1736,122)).Body);await Barrier(socket,123);
        await LocalEntryTests.Send(socket,1735,[],22);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1735,22)).Body);
        Check.Bytes(Convert.FromHexString("050000000200000000060000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,22)).Body);
        Check.Equal(LocalDungeonPhase.Idle,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(socket,1735,[],23);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1735,23)).Body);
        await Barrier(socket,24);
        await LocalEntryTests.Send(socket,1736,[],25);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1736,25)).Body);await ReadFailureNotice(socket,25,"队伍状态或人数不符合当前模式的入场要求。");await Barrier(socket,26);
        await Transfer(socket,Recruit,27,1);Check.Equal(baseline,await f.ReadMySqlImageAsync());
        // Return/reselect invalidates the old party even for exactly the same UID.
        await LocalEntryTests.Send(socket,7,[],28);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,7,28)).Body);
        await LocalEntryTests.ReadExpected(socket,0,2,28);await f.EnterTcp(socket,30);
        await LocalEntryTests.Send(socket,1736,[],33);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1736,33)).Body);await ReadFailureNotice(socket,33,"请先创建洞察之眼队伍。");
        await LocalEntryTests.Send(socket,1735,[],34);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1735,34)).Body);await Barrier(socket,35);
        Check.Equal(2L,f.Owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        Check.Equal(baseline,await f.ReadMySqlImageAsync());Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task NativeSoloCreate()
    {
        await using var f=await Fixture.Create(network:true,mySql:true);var socket=await f.Open();await f.EnterTcp(socket);
        string baseline=await f.ReadMySqlImageAsync();
        // Independent synthetic vectors mirror the observed mode6 one-slot C12
        // and its full N9 response. A four-slot mode6 request remains invalid.
        var wrongSlots=SoloCreate.ToArray();wrongSlots[9]=4;
        await LocalEntryTests.Send(socket,12,wrongSlots,10);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,12,10)).Body);await ReadFailureNotice(socket,10,"当前洞察之眼模式或建队选项不可用。");await Barrier(socket,11);
        Check.True(f.Owner.Snapshot.Get<LocalOculusState>() is null);
        var expected=Convert.FromHexString("01000F2701000000000000000000000000010000000005000000060600010001000000000000000000000000000000");
        Guid? id=null;
        foreach(ushort sequence in new ushort[]{12,13})
        {
            await LocalEntryTests.Send(socket,12,SoloCreate,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,sequence)).Body);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,9,sequence)).Body);
            id??=f.Party.PartyId;Check.Equal(id.Value,f.Party.PartyId);
            Check.Equal((ushort)6,f.Party.Mode);Check.Equal(1,f.Party.Members.Length);
        }
        await Transfer(socket,Wait,14,2);
        await LocalEntryTests.Send(socket,1736,[],15);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1736,15)).Body);
        Check.Bytes(Convert.FromHexString("010000000000000000020000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,15)).Body);
        Check.Equal(LocalOculusPhase.Starting,f.Party.Phase);Check.Equal(baseline,await f.ReadMySqlImageAsync());
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task NativeEntryTcp()
    {
        await using var f=await Fixture.Create(network:true,admission:true,mySql:true);var socket=await f.Open();await f.EnterTcp(socket);
        await LocalEntryTests.Send(socket,12,GuideCreate,10);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,10)).Body);
        var first=GuideParty.ToArray();first[4]=1;
        Check.Bytes(first,(await LocalEntryTests.ReadExpected(socket,0,9,10)).Body);
        await Transfer(socket,Wait,11,2);
        await LocalEntryTests.Send(socket,1736,[],12);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1736,12)).Body);
        Check.Bytes(Convert.FromHexString("010000000000000000060000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,12)).Body);
        await LocalEntryTests.Send(socket,15,Convert.FromHexString("8585D7170000"),13);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,13)).Body);
        // Independent native25B C16, including its final zero extension.
        byte[] enter=Convert.FromHexString("8585D7170400000000FFFF0000000000000000000000000000");
        var before=f.Account.Selected!;
        await LocalEntryTests.Send(socket,16,enter,14);
        Check.Bytes([1,3,1,0],(await LocalEntryTests.ReadExpected(socket,1,16,14)).Body);
        foreach(ushort opcode in new ushort[]{5,2,2,28,29,36,2,120,1771,1769})
        {
            var packet=await LocalEntryTests.ReadExpected(socket,0,opcode,14);
            if(opcode==28)Check.Equal((byte)4,packet.Body[4]);
            if(opcode==1769)Check.Bytes([1,0,1,0,0,0,1,1,0,1,0,0,0,1,0,0,0,0,0,0,0,0],packet.Body);
        }
        Check.Equal(before.Revision+1,f.Account.Selected!.Revision);Check.Equal((ushort)30,f.Account.Selected.Gameplay.Progression.Fatigue);
        Check.Equal(LocalOculusPhase.Running,f.Party.Phase);
        var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(f.Party.PartyId,run.RunId);
        var actors=f.Owner.Snapshot.Get<LocalDungeonActorSpace>();var account=f.Account;
        string committed=await f.ReadMySqlImageAsync();
        await LocalEntryTests.Send(socket,16,enter,15);
        Check.Bytes([1,3,1,0],(await LocalEntryTests.ReadExpected(socket,1,16,15)).Body);await Barrier(socket,16);
        Check.Equal(account,f.Account);Check.Equal(run,f.Owner.Snapshot.Get<LocalDungeonState>());
        Check.Equal(actors,f.Owner.Snapshot.Get<LocalDungeonActorSpace>());Check.Equal(committed,await f.ReadMySqlImageAsync());
        // A fresh store checks the jointly persisted facts without a session cache.
        var cold=await f.ColdMySqlStoreAsync();var saved=await cold.ReadLocalEntryAsync(f.Owner.Id,f.Account.Epoch,f.Token);
        var assets=await cold.ReadAssetsAsync(saved,f.Token);var counts=LocalOculusEntryRules.Read(assets,f.Clock);
        Check.Equal((byte)1,counts.DailyUsed);Check.Equal((byte)1,counts.WeeklyUsed);Check.Equal(3,assets.Receipts.Count);
        Check.Equal((ushort)30,saved.Selected!.Gameplay.Progression.Fatigue);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task LeaseLoss()
    {
        await using var f=await Fixture.Create(network:true,mySql:true);var socket=await f.Open();await f.EnterTcp(socket);
        await LocalEntryTests.Send(socket,12,GuideCreate,10);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,10)).Body);
        // First party has index1; the guide vector below changes just this
        // independently specified U16 while keeping all other native bytes.
        var expected=GuideParty.ToArray();expected[4]=1;
        Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,9,10)).Body);
        var party=f.Party;Guid replacement=Guid.NewGuid();long epoch;
        using(var takeover=await f.EntryStore.PrepareLoginAsync(replacement,f.Token))
        {takeover.Commit();epoch=takeover.Proposed.Epoch;}
        string afterTakeover=await f.ReadMySqlImageAsync();
        await LocalEntryTests.Send(socket,1735,[],11);
        try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,f.Token));}
        catch(SocketException){Check.True(true);}
        await Check.Eventually(()=>f.Server!.ActiveConnections==0);
        Check.Equal(party,f.Owner.Snapshot.Get<LocalOculusState>());Check.Equal(afterTakeover,await f.ReadMySqlImageAsync());
        var current=await f.EntryStore.ReadLocalEntryAsync(replacement,epoch,f.Token);Check.Equal(replacement,current.OwnerGuid);
        Check.True(current.Selected is null);Check.True(f.Sink.Count("ConnectionFailure")>=1);
    }

    private static async Task NativeFatigueRefusal()
    {
        await using var f=await Fixture.Create(network:true,fatigue:6,nativePartyNotices:true,mySql:true);
        var socket=await f.Open();await f.EnterTcp(socket);
        string baseline=await f.ReadMySqlImageAsync();
        await LocalEntryTests.Send(socket,12,GuideCreate,5);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,5)).Body);
        Check.Equal(74,(await LocalEntryTests.ReadExpected(socket,0,9,5)).Body.Length);
        await Transfer(socket,Wait,6,2);
        var party=f.Party;var character=f.Account.Selected!;
        foreach(ushort sequence in new ushort[]{7,9})
        {
            await LocalEntryTests.Send(socket,1736,[],sequence);
            Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1736,sequence)).Body);
            await ReadFailureNotice(socket,sequence,"疲劳值不足，进入洞察之眼需要30点疲劳。");
            await Barrier(socket,checked((ushort)(sequence+1)));
            Check.Equal(party,f.Party);Check.Equal(character,f.Account.Selected!);
            Check.Equal((ushort)6,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(baseline,await f.ReadMySqlImageAsync());
        }
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task ReadFailureNotice(Socket socket,ushort sequence,string expected)
    {
        var notice=await LocalEntryTests.ReadExpected(socket,0,488,sequence);
        Check.Equal((byte)0,notice.Body[0]);
        uint bytes=BinaryPrimitives.ReadUInt32LittleEndian(notice.Body.AsSpan(1,4));
        Check.Equal(checked((uint)(notice.Body.Length-5)),bytes);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Check.Equal(expected,Encoding.GetEncoding(936).GetString(notice.Body,5,checked((int)bytes)));
    }

    private static async Task Barrier(Socket socket,ushort sequence)
    {
        // A later serialized reply proves that no extra animation packet was
        // emitted by the preceding request; no timing-based silence assertion.
        await LocalEntryTests.Send(socket,63,[],sequence);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,63,sequence)).Body);
        await LocalEntryTests.ReadExpected(socket,0,53,sequence);
    }
    private static async Task Transfer(Socket socket,byte[] body,ushort sequence,byte area)
    {
        await LocalEntryTests.Send(socket,36,body,sequence);await LocalEntryTests.ReadExpected(socket,0,23,sequence);
        var town=await LocalEntryTests.ReadExpected(socket,0,24,sequence);
        Check.Equal((byte)81,town.Body[0]);Check.Equal(area,town.Body[1]);
        Check.Equal(area==1?(ushort)990:(ushort)700,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(6,2)));
    }
    private static async Task<LocalOculusOutcome> Party(GameSession owner,SessionCommand command,LocalOculusStatus expected)
    {
        var result=(LocalOculusOutcome)(await owner.SubmitAsync(command)).Outcome!;Check.Equal(expected,result.Result);return result;
    }
    private static async Task Entry(GameSession owner,SessionCommand command,LocalEntryStatus expected)
        =>Check.Equal(expected,((LocalEntryOutcome)(await owner.SubmitAsync(command)).Outcome!).Status);

    internal static SqliteConnection Database(string path)
    {
        path=Path.GetFullPath(path);
        if(OperatingSystem.IsWindows()&&!path.StartsWith(@"\\?\",StringComparison.Ordinal))
            path=path.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+path[2..]:@"\\?\"+path;
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;
    }
    internal sealed class Fixture:IAsyncDisposable
    {
        private readonly CancellationTokenSource _deadline=new(TimeSpan.FromSeconds(60));
        private readonly List<Socket> _sockets=[];
        private readonly List<CancellationTokenRegistration> _registrations=[];
        private readonly ConcurrentQueue<GameSession> _sessions=new();
        private string? _sqlitePath;
        private MySqlTestDatabase? _mySql;
        private MySqlWriteLease? _lease;
        public string Database=>_sqlitePath??throw new InvalidOperationException("Expected the SQLite Oculus fixture");
        public SqliteStateStore Store=>EntryStore as SqliteStateStore??throw new InvalidOperationException("Expected the SQLite Oculus fixture");
        public required ILocalEntryStore EntryStore {get;init;}
        public required ILocalAssetsStore AssetsStore {get;init;}
        public Catalog Catalog {get;init;}=new();
        public bool DelegatedCombat {get;init;}
        public bool CharacterProjection {get;init;}
        public DateTimeOffset Clock {get;set;}=Now;
        public TimeProvider MonotonicClock {get;set;}=TimeProvider.System;
        public Func<long>? RevivalClock {get;set;}
        public ILocalAssetsStore? AdmissionStore {get;set;}
        public ILocalAssetsStore? RevivalStore {get;set;}
        public ILocalAssetsStore? SettlementStore {get;set;}
        public ILocalOculusRewardCatalog? Rewards {get;set;}
        public Func<uint,LocalItemTemplate?>? BossDropItems {get;set;}
        public Func<uint,uint>? BossDropRandom {get;set;}
        public ILocalOculusBossEquipmentCatalog? BossEquipment {get;set;}
        public ILocalAwakeningMaterialDropCatalog? MaterialDrops {get;set;}
        public Func<ICommandExecutor,ICommandExecutor>? WrapGameplay {get;set;}
        public MemorySink Sink {get;}=new();
        public TcpServer? Server {get;private set;}
        public LocalEntryModule? Module {get;private set;}
        public CancellationToken Token=>_deadline.Token;
        public GameSession Owner=>_sessions.Last(owner=>owner.Snapshot.Get<LocalAccountSnapshot>() is not null);
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalOculusState Party=>Owner.Snapshot.Get<LocalOculusState>()!;
        public static async Task<Fixture> Create(bool network=false,ushort fatigue=60,bool admission=false,
            TimeProvider? monotonicClock=null,bool ritualClock=false,bool sceneRooms=false,bool delegatedCombat=false,long? revivalCoins=0,
            bool settlementRooms=false,long? gold=null,bool commerce=false,bool characterProjection=false,
            ImmutableDictionary<string,long>? potionCooldowns=null,bool nativePartyNotices=false,bool nativeChannelInformation=false,
            bool mySql=false)
        {
            var database=mySql?await MySqlTestDatabase.CreateAsync():null;
            MySqlWriteLease? lease=null;
            Fixture? fixture=null;
            try
            {
                string? path=null;
                ILocalEntryStore store;
                if(database is not null)
                {
                    lease=await MySqlLocalEntryTests.Activate(database);
                    store=new MySqlStateStore(lease);
                }
                else
                {
                    string folder=Path.Combine(Program.Work,"oculus-party-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
                    path=Path.Combine(folder,"party.sqlite");store=new SqliteStateStore(path);
                }
                var assets=(ILocalAssetsStore)store;
                fixture=new Fixture{_sqlitePath=path,_mySql=database,_lease=lease,EntryStore=store,AssetsStore=assets,
                    AdmissionStore=admission?assets:null,MonotonicClock=monotonicClock??TimeProvider.System,
                    Catalog=new(sceneRooms,settlementRooms),DelegatedCombat=delegatedCombat,CharacterProjection=characterProjection};
                await fixture.Seed(fatigue,revivalCoins,gold,potionCooldowns);
                if(network)await fixture.StartServer(ritualClock,commerce,nativePartyNotices,nativeChannelInformation);
                return fixture;
            }
            catch
            {
                if(fixture is not null)await fixture.DisposeAsync();
                else
                {
                    try{if(lease is not null)await lease.DisposeAsync();}
                    finally{if(database is not null)await database.DisposeAsync();}
                }
                throw;
            }
        }
        private async Task Seed(ushort fatigue,long? revivalCoins,long? gold,ImmutableDictionary<string,long>? potionCooldowns)
        {
            var store=EntryStore;await store.InitializeLocalEntryAsync(default);
            LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
            {list.Commit();account=list.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,321,12,0,fatigue,156,20261018,100,80),
                LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12167,1)},true)
                {PotionCooldowns=potionCooldowns??ImmutableDictionary<string,long>.Empty}};
            using(var create=await store.PrepareCreateAsync(account,"OculusTcp",template,1,default)){create.Commit();account=create.Proposed;}
            Check.Equal((ushort)1,account.Characters.Single().Id);
            await store.ReleaseOwnerAsync(account.OwnerGuid,default);
            // This is a new independent test database, seeded before any live
            // test owner. No external player database is read or modified.
            await using DbConnection db=_mySql is null?OculusPartyTests.Database(Database):await OpenMySqlAsync();
            using var seed=db.CreateCommand();
            seed.CommandText="UPDATE local_entry_characters SET level=100,revision=12,town=8,area=2,x=345,y=456,direction=3,state=0 WHERE id=1";
            Check.Equal(1,await seed.ExecuteNonQueryAsync());
            // Keep reward tests independent of the production new-character revival coins.
            if(revivalCoins is {} coins)await SetBalance("coin",coins);
            if(gold is {} amount)await SetBalance("gold",amount);

            async Task SetBalance(string column,long balance)
            {
                seed.CommandText=$"UPDATE local_entry_characters SET {column}=@balance WHERE id=1";
                seed.Parameters.Clear();var value=seed.CreateParameter();value.ParameterName="@balance";value.Value=balance;
                seed.Parameters.Add(value);Check.Equal(1,await seed.ExecuteNonQueryAsync());
            }
        }
        private async Task StartServer(bool ritualClock,bool commerce,bool nativePartyNotices,bool nativeChannelInformation)
        {
            const string script="[server]\n0\n19 `town` 1 `[town]` 0 0 0 0 0 0 100 0 0 0 0 ``\n501 `free` 13 `[pvp]`\n252 `ranked` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n[/server]\n";
            var channels=LocalChannelCatalog.Parse(script,includeOculus:true);Check.Equal(4,channels.Entries.Count);
            Module=new(EntryStore,channels.ChannelScript,()=>Server!.GamePort,channels,id=>Server!.GameChannelPort(id));
            var routes=LocalOculusModule.Routes(Module.Routes(),Catalog);
            if(CharacterProjection)
            {
                var quests=new LocalGameplayRulesTests.QuestCatalog();
                routes=LocalSkillsModule.Routes(new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync)
                    .Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes(routes))),quests)
                    .Select(LocalGoldExpansionModule.WithState);
            }
            if(commerce)routes=routes.Concat(LocalCommerceModule.Routes());
            routes=LocalDungeonSettlementModule.Routes(routes);
            if(DelegatedCombat)routes=LocalDungeonDropsModule.Routes(LocalDungeonCombatModule.Routes(routes,new LocalGameplayRulesTests.QuestCatalog()));
            routes=LocalRevivalModule.Routes(routes,oculus:Catalog);
            Server=new(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[251]=0,[252]=0,[63]=0}},
                RouteRegistry.Foundation(routes,false),Sink,NullLogger.Instance,
                NewOwner,ritualClock?new LocalDeathLifecycle(Module,Catalog,MonotonicClock):Module,nativePartyNotices:nativePartyNotices,nativeChannelInformation:nativeChannelInformation);
            await Server.StartAsync(Token);
        }
        private MySqlTestDatabase MySqlDatabase=>_mySql??throw new InvalidOperationException("Expected the MySQL Oculus fixture");
        public Task<MySqlConnection> OpenMySqlAsync()=>MySqlDatabase.Factory.OpenAsync(Token,dedicated:true);
        public async Task<MySqlStateStore> ColdMySqlStoreAsync()
        {
            await MySqlDatabase.Factory.ClearPoolAsync();
            return new MySqlStateStore(_lease??throw new InvalidOperationException("Expected the MySQL Oculus writer lease"));
        }
        public async Task ExecuteMySqlAsync(string sql)
        {
            await using var db=await OpenMySqlAsync();using var command=db.CreateCommand();
            command.CommandText=sql;await command.ExecuteNonQueryAsync(Token);
        }
        public async Task<string> ReadMySqlImageAsync()
        {
            await using var db=await OpenMySqlAsync();
            await using var snapshot=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,Token);
            using var command=db.CreateCommand();command.Transaction=snapshot;
            command.CommandText="SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_TYPE='BASE TABLE' ORDER BY TABLE_NAME";
            var tables=new List<string>();
            await using(var reader=await command.ExecuteReaderAsync(Token))
                while(await reader.ReadAsync(Token))tables.Add(reader.GetString(0));
            var result=new List<object>();
            foreach(string table in tables)
            {
                command.CommandText="SELECT * FROM `"+table.Replace("`","``",StringComparison.Ordinal)+"`";
                await using var reader=await command.ExecuteReaderAsync(Token);var rows=new List<string>();
                while(await reader.ReadAsync(Token))rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount)
                    .Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
                rows.Sort(StringComparer.Ordinal);result.Add(new{Table=table,Rows=rows});
            }
            await snapshot.CommitAsync(Token);return JsonSerializer.Serialize(result);
        }
        private GameSession NewOwner()
        {
            var towns=new Towns();
            ICommandExecutor entry=new LocalEntryExecutor(EntryStore,new LocalEntryTests.SyntheticTemplates(),towns,oculus:Catalog);
            entry=new LocalDungeonExecutor(EntryStore,towns,new OrdinaryCatalog(),entry,
                DelegatedCombat?AssetsStore:null,DelegatedCombat?new LocalGameplayRulesTests.QuestCatalog():null,DelegatedCombat);
            entry=new LocalRevivalExecutor(RevivalStore??AssetsStore,entry,RevivalClock);
            if(DelegatedCombat)
            {
                entry=new LocalDungeonCombatExecutor(AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),
                    new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),entry,true,
                    questItems:BossDropItems,oculus:BossDropItems is null?null:Catalog,materialDrops:MaterialDrops,
                    timeProvider:new FixtureClock(this),oculusRandom:BossDropRandom,oculusEquipment:BossEquipment);
                entry=new LocalDungeonPickupExecutor(AssetsStore,entry);
                entry=new LocalDungeonSettlementExecutor(EntryStore,SettlementStore??AssetsStore,entry,timeProvider:new FixtureClock(this),oculus:Catalog,oculusRewards:Rewards);
            }
            entry=WrapGameplay?.Invoke(entry)??entry;
            if(CharacterProjection)
            {
                entry=new LocalAssetsExecutor(AssetsStore,entry);
                entry=new LocalSpecialAssetsExecutor(AssetsStore,entry);
                entry=new LocalSkillsExecutor(AssetsStore,new LocalGameplayRulesTests.SkillsCatalog(),
                    new LocalGameplayRulesTests.ProgressionCatalog(),entry);
                entry=new LocalMailboxPresentationExecutor(entry);
            }
            var owner=new GameSession(8,new ChannelEntryExecutor(new LocalOculusExecutor(EntryStore,Catalog,entry,true,()=>Clock,AdmissionStore,MonotonicClock,RevivalClock)));
            _sessions.Enqueue(owner);return owner;
        }
        private sealed class FixtureClock(Fixture fixture):TimeProvider
        {
            public override DateTimeOffset GetUtcNow()=>fixture.Clock;
            public override long TimestampFrequency=>fixture.MonotonicClock.TimestampFrequency;
            public override long GetTimestamp()=>fixture.MonotonicClock.GetTimestamp();
        }
        public async Task<GameSession> EnterOwner(LocalChannelKind kind=LocalChannelKind.Oculus,byte slot=0)
        {
            var owner=NewOwner();await Entry(owner,new LocalLoginCommand(kind),LocalEntryStatus.LoggedIn);
            await Entry(owner,new LocalSelectCommand(slot),LocalEntryStatus.Selected);
            bool duel=kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel;
            await Entry(owner,new LocalTownSyncCommand(),duel?LocalEntryStatus.DuelLoading:
                kind==LocalChannelKind.Oculus?LocalEntryStatus.OculusLoading:LocalEntryStatus.TownLoading);
            await Entry(owner,new LocalTownSyncCommand(),duel?LocalEntryStatus.DuelReady:
                kind==LocalChannelKind.Oculus?LocalEntryStatus.OculusReady:LocalEntryStatus.TownReady);return owner;
        }
        public async Task<Socket> Open(int channel=63)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};_sockets.Add(socket);
            _registrations.Add(Token.Register(socket.Dispose));
            await socket.ConnectAsync(IPAddress.Loopback,Server!.GameChannelPort(channel),Token);
            if(Server.NativeChannelInformation)
            {await LocalEntryTests.ReadExpected(socket,0,1,0);await LocalEntryTests.Send(socket,1,[7,8,9],0);}
            var login=await LocalEntryTests.ReadExpected(socket,1,1,0);Check.Equal(54,login.Body.Length);
            Check.Equal(channel==63?(byte)63:(byte)1,login.Body[3]);
            Check.Equal((uint)Server.GameChannelPort(channel),BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(22,4)));return socket;
        }
        public async Task EnterTcp(Socket socket,ushort sequence=1)
        {
            await LocalEntryTests.Send(socket,4,[0,0],sequence);var selected=await LocalEntryTests.ReadExpected(socket,1,4,sequence);
            Check.Equal(234,selected.Body.Length);Check.Bytes(new byte[16],selected.Body[206..222]);
            await LocalEntryTests.ReadExpected(socket,0,1378,sequence);
            await LocalEntryTests.Send(socket,120,[],++sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,sequence)).Body);
            foreach(ushort opcode in new ushort[]{376,2,2,124}.Concat(Server!.NativePartyNotices?Array.Empty<ushort>():new ushort[]{9})
                .Concat(new ushort[]{120,22,23,53,24}))
            {
                var packet=await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
                if(opcode==9&&Server!.NativePartyNotices)
                    {
                    byte[] removal=Convert.FromHexString("01000F270100000000030000");
                    if(Server.NativeChannelInformation)removal[7]=63;
                    Check.Bytes(removal,packet.Body);
                    }
                if(opcode==2&&Server!.NativeChannelInformation)
                {Check.Equal((byte)0,packet.Body[3]);Check.Equal((byte)63,packet.Body[4]);}
                if(opcode==24){Check.Equal((byte)81,packet.Body[0]);Check.Equal((byte)1,packet.Body[1]);}
            }
            await LocalEntryTests.Send(socket,120,[],++sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,sequence)).Body);
            var ready=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)1,ready.Body[0]);
            Check.Equal(92U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ready.Body.AsSpan(31)));
        }
        public async ValueTask DisposeAsync()
        {
            try
            {
                _deadline.Cancel();foreach(var socket in _sockets)socket.Dispose();
                foreach(var registration in _registrations)registration.Dispose();
                try{if(Server is not null)await Server.DisposeAsync();}
                finally
                {
                    try{foreach(var owner in _sessions){await owner.DisposeAsync();await EntryStore.ReleaseOwnerAsync(owner.Id,default);}}
                    finally{Module?.Dispose();_deadline.Dispose();}
                }
            }
            finally
            {
                try{if(_lease is not null)await _lease.DisposeAsync();}
                finally{if(_mySql is not null)await _mySql.DisposeAsync();}
            }
        }
    }

    private sealed class NoExperience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;}

    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)
            =>town==81&&area is 1 or 2&&level==100&&x<=1200&&y<=600;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==8&&area==2?3:null;
    }
    private sealed class OrdinaryCatalog:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==3&&level==100?[3U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)
        {
            if(gate!=3||id!=3||level!=100)return null;
            var room=new LocalDungeonRoom(0,0,100,[]);
            return new(3,1,0,0,0,room){Rooms=[room],ResourceHash=new('E',64)};
        }
    }
    internal sealed class Catalog:ILocalOculusCatalog
    {
        public ImmutableArray<LocalOculusModeDefinition> Modes {get;set;}
        public LocalOculusModeDefinition? Get(ushort mode)=>Modes.FirstOrDefault(row=>row.Mode==mode);
        public Catalog(bool sceneRooms=false,bool settlementRooms=false)
        {
            var rules=new LocalOculusModeRules
            {
                PlayTimeSeconds=1200,NeedFatigue=30,DailyEntryLimit=1,WeeklyEntryLimit=2,WeeklyBossRewardLimit=1,
                MinimumMembers=4,RecruitingArea=new(81,1,990,328),WaitingArea=new(81,2,700,260),
                ShopNpcId=900,ShopOpenMonsterId=70,BossMonsterId=50,LuiseMonsterId=51,RoseberyRonMonsterId=52,
                NayuPassiveObjectId=91,QuestClearCondition=1
            };
            var shared=new LocalOculusSharedRules{DisconnectWaitTime=1,DisconnectRetryItemId=2,MovieTime=3,
                EnterTime=4,EffectPassiveObjectId=5,RepairMachineIndex=6,SourceHash=new('D',64)};
            var dungeon=new LocalDungeonDefinition(100000007,100,0,0,0,new(0,0,100,[]))
                {Difficulty=4,ResourceHash=new('A',64),UsesOrdinaryRewards=false};
            var mode=new LocalOculusModeDefinition(0,dungeon,rules,shared)
            {ClearMapId=100,ClearMapRawValue=1,SpawnPlanKind="synthetic",SourceDungeonEntryFatigue=8,
                SourceCoinLimit=2,SourceHash=new('A',64)};
            if(sceneRooms)
            {
                ImmutableArray<LocalDungeonRoom> rooms=[new(0,0,100,[new(71,100,0),new(70,100,2)],0),
                    new(5,0,101,[new(71,100,0),new(70,100,2)],0),new(0,3,102,[new(71,100,0),new(70,100,2)],0),
                    new(5,3,103,[new(71,100,0),new(50,100,3)],0)];
                dungeon=dungeon with {Start=rooms[0],Rooms=rooms,BossX=5,BossY=3,
                    DisableExperience=true,DisableDrops=true,DisableClearReward=true,RoomFatigueCost=0};
                rules=rules with {GrimSeekers=[new(70,2514)],KillTimeoverBonuses=[new(70,20)]};
                mode=mode with {Dungeon=dungeon,Rules=rules,ClearMapId=103,
                    StartMaps=[new(0,0),new(5,0),new(0,3),new(5,3)],
                    WarpConditions=[new(new(0,0),new(5,0)),new(new(5,0),new(0,3)),new(new(0,3),new(5,3))]};
            }
            if(settlementRooms)
            {
                // Synthetic two-room path for formal deaths and settlement;
                // this is not a substitute for the actual four-floor allocator.
                ImmutableArray<LocalDungeonRoom> rooms=[new(0,0,100,[new(71,100,0)],1),new(1,0,103,[new(50,100,3)],4)];
                dungeon=dungeon with {Start=rooms[0],Rooms=rooms,BossX=1,BossY=0,
                    DisableExperience=true,DisableDrops=true,DisableClearReward=true,RoomFatigueCost=0};
                mode=mode with {Dungeon=dungeon,ClearMapId=103,StartMaps=[new(0,0)],WarpConditions=[]};
            }
            Modes=[mode,mode with {Mode=2,Dungeon=dungeon with {Id=400000389,ResourceHash=new('B',64)},Rules=rules with {MinimumMembers=1},SourceCoinLimit=6,SourceHash=new('B',64)},
                mode with {Mode=6,Dungeon=dungeon with {Id=100002669,ResourceHash=new('C',64)},Rules=rules with {MinimumMembers=1},SourceHash=new('C',64)}];
        }
    }
}
