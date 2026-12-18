using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWeiyangOddInput(uint TemplateId,LocalWeiyangOddState State,string TradeState);
public enum LocalWeiyangOddOperation {Generate,Compound,Seal}
public sealed record LocalWeiyangOddPlan(uint TemplateId,LocalWeiyangOddState State,string TradeState,
    ImmutableArray<LocalWeiyangOddMaterial> Costs,string Policy,ImmutableArray<LocalWeiyangRandomSample> Samples,
    LocalWeiyangOddOperation Operation,int Floor,bool OnlyMaterial,ImmutableArray<LocalWeiyangOddInput> Inputs,
    ImmutableArray<LocalWeiyangOddSource> Sources);
public sealed record LocalWeiyangOddDisjointPlan(LocalWeiyangOddInput Input,ImmutableArray<LocalWeiyangOddMaterial> Rewards,
    string Policy,ImmutableArray<LocalWeiyangOddSource> Sources);
