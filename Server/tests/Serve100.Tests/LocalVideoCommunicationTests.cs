using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalVideoCommunicationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Video communication whitelist binds quest connection target NPC and resource shape",SyntheticWhitelist);
        yield return("Video communication routes 362-byte opcode 194 telemetry to client report observation and preserves short call bodies",TelemetrySplit);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Video communication actual PVF keeps only the two mainline remote-meet calls",ActualResources);
    }

    // 合成资源：epic 主线 MeetNpc，单行目标 NPC + 单个前置任务（资源形状与真实
    // 3734/3741 一致，便于逐项做负例）。
    private static LocalQuestDefinition Call(ushort id,int npc,ushort previous)=>LocalQuestCatalog.Parse(id,$"""
        [grade]
        `[epic]`
        [job]
        `[all]`
        [level]
        44 255
        [type]
        `[meet npc]`
        [sub type]
        -1
        [int data]
        {npc}
        [/int data]
        [pre required quest]
        {previous}
        [/pre required quest]
        """);

    private static Task SyntheticWhitelist()
    {
        var call=Call(3734,2000,3733);
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(call));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(Call(3741,2001,3740)));
        // 目标 NPC 与任务连接（前置）必须成对精确匹配：串号、换前置、换任务号都拒绝。
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3734,2001,3733)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3741,2000,3740)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3734,2000,3740)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3735,2000,3733)));
        // 即使任务号/NPC 对得上，资源形状不符也不认（避免未来同形状任务被通信器代完成）。
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Grade="side"}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Parent=1}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Subtype=0}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Kind=LocalQuestKind.SeekAndMeetNpc}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Data=ImmutableArray.Create(2000,2001)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Materials=ImmutableArray.Create(new LocalQuestItemRequirement(3033,1))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Rewards=ImmutableArray.Create(new LocalQuestItemRequirement(3033,1))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Children=ImmutableArray.Create((ushort)3758)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {DestinationDungeons=ImmutableArray.Create(80)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Required=ImmutableArray.Create(ImmutableArray.Create((ushort)3733,(ushort)3732))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {UnsupportedReason="unsupported"}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(null));
        return Task.CompletedTask;
    }

    private static async Task TelemetrySplit()
    {
        var previous=LocalQuestCatalog.Parse(3733,"""
            [grade]
            `[epic]`
            [job]
            `[all]`
            [level]
            1 255
            [type]
            `[meet npc]`
            [sub type]
            -1
            [int data]
            1
            [/int data]
            """);
        var call=Call(3734,2000,3733);
        var call467=Call(3741,2001,3740);
        var previous467=previous with {Id=3740};
        var quests=new LocalGameplayRulesTests.QuestCatalog(previous,call,previous467,call467);
        var combined=new RouteRegistry(new LocalVideoCommunicationModule(quests).Routes(LocalClientReportModule.Routes()));
        var standalone=new RouteRegistry(new LocalVideoCommunicationModule(quests).Routes([]));
        Check.True(combined.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,194),out var handler194));
        Check.True(combined.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,467),out var handler467));
        Check.True(standalone.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,194),out var standalone194));

        byte[] telemetry367=[..new byte[361],0x01,..Convert.FromHexString("01B50D4000")];
        byte[] telemetry382=[..new byte[361],0x04,..new byte[20]];
        // Pre-account 362+5*N periodic telemetry observes cleanly without video-call rejection or reply.
        await using(var unauthenticated=new GameSession(8,new FoundationExecutor()))
        {
            var sent=new List<byte[]>();
            var unauthContext=new RouteContext(unauthenticated,(b,_)=>{sent.Add(b);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            Check.Equal("LocalClientReportObserved",(await handler194.HandleAsync(Packet(194,new byte[362]),unauthContext,default)).Outcome);
            Check.Equal("LocalClientReportObserved",(await handler194.HandleAsync(Packet(194,telemetry367),unauthContext,default)).Outcome);
            Check.Equal("LocalClientReportObserved",(await standalone194.HandleAsync(Packet(194,telemetry382),unauthContext,default)).Outcome);
            Check.Equal("LocalVideoCommunicationRejected",(await handler194.HandleAsync(Packet(194,[]),unauthContext,default)).Outcome);
            Check.Equal(0,sent.Count);
        }

        // Ready town character with active 3734: 362-byte 1:194 still observes without consuming the quest,
        // while short legacy 1:194 and empty 1:467 retain their video-call behavior.
        var bootstrap=new SeedExecutor();
        await using var session=new GameSession(16,bootstrap);
        await using var f=await LocalGmGameTests.New("video-comm-telemetry",session.Id);
        var character=f.Account.Selected!;
        var prerequisiteQuests=LocalQuestState.Empty with
        {
            Cleared=LocalQuestState.Empty.Cleared.SetItem(3733,1).SetItem(3740,1)
        };
        await f.Save(character with {Level=50,Gameplay=character.Gameplay with {Quests=prerequisiteQuests}},f.Assets);
        bootstrap.Account=f.Account;bootstrap.Assets=f.Assets;
        bootstrap.Inner=new LocalQuestsExecutor(f.AssetsStore,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,
            new LocalEntryExecutor(f.EntryStore,new LocalEntryTests.SyntheticTemplates()));
        await session.SubmitAsync(new ObserveFrameCommand("VideoSeed"));
        await session.SubmitAsync(new LocalQuestAcceptCommand(3734));
        await session.SubmitAsync(new LocalQuestAcceptCommand(3741));

        var replies=new List<byte[]>();var outcomes=new List<string>();
        var context=new RouteContext(session,(b,_)=>{replies.Add(b);return ValueTask.CompletedTask;},(o,_)=>{outcomes.Add(o);return ValueTask.CompletedTask;});
        foreach(byte[] body in new[]{new byte[362],telemetry367,telemetry382})
        {
            var observed=await handler194.HandleAsync(Packet(194,body),context,default);
            Check.Equal("LocalClientReportObserved",observed.Outcome);
        }
        Check.Equal(0,replies.Count);
        Check.True(!outcomes.Any(o=>o.StartsWith("LocalVideoCommunication",StringComparison.Ordinal)));
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Active.ContainsKey(3734));

        await Check.ThrowsAsync<ProtocolException>(async()=>await handler194.HandleAsync(Packet(194,new byte[361]),context,default));
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler194.HandleAsync(Packet(194,new byte[363]),context,default));
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler194.HandleAsync(Packet(194,[..new byte[361],0x01,1,2,3,4]),context,default));

        var legacyCompleted=await handler194.HandleAsync(Packet(194,[]),context,default);
        Check.Equal("LocalVideoCommunicationCompleted",legacyCompleted.Outcome);
        Check.Equal((byte)1,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared[3734]);
        Check.True(replies.Count>0);

        replies.Clear();
        var menuCompleted=await handler467.HandleAsync(Packet(467,[]),context,default);
        Check.Equal("LocalVideoCommunicationCompleted",menuCompleted.Outcome);
        Check.Equal((byte)1,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared[3741]);
        Check.True(replies.Count>0);

        replies.Clear();
        var noObjective=await handler194.HandleAsync(Packet(194,[1,0,0,0]),context,default);
        Check.Equal("LocalVideoCommunicationRejected",noObjective.Outcome);
        Check.Equal(0,replies.Count);
    }

    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,7,body),TransportKind.Game,PacketDirection.ClientToServer);

    private sealed record SeedOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"SyntheticSeed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class SeedExecutor:ICommandExecutor
    {
        public LocalAccountSnapshot Account=null!;
        public LocalAssetsSnapshot Assets=null!;
        public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"VideoSeed"}
                ?ValueTask.FromResult(new CommandEffect("VideoSeed",new SeedOutcome(Account,Assets)))
                :Inner.ExecuteAsync(command,context,token);
    }

    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare([3734,3741]);
        var melvin=quests.Get(3734)!;var princess=quests.Get(3741)!;
        Check.True(melvin.UnsupportedReason is null&&princess.UnsupportedReason is null);
        Check.True(melvin.Kind==LocalQuestKind.MeetNpc&&princess.Kind==LocalQuestKind.MeetNpc);
        Check.True(melvin is {Grade:"epic",Parent:0,Subtype:-1});
        Check.True(melvin.Data.SequenceEqual(new[]{2000})&&princess.Data.SequenceEqual(new[]{2001}));
        Check.True(melvin.Required.Length==1&&melvin.Required[0].SequenceEqual(new ushort[]{3733}));
        Check.True(princess.Required.Length==1&&princess.Required[0].SequenceEqual(new ushort[]{3740}));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(melvin));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(princess));
        // 真实 PVF 任务一旦目标 NPC 不符也不认：白名单不依赖“形状巧合”。
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(melvin with {Data=ImmutableArray.Create(2001)}));
        return Task.CompletedTask;
    }
}