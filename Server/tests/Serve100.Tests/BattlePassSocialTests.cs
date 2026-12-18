using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BattlePassSocialTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass social exact mode auxiliary and opaque prefix boundaries",Wire);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Battle Pass social query allows scene transitions while actions retain owner town season checks",Route);
    }
    private static byte[] Body(byte mode,byte auxiliary=0)
    {
        var body=Enumerable.Repeat((byte)0xA5,15).ToArray();body[13]=mode;body[14]=auxiliary;return body;
    }
    private static Task Wire()
    {
        foreach(var (mode,aux) in new (byte,byte)[]{(0,0),(1,0),(1,1),(1,2),(2,0)})
            Check.Equal((mode,aux),LocalBattlePassPackets.ReadSocial(Body(mode,aux)));
        foreach(var bad in new[]{Body(0,1),Body(1,3),Body(2,1),Body(3),Body(2)[..14],Body(2).Append((byte)0).ToArray()})
            Check.Throws<ProtocolException>(()=>LocalBattlePassPackets.ReadSocial(bad));
        Check.Bytes(new byte[8],LocalBattlePassPackets.EmptySocial());
        return Task.CompletedTask;
    }
    private sealed class Items:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed record Set(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState? Run=null,LocalTownRecovery? Recovery=null):SessionCommand;
    private sealed record FixtureOutcome(Set Input):IModuleOutcome
    {public string Status=>"fixture";public ImmutableArray<IModuleState> StateChanges=>[Input.Account,Input.Assets,Input.Run??LocalDungeonState.Empty,Input.Recovery??LocalTownRecovery.Empty];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public LocalBattlePassDefinition? Definition {get;set;}
        public int SocialReads {get;private set;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Set set)return ValueTask.FromResult(new CommandEffect("fixture",new FixtureOutcome(set)));
            if(command is LocalBattlePassSocialReadCommand)SocialReads++;
            return new LocalBattlePassExecutor(Fixture.AssetsStore,Definition,new Items(),new FoundationExecutor()).ExecuteAsync(command,context,token);
        }
    }
    private static WirePacket Packet(byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1772,7,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static async Task Route()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var bootstrap=new Bootstrap{Fixture=f};await using var session=new GameSession(8,bootstrap);
        await f.Reconnect(session.Id);
        var definition=new LocalBattlePassDefinition(new string('A',64),1,2,3,
            ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty,Enumerable.Repeat(1000,100).ToImmutableArray())
            {Schedule=new(1,int.MaxValue)};
        bootstrap.Definition=definition;
        var handler=LocalBattlePassModule.Routes([],()=>bootstrap.Definition).Single(r=>r.Key.Opcode==1772).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);

        // A session without its published account must not receive social state.
        await LeaseRejected(Body(2));
        await session.SubmitAsync(new Set(f.Account,f.Assets));
        string facts=await f.ReadFactsAsync();var premium=f.Account.Premium;long revision=f.Assets.Revision;
        const string passRows="SELECT COUNT(*) FROM local_account_battle_pass WHERE account='local'";
        Check.Equal(0L,Convert.ToInt64(await f.ReadMySqlScalarAsync(passRows)));
        await handler.HandleAsync(Packet(Body(2)),context,default);
        Check.Equal(2,frames.Count);State(frames[0]);Ack(frames[1],true);frames.Clear();
        foreach(var (mode,aux) in new (byte,byte)[]{(0,0),(1,0),(1,1),(1,2),(0,0)})
        {
            var result=await handler.HandleAsync(Packet(Body(mode,aux)),context,default);
            Check.Equal("LocalBattlePassSocialRejected",result.Outcome);Check.Equal(3,frames.Count);
            State(frames[0]);Ack(frames[1],false);Check.Equal((ushort)488,frames[2].Opcode);
            Check.Bytes(LocalServerNoticePackets.Announcement(mode==0?"当前没有可助力的冒险团好友":"收到的助力次数不足"),frames[2].Body);
            frames.Clear();
        }
        int reads=bootstrap.SocialReads;
        foreach(var invalid in new[]{Body(0,1),Body(1,3),Body(2)[..14]})
        {
            await handler.HandleAsync(Packet(invalid),context,default);
            Check.Equal(1,frames.Count);Ack(frames[0],false);frames.Clear();
        }
        Check.Equal(reads,bootstrap.SocialReads);

        // Captured C1772 mode 2 is a read, including while a dungeon starts loading.
        byte[] capturedQuery=Convert.FromHexString("070000000000000000000000000200");
        var loading=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Loading,65534,[])
            {RunId=Guid.NewGuid(),RequestedDungeon=7115};
        var recovery=new LocalTownRecovery(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,Guid.NewGuid());
        foreach(var scene in new[]{
            new Set(f.Account with {Phase=LocalEntryPhase.Selected},f.Assets),
            new Set(f.Account with {Phase=LocalEntryPhase.TownLoading},f.Assets),
            new Set(f.Account,f.Assets,loading),
            new Set(f.Account,f.Assets,Recovery:recovery),
            new Set(f.Account,f.Assets,loading,recovery)})
        {
            // Asset reads fence the persisted entry phase as well as owner/epoch.
            // Prepare the actual scene phase before publishing the test snapshot.
            if(f.Account.Phase!=scene.Account.Phase)
            {
                using var write=await f.EntryStore.PrepareSaveAsync(f.Account,scene.Account,false,default);
                write.Commit();f.Account=write.Proposed;
            }
            await session.SubmitAsync(scene);
            Check.True(!LocalAssetsRules.CanMove(scene.Account,scene.Run,scene.Recovery));
            var result=await handler.HandleAsync(Packet(capturedQuery),context,default);
            Check.Equal("LocalBattlePassSocialRead",result.Outcome);
            Check.Equal(2,frames.Count);State(frames[0]);Ack(frames[1],true);frames.Clear();
            foreach(var (mode,aux) in new (byte,byte)[]{(0,0),(1,0),(1,1),(1,2)})
                await Rejected(Body(mode,aux));
            foreach(var command in new SessionCommand[]{new LocalBattlePassClaimCommand(new(0,0,1)),
                new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Daily,1),new LocalBattlePassShopVisitCommand()})
            {
                var effect=await session.SubmitAsync(command);
                var outcome=effect.Outcome as LocalBattlePassOutcome;
                Check.Equal("Rejected",outcome?.Status);
                Check.True(outcome?.Reason?.StartsWith($"Battle Pass requires a ready town: phase={scene.Account.Phase},",StringComparison.Ordinal)==true,
                    outcome?.Reason??"Missing town refusal reason");
                Check.True(outcome!.StateChanges.IsEmpty);
            }
            Check.Equal(scene.Account,session.Snapshot.Get<LocalAccountSnapshot>());
            Check.Equal(scene.Assets,session.Snapshot.Get<LocalAssetsSnapshot>());
            Check.Equal(scene.Run??LocalDungeonState.Empty,session.Snapshot.Get<LocalDungeonState>());
            Check.Equal(scene.Recovery??LocalTownRecovery.Empty,session.Snapshot.Get<LocalTownRecovery>());
        }
        foreach(var phase in new[]{LocalEntryPhase.Authenticated,LocalEntryPhase.CharacterList})
        {
            await session.SubmitAsync(new Set(f.Account with {Phase=phase},f.Assets));
            await Rejected(Body(2));await Rejected(Body(0));
        }
        await session.SubmitAsync(new Set(f.Account with {Phase=LocalEntryPhase.Selected,Selected=null},f.Assets));
        await Rejected(Body(2));
        await session.SubmitAsync(new Set(f.Account,f.Assets));
        foreach(var schedule in new[]{LocalBattlePassSchedule.Disabled,new LocalBattlePassSchedule(1,2),
            new LocalBattlePassSchedule(DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds(),DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds())})
        {
            bootstrap.Definition=definition with {Schedule=schedule};
            await Rejected(Body(2));await Rejected(Body(1));
        }
        bootstrap.Definition=null;
        await Rejected(Body(2));await Rejected(Body(0));
        bootstrap.Definition=definition;
        Check.Equal(facts,await f.ReadFactsAsync());
        var cold=await f.ColdMySqlStoreAsync();var saved=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(revision,saved.Revision);Check.Equal(premium,saved.Premium);
        Check.Equal(0L,Convert.ToInt64(await f.ReadMySqlScalarAsync(passRows)));

        // The original session still holds its old snapshot after persistent takeover.
        await f.Reconnect(Guid.NewGuid());
        await LeaseRejected(Body(2));await LeaseRejected(Body(0));
        Check.Equal(facts,await f.ReadFactsAsync());
        Check.Equal(0L,Convert.ToInt64(await f.ReadMySqlScalarAsync(passRows)));

        async Task Rejected(byte[] body)
        {
            await handler.HandleAsync(Packet(body),context,default);
            Check.Equal(1,frames.Count);Ack(frames[0],false);frames.Clear();
        }
        async Task LeaseRejected(byte[] body)
        {
            bool rejected=false;
            try{await handler.HandleAsync(Packet(body),context,default);}catch(ProtocolException){rejected=true;}
            Check.True(rejected);Check.Equal(0,frames.Count);
        }
        static void State(WirePacket frame)
        {Check.Equal((ushort)1863,frame.Opcode);Check.Equal((byte)0,frame.Class);Check.Bytes(new byte[8],frame.Body);}
        static void Ack(WirePacket frame,bool success)
        {Check.Equal((ushort)1772,frame.Opcode);Check.Equal((byte)1,frame.Class);Check.Bytes(success?new byte[]{1}:new byte[]{0,0,0},frame.Body);}
    }
}
