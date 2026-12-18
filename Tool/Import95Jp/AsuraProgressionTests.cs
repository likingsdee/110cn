using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private static async Task TestGiftProgression(Profile profile,MySqlWriteLease lease,AsuraPlan gift,GiftProgressionCatalog catalog,CancellationToken token)
    {
        ushort first=gift.Recipients[0].CharacterId;
        // Model legitimate progress after the original gift, including fields unknown to this tool.
        using(var write=await lease.BeginWriteAsync(token,operation:"SeedGiftProgressionPreservation"))
        {
            var rows=await MaterialRows(write.Connection,write.Transaction,"local_entry_characters","*","id=@p0",[first],token);
            var node=JsonNode.Parse(Blob(rows.Single(),"gameplay_json"))!.AsObject();
            node["FutureModule"]=JsonNode.Parse("{\"Nested\":[3,2,1],\"Text\":\"保留\"}");
            var quests=node["Quests"]!.AsObject();quests["FutureQuestData"]=JsonNode.Parse("{\"keep\":true}");
            quests["Cleared"]!["29999"]=2;quests["Cleared"]!["29997"]=0;
            var active=JsonSerializer.SerializeToNode(new LocalActiveQuest(new string('A',64),[5],ImmutableHashSet<string>.Empty))!.AsObject();
            active["FutureObjective"]=7;quests["Active"]!["29998"]=active;
            quests["Active"]!["21284"]=JsonSerializer.SerializeToNode(new LocalActiveQuest(catalog.Quests.PastQuests.Single(q=>q.Id==21284).Hash,[],ImmutableHashSet<string>.Empty));
            node["Progression"]!["Sp"]=3;
            using var q=new MySqlCommand("UPDATE local_entry_characters SET name=@name,name_key=@key,revision=revision+1,gameplay_json=@json WHERE id=@id",write.Connection,write.Transaction);
            q.Parameters.AddWithValue("@name","玩家已改名");q.Parameters.AddWithValue("@key",Bytes(LocalEntryRules.NameKey("玩家已改名")));
            q.Parameters.AddWithValue("@json",JsonSerializer.SerializeToUtf8Bytes(node));q.Parameters.AddWithValue("@id",first);await q.ExecuteNonQueryAsync(token);write.Commit();
        }
        var factory=new MySqlConnectionFactory(profile.ConnectionString,profile.Database,profile.ServerUuid);
        GiftProgressSnapshot before;
        await using(var db=await factory.OpenAsync(token))before=await ReadGiftProgressSnapshot(profile,gift.Operation,db,null,token);
        var plan=PlanGiftProgress(before,catalog,Guid.NewGuid(),gift.Blueprint.PvfSha256,token);byte[] bytes=J(plan);
        if(plan.Updates.Count!=gift.Recipients.Count)throw new Exception("Old gift did not require mainline and slots repair");
        var firstUpdate=plan.Updates.Single(u=>Number(u.Before,"id")==first);
        var originalNode=JsonNode.Parse(Blob(firstUpdate.Before,"gameplay_json"))!;var nextNode=JsonNode.Parse(Blob(firstUpdate.After,"gameplay_json"))!;
        if(!JsonNode.DeepEquals(originalNode["FutureModule"],nextNode["FutureModule"])||!JsonNode.DeepEquals(originalNode["Progression"],nextNode["Progression"])
            ||!JsonNode.DeepEquals(originalNode["Quests"]!["FutureQuestData"],nextNode["Quests"]!["FutureQuestData"])
            ||!JsonNode.DeepEquals(originalNode["Quests"]!["Active"]!["29998"],nextNode["Quests"]!["Active"]!["29998"])
            ||nextNode["Quests"]!["Cleared"]!["29999"]!.GetValue<int>()!=2||nextNode["Quests"]!["Active"]!["21284"] is not null)
            throw new Exception("Repair overwrote unrelated progress, choices or unknown JSON");
        foreach(var update in plan.Updates)
        {
            var gameplay=JsonSerializer.Deserialize<LocalGameplayProfile>(Blob(update.After,"gameplay_json"))!;
            if(LocalEquipmentSlotRules.UnlockMask(gameplay.Quests)!=0x13||gameplay.Quests.Cleared.GetValueOrDefault((ushort)21284)==0
                ||!PatchGiftProgressionJson(update.After,catalog,token).AsSpan().SequenceEqual(Blob(update.After,"gameplay_json")))
                throw new Exception("Mainline, slots or zero-change byte preservation failed");
        }
        using(var write=await lease.BeginWriteAsync(token,operation:"TestGiftProgressionStaleAndOwner"))
        {
            using(var q=new MySqlCommand("UPDATE local_entry_characters SET revision=revision+1 WHERE id=@id",write.Connection,write.Transaction))
            {q.Parameters.AddWithValue("@id",first);await q.ExecuteNonQueryAsync(token);}
            try{SameGiftProgress(before,await ReadGiftProgressSnapshot(profile,gift.Operation,write.Connection,write.Transaction,token),false);throw new Exception("Stale gift snapshot accepted");}catch(InvalidDataException){}
            using(var q=new MySqlCommand("UPDATE local_entry_characters SET account=@account WHERE id=@id",write.Connection,write.Transaction))
            {q.Parameters.AddWithValue("@id",first);q.Parameters.AddWithValue("@account",Bytes("cloud:2"));await q.ExecuteNonQueryAsync(token);}
            try{await ReadGiftProgressSnapshot(profile,gift.Operation,write.Connection,write.Transaction,token);throw new Exception("Moved gift owner accepted");}catch(InvalidDataException){}
        }
        bool failed=false;
        try
        {
            using var write=await lease.BeginWriteAsync(token,operation:"TestGiftProgressionAtomicRollback");
            await WriteGiftProgress(write.Connection,write.Transaction,plan,bytes,true,token);write.Commit();
        }
        catch(MySqlException e)when(e.SqlState=="45000"){failed=true;}
        if(!failed)throw new Exception("Gift progression SQL failure was not injected");
        await using(var db=await factory.OpenAsync(token))
        {
            SameGiftProgress(before,await ReadGiftProgressSnapshot(profile,gift.Operation,db,null,token),false);
            if(await ReadFoundation(db,null,"110cn-asura-progress-plan:"+plan.Operation,token) is not null)throw new Exception("Rollback leaked progression receipt");
        }
        var lost=new IOException("Synthetic gift progression lost COMMIT response");
        try
        {
            using var write=await lease.BeginWriteAsync(token,operation:"TestGiftProgressionLostCommit");
            await WriteGiftProgress(write.Connection,write.Transaction,plan,bytes,false,token);
            write.Commit(()=>{write.Transaction.Commit();throw lost;});throw new Exception("Lost COMMIT was not injected");
        }
        catch(IOException e)when(ReferenceEquals(e,lost)){}
        await using(var db=await factory.OpenAsync(token,dedicated:true))
        {
            var actual=await ReadGiftProgressSnapshot(profile,gift.Operation,db,null,token);SameGiftProgress(before,actual,true,plan);
            if(await ReadFoundation(db,null,"110cn-asura-progress-plan:"+plan.Operation,token) is not byte[] receipt||!receipt.AsSpan().SequenceEqual(GiftProgressGlobalReceipt(plan,bytes)))
                throw new Exception("Lost COMMIT recovery receipt differs");
            if(PlanGiftProgress(actual,catalog,Guid.NewGuid(),plan.PvfSha256,token).Updates.Count!=0)throw new Exception("Repeated repair changed the gifted characters");
        }
        var store=new MySqlStateStore(lease);await store.InitializeAsync(token);await store.InitializeLocalEntryAsync(token);
        foreach(var recipient in gift.Recipients)
        {
            Guid owner=Guid.NewGuid();
            try
            {
                using var login=await store.PrepareLoginAsync(owner,recipient.Account,token);var character=login.Proposed.Characters.Single(c=>c.Id==recipient.CharacterId);
                if(LocalEquipmentSlotRules.UnlockMask(character.Gameplay.Quests)!=0x13||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21284)==0)
                    throw new Exception("Official gifted character cold read lost mainline or special slots");
                login.Commit();
            }
            finally{await store.ReleaseOwnerAsync(owner,token);}
        }
        Console.WriteLine("PASS real MySQL gift progression: scoped mainline/slots, preserved choices/assets/unknown JSON, stale and owner rejection, SQL rollback, uncertain COMMIT, permanent deduplication, official cold read");
    }
}
