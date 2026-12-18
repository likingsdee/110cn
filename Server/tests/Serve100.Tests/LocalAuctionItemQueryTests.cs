using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalAuctionItemQueryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction option selectors match authoritative typed and legacy magic option facts",()=>Run(Options));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static void Options()
    {
        string hash=new('A',64);
        LocalAuctionListingView Listing(ushort character,params byte[] options)
        {
            var template=new LocalItemTemplate(110,LocalItemKind.Equipment,9,64,14,1,100,1,ushort.MaxValue,hash){WornSlotIsNative=true};
            var raw=new byte[119];raw[71]=checked((byte)options.Length);raw[82]=255;
            for(int i=0;i<options.Length;i++){raw[72+i]=options[i];raw[75+i]=50;raw[78+i]=50;}
            var item=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(1234,80),raw.ToImmutableArray(),[]);
            return new("cloud:"+character,character,"Seller",new(((long)character<<32)|1,0,item,110,1,100,0,100,1000));
        }
        var rows=new[]{Listing(1,5),Listing(2,9),Listing(3,5,9)};
        ImmutableHashSet<byte>? Categories(ushort key)=>key switch{1=>ImmutableHashSet.Create<byte>(5,8),2=>ImmutableHashSet.Create<byte>(9),_=>null};
        var query=new LocalAuctionQuery(0,0){OptionKeys=[1]};
        var matched=LocalAuctionQueryRules.Search(rows,query,_=>new(2,1,13006),101,Categories);
        Check.Equal(2,matched.Total);Check.True(matched.Listings.Select(r=>r.CharacterId).SequenceEqual(new ushort[]{1,3}));
        Check.Equal(1,LocalAuctionQueryRules.Search(rows,query with{OptionKeys=[1,2]},_=>new(2,1,13006),101,Categories).Total);
        Check.Equal(3,LocalAuctionQueryRules.Search(rows,query with{OptionKeys=[0,30000]},_=>new(2,1,13006),101,Categories).Total);
        Check.Throws<InvalidDataException>(()=>LocalAuctionQueryRules.Search(rows,query with{OptionKeys=[999]},_=>new(2,1,13006),101,Categories));
        Check.Throws<InvalidDataException>(()=>LocalAuctionQueryRules.Search(rows,query,_=>new(2,1,13006),101));
    }
}
