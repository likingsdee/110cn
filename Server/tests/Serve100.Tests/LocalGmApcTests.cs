using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGmApcTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM APC defaults factions independent wire and invalid arguments",Grammar);
        yield return("GM APC owner scene allocation repeated summons and reward-free death",Spawn);
    }
    private static Task Grammar()
    {
        Check.True(LocalGmParser.TryParse("//apc 5409",out var defaulted,out _));
        Check.Equal(-1,defaulted!.Level);Check.Equal(LocalGmApcFaction.Friendly,defaulted.Faction);
        foreach(var (name,faction) in new[]{("友方",0),("friend",0),("friendly",0),("0",0),("中立",1),("neutral",1),("1",1),("敌方",2),("enemy",2),("2",2)})
        {
            Check.True(LocalGmParser.TryParse("//apc 5409 -1 "+name,out var request,out _));
            Check.Equal((LocalGmApcFaction)faction,request!.Faction);
        }
        foreach(string text in new[]{"//apc","//apc 0","//apc 80001","//apc -1","//apc 5409 0","//apc 5409 -2","//apc 5409 101",
            "//apc 5409 60 3","//apc 5409 60 enemies","//apc 5409 60 0 extra","//apc 5409 enemy","//apc 5409\t60"})
            Check.True(!LocalGmParser.TryParse(text,out _,out _),text);
        Check.Bytes(Convert.FromHexString("415043319201211500003C020102"),LocalGmPackets.Apc(402,5409,60,2,1,2));
        Check.Throws<ProtocolException>(()=>LocalGmPackets.Apc(401,5409,60,0,0,0));
        Check.Throws<ProtocolException>(()=>LocalGmPackets.Apc(402,5409,60,3,0,0));
        Check.Bytes(Convert.FromHexString("2D4E0000"),LocalGmPackets.Feedback("中"));
        return Task.CompletedTask;
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>99;}
    private static async Task Spawn()
    {
        var f=await LocalGmGameTests.New("apc");var before=f.Assets;
        var quests=new LocalGameplayRulesTests.QuestCatalog();var drops=new LocalGmGameTests.Drops();
        var combat=new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true,drops);
        LocalGmExecutor Executor(bool enabled=true,LocalGmPolicy? policy=null)=>new(f.Store,quests,_=>null,policy??new(["local"]),combat,
            apcs:id=>id==5409?new(id,new('A',64)):null,delegatedCombat:enabled);
        var space=new LocalDungeonActorSpace(f.Account.OwnerGuid,500);
        CommandContext Context()=>new(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
            .Add(typeof(LocalDungeonState),f.Run??LocalDungeonState.Empty).Add(typeof(LocalDungeonActorSpace),space)));
        async Task<LocalGmOutcome> Summon(string text,LocalGmExecutor? executor=null)
        {
            var effect=await (executor??Executor()).ExecuteAsync(new LocalGmCommand(text,Guid.NewGuid().ToString("N")),Context(),default);
            Check.True(effect.Prepared is null);var outcome=(LocalGmOutcome)effect.Outcome!;
            if(outcome.ApcRun is {} run)f.Run=run;if(outcome.ApcSpace is {} next)space=next;return outcome;
        }
        Check.Equal(LocalGmStatus.Rejected,(await Summon("//apc 5409")).Result);
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,3)]){PassiveObjectCodes=[500]};
        var other=room with {X=1};
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room,other],ResourceHash=new('D',64)};
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],definition)
        {RunId=Guid.NewGuid(),Room=room,RewardLevel=1,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        Check.Equal(LocalGmStatus.Forbidden,(await Summon("//apc 5409",Executor(policy:new([])))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Summon("//apc 5409",Executor(false))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Summon("//apc 123")).Result);
        var good=f.Run;f.Run=good with {InCinematicLayer=true};Check.Equal(LocalGmStatus.Rejected,(await Summon("//apc 5409")).Result);
        f.Run=good with {InitializedRooms=[]};Check.Equal(LocalGmStatus.Rejected,(await Summon("//apc 5409")).Result);f.Run=good;
        var first=await Summon("//apc 5409");Check.Equal(LocalGmStatus.ApcSpawned,first.Result);
        Check.Equal((ushort)501,first.Apc!.Actor);Check.Equal(f.Account.Selected.Level,first.Apc.Level);
        var second=await Summon("//apc 5409 60 enemy");Check.Equal((ushort)502,second.Apc!.Actor);Check.Equal((byte)60,second.Apc.Level);
        Check.Equal(LocalGmApcFaction.Enemy,second.Apc.Faction);Check.Equal(2,f.Run!.GmApcs.Length);
        byte[] participation=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(participation,402);BinaryPrimitives.WriteUInt16LittleEndian(participation.AsSpan(4),65535);
        participation[30]=1;BinaryPrimitives.WriteUInt16LittleEndian(participation.AsSpan(31),0xF111);
        BinaryPrimitives.WriteUInt16LittleEndian(participation.AsSpan(33),501);participation[35]=1;participation[43]=1;
        Check.Equal((ushort)501,LocalDungeonCombatRules.ReportedCompanion(f.Run,new(402,65535,participation.ToImmutableArray())));
        BinaryPrimitives.WriteUInt16LittleEndian(participation.AsSpan(33),502);
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(f.Run,new(402,65535,participation.ToImmutableArray())));
        byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,502);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected.Id);
        var death=new LocalDungeonDeathCommand(502,f.Account.Selected.Id,body.ToImmutableArray());
        var killed=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(death,Context(),default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,killed.Result);Check.Equal(0u,killed.ExperienceAward);Check.True(killed.Drops.IsEmpty&&!killed.Run.DungeonCleared);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await combat.ExecuteAsync(death,Context(),default)).Outcome!).Result);
        Check.Equal(0,drops.Rolls);await f.ColdUnchanged(before);
        var current=f.Run;f.Run=current with {Room=other,InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await combat.ExecuteAsync(death,Context(),default)).Outcome!).Result);f.Run=current;
        // Friendly participation follows only into initialized ordinary rooms;
        // neutral/enemy APCs remain in their original room.
        BinaryPrimitives.WriteUInt16LittleEndian(participation.AsSpan(33),501);
        var assisted=(LocalDungeonCombatOutcome)f.Apply(await combat.ExecuteAsync(new LocalDungeonDeathCommand(402,65535,participation.ToImmutableArray()),Context(),default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,assisted.Result);Check.Equal(99u,assisted.ExperienceAward);
        var moved=f.Run! with {Room=other};
        var laterBody=(byte[])participation.Clone();BinaryPrimitives.WriteUInt32LittleEndian(laterBody,403);
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(moved,new(403,65535,laterBody.ToImmutableArray())));
        moved=moved with {InitializedRooms=moved.InitializedRooms.Add((other.X,other.Y))};
        Check.Equal((ushort)501,LocalDungeonCombatRules.ReportedCompanion(moved,new(403,65535,laterBody.ToImmutableArray())));
        Check.Equal((ushort)501,LocalGmApcRules.Followers(moved).Single().Actor);
        Check.True(!LocalGmApcRules.InRoom(second.Apc,moved));
        Check.True(!LocalGmApcRules.InRoom(first.Apc with {Faction=LocalGmApcFaction.Neutral},moved));
        foreach(var invalid in new[]{moved with {InCinematicLayer=true},moved with {Phase=LocalDungeonPhase.Loading},
            moved with {DeadActors=moved.DeadActors.Add(501)},moved with {InitializedRooms=moved.InitializedRooms.Remove((0,0))}})
            Check.True(!LocalGmApcRules.Followers(invalid).Any());
        Check.Equal(99u,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,moved,room,402).ExperienceAward);
        using(var takeover=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        Check.Equal(LocalGmStatus.LeaseLost,(await Summon("//apc 5409")).Result);
    }
}
