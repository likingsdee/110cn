using System.Collections.Immutable;

namespace Serve100.Game;

// Server clock metadata is not the native N105 evolution discriminator (ModeFlag).
public enum LocalPetClockMode { Paused, Recovering, Spending }
public sealed record LocalPetSatietyClock(Guid Owner,long Epoch,long SinceMilliseconds,double Baseline,
    LocalPetClockMode Mode,uint SpendSeconds,uint RecoverSeconds,byte Maximum,string ResourceHash);
public sealed record LocalPetCareDefinition(uint TemplateId,string EquipmentHash,uint SpeciesId,string SpeciesHash,
    byte StartLevel,byte MaximumLevel,byte PermissionLevel,byte OverskillLevel,uint SpendSeconds,uint RecoverSeconds,
    byte MaximumSatiety,byte AutomaticFeedThreshold,string CommonHash);
public sealed record LocalPetFeedDefinition(LocalItemTemplate Source,byte MinimumPetLevel,uint CooldownMilliseconds,
    byte SatietyRecovery,uint NativeBuffSeconds,int NativeChargePercent);
public interface ILocalPetCareCatalog
{
    bool IsClient110 => false;
    LocalPetCareDefinition? GetPet(uint template);
    LocalPetFeedDefinition? GetFeed(uint template);
}
public sealed record LocalPetClockCommand(bool Pause=false):SessionCommand;
public sealed record LocalPetRuntimeClockEntry(byte PersistedSatiety,LocalPetSatietyClock? PersistedClock,LocalPetSatietyClock Clock);
public sealed record LocalPetRuntimeClockState(Guid Owner,long Epoch,ushort CharacterId,
    ImmutableDictionary<Guid,LocalPetRuntimeClockEntry> Clocks):IModuleState;
public sealed record LocalPetCarePlan(LocalCharacter Character,LocalAssetsSnapshot Assets,long Now,
    LocalPetClockMode Mode,bool Pause,LocalPotionUseCommand? Feed,ILocalPetCareCatalog Catalog,
    LocalChannelTownScene? TownScene=null,ImmutableDictionary<Guid,LocalPetSatietyClock>? RuntimeClocks=null);
public sealed record LocalPetCareOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,bool Apply=false,bool Failed=false):IModuleOutcome
{
    public LocalPetRuntimeClockState? RuntimeClock {get;init;}
    public string Status=>Apply?"Synchronized":"Unchanged";
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null
        ?(RuntimeClock is null?[Account,Assets]:[Account,Assets,RuntimeClock])
        :(RuntimeClock is null?[]:[RuntimeClock]);
}

public static class LocalPetCareRules
{
    public static void ValidateClock(LocalPetSatietyClock c)
    {
        if(c.Owner==Guid.Empty||c.Epoch<=0||c.SinceMilliseconds<=0||!double.IsFinite(c.Baseline)
            ||c.Baseline<0||c.Baseline>c.Maximum||c.Maximum is 0 or >100||c.SpendSeconds is 0 or >2147483
            ||c.RecoverSeconds is 0 or >2147483||!Enum.IsDefined(c.Mode)||c.ResourceHash is not {Length:64}
            ||!c.ResourceHash.All(Uri.IsHexDigit))throw new InvalidDataException("Pet clock is invalid");
    }
    public static double Value(LocalPetSatietyClock c,long now)
    {
        ValidateClock(c);
        double elapsed=Math.Max(0,now-c.SinceMilliseconds);
        // 03EB87A0 suppresses a spent amount below 0.5 (RVA07251CC8),
        // then retains the double. Do not round/reset on each ping.
        double spent=elapsed/(c.SpendSeconds*1000d);
        double delta=c.Mode switch {LocalPetClockMode.Spending=>-(spent<0.5?Math.Truncate(spent):spent),
            LocalPetClockMode.Recovering=>elapsed/(c.RecoverSeconds*1000d),_=>0};
        return Math.Clamp(c.Baseline+delta,0,c.Maximum);
    }
    // Called under the existing owner-release transaction; a newer owner is
    // fenced by that transaction. No offline duration is awarded on reconnect.
    public static LocalGameplayProfile Freeze(LocalGameplayProfile profile,Guid owner,long epoch,long now)
    {
        var state=profile.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        return profile with {SpecialAssets=state with {Items=state.Items.Select(row=>
        {
            if(row.Pet is not {SatietyClock:{} c} pet||c.Owner!=owner||c.Epoch!=epoch||c.Mode==LocalPetClockMode.Paused)return row;
            double value=Value(c,now);
            return row with {Pet=pet with {Satiety=(byte)value,SatietyClock=c with {Baseline=value,SinceMilliseconds=now,Mode=LocalPetClockMode.Paused}}};
        }).ToImmutableArray()}};
    }
    public static LocalPetClockMode Mode(LocalAccountSnapshot account,LocalDungeonState? run,LocalChannelTownScene? townScene=null)
    {
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)&&run?.CurrentSharedRoom(account)!=true
                &&!(run?.Current(account)==true&&run.Client110SpecialLobbyEntry)
            ||account.Selected is not {Gameplay.Initialized:true})return LocalPetClockMode.Paused;
        if(run is null||!run.Current(account)||run.Phase==LocalDungeonPhase.Selecting)return LocalPetClockMode.Recovering;
        // Only the ordinary loaded dungeon scene is qualified here. Special
        // cinematic/tournament modes retain their separate unverified boundary.
        if(run.InCinematicLayer||run.Definition?.Tournament is not null)return LocalPetClockMode.Paused;
        return run.Phase==LocalDungeonPhase.Ready||!run.InitializedRooms.IsEmpty
            ?LocalPetClockMode.Spending:LocalPetClockMode.Recovering;
    }
    public static LocalCharacter Advance(LocalAccountSnapshot account,ILocalPetCareCatalog catalog,long now,LocalPetClockMode mode,bool pause,
        ImmutableDictionary<Guid,LocalPetSatietyClock>? runtimeClocks=null)
    {
        if(now<=0||account.Selected is not {} character)throw new InvalidDataException("Pet clock lacks a selected owner or time");
        if(runtimeClocks is not null&&!catalog.IsClient110)throw new InvalidDataException("Runtime pet clocks are only supported on 110CN bridge");
        var state=character.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        // Artifact fill-point modifiers have a distinct native consumer. Never
        // silently use zero for an equipped, unverified modifier on 100-cap.
        bool artifacts=!catalog.IsClient110&&state.Items.Any(x=>x.Location==3&&x.Template.Kind==LocalSpecialItemKind.PetArtifact);
        var rows=state.Items.Select(row=>
        {
            if(row.Pet is not {} pet||catalog.GetPet(row.Template.TemplateId) is not {} rule)return row;
            if(rule.EquipmentHash!=row.Template.ResourceHash)throw new InvalidDataException("Pet care resource identity changed");
            var old=pet.SatietyClock;
            if(runtimeClocks is not null&&runtimeClocks.TryGetValue(row.InstanceId,out var runtimeClock))
            {
                ValidateClock(runtimeClock);
                if(runtimeClock.Owner!=account.OwnerGuid||runtimeClock.Epoch!=account.Epoch
                    ||runtimeClock.ResourceHash!=rule.CommonHash||runtimeClock.SpendSeconds!=rule.SpendSeconds
                    ||runtimeClock.RecoverSeconds!=rule.RecoverSeconds||runtimeClock.Maximum!=rule.MaximumSatiety)
                    throw new InvalidDataException("Runtime pet clock differs from its owner or resource");
                old=runtimeClock;
            }
            bool owned=old is not null&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch;
            if(owned&&old!.ResourceHash==rule.CommonHash&&(old.SpendSeconds!=rule.SpendSeconds||old.RecoverSeconds!=rule.RecoverSeconds||old.Maximum!=rule.MaximumSatiety))
                throw new InvalidDataException("Saved pet clock differs from its resource");
            double value=owned?Value(old!,now):pet.Satiety;
            var target=pause||row.Location!=3||row.Slot!=26||artifacts
                ||row.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000?LocalPetClockMode.Paused:mode;
            var clock=owned&&old!.Mode==target&&old.ResourceHash==rule.CommonHash?old:
                new LocalPetSatietyClock(account.OwnerGuid,account.Epoch,now,value,target,rule.SpendSeconds,rule.RecoverSeconds,rule.MaximumSatiety,rule.CommonHash);
            ValidateClock(clock);
            if(pet.Satiety==(byte)value&&Equals(pet.SatietyClock,clock))return row;
            return row with {Pet=pet with {Satiety=(byte)value,SatietyClock=clock}};
        }).ToImmutableArray();
        return character with {Gameplay=character.Gameplay with {SpecialAssets=state with {Items=rows}}};
    }
    public static LocalPetCarePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,ILocalPetCareCatalog catalog,
        long now,LocalPetClockMode mode,bool pause,LocalPotionUseCommand? feed=null,LocalChannelTownScene? townScene=null,
        ImmutableDictionary<Guid,LocalPetSatietyClock>? runtimeClocks=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var next=Advance(account,catalog,now,mode,pause,runtimeClocks);
        var planned=before;
        if(feed is not null)
        {
            var definition=catalog.GetFeed(feed.TemplateId)??throw new InvalidDataException("Feed resource is not verified");
            if(feed.List!=7||feed.Reserved!=0||feed.NativeReference==0||pause)throw new InvalidDataException("Feed request is not qualified");
            var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==7&&x.Slot==feed.Slot)
                ??throw new InvalidDataException("Feed source slot is empty");
            if(source.Template.TemplateId!=feed.TemplateId||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)
                ||!source.Template.PetConsumable||!LocalItemRules.Position(source,before)||source.InstanceId==Guid.Empty
                ||source.Count==0||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty
                ||LocalFixedExpirationPolicy.IsExpired(source,now/1000)
                ||!LocalItemRules.PermitsJob(source.Template.UsableJobs,next.Job)||next.Level<source.Template.MinimumLevel)
                throw new InvalidDataException("Feed source identity, lifetime or qualification changed");
            var target=next.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==26)
                ??throw new InvalidDataException("Feeding requires an equipped pet");
            var rule=catalog.GetPet(target.Template.TemplateId)??throw new InvalidDataException("Equipped pet care is not verified");
            var pet=target.Pet??throw new InvalidDataException("Equipped pet detail is absent");
            if(target.Attributes.Locked||(!catalog.IsClient110&&target.Attributes.Binding!=0)||pet.Level<definition.MinimumPetLevel||pet.Level>rule.MaximumLevel
                ||pet.Satiety>=rule.MaximumSatiety||pet.SatietyClock is not {} clock||(!catalog.IsClient110&&clock.Mode==LocalPetClockMode.Paused)
                ||definition.SatietyRecovery==0||definition.CooldownMilliseconds>int.MaxValue)
                throw new InvalidDataException("Equipped pet cannot be fed in this state");
            string key=$"item:{feed.TemplateId}";var cooldowns=next.Gameplay.PotionCooldowns;
            if(cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0)||cooldowns.GetValueOrDefault(key)>now)
                throw new InvalidDataException("Feed cooldown is active or invalid");
            cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
            if(definition.CooldownMilliseconds>0)
            {
                if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Consumable cooldown capacity is full");
                cooldowns=cooldowns.SetItem(key,checked(now+definition.CooldownMilliseconds));
            }
            // N103 sets an integer absolute value and restarts the native clock.
            byte filled=checked((byte)Math.Min(rule.MaximumSatiety,pet.Satiety+definition.SatietyRecovery));
            var changed=target with {Pet=pet with {Satiety=filled,SatietyClock=clock with {Baseline=filled,SinceMilliseconds=now}}};
            next=next with {Gameplay=next.Gameplay with {PotionCooldowns=cooldowns,SpecialAssets=next.Gameplay.SpecialAssets with
                {Items=next.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?changed:x).ToImmutableArray()}}};
            planned=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
        }
        return new(next,planned,now,mode,pause,feed,catalog,townScene,runtimeClocks);
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetCarePlan plan)
    {
        var expected=Plan(account,before,plan.Catalog,plan.Now,plan.Mode,plan.Pause,plan.Feed,plan.TownScene,plan.RuntimeClocks);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Pet care plan changes unrelated facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets,townScene:plan.TownScene);
    }
}

public sealed class LocalPetCareExecutor(ILocalAssetsStore store,ILocalPetCareCatalog catalog,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    private static ImmutableDictionary<Guid,LocalPetRuntimeClockEntry> ExtractClockEntries(LocalCharacter persisted,LocalCharacter advanced)
    {
        var persistedById=new Dictionary<Guid,(byte Satiety,LocalPetSatietyClock? Clock)>();
        foreach(var item in persisted.Gameplay.SpecialAssets.Items)
            if(item.Pet is {} pet)persistedById[item.InstanceId]=(pet.Satiety,pet.SatietyClock);
        var builder=ImmutableDictionary.CreateBuilder<Guid,LocalPetRuntimeClockEntry>();
        foreach(var item in advanced.Gameplay.SpecialAssets.Items)
            if(item.Pet?.SatietyClock is {} c&&persistedById.TryGetValue(item.InstanceId,out var p))
                builder[item.InstanceId]=new(p.Satiety,p.Clock,c);
        return builder.ToImmutable();
    }
    private static bool SameClockEntries(ImmutableDictionary<Guid,LocalPetRuntimeClockEntry>? a,ImmutableDictionary<Guid,LocalPetRuntimeClockEntry> b)
    {
        if(a is null||a.Count!=b.Count)return false;
        foreach(var pair in a)
            if(!b.TryGetValue(pair.Key,out var other)||!Equals(pair.Value,other))return false;
        return true;
    }
    private static bool SameSatietyValues(LocalSpecialAssetsState before,LocalSpecialAssetsState after)
    {
        if(before.Items.Length!=after.Items.Length)return false;
        for(int i=0;i<before.Items.Length;i++)
            if(before.Items[i].InstanceId!=after.Items[i].InstanceId||before.Items[i].Pet?.Satiety!=after.Items[i].Pet?.Satiety)
                return false;
        return true;
    }
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var feed=command as LocalPotionUseCommand;var sync=command as LocalPetClockCommand;
        if(sync is null&&(feed is null||catalog.GetFeed(feed.TemplateId) is null))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();var run=context.Snapshot.Get<LocalDungeonState>();
        CommandEffect Failure(LocalPotionStatus status,string reason)=>feed is null
            ?(catalog.IsClient110
                ?new("LocalPetClock",new LocalPetCareOutcome(account,assets,Failed:true))
                :throw new InvalidDataException("Pet clock synchronization failed: "+reason))
            :new("LocalPetFeed",new LocalPotionOutcome(status,account,assets,reason){PetFed=true});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalPotionStatus.LeaseLost,"Owner is retired");
        if(account.Selected is null)return new("LocalPetClock",new LocalPetCareOutcome(account,assets));
        try
        {
            var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))();var mode=run is {SharedPartyGeneration:var generation}&&generation!=Guid.Empty
                &&!LocalPartyDungeonGuardExecutor.CurrentSharedScene(context.Snapshot,account,run)
                ?LocalPetClockMode.Paused:LocalPetCareRules.Mode(account,run,townScene);
            LocalPetRuntimeClockState? existingRuntime=null;
            ImmutableDictionary<Guid,LocalPetSatietyClock>? runtimeClocks=null;
            if(catalog.IsClient110&&context.Snapshot.Get<LocalPetRuntimeClockState>() is {} runtime
                &&runtime.Owner==account.OwnerGuid&&runtime.Epoch==account.Epoch&&runtime.CharacterId==account.Selected.Id)
            {
                existingRuntime=runtime;
                // Only reuse runtime clocks whose persisted pet satiety & clock have not been
                // externally modified (e.g., via feeding C44, evolution, GM grant or re-equip).
                var valid=ImmutableDictionary.CreateBuilder<Guid,LocalPetSatietyClock>();
                foreach(var row in account.Selected.Gameplay.SpecialAssets.Items)
                    if(row.Pet is {} pet&&catalog.GetPet(row.Template.TemplateId) is {} rule
                        &&runtime.Clocks.TryGetValue(row.InstanceId,out var entry)
                        &&entry.PersistedSatiety==pet.Satiety&&Equals(entry.PersistedClock,pet.SatietyClock)
                        &&entry.Clock.ResourceHash==rule.CommonHash&&entry.Clock.SpendSeconds==rule.SpendSeconds
                        &&entry.Clock.RecoverSeconds==rule.RecoverSeconds&&entry.Clock.Maximum==rule.MaximumSatiety)
                        valid[row.InstanceId]=entry.Clock;
                if(valid.Count>0)runtimeClocks=valid.ToImmutable();
            }
            if(sync is not null)
            {
                var advanced=LocalPetCareRules.Advance(account,catalog,now,mode,sync.Pause,runtimeClocks);
                if(catalog.IsClient110)
                {
                    var nextEntries=ExtractClockEntries(account.Selected,advanced);
                    // On 110CN bridge, keep intermediate clock mode/baseline transitions in
                    // session memory and only commit MySQL when integer satiety actually changes.
                    // This eliminates 600-800ms blocking DB writes on every C4/C120/C37/C72/C3.
                    if(SameSatietyValues(account.Selected.Gameplay.SpecialAssets,advanced.Gameplay.SpecialAssets))
                    {
                        if(SameClockEntries(existingRuntime?.Clocks,nextEntries))
                            return new("LocalPetClock",new LocalPetCareOutcome(account,assets));
                        return new("LocalPetClock",new LocalPetCareOutcome(account,assets)
                        {
                            RuntimeClock=new(account.OwnerGuid,account.Epoch,account.Selected.Id,nextEntries)
                        });
                    }
                }
                else if(LocalSpecialAssetsRules.SameState(account.Selected.Gameplay.SpecialAssets,advanced.Gameplay.SpecialAssets))
                {
                    return new("LocalPetClock",new LocalPetCareOutcome(account,assets));
                }
            }
            if(feed is not null&&!LocalPotionRules.CanFeedPet(account,run,context.Snapshot.Get<LocalTownRecovery>(),townScene))
                return Failure(LocalPotionStatus.Rejected,"Feeding requires a living town or loaded dungeon character");
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(feed is {NativeRequestIsNew:false})
                return Failure(feed.List==7?LocalPotionStatus.Replay:LocalPotionStatus.Rejected,"Old native feed request");
            string scene=LocalPotionRules.Scene(account,run)+(townScene is null?"":":"+townScene.TownIdentity);
            if(feed is not null&&context.Snapshot.Get<LocalPotionReplay>() is {} replay&&replay.Scene==scene&&replay.Request==feed
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Failure(LocalPotionStatus.Replay,"Feed already committed; native buff must not run twice");
            var plan=LocalPetCareRules.Plan(account,assets,catalog,now,mode,sync?.Pause??false,feed,townScene,runtimeClocks);
            var write=await store.PreparePetCareAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var saved=write.ProposedAssets;
                var nextRuntime=catalog.IsClient110&&next.Selected is {} sel
                    ?new LocalPetRuntimeClockState(next.OwnerGuid,next.Epoch,sel.Id,ExtractClockEntries(sel,sel)):null;
                IModuleOutcome outcome=feed is null?new LocalPetCareOutcome(next,saved,true){RuntimeClock=nextRuntime}:
                    new LocalPotionOutcome(LocalPotionStatus.Used,next,saved,Apply:true,Replay:new(scene,feed,saved.Revision,saved.AccountRevision)){PetFed=true};
                var failure=feed is null?new CommandEffect("LocalPetClock",new LocalPetCareOutcome(account,assets,Failed:true)):
                    Failure(LocalPotionStatus.PersistenceFailure,"Commit rolled back");
                return new("LocalPetCare",Prepared:new LocalDungeonPreparedEffect(write,new("LocalPetCare",outcome),failure));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalPotionStatus.LeaseLost,"Pet owner changed");}
        catch(LocalEntryPersistenceException ex){return Failure(LocalPotionStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex) when(feed is not null){return Failure(LocalPotionStatus.Rejected,ex.Message);}
        catch(OverflowException) when(feed is not null){return Failure(LocalPotionStatus.Rejected,"Feed values exceed supported bounds");}
    }
}
