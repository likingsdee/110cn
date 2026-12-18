using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidEntryCost(uint Item,uint Count);
public sealed record LocalRaidMemberCost(ushort Member,bool Enough,ulong InventoryCount);
public sealed record LocalRaidCostCommand(byte RequestKindRaw) : SessionCommand;

/// <summary>Current ordinary bag stock, not entry consumption or qualification.</summary>
public static class LocalRaidCostRules
{
    public static LocalRaidMemberCost Read(LocalRaidLobbyDefinition rules,LocalRaidState raid,
        LocalAccountSnapshot account,LocalChannelState channel,LocalAssetsSnapshot assets)
    {
        if(!raid.Current(account,channel)||account.Selected is not {} character||!assets.Current(account)
            ||raid.RaidType!=rules.RaidType||raid.SourceHash!=rules.SourceHash||raid.Mode!=LocalRaidMode.Normal
            ||raid.Phase is not (LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing)
            ||raid.Leader!=character.Id||raid.Members.Length!=1||raid.Members[0]!=character.Id
            ||rules.NormalEntryCosts.IsDefaultOrEmpty||rules.NormalEntryCosts.Any(cost=>cost.Item==0||cost.Count==0||cost.Count>(uint)short.MaxValue))
            throw new InvalidDataException("Raid cost stock requires its current real ordinary roster and supported source costs");
        LocalAssetsRules.Validate(assets,account);
        var relevant=rules.NormalEntryCosts.Select(cost=>cost.Item).ToHashSet();
        var stock=new Dictionary<uint,ulong>();
        foreach(var item in assets.Items)
            if(item.Location==0&&item.Template.Kind==LocalItemKind.Stackable&&relevant.Contains(item.Template.TemplateId))
                if(!stock.TryAdd(item.Template.TemplateId,item.Count))
                    throw new InvalidDataException("Raid cost stock requires one canonical ordinary stack per cost template");
        // The native candidates are alternatives. When none is sufficient its
        // shortage check compares the last queried candidate's actual count.
        ulong count=0;
        foreach(var cost in rules.NormalEntryCosts)
        {
            count=stock.GetValueOrDefault(cost.Item);
            if(count>=cost.Count)return new(character.Id,true,count);
        }
        return new(character.Id,false,count);
    }
}

public sealed partial class LocalRaidExecutor
{
    private async ValueTask<CommandEffect> Costs(LocalRaidCostCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState? raid,LocalRaidLobbyDefinition rules,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.Rejected,account,raid,Reason:reason));
        if(command.RequestKindRaw is not (0 or 1)||raid?.Current(account,channel)!=true||assetsStore is null)
            return Reject("Raid cost query requires a current roster and a supported initial or refresh kind");
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(assets is null||!assets.Current(account))assets=await assetsStore.ReadAssetsAsync(account,token);
        token.ThrowIfCancellationRequested();
        try
        {
            var row=LocalRaidCostRules.Read(rules,raid,account,channel,assets);
            return new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.Costs,account,raid){Costs=[row]});
        }
        catch(InvalidDataException error){return Reject(error.Message);}
    }
}
