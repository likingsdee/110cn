using Serve100.Game;

namespace Serve100.Tests;

internal static class OculusGuideBindingTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus four guide characters bind account-wide across relog deletion and weekly reset while normal single stays unbound",AccountLimit);
        yield return("Oculus first guide binding and entry roll back together on account SQL failure then retry exactly once",Rollback);
    }
    private static async Task<LocalAssetsSnapshot> ColdMySql(OculusPartyTests.Fixture f)
    {
        var store=await f.ColdMySqlStoreAsync();
        var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        return await store.ReadAssetsAsync(account,f.Token);
    }
    private static async Task Release(OculusPartyTests.Fixture f)
    {var old=f.Owner;await old.DisposeAsync();await f.EntryStore.ReleaseOwnerAsync(old.Id,f.Token);}
    private static async Task Arm(OculusPartyTests.Fixture f,ushort mode=2,bool rejected=false)
    {
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        var result=(LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!;
        Check.Equal(rejected?LocalOculusStatus.Rejected:LocalOculusStatus.StartArmed,result.Result);
        if(rejected){Check.Equal("The account already bound four Oculus guide characters this week",result.Reason);return;}
        await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(mode==2?400000389U:100002669U),f.Token);
    }
    private static async Task<LocalDungeonOutcome> Enter(OculusPartyTests.Fixture f,ushort mode=2)
        =>(LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(mode==2?400000389U:100002669U,true,0){Difficulty=4},f.Token)).Outcome!;
    private static async Task Seed(OculusPartyTests.Fixture f)
    {
        using var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),f.Token);login.Commit();var account=login.Proposed;
        using(var list=await f.EntryStore.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,f.Token))
        {list.Commit();account=list.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=account.Characters[0].Gameplay};
        for(int i=1;i<5;i++)
        {using var create=await f.EntryStore.PrepareCreateAsync(account,"OculusExtra"+i,template,1,f.Token);create.Commit();account=create.Proposed;}
        await f.EntryStore.ReleaseOwnerAsync(account.OwnerGuid,f.Token);
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET level=100,revision=12");
    }
    private static async Task DeleteBoundCharacter(OculusPartyTests.Fixture f)
    {
        await using var db=await f.OpenMySqlAsync();
        await using var transaction=await db.BeginTransactionAsync(f.Token);
        using var command=db.CreateCommand();
        command.Transaction=transaction;
        foreach(string sql in new[]{
            "UPDATE local_entry_accounts SET selected_id=NULL,phase=2 WHERE account='local'",
            "DELETE FROM local_character_receipts WHERE character_id=1",
            "DELETE FROM local_entry_characters WHERE id=1"})
        {
            command.CommandText=sql;
            Check.Equal(1,await command.ExecuteNonQueryAsync(f.Token));
        }
        await transaction.CommitAsync(f.Token);
    }
    private static async Task AccountLimit()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);await Seed(f);
        for(byte slot=0;slot<4;slot++)
        {
            await f.EnterOwner(slot:slot);await Arm(f);Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);
            var saved=await ColdMySql(f);Check.Equal(slot+1,saved.OculusGuideBindings.Length);Check.Equal((long)slot+1,saved.AccountRevision);
            await Release(f);
        }
        // Deletion is independently seeded offline: the persistent account
        // binding must not depend on whether that character still exists.
        await DeleteBoundCharacter(f);
        await f.EnterOwner(slot:3);var before=await ColdMySql(f);await Arm(f,rejected:true);
        Check.Equal(4,(await ColdMySql(f)).OculusGuideBindings.Length);Check.Equal(before.AccountRevision,(await ColdMySql(f)).AccountRevision);
        await Release(f);await f.EnterOwner(slot:3);await Arm(f,6);Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f,6)).Result);
        Check.Equal(4,(await ColdMySql(f)).OculusGuideBindings.Length);await Release(f);
        f.Clock=new(2026,10,22,0,0,0,TimeSpan.Zero);await f.EnterOwner(slot:3);await Arm(f);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);var next=await ColdMySql(f);
        Check.Equal(5,next.OculusGuideBindings.Length);Check.Equal(1,next.OculusGuideBindings.Count(row=>row.Week==20261022));
        Check.Equal(5L,next.AccountRevision);
    }
    private static async Task Rollback()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);await f.EnterOwner();await Arm(f);
        var before=await ColdMySql(f);var account=f.Account;
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER abort_guide_binding BEFORE UPDATE ON local_entry_accounts FOR EACH ROW
            BEGIN
                IF NEW.oculus_guide_bindings_json<>OLD.oculus_guide_bindings_json THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='guide binding rollback';
                END IF;
            END
            """);
        try
        {
            Check.Equal(LocalDungeonStatus.Rejected,(await Enter(f)).Result);Check.Equal(account,f.Account);
            Check.True(LocalItemRules.SameAssets(before,await ColdMySql(f)));Check.True((await ColdMySql(f)).OculusGuideBindings.IsEmpty);
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER abort_guide_binding");}
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);
        var saved=await ColdMySql(f);Check.Equal(1,saved.OculusGuideBindings.Length);Check.Equal(before.AccountRevision+1,saved.AccountRevision);
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Enter(f)).Result);Check.Equal(saved.AccountRevision,(await ColdMySql(f)).AccountRevision);
        Check.Throws<InvalidDataException>(()=>LocalOculusGuideBindingRules.ValidateTransition(saved,saved with {OculusGuideBindings=[]}));
    }
}
