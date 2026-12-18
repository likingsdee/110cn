using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GuardianGemAcquisitionTests
{
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-11-14T00:00:00+08:00");
    internal const uint GiftId=490011649;
    internal const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    internal const string GemText="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[stackable type]\n`[flag gem]` 0\n[stack limit]\n1000\n[packagable]\n0\n[enchant]\n[equipment physical defense]\n270 270\n[/enchant]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guardian gems retain strict PVF acquisition shape and historical template JSON bytes",Templates);
        yield return("Guardian gems use their own56 stack slots and preserve complete UID core across transfers",Containers);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual guild guardian-gem gift prepares and opens every complete weighted reward through inventory38",Actual);
    }
    internal static LocalAccountSnapshot Account()
    {
        var character=new LocalCharacter(2,0,"GIFT",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),8,2,1,1,1,0,Hash)
            {Gameplay=LocalGameplayProfile.Empty with{Initialized=true,Progression=LocalProgressionState.Empty with{Hp=100}}};
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
    }
    internal static LocalItemAsset Item(LocalItemTemplate template,uint count,byte location,ushort slot)
    {
        var grant=LocalGiftBoxRules.Grant(template,count,Now);
        return new(Guid.NewGuid(),template,count,location,slot,grant.Attributes,grant.Raw119,[]);
    }
    private static Task Templates()
    {
        var template=LocalPvfItemTemplates.Parse(90001,false,GemText,Hash);
        Check.True(template.GuardianGem);Check.True(LocalItemRules.ValidTemplate(template));
        Check.True(JsonSerializer.Serialize(template).Contains("\"GuardianGem\":true",StringComparison.Ordinal));
        foreach(string altered in new[]{GemText.Replace("`[flag gem]` 0","`[flag gem]` 1"),GemText.Replace("[packagable]\n0","[packagable]\n1"),
            GemText.Replace("1000","1001"),GemText.Replace("[minimum level]\n1","[minimum level]\n2"),GemText.Replace("`[trade]`","`[account]`"),
            GemText+"[packagable]\n0\n",GemText+"[usable period]\n30\n",GemText+"[trade limit]\n1 `[account]`\n",GemText+"[unknown detail]\n1\n"})
        {
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(90001,false,altered,Hash));
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(90001,false,altered,Hash));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(90001,true,GemText,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(90004,false,GemText,Hash));
        foreach(var altered in new[]{template with{TemplateId=90004},template with{Kind=LocalItemKind.Equipment},template with{StackLimit=1001},
            template with{PetConsumable=true},template with{PvfGiftItem=true},template with{ResourceExpiration=2000000000}})
            Check.True(!LocalItemRules.ValidTemplate(altered));
        var legacy=new LocalItemTemplate(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
            {WeaponQualification=LocalWeaponQualification.None};
        // Frozen wire-independent save from before GuardianGem and RentalWeapon existed.
        const string historical="""{"TemplateId":110,"Kind":2,"FirstBagSlot":65,"LastBagSlot":120,"WornSlot":65535,"StackLimit":1000,"MaximumDurability":0,"MinimumLevel":1,"UsableJobs":65535,"ResourceHash":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","WornSlotIsNative":false,"CashPackage":false,"CashPackageReward":false,"PvfGiftItem":false,"AccountAfterFirstTrade":false,"MonsterCard":false,"InitialSealed":false,"ResourceExpiration":null,"FateCollection":false,"AccountCommonInventory":false,"PetConsumable":false,"CharmEnergy":false,"WeaponQualification":{"Verified":true,"Jobs":[],"Valid":true},"RelativeLifetimeSeconds":0,"DailyDeletion":false,"WeeklyDeletionDay":null,"FatigueTimeMonthlyDeletion":false}""";
        byte[] original=System.Text.Encoding.UTF8.GetBytes(historical);
        Check.Equal("BE83BCCE6436BBA461A25330A6FC93726E1745D0BD91B73AFB5F5C151011B28D",Convert.ToHexString(SHA256.HashData(original)));
        var cold=JsonSerializer.Deserialize<LocalItemTemplate>(original)!;Check.True(!cold.GuardianGem&&!cold.RentalWeapon);
        byte[] current=JsonSerializer.SerializeToUtf8Bytes(legacy);
        Check.True(!JsonSerializer.Serialize(legacy).Contains("GuardianGem",StringComparison.Ordinal));
        Check.Bytes(current,JsonSerializer.SerializeToUtf8Bytes(cold));
        return Task.CompletedTask;
    }
    private static Task Containers()
    {
        var template=LocalPvfItemTemplates.Parse(90001,false,GemText,Hash);var account=Account();
        var row=Item(template,1000,38,56);var medal=Item(MedalDropTests.Template,1,38,0);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,2,0,[]){Items=[row,medal]};
        LocalAssetsRules.Validate(before,account);
        var move=new LocalAssetMove(1,38,56,90001,1000,2,0,0,0,uint.MaxValue,0,0);
        var moved=LocalAssetsRules.PlanContainerMove(account,before,move).Next;
        var cargo=moved.Items.Single(item=>item.InstanceId==row.InstanceId);
        Check.True(LocalItemRules.Same(row with{Location=2,Slot=0},cargo));
        var movedAccount=LocalAssetsRules.ProposedAccount(account,before,moved);
        var returned=LocalAssetsRules.PlanContainerMove(movedAccount,moved,new(2,2,0,90001,1000,38,ushort.MaxValue,0,0,uint.MaxValue,0,0)).Next;
        Check.True(LocalItemRules.Same(row,returned.Items.Single(item=>item.InstanceId==row.InstanceId)));
        foreach(var invalid in new[]{row with{Slot=55},row with{Slot=112},row with{Location=0,Slot=65},row with{Location=3,Slot=32}})
            Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(invalid,before));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanContainerMove(account,before,move with{DestinationList=0,DestinationSlot=65}));
        var filled=before with{Items=Enumerable.Range(56,56).Select(slot=>row with{InstanceId=Guid.NewGuid(),Slot=(ushort)slot}).Append(medal).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(account,filled,LocalGiftBoxRules.Grant(template,1,Now)));
        Check.Equal(57,filled.Items.Length);Check.True(LocalItemRules.Same(medal,filled.Items.Single(item=>item.Slot==0)));
        var packet=LocalAssetsModule.MedalPacket(filled);Check.Equal(3+57*153,packet.Length);
        Check.Bytes(new byte[]{38,57,0},packet[..3]);
        Check.Throws<ProtocolException>(()=>LocalMedalPackets.Inventory([LocalAssetsModule.ItemView(row with{Slot=55})]));
        Check.Throws<ProtocolException>(()=>LocalMedalPackets.Inventory([LocalAssetsModule.ItemView(medal with{Slot=56})]));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);var items=new LocalPvfItemTemplates(resources);
        Check.Equal(1,catalog.PrepareGiftBoxes([GiftId],items));
        var gift=catalog.FindGiftBox(GiftId)??throw new Exception(catalog.GiftBoxUnavailableReasons.GetValueOrDefault(GiftId));
        items.Prepare(catalog.GiftTemplateIds.Append(GiftId));
        Check.True(gift.RandomUse);Check.Equal((ushort)160,gift.RequestOpcode);
        var pool=gift.RandomPools.Single();Check.Equal(39,pool.Entries.Length);
        Check.True(pool.Entries.All(entry=>entry.Reward.Template is not null&&entry.Reward.UnavailableReason is null),
            string.Join(";",pool.Entries.Where(entry=>entry.Reward.Template is null).Select(entry=>entry.Reward.UnavailableReason)));
        var account=Account();var source=Item(gift.Template,1,0,65);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,2,0,[]){Items=[source]};
        int start=0;
        foreach(var entry in pool.Entries)
        {
            var reward=entry.Reward;var template=reward.Template!;
            Check.Equal(items.Get(reward.TemplateId),template);Check.Equal(1u,reward.Count);
            Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal(1000u,template.StackLimit);
            Check.Equal((byte)38,LocalItemRules.BagLocation(template));
            var plan=LocalGiftBoxRules.Plan(account,before,65,[],gift,Now,random:_=>(ulong)start);
            var acquired=LocalItemRules.All(plan.Assets).Single();
            Check.Equal(reward.TemplateId,acquired.Template.TemplateId);Check.Equal((byte)38,acquired.Location);
            Check.Equal((ushort)56,acquired.Slot);Check.Equal(1u,acquired.Count);
            Check.Equal(119,acquired.Raw119.Length);Check.True(acquired.Detail.IsDefaultOrEmpty);
            Check.True(LocalItemRules.OrdinaryNew(acquired));
            Check.Equal(0,plan.Character.Gameplay.SpecialAssets.Items.Length);
            LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
            var packet=LocalAssetsModule.MedalPacket(plan.Assets);Check.Bytes(new byte[]{38,1,0},packet[..3]);
            Check.Equal((ushort)56,BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(3)));
            Check.Equal(reward.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(5)));
            Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(9)));
            start=checked(start+(int)entry.Weight);
        }
        Check.Equal(100000,start);
        var first=pool.Entries[0].Reward.Template!;
        var full=before with{Items=Enumerable.Range(56,56).Select(slot=>Item(first,1000,38,(ushort)slot)).Append(source).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,full,65,[],gift,Now,random:_=>0));
        Check.True(LocalItemRules.Same(source,full.Items.Single(row=>row.InstanceId==source.InstanceId)));
        return Task.CompletedTask;
    }
}
