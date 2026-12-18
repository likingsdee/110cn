using System.Buffers.Binary;
using System.Text.Json;

namespace Serve100.Game;

// The observed native item callback creates a client-local APC without a
// matched server spawn registration. This is an explicit local policy.
public sealed record LocalDungeonSummonAuthorization(Guid Owner,long Epoch,ushort Character,Guid RunId,
    Guid SourceInstance,uint Template,string ResourceHash,LocalPotionUseCommand Request,long UsedAt,long ExpiresAt,
    LocalPotionNativeApcSummon Definition);
public sealed record LocalDungeonSummonState(string AuthorizationKey,ushort Actor=0);
public sealed record LocalDungeonSummonKill(string AuthorizationKey,ushort Actor,long ReportedAt);

public static class LocalDungeonSummonRules
{
    public const string Version="TrustedLocalClientItemSummonCombat/v1";
    private const string Authorized="NativeApcSummonAuthorized/v1";

    public static (LocalPotionPlan Plan,LocalDungeonState Run) Authorize(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalPotionPlan plan,LocalDungeonState run,LocalPotionUseCommand request,LocalPotionDefinition definition,long now)
    {
        var room=run.Room??run.Definition?.Start;
        if(!run.Current(account)||run.RunId==Guid.Empty||room is null||!run.InitializedRooms.Contains((room.X,room.Y))
            ||definition.NativeApcSummon is not {} summon||!summon.SupportsItem(definition.TemplateId))
            throw new InvalidDataException("Summon requires its confirmed loaded run and supported resource");
        var source=LocalItemRules.All(before).Single(i=>i.Location==0&&i.Slot==request.Slot);
        var authorization=new LocalDungeonSummonAuthorization(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,
            source.InstanceId,definition.TemplateId,definition.ResourceHash,request,now,checked(now+summon.DurationMilliseconds),summon);
        string key=$"dungeon-summon:{run.RunId:N}:{before.Revision}";
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(authorization),Authorized);
        return(plan with {Assets=LocalReceiptChanges.Add(plan.Assets,receipt)},
            run with {NativeSummon=new(key)});
    }

    public static LocalDungeonSummonKill? Qualify(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonDeathCommand report,long now)
    {
        if(run.NativeSummon is not {} state||!run.Current(account)||!LocalDungeonCombatRules.BodyMatches(report)
            ||report.GmAuthorized||report.ReportedOwnerKey!=ushort.MaxValue||report.CompleteBody[^6]!=0)return null;
        ushort actor=ReportedActor(report);
        if(actor==0||actor==account.Selected!.Id||state.Actor!=0&&state.Actor!=actor)return null;
        var proof=new LocalDungeonSummonKill(state.AuthorizationKey,actor,now);
        var source=ReadAuthorization(assets,proof,account.OwnerGuid,account.Epoch,account.Selected.Id,run.RunId,long.MaxValue);
        return now>=source.UsedAt&&now<source.ExpiresAt?proof:null;
    }

    private static ushort ReportedActor(LocalDungeonDeathCommand report)
    {
        ushort actor=0;
        for(int i=0;i<report.CompleteBody[30];i++)
        {
            var row=report.CompleteBody.AsSpan().Slice(31+14*i,14);
            if(BinaryPrimitives.ReadUInt16LittleEndian(row)!=0xF111)continue;
            ushort candidate=BinaryPrimitives.ReadUInt16LittleEndian(row[2..]);
            if(!Participation(report,candidate)||actor!=0&&actor!=candidate)return 0;
            actor=candidate;
        }
        return actor;
    }

    public static bool Participation(LocalDungeonDeathCommand report,ushort actor)
    {
        // This policy reserves1..401 for observed client-local participation;
        // it does not assert that every native summon uses this range.
        // Server map actors start at402 and cannot be claimed by this source.
        if(actor is 0 or >=402||report.ReportedOwnerKey!=ushort.MaxValue||!LocalDungeonCombatRules.BodyMatches(report))return false;
        for(int i=0;i<report.CompleteBody[30];i++)
        {
            var row=report.CompleteBody.AsSpan().Slice(31+14*i,14);
            if(BinaryPrimitives.ReadUInt16LittleEndian(row)==0xF111&&BinaryPrimitives.ReadUInt16LittleEndian(row[2..])==actor
                &&BinaryPrimitives.ReadUInt64LittleEndian(row[4..])>0&&BinaryPrimitives.ReadUInt16LittleEndian(row[12..])>0)return true;
        }
        return false;
    }

    public static void ValidateCommitted(LocalDungeonDeathReceiptInput input,LocalAssetsSnapshot assets,long deathRevision)
    {
        var proof=input.SummonedActor??throw new InvalidDataException("Summoned death has no authorization");
        var body=System.Collections.Immutable.ImmutableArray.CreateRange(Convert.FromBase64String(input.Body));
        var report=new LocalDungeonDeathCommand(input.Actor,ushort.MaxValue,body);
        if(input.Version!=Version||input.CompanionActor!=0||input.CleanupBossActor!=0||input.ScriptTerminal is not null
            ||proof.Actor==input.Character||!Participation(report,proof.Actor)||ReportedActor(report)!=proof.Actor||body[^6]!=0)
            throw new InvalidDataException("Summoned death differs from its native participation report");
        var source=ReadAuthorization(assets,proof,input.OwnerGuid,input.Epoch,input.Character,input.RunId,deathRevision);
        if(proof.ReportedAt<source.UsedAt||proof.ReportedAt>=source.ExpiresAt)
            throw new InvalidDataException("Summoned death was reported outside its authorized lifetime");
    }

    private static LocalDungeonSummonAuthorization ReadAuthorization(LocalAssetsSnapshot assets,LocalDungeonSummonKill proof,
        Guid owner,long epoch,ushort character,Guid run,long deathRevision)
    {
        if(string.IsNullOrEmpty(proof.AuthorizationKey)||!assets.Receipts.TryGetValue(proof.AuthorizationKey,out var receipt)||receipt.Key!=proof.AuthorizationKey
            ||receipt.Revision<=0||receipt.Revision>assets.Revision||receipt.Revision>=deathRevision||receipt.Result!=Authorized||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Summon consumption was not committed before the death");
        var source=JsonSerializer.Deserialize<LocalDungeonSummonAuthorization>(receipt.Input)
            ??throw new InvalidDataException("Summon authorization is absent");
        if(source.Owner!=owner||source.Epoch!=epoch||source.Character!=character||source.RunId!=run||run==Guid.Empty
            ||source.SourceInstance==Guid.Empty||source.Request is null||source.Request.TemplateId!=source.Template
            ||source.Request.List!=0||source.Request.Reserved!=0||source.Request.NativeReference==0
            ||source.Definition is not {} definition||!definition.SupportsItem(source.Template)
            ||source.UsedAt<=0||source.ExpiresAt-source.UsedAt!=definition.DurationMilliseconds
            ||source.ResourceHash is not {Length:64}||!source.ResourceHash.All(Uri.IsHexDigit)
            ||receipt.Key!=$"dungeon-summon:{run:N}:{receipt.Revision-1}"||JsonSerializer.Serialize(source)!=receipt.Input)
            throw new InvalidDataException("Summon authorization differs from its committed owner, source or duration");
        return source;
    }
}
