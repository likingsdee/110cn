namespace Serve100.Game;

/// <summary>Resource-backed waiting rooms remain transient special-channel
/// positions; joining one never changes the saved ordinary return town.</summary>
public sealed class LocalRaidLobbyExecutor(ILocalEntryStore store,LocalPartyWorld world,ILocalTownRoutes towns,
    ILocalExileCatalog exile,ILocalBlackPurgatoryCatalog purgatory,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();var channel=context.Snapshot.Get<LocalChannelState>();
        if(account is null||channel?.SpecialChannelId is not (72 or 73)||channel.Kind!=LocalChannelKind.SpecialLobby
            ||command is not (LocalTownChangeCommand or LocalPositionCommand or LocalMotionCommand))
            return await inner.ExecuteAsync(command,context,token);
        bool transfer=command is LocalTownChangeCommand change&&(change.Area==2||change.PreviousArea==2);
        if(!transfer&&channel.Position?.Area!=2)return await inner.ExecuteAsync(command,context,token);
        if(context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
            return command is LocalTownChangeCommand?Result(LocalEntryStatus.InvalidPhase):await inner.ExecuteAsync(command,context,token);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        await store.ValidateLocalCharacterAsync(account,token);token.ThrowIfCancellationRequested();
        if(!LocalBlackExileLobbyRules.Qualified(account,channel)||channel.Position is not {} origin)return Result(LocalEntryStatus.InvalidPhase);
        var roster=(world.Owner.Snapshot.Get<LocalPartyWorldState>()??LocalPartyWorldState.Empty).Parties.Values
            .SingleOrDefault(party=>party.Members.Any(member=>member.Identity.Session.Id==context.SessionId&&member.Identity.IsCurrent(false)));
        if(command is LocalTownChangeCommand request)
        {
            if(roster is not null&&!roster.Settings.Allows(roster.Members.Single(member=>member.Identity.Session.Id==context.SessionId).Identity))
                return Result(LocalEntryStatus.InvalidPhase);
            ushort modeId=roster?.Settings.SemiRaidMode??0;
            ushort town,recruitX,recruitY;byte waiting,recruit;
            if(channel.SpecialChannelId==72&&exile.Get(modeId) is {} mode)
            {town=mode.Rules.WaitingArea.Town;waiting=mode.Rules.WaitingArea.Area;recruit=mode.Rules.RecruitingArea.Area;
             recruitX=mode.Rules.RecruitingArea.X;recruitY=mode.Rules.RecruitingArea.Y;}
            else if(channel.SpecialChannelId==73&&purgatory.Get(modeId) is {} black)
            {town=black.Rules.WaitingArea.Town;waiting=black.Rules.WaitingArea.Area;recruit=black.Rules.RecruitingArea.Area;
             recruitX=black.Rules.RecruitingArea.X;recruitY=black.Rules.RecruitingArea.Y;}
            else return Result(LocalEntryStatus.InvalidPhase);
            var target=new LocalTownPoint(origin.Town,request.Area,request.X,request.Y,request.Direction);
            bool replay=channel.LastTransition is {} prior&&prior.CharacterId==account.Selected!.Id&&prior.To==target
                &&origin==target&&prior.From.Town==request.PreviousTown&&prior.From.Area==request.PreviousArea;
            // C13 removes membership before the native C36 returns to the public
            // recruiting area. Entering the private waiting area still needs a party.
            if(roster is null&&(request.PreviousArea!=waiting||request.Area!=recruit))return Result(LocalEntryStatus.InvalidPhase);
            var from=replay?channel.LastTransition!.From:origin;
            bool recruitingSpawn=roster is null&&target.X==recruitX&&target.Y==recruitY
                &&towns.AllowsPosition(account.Selected!,from)&&towns.AllowsPosition(account.Selected!,target);
            if(request.NativeNpc||request.TransitionKind!=0||request.TargetNpcId!=0||request.Town!=town||origin.Town!=town
                ||request.Area!=waiting&&request.Area!=recruit||request.PreviousTown!=town
                ||!replay&&request.PreviousArea!=origin.Area
                ||request.Direction>7||!recruitingSpawn&&!towns.AllowsTransition(account.Selected!,from,target))
                return Result(LocalEntryStatus.Invalid);
            return Result(LocalEntryStatus.SpecialLobbyAreaChanged,channel with {Position=target,PendingPlacement=false,
                LastTransition=replay?channel.LastTransition:new(account.Selected!.Id,origin,target,false)});
        }
        if(command is LocalMotionCommand motion&&!LocalTownRules.ValidMotion(motion))
            return Result(LocalEntryStatus.Invalid);
        ushort x=command is LocalPositionCommand position?position.X:((LocalMotionCommand)command).X;
        ushort y=command is LocalPositionCommand location?location.Y:((LocalMotionCommand)command).Y;
        if(command is LocalPositionCommand {GridDirection:5,X:0,Y:0}&&channel.PendingPlacement)
            return Result(LocalEntryStatus.SpecialLobbyArrival,channel with {PendingPlacement=false});
        var moved=origin with {X=x,Y=y};
        return towns.AllowsPosition(account.Selected!,moved)
            ?Result(LocalEntryStatus.SpecialLobbyMovement,channel with {Position=moved,PendingPlacement=false})
            :Result(LocalEntryStatus.Invalid);

        CommandEffect Result(LocalEntryStatus status,LocalChannelState? next=null)
            =>new("LocalEntry",new LocalEntryOutcome(status,account){Channel=next});
    }
}
