using Serve100.Infrastructure.Resources;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class ResourceCacheTests
{
    private static Task PreparationBatch()
    {
        int active=0,maximum=0;var merged=new List<int>();int owner=Environment.CurrentManagedThreadId;
        using var firstPair=new CountdownEvent(2);
        ResourcePreparationBatch.Run(Enumerable.Range(0,70).Concat(Enumerable.Range(0,70)),id=>
        {
            int current=Interlocked.Increment(ref active);
            int seen;
            do{seen=maximum;if(seen>=current)break;}while(Interlocked.CompareExchange(ref maximum,current,seen)!=seen);
            if(id<2){firstPair.Signal();firstPair.Wait(TimeSpan.FromMilliseconds(300));}
            Thread.Sleep(2);Interlocked.Decrement(ref active);return id;
        },row=>{Check.Equal(owner,Environment.CurrentManagedThreadId);Check.Equal(0,active);merged.Add(row);},default,2);
        Check.Equal(2,maximum);Check.Equal(string.Join(',',Enumerable.Range(0,70)),string.Join(',',merged));
        return Task.CompletedTask;
    }

    private static Task PreparationBatchFailure()
    {
        foreach(bool cancel in new[]{false,true})
        {
            using var stop=new CancellationTokenSource();using var entered=new CountdownEvent(2);
            int active=0,merged=0;
            void Run()=>ResourcePreparationBatch.Run(new[]{0,1},id=>
            {
                Interlocked.Increment(ref active);
                try
                {
                    entered.Signal();entered.Wait(TimeSpan.FromMilliseconds(300));
                    if(id==0){if(cancel){stop.Cancel();stop.Token.ThrowIfCancellationRequested();}throw new InvalidDataException("batch-original");}
                    Thread.Sleep(60);return id;
                }
                finally{Interlocked.Decrement(ref active);}
            },_=>merged++,stop.Token,2);
            if(cancel)Check.Throws<OperationCanceledException>(Run);
            else Check.Throws<InvalidDataException>(Run);
            Check.Equal(0,active);Check.Equal(0,merged);
        }
        return Task.CompletedTask;
    }
    private sealed class MetadataTemplates(LocalItemTemplate template):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;}
    private static Task PreparationMailPublication()
    {
        const string good="[weight]\n1\n[weight]\n0\n[attach type]\n`[free]`\n";
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(good)));
        var template=new LocalItemTemplate(1,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,hash);
        var texts=new Dictionary<string,string>
        {
            ["etc/goldlimitbylevel.etc"]="[gold limit from level]\n"+string.Join('\n',Enumerable.Range(0,101).Select(level=>$"{level} {level*1000}"))+"\n[/gold limit from level]",
            ["stackable/good.stk"]=good,["stackable/bad.stk"]="[weight]\n-1\n"
        };
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["equipment"]=new Dictionary<long,string>(),
            ["stackable"]=Enumerable.Range(1,65).ToDictionary(id=>(long)id,id=>id==65?"stackable/bad.stk":"stackable/good.stk")
        };
        var mail=LocalPlayerMailPolicy.Parse(texts,indices,new MetadataTemplates(template));
        Check.Equal(1,mail.Prepare([1]));Check.Equal(0L,mail.ItemWeight(1));
        Check.Equal(LocalMailAttachmentRule.Free,mail.Attachment(1)!.Rule);
        Check.Throws<InvalidDataException>(()=>mail.Prepare(Enumerable.Range(2,64).Select(id=>(uint)id)));
        Check.Equal(1,mail.Prepare([]));Check.True(mail.Attachment(2) is null);
        var mismatch=LocalPlayerMailPolicy.Parse(texts,indices,new MetadataTemplates(template with {ResourceHash=new string('0',64)}));
        Check.Throws<InvalidDataException>(()=>mismatch.Prepare([1]));Check.Equal(0,mismatch.Prepare([]));
        var foreign=new CommerceResourceTexts(texts,indices);
        Check.Throws<InvalidOperationException>(()=>mail.BeginPreparation().Read(new(foreign,1)));
        Check.Throws<ArgumentOutOfRangeException>(()=>ResourcePreparationBatch.Run(Array.Empty<int>(),id=>id,_=>{},concurrency:9));
        return Task.CompletedTask;
    }
}
