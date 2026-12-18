using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfCashPackageTemplates
{
    // Native resource dates are local time; this matched Chinese client uses UTC+08.
    public static LocalItemTemplate Parse(uint id,string definition,string hash)
    {
        string usableJob=CommerceResourceTexts.Section(definition,"usable job").Trim();
        bool archerOnly=usableJob.Equals("`[archer]`",StringComparison.OrdinalIgnoreCase);
        if(CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[usable cera package]` 0"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[account]`"
            || (usableJob!="`[all]`" && !archerOnly))
            throw new InvalidDataException("Cash package requires its intact account-bound resource type");
        string raw=CommerceResourceTexts.Section(definition,"expiration date").Trim().Trim('`');
        long? deadline=null;
        if(raw.Length!=0)
        {
            if(!DateTime.TryParseExact(raw,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                throw new InvalidDataException("Cash package absolute resource expiry is unavailable");
            deadline=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        }
        else if(Regex.IsMatch(definition,@"(?im)^\[expiration date\][ \t]*$"))
            throw new InvalidDataException("Cash package absolute resource expiry is unavailable");
        if(deadline.HasValue)LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(id);
        if(LocalFixedExpirationPolicy.DisableFixedExpirations)deadline=null;
        var contents=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(definition,"package data"));
        if(contents.Length is <2 or >510 || contents.Length%2!=0 || contents.Any(v=>v<=0 || v>=uint.MaxValue || v!=Math.Truncate(v)))
            throw new InvalidDataException("Cash package complete contents are invalid");
        foreach(Match tag in Regex.Matches(definition,@"(?im)^\[([^/\]\r\n]+)\][ \t]*$"))
            if(Regex.IsMatch(tag.Groups[1].Value,@"(?i)usable period|expiry|contract|avatar|creature|required skill|purchase|limit count"))
                throw new InvalidDataException("Cash package needs additional acquisition rules");
        uint minimum=(uint)CommerceResourceTexts.Number(definition,"minimum level",1);
        double limit=CommerceResourceTexts.Number(definition,"stack limit",uint.MaxValue);
        if(minimum is <1 or >255 || limit is <1 or >uint.MaxValue || limit!=Math.Truncate(limit))
            throw new InvalidDataException("Cash package level or stack limit is invalid");
        var result=new LocalItemTemplate(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,(uint)limit,0,(byte)minimum,ushort.MaxValue,hash)
            {CashPackage=true,ResourceExpiration=deadline,ArcherPermitted=archerOnly};
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("Cash package template is invalid");
        return result;
    }
}
