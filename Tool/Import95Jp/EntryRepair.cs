using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private sealed class SlotTestCatalog : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>new(id,id!=2,1,0,[100],[],[],[],[],[1],[],0,"test");
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(1,1,0),new(2,1,102)];
    }
    private static void SkillSlotSelfTest()
    {
        var catalog=new SlotTestCatalog();
        ImmutableArray<LocalLearnedSkill> before=[new(1,4,ushort.MaxValue),new(2,3,ushort.MaxValue),new(3,2,ushort.MaxValue),new(4,1,14)];
        var after=AssignImportedSkillSlots(0,before,catalog);
        if(after[0].Slot!=0||after[1].Slot!=102||after[2].Slot!=15||after[3].Slot!=14
            ||!before.Zip(after).All(p=>p.First.Id==p.Second.Id&&p.First.Level==p.Second.Level)
            ||!AssignImportedSkillSlots(0,after,catalog).SequenceEqual(after))throw new Exception("Imported skill slot assignment failed");
        ValidateSkillProjection(LocalGameplayProfile.Empty with {Initialized=true,Skills=after});
        foreach(var bad in new[]{before.Add(new(1,1,12)),before.SetItem(0,new(1,0,ushort.MaxValue)),before.SetItem(0,new(1,1,14))})
        {
            try{AssignImportedSkillSlots(0,bad,catalog);throw new Exception("Invalid skill input accepted");}
            catch(InvalidDataException){}
        }
        Console.WriteLine("PASS imported skill slots, retained ranks/bindings, idempotency, wire projection and malformed input rejection");
    }
    // The 95JP trial intentionally does not copy legacy shortcut bindings. Every
    // learned skill still needs a unique native learned-list position, even when
    // unbound. Preserve valid target positions and the target's combo root slots.
    internal static ImmutableArray<LocalLearnedSkill> AssignImportedSkillSlots(byte job,
        ImmutableArray<LocalLearnedSkill> rows, ILocalSkillCatalog catalog)
    {
        if(rows.IsDefault||rows.Length>255||rows.Any(r=>r.Id==0||r.Level==0)||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Invalid imported skill identities or levels");
        var valid=rows.Where(r=>r.Slot!=ushort.MaxValue).ToArray();
        LocalSkillsRules.Validate(valid.ToImmutableArray());
        var used=valid.Select(r=>r.Slot).ToHashSet();
        var initial=catalog.Initial(job).ToDictionary(r=>r.Id,r=>r.Slot);
        var result=rows.ToDictionary(r=>r.Id);
        // Reserve all initial positions before assigning any other imported skill.
        foreach(var row in rows.Where(r=>r.Slot==ushort.MaxValue).OrderBy(r=>r.Id))
            if(initial.TryGetValue(row.Id,out ushort slot)&&used.Add(slot))result[row.Id]=row with {Slot=slot};
        foreach(var row in rows.OrderBy(r=>r.Id))
        {
            if(result[row.Id].Slot!=ushort.MaxValue)continue;
            var definition=catalog.Get(job,row.Id)??throw new InvalidDataException("Imported skill is absent from target job");
            int start=definition.Active?14:102;
            int slot=Enumerable.Range(start,255-start).FirstOrDefault(s=>!used.Contains((ushort)s),-1);
            if(slot<0)throw new InvalidDataException("Imported skill list has no free unbound position");
            used.Add((ushort)slot);result[row.Id]=row with {Slot=(ushort)slot};
        }
        var assigned=rows.Select(r=>result[r.Id]).ToImmutableArray();
        if(job==LocalSkillCombinations.Job)assigned=LocalSkillCombinations.RestoreRootSlots(assigned,catalog.ComboPreset(job));
        LocalSkillsRules.Validate(assigned);
        return assigned;
    }

    internal static void ValidateSkillProjection(LocalGameplayProfile profile)
    {
        LocalSkillWireRow[] Wire(ImmutableArray<LocalLearnedSkill> rows)
        {
            LocalSkillsRules.Validate(rows);
            return rows.Select(r=>new LocalSkillWireRow(r.Slot,r.Id,r.Level)).ToArray();
        }
        var a=LocalSkillStyles.Page(profile,0);var b=LocalSkillStyles.Page(profile,1);
        _=LocalSkillsPackets.Skills(a.Sp,a.Tp,Wire(a.Skills),b.Sp,b.Tp,Wire(b.Skills));
        if(profile.DuelSkills is {} duel)_=LocalSkillsPackets.Skills(duel.Sp,duel.Tp,Wire(duel.Skills));
    }

    internal sealed record SkillRepairRow(ushort Id,byte Job,long Revision,byte[] Before,byte[] After);
    internal sealed record SkillRepairPlan(Guid Operation,Guid DatabaseId,Guid ServerUuid,string Database,
        string PvfSha256,List<SkillRepairRow> Rows);

    private static void DurableJson(string path,object value)
    {
        using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        f.Write(JsonSerializer.SerializeToUtf8Bytes(value,Json));f.Flush(true);
    }

    private static async Task<int> EntryRepairCommand(string[] args)
    {
        if(args.Length<2)throw new ArgumentException("Entry repair requires a private database profile");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[1]))??throw new InvalidDataException("Missing profile");
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal))throw new InvalidDataException("Dedicated trial database required");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));var token=timeout.Token;
        if(args[0]=="backup-entry")
        {
            if(args.Length!=3||Directory.Exists(args[2]))throw new ArgumentException("backup-entry <profile> <new-audit-directory>");
            await using var db=await factory.OpenAsync(token,dedicated:true);
            await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(db,MySqlSchemaMigrations.LockName(factory),token);
            var state=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token);
            if(state?.DatabaseId!=profile.DatabaseId||state.Phase!=MySqlStoragePhase.Active)throw new InvalidDataException("Stopped active database identity differs");
            Directory.CreateDirectory(args[2]);string schemaBackup=Path.Combine(args[2],"before-schema.sql");await Backup(profile.Database,schemaBackup,token);
            DurableJson(Path.Combine(args[2],"schema-intent.json"),new {Operation=Guid.NewGuid(),profile.Database,profile.DatabaseId,profile.ServerUuid,
                State=state,TargetFormat=MySqlSchemaMigrations.FormatVersion,BackupSha256=Hash(File.ReadAllBytes(schemaBackup)),
                ToolSha256=Hash(File.ReadAllBytes(typeof(Program).Assembly.Location)),Reason="Allow Archer job 16 by exact published schema upgrade"});
            Console.WriteLine("PASS schema backup and intent under the official maintenance lock");return 0;
        }
        if(args[0]=="upgrade-entry-schema")
        {
            var upgraded=await MySqlSchemaMigrations.PrepareAsync(factory,CloudAccountSchema.Manifest.Split(','),token,
                profile.DatabaseId,activeCloudOnly:true);
            Console.WriteLine(JsonSerializer.Serialize(new {upgraded.DatabaseId,Format=MySqlSchemaMigrations.FormatVersion}));return 0;
        }
        if(args[0]=="plan-skill-repair")
        {
            if(args.Length!=5||File.Exists(args[4]))throw new ArgumentException("plan-skill-repair <profile> <pvf> <client-profile> <new-plan.json>");
            using var resources=new PvfResourceProvider(args[2],args[3],stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
            var rows=new List<SkillRepairRow>();
            await using var db=await factory.OpenAsync(token);
            var state=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token);
            if(state?.DatabaseId!=profile.DatabaseId)throw new InvalidDataException("Database identity differs");
            using(var q=new MySqlCommand("SELECT id,job,revision,gameplay_json FROM local_entry_characters ORDER BY id",db))
            await using(var reader=await q.ExecuteReaderAsync(token))
                while(await reader.ReadAsync(token))rows.Add(new(reader.GetUInt16(0),reader.GetByte(1),reader.GetInt64(2),(byte[])reader[3],[]));
            var catalog=new LocalSkillCatalog(resources);catalog.Prepare(rows.Select(r=>r.Job).Distinct().ToArray());
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];var document=JsonNode.Parse(row.Before)!.AsObject();
                var gameplay=JsonSerializer.Deserialize<LocalGameplayProfile>(row.Before)!;
                var fixedRows=AssignImportedSkillSlots(row.Job,gameplay.Skills,catalog);
                if(!fixedRows.SequenceEqual(gameplay.Skills))
                {
                    var slots=fixedRows.ToDictionary(s=>s.Id,s=>s.Slot);
                    foreach(var node in document["Skills"]!.AsArray())node!["Slot"]=slots[node["Id"]!.GetValue<ushort>()];
                    row=row with {After=JsonSerializer.SerializeToUtf8Bytes(document)};
                }
                else row=row with {After=row.Before};
                ValidateSkillProjection(JsonSerializer.Deserialize<LocalGameplayProfile>(row.After)!);
                rows[i]=row;
            }
            var plan=new SkillRepairPlan(Guid.NewGuid(),profile.DatabaseId,profile.ServerUuid,profile.Database,
                Hash(File.ReadAllBytes(args[2])),rows);
            DurableJson(args[4],plan);
            Console.WriteLine(JsonSerializer.Serialize(new {Characters=rows.Count,Changed=rows.Count(r=>!r.Before.AsSpan().SequenceEqual(r.After)),PlanSha256=Hash(File.ReadAllBytes(args[4]))}));return 0;
        }
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
        if(args[0]=="probe-create")
        {
            // Rehearsal-only: never admit a test owner against the live trial schema.
            if(!profile.Database.EndsWith("_entry_rehearsal",StringComparison.Ordinal))throw new InvalidDataException("Creation probe is isolated-rehearsal only");
            var store=new MySqlStateStore(lease);Guid owner=Guid.NewGuid();
            try
            {
                LocalAccountSnapshot account;
                using(var login=await store.PrepareLoginAsync(owner,"cloud:12",token)){account=login.Proposed;login.Commit();}
                using(var roster=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,token)){account=roster.Proposed;roster.Commit();}
                var source=account.Characters[0];var template=new LocalCharacterTemplate(16,source.Stats,source.StoredResourceHash);
                using(var create=await store.PrepareCreateAsync(account,"弓手回归验证",template,1,token)){account=create.Proposed;create.Commit();}
                var cold=await store.ReadLocalEntryAsync(owner,account.Epoch,token);
                if(cold.Characters.Count(c=>c.Name=="弓手回归验证"&&c.Job==16)!=1)throw new InvalidDataException("Archer creation readback failed");
                Console.WriteLine("PASS Archer creation committed and cold-read in isolated rehearsal");
            }
            finally{await store.ReleaseOwnerAsync(owner,token);}
            return 0;
        }
        if(args[0]!="apply-skill-repair"||args.Length!=5||Directory.Exists(args[4]))throw new ArgumentException("apply-skill-repair <profile> <plan.json> <reviewed-sha256> <new-audit-directory>");
        byte[] planBytes=File.ReadAllBytes(args[2]);if(Hash(planBytes)!=args[3])throw new InvalidDataException("Reviewed plan digest differs");
        var repair=JsonSerializer.Deserialize<SkillRepairPlan>(planBytes)??throw new InvalidDataException("Missing repair plan");
        if(repair.Database!=profile.Database||repair.DatabaseId!=profile.DatabaseId||repair.ServerUuid!=profile.ServerUuid||repair.Operation==Guid.Empty)
            throw new InvalidDataException("Repair target identity differs");
        foreach(var row in repair.Rows)
        {
            var before=JsonNode.Parse(row.Before)!.AsObject();var after=JsonNode.Parse(row.After)!.AsObject();
            var a=JsonSerializer.Deserialize<LocalGameplayProfile>(row.Before)!;var b=JsonSerializer.Deserialize<LocalGameplayProfile>(row.After)!;
            ValidateSkillProjection(b);
            if(a.Skills.Length!=b.Skills.Length||!a.Skills.Zip(b.Skills).All(pair=>pair.First.Id==pair.Second.Id&&pair.First.Level==pair.Second.Level))
                throw new InvalidDataException("Repair cannot change skill identity, level or order");
            // Ignore only Slot when checking complete JSON. Unknown gameplay fields survive.
            foreach(var node in before["Skills"]!.AsArray())node!["Slot"]=0;
            foreach(var node in after["Skills"]!.AsArray())node!["Slot"]=0;
            if(!JsonNode.DeepEquals(before,after))throw new InvalidDataException("Repair contains unrelated gameplay changes");
        }
        Directory.CreateDirectory(args[4]);
        await using var read=await factory.OpenAsync(token);
        await VerifyRepairRows(read,null,repair,false,token);
        string backup=Path.Combine(args[4],"before.sql");await Backup(profile.Database,backup,token);
        var intent=new {repair.Operation,repair.Database,repair.DatabaseId,repair.ServerUuid,lease.Generation,
            PlanSha256=Hash(planBytes),BackupSha256=Hash(File.ReadAllBytes(backup)),ToolSha256=Hash(File.ReadAllBytes(typeof(Program).Assembly.Location)),Plan=repair};
        DurableJson(Path.Combine(args[4],"intent.json"),intent);
        using(var write=await lease.BeginWriteAsync(token,operation:"Repair95JpSkillSlots"))
        {
            await VerifyRepairRows(write.Connection,write.Transaction,repair,false,token);
            foreach(var row in repair.Rows.Where(r=>!r.Before.AsSpan().SequenceEqual(r.After)))
            {
                using var q=new MySqlCommand("UPDATE local_entry_characters SET gameplay_json=@after,revision=revision+1 WHERE id=@id AND job=@job AND revision=@revision AND gameplay_json=@before",write.Connection,write.Transaction);
                q.Parameters.AddWithValue("@after",row.After);q.Parameters.AddWithValue("@id",row.Id);q.Parameters.AddWithValue("@job",row.Job);
                q.Parameters.AddWithValue("@revision",row.Revision);q.Parameters.AddWithValue("@before",row.Before);
                if(await q.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Repair revision fence failed");
            }
            await AddFoundation(write.Connection,write.Transaction,"95jp-skill-repair:"+repair.Operation,J(intent),token);
            write.Commit();
        }
        await VerifyRepairRows(read,null,repair,true,token);
        using(var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",read))
        {
            q.Parameters.AddWithValue("@key",Bytes("95jp-skill-repair:"+repair.Operation));
            if(await q.ExecuteScalarAsync(token) is not byte[] receipt||!receipt.AsSpan().SequenceEqual(J(intent)))throw new InvalidDataException("Committed repair receipt differs");
        }
        var result=new {repair.Operation,Committed=true,CharactersChecked=repair.Rows.Count,Changed=repair.Rows.Count(r=>!r.Before.AsSpan().SequenceEqual(r.After)),ReadbackPassed=true};
        DurableJson(Path.Combine(args[4],"result.json"),result);Console.WriteLine(JsonSerializer.Serialize(result));return 0;
    }

    private static async Task VerifyRepairRows(MySqlConnection db,MySqlTransaction? tx,SkillRepairPlan plan,bool committed,CancellationToken token)
    {
        using var q=new MySqlCommand("SELECT id,job,revision,gameplay_json FROM local_entry_characters ORDER BY id",db,tx);
        await using var reader=await q.ExecuteReaderAsync(token);int count=0;
        foreach(var row in plan.Rows)
        {
            bool changed=!row.Before.AsSpan().SequenceEqual(row.After);
            if(!await reader.ReadAsync(token)||reader.GetUInt16(0)!=row.Id||reader.GetByte(1)!=row.Job
                ||reader.GetInt64(2)!=row.Revision+(committed&&changed?1:0)
                ||!((byte[])reader[3]).AsSpan().SequenceEqual(committed?row.After:row.Before))
                throw new InvalidDataException("Repair snapshot differs at character "+row.Id);
            count++;
        }
        if(await reader.ReadAsync(token)||count==0)throw new InvalidDataException("Repair character count differs");
    }
}
