using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private sealed class CountingApcDrops(LocalDungeonDropCatalog actual):ILocalDungeonDropCatalog,ILocalDungeonApcDropCatalog
    {
        public int Calls {get;private set;}
        public string Hash=>actual.Hash;
        public bool SupportsApcIndependent(LocalDungeonState run,LocalDungeonMonster monster)=>actual.SupportsApcIndependent(run,monster);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return actual.Roll(run,actor,monster);}
    }
    private static async Task ApcIndependentTcp(bool unknownCommit=false)
    {
        var monster=new LocalDungeonMonster(101,5,0){AiScriptIndex=0};
        var room=new LocalDungeonRoom(0,0,100,[monster,new(102,5,0)]);
        var definition=new LocalDungeonDefinition(3,1,1,0,0,room){Rooms=[room],ResourceHash=Hash};
        var catalog=DungeonDropResourceTests.ApcGenerationCatalog(definition,Equipment);
        var counter=new CountingApcDrops(catalog);
        await using var f=await Fixture.Create(definition:definition,dropCatalog:counter);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"APCDROPS",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] death=Death(402,id);var before=f.Account;
        await SealFailure(f,true);await LocalEntryTests.Send(socket,39,death,20);
        Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);
        Check.Equal(before,f.Account);Check.True(f.Run.DeadActors.IsEmpty&&f.Run.GroundDrops.IsEmpty&&f.Assets.Receipts.IsEmpty);
        Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==38&&t.Payload?.Sequence==20));
        await SealFailure(f,false);
        if(unknownCommit)
        {
            var owner=f.Owner;var snapshot=owner.Snapshot;var oldRun=f.Run;
            f.Faults.LoseNextCommit=true;await LocalEntryTests.Send(socket,39,death,22);
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}
                catch(SocketException){Check.True(true);}
            }
            await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.True(ReferenceEquals(f.Faults.Error,owner.UncertainCommit!.Cause));
            Check.True(ReferenceEquals(snapshot.Get<LocalAccountSnapshot>(),owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
            Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==38&&t.Payload?.Sequence==22));
            using var recovered=await f.Open();await LocalEntryTests.List(recovered);await SelectTown(f,recovered,id,40);
            Check.Equal(0UL,f.Character.Gameplay.Progression.Experience);Check.Equal(1,f.Assets.Receipts.Count);
            Check.True(f.Assets.Items.IsEmpty&&f.Assets.Weapons.IsEmpty);Check.Equal(0L,f.Assets.Gold);Check.Equal(2,counter.Calls);
            var stored=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(oldRun,room,402)];
            var storedInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(stored.Input)!;
            var storedResult=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(stored.Result)!;
            Check.Equal(catalog.Hash,storedResult.ApcIndependentPolicy!.SourceHash);
            LocalDungeonApcDropRules.ValidateCommitted(oldRun,monster,storedInput,storedResult);
            Check.Equal(120U,storedResult.Drops.Single().Reward.Template!.TemplateId);Check.True(stored.Grants.IsEmpty);
            await LocalEntryTests.Send(recovered,43,ItemPickup,44);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(recovered,1,43,44)).Body);
            await Barrier(recovered,45);Check.Equal(0L,await Scalar(f.Database,"SELECT COUNT(*) FROM local_item_assets"));
            return;
        }
        await LocalEntryTests.Send(socket,39,death,22);byte[] notice=(await LocalEntryTests.ReadExpected(socket,0,38,22)).Body;
        await Barrier(socket,23);Check.Equal(135,notice.Length);Check.Equal(2,counter.Calls);
        Check.Equal(0UL,f.Character.Gameplay.Progression.Experience);Check.Equal(0L,f.Assets.Gold);
        var drop=f.Run.GroundDrops.Values.Single();Check.Equal(120U,drop.Reward.Template!.TemplateId);
        Check.Equal((byte)0,drop.Reward.Reinforcement);
        AssertGroundNotice(notice,402,id,0x01920001,1,drop.Reward);
        var receipt=f.Assets.Receipts[drop.DeathKey];
        var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
        var proof=frozen.ApcIndependentPolicy!;Check.Equal(LocalDungeonApcDropRules.Policy,proof.Policy);Check.Equal(catalog.Hash,proof.SourceHash);
        Check.Equal(drop,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,402).Drops.Single());
        foreach(var changed in new[]{frozen with {ApcIndependentPolicy=null},frozen with {ApcIndependentPolicy=proof with {SourceHash=new('F',64)}},
            frozen with {ApcIndependentPolicy=proof with {Policy="unknown"}},frozen with {ApcIndependentPolicy=proof with {SourceHash=null!}},
            frozen with {Drops=[null!]},frozen with {Drops=[drop with {Reward=null!}]},frozen with {ExperienceAward=1},
            frozen with {Drops=[drop with {Reward=new(5)}]}})
        {
            var invalid=f.Assets with {Receipts=f.Assets.Receipts.SetItem(drop.DeathKey,receipt with {Result=JsonSerializer.Serialize(changed)})};
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,invalid,f.Run,room,402));
        }
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
        Check.Equal((byte?)0,input.AiScriptIndex);Check.Equal(101U,input.Code);
        foreach(var changed in new[]{input with {AiScriptIndex=null},input with {Dummy=true},input with {BlocksRoom=false},input with {ExperienceAward=1}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.RequireActorRewardShape(changed,frozen));
        var legacy=frozen with {ApcIndependentPolicy=null,Drops=[],DropRuleHash=""};
        var oldAssets=f.Assets with {Receipts=f.Assets.Receipts.SetItem(drop.DeathKey,receipt with {Result=JsonSerializer.Serialize(legacy)})};
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,oldAssets,f.Run,room,402).Drops.IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalDungeonApcDropRules.Create(f.Run,monster,Hash,[new(1)]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonApcDropRules.ValidateCommitted(f.Run with {PartyMemberCount=2},monster,input,frozen));
        long revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,death,24);Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,24)).Body);
        await Barrier(socket,25);Check.Equal(2,counter.Calls);Check.Equal(revision,f.Character.Revision);
        byte[] core=Core(9,120,drop.Reward.QualitySeed,drop.Reward.Durability);
        await SealFailure(f,true);await LocalEntryTests.Send(socket,43,ItemPickup,26);
        Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,26)).Body);await Barrier(socket,27);
        Check.Equal(revision,f.Character.Revision);Check.True(f.Assets.Items.IsEmpty&&f.Run.GroundDrops.Count==1);await SealFailure(f,false);
        var picked=await Pickup(socket,ItemPickup,28,id,false,0,expectedItemCore:core);
        var item=f.Assets.Items.Single();Check.True(item.InstanceId!=Guid.Empty);Check.Equal(drop.Reward.QualitySeed,item.Attributes.QualitySeed);
        Check.Equal(drop.Reward.Durability,item.Attributes.Durability);Check.True(f.Run.GroundDrops.IsEmpty);
        revision=f.Character.Revision;
        var replay=await Pickup(socket,ItemPickup,30,id,false,0,replay:true,expectedItemCore:core);
        Check.Bytes(picked.Update,replay.Update);Check.Equal(0,picked.Bag.Length);Check.Equal(revision,f.Character.Revision);
        Check.Equal(2,counter.Calls);Check.Equal(2,f.Assets.Receipts.Count);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        var restored=f.Assets.Items.Single();Check.Equal(item.InstanceId,restored.InstanceId);Check.Equal(item.Attributes,restored.Attributes);
        Check.Bytes(item.Raw119.ToArray(),restored.Raw119.ToArray());Check.Equal(2,f.Assets.Receipts.Count);Check.Equal(0UL,f.Character.Gameplay.Progression.Experience);
    }
}

internal static partial class DungeonDropResourceTests
{
    internal static LocalDungeonDropCatalog ApcGenerationCatalog(LocalDungeonDefinition definition,LocalItemTemplate template)
    {
        string row=$"1 {definition.Start.Monsters[0].Code} 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 1\n[list]\n{template.TemplateId} 1\n[/list]\n";
        // A same-numbered MON source and fully enabled ordinary table must not leak into AIC rewards.
        string other=row.Replace("1 101 0","0 101 0",StringComparison.Ordinal).Replace($"{template.TemplateId} 1","999 1",StringComparison.Ordinal);
        var independent=LocalIndependentDropCatalog.Parse("[independent drop]\n"+row+other+"[/independent drop]",[template]);
        var candidate=new LocalDungeonDropCandidate(template.TemplateId,5,1,0,1,template.ResourceHash,template);
        return LocalDungeonDropCatalog.Parse(Common,NativeGround,[candidate],[definition],independentDrops:independent,
            equipmentGeneration:LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n50",DefinitionHash));
    }
}
