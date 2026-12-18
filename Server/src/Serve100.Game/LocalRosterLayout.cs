using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalRosterPosition(byte Order,byte Showcase);
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalRosterPosition? RosterPosition {get;init;}
}
public sealed record LocalRosterLayoutCommand(byte Mode,byte Direction,byte SourceArea,uint SourceIndex,byte DestinationArea,uint DestinationIndex):SessionCommand;
public interface ILocalRosterLayoutStore
{
    ValueTask<IPreparedLocalEntryWrite> PrepareRosterLayoutAsync(LocalAccountSnapshot expected,LocalRosterLayoutCommand request,CancellationToken token);
}
public enum LocalRosterLayoutStatus { Saved,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalRosterLayoutOutcome(LocalRosterLayoutStatus Result,LocalAccountSnapshot Account,string? Reason=null,bool Apply=false):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply?[Account]:[];
}
public static class LocalRosterLayoutExecutor
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalRosterLayoutCommand request,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        CommandEffect Failure(LocalRosterLayoutStatus status,string? reason=null)=>new("LocalRosterLayout",new LocalRosterLayoutOutcome(status,account??LocalAccountSnapshot.Empty(context.SessionId),reason));
        if(account is null||!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalRosterLayoutStatus.LeaseLost);
        if(store is not ILocalRosterLayoutStore layouts)return Failure(LocalRosterLayoutStatus.Rejected,"Roster layout storage is unavailable");
        try
        {
            var write=await layouts.PrepareRosterLayoutAsync(account,request,token);
            try
            {
                var success=new CommandEffect("LocalRosterLayout",new LocalRosterLayoutOutcome(LocalRosterLayoutStatus.Saved,write.Proposed,Apply:true));
                return new("LocalRosterLayout",Prepared:new Prepared(write,success,Failure(LocalRosterLayoutStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalRosterLayoutStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Failure(LocalRosterLayoutStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Failure(LocalRosterLayoutStatus.Rejected,error.Message);}
        catch(OverflowException){return Failure(LocalRosterLayoutStatus.Rejected,"Roster layout value exceeds native bounds");}
    }
    private sealed class Prepared(IPreparedLocalEntryWrite write,CommandEffect success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return failure;}}
        public void Dispose()=>write.Dispose();
    }
}
public static class LocalRosterLayoutRules
{
    private static Dictionary<ushort,LocalRosterPosition> Positions(ImmutableArray<LocalCharacter> rows)
    {
        if(rows.IsDefault||rows.Length>100||rows.Select(c=>c.Id).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Roster identities are invalid");
        bool legacy=rows.All(c=>c.Gameplay.RosterPosition is null);
        var positions=rows.Select((c,index)=>(c.Id,Position:c.Gameplay.RosterPosition
            ??new LocalRosterPosition(checked((byte)(legacy?index:100+c.StorageSlot)),legacy&&index==0?(byte)1:(byte)0))).ToDictionary(r=>r.Id,r=>r.Position);
        if(rows.Any(c=>c.Gameplay.RosterPosition is {Order:>=100})
            ||positions.Values.Select(p=>p.Order).Distinct().Count()!=rows.Length
            ||positions.Values.Where(p=>p.Showcase>0).Select(p=>p.Showcase).Distinct().Count()!=positions.Values.Count(p=>p.Showcase>0))
            throw new InvalidDataException("Saved roster order or showcase positions conflict");
        return positions;
    }
    public static ImmutableArray<LocalCharacter> Ordered(ImmutableArray<LocalCharacter> rows)
    {
        var positions=Positions(rows);return rows.OrderBy(c=>positions[c.Id].Order).ThenBy(c=>c.StorageSlot).ToImmutableArray();
    }
    public static ImmutableDictionary<ushort,byte> ShowcasePositions(ImmutableArray<LocalCharacter> rows)
        =>Positions(rows).ToImmutableDictionary(p=>p.Key,p=>p.Value.Showcase);
    public static LocalAccountSnapshot Align(LocalAccountSnapshot actual,ImmutableArray<LocalCharacter> expectedOrder)
    {
        if(actual.Characters.Length!=expectedOrder.Length||!actual.Characters.Select(c=>c.Id).ToHashSet().SetEquals(expectedOrder.Select(c=>c.Id)))
            throw new LocalEntryLeaseException();
        var byId=actual.Characters.ToDictionary(c=>c.Id);
        return actual with {Characters=expectedOrder.Select(c=>byId[c.Id]).ToImmutableArray()};
    }
    public static ImmutableArray<LocalCharacter> Apply(LocalAccountSnapshot account,LocalRosterLayoutCommand request)
    {
        if(account.Selected is not null||account.Phase is not (LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList)
            ||request.Mode>1||request.Direction>1||request.SourceArea>1||request.DestinationArea>1
            ||request.Mode==1&&(request.Direction!=0||request.SourceArea==0&&request.DestinationArea==0))
            throw new InvalidDataException("Roster drag phase or mode is unsupported");
        var positions=Positions(account.Characters);
        var ordinary=account.Characters.Where(c=>positions[c.Id].Showcase==0).OrderBy(c=>positions[c.Id].Order).Select(c=>c.Id).ToList();
        ushort? Resolve(byte area,uint index)
        {
            if(area==0)
            {
                if(index>=account.Characters.Length)throw new InvalidDataException("Roster row index is absent");
                ushort id=account.Characters[(int)index].Id;
                if(positions[id].Showcase!=0)throw new InvalidDataException("Roster row belongs to the showcase");
                return id;
            }
            if(index is 0 or >255)throw new InvalidDataException("Showcase position exceeds its native width");
            return positions.Where(p=>p.Value.Showcase==index).Select(p=>(ushort?)p.Key).SingleOrDefault();
        }
        ushort source=Resolve(request.SourceArea,request.SourceIndex)??throw new InvalidDataException("Showcase source is empty");
        bool emptyOrdinary=request.Mode==0&&request.SourceArea==1&&request.DestinationArea==0&&ordinary.Count==0
            &&request.DestinationIndex==0&&request.Direction==1;
        ushort? target=emptyOrdinary?null:Resolve(request.DestinationArea,request.DestinationIndex);
        if(target==source)throw new InvalidDataException("Roster drag source and target are identical");
        if(request.Mode==1)
        {
            ushort other=target??throw new InvalidDataException("Swap requires two occupied roster positions");
            byte oldShowcase=positions[source].Showcase;
            bool targetWasOrdinary=positions[other].Showcase==0;
            positions[source]=positions[source] with {Showcase=positions[other].Showcase};
            positions[other]=positions[other] with {Showcase=oldShowcase};
            if(oldShowcase==0)ordinary[ordinary.IndexOf(source)]=other;
            else if(targetWasOrdinary)ordinary[ordinary.IndexOf(other)]=source;
        }
        else if(request.DestinationArea==1)
        {
            if(target is not null)throw new InvalidDataException("Move requires an empty showcase position");
            ordinary.Remove(source);positions[source]=positions[source] with {Showcase=checked((byte)request.DestinationIndex)};
        }
        else
        {
            ordinary.Remove(source);
            int at=target is {} destination?ordinary.IndexOf(destination)+(request.Direction==0?1:0):0;
            ordinary.Insert(at,source);positions[source]=positions[source] with {Showcase=0};
        }
        var order=ordinary.Concat(positions.Where(p=>p.Value.Showcase>0).OrderBy(p=>p.Value.Showcase).Select(p=>p.Key)).ToArray();
        for(int index=0;index<order.Length;index++)positions[order[index]]=positions[order[index]] with {Order=checked((byte)index)};
        return account.Characters.Select(c=>c.Gameplay.RosterPosition==positions[c.Id]?c:c with
            {Revision=checked(c.Revision+1),Gameplay=c.Gameplay with {RosterPosition=positions[c.Id]}}).ToImmutableArray();
    }
}
