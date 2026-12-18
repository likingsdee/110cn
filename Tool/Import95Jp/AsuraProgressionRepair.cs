using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    internal sealed record GiftProgressSnapshot(Guid DatabaseId,Guid ServerUuid,string Database,Guid GiftOperation,
        Dictionary<string,byte[]> GiftReceipts,byte[] GiftOperationReceipt,List<Row> Characters,string AssetSha256,Dictionary<string,byte[]> PriorRepairs);
    internal sealed record GiftProgressPlan(string Policy,Guid Operation,string PvfSha256,GiftProgressSnapshot Before,
        List<AssetUpdate> Updates,Dictionary<uint,string> SlotTicketHashes);
    private static string GiftProgressKey(Guid source,ushort id)=>$"110cn-asura-progress:{source}:{id}";
    private static async Task<GiftProgressSnapshot> ReadGiftProgressSnapshot(Profile profile,Guid source,MySqlConnection db,MySqlTransaction? tx,CancellationToken token)
    {
        var state=await MySqlSchemaMigrations.ReadStateAsync(db,tx,"",token);
        if(state?.DatabaseId!=profile.DatabaseId||state.Phase!=MySqlStoragePhase.Active)throw new InvalidDataException("Gift progression database identity differs");
        byte[] global=await ReadFoundation(db,tx,"110cn-asura-plan:"+source,token)??throw new InvalidDataException("Original committed gift operation receipt is absent");
        using var globalDoc=JsonDocument.Parse(global);
        if(globalDoc.RootElement.GetProperty("Operation").GetGuid()!=source||globalDoc.RootElement.GetProperty("Campaign").GetString()!=AsuraCampaign
            ||globalDoc.RootElement.GetProperty("DatabaseId").GetGuid()!=profile.DatabaseId)throw new InvalidDataException("Original gift operation does not belong to this database");
        var gifts=new Dictionary<string,byte[]>();var subjects=new Dictionary<ushort,string>();
        using(var q=new MySqlCommand("SELECT `key`,`value` FROM foundation_state WHERE LEFT(`key`,@length)=@prefix ORDER BY `key`",db,tx))
        {
            q.Parameters.AddWithValue("@prefix",Bytes(AsuraCampaign+":"));q.Parameters.AddWithValue("@length",AsuraCampaign.Length+1);
            await using var reader=await q.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                byte[] bytes=(byte[])reader[1];using var proof=JsonDocument.Parse(bytes);var root=proof.RootElement;
                if(root.GetProperty("Operation").GetGuid()!=source)continue;
                string key=System.Text.Encoding.UTF8.GetString((byte[])reader[0]);var recipient=root.GetProperty("Recipient");
                string account=recipient.GetProperty("Account").GetString()!;ushort id=recipient.GetProperty("CharacterId").GetUInt16();
                if(root.GetProperty("Campaign").GetString()!=AsuraCampaign||root.GetProperty("DatabaseId").GetGuid()!=profile.DatabaseId||key!=AsuraCampaign+":"+account)
                    throw new InvalidDataException("Original per-account gift receipt conflicts");
                subjects.Add(id,account);gifts.Add(key,bytes);
            }
        }
        if(subjects.Count==0||subjects.Count!=globalDoc.RootElement.GetProperty("GiftCharacters").GetInt32())throw new InvalidDataException("Original gift recipient set is incomplete");
        object[] ids=subjects.Keys.Order().Select(id=>(object)id).ToArray();
        var characters=await MaterialRows(db,tx,"local_entry_characters","*",MaterialIn("id",ids.Length),ids,token);
        if(characters.Count!=subjects.Count||characters.Any(r=>subjects[(ushort)Number(r,"id")]!=Utf8(r,"account")))
            throw new InvalidDataException("A gifted character is missing or belongs to a different account; no recreation is permitted");
        var assets=new List<Row>();
        foreach(string table in new[]{"local_item_assets","local_weapon_assets"})
            assets.AddRange(await MaterialRows(db,tx,table,"*",MaterialIn("character_id",ids.Length),ids,token));
        var repairs=new Dictionary<string,byte[]>();
        foreach(ushort id in subjects.Keys.Order())
            if(await ReadFoundation(db,tx,GiftProgressKey(source,id),token) is {} receipt)repairs.Add(GiftProgressKey(source,id),receipt);
        return new(profile.DatabaseId,profile.ServerUuid,profile.Database,source,gifts,global,characters,Hash(AsuraCanonical(assets)),repairs);
    }
    private static GiftProgressPlan PlanGiftProgress(GiftProgressSnapshot before,GiftProgressionCatalog catalog,Guid operation,string pvfHash,CancellationToken token)
    {
        var updates=new List<AssetUpdate>();
        foreach(var row in before.Characters)
        {
            ushort id=(ushort)Number(row,"id");string key=GiftProgressKey(before.GiftOperation,id);
            if(before.PriorRepairs.TryGetValue(key,out var receipt))
            {
                using var proof=JsonDocument.Parse(receipt);var root=proof.RootElement;
                if(root.GetProperty("Policy").GetString()!=AsuraProgressPolicy||root.GetProperty("GiftOperation").GetGuid()!=before.GiftOperation
                    ||root.GetProperty("DatabaseId").GetGuid()!=before.DatabaseId
                    ||root.GetProperty("Character").GetUInt16()!=id||root.GetProperty("Account").GetString()!=Utf8(row,"account"))
                    throw new InvalidDataException("Permanent gift progression receipt conflicts");
                continue;
            }
            byte[] after=PatchGiftProgressionJson(row,catalog,token);
            if(!after.AsSpan().SequenceEqual(Blob(row,"gameplay_json")))
                updates.Add(new(row,Replace(row,("revision",checked(Number(row,"revision")+1)),("gameplay_json",after))));
        }
        return new(AsuraProgressPolicy,operation,pvfHash,before,updates,catalog.Tickets.ToDictionary(t=>t.TemplateId,t=>t.ResourceHash));
    }
    private static byte[] GiftProgressReceipt(GiftProgressPlan plan,AssetUpdate update)
    {
        var before=JsonSerializer.Deserialize<Serve100.Game.LocalGameplayProfile>(Blob(update.Before,"gameplay_json"))!;
        var after=JsonSerializer.Deserialize<Serve100.Game.LocalGameplayProfile>(Blob(update.After,"gameplay_json"))!;
        return J(new{plan.Policy,plan.Operation,plan.Before.GiftOperation,plan.Before.DatabaseId,plan.PvfSha256,
            Character=(ushort)Number(update.Before,"id"),Account=Utf8(update.Before,"account"),BeforeRevision=Number(update.Before,"revision"),AfterRevision=Number(update.After,"revision"),
            BeforeSha256=Hash(Blob(update.Before,"gameplay_json")),AfterSha256=Hash(Blob(update.After,"gameplay_json")),
            Added=after.Quests.Cleared.Where(p=>before.Quests.Cleared.GetValueOrDefault(p.Key)!=p.Value).Select(p=>new{Id=p.Key,Flag=p.Value}).OrderBy(p=>p.Id).ToArray(),
            RemovedActive=before.Quests.Active.Keys.Except(after.Quests.Active.Keys).Order().ToArray(),Slots=Serve100.Game.LocalEquipmentSlotRules.UnlockMask(after.Quests),plan.SlotTicketHashes});
    }
    private static byte[] GiftProgressGlobalReceipt(GiftProgressPlan plan,byte[] bytes)=>J(new{plan.Policy,plan.Operation,plan.Before.GiftOperation,plan.Before.DatabaseId,
        plan.PvfSha256,PlanSha256=Hash(bytes),Characters=plan.Updates.Select(u=>(ushort)Number(u.Before,"id")).ToArray()});
    private static void SameGiftProgress(GiftProgressSnapshot wanted,GiftProgressSnapshot actual,bool after,GiftProgressPlan? plan=null)
    {
        if(wanted.DatabaseId!=actual.DatabaseId||wanted.ServerUuid!=actual.ServerUuid||wanted.Database!=actual.Database||wanted.GiftOperation!=actual.GiftOperation
            ||wanted.AssetSha256!=actual.AssetSha256||!wanted.GiftOperationReceipt.AsSpan().SequenceEqual(actual.GiftOperationReceipt)
            ||Hash(AsuraCanonical(wanted.GiftReceipts))!=Hash(AsuraCanonical(actual.GiftReceipts)))throw new InvalidDataException("Gift progression source, assets or database identity changed");
        var rows=wanted.Characters.ToDictionary(RowKey);
        if(after)foreach(var update in plan!.Updates)rows[RowKey(update.Before)]=update.After;
        SameRows(rows.Values,actual.Characters);
        var repairs=new Dictionary<string,byte[]>(wanted.PriorRepairs);
        if(after)foreach(var update in plan!.Updates)repairs.Add(GiftProgressKey(wanted.GiftOperation,(ushort)Number(update.Before,"id")),GiftProgressReceipt(plan,update));
        if(Hash(AsuraCanonical(repairs))!=Hash(AsuraCanonical(actual.PriorRepairs)))throw new InvalidDataException("Gift progression permanent receipt set changed");
    }
    private static async Task WriteGiftProgress(MySqlConnection db,MySqlTransaction tx,GiftProgressPlan plan,byte[] bytes,bool inject,CancellationToken token)
    {
        int written=0;
        foreach(var update in plan.Updates)
        {
            await ApplyAsuraUpdate(db,tx,update,token);
            await AddFoundation(db,tx,GiftProgressKey(plan.Before.GiftOperation,(ushort)Number(update.Before,"id")),GiftProgressReceipt(plan,update),token);
            if(inject&&++written==1){using var fail=new MySqlCommand("SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='gift progression rollback after first character'",db,tx);await fail.ExecuteNonQueryAsync(token);}
        }
        await AddFoundation(db,tx,"110cn-asura-progress-plan:"+plan.Operation,GiftProgressGlobalReceipt(plan,bytes),token);
    }
    private static async Task<int> AsuraProgressCommand(string[] args)
    {
        AsuraKeys();
        if(args is ["asura-progress-self-test",var testProfile,var oldBlueprint,var testPvf,var testClientProfile,var report])
        {
            using var resources=new PvfResourceProvider(testPvf,testClientProfile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
            return await AsuraSelfTest(testProfile,oldBlueprint,report,PrepareGiftProgression(resources));
        }
        if(args.Length<3)throw new ArgumentException("asura-progress-plan/apply/verify: see README");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[1]))??throw new InvalidDataException("Missing gift progression profile");
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal)||profile.DatabaseId==Guid.Empty)throw new InvalidDataException("Reviewed110 test schema required");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(10));var token=deadline.Token;
        if(args is ["asura-progress-plan",_,var sourceOperation,var pvf,var clientProfile,var output])
        {
            using var resources=new PvfResourceProvider(pvf,clientProfile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);var catalog=PrepareGiftProgression(resources);
            await using var db=await factory.OpenAsync(token);await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,token);
            var snapshot=await ReadGiftProgressSnapshot(profile,Guid.Parse(sourceOperation),db,tx,token);await tx.CommitAsync(token);
            var plan=PlanGiftProgress(snapshot,catalog,Guid.NewGuid(),AsuraFileHash(pvf),token);DurableJson(output,plan);
            Console.WriteLine(JsonSerializer.Serialize(new{Recipients=snapshot.Characters.Count,Changed=plan.Updates.Count,PreviouslyRepaired=snapshot.PriorRepairs.Count,Sha256=Hash(File.ReadAllBytes(output))}));return 0;
        }
        bool verify=args[0]=="asura-progress-verify",apply=args[0] is "asura-progress-apply" or "asura-progress-fail-sql";
        if(!verify&&!apply||verify&&args.Length!=4||apply&&args.Length!=8)throw new ArgumentException("asura-progress-apply <profile> <plan> <sha256> <pvf> <clientProfile> <stopped-units> <new-audit-directory>; asura-progress-verify <profile> <plan> <stopped-units>");
        byte[] bytes=File.ReadAllBytes(args[2]);var repair=JsonSerializer.Deserialize<GiftProgressPlan>(bytes)??throw new InvalidDataException("Missing gift progression plan");
        if(repair.Policy!=AsuraProgressPolicy||repair.Operation==Guid.Empty||repair.Before.DatabaseId!=profile.DatabaseId||repair.Before.ServerUuid!=profile.ServerUuid||repair.Before.Database!=profile.Database)
            throw new InvalidDataException("Gift progression target differs");
        string[] units=args[verify?3:6].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        await RequireAsuraStopped(profile,units,token);await RequireNoSkillStyleConnections(profile,null,token);
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);ulong holder;
        await using(var db=await factory.OpenAsync(token,dedicated:true))
        {using var q=new MySqlCommand("SELECT IS_USED_LOCK(@name)",db);q.Parameters.AddWithValue("@name",MySqlSchemaMigrations.LockName(factory));holder=Convert.ToUInt64(await q.ExecuteScalarAsync(token));}
        await RequireAsuraStopped(profile,units,token);await RequireNoSkillStyleConnections(profile,holder,token);
        await using var read=await factory.OpenAsync(token);string key="110cn-asura-progress-plan:"+repair.Operation;
        var existing=await ReadFoundation(read,null,key,token);
        if(existing is not null)
        {
            if(!existing.AsSpan().SequenceEqual(GiftProgressGlobalReceipt(repair,bytes)))throw new InvalidDataException("Gift progression operation receipt conflicts");
            if(verify)SameGiftProgress(repair.Before,await ReadGiftProgressSnapshot(profile,repair.Before.GiftOperation,read,null,token),true,repair);
            Console.WriteLine("PASS committed gift progression receipt; no repeated quest completion or revision");return 0;
        }
        if(verify)throw new InvalidDataException("Committed gift progression receipt is absent");
        if(args[3]!=Hash(bytes)||Directory.Exists(args[7])||repair.Updates.Count==0)throw new InvalidDataException("Reviewed digest, new audit directory and nonempty repair are required");
        bool inject=args[0]=="asura-progress-fail-sql";
        if(inject&&!profile.Database.EndsWith("_asura_rehearsal",StringComparison.Ordinal))throw new InvalidDataException("Gift progression SQL fault injection is rehearsal-only");
        if(AsuraFileHash(args[4])!=repair.PvfSha256)throw new InvalidDataException("Gift progression resources changed");
        using(var resources=new PvfResourceProvider(args[4],args[5],stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110))
        {
            var rebuilt=PlanGiftProgress(repair.Before,PrepareGiftProgression(resources),repair.Operation,repair.PvfSha256,token);
            if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(rebuilt),JsonSerializer.SerializeToNode(repair)))throw new InvalidDataException("Gift progression differs from the complete resource-rebuilt policy");
        }
        SameGiftProgress(repair.Before,await ReadGiftProgressSnapshot(profile,repair.Before.GiftOperation,read,null,token),false);
        Directory.CreateDirectory(args[7]);string backup=Path.Combine(args[7],"before.sql");await Backup(profile,backup,token);
        DurableJson(Path.Combine(args[7],"intent.json"),new{repair.Operation,profile.DatabaseId,profile.ServerUuid,profile.Database,lease.Generation,
            PlanSha256=Hash(bytes),BackupSha256=AsuraFileHash(backup),ToolSha256=AsuraFileHash(typeof(Program).Assembly.Location),Plan=repair});
        using(var write=await lease.BeginWriteAsync(token,operation:"CompleteGiftAsuraMainlineAndSlots"))
        {
            SameGiftProgress(repair.Before,await ReadGiftProgressSnapshot(profile,repair.Before.GiftOperation,write.Connection,write.Transaction,token),false);
            await WriteGiftProgress(write.Connection,write.Transaction,repair,bytes,inject,token);
            SameGiftProgress(repair.Before,await ReadGiftProgressSnapshot(profile,repair.Before.GiftOperation,write.Connection,write.Transaction,token),true,repair);write.Commit();
        }
        await using var committed=await factory.OpenAsync(token,dedicated:true);
        SameGiftProgress(repair.Before,await ReadGiftProgressSnapshot(profile,repair.Before.GiftOperation,committed,null,token),true,repair);
        if(await ReadFoundation(committed,null,key,token) is not byte[] receipt||!receipt.AsSpan().SequenceEqual(GiftProgressGlobalReceipt(repair,bytes)))throw new InvalidDataException("Gift progression committed receipt differs");
        DurableJson(Path.Combine(args[7],"result.json"),new{repair.Operation,Committed=true,FullReadback=true,Characters=repair.Updates.Count,EquipmentSlotMask=0x13,ClientUi="NOT_OBSERVED"});
        Console.WriteLine(JsonSerializer.Serialize(new{Committed=true,FullReadback=true,Characters=repair.Updates.Count,EquipmentSlotMask=0x13}));return 0;
    }
}
