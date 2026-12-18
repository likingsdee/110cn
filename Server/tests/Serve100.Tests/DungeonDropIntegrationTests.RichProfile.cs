using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static async Task SeedPacedRichProfile(Fixture fixture,ushort character)
    {
        await using var db=await fixture.Database.Factory.OpenAsync(fixture.Token,dedicated:true);
        await using var transaction=await db.BeginTransactionAsync(fixture.Token);
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=@id";
        query.Parameters.AddWithValue("@id",character);
        var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((byte[])(await query.ExecuteScalarAsync(fixture.Token))!)!;
        var avatars=Enumerable.Range(0,80).Select(i=>SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,(ushort)i,(uint)(1000+i))).ToImmutableArray();
        var mails=Enumerable.Range(1,20).Select(i=>new LocalMail(i,$"paced-mail:{i}",$"fingerprint:{i}","synthetic", "saved mail",new string('M',400),0,1,[],Read:true)).ToImmutableArray();
        profile=profile with {Mailbox=new(mails,ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty),
            SpecialAssets=new(avatars),Quests=profile.Quests with {Cleared=Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1)}};
        LocalMailboxRules.Validate(profile.Mailbox);LocalSpecialAssetsRules.Validate(profile.SpecialAssets);
        query.CommandText="UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=@id";
        query.Parameters.AddWithValue("@profile",JsonSerializer.SerializeToUtf8Bytes(profile));
        Check.Equal(1,await query.ExecuteNonQueryAsync(fixture.Token));
        query.CommandText="INSERT INTO local_asset_uid_registry(uid) VALUES(@uid)";
        var uid=query.Parameters.AddWithValue("@uid",Array.Empty<byte>());
        foreach(var avatar in avatars)
            foreach(var identity in new[]{avatar.InstanceId,avatar.Avatar!.DetailId})
            {
                uid.Value=identity.ToByteArray(bigEndian:true);
                Check.Equal(1,await query.ExecuteNonQueryAsync(fixture.Token));
            }
        await transaction.CommitAsync(fixture.Token);
    }
}
