using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalPeerActorProjectionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Peer actor uses subject disguise and recipient identity profile without applying recipient cosmetics",Disguise);
        yield return("Peer actor native avatar action belongs to the subject and respects recipient profile",AvatarAction);
    }
    private sealed record SeedCommand(byte Kind,uint Form,byte Action,byte EffectKind):SessionCommand;
    private sealed record Seed(ImmutableArray<IModuleState> StateChanges):IModuleOutcome {public string Status=>"Seed";}
    private sealed class Executor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var seed=(SeedCommand)command;
            var parts=Enumerable.Range(0,8).Select(i=>LocalGiftSpecialRewards.Avatar(new(
                SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,(ushort)i,(uint)(100+i)),
                new Dictionary<byte,ushort>{{0,ushort.MaxValue}}.ToImmutableDictionary()){Model=3},0,DateTimeOffset.UtcNow,1234567))
                .Select((grant,i)=>new LocalSpecialAsset(Guid.NewGuid(),grant.Template,3,(ushort)i,grant.Attributes,
                    grant.Core153,grant.Avatar,grant.Pet,grant.Artifact)).ToImmutableArray();
            var gameplay=LocalGameplayProfile.Empty with {Progression=LocalProgressionState.Empty with {Hp=1},
                SpecialAssets=LocalGameplayProfile.Empty.SpecialAssets with {Items=parts}};
            var c=new LocalCharacter(7,0,"Subject",0,100,1,1,new(ImmutableDictionary<string,long>.Empty),59,1,500,200,5,0,new('A',64))
                {Gameplay=gameplay};
            var account=new LocalAccountSnapshot("cloud:1",context.SessionId,3,LocalEntryPhase.TownReady,[c],c);
            var disguise=new LocalDisguiseState(context.SessionId,3,7,new(1,0,0,0,LocalDisguiseRules.Book,0),1,0,1,59,1,
                seed.Kind,seed.Form,DateTimeOffset.UtcNow.ToUnixTimeSeconds()+600);
            var action=new LocalUniqueAvatarActionState(context.SessionId,3,7,59,1,seed.Action,seed.EffectKind,parts);
            return ValueTask.FromResult(new CommandEffect("Seed",new Seed([account,disguise,action])));
        }
    }
    private static RouteContext Recipient(GameSession session,bool native)=>new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {ChannelId=50,NativeChannelInformation=true,NativeTownProfile140=native};
    private static LocalCharacterView View()=>new(7,"Subject",0,100,0,1,new byte[92],true,59,1,500,200,5,0);
    private static async Task Disguise()
    {
        await using var a=new GameSession(4,new Executor());await using var b=new GameSession(4,new Executor());
        await a.SubmitAsync(new SeedCommand(2,5002,1,0));await b.SubmitAsync(new SeedCommand(2,6002,1,0));
        foreach(bool native in new[]{false,true})
        {
            var body=LocalActorProjection.Mode0(Recipient(b,native),a.Snapshot,View());
            Check.Equal((byte)0,body[3]);Check.Equal((byte)50,body[4]);
            int raw=native?140:71;Check.Equal((ushort)7,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(5+raw)));
            byte[] legacy=native?body[..76].Concat(body[145..]).ToArray():body;
            Check.Equal(((byte)2,5002u),DisguiseTests.ReadSceneDisguise(legacy));
        }
        await a.SubmitAsync(new SeedCommand(0,0,1,0));
        Check.Equal(((byte)0,0u),DisguiseTests.ReadSceneDisguise(LocalActorProjection.Mode0(Recipient(b,false),a.Snapshot,View())));
    }
    private static async Task AvatarAction()
    {
        await using var a=new GameSession(4,new Executor());await using var b=new GameSession(4,new Executor());
        await a.SubmitAsync(new SeedCommand(0,0,2,5));await b.SubmitAsync(new SeedCommand(0,0,3,19));
        var body=LocalActorProjection.Mode0(Recipient(b,true),a.Snapshot,View());
        Check.Equal((byte)2,body[136]);Check.Equal((byte)5,body[137]);
        var legacy=LocalActorProjection.Mode0(Recipient(b,false),a.Snapshot,View());
        Check.Equal(69,body.Length-legacy.Length);Check.Bytes(body[145..],legacy[76..]);
        // Existing own-actor caller retains its subject and selected native profile.
        var own=LocalActorProjection.Mode0(Recipient(b,true),View());
        Check.Equal((byte)3,own[136]);Check.Equal((byte)19,own[137]);
    }
}
