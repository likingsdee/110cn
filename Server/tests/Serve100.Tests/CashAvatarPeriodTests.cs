using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CashAvatarPeriodTests
{
    internal const uint TemplateId=835001,SevenDay=785101,ThirtyDay=785102,Permanent=785103;
    internal const string Rows="[avatar]\n785101 835001 1 0 0 -1\n785102 835001 2 0 0 -1\n785103 835001 3 0 0 -1\n[/avatar]\n";
    internal static LocalCashAvatarCatalog Catalog(string? definition=null,string rows=Rows)
    {
        string text=definition??CashAvatarTradeTests.Definition();
        return LocalCashAvatarCatalog.Parse(rows,new Dictionary<uint,(string Definition,string Hash)>{{TemplateId,(text,CashAvatarTradeTests.Hash(text))}},"");
    }
    internal static readonly DateTimeOffset PurchaseTime=new(2026,10,17,12,34,56,TimeSpan.FromHours(8));
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Cash avatar timed MySQL mixed-cart one clock rollback replay and cold reconnect preserve original deadlines",CommerceIntegrationTests.CashAvatarPeriodStorage);
        yield return("Cash avatar timed real TCP64 models ACK order and full expiry core survive replay wrong-model refusal and reconnect",CommerceIntegrationTests.CashAvatarPeriodTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cash avatar native seven/thirty-day models use their own SKU price and freeze exact Core56 typed lifetime",Rules);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual all25390 timed avatar SKUs validate original price models and complete native ability definitions",Actual);}
    private static LocalCharacter Character=>new(1,0,"PERIOD",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
    private static Task Rules()
    {
        var catalog=Catalog();Check.Equal(3,catalog.Prepare());Check.Equal(1,catalog.TemplateIds.Length);
        var offers=Enumerable.Range(1,3).Select(n=>catalog.Resolve(Character,SevenDay+(uint)n-1,0,2,(byte)n)).ToImmutableArray();
        foreach(var offer in offers)
        {
            uint days=offer.PurchaseModel switch {1=>7u,2=>30u,_=>0u};Check.Equal(days*86400,offer.Template.RelativeLifetimeSeconds);
            Check.Equal(offer.PurchaseModel switch {1=>3u,2=>5u,_=>7u},offer.Cera);
            var grant=LocalCashAvatarRules.Grant(offer,PurchaseTime,1234567);long? expiry=days==0?null:PurchaseTime.ToUnixTimeSeconds()+days*86400;
            Check.Equal(expiry,grant.Attributes.ExpiresAt);Check.Equal(expiry??0,(long)BinaryPrimitives.ReadInt32LittleEndian(grant.Core153.AsSpan(56,4)));
            Check.Equal((ushort)2,grant.Attributes.Durability);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(grant.Core153.AsSpan(11,2)));
            Check.Equal((byte)0,grant.Attributes.Binding);Check.True(grant.Avatar is {Sockets.IsEmpty:true,Colors.IsEmpty:true});
            foreach(byte other in new byte[]{0,1,2,3,4}.Where(m=>m!=offer.PurchaseModel))
                Check.Throws<InvalidDataException>(()=>catalog.Resolve(Character,offer.Commodity,0,2,other));
            if(days>0)
            {
                Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.Grant(offer,1234567));
                Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.Append(LocalGameplayProfile.Empty,[offer]));
                Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.Grant(offer,DateTimeOffset.FromUnixTimeSeconds(int.MaxValue-days*86400+1),1234567));
            }
        }
        var batch=LocalCashAvatarRules.Append(LocalGameplayProfile.Empty,offers,PurchaseTime);
        Check.Equal(PurchaseTime.ToUnixTimeSeconds()+604800,batch.SpecialAssets.Items[0].Attributes.ExpiresAt!.Value);
        Check.Equal(PurchaseTime.ToUnixTimeSeconds()+2592000,batch.SpecialAssets.Items[1].Attributes.ExpiresAt!.Value);
        Check.True(batch.SpecialAssets.Items[2].Attributes.ExpiresAt is null);Check.Equal(3,batch.SpecialAssets.Items.Length);
        foreach(var bad in new[]{offers[0] with {Template=offers[0].Template with {RelativeLifetimeSeconds=0}},
            offers[1] with {Template=offers[1].Template with {RelativeLifetimeSeconds=604800}},
            offers[2] with {Template=offers[2].Template with {RelativeLifetimeSeconds=1}},
            offers[0] with {Template=offers[0].Template with {ResourceExpiration=int.MaxValue}},
            offers[0] with {Template=offers[0].Template with {DailyDeletion=true}},
            offers[0] with {Template=offers[0].Template with {InitialSealed=true}}})
            Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.Grant(bad,PurchaseTime));
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.Grant(offers[0],DateTimeOffset.UnixEpoch));
        foreach(string invalid in new[]{CashAvatarTradeTests.Definition().Replace("7 0 0 3","6 0 0 3",StringComparison.Ordinal),
            CashAvatarTradeTests.Definition().Replace("7 0 0 3","7 1 0 3",StringComparison.Ordinal),
            CashAvatarTradeTests.Definition().Replace("7 0 0 3 0 0 0","7 0 0 3 0 0 2 `[A socket]` `[A socket]`",StringComparison.Ordinal),
            CashAvatarTradeTests.Definition()+"[daily delete item]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(invalid).Resolve(Character,SevenDay,0,2,1));
        var wrongThirty=Catalog(CashAvatarTradeTests.Definition().Replace("30 0 0 5","31 0 0 5",StringComparison.Ordinal));
        Check.Throws<InvalidDataException>(()=>wrongThirty.Resolve(Character,ThirtyDay,0,2,2));Check.Equal(3u,wrongThirty.Resolve(Character,SevenDay,0,2,1).Cera);
        // Current expiry guards consume the frozen deadline, rather than restarting the resource period on wear.
        var expired=LocalCashAvatarRules.Grant(offers[0],DateTimeOffset.UtcNow.AddDays(-8),1234567);
        var detail=expired.Avatar??throw new InvalidDataException("Timed avatar omitted its detail");
        var row=new LocalSpecialAsset(Guid.NewGuid(),expired.Template,1,0,expired.Attributes,expired.Core153,detail with {DetailId=Guid.NewGuid()});
        var profile=LocalGameplayProfile.Empty with {SpecialAssets=new([row])};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[Character],Character);
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,profile,new(1,1,0,TemplateId,0,3,0,0,0,uint.MaxValue,0,0)));
        // A saved outfit can expire while worn. Both native directions of the removal
        // must return the same instance and detail to the avatar bag.
        var worn=row with {Location=3};
        var wornProfile=profile with {SpecialAssets=new([worn])};
        var remove=LocalSpecialMoveRules.Plan(account,wornProfile,new(1,3,0,TemplateId,0,1,ushort.MaxValue,0,0,uint.MaxValue,0,0));
        Check.True(LocalSpecialAssetsRules.Same(row,remove.Next.SpecialAssets.Items.Single()));
        var reverse=LocalSpecialMoveRules.Plan(account,wornProfile,new(1,1,1,0,0,3,0,TemplateId,0,uint.MaxValue,0,0));
        Check.True(LocalSpecialAssetsRules.Same(row with {Slot=1},reverse.Next.SpecialAssets.Items.Single()));
        var locked=worn with {Attributes=worn.Attributes with {Locked=true}};
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,profile with {SpecialAssets=new([locked])},
            new(1,3,0,TemplateId,0,1,ushort.MaxValue,0,0,uint.MaxValue,0,0)));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,reverse.Next,
            new(1,1,1,TemplateId,0,3,0,0,0,uint.MaxValue,0,0)));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);var sources=new Dictionary<uint,(string Definition,string Hash)>();
        var expected=new List<(uint Sku,uint Id,byte Model,uint Price,byte Job,byte Ability)>();LocalCashAvatarCatalog catalog;int total=0;
        using(var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath))
        {
            var resources=new CommerceResourceTexts(provider);string shop=resources.Text("etc/(r)cerashop.etc"),abilities=resources.Text("skill/abilitydatas.dat");
            var cases=LocalCashAvatarCatalog.ParseAbilityCases(abilities);
            foreach(Match row in Regex.Matches(CommerceResourceTexts.Block(shop,"avatar"),@"\G\s*(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)",RegexOptions.CultureInvariant))
            {
                if(row.Groups[3].Value is not ("1" or "2"))continue;total++;
                Check.True(row.Groups[4].Value is "0" or "1");Check.Equal("0",row.Groups[5].Value);Check.Equal("-1",row.Groups[6].Value);
                uint id=uint.Parse(row.Groups[2].Value,CultureInfo.InvariantCulture),sku=uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
                byte model=byte.Parse(row.Groups[3].Value,CultureInfo.InvariantCulture);
                if(!sources.TryGetValue(id,out var source))
                {string path=resources.Resolve("equipment",id);source=(resources.Text(path),resources.Hash(path));sources.Add(id,source);}
                Check.True(CommerceResourceTexts.Section(source.Definition,"attach type").Trim() is "`[trade]`" or "`[avatar trade]`");
                var prices=Regex.Matches(CommerceResourceTexts.Block(source.Definition,"avatar type select"),
                    @"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)(?:\s+`\[[^\]]+\]`)*",RegexOptions.CultureInvariant);
                var price=prices[model-1];Check.Equal(model==1?"7":"30",price.Groups[1].Value);
                foreach(int column in new[]{2,3,5,6,7})Check.Equal("0",price.Groups[column].Value);
                var template=LocalPvfSpecialTemplates.Parse(id,source.Definition,source.Hash);var options=LocalCashAvatarCatalog.ParseSelectedAbilities(source.Definition,cases);
                var option=(from job in Enumerable.Range(0,16) where (template.UsableJobs&(1<<job))!=0
                    from ability in options.OrderBy(a=>a.Key) where (ability.Value&(1<<job))!=0 select (Job:(byte)job,Ability:ability.Key)).First();
                expected.Add((sku,id,model,uint.Parse(price.Groups[4].Value,CultureInfo.InvariantCulture),option.Job,option.Ability));
            }
            Check.Equal(25390,total);Check.Equal(total,expected.Count);
            catalog=LocalCashAvatarCatalog.Parse(shop,sources,abilities,resources.Text("etc/chn_coupon.etc"),resources.Text("etc/chn_cerashop_multibonus.etc"));
        }
        foreach(var item in expected)
        {
            var offer=catalog.Resolve(Character with {Job=item.Job},item.Sku,0,item.Ability,item.Model);
            Check.Equal(item.Id,offer.Template.TemplateId);Check.Equal(item.Price,offer.Cera);Check.Equal(sources[item.Id].Hash,offer.Template.ResourceHash);
            long expiry=PurchaseTime.ToUnixTimeSeconds()+(item.Model==1?604800:2592000);
            var grant=LocalCashAvatarRules.Grant(offer,PurchaseTime,1234567);Check.Equal(expiry,grant.Attributes.ExpiresAt!.Value);
            Check.Equal(expiry,(long)BinaryPrimitives.ReadInt32LittleEndian(grant.Core153.AsSpan(56,4)));
        }
        File.WriteAllText(Path.Combine(Program.Work,"cash-avatar-period-coverage.json"),System.Text.Json.JsonSerializer.Serialize(new
            {Source="ActualResource.ReadOnlyPVF",Total=total,Supported=expected.Count,Commodities=expected.Select(x=>x.Sku).Distinct().Order(),ClientUI="NOT_OBSERVED"}));return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    private static LocalCashBuyCommand CashAvatarPeriodBuy(ushort sequence)=>new(sequence,[CashAvatarPeriodTests.SevenDay,CashAvatarPeriodTests.ThirtyDay,CashAvatarPeriodTests.Permanent])
        {Selections=[new(CashAvatarPeriodTests.SevenDay,0,2,1),new(CashAvatarPeriodTests.ThirtyDay,0,2,2),new(CashAvatarPeriodTests.Permanent,0,2,3)]};
    internal static async Task CashAvatarPeriodStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=await path.OpenStoreAsync();var avatars=CashAvatarPeriodTests.Catalog();Check.Equal(3,avatars.Prepare());
        var now=DateTimeOffset.UtcNow;int calls=0;LocalSpecialAssetsState committed;
        GameSession Create(MySqlStateStore storage)=>new(8,new LocalCommerceExecutor(storage,CommerceTests.FixtureCatalog(),new Items(),new LocalEntryExecutor(storage,new Characters()),avatars,
            ()=>{calls++;return now;}));
        await using(var owner=Create(store))
        {
            await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_timed_avatar BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='timed avatar rollback'");
            var failure=await Run(owner,CashAvatarPeriodBuy(2240));Check.Equal(LocalCommerceStatus.PersistenceFailure,failure.Result);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));Check.True(Account(owner).Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
            Sql(path,"DROP TRIGGER reject_timed_avatar");int priorCalls=calls;var bought=await Run(owner,CashAvatarPeriodBuy(2240));Check.Equal(LocalCommerceStatus.CashBought,bought.Result);
            Check.Equal(priorCalls+1,calls);Check.Equal(35L,bought.Assets!.Cera);committed=bought.Account.Selected!.Gameplay.SpecialAssets;
            var rows=committed.Items.OrderBy(i=>i.Slot).ToArray();Check.Equal(3,rows.Length);
            for(int i=0;i<3;i++)
            {
                long? expiry=i==2?null:now.ToUnixTimeSeconds()+(i==0?604800:2592000);Check.Equal(expiry,rows[i].Attributes.ExpiresAt);
                Check.Equal(expiry??0,(long)BinaryPrimitives.ReadInt32LittleEndian(rows[i].Core153.AsSpan(56,4)));
                Check.True(rows[i].InstanceId!=Guid.Empty&&rows[i].Avatar!.DetailId!=Guid.Empty);Check.Equal((ushort)2,rows[i].Attributes.Durability);
            }
            Check.Equal(6,rows.SelectMany(r=>new[]{r.InstanceId,r.Avatar!.DetailId}).Distinct().Count());facts=CashCartFacts(path);now=now.AddHours(2);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,CashAvatarPeriodBuy(2240))).Result);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalSpecialAssetsRules.SameState(committed,Account(owner).Selected!.Gameplay.SpecialAssets));
            var wrong=CashAvatarPeriodBuy(2241) with {Selections=[new(CashAvatarPeriodTests.SevenDay,0,2,2),new(CashAvatarPeriodTests.ThirtyDay,0,2,2),new(CashAvatarPeriodTests.Permanent,0,2,3)]};
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,wrong)).Result);Check.Equal(facts,CashCartFacts(path));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var reopened=(await path.RestartStoreAsync());await reopened.InitializeLocalEntryAsync(default);await using var restored=Create(reopened);await Enter(restored);
        Check.Equal(35L,(await reopened.ReadAssetsAsync(Account(restored),default)).Cera);Check.True(LocalSpecialAssetsRules.SameState(committed,Account(restored).Selected!.Gameplay.SpecialAssets));
    }
    private static byte[] CashAvatarPeriodBody()
    {
        byte[] body=CommerceTests.CashCartBody(CashAvatarPeriodTests.SevenDay,CashAvatarPeriodTests.ThirtyDay,CashAvatarPeriodTests.Permanent);
        for(int i=0;i<3;i++){body[5+15*i]=2;body[6+15*i]=checked((byte)(i+1));}return body;
    }
    private static async Task<byte[]> CashAvatarPeriodProjection(Fixture fixture,Socket socket,ushort sequence)
    {
        long sent=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await Send(socket,64,CashAvatarPeriodBody(),sequence);
        for(int i=0;i<3;i++)
        {byte[] ack=CashCartAck(CashAvatarPeriodTests.SevenDay+(uint)i,(uint)i,2);ack.AsSpan(2,4).Clear();Check.Bytes(ack,(await Expected(socket,1,64,sequence)).Body);}
        byte[] wallet=new byte[13];wallet[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(1),35);Check.Bytes(wallet,(await Expected(socket,0,53,sequence)).Body);AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body);
        AssertBag((await Expected(socket,0,13,sequence)).Body,500,0);byte[] bag=(await Expected(socket,0,13,sequence)).Body;
        Check.Equal(500,bag.Length);Check.Bytes([1,0,0,3,0],bag[..5]);
        long received=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var state=fixture.Account.Selected!.Gameplay.SpecialAssets;Check.Equal(3,state.Items.Length);
        foreach(var row in state.Items)
        {
            int at=5+row.Slot*165;Check.Equal(CashAvatarPeriodTests.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(at+2)));
            Check.Equal(row.Attributes.ExpiresAt??0,(long)BinaryPrimitives.ReadInt32LittleEndian(bag.AsSpan(at+56)));
            int remaining=BinaryPrimitives.ReadInt32LittleEndian(bag.AsSpan(at+6));
            if(row.Attributes.ExpiresAt is {} deadline)Check.True(remaining>=deadline-received && remaining<=deadline-sent);
            else Check.Equal(0,remaining);
            // Replays preserve the absolute deadline; only this countdown advances between packets.
            bag.AsSpan(at+6,4).Clear();
            Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(at+11)));Check.Bytes(new byte[12],bag[(at+153)..(at+165)]);
        }
        long first=state.Items.Single(r=>r.Slot==0).Attributes.ExpiresAt!.Value-604800,second=state.Items.Single(r=>r.Slot==1).Attributes.ExpiresAt!.Value-2592000;
        Check.Equal(first,second);Check.True(state.Items.Single(r=>r.Slot==2).Attributes.ExpiresAt is null);
        await CashCartBarrier(socket,checked((ushort)(sequence+1000)));return bag;
    }
    internal static async Task CashAvatarPeriodTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-avatar-period-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var avatars=CashAvatarPeriodTests.Catalog();Check.Equal(3,avatars.Prepare());
        await using var fixture=await Fixture.Create(folder,path,avatars:avatars);LocalSpecialAssetsState committed;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);long before=DateTimeOffset.UtcNow.ToUnixTimeSeconds();byte[] bag=await CashAvatarPeriodProjection(fixture,socket,2260);
            committed=fixture.Account.Selected!.Gameplay.SpecialAssets;long frozen=committed.Items.Single(r=>r.Slot==0).Attributes.ExpiresAt!.Value-604800;
            Check.True(frozen>=before&&frozen<=DateTimeOffset.UtcNow.ToUnixTimeSeconds());string facts=CashCartFacts(path);
            Check.Bytes(bag,await CashAvatarPeriodProjection(fixture,socket,2260));Check.Equal(facts,CashCartFacts(path));
            byte[] wrong=CashAvatarPeriodBody();wrong[6]=2;await Send(socket,64,wrong,2261);
            Check.Bytes(CashCartFailure(CashAvatarPeriodTests.SevenDay,20),(await Expected(socket,1,64,2261)).Body);await CashCartBarrier(socket,2262);Check.Equal(facts,CashCartFacts(path));
            await Send(socket,3,[0],2263);Check.Bytes([1,0,0,0,0],(await Expected(socket,1,3,2263)).Body);
        }
        using var reconnect=await fixture.Open();await Enter(reconnect);Check.True(LocalSpecialAssetsRules.SameState(committed,fixture.Account.Selected!.Gameplay.SpecialAssets));
        Check.Equal(35L,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Cera);
    }
}
