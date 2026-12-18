using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEvildomChallengeTests
{
    private static async Task SqlTransaction()
    {
        string pvf=Environment.GetEnvironmentVariable("S9A1_CN_CHALLENGE_PVF")??throw new InvalidOperationException("Set the explicit CN read-only candidate for the material expiry SQL case");
        using var resources=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(pvf)!,"Client100Profile.json"));
        var native=new LocalEvildomChallengeCatalog(resources);native.Prepare();
        var actualMaterial=native.Material;
        Check.Equal<long?>(1900101600,actualMaterial.ResourceExpiration);
        await using var db=await LocalEvildomWarAdmissionMySqlTests.Fixture.Create();
        await using var world=new LocalPartyWorld();var players=new List<Player>();
        try
        {
            foreach(var source in db.Plan())
            {
                var p=new Player(new GameSession(16,new Publisher()));players.Add(p);
                var account=source.Expected with {OwnerGuid=p.Session.Id};var assets=source.Before with {Owner=p.Session.Id};
                await db.Sql($"UPDATE local_entry_accounts SET owner='{p.Session.Id:N}' WHERE account='{account.Account}'");
                var character=account.Selected! with {Stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",100))};
                using(var seed=await db.Store.PrepareGameplayChangeAsync(account,assets,character,assets,db.Token))
                {seed.Commit();account=seed.ProposedAccount;assets=seed.ProposedAssets;}
                await p.Publish(account,assets,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(124,2,468,208,0))
                    {SpecialChannelId=66,SelectionGeneration=source.SelectionGeneration()});
            }
            var leader=players[0];Check.True((await world.SetAsync(leader.Identity,LocalPartyPreferences.Default with {EvildomChallenge=true})).Accepted);
            foreach(var p in players.Skip(1))
            {Check.True((await world.InviteAsync(leader.Identity,p.Identity,0)).Accepted);Check.True((await world.AnswerAsync(p.Identity,leader.Identity.Character,true)).Accepted);}
            var coordinator=new LocalEvildomChallengeCoordinator(world,db.Store,db.Store,(ILocalEvildomChallengeStore)db.Store,new Catalog(),new Quests(),_=>actualMaterial,peerReady:_=>true);
            async Task<LocalEvildomChallengeResult> Send(SessionCommand command,int member=0)
            {var result=await coordinator.ExecuteAsync(players[member].Identity,command,db.Token);Check.True(result.Accepted,result.Reason??"SQL CN operation rejected");return result;}
            await Send(new LocalDungeonSelectCommand(400000105));await Send(new LocalDungeonEnterCommand(400000105,true,0){Difficulty=2});
            Check.True(players.All(p=>p.Account.Selected!.Gameplay.Progression.Fatigue==100));
            await Send(new LocalDungeonLoadedCommand(),1);
            string alive=await db.Facts();
            await db.Sql($"CREATE TRIGGER fail_cn_life BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={players[1].Account.Selected!.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='CN life rollback'; END IF; END");
            var personalDeath=new LocalPlayerDeathCommand(10,20,players[1].Identity.Character);
            try
            {
                Check.True(!(await coordinator.ExecuteAsync(players[1].Identity,personalDeath,db.Token)).Accepted);
                Check.Equal(alive,await db.Facts());Check.Equal(100U,players[1].Account.Selected!.Gameplay.Progression.Hp);
            }
            finally{await db.Sql("DROP TRIGGER fail_cn_life");}
            await Send(personalDeath,1);Check.Equal(0U,players[1].Account.Selected!.Gameplay.Progression.Hp);
            await Send(new LocalDungeonLoadedCommand());await Send(Report(leader.Run.ActorFirst,leader.Account.Selected!.Id));
            await Send(new LocalDungeonMoveCommand(1,0));await Send(new LocalDungeonLoadedCommand());
            ushort boss=LocalDungeonNavigation.ActorBase(leader.Run);var report=Report(boss,leader.Account.Selected.Id);
            string before=await db.Facts();
            await db.Sql($"CREATE TRIGGER fail_cn_terminal BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={players[^1].Account.Selected!.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='CN terminal rollback'; END IF; END");
            try
            {
                var rejected=await coordinator.ExecuteAsync(leader.Identity,report,db.Token);Check.True(!rejected.Accepted);
                Check.Equal(before,await db.Facts());Check.True(players.All(p=>!p.Run.DungeonCleared&&!p.Run.DeadActors.Contains(boss)));
            }
            finally{await db.Sql("DROP TRIGGER fail_cn_terminal");}
            await Send(report);var cold=new MySqlStateStore(db.Lease);
            foreach(var p in players)
            {
                var actual=await cold.ReadSocialParticipantAsync(p.Account,db.Token);var assets=actual.Assets!;
                Check.True(LocalItemRules.SameAssets(p.Session.Snapshot.Get<LocalAssetsSnapshot>()!,assets));
                var acquired=LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==490014021);
                Check.Equal(3U,acquired.Count);
                Check.Equal<long?>(new DateTimeOffset(2030,3,19,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),acquired.Attributes.ExpiresAt);
                Check.Equal(actualMaterial.ResourceHash,acquired.Template.ResourceHash);Check.True(acquired.InstanceId!=Guid.Empty);
                var death=assets.Receipts[LocalEvildomChallengeCombatProof.DeathKey(p.Run.RunId,boss)];
                var material=assets.Receipts[LocalEvildomChallengeCombatProof.MaterialKey(p.Run.RunId)];
                Check.Equal(death.Revision,material.Revision);Check.True(death.Grants.IsEmpty);Check.Equal(3L,material.Grants.Sum(g=>(long)g.Granted));
                Check.Equal(0L,assets.Gold);Check.Equal(0L,(long)actual.Account.Selected!.Gameplay.Progression.Experience);
            }
            string committed=await db.Facts();await Send(report);Check.Equal(committed,await db.Facts());
            long coinsBeforeClose=players[1].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin;
            await db.Sql($"CREATE TRIGGER fail_cn_close BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={players[1].Account.Selected!.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='CN close rollback'; END IF; END");
            try
            {
                Check.True(!(await coordinator.CloseAsync(players[2].Session.Id,db.Token)).Accepted);Check.Equal(committed,await db.Facts());
                Check.True(players[1].Run.Death is not null&&players[1].Run.DungeonCleared);Check.Equal(0U,players[1].Account.Selected!.Gameplay.Progression.Hp);
            }
            finally{await db.Sql("DROP TRIGGER fail_cn_close");}
            Check.True((await coordinator.CloseAsync(players[2].Session.Id,db.Token)).Accepted);
            var restored=await cold.ReadSocialParticipantAsync(players[1].Account,db.Token);
            Check.Equal(100U,restored.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(100U,restored.Account.Selected.Gameplay.Progression.Mp);
            Check.Equal(coinsBeforeClose,restored.Assets!.Coin);Check.Equal(3L,LocalItemRules.All(restored.Assets).Where(i=>i.Template.TemplateId==490014021).Sum(i=>(long)i.Count));
            Check.Equal<long?>(1900101600,LocalItemRules.All(restored.Assets).Single(i=>i.Template.TemplateId==490014021).Attributes.ExpiresAt);
            Check.True(players.All(p=>p.Run.Phase==LocalDungeonPhase.Idle));
        }
        finally{foreach(var p in players)await p.Session.DisposeAsync();}
    }
    private static long SelectionGeneration(this LocalEvildomWarAdmissionMember source)=>source.Context.SelectionGeneration;
}
