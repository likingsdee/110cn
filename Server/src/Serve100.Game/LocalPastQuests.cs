using System.Collections.Immutable;

namespace Serve100.Game;

// Skip eligibility is independent of whether this server implements the normal
// objective/reward. It never authorizes normal completion or a reward claim.
public sealed record LocalPastQuestDefinition(ushort Id,byte Level,int Job,int Grow,int Awakening,bool Epic,
    ushort Parent,ImmutableArray<ushort> Children,ImmutableArray<ImmutableArray<ushort>> Required,
    ImmutableArray<(ushort Quest,byte Answer)> Answers,ImmutableArray<ushort> Collisions,
    ImmutableArray<LocalQuestTarget> Targets,ImmutableArray<LocalQuestTarget> NonTargets,string Hash)
{
    public byte QuestionChoices {get;init;}
}
public interface ILocalPastQuestCatalog
{
    ImmutableArray<LocalPastQuestDefinition> PastQuests {get;}
}
public sealed record LocalPastQuestsCommand(bool Preview,uint Target=0) : SessionCommand;
public sealed record LocalQuestSkipByButtonCommand(uint GroupId,uint StartQuestId,uint EndQuestId) : SessionCommand;
public sealed record LocalGmQuestChapterCommand(string Account,ushort Character,string ChapterKey,Guid OperationId,string Reason) : SessionCommand;
public sealed record Client110MainlineChapter(string Key,string Label,ushort StopAtQuestId,ushort NextStartQuestId,string Summary);

public static class LocalPastQuestsRules
{
    public static readonly ImmutableArray<Client110MainlineChapter> Client110MainlineChapters=
    [
        new("complete_active","⚡ 一键完成当前所有已接任务 (防卡死应急)",0,0,"直接将当前角色任务栏内所有进行中任务标记为已完成并同步刷新，无需重登"),
        new("lv109_done","直达 Lv.110 机械七战神起点 (Q13721)",13488,13721,"清空 Lv.1~109 全部过去主线，直接开启 110 级第一章：机械七战神实验室"),
        new("meister_done","直达 伊斯大陆主线起点 (Q13735)",13734,13735,"清完机械七战神主线，直接开启 失落之地：伊斯大陆 主线"),
        new("ispins_done","直达 机械崛起 / 巴卡尔主线起点 (Q21004)",13763,21004,"清完伊斯大陆主线，直接开启 机械崛起：开战 / 巴卡尔攻坚战 主线"),
        new("bakal_done","直达 次元回廊主线起点 (Q21054)",21019,21054,"清完巴卡尔主线（解锁巴卡尔外传与频道），开启 大魔法师的次元回廊 主线"),
        new("cloister_done","直达 神界：晴烟主线起点 (Q21290)",21092,21290,"清完次元回廊主线，直接开启 神界：晴烟 / 白云溪谷 / 索利达里斯 主线"),
        new("seon_done","直达 幽暗岛主线起点 (Q21276)",21237,21276,"清完神界晴烟主线（解锁白云/索利达里斯/仲裁者），开启 幽暗岛 主线"),
        new("all_110_done","一键全清 110 级全部主线 (至 Q21284)",21284,0,"清空全部 110 级主线至幽暗岛终章，全开 110 级所有团本、军团与版本外传")
    ];

    public static Client110MainlineChapter? FindClient110Chapter(string? key)
        =>string.IsNullOrWhiteSpace(key)?null:Client110MainlineChapters.FirstOrDefault(c=>string.Equals(c.Key,key.Trim(),StringComparison.OrdinalIgnoreCase));

    public static LocalCharacter CompleteActiveQuests(LocalCharacter character,ILocalQuestCatalog? quests=null)
    {
        if(!character.Gameplay.Initialized)throw new InvalidDataException("请先用角色进入游戏初始化后再执行任务清理");
        if(character.Gameplay.Quests.Active.IsEmpty)return character;
        var flags=character.Gameplay.Quests.Cleared.ToBuilder();
        var keptActive=ImmutableDictionary.CreateBuilder<ushort,LocalActiveQuest>();
        bool changed=false;
        foreach(var (id,progress) in character.Gameplay.Quests.Active)
        {
            if(quests is not null&&LocalQuestsRules.IsGrowthGuide(quests.Get(id)))
            {
                keptActive[id]=progress;
                continue;
            }
            byte answer=progress.Answer is {} selected?checked((byte)(selected+1)):(byte)1;
            flags[id]=answer;
            changed=true;
        }
        return !changed?character:character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Cleared=flags.ToImmutable(),Active=keptActive.ToImmutable()}}};
    }

    public static LocalCharacter AdvanceToChapter(LocalCharacter character,ImmutableArray<LocalPastQuestDefinition> definitions,ushort stopAtInclusiveId,CancellationToken token)
    {
        if(!character.Gameplay.Initialized||character.Level<100)throw new InvalidDataException("110 级主线章节定位需要角色已初始化且等级 >= 100");
        if(definitions.IsDefault||definitions.Length>=30000)throw new InvalidDataException("Past quest catalog is unavailable or exceeds native bounds");
        var catalog=definitions.ToDictionary(q=>q.Id);
        if(!catalog.TryGetValue(stopAtInclusiveId,out _))
            throw new InvalidDataException($"目标主线终点任务 Q{stopAtInclusiveId} 不在当前任务目录中");

        bool BranchMatches(LocalPastQuestDefinition q)=>(q.Job<0||q.Job==character.Job)
            &&(q.Grow<0||q.Grow==(character.Gameplay.Progression.GrowType&15))
            &&(q.Awakening<0||q.Awakening==(character.Gameplay.Progression.GrowType>>4))
            &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(character)))&&!q.NonTargets.Any(t=>t.Matches(character));

        // 1. 先桥接 100 级关键前置，并按标准规则清完所有低于当前等级的过去主线（Lv.1~109）
        var current=character;
        var baseFlags=current.Gameplay.Quests.Cleared.ToBuilder();
        bool prereqChanged=false;
        foreach(ushort prereqId in LocalQuestsRules.Client110Level100PrerequisiteQuests)
        {
            if(baseFlags.GetValueOrDefault(prereqId)==0){baseFlags[prereqId]=1;prereqChanged=true;}
        }
        if(prereqChanged)
            current=current with {Gameplay=current.Gameplay with {Quests=current.Gameplay.Quests with {Cleared=baseFlags.ToImmutable()}}};
        current=Complete(current,definitions,token);

        // 2. 从目标终章沿 PVF 真实前置链反向收集必须已清的主线祖先节点（含终章本身）
        var flags=current.Gameplay.Quests.Cleared.ToBuilder();
        var removed=new HashSet<ushort>();
        var visited=new HashSet<ushort>();
        void MarkAncestors(ushort id,byte requiredFlag)
        {
            token.ThrowIfCancellationRequested();
            if(id is 0 or >=30000||!visited.Add(id))return;
            if(catalog.TryGetValue(id,out var def)&&BranchMatches(def))
            {
                if(!def.Required.IsEmpty)
                {
                    var group=def.Required.FirstOrDefault(g=>g.All(r=>flags.GetValueOrDefault(r)!=0));
                    if(group.IsDefault)group=def.Required[0];
                    foreach(ushort reqId in group)MarkAncestors(reqId,1);
                }
                foreach(var ans in def.Answers)
                    MarkAncestors(ans.Quest,checked((byte)(ans.Answer+1)));
                foreach(ushort childId in def.Children)
                    MarkAncestors(childId,1);
            }
            if(flags.GetValueOrDefault(id)==0)
            {
                flags[id]=requiredFlag==0?(byte)1:requiredFlag;
                removed.Add(id);
            }
            else if(requiredFlag>1&&flags[id]!=requiredFlag)
            {
                flags[id]=requiredFlag;
                removed.Add(id);
            }
            if(current.Gameplay.Quests.Active.ContainsKey(id))removed.Add(id);
        }

        MarkAncestors(stopAtInclusiveId,1);
        var nextCleared=flags.ToImmutable();
        var nextActive=current.Gameplay.Quests.Active.RemoveRange(removed);
        // 清理任何已出现在 Cleared 中但仍残留在 Active 的任务
        foreach(ushort activeId in nextActive.Keys.ToArray())
            if(nextCleared.GetValueOrDefault(activeId)!=0)nextActive=nextActive.Remove(activeId);
        if(ReferenceEquals(nextCleared,character.Gameplay.Quests.Cleared)&&ReferenceEquals(nextActive,character.Gameplay.Quests.Active))
            return character;
        return current with {Gameplay=current.Gameplay with {Quests=current.Gameplay.Quests with {Cleared=nextCleared,Active=nextActive}}};
    }

    public static LocalCharacter SkipEpicChapter(LocalCharacter character,ImmutableArray<LocalPastQuestDefinition> definitions,
        ushort startQuestId,ushort endQuestId,CancellationToken token)
    {
        if(!character.Gameplay.Initialized||character.Level<17)throw new InvalidDataException("Quest skip requires initialized gameplay and level17");
        if(definitions.IsDefault||definitions.Length>=30000)throw new InvalidDataException("Past quest catalog is unavailable or exceeds native bounds");
        var catalog=definitions.ToDictionary(q=>q.Id);
        if(endQuestId is 0 or >=30000||!catalog.TryGetValue(endQuestId,out var endDef)||!endDef.Epic)
            throw new InvalidDataException($"Target skip quest Q{endQuestId} is not a valid epic quest");
        if(startQuestId!=0&&(!catalog.TryGetValue(startQuestId,out var startDef)||!startDef.Epic))
            throw new InvalidDataException($"Start skip quest Q{startQuestId} is not a valid epic quest");

        bool BranchMatches(LocalPastQuestDefinition q)=>(q.Job<0||q.Job==character.Job)
            &&(q.Grow<0||q.Grow==(character.Gameplay.Progression.GrowType&15))
            &&(q.Awakening<0||q.Awakening==(character.Gameplay.Progression.GrowType>>4))
            &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(character)))&&!q.NonTargets.Any(t=>t.Matches(character));

        var current=character;
        var flags=current.Gameplay.Quests.Cleared.ToBuilder();
        if(character.Level>=100)
        {
            foreach(ushort prereqId in LocalQuestsRules.Client110Level100PrerequisiteQuests)
                if(flags.GetValueOrDefault(prereqId)==0)flags[prereqId]=1;
        }
        var removed=new HashSet<ushort>();
        var visited=new HashSet<ushort>();
        void MarkAncestors(ushort id,byte requiredFlag)
        {
            token.ThrowIfCancellationRequested();
            if(id is 0 or >=30000||!visited.Add(id))return;
            if(catalog.TryGetValue(id,out var def)&&BranchMatches(def))
            {
                if(!def.Required.IsEmpty)
                {
                    var group=def.Required.FirstOrDefault(g=>g.All(r=>flags.GetValueOrDefault(r)!=0));
                    if(group.IsDefault)group=def.Required[0];
                    foreach(ushort reqId in group)MarkAncestors(reqId,1);
                }
                foreach(var ans in def.Answers)
                    MarkAncestors(ans.Quest,checked((byte)(ans.Answer+1)));
                foreach(ushort childId in def.Children)
                    MarkAncestors(childId,1);
            }
            if(flags.GetValueOrDefault(id)==0)
            {
                flags[id]=requiredFlag==0?(byte)1:requiredFlag;
                removed.Add(id);
            }
            else if(requiredFlag>1&&flags[id]!=requiredFlag)
            {
                flags[id]=requiredFlag;
                removed.Add(id);
            }
            if(current.Gameplay.Quests.Active.ContainsKey(id))removed.Add(id);
        }

        if(startQuestId!=0)MarkAncestors(startQuestId,1);
        MarkAncestors(endQuestId,1);
        var nextCleared=flags.ToImmutable();
        var nextActive=current.Gameplay.Quests.Active.RemoveRange(removed);
        foreach(ushort activeId in nextActive.Keys.ToArray())
            if(nextCleared.GetValueOrDefault(activeId)!=0)nextActive=nextActive.Remove(activeId);
        if(ReferenceEquals(nextCleared,character.Gameplay.Quests.Cleared)&&ReferenceEquals(nextActive,character.Gameplay.Quests.Active))
            return character;
        return current with {Gameplay=current.Gameplay with {Quests=current.Gameplay.Quests with {Cleared=nextCleared,Active=nextActive}}};
    }

    public static LocalCharacter Complete(LocalCharacter character,ImmutableArray<LocalPastQuestDefinition> definitions,CancellationToken token)
    {
        if(!character.Gameplay.Initialized||character.Level<17)throw new InvalidDataException("Past quests require initialized gameplay and level17");
        if(definitions.IsDefault||definitions.Length>=30000)throw new InvalidDataException("Past quest catalog is unavailable or exceeds native bounds");
        var catalog=definitions.ToDictionary(q=>q.Id);
        var flags=character.Gameplay.Quests.Cleared.ToBuilder();var removed=new HashSet<ushort>();
        bool Matches(LocalPastQuestDefinition q)=>q.Level<character.Level
            &&(q.Job<0||q.Job==character.Job)&&(q.Grow<0||q.Grow==(character.Gameplay.Progression.GrowType&15))
            &&(q.Awakening<0||q.Awakening==(character.Gameplay.Progression.GrowType>>4))
            &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(character)))&&!q.NonTargets.Any(t=>t.Matches(character));
        bool AddTree(LocalPastQuestDefinition q,Dictionary<ushort,byte> tree,HashSet<ushort> visiting)
        {
            byte Flag(ushort id)=>flags.GetValueOrDefault(id,tree.GetValueOrDefault(id));
            if(q.Id is 0 or >=30000||!Matches(q)||!visiting.Add(q.Id))return false;
            if(q.Collisions.Any(id=>Flag(id)!=0||character.Gameplay.Quests.Active.ContainsKey(id)))return false;
            if(q.Answers.Any(a=>Flag(a.Quest)!=a.Answer+1))return false;
            if(!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>Flag(id)!=0)))return false;
            foreach(ushort id in q.Children)
            {
                if(Flag(id)!=0)continue;
                if(!catalog.TryGetValue(id,out var child)||child.Parent!=q.Id||!AddTree(child,tree,visiting))return false;
            }
            byte answer=1;
            if(character.Gameplay.Quests.Active.GetValueOrDefault(q.Id)?.Answer is {} selected)
            {
                if(q.QuestionChoices==0||selected>=q.QuestionChoices)throw new InvalidDataException("Past quest has an invalid saved answer");
                answer=checked((byte)(selected+1));
            }
            visiting.Remove(q.Id);tree.Add(q.Id,answer);return true;
        }
        // Local skip policy: preserve previous choices; an unanswered question
        // takes its first branch (clearflag1). Never grant EXP/items/class changes.
        bool changed;
        do
        {
            changed=false;
            foreach(var q in definitions)
            {
                token.ThrowIfCancellationRequested();
                if(!q.Epic||q.Parent!=0||flags.GetValueOrDefault(q.Id)!=0||!Matches(q))continue;
                if(!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>flags.GetValueOrDefault(id)!=0)))continue;
                var tree=new Dictionary<ushort,byte>();
                if(!AddTree(q,tree,[]))continue;
                foreach(var pair in tree){flags[pair.Key]=pair.Value;removed.Add(pair.Key);}changed=true;
            }
        }while(changed);
        return removed.Count==0?character:character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Cleared=flags.ToImmutable(),Active=character.Gameplay.Quests.Active.RemoveRange(removed)}}};
    }
}

internal static class LocalPastQuestsExecutor
{
    internal static async ValueTask<CommandEffect> ExecuteAsync(LocalPastQuestsCommand command,CommandContext context,
        ILocalAssetsStore store,ILocalQuestCatalog quests,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string reason)=>new("LocalPastQuests",new LocalGameplayOutcome(status,account,old,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost,"Past quest owner expired");
        if(command.Target!=0||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"Past quests require a ready town and the level-based target");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(quests is not ILocalPastQuestCatalog catalog)throw new InvalidDataException("Past quest catalog is not prepared");
            var character=LocalPastQuestsRules.Complete(account.Selected!,catalog.PastQuests,token);
            foreach(ushort id in account.Selected!.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))
                LocalQuestsRules.ValidateActive(quests.Get(id)??throw new InvalidDataException("Active past quest definition is unavailable"),account.Selected.Gameplay.Quests.Active[id]);
            if(command.Preview||ReferenceEquals(character,account.Selected))
                return new("LocalPastQuests",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true));
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in account.Selected!.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))replay=replay.Forget(id);
            var write=await store.PrepareGameplayChangeAsync(account,before,character,before,token);
            try{return new("LocalPastQuests",Prepared:new LocalGameplayPrepared(write,account,before,character,before,
                (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Completed,a,b,Apply:true){QuestReplay=replay}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost,"Past quest lease lost");}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
    }

    internal static async ValueTask<CommandEffect> ExecuteChapterAsync(LocalGmQuestChapterCommand command,CommandContext context,
        ILocalAssetsStore store,ILocalQuestCatalog quests,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string reason)=>new("LocalGmQuestChapter",new LocalGameplayOutcome(status,account,old,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost,"Quest chapter owner expired");
        if(account.Selected is not { } selected || account.Account!=command.Account || selected.Id!=command.Character)
            return Reject(LocalGameplayStatus.Rejected,"Target character is not currently selected by this session");
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"请让角色处于城镇安全区后再执行主线章节定位");
        var chapter=LocalPastQuestsRules.FindClient110Chapter(command.ChapterKey);
        if(chapter is null)return Reject(LocalGameplayStatus.Rejected,"未知的 110 级主线章节键名");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            LocalCharacter character;
            if(string.Equals(chapter.Key,"complete_active",StringComparison.OrdinalIgnoreCase))
            {
                character=LocalPastQuestsRules.CompleteActiveQuests(selected,quests);
            }
            else
            {
                if(quests is not ILocalPastQuestCatalog catalog)throw new InvalidDataException("Past quest catalog is not prepared");
                character=LocalPastQuestsRules.AdvanceToChapter(selected,catalog.PastQuests,chapter.StopAtQuestId,token);
            }
            if(ReferenceEquals(character,selected))
                return new("LocalGmQuestChapter",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Reason:chapter.Label,Apply:true));
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in selected.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))replay=replay.Forget(id);
            var write=await store.PrepareGameplayChangeAsync(account,before,character,before,token);
            try{return new("LocalGmQuestChapter",Prepared:new LocalGameplayPrepared(write,account,before,character,before,
                (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Completed,a,b,Reason:chapter.Label,Apply:true){QuestReplay=replay}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost,"Quest chapter lease lost");}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
    }

    internal static async ValueTask<CommandEffect> ExecuteSkipByButtonAsync(LocalQuestSkipByButtonCommand command,CommandContext context,
        ILocalAssetsStore store,ILocalQuestCatalog quests,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string reason)=>new("LocalQuestSkipByButton",new LocalGameplayOutcome(status,account,old,Reason:reason,Error:0x0155));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost,"Quest skip owner expired");
        if(command.StartQuestId>=30000||command.EndQuestId is 0 or >=30000
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"Quest skip requires a ready town and valid epic target");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(quests is not ILocalPastQuestCatalog catalog)throw new InvalidDataException("Past quest catalog is not prepared");
            var selected=account.Selected!;
            var character=LocalPastQuestsRules.SkipEpicChapter(selected,catalog.PastQuests,(ushort)command.StartQuestId,(ushort)command.EndQuestId,token);
            if(ReferenceEquals(character,selected))
                return new("LocalQuestSkipByButton",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true));
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in selected.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))replay=replay.Forget(id);
            var write=await store.PrepareGameplayChangeAsync(account,before,character,before,token);
            try{return new("LocalQuestSkipByButton",Prepared:new LocalGameplayPrepared(write,account,before,character,before,
                (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Completed,a,b,Apply:true){QuestReplay=replay}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost,"Quest skip lease lost");}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
    }
}
