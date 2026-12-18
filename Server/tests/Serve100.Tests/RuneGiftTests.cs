using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RuneGiftTests
{
    internal static readonly string RuneHash=new('A',64);
    internal static readonly DateTimeOffset RuneNow=new(2026,11,11,12,0,0,TimeSpan.FromHours(8));
    private const string RuneText="[name]\n`Synthetic talisman`\n[equipment type]\n`[talisman]` 16\n[grade]\n97\n[rarity]\n3\n[minimum level]\n95\n[usable job]\n`[swordman]`\n[/usable job]\n[useable growtype]\n1\n[/useable growtype]\n[rune skillIndex]\n9\n[attach type]\n`[trade]`\n[item category]\n`no random`\n[/item category]\n";
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Rune gift talisman reward has an independent complete asset owner",TalismanOwner);
        foreach(var test in PacketCases())yield return test;
        foreach(var test in ResourceCases())yield return test;
        foreach(var test in CoreCases())yield return test;
        foreach(var test in NativeUseCases())yield return test;
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()=>FullResourceCases().Concat(ActualCases()).Concat(PersistenceCases()).Concat(NativeUseMySqlCases());
    private static Task TalismanOwner()
    {
        var product=LocalPvfGiftSpecialResources.Parse(100400002,RuneText,RuneHash);
        Check.Equal(3,(int)product.Template.Kind);
        Check.Equal((byte)46,LocalSpecialAssetsRules.Bag(product.Template.Kind).List);
        Check.Equal((ushort)0,product.Template.MaximumDurability);
        var grant=LocalGiftSpecialRewards.Create(product,0,RuneNow,1);
        var pending=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]);
        Check.Equal(1,pending.SpecialAssets.Items.Length);
        Check.Equal(Guid.Empty,pending.SpecialAssets.Items.Single().InstanceId);
        var saved=pending.MaterializeSpecialAssets(Guid.NewGuid,()=>throw new Exception("Talisman must not allocate a pet serial"));
        var row=saved.SpecialAssets.Items.Single();
        Check.True(row.InstanceId!=Guid.Empty);
        Check.True(LocalSpecialAssetsRules.DetailIdentity(row)!=Guid.Empty);
        Check.True(row.InstanceId!=LocalSpecialAssetsRules.DetailIdentity(row));
        Check.True(LocalSpecialAssetsRules.MatchesSpecialMaterialization(pending,saved));
        LocalSpecialAssetsRules.Validate(saved.SpecialAssets);
        return Task.CompletedTask;
    }
}
