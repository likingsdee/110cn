using Serve100.Game;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Tests;

internal static class WeiyangOddNativeTypesTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang native odd 134 type ids match the verified client map",TypeMap);
        yield return ("Weiyang native odd mounting ids reject unknown labels",Mounting);
        yield return ("Weiyang native odd sealing grades preserve inclusive signed range boundaries",Grades);
        yield return ("Weiyang virtual odd power derives from option values and the native scaling endpoints",Power);
    }
    private delegate bool ReadType(string key,out byte type);
    private delegate bool ReadKey(byte type,out string key);
    private static Task TypeMap()
    {
        ReadType read=LocalWeiyangOddNativeTypes.TryGetTypeId;ReadKey key=LocalWeiyangOddNativeTypes.TryGetKey;
        var names=new List<string>();
        for(int id=1;id<=134;id++)
        {
            Check.True(key((byte)id,out string name));Check.True(read(name,out byte found));
            Check.Equal((byte)id,found);names.Add(name);
        }
        Check.Equal(134,names.Distinct(StringComparer.Ordinal).Count());
        Check.Equal("0148605A67BBC29BC15F4D929846A6E885D61690E824305552940EAD30F967C3",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',names)))));
        Check.True(read("skill attack bonus amplify",out byte attack));Check.Equal((byte)6,attack);
        Check.True(read("awaken skill 3 level skill up",out byte awaken));Check.Equal((byte)48,awaken);
        Check.True(read("equipment attack",out byte last));Check.Equal((byte)134,last);
        foreach(string bad in new[]{"", "missing", "Skill attack bonus amplify", "skill attack bonus amplify "})Check.True(!read(bad,out _));
        foreach(byte bad in new byte[]{0,135,255})Check.True(!key(bad,out _));
        return Task.CompletedTask;
    }
    private static Task Mounting()
    {
        ReadType read=LocalWeiyangOddNativeTypes.TryGetMounting;
        string[] names=["[real]","[virtual_red]","[virtual_blue]","[virtual_green]"];
        for(byte id=0;id<names.Length;id++){Check.True(read(names[id],out byte found));Check.Equal(id,found);}
        foreach(string bad in new[]{"real","[virtual]","[virtual_RED]","[virtual_red] ",""})Check.True(!read(bad,out _));
        return Task.CompletedTask;
    }
    private static Task Grades()
    {
        Func<int,int,int,int,int> grade=LocalWeiyangOddNativeTypes.GetSealGrade;
        int[] negative=[-30,-25,-24,-19,-18,-13,-12,-7,-6,-1,1,6,7,12,13,18,19,24,25,30];
        for(int i=0;i<negative.Length;i++)Check.Equal(i/2+1,grade(-30,30,10,negative[i]));
        foreach(int value in new[]{-31,0,31})Check.Equal(0,grade(-30,30,10,value));
        for(int i=1;i<=100;i++)Check.Equal((i-1)/10+1,grade(1,100,10,i));
        Check.Equal(0,grade(1,100,10,0));Check.Equal(0,grade(1,100,10,101));
        Check.Equal(10,grade(1,1,10,1));Check.Equal(0,grade(1,1,10,0));
        // Native lower endpoint adds min, while upper endpoint is k*max/separation.
        Check.Equal(1,grade(2,100,10,2));Check.Equal(0,grade(2,100,10,11));Check.Equal(2,grade(2,100,10,12));
        // Grade consumer only searches keys <= separation, even when construction produces more ranges.
        Check.Equal(2,grade(-4,5,3,0));Check.Equal(0,grade(-4,5,3,5));
        Check.Throws<ArgumentOutOfRangeException>(()=>grade(2,1,10,1));
        Check.Throws<ArgumentOutOfRangeException>(()=>grade(1,100,0,1));
        Check.Throws<ArgumentOutOfRangeException>(()=>grade(-1,1,10,1));
        return Task.CompletedTask;
    }
    private static Task Power()
    {
        Func<LocalWeiyangOddOptionDefinition,int,int> power=LocalWeiyangOddNativeTypes.GetVirtualOddPower;
        var source=new LocalWeiyangOddSource("synthetic","test");
        LocalWeiyangOddOptionDefinition Define(int min,int max,int lowPower,int highPower,string slot="[virtual_red]")=>
            new("skill attack bonus amplify",slot,[min,max,lowPower,highPower,10,300001117,0],source);
        var hundred=Define(1,100,1,100);var twoHundred=Define(1,200,1,100);
        foreach(var (value,expected) in new[]{(0,1),(1,1),(50,50),(100,100),(255,100)})Check.Equal(expected,power(hundred,value));
        foreach(var (value,expected) in new[]{(0,1),(1,1),(2,1),(3,1),(99,49),(100,50),(199,99),(200,100),(201,100)})Check.Equal(expected,power(twoHundred,value));
        Check.Equal(50,power(Define(-20,200,100,100),-10));
        Check.Equal(100,power(Define(-20,200,100,100),-30));
        Check.Equal(1,power(Define(-20,200,100,100),0));
        Check.Throws<ArgumentException>(()=>power(Define(1,100,0,0,"[real]"),1));
        Check.Throws<ArgumentException>(()=>power(hundred with {NativeColumns=ImmutableArray<int>.Empty},1));
        return Task.CompletedTask;
    }

}
