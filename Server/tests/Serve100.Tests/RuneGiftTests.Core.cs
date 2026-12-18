using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneGiftTests
{
    internal static IEnumerable<(string,Func<Task>)> CoreCases()
    {
        yield return("Rune gift colors are distinct and resolve zero before persistence",RuneColors);
        yield return("Rune gift native list46 vector preserves camp bytes and complete saved tails",RuneInventory);
        yield return("Rune gift lottery exact class rarity weights and unadvanced fallback",RuneWeights);
        yield return("Rune gift full destination rejects before lottery and grants only the single freed slot",RuneCapacity);
        yield return("Rune gift selection UI action requires complete matching unique talisman rewards",RuneSelectionAction);
        yield return("Rune gift restricted talisman preserves both instance flags source and complete randomized core",RuneRestrictedGifts);
    }
    private static Task RuneColors()
    {
        var product=LocalPvfGiftSpecialResources.Parse(100400002,RuneText,RuneHash);int draws=0;
        var grant=LocalGiftSpecialRewards.Create(product,0,RuneNow,runeSelection:new(100400002,2,3,0),random:upper=>{Check.Equal(3UL,upper);draws++;return 2;});
        Check.Equal(1,draws);Check.Equal((byte)2,grant.Rune!.First);Check.Equal((byte)3,grant.Rune.Second);Check.Equal((byte)5,grant.Rune.Third);
        Check.Bytes([2,3,5],grant.Core153.AsSpan(114,3).ToArray());
        _=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]);
        var probe=LocalGiftSpecialRewards.Create(product,0,RuneNow,1,random:_=>throw new Exception("Preflight drew a socket color"));
        Check.Bytes([1,2,3],probe.Core153.AsSpan(114,3).ToArray());
        var partial=LocalGiftSpecialRewards.Create(product,0,RuneNow,runeSelection:new(100400002,0,2,3),
            random:upper=>{Check.Equal(3UL,upper);return 2;});
        Check.Bytes([5,2,3],partial.Core153.AsSpan(114,3).ToArray());
        Check.Throws<InvalidDataException>(()=>LocalGiftSpecialRewards.Create(product,0,RuneNow,1,new(100400002,2,2,0)));
        foreach(var choice in new[]{new Serve100.Game.LocalGiftBoxRuneSelection(100400003,1,2,3),new(100400002,6,1,2),new(100400002,1,255,2)})
            Check.Throws<InvalidDataException>(()=>LocalGiftSpecialRewards.Create(product,0,RuneNow,1,choice));
        Check.Throws<InvalidDataException>(()=>LocalGiftSpecialRewards.Create(product,0,RuneNow,random:_=>5));
        return Task.CompletedTask;
    }
    private static Task RuneInventory()
    {
        var product=LocalPvfGiftSpecialResources.Parse(100400002,RuneText,RuneHash);
        var grant=LocalGiftSpecialRewards.Create(product,0,RuneNow,1,new(100400002,1,2,3));
        var saved=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]).MaterializeSpecialAssets(Guid.NewGuid,()=>0);
        var row=saved.SpecialAssets.Items.Single();var wire=LocalRuneAssetsPackets.Bag([LocalSpecialAssetsModule.ItemView(row)]);
        Check.Equal(156,wire.Length);Check.Bytes([46,1,0],wire[..3]);
        Check.Equal(100400002u,BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(5)));
        Check.Bytes([1,2,3],wire[117..120]);Check.Bytes([0,0],wire[120..122]);
        var opened=LocalRuneAssetsPackets.Opened(65,LocalSpecialAssetsModule.ItemView(row));
        Check.Equal(160,opened.Length);Check.Bytes([1,65,0],opened[..3]);
        Check.Bytes([1,2,3],opened[117..120]);Check.Bytes(new byte[34],opened[122..156]);
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(opened.AsSpan(156)));
        Check.Bytes([46,0,0],LocalRuneAssetsPackets.Bag([]));
        var tail=row with {Core153=row.Core153.SetItem(140,0xA5)};
        LocalSpecialAssetsRules.Validate(new([tail]));Check.Equal((byte)0xA5,tail.Core153[140]);
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.Validate(new([row with {Core153=row.Core153.SetItem(114,5)}])));
        Check.Throws<ProtocolException>(()=>LocalRuneAssetsPackets.Bag([LocalSpecialAssetsModule.ItemView(row with {Slot=320})]));
        Check.Throws<ProtocolException>(()=>LocalRuneAssetsPackets.Bag([LocalSpecialAssetsModule.ItemView(row),LocalSpecialAssetsModule.ItemView(row)]));
        return Task.CompletedTask;
    }
    private static Task RuneWeights()
    {
        var product=LocalPvfGiftSpecialResources.Parse(100400002,RuneText,RuneHash);
        LocalRuneGiftCandidate Candidate(uint id,byte grow,byte rarity)=>new(id,0,grow,rarity,1,9,product with
            {Template=product.Template with {TemplateId=id,Rune=product.Template.Rune! with {GrowType=grow,Rarity=rarity}}});
        var candidates=new[]{Candidate(100400002,1,3),Candidate(100400003,2,3),Candidate(100400004,2,3),
            Candidate(100400307,1,2),Candidate(100400308,2,2),Candidate(100400309,2,2)}.ToImmutableArray();
        var source=PersistenceBox;
        var definition=new LocalRuneRandomBoxDefinition(source,1,0,500,[new(2,9700),new(3,300)],candidates);
        var character=new LocalCharacter(1,0,"RUNE",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty};
        character=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=1}}};
        var entries=LocalRuneGiftRules.Pools(character,definition).Single().Entries;
        ulong own=entries.Where(e=>e.Reward.TemplateId is 100400002 or 100400307).Aggregate(0UL,(sum,e)=>sum+e.Weight);
        ulong total=entries.Aggregate(0UL,(sum,e)=>sum+e.Weight);
        Check.Equal(own*10000,total*500);
        ulong unique=entries.Where(e=>e.Reward.TemplateId<100400300).Aggregate(0UL,(sum,e)=>sum+e.Weight);
        Check.Equal(unique*10000,total*300);
        var unadvanced=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=0}}};
        var fallback=LocalRuneGiftRules.Pools(unadvanced,definition with {OwnClassChance=10000}).Single().Entries;
        Check.Equal(6,fallback.Length);
        Check.Equal(1,fallback.Where(e=>e.Reward.TemplateId<100400300).Select(e=>e.Weight).Distinct().Count());
        return Task.CompletedTask;
    }
    private static Task RuneCapacity()
    {
        var product=LocalPvfGiftSpecialResources.Parse(100400002,RuneText,RuneHash);
        var grant=LocalGiftSpecialRewards.Create(product,0,RuneNow,1);
        var seed=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]).MaterializeSpecialAssets(Guid.NewGuid,()=>0).SpecialAssets.Items.Single();
        var rows=Enumerable.Range(0,80).Select(i=>seed with {InstanceId=Guid.NewGuid(),Slot=(ushort)i,
            Rune=seed.Rune! with {DetailId=Guid.NewGuid()}}).ToImmutableArray();
        var character=new LocalCharacter(1,0,"RUNE",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,SpecialAssets=new(rows)}};
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var boxGrant=LocalGiftBoxRules.Grant(PersistenceBox,1,RuneNow);
        var before=new LocalAssetsSnapshot(owner,1,1,character.Revision,[])
            {Items=[new(Guid.NewGuid(),PersistenceBox,1,0,65,boxGrant.Attributes,boxGrant.Raw119,[])]};
        var definition=new LocalGiftBoxDefinition(PersistenceBox,-1,[])
            {RandomUse=true,SetDisjointInstanceType=true,SetBanTransportStone=true,
                RandomPools=[new(1,[new(1,new(100400002,1,null){SpecialProduct=product,AttachType=1})])]};
        int draws=0;
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],definition,RuneNow,random:_=>{draws++;return 0;}));
        Check.Equal(0,draws);Check.Equal(80,character.Gameplay.SpecialAssets.Items.Length);
        character=character with {Gameplay=character.Gameplay with {SpecialAssets=new(rows.Where(r=>r.Slot!=37).ToImmutableArray())}};
        account=account with {Selected=character,Characters=[character]};
        var opened=LocalGiftBoxRules.Plan(account,before,65,[],definition,RuneNow,random:_=>{draws++;return 0;});
        Check.True(draws>0);Check.Equal(80,opened.Character.Gameplay.SpecialAssets.Items.Length);
        var added=opened.Character.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==Guid.Empty);
        Check.Equal((ushort)37,added.Slot);
        Check.True(added.Attributes.DisjointRestricted&&added.Attributes.BanTransportStone);
        Check.True(LocalItemRules.All(opened.Assets).All(r=>r.Template.TemplateId!=PersistenceBoxId));
        return Task.CompletedTask;
    }
    private static Task RuneSelectionAction()
    {
        const string action="[action type]\n`[rune random box]` 1 5\n[/action type]\n";
        const string source="[stackable type]\n`[booster selection]` 0\n[booster selection num]\n1\n[booster select category]\n0 0\n[equipment]\n100400002 1\n[/equipment]\n[/booster select category]\n";
        var product=LocalPvfGiftSpecialResources.Parse(100400002,RuneText,RuneHash);
        LocalGiftBoxDefinition Parse(string text,LocalGiftSpecialProduct reward)=>LocalPvfGiftBoxCatalog.Parse(PersistenceBox,text,
            (id,count,reason)=>new(id,count,null,reason){SpecialProduct=reward,AttachType=reward.AttachType});
        Check.Equal(1,Parse(source+action,product).SelectionCount);
        foreach(string invalid in new[]{source+action.Replace("1 5","1 0"),source+action+action,
            source+action+"[/action type]\n",source+"[/action type]\n"+action,
            source+action.Replace("[/action type]","[/action type]\n1"),source.Replace("selection]` 0","selection]` 6")+action})
            Check.Throws<InvalidDataException>(()=>Parse(invalid,product));
        Check.Throws<InvalidDataException>(()=>Parse(source+action,product with {Template=product.Template with {Rune=product.Template.Rune! with {Group=2}}}));
        Check.Throws<InvalidDataException>(()=>Parse(source+action,product with {Template=product.Template with {Rune=product.Template.Rune! with {Rarity=2}}}));
        return Task.CompletedTask;
    }
}
