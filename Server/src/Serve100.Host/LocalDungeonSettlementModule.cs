using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalDungeonSettlementModule
{
    // Wrap with LocalRevivalModule.Routes so its one existing scene projection
    // gate serializes combat, settlement and town recovery exactly once.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key.Transport!=TransportKind.Game || route.Key.Direction!=PacketDirection.ClientToServer
                || route.Key.Class!=1 || route.Key.Opcode is not (117 or 46 or 69 or 70 or 71 or 72 or 1645 or 1426))yield return route;
        foreach(ushort opcode in new ushort[]{117,46,69,70,71,72,1645,1426})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }
    public static async ValueTask ProjectConfirmationAsync(LocalDungeonSettlementOutcome outcome,RouteContext context,
        ushort sequence,CancellationToken token)
    {
        switch(outcome.Result)
        {
            case LocalDungeonSettlementStatus.ObjectConfirmed:
            case LocalDungeonSettlementStatus.PendingConfirmation:
                await Notice(115,LocalDungeonSettlementPackets.ObjectConfirmed(outcome.ConfirmationActor));break;
            case LocalDungeonSettlementStatus.Entered:
                if(outcome.Oculus is {} oculus)
                {
                    var coins=oculus.Coins??throw new ProtocolException("Oculus completion omitted its committed shared coins");
                    await Notice(1771,LocalOculusPackets.State(3,1,oculus.PrayerProgress,coins.Total,coins.Used,outcome.Run.ClearElapsedMilliseconds));
                }
                if(!LocalDungeonCombatRules.PassiveQuestTerminal(outcome.Run))
                    await Notice(115,LocalDungeonSettlementPackets.BossConfirmed(outcome.Settlement!.BossActor));
                if(outcome.Oculus is null)await Notice(31,LocalDungeonSettlementPackets.Entry());break;
            case LocalDungeonSettlementStatus.EntryReplay:
                if(!LocalDungeonCombatRules.PassiveQuestTerminal(outcome.Run))
                    await Notice(115,LocalDungeonSettlementPackets.BossConfirmed(outcome.Settlement!.BossActor));break;
            case LocalDungeonSettlementStatus.Rejected:
                await Notice(115,LocalDungeonSettlementPackets.ConfirmationRejected());break;
            case LocalDungeonSettlementStatus.ConfirmationSkipped:break;
            default:throw new ProtocolException(outcome.Reason??"Object confirmation owner failed");
        }
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
    internal static async ValueTask ProjectFreeCardAsync(LocalDungeonSettlementOutcome outcome,RouteContext context,
        ushort sequence,CancellationToken token)
    {
        LocalOculusState? exitParty=null;
        if(outcome.Receipt?.OculusReward is not null)
        {
            var snapshot=context.Session.Snapshot;
            exitParty=snapshot.Get<LocalOculusState>();
            if(outcome.Result!=LocalDungeonSettlementStatus.FreeCard || outcome.Settlement is not {EmptyCardRevealed:true,ExitOption:null} claimed
                || !claimed.Current(outcome.Account,outcome.Run) || !outcome.Run.DungeonCleared
                || outcome.Run.Phase!=LocalDungeonPhase.Ready || exitParty is not {Phase:LocalOculusPhase.Cleared,Coins:not null}
                || exitParty.PartyId!=outcome.Run.RunId || !exitParty.Current(outcome.Account,snapshot.Get<LocalChannelState>()))
                throw new ProtocolException("Oculus exit selection lost its committed current clear and free card");
        }
        await Reply(71,outcome.Settlement!.PaidCardRevealed && outcome.Receipt?.PaidCardReward is {} paidAfterFree
            ? LocalDungeonSettlementPackets.PaidCard(true,PaidRewards(paidAfterFree))
            : LocalDungeonSettlementPackets.FreeCard(outcome.Settlement.PaidCardRevealed,LocalOperationHopeAdmission.CardMember(outcome.Run)));
        if(outcome.Receipt?.FreeCardReward is not null||outcome.Receipt?.OculusReward is {Ordinal:>0})
        {
            var freeAssets=outcome.Assets??throw new ProtocolException("Free-card reply omitted its committed assets");
            if(!LocalDungeonSettlementRules.HasFreeCardClaim(freeAssets,outcome.Run,outcome.Receipt))
                throw new ProtocolException("Free-card reply has no committed entitlement");
            var freeIds=freeAssets.Receipts[LocalDungeonSettlementRules.FreeCardKey(outcome.Run)].Grants.Select(row=>row.InstanceId).ToHashSet();
            var freeUpdates=LocalItemRules.All(freeAssets).Where(row=>row.Location==0&&freeIds.Contains(row.InstanceId))
                .Select(LocalAssetsModule.ItemView).ToArray();
            await Notice(14,LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)freeAssets.Gold),freeUpdates));
            if(outcome.Receipt.FreeCardReward?.Artifact is not null)
                await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,freeAssets));
            if(outcome.Receipt.SpecialReward is not null||outcome.Receipt.CompletionReward is not null||outcome.Receipt.OculusReward is not null
                ||outcome.Run.Definition?.OperationHope is not null)
                await Notice(13,LocalAssetsModule.BagPacket(freeAssets));
            if(outcome.HopeMissionClaimed&&LocalOperationHopeMission.Select(outcome.Run) is >0 and var mission)
                await Reply(34,LocalQuestsPackets.Completed(mission,0));
            if(outcome.Receipt.SpecialReward is {} special)
                await context.RecordResultAsync("LocalDungeonSpecialRewardClaim",
                    $"Dungeon={LocalDungeonSpecialRewardRules.Dungeon(special)}; Day={special.Day}; Used={LocalDungeonSpecialRewardRules.Used(freeAssets,special.Day,LocalDungeonSpecialRewardRules.Dungeon(special))}; Limit={special.Limit}; Items={special.Items.Length}; UI=NOT_OBSERVED");
        }
        await LocalBlackPurgatoryDailyModule.ProjectAsync(outcome,context,sequence,token);
        // Native N1771 state5/subtype1 opens Oculus UI275, whose own input
        // sends C72; subtype2 is the distinct failure presentation. Publish
        // after the actual card/asset reply, including a legitimately empty card.
        // This changes presentation only: the owner's party stays Cleared.
        if(exitParty is {Coins:{} coins})
            await Notice(1771,LocalOculusPackets.State(5,1,exitParty.PrayerProgress,coins.Total,coins.Used,outcome.Run.ClearElapsedMilliseconds));
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
        ValueTask Reply(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body),token);
        static LocalDungeonCardRewardView[] PaidRewards(LocalDungeonPaidCardRewardPlan reward)
            =>(reward.Gold==0?Enumerable.Empty<LocalDungeonCardRewardView>():[new LocalDungeonCardRewardView(0,reward.Gold)])
                .Concat(reward.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count)))
                .Concat(reward.Artifact is {} paidArtifact?[new LocalDungeonCardRewardView(paidArtifact.Template.TemplateId,1)]:[]).ToArray();
    }
    internal static ValueTask<RouteResult> ProjectAsync(WirePacket packet,SessionCommand command,LocalDungeonSettlementOutcome outcome,RouteContext context,CancellationToken token)
        =>Handler.ProjectAsync(packet,command,outcome,context,token);
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
                SessionCommand command;
                switch(packet.Opcode)
                {
                    case 117:var boss=LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body);command=new LocalDungeonBossConfirmationCommand(boss.Actor,boss.ReportedOwnerKey,boss.CompleteBody){Sequence=packet.Sequence};break;
                    case 46:var play=LocalDungeonSettlementPackets.ReadPlayResult(packet.Body);command=new LocalDungeonPlayResultCommand(play.RankPoint,play.CompleteBody){Sequence=packet.Sequence};break;
                    case 1645:LocalOculusPackets.ReadMovieCompleted(packet.Body);command=new LocalOculusMovieCompletedCommand();break;
                    case 69:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);command=new LocalDungeonCardScrollCommand();break;
                    case 70:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);command=new LocalDungeonCardLayoutCommand();break;
                    case 1426:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);command=new LocalDungeonCardSkipCommand();break;
                    case 71:var card=LocalDungeonSettlementPackets.ReadCard(packet.Body);command=card.Paid
                        ? new LocalDungeonPaidCardCommand(card.Member,card.CompleteBody)
                        : new LocalDungeonFreeCardCommand(card.Member,card.Automatic,card.CompleteBody);break;
                    case 72:var exit=LocalDungeonSettlementPackets.ReadExit(packet.Body);command=new LocalDungeonSettlementExitCommand(exit.Action,exit.Option,exit.CompleteBody);break;
                    default:throw new ProtocolException("Unexpected settlement request");
                }
                var response=await context.Session.SubmitAsync(command,token);
                if(command is LocalOculusMovieCompletedCommand)
                {
                    var movie=response.Outcome as LocalDungeonSettlementOutcome
                        ??throw new ProtocolException("Unexpected Oculus movie owner result");
                    if(movie.Result==LocalDungeonSettlementStatus.MovieCompleted)
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,31,packet.Sequence,
                            LocalDungeonSettlementPackets.Entry()),token);
                    return new("LocalOculusMovie"+movie.Result,movie.Reason);
                }
                if(response.Outcome is LocalOculusOutcome oculus&&command is LocalDungeonSettlementExitCommand retreat)
                {
                    await LocalOculusModule.SendRetreatAsync(oculus,context,packet.Sequence,retreat.Option,token);
                    return new("LocalOculus"+oculus.Result,oculus.Reason);
                }
                var outcome=response.Outcome as LocalDungeonSettlementOutcome??throw new ProtocolException("Settlement owner returned an unexpected result");
                return await ProjectAsync(packet,command,outcome,context,token);
        }
        public static async ValueTask<RouteResult> ProjectAsync(WirePacket packet,SessionCommand command,LocalDungeonSettlementOutcome outcome,RouteContext context,CancellationToken token)
        {
                if(packet.Opcode==1426)
                {
                    if(outcome.Result==LocalDungeonSettlementStatus.LeaseLost)throw new ProtocolException("Card-skip owner was retired");
                    if(outcome.Result==LocalDungeonSettlementStatus.CardSkipObserved)await Rechallenge();
                    return new("LocalDungeonCardSkip"+outcome.Result,outcome.Reason);
                }
                string confirmation=command is LocalDungeonBossConfirmationCommand report
                    ?$"; victim={report.Actor}; reportedOwner={report.ReportedOwnerKey}; clearDecision={(outcome.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay?"Committed":outcome.Result==LocalDungeonSettlementStatus.PendingConfirmation?"Pending":outcome.Result==LocalDungeonSettlementStatus.ObjectConfirmed?"None":"Rejected")}" : "";
                await context.RecordResultAsync("LocalDungeonSettlement"+outcome.Result,$"run={outcome.Run.RunId}; reason={outcome.Reason}; freeGold={outcome.Receipt?.FreeCardReward?.Gold ?? 0}; paidCost={outcome.Receipt?.PaidCardReward?.Cost ?? 0}; paidGold={outcome.Receipt?.PaidCardReward?.Gold ?? 0}; paidItems={outcome.Receipt?.PaidCardReward?.Items.Length ?? 0}; paidUnavailable={outcome.Receipt?.PaidCardReward?.UnavailableReason}{confirmation}; UI=NOT_OBSERVED");
                if(packet.Opcode==117)
                {
                    await ProjectConfirmationAsync(outcome,context,packet.Sequence,token);
                    return new("LocalDungeonSettlement"+outcome.Result,outcome.Reason);
                }
                if(packet.Opcode==71 && outcome.Result is LocalDungeonSettlementStatus.Rejected or LocalDungeonSettlementStatus.PersistenceFailure)
                {
                    // Native status0/error0 is a failure; its reader still
                    // consumes eight groups. Never reveal an unpaid card.
                    await Reply(71,LocalDungeonSettlementPackets.PaidCardRejected(outcome.Settlement?.EmptyCardRevealed==true));
                    return new("LocalDungeonSettlement"+outcome.Result,outcome.Reason);
                }
                // A native result window may queue action2 after action1 has
                // committed its exit. Refuse the stale preview without closing
                // the connection and cancelling the following real C15/C16.
                if(packet.Opcode==72&&(command is LocalDungeonSettlementExitCommand {Action:2}
                        ||outcome.Run.Definition?.Tournament is not null||outcome.Settlement?.TournamentExit==true
                        ||outcome.Run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide||outcome.Run.WeiyangEntry is not null||outcome.Settlement?.WeiyangExit==true)
                    &&outcome.Result is LocalDungeonSettlementStatus.Rejected or LocalDungeonSettlementStatus.PersistenceFailure)
                {
                    await Reply(72,[0,4,0,0]);
                    return new("LocalDungeonSettlement"+outcome.Result,outcome.Reason);
                }
                if(outcome.Result is LocalDungeonSettlementStatus.Rejected or LocalDungeonSettlementStatus.LeaseLost or LocalDungeonSettlementStatus.PersistenceFailure)
                    throw new ProtocolException(outcome.Reason??"Settlement rejected without a confirmed failure packet");
                if(outcome.Result==LocalDungeonSettlementStatus.RetiredWindow)
                    return new("LocalDungeonSettlementRetiredWindow",outcome.Reason);
                var character=outcome.Account.Selected??throw new ProtocolException("Settlement has no selected character");
                var profile=character.Gameplay.Progression;
                ushort remainingFatigue=outcome.MenuFatigue??profile.Fatigue;
                switch(outcome.Result)
                {
                    case LocalDungeonSettlementStatus.WeiyangCompleted:
                        await ProjectWeiyangResultAsync(outcome,context,packet.Sequence,token);break;
                    case LocalDungeonSettlementStatus.NoResult:
                        if(outcome.Apply&&(outcome.Run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide||outcome.Run.WeiyangEntry is not null))
                        {
                            await Notice(34,LocalDungeonSettlementPackets.PlayResult(character.Id,outcome.Run.ClearElapsedMilliseconds,outcome.NoResultRankPoint));
                            await Notice(37,LocalEntryModule.CharacterState(character));
                            await LocalSkillsModule.PublishCombinationsAsync(context,packet.Sequence,character,context.SkillCatalog,token);
                            await Notice(35,LocalDungeonSettlementPackets.ClearResultWithoutCards());
                            await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
                            await Rechallenge();
                        }
                        break;
                    case LocalDungeonSettlementStatus.Completed:
                    case LocalDungeonSettlementStatus.ResultReplay:
                        if(outcome.Assets is {} rentalAssets&&outcome.Receipt?.RentalPointsAward>0)
                            await Notice(976,LocalWeaponRentalModule.State(rentalAssets));
                        // A late replay must not reset an already revealed card window.
                        if(outcome.Result==LocalDungeonSettlementStatus.ResultReplay
                            && (outcome.Settlement?.EmptyCardRevealed==true || outcome.Settlement?.PaidCardRevealed==true))break;
                        var receipt=outcome.Receipt??throw new ProtocolException("Settlement has no committed result");
                        await Notice(34,LocalDungeonSettlementPackets.PlayResult(character.Id,receipt.ElapsedMilliseconds,receipt.RankPoint));
                        await Notice(37,LocalEntryModule.CharacterState(character));
                        await LocalSkillsModule.PublishCombinationsAsync(context,packet.Sequence,character,context.SkillCatalog,token);
                        if(outcome.Run.Definition?.Abaddon==true)
                        {
                            await Notice(35,LocalDungeonSettlementPackets.ClearResultWithoutCards());
                            await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
                            if(outcome.Result==LocalDungeonSettlementStatus.Completed&&receipt.AbaddonTimes is {} times)
                                await Notice(1724,LocalAbaddonMechanicsPackets.Result(times.Best,times.Elapsed));
                            if(outcome.Result==LocalDungeonSettlementStatus.Completed&&receipt.AbaddonMail is {} mail)
                                await LocalAbaddonModule.ProjectMailAsync(outcome.Account,mail.MailId,context,packet.Sequence,token);
                            break;
                        }
                        if(outcome.Run.Definition?.DisableClearReward==true||outcome.Run.Definition?.UsesOrdinaryRewards==false)
                        {
                            await Notice(35,LocalDungeonSettlementPackets.ClearResultWithoutCards());
                            await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
                            break;
                        }
                        var totals=receipt.MonsterExperienceTotals;
                        var clearItems=(receipt.OculusReward?.Reward is {} oculusReward
                                ? oculusReward.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count))
                                : receipt.SpecialReward?.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count))
                                    ??Enumerable.Empty<LocalDungeonCardRewardView>())
                            .Concat(receipt.CompletionReward?.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count))
                                ??Enumerable.Empty<LocalDungeonCardRewardView>())
                            .ToArray();
                        var freeItems=receipt.FreeCardReward?.Items.IsDefaultOrEmpty==false
                            ?receipt.FreeCardReward.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count))
                            :Enumerable.Empty<LocalDungeonCardRewardView>();
                        if(receipt.FreeCardReward?.Artifact is {} artifact)
                            freeItems=freeItems.Append(new(artifact.Template.TemplateId,1));
                        await Notice(35,LocalDungeonSettlementPackets.ClearReward(totals[0],totals[1],totals[2],totals[3],receipt.FreeCardReward?.Gold ?? 0,receipt.PaidCardReward?.Cost ?? 0,
                            freeItems.Concat(clearItems).ToArray(),receipt.ClearExperienceAward,receipt.RankExperienceAward,
                            receipt.NamedExperience?.Select(row=>new LocalDungeonNamedExperienceView(row.Code,row.Experience)).ToArray(),
                            LocalOperationHopeAdmission.CardMember(outcome.Run)));
                        if(receipt.PaidCardReward is {Surprise:true}&&outcome.Settlement?.PaidCardRevealed!=true)
                            await Notice(LocalDungeonSettlementPackets.SurpriseCardNotification,LocalDungeonSettlementPackets.SurpriseCard());
                        if(receipt.GuildReward is not null&&outcome.Assets is {} guildAssets)await Notice(13,LocalAssetsModule.BagPacket(guildAssets));
                        await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));break;
                    case LocalDungeonSettlementStatus.Scroll:await Reply(69,LocalDungeonSettlementPackets.Scroll());break;
                    case LocalDungeonSettlementStatus.Layout:
                        await Reply(70,LocalDungeonSettlementPackets.CardLayout(remainingFatigue,LocalOperationHopeAdmission.CardMember(outcome.Run)));
                        // ACK70 performs its own material-only check. Repair the
                        // buttons afterwards using the owner's current pass policy.
                        await Rechallenge();break;
                    case LocalDungeonSettlementStatus.FreeCard:
                        await ProjectFreeCardAsync(outcome,context,packet.Sequence,token);break;
                    case LocalDungeonSettlementStatus.EmptyPaidCard:
                        await Reply(71,LocalDungeonSettlementPackets.EmptyPaidCard(outcome.Settlement!.EmptyCardRevealed,LocalOperationHopeAdmission.CardMember(outcome.Run)));break;
                    case LocalDungeonSettlementStatus.PaidCard:
                        var paidReward=outcome.Receipt?.PaidCardReward??throw new ProtocolException("Paid-card reply omitted its frozen plan");
                        var paidAssets=outcome.Assets??throw new ProtocolException("Paid-card reply omitted its committed assets");
                        if(!LocalDungeonSettlementRules.HasPaidCardClaim(paidAssets,outcome.Run,outcome.Receipt))
                            throw new ProtocolException("Paid-card reply has no committed entitlement");
                        await Reply(71,LocalDungeonSettlementPackets.PaidCard(outcome.Settlement!.EmptyCardRevealed,PaidRewards(paidReward)));
                        if(paidReward.Cost!=0 || paidReward.Gold!=0 || !paidReward.Items.IsEmpty)
                        {
                            // Replays project the current bag, even after the
                            // original reward was moved/sold; no asset increment.
                            var grantIds=paidAssets.Receipts[LocalDungeonSettlementRules.PaidCardKey(outcome.Run)].Grants.Select(g=>g.InstanceId).ToHashSet();
                            var updates=LocalItemRules.All(paidAssets).Where(item=>item.Location==0&&grantIds.Contains(item.InstanceId))
                                .Select(LocalAssetsModule.ItemView).ToArray();
                            await Notice(14,LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)paidAssets.Gold),updates));
                            if(paidReward.Artifact is not null)
                                await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,paidAssets));
                            await Notice(13,LocalAssetsModule.BagPacket(paidAssets));
                        }
                        break;
                    case LocalDungeonSettlementStatus.ChoicePreview:
                        await Reply(72,LocalDungeonSettlementPackets.Exit(2,((LocalDungeonSettlementExitCommand)command).Option));break;
                    case LocalDungeonSettlementStatus.ExitConfirmed:
                        // The inner choice already acknowledged and tore down the
                        // scene. Do not overwrite it with the outer option3.
                        break;
                    case LocalDungeonSettlementStatus.Exited:
                    case LocalDungeonSettlementStatus.ExitReplay:
                        var option=((LocalDungeonSettlementExitCommand)command).Option;
                        if(option==0)await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character,remainingFatigue)));
                        await Reply(72,LocalDungeonSettlementPackets.Exit(1,option));
                        // Retry/select-next also need native scene teardown. ACK72 only
                        // commits the window choice; NOTI23/24 wakes the scene
                        // consumer that sends the following real C15/C16.
                        // Its recovery barrier remains cleared by Game so that
                        // this branch does not wait for a town-position C35.
                        await LocalRevivalModule.SendAsync(outcome.Return??throw new ProtocolException("Settlement exit has no town return result"),context,packet.Sequence,72,token);
                        break;
                }
                return new("LocalDungeonSettlement"+outcome.Result);
                ValueTask Rechallenge()=>outcome.Rechallenge is {} status
                    ?Notice(LocalDungeonSettlementPackets.RechallengeNotification,LocalDungeonSettlementPackets.Rechallenge(
                        status==LocalDungeonRechallengeStatus.Allowed,status==LocalDungeonRechallengeStatus.FatigueUnavailable))
                    :ValueTask.CompletedTask;
                ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
                ValueTask Reply(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
                static LocalDungeonCardRewardView[] PaidRewards(LocalDungeonPaidCardRewardPlan reward)
                    =>(reward.Gold==0?Enumerable.Empty<LocalDungeonCardRewardView>():[new LocalDungeonCardRewardView(0,reward.Gold)])
                        .Concat(reward.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count)))
                .Concat(reward.Artifact is {} paidArtifact?[new LocalDungeonCardRewardView(paidArtifact.Template.TemplateId,1)]:[]).ToArray();
        }
    }
    internal static async ValueTask ProjectWeiyangResultAsync(LocalDungeonSettlementOutcome outcome,RouteContext context,
        ushort sequence,CancellationToken token)
    {
        if(!outcome.Apply)return;
        if(outcome.Result!=LocalDungeonSettlementStatus.WeiyangCompleted||outcome.Run.WeiyangEntry is null)
            throw new ProtocolException("Deferred result has no committed Weiyang clear");
        var character=outcome.Account.Selected!;
        await Notice(34,LocalDungeonSettlementPackets.PlayResult(character.Id,outcome.Run.ClearElapsedMilliseconds,outcome.NoResultRankPoint));
        await Notice(37,LocalEntryModule.CharacterState(character));
        await Notice(35,LocalDungeonSettlementPackets.ClearResultWithoutCards());
        await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
}
