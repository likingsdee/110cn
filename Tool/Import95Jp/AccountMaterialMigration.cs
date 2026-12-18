using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private const string MaterialPolicy="110cn-account-material-owner/v1";
    internal sealed record MaterialSnapshot(Guid DatabaseId,Guid ServerUuid,string Database,List<Row> Sources,List<Row> Accounts,
        List<Row> Characters,List<Row> Positions,List<Row> Registry,List<Row> Uids,List<Row> Lookup);
    internal sealed record MaterialPlan(string Policy,Guid Operation,string PvfSha256,MaterialSnapshot Before,MaterialSnapshot After,
        List<AssetUpdate> Updates,List<Row> RegistryInsertions);
    private static void MaterialKeys()=>Keys.TryAdd("local_asset_identity_lookup",["source","row_key","kind","token"]);
    private static async Task<List<Row>> MaterialRows(MySqlConnection db,MySqlTransaction? tx,string table,string columns,string condition,
        IReadOnlyList<object> parameters,CancellationToken token)
    {
        using var q=new MySqlCommand($"SELECT {columns} FROM `{table}` WHERE {condition} ORDER BY {string.Join(',',Keys[table].Select(k=>"`"+k+"`"))}",db,tx);
        for(int i=0;i<parameters.Count;i++)q.Parameters.AddWithValue("@p"+i,parameters[i]);
        await using var reader=await q.ExecuteReaderAsync(token);var rows=new List<Row>();
        while(await reader.ReadAsync(token))rows.Add(R(table,Enumerable.Range(0,reader.FieldCount).Select(i=>(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray()));
        return rows;
    }
    private static string MaterialIn(string column,int count,bool hex=false)=>count==0?"FALSE":column+" IN ("+
        string.Join(',',Enumerable.Range(0,count).Select(i=>hex?"UNHEX(@p"+i+")":"@p"+i))+")";
    private static async Task<MaterialSnapshot> ReadMaterialSnapshot(Profile profile,MySqlConnection db,MySqlTransaction? tx,CancellationToken token,MaterialSnapshot? frozen=null)
    {
        var state=await MySqlSchemaMigrations.ReadStateAsync(db,tx,"",token);
        if(state?.DatabaseId!=profile.DatabaseId||state.Phase!=MySqlStoragePhase.Active)throw new InvalidDataException("Material migration database identity differs");
        var sources=await MaterialRows(db,tx,"local_item_assets","*","JSON_EXTRACT(CONVERT(template_json USING utf8mb4),'$.TemplateId') IN (10341835,10341836)",[],token);
        var names=sources.Select(r=>(object)Blob(r,"account")).DistinctBy(v=>Convert.ToHexString((byte[])v)).ToArray();
        var ids=(frozen?.Characters??sources.Where(r=>Field(r,"character_id").Kind!="null").Select(r=>R("local_entry_characters",("id",Number(r,"character_id")))).ToList()).Select(r=>(object)Number(r,"id")).Distinct().ToArray();
        var uidKeys=sources.Select(r=>(object)Utf8(r,"instance_id")).ToArray();
        var accounts=await MaterialRows(db,tx,"local_entry_accounts","account,asset_revision",MaterialIn("account",names.Length),names,token);
        var characters=await MaterialRows(db,tx,"local_entry_characters","id,account,revision",MaterialIn("id",ids.Length),ids,token);
        var positions=await MaterialRows(db,tx,"local_item_assets","instance_id,account,character_id,location,slot","location=44 AND "+MaterialIn("account",names.Length),names,token);
        var registry=await MaterialRows(db,tx,"local_asset_position_registry","*","location=44 AND "+MaterialIn("account",names.Length),names,token);
        var uids=await MaterialRows(db,tx,"local_asset_uid_registry","*",MaterialIn("uid",uidKeys.Length,true),uidKeys,token);
        var lookup=await MaterialRows(db,tx,"local_asset_identity_lookup","*","source=1 AND "+MaterialIn("row_key",uidKeys.Length),uidKeys,token);
        return new(profile.DatabaseId,profile.ServerUuid,profile.Database,sources,accounts,characters,positions,registry,uids,lookup);
    }
    private static Dictionary<uint,LocalItemTemplate> MaterialTemplates(string pvf,string clientProfile)
    {
        using var resources=new PvfResourceProvider(pvf,clientProfile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        var items=new LocalPvfItemTemplates(resources);items.Prepare([10341835,10341836]);
        return new uint[]{10341835,10341836}.ToDictionary(id=>id,id=>items.Get(id) is {AccountMaterialInventory:true} t&&LocalAccountMaterialInventory.Valid(t)
            ?t:throw new InvalidDataException("The target runtime has not prepared the verified account-material resource"));
    }
    private static MaterialPlan PlanMaterials(MaterialSnapshot before,Dictionary<uint,LocalItemTemplate> templates,Guid operation,string pvfHash)
    {
        if(operation==Guid.Empty||before.DatabaseId==Guid.Empty)throw new InvalidDataException("Material migration identity is empty");
        var occupied=before.Positions.Select(r=>(Account:Utf8(r,"account"),Slot:Number(r,"slot"))).ToHashSet();
        var registered=before.Registry.Select(r=>(Account:Utf8(r,"account"),Slot:Number(r,"slot"))).ToHashSet();
        if(occupied.Count!=before.Positions.Count||!occupied.SetEquals(registered)||before.Positions.Any(r=>Field(r,"character_id").Kind!="null"))
            throw new InvalidDataException("Existing inventory44 ownership or position registry conflicts");
        if(before.Uids.Count!=before.Sources.Count||before.Lookup.Count!=before.Sources.Count)
            throw new InvalidDataException("Source UID registry or active identity locator is incomplete");
        var updates=new List<AssetUpdate>();var additions=new List<Row>();var changedAccounts=new HashSet<string>();var changedCharacters=new HashSet<long>();
        var nextSources=new List<Row>();var nextPositions=before.Positions.ToDictionary(RowKey);
        foreach(var source in before.Sources)
        {
            var saved=JsonSerializer.Deserialize<LocalItemTemplate>(Blob(source,"template_json"))??throw new InvalidDataException("Missing saved material template");
            if(!templates.TryGetValue(saved.TemplateId,out var prepared)||saved.ResourceHash!=prepared.ResourceHash
                ||saved.Kind!=LocalItemKind.Stackable||saved.FateCollection||saved.AccountCommonInventory||saved.PetConsumable)
                throw new InvalidDataException("Saved material does not match the exact target resource and category");
            string account=Utf8(source,"account"),uid=Utf8(source,"instance_id");
            var locator=before.Lookup.Single(r=>Utf8(r,"row_key")==uid);
            if(Number(locator,"kind")!=0||Utf8(locator,"account")!=account||Field(locator,"reference").Kind!="null"
                ||!Blob(locator,"token").AsSpan().SequenceEqual(Guid.ParseExact(uid,"N").ToByteArray(bigEndian:true)))
                throw new InvalidDataException("Source UID locator points to a different actual account");
            long location=Number(source,"location"),slot=Number(source,"slot");
            if(location==44)
            {
                if(Field(source,"character_id").Kind!="null"||slot<LocalAccountMaterialInventory.FirstSlot||slot>LocalAccountMaterialInventory.LastSlot)
                    throw new InvalidDataException("An existing shared material occupies an unsupported endpoint");
                if(saved.AccountMaterialInventory)
                {
                    var existing=new LocalItemAsset(Guid.ParseExact(uid,"N"),saved,checked((uint)Number(source,"count")),44,checked((ushort)slot),
                        JsonSerializer.Deserialize<LocalItemAttributes>(Blob(source,"attributes_json"))!,Blob(source,"raw119").ToImmutableArray(),Blob(source,"detail").ToImmutableArray());
                    LocalItemRules.Validate(existing,new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]));nextSources.Add(source);continue;
                }
            }
            else
            {
                if(location is not (0 or 2 or LocalItemRules.ExtendedPersonalCargoLocation))throw new InvalidDataException("Source material has an unreviewed container; shared-cargo sources require a separate registry-preserving plan");
                if(location is 0 or 2 or LocalItemRules.ExtendedPersonalCargoLocation)
                {
                    if(Field(source,"character_id").Kind=="null"||!before.Characters.Any(c=>Number(c,"id")==Number(source,"character_id")&&Utf8(c,"account")==account))
                        throw new InvalidDataException("Personal material owner does not match the source account");
                }
                slot=Enumerable.Range(LocalAccountMaterialInventory.FirstSlot,LocalAccountMaterialInventory.LastSlot-LocalAccountMaterialInventory.FirstSlot+1)
                    .FirstOrDefault(s=>!occupied.Contains((account,s)),-1);
                if(slot<0)throw new InvalidDataException("Account inventory44 material capacity is exhausted; no UID was merged or discarded");
                occupied.Add((account,slot));additions.Add(R("local_asset_position_registry",("account",Blob(source,"account")),("location",44),("slot",slot)));
            }
            var template=JsonNode.Parse(Blob(source,"template_json"))!.AsObject();template["AccountMaterialInventory"]=true;
            var after=Replace(source,("character_id",null),("location",44),("slot",slot),("template_json",JsonSerializer.SerializeToUtf8Bytes(template)),("account_slot",slot));
            var item=new LocalItemAsset(Guid.ParseExact(uid,"N"),saved with {AccountMaterialInventory=true},checked((uint)Number(source,"count")),44,checked((ushort)slot),
                JsonSerializer.Deserialize<LocalItemAttributes>(Blob(source,"attributes_json"))!,Blob(source,"raw119").ToImmutableArray(),Blob(source,"detail").ToImmutableArray());
            LocalItemRules.Validate(item,new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]));
            updates.Add(new(source,after));nextSources.Add(after);changedAccounts.Add(account);
            if(Field(source,"character_id").Kind!="null")changedCharacters.Add(Number(source,"character_id"));
            var position=R("local_item_assets",("instance_id",Blob(source,"instance_id")),("account",Blob(source,"account")),("character_id",null),("location",44),("slot",slot));
            nextPositions[RowKey(position)]=position;
        }
        List<Row> Revisions(List<Row> rows,string revision,Func<Row,bool> changed)=>rows.Select(row=>
        {
            if(!changed(row))return row;var after=Replace(row,(revision,checked(Number(row,revision)+1)));updates.Add(new(row,after));return after;
        }).ToList();
        var afterSnapshot=before with {Sources=nextSources,Positions=nextPositions.Values.OrderBy(RowKey,StringComparer.Ordinal).ToList(),Registry=before.Registry.Concat(additions).ToList(),
            Accounts=Revisions(before.Accounts,"asset_revision",r=>changedAccounts.Contains(Utf8(r,"account"))),
            Characters=Revisions(before.Characters,"revision",r=>changedCharacters.Contains(Number(r,"id")))};
        if(changedAccounts.Any(a=>!before.Accounts.Any(r=>Utf8(r,"account")==a)))throw new InvalidDataException("Shared account revision row is absent");
        return new(MaterialPolicy,operation,pvfHash,before,afterSnapshot,updates,additions);
    }
    private static void SameMaterials(MaterialSnapshot wanted,MaterialSnapshot actual)
    {
        if(wanted.DatabaseId!=actual.DatabaseId||wanted.ServerUuid!=actual.ServerUuid||wanted.Database!=actual.Database)throw new InvalidDataException("Material target changed");
        SameRows(wanted.Sources,actual.Sources);SameRows(wanted.Accounts,actual.Accounts);SameRows(wanted.Characters,actual.Characters);
        SameRows(wanted.Positions,actual.Positions);SameRows(wanted.Registry,actual.Registry);SameRows(wanted.Uids,actual.Uids);SameRows(wanted.Lookup,actual.Lookup);
    }
    private static byte[] MaterialReceipt(MaterialPlan plan,byte[] bytes)=>J(new{plan.Policy,plan.Operation,plan.Before.DatabaseId,plan.PvfSha256,
        PlanSha256=Hash(bytes),plan.Updates,plan.RegistryInsertions});
    private static async Task WriteMaterials(MySqlConnection db,MySqlTransaction tx,MaterialPlan plan,byte[] bytes,bool inject,CancellationToken token)
    {
        foreach(var row in plan.RegistryInsertions)await InsertRow(db,tx,row,token);
        int count=0;
        foreach(var update in plan.Updates)
        {
            var changed=update.After.Cells.Where(c=>c.Name!="account_slot"&&c!=Field(update.Before,c.Name)).ToArray();
            using var q=new MySqlCommand($"UPDATE `{update.Before.Table}` SET {string.Join(',',changed.Select((c,i)=>"`"+c.Name+"`=@v"+i))} WHERE {string.Join(" AND ",update.Before.Cells.Select((c,i)=>"`"+c.Name+"` <=> @b"+i))}",db,tx);
            for(int i=0;i<changed.Length;i++)q.Parameters.AddWithValue("@v"+i,Value(changed[i]));
            for(int i=0;i<update.Before.Cells.Count;i++)q.Parameters.AddWithValue("@b"+i,Value(update.Before.Cells[i]));
            if(await q.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Material full-row CAS failed");
            if(inject&&++count==1){using var fail=new MySqlCommand("SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='material migration rollback probe'",db,tx);await fail.ExecuteNonQueryAsync(token);}
        }
        await AddFoundation(db,tx,"110cn-account-material:"+plan.Operation,MaterialReceipt(plan,bytes),token);
    }
    private static async Task RequireMaterialStopped(Profile profile,string[] units,CancellationToken token)
    {
        if(units is ["@isolated-rehearsal"])
        {
            if(!profile.Database.EndsWith("_account_material_rehearsal",StringComparison.Ordinal))throw new InvalidDataException("Material rehearsal sentinel requires its dedicated restored schema");
        }
        else await RequireSkillStyleServicesStopped(profile.Database,units,token);
    }
    private static async Task<int> AccountMaterialCommand(string[] args)
    {
        MaterialKeys();
        if(args.Length<3)throw new ArgumentException("account-material-plan/apply/verify: see README");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[1]))??throw new InvalidDataException("Missing material profile");
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal)||profile.DatabaseId==Guid.Empty)throw new InvalidDataException("Reviewed110 test schema required");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));var token=timeout.Token;
        if(args is ["account-material-plan",_,var pvf,var clientProfile,var output])
        {
            var templates=MaterialTemplates(pvf,clientProfile);
            await using var db=await factory.OpenAsync(token);await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,token);
            var snapshot=await ReadMaterialSnapshot(profile,db,tx,token);await tx.CommitAsync(token);
            var plan=PlanMaterials(snapshot,templates,Guid.NewGuid(),FileHashMaterial(pvf));DurableJson(output,plan);
            Console.WriteLine(JsonSerializer.Serialize(new{Sources=snapshot.Sources.Count,Moved=plan.Updates.Count(r=>r.Before.Table=="local_item_assets"),
                Accounts=plan.Updates.Count(r=>r.Before.Table=="local_entry_accounts"),Characters=plan.Updates.Count(r=>r.Before.Table=="local_entry_characters"),Sha256=Hash(File.ReadAllBytes(output))}));return 0;
        }
        bool verify=args[0]=="account-material-verify",apply=args[0] is "account-material-apply" or "account-material-fail-sql";
        if(!verify&&!apply||verify&&args.Length!=4||apply&&args.Length!=8)throw new ArgumentException("account-material-apply <profile> <plan> <sha256> <pvf> <clientProfile> <stopped-units> <new-audit-directory>; account-material-verify <profile> <plan> <stopped-units>");
        byte[] bytes=File.ReadAllBytes(args[2]);var migration=JsonSerializer.Deserialize<MaterialPlan>(bytes)??throw new InvalidDataException("Missing material plan");
        if(migration.Policy!=MaterialPolicy||migration.Operation==Guid.Empty||migration.Before.DatabaseId!=profile.DatabaseId||migration.Before.ServerUuid!=profile.ServerUuid||migration.Before.Database!=profile.Database)
            throw new InvalidDataException("Material plan target or policy differs");
        string[] units=args[verify?3:6].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        await RequireMaterialStopped(profile,units,token);await RequireNoSkillStyleConnections(profile,null,token);
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
        ulong holder;
        await using(var db=await factory.OpenAsync(token,dedicated:true))
        {using var q=new MySqlCommand("SELECT IS_USED_LOCK(@name)",db);q.Parameters.AddWithValue("@name",MySqlSchemaMigrations.LockName(factory));holder=Convert.ToUInt64(await q.ExecuteScalarAsync(token));}
        await RequireMaterialStopped(profile,units,token);await RequireNoSkillStyleConnections(profile,holder,token);
        await using var read=await factory.OpenAsync(token);byte[] key=Bytes("110cn-account-material:"+migration.Operation);
        async Task<byte[]?> Receipt(MySqlConnection db,MySqlTransaction? tx)
        {using var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",db,tx);q.Parameters.AddWithValue("@key",key);return await q.ExecuteScalarAsync(token) as byte[];}
        var existing=await Receipt(read,null);
        if(existing is not null)
        {
            if(!existing.AsSpan().SequenceEqual(MaterialReceipt(migration,bytes)))throw new InvalidDataException("Material operation receipt conflicts");
            if(verify)SameMaterials(migration.After,await ReadMaterialSnapshot(profile,read,null,token,migration.Before));
            Console.WriteLine("PASS already committed material migration; exact receipt; no duplicate move or revision");return 0;
        }
        if(verify)throw new InvalidDataException("Committed material receipt is absent");
        if(args[3]!=Hash(bytes)||Directory.Exists(args[7])||migration.Updates.Count==0)throw new InvalidDataException("Reviewed digest, new audit directory or nonempty migration required");
        bool inject=args[0]=="account-material-fail-sql";
        if(inject&&!profile.Database.EndsWith("_account_material_rehearsal",StringComparison.Ordinal))throw new InvalidDataException("SQL failure injection is rehearsal-only");
        if(FileHashMaterial(args[4])!=migration.PvfSha256)throw new InvalidDataException("Material resource identity changed");
        var rebuilt=PlanMaterials(migration.Before,MaterialTemplates(args[4],args[5]),migration.Operation,migration.PvfSha256);
        if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(rebuilt),JsonSerializer.SerializeToNode(migration)))throw new InvalidDataException("Material plan differs from exact resource-rebuilt ownership policy");
        SameMaterials(migration.Before,await ReadMaterialSnapshot(profile,read,null,token,migration.Before));
        Directory.CreateDirectory(args[7]);string backup=Path.Combine(args[7],"before.sql");await Backup(profile,backup,token);
        DurableJson(Path.Combine(args[7],"intent.json"),new{migration.Operation,profile.Database,profile.DatabaseId,profile.ServerUuid,lease.Generation,
            PlanSha256=Hash(bytes),BackupSha256=FileHashMaterial(backup),ToolSha256=FileHashMaterial(typeof(Program).Assembly.Location),Plan=migration});
        using(var write=await lease.BeginWriteAsync(token,operation:"Migrate110AccountMaterialOwners"))
        {
            SameMaterials(migration.Before,await ReadMaterialSnapshot(profile,write.Connection,write.Transaction,token,migration.Before));
            await WriteMaterials(write.Connection,write.Transaction,migration,bytes,inject,token);
            SameMaterials(migration.After,await ReadMaterialSnapshot(profile,write.Connection,write.Transaction,token,migration.Before));write.Commit();
        }
        await using var committedRead=await factory.OpenAsync(token,dedicated:true);
        SameMaterials(migration.After,await ReadMaterialSnapshot(profile,committedRead,null,token,migration.Before));
        if(await Receipt(committedRead,null) is not byte[] receipt||!receipt.AsSpan().SequenceEqual(MaterialReceipt(migration,bytes)))throw new InvalidDataException("Committed material receipt differs");
        DurableJson(Path.Combine(args[7],"result.json"),new{migration.Operation,Committed=true,FullReadback=true,Moved=migration.Updates.Count(r=>r.Before.Table=="local_item_assets")});
        Console.WriteLine("PASS material owners migrated atomically with original UID/count/attributes/core/detail and exact readback");return 0;
    }
    private static string FileHashMaterial(string path)
    {using var stream=File.OpenRead(path);return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));}
}
