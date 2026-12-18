using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MailboxProjectionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mailbox projection uses one current owner snapshot after a concurrent committed delivery",CurrentSnapshot);
        yield return("Mailbox projection does not publish a late baseline over a newer mailbox",LateBaseline);
        yield return("Mailbox projection failed sends leave the notification baseline pending",FailedSend);
        yield return("Mailbox projection still rejects different owner epoch or character before sending",IdentityFence);
    }
    private sealed record Replace(LocalAccountSnapshot Account):SessionCommand;
    private sealed record Publication(LocalAccountSnapshot Account):IModuleOutcome
    {
        public string Status=>"MailboxProjectionFixture";
        public ImmutableArray<IModuleState> StateChanges=>[Account];
    }
    private sealed class Executor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Replace replace?ValueTask.FromResult(new CommandEffect("MailboxProjectionFixture",new Publication(replace.Account)))
                :throw new InvalidOperationException("Unexpected fixture command");
    }
    private static GameSession Session()=>new(8,new LocalMailboxPresentationExecutor(new Executor()));
    private static LocalAccountSnapshot Account(Guid owner,int count,long revision)
    {
        var mails=Enumerable.Range(1,count).Select(i=>new LocalMail(i*11,"test-"+i,"fingerprint-"+i,"s","t","b",0,(uint)i,[])).ToImmutableArray();
        var character=new LocalCharacter(1,0,"TEST",0,10,0,revision,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Mailbox=new(mails,ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty)}};
        return new("local",owner,1,LocalEntryPhase.TownReady,[character],character);
    }
    private static RouteContext Context(GameSession session,List<WirePacket> frames,Func<Task>? sent=null)
        =>new(session,async(raw,token)=>
        {
            token.ThrowIfCancellationRequested();frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            if(sent is not null)await sent();
        },(_,_)=>ValueTask.CompletedTask);
    private static Task Project(bool alarm,RouteContext context,LocalAccountSnapshot expected,CancellationToken token)
        =>alarm?LocalCommerceModule.ProjectMailAlarmAsync(context,42,expected,token).AsTask()
            :LocalCommerceModule.ProjectMailboxAsync(context,42,expected,token,reset:true).AsTask();
    private static void AssertFrames(List<WirePacket> frames,bool alarm,int count)
    {
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(alarm?new ushort[]{99}:new ushort[]{97,99}));
        if(!alarm)
        {
            var body=frames[0].Body.AsSpan();Check.Equal((byte)0,body[0]);Check.Equal((ushort)count,BinaryPrimitives.ReadUInt16LittleEndian(body[4..]));
            Check.Equal((long)count*11,BinaryPrimitives.ReadInt64LittleEndian(body[6..]));
        }
        Check.Bytes([(byte)count,0],frames[^1].Body);
    }
    private static async Task CurrentSnapshot()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach(bool alarm in new[]{false,true})
        {
            await using var session=Session();var old=Account(session.Id,1,1);var current=Account(session.Id,2,2);
            await session.SubmitAsync(new Replace(old),timeout.Token);await session.SubmitAsync(new Replace(current),timeout.Token);
            var frames=new List<WirePacket>();await Project(alarm,Context(session,frames),old,timeout.Token);
            AssertFrames(frames,alarm,2);Check.True(session.Snapshot.Active);
            Check.True(ReferenceEquals(current,session.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(session.Snapshot.Get<LocalMailAlarmState>()!.ObservedUnread.SetEquals(new long[]{11,22}));
        }
    }
    private static async Task LateBaseline()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach(bool alarm in new[]{false,true})
        {
            await using var session=Session();var current=Account(session.Id,2,2);var next=Account(session.Id,3,3);
            await session.SubmitAsync(new Replace(current),timeout.Token);var frames=new List<WirePacket>();bool changed=false;
            var context=Context(session,frames,async()=>
            {
                if(changed)return;changed=true;await session.SubmitAsync(new Replace(next),timeout.Token);
            });
            await Project(alarm,context,current,timeout.Token);AssertFrames(frames,alarm,2);
            Check.True(session.Snapshot.Get<LocalMailAlarmState>() is null);
            frames.Clear();await Project(alarm,context,current,timeout.Token);AssertFrames(frames,alarm,3);
            Check.True(session.Snapshot.Get<LocalMailAlarmState>()!.ObservedUnread.SetEquals(new long[]{11,22,33}));
        }
    }
    private static async Task FailedSend()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach(bool alarm in new[]{false,true})
        {
            await using var session=Session();var current=Account(session.Id,2,2);await session.SubmitAsync(new Replace(current),timeout.Token);
            var frames=new List<WirePacket>();var context=Context(session,frames,()=>throw new IOException("injected send failure"));
            bool failed=false;try{await Project(alarm,context,current,timeout.Token);}catch(IOException){failed=true;}
            Check.True(failed);Check.True(session.Snapshot.Get<LocalMailAlarmState>() is null);
            frames.Clear();await Project(alarm,Context(session,frames),current,timeout.Token);AssertFrames(frames,alarm,2);
        }
    }
    private static async Task IdentityFence()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach(bool alarm in new[]{false,true})
        {
            await using var session=Session();var current=Account(session.Id,2,2);await session.SubmitAsync(new Replace(current),timeout.Token);
            var other=current.Selected! with {Id=2};
            foreach(var expected in new[]{current with {OwnerGuid=Guid.NewGuid()},current with {Epoch=2},current with {Characters=[other],Selected=other}})
            {
                var frames=new List<WirePacket>();bool rejected=false;
                try{await Project(alarm,Context(session,frames),expected,timeout.Token);}catch(ProtocolException){rejected=true;}
                Check.True(rejected);Check.Equal(0,frames.Count);Check.True(session.Snapshot.Get<LocalMailAlarmState>() is null);
            }
        }
    }
}
