using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobOperationTests
{
    public static IEnumerable<(string,Func<Task>)> ResourceCases()
    {
        yield return ("Expert bead production accepts the actual Sirocco card in both registered PVF recipes",ActualBeadRecipes);
    }

    private static Task ActualBeadRecipes()
    {
        const uint uniqueRecipe=10015132, legendaryRecipe=10159564, unrelatedRecipe=10015151;
        const uint cardId=10316083, beadId=10316084;
        string root=Program.ExternalFixtures;
        using var provider=new PvfResourceProvider(Path.Combine(root,"Script.pvf"),Path.Combine(root,"Client100Profile.json"));
        var catalog=new LocalExpertJobCatalog(provider);
        catalog.Prepare();
        var card=catalog.FindCard(cardId)!;
        Check.Equal(legendaryRecipe,card.RecipeId);
        Check.Equal(beadId,card.BeadId);
        Check.Equal((byte)6,card.Rarity);
        var recipe=catalog.FindRecipe(uniqueRecipe)!;
        var definition=catalog.FindJob(1)!;
        var (account,assets,_)=Fixture(1);
        var character=account.Selected!;
        var state=character.Gameplay.ExpertJob! with
        {
            Level=11,MachineLevel=11,Experience=definition.Levels[^1].Experience,
            Recipes=ImmutableHashSet.Create(uniqueRecipe,legendaryRecipe,unrelatedRecipe)
        };
        character=character with {Gameplay=character.Gameplay with {ExpertJob=state}};
        account=account with {Selected=character,Characters=[character]};

        var idx=provider.ReadIndex("stackable",1048576).Entries;
        var ids=recipe.Materials.Concat(recipe.BeadMaterials).Select(row=>row.ItemId).Append(cardId).Append(beadId);
        var templates=new ActualBeadTemplates(ids.ToDictionary(id=>id,id=>
            LocalPvfGiftItemTemplates.Parse(id,false,provider.ReadText(idx[id],1048576),provider.Probe(idx[id]).Sha256,monsterTemplateSource:true)));
        var now=DateTimeOffset.FromUnixTimeSeconds(Now);
        var cardGrant=LocalGiftBoxRules.Grant(templates.Get(cardId)!,2,now);
        var grants=recipe.Materials.Concat(recipe.BeadMaterials)
            .Select(row=>LocalGiftBoxRules.Grant(templates.Get(row.ItemId)!,row.Count*3,now)).Append(cardGrant).ToArray();
        assets=LocalAssetsRules.PlanGrant(account,assets,grants);
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>
        {
            if(row.InstanceId==Guid.Empty)row=row with {InstanceId=Guid.NewGuid()};
            return row.Template.TemplateId==cardId
                ?row with {Attributes=row.Attributes with {EnchantUpgradeCount=2},Raw119=row.Raw119.SetItem(18,2)}
                :row;
        }));
        character=character with {Revision=assets.Revision};
        account=account with {Selected=character,Characters=[character]};
        var source=assets.Items.Single(row=>row.Template.TemplateId==cardId);
        var body=new PacketWriter().U32(uniqueRecipe).U16(2).U16(source.Slot).Bytes();
        var dto=LocalExpertJobPackets.ReadCraft(body);
        var request=new LocalExpertJobCommand(1,LocalExpertJobOperation.Craft,dto.RecipeItemId,dto.Count,dto.TargetSlot);
        var plan=Plan(account,request);
        Check.Equal((ushort)2,plan.Result.Successes);
        Check.True(!plan.Assets.Items.Any(row=>row.Template.TemplateId==cardId));
        var bead=plan.Assets.Items.Single(row=>row.Template.TemplateId==beadId);
        Check.Equal(2u,bead.Count);
        Check.Equal((byte)2,bead.Attributes.EnchantUpgradeCount);
        Check.Equal((byte)2,bead.Raw119[18]);
        foreach(var material in recipe.Materials.Concat(recipe.BeadMaterials))
            Check.Equal(material.Count,plan.Assets.Items.Single(row=>row.Template.TemplateId==material.ItemId).Count);
        Check.Equal(state.Durability,plan.Character.Gameplay.ExpertJob!.Durability);
        LocalExpertJobOperations.ValidatePlan(account,assets,plan);
        Check.Equal((ushort)1,Plan(account,request with {Recipe=legendaryRecipe,Count=1}).Result.Successes);
        Check.Throws<InvalidDataException>(()=>Plan(account,request with {Recipe=unrelatedRecipe}));
        var onlyRequested=character with {Gameplay=character.Gameplay with {ExpertJob=state with {Recipes=ImmutableHashSet.Create(uniqueRecipe)}}};
        Check.Equal((ushort)2,Plan(account with {Selected=onlyRequested,Characters=[onlyRequested]},request).Result.Successes);
        var onlyLegendary=character with {Gameplay=character.Gameplay with {ExpertJob=state with {Recipes=ImmutableHashSet.Create(legendaryRecipe)}}};
        Check.Throws<InvalidDataException>(()=>Plan(account with {Selected=onlyLegendary,Characters=[onlyLegendary]},request));
        var low=character with {Gameplay=character.Gameplay with {ExpertJob=state with {Level=9,MachineLevel=9}}};
        Check.Throws<InvalidDataException>(()=>Plan(account with {Selected=low,Characters=[low]},request));
        return Task.CompletedTask;

        LocalExpertJobPlan Plan(LocalAccountSnapshot owner,LocalExpertJobCommand command)
            =>LocalExpertJobOperations.Plan(owner,assets,command,catalog,templates,Equipment,new Commerce(),17,Now);
    }

    private sealed class ActualBeadTemplates(IReadOnlyDictionary<uint,LocalItemTemplate> templates):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>templates.GetValueOrDefault(id);
    }
}
