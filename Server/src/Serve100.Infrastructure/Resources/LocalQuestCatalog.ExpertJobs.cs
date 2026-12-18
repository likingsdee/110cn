using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private ILocalExpertJobCatalog? _expertJobs=expertJobs;
    private LocalQuestDefinition PrepareExpertJob(LocalQuestDefinition quest)
    {
        if(_expertJobs is null)
        {
            var prepared=new LocalExpertJobCatalog(resources);prepared.Prepare();_expertJobs=prepared;
        }
        var definition=_expertJobs.FindJob(quest.ExpertJobAward)
            ??throw new InvalidDataException("Expert-job enrollment has no prepared profession definition");
        var state=new LocalExpertJobState(definition.Job,1,0,definition.InitialDurability,
            definition.AutoRecipes.Where(recipe=>recipe.Level==1).Select(recipe=>recipe.RecipeId).ToImmutableHashSet());
        return quest with {ExpertJobInitialState=state,Hash=Hash(quest.Hash+"\n"+JsonSerializer.Serialize(state))};
    }

    private static byte ParseExpertJob(ushort id,string text)
    {
        byte job=LocalExpertJobRules.EnrollmentJob(id);
        string Tag(string name)=>LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,name));
        int Scalar(string name,int fallback)=>LocalGameplayResourceText.Scalar(text,name,fallback);
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
        if(job==0||Tag("reward type")!="expert job"||Tag("type")!="seeking"||Tag("grade")!="common unique"
            ||Tag("job")!="all"||Tag("exception filter")!="character"||Scalar("sub type",0)!=-1
            ||Scalar("job change quest",0)!=20||Scalar("grow type",0)!=-1||Scalar("grow number",-1)!=-1
            ||Scalar("npc index",0)!=144||Scalar("complete npc index",0)!=-1
            ||!Data("level").SequenceEqual(new[]{20,10000})||!Data("int data").SequenceEqual(new[]{3037,100})
            ||!Data("reward int data").SequenceEqual(new[]{(int)job})
            ||!Data("main quest").IsEmpty||!Data("casecade clear").IsEmpty
            ||!Data("depend give item").IsEmpty||!Data("reward selection int data").IsEmpty
            ||!Data("check skill on clear").IsEmpty||!Data("target character").IsEmpty||!Data("non target character").IsEmpty)
            throw new InvalidDataException("Unsupported expert-job enrollment quest shape");
        foreach(string name in new[]{"reward type","reward int data","job change quest","level","int data","type","grade","job","grow type"})
            if(LocalGameplayResourceText.Blocks(text,name).Length!=1)
                throw new InvalidDataException("Duplicate expert-job enrollment declaration: "+name);
        return job;
    }
}
