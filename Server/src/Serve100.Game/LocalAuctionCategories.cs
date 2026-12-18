namespace Serve100.Game;

/// <summary>Matching-100 native category tree; C1B772AC RVA049C5F51..049C6F44.</summary>
public static class LocalAuctionCategories
{
    public const ushort Root=50031;
    public const ushort Root110=51017;
    private static readonly Dictionary<ushort,ushort[]> Children=Create();
    private static readonly Dictionary<ushort,ushort[]> Children110=Create110();

    public static bool Matches(ushort selection,ushort actual)=>MatchesTree(Children,selection,actual);
    public static bool Matches110(ushort selection,ushort actual)=>MatchesTree(Children110,selection,actual);

    private static bool MatchesTree(Dictionary<ushort,ushort[]> tree,ushort selection,ushort actual)
    {
        if(selection==0||selection==actual)return true;
        if(tree.TryGetValue(selection,out var children))
            foreach(ushort child in children)if(MatchesTree(tree,child,actual))return true;
        return false;
    }

    private static Dictionary<ushort,ushort[]> Create110()
    {
        // Native 110CN category tree (0x528bf05..0x528cfa5, 212 direct edges, Root 51017 / 0xC749).
        var result=new Dictionary<ushort,ushort[]>
        {
            [51017]=[10000,11000,12000,32000,12500,31000,13000,14000,33000,60000,36000],
            [10000]=[10011,10021,10031,10041,10051,10061,10081,10091,10101],
            [10011]=[10012,10013,10014,10015,10016],
            [10021]=[10022,10023,10024,10025,10026],
            [10031]=[10032,10033,10034,10035,10036],
            [10041]=[10042,10043,10044,10045,10046],
            [10051]=[10052,10053,10054,10055,10056],
            [10061]=[10062,10063,10065,10066],
            [10081]=[10082,10083,10084,10085],
            [10091]=[10092,10093,10094,10095],
            [10101]=[10102,10103],
            [11000]=[11100,11200,11300,11400,11500],
            [11100]=[11101,11102,11103,11104,11105],
            [11200]=[11201,11202,11203,11204,11205],
            [11300]=[11301,11302,11303,11304,11305],
            [11400]=[11401,11402,11403,11404,11405],
            [11500]=[11501,11502,11503,11504,11505],
            [12000]=[12001,12002,12003],
            [32000]=[32001,32100,32200],
            [32001]=[32002,32003,32004,32013,32005,32006,32011,32009,32007,32008,32010,32016,32012,32014,32015,32017,32018],
            [32100]=[32101,32102,32103,32112,32104,32105,32110,32108,32106,32107,32109,32115,32111,32113,32114,32116,32117],
            [12500]=[12501,12502,12503,12504,12505,12506,12507,12508,12509,12513,12510,12511,12512,12514,12515,12516,12517],
            [31000]=[31001,31101,31201,31301],
            [31001]=[31002,31003,31004,31005,31006,31007,31010,31011,31012],
            [31101]=[31102,31103,31104,31105,31106],
            [31201]=[31202,31203,31204],
            [31301]=[31302,31303],
            [13000]=[13001,13002,13003,13004,13005,13006],
            [14000]=[14001,14002,14003],
            [33000]=[33001,33002,33003,33004],
            [60000]=[60001,60002,60010,60031],
            [60002]=[60003,60004,60005,60006,60007,60008],
            [60010]=[60011,60012,60013,60014,60015,60016,60017,60018,60019,60020,60021,60022,60023,60024,60025,60026,60027,60028],
            [36000]=[36100,36200]
        };
        var all=result.Values.SelectMany(v=>v).ToArray();
        if(all.Length!=212||all.Distinct().Count()!=all.Length)
            throw new InvalidDataException("Native 110CN auction category edges contain omissions or duplicate parents");
        foreach(ushort parent in result.Keys)Visit(parent,new HashSet<ushort>());
        return result;

        void Visit(ushort category,HashSet<ushort> path)
        {
            if(!path.Add(category))throw new InvalidDataException("Native 110CN auction category tree contains a cycle");
            if(result.TryGetValue(category,out var children))foreach(ushort child in children)Visit(child,path);
            path.Remove(category);
        }
    }

    private static Dictionary<ushort,ushort[]> Create()
    {
        // Every edge is a direct native call049BECF0 with r9d=parent/r8d=child.
        // Root50031 is matched through this tree, never as a wildcard category.
        var result=new Dictionary<ushort,ushort[]>
        {
            [50031]=[10000,11000,12000,32000,12500,31000,13000,14000,33000,50000,36000],
            [10000]=[10101,10201,10301,10401,10501,10601,10801,10901],
            [10101]=[10102,10103,10104,10105,10106],
            [10201]=[10202,10203,10204,10205,10206],
            [10301]=[10302,10303,10304,10305,10306],
            [10401]=[10402,10403,10404,10405,10406],
            [10501]=[10502,10503,10504,10505,10506],
            [10601]=[10602,10603,10604,10605],
            [10801]=[10802,10803,10804,10805],
            [10901]=[10902,10903,10904,10905],
            [11000]=[11001,11100,11200,11300,11400],
            [11001]=[11002,11003,11004,11005,11006],
            [11100]=[11101,11102,11103,11104,11105],
            [11200]=[11201,11202,11203,11204,11205],
            [11300]=[11301,11302,11303,11304,11305],
            [11400]=[11401,11402,11403,11404,11405],
            [12000]=[12001,12002,12003],
            [32000]=[32001,32100,32200],
            [32001]=[32002,32003,32004,32013,32005,32006,32011,32009,32007,32008,32010,32016,32012,32014,32015,32017],
            [32100]=[32101,32102,32103,32112,32104,32105,32110,32108,32106,32107,32109,32115,32111,32113,32114,32116],
            [12500]=[12501,12502,12503,12504,12505,12506,12507,12508,12509,12513,12510,12511,12512,12514],
            [31000]=[31001,31101,31201,31301],
            [31001]=[31002,31003,31004,31005,31006,31007,31010,31011],
            [31101]=[31102,31103,31104,31105,31106],
            [31201]=[31202,31203,31204],
            [31301]=[31302,31303],
            [13000]=[13001,13002,13003,13004,13005,13006],
            [14000]=[14001,14002,14003],
            [33000]=[33001,33002,33003,33004],
            [50000]=[50001,50002,50010],
            [50002]=[50003,50004,50005,50006,50007,50008],
            [50010]=[50011,50012,50013,50014,50015,50016,50017,50018,50019,50020,50021,50022,50023,50024,50025,50026,50027,50028],
            [36000]=[36100,36200]
        };
        var all=result.Values.SelectMany(v=>v).ToArray();
        if(all.Length!=202||all.Distinct().Count()!=all.Length)
            throw new InvalidDataException("Native auction category edges contain omissions or duplicate parents");
        foreach(ushort parent in result.Keys)Visit(parent,new HashSet<ushort>());
        return result;

        void Visit(ushort category,HashSet<ushort> path)
        {
            if(!path.Add(category))throw new InvalidDataException("Native auction category tree contains a cycle");
            if(result.TryGetValue(category,out var children))foreach(ushort child in children)Visit(child,path);
            path.Remove(category);
        }
    }
}
