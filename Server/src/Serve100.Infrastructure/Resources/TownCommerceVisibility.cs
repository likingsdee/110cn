using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native quest visibility distinguishes accept/clear/clearable. Only the first
// two have complete persisted facts here. A completed mandatory descendant can
// restore an earlier hidden NPC; unrelated conflicts and unknown owners stay closed.
internal sealed partial class TownCommerceVisibility
{
    private readonly bool _isClient110;
    private TownCommerceVisibility(bool isClient110)=>_isClient110=isClient110;
    private const uint OzmaMachine=100000829;
    private const ushort SilverHairedGirl=5962, SeberinReplacement=6356;
    private const string OzmaClosingQuestPath="Contents/2021/Ozma_Raid/Quest/Ozma/Ozma_Act_12.qst";
    private const string OzmaClosingQuestHash="3331263087885A1DCFBD6D4CF674C0562DC1B408332EAA67242DC83B50C80A4B";
    private sealed record Rule(ushort Quest,bool Clear,bool Show)
    {
        public bool OzmaSceneOnly {get;init;}
        public ImmutableHashSet<ushort> Earlier {get;init;}=ImmutableHashSet<ushort>.Empty;
    }
    private readonly HashSet<uint> _hidden=[];
    private readonly HashSet<uint> _blocked=[];
    private readonly List<InactiveActivityNpcNote> _inactiveActivities=[];
    private readonly Dictionary<uint,List<Rule>> _rules=[];
    private readonly QuestOrder _order=new();
    public ImmutableArray<InactiveActivityNpcNote> InactiveActivityNpcs=>_inactiveActivities.ToImmutableArray();

    internal enum NpcActivityStatus { Unrestricted, Inactive, Unsupported }
    internal readonly record struct NpcActivityEvaluation(NpcActivityStatus Status,ushort ActivityId,string Reason);

    internal static NpcActivityEvaluation EvaluateNpcActivity(string script,bool isClient110=false)
    {
        var fields=new GiftResourceScript(Regex.Replace(script,@"(?im)^[ \t]+(?=\[(?:open visible event|event open)\])","")).Fields;
        var openVisible=fields.Where(field=>field.Name.Equals("open visible event",StringComparison.OrdinalIgnoreCase)).ToArray();
        var eventOpen=fields.Where(field=>field.Name.Equals("event open",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(openVisible.Length==0&&eventOpen.Length==0)return new(NpcActivityStatus.Unrestricted,0,"");
        if(openVisible.Length>0&&eventOpen.Length>0||openVisible.Length>1||eventOpen.Length>1)
            return new(NpcActivityStatus.Unsupported,0,"NPC declares multiple activity visibility fields requiring an explicit composition rule");
        try
        {
            if(openVisible.Length==1)
            {
                uint[] ids=GiftResourceScript.Integers(openVisible[0].Value);
                if(ids.Length!=1||ids[0] is 0 or >ushort.MaxValue)
                    return new(NpcActivityStatus.Unsupported,0,"NPC [open visible event] requires a single positive 16-bit activity ID");
                ushort activity=(ushort)ids[0];
                return LocalServerActivities.IsActive(activity,isClient110)
                    ?new(NpcActivityStatus.Unrestricted,activity,"")
                    :new(NpcActivityStatus.Inactive,activity,"");
            }
            uint[] values=GiftResourceScript.Integers(eventOpen[0].Value);
            if(values.Length==0||values[0] is 0 or >ushort.MaxValue)
                return new(NpcActivityStatus.Unsupported,0,"NPC [event open] requires a leading positive 16-bit activity ID");
            ushort eventId=(ushort)values[0];
            if(!LocalServerActivities.IsActive(eventId,isClient110))
                return new(NpcActivityStatus.Inactive,eventId,"");
            return values.Length==1
                ?new(NpcActivityStatus.Unrestricted,eventId,"")
                :new(NpcActivityStatus.Unsupported,eventId,$"Active NPC [event open] activity {eventId} has unsupported schedule/window parameters");
        }
        catch(InvalidDataException)
        {
            return new(NpcActivityStatus.Unsupported,0,"NPC visibility event is malformed");
        }
    }
    public bool Allows(LocalCharacter character,uint npc)
    {
        var state=_isClient110?LocalQuestNpcProjection.VisibilityState(character):character.Gameplay.Quests;
        if(_blocked.Contains(npc))return false;
        bool shown=!_hidden.Contains(npc);
        if(!_rules.TryGetValue(npc,out var rules))return shown;
        if(npc==OzmaMachine && (character.Town!=97 || character.Area!=0) && rules.Any(rule=>rule.OzmaSceneOnly))return false;
        var applied=rules.Where(rule=>rule.Clear?state.Cleared.GetValueOrDefault(rule.Quest)!=0
                :state.Active.ContainsKey(rule.Quest)
                    || !rule.Show&&state.Cleared.GetValueOrDefault(rule.Quest)!=0).ToArray();
        foreach(var hidden in applied.Where(rule=>!rule.Show))
        {
            // A newly accepted repeat is not older than a saved completion.
            if(state.Active.ContainsKey(hidden.Quest)
                || !applied.Any(later=>later.Show&&later.Clear&&!state.Active.ContainsKey(later.Quest)
                    && (later.Quest==hidden.Quest?!hidden.Clear:later.Earlier.Contains(hidden.Quest)
                        ||_order.AfterCompleted(later.Quest,hidden.Quest,state)
                            &&!_order.AfterCompleted(hidden.Quest,later.Quest,state))))return false;
        }
        return shown||applied.Any(rule=>rule.Show);
    }
    public static TownCommerceVisibility Read(CommerceResourceTexts resources,IReadOnlyDictionary<uint,string> npcs,List<TownCommerceGap> gaps,bool isClient110=false)
    {
        var result=new TownCommerceVisibility(isClient110);
        var order=result._order;
        void Block(uint npc,string path,string reason)
        {if(result._blocked.Add(npc))gaps.Add(new(npc,0,path,reason));}
        var sequenceQuests=new HashSet<int>();
        bool seberinSequence=false, lucilleSequence=false;
        if(resources.OptionalText("etc/hiddenNpc.etc") is {} hidden)
        {
            foreach(int id in LocalGameplayResourceText.Integers(CommerceResourceTexts.Block(hidden,"hidden npc")))
                if(id<=0)throw new InvalidDataException("Hidden NPC identity is invalid");else result._hidden.Add((uint)id);
            var sequence=LocalGameplayResourceText.Integers(CommerceResourceTexts.Block(hidden,"npc visibility quest sequence"));
            if(sequence.Length%3!=0)throw new InvalidDataException("NPC visibility sequence is malformed");
            foreach(var row in sequence.Chunk(3)){sequenceQuests.Add(row[0]);sequenceQuests.Add(row[1]);}
            // These three ranked side quests order the Chantri and raid actors against 12361.
            // A changed or additional edge touching this group needs its own ordering proof.
            var lucilleRows=sequence.Chunk(3).Where(row=>IsLucilleQuest(row[0])||IsLucilleQuest(row[1]))
                .Select(row=>(row[0],row[1],row[2])).Order().ToArray();
            lucilleSequence=lucilleRows.SequenceEqual([(12372,12361,1),(12373,12361,2),(12374,12361,3)]);
            var seberinRows=sequence.Chunk(3).Where(row=>row[0] is SilverHairedGirl or SeberinReplacement
                ||row[1] is SilverHairedGirl or SeberinReplacement).ToArray();
            seberinSequence=seberinRows.Length==1&&seberinRows[0].SequenceEqual(new[]{(int)SeberinReplacement,SilverHairedGirl,1});
        }
        foreach(var (npc,script) in npcs)
        {
            string npcPath=resources.TryResolve("npc",npc)??$"npc/{npc}";
            var activity=EvaluateNpcActivity(script,isClient110);
            if(activity.Status==NpcActivityStatus.Inactive)
            {
                result._blocked.Add(npc);
                result._inactiveActivities.Add(new(npc,activity.ActivityId,npcPath));
                continue;
            }
            if(activity.Status==NpcActivityStatus.Unsupported)
            {
                Block(npc,npcPath,activity.Reason);
                continue;
            }
            // Event eligibility must not disappear when a valid field is indented.
            // Keep this normalization scoped to NPC visibility, not all PVF readers.
            var fields=new GiftResourceScript(Regex.Replace(script,@"(?im)^[ \t]+(?=\[(?:open visible event|event open)\])","")).Fields;
            if(HasDynamicNpcVisibility(script,fields))
                Block(npc,npcPath,activity.ActivityId!=0
                    ?$"Active event {activity.ActivityId} NPC has an unsupported dynamic visibility or replacement rule"
                    :"NPC has an unsupported dynamic visibility or replacement rule");
        }
        foreach(var (id,path) in resources.OptionalIndex("quest"))
        {
            string script=resources.Text(path);
            if(script.Contains("[npc visibility]",StringComparison.Ordinal)&&script.Contains("{7=``}",StringComparison.Ordinal))
                script=resources.NpcVisibilityText(path);
            if(id is >0 and <=ushort.MaxValue)order.Read((ushort)id,script);
            string legacy=CommerceResourceTexts.Section(script,"visible npc").Trim();
            if(uint.TryParse(legacy,out uint legacyNpc)&&npcs.ContainsKey(legacyNpc))
                Block(legacyNpc,path,"Legacy visible-NPC quest action is not a persisted visibility predicate");
            foreach(string body in LocalGameplayResourceText.Blocks(script,"npc visibility"))
            {
                string targetText=LocalGameplayResourceText.Section(body,"npc");
                bool plainTargets=Regex.IsMatch(targetText,@"\A\s*\d+(?:(?:\s+|\s*,\s*)\d+)*\s*\z");
                // Unknown decoded tokens (for example {7=``}) must not be erased
                // to grant visibility. Identify mentioned merchants only to close
                // them; unrelated ordinary merchants remain available.
                var targets=Regex.Matches(targetText,@"\d+").Select(m=>uint.TryParse(m.Value,out uint n)?n:0)
                    .Where(n=>n>0&&npcs.ContainsKey(n)).Distinct().ToArray();
                if(targets.Length==0)continue;
                string condition=LocalGameplayResourceText.Section(body,"condition");
                string visibility=LocalGameplayResourceText.Section(body,"visibility");
                bool supportedStructure=id is >0 and <=ushort.MaxValue
                    && Regex.Matches(body,@"(?im)^\s*\[([^/\]\r\n]+)\]").All(m=>m.Groups[1].Value is "npc" or "condition" or "visibility");
                bool sequenced=sequenceQuests.Contains((int)id);
                // An unavailable positive trigger cannot hide an NPC. Defer this
                // show without granting it, so an independently satisfied clear
                // show still works; unknown hiding actions remain blocking.
                if(supportedStructure&&!sequenced&&plainTargets&&condition=="`[clearable]`"&&visibility=="`[show]`")continue;
                bool supportedAction=supportedStructure&&condition is "`[accept]`" or "`[clear]`"
                    && visibility is "`[show]`" or "`[hide]`" or "`[delete]`";
                foreach(uint npc in targets)
                {
                    if(sequenced && !(lucilleSequence && IsLucilleRule(npc,id,condition,visibility))
                        && !(seberinSequence && uint.TryParse(targetText.Trim(),out uint soleTarget) && soleTarget==npc
                            && IsBlackMarketRule(npc,id,condition,visibility)))
                    {Block(npc,path,"Quest visibility requires an unsupported sequence");continue;}
                    // The matched quest hides this machine at the same clear boundary that closes 97/0.
                    // Decoded type 7 markers do not preserve the original value. Bind only this actor
                    // and this scene to the raw quest identity; other encoded targets stay closed.
                    bool ozmaSceneOnly=supportedAction && id==12422 && npc==OzmaMachine
                        && condition=="`[clear]`" && visibility=="`[hide]`"
                        && path.Equals(OzmaClosingQuestPath,StringComparison.OrdinalIgnoreCase)
                        && resources.Hash(path)==OzmaClosingQuestHash;
                    if(!supportedAction || !plainTargets && !ozmaSceneOnly)
                    {Block(npc,path,"Quest visibility requires an unsupported condition, sequence or extra field");continue;}
                    if(!result._rules.TryGetValue(npc,out var rules))result._rules.Add(npc,rules=[]);
                    rules.Add(new((ushort)id,condition=="`[clear]`",visibility=="`[show]`"){OzmaSceneOnly=ozmaSceneOnly});
                }
            }
        }
        foreach(uint npc in result._hidden.Where(npcs.ContainsKey))
            if(!result._rules.ContainsKey(npc))Block(npc,"etc/hiddenNpc.etc","NPC is hidden by default without a supported quest-show rule");
        foreach(var (npc,rules) in result._rules)
        {
            if(rules.Count>256){Block(npc,"quest","NPC visibility rule count exceeds preparation capacity");continue;}
            for(int at=0;at<rules.Count;at++)
                if(rules[at] is {Show:true,Clear:true} later)
                    rules[at]=later with {Earlier=rules.Where(earlier=>!earlier.Show&&earlier.Quest!=later.Quest
                        && order.After(later.Quest,earlier.Quest)&&!order.After(earlier.Quest,later.Quest))
                        .Select(earlier=>earlier.Quest).ToImmutableHashSet()};
        }
        return result;
    }

    private static bool IsBlackMarketRule(uint npc,long quest,string condition,string visibility)=>(npc,quest,condition,visibility) switch
    {
        (611,SilverHairedGirl,"`[accept]`" or "`[clear]`","`[show]`")=>true,
        (611,SeberinReplacement,"`[clear]`","`[hide]`")=>true,
        (100000175,SeberinReplacement,"`[clear]`","`[show]`")=>true,
        _=>false
    };

    private static bool IsLucilleQuest(long quest)=>quest is 12361 or 12372 or 12373 or 12374;

    private static bool IsLucilleRule(uint npc,long quest,string condition,string visibility)=>(npc,quest,condition,visibility) switch
    {
        (100000602,12361 or 12372,"`[clear]`","`[show]`")=>true,
        (100000602,12372,"`[accept]`","`[hide]`")=>true,
        (100000601 or 100000603 or 100000605 or 100000606,12361,"`[clear]`","`[show]`")=>true,
        (310 or 100000327 or 100000328,12361,"`[clear]`","`[hide]`")=>true,
        (100000602 or 100000608 or 100000662,12373 or 12374,"`[clear]`","`[hide]`")=>true,
        (100000636 or 100000650 or 100000661,12373 or 12374,"`[clear]`","`[show]`")=>true,
        _=>false
    };

    // Prepared prerequisite facts and static proof cache. Runtime branch proofs
    // are bounded local traversals and never mutate this shared resource graph.
    // Alternative prerequisite blocks are OR; rows within one are AND.
    private sealed class QuestOrder
    {
        private readonly Dictionary<ushort,ushort[][]?> _required=[];
        private readonly Dictionary<(ushort,ushort),bool> _proofs=[];
        public void Read(ushort id,string text)
        {
            var blocks=Regex.Matches(text,@"(?ims)^[ \t]*\[pre required quest\][ \t]*\r?\n(.*?)^[ \t]*\[/pre required quest\][ \t]*(?=\r?$)");
            int starts=Regex.Matches(text,@"(?im)^[ \t]*\[pre required quest\]").Count;
            int ends=Regex.Matches(text,@"(?im)^[ \t]*\[/pre required quest\]").Count;
            ushort[][]? groups=null;
            if(starts==blocks.Count&&ends==blocks.Count&&blocks.Count<=64)
                try
                {
                    groups=blocks.Select(block=>LocalGameplayResourceText.Integers(block.Groups[1].Value)
                        .Select(value=>value is >0 and <=ushort.MaxValue?(ushort)value:throw new InvalidDataException()).ToArray()).ToArray();
                    if(groups.Any(group=>group.Length is 0 or >64))groups=null;
                }
                catch(InvalidDataException){/* Unproven order never overrides a hide. */}
            _required.Add(id,groups);
        }
        // A job-specific merge can have several resource branches. Only fully
        // completed branches can prove the player's order; conflicting completed
        // branches, cycles, missing resources and active repeats stay closed.
        public bool AfterCompleted(ushort later,ushort earlier,LocalQuestState quests)
        {
            if(later==earlier)return false;
            int budget=8192;bool valid=true;var visiting=new HashSet<ushort>();
            bool Visit(ushort id,int depth)
            {
                if(quests.Cleared.GetValueOrDefault(id)==0||quests.Active.ContainsKey(id))return false;
                if(id==earlier)return true;
                if(depth>=128||--budget<0||!visiting.Add(id)){valid=false;return false;}
                try
                {
                    if(!_required.TryGetValue(id,out var groups)||groups is null){valid=false;return false;}
                    var completed=groups.Where(group=>group.All(q=>quests.Cleared.GetValueOrDefault(q)!=0&&!quests.Active.ContainsKey(q))).ToArray();
                    if(completed.Length==0)return false;
                    bool all=true;
                    foreach(var group in completed)
                    {
                        bool any=false;
                        foreach(ushort required in group)any|=Visit(required,depth+1);
                        all&=any;
                    }
                    return all;
                }
                finally{visiting.Remove(id);}
            }
            return Visit(later,0)&&valid;
        }
        public bool After(ushort later,ushort earlier)
        {
            if(later==earlier)return false;
            if(_proofs.TryGetValue((later,earlier),out bool cached))return cached;
            if(_proofs.Count>=65536)return false;
            int budget=8192;bool valid=true;var visiting=new HashSet<ushort>();
            bool Visit(ushort id,int depth)
            {
                if(id==earlier)return true;
                if(depth>=128||--budget<0||!visiting.Add(id)){valid=false;return false;}
                try
                {
                    if(!_required.TryGetValue(id,out var groups)||groups is null){valid=false;return false;}
                    if(groups.Length==0)return false;
                    bool all=true;
                    foreach(var group in groups)
                    {
                        bool any=false;
                        foreach(ushort required in group)any|=Visit(required,depth+1);
                        all&=any;
                    }
                    return all;
                }
                finally{visiting.Remove(id);}
            }
            bool result=Visit(later,0)&&valid;_proofs.Add((later,earlier),result);return result;
        }
    }
}
