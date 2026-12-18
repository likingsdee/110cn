using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class SupportGiftTests
{
    internal const uint Box=810060,OtherBox=810061,Ticket=810062,OtherTicket=810063,
        Device=810064,OtherDevice=810065,Secret=810066,OtherSecret=810067;
    internal static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-10-27T10:00:00+08:00");
    internal static readonly long Expiry=DateTimeOffset.Parse("2030-12-31T06:00:00+08:00").ToUnixTimeSeconds();
    internal static string Definition(uint id)
    {
        const string common="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
        if(id is Box or OtherBox)return common+"[attach type]\n`[account]`\n[stackable type]\n`[usable cera package]` 0\n[stack limit]\n1\n[usable period]\n15\n[package data]\n"
            +(id==Box?$"{Ticket} 1 {Device} 2 {Secret} 1":$"{OtherTicket} 1 {OtherDevice} 2 {OtherSecret} 1")+"\n[/package data]\n";
        string prefix=common+"[attach type]\n`[trade]`\n[expiration date]\n`2030-12-31 06:00:00`\n";
        if(id is Ticket or OtherTicket)return prefix+"[stackable type]\n`[etc]` 1\n[stack limit]\n1000\n["
            +(id==Ticket?"equipment reinforcement ticket]\n10":"equipment amplify reinforcement ticket]\n7")+" 100 `fixed` -1\n";
        if(id is Device or OtherDevice)return prefix+"[stackable type]\n`[town and dungeon]` 0\n[stack limit]\n1000\n[action type]\n`["
            +(id==Device?"portable upgrade":"portable amplify")+"]` 0 30\n[/action type]\n";
        return prefix+"[stackable type]\n`[item upgrad buff "+(id==Secret?"usual":"amplify")+" upgrade]` 1000\n[stack limit]\n100\n"
            +"[cool time]\n1800000\n[cooltime group]\n"+(id==Secret?"351":"352")
            +"\n[cooltime maintenance]\n1 1 1\n[effect maintenance]\n1 1 1 0\n[stat change duration]\n1800000 `myself`\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n";
    }
    internal static LocalItemTemplate Template(uint id)
    {
        string text=Definition(id);
        return LocalPvfGiftItemTemplates.Parse(id,false,text,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
    internal sealed class Items : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id is >=Box and <=OtherSecret?Template(id):new CommerceIntegrationTests.Items().Get(id);}
    internal static LocalCommerceCatalog Catalog()
    {
        var catalog=CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            foreach(uint id in Enumerable.Range((int)Box,8).Select(n=>(uint)n))
            {string path=$"stackable/support-{id}.stk";texts[path]=Definition(id);((Dictionary<long,string>)indices["stackable"])[id]=path;}
        });
        catalog.PrepareGiftBoxes([Box,OtherBox]);return catalog;
    }
    internal static Task Sources()
    {
        foreach(uint id in new[]{Ticket,OtherTicket,Device,OtherDevice,Secret,OtherSecret})
        {
            var template=Template(id);Check.True(template.PvfGiftItem);Check.Equal((ushort)65,template.FirstBagSlot);
            Check.Equal(id is Secret or OtherSecret?100u:1000u,template.StackLimit);
            Check.Equal(Expiry,template.ResourceExpiration!.Value);Check.True(LocalItemRules.ValidTemplate(template));
        }
        foreach(uint id in new[]{Secret,OtherSecret})
        foreach(string bad in new[]{Definition(id).Replace("upgrade]` 1000","upgrade]` 999"),
            Definition(id).Replace("1800000 `myself`","1800000 `party`"),Definition(id).Replace("1 1 1 0","1 1 1 1"),
            Definition(id)+"[socket]\n1\n",Definition(id)+"[action type]\n`[unknown]`\n",Definition(id)+"[cooltime group]\n351\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,bad,new string('A',64)));
        foreach(string limit in new[]{"0","-1","4294967296","many"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(Ticket,false,Definition(Ticket).Replace("[stack limit]\n1000","[stack limit]\n"+limit),new string('A',64)));
        return Task.CompletedTask;
    }
    internal static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare([490705614,490705615]);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(catalog.Templates.Values);
        foreach(var (id,first) in new[]{(490705614u,490705642u),(490705615u,490705645u)})
        {
            var box=catalog.Get(id)??throw new Exception(catalog.UnavailableReasons.GetValueOrDefault(id));
            Check.Equal((ushort)510,box.RequestOpcode);
            var character=new LocalCharacter(1,0,"SUPPORT",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,box.Template.ResourceHash);
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
            var grant=LocalGiftBoxRules.Grant(box.Template,1,Now);
            var source=new LocalItemAsset(Guid.NewGuid(),box.Template,1,0,74,grant.Attributes,grant.Raw119,[]);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source]};
            var plan=LocalGiftBoxRules.Plan(account,before,74,[],box,Now);
            Check.Equal(3,plan.Assets.Items.Length);Check.True(plan.Assets.Items.All(r=>r.InstanceId!=source.InstanceId));
            foreach(uint reward in new[]{first,first+1,first+2})
            {
                var row=plan.Assets.Items.Single(r=>r.Template.TemplateId==reward);
                Check.Equal(reward==first+1?2u:1u,row.Count);Check.Equal(Expiry,row.Attributes.ExpiresAt!.Value);
                Check.Equal(Expiry,(long)BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan()[56..]));
                Check.True(LocalItemRules.OrdinaryNew(row));Check.True(items.Get(reward) is not null);
                Check.Equal((byte)0,row.Raw119[13]);Check.Equal((byte)0,row.Raw119[89]);
            }
        }
        return Task.CompletedTask;
    }
}
