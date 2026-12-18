using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog:ILocalLotteryCatalog
{
    private readonly object _lotteryGate=new();
    private LocalPvfLotteryCatalog? _lottery;
    public LocalLotteryDefinition? FindLottery(uint template)
    {
        if(_lottery?.FindLottery(template) is {} found)return found;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        lock(_lotteryGate)
        {
            _lottery??=new(_resources);
            if(_lottery.FindLottery(template) is {} cached)return cached;
            if(_lottery.Unavailable.ContainsKey(template))return null;
            _lottery.Prepare([template]);
            return _lottery.FindLottery(template);
        }
    }
    public IReadOnlyDictionary<uint,string> LotteryUnavailable=>_lottery?.Unavailable??System.Collections.Immutable.ImmutableDictionary<uint,string>.Empty;
    public int PrepareLottery(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {
        _lottery??=new(_resources);int count=_lottery.Prepare(LocalLotterySourceSnapshot.Ids.Concat(roots));
        items?.RegisterGiftTemplates(_lottery.Templates);return count;
    }
}
