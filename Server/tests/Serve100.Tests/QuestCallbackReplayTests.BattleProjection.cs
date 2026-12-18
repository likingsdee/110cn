using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class QuestCallbackReplayTests
{
    private static async Task BattleProjection()
    {
        var quest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc) with
            {Kind=LocalQuestKind.HuntEnemy,Data=[10,0,101,0,3]};
        var rows=Enumerable.Range(200,128).Select(id=>quest with {Id=(ushort)id,Required=[[9000]]})
            .Append(quest).Append(quest with {Id=9000}).ToImmutableArray();
        var catalog=new CountedDirectory(rows);
        await using var session=new GameSession(8,new FoundationExecutor());
        var actor=new LocalCharacter(1,0,"BATTLE",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
                {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(9000,1)}}};
        var assets=new LocalAssetsSnapshot(session.Id,1,1,0,[]);
        actor=LocalQuestsRules.Accept(actor,assets,quest,catalog);
        var room=new LocalDungeonRoom(0,0,100,[new(101,1,0)]);
        var run=new LocalDungeonState(session.Id,1,1,LocalDungeonPhase.Ready,0,[],new(10,1,0,0,0,room)) {RunId=Guid.NewGuid()};
        var sent=new List<WirePacket>();bool fail=false;
        var context=new RouteContext(session,(raw,_)=>
        {
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            if(fail&&frame.Opcode==21)throw new IOException("Synthetic committed battle projection failure");
            sent.Add(frame);return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task Project(uint remaining,ushort sequence)
        {
            actor=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                {Active=actor.Gameplay.Quests.Active.SetItem(100,actor.Gameplay.Quests.Active[100] with {Remaining=[remaining]})}}};
            var account=new LocalAccountSnapshot("local",session.Id,1,LocalEntryPhase.TownReady,[actor],actor);
            var outcome=new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,account,assets,run,402,QuestChanged:true);
            sent.Clear();
            await LocalDungeonCombatModule.ProjectDeathAsync(outcome,catalog,context,sequence,default,drainPending:false);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{38,561,21,356}));
            Check.Bytes(LocalQuestsPackets.Active([new(100,remaining)]),sent[1].Body);
            Check.Bytes(LocalQuestsPackets.Available(actor.Level,rows.Where(q=>q.Id!=9000).Select(q=>q.Id).ToArray()),sent[2].Body);
            Check.Bytes(LocalQuestsPackets.Cleared(actor.Gameplay.Quests.Cleared),sent[3].Body);
        }
        await Project(3,1);int first=catalog.PrerequisiteReads;Check.True(first>0);
        await Project(2,2);Check.Equal(first,catalog.PrerequisiteReads);
        fail=true;await Check.ThrowsAsync<IOException>(()=>Project(1,3));fail=false;
        await Project(1,4);Check.Equal(first,catalog.PrerequisiteReads);
        actor=actor with {Id=2,Level=2};await Project(0,5);
        Check.True(catalog.PrerequisiteReads>first,"Character change retained manual eligibility from the previous actor");
    }
}
