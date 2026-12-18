namespace Serve100.Protocol;

public sealed record LocalExpertCraftRequest(uint RecipeItemId,ushort Count,short TargetSlot);
public sealed record LocalExpertCraftOutput(uint TemplateId,uint Count);
public sealed record LocalExpertDisassemblyRequest(ushort Owner,byte List,ushort[] Slots);
public sealed record LocalExpertExtractionRequest(byte Job,ushort ToolSlot,byte SourceList,ushort SourceSlot);

/// <summary>Native profession packets. Field layouts are checked against the C1B772 text snapshot.</summary>
public static class LocalExpertJobPackets
{
    public const ushort InfoOpcode=205,CraftOpcode=238,MachineRepairOpcode=236,MachineUpgradeOpcode=240,StoreRepairOpcode=603;
    public const ushort DisassemblyOpcode=235,GiveUpOpcode=239,ExtractionOpcode=408;

    // 03B2A816..03B2A8A8: one equipment item per extraction, without an NPC field.
    public static LocalExpertExtractionRequest ReadExtraction(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);var value=new LocalExpertExtractionRequest(r.U8(),r.U16(),r.U8(),r.U16());r.End();
        if(value.Job is not (1 or 2 or 4)||value.ToolSlot is not (>=3 and <=8 or >=65 and <=120))
            throw new ProtocolException("Invalid expert extraction job or tool slot");
        ValidateDisassemblySlots(value.SourceList,[value.SourceSlot]);return value;
    }
    // ACK408 -> 033A9920. Its callback removes one source item at 033A9DD4.
    // Send before authoritative inventory replacement; there is no tool durability tail.
    public static byte[] Extracted(byte list,ushort sourceSlot,IReadOnlyList<(ushort Slot,uint Template,uint Granted)> grants)
    {
        ValidateDisassemblySlots(list,[sourceSlot]);
        if(grants.Count>255||grants.Any(row=>row.Template is 0 or >int.MaxValue||row.Granted is 0 or >int.MaxValue))
            throw new ProtocolException("Invalid expert extraction result");
        var w=new PacketWriter().U8(1).U8(list).U16(sourceSlot).U8((byte)grants.Count);
        foreach(var row in grants)w.U16(row.Slot).U32(row.Template).U32(row.Granted);
        return w.Bytes();
    }

    // 04BC9093..04BC90E3: product/recipe, number of attempts, optional target/card slot (-1 for ordinary recipes).
    public static LocalExpertCraftRequest ReadCraft(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);
        var value=new LocalExpertCraftRequest(r.U32(),r.U16(),unchecked((short)r.U16()));r.End();
        if(value.RecipeItemId is 0 or uint.MaxValue||value.Count==0||value.TargetSlot< -1)
            throw new ProtocolException("Invalid expert crafting request");
        return value;
    }
    // C236/C239/C240/C603 do not carry any application fields.
    public static void ReadEmpty(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Expert job request must be empty");}

    // 03B35840..03B359DF: owner, inventory list and selected equipment slots.
    // 049EEB20 initializes this same path for the character's own machine without opening a shop.
    public static LocalExpertDisassemblyRequest ReadDisassembly(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);ushort owner=r.U16();byte list=r.U8();var slots=new ushort[r.U8()];
        for(int i=0;i<slots.Length;i++)slots[i]=r.U16();r.End();ValidateDisassemblySlots(list,slots);
        return new(owner,list,slots);
    }
    private static void ValidateDisassemblySlots(byte list,IReadOnlyList<ushort> slots)
    {
        if(list is not (0 or 47)||slots.Count is <1 or >56||slots.Any(slot=>list==0?slot is <9 or >64:slot>199)
            ||slots.Distinct().Count()!=slots.Count)throw new ProtocolException("Invalid expert disassembly slots");
    }
    // ACK235 -> 033B87F0. The U16 after list is the machine OWNER (033B9312), not a tool slot.
    // Gold and durability are unconditionally read at 033B9192/033B919B after all reward rows.
    public static byte[] Disassembled(byte list,ushort owner,IReadOnlyList<ushort> slots,
        IReadOnlyList<(ushort Slot,uint Template,uint Granted)> grants,uint gold,int durability)
    {
        ValidateDisassemblySlots(list,slots);
        if(grants.Count>255||durability<0||grants.Any(row=>row.Template is 0 or >int.MaxValue||row.Granted is 0 or >int.MaxValue))
            throw new ProtocolException("Invalid expert disassembly result");
        var w=new PacketWriter().U8(1).U8((byte)slots.Count);foreach(ushort slot in slots)w.U16(slot);
        w.U8(list).U16(owner).U8((byte)grants.Count);
        foreach(var row in grants)w.U16(row.Slot).U32(row.Template).U32(row.Granted);
        return w.U32(gold).I32(durability).Bytes();
    }
    // C239 is empty (0302BAC8..0302BADD); ACK033AC610 consumes gold and the committed give-up count.
    public static byte[] GivenUp(uint gold,byte giveUpCount)=>new PacketWriter().U8(1).U32(gold).U8(giveUpCount).Bytes();

    // N205 -> 03429470. The first byte stores the character's give-up count.
    // Kind1 carries card categories and profession level. Kind3 carries machine level.
    public static byte[] Info(byte giveUpCount,byte job,IReadOnlyList<uint> recipes,int serviceLevel,int durability,IReadOnlyList<byte>? enchantedTypes=null)
    {
        enchantedTypes??=[];
        if(job>4||recipes.Count>255||recipes.Any(id=>id is 0 or uint.MaxValue)||recipes.Distinct().Count()!=recipes.Count
            ||enchantedTypes.Count>255||serviceLevel<0||durability<0
            ||(job is 0 or 3&&recipes.Count!=0)||(job!=1&&enchantedTypes.Count!=0))
            throw new ProtocolException("Invalid expert job notification");
        var w=new PacketWriter().U8(giveUpCount).U8(job);
        if(job is 1 or 2 or 4)
        {
            w.U8((byte)recipes.Count);foreach(uint recipe in recipes)w.U32(recipe);
        }
        if(job==1)
        {w.U8((byte)enchantedTypes.Count);foreach(byte kind in enchantedTypes)w.U8(kind);}
        if(job is 1 or 3)w.I32(serviceLevel).I32(durability);
        return w.Bytes();
    }
    // ACK238 -> 033A38F0. Counts drive the native result dialog; experience uses actor synchronization.
    public static byte[] Crafted(IReadOnlyList<LocalExpertCraftOutput> outputs,uint successCount,uint failureCount,byte bonusCount)
    {
        if(outputs.Count>255||outputs.Any(row=>row.TemplateId is 0 or uint.MaxValue||row.Count==0)
            ||successCount>int.MaxValue||failureCount>int.MaxValue)
            throw new ProtocolException("Invalid expert crafting result");
        var w=new PacketWriter().U8(1).U8((byte)outputs.Count);
        foreach(var output in outputs)w.U32(output.TemplateId).U32(output.Count);
        return w.U32(successCount).U32(failureCount).U8(bonusCount).Bytes();
    }
    // ACK236 -> 033B70E0, ACK240 -> 033C6720. Gold is the authoritative remaining balance.
    public static byte[] MachineRepaired(uint gold,int durability)
    {if(durability<0)throw new ProtocolException("Invalid machine durability");return new PacketWriter().U8(1).U32(gold).I32(durability).Bytes();}
    public static byte[] MachineUpgraded(uint gold,int machineLevel,int durability)
    {if(machineLevel is <1 or >11||durability<0)throw new ProtocolException("Invalid machine upgrade");return new PacketWriter().U8(1).U32(gold).I32(machineLevel).I32(durability).Bytes();}
    // ACK603 -> 033B7950 reads no payload after success and derives full durability from PVF.
    public static byte[] StoreRepaired()=>[1];
    public static byte[] Rejected(ushort error=19)=>new PacketWriter().U8(0).U16(error).Bytes();

    // ACK34 kind20 shares 033AB955 with awakening: stage byte and BOTH skill presets are mandatory.
    // Actor profession/experience must already have been synchronized before this callback.
    public static byte[] QuestCompleted(ushort quest,uint experience,byte job,IReadOnlyList<LocalSkillWireRow> singlePage)
        =>QuestCompleted(quest,experience,job,singlePage,singlePage);
    public static byte[] QuestCompleted(ushort quest,uint experience,byte job,IReadOnlyList<LocalSkillWireRow> first,
        IReadOnlyList<LocalSkillWireRow> second)
    {
        if(job is <1 or >4)throw new ProtocolException("Invalid expert job completion");
        var w=new PacketWriter().U8(1).U16(quest).U8(0).U32(experience).U8(0).U8(20).U8(job);
        WritePage(first);WritePage(second);
        return w.Bytes();
        void WritePage(IReadOnlyList<LocalSkillWireRow> skills)
        {
            if(skills.Count>255||skills.Any(row=>row.Slot>254||row.Id==0||row.Level==0)
                ||skills.Select(row=>row.Id).Distinct().Count()!=skills.Count||skills.Select(row=>row.Slot).Distinct().Count()!=skills.Count)
                throw new ProtocolException("Invalid expert job completion skill page");
            w.U8((byte)skills.Count);
            foreach(var row in skills.OrderBy(row=>row.Id))w.U8((byte)row.Slot).U16(row.Id).U8(row.Level);
        }
    }
}
