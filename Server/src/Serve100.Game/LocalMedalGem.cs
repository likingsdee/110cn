using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalMedalGemStatus { Equipped, Replay, Rejected, LeaseLost, PersistenceFailure }

public sealed record LocalMedalGemEquipCommand(ushort Sequence,uint MedalTemplateId,ushort GemSlot,uint GemTemplateId,byte SocketIndex)
    : SessionCommand;

public sealed record LocalMedalGemEquipPlan(LocalMedalGemEquipCommand Command,LocalCharacter Character,LocalAssetsSnapshot Assets,Guid MedalInstanceId,
    LocalChannelTownScene? TownScene=null);

public sealed record LocalMedalGemReplay(Guid Owner,long Epoch,ushort CharacterId,LocalMedalGemEquipCommand Request,long Revision,long AccountRevision) : IModuleState;

public sealed record LocalMedalGemEquipOutcome(LocalMedalGemStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ushort ErrorCode=0,string? Reason=null,LocalMedalGemReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalMedalGemStatus.Equipped&&Assets is not null
        ?(Replay is {} replay?[Account,Assets,replay]:[Account,Assets]):[];
}

public interface ILocalMedalGemStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareMedalGemEquipAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalMedalGemEquipPlan plan,CancellationToken token);
}

public static class LocalMedalGemRules
{
    // Native 0x14391B6F9 reads 8 bytes at Raw119[0x65..0x6c] -> CreateData+0xd7 -> CItem+0x6f6;
    // 0x143AF8620 decodes four U16 sockets as (stored == 0 ? 0 : stored + 0x15F8F).
    public const int GemsOffset=0x65,SocketCount=4;
    public const uint GemIdBase=0x15F8F; // 89999
    public const ushort DuplicateGemTypeError=0x114;

    public static ImmutableArray<uint> ReadSockets(ImmutableArray<byte> raw119)
    {
        if(raw119.Length!=119)throw new InvalidDataException("Medal core must be 119 bytes");
        var gems=ImmutableArray.CreateBuilder<uint>(SocketCount);
        var span=raw119.AsSpan();
        for(int i=0;i<SocketCount;i++)
        {
            ushort stored=BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(GemsOffset+i*2,2));
            gems.Add(stored==0?0u:checked((uint)stored+GemIdBase));
        }
        return gems.MoveToImmutable();
    }

    public static LocalMedalGemEquipPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMedalGemEquipCommand command,
        LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        if(command.SocketIndex>=SocketCount)throw new InvalidDataException("Guardian gem socket index is out of range");
        if(command.GemSlot is <LocalMedalInventory.FirstGemSlot or >LocalMedalInventory.LastGemSlot)
            throw new InvalidDataException("Guardian gem slot is outside medal inventory gem page");
        var medal=before.Items.SingleOrDefault(row=>row.Location==3&&row.Slot==32)
            ??throw new InvalidDataException("No guild medal is currently equipped");
        if(!LocalMedalInventory.IsMedal(medal.Template)||medal.Template.TemplateId!=command.MedalTemplateId)
            throw new InvalidDataException("Equipped guild medal does not match request");
        if(medal.Attributes.Locked)throw new InvalidDataException("Equipped guild medal is locked");
        if(medal.Raw119.Length!=119)throw new InvalidDataException("Equipped guild medal has an invalid 119-byte core");

        var gem=before.Items.SingleOrDefault(row=>row.Location==LocalMedalInventory.Location&&row.Slot==command.GemSlot)
            ??throw new InvalidDataException("Guardian gem slot is empty");
        if(!LocalMedalInventory.IsGuardianGem(gem.Template)||!LocalMedalInventory.GuardianGemId(gem.Template.TemplateId)
            ||gem.Template.TemplateId!=command.GemTemplateId||gem.Count==0)
            throw new InvalidDataException("Guardian gem slot does not match request");
        if(gem.Attributes.Locked)throw new InvalidDataException("Guardian gem is locked");

        var sockets=ReadSockets(medal.Raw119);
        uint gemGroup=command.GemTemplateId/10;
        for(int i=0;i<SocketCount;i++)
        {
            if(i==command.SocketIndex)continue;
            if(sockets[i]!=0&&sockets[i]/10==gemGroup)
                throw new InvalidDataException("Same guardian gem attribute is already equipped in another socket");
        }

        ushort encoded=checked((ushort)(command.GemTemplateId-GemIdBase));
        var raw=medal.Raw119.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(GemsOffset+command.SocketIndex*2,2),encoded);
        var updatedMedal=medal with {Raw119=ImmutableArray.Create(raw)};

        var nextItems=ImmutableArray.CreateBuilder<LocalItemAsset>(before.Items.Length);
        foreach(var row in before.Items)
        {
            if(row.InstanceId==medal.InstanceId)nextItems.Add(updatedMedal);
            else if(row.InstanceId==gem.InstanceId)
            {
                if(row.Count>1)nextItems.Add(row with {Count=row.Count-1});
            }
            else nextItems.Add(row);
        }
        var next=before with {Items=nextItems.ToImmutable(),LastMove=null};
        var character=account.Selected! with {Worn=next.Worn};
        return new(command,character,next,medal.InstanceId,townScene);
    }

    public static bool SameExceptGuardianGems(LocalItemAsset before,LocalItemAsset next)
    {
        if(before.InstanceId!=next.InstanceId||before.Template!=next.Template||before.Count!=next.Count
            ||before.Location!=next.Location||before.Slot!=next.Slot||before.Attributes!=next.Attributes
            ||!before.Detail.SequenceEqual(next.Detail)||before.Raw119.Length!=119||next.Raw119.Length!=119
            ||!LocalMedalInventory.IsMedal(before.Template))
            return false;
        for(int i=0;i<119;i++)
        {
            if(i>=GemsOffset&&i<GemsOffset+SocketCount*2)continue;
            if(before.Raw119[i]!=next.Raw119[i])return false;
        }
        return true;
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMedalGemEquipPlan plan)
    {
        var expected=Plan(account,before,plan.Command,plan.TownScene);
        if(expected.MedalInstanceId!=plan.MedalInstanceId
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||!LocalItemRules.SameAssets(expected.Assets,plan.Assets))
            throw new InvalidDataException("Prepared medal gem equip differs from authoritative plan");
    }
}

public sealed class LocalMedalGemExecutor(ILocalAssetsStore assetsStore,ILocalMedalGemStore store,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalMedalGemEquipCommand equip)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalMedalGemStatus status,string? reason=null,ushort error=0)
            =>new("LocalMedalGemEquip",new LocalMedalGemEquipOutcome(status,account,assets,error,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalMedalGemStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalMedalGemStatus.Rejected,"Medal gem equip requires a ready town");
        try
        {
            var candidate=assets?.BelongsTo(account)==true?assets:null;
            assets=await assetsStore.ReadAssetsAsync(account,candidate,token);token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalMedalGemReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==equip&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalMedalGemStatus.Replay,"Medal gem already equipped");
            var plan=LocalMedalGemRules.Plan(account,assets,equip,townScene);
            var write=await store.PrepareMedalGemEquipAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalMedalGemEquip",new LocalMedalGemEquipOutcome(LocalMedalGemStatus.Equipped,next,items,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,equip,items.Revision,items.AccountRevision)));
                return new("LocalMedalGemEquip",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject(LocalMedalGemStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalMedalGemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalMedalGemStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex)
        {
            ushort error=ex.Message.Contains("Same guardian gem attribute",StringComparison.Ordinal)?LocalMedalGemRules.DuplicateGemTypeError:(ushort)0;
            return Reject(LocalMedalGemStatus.Rejected,ex.Message,error);
        }
        catch(OverflowException){return Reject(LocalMedalGemStatus.Rejected,"Medal gem values exceed supported bounds");}
    }
}
