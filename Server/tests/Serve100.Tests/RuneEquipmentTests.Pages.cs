using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneEquipmentTests
{
    private static Task DuplicateCampRepair()
    {
        var original=Item();var duplicate=original with
        {
            Rune=original.Rune! with {First=2,Second=2,Third=2},
            Core153=original.Core153.SetItem(114,2).SetItem(115,2).SetItem(116,2)
        };
        var before=Account(duplicate).Selected!.Gameplay;
        Check.True(LocalRuneAssetsRules.NeedsBagRepair(before));
        var repaired=LocalRuneAssetsRules.RepairBagLayout(before);
        var actual=repaired.SpecialAssets.Items.Single();
        Check.Bytes([2,1,3],actual.Core153.AsSpan(114,3).ToArray());
        Check.Equal((byte)2,actual.Rune!.First);Check.Equal((byte)1,actual.Rune.Second);Check.Equal((byte)3,actual.Rune.Third);
        Check.Equal(duplicate.InstanceId,actual.InstanceId);Check.Equal(duplicate.Rune!.DetailId,actual.Rune.DetailId);
        Check.Equal(duplicate.Core153[147],actual.Core153[147]);
        Check.True(ReferenceEquals(repaired,LocalRuneAssetsRules.RepairBagLayout(repaired)));
        LocalSpecialAssetsRules.ValidateSpecialTransition(before,repaired);
        var partlyRepeated=duplicate with
        {
            Rune=duplicate.Rune! with {Third=1},
            Core153=duplicate.Core153.SetItem(116,1)
        };
        var preserved=LocalRuneAssetsRules.RepairDuplicateCamps(partlyRepeated);
        Check.Bytes([2,3,1],preserved.Core153.AsSpan(114,3).ToArray());
        return Task.CompletedTask;
    }
    private static Task NativeBagPages()
    {
        var talisman=LocalSpecialAssetsRules.Bag(LocalSpecialItemKind.RuneTotem);
        var rune=LocalSpecialAssetsRules.Bag(LocalSpecialItemKind.RuneStone);
        Check.Equal((ushort)0,talisman.First);Check.Equal((ushort)79,talisman.Last);
        Check.Equal((ushort)80,rune.First);Check.Equal((ushort)319,rune.Last);
        LocalSpecialAssetGrant Grant(LocalSpecialTemplate template)=>LocalGiftSpecialRewards.Create(
            new(template,ImmutableDictionary<byte,ushort>.Empty,0,0,1),0,DateTimeOffset.UtcNow,123456);
        var stones=Enumerable.Range(80,240).Select(n=>Stone((ushort)n,(uint)(10610000+n))).ToImmutableArray();
        var totems=Enumerable.Range(0,80).Select(n=>Item((ushort)n,(uint)(100401000+n))).ToImmutableArray();
        var fullTotems=LocalGameplayProfile.Empty with {SpecialAssets=new(totems)};
        var fullStones=LocalGameplayProfile.Empty with {SpecialAssets=new(stones)};
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(fullTotems,[Grant(Item().Template)]));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(fullStones,[Grant(Stone().Template)]));
        Check.Equal((ushort)80,LocalSpecialAssetsRules.PlanGrant(fullTotems,[Grant(Stone().Template)]).SpecialAssets.Items.Last().Slot);
        Check.Equal((ushort)0,LocalSpecialAssetsRules.PlanGrant(fullStones,[Grant(Item().Template)]).SpecialAssets.Items.Last().Slot);
        foreach(var move in new[]{new LocalAssetMove(1,46,0,100400002,1,46,80,0,0,uint.MaxValue,0,0),
            new LocalAssetMove(2,46,80,10605201,1,46,0,0,0,uint.MaxValue,0,0)})
        {
            var row=move.SourceSlot==0?Item():Stone(80);var account=Account(row);
            Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,account.Selected!.Gameplay,move));
        }
        var oldRune=Stone(0) with {Attributes=Stone().Attributes with {Locked=true}};
        var oldTotem=Item(80);var worn=Item(id:100400003,skill:10) with {Location=3,Slot=34};var socket=Stone(320,10605203,3);
        var mixed=Account(oldRune,oldTotem,worn,socket).Selected!.Gameplay;
        var repaired=LocalRuneAssetsRules.RepairBagLayout(mixed);
        foreach(var row in mixed.SpecialAssets.Items)
        {
            var actual=repaired.SpecialAssets.Items.Single(r=>r.InstanceId==row.InstanceId);
            Check.True(LocalSpecialAssetsRules.Same(row with {Slot=actual.Slot},actual));
            Check.Equal(row.Location==3||row.Slot==320?row.Slot:row.RuneStone is not null?(ushort)80:(ushort)0,actual.Slot);
        }
        Check.True(ReferenceEquals(repaired,LocalRuneAssetsRules.RepairBagLayout(repaired)));
        var overflow=LocalGameplayProfile.Empty with {SpecialAssets=new(Enumerable.Range(0,81).Select(n=>Item((ushort)n,(uint)(100401000+n))).ToImmutableArray())};
        Check.Throws<InvalidDataException>(()=>LocalRuneAssetsRules.RepairBagLayout(overflow));
        Check.Equal((ushort)80,overflow.SpecialAssets.Items.Last().Slot);
        return Task.CompletedTask;
    }
    private static async Task LegacyBagRepair()
    {
        await using var f=await Create();
        var product=new LocalGiftSpecialProduct(Stone().Template,ImmutableDictionary<byte,ushort>.Empty,0,0,1);
        await f.Save(f.Account.Selected! with {Gameplay=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected.Gameplay,
            [LocalGiftSpecialRewards.Create(product,0,DateTimeOffset.UtcNow)])});
        var legal=f.Account.Selected!.Gameplay;
        var old=legal with {SpecialAssets=legal.SpecialAssets with {Items=legal.SpecialAssets.Items.Select(row=>row.Template.Kind switch
            {LocalSpecialItemKind.RuneStone=>row with {Slot=0},LocalSpecialItemKind.RuneTotem when row.Slot==0=>row with {Slot=80},_=>row}).ToImmutableArray()}};
        // Independent synthetic database models the previously released layout, without changing identities.
        await using(var db=await f.OpenMySqlAsync())
        using(var sql=db.CreateCommand())
        {sql.CommandText="UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=@id";
            sql.Parameters.AddWithValue("@profile",JsonSerializer.SerializeToUtf8Bytes(old));sql.Parameters.AddWithValue("@id",f.Account.Selected.Id);await sql.ExecuteNonQueryAsync();}
        await using var owner=new GameSession(8,new Bootstrap(f));await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("RuneEquipmentBoot"));
        string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_rune_pages BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic rune page repair rollback'");
        try
        {
            var failed=await owner.SubmitAsync(new LocalSpecialAssetsReadCommand());
            Check.Equal(LocalSpecialAssetsStatus.PersistenceFailure,((LocalSpecialAssetsOutcome)failed.Outcome!).Result);
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_rune_pages");}
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        await LocalAssetsModule.ProjectGameplayAsync(context,1,f.Account,f.Assets,default);Sync(f,owner);
        var actual=f.Account.Selected!.Gameplay.SpecialAssets;
        Check.Equal((ushort)80,actual.Items.Single(row=>row.RuneStone is not null).Slot);
        var bag=frames.Single(p=>p.Opcode==13&&p.Body[0]==46).Body;
        var rune=actual.Items.Single(row=>row.RuneStone is not null);
        int projected=Enumerable.Range(0,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1)))
            .Single(n=>BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5+n*153))==rune.Template.TemplateId);
        Check.Equal((ushort)80,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3+projected*153)));
        foreach(var row in old.SpecialAssets.Items)
        {
            var saved=actual.Items.Single(x=>x.InstanceId==row.InstanceId);
            Check.True(LocalSpecialAssetsRules.Same(row with {Slot=saved.Slot},saved));
            Check.True(row.Template.Kind==LocalSpecialItemKind.RuneStone?saved.Slot is >=80 and <=319:saved.Slot<=79);
        }
        facts=await f.ReadFactsAsync();var repeated=(LocalSpecialAssetsOutcome)(await owner.SubmitAsync(new LocalSpecialAssetsReadCommand())).Outcome!;
        Check.True(!repeated.Apply);Check.Equal(facts,await f.ReadFactsAsync());
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.SameState(actual,restored.Selected!.Gameplay.SpecialAssets));
    }
}
