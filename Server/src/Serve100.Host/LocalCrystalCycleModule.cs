using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCrystalCycleModule
{
    public static async ValueTask<LocalCrystalCycleOutcome?> AdvanceAsync(RouteContext context,TimeProvider time,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        // This immutable read only skips idle/early polls. A due candidate
        // still waits for foreground projection and rechecks the current scene.
        if(!LocalCrystalCycleRules.Due(context.Session.Snapshot,time))return null;
        var gate=LocalSessionProjectionGate.For(context.Session);
        await gate.WaitAsync(token);
        try
        {
            var snapshot=context.Session.Snapshot;
            if(!LocalCrystalCycleRules.Due(snapshot,time))return null;
            var account=snapshot.Get<LocalAccountSnapshot>();var previous=snapshot.Get<LocalCrystalCycleClock>();
            var effect=await context.Session.SubmitAsync(new LocalCrystalCycleTickCommand(account?.Selected?.Id??0,previous?.Timestamp??0),token);
            if(effect.Outcome is not LocalCrystalCycleOutcome outcome||outcome.Status is "RolledBack" or "LeaseLost")
                throw new ProtocolException("Crystal cycle stopped without a certain committed result");
            if(outcome.Assets is {} assets)
            {
                try
                {
                    var before=snapshot.Get<LocalAssetsSnapshot>();
                    bool canDelta=before is not null&&LocalInventoryAcquisitionModule.CanProjectDelta(before,assets);
                    if(context.Client110Bridge)
                    {
                        if(canDelta)
                            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context,0,before!,assets,token);
                        else
                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,0,Client110AssetsSkillsModule.OrdinaryBagPacket110(assets)),token);
                    }
                    else if(canDelta)
                        await LocalInventoryAcquisitionModule.SendDeltaAsync(context,0,before!,assets,token);
                    else
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,0,LocalAssetsModule.BagPacket(assets)),token);
                }
                catch
                {
                    // Cancellation-shaped transport faults must also retire the
                    // owner after COMMIT; the lifecycle treats cancellation as exit.
                    context.Session.Cancel();throw;
                }
                if(outcome.Status=="Consumed")await context.RecordResultAsync("LocalCrystalCycleConsumed","selected crystal x1; policy=PVE-ready-room-30s-no-catchup; UI=NOT_OBSERVED");
            }
            bool crystalExpired=outcome.Status is "Stopped" or "Expired"&&previous?.Active==true&&account is not null
                &&LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.Crystal,time.GetUtcNow())==0;
            bool crystalDepleted110=context.Client110Bridge&&account?.Selected is {Gameplay.CrystalContractSelection:<=5} selected
                &&((outcome.Status=="Consumed"&&outcome.Assets is {} afterConsume&&!HasSelectedCrystal(afterConsume,selected.Gameplay.CrystalContractSelection))
                    ||(outcome.Status=="Stopped"&&previous?.Active==true&&!crystalExpired
                        &&(outcome.Assets??snapshot.Get<LocalAssetsSnapshot>()) is {} currentAssets
                        &&!HasSelectedCrystal(currentAssets,selected.Gameplay.CrystalContractSelection)));
            if(crystalExpired||crystalDepleted110)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,66,0,LocalPremiumPackets.Status(LocalPremiumRules.Crystal,0)),token);
                if(context.Client110Bridge)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,889,0,LocalCrystalContractPackets.Selection(byte.MaxValue)),token);
            }
            return outcome;
        }
        finally {gate.Release();}
    }

    private static bool HasSelectedCrystal(LocalAssetsSnapshot assets,byte selection)
    {
        if(selection>5)return false;
        uint template=LocalCrystalContractRules.Crystals[selection];
        return LocalItemRules.All(assets).Any(row=>row.Template.TemplateId==template&&row.Count>0
            &&LocalSharedMaterialRules.IsShared(row)&&LocalSharedMaterialRules.Plain(row));
    }
}
