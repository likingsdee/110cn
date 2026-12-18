using System.Collections.Immutable;
using System.Text;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildChatTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild chat matching100 N65 kind6 includes two conditional flags and complete strings",Wire);
        yield return("Guild chat compatibility reads reject a different guild even when it contains the sender ID",CompatibilityRead);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Guild chat reaches durable members across maps and channels and drops queued messages after leaving",Members);}
    private static Task Wire()
    {
        Check.Bytes(Convert.FromHexString("0600000005000000416C706861010500000048656C6C6F00000000"),LocalChatPackets.Guild("Alpha","Hello"));
        var request=LocalChatPackets.Read(Convert.FromHexString("06FFFF000000000500000048656C6C6F"));
        Check.Equal((byte)6,request.Kind);Check.Equal("Hello",request.Text);Check.True(request.TargetName is null);
        Check.Throws<ProtocolException>(()=>LocalChatPackets.Guild("Alpha",new string('X',256)));
        return Task.CompletedTask;
    }
    private sealed class Templates:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed class LegacyChatRead:ILocalGuildStore
    {
        public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot a,CancellationToken t)
            =>ValueTask.FromResult<LocalGuildSnapshot?>(new(1,"Alpha",1,[new(1,"Fallback",0,0,1,1)]));
        public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot a,string n,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,string n,LocalGuildDefinition d,CancellationToken t)=>throw new NotSupportedException();
    }
    private static async Task CompatibilityRead()
    {
        ILocalGuildStore store=new LegacyChatRead();
        var actor=new LocalCharacter(1,0,"Fallback",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with{Guild=new(2,"Other",1,1)}};
        var account=new LocalAccountSnapshot("cloud:91",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[actor],actor);
        Check.Equal(0,(await store.ReadGuildChatMembersAsync(account,default)).Length);
        actor=actor with{Gameplay=actor.Gameplay with{Guild=new(1,"Alpha",1,1)}};
        Check.True((await store.ReadGuildChatMembersAsync(account with{Selected=actor,Characters=[actor]},default)).SequenceEqual(new ushort[]{1}));
    }
    private sealed class ChatReads(ILocalGuildStore inner):ILocalGuildStore
    {
        public int FullReads;
        public ValueTask<ImmutableArray<ushort>> ReadGuildChatMembersAsync(LocalAccountSnapshot a,CancellationToken t)=>inner.ReadGuildChatMembersAsync(a,t);
        public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot a,CancellationToken t)
        {FullReads++;return inner.ReadGuildAsync(a,t);}
        public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot a,string n,CancellationToken t)=>inner.GuildNameAvailableAsync(a,n,t);
        public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,string n,LocalGuildDefinition d,CancellationToken t)=>inner.PrepareGuildCreateAsync(a,b,n,d,t);
    }
    private sealed record Seed(LocalSocialParticipant Participant):SessionCommand;
    private sealed class Executor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Seed seed)throw new InvalidOperationException("Synthetic guild chat owner only accepts seed commands");
            return ValueTask.FromResult(new CommandEffect("GuildChatFixture",new LocalSocialOutcome("Seeded",
                [seed.Participant.Account,seed.Participant.Assets!,new LocalChannelState(LocalChannelKind.Town,true)])));
        }
    }
    private static async Task Members()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=LocalGuildMembershipMySqlTests.Store(lease);await using var world=new LocalPartyWorld();
        await using var first=new GameSession(16,new LocalChatExecutor(store,store,new Templates(),new Executor()));
        await using var second=new GameSession(16,new LocalChatExecutor(store,store,new Templates(),new Executor()));
        await using var outsider=new GameSession(16,new LocalChatExecutor(store,store,new Templates(),new Executor()));
        var a=await LocalGuildMembershipMySqlTests.Create(store,first.Id,"cloud:91","GuildChatFirst",token);
        var b=await LocalGuildMembershipMySqlTests.Create(store,second.Id,"cloud:92","GuildChatSecond",token);
        var c=await LocalGuildMembershipMySqlTests.Create(store,outsider.Id,"cloud:93","GuildChatOther",token);
        LocalGuildSnapshot guild;
        using(var create=await store.PrepareGuildCreateAsync(a.Account,a.Assets!,"ChatGuild",LocalGuildMembershipMySqlTests.Definition,token))
        {create.Commit();a=new(create.ProposedAccount,create.ProposedAssets);guild=create.Guild;}
        using(var join=await store.PrepareGuildLifecycleAsync(new(guild,a.Account.Selected!.Id,b.Account.Selected!.Id,LocalGuildLifecycleOperation.Join,0,[a,b]),token))
        {join.Commit();a=join.ProposedParticipants.Single(p=>p.Account.Account==a.Account.Account);b=join.ProposedParticipants.Single(p=>p.Account.Account==b.Account.Account);guild=join.Guild!;}
        using(var move=await store.PrepareSaveAsync(b.Account,b.Account with{Selected=b.Account.Selected! with{Area=1}},false,token))
        {move.Commit();b=new(move.Proposed,await store.ReadAssetsAsync(move.Proposed,token));}
        await first.SubmitAsync(new Seed(a),token);await second.SubmitAsync(new Seed(b),token);await outsider.SubmitAsync(new Seed(c),token);
        var frames=new Dictionary<GameSession,List<WirePacket>>{{first,[]},{second,[]},{outsider,[]}};RouteContext[] peers=[];bool hold=false;
        var pending=new List<Func<bool>>();
        RouteContext Context(GameSession session,int channel)=>new(session,(bytes,_)=>
            {frames[session].Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
        {ChannelId=channel,OnlinePeers=()=>peers,TrySendBatch=(batch,guard)=>
            {if(hold&&session==second)pending.Add(guard);else if(guard())foreach(var bytes in batch)frames[session].Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return true;}};
        var left=Context(first,19);var right=Context(second,20);var other=Context(outsider,19);peers=[left,right,other];
        var chatReads=new ChatReads(store);
        var handler=new LocalChatModule(world,chatReads).Routes().Single(route=>route.Key.Opcode==17).Value;
        await Send(left,10);Check.True(frames[first].Any(p=>p.Class==1&&p.Opcode==17&&p.Body[0]==1));
        Check.True(chatReads.FullReads==0,"Chat must not load full guild member gameplay profiles");
        Check.Bytes(LocalChatPackets.Guild("GuildChatFirst","Hello"),frames[second].Single(p=>p.Opcode==65).Body);
        Check.Equal(0,frames[outsider].Count);Check.Equal(1,frames[first].Count(p=>p.Opcode==65));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
            await store.ReadGuildChatMembersAsync(a.Account with{AssetRevision=a.Account.AssetRevision+1},token));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
            await store.ReadGuildChatMembersAsync(a.Account with{OwnerGuid=Guid.NewGuid()},token));
        await using(var db=await database.Factory.OpenAsync(token))
        {
            using var progress=db.CreateCommand();progress.CommandText="SELECT state_json FROM local_guild_progress WHERE guild_id=@guild";
            progress.Parameters.AddWithValue("@guild",(long)guild.Id);
            var progressBefore=await progress.ExecuteScalarAsync(token) as byte[];
            async Task Progress(byte[]? value)
            {
                using var write=db.CreateCommand();
                write.CommandText=value is null?"DELETE FROM local_guild_progress WHERE guild_id=@guild":
                    "INSERT INTO local_guild_progress(guild_id,revision,state_json) VALUES(@guild,0,@value) ON DUPLICATE KEY UPDATE state_json=@value";
                write.Parameters.AddWithValue("@guild",(long)guild.Id);write.Parameters.AddWithValue("@value",value);
                await write.ExecuteNonQueryAsync(token);
            }
            try
            {
                byte[] malformed=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(LocalGuildProgressState.Empty(guild.Id))
                    .Replace("\"MemberCapacity\":300","\"MemberCapacity\":null",StringComparison.Ordinal));
                await Progress(malformed);
                await Check.ThrowsAsync<InvalidDataException>(async()=>await store.ReadGuildAsync(a.Account,token));
                await Check.ThrowsAsync<InvalidDataException>(async()=>await store.ReadGuildChatMembersAsync(a.Account,token));
            }
            finally {await Progress(progressBefore);}
            using var query=db.CreateCommand();query.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=@id";
            query.Parameters.AddWithValue("@id",b.Account.Selected!.Id);
            var original=(byte[])(await query.ExecuteScalarAsync(token))!;
            async Task Save(byte[] value)
            {
                using var update=db.CreateCommand();update.CommandText="UPDATE local_entry_characters SET gameplay_json=@value WHERE id=@id";
                update.Parameters.AddWithValue("@id",b.Account.Selected!.Id);update.Parameters.AddWithValue("@value",value);
                await update.ExecuteNonQueryAsync(token);
            }
            try
            {
                var profile=b.Account.Selected.Gameplay;
                await Save(JsonSerializer.SerializeToUtf8Bytes(profile with{Guild=profile.Guild! with{Id=guild.Id+1}}));
                await Check.ThrowsAsync<InvalidDataException>(async()=>await store.ReadGuildChatMembersAsync(a.Account,token));
                var flags=Enumerable.Range(17000,2905).ToImmutableDictionary(id=>(ushort)id,_=>(byte)1);
                await Save(JsonSerializer.SerializeToUtf8Bytes(profile with{Quests=profile.Quests with{Cleared=flags}}));
                // Same database and member set, with a realistic long quest history.
                await store.ReadGuildAsync(a.Account,token);await store.ReadGuildChatMembersAsync(a.Account,token);
                async Task<(long Bytes,double Ms)> Measure(bool full)
                {
                    long allocated=GC.GetTotalAllocatedBytes(true),start=Stopwatch.GetTimestamp();
                    for(int i=0;i<5;i++)
                        if(full)Check.Equal(2,(await store.ReadGuildAsync(a.Account,token))!.Members.Length);
                        else Check.True((await store.ReadGuildChatMembersAsync(a.Account,token)).ToHashSet().SetEquals([a.Account.Selected!.Id,b.Account.Selected.Id]));
                    return (GC.GetTotalAllocatedBytes(true)-allocated,Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
                var full=await Measure(true);var narrow=await Measure(false);
                Console.WriteLine($"Guild chat membership reads (5, 2905 historical quests): full {full.Ms:F2}ms/{full.Bytes} allocated bytes, narrow {narrow.Ms:F2}ms/{narrow.Bytes} allocated bytes");
            }
            finally{await Save(original);}
        }
        Clear();await Send(other,11);Check.True(frames[outsider].Single(p=>p.Class==1&&p.Opcode==17).Body[0]==0);
        Check.True(frames[outsider].All(p=>p.Opcode!=65));Check.Equal(0,frames[first].Count);Check.Equal(0,frames[second].Count);
        Clear();hold=true;await Send(left,12);Check.Equal(1,pending.Count);Check.True(pending.Single()());
        using(var leave=await store.PrepareGuildLifecycleAsync(new(guild,b.Account.Selected!.Id,b.Account.Selected.Id,LocalGuildLifecycleOperation.Leave,0,[a,b]),token))
        {leave.Commit();a=leave.ProposedParticipants.Single(p=>p.Account.Account==a.Account.Account);b=leave.ProposedParticipants.Single(p=>p.Account.Account==b.Account.Account);}
        await first.SubmitAsync(new Seed(a),token);await second.SubmitAsync(new Seed(b),token);
        Check.True(!pending.Single()());Clear();hold=false;await Send(right,13);
        Check.True(frames[second].Single(p=>p.Class==1&&p.Opcode==17).Body[0]==0);Check.Equal(0,frames[first].Count);
        Check.True(frames.Values.SelectMany(p=>p).All(p=>p.Opcode!=65));
        async Task Send(RouteContext context,ushort sequence)
        {
            var body=new PacketWriter().U8(6).U16(c.Account.Selected!.Id).U32(uint.MaxValue).Block(Encoding.ASCII.GetBytes("Hello")).Bytes();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,17,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,token);
        }
        void Clear(){foreach(var list in frames.Values)list.Clear();pending.Clear();}
    }
}
