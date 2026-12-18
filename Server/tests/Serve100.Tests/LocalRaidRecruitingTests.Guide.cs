using Serve100.Game;
namespace Serve100.Tests;
internal static partial class LocalRaidRecruitingTests
{
    private static async Task GuideCreate()
    {
        await using var f=new Fixture();
        f.Catalog.Rules=f.Catalog.Rules with {HasSingleCost=true,SingleEntryCosts=[new(10309342,1)]};
        var leader=await f.Player(1,101);var peer=await f.Player(2,102);
        var request=new LocalRaidCreateCommand(3,[82],1,0,0,7);
        var created=await f.Raids.CreateAsync(leader,request);
        Check.Equal(LocalRaidRecruitStatus.Created,created.Status);
        Check.Equal(LocalRaidMode.Guide,f.Raids.Project(leader)!.Mode);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ManageAsync(leader,new(2,leader.Uid,21,true))).Status);
        Check.Equal(LocalRaidRecruitStatus.CreateReplay,(await f.Raids.CreateAsync(leader,request)).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreateAsync(leader,request with {SingleRaw=0})).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.ApplyAsync(peer,leader.Uid,0,0)).Status);
        var siroco=f.Catalog.Rules with {RaidType=6,SingleEntryCosts=[new(10316916,1)]};
        siroco=siroco with {ChannelType=67,RecruitingPoint=siroco.RecruitingPoint with {Town=83},
            WaitingPoint=siroco.WaitingPoint with {Town=83}};
        f.Catalog.Rules=siroco;
        var guide=LocalRaidLobbyRules.ForChannel(f.Catalog,LocalChannelKind.SirocoGuide)!;
        Check.Equal((byte)68,guide.ChannelType);
        Check.True(LocalRaidLobbyRules.Valid(guide));
        Check.Equal(siroco.SourceHash,guide.SourceHash);
        Check.True(ReferenceEquals(guide,LocalRaidLobbyRules.ForChannel(f.Catalog,LocalChannelKind.SirocoGuide)));
        Check.True(ReferenceEquals(siroco,LocalRaidLobbyRules.ForChannel(f.Catalog,LocalChannelKind.Siroco)));
        var sirocoRequest=request with {RaidType=6};
        Check.True(LocalRaidModeRules.TryCreate(sirocoRequest,guide,out _));
        Check.True(!LocalRaidModeRules.TryCreate(sirocoRequest with {SingleRaw=0},guide,out _));
        Check.True(!LocalRaidModeRules.TryCreate(sirocoRequest with {SingleRaw=0,HardRaw=1},guide,out _));
        Check.True(!LocalRaidModeRules.TryCreate(sirocoRequest with {SingleSubtypeRaw=3},guide,out _));
        Check.True(LocalRaidModeRules.TryCreate(sirocoRequest with {SingleRaw=0},siroco,out _));
        Check.Throws<InvalidDataException>(()=>LocalRaidModeRules.Lobby(guide,LocalRaidMode.Normal));
        Check.True(LocalRaidModeRules.TryCreate(sirocoRequest,siroco,out var sirocoMode));
        Check.Equal(LocalRaidMode.Guide,sirocoMode);
        var solo=LocalRaidModeRules.Lobby(siroco,sirocoMode);
        Check.Equal((byte)1,solo.MaximumMembers);Check.Equal((uint)10316916,solo.NormalEntryCosts.Single().Item);
        Check.True(!LocalRaidModeRules.TryCreate(sirocoRequest,siroco with {SingleEntryCosts=[]},out _));
        Check.True(!LocalRaidModeRules.TryCreate(sirocoRequest with {HardRaw=1},siroco,out _));
    }
    private static async Task GuideChannelIsolation(byte type)
    {
        await using var f=new Fixture();
        var regularKind=type==6?LocalChannelKind.Siroco:LocalChannelKind.Ozma;
        var guideKind=type==6?LocalChannelKind.SirocoGuide:LocalChannelKind.OzmaGuide;
        var definition=type==6?LocalSpecialChannelRules.SirocoGuideChannel:LocalSpecialChannelRules.OzmaGuideChannel;
        byte normalType=LocalRaidLobbyRules.ChannelType(regularKind);
        f.Catalog.Rules=f.Catalog.Rules with {RaidType=type,ChannelType=normalType,RequiredQuest=definition.RequiredQuest,HasSingleCost=true,
            SingleEntryCosts=[new(type==6?10316916U:490021190U,1)],RecruitingPoint=new(definition.Town,1,658,105,5),WaitingPoint=new(definition.Town,2,260,176,5)};
        var regular=await f.Player(1,101,normalType,regularKind);
        var guide=await f.Player(2,102,definition.Id,guideKind);
        var normal=new LocalRaidCreateCommand(type,[82],0,0,0,7);
        Check.True(LocalRaidModeRules.TryCreate(normal with {SingleRaw=1},f.Catalog.Rules,out var legacyMode));
        Check.Equal(LocalRaidMode.Guide,legacyMode);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreateAsync(guide,normal with {SingleRaw=1,SingleSubtypeRaw=3})).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.CreateAsync(guide,normal)).Status);
        var first=await f.Raids.CreateAsync(regular,normal);
        var second=await f.Raids.CreateAsync(guide,normal with {SingleRaw=1});
        Check.Equal(LocalRaidRecruitStatus.Created,first.Status);
        Check.Equal(LocalRaidRecruitStatus.Created,second.Status);
        Check.Equal(first.Raid!.Index,second.Raid!.Index);
        Check.True(first.Raid.RaidId!=second.Raid.RaidId);
        Check.Equal(first.Raid.RaidId,f.Raids.Directory(regular).Single().RaidId);
        Check.Equal(second.Raid.RaidId,f.Raids.Directory(guide).Single().RaidId);
        var projected=f.Raids.Project(guide)!;
        var account=guide.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var channel=guide.Session.Snapshot.Get<LocalChannelState>()!;
        Check.True(projected.Current(account,channel));
        Check.True(!projected.Current(account,channel with {Kind=regularKind}));
        Check.True(!(projected with {ChannelType=0}).Current(account,channel));
        var regularAccount=regular.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var regularChannel=regular.Session.Snapshot.Get<LocalChannelState>()!;
        var regularProjection=f.Raids.Project(regular)!;
        Check.True(regularProjection.Current(regularAccount,regularChannel));
        Check.True((regularProjection with {ChannelType=normalType}).Current(regularAccount,regularChannel));
        Check.Equal(definition.Type,projected.ChannelType);
    }
}
