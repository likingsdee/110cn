using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalOrdinaryPartyState(Guid Owner,long Epoch,ushort Character,long SelectionGeneration,
    byte KindRaw,byte TitleStyle,ImmutableArray<byte> TitleBytes,byte Capacity,byte Difficulty,
    byte DetailRaw8,byte OptionsRaw,bool Active=true) : IModuleState
{
    // Party preferences are advisory. Dungeon entry still goes through the
    // independent selector, resource and admission checks.
    public uint Dungeon {get;init;}
    public ushort DetailRaw6 {get;init;}
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>Active
        &&Owner==account.OwnerGuid&&Epoch==account.Epoch&&Character==account.Selected?.Id
        &&SelectionGeneration==(channel?.SelectionGeneration??0);
}
public sealed record LocalOrdinaryPartyCreateCommand(byte KindRaw,byte TitleStyle,ImmutableArray<byte> TitleBytes,
    byte Capacity,byte Difficulty,byte DetailRaw8,byte OptionsRaw,bool Supported) : SessionCommand
{
    public uint Dungeon {get;init;}
    public ushort DetailRaw6 {get;init;}
}
public sealed record LocalOrdinaryPartyOutcome(bool Accepted,LocalAccountSnapshot Account,
    LocalOrdinaryPartyState? Party=null,string? Reason=null,bool Apply=true,bool Updated=false) : IModuleOutcome
{
    public string Status=>!Accepted?"Rejected":!Apply?"Replay":Updated?"Updated":"Created";
    public ImmutableArray<IModuleState> StateChanges=>Accepted&&Apply&&Party is not null?[Party]:[];
}

public static class LocalOrdinaryParty
{
    public static async ValueTask<CommandEffect> CreateAsync(ILocalEntryStore store,LocalOrdinaryPartyCreateCommand command,
        CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalOrdinaryParty",new LocalOrdinaryPartyOutcome(false,account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} character
            ||channel is {Kind:not LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account))
            return Reject("Ordinary party creation requires a ready ordinary town");
        if(!command.Supported||command.KindRaw>1||command.TitleStyle>7||command.TitleBytes.IsDefault
            ||command.TitleBytes.Length>63||command.TitleStyle!=0&&!command.TitleBytes.IsEmpty
            ||command.Capacity is <1 or >4||command.Difficulty>5
            ||command.DetailRaw8>1||(command.OptionsRaw&~7)!=0)
            return Reject("Unsupported ordinary party creation settings");
        var current=context.Snapshot.Get<LocalOrdinaryPartyState>();
        bool updating=current?.Current(account,channel)==true;
        if(updating)
        {
            bool same=current!.KindRaw==command.KindRaw&&current.TitleStyle==command.TitleStyle
                &&current.TitleBytes.AsSpan().SequenceEqual(command.TitleBytes.AsSpan())&&current.Capacity==command.Capacity
                &&current.Difficulty==command.Difficulty&&current.DetailRaw8==command.DetailRaw8&&current.OptionsRaw==command.OptionsRaw
                &&current.Dungeon==command.Dungeon&&current.DetailRaw6==command.DetailRaw6;
            if(same)return new("LocalOrdinaryParty",new LocalOrdinaryPartyOutcome(true,account,current,Apply:false));
        }
        var party=new LocalOrdinaryPartyState(account.OwnerGuid,account.Epoch,character.Id,channel?.SelectionGeneration??0,
            command.KindRaw,command.TitleStyle,command.TitleBytes,command.Capacity,command.Difficulty,command.DetailRaw8,command.OptionsRaw)
            {Dungeon=command.Dungeon,DetailRaw6=command.DetailRaw6};
        return new("LocalOrdinaryParty",new LocalOrdinaryPartyOutcome(true,account,party,Updated:updating));
    }
}
