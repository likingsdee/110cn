using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class OculusEntryTests
{
    private static Task Unlimited()
    {
        foreach(ushort id in new ushort[]{0,2,6})
        {
            var (account,assets)=LocalEvildomWarAdmissionTests.Source();var mode=new OculusPartyTests.Catalog().Get(id)!;
            var character=account.Selected! with {Level=100,Gameplay=account.Selected!.Gameplay with
                {Quests=account.Selected.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(LocalOculusLobbyRules.RequiredQuestId,1)}}};
            account=account with {Selected=character,Characters=[character]};
            var flag=typeof(LocalOculusModeRules).GetProperty("UnlimitedChallenges");
            Check.True(flag is not null,"Oculus immutable rules must carry explicit unlimited challenge policy");flag!.SetValue(mode.Rules,true);
            for(int i=0;i<260;i++)
            {
                character=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Fatigue=100}}};
                account=account with {Selected=character,Characters=[character]};Guid challenge=Guid.NewGuid();
                var party=new LocalOculusState(account.OwnerGuid,account.Epoch,character.Id,1,challenge,1,id,
                    LocalOculusPhase.Starting,8,[65],7,mode.SourceHash){Members=id==0?[character.Id,101,102,103]:[character.Id]};
                var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,character.Id,LocalDungeonPhase.Loading,-63,
                    [mode.Dungeon.Id],mode.Dungeon,7){RunId=challenge,ActorFirst=402,Room=mode.Dungeon.Start};
                var plan=LocalOculusEntryRules.Plan(account,assets,party,mode,run,LocalEvildomWarAdmissionTests.Now);
                Check.Equal((ushort)70,plan.Character.Gameplay.Progression.Fatigue);long revision=assets.Revision+1;
                assets=plan.Assets with {Revision=revision,Receipts=plan.Assets.Receipts.ToImmutableDictionary(p=>p.Key,
                    p=>p.Value.Revision==0?p.Value with {Revision=revision}:p.Value)};
                character=plan.Character with {Revision=revision};account=account with {Selected=character,Characters=[character]};
                LocalOculusEntryRules.ValidateRun(assets,account,party,mode,run);
                Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Plan(account,assets,party,mode,run,LocalEvildomWarAdmissionTests.Now));
            }
            if(id==2)
            {
                var entry=JsonSerializer.Deserialize<LocalOculusEntryReceipt>(assets.Receipts.Values.First().Input)!;
                var bindings=Enumerable.Range(20,4).Select(value=>
                {
                    var historical=entry with {Policy=LocalOculusEntryRules.Policy,CharacterId=(ushort)value,RunId=Guid.NewGuid(),
                        DailyOrdinal=1,WeeklyOrdinal=1,DailyTicket=1,WeeklyTicket=1};
                    return new LocalOculusGuideBinding(entry.Week,(ushort)value,JsonSerializer.Serialize(historical));
                }).ToImmutableArray();
                assets=assets with {OculusGuideBindings=bindings};LocalOculusGuideBindingRules.Validate(bindings);
                Check.Throws<InvalidDataException>(()=>LocalOculusGuideBindingRules.EnsureCanEnter(assets,2,entry.Week));
                var guid=Guid.NewGuid();var party=new LocalOculusState(account.OwnerGuid,account.Epoch,account.Selected!.Id,1,guid,1,id,
                    LocalOculusPhase.Starting,8,[65],7,mode.SourceHash){Members=[account.Selected.Id]};
                var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected.Id,LocalDungeonPhase.Loading,-63,
                    [mode.Dungeon.Id],mode.Dungeon,7){RunId=guid,ActorFirst=402,Room=mode.Dungeon.Start};
                var fifth=LocalOculusEntryRules.Plan(account,assets,party,mode,run,LocalEvildomWarAdmissionTests.Now);
                Check.True(bindings.SequenceEqual(fifth.Assets.OculusGuideBindings));LocalOculusGuideBindingRules.ValidateTransition(assets,fifth.Assets);
                assets=assets with {OculusGuideBindings=[]};
            }
            Check.Equal(260,assets.Receipts.Count);Check.True(assets.OculusGuideBindings.IsEmpty);
            Check.Equal((byte)0,LocalOculusEntryRules.Read(assets,LocalEvildomWarAdmissionTests.Now).WeeklyUsed);
        }
        return Task.CompletedTask;
    }
}
