using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal sealed class ChannelTownFeatureTestStore(LocalAssetsSnapshot assets):ILocalAssetsStore,ILocalDamageFontStore
{
    public int Prepares {get;private set;}
    public LocalChannelTownScene? LastTownScene {get;private set;}
    public LocalRuneReconfigurationPlan? RunePlan {get;private set;}
    public LocalDamageFontPlan? FontPlan {get;private set;}
    public LocalRuneSynthesisPlan? SynthesisPlan {get;private set;}
    public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(assets);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        =>throw new InvalidOperationException("A channel feature must retain its dedicated proof");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareRuneReconfigurationAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRuneReconfigurationPlan plan,CancellationToken token)
    {
        LocalRuneReconfigurationRules.ValidatePlan(account,before,plan);RunePlan=plan;
        return Prepare(account,before,plan.Character,plan.Assets);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareDamageFontAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDamageFontPlan plan,CancellationToken token)
    {
        LocalDamageFontRules.ValidatePlan(account,before,plan);FontPlan=plan;
        return Prepare(account,before,plan.Character,plan.Assets);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareRuneSynthesisAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRuneSynthesisPlan plan,CancellationToken token)
    {
        LocalRuneSynthesisRules.ValidatePlan(account,before,plan);SynthesisPlan=plan;
        return Prepare(account,before,plan.Character,plan.Assets);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalChannelTownScene scene,CancellationToken token)
    {
        scene.RequireTown(expected);LastTownScene=scene;
        LocalAssetsRules.ValidateGameplayPlan(expected,before,character,next,townScene:scene);
        var materialized=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=Guid.NewGuid()}:row));
        return Prepare(expected,before,character,materialized);
    }
    private ValueTask<IPreparedLocalAssetsWrite> Prepare(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        Prepares++;
        bool unchanged=LocalItemRules.SameAssets(before,next)&&LocalAssetsRules.SameAccountFacts(account,account with {Selected=character});
        var actual=next with {Revision=unchanged?before.Revision:before.Revision+1};
        character=character with {Gameplay=character.Gameplay.MaterializeSpecialAssets(Guid.NewGuid,()=>1)};
        return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(LocalAssetsRules.ProposedGameplayAccount(account,before,character,actual),actual));
    }
    private sealed class Write(LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit(){}
        public void Dispose(){}
    }
    internal static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelState channel,params IModuleState[] extra)
        =>new(account.OwnerGuid,new(true,0,null,new IModuleState[]{account,assets,channel}.Concat(extra).ToImmutableDictionary(state=>state.GetType())));
    internal static IEnumerable<(LocalAccountSnapshot Account,LocalChannelState Channel)> Lobbies(LocalAccountSnapshot account)
    {
        foreach(var definition in LocalSpecialChannelRules.Channels)
        {
            var c=account.Selected!;
            if(definition.RequiredQuest!=0)c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Cleared=c.Gameplay.Quests.Cleared.SetItem(definition.RequiredQuest,1)}}};
            yield return(account with {Phase=LocalEntryPhase.Selected,Selected=c,Characters=[c]},
                new(LocalChannelKind.SpecialLobby,true,new(definition.Town,definition.LobbyArea,500,330,5))
                {SpecialChannelId=definition.Id,SelectionGeneration=7});
        }
        foreach(var(kind,id,town,quest) in new (LocalChannelKind,ushort,ushort,ushort)[]{
            (LocalChannelKind.Oculus,63,81,12167),(LocalChannelKind.Prey,50,59,8935),
            (LocalChannelKind.Siroco,67,83,12312),(LocalChannelKind.Ozma,76,98,12422)})
        {
            var c=account.Selected!;
            c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(quest,1)}}};
            yield return(account with {Phase=LocalEntryPhase.TownReady,Selected=c,Characters=[c]},
                new(kind,true,new(town,1,500,330,5)){SpecialChannelId=id,SelectionGeneration=7});
        }
    }
}
