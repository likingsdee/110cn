using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private const string PointPolicy="95jp-target110-points/v1";
    internal sealed record PointRow(ushort Id,byte Job,byte Level,long Revision,byte[] Before,byte[] After);
    internal sealed record PointSnapshot(Guid DatabaseId,Guid ServerUuid,string Database,List<PointRow> Rows);
    internal sealed record PointPlan(string Policy,Guid Operation,string SourceSha256,string OriginalPlanSha256,string PvfSha256,
        ushort[] ImportedIds,PointSnapshot Snapshot);

    private static LocalGameplayProfile RebaseImportedPoints(byte job,byte level,LocalGameplayProfile profile,
        ILocalSkillCatalog skills,ILocalProgressionCatalog progression,ILocalQuestCatalog quests)
    {
        int totalSp=Enumerable.Range(1,level).Sum(l=>progression.SkillPointsAtLevel((byte)l));
        int totalTp=Enumerable.Range(1,level).Sum(l=>progression.TraitPointsAtLevel((byte)l));
        // Only completed quests represented by this target catalog earn TP. Never
        // infer bonuses from legacy balances or count the same quest twice.
        totalTp+=quests.All.Where(q=>profile.Quests.Cleared.GetValueOrDefault(q.Id)>0).Sum(q=>q.TpAward);
        var next=Page(profile);
        if(profile.SkillStyles is {} styles)next=next with {SkillStyles=styles with {Other=LocalSkillStyles.CapturePage(Page(LocalSkillStyles.Other(profile)))}};
        if(profile.DuelSkills is not null)next=next with {DuelSkills=LocalSkillBuilds.Capture(Page(LocalSkillBuilds.ForDuel(profile)))};
        ValidateSkillProjection(next);return next;

        LocalGameplayProfile Page(LocalGameplayProfile p)
        {
            var cost=ImportedSkillCost(job,level,p,skills);
            if(cost.Issues.Count>0)throw new InvalidDataException("Unaccounted imported skill ranks: "+string.Join(',',cost.Issues));
            if(cost.Sp>totalSp)throw new InvalidDataException("SP ranks exceed target-earned budget; manual allocation required");
            if(cost.Tp>totalTp)
            {
                // Explicit migration policy: reset only an over-budget TP page.
                // SP ranks, slots, ordinary shortcuts and the other pages survive.
                var initial=skills.Initial(job).ToDictionary(s=>s.Id,s=>s.Level);
                var grants=skills.AdvancementGrants(job,level,p.Progression.GrowType).ToDictionary(s=>s.Id,s=>s.Level);
                var rows=p.Skills.Select(s=>skills.Get(job,s.Id) is {UsesTp:true} d?s with {
                    Level=(byte)Math.Min(s.Level,Math.Max(d.FreeLevel,Math.Max(initial.GetValueOrDefault(s.Id),grants.GetValueOrDefault(s.Id))))}:s)
                    .Where(s=>s.Level>0).ToImmutableArray();
                var retained=rows.Select(s=>s.Id).ToHashSet();
                if(p.ComboChains?.Any(c=>!retained.Contains(c.RootSkillId)||c.ChildSkillIds.Any(id=>!retained.Contains(id)))==true)
                    throw new InvalidDataException("TP reset would alter a saved combo; explicit mapping required");
                p=p with {Skills=rows,SkillCommands=p.SkillCommands?.Where(kv=>retained.Contains(kv.Key)).ToImmutableDictionary()};
                cost=ImportedSkillCost(job,level,p,skills);
            }
            return p with {Progression=p.Progression with {Sp=checked((ushort)(totalSp-cost.Sp)),Tp=checked((ushort)(totalTp-cost.Tp))}};
        }
    }

    private static byte[] RebasePointJson(PointRow row,ILocalSkillCatalog skills,ILocalProgressionCatalog progression,ILocalQuestCatalog quests)
    {
        var before=JsonSerializer.Deserialize<LocalGameplayProfile>(row.Before)!;
        var after=RebaseImportedPoints(row.Job,row.Level,before,skills,progression,quests);
        var node=JsonNode.Parse(row.Before)!;
        void Page(JsonNode target,ImmutableArray<LocalLearnedSkill> rows,ushort sp,ushort tp,bool main)
        {
            var balances=main?target["Progression"]!:target;
            balances["Sp"]=sp;balances["Tp"]=tp;
            var byId=rows.ToDictionary(s=>s.Id);
            var saved=target["Skills"]!.AsArray();
            for(int i=saved.Count-1;i>=0;i--)
            {
                ushort id=saved[i]!["Id"]!.GetValue<ushort>();
                if(!byId.TryGetValue(id,out var skill))saved.RemoveAt(i);else saved[i]!["Level"]=skill.Level;
            }
        }
        Page(node,after.Skills,after.Progression.Sp,after.Progression.Tp,true);
        if(after.SkillStyles is {} style)Page(node["SkillStyles"]!["Other"]!,style.Other.Skills,style.Other.Sp,style.Other.Tp,false);
        if(after.DuelSkills is {} duel)Page(node["DuelSkills"]!,duel.Skills,duel.Sp,duel.Tp,false);
        if(node["SkillCommands"] is JsonObject commands)
            foreach(string key in commands.Select(p=>p.Key).ToArray())if(after.SkillCommands?.ContainsKey(ushort.Parse(key))!=true)commands.Remove(key);
        var candidate=JsonSerializer.SerializeToUtf8Bytes(node);
        return JsonNode.DeepEquals(JsonNode.Parse(row.Before),node)?row.Before:candidate;
    }

    private static async Task<List<PointRow>> ReadPointRows(MySqlConnection db,MySqlTransaction? tx,CancellationToken token)
    {
        using var q=new MySqlCommand("SELECT id,job,level,revision,gameplay_json FROM local_entry_characters ORDER BY id",db,tx);
        await using var reader=await q.ExecuteReaderAsync(token);var rows=new List<PointRow>();
        while(await reader.ReadAsync(token))rows.Add(new(reader.GetUInt16(0),reader.GetByte(1),reader.GetByte(2),reader.GetInt64(3),(byte[])reader[4],[]));
        return rows;
    }
    private static async Task VerifyPointRows(MySqlConnection db,MySqlTransaction? tx,PointPlan plan,bool committed,CancellationToken token)
    {
        var actual=await ReadPointRows(db,tx,token);
        if(actual.Count!=plan.Snapshot.Rows.Count)throw new InvalidDataException("Point repair character count changed");
        foreach(var (a,b) in actual.Zip(plan.Snapshot.Rows))
            if(a.Id!=b.Id||a.Job!=b.Job||a.Level!=b.Level||a.Revision!=b.Revision+(committed&&!b.Before.AsSpan().SequenceEqual(b.After)?1:0)
                ||!a.Before.AsSpan().SequenceEqual(committed?b.After:b.Before))throw new InvalidDataException("Point repair CAS differs at character "+b.Id);
    }

    private static async Task<int> PointRepairCommand(string[] args)
    {
        if(args is ["points-plan",var snapshotFile,var originalPlan,var pvf,var clientProfile,var output])
        {
            var snapshot=JsonSerializer.Deserialize<PointSnapshot>(File.ReadAllBytes(snapshotFile))!;
            var original=JsonSerializer.Deserialize<Plan>(File.ReadAllBytes(originalPlan))!;
            var ids=original.Rows.Where(r=>r.Table=="local_entry_characters").Select(r=>(ushort)Number(r,"id")).Order().ToArray();
            using var resources=new PvfResourceProvider(pvf,clientProfile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
            var skills=new LocalSkillCatalog(resources);skills.Prepare(snapshot.Rows.Where(r=>ids.Contains(r.Id)).Select(r=>r.Job));
            var progression=new LocalProgressionCatalog(resources);progression.Prepare(snapshot.Rows.Where(r=>ids.Contains(r.Id)).Select(r=>r.Job));
            var quests=new LocalQuestCatalog(resources);quests.Prepare();
            var rows=snapshot.Rows.Select(r=>r with {After=ids.Contains(r.Id)?RebasePointJson(r,skills,progression,quests):r.Before}).ToList();
            var plan=new PointPlan(PointPolicy,Guid.NewGuid(),original.SourceSha256,Hash(File.ReadAllBytes(originalPlan)),Hash(File.ReadAllBytes(pvf)),ids,snapshot with {Rows=rows});
            DurableJson(output,plan);
            Console.WriteLine(JsonSerializer.Serialize(new{Characters=rows.Count,Changed=rows.Count(r=>!r.Before.AsSpan().SequenceEqual(r.After)),TpReset=rows.Count(r=>JsonSerializer.Deserialize<LocalGameplayProfile>(r.Before)!.Skills.Length!=JsonSerializer.Deserialize<LocalGameplayProfile>(r.After)!.Skills.Length),PlanSha256=Hash(File.ReadAllBytes(output))}));return 0;
        }
        if(args.Length<3)throw new ArgumentException("points-snapshot/apply/verify requires a private profile");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[1]))!;
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal))throw new InvalidDataException("Dedicated import schema required");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));var token=timeout.Token;
        if(args[0]=="points-snapshot")
        {
            await using var db=await factory.OpenAsync(token);
            var state=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token);
            if(state?.DatabaseId!=profile.DatabaseId)throw new InvalidDataException("Point snapshot database differs");
            DurableJson(args[2],new PointSnapshot(profile.DatabaseId,profile.ServerUuid,profile.Database,await ReadPointRows(db,null,token)));return 0;
        }
        byte[] bytes=File.ReadAllBytes(args[2]);var repair=JsonSerializer.Deserialize<PointPlan>(bytes)!;
        if(repair.Policy!=PointPolicy||repair.Operation==Guid.Empty||repair.Snapshot.DatabaseId!=profile.DatabaseId
            ||repair.Snapshot.Database!=profile.Database||repair.Snapshot.ServerUuid!=profile.ServerUuid)throw new InvalidDataException("Point repair target or policy differs");
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
        byte[] key=Bytes(PointPolicy+":"+repair.SourceSha256.ToUpperInvariant());
        await using(var read=await factory.OpenAsync(token))
        {
            using var receipt=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",read);receipt.Parameters.AddWithValue("@key",key);
            if(await receipt.ExecuteScalarAsync(token) is byte[] saved)
            {
                if(!saved.AsSpan().SequenceEqual(bytes))throw new InvalidDataException("This source point policy is already committed by another plan");
                await VerifyPointRows(read,null,repair,true,token);Console.WriteLine("PASS exact committed point repair; no repeated reset");return 0;
            }
        }
        if(args[0]=="points-verify")throw new InvalidDataException("Point repair receipt absent");
        if(args[0] is not ("points-apply" or "points-fail-sql")||args.Length!=7||Hash(bytes)!=args[3]||Directory.Exists(args[6]))
            throw new ArgumentException("points-apply <profile> <plan> <reviewed-sha256> <pvf> <client-profile> <new-audit-directory>");
        bool inject=args[0]=="points-fail-sql";
        if(inject&&!profile.Database.EndsWith("_entry_rehearsal",StringComparison.Ordinal))throw new InvalidDataException("SQL failure injection requires isolated rehearsal");
        if(Hash(File.ReadAllBytes(args[4]))!=repair.PvfSha256)throw new InvalidDataException("Target resource changed");
        using(var resources=new PvfResourceProvider(args[4],args[5],stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110))
        {
            var jobs=repair.Snapshot.Rows.Where(r=>repair.ImportedIds.Contains(r.Id)).Select(r=>r.Job).Distinct().ToArray();
            var skills=new LocalSkillCatalog(resources);skills.Prepare(jobs);var progression=new LocalProgressionCatalog(resources);progression.Prepare(jobs);
            var quests=new LocalQuestCatalog(resources);quests.Prepare();
            foreach(var row in repair.Snapshot.Rows)
                if(!(repair.ImportedIds.Contains(row.Id)?RebasePointJson(row,skills,progression,quests):row.Before).AsSpan().SequenceEqual(row.After))
                    throw new InvalidDataException("Point plan contains unrelated or non-policy changes");
        }
        Directory.CreateDirectory(args[6]);
        await using(var read=await factory.OpenAsync(token))await VerifyPointRows(read,null,repair,false,token);
        string backup=Path.Combine(args[6],"before.sql");await Backup(profile.Database,backup,token);
        DurableJson(Path.Combine(args[6],"intent.json"),new{repair.Operation,Policy=PointPolicy,lease.Generation,PlanSha256=Hash(bytes),BackupSha256=Hash(File.ReadAllBytes(backup)),ToolSha256=Hash(File.ReadAllBytes(typeof(Program).Assembly.Location)),Plan=repair});
        using(var write=await lease.BeginWriteAsync(token,operation:"Rebase95JpTarget110Points"))
        {
            await VerifyPointRows(write.Connection,write.Transaction,repair,false,token);int changed=0;
            foreach(var row in repair.Snapshot.Rows.Where(r=>!r.Before.AsSpan().SequenceEqual(r.After)))
            {
                using var q=new MySqlCommand("UPDATE local_entry_characters SET gameplay_json=@after,revision=revision+1 WHERE id=@id AND job=@job AND level=@level AND revision=@revision AND gameplay_json=@before",write.Connection,write.Transaction);
                q.Parameters.AddWithValue("@after",row.After);q.Parameters.AddWithValue("@id",row.Id);q.Parameters.AddWithValue("@job",row.Job);q.Parameters.AddWithValue("@level",row.Level);q.Parameters.AddWithValue("@revision",row.Revision);q.Parameters.AddWithValue("@before",row.Before);
                if(await q.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Point update fence failed");
                if(inject&&++changed==3){using var failure=new MySqlCommand("SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='point repair rollback probe'",write.Connection,write.Transaction);await failure.ExecuteNonQueryAsync(token);}
            }
            await AddFoundation(write.Connection,write.Transaction,System.Text.Encoding.UTF8.GetString(key),bytes,token);write.Commit();
        }
        await using(var read=await factory.OpenAsync(token))
        {
            await VerifyPointRows(read,null,repair,true,token);
            using var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",read);q.Parameters.AddWithValue("@key",key);
            if(await q.ExecuteScalarAsync(token) is not byte[] actual||!actual.AsSpan().SequenceEqual(bytes))throw new InvalidDataException("Point receipt readback differs");
        }
        var result=new{repair.Operation,Committed=true,ReadbackPassed=true,Characters=repair.Snapshot.Rows.Count,Changed=repair.Snapshot.Rows.Count(r=>!r.Before.AsSpan().SequenceEqual(r.After))};
        DurableJson(Path.Combine(args[6],"result.json"),result);Console.WriteLine(JsonSerializer.Serialize(result));return 0;
    }
    private static (int Sp,int Tp,List<string> Issues) ImportedSkillCost(byte job,byte level,LocalGameplayProfile p,ILocalSkillCatalog catalog)
    {
        var initial=catalog.Initial(job).ToDictionary(s=>s.Id,s=>s.Level);
        var grants=catalog.AdvancementGrants(job,level,p.Progression.GrowType).ToDictionary(s=>s.Id,s=>s.Level);
        int sp=0,tp=0;var issues=new List<string>();
        foreach(var s in p.Skills)
        {
            var d=catalog.Get(job,s.Id);
            if(d is null){issues.Add($"missing:{s.Id}");continue;}
            if(d.ExpertSkill)continue;
            int free=Math.Max(Math.Max(d.FreeLevel,initial.GetValueOrDefault(s.Id)),
                Math.Max(grants.GetValueOrDefault(s.Id),LocalAutomaticAwakeningRules.FreeLevel(d,level,p)));
            if(!d.Purchasable&&s.Level>free){issues.Add($"special:{s.Id}/{s.Level}");continue;}
            for(int rank=free+1;rank<=s.Level;rank++)
                if(d.UsesTp)tp=checked(tp+d.TpCost(rank));else sp=checked(sp+d.Cost(rank,p.Quests));
        }
        return(sp,tp,issues);
    }
}
