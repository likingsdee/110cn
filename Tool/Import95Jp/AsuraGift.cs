using System.Collections.Immutable;
using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    internal sealed record AsuraSnapshot(Guid DatabaseId,Guid ServerUuid,string Database,List<Row> Rows,Dictionary<string,byte[]> Receipts);
    internal sealed record AsuraRecipient(string Account,ushort CharacterId,string Name,Guid[] Uids);
    internal sealed record AsuraPlan(string Campaign,Guid Operation,long Created,AsuraSnapshot Snapshot,AsuraBlueprint Blueprint,
        List<Row> Insertions,List<AssetUpdate> Updates,List<AsuraRecipient> Recipients);
    private static readonly Dictionary<string,string> AsuraSelects=new()
    {
        ["accounts"]="account_mid",["local_entry_accounts"]="*",["local_entry_characters"]="id,account,storage_slot,name_key,revision",
        ["local_item_assets"]="instance_id,account,character_id,location,slot",["local_weapon_assets"]="instance_id,account,character_id,location,slot",["local_asset_uid_registry"]="*",
        ["local_asset_position_registry"]="*",["local_asset_sequences"]="*",["local_character_id_sequence"]="*",
        ["local_raid_character_identities"]="*",["local_name_reservations"]="*"
    };
    private static void AsuraKeys()
    {
        Keys.TryAdd("local_asset_sequences",["name"]);Keys.TryAdd("local_character_id_sequence",["account"]);
        Keys.TryAdd("local_raid_character_identities",["character_id"]);Keys.TryAdd("local_name_reservations",["name_key"]);
    }
    private static async Task<AsuraSnapshot> ReadAsuraSnapshot(Profile profile,MySqlConnection db,MySqlTransaction? tx,CancellationToken token)
    {
        var state=await MySqlSchemaMigrations.ReadStateAsync(db,tx,"",token);
        if(state?.DatabaseId!=profile.DatabaseId||state.Phase!=MySqlStoragePhase.Active)throw new InvalidDataException("Gift snapshot database identity differs");
        var rows=new List<Row>();
        foreach(var (table,columns) in AsuraSelects)
        {
            using var q=new MySqlCommand($"SELECT {columns} FROM `{table}` ORDER BY {string.Join(',',Keys[table].Select(k=>"`"+k+"`"))}",db,tx);
            await using var reader=await q.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))rows.Add(R(table,Enumerable.Range(0,reader.FieldCount).Select(i=>(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray()));
        }
        var receipts=new Dictionary<string,byte[]>();
        using(var q=new MySqlCommand("SELECT `key`,`value` FROM foundation_state WHERE LEFT(`key`,@length)=@prefix ORDER BY `key`",db,tx))
        {
            q.Parameters.AddWithValue("@prefix",Bytes(AsuraCampaign+":"));q.Parameters.AddWithValue("@length",AsuraCampaign.Length+1);
            await using var reader=await q.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))receipts.Add(Encoding.UTF8.GetString((byte[])reader[0]),(byte[])reader[1]);
        }
        return new(profile.DatabaseId,profile.ServerUuid,profile.Database,rows,receipts);
    }
    private static AsuraPlan PlanAsura(AsuraSnapshot snapshot,AsuraBlueprint blueprint,Guid operation,long created)
    {
        if(snapshot.DatabaseId==Guid.Empty||snapshot.ServerUuid==Guid.Empty||operation==Guid.Empty||created<=0)throw new InvalidDataException("Gift identity is empty");
        var insertions=new List<Row>();var updates=new List<AssetUpdate>();var recipients=new List<AsuraRecipient>();
        var characters=snapshot.Rows.Where(r=>r.Table=="local_entry_characters").ToArray();
        var accounts=snapshot.Rows.Where(r=>r.Table=="local_entry_accounts").ToDictionary(r=>Utf8(r,"account"));
        var characterSequence=snapshot.Rows.Single(r=>r.Table=="local_character_id_sequence"&&Utf8(r,"account")=="local");
        long nextId=Math.Max(Number(characterSequence,"high_water"),snapshot.Rows.Where(r=>r.Table=="local_raid_character_identities").Select(r=>Number(r,"character_id")).DefaultIfEmpty().Max());
        nextId=Math.Max(nextId,characters.Select(r=>Number(r,"id")).DefaultIfEmpty().Max());
        var petSequence=snapshot.Rows.Single(r=>r.Table=="local_asset_sequences"&&Utf8(r,"name")=="pet_serial");
        long nextPet=Number(petSequence,"next");
        var usedNames=characters.Select(r=>Utf8(r,"name_key")).Concat(snapshot.Rows.Where(r=>r.Table=="local_name_reservations"&&Number(r,"expires_at")>created).Select(r=>Utf8(r,"name_key"))).ToHashSet(StringComparer.Ordinal);
        var known=snapshot.Rows.Where(r=>r.Table=="local_asset_uid_registry").Select(r=>new Guid(Blob(r,"uid"),bigEndian:true)).ToHashSet();
        foreach(var registered in snapshot.Rows.Where(r=>r.Table=="accounts").OrderBy(r=>Number(r,"account_mid")))
        {
            string account="cloud:"+Number(registered,"account_mid"),receiptKey=AsuraCampaign+":"+account;
            if(!LocalAccountIdentity.IsValid(account))throw new InvalidDataException("Registered account cannot be represented by the runtime");
            if(snapshot.Receipts.TryGetValue(receiptKey,out var prior))
            {
                using var receipt=JsonDocument.Parse(prior);
                if(receipt.RootElement.GetProperty("Campaign").GetString()!=AsuraCampaign
                    ||receipt.RootElement.GetProperty("Recipient").GetProperty("Account").GetString()!=account)
                    throw new InvalidDataException("Existing per-account campaign receipt conflicts");
                continue;
            }
            var roster=characters.Where(r=>Utf8(r,"account")==account).ToArray();
            Row? oldAccount=accounts.GetValueOrDefault(account);
            long expansion=oldAccount is null?0:Number(oldAccount,"character_slot_expansion");
            int capacity=checked(LocalCharacterSlots.BaseCapacity+(int)expansion);
            int slot=Enumerable.Range(0,capacity).FirstOrDefault(s=>roster.All(c=>Number(c,"storage_slot")!=s),-1);
            if(slot<0)throw new InvalidDataException("Registered account has no available native character slot; explicit expansion review required");
            ushort id=checked((ushort)++nextId);
            string name="赠礼天帝"+Number(registered,"account_mid");
            for(int suffix=0;!usedNames.Add(LocalEntryRules.NameKey(name));suffix++)name="赠礼天帝"+Number(registered,"account_mid")+"之"+(suffix+1);
            if(!LocalEntryRules.ValidName(name))throw new InvalidDataException("Gift character name exceeds native limits");
            if(oldAccount is null)
                insertions.Add(R("local_entry_accounts",("account",Bytes(account)),("phase",(int)LocalEntryPhase.Exited),("cera",MySqlReleaseInitialization.InitialAccountCera)));
            var uids=new List<Guid>();
            Guid Allocate(string lane)
            {
                var uid=Identity(operation.ToString("N"),"asura:"+account+":"+lane,id);
                if(!known.Add(uid))throw new InvalidDataException("Gift UID collides with permanent identity registry");
                uids.Add(uid);return uid;
            }
            var special=blueprint.Gameplay.SpecialAssets.Items.Select((row,index)=>
            {
                Guid uid=Allocate("special:"+index),detail=Allocate("detail:"+index);
                insertions.Add(R("local_asset_uid_registry",("uid",uid.ToByteArray(bigEndian:true))));
                insertions.Add(R("local_asset_uid_registry",("uid",detail.ToByteArray(bigEndian:true))));
                return row with {InstanceId=uid,Avatar=row.Avatar is {} a?a with {DetailId=detail}:null,
                    Pet=row.Pet is {} p?p with {DetailId=detail,NativeSerial=checked((uint)nextPet++)}:null,
                    Artifact=row.Artifact is {} artifact?artifact with {DetailId=detail}:null,
                    Rune=row.Rune is {} rune?rune with {DetailId=detail}:null,
                    RuneStone=row.RuneStone is {} stone?stone with {DetailId=detail}:null};
            }).ToImmutableArray();
            var gameplay=blueprint.Gameplay with {SpecialAssets=blueprint.Gameplay.SpecialAssets with {Items=special}};
            // New gift characters inherit only the account story facts supported by the official new-character path.
            // No existing account/character JSON is deserialized and rewritten by this grant.
            var character=new LocalCharacter(id,(byte)slot,name,0,110,checked((uint)created),0,blueprint.Stats,38,1,450,234,5,3,blueprint.ResourceHash){Gameplay=gameplay};
            var worn=blueprint.Equipment.Select((item,index)=>item with {InstanceId=Allocate("equipment:"+index)}).ToImmutableArray();
            var assetContext=new LocalAssetsSnapshot(Guid.NewGuid(),1,id,0,[]){BagExpansion=24,PersonalCargoCapacity=264};
            LocalSpecialAssetsRules.Validate(gameplay.SpecialAssets);ValidateSkillProjection(gameplay);
            ValidateAsuraProjection(worn,gameplay.SpecialAssets,created);
            foreach(var item in worn)
            {
                LocalItemRules.Validate(item,assetContext);
                if(!LocalItemRules.WearSlot(item)||item.Template.Kind==LocalItemKind.Weapon&&!item.Template.WeaponQualification.Allows(0,gameplay.Skills))
                    throw new InvalidDataException("Gift item cannot be worn by this learned skill build");
                AddAsset(insertions,item,account,id);
            }
            insertions.Add(R("local_entry_characters",("id",id),("account",Bytes(account)),("storage_slot",slot),("name",name),("name_key",Bytes(LocalEntryRules.NameKey(name))),
                ("job",0),("level",110),("created",created),("revision",0),("stats_json",AsuraCanonical(blueprint.Stats)),("resource_hash",Bytes(blueprint.ResourceHash)),
                ("town",38),("area",1),("x",450),("y",234),("direction",5),("state",3),("wire_tail",100),("gameplay_json",AsuraCanonical(gameplay)),
                ("gold",10000000),("coin",100),("bag_expansion",24),("personal_capacity",152),("personal_capacity_100",264)));
            insertions.Add(R("local_character_receipts",("character_id",id),("receipts_json",Bytes("{}"))));
            recipients.Add(new(account,id,name,uids.ToArray()));
        }
        if(recipients.Count>0)
        {
            updates.Add(new(characterSequence,Replace(characterSequence,("high_water",nextId))));
            if(nextPet!=Number(petSequence,"next"))updates.Add(new(petSequence,Replace(petSequence,("next",nextPet))));
        }
        // Parents must exist before complete equipment/detail rows and their trigger-owned indexes are inserted.
        var order=new Dictionary<string,int>{{"local_entry_accounts",0},{"local_entry_characters",1},{"local_character_receipts",2},{"local_asset_uid_registry",3},{"local_weapon_assets",4},{"local_item_assets",4}};
        return new(AsuraCampaign,operation,created,snapshot,blueprint,insertions.OrderBy(r=>order[r.Table]).ToList(),updates,recipients);
    }
    private static IEnumerable<Row> ExpectedAsuraRows(AsuraPlan plan)
    {
        var rows=plan.Snapshot.Rows.ToDictionary(RowKey);
        foreach(var update in plan.Updates)rows[RowKey(update.Before)]=update.After;
        foreach(var row in plan.Insertions.Where(r=>AsuraSelects.ContainsKey(r.Table)))
        {
            string columns=AsuraSelects[row.Table];
            var projected=columns=="*"?row:row with {Cells=columns.Split(',').Select(column=>Field(row,column)).ToList()};
            rows.Add(RowKey(row),projected);
        }
        foreach(var recipient in plan.Recipients)
        {
            var row=R("local_raid_character_identities",("character_id",recipient.CharacterId),("account",Bytes(recipient.Account)));
            rows.Add(RowKey(row),row);
        }
        return rows.Values;
    }
    private static void CompareAsuraRows(IEnumerable<Row> expected,IEnumerable<Row> actual)
    {
        var wanted=expected.ToDictionary(RowKey);var found=actual.ToDictionary(RowKey);
        if(wanted.Count!=found.Count||wanted.Any(p=>!found.TryGetValue(p.Key,out var row)||p.Value.Cells.Any(c=>c!=Field(row,c.Name))))
            throw new InvalidDataException("Gift complete before/after rows differ");
    }
    private static byte[] AsuraAccountReceipt(AsuraPlan plan,AsuraRecipient recipient)=>J(new{plan.Campaign,plan.Operation,
        plan.Snapshot.DatabaseId,plan.Created,BlueprintSha256=Hash(AsuraCanonical(plan.Blueprint)),Recipient=recipient});
    private static byte[] AsuraOperationReceipt(AsuraPlan plan,byte[] bytes)=>J(new{plan.Campaign,plan.Operation,plan.Created,
        plan.Snapshot.DatabaseId,PlanSha256=Hash(bytes),SnapshotSha256=Hash(AsuraCanonical(plan.Snapshot)),BlueprintSha256=Hash(AsuraCanonical(plan.Blueprint)),
        RegisteredAccounts=plan.Snapshot.Rows.Count(r=>r.Table=="accounts"),GiftCharacters=plan.Recipients.Count});
    private static async Task<byte[]?> ReadFoundation(MySqlConnection db,MySqlTransaction? tx,string key,CancellationToken token)
    {
        using var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",db,tx);q.Parameters.AddWithValue("@key",Bytes(key));
        return await q.ExecuteScalarAsync(token) as byte[];
    }
    private static async Task VerifyAsuraReceipt(MySqlConnection db,MySqlTransaction? tx,AsuraPlan plan,byte[] bytes,CancellationToken token)
    {
        var receipt=await ReadFoundation(db,tx,"110cn-asura-plan:"+plan.Operation,token);
        if(receipt is null||!receipt.AsSpan().SequenceEqual(AsuraOperationReceipt(plan,bytes)))throw new InvalidDataException("Gift operation digest receipt differs");
        foreach(var recipient in plan.Recipients)
        {
            receipt=await ReadFoundation(db,tx,AsuraCampaign+":"+recipient.Account,token);
            if(receipt is null||!receipt.AsSpan().SequenceEqual(AsuraAccountReceipt(plan,recipient)))throw new InvalidDataException("Gift permanent account receipt differs");
        }
    }
    private static async Task RequireAsuraStopped(Profile profile,string[] units,CancellationToken token)
    {
        if(units is ["@isolated-rehearsal"])
        {
            if(!profile.Database.EndsWith("_asura_rehearsal",StringComparison.Ordinal))throw new InvalidDataException("Gift rehearsal exception requires its dedicated restored schema");
        }
        else await RequireSkillStyleServicesStopped(profile.Database,units,token);
    }
    private static async Task<int> AsuraGiftCommand(string[] args)
    {
        AsuraKeys();
        if(args is ["asura-self-test",var testProfile,var testBlueprint,var testOutput])return await AsuraSelfTest(testProfile,testBlueprint,testOutput);
        if(args is ["asura-blueprint",var sourcePvf,var sourceProfile,var blueprintOutput])
        {
            var blueprint=BuildAsuraBlueprint(sourcePvf,sourceProfile,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            DurableJson(blueprintOutput,blueprint);Console.WriteLine(JsonSerializer.Serialize(new{Prepared=true,Equipment=blueprint.Equipment.Length,Special=blueprint.Gameplay.SpecialAssets.Items.Length,blueprint.Gameplay.Progression.Sp,blueprint.Gameplay.Progression.Tp,Sha256=Hash(File.ReadAllBytes(blueprintOutput))}));return 0;
        }
        if(args is ["asura-plan",var frozenSnapshot,var blueprintPath,var frozenOutput])
        {
            var snapshot=JsonSerializer.Deserialize<AsuraSnapshot>(File.ReadAllBytes(frozenSnapshot))??throw new InvalidDataException("Missing gift snapshot");
            var blueprint=JsonSerializer.Deserialize<AsuraBlueprint>(File.ReadAllBytes(blueprintPath))??throw new InvalidDataException("Missing gift blueprint");
            var plan=PlanAsura(snapshot,blueprint,Guid.NewGuid(),blueprint.Created);
            DurableJson(frozenOutput,plan);Console.WriteLine(JsonSerializer.Serialize(new{Accounts=snapshot.Rows.Count(r=>r.Table=="accounts"),NewCharacters=plan.Recipients.Count,PreviouslyGranted=snapshot.Receipts.Count,Sha256=Hash(File.ReadAllBytes(frozenOutput))}));return 0;
        }
        if(args is ["asura-plan",var snapshotPath,var pvf,var clientProfile,var output])
        {
            var snapshot=JsonSerializer.Deserialize<AsuraSnapshot>(File.ReadAllBytes(snapshotPath))??throw new InvalidDataException("Missing gift snapshot");
            long created=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var plan=PlanAsura(snapshot,BuildAsuraBlueprint(pvf,clientProfile,created),Guid.NewGuid(),created);
            DurableJson(output,plan);Console.WriteLine(JsonSerializer.Serialize(new{Accounts=snapshot.Rows.Count(r=>r.Table=="accounts"),NewCharacters=plan.Recipients.Count,
                PreviouslyGranted=snapshot.Receipts.Count,EquipmentPerCharacter=plan.Blueprint.Equipment.Length,SpecialPerCharacter=plan.Blueprint.Gameplay.SpecialAssets.Items.Length,Sha256=Hash(File.ReadAllBytes(output))}));return 0;
        }
        if(args is ["asura-check",var planPath,var checkPvf,var checkProfile])
        {
            var plan=JsonSerializer.Deserialize<AsuraPlan>(File.ReadAllBytes(planPath))!;
            ValidateAsuraPlan(plan,checkPvf,checkProfile);Console.WriteLine("PASS resource-bound full gift plan, real skill rules, native wear eligibility and complete instances");return 0;
        }
        if(args.Length<3)throw new ArgumentException("asura-snapshot/plan/check/apply/verify/coldread: see README");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[1]))??throw new InvalidDataException("Missing gift database profile");
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal)||profile.DatabaseId==Guid.Empty)throw new InvalidDataException("Dedicated110 test schema required");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(15));var token=timeout.Token;
        if(args[0]=="asura-snapshot"&&args.Length==3)
        {
            await using var db=await factory.OpenAsync(token);await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,token);
            var snapshot=await ReadAsuraSnapshot(profile,db,tx,token);await tx.CommitAsync(token);DurableJson(args[2],snapshot);
            Console.WriteLine(JsonSerializer.Serialize(new{Accounts=snapshot.Rows.Count(r=>r.Table=="accounts"),Characters=snapshot.Rows.Count(r=>r.Table=="local_entry_characters"),PreviouslyGranted=snapshot.Receipts.Count}));return 0;
        }
        byte[] planBytes=File.ReadAllBytes(args[2]);var gift=JsonSerializer.Deserialize<AsuraPlan>(planBytes)??throw new InvalidDataException("Missing gift plan");
        if(gift.Campaign!=AsuraCampaign||gift.Snapshot.DatabaseId!=profile.DatabaseId||gift.Snapshot.ServerUuid!=profile.ServerUuid||gift.Snapshot.Database!=profile.Database)
            throw new InvalidDataException("Gift target differs");
        bool apply=args[0] is "asura-apply" or "asura-fail-sql";
        string[] units=apply&&args.Length==8?args[6].Split(',',StringSplitOptions.RemoveEmptyEntries):args.Length==4?args[3].Split(',',StringSplitOptions.RemoveEmptyEntries):[];
        if(apply&&(args.Length!=8||args[3]!=Hash(planBytes)||Directory.Exists(args[7])))throw new ArgumentException("asura-apply <profile> <plan> <sha256> <pvf> <clientProfile> <stopped-units> <new-audit-directory>");
        if(!apply&&args[0] is not ("asura-verify" or "asura-coldread"))throw new ArgumentException("Unknown asura command");
        await RequireAsuraStopped(profile,units,token);await RequireNoSkillStyleConnections(profile,null,token);
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
        ulong holder;
        await using(var db=await factory.OpenAsync(token,dedicated:true))
        {
            using var q=new MySqlCommand("SELECT IS_USED_LOCK(@name)",db);q.Parameters.AddWithValue("@name",MySqlSchemaMigrations.LockName(factory));
            holder=Convert.ToUInt64(await q.ExecuteScalarAsync(token));
        }
        await RequireAsuraStopped(profile,units,token);await RequireNoSkillStyleConnections(profile,holder,token);
        await using var read=await factory.OpenAsync(token);
        bool committed=await ReadFoundation(read,null,"110cn-asura-plan:"+gift.Operation,token) is not null;
        if(committed)
        {
            await VerifyAsuraReceipt(read,null,gift,planBytes,token);
            if(args[0]=="asura-coldread")await AsuraColdRead(lease,gift,token);
            else if(args[0]=="asura-verify")
            {
                CompareAsuraRows(ExpectedAsuraRows(gift),(await ReadAsuraSnapshot(profile,read,null,token)).Rows);
                await VerifyAsuraInsertions(read,null,gift,token);
            }
            Console.WriteLine(JsonSerializer.Serialize(new{AlreadyCommitted=true,NewCharacters=gift.Recipients.Count,DuplicateGrant=false,ColdReadPassed=args[0]=="asura-coldread"}));return 0;
        }
        if(!apply)throw new InvalidDataException("No committed gift receipt");
        if(gift.Recipients.Count==0)throw new InvalidDataException("No ungranted registered account; no write performed");
        bool fault=args[0]=="asura-fail-sql";
        if(fault&&!profile.Database.EndsWith("_asura_rehearsal",StringComparison.Ordinal))throw new InvalidDataException("Gift SQL fault injection is rehearsal-only");
        ValidateAsuraPlan(gift,args[4],args[5]);
        var current=await ReadAsuraSnapshot(profile,read,null,token);
        CompareAsuraRows(gift.Snapshot.Rows,current.Rows);
        if(Hash(J(current.Receipts))!=Hash(J(gift.Snapshot.Receipts)))throw new InvalidDataException("Gift campaign receipts changed");
        Directory.CreateDirectory(args[7]);string backup=Path.Combine(args[7],"before.sql");await Backup(profile,backup,token);
        DurableJson(Path.Combine(args[7],"intent.json"),new{gift.Operation,profile.DatabaseId,profile.ServerUuid,profile.Database,lease.Generation,
            PlanSha256=Hash(planBytes),BackupSha256=Hash(File.ReadAllBytes(backup)),ToolSha256=Hash(File.ReadAllBytes(typeof(Program).Assembly.Location)),Services=units,Plan=gift});
        using(var write=await lease.BeginWriteAsync(token,operation:"Grant110AsuraTestCharacters"))
        {
            current=await ReadAsuraSnapshot(profile,write.Connection,write.Transaction,token);
            CompareAsuraRows(gift.Snapshot.Rows,current.Rows);
            if(Hash(J(current.Receipts))!=Hash(J(gift.Snapshot.Receipts)))throw new InvalidDataException("Gift campaign receipts changed inside transaction");
            await WriteAsuraRows(profile,write.Connection,write.Transaction,gift,planBytes,fault,token);
            write.Commit();
        }
        // Fresh dedicated connection reads committed rows and both permanent receipt layers under the same lease.
        await using var committedRead=await factory.OpenAsync(token);
        await VerifyAsuraReceipt(committedRead,null,gift,planBytes,token);
        CompareAsuraRows(ExpectedAsuraRows(gift),(await ReadAsuraSnapshot(profile,committedRead,null,token)).Rows);
        await VerifyAsuraInsertions(committedRead,null,gift,token);
        DurableJson(Path.Combine(args[7],"result.json"),new{gift.Operation,Committed=true,FullReadback=true,Characters=gift.Recipients.Count,ClientUi="NOT_OBSERVED"});
        Console.WriteLine(JsonSerializer.Serialize(new{Committed=true,FullReadback=true,Characters=gift.Recipients.Count}));return 0;
    }
    private static async Task WriteAsuraRows(Profile profile,MySqlConnection db,MySqlTransaction tx,AsuraPlan gift,byte[] planBytes,bool fault,CancellationToken token)
    {
        int written=0;
        foreach(var row in gift.Insertions)
        {
            await InsertRow(db,tx,row,token);
            if(fault&&++written==30)
            {using var failure=new MySqlCommand("SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='isolated gift failure after30 real inserts'",db,tx);await failure.ExecuteNonQueryAsync(token);}
        }
        foreach(var update in gift.Updates)await ApplyAsuraUpdate(db,tx,update,token);
        foreach(var recipient in gift.Recipients)await AddFoundation(db,tx,AsuraCampaign+":"+recipient.Account,AsuraAccountReceipt(gift,recipient),token);
        await AddFoundation(db,tx,"110cn-asura-plan:"+gift.Operation,AsuraOperationReceipt(gift,planBytes),token);
        CompareAsuraRows(ExpectedAsuraRows(gift),(await ReadAsuraSnapshot(profile,db,tx,token)).Rows);
        await VerifyAsuraInsertions(db,tx,gift,token);
    }
    private static async Task VerifyAsuraInsertions(MySqlConnection db,MySqlTransaction? tx,AsuraPlan plan,CancellationToken token)
    {
        foreach(var group in plan.Insertions.Where(r=>r.Table!="local_asset_uid_registry").GroupBy(r=>r.Table))
        foreach(var chunk in group.Chunk(64))
        {
            string table=group.Key,key=Keys[table].Single();var columns=chunk[0].Cells.Select(c=>c.Name).ToArray();
            using var q=new MySqlCommand($"SELECT {string.Join(',',columns.Select(c=>"`"+c+"`"))} FROM `{table}` WHERE `{key}` IN ({string.Join(',',chunk.Select((_,i)=>"@k"+i))})",db,tx);
            for(int i=0;i<chunk.Length;i++)q.Parameters.AddWithValue("@k"+i,Value(Field(chunk[i],key)));
            await using var reader=await q.ExecuteReaderAsync(token);var found=new List<Row>();
            while(await reader.ReadAsync(token))found.Add(R(table,Enumerable.Range(0,reader.FieldCount).Select(i=>(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray()));
            CompareAsuraRows(chunk,found);
        }
    }
    private static void ValidateAsuraPlan(AsuraPlan plan,string pvf,string clientProfile)
    {
        if(plan.Campaign!=AsuraCampaign)throw new InvalidDataException("Gift campaign differs");
        var rebuilt=PlanAsura(plan.Snapshot,BuildAsuraBlueprint(pvf,clientProfile,plan.Created),plan.Operation,plan.Created);
        if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(rebuilt),JsonSerializer.SerializeToNode(plan)))throw new InvalidDataException("Gift plan differs from the complete resource-rebuilt policy");
    }
    private static byte[] AsuraCanonical(object value)
    {
        JsonNode? Sort(JsonNode? node)=>node switch
        {
            JsonObject o=>new JsonObject(o.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new KeyValuePair<string,JsonNode?>(p.Key,Sort(p.Value)))),
            JsonArray a=>new JsonArray(a.Select(Sort).ToArray()),_=>node?.DeepClone()
        };
        return JsonSerializer.SerializeToUtf8Bytes(Sort(JsonSerializer.SerializeToNode(value)));
    }
    private static async Task ApplyAsuraUpdate(MySqlConnection db,MySqlTransaction tx,AssetUpdate update,CancellationToken token)
    {
        var changed=update.After.Cells.Where(c=>c!=Field(update.Before,c.Name)).ToArray();
        using var q=new MySqlCommand($"UPDATE `{update.Before.Table}` SET {string.Join(',',changed.Select((c,i)=>"`"+c.Name+"`=@v"+i))} WHERE {string.Join(" AND ",update.Before.Cells.Select((c,i)=>"`"+c.Name+"` <=> @b"+i))}",db,tx);
        for(int i=0;i<changed.Length;i++)q.Parameters.AddWithValue("@v"+i,Value(changed[i]));
        for(int i=0;i<update.Before.Cells.Count;i++)q.Parameters.AddWithValue("@b"+i,Value(update.Before.Cells[i]));
        if(await q.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Gift allocator complete-row CAS failed");
    }
    private static async Task AsuraColdRead(MySqlWriteLease lease,AsuraPlan plan,CancellationToken token)
    {
        var store=new MySqlStateStore(lease);await store.InitializeAsync(token);await store.InitializeLocalEntryAsync(token);
        foreach(var recipient in plan.Recipients)
        {
            Guid owner=Guid.NewGuid();
            try
            {
                LocalAccountSnapshot account;
                using(var login=await store.PrepareLoginAsync(owner,recipient.Account,token)){account=login.Proposed;login.Commit();}
                var character=account.Characters.Single(c=>c.Id==recipient.CharacterId);
                if(character.Job!=0||character.Level!=110||character.Gameplay.Progression.GrowType!=0x34)throw new InvalidDataException("Gift character cold identity differs");
                if(LocalEquipmentSlotRules.UnlockMask(character.Gameplay.Quests)!=LocalEquipmentSlotRules.UnlockMask(plan.Blueprint.Gameplay.Quests)
                    ||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21284)!=plan.Blueprint.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21284))
                    throw new InvalidDataException("Gift mainline or equipment-slot cold state differs from its blueprint");
                using(var select=await store.PrepareSaveAsync(account,account with {Selected=character,Phase=LocalEntryPhase.Selected},false,token)){account=select.Proposed;select.Commit();}
                var assets=await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(assets,account);
                if(LocalItemRules.All(assets).Count(r=>r.Location==3)!=plan.Blueprint.Equipment.Length)throw new InvalidDataException("Gift worn equipment cold-read differs");
                ValidateSkillProjection(character.Gameplay);LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
            }
            finally{await store.ReleaseOwnerAsync(owner,token);}
        }
    }
}
