using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class LocalAuraTeleportTests
{
    internal static readonly LocalSpecialTemplate Aura=new(401590070,LocalSpecialItemKind.Avatar,9,45,1,ushort.MaxValue,new('C',64));
    internal sealed class Catalog:ILocalTeleportCatalog
    {
        public LocalTeleportDefinition? Get(uint id)=>new LocalTeleportTests.Catalog().Get(id);
        public LocalAuraTeleportDefinition? GetAura(uint id)=>id==Aura.TemplateId
            ?new(id,Aura.ResourceHash,3,300000,[LocalTeleportTests.Arrival],new('B',64)):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Aura teleport accepts only native zero-source mode2 or3 requests",Wire);
        yield return("Aura teleport catalog freezes solo ability modes and seconds cooldown without granting party abilities",Resources);
        yield return("Aura teleport requires worn source preserves items and shares atomic position cooldown and replay",()=>Transactions(false));
        yield return("Client100 aura teleport command resolves the worn aura and commits position and cooldown",AuraCommand);
    }
    internal static byte[] WorldMapBody()
    {
        var body=new byte[18];
        BinaryPrimitives.WriteUInt32LittleEndian(body,uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8),LocalTeleportTests.Arrival.Town);
        body[12]=(byte)LocalTeleportTests.Arrival.Area;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(13),LocalTeleportTests.Arrival.X);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15),LocalTeleportTests.Arrival.Y);
        body[17]=LocalTeleportTests.Arrival.Direction;
        return body;
    }
    private static async Task AuraCommand()
    {
        await using var f=await New("aura-command");await Seed(f);long now=2000000000000;
        Check.True(LocalTownRules.Point(f.Account.Selected!)!=LocalTeleportTests.Arrival);
        var executor=new LocalTeleportExecutor(f.AssetsStore,new Catalog(),new LocalTeleportTests.Towns(),new FoundationExecutor(),()=>now);
        var request=new LocalAuraTeleportCommand(12,LocalTeleportTests.Arrival.Town,(byte)LocalTeleportTests.Arrival.Area,
            LocalTeleportTests.Arrival.X,LocalTeleportTests.Arrival.Y);
        var used=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.Used,used.Result);
        Check.Equal(LocalTeleportTests.Arrival,LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(now,f.Account.Selected!.Gameplay.AuraTeleportUsedAt);
        await using var missing=await New("aura-command-missing");
        var rejected=(LocalTeleportOutcome)missing.Apply(await new LocalTeleportExecutor(missing.AssetsStore,new Catalog(),
            new LocalTeleportTests.Towns(),new FoundationExecutor(),()=>now).ExecuteAsync(request,missing.Context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.Rejected,rejected.Result);
        Check.True(rejected.Reason!.Contains("not prepared",StringComparison.Ordinal));
    }
    private static Task Resources()
    {
        const string text="[equipment type]\n`[aurora avatar]` 0\n[aura ability]\n`[upgrade solo teleport]` 300\n[/aura ability]\n";
        var catalog=new LocalTeleportCatalog("[warp town]\n39 0 582 177\n",new('B',64));
        catalog.PrepareAura(Aura.TemplateId,text,Aura.ResourceHash);
        Check.Equal((byte)3,catalog.GetAura(Aura.TemplateId)!.NativeMode);
        Check.Equal(300000u,catalog.GetAura(Aura.TemplateId)!.CooldownMilliseconds);
        var solo=LocalTeleportCatalog.ParseAura(Aura.TemplateId,text.Replace("upgrade solo teleport","solo teleport").Replace("300","600"),Aura.ResourceHash,
            [LocalTeleportTests.Arrival],new('B',64));
        Check.Equal((byte)2,solo.NativeMode);Check.Equal(600000u,solo.CooldownMilliseconds);
        foreach(string bad in new[]{text.Replace("upgrade solo teleport","party teleport"),text.Replace("300","-1"),
            text.Replace("300","2147484"),text.Replace("aurora avatar","hat avatar"),text+"[aura ability]\n`[solo teleport]` 600\n[/aura ability]\n"})
            Check.Throws<InvalidDataException>(()=>LocalTeleportCatalog.ParseAura(Aura.TemplateId,bad,Aura.ResourceHash,[LocalTeleportTests.Arrival],new('B',64)));
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        foreach(byte mode in new byte[]{2,3})
        {
            var body=Convert.FromHexString("0000000000000027000000004602B10003");body[^1]=mode;
            var request=LocalTeleportPackets.Read(body);
            Check.Equal(0u,request.TemplateId);Check.Equal((ushort)0,request.Slot);Check.Equal((byte?)mode,request.NativeMode);
        }
        foreach(string bad in new[]{"0100000000000027000000004602B10003",
            "0000000000000027000000004602B10001","0000000000000027000000004602B100"})
            Check.Throws<ProtocolException>(()=>LocalTeleportPackets.Read(Convert.FromHexString(bad)));
        var world=LocalAuraTeleportPackets.Read(WorldMapBody());
        Check.Equal(uint.MaxValue,world.User);Check.Equal(uint.MaxValue,world.Npc);
        Check.Equal((uint)LocalTeleportTests.Arrival.Town,world.Town);
        Check.Equal((byte)LocalTeleportTests.Arrival.Area,world.Area);
        Check.Equal(LocalTeleportTests.Arrival.X,world.X);Check.Equal(LocalTeleportTests.Arrival.Y,world.Y);
        Check.Equal(LocalTeleportTests.Arrival.Direction,world.Direction);
        // Production 100CN C2S frame 31 bytes: 13-byte header and an 18-byte body.
        var observed=PacketCodec.Decode(Convert.FromHexString("01CE011F0000004B1C1AA62700FFFFFFFFFFFFFFFF2600000005A1008A0105"),
            TransportKind.Game,PacketDirection.ClientToServer);
        Check.Equal(18,observed.Body.Length);
        var compact=LocalAuraTeleportPackets.Read(observed.Body);
        Check.Equal(38u,compact.Town);Check.Equal((byte)5,compact.Area);
        Check.Equal((ushort)161,compact.X);Check.Equal((ushort)394,compact.Y);
        Check.Equal((byte)5,compact.Direction);
        var padded=new byte[32];WorldMapBody().CopyTo(padded,0);
        Check.Equal((uint)LocalTeleportTests.Arrival.Town,LocalAuraTeleportPackets.Read(padded).Town);
        var tail=padded.ToArray();tail[31]=1;
        var user=WorldMapBody();BinaryPrimitives.WriteUInt32LittleEndian(user,0);
        var npc=WorldMapBody();BinaryPrimitives.WriteUInt32LittleEndian(npc.AsSpan(4),0);
        var direction=WorldMapBody();direction[17]=4;
        var town=WorldMapBody();BinaryPrimitives.WriteUInt32LittleEndian(town.AsSpan(8),256);
        var x=WorldMapBody();BinaryPrimitives.WriteUInt16LittleEndian(x.AsSpan(13),32768);
        foreach(var invalid in new[]{WorldMapBody()[..17],tail,user,npc,direction,town,x})
            Check.Throws<ProtocolException>(()=>LocalAuraTeleportPackets.Read(invalid));
        return Task.CompletedTask;
    }
    internal static async Task Seed(Fixture f)
    {
        var c=f.Account.Selected!;
        var special=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,[new(Aura,new(1234567,45),new byte[153].ToImmutableArray(),
            new(Guid.Empty,[],[],0))]);
        c=c with {Gameplay=special};
        await f.Save(c,LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(LocalTeleportTests.Item,2,new(0,0))));
        c=f.Account.Selected!;
        var worn=LocalSpecialMoveRules.Plan(f.Account,c.Gameplay,new(1,1,0,Aura.TemplateId,1,3,9,0,0,uint.MaxValue,0,0));
        await f.Save(c with {Gameplay=worn.Next},f.Assets);
    }
    internal static async Task Transactions(bool mysql)
    {
        await using var f=mysql?await NewMySql():await New("aura-teleport");await Seed(f);long now=2000000000000;
        var executor=new LocalTeleportExecutor(f.AssetsStore,new Catalog(),new LocalTeleportTests.Towns(),new FoundationExecutor(),()=>now);
        var request=new LocalTeleportCommand(11,0,0,0,39,0,582,177,3);
        var original=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        var definition=new Catalog().GetAura(Aura.TemplateId)!;
        foreach(var source in new[]{original with {Location=1,Slot=0},original with {Slot=11},
            original with {Template=original.Template with {ResourceHash=new('D',64)}},
            original with {Attributes=original.Attributes with {ExpiresAt=now/1000-1}}})
        {
            var c=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {SpecialAssets=new([source])}};
            Check.Throws<InvalidDataException>(()=>LocalTeleportRules.PlanAura(f.Account with {Selected=c},f.Assets,request,definition,now,new LocalTeleportTests.Towns()));
        }
        foreach(var invalid in new[]{request with {NativeMode=2},request with {Slot=1},request with {TemplateId=LocalTeleportTests.Item.TemplateId},
            request with {X=32767},request with {Town=256}})
            Check.Throws<InvalidDataException>(()=>LocalTeleportRules.PlanAura(f.Account,f.Assets,invalid,definition,now,new LocalTeleportTests.Towns()));
        var same=f.Account with {Selected=f.Account.Selected! with {Town=39,Area=0,X=582,Y=177}};
        Check.Throws<InvalidDataException>(()=>LocalTeleportRules.PlanAura(same,f.Assets,request,definition,now,new LocalTeleportTests.Towns()));
        var plan=LocalTeleportRules.PlanAura(f.Account,f.Assets,request,definition,now,new LocalTeleportTests.Towns());
        Check.Throws<InvalidDataException>(()=>LocalTeleportRules.Validate(f.Account,f.Assets,plan with {Character=plan.Character with {Level=100}}));
        async Task Sql(string sql)
        {
            if(mysql){await ExecuteMySql(f,sql);return;}
            await using var db=new SqliteConnection("Data Source="+f.Path);await db.OpenAsync();
            using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
        }
        await Sql(mysql?"""
            CREATE TRIGGER aura_teleport_fail BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN IF NEW.town<>OLD.town THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='aura teleport rollback'; END IF; END
            """:"""
            CREATE TRIGGER aura_teleport_fail BEFORE UPDATE ON local_entry_characters WHEN NEW.town<>OLD.town
            BEGIN SELECT RAISE(ABORT,'aura teleport rollback'); END
            """);
        var before=f.Assets;var origin=LocalTownRules.Point(f.Account.Selected!);
        var failed=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.PersistenceFailure,failed.Result);await f.ColdUnchanged(before);
        Check.Equal(origin,LocalTownRules.Point(f.Account.Selected!));Check.Equal(0L,f.Account.Selected!.Gameplay.AuraTeleportUsedAt);
        await Sql("DROP TRIGGER aura_teleport_fail");
        var used=(LocalTeleportOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.Used,used.Result);
        Check.Equal(LocalTeleportTests.Arrival,LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(now,f.Account.Selected!.Gameplay.AuraTeleportUsedAt);Check.Equal(0L,f.Account.Selected!.Gameplay.TeleportPotionUsedAt);
        Check.Equal(2u,f.Assets.Items.Single().Count);Check.True(LocalSpecialAssetsRules.Same(original,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single()));
        var context=new CommandContext(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
            .Add(typeof(LocalTeleportReplay),used.Replay!).Add(typeof(LocalTownRecovery),used.Recovery!)));
        var replay=(LocalTeleportOutcome)(await executor.ExecuteAsync(request,context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.Replay,replay.Result);
        var cooling=(LocalTeleportOutcome)(await executor.ExecuteAsync(request with {Sequence=12},f.Context,default)).Outcome!;
        Check.Equal(LocalTeleportStatus.Rejected,cooling.Result);Check.True(cooling.Reason!.Contains("cooling down",StringComparison.Ordinal));
        var cold=mysql?await ColdAccount(f):await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(now,cold.Selected!.Gameplay.AuraTeleportUsedAt);
        Check.Equal(2u,(await f.ReadColdAssets(cold)).Items.Single().Count);
    }
}
