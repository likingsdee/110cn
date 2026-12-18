using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WisdomTicketTests
{
    private const uint TimedA=490018956,TimedB=490705624,Pass=490014522;
    private static readonly long Now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Wisdom admission accepts eighteen timed guide stones with zero ordinary stones",TimedOnly);
        yield return ("Wisdom admission mixes normal timed and both timed guide stones in expiry order",MixedAndOrder);
        yield return ("Wisdom ticket selection excludes locked expired warehouse common and unknown sources",Unavailable);
        yield return ("Wisdom timed-only and mixed admission receipts retain exact material identity after expiry",Receipts);
        yield return ("Wisdom ticket receipts retain historical normal and pass contracts and reject mixed or forged costs",LegacyAndForgery);
        yield return ("Wisdom party writer binds shared pillar grade to each character's paid ticket and personal reward",PartyReceipts);
    }
    private static string Hash(uint id)=>new(id==LocalWisdomRules.Ticket?'A':id==TimedA?'B':id==TimedB?'C':'D',64);
    private static LocalItemAsset Item(uint id,uint count,ushort slot,long? expires=null,bool locked=false,byte location=0)
    {
        bool timed=id is TimedA or TimedB;var template=new LocalItemTemplate(id,LocalItemKind.Stackable,id==Pass?(ushort)65:(ushort)121,
            id==Pass?(ushort)120:(ushort)176,ushort.MaxValue,999999,0,1,ushort.MaxValue,Hash(id)){WeaponQualification=LocalWeaponQualification.None};
        // Independent per-instance lifetime metadata, not a replay of the actual resource grammar.
        if(timed)template=template with {PvfGiftItem=true,RelativeLifetimeSeconds=86400};
        byte[] raw=new byte[119];if(expires is {} at)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)at));
        return new(Guid.NewGuid(),template,count,location,slot,new(0,0,ExpiresAt:expires,Locked:locked),raw.ToImmutableArray(),[]);
    }
    private static LocalAssetsSnapshot Assets(params LocalItemAsset[] rows)=>new(Guid.NewGuid(),1,1,5,[]){Items=rows.ToImmutableArray()};
    private static ImmutableArray<LocalWisdomMaterial> Materials=>[new(LocalWisdomRules.Ticket,Hash(LocalWisdomRules.Ticket)),new(TimedA,Hash(TimedA)),new(TimedB,Hash(TimedB))];
    private static bool Try(LocalAssetsSnapshot assets,out ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalWisdomPass> passes=default)
        =>LocalWisdomRules.TryEntryDebits(assets,18,passes,out debits,Materials);
    private static void Debit(LocalAssetDebit debit,LocalItemAsset source,uint count)
    {
        Check.Equal(source.InstanceId,debit.InstanceId);Check.Equal(count,debit.Count);Check.True(debit.Expected is not null);
        Check.True(LocalItemRules.Same(source,debit.Expected!));
    }
    private static Task TimedOnly()
    {
        var timed=Item(TimedA,18,121,Now+86400);Check.True(Try(Assets(timed),out var debits),"18 timed stones must satisfy the Wisdom entry cost without ordinary stones");
        Check.Equal(1,debits.Length);Debit(debits[0],timed,18);return Task.CompletedTask;
    }
    private static Task MixedAndOrder()
    {
        var normal=Item(LocalWisdomRules.Ticket,10,121);var timed=Item(TimedB,8,125,Now+86400);
        Check.True(Try(Assets(normal,timed),out var mixed));Check.Equal(2,mixed.Length);Debit(mixed[0],timed,8);Debit(mixed[1],normal,10);
        var later=Item(TimedA,20,122,Now+172800);var earlier=Item(TimedB,6,126,Now+86400);
        Check.True(Try(Assets(later,earlier),out var dates));Check.Equal(2,dates.Length);Debit(dates[0],earlier,6);Debit(dates[1],later,12);
        var lowSlot=Item(TimedA,4,121,Now+86400);var highSlot=Item(TimedA,20,125,Now+86400);
        Check.True(Try(Assets(highSlot,lowSlot),out var sameDate));Check.Equal(2,sameDate.Length);Debit(sameDate[0],lowSlot,4);Debit(sameDate[1],highSlot,14);
        return Task.CompletedTask;
    }
    private static Task Unavailable()
    {
        var rows=new[]{Item(LocalWisdomRules.Ticket,18,121,locked:true),Item(TimedA,18,122,Now-86400),Item(TimedB,18,123,Now+86400,locked:true),
            Item(TimedA,18,0,Now+86400,location:2),Item(TimedB,18,0,Now+86400,location:12),Item(TimedA,18,0,Now+86400,location:45),Item(490000001,18,124)};
        Check.True(!Try(Assets(rows),out var unavailable));Check.True(unavailable.IsEmpty);
        var eligible=Item(TimedB,18,125,Now+172800);Check.True(Try(Assets(rows.Append(eligible).ToArray()),out var selected));
        Check.Equal(1,selected.Length);Debit(selected[0],eligible,18);
        Check.True(!LocalWisdomRules.TryEntryDebits(Assets(eligible),18,default,out _));
        return Task.CompletedTask;
    }
    private sealed record ReceiptFixture(LocalAssetsSnapshot Assets,LocalDungeonState Run,LocalWisdomEntryInput Input)
    {
        public LocalAssetsSnapshot WithInput(LocalWisdomEntryInput input)
        {
            string key=$"wisdom-entry:{Run.RunId:N}";
            return Assets with {Receipts=Assets.Receipts.SetItem(key,Assets.Receipts[key] with {Input=JsonSerializer.Serialize(input)})};
        }
    }
    private static ReceiptFixture Receipt(ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalWisdomMaterial> materials=default,
        ImmutableArray<LocalWisdomPass> passes=default)
    {
        Guid owner=Guid.NewGuid(),id=Guid.NewGuid();var reward=new LocalWisdomReward(LocalWisdomRules.Policy,new('E',64),101600,0,null);
        var room=new LocalDungeonRoom(0,0,100,[]);
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,96,0,0,0,room)
            {ResourceHash=new('F',64),ResourceVariant=7,Difficulty=1,EntryTicketCount=18,WisdomReward=reward,
                WisdomMaterials=materials,WisdomPasses=passes.IsDefault?[]:passes};
        var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,LocalWisdomRules.Gate,[LocalWisdomRules.Dungeon],definition,123){RunId=id,Room=room};
        var input=new LocalWisdomEntryInput(reward.Policy,owner,1,1,id,definition.Id,definition.ResourceHash,definition.ResourceVariant,
            definition.Difficulty,18,run.Seed,reward,debits){Materials=materials};
        string key=$"wisdom-entry:{id:N}";var assets=new LocalAssetsSnapshot(owner,1,1,7,[])
            {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(key,new(key,JsonSerializer.Serialize(input),"admitted",6))};
        return new(assets,run,input);
    }
    private static Task Receipts()
    {
        var timed=Item(TimedA,18,121,Now+86400);var only=Receipt([new(timed.InstanceId,18,timed)],Materials);
        LocalWisdomRules.RequireEntry(only.Assets,only.Run);
        var restored=JsonSerializer.Deserialize<LocalWisdomEntryInput>(JsonSerializer.Serialize(only.Input))!;
        LocalWisdomRules.RequireEntry(only.WithInput(restored),only.Run);
        var ordinary=Item(LocalWisdomRules.Ticket,10,122);var other=Item(TimedB,8,123,Now+172800);
        var mixed=Receipt([new(other.InstanceId,8,other),new(ordinary.InstanceId,10,ordinary)],Materials);
        LocalWisdomRules.RequireEntry(mixed.Assets,mixed.Run);
        // Consumption happened before expiry. The permanent admission proof must not become invalid mid-run.
        var elapsed=Item(TimedA,18,121,Now-86400);var historical=Receipt([new(elapsed.InstanceId,18,elapsed)],Materials);
        LocalWisdomRules.RequireEntry(historical.Assets,historical.Run);
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(only.WithInput(only.Input with {Materials=Materials.SetItem(1,new(TimedA,new('D',64)))}),only.Run));
        return Task.CompletedTask;
    }
    private static Task LegacyAndForgery()
    {
        var normal=Item(LocalWisdomRules.Ticket,30,121);var old=Receipt([new(normal.InstanceId,18,normal)]);
        Check.True(!JsonSerializer.Serialize(old.Input).Contains("\"Materials\"",StringComparison.Ordinal));
        LocalWisdomRules.RequireEntry(old.Assets,old.Run);
        var pass=Item(Pass,1,65);var passReceipt=Receipt([new(pass.InstanceId,1,pass)],passes:[new(Pass,1)]);
        LocalWisdomRules.RequireEntry(passReceipt.Assets,passReceipt.Run);
        var timed=Item(TimedB,18,122,Now+86400);Check.True(Try(Assets(normal,timed,pass),out var passDebit,[new(Pass,1)]));
        Check.Equal(1,passDebit.Length);Debit(passDebit[0],pass,1);
        var lockedPass=pass with {Attributes=pass.Attributes with {Locked=true}};Check.True(Try(Assets(normal,timed,lockedPass),out var stones,[new(Pass,1)]));
        Check.Equal(timed.InstanceId,stones[0].InstanceId);
        var unsupported=Item(490000001,18,123);var fake=Receipt([new(unsupported.InstanceId,18,unsupported)],Materials);
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(fake.Assets,fake.Run));
        var mixedPass=Receipt([new(pass.InstanceId,1,pass),new(timed.InstanceId,17,timed)],Materials,[new(Pass,1)]);
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(mixedPass.Assets,mixedPass.Run));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(old.WithInput(old.Input with {Debits=[new(normal.InstanceId,17,normal)]}),old.Run));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(old.WithInput(old.Input with {Debits=[new(normal.InstanceId,9,normal),new(normal.InstanceId,9,normal)]}),old.Run));
        return Task.CompletedTask;
    }
}
