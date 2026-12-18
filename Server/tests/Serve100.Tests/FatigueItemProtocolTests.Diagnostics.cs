using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class FatigueItemProtocolTests
{
    // Entirely synthetic: no database, PVF, network or production service.
    private sealed class DiagnosticStore(LocalAssetsSnapshot assets):ILocalAssetsStore
    {
        public LocalAssetsSnapshot Current=assets;
        public int Reads,Writes;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {token.ThrowIfCancellationRequested();Reads++;return Task.FromResult(Current);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        {Writes++;throw new InvalidOperationException("Synthetic rejected use attempted an asset write");}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        {Writes++;throw new InvalidOperationException("Synthetic rejected use attempted a gameplay write");}
    }
    private sealed class DiagnosticCatalog(Func<uint,LocalFatigueItemDefinition?> lookup):ILocalFatigueItemCatalog
    {
        public List<uint> Queries=[];
        public LocalFatigueItemDefinition? GetFatigueItem(uint id){Queries.Add(id);return lookup(id);}
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) DiagnosticState(Guid owner)
    {
        var stats=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"private-character-sentinel",0,22,1,1,stats.Stats,38,0,450,234,5,0,stats.SourceHash)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
                Progression=LocalProgressionState.Empty with {Fatigue=0,FatigueLimit=156,Hp=100,Mp=80,FatigueDay=20261017}}};
        var account=new LocalAccountSnapshot("cloud:424242",owner,1,LocalEntryPhase.TownReady,[character],character);
        var item=new LocalItemAsset(Guid.NewGuid(),Template,2,0,65,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        return(account,new(owner,1,1,character.Revision,[]){Items=[item],PersonalCargoCapacity=0});
    }
    private static async Task DiagnosticRejections()
    {
        var owner=Guid.NewGuid();var (account,original)=DiagnosticState(owner);
        LocalAssetsRules.Validate(original,account);
        var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
            .Add(typeof(LocalAssetsSnapshot),original);
        var context=new CommandContext(owner,new(true,0,null,modules));
        var frozen=original with {Items=[original.Items.Single() with {Template=Template with {TemplateId=9001}}]};
        var later=original with {Items=[original.Items.Single() with {Template=Template with {TemplateId=9002}}]};
        var store=new DiagnosticStore(frozen);
        var catalog=new DiagnosticCatalog(_=>{store.Current=later;return null;});
        var executor=new LocalFatigueItemExecutor(store,catalog,new Towns(),new FoundationExecutor(),
            ()=>new DateTimeOffset(2026,10,17,2,0,0,TimeSpan.Zero).ToUnixTimeMilliseconds());
        var request=new LocalFatigueItemCommand(Sequence,65,0);
        async Task<LocalFatigueItemOutcome> Reject(string reason,LocalFatigueItemDiagnostic diagnostic,CommandContext? useContext=null,
            LocalFatigueItemCommand? use=null)
        {
            var before=useContext??context;
            var effect=await executor.ExecuteAsync(use??request,before,default);
            Check.True(effect.Prepared is null);
            var outcome=(LocalFatigueItemOutcome)effect.Outcome!;
            Check.Equal("LocalFatigueItem",effect.Name);Check.Equal(LocalFatigueItemStatus.Rejected,outcome.Result);
            Check.Equal(reason,outcome.Reason);Check.Equal(diagnostic,outcome.Diagnostic);
            Check.True(!outcome.Apply&&outcome.StateChanges.IsEmpty&&outcome.Replay is null);
            Check.True(ReferenceEquals(before.Snapshot.Get<LocalAccountSnapshot>(),outcome.Account));
            Check.True(ReferenceEquals(modules,context.Snapshot.Modules));Check.Equal(0,store.Writes);
            Check.Equal((ushort)0,account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(2u,original.Items.Single().Count);
            return outcome;
        }
        var unavailable=await Reject("Fatigue item resource is unavailable or requires another action owner",
            new(9001,58,false,LocalFatigueItemDiagnosticCode.CatalogDefinitionUnavailable));
        Check.Equal(1,store.Reads);Check.Equal(9001u,catalog.Queries.Single());
        Check.True(ReferenceEquals(frozen,unavailable.Assets));Check.True(ReferenceEquals(later,store.Current));
        // Later bag replacement and the stale context cannot rewrite the captured identity.
        Check.Equal(9001u,unavailable.Diagnostic!.ItemKeyId!.Value);
        store.Current=original with {Items=[]};
        await Reject("Fatigue item source slot is empty",new(null,58,null,LocalFatigueItemDiagnosticCode.SourceSlotEmpty));
        Check.Equal(2,store.Reads);Check.Equal(1,catalog.Queries.Count);
        var early=context with {Snapshot=context.Snapshot with {Modules=modules.SetItem(typeof(LocalAccountSnapshot),
            account with {Phase=LocalEntryPhase.TownLoading})}};
        await Reject("Fatigue item requires a living character in a ready town",
            new(null,58,null,LocalFatigueItemDiagnosticCode.ValidationRejected),early);
        Check.Equal(2,store.Reads);Check.Equal(1,catalog.Queries.Count);
        store.Current=original;
        catalog=new(_=>new(Template,30,100,1000,null,["village","seria room"]));
        executor=new(store,catalog,new Towns(),new FoundationExecutor(),()=>1);
        await Reject("Fatigue item identity, arguments, level or job are not qualified",
            new(7005,58,true,LocalFatigueItemDiagnosticCode.ValidationRejected),use:request with {Reserved1=1});
        Check.Equal(7005u,catalog.Queries.Single());
        const string arbitrary="untrusted-reason-sentinel: source slot is empty";
        catalog=new(_=>throw new InvalidDataException(arbitrary));
        executor=new(store,catalog,new Towns(),new FoundationExecutor(),()=>1);
        await Reject(arbitrary,new(7005,58,null,LocalFatigueItemDiagnosticCode.ValidationRejected));
        Check.Equal(4,store.Reads);Check.Equal(0,store.Writes);
    }
    private static async Task DiagnosticProjection()
    {
        const string reason="private-reason-sentinel";
        var owner=new Owner{Reason=reason};await using var session=new GameSession(8,owner);
        (owner.Account,owner.Assets)=DiagnosticState(session.Id);
        var frames=new List<WirePacket>();var details=new List<string>();
        var context=new RouteContext(session,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (status,detail)=>{Check.Equal("LocalFatigueItemRejected",status);details.Add(detail!);return ValueTask.CompletedTask;});
        foreach(var diagnostic in new LocalFatigueItemDiagnostic[]
        {new(9001,58,false,LocalFatigueItemDiagnosticCode.CatalogDefinitionUnavailable),
            new(null,58,null,LocalFatigueItemDiagnosticCode.SourceSlotEmpty),
            new(7005,58,true,LocalFatigueItemDiagnosticCode.ValidationRejected),
            new(null,58,null,LocalFatigueItemDiagnosticCode.ValidationRejected)})
        {
            owner.Diagnostic=diagnostic;frames.Clear();details.Clear();
            var result=await Handlers().Fatigue.HandleAsync(Packet(507,Use),context,default);
            Check.Equal("LocalFatigueItemRejected",result.Outcome);Check.Equal(reason,result.Detail);
            Check.Bytes(Rejected,frames.Single().Body);Check.Equal(Sequence,frames.Single().Sequence);
            using var document=JsonDocument.Parse(details.Single());var root=document.RootElement;
            Check.True(root.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(
                new[]{"Slot","Reason","Fatigue","Revision","ClientUI","Diagnostic"}.Order()));
            Check.Equal(reason,root.GetProperty("Reason").GetString());Check.Equal((ushort)65,root.GetProperty("Slot").GetUInt16());
            var payload=root.GetProperty("Diagnostic");
            Check.True(payload.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(
                new[]{"ItemKeyId","Action","DefinitionPresent","Code"}.Order()));
            Check.True(payload.EnumerateObject().All(p=>p.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Number
                or JsonValueKind.True or JsonValueKind.False or JsonValueKind.String));
            Check.Equal(diagnostic.Code.ToString(),payload.GetProperty("Code").GetString());
            Check.Equal(58u,payload.GetProperty("Action").GetUInt32());
            Check.Equal(diagnostic.ItemKeyId,payload.GetProperty("ItemKeyId").Deserialize<uint?>());
            Check.Equal(diagnostic.DefinitionPresent,payload.GetProperty("DefinitionPresent").Deserialize<bool?>());
            Check.True(!payload.GetRawText().Contains(reason,StringComparison.Ordinal));
            Check.True(!details.Single().Contains("private-character-sentinel",StringComparison.Ordinal));
            Check.True(!details.Single().Contains("cloud:424242",StringComparison.Ordinal));
            Check.True(!details.Single().Contains(owner.Account.OwnerGuid.ToString(),StringComparison.Ordinal));
            using var typed=JsonDocument.Parse(JsonSerializer.Serialize(diagnostic));
            Check.True(typed.RootElement.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(
                new[]{"ItemKeyId","Action","DefinitionPresent","Code"}.Order()));
        }
        Check.Equal(4,owner.Commands.Count);Check.True(session.Snapshot.Get<LocalAccountSnapshot>() is null);
    }
}
