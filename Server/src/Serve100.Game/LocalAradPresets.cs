using System.Collections.Immutable;
using System.Text;

namespace Serve100.Game;

public sealed record LocalAradPreset(string Name,ImmutableArray<LocalAradMember> Members)
{
    public static LocalAradPreset Empty {get;}=new("",[default,default,default,default]);
}
public sealed partial record LocalAradAccountState
{
    public ImmutableDictionary<uint,LocalAradPreset> Presets {get;init;}=ImmutableDictionary<uint,LocalAradPreset>.Empty;
    public ImmutableArray<ushort> AbilityRanks {get;init;}=[0,0,0,0];
}

public abstract record LocalAradPresetCommand(bool IsNew):SessionCommand;
public sealed record LocalAradAbilityCommand(uint Index,uint Rank,bool IsNew):LocalAradPresetCommand(IsNew);
public sealed record LocalAradRenamePresetCommand(uint Slot,string Name,bool IsNew):LocalAradPresetCommand(IsNew);
public sealed record LocalAradEditPresetCommand(uint Slot,ImmutableArray<LocalAradMember> Members,LocalAradRosterSource? Source,bool IsNew)
    :LocalAradPresetCommand(IsNew);

public static class LocalAradPresetRules
{
    public static uint Remaining(LocalAradAccountState state,int level)
    {
        var ranks=state.AbilityRanks;
        if(ranks.IsDefault||ranks.Length!=4||ranks.Any(rank=>rank>40))
            throw new InvalidDataException("Invalid saved Arad ability ranks");
        int spent=ranks.Sum(rank=>(int)rank);
        if(spent>level)throw new InvalidDataException("Arad ability ranks exceed adventure level");
        return checked((uint)(level-spent));
    }

    public static LocalAradAccountState SetAbility(LocalAradAccountState state,int level,uint index,uint rank)
    {
        uint remaining=Remaining(state,level);
        if(index>4||rank>40||(index==4&&rank!=0))throw new InvalidDataException("Invalid Arad ability selection");
        var ranks=state.AbilityRanks;
        if(index==4)return remaining==level?state:state with {AbilityRanks=[0,0,0,0]};
        ushort current=ranks[(int)index];
        if(rank>remaining+current)throw new InvalidDataException("Insufficient Arad ability points");
        return current==rank?state:state with {AbilityRanks=ranks.SetItem((int)index,(ushort)rank)};
    }

    public static bool ValidName(string name)
    {
        if(name.Length is 0 or >9||name.Any(char.IsControl))return false;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try{return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetByteCount(name)<=20;}
        catch(EncoderFallbackException){return false;}
    }

    public static LocalAradAccountState SetPreset(LocalAradAccountState state,uint slot,string? name,
        ImmutableArray<LocalAradMember> members,LocalAradRoster? roster)
    {
        if(slot>=10)throw new InvalidDataException("Arad preset slot exceeds the native range");
        bool exists=state.Presets.TryGetValue(slot,out var saved);
        var preset=saved??LocalAradPreset.Empty;
        if(name!=null)
        {
            if(!ValidName(name)||!members.IsDefault)throw new InvalidDataException("Invalid Arad preset name");
            if(exists&&preset.Name==name)return state;
            preset=preset with {Name=name};
        }
        else
        {
            if(members.IsDefault||members.Length!=4||roster==null)throw new InvalidDataException("Arad preset requires four member slots");
            try{roster.ValidateMembers(members);}
            catch(InvalidDataException){throw new LocalAradRefusal(18);}
            if(exists&&preset.Members.SequenceEqual(members))return state;
            preset=preset with {Members=members};
        }
        return state with {Presets=state.Presets.SetItem(slot,preset)};
    }
}

public sealed record LocalAradPresetOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,ushort Error):IModuleOutcome
{
    public string Status=>Error==0?"Accepted":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Error==0&&Assets!=null?[Account,Assets]:[];
}

public sealed class LocalAradPresetExecutor(ILocalAradStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAradPresetCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        CommandEffect Result(LocalAccountSnapshot owner,LocalAssetsSnapshot? assets,ushort error=0)=>new("LocalAradPreset",new LocalAradPresetOutcome(owner,assets,error));
        var dungeon=context.Snapshot.Get<LocalDungeonState>();
        if(store is not ILocalAssetsStore assetsStore||
            !LocalAradDailyRules.CanUseAradInLobby(account,context.Snapshot)||
            dungeon?.Current(account)==true&&dungeon.Phase!=LocalDungeonPhase.Idle||
            context.Snapshot.Get<LocalPlayerTradeState>()?.Current(account)==true)return Result(account,null,3);
        LocalAradAccountState Apply(LocalAccountSnapshot owner)
        {
            if(owner.Selected==null||owner.Adventure.Name==null)throw new InvalidDataException("Arad presets require a named adventure");
            var arad=owner.Adventure.Arad;
            return request switch
            {
                LocalAradAbilityCommand ability=>LocalAradPresetRules.SetAbility(arad,owner.Adventure.Level,ability.Index,ability.Rank),
                LocalAradRenamePresetCommand rename=>LocalAradPresetRules.SetPreset(arad,rename.Slot,rename.Name,default,null),
                LocalAradEditPresetCommand edit=>LocalAradPresetRules.SetPreset(arad,edit.Slot,null,edit.Members,edit.Source?.Build(owner,arad)),
                _=>throw new InvalidDataException("Unknown Arad preset operation")
            };
        }
        try
        {
            var before=await assetsStore.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(before,account);
            var arad=Apply(account);
            if(ReferenceEquals(arad,account.Adventure.Arad))return Result(account,before);
            if(!request.IsNew)return Result(account,null,3);
            var adventure=account.Adventure with {Arad=arad};
            void Validate(LocalAccountSnapshot locked,LocalAssetsSnapshot actual)
            {
                LocalAssetsRules.Validate(actual,locked);
                if(!account.Adventure.Same(locked.Adventure)||!Apply(locked).Same(arad))
                    throw new InvalidDataException("Arad preset eligibility changed during the write");
            }
            var plan=new LocalAradMutation(adventure,account.Selected!,before,Validate);
            var write=await store.PrepareAradAsync(account,before,plan,token);
            try
            {
                if(!adventure.Same(write.ProposedAccount.Adventure))throw new InvalidDataException("Arad preset write changed the adventure");
                LocalPreparedGameplayProof.Validate(write,account with {Adventure=adventure},before,plan.Character,before);
                return new("LocalAradPreset",Prepared:new LocalDungeonPreparedEffect(write,
                    Result(write.ProposedAccount,write.ProposedAssets),Result(account,null,3)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalAradRefusal refusal){return Result(account,null,refusal.Code);}
        catch(LocalEntryPersistenceException){return Result(account,null,3);}
        catch(InvalidDataException){return Result(account,null,19);}
    }
}
