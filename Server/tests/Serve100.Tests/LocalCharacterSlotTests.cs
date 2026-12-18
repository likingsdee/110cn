using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalCharacterSlotTests
{
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==103660
            ?new(103660,2660239,1,2900){CharacterSlot=new("DD3677EEACE37E8ED32811E868B008F05B656B8F521E6834BF56B91378E2B963")}
            :throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private sealed class NoItems:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private static LocalCashBuyCommand BuyCommand(ushort seq)=>new(seq,103660){Selections=[new(103660,0,255,255)]};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Character slots native N66 and N2 independent capacity vectors",Wire);
        yield return("First roster showcase uses native upper slot without changing variable rows or selection indices",Showcase);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Character slots checkout rollback replay cold login owner and capacity fences",Purchase);
    }
    private static Task Wire()
    {
        Check.Bytes(Convert.FromHexString("080021"),LocalPremiumPackets.CharacterSlots(33));
        Check.Bytes(Convert.FromHexString("080064"),LocalPremiumPackets.CharacterSlots(100));
        Check.Throws<ProtocolException>(()=>LocalPremiumPackets.CharacterSlots(101));
        Check.Bytes(Convert.FromHexString("02000521002100000000000000000001000000000000000000"),LocalEntryPackets.Roster([],33));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Roster([],31));
        return Task.CompletedTask;
    }
    private static Task Showcase()
    {
        var first=new LocalCharacterView(7,"中文",0,3,0,1,new byte[92],true);
        var second=first with {Id=9,Name="BB",Weapon=new(0x11223344,0x01234567,51)};
        var ordinary=LocalEntryPackets.Roster([first,second],33);
        var showcased=LocalEntryPackets.Roster([first,second],33,showcaseFirstCharacter:true);
        Check.Equal(214,showcased.Length);
        Check.Bytes(Convert.FromHexString("020205210021000200000000000200"),showcased[..15]);
        // Independent native rows: Chinese name is four GB18030 bytes; Summary is 19B.
        Check.Bytes(Convert.FromHexString("000004000000D6D0CEC40000000003000000"),showcased[15..33]);
        Check.Bytes(Convert.FromHexString(new string('0',130)+"010000"),showcased[33..101]);
        Check.Bytes(Convert.FromHexString("01000200000042420000000003000001"),showcased[101..117]);
        Check.Bytes(new byte[68],showcased[136..204]);
        Check.Bytes(Convert.FromHexString("01000000000000000000"),showcased[204..]);
        ordinary[98]=1;Check.Bytes(ordinary,showcased);
        Check.Equal((ushort)0,LocalEntryPackets.ReadSelectRequest([0,0]).Index);
        Check.Equal((ushort)1,LocalEntryPackets.ReadSelectRequest([1,0]).Index);
        Check.Bytes(LocalEntryPackets.Roster([],33),LocalEntryPackets.Roster([],33,showcaseFirstCharacter:true));
        return Task.CompletedTask;
    }
    private static async Task Purchase()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cera=100000");await f.Reconnect(Guid.NewGuid());
        var catalog=new Catalog();var items=new NoItems();var now=DateTimeOffset.UtcNow;
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,items,new FoundationExecutor(),clock:()=>now);
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort seq)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(BuyCommand(seq),context,default);using var prepared=effect.Prepared;
            var result=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}return result;
        }
        var original=f.Assets;string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_slot BEFORE UPDATE ON local_entry_accounts FOR EACH ROW
            BEGIN
                IF NEW.character_slot_expansion<>OLD.character_slot_expansion THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='slot rollback';
                END IF;
            END
            """);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(910)).Result);
        Check.Equal(facts,await f.ReadFactsAsync());
        var rolledBack=await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(100000L,rolledBack.Cera);
        Check.Equal((byte)0,rolledBack.Premium.CharacterSlotExpansion);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_slot");
        var bought=await Buy(911);Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.True(bought.RefreshCharacterSlots);
        Check.Equal((byte)1,f.Account.Premium.CharacterSlotExpansion);Check.Equal(97100L,f.Assets.Cera);
        Check.True(bought.Grants.IsEmpty);Check.True(LocalItemRules.All(original).SequenceEqual(LocalItemRules.All(f.Assets)));
        Check.Equal(LocalCommerceStatus.Replayed,(await Buy(911)).Result);Check.Equal(97100L,f.Assets.Cera);
        Check.Equal((byte)1,f.Account.Premium.CharacterSlotExpansion);
        var oldAccount=f.Account;var oldAssets=f.Assets;
        await f.Reconnect(Guid.NewGuid());replay=null;
        Check.Equal((byte)1,f.Account.Premium.CharacterSlotExpansion);Check.Equal(f.Account.Premium,f.Assets.Premium);
        var proof=new LocalPremiumPurchase(BuyCommand(912).Lines,now);
        try {using var old=await f.AssetsStore.PreparePremiumAsync(oldAccount,oldAssets,LocalPremiumRules.Plan(oldAccount,oldAssets,proof,catalog),proof,catalog,default);
            throw new InvalidOperationException("Old owner accepted");}catch(LocalEntryLeaseException){}
        try {using var forged=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            f.Assets with {Premium=f.Assets.Premium with {CharacterSlotExpansion=2}},default);throw new InvalidOperationException("Forged character capacity accepted");}
        catch(InvalidDataException){}
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(f.Account,f.Assets,[..BuyCommand(913).Lines,..BuyCommand(914).Lines],now,catalog,items,null));
        var insufficient=f.Assets with {Cera=2899};
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(f.Account with {Cera=2899},insufficient,BuyCommand(915).Lines,now,catalog,items,null));
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET character_slot_expansion=67");await f.Reconnect(Guid.NewGuid());
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(916)).Result);Check.Equal((byte)100,LocalCharacterSlots.Capacity(f.Account.Premium));
        long paid=f.Assets.Cera;Check.Equal(LocalCommerceStatus.Rejected,(await Buy(917)).Result);Check.Equal(paid,f.Assets.Cera);
        // Actual roster writes cross the old SQLite slot31 boundary and stop at the account's capacity.
        using(var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();f.Account=list.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        for(int i=1;i<100;i++)
        {using var create=await f.EntryStore.PrepareCreateAsync(f.Account,"Slot"+i,template,1,default);create.Commit();f.Account=create.Proposed;}
        Check.Equal(100,f.Account.Characters.Length);Check.Equal((byte)99,f.Account.Characters.Max(c=>c.StorageSlot));
        try {using var overflow=await f.EntryStore.PrepareCreateAsync(f.Account,"Overflow",template,1,default);throw new InvalidOperationException("Roster overflow accepted");}
        catch(LocalEntryCapacityException){}
    }
}
