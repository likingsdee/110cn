using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalQuickChatState(ImmutableArray<byte> First,ImmutableArray<byte> Second)
{
    public static LocalQuickChatState Empty {get;}=new([],[]);
    public bool HasSavedBlock=>!First.IsDefaultOrEmpty||!Second.IsDefaultOrEmpty;
}
public sealed record LocalSaveQuickChatCommand(byte Block,ImmutableArray<byte> Data):SessionCommand;

public static class LocalQuickChatRules
{
    public const int BlockLength=300,SlotLength=60,SlotsPerBlock=5;
    public static bool ValidBlock(ReadOnlySpan<byte> block)
    {
        if(block.Length!=BlockLength)return false;
        for(int at=0;at<BlockLength;at+=SlotLength)
            if(!block.Slice(at,SlotLength).Contains((byte)0))return false;
        return true;
    }
    public static void Validate(LocalQuickChatState state)
    {
        if(state is null||state.First.IsDefault||state.Second.IsDefault
            ||!state.First.IsEmpty&&!ValidBlock(state.First.AsSpan())||!state.Second.IsEmpty&&!ValidBlock(state.Second.AsSpan()))
            throw new InvalidDataException("Quick chat requires two absent or complete five-slot native blocks");
    }
    public static bool Same(LocalQuickChatState left,LocalQuickChatState right)
        =>left.First.AsSpan().SequenceEqual(right.First.AsSpan())&&left.Second.AsSpan().SequenceEqual(right.Second.AsSpan());
}
