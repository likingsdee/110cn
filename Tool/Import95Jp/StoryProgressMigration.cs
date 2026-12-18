using System.Collections.Immutable;
using System.Data;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private sealed record StoryImportProof(Guid Operation,Guid DatabaseId,Guid? ServerUuid,string Database,string Source,string PlanSha256,string SourceExportSha256);
    private sealed record StorySnapshot(Guid DatabaseId,Guid ServerUuid,string Database,List<Row> Characters,List<StoryImportProof> Imports);
    private sealed record StoryPlan(string Policy,Guid Operation,Guid ImportOperation,string OriginalPlanSha256,string SourceSha256,
        string SourceExportSha256,string EvidenceSha256,string OldPvfSha256,string PvfSha256,StorySnapshot Before,List<Row> After);
    private static LocalCharacter StoryCharacter(Row row)=>new(checked((ushort)Number(row,"id")),checked((byte)Number(row,"storage_slot")),
        (string)Value(Field(row,"name")),checked((byte)Number(row,"job")),checked((byte)Number(row,"level")),0,Number(row,"revision"),
        JsonSerializer.Deserialize<LocalCharacterStats>(Blob(row,"stats_json"))!,38,1,450,234,5,3,"")
        {Gameplay=JsonSerializer.Deserialize<LocalGameplayProfile>(Blob(row,"gameplay_json"))!};
    private static StoryEvidence BuildStoryEvidence(string oldPvf,string pvf,string clientProfile,string sourcePath)
    {
        byte[] bytes=File.ReadAllBytes(sourcePath);using var gzip=new GZipStream(new MemoryStream(bytes),CompressionMode.Decompress);using var source=JsonDocument.Parse(gzip);
        if(S(source.RootElement,"format")!="95jp-sealed-save/v1")throw new InvalidDataException("Unknown sealed source format");
        var ids=source.RootElement.GetProperty("tables").GetProperty("character_completed_quests").EnumerateArray().Where(r=>N(r,"daily_period")==0)
            .Select(r=>N(r,"quest_id")).Where(id=>id is >0 and <=ushort.MaxValue).Select(id=>(ushort)id);
        using var old=new PvfResourceProvider(oldPvf,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        using var resources=new PvfResourceProvider(pvf,clientProfile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        return new(StoryPolicy,S(source.RootElement,"sourceSha256"),Hash(bytes),FileHashMaterial(oldPvf),FileHashMaterial(pvf),new StoryCatalog(old,resources,quests).Export(ids));
    }
    private static StoryPlan BuildStoryPlan(StorySnapshot snapshot,string originalPath,string sourcePath,string evidencePath,string pvf,string clientProfile,Guid operation)
    {
        byte[] originalBytes=File.ReadAllBytes(originalPath),sourceBytes=File.ReadAllBytes(sourcePath);
        var original=JsonSerializer.Deserialize<Plan>(originalBytes)??throw new InvalidDataException("Missing original import plan");
        using var gzip=new GZipStream(new MemoryStream(sourceBytes),CompressionMode.Decompress);
        using var source=JsonDocument.Parse(gzip);
        if(original.Version is not ("95jp-trial/v1" or FinalVersion)||original.SourceExportSha256!=Hash(sourceBytes)
            ||S(source.RootElement,"format")!="95jp-sealed-save/v1"||S(source.RootElement,"sourceSha256")!=original.SourceSha256)
            throw new InvalidDataException("Original import and sealed95 source identities differ");
        RequireStoryImport(snapshot,original.Operation,Hash(originalBytes),original.SourceSha256,original.SourceExportSha256);
        var tables=source.RootElement.GetProperty("tables");
        var oldCharacters=tables.GetProperty("characters").EnumerateArray().ToDictionary(r=>N(r,"id"));
        var originals=original.Rows.Where(r=>r.Table=="local_entry_characters").ToDictionary(r=>Number(r,"id"));
        if(originals.Count!=original.Characters||originals.Keys.Any(id=>!oldCharacters.ContainsKey(id)))throw new InvalidDataException("Original imported roster differs from sealed source");
        var completed=tables.GetProperty("character_completed_quests").EnumerateArray().GroupBy(r=>N(r,"character_id")).ToDictionary(g=>g.Key,g=>g.ToArray());
        byte[] evidenceBytes=File.ReadAllBytes(evidencePath);var evidence=JsonSerializer.Deserialize<StoryEvidence>(evidenceBytes)!;
        if(evidence.Policy!=StoryPolicy||evidence.SourceSha256!=original.SourceSha256||evidence.SourceExportSha256!=Hash(sourceBytes)||evidence.PvfSha256!=FileHashMaterial(pvf)
            ||evidence.OldPvfSha256.Length!=64||!evidence.OldPvfSha256.All(Uri.IsHexDigit))throw new InvalidDataException("Reviewed story evidence identities differ");
        using var resources=new PvfResourceProvider(pvf,clientProfile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new StoryCatalog(null,resources,quests,evidence);
        var after=new List<Row>();
        foreach(var row in snapshot.Characters)
        {
            long id=Number(row,"id");
            if(!originals.TryGetValue(id,out var imported)){after.Add(row);continue;}
            // A deleted legacy ID reused by a new character is not a legacy
            // recipient. A renamed/moved legacy row needs separate review.
            foreach(string field in new[]{"account","storage_slot","name","job"})
                if(Field(row,field)!=Field(imported,field))throw new InvalidDataException("Imported character identity changed at "+id+":"+field);
            var old=oldCharacters[id];
            if(N(old,"job")!=Number(imported,"job")||N(old,"slot")!=Number(imported,"storage_slot")||S(old,"name")!=(string)Value(Field(imported,"name")))
                throw new InvalidDataException("Original plan character is not the sealed source identity");
            var facts=catalog.Recover(completed.GetValueOrDefault(id)??[],StoryCharacter(row));
            byte[] before=Blob(row,"gameplay_json"),next=MergeStoryJson(before,facts);
            after.Add(before.AsSpan().SequenceEqual(next)?row:Replace(row,("gameplay_json",next),("revision",checked(Number(row,"revision")+1))));
        }
        return new(StoryPolicy,operation,original.Operation,Hash(originalBytes),original.SourceSha256,Hash(sourceBytes),Hash(evidenceBytes),evidence.OldPvfSha256,evidence.PvfSha256,snapshot,after);
    }
    private static async Task<StorySnapshot> ReadStorySnapshot(Profile profile,MySqlConnection db,MySqlTransaction? tx,CancellationToken token)
    {
        var state=await MySqlSchemaMigrations.ReadStateAsync(db,tx,"",token);
        if(state?.DatabaseId!=profile.DatabaseId||state.Phase!=MySqlStoragePhase.Active)throw new InvalidDataException("Story database identity differs");
        var receipts=new List<byte[]>();
        using(var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key` LIKE '95jp-import:%' ORDER BY `key`",db,tx))
        await using(var reader=await q.ExecuteReaderAsync(token))while(await reader.ReadAsync(token))receipts.Add((byte[])reader[0]);
        var proofs=new List<StoryImportProof>();
        foreach(byte[] bytes in receipts)
        {
            using var doc=JsonDocument.Parse(bytes);var intent=doc.RootElement.GetProperty("intent");Guid operation=intent.GetProperty("Operation").GetGuid();
            using var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",db,tx);q.Parameters.AddWithValue("@key",Bytes("95jp-source:"+operation));
            if(await q.ExecuteScalarAsync(token) is not byte[] source)throw new InvalidDataException("Original import source receipt absent");
            proofs.Add(new(operation,intent.GetProperty("DatabaseId").GetGuid(),intent.TryGetProperty("ServerUuid",out var uuid)?uuid.GetGuid():null,intent.GetProperty("Database").GetString()!,
                intent.GetProperty("Source").GetString()!,intent.GetProperty("PlanSha256").GetString()!,Hash(source)));
        }
        return new(profile.DatabaseId,profile.ServerUuid,profile.Database,await MaterialRows(db,tx,"local_entry_characters","*","TRUE",[],token),proofs);
    }
    private static void RequireStoryImport(StorySnapshot snapshot,Guid operation,string planHash,string sourceHash,string exportHash)
    {
        var proof=snapshot.Imports.SingleOrDefault(p=>p.Operation==operation);
        if(proof is null||proof.DatabaseId!=snapshot.DatabaseId||proof.ServerUuid is {} uuid&&uuid!=snapshot.ServerUuid||proof.Database!=snapshot.Database
            ||proof.PlanSha256!=planHash||proof.Source!=sourceHash||proof.SourceExportSha256!=exportHash)
            throw new InvalidDataException("Original95 import receipt or embedded source does not match the reviewed plan");
    }
    private static void SameStorySnapshot(StoryPlan plan,StorySnapshot actual,bool after)
    {
        RequireStoryImport(actual,plan.ImportOperation,plan.OriginalPlanSha256,plan.SourceSha256,plan.SourceExportSha256);
        SameRows(after?plan.After:plan.Before.Characters,actual.Characters);
    }
    private static byte[] StoryReceipt(StoryPlan plan,byte[] bytes)=>J(new{plan.Policy,plan.Operation,plan.SourceSha256,PlanSha256=Hash(bytes)});
    private static string StoryReceiptKey(StoryPlan plan)=>StoryPolicy+":"+plan.SourceSha256;
    private static async Task WriteStory(MySqlConnection db,MySqlTransaction tx,StoryPlan plan,byte[] bytes,bool inject,CancellationToken token)
    {
        int changed=0;
        foreach(var (before,after) in plan.Before.Characters.Zip(plan.After))
        {
            if(before.Cells.SequenceEqual(after.Cells))continue;
            using var q=new MySqlCommand("UPDATE local_entry_characters SET gameplay_json=@next,revision=@revision WHERE "+
                string.Join(" AND ",before.Cells.Select((c,i)=>"`"+c.Name+"`<=>@b"+i)),db,tx);
            q.Parameters.AddWithValue("@next",Blob(after,"gameplay_json"));q.Parameters.AddWithValue("@revision",Number(after,"revision"));
            for(int i=0;i<before.Cells.Count;i++)q.Parameters.AddWithValue("@b"+i,Value(before.Cells[i]));
            if(await q.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Story complete-row CAS failed");
            if(inject&&++changed==1){using var fail=new MySqlCommand("SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='story rollback probe'",db,tx);await fail.ExecuteNonQueryAsync(token);}
        }
        await AddFoundation(db,tx,StoryReceiptKey(plan),StoryReceipt(plan,bytes),token);
    }
    private static void VerifyStoryProgress(StoryPlan plan,StorySnapshot actual)
    {
        RequireStoryImport(actual,plan.ImportOperation,plan.OriginalPlanSha256,plan.SourceSha256,plan.SourceExportSha256);
        foreach(var (before,after) in plan.Before.Characters.Zip(plan.After))
        {
            if(before.Cells.SequenceEqual(after.Cells))continue;
            var row=actual.Characters.SingleOrDefault(r=>Number(r,"id")==Number(after,"id"))??throw new InvalidDataException("Repaired character is absent");
            foreach(string name in new[]{"account","storage_slot","name","job"})if(Field(row,name)!=Field(after,name))throw new InvalidDataException("Repaired character identity changed");
            var original=StoryCharacter(before).Gameplay.Quests.Cleared;var expected=StoryCharacter(after).Gameplay.Quests.Cleared;var current=StoryCharacter(row).Gameplay.Quests;
            if(Number(row,"revision")<Number(after,"revision")||expected.Where(p=>original.GetValueOrDefault(p.Key)==0)
                .Any(p=>current.Cleared.GetValueOrDefault(p.Key)==0||current.Active.ContainsKey(p.Key)))throw new InvalidDataException("Committed recovered story facts are missing or active");
        }
    }
    private static async Task<int> StoryProgressCommand(string[] args)
    {
        if(args is ["story-db-test",var testProfile,var testPlan,var testOutput])return await StorySqlSelfTest(testProfile,testPlan,testOutput);
        if(args is ["story-evidence",var oldEvidencePvf,var evidencePvf,var evidenceProfile,var evidenceSource,var evidenceOutput])
        {
            var evidence=BuildStoryEvidence(oldEvidencePvf,evidencePvf,evidenceProfile,evidenceSource);DurableJson(evidenceOutput,evidence);
            Console.WriteLine(JsonSerializer.Serialize(new{Anchors=evidence.Anchors.Count,EvidenceSha256=FileHashMaterial(evidenceOutput),evidence.OldPvfSha256,evidence.PvfSha256}));return 0;
        }
        if(args is ["story-test",var oldPvf,var pvf,var clientProfile,var source,var original,var output])
            return await StoryProgressSelfTest(oldPvf,pvf,clientProfile,source,original,output);
        if(args is ["story-plan",var snapshot,var originalPlan,var sealedSource,var oldResource,var resource,var resourceProfile,var outputPlan])
        {
            var before=JsonSerializer.Deserialize<StorySnapshot>(File.ReadAllBytes(snapshot))!;
            var plan=BuildStoryPlan(before,originalPlan,sealedSource,oldResource,resource,resourceProfile,Guid.NewGuid());
            DurableJson(outputPlan,plan);
            Console.WriteLine(JsonSerializer.Serialize(new{Policy=StoryPolicy,Characters=plan.Before.Characters.Count,Changed=plan.Before.Characters.Zip(plan.After).Count(p=>!p.First.Cells.SequenceEqual(p.Second.Cells)),PlanSha256=Hash(File.ReadAllBytes(outputPlan))}));return 0;
        }
        if(args.Length<3)throw new ArgumentException("story-snapshot/plan/apply/verify/test: see README");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[1]))!;
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal)||profile.DatabaseId==Guid.Empty)throw new InvalidDataException("Dedicated import schema required");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));var token=timeout.Token;
        if(args is ["story-snapshot",_,var snapshotOutput])
        {
            await using var db=await factory.OpenAsync(token,dedicated:true);await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,token);
            var captured=await ReadStorySnapshot(profile,db,tx,token);await tx.RollbackAsync(token);DurableJson(snapshotOutput,captured);return 0;
        }
        byte[] bytes=File.ReadAllBytes(args[2]);var repair=JsonSerializer.Deserialize<StoryPlan>(bytes)!;
        if(repair.Policy!=StoryPolicy||repair.Operation==Guid.Empty||repair.Before.DatabaseId!=profile.DatabaseId||repair.Before.Database!=profile.Database||repair.Before.ServerUuid!=profile.ServerUuid)
            throw new InvalidDataException("Story repair target or policy differs");
        if(args[0]=="story-verify")
        {
            await using var db=await factory.OpenAsync(token,dedicated:true);await RequireReceipt(db);VerifyStoryProgress(repair,await ReadStorySnapshot(profile,db,null,token));
            Console.WriteLine("PASS committed story receipt and recovered facts; subsequent progress retained");return 0;
        }
        if(args[0]!="story-apply"||args.Length!=11||args[3]!=Hash(bytes)||Directory.Exists(args[9]))throw new ArgumentException("story-apply <profile> <plan> <reviewed-sha256> <original-plan> <source> <reviewed-evidence> <110pvf> <110profile> <new-audit> <stopped-units-csv>");
        var rebuilt=BuildStoryPlan(repair.Before,args[4],args[5],args[6],args[7],args[8],repair.Operation);
        if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(repair),JsonSerializer.SerializeToNode(rebuilt)))throw new InvalidDataException("Story plan differs from exact source and resource policy");
        string[] units=args[10].Split(',',StringSplitOptions.RemoveEmptyEntries);
        await RequireSkillStyleServicesStopped(profile.Database,units,token);await RequireNoSkillStyleConnections(profile,null,token);
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
        ulong holder;
        await using(var db=await factory.OpenAsync(token,dedicated:true))
        {using var q=new MySqlCommand("SELECT IS_USED_LOCK(@name)",db);q.Parameters.AddWithValue("@name",MySqlSchemaMigrations.LockName(factory));holder=Convert.ToUInt64(await q.ExecuteScalarAsync(token));}
        await RequireSkillStyleServicesStopped(profile.Database,units,token);await RequireNoSkillStyleConnections(profile,holder,token);
        await using(var read=await factory.OpenAsync(token,dedicated:true))
        {
            using var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",read);q.Parameters.AddWithValue("@key",Bytes(StoryReceiptKey(repair)));
            if(await q.ExecuteScalarAsync(token) is byte[] saved)
            {
                if(!saved.AsSpan().SequenceEqual(StoryReceipt(repair,bytes)))throw new InvalidDataException("Source story policy already committed by another plan");
                VerifyStoryProgress(repair,await ReadStorySnapshot(profile,read,null,token));Console.WriteLine("PASS exact committed story repair; no repeated changes");return 0;
            }
            SameStorySnapshot(repair,await ReadStorySnapshot(profile,read,null,token),false);
        }
        Directory.CreateDirectory(args[9]);string backup=Path.Combine(args[9],"before.sql");await Backup(profile,backup,token);
        DurableJson(Path.Combine(args[9],"intent.json"),new{repair.Operation,Policy=StoryPolicy,lease.Generation,PlanSha256=Hash(bytes),BackupSha256=FileHashMaterial(backup),ToolSha256=FileHashMaterial(typeof(Program).Assembly.Location),Plan=repair});
        using(var write=await lease.BeginWriteAsync(token,operation:"Recover95JpStoryProgress"))
        {
            SameStorySnapshot(repair,await ReadStorySnapshot(profile,write.Connection,write.Transaction,token),false);
            await WriteStory(write.Connection,write.Transaction,repair,bytes,false,token);
            SameStorySnapshot(repair,await ReadStorySnapshot(profile,write.Connection,write.Transaction,token),true);write.Commit();
        }
        await using(var read=await factory.OpenAsync(token,dedicated:true))
        {
            await RequireReceipt(read);SameStorySnapshot(repair,await ReadStorySnapshot(profile,read,null,token),true);
        }
        DurableJson(Path.Combine(args[9],"result.json"),new{repair.Operation,Committed=true,FullReadback=true});Console.WriteLine("PASS story progress atomically merged; exact cold readback");return 0;

        async Task RequireReceipt(MySqlConnection db)
        {
            using var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",db);q.Parameters.AddWithValue("@key",Bytes(StoryReceiptKey(repair)));
            if(await q.ExecuteScalarAsync(token) is not byte[] receipt||!receipt.AsSpan().SequenceEqual(StoryReceipt(repair,bytes)))throw new InvalidDataException("Exact committed story receipt absent");
        }
    }
}
