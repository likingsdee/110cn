using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    public static IEnumerable<(string,Func<Task>)> IntruderHostCases()
    {yield return("Prion restored buff updates from five to four at Watcher admission",()=>IntruderHost(false,5));
        yield return("Prion last Watcher admission removes the restored buff",()=>IntruderHost(false,1));
        yield return("Terminal Guide Host projects joint gauge debit and reserved raid intrusion once",()=>IntruderHost(true));
        yield return("Watcher Host retains static N29 actor indices and sends reserved intruder2088 only after first boss load",()=>IntruderHost(false));}

    private sealed record IntruderHostBootOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"SyntheticWatcherHostBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class IntruderHostBoot:ICommandExecutor
    {
        public Harness Fixture=null!;public ICommandExecutor Entry=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand
                ?ValueTask.FromResult(new CommandEffect("WatcherBoot",new IntruderHostBootOutcome(Fixture.Account,Fixture.Assets)))
                :Entry.ExecuteAsync(command,context,token);
    }
    private static async Task IntruderHost(bool terminal,byte prion=0)
    {
        var boot=new IntruderHostBoot();await using var owner=new GameSession(8,boot);
        await using var h=await Harness.Create(owner:owner.Id,endGuide:terminal);
        if(prion>0)
        {
            var active=LocalPrionPotionRules.Activate(h.Account.Selected!,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            await h.Fixture.Save(active with {Gameplay=active.Gameplay with {PrionPotion=active.Gameplay.PrionPotion! with {Remaining=prion}}});
        }
        await h.Fund(terminal?(h.Pass,2u):(h.Stone,54u));
        ILocalWatcherEquipmentCatalog rewards=terminal?new TerminalRewards(0):new IntruderRewards(false);
        int Calls()=>rewards is IntruderRewards ordinary?ordinary.Calls:((TerminalRewards)rewards).Calls;boot.Fixture=h;boot.Entry=h.Entry(rewards,useDefaultEquipment:prion>0);
        await owner.SubmitAsync(new ObserveFrameCommand("WatcherHostBoot"));
        using var module=new LocalEntryModule(h.Fixture.EntryStore,[],()=>10019);
        var handlers=LocalPrionBuffModule.Routes(module.Routes()).ToArray();var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        ushort sequence=0;
        async Task Send(ushort opcode,byte[] body)
        {
            frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,++sequence,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var route=handlers.Single(pair=>pair.Key.Opcode==opcode&&pair.Key.Transport==TransportKind.Game).Value;
            await route.HandleAsync(packet,context,default);
        }
        await Send(15,new byte[4]);
        if(prion>0)
            Check.Bytes(Convert.FromHexString(prion==5?"0132050000050000000000000000000000":"0132050000010000000000000000000000"),
                frames.Single(f=>f.Class==0&&f.Opcode==473).Body);
        // Both resources use native dungeon type95, whose shared sender emits
        // mode1. Terminal is a synthetic envelope derived from those instructions.
        var enter=Convert.FromHexString("CFEAF5050000000100FFFF00000000000000000000");
        BinaryPrimitives.WriteUInt32LittleEndian(enter,terminal?LocalWatcherRules.EndGuide:LocalWatcherRules.Dungeon);
        BinaryPrimitives.WriteUInt16LittleEndian(enter.AsSpan(9),ushort.MaxValue);
        Check.True(LocalDungeonPackets.SupportedOptions(RequestParser.Enter(enter)),"Host fixture must use a qualified dungeon entry envelope");
        ushort fatigue=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue;
        await Send(16,enter);
        if(prion>0)
        {
            Check.Equal((byte)(prion-1),owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.PrionPotion!.Remaining);
            var buff=frames.Single(f=>f.Class==0&&f.Opcode is 473 or 474);
            Check.Equal((ushort)(prion==1?474:473),buff.Opcode);
            Check.Bytes(Convert.FromHexString(prion==1?"0132050000":"0132050000040000000000000000000000"),buff.Body);
            await Send(16,enter);
            Check.True(frames.All(f=>f.Opcode is not (473 or 474)));
            return;
        }
        Check.Equal(terminal?200000:0,BinaryPrimitives.ReadInt32LittleEndian(frames.Single(f=>f.Class==0&&f.Opcode==2086).Body));
        var entryRun=owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(LocalDungeonPhase.Loading,entryRun.Phase);
        Check.Equal(1,Calls());Check.True(frames.All(f=>f.Opcode!=2088));
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(terminal?1u:27u,LocalItemRules.All(assets).Single().Count);
        Check.Equal((ushort)(fatigue-8),owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        LocalWatcherRules.RequireEntry(assets,entryRun);
        var start=frames.Single(f=>f.Class==0&&f.Opcode==29).Body;Check.Equal((byte)0,start[18]);
        await Send(16,enter);
        Check.True(frames.Count==1&&frames[0].Class==1&&frames[0].Opcode==16);
        Check.Equal(assets.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);Check.Equal(1,Calls());
        await Send(37,new byte[8]);Check.True(frames.All(f=>f.Opcode!=2088));
        var move=new byte[64];move[0]=1;await Send(45,move);
        var moving=owner.Snapshot.Get<LocalDungeonState>()!;var room=moving.Room!;
        ushort first=LocalDungeonNavigation.ActorBase(moving);
        Check.Equal(3,room.Monsters.Length);Check.True(room.Monsters[^1].WatcherIntruder);
        var generated=frames.Single(f=>f.Class==0&&f.Opcode==29).Body;
        Check.Equal((byte)2,generated[18]);Check.True(frames.All(f=>f.Opcode!=2088));
        // Existing independent native N29 row layout:21 bytes, actor at+6,
        // template at+8. This checks the actual Host filtering caller.
        for(int i=0;i<2;i++)
        {
            Check.Equal(checked((ushort)(first+i)),BinaryPrimitives.ReadUInt16LittleEndian(generated.AsSpan(19+i*21+6)));
            Check.Equal(room.Monsters[i].Code,BinaryPrimitives.ReadUInt32LittleEndian(generated.AsSpan(19+i*21+8)));
        }
        await Send(37,new byte[8]);
        var notice=frames.Single(f=>f.Class==0&&f.Opcode==2088).Body;
        Check.Equal(15,notice.Length);Check.Equal((byte)1,notice[0]);
        Check.Equal(terminal?109013266u:109013261u,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(1)));
        Check.Equal(checked((uint)(first+2)),BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(5)));
        Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(notice.AsSpan(9)));
        Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(13)));
        var loaded=owner.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(LocalDungeonPhase.Ready,loaded.Phase);Check.True(loaded.InitializedRooms.Contains((1,0)));
        var order=frames.Select(f=>f.Opcode).ToArray();Check.True(Array.IndexOf(order,(ushort)3)<Array.IndexOf(order,(ushort)2088));
        long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        await Send(37,new byte[8]);Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{37}));
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);Check.Equal(1,Calls());
    }
}
