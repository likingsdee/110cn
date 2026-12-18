using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Diagnostics;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    internal sealed record Profile(string ConnectionString,string Database,Guid ServerUuid,Guid DatabaseId)
    {
        public string MaintenanceContainer {get;init;}="dnf110-mysql";
        public string MaintenanceClientFile {get;init;}="/run/secrets/mysql-client.cnf";
        public string? ResourceCacheDirectory {get;init;}
        public string? LocalMySqlBin {get;init;}
        public string? LocalClientFile {get;init;}
    }
    private static async Task<int> DatabaseCommand(string[] args)
    {
        if(args.Length is <2 or >4 || args[0] is not ("initialize" or "apply" or "verify" or "correct-lock-byte"))
            throw new ArgumentException("Use plan <sealed-json.gz> <95pvf> <110pvf> <110profile> <new-private-output>, initialize <private-profile>, apply <profile> <plan-directory> <new-audit-directory>, verify <profile> <plan-directory> or self-test");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllText(args[1]))??throw new InvalidDataException("Missing profile");
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal))throw new InvalidDataException("Only a dedicated dnf110_import95_ candidate schema is accepted");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(15));var token=timeout.Token;
        if(args[0]=="initialize") {
            var state=await MySqlSchemaMigrations.PrepareAsync(factory,CloudAccountSchema.Manifest.Split(','),token,expectedDatabaseId:null,freshCloudOnly:true);
            if(state.Phase==MySqlStoragePhase.Active)throw new InvalidDataException("Candidate already initialized");
            profile=profile with {DatabaseId=state.DatabaseId};
            File.WriteAllText(args[1],JsonSerializer.Serialize(profile,Json));
            await MySqlReleaseInitialization.InitializeAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
            await MySqlStorageActivation.ActivateFreshCloudAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
            // Claim the official pristine first writer before introducing foreign save rows.
            await using var first=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
            Console.WriteLine(JsonSerializer.Serialize(new {profile.Database,profile.DatabaseId,Initialized=true,first.Generation}));return 0;
        }
        if(args.Length<3)throw new ArgumentException("A sealed plan directory is required");
        string planPath=Path.Combine(args[2],"plan.json");byte[] planBytes=File.ReadAllBytes(planPath);
        var plan=JsonSerializer.Deserialize<Plan>(planBytes)??throw new InvalidDataException("Invalid plan");
        if(plan.Version is not ("95jp-trial/v1" or FinalVersion)||plan.ActiveItems+plan.HeldItems.Count!=plan.SourceItems||plan.Operation==Guid.Empty)throw new InvalidDataException("Plan totals differ");
        byte[] source=File.ReadAllBytes(Path.Combine(args[2],"source.json.gz"));
        if(Hash(source)!=plan.SourceExportSha256)throw new InvalidDataException("Source export checksum differs");
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
        if(args[0]=="correct-lock-byte") {
            if(args.Length!=4||Directory.Exists(args[3]))throw new InvalidDataException("Correction requires a new audit directory");
            Directory.CreateDirectory(args[3]);
            var corrections=new List<(Row Before,Row After)>();
            var newRows=new List<Row>();
            foreach(var row in plan.Rows) {
                var rawCell=row.Cells.SingleOrDefault(c=>c.Name=="raw119");
                if(rawCell is null) {newRows.Add(row);continue;}
                byte[] raw=(byte[])Value(rawCell);
                if(raw[95]==0) {newRows.Add(row);continue;}
                using var attributes=JsonDocument.Parse((byte[])Value(row.Cells.Single(c=>c.Name=="attributes_json")));
                if(raw[95]!=1||!attributes.RootElement.TryGetProperty("Locked",out var locked)||!locked.GetBoolean())throw new InvalidDataException("Unexpected legacy lock-byte correction candidate");
                raw[95]=0;
                var after=row with {Cells=row.Cells.Select(c=>c.Name=="raw119"?c with {Value=Convert.ToBase64String(raw)}:c).ToList()};
                newRows.Add(after);corrections.Add((row,after));
            }
            if(corrections.Count!=1)throw new InvalidDataException("This reviewed correction expects exactly one locked source item");
            var corrected=plan with {Rows=newRows,Policies=plan.Policies.Append("Legacy EquipmentLockId is represented only by typed Locked; do not write it into unrelated target raw119[95].").ToArray()};
            byte[] correctedBytes=JsonSerializer.SerializeToUtf8Bytes(corrected,Json);
            await using var db=await factory.OpenAsync(token);await VerifyRows(db,null,plan,token);
            await Backup(profile.Database,Path.Combine(args[3],"candidate-before.sql"),token);
            Guid operation=Guid.NewGuid();
            var intent=new {Operation=operation,profile.DatabaseId,OldPlan=Hash(planBytes),NewPlan=Hash(correctedBytes),Changes=corrections.Select(c=>new {c.Before,c.After}).ToArray()};
            using(var f=new FileStream(Path.Combine(args[3],"intent.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(J(intent));f.Flush(true);}
            using(var write=await lease.BeginWriteAsync(token,operation:"Correct95JpLockProjection")) {
                foreach(var correction in corrections) {
                    var before=correction.Before;var after=correction.After;
                    using var command=new MySqlCommand($"UPDATE `{before.Table}` SET raw119=@new WHERE instance_id=@id AND raw119=@old AND attributes_json=@attributes",write.Connection,write.Transaction);
                    command.Parameters.AddWithValue("@new",Value(after.Cells.Single(c=>c.Name=="raw119")));
                    foreach(var (parameter,column) in new[]{("@id","instance_id"),("@old","raw119"),("@attributes","attributes_json")})command.Parameters.AddWithValue(parameter,Value(before.Cells.Single(c=>c.Name==column)));
                    if(await command.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Locked item changed before correction");
                }
                await AddFoundation(write.Connection,write.Transaction,"95jp-core-correction:"+operation,J(intent),token);
                await VerifyRows(write.Connection,write.Transaction,corrected,token);write.Commit();
            }
            await VerifyRows(db,null,corrected,token);
            string revised=Path.Combine(args[3],"plan");Directory.CreateDirectory(revised);
            File.WriteAllBytes(Path.Combine(revised,"plan.json"),correctedBytes);File.WriteAllBytes(Path.Combine(revised,"source.json.gz"),source);
            await ColdRead(lease,corrected,token);
            File.WriteAllText(Path.Combine(args[3],"result.json"),JsonSerializer.Serialize(new {operation,Committed=true,CorrectedItems=1,ColdReadPassed=true,PlanPath=revised},Json));
            Console.WriteLine("PASS corrected one legacy lock projection; complete row readback and all 75 character cold reads passed");return 0;
        }
        if(args[0]=="apply") {
            if(args.Length!=4||Directory.Exists(args[3]))throw new InvalidDataException("Apply needs a new private audit directory; use verify after an uncertain outcome");
            Directory.CreateDirectory(args[3]);
            await using var db=await factory.OpenAsync(token);
            using(var empty=new MySqlCommand("SELECT (SELECT COUNT(*) FROM accounts)+(SELECT COUNT(*) FROM local_entry_characters)+(SELECT COUNT(*) FROM local_item_assets)+(SELECT COUNT(*) FROM local_weapon_assets)",db))
                if(Convert.ToInt64(await empty.ExecuteScalarAsync(token))!=0)throw new InvalidDataException("Candidate contains player data; refusing overwrite");
            string backup=Path.Combine(args[3],"candidate-before.sql");await Backup(profile,backup,token);
            var intent=new {plan.Operation,profile.Database,profile.DatabaseId,profile.ServerUuid,Source=plan.SourceSha256,PlanSha256=Hash(planBytes),BackupSha256=Hash(File.ReadAllBytes(backup)),ToolSha256=Hash(File.ReadAllBytes(typeof(Program).Assembly.Location))};
            using(var f=new FileStream(Path.Combine(args[3],"intent.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None)) {f.Write(J(intent));f.Flush(true);}
            using(var write=await lease.BeginWriteAsync(token,operation:"Import95JpTrial")) {
                foreach(var row in plan.Rows)await InsertRow(write.Connection,write.Transaction,row,token);
                using(var sequence=new MySqlCommand("UPDATE local_character_id_sequence SET high_water=(SELECT MAX(id) FROM local_entry_characters) WHERE account='local' AND high_water=0",write.Connection,write.Transaction))
                    if(await sequence.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Character allocator is not pristine");
                await AddFoundation(write.Connection,write.Transaction,"95jp-import:"+plan.Operation,J(new {intent,plan.Accounts,plan.Characters,plan.ActiveItems,Held=plan.HeldItems.Count,plan.Policies}),token);
                await AddFoundation(write.Connection,write.Transaction,"95jp-source:"+plan.Operation,source,token);
                await VerifyRows(write.Connection,write.Transaction,plan,token);
                write.Commit();
            }
            // Separate connection reads committed facts while the maintenance lease remains held.
            await VerifyRows(db,null,plan,token);
            File.WriteAllText(Path.Combine(args[3],"result.json"),JsonSerializer.Serialize(new {intent,Committed=true,RowsVerified=plan.Rows.Count},Json));
        } else {
            await using var db=await factory.OpenAsync(token);await VerifyRows(db,null,plan,token);
        }
        await ColdRead(lease,plan,token);
        Console.WriteLine(JsonSerializer.Serialize(new {profile.Database,plan.Operation,plan.Accounts,plan.Characters,plan.ActiveItems,Held=plan.HeldItems.Count,ColdReadPassed=true}));return 0;
    }

    private static readonly Dictionary<string,string[]> Keys=new() {
        ["accounts"]=["account_mid"],["local_entry_accounts"]=["account"],["local_entry_characters"]=["id"],
        ["local_character_receipts"]=["character_id"],["local_asset_uid_registry"]=["uid"],
        ["local_asset_position_registry"]=["account","location","slot"],["local_weapon_assets"]=["instance_id"],["local_item_assets"]=["instance_id"]};
    private static object Value(Cell c)=>c.Kind switch {"null"=>DBNull.Value,"bytes"=>Convert.FromBase64String(c.Value!),"text"=>c.Value!,
        "date"=>DateTime.Parse(c.Value!,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind),"number"=>long.Parse(c.Value!,CultureInfo.InvariantCulture),_=>throw new InvalidDataException("Invalid cell kind")};
    private static async Task InsertRow(MySqlConnection db,MySqlTransaction tx,Row row,CancellationToken token)
    {
        if(!Keys.ContainsKey(row.Table)||row.Cells.Count==0||row.Cells.Any(c=>!System.Text.RegularExpressions.Regex.IsMatch(c.Name,"^[a-z][a-z0-9_]*$")))throw new InvalidDataException("Unapproved table/column");
        using var command=new MySqlCommand($"INSERT INTO `{row.Table}` ({string.Join(',',row.Cells.Select(c=>"`"+c.Name+"`"))}) VALUES ({string.Join(',',row.Cells.Select((_,i)=>"@p"+i))})",db,tx);
        for(int i=0;i<row.Cells.Count;i++)command.Parameters.AddWithValue("@p"+i,Value(row.Cells[i]));
        if(await command.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Insert did not affect exactly one row");
    }
    private static async Task AddFoundation(MySqlConnection db,MySqlTransaction tx,string key,byte[] value,CancellationToken token)
    {
        byte[] name=Bytes(key),hash=System.Security.Cryptography.SHA256.HashData(name);
        using var command=new MySqlCommand("INSERT INTO foundation_key_buckets(key_hash) VALUES(@hash); INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`) VALUES(@hash,1,@key,@value)",db,tx);
        command.Parameters.AddWithValue("@hash",hash);command.Parameters.AddWithValue("@key",name);command.Parameters.AddWithValue("@value",value);
        await command.ExecuteNonQueryAsync(token);
    }
    private static string KeyValue(object v)=>v is byte[] b?"b:"+Convert.ToBase64String(b):"n:"+Convert.ToString(v,CultureInfo.InvariantCulture);
    private static async Task VerifyRows(MySqlConnection db,MySqlTransaction? tx,Plan plan,CancellationToken token)
    {
        foreach(var group in plan.Rows.GroupBy(r=>r.Table)) {
            string table=group.Key;var columns=group.First().Cells.Select(c=>c.Name).ToArray();
            var keyIndexes=Keys[table].Select(k=>Array.IndexOf(columns,k)).ToArray();
            if(keyIndexes.Any(i=>i<0))throw new InvalidDataException("Missing plan primary key");
            string K(object[] values)=>string.Join('|',keyIndexes.Select(i=>KeyValue(values[i])));
            var expected=group.ToDictionary(r=>K(r.Cells.Select(Value).ToArray()),r=>r);
            using var command=new MySqlCommand($"SELECT {string.Join(',',columns.Select(c=>"`"+c+"`"))} FROM `{table}`"+(table=="local_entry_accounts"?" WHERE account<>'local'":""),db,tx);
            await using var reader=await command.ExecuteReaderAsync(token);int count=0;
            while(await reader.ReadAsync(token)) {
                var values=new object[columns.Length];reader.GetValues(values);
                if(!expected.Remove(K(values),out var row))throw new InvalidDataException("Unexpected or duplicate persisted row: "+table);
                for(int i=0;i<columns.Length;i++) {
                    var cell=row.Cells[i];object wanted=Value(cell),actual=values[i];
                    bool same=cell.Kind switch {"bytes"=>actual is byte[] bytes&&bytes.AsSpan().SequenceEqual((byte[])wanted),
                        "number"=>Convert.ToInt64(actual,CultureInfo.InvariantCulture)==(long)wanted,"null"=>actual is DBNull,
                        "date"=>Math.Abs(((DateTime)actual-(DateTime)wanted).Ticks)<10,_=>Equals(actual,wanted)};
                    if(!same)throw new InvalidDataException($"Readback mismatch: {table}.{columns[i]}");
                } count++;
            }
            if(expected.Count!=0)throw new InvalidDataException("Missing committed rows: "+table);
        }
    }
    private static async Task ColdRead(MySqlWriteLease lease,Plan plan,CancellationToken token)
    {
        var store=new MySqlStateStore(lease);await store.InitializeAsync(token);await store.InitializeLocalEntryAsync(token);
        int characters=0;
        foreach(var row in plan.Rows.Where(r=>r.Table=="local_entry_accounts")) {
            string account=System.Text.Encoding.UTF8.GetString((byte[])Value(row.Cells.Single(c=>c.Name=="account")));
            Guid owner=Guid.NewGuid();
            try {
                LocalAccountSnapshot state;
                using(var login=await store.PrepareLoginAsync(owner,account,token)){state=login.Proposed;login.Commit();}
                using(var roster=await store.PrepareSaveAsync(state,state with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,token)){state=roster.Proposed;roster.Commit();}
                foreach(var character in state.Characters) {
                    ValidateSkillProjection(character.Gameplay);
                    using(var select=await store.PrepareSaveAsync(state,state with {Selected=character,Phase=LocalEntryPhase.Selected},false,token)){state=select.Proposed;select.Commit();}
                    var assets=await store.ReadAssetsAsync(state,token);
                    if(assets.CharacterId!=character.Id)throw new InvalidDataException("Cold asset owner mismatch");characters++;
                    using(var roster=await store.PrepareSaveAsync(state,state with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,token)){state=roster.Proposed;roster.Commit();}
                }
            } finally {await store.ReleaseOwnerAsync(owner,token);}
        }
        if(characters!=plan.Characters)throw new InvalidDataException("Cold roster count differs");
    }
    private static Task Backup(Profile profile,string path,CancellationToken token)
    {
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        if(profile.LocalMySqlBin!=null||profile.LocalClientFile!=null)
            return BackupLocalCandidate(profile,factory.Port,path,token);
        if(factory.Port!=SkillStyleMaintenancePort(profile.MaintenanceContainer,profile.MaintenanceClientFile))
            throw new InvalidDataException("Candidate backup container differs from the explicitly configured MySQL port");
        return Backup(profile.Database,path,token,profile.MaintenanceContainer,profile.MaintenanceClientFile,profile.ServerUuid);
    }
    private static async Task Backup(string database,string path,CancellationToken token,
        string maintenanceContainer="dnf110-mysql",string maintenanceClientFile="/run/secrets/mysql-client.cnf",Guid? expectedServerUuid=null)
    {
        _=SkillStyleMaintenancePort(maintenanceContainer,maintenanceClientFile);
        if(expectedServerUuid is {} uuid)
            await VerifySkillStyleMaintenanceServer(maintenanceContainer,maintenanceClientFile,uuid,token);
        var start=new ProcessStartInfo("docker"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false};
        foreach(string arg in new[]{"exec","--user","root",maintenanceContainer,"mysqldump","--defaults-extra-file="+maintenanceClientFile,"--single-transaction","--skip-lock-tables","--routines","--triggers","--no-tablespaces","--set-gtid-purged=OFF",database})start.ArgumentList.Add(arg);
        await RunBackup(start,path,token);
    }
    private static async Task RunBackup(ProcessStartInfo start,string path,CancellationToken token)
    {
        using var process=Process.Start(start)??throw new IOException("Could not start candidate backup");
        var error=process.StandardError.ReadToEndAsync(token);
        await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){await process.StandardOutput.BaseStream.CopyToAsync(output,token);output.Flush(true);}
        await process.WaitForExitAsync(token);await error;
        if(process.ExitCode!=0||new FileInfo(path).Length==0)throw new IOException("Candidate backup failed; no import performed");
    }
}
