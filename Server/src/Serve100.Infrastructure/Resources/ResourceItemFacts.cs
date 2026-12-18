namespace Serve100.Infrastructure.Resources;

/// <summary>One worker's lazy, immutable-input record; never retained after its chunk.</summary>
internal sealed class ResourceItemFacts(CommerceResourceTexts resources,uint id)
{
    internal uint Id {get;}=id;
    internal void RequireSource(CommerceResourceTexts expected)
    {if(!expected.SharesSourceWith(resources))throw new InvalidOperationException("Batched item metadata requires the same resource provider owner");}
    private string? _path,_text,_hash;private GiftResourceScript? _script;private bool? _equipment;
    internal bool Equipment
    {
        get
        {
            if(_equipment is null){_path=resources.TryResolve("equipment",Id);_equipment=_path is not null;}
            return _equipment.Value;
        }
    }
    internal string Path {get{_ = Equipment;return _path??=resources.Resolve("stackable",Id);}}
    internal string Text=>_text??=resources.Text(Path);
    internal string Hash=>_hash??=resources.Hash(Path);
    internal GiftResourceScript Script=>_script??=new(Text);
}
