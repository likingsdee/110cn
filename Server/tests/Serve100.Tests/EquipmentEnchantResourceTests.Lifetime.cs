using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentEnchantResourceTests
{
    private static Task RelativeLifetime()
    {
        foreach(uint days in new uint[]{0,1,30,24855})
        {
            string bead=Bead+$"[usable period]\n{days}\n";
            var definition=LocalEquipmentCraftCatalog.ParseEnchant(7001,bead,Hash,Card,CardHash);
            Check.Equal(7002u,definition.CardTemplateId);
            Check.Equal(days*86400u,LocalPvfGiftItemTemplates.Parse(7001,false,bead,Hash).RelativeLifetimeSeconds);
        }
        foreach(string period in new[]{"","-1","1.5","30 60","24856","4294967296","30\n[usable period]\n30"})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead+"[usable period]\n"+period+"\n",Hash,Card,CardHash));
        foreach(string unknown in new[]{"[daily delete item]\n","[action usable place]\n`[dungeon]`\n[/action usable place]\n",
            "[action type]\n`[add fatigue]` 10\n"})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead+"[usable period]\n30\n"+unknown,Hash,Card,CardHash));
        return Task.CompletedTask;
    }
    private static Task ActualLifetimeBeads()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);
        var index=provider.ReadIndex("stackable",1024*1024);
        foreach(var pair in new (uint Bead,uint Card)[]{(490708105,490705784),(490708103,490705889),(490708104,490705890)})
        {
            var enchant=catalog.FindEnchant(pair.Bead)??throw new InvalidDataException("Actual thirty-day enchant bead unavailable: "+pair.Bead);
            Check.Equal(pair.Card,enchant.CardTemplateId);Check.True(enchant.EquipmentTypes.SequenceEqual(new[]{"[weapon]"}));
            Check.True(enchant.UpgradeLevels.SequenceEqual(new byte[]{0}));
            string path=index.Entries[pair.Bead];var template=LocalPvfGiftItemTemplates.Parse(pair.Bead,false,provider.ReadText(path,1024*1024),provider.Probe(path).Sha256);
            Check.Equal(2592000u,template.RelativeLifetimeSeconds);Check.Equal(template.ResourceHash,enchant.ResourceHash);
            var now=DateTimeOffset.UtcNow;var granted=LocalGiftBoxRules.Grant(template,1,now);
            var bead=new LocalItemAsset(Guid.NewGuid(),template,1,0,65,granted.Attributes,granted.Raw119,[]);
            Check.Equal(now.ToUnixTimeSeconds()+2592000,bead.Attributes.ExpiresAt!.Value);
            var targetTemplate=new EquipmentCraftTests.Templates().Get(EquipmentCraftTests.Weapon)!;
            var target=new LocalItemAsset(Guid.NewGuid(),targetTemplate,1,3,12,new(1234,targetTemplate.MaximumDurability),ImmutableArray.CreateRange(new byte[119]),[]);
            var character=new LocalCharacter(1,0,"Lifetime",0,100,0,5,new(ImmutableDictionary<string,long>.Empty),39,0,450,234,0,0,Hash)
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}},Worn=[target]};
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,character.Revision,[]){Items=[target,bead]};
            var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Enchant,3,12,0,SourceSlot:65,Selection:0);
            var scoped=new LifetimeCatalog(enchant);var plan=LocalEquipmentCraftRules.Plan(account,before,command,scoped,new EquipmentCraftTests.Templates(),0);
            var changed=LocalItemRules.All(plan.Assets).Single();Check.Equal(target.InstanceId,changed.InstanceId);
            Check.Equal(pair.Card,changed.Attributes.Enchantment);Check.Equal(pair.Card,BinaryPrimitives.ReadUInt32LittleEndian(changed.Raw119.AsSpan(14,4)));
            Check.Equal(pair.Bead,plan.Result.MaterialId);Check.Equal(0u,plan.Result.MaterialRemaining);
            Check.True(!LocalItemRules.All(plan.Assets).Any(i=>i.InstanceId==bead.InstanceId));
            Check.True(LocalEquipmentCraftRules.ValidateTransition(account,before,character,plan.Assets,scoped,new EquipmentCraftTests.Templates()).SetEquals([target.InstanceId]));
            var expiredRaw=bead.Raw119.ToArray();BinaryPrimitives.WriteInt32LittleEndian(expiredRaw.AsSpan(56,4),1);
            var expired=bead with {Attributes=bead.Attributes with {ExpiresAt=1},Raw119=expiredRaw.ToImmutableArray()};
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before with {Items=[target,expired]},command,scoped,new EquipmentCraftTests.Templates(),0));
            var wrongTarget=new LifetimeCatalog(enchant with {EquipmentTypes=["[shoes]"]});
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before,command,wrongTarget,new EquipmentCraftTests.Templates(),0));
        }
        return Task.CompletedTask;
    }
    private sealed class LifetimeCatalog(LocalEquipmentEnchantDefinition enchant):ILocalEquipmentCraftCatalog
    {
        private readonly EquipmentCraftTests.Catalog target=new();
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>target.FindEquipment(id);
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>id==enchant.BeadTemplateId?enchant:null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new InvalidOperationException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new InvalidOperationException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)=>target.RequireAccess(character,command);
    }
}
