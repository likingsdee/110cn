using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class WeiyangGroundRewardTests
{
    private static async Task ActualCompassAffixes(bool party)
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF directory is required");
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var dungeons=new LocalWeiyangDungeonCatalog(pvf);
        var odd=new LocalWeiyangOddCatalog(pvf);
        var templates=new LocalWeiyangAssetCatalog(pvf,odd,dungeons);templates.Prepare();
        var runtime=new LocalWeiyangRuntimeCatalog(pvf,dungeons);runtime.Prepare();
        var rules=new LocalWeiyangGroundRules(dungeons,runtime,odd,templates);
        if(party)rules.PreparePartyCombat();
        uint ticketId=party?490015178U:490015175U;
        var blank=new LocalWeiyangCompassState(NormalMonsterCount:21);
        var boosted=blank with {First=174,Second=146};
        var compassBonus=blank with {First=party?(byte)178:(byte)176};

        var plain=await Probe(blank,boosted);
        var changed=await Probe(boosted,blank);
        var bonus=await Probe(compassBonus,blank);
        for(int i=0;i<plain.Length;i++)
        {
            Console.WriteLine($"Weiyang affix comparison party={(party?2:1)} member={i+1} "
                +$"villains={plain[i].Villains}/{changed[i].Villains} jade={plain[i].Jade}/{changed[i].Jade} "
                +$"compass={plain[i].Compass}/{bonus[i].Compass} fragments={plain[i].Fragments}/{bonus[i].Fragments}");
            Check.Equal(0,plain[i].Villains);
            Check.Equal(1,changed[i].Villains);
            Check.Equal(2,plain[i].Jade);
            Check.Equal(3,changed[i].Jade);
            if(party)
            {
                Check.Equal(0,plain[i].Fragments);
                Check.True(bonus[i].Fragments>0,"Leader's party fragment bonus did not reach this member");
                Check.Equal(0,bonus[i].Compass);
            }
            else
            {
                Check.Equal(0,plain[i].Compass);
                Check.True(bonus[i].Compass>0,"Single compass bonus failed the controlled remainder draw");
            }
        }

        async Task<(int Villains,int Jade,int Compass,int Fragments)[]> Probe(LocalWeiyangCompassState leaderState,LocalWeiyangCompassState followerState)
        {
            var executor=new PartySessionExecutor();
            await using var one=new GameSession(16,executor);
            await using var two=new GameSession(16,executor);
            var leader=new LocalPartyDungeonCoordinatorTests.Player(one,69);
            LocalPartyDungeonCoordinatorTests.Player[] players=party?[leader,new(two,69)]:[leader];
            await using var fixture=await LocalPartyDungeonStoreTests.Fixture.Create(players.Select(p=>p.Session.Id).ToArray(),
                new LocalEntryTests.SyntheticTemplates().Get(0)!);
            var store=fixture.Store;executor.Store=store;var token=fixture.Token;
            var leaderTicket=Guid.NewGuid();var followerTicket=Guid.NewGuid();
            var lobby=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,600,300,5)){SpecialChannelId=69,SelectionGeneration=1};
            foreach(var player in players)
            {
                var before=fixture.Members.Single(m=>m.Account.OwnerGuid==player.Session.Id).Account;
                using var select=await store.PrepareSaveAsync(before,before with {Phase=LocalEntryPhase.Selected},false,token);select.Commit();
                var account=select.Proposed;
                await SeedPartyCompass(fixture,account.Account,player==leader?leaderTicket:followerTicket,templates.Get(ticketId)!,
                    player==leader?leaderState:followerState);
                var assets=await store.ReadAssetsAsync(account,token);
                var selected=account.Selected!;var profile=selected.Gameplay;
                var qualified=selected with {Level=100,Gameplay=profile with {Quests=profile.Quests with {Cleared=profile.Quests.Cleared.SetItem(8718,1)},
                    Progression=profile.Progression with {Hp=100,Fatigue=156,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
                using var write=await store.PrepareGameplayChangeAsync(account,assets,qualified,assets,token);write.Commit();
                var peer=new LocalPartyPeerEndpoint(0x0100007F,0x0100007F,checked((ushort)(24000+qualified.Id)),0,1500);
                await player.Publish(write.ProposedAccount,write.ProposedAssets,lobby,new LocalPartyPeerState(player.Session.Id,account.Epoch,peer,1));
            }

            var body=new byte[18];body[13]=2;
            var enter=new LocalWeiyangDungeonCommand(1,2,0,[..body]);
            await using var world=new LocalPartyWorld();
            if(party)
            {
                var member=players[1];
                Check.True((await world.InviteAsync(leader.Identity,member.Identity,1)).Accepted);
                Check.True((await world.AnswerAsync(member.Identity,leader.Identity.Character,true)).Accepted);
                var coordinator=new LocalPartyDungeonCoordinator(world,store,store,store,new ChannelTowns(),new ChannelNoDungeons(),
                    guildEventPlannerFactory:(_,_)=>new FoundationExecutor(),weiyang:new(dungeons,runtime,odd,templates));
                var result=await coordinator.ExecuteAsync(leader.Identity,enter,token);
                Check.True(result.Accepted,result.Reason??"Party affix admission failed");
            }
            else
            {
                var entry=new LocalWeiyangEntryExecutor(store,new ChannelTowns(),dungeons,runtime,odd,templates,new FoundationExecutor(),true,random:_=>0);
                var effect=await entry.ExecuteAsync(enter,new(one.Id,one.Snapshot),token);
                Check.True(effect.Prepared is not null,(effect.Outcome as LocalWeiyangDungeonOutcome)?.Reason??"Solo affix admission failed");
                using var write=effect.Prepared!;
                var result=(LocalWeiyangDungeonOutcome)write.Success.Outcome!;
                Check.True(write.Commit() is null);
                await leader.Publish(result.StateChanges.ToArray());
            }

            var leaderRun=leader.Session.Snapshot.Get<LocalDungeonState>()!;
            var keys=new HashSet<uint>();
            var observations=new List<(int,int,int,int)>();
            foreach(var player in players)
            {
                var run=player.Session.Snapshot.Get<LocalDungeonState>()!;
                var assets=await store.ReadAssetsAsync(player.Account,token);
                var committed=LocalWeiyangEntryRules.RequireCommitted(player.Account,assets,run);
                Check.Equal(leaderTicket,committed.Compass.InstanceId);
                Check.Equal(leaderState,committed.Compass.Attributes.WeiyangCompass);
                Check.True(!assets.Items.Any(item=>item.InstanceId==leaderTicket));
                if(player!=leader)Check.Equal(followerState,assets.Items.Single(item=>item.InstanceId==followerTicket).Attributes.WeiyangCompass);
                Check.Equal(leaderRun.RunId,run.RunId);
                Check.Equal(leaderRun.WeiyangEntry!.RunPlan.Hash,run.WeiyangEntry!.RunPlan.Hash);
                Check.Equal(leaderRun.ActorFirst,run.ActorFirst);
                var definition=run.Definition!;
                var room=definition.Rooms.Single(r=>r.X==definition.BossX&&r.Y==definition.BossY);
                var boss=room.Monsters.Single(m=>m.Type==3&&m.BlocksRoom&&!m.Dummy);
                run=run with {Room=room,Phase=LocalDungeonPhase.Ready,InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+room.Monsters.IndexOf(boss)));
                var drops=new LocalWeiyangDropCatalog(new Inner(),rules,_=>0).Roll(run,actor,boss);
                var ground=LocalDungeonDropRules.Freeze(run,room,actor,run.CharacterId,drops);
                foreach(var item in ground)
                {
                    Check.True(keys.Add(item.ObjectKey),"Two recipients shared a ground object key");
                    Check.Equal(party?run.CharacterId:(ushort)0,item.Reward.Weiyang!.Domain.Recipient);
                    rules.ValidateRecipe(item.Reward);
                }
                if(ground.Any(g=>g.Reward.Template?.TemplateId==490017334))
                    await CheckAffixFragmentPickup(player,run,actor,fixture,rules);
                // Land exactly on the unmodified compass pool's failure boundary, with the same
                // sample for both tickets. The two raw jade groups use a separate all-zero vector.
                var soloGroup=dungeons.GetDropResources(1)!.Roles.Single(r=>r.Tag=="boss").Groups.Single(g=>g.Tag=="group single play");
                int threshold=(int)(soloGroup.Entries.Aggregate(0UL,(sum,e)=>sum+e.Weight)%LocalWeiyangDropPlanner.WeightUnit);
                int EdgeDraw(int bound)=>bound switch
                {
                    (int)LocalWeiyangDropPlanner.WeightUnit=>threshold,
                    (int)LocalWeiyangDropPlanner.WeightUnit*4=>threshold*4,
                    _=>0
                };
                var edge=new LocalWeiyangDropCatalog(new Inner(),rules,EdgeDraw).Roll(run,actor,boss);
                observations.Add((run.WeiyangEntry.RunPlan.DynamicSpawns.Count(s=>s.Role=="villain"),
                    drops.Count(x=>x.Template?.Kind==LocalItemKind.WeiyangOdd),
                    edge.Count(x=>x.Template?.Kind==LocalItemKind.WeiyangCompass),
                    drops.Count(x=>x.Template?.TemplateId==490017334)));
            }
            return observations.ToArray();
        }
    }

    private static async Task CheckAffixFragmentPickup(LocalPartyDungeonCoordinatorTests.Player player,LocalDungeonState run,
        ushort actor,LocalPartyDungeonStoreTests.Fixture fixture,LocalWeiyangGroundRules rules)
    {
        var store=fixture.Store;var token=fixture.Token;var account=player.Account;
        var assets=await store.ReadAssetsAsync(account,token);
        CommandContext Context()=>new(player.Session.Id,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)
            .Add(typeof(LocalChannelState),player.Session.Snapshot.Get<LocalChannelState>()!)));
        var character=account.Selected!.Id;
        var kill=LocalGuildPartyDungeonTests.Death(actor,character);
        var catalog=new LocalWeiyangDropCatalog(new Inner(),rules,_=>0);
        var combat=new LocalDungeonCombatExecutor(store,new EmptyQuests(),new Progression(),new Experience(),new FoundationExecutor(),true,catalog);
        var effect=await combat.ExecuteAsync(kill,Context(),token);
        Check.True(effect.Prepared is not null,(effect.Outcome as LocalDungeonCombatOutcome)?.Reason??"Personal death receipt was not prepared");
        using(var write=effect.Prepared!)
        {
            var outcome=(LocalDungeonCombatOutcome)write.Success.Outcome!;
            Check.True(write.Commit() is null);account=outcome.Account;assets=outcome.Assets!;run=outcome.Run;
        }
        var fragment=run.GroundDrops.Values.Single(d=>d.Reward.Template?.TemplateId==490017334);
        byte[] body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,fragment.ObjectKey);
        var pickup=new LocalDungeonPickupCommand(fragment.ObjectKey,[..body]);
        var picker=new LocalDungeonPickupExecutor(store,new FoundationExecutor(),weiyang:rules);
        var pending=await picker.ExecuteAsync(pickup,Context(),token);
        Check.True(pending.Prepared is not null,(pending.Outcome as LocalDungeonPickupOutcome)?.Reason??"Personal fragment pickup failed");
        LocalDungeonPickupOutcome picked;
        using(var write=pending.Prepared!)
        {
            picked=(LocalDungeonPickupOutcome)write.Success.Outcome!;
            Check.True(write.Commit() is null);account=picked.Account;assets=picked.Assets!;run=picked.Run;
        }
        var added=assets.Items.Single(i=>i.Template.TemplateId==490017334);
        Check.Equal((byte)45,added.Location);Check.Equal(fragment.Reward.ItemCount,added.Count);
        var cold=fixture.Cold();
        var restored=await cold.ReadLocalEntryAsync(player.Session.Id,account.Epoch,token);
        Check.True((await cold.ReadAssetsAsync(restored,token)).Items.Any(i=>LocalItemRules.Same(i,added)));
        var duplicate=await picker.ExecuteAsync(pickup,Context(),token);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)duplicate.Outcome!).Result);
        Check.True(duplicate.Prepared is null);
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,43,3,body),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();
        var context=new RouteContext(player.Session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        await LocalDungeonDropsModule.ProjectPickupAsync(request,context,picked,token);
        Check.True(frames.Any(f=>f.Opcode==13&&f.Class==0&&f.Body.Length>1&&f.Body[0]==45),"Missing account material bag refresh");
    }
}
