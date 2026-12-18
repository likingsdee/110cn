using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalOculusBossDropProof(string Policy,long Week,DateTimeOffset ObservedAt,
    string EntryInput,uint BossMonster,string BaseHash,int FirstDrop,ImmutableArray<uint> Rounds)
{
    // Keep the original two-stack receipt JSON unchanged when read back.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte WeeklyOrdinal {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte WeeklyLimit {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOculusBossEquipmentPlan? Equipment {get;init;}
}
public sealed record LocalOculusBossDropPlan(LocalOculusBossDropProof Proof,
    ImmutableArray<LocalDungeonDropReward> Rewards,string Hash);

/// <summary>PVF weekly Boss allowance and one uniform total quantity draw.
/// The Boss allowance is distinct from the PVF free-card claim.</summary>
public static class LocalOculusBossDropRules
{
    public const uint TimeGuideStone=10312874;
    public const string Policy="OculusBossTimeGuide/PVF-weekly-limit;one-total;ground-max-five;stable-sha256-rejection/v4";
    public const string UnlimitedPolicy="OculusBossTimeGuide/unlimited-per-challenge;one-total;ground-max-five/v1";
    private const string DoubleRoundPolicy="OculusBossTimeGuide/PVF-weekly-limit;two-rounds;ground-max-five;stable-sha256-rejection/v3";
    private const string LegacyPolicy="OculusBossTimeGuide/CN20210914;user-authorized-uniform23-28;two-rounds;stable-sha256-rejection/v1";
    private const string PreviousPolicy="OculusBossTimeGuide/user-per-entry-uniform23-28;weekly-two;ground-max-five;stable-sha256-rejection/v2";
    private const string Prefix="oculus-boss-reward:week:100000007:";
    public static string Key(long week)=>Prefix+week.ToString(CultureInfo.InvariantCulture);
    public static string Key(long week,byte ordinal)=>Key(week)+":"+ordinal.ToString(CultureInfo.InvariantCulture);
    private static string Key(LocalOculusBossDropProof proof)=>proof.Policy==UnlimitedPolicy
        ?Key(proof.Week)+":challenge:"+Parse<LocalOculusEntryReceipt>(proof.EntryInput).RunId.ToString("N")
        :proof.Policy==LegacyPolicy?Key(proof.Week):Key(proof.Week,proof.WeeklyOrdinal);

    // The larger range remains readable only for the historical v1 policy;
    // current death proofs require the exact <=5 split of one total quantity.
    public static bool IsReward(LocalDungeonDropReward reward)=>reward is {Gold:0,QualitySeed:0,Durability:0,Mythology:null,StackCount:>=1 and <=5 or >=23 and <=28}
        &&reward.Template is {TemplateId:TimeGuideStone,Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176,
            MinimumLevel:1,UsableJobs:ushort.MaxValue,CashPackage:false,CashPackageReward:false,PvfGiftItem:false,
            AccountCommonInventory:false,FateCollection:false,ResourceExpiration:null,StackLimit:>=28} template
        &&LocalItemRules.ValidTemplate(template);

    public static LocalOculusBossDropPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalChannelState? channel,LocalOculusState? party,ILocalOculusCatalog catalog,LocalDungeonState run,
        LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster,Func<uint,LocalItemTemplate?> items,
        DateTimeOffset now,string baseHash,int firstDrop,Func<uint,uint>? random=null,ILocalOculusBossEquipmentCatalog? equipment=null)
    {
        // Other named encounters and unrelated dungeons never inherit this
        // dedicated final-Boss policy. Mode0 still needs its real entry party.
        if(!LocalOculusRewardRules.Supported(run.Definition!.Id))return null;
        if(party?.Current(account,channel)!=true||party.Mode is not (0 or 2 or 6)||party.Phase!=LocalOculusPhase.Running
            ||party.PartyId!=run.RunId||!run.Current(account))
            throw new InvalidDataException("Oculus Boss rewards require the current admitted party");
        var mode=LocalOculusLayoutRules.Resolve(catalog,party)
            ??throw new InvalidDataException("Oculus Boss reward mode is not prepared");
        if(monster.Code!=mode.Rules.BossMonsterId)return null;
        if(monster is not {Type:3,Dummy:false,BlocksRoom:true,AiScriptIndex:null}
            ||room.MapId!=mode.ClearMapId||room.X!=run.Definition.BossX||room.Y!=run.Definition.BossY
            ||mode.Rules.WeeklyBossRewardLimit is <1 or >127||mode.SourceHash!=party.SourceHash)
            throw new InvalidDataException("Oculus Boss reward differs from its prepared final encounter");
        int spawn=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(run.Phase!=LocalDungeonPhase.Ready||run.DungeonCleared||run.Room!=room||!run.InitializedRooms.Contains((room.X,room.Y))
            ||spawn<0||spawn>=room.Monsters.Length||room.Monsters[spawn]!=monster||run.DeadActors.Contains(actor)
            ||assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,actor)))
            throw new InvalidDataException("Oculus Boss reward requires its fresh loaded generated spawn");
        LocalAssetsRules.Validate(assets,account);
        LocalOculusSceneRules.Validate(account,assets,party,mode,run);
        _=LocalOculusEntryRules.ValidateRun(assets,account,party,mode,LocalOculusSceneRules.Admission(party,run));
        var entry=assets.Receipts[LocalOculusEntryRules.RunKey(run.RunId)];
        var admitted=Parse<LocalOculusEntryReceipt>(entry.Input);
        var ledger=ReadLedger(assets);
        // The admitted entry owns the reward week, including a clear that
        // crosses Thursday's reset. A new week is acquired by a new entry.
        long week=admitted.Week;
        byte used=ledger.Used.GetValueOrDefault(week);
        if(!mode.Rules.UnlimitedChallenges&&used>=mode.Rules.WeeklyBossRewardLimit||ledger.Runs.Contains(run.RunId))return null;
        var template=items(TimeGuideStone)??throw new InvalidDataException("Time Guide Stone template is not prepared");
        uint Draw(int round)
        {
            if(random is null)return StableCount(run.RunId,actor,admitted.ModeHash,template.ResourceHash,round);
            uint value=random(6);return value<6?23+value:throw new InvalidDataException("Oculus quantity draw exceeds its exclusive bound");
        }
        // The free-card double-reward list does not multiply this dedicated
        // per-clear material total. Roll once, then split that total into piles.
        ImmutableArray<uint> rounds=[Draw(0)];
        var rewards=rounds.SelectMany(count=>Split(count)).Select(count=>new LocalDungeonDropReward(0,template){StackCount=count}).ToImmutableArray();
        if(rewards.Any(reward=>!IsReward(reward)))throw new InvalidDataException("Oculus Boss material template or stack is unsupported");
        var gear=equipment?.Plan(run.RunId,actor);
        if(gear is not null){LocalOculusBossEquipmentRules.Validate(gear);if(gear.Reward is {} reward)rewards=rewards.Add(reward);}
        var proof=new LocalOculusBossDropProof(mode.Rules.UnlimitedChallenges?UnlimitedPolicy:Policy,week,now.ToUniversalTime(),entry.Input,monster.Code,baseHash,firstDrop,rounds)
            {WeeklyOrdinal=mode.Rules.UnlimitedChallenges?(byte)0:checked((byte)(used+1)),WeeklyLimit=checked((byte)mode.Rules.WeeklyBossRewardLimit),Equipment=gear};
        string hash=Hash(proof.Policy,baseHash,admitted.ModeHash,template.ResourceHash);
        return new(proof,rewards,gear is null?hash:LocalAwakeningMaterialDropRules.CombineHash(hash,gear.Hash));
    }

    // Add a mirror of the complete death receipt to the same prepared asset
    // change. No inventory UID is allocated until ordinary ground pickup.
    public static LocalAssetsSnapshot Attach(LocalAssetsSnapshot assets,string deathKey,LocalOculusBossDropProof? proof)
        =>proof is null?assets:LocalReceiptChanges.Add(assets,assets.Receipts[deathKey] with {Key=Key(proof)});

    public static LocalDungeonDeathReceiptResult ValidateCommitted(LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt)
    {
        if(result.OculusBossPolicy is not {} proof)
        {
            // Normal Oculus kills can also contain the independently qualified
            // awakening seal segment. Its complete source proof is validated by
            // the ordinary death reader after this Boss segment is separated.
            if(LocalOculusRewardRules.Supported(run.Definition!.Id)&&!result.Drops.IsEmpty
                &&(result.MaterialPolicy is null||result.Drops.Any(drop=>!LocalAwakeningMaterialDropRules.IsSealReward(drop.Reward))))
                throw new InvalidDataException("Oculus ground reward lacks its dedicated Boss qualification");
            // A non-Oculus dungeon may legitimately carry the same PVF time
            // guide item from its [difficulty dropitem list]. Only an
            // unqualified time-guide row in one of the three Oculus modes is
            // evidence of a malformed dedicated Boss receipt.
            if(LocalOculusRewardRules.Supported(run.Definition!.Id)
                &&result.Drops.Any(drop=>drop.Reward.Template?.TemplateId==TimeGuideStone
                    &&!drop.Reward.PvfDungeonReward))
                throw new InvalidDataException("Time Guide Stone ground reward lacks its Boss qualification");
            return result;
        }
        if(!LocalOculusRewardRules.Supported(run.Definition!.Id)||room.X!=run.Definition.BossX||room.Y!=run.Definition.BossY
            ||run.Definition.UsesOrdinaryRewards||input.Code!=proof.BossMonster)
            throw new InvalidDataException("Oculus Boss reward is outside its frozen final encounter");
        _=ReadLedger(assets);
        if(!assets.Receipts.TryGetValue(Key(proof),out var marker)||!SameReceipt(marker,receipt)
            ||marker.Key!=Key(proof))
            throw new InvalidDataException("Oculus Boss ground reward lacks its jointly committed weekly allowance");
        return result with {Drops=result.Drops.Take(proof.FirstDrop).ToImmutableArray(),DropRuleHash=proof.BaseHash,OculusBossPolicy=null};
    }

    private sealed class Ledger
    {
        public Dictionary<long,byte> Used {get;}=[];
        public HashSet<Guid> Runs {get;}=[];
    }

    private static Ledger ReadLedger(LocalAssetsSnapshot assets)
    {
        var ledger=new Ledger();var markers=new HashSet<string>(StringComparer.Ordinal);long revision=0,latest=0;
        foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)
            &&pair.Value.Result.Contains("\"OculusBossPolicy\"",StringComparison.Ordinal)).OrderBy(pair=>pair.Value.Revision))
        {
            var death=pair.Value;
            var input=Parse<LocalDungeonDeathReceiptInput>(death.Input);
            var result=Parse<LocalDungeonDeathReceiptResult>(death.Result);
            var proof=result.OculusBossPolicy??throw new InvalidDataException("Oculus Boss weekly marker has no frozen reward");
            string deathKey=$"dungeon-death:{input.RunId:N}:{input.MazeIndex}:{input.RoomX}:{input.RoomY}:{input.Actor}";
            string counter=Key(proof);
            byte used=ledger.Used.GetValueOrDefault(proof.Week);
            bool legacy=proof.Policy==LegacyPolicy,unlimited=proof.Policy==UnlimitedPolicy;
            byte limit=legacy?(byte)1:proof.Policy==PreviousPolicy?(byte)2:proof.WeeklyLimit;
            if(pair.Key!=deathKey||death.Key!=pair.Key||death.Revision<=revision||death.Revision>assets.Revision
                ||!assets.Receipts.TryGetValue(counter,out var marker)||!SameReceipt(marker,death)||marker.Key!=counter
                ||!markers.Add(counter)||!ledger.Runs.Add(input.RunId)
                ||legacy&&(used!=0||proof.WeeklyOrdinal!=0||proof.WeeklyLimit!=0)
                ||!legacy&&!unlimited&&(proof.Policy is not (Policy or DoubleRoundPolicy or PreviousPolicy)||limit is <1 or >127||used>=limit||proof.WeeklyOrdinal!=used+1)
                ||unlimited&&(proof.WeeklyOrdinal!=0||limit is <1 or >127)
                ||JsonSerializer.Serialize(input)!=death.Input||!LocalOculusRewardJson.Matches(result,death.Result))
                throw new InvalidDataException("Oculus Boss weekly marker differs from its unique complete committed death");
            ValidateProof(assets,input,result,death,latest);
            if(!unlimited)ledger.Used[proof.Week]=legacy?(byte)1:proof.WeeklyOrdinal;
            latest=Math.Max(latest,proof.Week);revision=death.Revision;
        }
        if(assets.Receipts.Keys.Any(key=>key.StartsWith(Prefix,StringComparison.Ordinal)&&!markers.Contains(key)))
            throw new InvalidDataException("Oculus Boss allowance has an orphan or unsupported weekly marker");
        return ledger;
    }

    private static void ValidateProof(LocalAssetsSnapshot assets,LocalDungeonDeathReceiptInput input,
        LocalDungeonDeathReceiptResult result,LocalRewardReceipt death,long latest)
    {
        var proof=result.OculusBossPolicy??throw new InvalidDataException("Oculus Boss proof is absent");
        bool legacy=proof.Policy==LegacyPolicy,unlimited=proof.Policy==UnlimitedPolicy;
        int rounds=proof.Policy is LegacyPolicy or DoubleRoundPolicy?2:1;
        _=LocalOculusEntryRules.Periods(proof.ObservedAt);
        var entry=Parse<LocalOculusEntryReceipt>(proof.EntryInput);
        bool source=input.Source==LocalDungeonCombatRules.Source&&input.Version==LocalDungeonCombatRules.Version
            ||input.Source==LocalDungeonCombatRules.GmSource&&input.Version==LocalDungeonCombatRules.GmVersion;
        ImmutableArray<byte> body;
        try{body=Convert.FromBase64String(input.Body).ToImmutableArray();}
        catch(Exception error) when(error is FormatException or ArgumentNullException)
        {throw new InvalidDataException("Oculus Boss death report is malformed",error);}
        if(body.Length<74||!LocalDungeonCombatRules.BodyMatches(new(input.Actor,input.Character,body))
            ||!LocalDungeonCombatRules.SupportedDeathSource(input)
            ||input.Source==LocalDungeonCombatRules.GmSource&&(body.Length!=74||body[30]!=0)
            ||BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..])!=input.Character)
            throw new InvalidDataException("Oculus Boss death report changed its complete attributed source");
        if(proof.Policy is not (Policy or UnlimitedPolicy or DoubleRoundPolicy or LegacyPolicy or PreviousPolicy)
            ||proof.Policy==PreviousPolicy&&proof.WeeklyLimit!=0
            ||(proof.Policy is Policy or UnlimitedPolicy or DoubleRoundPolicy)&&proof.WeeklyLimit is <1 or >127
            ||!source||input.CleanupBossActor!=0||input.CompanionActor!=0||input.ScriptTerminal is not null
            ||input.Type!=3||input.Dummy||input.AiScriptIndex is not null||!input.BlocksRoom||input.Code!=proof.BossMonster
            ||input.Code==0||result.Actor!=input.Actor||input.Actor is <402 or ushort.MaxValue
            ||entry.Mode is not (0 or 2 or 6)||entry.Dungeon!=input.Dungeon||entry.RunId!=input.RunId
            ||input.Dungeon!=(entry.Mode==0?100000007U:entry.Mode==2?400000389U:100002669U)
            ||entry.Owner!=input.OwnerGuid||entry.Epoch!=input.Epoch||entry.CharacterId!=input.Character||entry.CharacterId!=assets.CharacterId
            ||entry.ModeHash is not {Length:64}||!entry.ModeHash.All(Uri.IsHexDigit)
            ||!assets.Receipts.TryGetValue(LocalOculusEntryRules.RunKey(input.RunId),out var admission)
            ||admission.Input!=proof.EntryInput||admission.Result!="admitted"||admission.Revision<=0||admission.Revision>=death.Revision
            ||entry.Policy is not (LocalOculusEntryRules.Policy or LocalOculusEntryRules.UnlimitedPolicy or "OfficialSharedOculusEntryCnSchedule/v1")
            ||unlimited!=(entry.Policy==LocalOculusEntryRules.UnlimitedPolicy)
            ||JsonSerializer.Serialize(entry)!=proof.EntryInput
            ||proof.ObservedAt.Offset!=TimeSpan.Zero||proof.FirstDrop<0||proof.Rounds.IsDefault||proof.Rounds.Length!=rounds
            ||proof.Rounds.Any(count=>count is <23 or >28)
            ||(legacy?proof.Week!=Math.Max(latest,Math.Max(entry.Week,LocalOculusEntryRules.Periods(proof.ObservedAt).Week)):proof.Week!=entry.Week)
            ||result.Drops.IsDefault||result.Drops.Take(proof.FirstDrop).Any(drop=>drop.Reward.Template?.TemplateId==TimeGuideStone))
            throw new InvalidDataException("Oculus Boss reward differs from its frozen admission, source or quantity policy");
        var quantities=legacy?proof.Rounds:proof.Rounds.SelectMany(count=>Split(count)).ToImmutableArray();
        var gear=proof.Equipment;
        if(gear is not null)
        {
            if(proof.Policy is not (Policy or UnlimitedPolicy or DoubleRoundPolicy))throw new InvalidDataException("Historical Boss policy cannot carry a new equipment draw");
            LocalOculusBossEquipmentRules.Validate(gear);
        }
        if(result.Drops.Length!=proof.FirstDrop+quantities.Length+(gear?.Reward is null?0:1))
            throw new InvalidDataException("Oculus Boss ground rows differ from the complete frozen quantity split");
        for(int i=0;i<quantities.Length;i++)
        {
            var drop=result.Drops[proof.FirstDrop+i];
            if(!IsReward(drop.Reward)||drop.Reward.StackCount!=quantities[i]||drop.MonsterActor!=input.Actor
                ||drop.OwnerActorKey!=input.Character||drop.RoomX!=input.RoomX||drop.RoomY!=input.RoomY
                ||drop.ObjectKey!=LocalDungeonDropRules.ObjectKey(input.Actor,proof.FirstDrop+i)
                ||drop.DeathKey!=death.Key||drop.SceneSlot is 0 or ushort.MaxValue)
                throw new InvalidDataException("Oculus Boss round differs from its frozen ground material and quantity");
        }
        var material=result.Drops[proof.FirstDrop].Reward.Template!;
        string hash=Hash(proof.Policy,proof.BaseHash,entry.ModeHash,material.ResourceHash);
        if(gear is not null)hash=LocalAwakeningMaterialDropRules.CombineHash(hash,gear.Hash);
        if(gear?.Reward is {} equipmentReward)
        {
            int index=proof.FirstDrop+quantities.Length;var drop=result.Drops[index];
            if(drop.Reward!=equipmentReward||drop.ObjectKey!=LocalDungeonDropRules.ObjectKey(input.Actor,index)
                ||drop.MonsterActor!=input.Actor||drop.OwnerActorKey!=input.Character||drop.RoomX!=input.RoomX||drop.RoomY!=input.RoomY
                ||drop.DeathKey!=death.Key||drop.SceneSlot is 0 or ushort.MaxValue)
                throw new InvalidDataException("Boss equipment differs from its frozen committed selection");
        }
        if(result.Drops.Skip(proof.FirstDrop).Take(quantities.Length).Any(drop=>drop.Reward.Template!=material)
            ||hash!=result.DropRuleHash)
            throw new InvalidDataException("Oculus Boss reward changed its prepared material or rule provenance");
    }

    private static bool SameReceipt(LocalRewardReceipt a,LocalRewardReceipt b)=>a.Input==b.Input&&a.Result==b.Result
        &&a.Revision==b.Revision&&!a.Grants.IsDefault&&!b.Grants.IsDefault&&a.Grants.SequenceEqual(b.Grants);
    private static ImmutableArray<uint> Split(uint total)
    {
        var result=ImmutableArray.CreateBuilder<uint>();
        while(total>0){uint count=Math.Min(5U,total);result.Add(count);total-=count;}
        return result.ToImmutable();
    }
    private static uint StableCount(Guid run,ushort actor,string modeHash,string itemHash,int round)
    {
        // Rejection sampling avoids modulo bias. Independent round domains and
        // the server-created run identity keep a rolled-back death unchanged.
        string seed=Policy+"\n"+run.ToString("N")+"\n"+actor.ToString(CultureInfo.InvariantCulture)
            +"\n"+modeHash+"\n"+itemHash+"\n"+round.ToString(CultureInfo.InvariantCulture);
        for(int block=0;block<16;block++)
            foreach(byte value in SHA256.HashData(Encoding.UTF8.GetBytes(seed+"\n"+block.ToString(CultureInfo.InvariantCulture))))
                if(value<252)return 23U+value%6U;
        throw new InvalidDataException("Oculus stable quantity draw exhausted its bounded rejection budget");
    }
    private static string Hash(string policy,string prefix,string mode,string item)=>LocalAwakeningMaterialDropRules.CombineHash(prefix,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(policy+"\n"+mode+"\n"+item))));
    private static T Parse<T>(string value)
    {
        try{return JsonSerializer.Deserialize<T>(value)??throw new InvalidDataException("Oculus Boss receipt is absent");}
        catch(JsonException error){throw new InvalidDataException("Oculus Boss receipt is malformed",error);}
    }
}
