namespace Serve100.Game;

public enum LocalGiftFailure
{
    Unspecified, MissingSource, Locked, Expired, TooEarly, Level, Job, Quantity,
    RequestType, Selection, Materials, Cooldown, DailyLimit, WeeklyLimit, Inventory, Weight,
    MaterialLimit, GoldLimit, CoinLimit, UnavailableReward, Scene
}

public static partial class LocalGiftBoxRules
{
    internal static InvalidDataException Reject(LocalGiftFailure cause,string detail)
    {
        var error=new InvalidDataException(detail);
        error.Data[nameof(LocalGiftFailure)]=cause;
        return error;
    }

    internal static LocalGiftFailure FailureOf(InvalidDataException error)
    {
        if(error.Data[nameof(LocalGiftFailure)] is LocalGiftFailure cause)return cause;
        return error.Data[nameof(LocalAssetLimitKind)] switch
        {
            LocalAssetLimitKind.Gold=>LocalGiftFailure.GoldLimit,
            LocalAssetLimitKind.Weight=>LocalGiftFailure.Weight,
            _ when error.Message is LocalAssetMutations.DestinationFullReason or "Special destination category is full"=>LocalGiftFailure.Inventory,
            _ when error.Message=="Cash package opening is unavailable"=>LocalGiftFailure.UnavailableReward,
            _=>LocalGiftFailure.Unspecified
        };
    }

    internal static void CheckSource(LocalItemAsset source,LocalCharacter character,long now,
        byte maximumLevel=byte.MaxValue,long? usableFrom=null,long? resourceEnd=null,bool allowArcher=false)
    {
        if(source.Attributes.Locked)throw Reject(LocalGiftFailure.Locked,"Gift box is locked");
        if(LocalFixedExpirationPolicy.EffectiveExpiry(source)<=now || (!LocalFixedExpirationPolicy.DisableFixedExpirations && resourceEnd<=now))
            throw Reject(LocalGiftFailure.Expired,"Gift box has expired");
        if(usableFrom>now)throw Reject(LocalGiftFailure.TooEarly,"Gift box use has not started");
        if(character.Level<source.Template.MinimumLevel || character.Level>maximumLevel)
            throw Reject(LocalGiftFailure.Level,"Gift box level requirement is unmet");
        if(!LocalItemRules.PermitsJob(source.Template,character.Job) && !(character.Job==16 && allowArcher))
            throw Reject(LocalGiftFailure.Job,"Gift box job requirement is unmet");
    }
}
