namespace Serve100.Host;

// Owned only by one connection's dispatch loop. Normal100 sends increment the
// U16 header counter for every game frame, including unrelated/unsupported ones.
// The extended position is ephemeral transport metadata, never a durable nonce.
internal sealed class NativeRequestSequence
{
    private ushort? _latest;
    private long _position;
    public bool IsNew {get;private set;}
    public long Observe(ushort sequence)
    {
        IsNew=false;
        if(_latest is not {} latest){_latest=sequence;IsNew=true;return _position=sequence;}
        int delta=unchecked((short)(sequence-latest));
        if(delta==1){_latest=sequence;IsNew=true;return _position=checked(_position+1);}
        if(delta>1)return -1; // A consumed old counter must not gain a future identity.
        return checked(_position+delta);
    }
}
