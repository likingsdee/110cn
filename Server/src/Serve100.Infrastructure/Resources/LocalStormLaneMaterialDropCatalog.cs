using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Authorized local policy. The PVF identifies Iolite but does not supply its
// Storm Lane probability rows; do not present this as recovered native data.
public sealed class LocalStormLaneMaterialDropCatalog
{
    public const uint Iolite=10312876,GuideStone=10312874,Denominator=1_000_000,OrdinaryBaseChance=10_000;
    public const string Policy="LocalStormLaneIolite/ordinary-base1percent-scaled-final-boss-guarantee-one/v1";
    public const string Client110Policy="LocalStormLaneMaterials/iolite-and-guidestone-v2";
    private readonly LocalItemTemplate _template;
    private readonly LocalItemTemplate? _guideStone;
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),LocalDungeonDefinition> _definitions;
    public string Hash {get;}
    private LocalStormLaneMaterialDropCatalog(LocalItemTemplate template,ImmutableArray<LocalDungeonDefinition> definitions,LocalItemTemplate? guideStone=null)
    {
        _template=template;_guideStone=guideStone;_definitions=definitions.ToImmutableDictionary(d=>(d.Id,d.MazeIndex));
        string policyHeader=guideStone is null?Policy:Client110Policy+"\n"+guideStone.ResourceHash;
        Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(policyHeader+"\n"+LocalStormLaneRules.RewardMultiplier+"\n"+template.ResourceHash+"\n"
            +JsonSerializer.Serialize(definitions.Select(d=>new {d.Id,d.MazeIndex,d.ResourceHash})))));
    }
    public static LocalStormLaneMaterialDropCatalog? Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items,IEnumerable<LocalDungeonDefinition> definitions)
    {
        var selected=Select(definitions);if(selected.IsEmpty)return null;
        uint[] ids=resources.BudgetPolicy.IsClient110?[Iolite,GuideStone]:[Iolite];
        var templates=LocalMonsterDropItemTemplates.Prepare(resources,items,ids);
        if(!templates.TryGetValue(Iolite,out var template))throw new InvalidDataException("Storm Lane Iolite material template is unavailable");
        templates.TryGetValue(GuideStone,out var guideStone);
        return Parse(template,selected,resources.BudgetPolicy.IsClient110?guideStone:null);
    }
    public static LocalStormLaneMaterialDropCatalog Parse(LocalItemTemplate template,IEnumerable<LocalDungeonDefinition> definitions,LocalItemTemplate? guideStone=null)
    {
        if(template.TemplateId!=Iolite||template.Kind!=LocalItemKind.Stackable||!LocalMonsterDropItemTemplates.Supported(template))
            throw new InvalidDataException("Storm Lane Iolite requires its ordinary stackable template");
        LocalDungeonDropRules.ValidateReward(new(0,template));
        if(guideStone is not null)
        {
            if(guideStone.TemplateId!=GuideStone||guideStone.Kind!=LocalItemKind.Stackable||!LocalMonsterDropItemTemplates.Supported(guideStone))
                throw new InvalidDataException("Storm Lane Time's Guide Stone requires its ordinary stackable template");
            LocalDungeonDropRules.ValidateReward(new(0,guideStone));
        }
        return new(template,Select(definitions),guideStone);
    }
    private static ImmutableArray<LocalDungeonDefinition> Select(IEnumerable<LocalDungeonDefinition> definitions)
        =>definitions.Where(d=>LocalStormLaneRules.Supported(d.Id)&&d.Difficulty==4&&d.AllowsOrdinaryMonsterDrops)
            .OrderBy(d=>d.Id).ThenBy(d=>d.MazeIndex).ToImmutableArray();
    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        if(run.Definition is not {} definition||run.RunId==Guid.Empty||definition.DisableDrops
            ||!_definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)
            ||!prepared.MatchesPreparedVariant(definition)
            ||monster is not {Dummy:false,BlocksRoom:true,AiScriptIndex:null,HellPhase:0}||monster.Type>3)return [];
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("Storm Lane Iolite actor is not in the current generated room");
        bool finalBoss=room.X==definition.BossX&&room.Y==definition.BossY&&monster.Type==3;
        if(finalBoss)
            return _guideStone is null?[new(0,_template)]:[new(0,_template),new(0,_guideStone)];
        var draw=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
        ulong threshold=LocalStormLaneRules.ItemChance(run,OrdinaryBaseChance,Denominator);
        bool hitIolite=draw.Next(Denominator)<threshold;
        bool hitGuideStone=_guideStone is not null&&draw.Next(Denominator)<threshold;
        if(!hitIolite&&!hitGuideStone)return [];
        if(hitIolite&&hitGuideStone)return [new(0,_template),new(0,_guideStone)];
        return hitIolite?[new(0,_template)]:[new(0,_guideStone)];
    }
}
