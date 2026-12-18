using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalChatStorageTests
{
    private sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==36?new(36,LocalItemKind.Stackable,65,120,65535,1000,0,50,65535,new string('A',64)):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Chat megaphone isolated file storage retains UID and committed quantity across owner replacement",Storage);}
    private static async Task Storage()
    {
        await using var fixture=await QuestCinematicTests.Fixture.Create("chat-storage-"+Guid.NewGuid().ToString("N"));
        var templates=new Templates();await fixture.Save(fixture.Account.Selected! with {Level=60});
        var granted=LocalAssetMutations.PlanGrant(fixture.Account,fixture.Assets,new LocalAssetGrant(templates.Get(36)!,3,new(0,0)));
        using(var seed=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,granted,default))
        {seed.Commit();fixture.Account=seed.ProposedAccount;fixture.Assets=seed.ProposedAssets;}
        var source=fixture.Assets.Items.Single(item=>item.Template.TemplateId==36);long revision=fixture.Account.Selected!.Revision;
        var executor=new LocalChatExecutor(fixture.EntryStore,fixture.AssetsStore,templates,new FoundationExecutor());
        CommandContext Context()=>new(fixture.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),fixture.Account).Add(typeof(LocalAssetsSnapshot),fixture.Assets)
            .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,true))));
        var before=await fixture.ReadFactsAsync();var read=await executor.ExecuteAsync(new LocalChatAuthorizeCommand(),Context(),default);
        Check.True(read.Prepared is null);Check.True(((LocalChatOutcome)read.Outcome!).Accepted);Check.Equal(before,await fixture.ReadFactsAsync());
        var effect=await executor.ExecuteAsync(new LocalChatMegaphoneCommand(1,11,source.Slot,"文件库喇叭"),Context(),default);
        using(var write=effect.Prepared)
        {
            Check.True(write is not null);Check.True(write!.Commit() is null);var outcome=(LocalChatOutcome)write.Success.Outcome!;
            Check.Equal("Consumed",outcome.Status);fixture.Account=outcome.Account;fixture.Assets=outcome.Assets!;
        }
        Check.Equal(revision+1,fixture.Account.Selected!.Revision);Check.Equal(2u,fixture.Assets.Items.Single(item=>item.InstanceId==source.InstanceId).Count);
        var old=Context();await fixture.Reconnect(Guid.NewGuid());
        var loaded=fixture.Assets.Items.Single(item=>item.InstanceId==source.InstanceId);
        Check.Equal(2u,loaded.Count);Check.Equal(source.Attributes,loaded.Attributes);Check.Bytes(source.Raw119.ToArray(),loaded.Raw119.ToArray());
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>executor.ExecuteAsync(new LocalChatMegaphoneCommand(2,11,source.Slot,"旧owner"),old,default).AsTask());
        Check.Equal(2u,(await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default)).Items.Single(item=>item.InstanceId==source.InstanceId).Count);
    }
}
