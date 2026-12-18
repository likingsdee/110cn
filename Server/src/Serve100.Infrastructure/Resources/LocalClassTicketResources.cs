using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalClassTicketResources
{
    public static LocalClassTicketDefinition Parse(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        foreach(var field in script.Fields.GroupBy(f=>f.Name,StringComparer.Ordinal))
            if(field.Count()!=1)throw new InvalidDataException("Repeated class ticket field: "+field.Key);
        foreach(string field in new[]{"usable job","action type","action usable place","action usable server type","impossible contents","need material"})
            if(script.Fields.Count(f=>f.Name==field)!=script.Fields.Count(f=>f.Name=="/"+field)||script.Section("/"+field).Length!=0)
                throw new InvalidDataException("Incomplete class ticket block: "+field);
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable
            ||template.FirstBagSlot!=65||template.LastBagSlot!=120||script.Section("stackable type")!="`[waste]` 0"
            ||script.Section("action type")!="`[class change]`"
            ||script.Section("action usable place")!="`[seria room]` `[village]` `[dont use assult]`"
            ||script.Section("action usable server type")!="`[general server]` `[event server]`"
            ||script.Section("impossible contents") is not ("" or "`gift`")
            ||!byte.TryParse(script.Section("maximum level"),NumberStyles.None,CultureInfo.InvariantCulture,out byte maximum)
            ||maximum>100||maximum<template.MinimumLevel
            ||!LocalItemRules.SameBoxSourceTemplate(template,LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash)))
            throw new InvalidDataException("Unsupported class ticket resource policy");
        // need material describes the shop price, as with level capsules. C494
        // consumes the owned ticket; it must not charge its purchase price again.
        if(script.Fields.Any(f=>f.Name=="need material"))
        {
            var materials=GiftResourceScript.Integers(script.Section("need material"));
            if(materials.Length==0||materials.Length%2!=0||materials.Any(n=>n is 0 or >int.MaxValue))
                throw new InvalidDataException("Invalid class ticket purchase material metadata");
        }
        string[] known=["name","explain","explain alpha","flavor text","grade","rarity","usable job","attach type","minimum level","maximum level",
            "icon","field image","stackable type","move wav","action type","action usable place","action usable server type","impossible contents",
            "need material","price","value","weight","stack limit","usable period","expiration date"];
        if(script.Fields.Any(f=>!known.Contains(f.Name.TrimStart('/'),StringComparer.Ordinal)))
            throw new InvalidDataException("Class ticket has unsupported metadata");
        return new(template,maximum);
    }
}
