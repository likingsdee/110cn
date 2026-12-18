using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task GameplayJsonMemoProof()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);
        await using var db=await database.Factory.OpenAsync(default);
        var assets=await store.ReadAssetsAsync(account,default);
        var profile=account.Selected!.Gameplay with {Initialized=true,
            Progression=account.Selected.Gameplay.Progression with {Hp=80,Mp=40},
            Quests=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,
                Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1))};
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(1),new("memo-profile","source","result"));
        var saved=await Write(store,account,assets,next,profile);account=saved.Account;assets=saved.Assets;
        ushort character=account.Selected!.Id;
        byte[] original=await ReadGameplayJson(db,character);
        var proposed=account.Selected!.Gameplay with {Progression=profile.Progression with {Hp=79}};
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,assets,account.Selected with {Gameplay=proposed},assets,default))
            Check.Equal(79U,abandoned.ProposedAccount.Selected!.Gameplay.Progression.Hp);
        var restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(80U,restored.Selected!.Gameplay.Progression.Hp);
        Check.Bytes(original,await ReadGameplayJson(db,character));
        Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));
        // Same owner/revision and same JSON length cannot authorize stale facts.
        const string hp80="\"Hp\":80";
        string savedText=Encoding.UTF8.GetString(original);
        int hpOffset=savedText.IndexOf(hp80,StringComparison.Ordinal);
        Check.True(hpOffset>=0 && savedText.IndexOf(hp80,hpOffset+hp80.Length,StringComparison.Ordinal)<0);
        string changed=savedText.Replace(hp80,"\"Hp\":79",StringComparison.Ordinal);
        byte[] edited=Encoding.UTF8.GetBytes(changed);
        Check.Equal(original.Length,edited.Length);
        Check.True(!original.AsSpan().SequenceEqual(edited));
        await PutGameplayJson(db,character,edited);
        restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(79U,restored.Selected!.Gameplay.Progression.Hp);
        Check.Equal(account.OwnerGuid,restored.OwnerGuid);Check.Equal(account.Epoch,restored.Epoch);
        Check.Equal(account.Selected.Revision,restored.Selected.Revision);
        await Throws<LocalEntryLeaseException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected,assets,default);});
        Check.Bytes(edited,await ReadGameplayJson(db,character));
        // Above the memo budget, opaque root content still survives normally.
        string large=changed[..^1]+",\"OpaqueMemoFixture\":\""+new string('Z',600000)+"\"}";
        Check.True(large.Length>512*1024);
        await PutGameplayJson(db,character,Encoding.UTF8.GetBytes(large));
        restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var before=await store.ReadAssetsAsync(restored,default);
        var final=await Write(store,restored,before,LocalAssetMutations.PlanChange(restored,before,[],[],new(1),new("large-profile","source","result")));
        var cold=new MySqlStateStore(lease);
        Check.True(LocalItemRules.SameAssets(final.Assets,await cold.ReadAssetsAsync(final.Account,default)));
        var coldAccount=await cold.ReadLocalEntryAsync(final.Account.OwnerGuid,final.Account.Epoch,default);
        Check.Equal(79U,coldAccount.Selected!.Gameplay.Progression.Hp);
        using var json=JsonDocument.Parse(await ReadGameplayJson(db,character));
        var opaque=json.RootElement.GetProperty("OpaqueMemoFixture").GetString()!;
        Check.Equal(600000,opaque.Length);
        Check.True(opaque.AsSpan().IndexOfAnyExcept('Z')<0);
    }
}
