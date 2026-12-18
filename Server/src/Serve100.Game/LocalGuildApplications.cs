using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGuildApplicationCommand(ushort Opcode,string Name="",string Message="",uint Reference=0,uint Server=0):SessionCommand
{
    public Guid Application {get;init;}
}
public sealed record LocalGuildApplicant(ushort Character,string Name,byte Job,byte Grow,byte Level,string Message,uint Created,Guid Request);
public sealed record LocalAccountGuildApplication(string Character,string Guild);
public sealed record LocalGuildApplicationView(LocalGuildDirectoryEntry? Guild=null,ImmutableArray<LocalGuildApplicant> Rows=default,ImmutableArray<LocalAccountGuildApplication> AccountRows=default,LocalGuildSnapshot? JoinedGuild=null);
public sealed record LocalGuildApplicantList(Guid Owner,long Epoch,ushort Manager,uint Guild,ImmutableDictionary<ushort,Guid> Requests):IModuleState
{
    public static Guid Require(LocalGuildApplicantList? list,LocalAccountSnapshot account,uint target)
    {
        if(list?.Owner!=account.OwnerGuid||list.Epoch!=account.Epoch||list.Manager!=account.Selected?.Id||
            list.Guild!=account.Selected.Gameplay.Guild?.Id||target is 0 or >ushort.MaxValue||
            !list.Requests.TryGetValue((ushort)target,out Guid request))
            throw new InvalidDataException("Refresh the guild applicant list before making a decision");
        return request;
    }
}
public interface IPreparedGuildApplication:IDisposable {LocalGuildApplicationView View{get;} LocalSocialParticipant? JoinedParticipant{get;} void Commit();}
public interface ILocalGuildApplicationStore
{
    ValueTask<LocalGuildApplicationView> ReadApplicationsAsync(LocalAccountSnapshot account,ushort opcode,CancellationToken token);
    ValueTask<IPreparedGuildApplication> PrepareApplicationAsync(LocalAccountSnapshot account,LocalGuildApplicationCommand command,CancellationToken token,
        LocalAssetsSnapshot? expectedAssets=null);
}
public sealed record LocalGuildApplicationOutcome(bool Accepted,LocalGuildApplicationView? View,string? Reason=null):IModuleOutcome
{
    public string Status=>Accepted?"GuildApplicationAccepted":"GuildApplicationRejected";
    public ImmutableArray<IModuleState> StateChanges {get;init;}=[];
}
public static class LocalGuildApplications
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalGuildApplicationStore store,LocalGuildApplicationCommand request,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        static CommandEffect Result(bool accepted,LocalGuildApplicationView? view=null,string? reason=null)
            =>new("LocalGuildApplication",new LocalGuildApplicationOutcome(accepted,view,reason));
        if(account?.Selected is null||!LocalEntryRules.Owns(account,context.SessionId))return Result(false,reason:"Character is unavailable");
        try
        {
            if(request.Opcode is 352 or 365 or 736)
            {
                var view=await store.ReadApplicationsAsync(account,request.Opcode,token);
                if(request.Opcode!=352)return Result(true,view);
                var list=new LocalGuildApplicantList(account.OwnerGuid,account.Epoch,account.Selected.Id,account.Selected.Gameplay.Guild!.Id,
                    view.Rows.ToImmutableDictionary(row=>row.Character,row=>row.Request));
                return new("LocalGuildApplication",new LocalGuildApplicationOutcome(true,view){StateChanges=[list]});
            }
            if(request.Opcode==351)
                request=request with{Application=LocalGuildApplicantList.Require(context.Snapshot.Get<LocalGuildApplicantList>(),account,request.Reference)};
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
                ||context.Snapshot.Get<LocalPlayerTradeState>() is {Active:true})return Result(false,reason:"Guild application requires a ready town character");
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(request.Opcode==348&&assets is null)return Result(false,reason:"Guild application requires ready selected assets");
            var write=await store.PrepareApplicationAsync(account,request,token,assets);
            var success=Result(true,write.View);
            if(write.JoinedParticipant is {} joined)
                success=new("LocalGuildApplication",new LocalGuildApplicationOutcome(true,write.View)
                {StateChanges=[joined.Account,joined.Assets!]});
            return new("LocalGuildApplication",Prepared:new Prepared(write,success,Result(false,reason:"Guild application rolled back")));
        }
        catch(Exception error)when(error is InvalidDataException or LocalEntryPersistenceException or LocalEntryLeaseException or OverflowException)
        {return Result(false,reason:error.Message);}
    }
    private sealed class Prepared(IPreparedGuildApplication write,CommandEffect success,CommandEffect rejected):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return rejected;}}
        public void Dispose()=>write.Dispose();
    }
}
