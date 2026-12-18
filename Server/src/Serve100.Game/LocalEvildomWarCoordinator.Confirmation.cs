using System.Buffers.Binary;

namespace Serve100.Game;

public sealed partial class LocalEvildomWarCoordinator
{
    private async Task<LocalEvildomWarResult> ConfirmObjectAsync(LocalPartyIdentity sender,LocalDungeonBossConfirmationCommand command,
        LocalEvildomWarRuntime runtime,Participant[] participants,CancellationToken token)
    {
        var p=participants.Single(row=>row.Member.Identity==sender);var body=command.CompleteBody;
        if(body.IsDefault||body.Length!=39||BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan())!=command.ReportedOwnerKey
            ||BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[2..])!=command.Actor||BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan()[4..])!=0
            ||body[12]!=0||command.ReportedOwnerKey!=sender.Character||command.Actor is 0 or ushort.MaxValue)
            return Rejected(runtime.Roster,"Object confirmation differs from the actual member's complete native input");
        bool Includes(LocalDungeonState candidate)=>candidate.Phase==LocalDungeonPhase.Ready&&candidate.Scene is {} room
            &&candidate.InitializedRooms.Contains((room.X,room.Y))&&command.Actor>=LocalDungeonNavigation.ActorBase(candidate)
            &&command.Actor-LocalDungeonNavigation.ActorBase(candidate)<room.Monsters.Length;
        var run=Includes(p.Run)?p.Run:runtime.LastClearedRuns.GetValueOrDefault(sender.Session.Id);
        if(run is null||!run.Current(p.Account!)||run.EvildomWarProof?.ChallengeId!=runtime.ChallengeId||!Includes(run))
            return Rejected(runtime.Roster,"Object confirmation has no actual loaded or most recently cleared generated actor");
        var assets=await assetsStore.ReadAssetsAsync(p.Account!,p.Snapshot.Get<LocalAssetsSnapshot>(),token);
        try
        {
            if(run!=p.Run||run.DeadActors.Contains(command.Actor))
            {
                _=LocalDungeonCombatRules.ReadCommittedDeath(p.Account!,assets,run,run.Scene!,command.Actor);
                if(run!=p.Run&&!runtime.Progress!.Dungeons.Any(row=>row.Cleared&&row.ClearedScene==run.RunId))
                    throw new InvalidDataException("Object confirmation lost its actual committed clear route");
            }
        }
        catch(InvalidDataException error){return Rejected(runtime.Roster,error.Message);}
        // N115 flag0 confirms this object only. It does not enter the ordinary
        // result board or create a death, clear, reward or extra SQL write.
        return new(true,"ObjectConfirmed",null,runtime.Roster,[new(sender,new LocalEvildomWarConfirmationOutcome(command.Actor))],runtime);
    }
}
