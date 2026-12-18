using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// ResourceParameter is preserved from [tournament enemies]; its 300/600/900
// values have no verified time/weight interpretation in this implementation.
public sealed record LocalTournamentEnemy(uint Code,int ResourceParameter,string Name);
public sealed record LocalTournamentDefinition(uint ArenaMapId,byte BasisLevel,
    ImmutableArray<LocalTournamentEnemy> Enemies,uint RewardItem)
{
    public ImmutableArray<LocalTournamentEnemy> Bracket {get;init;}=[];
}

public sealed record LocalTournamentCardsCommand : SessionCommand;
public sealed record LocalTournamentClaimCommand(byte Group,byte Card) : SessionCommand;
public enum LocalTournamentStatus { Cards,Claimed,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalTournamentOutcome(LocalTournamentStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalDungeonState Run,byte Group=0,byte Card=0,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null?[Account,Assets]:[];
}

public sealed record LocalTournamentClaimInput(string Policy,Guid Owner,long Epoch,ushort Character,Guid Run,
    uint Dungeon,string ResourceHash,byte Group,byte Card,ImmutableArray<LocalRewardReceipt> Deaths,LocalAssetGrant Reward);
public sealed record LocalTournamentClaimResult(uint Item,uint Count);

public sealed record LocalTournamentSpec(
    uint DungeonId,
    uint ArenaMapId,
    byte MinimumLevel,
    byte BasisLevel,
    uint RewardItem,
    bool DisableExperience,
    byte DefaultDifficulty,
    byte MaxDifficulty)
{
    public bool AllowsDifficulty(byte difficulty)
        => DefaultDifficulty == MaxDifficulty ? difficulty == DefaultDifficulty : difficulty <= MaxDifficulty;
}

public static class LocalTournamentRules
{
    public const string Policy="local100-tournament-four-rounds-basis-level-fixed-material-v1";
    private static readonly int[] OpponentIndexes=[0,2,6,14];
    public static string ClaimKey(LocalDungeonState run)=>$"tournament-claim:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}";
    public static LocalTournamentSpec? TrySpec(uint dungeonId)=>dungeonId switch
    {
        123=>new(123,95265,75,75,3329,DisableExperience:true,DefaultDifficulty:2,MaxDifficulty:2),
        124=>new(124,95266,75,75,3323,DisableExperience:true,DefaultDifficulty:2,MaxDifficulty:2),
        100003298=>new(100003298,100008699,66,67,3329,DisableExperience:false,DefaultDifficulty:0,MaxDifficulty:3),
        100003299=>new(100003299,100008700,66,67,3323,DisableExperience:false,DefaultDifficulty:0,MaxDifficulty:3),
        120=>new(120,17100,69,72,3329,DisableExperience:false,DefaultDifficulty:2,MaxDifficulty:2),
        121=>new(121,17101,77,80,3323,DisableExperience:false,DefaultDifficulty:2,MaxDifficulty:3),
        _=>null
    };

    // Local server policy: shuffle all fifteen resource candidates, put the
    // player at leaf zero and advance the rightmost NPC in each other subtree.
    // The native client proves the four-round structure, not server selection.
    public static LocalDungeonDefinition Freeze(LocalDungeonDefinition definition,uint seed)
    {
        var tournament=definition.Tournament??throw new InvalidDataException("Missing tournament metadata");
        ValidateResource(definition,tournament);
        var bracket=tournament.Enemies.ToArray();var random=new Random(unchecked((int)seed));
        for(int i=bracket.Length-1;i>0;i--){int j=random.Next(i+1);(bracket[i],bracket[j])=(bracket[j],bracket[i]);}
        var monsters=OpponentIndexes.Select(i=>new LocalDungeonMonster(bracket[i].Code,tournament.BasisLevel,0)).ToImmutableArray();
        var room=new LocalDungeonRoom(0,0,tournament.ArenaMapId,monsters,0);
        return definition with {Start=room,Rooms=[room],Tournament=tournament with {Bracket=bracket.ToImmutableArray()}};
    }
    private static void ValidateResource(LocalDungeonDefinition definition,LocalTournamentDefinition tournament)
    {
        if(TrySpec(definition.Id) is not {} spec
            ||definition.MinimumLevel!=spec.MinimumLevel||!spec.AllowsDifficulty(definition.Difficulty)
            ||definition.BossX!=0||definition.BossY!=0||tournament.ArenaMapId!=spec.ArenaMapId
            ||tournament.RewardItem!=spec.RewardItem||tournament.BasisLevel!=spec.BasisLevel
            ||!definition.DisableDrops||definition.DisableExperience!=spec.DisableExperience||definition.UsesOrdinaryRewards
            ||definition.ResourceHash.Length!=64||!definition.ResourceHash.All(Uri.IsHexDigit)
            ||tournament.Enemies.IsDefault||tournament.Enemies.Length!=15
            ||tournament.Enemies.Any(e=>e.Code==0||string.IsNullOrWhiteSpace(e.Name)||e.ResourceParameter is not (300 or 600 or 900))
            ||tournament.Enemies.Select(e=>e.Code).Distinct().Count()!=15)
            throw new InvalidDataException("Tournament resource qualification is incomplete");
    }
    public static LocalTournamentDefinition Validate(LocalDungeonState run)
    {
        var definition=run.Definition??throw new InvalidDataException("No tournament run");
        var tournament=definition.Tournament??throw new InvalidDataException("No tournament plan");
        ValidateResource(definition,tournament);
        var room=run.Room??definition.Start;
        if(run.RunId==Guid.Empty||run.Gate!=16||run.ActorFirst<402||run.ActorFirst>ushort.MaxValue-4
            ||tournament.Bracket.IsDefault||tournament.Bracket.Length!=15
            ||!tournament.Bracket.OrderBy(e=>e.Code).SequenceEqual(tournament.Enemies.OrderBy(e=>e.Code))
            ||room.X!=0||room.Y!=0||room.MapId!=tournament.ArenaMapId||room.Monsters.Length!=4
            ||room.Companions.Length!=0||room.PassiveObjectCodes.Length!=0||definition.Rooms.Length!=1
            ||room!=definition.Start||definition.Rooms[0]!=definition.Start||room.Gates!=0
            ||room.Monsters.Where((m,i)=>m.Code!=tournament.Bracket[OpponentIndexes[i]].Code
                ||m.Level!=tournament.BasisLevel||m.Type!=0||!m.BlocksRoom||m.AiScriptIndex is not null||m.Dummy).Any())
            throw new InvalidDataException("Tournament actor plan differs from its frozen bracket");
        int count=run.DeadActors.Count;
        if(count>4||Enumerable.Range(0,count).Any(i=>!run.DeadActors.Contains(checked((ushort)(run.ActorFirst+i)))))
            throw new InvalidDataException("Tournament deaths are not a committed round prefix");
        return tournament;
    }
    public static void RequireNextDeath(LocalDungeonState run,ushort actor)
    {
        Validate(run);
        if(run.DeadActors.Count>=4||actor!=run.ActorFirst+run.DeadActors.Count)
            throw new InvalidDataException("Only the current tournament opponent may die");
    }
    public static bool Completed(LocalDungeonState run){Validate(run);return run.DeadActors.Count==4;}
    public static ImmutableArray<LocalRewardReceipt> Proof(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        Validate(run);
        var room=run.Room??run.Definition!.Start;
        if(!LocalEntryRules.Owns(account,run.Owner)||!run.Current(account)||!assets.Current(account)
            ||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||!run.DungeonCleared||!Completed(run)||!run.InitializedRooms.Contains((0,0))||!run.ClearedRooms.Contains((0,0)))
            throw new InvalidDataException("Tournament reward requires four committed wins in the current loaded run");
        var spec=TrySpec(run.Definition!.Id)??throw new InvalidDataException("Unknown tournament dungeon");
        var proof=ImmutableArray.CreateBuilder<LocalRewardReceipt>(4);long previous=0;
        for(int i=0;i<4;i++)
        {
            ushort actor=checked((ushort)(run.ActorFirst+i));
            var death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)];
            if(death.RoomCleared!=(i==3)||death.DungeonCleared!=(i==3)||!death.Drops.IsEmpty
                ||death.CleanupBossActor!=0||receipt.Revision<=previous||!receipt.Grants.IsEmpty
                ||(spec.DisableExperience&&(death.ExperienceAward!=0||death.Totals.Any(value=>value!=0)))
                ||i==3&&death.ClearElapsedMilliseconds!=run.ClearElapsedMilliseconds)
                throw new InvalidDataException("Tournament reward lacks ordered complete death receipts");
            previous=receipt.Revision;proof.Add(receipt);
        }
        return proof.MoveToImmutable();
    }
    public static LocalTournamentClaimInput RequireClaim(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var deaths=Proof(account,assets,run);
        var input=ReadClaimReceipt(account,assets,run.RunId,run.Definition!.Id);
        if(input.ResourceHash!=run.Definition.ResourceHash||JsonSerializer.Serialize(input.Deaths)!=JsonSerializer.Serialize(deaths))
            throw new InvalidDataException("Tournament claim differs from the current run's committed wins");
        return input;
    }
    public static LocalTournamentClaimInput ReadClaimReceipt(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Guid runId,uint dungeon)
    {
        if(!assets.Current(account)||account.Selected is null||runId==Guid.Empty||TrySpec(dungeon) is not {} spec)
            throw new InvalidDataException("Tournament claim has no current owner or run identity");
        string key=$"tournament-claim:v1:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected.Id}:{runId:N}";
        if(!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision)
            throw new InvalidDataException("Tournament claim has no permanent receipt");
        try
        {
            var input=JsonSerializer.Deserialize<LocalTournamentClaimInput>(receipt.Input)
                ??throw new InvalidDataException("Tournament claim input is absent");
            uint item=spec.RewardItem,map=spec.ArenaMapId;
            var reward=input.Reward;
            if(JsonSerializer.Serialize(input)!=receipt.Input||input.Policy!=Policy||input.Owner!=account.OwnerGuid||input.Epoch!=account.Epoch
                ||input.Character!=account.Selected.Id||input.Run!=runId||input.Dungeon!=dungeon||input.Group!=0||input.Card>1
                ||input.ResourceHash.Length!=64||!input.ResourceHash.All(Uri.IsHexDigit)||input.Deaths.IsDefault||input.Deaths.Length!=4
                ||reward is null||reward.Count!=1||reward.PreserveIdentity!=Guid.Empty||reward.Template.TemplateId!=item
                ||reward.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(reward.Template)
                ||reward.Template.CashPackage||reward.Template.CashPackageReward||reward.Attributes!=new LocalItemAttributes(0,0)
                ||reward.Raw119.IsDefault||reward.Raw119.Length!=119||reward.Raw119.Any(value=>value!=0)||reward.Detail.IsDefault||!reward.Detail.IsEmpty
                ||receipt.Result!=JsonSerializer.Serialize(new LocalTournamentClaimResult(item,1))
                ||receipt.Grants.IsDefault||receipt.Grants.Length!=1||receipt.Grants[0].TemplateId!=item
                ||receipt.Grants[0].Granted!=1||receipt.Grants[0].InstanceId==Guid.Empty)
                throw new InvalidDataException("Tournament permanent claim differs from its fixed material entitlement");
            long previous=0;ushort first=0;var codes=new HashSet<uint>();
            for(int i=0;i<4;i++)
            {
                var frozen=input.Deaths[i];
                if(!assets.Receipts.TryGetValue(frozen.Key,out var durable)||JsonSerializer.Serialize(frozen)!=JsonSerializer.Serialize(durable)
                    ||durable.Revision<=previous||durable.Revision>=receipt.Revision||!durable.Grants.IsEmpty)
                    throw new InvalidDataException("Tournament claim lacks its earlier durable win receipts");
                var death=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(durable.Input)
                    ??throw new InvalidDataException("Tournament win input is absent");
                var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(durable.Result)
                    ??throw new InvalidDataException("Tournament win result is absent");
                if(i==0)first=death.Actor;
                var report=new LocalDungeonDeathCommand(death.Actor,account.Selected.Id,Convert.FromBase64String(death.Body).ToImmutableArray())
                    {GmAuthorized=death.Source==LocalDungeonCombatRules.GmSource};
                if(!LocalDungeonCombatRules.SupportedDeathSource(death)||!LocalDungeonCombatRules.BodyMatches(report)
                    ||death.Account!=account.Account||death.OwnerGuid!=account.OwnerGuid||death.Epoch!=account.Epoch||death.Character!=account.Selected.Id
                    ||death.RunId!=runId||death.Dungeon!=dungeon||death.MazeIndex!=0||death.RoomX!=0||death.RoomY!=0||death.MapId!=map
                    ||death.Maps.IsDefault||!death.Maps.SequenceEqual(new[]{map})||death.ResourceHash!=input.ResourceHash
                    ||first<402||first>ushort.MaxValue-4||death.Actor!=first+i||death.Code==0||!codes.Add(death.Code)||death.Level!=spec.BasisLevel
                    ||death.Type!=0||!death.BlocksRoom||death.Dummy||death.AiScriptIndex is not null||death.CleanupBossActor!=0||death.CompanionActor!=0
                    ||result.Actor!=death.Actor||result.ExperienceAward!=death.ExperienceAward
                    ||(spec.DisableExperience&&(death.ExperienceAward!=0||result.Totals.Any(value=>value!=0)))
                    ||result.RoomCleared!=(i==3)||result.DungeonCleared!=(i==3)
                    ||result.Maps.IsDefault||!result.Maps.SequenceEqual(death.Maps)||result.Totals.IsDefault||result.Totals.Length!=4
                    ||result.Drops.IsDefault||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0)
                    throw new InvalidDataException("Tournament claim win proof differs from its complete frozen source");
                previous=durable.Revision;
            }
            return input;
        }
        catch(Exception error) when(error is JsonException or FormatException or ArgumentException)
        {throw new InvalidDataException("Tournament claim receipt is malformed",error);}
    }
}

public sealed class LocalTournamentExecutor(ILocalAssetsStore store,ILocalItemTemplates items,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalTournamentCardsCommand or LocalTournamentClaimCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Fail(LocalTournamentStatus status,string reason)=>new("LocalTournament",new LocalTournamentOutcome(status,account,assets,run,Reason:reason));
        try
        {
            if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
            // UI requests prove completion against durable receipts, including
            // exact replays; cached receipt-shaped objects are not authority.
            assets=await store.ReadAssetsAsync(account,token);
            var deaths=LocalTournamentRules.Proof(account,assets,run);
            if(command is LocalTournamentCardsCommand)
                return new("LocalTournament",new LocalTournamentOutcome(LocalTournamentStatus.Cards,account,assets,run));
            var claim=(LocalTournamentClaimCommand)command;
            // The native window has two cards per group. This server supplies
            // the same fixed material in both free cards, and no paid group.
            if(claim.Group!=0||claim.Card>1)throw new InvalidDataException("Tournament reward selection is unavailable");
            uint item=run.Definition!.Tournament!.RewardItem;
            var template=items.Get(item)??throw new InvalidDataException("Tournament reward template is unavailable");
            if(template.TemplateId!=item||template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template)
                ||template.CashPackage||template.CashPackageReward)
                throw new InvalidDataException("Tournament reward is not an ordinary material");
            var grant=new LocalAssetGrant(template,1,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
            string key=LocalTournamentRules.ClaimKey(run);
            string input=JsonSerializer.Serialize(new LocalTournamentClaimInput(LocalTournamentRules.Policy,run.Owner,run.Epoch,
                run.CharacterId,run.RunId,run.Definition.Id,run.Definition.ResourceHash,claim.Group,claim.Card,deaths,grant));
            string result=JsonSerializer.Serialize(new LocalTournamentClaimResult(item,1));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Result!=result||prior.Revision<=0||prior.Revision>assets.Revision
                    ||prior.Grants.IsDefault||prior.Grants.Length!=1||prior.Grants[0].TemplateId!=item
                    ||prior.Grants[0].Granted!=1||prior.Grants[0].InstanceId==Guid.Empty)
                    throw new InvalidDataException("Tournament selection conflicts with its permanent claim receipt");
                return new("LocalTournament",new LocalTournamentOutcome(LocalTournamentStatus.Replay,account,assets,run,claim.Group,claim.Card));
            }
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[grant],new(),new(key,input,result));
            var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected!,planned);
                var success=new CommandEffect("LocalTournament",new LocalTournamentOutcome(LocalTournamentStatus.Claimed,
                    write.ProposedAccount,write.ProposedAssets,run,claim.Group,claim.Card,true));
                return new("LocalTournament",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Fail(LocalTournamentStatus.PersistenceFailure,"Tournament claim rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail(LocalTournamentStatus.LeaseLost,"Tournament owner or revision was retired");}
        catch(LocalEntryPersistenceException ex){return Fail(LocalTournamentStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Fail(LocalTournamentStatus.Rejected,ex.Message);}
        catch(OverflowException){return Fail(LocalTournamentStatus.Rejected,"Tournament reward exceeds supported limits");}
    }
}
