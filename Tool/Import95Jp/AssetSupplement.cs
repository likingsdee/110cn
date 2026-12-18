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
    internal sealed record AssetSnapshot(Guid DatabaseId,Guid ServerUuid,string Database,List<Row> Rows);
    internal sealed record AssetUpdate(Row Before,Row After);
    internal sealed record FinalSource(Guid Operation,string PlanHash,string SourceHash,string ExportHash);
    internal sealed record AssetSupplement(Guid Operation,string CandidateSha256,long Created,AssetSnapshot Snapshot,
        List<Row> Insertions,List<AssetUpdate> Updates,List<AssetCandidate> Placed,List<Hold> Held)
    {
        public FinalSource? Release {get;init;}
    }
    private static readonly Dictionary<string,string> AssetSelects=new()
    {
        ["local_entry_characters"]="*",["local_entry_accounts"]="*",["local_item_assets"]="*",["local_weapon_assets"]="*",
        ["local_asset_uid_registry"]="*",["local_asset_position_registry"]="*",["local_asset_sequences"]="*"
    };
    private static Cell Field(Row row,string key)=>row.Cells.Single(c=>c.Name==key);
    private static long Number(Row row,string key)=>Convert.ToInt64(Value(Field(row,key)));
    private static byte[] Blob(Row row,string key)=>(byte[])Value(Field(row,key));
    private static string Utf8(Row row,string key)=>Encoding.UTF8.GetString(Blob(row,key));
    private static Row Replace(Row row,params (string Name,object? Value)[] fields)
    {var cells=R(row.Table,fields).Cells.ToDictionary(c=>c.Name);return row with {Cells=row.Cells.Select(c=>cells.GetValueOrDefault(c.Name,c)).ToList()};}
    private static string RowKey(Row row)=>row.Table+":"+string.Join('|',Keys[row.Table].Select(k=>KeyValue(Value(Field(row,k)))));
    private static void SameRows(IEnumerable<Row> wanted,IEnumerable<Row> actual)
    {
        var a=wanted.ToDictionary(RowKey);var b=actual.ToDictionary(RowKey);
        if(a.Count!=b.Count||a.Any(p=>!b.TryGetValue(p.Key,out var row)||!p.Value.Cells.SequenceEqual(row.Cells)))
            throw new InvalidDataException("Frozen complete database snapshot changed");
    }
    private static async Task<List<Row>> ReadAssetRows(MySqlConnection db,MySqlTransaction? tx,CancellationToken token)
    {
        var result=new List<Row>();
        foreach(var (table,columns) in AssetSelects)
        {
            using var q=new MySqlCommand($"SELECT {columns} FROM `{table}` ORDER BY {string.Join(',',Keys[table].Select(k=>"`"+k+"`"))}",db,tx);
            await using var reader=await q.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
                result.Add(R(table,Enumerable.Range(0,reader.FieldCount).Select(i=>(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray()));
        }
        return result;
    }
    private static async Task<int> AssetImportCommand(string[] args)
    {
        Keys.TryAdd("local_asset_sequences",["name"]);
        if(args is ["assets-convert",var directory,var oldPvf,var pvf,var clientProfile,var output])
        {ConvertAssets(directory,oldPvf,pvf,clientProfile,output);return 0;}
        if(args is ["assets-plan",var snapshotFile,var candidatesFile,var planFile])
        {PlanSupplement(snapshotFile,candidatesFile,planFile);return 0;}
        if(args is ["assets-validate",var verifyPlan])
        {var test=JsonSerializer.Deserialize<AssetSupplement>(File.ReadAllBytes(verifyPlan))!;ValidateSupplement(test);AssetPacketTest(test);return 0;}
        if(args.Length<3)throw new ArgumentException("assets-snapshot/apply/verify requires a private profile and immutable file");
        var profile=JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[1]))!;
        if(!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal))throw new InvalidDataException("Dedicated import database required");
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(15));var token=timeout.Token;
        if(args[0]=="assets-snapshot")
        {
            await using var db=await factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,token);
            var state=await MySqlSchemaMigrations.ReadStateAsync(db,tx,"",token);
            if(state?.DatabaseId!=profile.DatabaseId||state.Phase!=MySqlStoragePhase.Active)throw new InvalidDataException("Snapshot database identity differs");
            var rows=await ReadAssetRows(db,tx,token);await tx.CommitAsync(token);
            DurableJson(args[2],new AssetSnapshot(profile.DatabaseId,profile.ServerUuid,profile.Database,rows));
            Console.WriteLine(JsonSerializer.Serialize(new{Snapshot=true,Characters=rows.Count(r=>r.Table=="local_entry_characters"),Rows=rows.Count}));return 0;
        }
        byte[] planBytes=File.ReadAllBytes(args[2]);var plan=JsonSerializer.Deserialize<AssetSupplement>(planBytes)!;
        if(plan.Snapshot.DatabaseId!=profile.DatabaseId||plan.Snapshot.ServerUuid!=profile.ServerUuid||plan.Snapshot.Database!=profile.Database||plan.Operation==Guid.Empty)
            throw new InvalidDataException("Supplement target differs");
        await using var lease=await MySqlWriteLease.AcquireAsync(factory,profile.DatabaseId,token,CloudAccountSchema.Manifest);
        if(args[0]=="assets-coldread")
        {
            var current=await factory.OpenAsync(token);await using(current)
            {
                var rows=await ReadAssetRows(current,null,token);
                await ColdRead(lease,new Plan("95jp-trial/v1","","","",plan.Operation,rows.Where(r=>r.Table=="local_entry_accounts"&&Utf8(r,"account")!="local").ToList(),[],[],0,rows.Count(r=>r.Table=="local_entry_characters"),0,0),token);
                Console.WriteLine("PASS all current accounts, characters, skills and complete asset cold reads");return 0;
            }
        }
        await using var read=await factory.OpenAsync(token);
        byte[] receiptKey=Bytes("95jp-assets:"+plan.Operation);byte[]? existing;
        using(var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",read))
        {q.Parameters.AddWithValue("@key",receiptKey);existing=await q.ExecuteScalarAsync(token) as byte[];}
        var expected=plan.Snapshot.Rows.ToDictionary(RowKey);
        foreach(var update in plan.Updates)expected[RowKey(update.Before)]=update.After;
        foreach(var row in plan.Insertions)
        {
            var complete=row;
            if(row.Table is "local_item_assets" or "local_weapon_assets")complete=row with
                {Cells=row.Cells.Concat(R(row.Table,("account_slot",LocalItemRules.SharedLocation((byte)Number(row,"location"))?(object)Number(row,"slot"):null)).Cells).ToList()};
            expected.Add(RowKey(row),complete);
        }
        if(existing is not null)
        {
            if(!existing.AsSpan().SequenceEqual(planBytes))throw new InvalidDataException("Operation receipt input conflicts");
            SameRows(expected.Values,await ReadAssetRows(read,null,token));
            Console.WriteLine("PASS already committed; exact receipt and complete row readback; no duplicate grant");return 0;
        }
        if(args[0]=="assets-verify")throw new InvalidDataException("No committed supplement receipt");
        bool fault=args[0]=="assets-fail-sql";
        if(fault&&!profile.Database.EndsWith("_entry_rehearsal",StringComparison.Ordinal))throw new InvalidDataException("SQL failure injection is restricted to the isolated rehearsal");
        if(args[0] is not ("assets-apply" or "assets-fail-sql")||args.Length!=5||args[3]!=Hash(planBytes)||Directory.Exists(args[4]))throw new ArgumentException("assets-apply <profile> <plan> <sha256> <new-audit-directory>");
        ValidateSupplement(plan);
        SameRows(plan.Snapshot.Rows,await ReadAssetRows(read,null,token));
        Directory.CreateDirectory(args[4]);string backup=Path.Combine(args[4],"before.sql");await Backup(profile,backup,token);
        DurableJson(Path.Combine(args[4],"intent.json"),new{plan.Operation,profile.DatabaseId,profile.ServerUuid,profile.Database,lease.Generation,
            PlanSha256=Hash(planBytes),BackupSha256=Hash(File.ReadAllBytes(backup)),ToolSha256=Hash(File.ReadAllBytes(typeof(Program).Assembly.Location)),Plan=plan});
        using(var write=await lease.BeginWriteAsync(token,operation:"Supplement95JpAssets"))
        {
            if(plan.Release is {} release)
                RequireStoryImport(await ReadStorySnapshot(profile,write.Connection,write.Transaction,token),
                    release.Operation,release.PlanHash,release.SourceHash,release.ExportHash);
            SameRows(plan.Snapshot.Rows,await ReadAssetRows(write.Connection,write.Transaction,token));
            int written=0;
            foreach(var row in plan.Insertions)
            {
                await InsertRow(write.Connection,write.Transaction,row,token);
                if(fault&&++written==100)
                {using var fail=new MySqlCommand("SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='isolated supplement failure after 100 real inserts'",write.Connection,write.Transaction);await fail.ExecuteNonQueryAsync(token);}
            }
            foreach(var update in plan.Updates)
            {
                var changed=update.After.Cells.Where(c=>c!=Field(update.Before,c.Name)).ToArray();
                using var q=new MySqlCommand($"UPDATE `{update.Before.Table}` SET {string.Join(',',changed.Select((c,i)=>"`"+c.Name+"`=@v"+i))} WHERE {string.Join(" AND ",update.Before.Cells.Select((c,i)=>"`"+c.Name+"` <=> @b"+i))}",write.Connection,write.Transaction);
                for(int i=0;i<changed.Length;i++)q.Parameters.AddWithValue("@v"+i,Value(changed[i]));
                for(int i=0;i<update.Before.Cells.Count;i++)q.Parameters.AddWithValue("@b"+i,Value(update.Before.Cells[i]));
                if(await q.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Supplement full-row CAS failed");
            }
            await AddFoundation(write.Connection,write.Transaction,"95jp-assets:"+plan.Operation,planBytes,token);
            SameRows(expected.Values,await ReadAssetRows(write.Connection,write.Transaction,token));
            write.Commit();
        }
        SameRows(expected.Values,await ReadAssetRows(read,null,token));
        using(var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",read))
        {q.Parameters.AddWithValue("@key",receiptKey);if(await q.ExecuteScalarAsync(token) is not byte[] receipt||!receipt.AsSpan().SequenceEqual(planBytes))throw new InvalidDataException("Committed supplement receipt differs");}
        DurableJson(Path.Combine(args[4],"result.json"),new{plan.Operation,Committed=true,Readback=true,Items=plan.Placed.Count,Characters=plan.Updates.Count(r=>r.Before.Table=="local_entry_characters"),Held=plan.Held.Count});
        Console.WriteLine(JsonSerializer.Serialize(new{Committed=true,Items=plan.Placed.Count,Held=plan.Held.Count,FullReadback=true}));return 0;
    }

    private static void PlanSupplement(string snapshotFile,string candidateFile,string output)
    {
        var snapshot=JsonSerializer.Deserialize<AssetSnapshot>(File.ReadAllBytes(snapshotFile))!;
        byte[] candidateBytes=File.ReadAllBytes(candidateFile);var candidates=JsonSerializer.Deserialize<AssetCandidates>(candidateBytes)!;
        var characters=snapshot.Rows.Where(r=>r.Table=="local_entry_characters").ToDictionary(r=>(ushort)Number(r,"id"));
        var accounts=snapshot.Rows.Where(r=>r.Table=="local_entry_accounts").ToDictionary(r=>Utf8(r,"account"));
        var known=snapshot.Rows.Where(r=>r.Table=="local_asset_uid_registry").Select(r=>new Guid(Blob(r,"uid"),bigEndian:true)).ToHashSet();
        var occupied=new HashSet<(string Owner,byte List,ushort Slot)>();
        string Owner(AssetCandidate c,byte location)=>LocalItemRules.SharedLocation(location)?c.Account:"character:"+c.CharacterId;
        foreach(var row in snapshot.Rows.Where(r=>r.Table is "local_weapon_assets" or "local_item_assets"))
            occupied.Add((Field(row,"character_id").Kind=="null"?Utf8(row,"account"):"character:"+Number(row,"character_id"),(byte)Number(row,"location"),(ushort)Number(row,"slot")));
        var special=characters.ToDictionary(p=>p.Key,p=>JsonSerializer.Deserialize<LocalGameplayProfile>(Blob(p.Value,"gameplay_json"))!.SpecialAssets);
        foreach(var (id,state) in special)foreach(var item in state.Items)occupied.Add(("character:"+id,item.Location,item.Slot));
        var serialRow=snapshot.Rows.Single(r=>r.Table=="local_asset_sequences"&&(Field(r,"name").Kind=="bytes"?Utf8(r,"name"):Convert.ToString(Value(Field(r,"name"))))=="pet_serial");
        long nextSerial=Number(serialRow,"next");
        var insertions=new List<Row>();var placed=new List<AssetCandidate>();var held=new List<Hold>(candidates.Held);var changedAccounts=new HashSet<string>();
        // Worn sources have priority over old bag positions; existing target items always win.
        foreach(var source in candidates.Items.OrderBy(c=>c.SourceLocation==3?0:1).ThenBy(c=>c.SourceUid))
        {
            Guid uid=source.Ordinary?.InstanceId??source.Special!.InstanceId;
            if(known.Contains(uid)){held.Add(new(source.SourceUid,"UID already registered in target; no regrant"));continue;}
            if(!characters.TryGetValue(source.CharacterId,out var character)||Utf8(character,"account")!=source.Account)
            {held.Add(new(source.SourceUid,"Target character missing or account differs"));continue;}
            var account=accounts[source.Account];var changes=source.Adjustments.ToList();
            var context=new LocalAssetsSnapshot(Guid.Empty,0,source.CharacterId,Number(character,"revision"),[])
                {BagExpansion=(ushort)Number(character,"bag_expansion"),PersonalCargoCapacity=(ushort)Number(character,"personal_capacity_100"),AccountCargoCapacity=(ushort)Number(account,"cargo_capacity")};
            bool Free(byte list,ushort slot)=>!occupied.Contains((Owner(source,list),list,slot));
            var destinations=new List<(byte List,ushort Slot)>();
            if(source.Ordinary is {} item)
            {
                bool Can(byte list,ushort slot)
                {
                    if(!Free(list,slot))return false;
                    if(list==3&&(!LocalItemRules.WearSlot(item with {Location=list,Slot=slot})||Number(character,"level")<item.Template.MinimumLevel
                        ||!LocalItemRules.PermitsJob(item.Template.UsableJobs,(byte)Number(character,"job"))))return false;
                    if(list==0&&slot>LocalItemRules.BagLastSlot(item,context))return false;
                    return LocalItemRules.Position(item with {Location=list,Slot=slot},context);
                }
                destinations.Add((source.SourceLocation,source.SourceSlot));
                if(source.SourceLocation==12)for(ushort s=0;s<context.AccountCargoCapacity;s++)destinations.Add((12,s));
                else
                {
                    byte list=item.Template.PetConsumable?(byte)7:LocalMedalInventory.Owns(item.Template)?(byte)38:item.Template.AccountCommonInventory?(byte)45:item.Template.FateCollection?(byte)44:(byte)0;
                    for(ushort s=0;s<=360;s++)destinations.Add((list,s));
                    for(ushort s=0;s<context.PersonalCargoCapacity;s++)destinations.Add((2,s));
                    // The target's dedicated extended cargo is a supported existing container.
                    for(ushort s=0;s<LocalItemRules.ExtendedPersonalCargoCapacity;s++)destinations.Add((LocalItemRules.ExtendedPersonalCargoLocation,s));
                }
                var dest=destinations.FirstOrDefault(d=>Can(d.List,d.Slot),(List:(byte)255,Slot:(ushort)65535));
                if(dest.List==255)
                {
                    var mailbox=JsonSerializer.Deserialize<LocalGameplayProfile>(Blob(character,"gameplay_json"))!.Mailbox;
                    int current=mailbox.Mails.Sum(m=>!m.Deleted?Math.Max(1,m.Attachments.Count(a=>!a.Claimed)):0)+placed.Count(c=>c.CharacterId==source.CharacterId&&c.Mail);
                    if(current>=255||mailbox.Mails.Count(m=>!m.Deleted)>=100){held.Add(new(source.SourceUid,"Ordinary inventory and mailbox capacity exhausted; remaining part archived"));continue;}
                    item=item with {Location=LocalItemRules.BagLocation(item.Template),Slot=item.Template.FirstBagSlot};
                    changes.Add("Delivered complete overflow instance as unclaimed migration mail attachment");
                    insertions.Add(R("local_asset_uid_registry",("uid",uid.ToByteArray(bigEndian:true))));known.Add(uid);
                    placed.Add(source with {Ordinary=item,Mail=true,Adjustments=changes.ToArray()});continue;
                }
                if(dest!=(source.SourceLocation,source.SourceSlot))changes.Add($"Relocated {source.SourceLocation}:{source.SourceSlot}->{dest.List}:{dest.Slot}");
                item=item with {Location=dest.List,Slot=dest.Slot};LocalItemRules.Validate(item,context);
                AddAsset(insertions,item,source.Account,LocalItemRules.SharedLocation(item.Location)?null:source.CharacterId);
                if(LocalItemRules.SharedLocation(item.Location))changedAccounts.Add(source.Account);
                placed.Add(source with {Ordinary=item,Adjustments=changes.ToArray()});occupied.Add((Owner(source,dest.List),dest.List,dest.Slot));
            }
            else
            {
                var itemSpecial=source.Special!;var state=special[source.CharacterId];
                ushort expansion=Math.Max(state.AvatarExpansion,candidates.AvatarExpansions[source.CharacterId]);
                if(expansion>360||expansion%8!=0)throw new InvalidDataException("Imported avatar expansion invalid");
                var bag=LocalSpecialAssetsRules.Bag(itemSpecial.Template.Kind,expansion);
                bool Can(byte list,ushort slot)
                {
                    if(!Free(list,slot))return false;
                    if(list==3)return LocalSpecialAssetsRules.FitsWornSlot(itemSpecial.Template,slot)&&Number(character,"level")>=itemSpecial.Template.MinimumLevel
                        &&LocalItemRules.PermitsJob(itemSpecial.Template.UsableJobs,(byte)Number(character,"job"))
                        &&(itemSpecial.Rune is null||state.Items.All(r=>r.Location!=3||r.Template.Rune?.SkillIndex!=itemSpecial.Template.Rune!.SkillIndex));
                    // Socketed runes are returned to their bag, avoiding partial equipment dependencies.
                    return list==bag.List&&slot>=bag.First&&slot<=bag.Last;
                }
                destinations.Add((source.SourceLocation,source.SourceSlot));
                for(ushort s=bag.First;s<=bag.Last;s++)destinations.Add((bag.List,s));
                var dest=destinations.FirstOrDefault(d=>Can(d.List,d.Slot),(List:(byte)255,Slot:(ushort)65535));
                if(dest.List==255&&itemSpecial.Avatar is not null)
                {
                    while(dest.List==255&&expansion<360)
                    {
                        expansion+=8;bag=LocalSpecialAssetsRules.Bag(itemSpecial.Template.Kind,expansion);
                        dest=Enumerable.Range(bag.First,bag.Last-bag.First+1).Select(s=>(List:bag.List,Slot:(ushort)s))
                            .FirstOrDefault(d=>Can(d.List,d.Slot),(List:(byte)255,Slot:(ushort)65535));
                    }
                    if(dest.List!=255)changes.Add("Avatar capacity rounded up to target stage to accommodate existing source assets");
                }
                if(dest.List==255){held.Add(new(source.SourceUid,"No free compatible special container"));continue;}
                if(dest!=(source.SourceLocation,source.SourceSlot))changes.Add($"Relocated {source.SourceLocation}:{source.SourceSlot}->{dest.List}:{dest.Slot}");
                itemSpecial=itemSpecial with {Location=dest.List,Slot=dest.Slot};
                if(itemSpecial.Pet is {} pet)itemSpecial=itemSpecial with {Pet=pet with {NativeSerial=checked((uint)nextSerial++)}};
                state=state with {Items=state.Items.Add(itemSpecial),AvatarExpansion=expansion};LocalSpecialAssetsRules.Validate(state);special[source.CharacterId]=state;
                foreach(var identity in new[]{uid,LocalSpecialAssetsRules.DetailIdentity(itemSpecial)})
                {if(known.Contains(identity))throw new InvalidDataException("Special detail UID conflict");insertions.Add(R("local_asset_uid_registry",("uid",identity.ToByteArray(bigEndian:true))));known.Add(identity);}
                placed.Add(source with {Special=itemSpecial,Adjustments=changes.ToArray()});occupied.Add((Owner(source,dest.List),dest.List,dest.Slot));
            }
            known.Add(uid);
        }
        var updates=new List<AssetUpdate>();
        foreach(var id in placed.Select(c=>c.CharacterId).Distinct().Order())
        {
            var before=characters[id];var json=JsonNode.Parse(Blob(before,"gameplay_json"))!.AsObject();
            if(placed.Any(c=>c.CharacterId==id&&c.Special is not null))
            {
                var node=json["SpecialAssets"]!.AsObject();var items=node["Items"]!.AsArray();
                foreach(var item in placed.Where(c=>c.CharacterId==id&&c.Special is not null))items.Add(JsonSerializer.SerializeToNode(item.Special));
                node["AvatarExpansion"]=special[id].AvatarExpansion;
            }
            var mailed=placed.Where(c=>c.CharacterId==id&&c.Mail).ToArray();
            if(mailed.Length>0)
            {
                var mailbox=json["Mailbox"]!.AsObject();var mail=SupplementMail(snapshot.DatabaseId,id,mailed,candidates.PlannedAt);
                mailbox["Mails"]!.AsArray().Add(JsonSerializer.SerializeToNode(mail));
                mailbox["DeliveryReceipts"]![mail.DeliveryKey]=JsonSerializer.SerializeToNode(new LocalMailDeliveryReceipt(mail.Fingerprint,mail.MailId));
            }
            updates.Add(new(before,Replace(before,("revision",Number(before,"revision")+1),("gameplay_json",JsonSerializer.SerializeToUtf8Bytes(json)))));
        }
        foreach(string name in changedAccounts)
        {var before=accounts[name];updates.Add(new(before,Replace(before,("asset_revision",Number(before,"asset_revision")+1))));}
        if(nextSerial!=Number(serialRow,"next"))updates.Add(new(serialRow,Replace(serialRow,("next",nextSerial))));
        var plan=new AssetSupplement(Guid.NewGuid(),Hash(candidateBytes),candidates.PlannedAt,snapshot,insertions,updates,placed,held)
            {Release=candidates.FinalImport is {} op?new(op,candidates.OriginalPlanSha256,candidates.SourceSha256,candidates.ExportSha256):null};
        ValidateSupplement(plan);DurableJson(output,plan);
        Console.WriteLine(JsonSerializer.Serialize(new{Items=placed.Count,SourceItems=placed.Select(c=>c.SourceUid).Distinct().Count(),Kinds=placed.GroupBy(c=>c.SourceKind).ToDictionary(g=>g.Key,g=>g.Count()),Held=held.Count,
            Relocated=placed.Count(c=>c.Adjustments.Any(a=>a.StartsWith("Relocated"))),Sha256=Hash(File.ReadAllBytes(output))}));
    }

    private static void ValidateSupplement(AssetSupplement plan)
    {
        if(plan.Placed.Count==0)throw new InvalidDataException("Supplement has no new assets");
        if(plan.Release!=null)
        {
            if(plan.Snapshot.Rows.Any(r=>r.Table=="local_asset_uid_registry")||
                plan.Placed.Any(c=>!FinalKind(c.SourceKind)||c.Ordinary is { Template.WornSlot:13 }||
                    c.Ordinary is {Template.Kind:LocalItemKind.Stackable}||
                    c.Ordinary is {} asset&&FinalLevel(asset.Attributes.Reinforcement,asset.Attributes.AmplificationType)!=asset.Attributes.Reinforcement))
                throw new InvalidDataException("Release assets require a fresh candidate and eligible items only");
        }
        var ids=plan.Placed.Select(c=>c.Ordinary?.InstanceId??c.Special!.InstanceId).ToArray();
        if(ids.Any(id=>id==Guid.Empty)||ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("Repeated supplement UID");
        foreach(var update in plan.Updates)
        {
            var allowed=update.Before.Table switch{"local_entry_characters"=>new[]{"revision","gameplay_json"},"local_entry_accounts"=>["asset_revision"],"local_asset_sequences"=>["next"],_=>throw new InvalidDataException("Unapproved supplement update")};
            if(update.Before.Cells.Any(c=>!allowed.Contains(c.Name)&&c!=Field(update.After,c.Name)))throw new InvalidDataException("Supplement changes unrelated columns");
            if(update.Before.Table=="local_entry_characters")
            {
                ushort id=(ushort)Number(update.Before,"id");var old=JsonNode.Parse(Blob(update.Before,"gameplay_json"))!;var next=JsonNode.Parse(Blob(update.After,"gameplay_json"))!;
                var oldItems=old["SpecialAssets"]!["Items"]!.AsArray();var newItems=next["SpecialAssets"]!["Items"]!.AsArray();
                var added=plan.Placed.Where(c=>c.CharacterId==id&&c.Special is not null).Select(c=>c.Special!).ToArray();
                if(newItems.Count!=oldItems.Count+added.Length||oldItems.Where((r,i)=>!JsonNode.DeepEquals(r,newItems[i])).Any())throw new InvalidDataException("Existing special instance changed");
                for(int i=0;i<added.Length;i++)if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(added[i]),newItems[oldItems.Count+i]))throw new InvalidDataException("Added special detail differs");
                var profile=JsonSerializer.Deserialize<LocalGameplayProfile>(Blob(update.After,"gameplay_json"))!;LocalSpecialAssetsRules.Validate(profile.SpecialAssets);ValidateSkillProjection(profile);LocalMailboxRules.Validate(profile.Mailbox);
                var mailed=plan.Placed.Where(c=>c.CharacterId==id&&c.Mail).ToArray();
                if(mailed.Length>0)
                {
                    var mail=SupplementMail(plan.Snapshot.DatabaseId,id,mailed,plan.Created);var oldMails=old["Mailbox"]!["Mails"]!.AsArray();var newMails=next["Mailbox"]!["Mails"]!.AsArray();
                    if(newMails.Count!=oldMails.Count+1||oldMails.Where((r,i)=>!JsonNode.DeepEquals(r,newMails[i])).Any()||!JsonNode.DeepEquals(newMails[^1],JsonSerializer.SerializeToNode(mail)))throw new InvalidDataException("Existing mail or supplementary attachment changed");
                    newMails.RemoveAt(newMails.Count-1);next["Mailbox"]!["DeliveryReceipts"]!.AsObject().Remove(mail.DeliveryKey);
                }
                next["SpecialAssets"]!["Items"]=oldItems.DeepClone();next["SpecialAssets"]!["AvatarExpansion"]=old["SpecialAssets"]!["AvatarExpansion"]?.DeepClone();
                // Missing optional zero expansion is semantically unchanged, keep JSON shape in the planner.
                if(old["SpecialAssets"]!.AsObject().ContainsKey("AvatarExpansion")==false)next["SpecialAssets"]!.AsObject().Remove("AvatarExpansion");
                if(!JsonNode.DeepEquals(old,next)||Number(update.After,"revision")!=Number(update.Before,"revision")+1)throw new InvalidDataException("Unrelated gameplay or revision changed");
            }
        }
    }
    private static LocalMail SupplementMail(Guid databaseId,ushort character,AssetCandidate[] rows,long created)
    {
        string digest=Hash(J(rows));string key=$"95jp-supplement:{digest}";
        long Id(string suffix)=>LocalMailboxRules.StableId(databaseId+"/"+character+"/"+key+"/"+suffix);
        return new(Id("mail"),key,digest,"存档迁移","95JP 补导物品","背包容量不足的兼容物品，整理背包后领取。",0,checked((uint)created),
            rows.Select(c=>new LocalMailAttachment(Id(c.Ordinary!.InstanceId.ToString()),c.Ordinary)).ToImmutableArray());
    }
}
