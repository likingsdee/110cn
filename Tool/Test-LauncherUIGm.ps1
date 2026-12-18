[CmdletBinding()]
param([string]$Root='', [string]$CatalogPath='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$run=Join-Path $Root ('Work/LauncherUIGmTests/'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$links=@('GmCatalogIndex.cs','GmCommandWire.cs','LauncherClientContext.cs','LauncherServerControl.cs') | ForEach-Object {'<Compile Include="'+[Security.SecurityElement]::Escape((Join-Path $Root ('ClientTools/LauncherUI/'+$_)))+'" Link="'+$_+'" />'}
[IO.File]::WriteAllText((Join-Path $run 'Probe.csproj'),('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup>'+($links -join '')+'</ItemGroup></Project>'))
$code=@'
using System.Text.Json;
using S9A1.LauncherUI;
if(args.Length==1 && args[0]=="--game-fixture"){Thread.Sleep(45000);return;}
int checks=0;
void Assert(bool value,string message){if(!value)throw new Exception(message);checks++;}
var rows=new List<GmCatalogItem>{new(1,"equipment","装备","equipment/one.equ","圣耀救赎太刀"),new(2,"equipment","装备","equipment/two.equ","太刀"),new(3,"stackable","道具","stackable/potion.stk","恢复药剂")};
rows.AddRange(Enumerable.Range(10,240).Select(i=>new GmCatalogItem((uint)i,"stackable","道具",$"stackable/{i}.stk","恢复药剂")));
var search=new GmCatalogIndex(rows);
Assert(search.Search("太刀","all").Items.Select(i=>i.Id).SequenceEqual(new uint[]{2,1}),"Exact names rank before partial names");
Assert(search.Search("圣耀 太刀","equipment").Items.Single().Id==1,"Multiple name words");
Assert(search.Search("太刀","stackable").Total==0,"Category filtering");
Assert(search.Search("ＰＯＴＩＯＮ","all").Items.Single().Id==3,"Width and case normalization");
Assert(search.Search("missing","all").Total==0,"Unknown text");
var many=search.Search("恢复","all");Assert(many.Total==241&&many.Items.Length==200,"Full match count despite display bound");
Assert(search.Contains(1)&&!search.Contains(999),"Item selection bound to catalog");
using var input=JsonDocument.Parse("{\"id\":\"12\",\"count\":3,\"bad\":{},\"fraction\":1.5,\"overflow\":\"99999999999999999999999999\"}");
Assert(GmCommandWire.TryInteger(input.RootElement,"id",out var id)&&id==12,"DOM numeric strings");
Assert(GmCommandWire.TryInteger(input.RootElement,"count",out var count)&&count==3,"JSON integers");
foreach(var field in new[]{"bad","fraction","overflow","missing"})Assert(!GmCommandWire.TryInteger(input.RootElement,field,out _),"Reject "+field);
var operation=Guid.NewGuid();
var reply=GmCommandWire.ParseReply(JsonSerializer.Serialize(new{Status="Granted",OperationId=operation,ReadBack=true,MailGrant=new{MailId=99,TemplateId=1,Count=3}}));
Assert(GmCommandWire.Confirmed(reply,operation,1,3),"Production PascalCase reply");
Assert(!GmCommandWire.Confirmed(reply,Guid.NewGuid(),1,3),"Wrong operation");
Assert(!GmCommandWire.Confirmed(reply,operation,2,3),"Wrong item");
Assert(!GmCommandWire.Confirmed(reply,operation,1,2),"Wrong quantity");
Assert(!GmCommandWire.Confirmed(reply with{ReadBack=false},operation,1,3),"Cold readback required");
Assert(GmCommandWire.Confirmed(reply with{Status="Replay"},operation,1,3),"Idempotent retry");
Assert(!GmCommandWire.Confirmed(reply with{Status="Rejected"},operation,1,3),"Rejected grants");
Assert(!GmCommandWire.Confirmed(reply with{Status="Queued"},operation,1,3),"Queued is not delivered");
string serverRoot=Path.Combine(AppContext.BaseDirectory,"server-control-fixture");
Directory.CreateDirectory(Path.Combine(serverRoot,"Tool")); File.WriteAllText(Path.Combine(serverRoot,"Tool","Local-Run.ps1"),"# fixture");
foreach(bool start in new[]{false,true})
{
    var command=LauncherServerControl.Command(serverRoot,"client with spaces",start,600);
    Assert(command.ArgumentList.Contains("-ServerOnly")&&command.ArgumentList.Contains("-NonInteractive"),"Server controls must not launch client or UI");
    Assert(command.ArgumentList.Contains(start?"Start":"Stop"),"Correct server action");
    Assert(command.WindowStyle==System.Diagnostics.ProcessWindowStyle.Hidden,"Hidden command");
}
Assert(!LauncherServerControl.IsReady(serverRoot),"Missing ready file is offline");
Directory.CreateDirectory(Path.Combine(serverRoot,"Server","runtime"));
string host=Path.Combine(serverRoot,"Server","Serve100.Host.dll");File.WriteAllText(host,"fixture");
string ready=Path.Combine(serverRoot,"Server","runtime","next-ready.json");
using(var self=System.Diagnostics.Process.GetCurrentProcess())
{
    File.WriteAllText(ready,JsonSerializer.Serialize(new{HostPath=host,ProcessId=self.Id,StartedUtcTicks=self.StartTime.ToUniversalTime().Ticks}));
    Assert(LauncherServerControl.IsReady(serverRoot),"Matching live process identity");
    File.WriteAllText(ready,JsonSerializer.Serialize(new{HostPath=host,ProcessId=self.Id,StartedUtcTicks=1L}));
    Assert(!LauncherServerControl.IsReady(serverRoot),"Stale PID identity rejected");
}
File.WriteAllText(ready,"{partial");Assert(!LauncherServerControl.IsReady(serverRoot),"Partial ready file is not ready");
string fakeGame=Path.Combine(AppContext.BaseDirectory,"DNF.exe");File.Copy(Environment.ProcessPath!,fakeGame,true);
using(var game=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fakeGame,"--game-fixture"){UseShellExecute=false,CreateNoWindow=true})!)
{
    string session=Path.Combine(serverRoot,"Server","runtime","game-session.json");
    void Receipt(string state,long created,string? image=null)=>File.WriteAllText(session,JsonSerializer.Serialize(new{State=state,Game=new{ProcessId=game.Id,CreatedFileTime=created,Path=image??fakeGame}}));
    try
    {
        long created=game.StartTime.ToUniversalTime().ToFileTimeUtc();
        Receipt("Watching",created);Assert(LauncherServerControl.IsGameRunning(serverRoot,AppContext.BaseDirectory),"Live matching game receipt");
        Receipt("Starting",created);Assert(!LauncherServerControl.IsGameRunning(serverRoot,AppContext.BaseDirectory),"Incomplete handoff not completed");
        Receipt("Watching",1);Assert(!LauncherServerControl.IsGameRunning(serverRoot,AppContext.BaseDirectory),"Reused game PID rejected");
        Receipt("Watching",created,Path.Combine(serverRoot,"DNF.exe"));Assert(!LauncherServerControl.IsGameRunning(serverRoot,AppContext.BaseDirectory),"Foreign client rejected");
        Receipt("Watching",created);game.Kill();game.WaitForExit();Assert(!LauncherServerControl.IsGameRunning(serverRoot,AppContext.BaseDirectory),"Exited game cleared");
    }
    finally {if(!game.HasExited){game.Kill();game.WaitForExit();}}
}
Console.WriteLine($"PASS {checks} GM search and wire checks; no UI launched");
if(args.Length > 0)
{
    using var catalog=JsonDocument.Parse(File.ReadAllText(args[0]));
    var watch=System.Diagnostics.Stopwatch.StartNew();
    var actual=new GmCatalogIndex(catalog.RootElement.GetProperty("items").EnumerateArray().Select(i=>new GmCatalogItem(
        i.GetProperty("id").GetUInt32(),i.GetProperty("kind").GetString()!,i.GetProperty("group").GetString()!,
        i.GetProperty("path").GetString()!,i.GetProperty("name").GetString()!)));
    var build=watch.ElapsedMilliseconds; watch.Restart();
    var found=actual.Search("圣耀 救赎","equipment");
    Assert(found.Total>0,"Actual Chinese partial name matches");
    Assert(found.Items.All(i=>i.Name.Contains("圣耀")&&i.Name.Contains("救赎")),"Actual matching names");
    Console.WriteLine($"PASS actual PVF search: index {build} ms, query {watch.ElapsedMilliseconds} ms, matches {found.Total}");
}
'@
[IO.File]::WriteAllText((Join-Path $run 'Program.cs'),$code,[Text.UTF8Encoding]::new($false))
$probeArgs=@();if($CatalogPath){$probeArgs=@('--',[IO.Path]::GetFullPath($CatalogPath))}
& dotnet run --project (Join-Path $run 'Probe.csproj') --configuration Release @probeArgs
if($LASTEXITCODE -ne 0){throw 'GM probe failed'}
