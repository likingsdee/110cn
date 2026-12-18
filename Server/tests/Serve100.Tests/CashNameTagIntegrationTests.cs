using MySqlConnector;
using System.Buffers.Binary;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashNameTagIntegrationTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Cash name tag real TCP64 MySQL rollback renewal replacement replay cart refusal and cold N2 state",CommerceIntegrationTests.CashNameTagTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield break;}
}

internal static partial class CommerceIntegrationTests
{
    private static LocalCommerceCatalog NameTagCommerce()=>CommerceTests.FixtureCatalog(cashSuffix:CashNameTagTests.Rows,change:(texts,indices)=>
    {
        foreach(uint id in new[]{CashNameTagTests.Template,CashNameTagTests.OtherTemplate})
        {
            string path="equipment/test-nametag-"+id+".equ";texts[path]=CashNameTagTests.Definition;
            ((Dictionary<long,string>)indices["equipment"])[id]=path;
        }
    });
    private static byte[] NameTagCart(params uint[] commodities)
    {
        byte[] body=CommerceTests.CashCartBody(commodities);
        for(int i=0;i<commodities.Length;i++)if(commodities[i]!=99)body[6+15*i]=255;
        return body;
    }
    private static void AssertNameTagPair(byte[] body,byte mode,LocalNameTagState? state,bool pet=false)
    {
        Check.Equal(mode,body[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        int at;
        if(mode==1)
        {
            Check.Equal(92u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(31)));
            Check.Equal((byte)0,body[128]);Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(129)));
            // Native033EEE0F consumes the jade count after the equipment U32, before the buff/name-tag block.
            Check.Equal((byte)0,body[133]);at=137;
        }
        else if(mode==3)
        {
            Check.Equal(92u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(23)));
            Check.Equal(pet?(byte)1:(byte)0,body[120]);at=121;
            if(pet)
            {
                Check.Equal((byte)26,body[at]);Check.Equal(63022u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+1)));
                Check.Equal(123456789u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+5)));
                Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at+24)));
                // Native033EE1D7/1EB/1F8 and033EE201 follow the old60-byte creature prefix.
                Check.Bytes(Convert.FromHexString("0000000000000000000000000400000000000000"),body.AsSpan(at+60,20).ToArray());at+=80;
            }
            Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)));at+=4;
            Check.Equal((byte)0,body[at++]); // Empty native jade block.
        }
        else
        {
            Check.Equal((byte)0,mode);at=78;
            uint nameLength=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at));Check.True(nameLength<=29);at+=4+checked((int)nameLength)+6;
            Check.Equal((byte)14,body[at++]);
            for(byte slot=0;slot<14;slot++)
            {
                Check.Equal(slot,body[at]);Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+1)));
                Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+5)));at+=19;
            }
        }
        Check.Equal(state?.TemplateId??0,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)));
        Check.Equal(checked((uint)(state?.ExpiresAt??0)),BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+4)));
        if(mode is 1 or 3)Check.Equal((byte)255,body[at+8]);
    }
    private static async Task<LocalNameTagState> NameTagPurchase(Fixture fixture,Socket socket,uint[] commodities,ushort sequence,long cera,int count,byte model=255)
    {
        var body=NameTagCart(commodities);body[6]=model;
        await Send(socket,64,body,sequence);
        for(int i=0;i<commodities.Length;i++)Check.Bytes(CashCartAck(commodities[i],(uint)i,(uint)commodities.Length-1),(await Expected(socket,1,64,sequence)).Body);
        byte[] wallet=new byte[13];wallet[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(1),checked((uint)cera));
        Check.Bytes(wallet,(await Expected(socket,0,53,sequence)).Body);AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body);AssertBag((await Expected(socket,0,13,sequence)).Body,500,checked((uint)count));
        var state=fixture.Account.Selected!.Gameplay.NameTag??throw new InvalidDataException("Committed name tag state is absent");
        AssertNameTagPair((await Expected(socket,0,2,sequence)).Body,1,state);
        AssertNameTagPair((await Expected(socket,0,2,sequence)).Body,0,state);
        await CashCartBarrier(socket,checked((ushort)(sequence+1000)));
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(cera,saved.Cera);Check.Equal((long)count,LocalItemRules.All(saved).Sum(row=>(long)row.Count));
        Check.True(LocalItemRules.All(saved).All(row=>row.Template.TemplateId!=CashNameTagTests.Template&&row.Template.TemplateId!=CashNameTagTests.OtherTemplate));
        return state;
    }
    private static async Task NameTagEnter(Fixture fixture,Socket socket,LocalNameTagState? expected,int count,long cera)
    {
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);
        await Send(socket,4,[0,0],10);await Until(socket,0,1378);
        await Send(socket,143,Convert.FromHexString("002400000001"),11);
        bool mode0=false,mode1=false,bag=false;
        for(int i=0;i<40;i++)
        {
            var packet=await Read(socket);
            if(packet.Class==0&&packet.Opcode==2&&packet.Body[0] is 0 or 1)
            {
                AssertNameTagPair(packet.Body,packet.Body[0],expected);
                if(packet.Body[0]==0)mode0=true;else mode1=true;
            }
            if(packet.Class==0&&packet.Opcode==13){AssertBag(packet.Body,500,checked((uint)count));bag=true;break;}
        }
        Check.True(mode0&&mode1&&bag);
        Check.Equal((byte)3,(await Expected(socket,0,14,11)).Body[0]);
        var wallet=await Expected(socket,0,53,11);AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);Check.Equal(cera,(long)BinaryPrimitives.ReadUInt32LittleEndian(wallet.Body.AsSpan(1)));
        Check.Equal((byte)2,(await Expected(socket,0,13,11)).Body[0]);
        // Entry clears both native Weiyang containers before the town-ready request.
        Check.Bytes([47,0,0],(await Expected(socket,0,13,11)).Body);
        Check.Bytes([48,0,0],(await Expected(socket,0,13,11)).Body);
        await Send(socket,120,[],12);await Expected(socket,1,120,12);
        // TownReady refreshes the full Mode1 actor, including the NameTag pair.
        AssertNameTagPair((await Expected(socket,0,2,12)).Body,1,expected);
        Check.Equal(cera,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Cera);
    }
    internal static async Task CashNameTagTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-nametag-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        // Test-owned offline wallet, before starting any connection or server owner.
        Sql(path,"UPDATE local_entry_accounts SET cera=5000,asset_revision=asset_revision+1");
        var catalog=NameTagCommerce();LocalNameTagState committed;
        await using(var fixture=await Fixture.Create(folder,path,commerce:catalog))
        {
            using var socket=await fixture.Open();await NameTagEnter(fixture,socket,null,0,5000);string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_name_tag BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='name tag rollback'");
            await Send(socket,64,NameTagCart(CashNameTagTests.SevenDay),2780);
            Check.Bytes(CashCartFailure(CashNameTagTests.SevenDay,20),(await Expected(socket,1,64,2780)).Body);
            await CashCartBarrier(socket,3780);Check.Equal(facts,CashCartFacts(path));Check.True(fixture.Account.Selected!.Gameplay.NameTag is null);
            Sql(path,"DROP TRIGGER reject_name_tag");
            long start=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var first=await NameTagPurchase(fixture,socket,[CashNameTagTests.SevenDay],2781,4700,0,model:0);
            Check.Equal(CashNameTagTests.Template,first.TemplateId);Check.True(first.ExpiresAt>=start+604800&&first.ExpiresAt<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+604800);
            facts=CashCartFacts(path);Check.Equal(first,await NameTagPurchase(fixture,socket,[CashNameTagTests.SevenDay],2781,4700,0,model:0));Check.Equal(facts,CashCartFacts(path));
            byte[] wrong=NameTagCart(CashNameTagTests.SevenDay);wrong[6]=1;
            await Send(socket,64,wrong,2782);Check.Bytes(CashCartFailure(CashNameTagTests.SevenDay,20),(await Expected(socket,1,64,2782)).Body);
            await CashCartBarrier(socket,3782);Check.Equal(facts,CashCartFacts(path));
            var extended=await NameTagPurchase(fixture,socket,[CashNameTagTests.ThirtyDay],2783,4100,0);Check.Equal(first.ExpiresAt+2592000,extended.ExpiresAt);
            start=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var replaced=await NameTagPurchase(fixture,socket,[CashNameTagTests.OtherStyle],2784,3800,0);
            Check.Equal(CashNameTagTests.OtherTemplate,replaced.TemplateId);Check.True(replaced.ExpiresAt>=start+604800&&replaced.ExpiresAt<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+604800);
            // Native02C00AA1 rejects visual17 before the shopping-basket insert.
            // Even a valid ordinary first row cannot charge or grant part of this cart.
            facts=CashCartFacts(path);
            foreach(var cart in new[]{new uint[]{99,CashNameTagTests.SevenDay},new uint[]{CashNameTagTests.SevenDay,CashNameTagTests.SevenDay}})
            {
                await Send(socket,64,NameTagCart(cart),2785);Check.Bytes(CashCartFailure(cart[0],20),(await Expected(socket,1,64,2785)).Body);
                await CashCartBarrier(socket,3785);Check.Equal(facts,CashCartFacts(path));
            }
            committed=await NameTagPurchase(fixture,socket,[CashNameTagTests.SevenDay],2786,3500,0);Check.Equal(CashNameTagTests.Template,committed.TemplateId);
            // Distinct pet identity cannot overwrite the eight-byte NameTag endpoint.
            var view=LocalEntryModule.View(fixture.Account.Selected!) with {Pet=new(63022,123456789,"PET",1,0,100,0,0,0,0)};
            AssertNameTagPair(LocalEntryPackets.Mode1(view),1,committed);AssertNameTagPair(LocalEntryPackets.Mode0(view),0,committed);
            AssertNameTagPair(LocalEntryPackets.Mode3(view),3,committed,pet:true);
            AssertNameTagPair(LocalEntryPackets.Mode1(view with {NameTag=null}),1,null);
            await Send(socket,3,[0],2787);Check.Bytes([1,0,0,0,0],(await Expected(socket,1,3,2787)).Body);
        }
        await using(var cold=await Fixture.Create(folder,path,commerce:catalog))
        {
            using var socket=await cold.Open();await NameTagEnter(cold,socket,committed,0,3500);Check.Equal(committed,cold.Account.Selected!.Gameplay.NameTag!);
            await Send(socket,3,[0],2788);Check.Bytes([1,0,0,0,0],(await Expected(socket,1,3,2788)).Body);
        }
        // A test-owned offline historical deadline exercises expired cold-load projection,
        // without waiting days, inventing item cores or clearing the durable service fact.
        long expired=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-1;
        using(var db=Open(path))using(var command=db.CreateCommand())
        {
            command.CommandText="UPDATE local_entry_characters SET gameplay_json=json_set(CONVERT(gameplay_json USING utf8mb4),'$.NameTag.ExpiresAt',@expiry)";
            command.Parameters.AddWithValue("@expiry",expired);Check.Equal(1,command.ExecuteNonQuery());
        }
        await using var final=await Fixture.Create(folder,path,commerce:catalog);using var finalSocket=await final.Open();await NameTagEnter(final,finalSocket,null,0,3500);
        Check.Equal(expired,final.Account.Selected!.Gameplay.NameTag!.ExpiresAt);Check.Equal(committed.TemplateId,final.Account.Selected.Gameplay.NameTag.TemplateId);
    }
}
