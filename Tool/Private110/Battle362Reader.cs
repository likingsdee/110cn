using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var file=Path.GetFullPath(args[0]);

using var p=new PvfResourceProvider(file,Path.GetFullPath(args[1]),budgetPolicy:ResourceBudgetPolicy.Client110);
var meta=JsonDocument.Parse(File.ReadAllText(args[2])).RootElement;
int count=0;
foreach(var entry in meta.GetProperty("changes").EnumerateArray()) {
    string path=entry[1].GetString();
    string text=p.ReadText(path,8*1024*1024);
    if(entry[0].GetInt32()==405856 && String.IsNullOrWhiteSpace(text.Replace("#PVF_File",""))) { ++count;continue; }
    string tag=Path.GetExtension(path) switch {".als"=>"[use animation]",".cam"=>"[move camera]",".ani"=>"[FRAME MAX]",".skl"=>"[level info]",".atk"=>"[attack enemy]",".equ"=>"[skill data up]",".str"=>"Chaser_special_option",_=>throw new Exception(path)};
    if(!text.Contains(tag) && !(entry[0].GetInt32()==3551081 && text.Contains("[static data]")))
        throw new Exception("invalid "+path);
    ++count;
}
Console.WriteLine("Serve100 PvfResourceProvider read {0} records",count);
var skills=new LocalSkillCatalog(p);
Console.WriteLine("Mage skill definitions "+skills.Prepare([3]));
foreach(ushort id in new ushort[]{60,112,123,320,396,397,398,406}) {
    var s=skills.Get(3,id) ?? throw new Exception("missing skill "+id);
    if(id==60 && (s.RequiredLevel!=10 || s.Cap(110,51)!=1 || s.Cost(1)!=0))
        throw new Exception("60 passive policy");
    Console.WriteLine($"Mage {s.Id} active {s.Active} required {s.RequiredLevel} cap {s.Cap(110,51)} max {s.Maximum[0]} cost {s.Cost(1)}");
    if(id==320 && (!s.Active || s.Cap(14,51)!=0 || s.Cap(15,51)!=1 || s.Cost(1)!=0 || s.Maximum[0]!=11 ||
       new byte[]{3,19,35,51}.Any(g=>s.Cap(110,g)!=1)))throw new Exception("320 skill policy");
}
Console.WriteLine("PASS skill policy and readback");
