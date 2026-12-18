using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalBackgroundTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Background native1724 selection and1767 directory preserve group IDs permanent rights and reject malformed shape",Packets);
        yield return("Background 110CN tolerates one redundant image terminator between complete entries",Client110ImageTerminator);
        yield return("Background 110CN permanent source validates field image target and keeps full gift binding",Client110Source);
        yield return("Background unlock preserves complete source core and atomically changes only the permanent account directory",Unlock);
        yield return("Background Host roster507242 and1724 use independent authoritative1767 projections without a forged selection ACK",HostProjection);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF2021 knight account background resolves all default catalog IDs and preserves its intact permanent unlock source",ActualResources);
        yield return("Actual110 background tokens load all four Divine Realm designs and diagnose a temporary source",ActualClient110Sources);
    }
    private static Task ActualClient110Sources()
    {
        const string pvfPath=@"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath=@"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if(!File.Exists(pvfPath)||!File.Exists(profilePath))
            return Task.CompletedTask;
        using var provider=new PvfResourceProvider(pvfPath,profilePath,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalBackgroundResources(provider);
        Check.Equal(5,catalog.Prepare([490708649,490714373,10315506,490714374,490714375,490714376]));
        for(int i=0;i<4;i++)
        {
            uint templateId=490714373u+(uint)i;
            var source=catalog.GetSource(templateId)!;
            Check.Equal((ushort)(16+i),source.Id);
            Check.True(source.Template.PvfGiftItem);
            Check.Equal(provider.Probe($"stackable/cash/chn_{templateId}.stk").Sha256,source.Template.ResourceHash);
        }
        Check.True(catalog.GetSource(10315506) is null);
        Check.True(catalog.UnsupportedSources.ContainsKey(10315506));
        Check.Equal(1,catalog.UnsupportedSources.Count);
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalBackgroundResources(provider);Check.Equal(1,catalog.Prepare([490708649]));
        for(ushort id=0;id<6;id++){Check.True(catalog.Contains(0,id));Check.True(catalog.Contains(1,id));}
        Check.True(!catalog.Contains(0,6));Check.True(catalog.GetSource(490709552) is null);
        var source=catalog.GetSource(490708649)!;Check.Equal((byte)1,source.Group);Check.Equal((ushort)3,source.Id);
        Check.True(source.Template.PvfGiftItem);Check.True(source.Template.ResourceExpiration>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Check.Equal((ushort)65,source.Template.FirstBagSlot);Check.Equal((ushort)120,source.Template.LastBagSlot);
        return Task.CompletedTask;
    }
    private static Task Packets()
    {
        Check.Equal(new LocalBackgroundSelection(1,3),LocalBackgroundPackets.ReadSelection([1,3,0]));
        var state=new LocalBackgroundState([new(1,3,0)],1,3);
        Check.Bytes(Convert.FromHexString("0103000101030000000000"),LocalBackgroundPackets.Snapshot(state.SelectedGroup,state.SelectedId,[new(1,3,0)]));
        Check.Bytes(new byte[4],LocalBackgroundPackets.Snapshot(0,0,[]));
        Check.Throws<ProtocolException>(()=>LocalBackgroundPackets.ReadSelection([1,3]));
        Check.Throws<ProtocolException>(()=>LocalBackgroundPackets.ReadSelection([2,3,0]));
        Check.Throws<InvalidDataException>(()=>LocalBackgroundRules.ValidateState(new([new(1,3,0),new(1,3,0)],1,3)));
        return Task.CompletedTask;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private const string CatalogText="[background image]\n[group]\n0\n[image]\n0\n[name]\n`default`\n[audio tag]\n`DEFAULT`\n[/image]\n[/group]\n[group]\n1\n[image]\n3\n[name]\n`knight`\n[audio tag]\n`KNIGHT`\n[/image]\n[/group]\n[/background image]\n";
    private const string SourceText="[name]\n`knight token`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[stackable type]\n`[waste]` 0\n[stack limit]\n1000\n[expiration date]\n`2030-06-03 06:00:00`\n[action type]\n`[change bg select character]` 1 3\n[/action type]\n[action expiration info]\n`[unlimit]`\n[action usable place]\n`[village]`\n[/action usable place]\n[item category]\n`event`\n[/item category]\n[need material]\n490708543 20\n[/need material]\n[purchase limit]\n`account` `accumulate` 1\n[/purchase limit]\n";
    private static Task Client110ImageTerminator()
    {
        const string first = "[/image]\n[/group]\n[group]\n1";
        const string extra = "[/image]\n[/image]\n[image]\n1\n[name]\n`alternate`\n[audio tag]\n`ALT`\n[/image]\n[/group]\n[group]\n1";
        string source=CatalogText.Replace(first,extra,StringComparison.Ordinal);
        var noSources=new Dictionary<uint,(string Text,string Hash)>();
        var catalog=LocalBackgroundResources.Parse(source,noSources,isClient110:true);
        Check.True(catalog.Contains(0,0)&&catalog.Contains(0,1)&&catalog.Contains(1,3));
        Check.Throws<InvalidDataException>(()=>LocalBackgroundResources.Parse(source,noSources));
        Check.Throws<InvalidDataException>(()=>LocalBackgroundResources.Parse(
            source.Replace("[/image]\n[/image]","[/image]\n[/image]\n[/image]",StringComparison.Ordinal),noSources,isClient110:true));
        return Task.CompletedTask;
    }

    private static Task Client110Source()
    {
        string catalog=CatalogText.Replace("[image]\n3","[image]\n16",StringComparison.Ordinal);
        string source=SourceText.Replace("[action type]","[field image]\n`Item/field_material.img` 88\n[action type]",StringComparison.Ordinal)
            .Replace("1 3\n[/action type]","1 16\n[/action type]",StringComparison.Ordinal);
        string hash=new('B',64);
        LocalBackgroundResources Parse(string input,bool isClient110=true)
            =>LocalBackgroundResources.Parse(catalog,new Dictionary<uint,(string,string)>{{490714373,(input,hash)}},isClient110);
        var unlock=Parse(source).GetSource(490714373)!;
        Check.Equal((ushort)16,unlock.Id);
        Check.Equal(hash,unlock.Template.ResourceHash);
        Check.True(unlock.Template.PvfGiftItem);
        Check.Throws<InvalidDataException>(()=>Parse(source,false));
        Check.Throws<InvalidDataException>(()=>Parse(source.Replace("`[unlimit]`","`[period]` 7",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Parse(source.Replace("`[account]`","`[trade]`",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Parse(source.Replace("Item/field_material.img","Item/field_material.txt",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task Unlock()
    {
        var catalog=LocalBackgroundResources.Parse(CatalogText,new Dictionary<uint,(string,string)>{{490708649,(SourceText,new string('B',64))}});
        var definition=catalog.GetSource(490708649)!;Check.Equal((byte)1,definition.Group);Check.Equal((ushort)3,definition.Id);
        var c=new LocalCharacter(1,0,"BG",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64));
        var a=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var before=new LocalAssetsSnapshot(a.OwnerGuid,1,1,0,[]);var now=DateTimeOffset.Parse("2026-11-11T12:00:00+08:00");
        var grant=LocalGiftBoxRules.Grant(definition.Template,2,now);
        before=before with{Items=[new(Guid.NewGuid(),definition.Template,2,0,65,grant.Attributes,grant.Raw119,[])]};
        var source=before.Items.Single();var request=new LocalBackgroundUnlockCommand(1,source.Slot,0);
        var plan=LocalBackgroundRules.PlanUnlock(a,before,request,catalog,new Towns(),now.ToUnixTimeMilliseconds());
        Check.Equal(1u,plan.Assets.Items.Single().Count);Check.Equal(source.InstanceId,plan.Assets.Items.Single().InstanceId);
        Check.Equal((byte)0,plan.Assets.Backgrounds.SelectedGroup);Check.Equal(new LocalBackgroundEntitlement(1,3,0),plan.Assets.Backgrounds.Owned.Single());
        LocalBackgroundRules.ValidatePlan(a,before,plan);
        Check.Throws<InvalidDataException>(()=>LocalBackgroundRules.PlanUnlock(a,before with{Items=[source with {Attributes=source.Attributes with{Locked=true}}]},request,catalog,new Towns(),now.ToUnixTimeMilliseconds()));
        Check.Throws<InvalidDataException>(()=>LocalBackgroundRules.PlanUnlock(a,before,request with{Action=72},catalog,new Towns(),now.ToUnixTimeMilliseconds()));
        Check.Throws<InvalidDataException>(()=>LocalBackgroundRules.PlanUnlock(a,before,request,catalog,new Towns(),2000000000000));
        var unlocked=a with{Backgrounds=plan.Assets.Backgrounds};var unlockedAssets=before with{Backgrounds=plan.Assets.Backgrounds};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Validate(unlockedAssets,a));
        Check.Throws<InvalidDataException>(()=>LocalBackgroundRules.PlanUnlock(unlocked,unlockedAssets,request,catalog,new Towns(),now.ToUnixTimeMilliseconds()));
        var roster=unlocked with{Phase=LocalEntryPhase.CharacterList,Selected=null};
        var selected=LocalBackgroundRules.Select(roster,1,3,catalog);Check.Equal((ushort)3,selected.SelectedId);
        Check.Throws<InvalidDataException>(()=>LocalBackgroundRules.Select(a with{Phase=LocalEntryPhase.CharacterList,Selected=null},1,3,catalog));
        return Task.CompletedTask;
    }
}
