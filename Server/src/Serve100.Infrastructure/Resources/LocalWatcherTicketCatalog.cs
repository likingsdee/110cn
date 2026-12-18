using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalWatcherTicketCatalog
{
    private const string Field="watcher of crack freepass item",Path="etc/freepassitem.etc";
    public static LocalWatcherTickets Prepare(PvfResourceProvider resources,uint dungeon)
    {
        Target(dungeon);
        bool isClient110=resources.BudgetPolicy.IsClient110;
        int listBudget=isClient110?resources.BudgetPolicy.MaxListBytes:1048576;
        int scriptBudget=isClient110?resources.BudgetPolicy.MaxScriptBytes:1048576;
        var index=resources.ReadIndex("stackable",listBudget);
        var parsed=Parse(dungeon,resources.ReadText(Path,scriptBudget),resources.Probe(Path).Sha256,id=>
            index.Entries.TryGetValue(id,out string? path)?resources.Probe(path).Sha256
                :(isClient110&&id!=10312874?null:throw new InvalidDataException("Watcher ticket has no indexed stackable resource")),isClient110);
        if(!isClient110)return parsed;
        var extraStones=ImmutableArray.CreateBuilder<LocalWatcherPass>();
        var seen=new HashSet<uint> { 10312874u };
        foreach(uint id in LocalWisdomMaterialCatalog.Sources.Concat(LocalWisdomMaterialCatalog.Client110ExtraTimeGuideStoneIds))
        {
            if(!seen.Add(id)||!index.Entries.TryGetValue(id,out string? stonePath))continue;
            string hash=resources.Probe(stonePath).Sha256;
            if(Hash(hash))extraStones.Add(new(id,hash,false));
        }
        return extraStones.Count==0?parsed:parsed with {ExtraStones=extraStones.ToImmutable()};
    }
    internal static LocalWatcherTickets Parse(uint dungeon,string table,string tableHash,Func<uint,string?> itemHash,bool isClient110=false)
    {
        Target(dungeon);
        if(!Hash(tableHash))throw new InvalidDataException("Watcher free-pass table has no resource identity");
        string name=Regex.Escape(Field);
        var blocks=Regex.Matches(table,@"^[ \t]*\["+name+@"\][ \t]*\r?\n(.*?)^[ \t]*\[/"+name+@"\][ \t]*\r?$",
            RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(blocks.Count!=1||Regex.Matches(table,@"(?im)^[ \t]*\[/?"+name+@"\][ \t]*\r?$").Count!=2)
            throw new InvalidDataException("Watcher free-pass table requires one complete declaration");
        string[] tokens=blocks[0].Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(isClient110?(tokens.Length<72||tokens.Length%3!=0):tokens.Length!=72)
            throw new InvalidDataException("Watcher free-pass table requires twelve mappings per target");
        var rows=new List<(uint Dungeon,uint Item,bool Reusable)>();var identities=new Dictionary<(uint,uint),bool>();
        for(int at=0;at<tokens.Length;at+=3)
        {
            if(!int.TryParse(tokens[at],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int target)
                ||target is not (100002511 or 100002512)
                ||!int.TryParse(tokens[at+1],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int item)||item<=0||item==10312874
                ||!int.TryParse(tokens[at+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int flag)||flag is not (0 or 1))
                throw new InvalidDataException("Watcher free-pass mapping has a repeated or unsupported target, item or reusable flag");
            var key=((uint)target,(uint)item);bool reusable=flag==1;
            if(identities.TryGetValue(key,out bool existing))
            {
                if(!isClient110||existing!=reusable)
                    throw new InvalidDataException("Watcher free-pass mapping has a repeated or unsupported target, item or reusable flag");
                continue;
            }
            identities.Add(key,reusable);
            rows.Add(((uint)target,(uint)item,reusable));
        }
        int c1=rows.Count(row=>row.Dungeon==100002511),c2=rows.Count(row=>row.Dungeon==100002512);
        if(isClient110?(c1<12||c2<12):(c1!=12||c2!=12))
            throw new InvalidDataException("Watcher free-pass target mappings are incomplete");
        var hashes=new Dictionary<uint,string?>();
        string? TryItemHash(uint id)
        {
            if(!hashes.TryGetValue(id,out string? hash))
            {
                hash=itemHash(id);
                if(hash is null&&isClient110&&id!=10312874){hashes.Add(id,null);return null;}
                if(!Hash(hash))throw new InvalidDataException("Watcher ticket has no stackable resource identity");
                hashes.Add(id,hash);
            }
            return hash;
        }
        var stone=new LocalWatcherPass(10312874,TryItemHash(10312874)!,false);
        var activeRows=isClient110?rows.Where(row=>TryItemHash(row.Item) is not null).ToList():rows;
        if(isClient110&&activeRows.Count(row=>row.Dungeon==dungeon)==0)
            throw new InvalidDataException("Watcher free-pass target mappings have no indexed stackable resources");
        var passes=activeRows.Where(row=>row.Dungeon==dungeon).Select(row=>new LocalWatcherPass(row.Item,TryItemHash(row.Item)!,row.Reusable)).ToImmutableArray();
        string source=FormattableString.Invariant($"LocalWatcherTickets/v1\n{dungeon}\n27\n{tableHash}\n10312874:{stone.ResourceHash}\n")
            +string.Join('\n',activeRows.Select(row=>FormattableString.Invariant($"{row.Dungeon}:{row.Item}:{(row.Reusable?1:0)}:{TryItemHash(row.Item)}")));
        return new(27,stone,passes,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))));
    }
    private static void Target(uint dungeon)
    {if(dungeon is not (100002511 or 100002512))throw new InvalidDataException("Watcher ticket target is outside the prepared resources");}
    private static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
