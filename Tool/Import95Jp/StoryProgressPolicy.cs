using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private const string StoryPolicy="95jp-target110-story-progress/v1";
    private sealed record StoryAnchor(ushort Id,string OldPath,string OldScriptSha256,string Name,string TargetPath,string TargetScriptSha256);
    private sealed record StoryEvidence(string Policy,string SourceSha256,string SourceExportSha256,string OldPvfSha256,string PvfSha256,List<StoryAnchor> Anchors);
    private sealed class StoryCatalog(PvfResourceProvider? oldResources,PvfResourceProvider resources,ILocalQuestCatalog quests,StoryEvidence? evidence=null)
    {
        private readonly IReadOnlyDictionary<int,string> _old=oldResources is null?ImmutableDictionary<int,string>.Empty:LocalGameplayResourceText.List(oldResources.ReadText("n_quest/quest.lst",8*1024*1024),"n_quest");
        private readonly IReadOnlyDictionary<long,string> _target=resources.ReadIndex("quest",8*1024*1024).Entries;
        private readonly Dictionary<ushort,StoryAnchor>? _proof=evidence?.Anchors.ToDictionary(p=>p.Id);
        private readonly Dictionary<ushort,bool> _anchors=[];
        private static string Name(string text)=>Regex.Match(text,@"\[name\]\s*`([^`]+)`").Groups[1].Value;
        private bool Scenario(ushort id)=>_target.TryGetValue(id,out var path)
            &&Regex.IsMatch(path,@"^Contents/2022/New_Scenario_Renewal/Season_[1-8]/",RegexOptions.IgnoreCase)
            &&quests.Get(id) is {Grade:"epic",MinimumLevel:<=95,AccountStory:false,QuestionChoices:0,Parent:0} q
            &&q.Answers.IsEmpty&&q.AwakeningAward is null;
        private bool Anchor(ushort id)
        {
            if(_anchors.TryGetValue(id,out bool cached))return cached;
            bool valid=false;
            if(_proof is not null)
            {
                if(_proof.TryGetValue(id,out var proof))
                {
                    valid=Scenario(id)&&proof.OldPath.StartsWith("n_quest/Quest_Renewal/Epic_Quest/",StringComparison.OrdinalIgnoreCase)
                        &&proof.OldScriptSha256.Length==64&&proof.OldScriptSha256.All(Uri.IsHexDigit)
                        &&_target[id].Equals(proof.TargetPath,StringComparison.OrdinalIgnoreCase)
                        &&resources.Probe(proof.TargetPath).Sha256==proof.TargetScriptSha256
                        &&proof.Name.Length>0&&!proof.Name.Contains('\uFFFD')&&Name(resources.ReadText(proof.TargetPath,1024*1024))==proof.Name;
                    if(!valid)throw new InvalidDataException("Reviewed95 story anchor differs from target resource: "+id);
                }
            }
            else if(Scenario(id)&&_old.TryGetValue(id,out var path)
                &&path.StartsWith("n_quest/Quest_Renewal/Epic_Quest/",StringComparison.OrdinalIgnoreCase))
            {
                string old=oldResources!.ReadText(path,1024*1024),current=resources.ReadText(_target[id],1024*1024);
                string name=Name(old);
                valid=name.Length>0&&!name.Contains('\uFFFD')&&name==Name(current)
                    &&LocalGameplayResourceText.Section(old,"grade").Trim().Trim('`')=="[epic]";
            }
            return _anchors[id]=valid;
        }
        internal List<StoryAnchor> Export(IEnumerable<ushort> ids)=>ids.Distinct().Order().Where(Anchor).Select(id=>new StoryAnchor(id,_old[id],
            oldResources!.Probe(_old[id]).Sha256,Name(oldResources.ReadText(_old[id],1024*1024)),_target[id],resources.Probe(_target[id]).Sha256)).ToList();
        internal ImmutableDictionary<ushort,byte> Recover(IEnumerable<JsonElement> source,LocalCharacter character)
        {
            var facts=ImmutableDictionary.CreateBuilder<ushort,byte>();
            foreach(var row in source)
            {
                long number=N(row,"quest_id");
                if(number is <=0 or >ushort.MaxValue||N(row,"daily_period")!=0)continue;
                ushort id=(ushort)number;
                if(!Anchor(id)||!Eligible(quests.Get(id)!))continue;
                // A matched completed story identity proves only its explicit
                // target prerequisites. Never extend forwards or by character level.
                Visit(id,quests.Get(id)!.MinimumLevel,new HashSet<ushort>());
            }
            return facts.ToImmutable();

            bool Eligible(LocalQuestDefinition q)=>character.Level>=q.MinimumLevel
                &&(q.Job<0||q.Job==character.Job)&&(q.Grow<0||q.Grow==(character.Gameplay.Progression.GrowType&15))
                &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(character)))&&!q.NonTargets.Any(t=>t.Matches(character))
                &&!character.Gameplay.Quests.Active.ContainsKey(q.Id)
                &&!q.Collisions.Any(id=>character.Gameplay.Quests.Cleared.GetValueOrDefault(id)>0||character.Gameplay.Quests.Active.ContainsKey(id));
            void Visit(ushort id,byte maximumLevel,HashSet<ushort> visiting)
            {
                if(!Scenario(id)||quests.Get(id) is not {} q||q.MinimumLevel>maximumLevel||!Eligible(q))return;
                if(!visiting.Add(id))throw new InvalidDataException("Cyclic target story prerequisites");
                if(visiting.Count>1024)throw new InvalidDataException("Target story prerequisite chain exceeds bounded policy");
                facts.TryAdd(id,(byte)1);
                // Required contains OR groups of AND prerequisites. More than
                // one group needs a branch choice which the source does not prove.
                if(q.Required.Length==1)
                    foreach(ushort parent in q.Required[0])Visit(parent,q.MinimumLevel,visiting);
                visiting.Remove(id);
            }
        }
    }
    private static byte[] MergeStoryJson(byte[] before,IReadOnlyDictionary<ushort,byte> facts)
    {
        var node=JsonNode.Parse(before)??throw new InvalidDataException("Missing character gameplay");
        var state=node["Quests"]??throw new InvalidDataException("Missing saved quest state");
        var cleared=state["Cleared"]!.AsObject();var active=state["Active"]!.AsObject();bool changed=false;
        foreach(var (id,value) in facts.OrderBy(p=>p.Key))
        {
            string key=id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(active.ContainsKey(key)||cleared[key]?.GetValue<byte>()>0)continue;
            cleared[key]=value;changed=true;
        }
        return changed?JsonSerializer.SerializeToUtf8Bytes(node):before;
    }
}
