using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class LocalTeleportTests
{
    internal static readonly LocalItemTemplate Item=new(490701707,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,1,new string('A',64))
        {WeaponQualification=LocalWeaponQualification.None};
    internal static readonly LocalTownPoint Arrival=new(39,0,582,177,5);
    internal sealed class Catalog : ILocalTeleportCatalog
    {public LocalTeleportDefinition? Get(uint id)=>id==Item.TemplateId?new(Item,10000,[Arrival],new string('B',64)):null;}
    internal sealed class Towns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38&&area==1||town==39&&area==0;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Teleport catalog recognizes resource type attributes and alternate IDs without authorizing unrelated items",Resources);
        yield return("Teleport request distinguishes native and legacy field layouts and rejects malformed bodies",Wire);
        foreach(var test in LocalAuraTeleportTests.Cases())yield return test;
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Teleport potion transaction failure tamper cooldown ownership and reload preserve item and position",Transactions);
        yield return("Aura teleport MySQL rolls back position cooldown and items then commits and cold reloads once",()=>LocalAuraTeleportTests.Transactions(true));
    }
    private static Task Resources()
    {
        const string text="[name]\n`Synthetic teleport`\n[stackable type]\n`[teleport potion]` 0\n[minimum level]\n60\n[usable job]\n`[all]`\n[/usable job]\n[cool time]\n10000\n[attach type]\n`[account]`\n";
        var catalog=new LocalTeleportCatalog("[warp town]\n39 0 582 177\n",new string('B',64));
        foreach(uint id in new uint[]{490701707,87654321})
        {
            var template=LocalPvfItemTemplates.ParseGm(id,false,text,new string('A',64))!;
            catalog.Prepare(template,text);var definition=catalog.Get(id)!;
            Check.True(definition is not null);Check.Equal(id,definition!.Item.TemplateId);
            Check.Equal((byte)60,definition.Item.MinimumLevel);Check.Equal(10000U,definition.CooldownMilliseconds);
            Check.Equal(Arrival,definition.Destinations.Single());
        }
        string changed=text.Replace("60\n","80\n",StringComparison.Ordinal).Replace("10000\n","2500\n",StringComparison.Ordinal);
        var source=LocalPvfItemTemplates.ParseGm(87654322,false,changed,new string('C',64))!;
        catalog.Prepare(source,changed);Check.Equal((byte)80,catalog.Get(source.TemplateId)!.Item.MinimumLevel);
        Check.Equal(2500U,catalog.Get(source.TemplateId)!.CooldownMilliseconds);
        Check.Equal(2500U,LocalTeleportCatalog.Parse(source,changed+"[price]\n1\n",[Arrival],new string('B',64)).CooldownMilliseconds);
        foreach(string bad in new[]{text.Replace("[teleport potion]","[waste]",StringComparison.Ordinal),
            text.Replace("10000","-1",StringComparison.Ordinal),text.Replace("10000","2147483648",StringComparison.Ordinal),
            text.Replace("[all]","[unknown job]",StringComparison.Ordinal),text+"[action type]\n`[level up ticket]`\n",
            text+"[cool time]\n1\n",text+"[price]\n-1\n",text+"[price]\ninvalid\n"})
        {
            var rejected=new LocalTeleportCatalog("[warp town]\n39 0 582 177\n",new string('B',64));
            rejected.Prepare(catalog.Get(490701707)!.Item,bad);Check.True(rejected.Get(490701707) is null);
        }
        Check.Throws<InvalidDataException>(()=>LocalTeleportCatalog.Parse(source with {MinimumLevel=1},changed,[Arrival],new string('B',64)));
        return Task.CompletedTask;
    }
    internal static Task Seed(LocalGmGameTests.Fixture f)=>f.Save(f.Account.Selected!,
        LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Item,2,new(0,0))));
    private static async Task Transactions()
    {
        await using var f=await NewMySql();await Seed(f);long now=2000000000000;
        var catalog=new Catalog();var towns=new Towns();var use=new LocalTeleportCommand(1,3,Item.TemplateId,0,39,0,32767,32767);
        var executor=new LocalTeleportExecutor(f.AssetsStore,catalog,towns,new FoundationExecutor(),()=>now);
        var before=f.Assets;var character=f.Account.Selected!;
        var plan=LocalTeleportRules.Plan(f.Account,before,use,catalog.Get(Item.TemplateId)!,now,towns);
        var explicitPoint=LocalTeleportRules.Plan(f.Account,before,use with {X=600,Y=200},catalog.Get(Item.TemplateId)!,now,towns);
        Check.Equal(new LocalTownPoint(39,0,600,200,5),LocalTownRules.Point(explicitPoint.Character));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var w=await f.AssetsStore.PrepareTeleportAsync(f.Account,before,plan with {Character=plan.Character with {Level=100}},default);});
        await ExecuteMySql(f,"""
            CREATE TRIGGER teleport_fail BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.town<>OLD.town THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='teleport rollback';
                END IF;
            END
            """);
        var failed=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(use,f.Context,default)).Outcome!;
        Check.True(failed.Result==LocalTeleportStatus.PersistenceFailure,failed.Reason??failed.Result.ToString());await f.ColdUnchanged(before);
        Check.Equal(LocalTownRules.Point(character),LocalTownRules.Point((await ColdAccount(f)).Selected!));
        await ExecuteMySql(f,"DROP TRIGGER teleport_fail");
        var used=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(use,f.Context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.Used,used.Result);Check.Equal(1U,f.Assets.Items.Single().Count);
        Check.Equal(Arrival,LocalTownRules.Point(f.Account.Selected!));Check.Equal(now,f.Account.Selected!.Gameplay.TeleportPotionUsedAt);
        var replayContext=new CommandContext(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
            .Add(typeof(LocalTeleportReplay),used.Replay!).Add(typeof(LocalTownRecovery),used.Recovery!)));
        Check.Equal(LocalTeleportStatus.Replay,((LocalTeleportOutcome)(await executor.ExecuteAsync(use,replayContext,default)).Outcome!).Result);
        Check.Equal(LocalTeleportStatus.Rejected,((LocalTeleportOutcome)(await executor.ExecuteAsync(use with {Sequence=2},f.Context,default)).Outcome!).Result);
        Check.Equal(LocalTeleportStatus.Rejected,((LocalTeleportOutcome)(await executor.ExecuteAsync(use with {Town=76},f.Context,default)).Outcome!).Result);
        var restored=await ColdAccount(f);
        Check.Equal(Arrival,LocalTownRules.Point(restored.Selected!));Check.Equal(now,restored.Selected!.Gameplay.TeleportPotionUsedAt);
        Check.Equal(1U,(await f.ReadColdAssets(restored)).Items.Single().Count);
        using(var takeover=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default))takeover.Commit();
        now+=10001;Check.Equal(LocalTeleportStatus.LeaseLost,((LocalTeleportOutcome)(await executor.ExecuteAsync(use,f.Context,default)).Outcome!).Result);
    }
    private static Task Wire()
    {
        var dto=LocalTeleportPackets.Read(Convert.FromHexString("03008B833F1D002700000000FF7FFF7F"));
        Check.Equal(Item.TemplateId,dto.TemplateId);Check.Equal(39U,dto.Town);Check.Equal((ushort)32767,dto.X);
        Check.True(dto.NativeMode is null);
        // Independent17B field vector matching the native potion producer, distinct from the16B legacy entry.
        var selected=LocalTeleportPackets.Read(Convert.FromHexString("05008B833F1D0014000000022E02840101"));
        Check.Equal(new LocalTeleportRequest(5,490701707,0,20,2,558,388,1),selected);
        Check.Equal((byte?)255,LocalTeleportPackets.Read(Convert.FromHexString("05008B833F1D0014000000022E028401FF")).NativeMode);
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(new byte[15]));
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(Convert.FromHexString("05008B833F1D0014000000022E0284010100")));
        Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(Convert.FromHexString("41008B833F1D072700000000FF7FFF7F")));
        return Task.CompletedTask;
    }
}
