using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class EquipmentAmalgamationTests
{
    private static Task CondensedChaosSourceContract()
    {
        var film=AcquisitionFilm();
        var source=new LocalItemTemplate(490021465,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64))
            {PvfGiftItem=true};
        string body="[stackable type]\n`[booster selection]` 0\n[set disjoint instance type]\n[set ban transport stone]\n"
            +"[booster selection num]\n1\n[booster select category]\n0 0\n[equipment]\n"+film.TemplateId+" 1\n[/equipment]\n[/booster select category]";
        LocalGiftBoxDefinition Parse(LocalItemTemplate template,string text,LocalItemTemplate reward)
            =>LocalPvfGiftBoxCatalog.Parse(template,text,(id,count,reason)=>new(id,count,reward,reason));
        Check.True(Parse(source,body,film).SetEpicExchangeInstanceType,"The proven condensed chaos acquisition must retain unlimited exchange eligibility");
        Check.True(!Parse(source with {TemplateId=490021466},body,film).SetEpicExchangeInstanceType);
        foreach(string bad in new[]{body.Replace("[set ban transport stone]\n",""),body.Replace("[set disjoint instance type]\n",""),
            body.Replace("selection num]\n1","selection num]\n2"),body.Replace(film.TemplateId+" 1",film.TemplateId+" 2")})
            Check.Throws<InvalidDataException>(()=>Parse(source,bad,film));
        Check.Throws<InvalidDataException>(()=>Parse(source,body,source));
        Check.Throws<InvalidDataException>(()=>Parse(source,body,EquipmentSelectionTests.Items.Get(EquipmentSelectionTests.Weapon)!));
        return Task.CompletedTask;
    }

    internal static Task ActualCondensedChaosGift()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var provider=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json"));
        string text=provider.ReadText(provider.ReadCommerceIndex("stackable").Entries[490021465],1024*1024);
        Check.True(text.Contains("浓缩的混沌灵念礼盒",StringComparison.Ordinal)&&!text.Contains("[set epic exchange instance type]",StringComparison.Ordinal));
        var quests=new LocalQuestCatalog(provider);quests.Prepare([12434]);var quest=quests.Get(12434)!;
        Check.True(quest.UnsupportedReason is null);Check.True(quest.Required.SelectMany(row=>row).Contains((ushort)12422));
        Check.True(quest.Materials.Contains(new(490021192,293)));
        Check.True(quest.Rewards.Concat(quest.RewardRows.Select(row=>row.Item)).Contains(new LocalQuestItemRequirement(490021465,1)));
        var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare([490021465]);
        var gift=catalog.Get(490021465)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(490021465u));
        Check.True(gift.SetEpicExchangeInstanceType,"Actual quest box promises unlimited exchange but omitted acquisition eligibility");
        Check.True(gift.SetDisjointInstanceType&&gift.SetBanTransportStone);Check.Equal(1,gift.SelectionCount);
        Check.Equal(5,gift.Categories.Length);Check.Equal(25,gift.Categories.SelectMany(category=>category.Rewards).Select(reward=>reward.TemplateId).Distinct().Count());
        var (account,empty)=AcquisitionState();var now=new DateTimeOffset(2026,11,20,0,0,0,TimeSpan.Zero);
        var source=LocalGiftBoxRules.Grant(gift.Template,1,now);
        var before=LocalItemRules.WithItems(empty,[new(Guid.NewGuid(),gift.Template,1,0,65,source.Attributes,source.Raw119,[])]);
        foreach(var category in gift.Categories)
        {
            Check.Equal(5,category.Rewards.Length);Check.True(category.UnavailableReason is null);
            foreach(var reward in category.Rewards)
            {
                var plan=LocalGiftBoxRules.Plan(account,before,65,[new(reward.TemplateId,0)],gift,now,category.Index,category.SubIndex);
                var item=LocalItemRules.All(plan.Assets).Single();
                Check.True(item.Attributes.EpicExchangeInstance&&item.Attributes.DisjointRestricted&&item.Attributes.BanTransportStone);
                Check.True(item.Raw119[114] is 1 or 2 or 3);Check.Equal(1,plan.Debits.Length);
                Check.Equal(before.Items.Single().InstanceId,plan.Debits.Single().InstanceId);
                Check.True(LocalItemRules.SupportedNew(item));
                var restored=JsonSerializer.Deserialize<LocalItemAsset>(JsonSerializer.Serialize(item))!;Check.True(LocalItemRules.Same(item,restored));
                byte[] full=Find(LocalAssetsModule.BagPacket(plan.Assets),5,item.Template.TemplateId);
                var delta=LocalInventoryAcquisitionModule.Delta(before,plan.Assets).Select(body=>Find(body,3,item.Template.TemplateId,false))
                    .Single(row=>row.Length!=0);
                Check.Bytes(full,delta);Check.Equal((byte)1,(byte)(full[119]&1));Check.Equal((byte)1,full[109]);Check.Equal((byte)1,(byte)(full[123]&1));
                Check.Equal(item.Raw119[114],full[114]);
            }
        }
        return Task.CompletedTask;

        static byte[] Find(byte[] body,int header,uint template,bool require=true)
        {
            for(int at=header;at+153<=body.Length;at+=153)
                if(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+2))==template)return body.AsSpan(at,153).ToArray();
            if(require)throw new InvalidDataException("Expected acquired equipment in the native inventory projection");
            return [];
        }
    }
}
