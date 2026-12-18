using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

/// <summary>Explicit immutable account grants. An omitted or empty list disables GM commands.</summary>
public sealed class LocalGmPolicy(IEnumerable<string> accounts, bool operatorAllAccounts = false)
{
    private readonly ImmutableHashSet<string> _accounts=accounts.Where(a=>!string.IsNullOrWhiteSpace(a))
        .ToImmutableHashSet(StringComparer.Ordinal);
    public bool CanUse(string account)=>_accounts.Contains(account);
    public bool OperatorAllAccounts => operatorAllAccounts;
    public bool CanOperate(string account) => LocalAccountIdentity.IsValid(account) && (operatorAllAccounts || CanUse(account));
}

public enum LocalGmOperation { Item,Quest,QuestClear2,Kill,Cera,Apc,Level }
public sealed record LocalGmRequest(LocalGmOperation Operation,uint Id=0,uint Count=1)
{
    public int Level {get;init;}=-1;
    public LocalGmApcFaction Faction {get;init;}=LocalGmApcFaction.Friendly;
}
public sealed record LocalGmCommand(string Text,string OperationId) : SessionCommand;
public sealed record LocalGmKillPlanCommand : SessionCommand;
public sealed record LocalGmKillActorCommand(Guid RunId,ushort Actor) : SessionCommand;
public enum LocalGmStatus { Granted,QuestAccepted,QuestCleared,Unchanged,Replay,KillPlanned,Rejected,Forbidden,LeaseLost,PersistenceFailure,ApcSpawned,LevelSet }
public sealed record LocalGmOutcome(LocalGmStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalGmOperation Operation=LocalGmOperation.Item,uint Id=0,uint Count=0,string? Reason=null,bool Apply=false) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<LocalAssetGrantResult> Grants { get; init; }=[];
    public ImmutableArray<LocalSpecialAsset> SpecialGrants {get;init;}=[];
    public bool RefreshSpecialAssets {get;init;}
    public Guid KillRunId { get; init; }
    public ImmutableArray<ushort> KillActors { get; init; }=[];
    public LocalQuestAcceptReplay? QuestReplay { get; init; }
    public LocalDungeonState? ApcRun {get;init;}
    public LocalDungeonActorSpace? ApcSpace {get;init;}
    public LocalGmApcSpawn? Apc {get;init;}
    internal bool PublishRosterOnly { get; init; }
    public ImmutableArray<IModuleState> StateChanges=>Apply&&ApcRun is not null&&ApcSpace is not null?[ApcRun,ApcSpace]:!Apply||Assets is null?[]:
        PublishRosterOnly?[Account]:QuestReplay is {} replay?[Account,Assets,replay]:[Account,Assets];
}

/// <summary>Text grammar only; authorization, resource validity and scene eligibility belong to the owner.</summary>
public static class LocalGmParser
{
    public static bool TryParse(string text,out LocalGmRequest? request,out string? reason)
    {
        request=null;reason="Expected //item <id> [count], //quest <id>, //questclear2 <id>, or //kill";
        if(string.IsNullOrWhiteSpace(text)||text.Length>256||text.Any(char.IsControl))return false;
        string[] words=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(words[0]=="//apc")return LocalGmApcRules.Parse(words,out request,out reason);
        if(words[0]=="//level")
        {
            reason="Expected //level <1..110>";
            if(words.Length!=2||!byte.TryParse(words[1],NumberStyles.None,CultureInfo.InvariantCulture,out byte targetLevel)||targetLevel is <1 or >110)
                return false;
            request=new(LocalGmOperation.Level,targetLevel,1){Level=targetLevel};reason=null;return true;
        }
        if(words.Length==1&&words[0]=="//kill"){request=new(LocalGmOperation.Kill);reason=null;return true;}
        LocalGmOperation operation=words.FirstOrDefault() switch
        {"//item"=>LocalGmOperation.Item,"//quest"=>LocalGmOperation.Quest,"//questclear2"=>LocalGmOperation.QuestClear2,_=>(LocalGmOperation)(-1)};
        if(!Enum.IsDefined(operation)||words.Length<2||words.Length>(operation==LocalGmOperation.Item?3:2))return false;
        bool Number(string value,out uint number)=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out number)&&number>0;
        if(!Number(words[1],out uint id)||id==uint.MaxValue||operation!=LocalGmOperation.Item&&id>=30000)return false;
        uint count=1;if(words.Length==3&&!Number(words[2],out count))return false;
        request=new(operation,id,count);reason=null;return true;
    }
}
