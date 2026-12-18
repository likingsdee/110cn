using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildGrowthHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild growth Host wraps only explicit donation chat and preserves full native body metadata",Chat);
        yield return("Guild member expansion chat binds each requested capacity and shows committed capacity and real point balance",ExpansionChat);
        yield return("Guild growth Host uses exact native ACKs and only affected cargo and personal projections",Native);
        yield return("Guild hall upgrade accepts exact C1762, normalizes unrelated bytes and projects the native result",HallUpgrade);
        yield return("Guild growth rejection notices distinguish readiness, payment rules and persistence",RejectionNotices);
        yield return("Guild queries and lifecycle projections preserve distinct fund reform and purchased content state",Projection);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed class Executor:ICommandExecutor
    {
        public readonly List<LocalGuildGrowthCommand> Commands=[];
        public Func<LocalGuildGrowthCommand,LocalAccountSnapshot,LocalAssetsSnapshot,LocalGuildGrowthOutcome>? Respond;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed seed)return ValueTask.FromResult(new CommandEffect("GuildGrowthHostSeed",new LocalSocialOutcome("Seeded",
                [seed.Account,seed.Assets,new LocalChannelState(LocalChannelKind.Town,true)])));
            var request=(LocalGuildGrowthCommand)command;Commands.Add(request);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var outcome=Respond?.Invoke(request,account,assets)??new(LocalGuildGrowthStatus.Rejected,account);
            return ValueTask.FromResult(new CommandEffect("LocalGuildGrowth",outcome));
        }
    }
    private sealed class Fallback:IFrameHandler
    {
        public int Count;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {Count++;return ValueTask.FromResult(new RouteResult("OriginalChat"));}
    }
    private static async Task Chat()
    {
        var executor=new Executor();await using var session=new GameSession(16,executor);var (account,assets,guild)=Fixture(session.Id);
        await session.SubmitAsync(new Seed(account,assets));var frames=new List<WirePacket>();var fallback=new Fallback();
        var original=new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,17),fallback);
        var routes=LocalGuildGrowthModule.Routes([original]).ToArray();var handler=routes.Single(r=>r.Key.Opcode==17).Value;
        Check.True(routes.Select(r=>r.Key.Opcode).ToHashSet().SetEquals(new ushort[]{17,73,265,346,753,1762}));
        var context=Context(session,frames) with{NativeRequestPosition=65553,NativeRequestIsNew=true};
        executor.Respond=(request,current,before)=>Accepted(current,before,guild,request.Opcode,request.Argument);
        var request=Packet(17,17,ChatBody("/公会捐献 1000"));await handler.HandleAsync(request,context,default);
        var command=executor.Commands.Single();Check.Equal((ushort)346,command.Opcode);Check.Equal(1000U,command.Argument);
        Check.Equal((ushort)17,command.Sequence);Check.Equal<long?>(65553,command.NativeRequestPosition);Check.Equal<bool?>(true,command.NativeRequestIsNew);
        Check.Equal("wire:17:"+Convert.ToHexString(request.Body),command.NativeInput);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{17,70,13,488}));Check.Bytes([1],frames[0].Body);
        Check.True(Notice(frames[^1].Body).Contains("本服兼容金币基金余额：1000金币",StringComparison.Ordinal));
        Check.True(frames.All(p=>p.Opcode!=346));Check.Equal(0,fallback.Count);
        frames.Clear();await handler.HandleAsync(Packet(17,18,ChatBody("/公会捐献 １０００")),context with{NativeRequestPosition=65554},default);
        Check.Equal(1000U,executor.Commands[^1].Argument);
        int commands=executor.Commands.Count;
        foreach(string invalid in new[]{"/公会捐献 -1000","/公会捐献 2147483648","/公会捐献 0","/公会捐献 一千"})
        {frames.Clear();await handler.HandleAsync(Packet(17,19,ChatBody(invalid)),context with{NativeRequestPosition=65555},default);Check.Equal((byte)0,frames.Single(p=>p.Class==1).Body[0]);Check.True(frames.All(p=>p.Opcode is 17 or 488));}
        Check.Equal(commands,executor.Commands.Count);
        foreach(string ordinary in new[]{"你好","我说 /公会捐献 1000","/公会捐献 1000 谢谢"," /公会捐献 1000","/公会捐献"})
        {frames.Clear();Check.Equal("OriginalChat",(await handler.HandleAsync(Packet(17,20,ChatBody(ordinary)),context,default)).Outcome);Check.Equal(0,frames.Count);}
        await handler.HandleAsync(Packet(17,21,ChatBody("/公会捐献 1000",1)),context,default);
        Check.Equal(6,fallback.Count);Check.Equal(commands,executor.Commands.Count);
        var changed=command with{NativeInput="wire:17:0000"};Check.True(!LocalGuildGrowthRules.SameRequest(command,changed));
        Check.True(LocalGuildGrowthRules.SameRequest(command,command with{NativeRequestIsNew=false}));
    }
    private static async Task HallUpgrade()
    {
        var executor=new Executor();await using var session=new GameSession(16,executor);
        var (account,assets,guild)=Fixture(session.Id);
        await session.SubmitAsync(new Seed(account,assets));
        var frames=new List<WirePacket>();
        var context=Context(session,frames) with{NativeRequestPosition=39,NativeRequestIsNew=true};
        var handler=LocalGuildGrowthModule.Routes().Single(row=>row.Key.Opcode==1762).Value;
        byte[] request=new byte[69];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(13),1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(17),400001060);
        request[0]=0xff;request[12]=0xc1;
        executor.Respond=(command,current,before)=>Accepted(current,before,guild,command.Opcode,command.Argument)
            with{Hall=new(0,10,0,[..Enumerable.Range(0,8).Select(i=>new LocalGuildHallNpcView((uint)(400001060+i),1,i==0?2000432000:0))])};
        await handler.HandleAsync(Packet(1762,39,request),context,default);
        Check.Equal(400001060U,executor.Commands.Single().Argument);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{1762,70,1819}));
        Check.Bytes([1,1,0,0,0,0,0,0,0],frames[0].Body);
        Check.Equal(128,frames[2].Body.Length);
        var original=executor.Commands[0];
        request[0]=3;request[12]=0;
        frames.Clear();
        await handler.HandleAsync(Packet(1762,39,request),context with{NativeRequestIsNew=false},default);
        Check.True(LocalGuildGrowthRules.SameRequest(original,executor.Commands[1]));
        executor.Respond=(command,current,before)=>new(LocalGuildGrowthStatus.Rejected,current,Reason:"Guild guardian upgrade resources are insufficient")
            {GuardianRequirements=new(0,10,0,10,77,100000,0,1)};
        frames.Clear();
        await handler.HandleAsync(Packet(1762,39,request),context,default);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{1762,488}));
        Check.Bytes([1,1,0,0,0,22,0,0,0],frames[0].Body);
        Check.True(Notice(frames[1].Body).Contains("公会资金现有77，需100000",StringComparison.Ordinal));
        Check.True(Notice(frames[1].Body).Contains("纯粹的结晶体现有0，需1",StringComparison.Ordinal));
        executor.Respond=(command,current,before)=>new(LocalGuildGrowthStatus.Rejected,current,Reason:"Guild guardian upgrade level requirement is unmet")
            {GuardianRequirements=new(0,3,0,10,0,100000,0,1)};
        frames.Clear();
        await handler.HandleAsync(Packet(1762,39,request),context,default);
        Check.True(Notice(frames[1].Body).Contains("当前为初级公会Lv.3，需要初级公会Lv.10",StringComparison.Ordinal));
        executor.Respond=(command,current,before)=>new(LocalGuildGrowthStatus.Rejected,current,Reason:"Guild guardian upgrade is at maximum level");
        frames.Clear();
        await handler.HandleAsync(Packet(1762,39,request),context,default);
        Check.True(Notice(frames[1].Body).Contains("守护石已达到最高等级",StringComparison.Ordinal));
        int calls=executor.Commands.Count;
        request[13]=2;
        frames.Clear();
        await handler.HandleAsync(Packet(1762,39,request),context,default);
        Check.Equal(calls,executor.Commands.Count);
        request[13]=1;request[^1]=1;
        frames.Clear();
        await handler.HandleAsync(Packet(1762,39,request),context,default);
        Check.Equal(calls,executor.Commands.Count);
        Check.Bytes([0,0,0],frames[0].Body);
    }
    private static async Task Native()
    {
        var executor=new Executor();await using var session=new GameSession(16,executor);var (account,assets,guild)=Fixture(session.Id);
        await session.SubmitAsync(new Seed(account,assets));var frames=new List<WirePacket>();
        var context=Context(session,frames) with{NativeRequestPosition=31,NativeRequestIsNew=true,
            OnlinePeers=()=>throw new InvalidOperationException("Guild growth N70 queried online members")};
        var routes=LocalGuildGrowthModule.Routes().ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        executor.Respond=(request,current,before)=>Accepted(current,before,guild,request.Opcode,request.Argument);
        await routes[753].HandleAsync(Packet(753,31,new PacketWriter().U32(16).Bytes()),context,default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{753,70}));Check.Bytes([1,0,16,0,0,0],frames[0].Body);
        Check.Equal("wire:753:10000000",executor.Commands[^1].NativeInput);
        Check.Equal<ushort?>(null,executor.Commands[^1].ExpectedMemberCapacity);
        frames.Clear();await routes[753].HandleAsync(Packet(753,32,new PacketWriter().U32(11).Bytes()),context with{NativeRequestPosition=32},default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{753,70,237}));Check.True(frames.All(p=>p.Opcode!=13));
        frames.Clear();int calls=executor.Commands.Count;
        await routes[346].HandleAsync(Packet(346,33,new PacketWriter().I32(-1).Bytes()),context with{NativeRequestPosition=33},default);
        Check.Equal(calls,executor.Commands.Count);Check.Bytes([0,0,0],frames[0].Body);Check.True(frames.All(p=>p.Opcode is 346 or 488));
        frames.Clear();await routes[346].HandleAsync(Packet(346,34,new PacketWriter().I32(1000).Bytes()),context with{NativeRequestPosition=34},default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{346,70,13,488}));Check.Bytes([1],frames[0].Body);
        Check.Equal("wire:346:E8030000",executor.Commands[^1].NativeInput);
        executor.Respond=(request,current,before)=>
        {
            var member=current.Selected!;member=member with{Gameplay=member.Gameplay with{Guild=member.Gameplay.Guild! with{Grade=5}}};
            var demoted=current with{Selected=member,Characters=current.Characters.Select(c=>c.Id==member.Id?member:c).ToImmutableArray()};
            return Accepted(demoted,before,guild with{Members=guild.Members.Select(m=>m with{Grade=5}).ToImmutableArray()},753,11)
                with{Result=LocalGuildGrowthStatus.Replayed};
        };
        frames.Clear();await routes[753].HandleAsync(Packet(753,32,new PacketWriter().U32(11).Bytes()),context with{NativeRequestPosition=32,NativeRequestIsNew=false},default);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{753,70}));
        executor.Respond=(request,current,before)=>new(LocalGuildGrowthStatus.Rejected,current);
        foreach(ushort opcode in new ushort[]{73,265})
        {frames.Clear();await routes[opcode].HandleAsync(Packet(opcode,35,[]),context with{NativeRequestPosition=35},default);Check.Bytes([0,0,0],frames[0].Body);Check.Equal(opcode,executor.Commands[^1].Opcode);}
    }
    private static async Task RejectionNotices()
    {
        var executor=new Executor();await using var session=new GameSession(16,executor);
        var (account,assets,_)=Fixture(session.Id);var frames=new List<WirePacket>();
        var context=Context(session,frames) with{OnlinePeers=()=>throw new InvalidOperationException("Private rejection enumerated peers")};
        var original=new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,17),new Fallback());
        var routes=LocalGuildGrowthModule.Routes([original]).ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        async Task Verify(ushort opcode,byte[] body,string expected)
        {
            frames.Clear();await routes[opcode].HandleAsync(Packet(opcode,37,body),context,default);
            Check.True(frames.Select(f=>(f.Class,f.Opcode,f.Sequence)).SequenceEqual(new[]{((byte)1,opcode,(ushort)37),((byte)0,(ushort)488,(ushort)37)}));
            Check.Bytes([0,0,0],frames[0].Body);Check.True(Notice(frames[1].Body).Contains(expected,StringComparison.Ordinal),Notice(frames[1].Body));
        }
        await Verify(17,ChatBody("/公会捐献 1000"),"角色尚未就绪");
        Check.Equal(0,executor.Commands.Count);
        await session.SubmitAsync(new Seed(account,assets));
        executor.Respond=(request,current,before)=>new(LocalGuildGrowthStatus.Rejected,current,Reason:"Guild points are insufficient");
        await Verify(17,ChatBody("/公会扩容 500",6),"公会点不足");
        await Verify(753,new PacketWriter().U32(16).Bytes(),"公会点不足");
        executor.Respond=(request,current,before)=>new(LocalGuildGrowthStatus.PersistenceFailure,current,Reason:"Commit rolled back");
        await Verify(346,new PacketWriter().I32(1000).Bytes(),"保存");
        executor.Respond=(request,current,before)=>new(LocalGuildGrowthStatus.Rejected,current,Reason:"Guild growth payment rule is not yet verified for this command");
        await Verify(73,[],"尚未开放");
    }
    private static async Task ExpansionChat()
    {
        var executor=new Executor();await using var session=new GameSession(16,executor);var (account,assets,guild)=Fixture(session.Id);
        await session.SubmitAsync(new Seed(account,assets));var frames=new List<WirePacket>();var fallback=new Fallback();
        var original=new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,17),fallback);
        var handler=LocalGuildGrowthModule.Routes([original]).Single(row=>row.Key.Opcode==17).Value;
        executor.Respond=(request,current,before)=>
        {
            var result=Accepted(current,before,guild,request.Opcode,request.Argument);
            var progress=result.Progress! with{MemberCapacity=1000,GuildPoints=123456};
            return result with{Progress=progress,Guild=result.Guild! with{Progress=progress}};
        };
        foreach(var (text,capacity,id,kind) in new[]{("500",500,16,3),("700",700,17,6),("１０００",1000,18,3)})
        {
            frames.Clear();var packet=Packet(17,37,ChatBody("/公会扩容 "+text,(byte)kind));
            var context=Context(session,frames) with{NativeRequestPosition=65573,NativeRequestIsNew=true};
            await handler.HandleAsync(packet,context,default);var command=executor.Commands[^1];
            Check.Equal((ushort)753,command.Opcode);Check.Equal((uint)id,command.Argument);Check.Equal<ushort?>((ushort)capacity,command.ExpectedMemberCapacity);
            Check.Equal("wire:17:"+Convert.ToHexString(packet.Body),command.NativeInput);
            Check.Equal<long?>(65573,command.NativeRequestPosition);Check.Equal((ushort)37,command.Sequence);
            Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{17,70,488}));Check.Bytes([1],frames[0].Body);
            Check.True(Notice(frames[^1].Body).Contains("当前会员容量：1000人，公会点余额：123456",StringComparison.Ordinal));
        }
        int commands=executor.Commands.Count;
        foreach(string text in new[]{"0","300","501","-500","2147483648","五百"})
        {
            frames.Clear();await handler.HandleAsync(Packet(17,38,ChatBody("/公会扩容 "+text)),Context(session,frames),default);
            Check.Bytes([0,0,0],frames[0].Body);Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{17,488}));
        }
        Check.Equal(commands,executor.Commands.Count);
        foreach(string text in new[]{"/公会扩容","/公会扩容 500 谢谢","请 /公会扩容 500"," /公会扩容 500"})
        {frames.Clear();Check.Equal("OriginalChat",(await handler.HandleAsync(Packet(17,39,ChatBody(text)),Context(session,frames),default)).Outcome);Check.Equal(0,frames.Count);}
        await handler.HandleAsync(Packet(17,39,ChatBody("/公会扩容 500",1)),Context(session,frames),default);
        Check.Equal(5,fallback.Count);Check.Equal(commands,executor.Commands.Count);
    }
    private static Task Projection()
    {
        var (_,_,guild)=Fixture(Guid.NewGuid());
        guild=guild with{Progress=guild.Progress with{LegacyGoldFund=1000,PublicFunds=77,Experience=123,PurchasedContents=ImmutableHashSet.Create(16U,11U),MemberCapacity=500}};
        var view=LocalGuildModule.Decorate(new(guild.Id,guild.Name,guild.Mark,[]),guild);
        Check.Equal(1000U,view.LegacyFund);Check.Equal(77U,view.Reform!.PublicFunds);Check.Equal(123UL,view.Reform.Experience);
        Check.Equal(0U,view.Reform.Class);Check.Equal(1U,view.Reform.Level);Check.Equal(0U,view.Reform.TodayGuildExperience);Check.Equal(0U,view.Reform.GuildCrystal);
        Check.True(view.Contents.Select(c=>c.Id).SequenceEqual(new byte[]{11,16}));Check.True(view.Contents.All(c=>c.State04==0&&c.State08==0&&c.State0C==0));
        var method=typeof(LocalGuildLifecycleModule).GetMethod("View",BindingFlags.NonPublic|BindingFlags.Static)!;
        var restored=(LocalGuildView)method.Invoke(null,[guild,new Dictionary<string,RouteContext>()])!;
        Check.Equal(view.LegacyFund,restored.LegacyFund);Check.Equal(view.Reform,restored.Reform);Check.True(restored.Contents.SequenceEqual(view.Contents));
        return Task.CompletedTask;
    }
    private static LocalGuildGrowthOutcome Accepted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGuildSnapshot guild,ushort opcode,uint argument)
    {
        bool personal=opcode==346;var nextAssets=personal?assets with{Gold=assets.Gold-argument,Revision=assets.Revision+1}:assets;
        var next=personal?LocalAssetsRules.ProposedGameplayAccount(account,assets,account.Selected!,nextAssets):account;
        var progress=guild.Progress with{LegacyGoldFund=personal?argument:0,PurchasedContents=opcode==753?ImmutableHashSet.Create(argument):ImmutableHashSet<uint>.Empty};
        return new(LocalGuildGrowthStatus.Changed,next,nextAssets,guild with{Progress=progress},progress,new(guild.Id,0,opcode==753&&argument==11?(ushort)24:(ushort)8,[]),Apply:true)
            {PersonalChanged=personal,CargoChanged=opcode==753&&argument==11};
    }
    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalGuildSnapshot Guild) Fixture(Guid owner)
    {
        var character=new LocalCharacter(2,0,"Cinema",0,22,1,0,new(ImmutableDictionary<string,long>.Empty),1,0,1,1,1,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with{Initialized=true,Progression=LocalProgressionState.Empty with{Hp=100},Guild=new(7,"Alpha",1,1)}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        return(account,new(owner,1,2,0,[]){Gold=10000000},new(7,"Alpha",1,[new(2,"Cinema",0,0,22,1)]));
    }
    internal static RouteContext Context(GameSession session,List<WirePacket> frames)=>new(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
    internal static WirePacket Packet(ushort opcode,ushort sequence,byte[] body)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
    internal static byte[] ChatBody(string text,byte kind=3)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);var encoding=Encoding.GetEncoding(54936);
        var writer=new PacketWriter().U8(kind).U16(ushort.MaxValue).U32(uint.MaxValue).Block(encoding.GetBytes(text));
        if(LocalChatPackets.NamesTarget(kind))writer.Block(encoding.GetBytes("Peer")).U8(1);
        return writer.Bytes();
    }
    private static string Notice(byte[] body)
    {var reader=new PacketReader(body);Check.Equal((byte)0,reader.U8());return Encoding.GetEncoding(936).GetString(reader.Block(4096));}
}
