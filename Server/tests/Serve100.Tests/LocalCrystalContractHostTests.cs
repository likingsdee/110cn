using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Actual route wrappers, RouteContext and GameSession. Selection uses isolated
// MySQL; projection cases supply synthetic owner states as LocalPremiumTests do.
// Native UI is not simulated. Complete frame decoding checks CRC and sequence.
internal static class LocalCrystalContractHostTests
{
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Crystal selection Host actor inventory N66 precede first town N889 and renew never restores",ProjectionOrder);
        yield return("Crystal selection Host Selected old owner epoch and other-character inventory cannot restore",ProjectionGuards);
        yield return("Crystal selection Host failed N889 send retains restore intent until complete retry",ProjectionRetry);
        yield return("Crystal selection Host native duel channels restore exact list0 before N889 only when needed",DuelInventory);
        yield return("Crystal selection Host restores the saved crystal after the Black Purgatory lobby inventory",SpecialLobbyInventory);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Crystal selection Host C527 complete ACK refusal notice origin1 and no extra N889",SelectionReplies);
    }

    private static async Task SelectionReplies()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        LocalItemTemplate Crystal(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new string('A',64));
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Crystal(3033),3,new(0,0)),
            new LocalAssetGrant(Crystal(3262),2,new(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.ExecuteMySqlAsync("INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',97,1800003600)");
        await using var owner=new GameSession(8,new SelectionBootstrap(f,
            new LocalCrystalContractExecutor(f.AssetsStore,new FoundationExecutor(),()=>Now)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CrystalHostBoot"));
        var handler=LocalCrystalContractModule.Routes([]).Single().Value;
        var frames=new List<WirePacket>();var logs=new List<(string Name,string? Detail)>();ushort sequence=0;
        var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (name,detail)=>{logs.Add((name,detail));return ValueTask.CompletedTask;});
        async Task<RouteResult> Call(byte[] body)
        {
            frames.Clear();logs.Clear();sequence++;
            return await handler.HandleAsync(Packet(527,sequence,body),context,default);
        }
        void Ack(string hex,int count=1)
        {
            Check.Equal(count,frames.Count);Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)527,frames[0].Opcode);
            Check.Equal(sequence,frames[0].Sequence);Check.Bytes(Convert.FromHexString(hex),frames[0].Body);
            Check.True(frames.All(frame=>frame.Opcode!=889));
        }

        Check.Equal("LocalCrystalSelectionSelected",(await Call([0,0])).Outcome);Ack("010000");
        Check.Equal((byte)0,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CrystalContractSelection);
        string saved=await f.ReadFactsAsync();
        Check.Equal("LocalCrystalSelectionReplay",(await Call([1,0])).Outcome);Ack("010100");Check.Equal(saved,await f.ReadFactsAsync());
        Check.Equal("LocalCrystalSelectionRejected",(await Call([0,1])).Outcome);Ack("000000",2);
        Check.Equal((byte)0,frames[1].Class);Check.Equal((ushort)488,frames[1].Opcode);Check.Equal(sequence,frames[1].Sequence);
        Check.Bytes(Notice("所选晶块数量不足，无法更改选择。"),frames[1].Body);Check.Equal(saved,await f.ReadFactsAsync());
        Check.Equal("LocalCrystalSelectionRejected",logs.Single().Name);
        Check.True(logs.Single().Detail!.Contains("The selected crystal is unavailable",StringComparison.Ordinal));
        Check.True(logs.Single().Detail!.Contains("\"NativeError\":0",StringComparison.Ordinal));
        Check.Equal("LocalCrystalSelectionSelected",(await Call([0,5])).Outcome);Ack("010005");
        Check.Equal("LocalCrystalSelectionSelected",(await Call([0,255])).Outcome);Ack("0100FF");
        Check.Equal(3u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(row=>row.Template.TemplateId==3033).Count);
        Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(row=>row.Template.TemplateId==3262).Count);
        saved=await f.ReadFactsAsync();
        foreach(byte[] bad in new byte[][]{[0],[2,0],[0,6],[0,255,0]})
        {
            await Check.ThrowsAsync<ProtocolException>(async()=>{await Call(bad);});
            Check.Equal(0,frames.Count);Check.Equal(saved,await f.ReadFactsAsync());
        }
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold=await f.ColdMySqlStoreAsync();
        var loaded=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal((byte)255,loaded.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(account.Selected!.Revision,loaded.Selected.Revision);
        Check.True(LocalItemRules.SameAssets(owner.Snapshot.Get<LocalAssetsSnapshot>()!,await cold.ReadAssetsAsync(loaded,default)));
    }

    private static async Task ProjectionOrder()
    {
        await using var h=await ProjectionHarness.Create();
        await h.Call(4);h.Opcodes(66);Check.Bytes(Convert.FromHexString("0200613C00000000000000"),h.Frames[0].Body);
        await h.SetPhase(LocalEntryPhase.TownLoading);await h.Call(143);h.Opcodes(2,13,889);
        Check.Equal((byte)0,h.Frames[0].Body[0]);Check.Bytes(EmptyBag(),h.Frames[1].Body);Check.Bytes([0,5],h.Frames[2].Body);
        await h.SetPhase(LocalEntryPhase.TownReady);await h.Call(120);h.Opcodes(2);Check.Equal((byte)3,h.Frames[0].Body[0]);
        await h.Call(1715);h.Opcodes();

        // A normal committed preference update must not trigger a restore undo.
        var character=h.Account.Selected! with {Revision=h.Account.Selected!.Revision+1,
            Gameplay=h.Account.Selected.Gameplay with {CrystalContractSelection=0}};
        await h.Set(h.Account with {Selected=character,Characters=[character]},h.Assets with {Revision=character.Revision});
        await h.Call(1715);h.Opcodes();
        await h.SetPremium(Now.ToUnixTimeSeconds()+120);await h.Call(1715);h.Opcodes(66);
        Check.Bytes(Convert.FromHexString("0200617800000000000000"),h.Frames[0].Body);
        h.Clock=Now.AddSeconds(120);await h.Call(1715);h.Opcodes(66);
        Check.Bytes(Convert.FromHexString("0200610000000000000000"),h.Frames[0].Body);
        Check.Equal((byte)0,h.Account.Selected!.Gameplay.CrystalContractSelection);
        await h.SetPremium(h.Clock.ToUnixTimeSeconds()+60);await h.Call(1715);h.Opcodes(66,889);
        Check.Bytes(Convert.FromHexString("0200613C00000000000000"),h.Frames[0].Body);Check.Bytes([0,0],h.Frames[1].Body);
        await h.Call(1715);h.Opcodes();

        // The first native synchronization may be120 instead of143. On that
        // first loading transition all three dependencies precede N889 together.
        await using var first120=await ProjectionHarness.Create(LocalEntryPhase.TownLoading);
        await first120.Call(120);first120.Opcodes(2,13,66,889);
        Check.Bytes(EmptyBag(),first120.Frames[1].Body);
        Check.Bytes(Convert.FromHexString("0200613C00000000000000"),first120.Frames[2].Body);
        Check.Bytes([0,5],first120.Frames[3].Body);
    }

    private static async Task ProjectionGuards()
    {
        await using var h=await ProjectionHarness.Create();
        Check.True(h.Assets.Current(h.Account));await h.Call(4);h.Opcodes(66);
        // Same character, a new epoch and the previous epoch's cached assets.
        var account=h.Account with {Epoch=h.Account.Epoch+1};
        await h.Set(account,h.Assets);await h.Call(4);h.Opcodes(66);
        await h.SetPhase(LocalEntryPhase.TownLoading);await h.Call(143);h.Opcodes(2);
        await h.Set(h.Account,h.Assets with {Epoch=h.Account.Epoch});await h.Call(143);h.Opcodes(2,13,889);
        Check.Bytes([0,5],h.Frames[^1].Body);

        foreach(int stale in new[]{0,1,2})
        {
            await using var other=await ProjectionHarness.Create(LocalEntryPhase.TownLoading);
            var assets=stale switch
            {0=>other.Assets with {Owner=Guid.NewGuid()},1=>other.Assets with {CharacterId=4},_=>other.Assets with {Revision=other.Assets.Revision+1}};
            await other.Set(other.Account,assets);await other.Call(143);other.Opcodes(2,66);
            await other.Set(other.Account,assets with {Owner=other.Account.OwnerGuid,Epoch=other.Account.Epoch,
                CharacterId=other.Account.Selected!.Id,Revision=other.Account.Selected.Revision});
            await other.Call(143);other.Opcodes(2,13,889);Check.Bytes([0,5],other.Frames[^1].Body);
        }
    }

    private static async Task ProjectionRetry()
    {
        await using var h=await ProjectionHarness.Create(LocalEntryPhase.TownLoading);h.FailOpcode=889;
        await Check.ThrowsAsync<IOException>(async()=>{await h.Call(143);});h.Opcodes(2,13,66);
        await h.Call(143);h.Opcodes(2,13,889);Check.Bytes([0,5],h.Frames[^1].Body);
        await h.SetPhase(LocalEntryPhase.TownReady);await h.Call(120);h.Opcodes(2);
        await h.Call(1715);h.Opcodes();
    }

    private static async Task SpecialLobbyInventory()
    {
        await using var h=await ProjectionHarness.Create();
        var character=h.Account.Selected! with {Level=100,Gameplay=h.Account.Selected.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12392,1)}}};
        var account=h.Account with {Selected=character,Characters=[character]};
        var lobby=new LocalChannelState(LocalChannelKind.SpecialLobby,false,new(85,1,350,220,5)){SpecialChannelId=73};
        await h.Set(account,h.Assets,lobby);await h.Call(4);h.Opcodes(66);
        await h.Set(account,h.Assets,lobby with {Ready=true});await h.Call(120);h.Opcodes(2,13,889);
        Check.Bytes([0,5],h.Frames[^1].Body);
        await h.Call(1715);h.Opcodes();
    }

    private static async Task DuelInventory()
    {
        foreach(var kind in new[]{LocalChannelKind.FreeDuel,LocalChannelKind.RankedDuel})
        {
            await using var h=await ProjectionHarness.Create(LocalEntryPhase.TownLoading,kind);
            Check.True(LocalSkillBuilds.IsDuel(h.Owner.Snapshot.Get<LocalChannelState>()));
            await h.Call(143);h.Opcodes(2,66,13,889);
            Check.Bytes(Convert.FromHexString("0200613C00000000000000"),h.Frames[1].Body);
            Check.Bytes(EmptyBag(),h.Frames[2].Body);Check.Bytes([0,5],h.Frames[3].Body);
            await h.SetPhase(LocalEntryPhase.TownReady);await h.Call(120);h.Opcodes(2);
            await h.Call(1715);h.Opcodes();
            await h.SetPremium(Now.ToUnixTimeSeconds()+120);await h.Call(1715);h.Opcodes(66);
            h.Clock=Now.AddSeconds(120);await h.Call(1715);h.Opcodes(66);
            await h.SetPremium(h.Clock.ToUnixTimeSeconds()+60);await h.Call(1715);h.Opcodes(66,13,889);
            Check.Bytes(EmptyBag(),h.Frames[1].Body);Check.Bytes([0,5],h.Frames[2].Body);
        }
        await using var retry=await ProjectionHarness.Create(LocalEntryPhase.TownLoading,LocalChannelKind.FreeDuel);
        retry.FailOpcode=13;
        await Check.ThrowsAsync<IOException>(async()=>{await retry.Call(143);});retry.Opcodes(2,66);
        await retry.Call(143);retry.Opcodes(2,13,889);
        Check.Bytes(EmptyBag(),retry.Frames[1].Body);Check.Bytes([0,5],retry.Frames[2].Body);
    }

    private static WirePacket Packet(ushort opcode,ushort sequence,byte[] body)
        =>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),
            TransportKind.Game,PacketDirection.ClientToServer);
    private static byte[] Notice(string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);byte[] encoded=Encoding.GetEncoding(936).GetBytes(text);
        byte[] expected=new byte[5+encoded.Length];BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),checked((uint)encoded.Length));
        encoded.CopyTo(expected,5);return expected;
    }
    private static byte[] EmptyBag()
    {
        // Independent complete list0: extra24, wallet rows0/1, zero balances.
        byte[] expected=new byte[311];expected[1]=24;expected[3]=2;expected[158]=1;expected[160]=1;return expected;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticCrystalHostState";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class SelectionBootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CrystalHostBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticCrystalHostState",new Boot(f.Account,f.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }

    private sealed record SetProjection(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalChannelState Channel):SessionCommand;
    private sealed record ProjectionBoot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalChannelState Channel):IModuleOutcome
    {public string Status=>"SyntheticCrystalProjection";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Channel];}
    private sealed class ProjectionExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var set=(SetProjection)command;
            return ValueTask.FromResult(new CommandEffect("SyntheticCrystalProjection",new ProjectionBoot(set.Account,set.Assets,set.Channel)));
        }
    }
    private sealed class CoreProjection:IFrameHandler
    {
        // Supply real Actor and bag encoders as a synthetic inner handler. Entry
        // command parsing is outside this wrapper test and has its own coverage.
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var character=account.Selected!;var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            if(packet.Opcode is 120 or 143&&(account.Phase==LocalEntryPhase.TownLoading
                ||LocalSpecialChannelRules.CanProjectAssets(account,context.Session.Snapshot.Get<LocalChannelState>())))
            {
                await Send(2,LocalEntryPackets.Mode0(LocalEntryModule.View(character)));
                if(assets.Current(account)&&!LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()))
                    await Send(13,LocalAssetsModule.BagPacket(assets));
            }
            else if(packet.Opcode==120&&account.Phase==LocalEntryPhase.TownReady)
                await Send(2,LocalEntryPackets.Mode3(LocalEntryModule.View(character)));
            return new("SyntheticCoreProjection");
            ValueTask Send(ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
        }
    }
    private sealed class ProjectionHarness:IAsyncDisposable
    {
        public GameSession Owner {get;}=new(8,new ProjectionExecutor());
        public DateTimeOffset Clock {get;set;}=Now;
        private LocalChannelKind Kind {get;init;}
        public ushort? FailOpcode {get;set;}
        public List<WirePacket> Frames {get;}=[];
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalAssetsSnapshot Assets=>Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        private readonly Dictionary<ushort,IFrameHandler> _routes;
        private readonly RouteContext _context;
        private ushort _sequence;
        private ProjectionHarness()
        {
            var core=new CoreProjection();
            var routes=new ushort[]{4,120,143,1715}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
                new(TransportKind.Game,PacketDirection.ClientToServer,1,op),core));
            _routes=LocalCrystalContractModule.Routes(LocalPremiumModule.Routes(routes,()=>Clock),()=>Clock)
                .ToDictionary(route=>route.Key.Opcode,route=>route.Value);
            _context=new(Owner,(raw,_)=>
            {
                var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
                if(FailOpcode==frame.Opcode){FailOpcode=null;throw new IOException("Synthetic complete send failure");}
                Frames.Add(frame);return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
        }
        public static async Task<ProjectionHarness> Create(LocalEntryPhase phase=LocalEntryPhase.Selected,LocalChannelKind kind=LocalChannelKind.Town)
        {
            var h=new ProjectionHarness {Kind=kind};
            var character=new LocalCharacter(3,0,"CrystalHost",0,22,0,0,new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,38,0,0,0,0,0,"")
                {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true){CrystalContractSelection=5}};
            var premium=LocalAccountPremium.Empty with {CrystalExpiresAt=Now.ToUnixTimeSeconds()+60};
            var account=new LocalAccountSnapshot("local",h.Owner.Id,1,phase,[character],character){Premium=premium};
            await h.Set(account,new(h.Owner.Id,1,character.Id,character.Revision,[]){Premium=premium});return h;
        }
        public async Task Set(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelState? channel=null)
        {await Owner.SubmitAsync(new SetProjection(account,assets,channel??new(Kind)));}
        public Task SetPhase(LocalEntryPhase phase)=>Set(Account with {Phase=phase},Assets);
        public Task SetPremium(long deadline)
        {
            var premium=Account.Premium with {CrystalExpiresAt=deadline};
            return Set(Account with {Premium=premium},Assets with {Premium=premium});
        }
        public async Task Call(ushort opcode)
        {
            Frames.Clear();_sequence++;
            await _routes[opcode].HandleAsync(Packet(opcode,_sequence,[]),_context,default);
        }
        public void Opcodes(params ushort[] expected)
        {
            Check.True(expected.SequenceEqual(Frames.Select(frame=>frame.Opcode)),"Unexpected crystal projection packet sequence");
            foreach(var frame in Frames){Check.Equal((byte)0,frame.Class);Check.Equal(_sequence,frame.Sequence);}
        }
        public ValueTask DisposeAsync()=>Owner.DisposeAsync();
    }
}
