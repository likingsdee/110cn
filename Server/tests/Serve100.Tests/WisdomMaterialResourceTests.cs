using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WisdomMaterialResourceTests
{
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Wisdom materials freeze ordinary and two verified limited stone sources",Facts);
        yield return("Wisdom materials reject missing source classification use and expiry proof",RejectUnsupported);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual Wisdom ordinary and two limited stones freeze indexed source hashes",Actual);
    }
    private static Task Facts()
    {
        var ordinary=LocalWisdomMaterialCatalog.Parse(10312874,Script(10312874),Hash);
        var first=LocalWisdomMaterialCatalog.Parse(490018956,Script(490018956),Hash);
        var second=LocalWisdomMaterialCatalog.Parse(490705624,Script(490705624),Hash);
        Check.Equal(new LocalWisdomMaterial(10312874,Hash),ordinary);
        Check.Equal(new LocalWisdomMaterial(490018956,Hash),first);
        Check.Equal(new LocalWisdomMaterial(490705624,Hash),second);
        LocalWisdomMaterialCatalog.Validate([ordinary,first,second]);
        Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Validate([ordinary,first]));
        Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Validate([ordinary,first,first]));
        Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Validate(default));
        Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Validate([ordinary,first,second with {ResourceHash="bad"}]));
        return Task.CompletedTask;
    }
    private static Task RejectUnsupported()
    {
        foreach(uint id in new uint[]{10312874,490018956,490705624})
        {
            string script=Script(id);
            foreach(string invalid in new[]{script.Replace("`[material]` 0","`[quest]` 0"),
                script.Replace("`[trade]`","`[account]`"),script.Replace("智慧的引导","其他地下城"),
                script+"\n[stack in account common item inventory]\n",script+"\n[stackable type]\n`[material]` 0\n"})
                Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Parse(id,invalid,Hash));
            Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Parse(id,script,"bad"));
            if(id==10312874)
                Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Parse(id,script+"\n[expiration date]\n`2030-12-31 06:00:00`\n",Hash));
            else
            {
                foreach(string invalid in new[]{script.Replace("可混用","不可替代"),script.Replace("临近删除时间","任意顺序"),
                    script.Replace("[expiration date]\n`2030-12-31 06:00:00`", ""),
                    script.Replace("2030-12-31 06:00:00","not-a-date")})
                    Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Parse(id,invalid,Hash));
            }
        }
        Check.Throws<InvalidDataException>(()=>LocalWisdomMaterialCatalog.Parse(490709560,Script(490705624),Hash));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var materials=LocalWisdomMaterialCatalog.Prepare(provider);
        Check.Equal(3,materials.Length);
        Check.True(materials.Select(row=>row.Item).SequenceEqual(new uint[]{10312874,490018956,490705624}));
        var index=provider.ReadIndex("stackable",1048576);
        foreach(var row in materials)
        {
            Check.Equal(provider.Probe(index.Entries[row.Item]).Sha256,row.ResourceHash);
            Check.Equal(row,LocalWisdomMaterialCatalog.Parse(row.Item,provider.ReadText(index.Entries[row.Item],1048576),row.ResourceHash));
        }
        return Task.CompletedTask;
    }
    private static string Script(uint id)=>"[name]\n`"+(id==10312874?"时间引导石":"[期限]时间引导石")
        +"`\n[explain]\n`智慧的引导入场材料。"+(id==10312874?"":"可混用，优先消耗临近删除时间的材料。")
        +"`\n[stackable type]\n`[material]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n"
        +(id==10312874?"":"[expiration date]\n`2030-12-31 06:00:00`\n");
}
