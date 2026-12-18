using System.Collections.Immutable;
using Serve100.Game;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class LocalGmSpecialTests
{
    internal const uint Avatar=700001,Pet=700002,Artifact=700003;
    internal static LocalGiftSpecialProduct? Product(uint id)
    {
        LocalSpecialItemKind kind;
        if(id==Avatar)kind=LocalSpecialItemKind.Avatar;else if(id==Pet)kind=LocalSpecialItemKind.Pet;
        else if(id==Artifact)kind=LocalSpecialItemKind.PetArtifact;else return null;
        var template=SpecialAssetsTests.Template(kind,id:id);
        return new(template,kind==LocalSpecialItemKind.Avatar?ImmutableDictionary<byte,ushort>.Empty.Add(7,1).Add(3,1):ImmutableDictionary<byte,ushort>.Empty,
            kind==LocalSpecialItemKind.Avatar?3U:0U,0,0){InitialPetName=kind==LocalSpecialItemKind.Pet?"TEST PET":""};
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM special permanent avatar pet artifact full grants preserve identities through moves and storage reload",Grants);
        yield return("GM special same intent replay SQL rollback and discarded preparation preserve pet serial and assets",Rollback);
        yield return("GM special authorization expiry count full category and changed intent reject without partial grant",Refusals);
    }
    private static LocalGmCommand Intent(uint id,uint count=1)=>new($"//item {id} {count}",Guid.NewGuid().ToString("N"));
    private static async Task<LocalGmOutcome> Grant(LocalGmGameTests.Fixture f,LocalGmCommand command,Func<uint,LocalGiftSpecialProduct?>? products=null)
        =>(LocalGmOutcome)f.Apply(await f.Executor(specialItems:products??Product).ExecuteAsync(command,f.Context,default)).Outcome!;
    private static async Task Grants()
    {
        await using var f=await NewMySql();
        foreach(uint id in new[]{Avatar,Pet,Artifact})
        {
            var outcome=await Grant(f,Intent(id));Check.True(outcome.Result==LocalGmStatus.Granted,outcome.Reason??outcome.Result.ToString());
            var row=outcome.SpecialGrants.Single();Check.True(outcome.RefreshSpecialAssets);
            Check.True(row.InstanceId!=Guid.Empty&&LocalSpecialAssetsRules.DetailIdentity(row)!=Guid.Empty);Check.Equal(153,row.Core153.Length);
            if(id==Avatar){Check.Equal((byte)1,row.Location);Check.Equal((ushort)0,row.Slot);Check.Equal((ushort)3,row.Attributes.Durability);}
            if(id==Pet){Check.Equal((byte)7,row.Location);Check.Equal((ushort)0,row.Slot);Check.Equal(1U,row.Pet!.NativeSerial);Check.Equal("TEST PET",row.Pet.Name);}
            if(id==Artifact){Check.Equal((ushort)160,row.Slot);Check.Equal((byte)27,row.Artifact!.Color);}
        }
        Check.True(f.Assets.Items.IsEmpty&&f.Assets.Weapons.IsEmpty);Check.Equal(3,f.Assets.Receipts.Count);
        var source=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(row=>row.Template.TemplateId==Pet);
        var move=new LocalAssetMove(1,7,source.Slot,Pet,0,3,26,0,0,uint.MaxValue,0,0);
        var worn=LocalSpecialMoveRules.Plan(f.Account,f.Account.Selected.Gameplay,move);
        await f.Save(f.Account.Selected with {Gameplay=worn.Next},f.Assets);
        var reloaded=await ColdAccount(f);
        Check.True(LocalItemRules.SameProfile(f.Account.Selected!.Gameplay,reloaded.Selected!.Gameplay));
        Check.True(LocalSpecialAssetsRules.Same(source with {Location=3,Slot=26},reloaded.Selected.Gameplay.SpecialAssets.Items.Single(row=>row.Template.TemplateId==Pet)));
    }
    private static async Task Rollback()
    {
        await using var f=await NewMySql();var command=Intent(Pet);var original=f.Account.Selected!.Gameplay;
        var effect=await f.Executor(specialItems:Product).ExecuteAsync(command,f.Context,default);Check.True(effect.Prepared is not null,(effect.Outcome as LocalGmOutcome)?.Reason??"Missing prepared special grant");effect.Prepared!.Dispose();
        Check.True(LocalItemRules.SameProfile(original,(await ColdAccount(f)).Selected!.Gameplay));
        await ExecuteMySql(f,"""
            CREATE TRIGGER gm_special_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            BEGIN
                IF OCTET_LENGTH(NEW.receipts_json)>2 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic special rollback';
                END IF;
            END
            """);
        Check.Equal(LocalGmStatus.PersistenceFailure,(await Grant(f,command)).Result);
        Check.True(LocalItemRules.SameProfile(original,(await ColdAccount(f)).Selected!.Gameplay));
        Check.True((await f.ReadColdAssets(f.Account)).Receipts.IsEmpty);
        await ExecuteMySql(f,"DROP TRIGGER gm_special_failure");var granted=await Grant(f,command);
        Check.Equal(LocalGmStatus.Granted,granted.Result);Check.Equal(1U,granted.SpecialGrants.Single().Pet!.NativeSerial);
        long revision=f.Assets.Revision;var profile=f.Account.Selected!.Gameplay;
        Check.Equal(LocalGmStatus.Replay,(await Grant(f,command)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.True(LocalItemRules.SameProfile(profile,(await ColdAccount(f)).Selected!.Gameplay));
    }
    private static async Task Refusals()
    {
        await using var f=await NewMySql();var command=Intent(Pet);
        var denied=await f.Executor(policy:new LocalGmPolicy([]),specialItems:Product).ExecuteAsync(command,f.Context,default);
        Check.Equal(LocalGmStatus.Forbidden,((LocalGmOutcome)denied.Outcome!).Result);
        foreach(var invalid in new[]{Product(Pet)! with {Template=Product(Pet)!.Template with {ResourceExpiration=1}},
            Product(Pet)! with {ResourcePeriod=7}})
            Check.Equal(LocalGmStatus.Rejected,(await Grant(f,command,_=>invalid)).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Grant(f,Intent(Pet,161))).Result);
        Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.IsEmpty&&f.Assets.Receipts.IsEmpty);
        Check.Equal(LocalGmStatus.Granted,(await Grant(f,Intent(Pet,160))).Result);
        var before=f.Account.Selected.Gameplay;long revision=f.Assets.Revision;
        Check.Equal(LocalGmStatus.Rejected,(await Grant(f,command)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.True(LocalItemRules.SameProfile(before,(await ColdAccount(f)).Selected!.Gameplay));
        await using var g=await NewMySql();var first=Intent(Avatar);
        Check.Equal(LocalGmStatus.Granted,(await Grant(g,first)).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Grant(g,first with {Text=$"//item {Pet} 1"})).Result);
        Check.Equal(1,g.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
    }
}
