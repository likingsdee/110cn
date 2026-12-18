using MySqlConnector;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private sealed class Names : ILocalPetNameCatalog
    {public string? DefaultName(uint id,string hash)=>id==200&&hash==new string('A',64)?"PET":null;}
    private static async Task PetNamesTcp()
    {
        foreach(string saved in new[]{"PET","CustomPet"})
        {
            string folder=Path.Combine(Program.Work,"pet-names-"+saved);Directory.CreateDirectory(folder);
            await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
            // Only this isolated synthetic database is edited. The production fix does not write player names.
            using(var db=Open(path))
            {
                using var read=db.CreateCommand();read.CommandText="SELECT gameplay_json FROM local_entry_characters";
                var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((byte[])read.ExecuteScalar()!)!;
                using var write=db.CreateCommand();write.CommandText="UPDATE local_entry_characters SET gameplay_json=@json";
                write.Parameters.Add("@json",MySqlDbType.LongBlob).Value=JsonSerializer.SerializeToUtf8Bytes(profile with {SpecialAssets=profile.SpecialAssets with
                    {Items=[..profile.SpecialAssets.Items.Select(x=>x.Pet is null?x:x with {Pet=x.Pet with {Name=saved}})]}});write.ExecuteNonQuery();
            }
            void Details(WirePacket packet)
            {
                var reader=new PacketReader(packet.Body);Check.Equal((byte)1,reader.U8());Check.Equal(1u,reader.U32());
                Check.Equal((byte)80,reader.U8());Check.Equal((byte)1,reader.U8());Check.Equal(90u,reader.U32());
                reader.Raw(3);var name=reader.Block(29);Check.Bytes(saved=="PET"?[]:"CustomPet"u8.ToArray(),name.ToArray());
                Check.Equal((byte)1,reader.U8());reader.End();
            }
            await using(var fixture=await Fixture.Create(folder,path,new Names()))
            {
                using var socket=await fixture.Open();var entry=await Enter(socket);Details(entry.Single(p=>p.Opcode==105));
                Check.Equal(saved,fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Pet is not null).Pet!.Name);
                await Send(socket,19,MoveBody(7,0,200,3,26),90);
                foreach(ushort op in new ushort[]{19,13,2,13,14,14,105,2})
                {var packet=await Expected(socket,op==19?(byte)1:(byte)0,op,90);if(op==105)Details(packet);}
            }
            await using(var fixture=await Fixture.Create(folder,path,new Names()))
            {
                using var socket=await fixture.Open();var entry=await Enter(socket);Details(entry.Single(p=>p.Opcode==105));
                var row=fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Pet is not null);
                Check.Equal(saved,row.Pet!.Name);Check.Equal((ushort)26,row.Slot);
            }
        }
    }
}
