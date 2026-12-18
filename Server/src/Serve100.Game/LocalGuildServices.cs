using System.Collections.Immutable;
using System.Text;

namespace Serve100.Game;

public sealed record LocalGuildServicesState(uint GuildId,long Revision,string Notice,ImmutableDictionary<ushort,string> Memos)
{
    public static LocalGuildServicesState Empty(uint guild)=>new(guild,0,"",ImmutableDictionary<ushort,string>.Empty);
}
public sealed record LocalGuildRecruitment(string Promotion,uint Tags,byte Mode=0)
{
    public const byte ApprovalRequired=0,FreeJoin=1;
    public static readonly LocalGuildRecruitment Empty=new("",0);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid=>Mode is ApprovalRequired or FreeJoin&&Promotion is {Length:<=80}&&LocalGuildServicesRules.TextFits(Promotion,255,true)
        &&(Tags&~0x7fu)==0&&System.Numerics.BitOperations.PopCount(Tags)<=3;
}
public sealed record LocalGuildRecruitmentEdit(uint Mask,bool Webpage,uint Tags,byte Mode);
public sealed record LocalGuildServicesCommand(ushort Opcode,string Text,LocalGuildRecruitmentEdit? Edit=null):SessionCommand;
public sealed record LocalGuildServicesPlan(LocalGuildSnapshot Guild,LocalGuildServicesCommand Request,LocalGuildServicesState State,bool Changed,LocalGuildRecruitment? Recruitment=null);
public interface IPreparedLocalGuildServicesWrite:IDisposable {LocalGuildSnapshot Guild {get;} void Commit();}
public interface ILocalGuildServicesStore:ILocalGuildStore
{
    ValueTask<IPreparedLocalGuildServicesWrite> PrepareGuildServicesAsync(LocalAccountSnapshot expected,LocalGuildServicesPlan plan,CancellationToken token);
}
public enum LocalGuildServicesStatus {Accepted,Rejected,LeaseLost,PersistenceFailure,PermissionDenied,UnsupportedSetting}
public sealed class LocalGuildRecruitmentException(LocalGuildServicesStatus status,string reason):Exception(reason)
{
    public LocalGuildServicesStatus Status=>status;
}
public sealed record LocalGuildServicesOutcome(LocalGuildServicesStatus Result,LocalAccountSnapshot Account,LocalGuildSnapshot? Guild=null,
    string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>[];
}
public static class LocalGuildServicesRules
{
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static bool TextFits(string? text,int maximum,bool lines=false)
    {
        if(text is null||text.Any(c=>c=='\uFFFD'||char.IsControl(c)&&!(lines&&c is '\r' or '\n'))||text.EnumerateRunes().Any(r=>r.Value is >=0xD800 and <=0xDFFF))return false;
        try{return TextEncoding.GetByteCount(text)<=maximum;}catch(EncoderFallbackException){return false;}
    }
    public static void Validate(LocalGuildServicesState state)
    {
        if(state.GuildId is 0 or uint.MaxValue||state.Revision<0||!TextFits(state.Notice,255,true)||state.Memos is null||state.Memos.Count>LocalGuildGrowthRules.MaximumMemberCapacity
            ||state.Memos.Any(m=>m.Key==0||!TextFits(m.Value,20)))throw new InvalidDataException("Invalid complete guild services state");
    }
    public static LocalGuildServicesState State(LocalGuildSnapshot guild)=>new(guild.Id,guild.ServicesRevision,guild.Notice,guild.MemberMemos);
    public static LocalGuildSnapshot Project(LocalGuildSnapshot guild,LocalGuildServicesState state)
    {
        Validate(state);if(guild.Id!=state.GuildId)throw new InvalidDataException("Guild service owner differs");
        return guild with{ServicesRevision=state.Revision,Notice=state.Notice,MemberMemos=state.Memos};
    }
    public static bool Same(LocalGuildServicesState a,LocalGuildServicesState b)=>a.GuildId==b.GuildId&&a.Revision==b.Revision&&a.Notice==b.Notice
        &&a.Memos.Count==b.Memos.Count&&a.Memos.All(m=>b.Memos.TryGetValue(m.Key,out var text)&&text==m.Value);
    public static LocalGuildServicesPlan Plan(LocalAccountSnapshot account,LocalGuildSnapshot guild,LocalGuildServicesCommand request)
    {
        LocalEquipmentCraftRules.RequireTown(account);var actor=account.Selected!;
        var membership=actor.Gameplay.Guild;
        if(membership is null||membership.Id!=guild.Id||!guild.Members.Any(m=>m.Id==actor.Id&&m.Grade==membership.Grade))
            throw new InvalidDataException("Guild service requires current durable membership");
        var before=State(guild);Validate(before);var next=before;
        switch(request.Opcode)
        {
            case 732:
                const uint mode=1u<<1,promotion=1u<<5,tags=1u<<17;
                if(membership.Grade!=1)throw new LocalGuildRecruitmentException(LocalGuildServicesStatus.PermissionDenied,"只有会长可以更改招募设置。");
                if(request.Edit is not {} edit||edit.Mask==0)throw new InvalidDataException("Missing recruitment edit");
                if((edit.Mask&mode)!=0&&edit.Mode is not (LocalGuildRecruitment.ApprovalRequired or LocalGuildRecruitment.FreeJoin))
                    throw new LocalGuildRecruitmentException(LocalGuildServicesStatus.UnsupportedSetting,"请选择审批入会或自由入会。");
                if((edit.Mask&~(mode|promotion|tags))!=0||(edit.Mask&promotion)!=0&&edit.Webpage)
                    throw new LocalGuildRecruitmentException(LocalGuildServicesStatus.UnsupportedSetting,"目前可以修改入会方式、公会宣传和搜索标签。");
                var current=guild.Progress.Recruitment??LocalGuildRecruitment.Empty;
                var updated=new LocalGuildRecruitment((edit.Mask&promotion)!=0?request.Text:current.Promotion,
                    (edit.Mask&tags)!=0?edit.Tags:current.Tags,(edit.Mask&mode)!=0?edit.Mode:current.Mode);
                if(!updated.Valid)throw new InvalidDataException("Invalid guild promotion or tags");
                return new(guild,request,before,updated!=current,updated==LocalGuildRecruitment.Empty?null:updated);
            case 154:
                if(membership.Grade is not (1 or 2)||!TextFits(request.Text,255,true))throw new InvalidDataException("Guild notice permission or text is invalid");
                next=before with{Notice=request.Text};break;
            case 224:
                if(!TextFits(request.Text,20))throw new InvalidDataException("Guild member memo exceeds its complete member page capacity");
                next=before with{Memos=request.Text.Length==0?before.Memos.Remove(actor.Id):before.Memos.SetItem(actor.Id,request.Text)};break;
            default:throw new InvalidDataException("Unsupported guild service command");
        }
        bool changed=!Same(before,next);if(changed)next=next with{Revision=checked(next.Revision+1)};
        return new(guild,request,next,changed);
    }
}
public sealed class LocalGuildServicesExecutor(ILocalGuildServicesStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalGuildServicesCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalGuildServicesStatus status,string? reason=null,LocalGuildSnapshot? guild=null)
            =>new("LocalGuildServices",new LocalGuildServicesOutcome(status,account,guild,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGuildServicesStatus.LeaseLost);
        try
        {
            var guild=await store.ReadGuildAsync(account,token)??throw new InvalidDataException("Guild service requires membership");
            var plan=LocalGuildServicesRules.Plan(account,guild,request);
            if(!plan.Changed)return Result(LocalGuildServicesStatus.Accepted,guild:guild);
            var write=await store.PrepareGuildServicesAsync(account,plan,token);
            try
            {
                if(!LocalGuildServicesRules.Same(plan.State,LocalGuildServicesRules.State(write.Guild))||request.Opcode==732&&plan.Recruitment!=write.Guild.Progress.Recruitment||!LocalGuildLifecycleRules.SameGuild(guild,write.Guild))
                    throw new InvalidDataException("Guild services writer changed unrelated guild facts");
                return new("LocalGuildServices",Prepared:new Prepared(write,Result(LocalGuildServicesStatus.Accepted,guild:write.Guild),
                    Result(LocalGuildServicesStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGuildServicesStatus.LeaseLost);}
        catch(LocalEntryPersistenceException e){return Result(LocalGuildServicesStatus.PersistenceFailure,e.Phase);}
        catch(LocalGuildRecruitmentException e){return Result(e.Status,e.Message);}
        catch(InvalidDataException e){return Result(LocalGuildServicesStatus.Rejected,e.Message);}
        catch(OverflowException){return Result(LocalGuildServicesStatus.Rejected,"Guild services revision overflow");}
    }
    private sealed class Prepared(IPreparedLocalGuildServicesWrite write,CommandEffect success,CommandEffect rejected):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return rejected;}}
        public void Dispose()=>write.Dispose();
    }
}
