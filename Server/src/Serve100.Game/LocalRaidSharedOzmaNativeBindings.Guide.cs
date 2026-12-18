using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidSharedOzmaNativeBindings
{
    public const string GuidePolicy="SourceDeclaredOzmaGuideBossV1";
    public static ImmutableDictionary<uint,LocalRaidSharedOzmaNativeSourceInput> RequiredGuideDungeonSources {get;}=ImmutableDictionary.CreateRange(new[]
    {
        KeyValuePair.Create<uint,LocalRaidSharedOzmaNativeSourceInput>(400001551,new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_1/400001551_Area_1_Guide.dgn",1330,"336064E98C922B598CDFBFE1934BFD51AD3B571610DF2CD768705C36AEC2CE30")),
        KeyValuePair.Create<uint,LocalRaidSharedOzmaNativeSourceInput>(400001552,new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_2/400001552_Area_2_Guide.dgn",1830,"EF7623FC78BCE8EA964C1CB423D909B8FAB417FA3FF29681240CFA41FCA2BF76")),
        KeyValuePair.Create<uint,LocalRaidSharedOzmaNativeSourceInput>(400001553,new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_3/400001553_Area_3_Guide.dgn",1380,"B19811FB8F1481799796BCC375EAFE6D8017CF035FB3D0C1046C1CDEEDB314CB")),
        KeyValuePair.Create<uint,LocalRaidSharedOzmaNativeSourceInput>(400001554,new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Elinos/400001554_Elinos_Guide.dgn",1180,"10DCE9109B6547A34AC54E1630093C36BBDD7E89958A54110961CF1DD4312A8D")),
        KeyValuePair.Create<uint,LocalRaidSharedOzmaNativeSourceInput>(400001555,new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase2/400001555_Ellerinon_Guide.dgn",4570,"E9EE9FE5EDE3178F3E1464EA13C3B39342968771362906FE8B8A168E70D1ADDF")),
    });
    // Actual requested MAP/MOB entries, frozen independently from the caller's layout.
    public static ImmutableArray<LocalRaidSharedOzmaNativeSourceInput> RequiredGuideActorSources {get;}=
    [
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_1/Map/400004336_Boss_Trocar.map",1830,"F27073E1E8C77D082C44E33D4254B67FDFB201D698012DC0BF1DDC04C2C72D6B"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_1/Map/400004337_Boss_Despero.map",1905,"C7033F18589C06DDA8ADCF8FF6C221FB28D599E354D80AE98B3894B55B1F7896"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_1/Map/400004344.map",2105,"C40B9E34475C2A1B4CC698D68E7F0B94ADCC0D8481042D64B6C71F1826582482"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_2/Map/400004350_Boss_General.map",2005,"B1FCB37201C6A4DDB39C2D455A1D12C773917127C65A2C4B9B3DA2F7688DB34A"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_2/Map/400004351_Boss_Leonit.map",2015,"CB54639398E01E616BD3E3B2666A314F8157BE2C184333913C93A5AF4A5F8375"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_2/Map/400004352_Boss_K.map",1615,"63E79D57526D9529E3C47A8BC3C5F68EF2399CA1C9993F230B6481AE01D3F556"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_3/Map/400004358.map",1570,"02A20BEF16114AE4E751C5176DA97F6630A7EA36109B0CA0A9608A8683258CEA"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_3/Map/400004360_Boss_Scalpel.map",1460,"BE9889B4D03D16AEE1334D11C43E826A92C9D6DE50A38DDAB3863432B5FD4AB7"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase1/Area_3/Map/400004361_Boss_Venta.map",1945,"8EF2201B1C60A1CD46CF157CD053B458C5B8DEA69FF0BC78670D5E58DBF41DA9"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase2/Map/400004367_Boss_Banya.map",3105,"B756DDD7615349918412A4C9202ECFE3AAE5FCB2C0CFDF7CE6048DB157372480"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase2/Map/400004368_Boss_Ozma_P1.map",1910,"5AC3630E7E09E5D5DA698BB6DD47B62F3E29325DD5C6D23F661BA810CCB492A8"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase2/Map/400004369_Boss_Astaroth.map",1325,"113766F975D85B257352ACE054571B3B2117844C69BF21C743B6A95D1B6D2DFC"),
        new("Contents/2021/Ozma_Guide/Dungeon/Raid/Phase2/Map/400004370_Boss_Ozma_P2.map",1885,"C4C9FDEFCE0A6485EE875FD3BFDDB8F9ABF4033468A681AF155E525E11794052"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/Despero/Despero_OZ_Raid.mob",1920,"6639894E81B98CA7C1282F1FC3986ECD1F25CB88FD1BCC4E6E403DEE4812B9BB"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/Draug/Draug/Draug_OZ_Raid.mob",2080,"8F99C70CA4030AA821D2BEC6B956FCF2B22DA6A662E67544DEA3DF463D6D5C5F"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/Gneral_Karelin/Gneral_Karelin.mob",1915,"FA0989F6B933005FCCE627F6EDC884B6DA891BBF5ACC473B2C85D398C75710D8"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/InvasiveTrocar/InvasiveTrocar.mob",2425,"57149F9B351E19F52B81B474226B81409FF08422CD7C2977660F322E6C198E93"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/Jet/Jet.mob",2320,"33030D0FD30483A66BE30CF85FBB6070359640B15507F91D864AEA7FA73D0CEB"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/K/K.mob",2260,"15D709921B47ED2E120E8EBF5F93A27871315FFE7349720EB296331F822C061F"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/Leonit/Leonit.mob",1780,"B36A8644F5F84B07F37A90641A26AC458F40D3EAFA9B57BB1FB16C809ADF0FCF"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/Scalpel/Scalpel.mob",2045,"B875AEFD3B48EE5AF1940761D1B2D2986C1BE0E4FFE50F6F35E64255F2898478"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase1/Boss/Venta/Venta.mob",2320,"5B1B5F7EA30D5312DE09B9ED63C438F0BCBF6EED6157A5E33D81BC34BEB2B994"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/Astaroth/Astaroth.mob",1950,"8BE39220F3D47B3AFA7C2ECFA546044357D33C7A02BCA488AE2C513E8C635415"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/MidnightBlack/MidnightBlack.mob",2280,"A65C31BB639318A9402B232DB17F241F977700420FBC4650FB3F476E6C98E264"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Ozma.mob",3925,"720F72514DBD2A6892E76B315744A0F7A9FEFB1FDB284B3A4465A812E385DA97"),
    ];
    public static ImmutableArray<LocalRaidSharedOzmaNativeSourceInput> RequiredGuideWindowAndTerminalSources {get;}=
    [
        new("Contents/2021/Ozma_Guide/EtcPassiveObject/PathConnect/PathConnect_O_to_A.obj",70,"F12EE8D7D48ABFD2776C713E287C311A2E12E6430CDA85E804AFEF4AE26A5A3B"),
        new("Contents/2021/Ozma_Guide/EtcPassiveObject/PathConnect/PathConnect_A_to_O.obj",70,"C31123446F6C511F56AEC95F23221E1FFB85F1F91FF51D9B7B23FCF361A6BE7C"),
        new("Contents/2021/Ozma_Guide/EtcPassiveObject/PathConnect/Action/Basic_PathConnect_O.act",175,"A7DF152F818D82EAB127C4ED20BAAEEE45C37CE6543EB4F5C7E515FC64D73000"),
        new("Contents/2021/Ozma_Guide/EtcPassiveObject/PathConnect/Action/Basic_PathConnect_A.act",205,"73DF02B6D9B9C2B3942CF573DF38AEE5E9794273DCD55E65E843AB5986069224"),
        new("Contents/2021/Ozma_Guide/EtcPassiveObject/PathConnect/Action/Etc_PathConnect_Open_0.act",115,"718A093FCDA695B80EC7C9AB16DF89629F12568AE367C190BBF1720B41297AF8"),
        new("Contents/2021/Ozma_Guide/EtcPassiveObject/PathConnect/Action/Etc_PathConnect_Open_1.act",235,"E831ADB56F193DF35F0CD60D4594D5A25F169AB7D0DAF383F47EAA568B5C130D"),
        new("Contents/2021/Ozma_Guide/EtcPassiveObject/PathConnect/Action/Etc_PathConnect_O_to_A.act",185,"6FA6EDB0A708A944AC9D6F1F65B736CA24F4EBA93C916D792F7A9CD552842C55"),
        new("Contents/2021/Ozma_Guide/EtcPassiveObject/PathConnect/Action/Etc_PathConnect_A_to_O.act",185,"5D7C440912CE00D01E4547B9B7AF00BB3E728CEB68223152118AEFA25413F88B"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/Astaroth/Action/Last.act",315,"9C13F25345054BDF92E15AD1C3F839E3BE8714173A12FAFD96AAC7DB93EE4E87"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/2p_Pattern_Counter_Start.act",875,"88B391B7C3DCD33EECD0E920F1B13BD7AE31596CFC12D73595B06DF10330204F"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/Guide_5Chain.act",260,"26E8138713D6BC5CE42B26A4637510484E56E03689F2E1145284443CF3D3BD41"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/Guide_Emblem.act",260,"55EC23D4DB733A7B81493358B31F067CB6FD278299AA2D6DF7DA038BD9057BE1"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/Guide_HW.act",260,"3F79AE124B5C019F11CC50D3A370183611B56909A490573E9A79DB8BB5826E4E"),
        new("Contents/2021/Ozma_Raid/Monster/Raid/Phase2/Boss/ThroneOfTheChaos/Ozma/Action/Guide_Nocturnes.act",260,"751BBAE341C551849545B20312704E0A78CA0135217A58DD3CF2EAF3BD5C02D4"),
    ];
    public static ImmutableArray<LocalRaidSharedOzmaNativeSourceInput> RequiredGuideSources=>RequiredScriptSources.AddRange(RequiredGuideActorSources).AddRange(RequiredGuideWindowAndTerminalSources).DistinctBy(row=>row.Path,StringComparer.OrdinalIgnoreCase).ToImmutableArray();
    // The actual Guide ACT's SHOW GUIDE WINDOW reports its own OZMA SYMBOL KEY
    // through the existing C654 adapter. This is a source-qualified UI report,
    // not damage, a death, an arbitrary source write or a client-owned timer.
    public StageOwnerSymbolValue? TryGuideWindowFact(StageProgram program,StageExecutionState stage,LocalRaidSharedRun run,uint key,uint value)
    {
        if(key is <260 or >264)return null;
        int active=key==264?255:checked((int)key-14);
        if(Mode!=LocalRaidMode.Guide||program.RaidType!=7||program.Mode!=Mode||SourceIdentity!=StageRuntimeKernel.SourceIdentity(program)
            ||stage.Scope.RaidType!=7||stage.Scope.StageIndex!=1||stage.Scope.SourceIdentity!=SourceIdentity
            ||!Matches(run.Prepared)||!LocalRaidOzmaModeRules.IsBossRun(run)||!LocalRaidOzmaModeRules.IsBossAlive(run)
            ||!run.Entered||run.Cleared||run.Phase!=LocalDungeonPhase.Ready||run.GroupNumber!=1
            ||run.Members is not [{Life:LocalRaidSharedMemberLife.Ready}]||value!=2||stage.Symbols.GetValueOrDefault(active)!=1)
            throw new InvalidDataException("Ozma Guide UI report requires its exact current source-bound Ready boss and active window value2");
        var symbol=program.Symbols.Values.SingleOrDefault(row=>row.Key==key);
        if(string.IsNullOrEmpty(symbol.Name))throw new InvalidDataException("Ozma Guide UI symbol is absent from its canonical source");
        return new(symbol,2);
    }
    public static LocalRaidSharedOzmaNativeBindings FreezeGuide(StageProgram program,
        ImmutableArray<LocalRaidSharedOzmaNativeDungeonInput> inputs,ImmutableArray<LocalRaidSharedOzmaNativeSourceInput> sources,
        bool allowDynamicSourceHashes=false)
    {
        static InvalidDataException Bad(string message)=>new("Ozma Guide native binding: "+message);
        static bool Digest(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
        bool Same(LocalRaidSharedOzmaNativeSourceInput actual,LocalRaidSharedOzmaNativeSourceInput expected)
            =>actual.Path.Replace('\\','/').Equals(expected.Path,StringComparison.OrdinalIgnoreCase)
                &&(allowDynamicSourceHashes?actual.Bytes>0&&Digest(actual.EntrySha256)
                    :actual.Bytes==expected.Bytes&&actual.EntrySha256.Equals(expected.EntrySha256,StringComparison.OrdinalIgnoreCase));
        if(program.RaidType!=7||program.Mode!=LocalRaidMode.Guide||inputs.IsDefault||inputs.Length!=5
            ||inputs.Any(row=>row is null||row.Prepared is null||row.Prepared.Layout is null||row.Source is null||row.Constants is null)
            ||inputs.Select(row=>row.Prepared.Dungeon).Distinct().Count()!=5||sources.IsDefault||sources.Length!=RequiredGuideSources.Length
            ||sources.Any(row=>row is null||string.IsNullOrWhiteSpace(row.Path)||!Digest(row.EntrySha256)||row.Bytes<=0)
            ||sources.Select(row=>row.Path.Replace('\\','/')).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=sources.Length)
            throw Bad("Complete selected-mode dungeon and source sets required");
        foreach(var expected in RequiredGuideSources)
            if(sources.SingleOrDefault(row=>row.Path.Replace('\\','/').Equals(expected.Path,StringComparison.OrdinalIgnoreCase)) is not {} actual||!Same(actual,expected))
                throw Bad("A native script, MAP or MOB differs from the verified actual source");
        foreach(var input in inputs)
        {
            var prepared=input.Prepared;byte stage=prepared.Dungeon==400001555?(byte)1:(byte)0;
            if(prepared.RaidType!=7||prepared.Mode!=program.Mode||prepared.StageIndex!=stage||prepared.Layout.Id!=prepared.Dungeon
                ||!RequiredGuideDungeonSources.TryGetValue(prepared.Dungeon,out var expected)||!Same(input.Source,expected)
                ||!Digest(prepared.SourceHash)||!Digest(prepared.Layout.ResourceHash)||prepared.Layout.UsesOrdinaryRewards
                ||prepared.Layout.UsesOrdinaryMonsterDrops||prepared.Layout.EntryFatigueCost!=0||prepared.Layout.RoomFatigueCost!=0
                ||!program.Stages.Any(phase=>phase.WireIndex==stage&&phase.Dungeons.Any(dungeon=>(uint)dungeon.Id.Value==prepared.Dungeon)))
                throw Bad("Actual Guide DGN or prepared source/layout scope differs");
            foreach(var target in LocalRaidOzmaModeRules.GuideBossTargets.Where(row=>row.Dungeon==prepared.Dungeon))
            {
                var rooms=LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(prepared.Layout)).Where(room=>room.MapId==target.Map).ToArray();
                var phase=program.Stages.Single(row=>row.WireIndex==target.Stage);
                if(rooms.Length!=1||rooms[0].Monsters.Count(monster=>monster.Code==target.Monster&&monster.Type==3&&monster.Dummy)!=1
                    ||!phase.Rules.Any(rule=>rule.EventFilter is StageBossKilledEvent killed&&killed.Monster==target.Monster
                        &&killed.Source.ResourcePath==program.Source.RulePath))
                    throw Bad("A static declared boss or its same-source ON KILL BOSS is absent");
            }
            if(prepared.Dungeon==400001555)
            {
                if(RequiredConstants.Any(pair=>!input.Constants.TryGetValue(pair.Key,out int value)||value!=pair.Value)
                    ||input.Constants.GetValueOrDefault("c:guide")!=1)throw Bad("Actual Guide create-variable constants differ");
                foreach(var (map,code,dummy) in new[]{(400004368U,109010898U,true),(400004369U,109012564U,true),(400004370U,109010898U,false)})
                    if(!prepared.Layout.Rooms.Any(room=>room.MapId==map&&room.Monsters.Count(monster=>monster.Code==code&&monster.Type==3&&monster.Dummy==dummy)==1))
                        throw Bad("Actual phase1 Guide scene is missing");
            }
        }
        var finale=program.Stages.Single(row=>row.WireIndex==1);
        foreach(var (key,name,timer,duration,gateName) in new[]{(246,"OZMA PATTERN BWHALL START",22,40,"OZMA PATTERN BWHALL TIMER ON"),(247,"OZMA PATTERN 5CHAIN START",23,34,"OZMA PATTERN 5CHAIN TIMER ON"),(248,"OZMA PATTERN ALONE START",24,45,"OZMA PATTERN ALONE TIMER ON")})
        {
            if(!program.Symbols.TryGetValue(name,out var symbol)||symbol.Key!=key||!program.Symbols.TryGetValue(gateName,out var gate)||gate.Key!=key+14
                ||!finale.Rules.Any(rule=>rule.EventFilter is StageTimerEndedEvent {Key:var main}&&main==new StageTimerKey(StageTimerFamily.Ordinary,21,100000610)
                    &&rule.OrderedActions is [StageSetSymbol {Target:var target,Operation:StageSetOperation.AssignConstant,Operand:StageConstantOperand {Value:1}}]&&target==symbol))
                throw Bad("Guide native pattern lacks its source main-clock flag start");
            foreach(var changed in new[]{symbol,gate})
                if(finale.Rules.Count(rule=>rule.EventFilter is StageSymbolChangedEvent change&&change.Symbol==changed
                    &&rule.AllPredicates.Length==2
                    &&rule.AllPredicates.OfType<StageSymbolComparison>().Any(test=>test.Symbol==symbol&&test.Comparison==StageComparison.Equal&&test.Constant==1)
                    &&rule.AllPredicates.OfType<StageSymbolComparison>().Any(test=>test.Symbol==gate&&test.Comparison==StageComparison.Equal&&test.Constant==2)
                    &&rule.OrderedActions is [StageSetTimer {Key:var scheduled,DurationRaw:var raw}]
                    &&scheduled==new StageTimerKey(StageTimerFamily.Ordinary,timer,100000610)&&raw==duration)!=1)
                    throw Bad("Guide native pattern must wait for its own source UI timer-on2");
            if(!finale.Rules.Any(rule=>rule.EventFilter is StageTimerEndedEvent ended&&ended.Key==new StageTimerKey(StageTimerFamily.Ordinary,timer,100000610)
                &&rule.OrderedActions.OfType<StageSetSymbol>().Any(action=>action.Target==symbol&&action.Operation==StageSetOperation.AssignConstant&&action.Operand is StageConstantOperand {Value:0})))
                throw Bad("Guide native pattern lacks its source timer/flag0 end");
        }
        return new(program,inputs,sources);
    }
}
