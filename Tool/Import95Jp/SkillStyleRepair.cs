using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private const string SkillStyleRepairPolicy="110cn-paid821-redemption/v1";
    private const string SkillStyleEvidenceSha256="6A50F5F70926498091531B387171C9BD67EB03419A4019676452E2B039729BD8";
    private static readonly ushort[] SkillStyleRepairIds=[59,130,131];
    private sealed record SkillStyleRepairTarget(string Account,LocalCharacter Before,LocalAssetsSnapshot Assets,
        LocalSkillStylePurchase Purchase,LocalCharacter After,LocalAssetsSnapshot AfterAssets);
    private sealed record SkillStyleRepairPlan(string Policy,Guid Operation,Guid DatabaseId,Guid ServerUuid,string Database,
        string PvfSha256,string EvidenceSha256,string[] StoppedUnits,List<Row> RawBefore,List<SkillStyleRepairTarget> Targets);

    private static async Task<int> SkillStyleRepairCommand(string[] args)
    {
        bool planning=args[0]=="skill-style-plan",applying=args[0]=="skill-style-apply",reading=args[0]=="skill-style-readback";
        if(!planning&&!applying&&!reading)throw new ArgumentException("Use skill-style-plan, skill-style-apply or skill-style-readback");
        if(planning&&args.Length!=7||applying&&args.Length!=8||reading&&args.Length!=5)
            throw new ArgumentException("skill-style-plan <profile> <pvf> <client-profile> <evidence.json> <stopped-units-comma-list> <new-private-directory>; skill-style-apply <profile> <plan.json> <reviewed-sha256> <pvf> <client-profile> <evidence.json> <new-audit-directory>; skill-style-readback <profile> <plan.json> <reviewed-sha256> <new-report.json>");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[1]))??throw new InvalidDataException("Missing private profile");
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal)||profile.DatabaseId==Guid.Empty)
            throw new InvalidDataException("Dedicated reviewed trial schema is required");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        if(factory.Port!=SkillStyleMaintenancePort(profile.MaintenanceContainer,profile.MaintenanceClientFile))
            throw new InvalidDataException("Maintenance container selection differs from the explicitly configured MySQL port");
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(10));var token=deadline.Token;
        SkillStyleRepairPlan? reviewed=null;byte[]? reviewedBytes=null;
        string[] units;
        if(planning)
        {
            ValidateSkillStyleEvidence(args[4]);
            units=args[5].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if(Directory.Exists(args[6]))throw new InvalidDataException("Planning needs a new private directory");
        }
        else
        {
            reviewedBytes=File.ReadAllBytes(args[2]);
            if(Hash(reviewedBytes)!=args[3])throw new InvalidDataException("Reviewed plan digest differs");
            reviewed=JsonSerializer.Deserialize<SkillStyleRepairPlan>(reviewedBytes)??throw new InvalidDataException("Missing reviewed plan");
            if(reviewed.Policy!=SkillStyleRepairPolicy||reviewed.Operation==Guid.Empty||reviewed.DatabaseId!=profile.DatabaseId
                ||reviewed.ServerUuid!=profile.ServerUuid||reviewed.Database!=profile.Database||reviewed.EvidenceSha256!=SkillStyleEvidenceSha256
                ||!reviewed.Targets.Select(t=>t.Before.Id).Order().SequenceEqual(SkillStyleRepairIds))
                throw new InvalidDataException("Reviewed repair identity, policy or target set differs");
            foreach(var target in reviewed.Targets)
                if(target.Purchase.LegacySource is not {} source||source.PurchaseEvidenceSha256!=SkillStyleEvidenceSha256
                    ||source.Operation!=Identity(reviewed.Operation.ToString("N"),SkillStyleRepairPolicy,target.Before.Id)
                    ||source.Item.Count!=(target.Before.Id==59?6u:1u))
                    throw new InvalidDataException("Reviewed character sub-operation or paid source count differs");
            units=reviewed.StoppedUnits;
        }
        await RequireSkillStyleServicesStopped(profile.Database,units,token);
        await RequireNoSkillStyleConnections(profile,null,token);
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
        ulong holder;
        await using(var db=await factory.OpenAsync(token,dedicated:true))
        {
            using var q=new MySqlCommand("SELECT IS_USED_LOCK(@name)",db);q.Parameters.AddWithValue("@name",MySqlSchemaMigrations.LockName(factory));
            holder=Convert.ToUInt64(await q.ExecuteScalarAsync(token));
        }
        var store=new MySqlStateStore(lease);
        if(reading)
        {
            var report=await ReadSkillStyleRepair(store,factory,reviewed!,token);
            DurableJson(args[4],new {reviewed!.Operation,Policy=SkillStyleRepairPolicy,PlanSha256=Hash(reviewedBytes!),Readback=report,
                RawAfter=await CaptureSkillStyleRows(factory,token),
                Complete=report.All(r=>r.State=="Committed")});
            Console.WriteLine(report.All(r=>r.State=="Committed")?"PASS all three paid821 redemptions and permanent receipts match":"INCOMPLETE: inspect the private readback report; no business write was attempted");
            return report.All(r=>r.State=="Committed")?0:2;
        }
        string pvf=planning?args[2]:args[4],clientProfile=planning?args[3]:args[5];
        string evidence=planning?args[4]:args[6],audit=planning?args[6]:args[7];
        ValidateSkillStyleEvidence(evidence);
        string pvfHash;using(var input=File.OpenRead(pvf))pvfHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
        if(reviewed is not null&&reviewed.PvfSha256!=pvfHash)throw new InvalidDataException("Reviewed PVF identity changed");
        // Match the verified Actual110 resource opening/preparation path. Do not
        // replace a missing native service with a hand-authored maintenance offer.
        using var resources=new PvfResourceProvider(pvf,clientProfile,cacheDirectory:profile.ResourceCacheDirectory,
            sourceSha256:pvfHash,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        var commerce=new LocalCommerceCatalog(resources);commerce.Prepare();
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare([LocalSkillStyles.TemplateId]);
        var skills=new LocalSkillCatalog(resources);
        if(planning)
        {
            Guid operation=Guid.NewGuid();var targets=new List<SkillStyleRepairTarget>();
            var names=await ReadSkillStyleAccounts(factory,token);
            var snapshots=new List<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)>();
            foreach(var id in SkillStyleRepairIds)snapshots.Add(await store.ReadMaintenanceSkillStyleAsync(names[id],id,token));
            skills.Prepare(snapshots.Select(s=>s.Account.Selected!.Job).Distinct());
            foreach(var snapshot in snapshots)
            {
                var character=snapshot.Account.Selected!;
                var candidates=LocalItemRules.All(snapshot.Assets).Where(r=>r.Template.TemplateId==821).ToArray();
                uint expected=character.Id==59?6u:1u;
                if(character.Gameplay.SkillStyles is not null||candidates.Length!=1||candidates[0].Count!=expected)
                    throw new InvalidDataException("Reviewed paid821 source or locked entitlement differs; no repair planned");
                var proof=new LocalSkillStylePurchase([],DateTimeOffset.UtcNow,[])
                {LegacySource=new(candidates[0],SkillStyleEvidenceSha256,Identity(operation.ToString("N"),SkillStyleRepairPolicy,character.Id))};
                var redemption=LocalSkillStyles.PlanLegacyRedemption(snapshot.Account,snapshot.Assets,proof,commerce,templates,skills);
                ValidateSkillProjection(redemption.Character.Gameplay);
                targets.Add(new(snapshot.Account.Account,character,snapshot.Assets,proof,redemption.Character,redemption.Assets));
            }
            var raw=await CaptureSkillStyleRows(factory,token);
            var plan=new SkillStyleRepairPlan(SkillStyleRepairPolicy,operation,profile.DatabaseId,profile.ServerUuid,profile.Database,
                pvfHash,SkillStyleEvidenceSha256,units,raw,targets);
            Directory.CreateDirectory(audit);
            DurableJson(Path.Combine(audit,"plan.json"),plan);
            Console.WriteLine(JsonSerializer.Serialize(new {operation,Targets=targets.Count,PlanSha256=Hash(File.ReadAllBytes(Path.Combine(audit,"plan.json"))),BusinessWrites=0}));
            return 0;
        }
        if(Directory.Exists(audit))throw new InvalidDataException("Apply needs a new audit directory; use readback after any uncertain or partial result");
        skills.Prepare(reviewed!.Targets.Select(t=>t.Before.Job).Distinct());
        if(Hash(J(await CaptureSkillStyleRows(factory,token)))!=Hash(J(reviewed.RawBefore)))
            throw new InvalidDataException("Complete reviewed character, account or asset rows changed before maintenance");
        foreach(var target in reviewed.Targets)
        {
            var current=await store.ReadMaintenanceSkillStyleAsync(target.Account,target.Before.Id,token);
            RequireSkillStyleTargetBefore(current.Account,current.Assets,target);
            var plan=LocalSkillStyles.PlanLegacyRedemption(current.Account,current.Assets,target.Purchase,commerce,templates,skills);
            if(!LocalItemRules.SameProfile(plan.Character.Gameplay,target.After.Gameplay)
                ||!LocalItemRules.SameAssets(plan.Assets,target.AfterAssets))throw new InvalidDataException("Reviewed redemption no longer recomputes exactly");
        }
        await RequireSkillStyleServicesStopped(profile.Database,units,token);
        await RequireNoSkillStyleConnections(profile,holder,token);
        Directory.CreateDirectory(audit);string backup=Path.Combine(audit,"before.sql");
        await Backup(profile.Database,backup,token,profile.MaintenanceContainer,profile.MaintenanceClientFile,profile.ServerUuid);
        DurableJson(Path.Combine(audit,"intent.json"),new {reviewed.Operation,Policy=SkillStyleRepairPolicy,profile.DatabaseId,profile.ServerUuid,
            lease.Generation,PlanSha256=Hash(reviewedBytes!),BackupSha256=Hash(File.ReadAllBytes(backup)),
            ToolSha256=Hash(File.ReadAllBytes(typeof(Program).Assembly.Location)),Plan=reviewed});
        foreach(var target in reviewed.Targets)
        {
            await RequireSkillStyleServicesStopped(profile.Database,units,token);
            await RequireNoSkillStyleConnections(profile,holder,token);
            DurableJson(Path.Combine(audit,"character-"+target.Before.Id+"-attempt.json"),new {reviewed.Operation,
                SubOperation=target.Purchase.LegacySource!.Operation,Target=target,State="BeforeCommitAttempt"});
            Guid owner=Guid.NewGuid();LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(owner,target.Account,token)){login.Commit();account=login.Proposed;}
            using(var roster=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,token))
            {roster.Commit();account=roster.Proposed;}
            var character=account.Characters.Single(c=>c.Id==target.Before.Id);
            using(var select=await store.PrepareSaveAsync(account,account with {Selected=character,Phase=LocalEntryPhase.Selected},false,token))
            {select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,token);RequireSkillStyleTargetBefore(account,assets,target);
            var planned=LocalSkillStyles.PlanLegacyRedemption(account,assets,target.Purchase,commerce,templates,skills);
            using(var write=await store.PrepareSkillStyleCartAsync(account,assets,planned.Character,planned.Assets,target.Purchase,commerce,templates,null,skills,token))
            {write.Commit();account=write.ProposedAccount;}
            // A thrown COMMIT stops this invocation immediately. No compensation,
            // next-character retry or owner cleanup writes run on that path.
            var actual=await store.ReadMaintenanceSkillStyleAsync(target.Account,target.Before.Id,token);
            RequireSkillStyleTargetAfter(actual.Account,actual.Assets,target);
            DurableJson(Path.Combine(audit,"character-"+target.Before.Id+"-result.json"),new {reviewed.Operation,
                SubOperation=target.Purchase.LegacySource!.Operation,Committed=true,ReadbackPassed=true,
                Character=actual.Account.Selected,Receipt=actual.Assets.Receipts["skill-style:legacy821:"+target.Purchase.LegacySource.Item.InstanceId.ToString("N")]});
            using(var roster=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,token))
            {roster.Commit();account=roster.Proposed;}
            await store.ReleaseOwnerAsync(owner,token);
        }
        var final=await ReadSkillStyleRepair(store,factory,reviewed,token);
        if(final.Any(r=>r.State!="Committed"))throw new InvalidDataException("Final redemption readback is incomplete; preserve intent and inspect receipts");
        DurableJson(Path.Combine(audit,"after-raw.json"),await CaptureSkillStyleRows(factory,token));
        DurableJson(Path.Combine(audit,"result.json"),new {reviewed.Operation,Committed=true,ReadbackPassed=true,Targets=3,
            PlanSha256=Hash(reviewedBytes!),PerCharacter=final});
        Console.WriteLine("PASS three exact paid821 redemptions, unchanged wallets, extra vouchers retained and permanent receipts cold-read");return 0;
    }

    private static void ValidateSkillStyleEvidence(string path)
    {
        byte[] bytes=File.ReadAllBytes(path);
        if(bytes.Length>256*1024||Hash(bytes)!=SkillStyleEvidenceSha256)throw new InvalidDataException("Reviewed paid821 evidence digest differs");
        using var document=JsonDocument.Parse(bytes);var counts=new Dictionary<ushort,int>();
        foreach(var row in document.RootElement.EnumerateArray())
        {
            var detail=row.GetProperty("Detail");ushort id=detail.GetProperty("Character").GetUInt16();
            if(detail.GetProperty("Opcode").GetInt32()!=64||detail.GetProperty("Commodities").GetArrayLength()!=1
                ||detail.GetProperty("Commodities")[0].GetUInt32()!=100494||detail.GetProperty("Reason").ValueKind!=JsonValueKind.Null
                ||!SkillStyleRepairIds.Contains(id)||!row.GetProperty("Message").GetString()!.Contains("Client110CashBuyCashBought {",StringComparison.Ordinal))
                throw new InvalidDataException("Paid821 evidence contains an unreviewed acquisition");
            counts[id]=counts.GetValueOrDefault(id)+1;
        }
        if(counts.Count!=3||counts.GetValueOrDefault((ushort)59)!=6||counts.GetValueOrDefault((ushort)130)!=1||counts.GetValueOrDefault((ushort)131)!=1)
            throw new InvalidDataException("Reviewed paid821 acquisition counts differ");
    }

    private static async Task<Dictionary<ushort,string>> ReadSkillStyleAccounts(MySqlConnectionFactory factory,CancellationToken token)
    {
        await using var db=await factory.OpenAsync(token,dedicated:true);using var q=new MySqlCommand("SELECT id,CONVERT(account USING ascii) FROM local_entry_characters WHERE id IN (59,130,131) ORDER BY id",db);
        await using var reader=await q.ExecuteReaderAsync(token);var rows=new Dictionary<ushort,string>();
        while(await reader.ReadAsync(token))rows.Add(reader.GetUInt16(0),reader.GetString(1));
        if(!rows.Keys.Order().SequenceEqual(SkillStyleRepairIds))throw new InvalidDataException("Reviewed target roster differs");return rows;
    }
    private static async Task<List<Row>> CaptureSkillStyleRows(MySqlConnectionFactory factory,CancellationToken token)
    {
        await using var db=await factory.OpenAsync(token,dedicated:true);var result=new List<Row>();
        foreach(var (table,filter,order) in new[]{
            ("local_entry_accounts","account IN (SELECT account FROM local_entry_characters WHERE id IN (59,130,131))","account"),
            ("local_entry_characters","id IN (59,130,131)","id"),
            ("local_item_assets","character_id IN (59,130,131) OR (character_id IS NULL AND account IN (SELECT account FROM local_entry_characters WHERE id IN (59,130,131)))","instance_id"),
            ("local_weapon_assets","character_id IN (59,130,131) OR (character_id IS NULL AND account IN (SELECT account FROM local_entry_characters WHERE id IN (59,130,131)))","instance_id")})
        {
            using var q=new MySqlCommand($"SELECT * FROM `{table}` WHERE {filter} ORDER BY `{order}`",db);
            await using var reader=await q.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
                result.Add(R(table,Enumerable.Range(0,reader.FieldCount).Select(i=>(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray()));
        }
        return result;
    }
    private static void RequireSkillStyleTargetBefore(LocalAccountSnapshot account,LocalAssetsSnapshot assets,SkillStyleRepairTarget target)
    {
        var actual=account.Selected!;
        if(actual.Id!=target.Before.Id||actual.Revision!=target.Before.Revision||actual.Job!=target.Before.Job||actual.Level!=target.Before.Level
            ||!LocalItemRules.SameProfile(actual.Gameplay,target.Before.Gameplay)
            ||!LocalItemRules.SameAssets(assets with {Owner=target.Assets.Owner,Epoch=target.Assets.Epoch},target.Assets))
            throw new InvalidDataException("Reviewed paid821 complete pre-state or source UID changed");
    }
    private static void RequireSkillStyleTargetAfter(LocalAccountSnapshot account,LocalAssetsSnapshot assets,SkillStyleRepairTarget target)
    {
        var actual=account.Selected!;string key="skill-style:legacy821:"+target.Purchase.LegacySource!.Item.InstanceId.ToString("N");
        var expectedReceipt=target.AfterAssets.Receipts[key];
        if(actual.Id!=target.Before.Id||actual.Revision!=target.Before.Revision+1||!LocalItemRules.SameProfile(actual.Gameplay,target.After.Gameplay)
            ||assets.Cera!=target.Assets.Cera||assets.Gold!=target.Assets.Gold
            ||!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Input!=expectedReceipt.Input||receipt.Result!=expectedReceipt.Result
            ||receipt.Revision!=actual.Revision||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Committed paid821 gameplay, wallet or permanent receipt differs");
        // Materialization stamps the receipt revision. Compare all other assets,
        // including unrelated instances and the retained five duplicate vouchers.
        var expected=target.AfterAssets with {Owner=assets.Owner,Epoch=assets.Epoch,Revision=assets.Revision,
            Receipts=target.AfterAssets.Receipts.SetItem(key,receipt)};
        if(!LocalItemRules.SameAssets(assets,expected))throw new InvalidDataException("Committed paid821 complete assets differ");
    }
    private sealed record SkillStyleReadback(ushort Character,string State,string? Failure=null);
    private static async Task<List<SkillStyleReadback>> ReadSkillStyleRepair(MySqlStateStore store,MySqlConnectionFactory factory,SkillStyleRepairPlan plan,CancellationToken token)
    {
        var report=new List<SkillStyleReadback>();
        foreach(var target in plan.Targets)
        {
            try
            {
                var current=await store.ReadMaintenanceSkillStyleAsync(target.Account,target.Before.Id,token);
                string key="skill-style:legacy821:"+target.Purchase.LegacySource!.Item.InstanceId.ToString("N");
                if(current.Assets.Receipts.ContainsKey(key)){RequireSkillStyleTargetAfter(current.Account,current.Assets,target);report.Add(new(target.Before.Id,"Committed"));}
                else{RequireSkillStyleTargetBefore(current.Account,current.Assets,target);report.Add(new(target.Before.Id,"Before"));}
            }
            catch(InvalidDataException error){report.Add(new(target.Before.Id,"Conflict",error.Message));}
        }
        if(report.All(r=>r.State!="Conflict"))
            try{await VerifySkillStyleRawAfter(factory,plan,report.Where(r=>r.State=="Committed").Select(r=>r.Character).ToHashSet(),token);}
            catch(InvalidDataException error){report.Add(new(0,"Conflict",error.Message));}
        return report;
    }
    private static async Task VerifySkillStyleRawAfter(MySqlConnectionFactory factory,SkillStyleRepairPlan plan,HashSet<ushort> committed,CancellationToken token)
    {
        string Key(Row row)=>row.Table+":"+row.Cells.Single(c=>c.Name==(row.Table=="local_entry_accounts"?"account":row.Table=="local_entry_characters"?"id":"instance_id")).Value;
        var actual=(await CaptureSkillStyleRows(factory,token)).ToDictionary(Key,StringComparer.Ordinal);
        foreach(var original in plan.RawBefore)
        {
            var before=original;var changed=new List<Cell>(before.Cells);
            if(before.Table=="local_item_assets")
            {
                string uid=System.Text.Encoding.ASCII.GetString((byte[])Value(before.Cells.Single(c=>c.Name=="instance_id")));
                var target=plan.Targets.SingleOrDefault(t=>t.Purchase.LegacySource!.Item.InstanceId.ToString("N").Equals(uid,StringComparison.OrdinalIgnoreCase));
                if(target is not null&&committed.Contains(target.Before.Id))
                {
                    if(target.Purchase.LegacySource!.Item.Count==1)
                    {
                        if(actual.ContainsKey(Key(before)))throw new InvalidDataException("Committed single paid821 source still exists");
                        continue;
                    }
                    changed=changed.Select(c=>c.Name=="count"?c with {Value=(target.Purchase.LegacySource!.Item.Count-1).ToString(System.Globalization.CultureInfo.InvariantCulture)}:c).ToList();
                }
            }
            if(!actual.Remove(Key(before),out var saved))throw new InvalidDataException("Unrelated reviewed maintenance row disappeared");
            if(before.Table=="local_entry_accounts")
            {
                string[] lifecycle=["owner","epoch","phase","selected_id"];
                changed=changed.Where(c=>!lifecycle.Contains(c.Name)).ToList();saved=saved with {Cells=saved.Cells.Where(c=>!lifecycle.Contains(c.Name)).ToList()};
            }
            if(before.Table=="local_entry_characters")
            {
                ushort id=checked((ushort)(long)Value(before.Cells.Single(c=>c.Name=="id")));
                if(committed.Contains(id))
                {
                    var target=plan.Targets.Single(t=>t.Before.Id==id);
                    var expectedJson=JsonNode.Parse((byte[])Value(before.Cells.Single(c=>c.Name=="gameplay_json")))!;
                    expectedJson["SkillStyles"]=JsonSerializer.SerializeToNode(target.After.Gameplay.SkillStyles);
                    var savedJson=JsonNode.Parse((byte[])Value(saved.Cells.Single(c=>c.Name=="gameplay_json")));
                    if(!JsonNode.DeepEquals(expectedJson,savedJson))throw new InvalidDataException("Redemption changed unrelated or unknown gameplay JSON");
                    changed=changed.Select(c=>c.Name=="revision"?c with {Value=(target.Before.Revision+1).ToString(System.Globalization.CultureInfo.InvariantCulture)}:c)
                        .Where(c=>c.Name!="gameplay_json").ToList();
                    saved=saved with {Cells=saved.Cells.Where(c=>c.Name!="gameplay_json").ToList()};
                }
            }
            if(Hash(J(before with {Cells=changed}))!=Hash(J(saved)))throw new InvalidDataException("Unrelated reviewed raw maintenance fields changed");
        }
        if(actual.Count!=0)throw new InvalidDataException("Unreviewed maintenance rows appeared");
    }
    private static async Task RequireSkillStyleServicesStopped(string database,string[] units,CancellationToken token)
    {
        if(units is ["@isolated-rehearsal"])
        {
            if(!database.EndsWith("_skill_style_rehearsal",StringComparison.Ordinal))
                throw new InvalidDataException("The rehearsal service exception is forbidden outside its dedicated restored schema");
            return;
        }
        if(!OperatingSystem.IsLinux()||units.Length==0||units.Any(u=>!Regex.IsMatch(u,@"^[A-Za-z0-9_.@-]+\.service$")))
            throw new InvalidDataException("Explicit installed Linux service units are required for stopped-instance verification");
        foreach(string unit in units.Distinct(StringComparer.Ordinal))
        {
            string text=await RunSkillStyleProcess("systemctl",["show",unit,"--property=LoadState","--property=ActiveState","--property=SubState","--property=MainPID"],token);
            var fields=text.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>line.Split('=',2)).ToDictionary(parts=>parts[0],parts=>parts[1]);
            if(fields.GetValueOrDefault("LoadState")!="loaded"||fields.GetValueOrDefault("MainPID")!="0"
                ||fields.GetValueOrDefault("ActiveState") is not ("inactive" or "failed")||fields.GetValueOrDefault("SubState") is not ("dead" or "failed"))
                throw new InvalidDataException("Reviewed service is not fully stopped; no maintenance operation admitted");
        }
    }
    private static uint SkillStyleMaintenancePort(string container,string clientFile)=>(container,clientFile) switch
    {
        ("dnf110-mysql","/run/secrets/mysql-client.cnf")=>3306,
        ("dnf110-entry-tests","/run/secrets/client.cnf")=>3307,
        _=>throw new InvalidDataException("Only the two reviewed MySQL maintenance endpoints and matching client files are allowed")
    };
    private static async Task VerifySkillStyleMaintenanceServer(string container,string clientFile,Guid expected,CancellationToken token)
    {
        _=SkillStyleMaintenancePort(container,clientFile);
        string actual=await RunSkillStyleProcess("docker",["exec","--user","root",container,"mysql","--defaults-extra-file="+clientFile,
            "-N","-B","-e","SELECT @@server_uuid"],token);
        if(!Guid.TryParse(actual.Trim(),out var uuid)||uuid!=expected)
            throw new InvalidDataException("Root maintenance client reaches a different MySQL server UUID");
    }
    private static async Task RequireNoSkillStyleConnections(Profile profile,ulong? holder,CancellationToken token)
    {
        MySqlConnection.ClearAllPools();
        await VerifySkillStyleMaintenanceServer(profile.MaintenanceContainer,profile.MaintenanceClientFile,profile.ServerUuid,token);
        string sql="SELECT COUNT(*) FROM information_schema.processlist WHERE DB='"+profile.Database+"' AND ID<>CONNECTION_ID()"+(holder is {} id?" AND ID<>"+id:"");
        string result=await RunSkillStyleProcess("docker",["exec","--user","root",profile.MaintenanceContainer,"mysql","--defaults-extra-file="+profile.MaintenanceClientFile,"-N","-B",profile.Database,"-e",sql],token);
        if(result.Trim()!="0")throw new InvalidDataException("Other connections still use the reviewed schema; maintenance refused");
    }
    private static async Task<string> RunSkillStyleProcess(string executable,string[] arguments,CancellationToken token)
    {
        var start=new ProcessStartInfo(executable){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string argument in arguments)start.ArgumentList.Add(argument);
        using var process=Process.Start(start)??throw new IOException("Maintenance verification process did not start");
        var output=process.StandardOutput.ReadToEndAsync(token);var error=process.StandardError.ReadToEndAsync(token);
        try{await process.WaitForExitAsync(token);}
        catch(Exception primary)
        {
            try{process.Kill(entireProcessTree:true);await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));}
            catch(Exception cleanup){primary.Data["MaintenanceProcessCleanup"]=cleanup.GetType().FullName;}
            throw;
        }
        await error;if(process.ExitCode!=0)throw new IOException("Maintenance verification process failed; no credential-bearing stderr was printed");
        return await output;
    }
}
