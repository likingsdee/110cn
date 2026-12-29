$ErrorActionPreference="Stop"
$root=(Resolve-Path "$PSScriptRoot\..\..\..").Path
Push-Location $root
try {
$lab=(Resolve-Path Lab).Path
$out=Join-Path $lab BattleMage-C13
$dir=Join-Path $out ("catalog-"+[Guid]::NewGuid().ToString("N"))
[void][IO.Directory]::CreateDirectory($dir)
$sdk=(Resolve-Path runtime/sdk).Path
$bin=(Resolve-Path server/Server/artifacts/bin/Serve100.Host/release).Path
foreach($file in @('Serve100.Game.dll','Serve100.Infrastructure.dll','Serve100.Protocol.dll','MySqlConnector.dll')){Copy-Item -LiteralPath "$bin\$file" -Destination "$dir\$file"}
Copy-Item -LiteralPath "$bin\Serve100.Host.runtimeconfig.json" -Destination "$dir\catalog.runtimeconfig.json"
[IO.File]::WriteAllText("$dir\Program.cs",@'
using System;
using System.Linq;
using System.IO;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using System.Text;
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
using var provider = new PvfResourceProvider(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), budgetPolicy:ResourceBudgetPolicy.Client110);
var catalog = new LocalSkillCatalog(provider);
var count = catalog.Prepare([3]);
Console.WriteLine($"job=3 prepared={count}");
foreach (ushort i in File.ReadAllText(args[2]).Split(',').Select(ushort.Parse)){
    var skill=catalog.Get(3,i);
    if (skill==null){Console.WriteLine($"skill {i} absent");continue;}
    Console.WriteLine($"skill {i} active={skill.Active} required={skill.RequiredLevel} costs={string.Join(",",skill.Costs)} TP={string.Join(",",skill.TpCosts)} prior={string.Join(",",skill.Prerequisites.Select(s=>s.Id+"/"+s.Level))}");
}

if (catalog.Get(3,416)==null) return;
LocalGameplayProfile profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {GrowType=0x33,Sp=200,Tp=25},
    Skills=[new(321,1,4),new(396,1,5),new(35,3,102),new(36,2,103),new(39,1,7),new(40,1,8)]};
LocalSkillTrainingPlan Train(LocalGameplayProfile p, params LocalSkillTrainingEntry[] entries)
    =>LocalSkillsRules.Train(3,110,p,new(0,0,[..entries]),catalog);
void Reject(Action a){
    try { a(); } catch(LocalSkillRuleException e){ Console.WriteLine("expected rejection "+e.Message);return; }
    throw new Exception("training should have failed");
}
var passive = new LocalSkillTrainingEntry(416,1,false);
var learn = new LocalSkillTrainingEntry(3,1,false);
Reject(()=>Train(profile,passive));
var p=Train(profile,learn,passive);
if(p.Sp!=180 || p.Tp!=25 || p.Skills.Single(s=>s.Id==416).Slot<102 || !profile.Skills.All(s=>p.Skills.Contains(s))) throw new Exception("bad passive");
var trained=profile with {Skills=p.Skills,Progression=profile.Progression with {Sp=p.Sp}};
Reject(()=>Train(trained,learn with {Refund=true}));
Reject(()=>Train(trained,passive));
var back=Train(trained,passive with {Refund=true},learn with {Refund=true});
if(back.Sp!=200 || back.Tp!=25 || !back.Skills.SequenceEqual(profile.Skills.OrderBy(s=>s.Id))) throw new Exception($"bad refund {back.Sp} {back.Tp} {string.Join(",",back.Skills.Select(s=>s.ToString()))}");
var def=catalog.Get(3,416);
if(def.Active || def.Cap(14,3)!=0 || def.Cap(15,3)!=1 || def.Cap(110,0x32)!=0 || def.Cap(110,0x33)!=1) throw new Exception("cap");
Console.WriteLine("PASS 416 gate, prerequisites, passive slot, SP/TP, refund and legacy role");


var combo=new LocalSkillTrainingEntry[] {new(123,1,false),new(223,1,false),new(112,1,false),new(327,1,false)};
var built=Train(profile,combo);
if (built.Sp!=100 || built.Tp!=22) throw new Exception($"SP or TP changed {built.Sp} {built.Tp}");
var advanced=profile with {Skills=built.Skills,Progression=profile.Progression with {Sp=built.Sp,Tp=built.Tp}};
foreach (var prereq in new ushort[]{123,112}) Reject(()=>Train(advanced,new LocalSkillTrainingEntry(prereq,1,true)));
var restored=Train(advanced,combo.Select(e=>e with {Refund=true}).ToArray());
if (restored.Sp!=200 || restored.Tp!=25 || !restored.Skills.SequenceEqual(profile.Skills.OrderBy(s=>s.Id)))
    throw new Exception("TP refund");
Console.WriteLine("PASS 112/327 and 123/223 joint training, prerequisite rejection and refunds");
ushort[] extra=[15,16,17,18,20,320,365,141,243,211,144,142,156,351];
var legacy=extra.Select(i=>new LocalSkillTrainingEntry(i,1,false)).ToArray();

var current=profile;
var grants=catalog.AdvancementGrants(3,110,profile.Progression.GrowType);
foreach(var id in extra) {
    int free=Math.Max((int)catalog.Get(3,id).FreeLevel,(int)(grants.FirstOrDefault(g=>g.Id==id)?.Level??0));
    if(free==0) continue;
    Console.WriteLine($"preserve free level {id} = {free}");
    current=current with { Skills=current.Skills.Add(new LocalLearnedSkill(id,(byte)free,(ushort)(40+current.Skills.Length))) };
}
var oldPage=Train(current,legacy);
if(oldPage.Sp!=95 || oldPage.Tp!=17) throw new Exception($"Old page cost {oldPage.Sp} {oldPage.Tp}");
var saved=current with {Skills=oldPage.Skills,Progression=profile.Progression with {Sp=oldPage.Sp,Tp=oldPage.Tp}};
var refund=Train(saved,legacy.Select(e=>e with {Refund=true}).ToArray());
if (refund.Sp!=200 || refund.Tp!=25 || !refund.Skills.SequenceEqual(current.Skills.OrderBy(s=>s.Id)))
    throw new Exception("Legacy TP refund");
Console.WriteLine("PASS 7 preserved TP entries with 7 base skills, consumed and returned 105 SP and 8 TP");

'@)
$ids=(Import-Csv -LiteralPath "$lab\BattleMage-UTPro34\01-技能核验.csv" -Encoding UTF8).'技能号'
[IO.File]::WriteAllText("$dir\ids.txt",($ids -join ','))
$ref=@(Get-ChildItem "$sdk\packs\Microsoft.NETCore.App.Ref\10.0.15\ref\net10.0\*.dll" | ForEach-Object {"/reference:$($_.FullName)"})
& "$sdk\dotnet.exe" "$sdk\sdk\10.0.404\Roslyn\bincore\csc.dll" /nologo /target:exe /langversion:latest "/out:$dir\catalog.dll" @ref "/reference:$dir\Serve100.Game.dll" "/reference:$dir\Serve100.Infrastructure.dll" "$dir\Program.cs"
if($LASTEXITCODE){throw "catalog harness"}
Copy-Item -LiteralPath input/sk.dat -Destination "$dir\sk.dat"
$profile=(Resolve-Path server/Server/Data/Client110Profile.json).Path
foreach($version in @('C12','C13')){
  Copy-Item -LiteralPath "$lab\BattleMage-$version\pvf\Script.pvf" -Destination "$dir\Script.pvf"
  & "$sdk\dotnet.exe" "$dir\catalog.dll" "$dir\Script.pvf" $profile "$dir\ids.txt" > "$dir\$version.log"
  if($LASTEXITCODE){ throw 'catalog validation failed' }
  Get-Content -LiteralPath "$dir\$version.log" -TotalCount 4
}
$old=Get-Content -LiteralPath "$dir\C12.log" | Where-Object {$_ -like "skill *" -and $_ -notlike "skill 416 *"}
$new=Get-Content -LiteralPath "$dir\C13.log" | Where-Object {$_ -like "skill *" -and $_ -notlike "skill 416 *"}
if (Compare-Object $old $new) { throw "Unexpected existing skill change" }
if (-not (Select-String -LiteralPath "$dir\C13.log" -Pattern 'PASS 416')) { throw "Missing passive" }
Get-Content -LiteralPath "$dir\C13.log" -Tail 9
} finally { Pop-Location }
