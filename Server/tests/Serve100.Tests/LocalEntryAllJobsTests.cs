using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("All sixteen jobs and supported creation branches actual PVF create TCP initialize save and reconnect",AllJobsCreate);}

    private static async Task AllJobsCreate()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var basis=new LocalCharacterTemplates(resources);Check.Equal(16,basis.Prepare());
        byte[] jobs=Enumerable.Range(0,16).Select(i=>(byte)i).ToArray();
        var skills=new LocalSkillCatalog(resources);skills.Prepare(jobs);
        var progression=new LocalProgressionCatalog(resources);progression.Prepare(jobs);
        var templates=new LocalGameplayCharacterTemplates(basis,skills,progression,()=>DateTimeOffset.FromUnixTimeSeconds(1800000000));
        Check.True(skills.SupportsBranch(4,4),"Observed Avenger creation must be available");
        foreach(byte job in jobs)
        foreach(byte grow in Enumerable.Range(0,6).Select(i=>(byte)i))
        {
            if(grow!=0 && !skills.SupportsBranch(job,grow))
            {
                Check.True(templates.Get(job,grow) is null,$"job{job} rejects absent branch{grow}");
                await using var rejected=await Fixture.Create(templates:templates);using var client=await Open(rejected);
                await List(client);
                await Send(client,5,CreateBody("ABSENT",job,[0,0,0,0,0,0,255,0,grow,0,0,0]),2);
                Check.Bytes([0,18],(await ReadExpected(client,1,5,2)).Body);
                Check.Equal(0L,Scalar(rejected.Database,"SELECT count(*) FROM local_entry_characters"));continue;
            }
            var expected=templates.Get(job,grow)!;Check.True(expected.Gameplay.Initialized,$"job{job} branch{grow} initialization");
            Check.Equal(grow,expected.Gameplay.Progression.GrowType);
            foreach(var grant in skills.AdvancementGrants(job,1,grow))
                Check.True(expected.Gameplay.Skills.Any(s=>s.Id==grant.Id && s.Level>=grant.Level));
            await using var f=await Fixture.Create(templates:templates);
            string name=$"JOB{job:D2}G{grow}";
            byte[] options=[0,0,0,0,0,0,255,0,grow,0,0,0];
            using(var socket=await Open(f))
            {
                await List(socket);
                if(job==4 && grow==4)
                {
                    var before=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
                    Sql(f.Database,"CREATE TRIGGER fail_branch BEFORE INSERT ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='branch create failure'");
                    await Send(socket,5,CreateBody(name,job,options),2);
                    Check.Bytes([0,2],(await ReadExpected(socket,1,5,2)).Body);
                    Check.Equal(before,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>());
                    Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
                    Sql(f.Database,"DROP TRIGGER fail_branch;");
                }
                // Synthetic identities exercise the shared standard-create policy,
                // not independently captured native requests for all sixteen jobs.
                await Send(socket,5,CreateBody(name,job,options),2);
                Check.Equal((byte)1,(await ReadExpected(socket,1,5,2)).Body[0]);
                var roster=await ReadExpected(socket,0,2,2);AssertRoster(roster,1,name);
                Check.Equal(grow,roster.Body[24+ActorText().GetByteCount(name)]);
                Check.Equal((long)job,Scalar(f.Database,"SELECT job FROM local_entry_characters"));
                Check.Equal((long)grow,Scalar(f.Database,"SELECT JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.Progression.GrowType') FROM local_entry_characters"));
                await Send(socket,5,CreateBody(name,job,options),3);
                Check.Bytes([0,18],(await ReadExpected(socket,1,5,3)).Body);
                Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM local_entry_characters"));
            }
            using var reconnect=await Open(f);AssertRoster(await List(reconnect),1,name);
            await Send(reconnect,4,[0,0],2);Check.Equal((byte)1,(await ReadExpected(reconnect,1,4,2)).Body[0]);
            await ReadExpected(reconnect,0,1378,2);
            var selected=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.Equal(job,selected.Job);Check.Equal(expected.SourceHash,selected.StoredResourceHash);
            foreach(var stat in expected.Stats.Values)Check.Equal(stat.Value,selected.Stats.Values[stat.Key]);
            Check.Equal(JsonSerializer.Serialize(expected.Gameplay),JsonSerializer.Serialize(selected.Gameplay));
            await Send(reconnect,120,[],3);Check.Bytes([0,0],(await ReadExpected(reconnect,1,120,3)).Body);
            await ReadExpected(reconnect,0,376,3);
            var actorBody=(await ReadExpected(reconnect,0,2,3)).Body;
            var actor=WalkActor(actorBody,0);Check.Equal(grow,actorBody[83+actor.NameBytes]);
            Check.Equal(job,actor.Job);Check.Equal(name,actor.Name);Check.Equal((byte)1,actor.Level);
            var stats=WalkActor((await ReadExpected(reconnect,0,2,3)).Body,1);
            Check.True(BinaryPrimitives.ReadUInt32LittleEndian(stats.Stats)>0);
            Check.True(BinaryPrimitives.ReadUInt32LittleEndian(stats.Stats.AsSpan(4))>0);
            foreach(ushort opcode in new ushort[]{124,9,120,22,23,53,24})await ReadExpected(reconnect,0,opcode,3);
            await Send(reconnect,120,[],4);Check.Bytes([0,0],(await ReadExpected(reconnect,1,120,4)).Body);
            var ready=WalkActor((await ReadExpected(reconnect,0,2,4)).Body,1);
            Check.Equal(actor.Id,ready.Id);Check.Equal(stats.Experience,ready.Experience);Check.Bytes(stats.Stats,ready.Stats);
            Check.Equal(LocalEntryPhase.TownReady,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        }
    }
}
