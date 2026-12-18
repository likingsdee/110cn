using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDamageFontTests
{
    private sealed class ChannelTowns(LocalTownPoint expected):ILocalTownRoutes
    {
        public LocalTownPoint Initial(byte job)=>throw new NotSupportedException();
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)
            =>town==expected.Town&&area==expected.Area&&x==expected.X&&y==expected.Y;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static async Task ChannelTownUse()
    {
        var(original,before,_)=Seed();var definition=Definition() with {Places=["village","seria room"]};
        foreach(var(account,lobby) in ChannelTownFeatureTestStore.Lobbies(original))
        foreach(ushort area in new ushort[]{0,lobby.Position!.Area})
        {
            var channel=lobby with {Position=lobby.Position! with {Area=area}};
            var context=ChannelTownFeatureTestStore.Context(account,before,channel);
            var towns=new ChannelTowns(channel.Position!);var catalog=new Catalog(definition);
            var store=new ChannelTownFeatureTestStore(before);
            var executor=new LocalDamageFontExecutor(store,store,catalog,towns,new FoundationExecutor());
            var request=new LocalDamageFontUseCommand(507,before.Items.Single().Slot);
            var effect=await executor.ExecuteAsync(request,context,default);
            Check.True(effect.Prepared is not null,$"Action203 rejected admitted {channel.Kind}/{channel.SpecialChannelId} area{area}: {(effect.Outcome as LocalDamageFontOutcome)?.Reason}");
            using var prepared=effect.Prepared!;var outcome=(LocalDamageFontOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalDamageFontStatus.Used,outcome.Result);Check.Equal(account.Phase,outcome.Account.Phase);
            Check.Equal(LocalTownRules.Point(account.Selected!),LocalTownRules.Point(outcome.Account.Selected!));
            var plan=store.FontPlan!;Check.True(plan.TownScene is not null);
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.ValidatePlan(account,before,plan with
                {TownScene=plan.TownScene! with {Owner=Guid.NewGuid()}}));
            var denied=new Catalog(definition with {Places=[plan.TownScene!.IsSeriaRoom?"village":"seria room"]});
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,before,request,denied,towns,plan.UsedAt,plan.TownScene));
            foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},channel with {Kind=LocalChannelKind.FreeDuel}})
            {
                var refused=await executor.ExecuteAsync(request,ChannelTownFeatureTestStore.Context(account,before,invalid),default);
                Check.Equal(LocalDamageFontStatus.Rejected,((LocalDamageFontOutcome)refused.Outcome!).Result);
            }
        }
    }
    private static async Task ChannelTownSelection()
    {
        var(original,before,catalog)=Seed();
        var c=original.Selected! with {Gameplay=original.Selected!.Gameplay with {DamageFonts=new([400000035],1)}};
        original=original with {Selected=c,Characters=[c]};
        foreach(var(account,channel) in ChannelTownFeatureTestStore.Lobbies(original))
        {
            var store=new ChannelTownFeatureTestStore(before);
            var executor=new LocalDamageFontExecutor(store,store,catalog,new Towns(),new FoundationExecutor());
            var effect=await executor.ExecuteAsync(new LocalDamageFontSelectCommand(1565,400000035),ChannelTownFeatureTestStore.Context(account,before,channel),default);
            Check.True(effect.Prepared is not null,$"C1565 rejected admitted {channel.Kind}/{channel.SpecialChannelId}: {(effect.Outcome as LocalDamageFontOutcome)?.Reason}");
            using var prepared=effect.Prepared!;
            var outcome=(LocalDamageFontOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalDamageFontStatus.Selected,outcome.Result);Check.Equal(1,store.Prepares);
            Check.Equal(account.Phase,outcome.Account.Phase);
            Check.Equal(LocalTownRules.Point(account.Selected!),LocalTownRules.Point(outcome.Account.Selected!));
            Check.Equal(400000035u,LocalDamageFontRules.State(outcome.Account.Selected!.Gameplay).Selected);
        }
    }
}
