using System.Text;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Serve100.Tests;

internal static class BoundedConsoleTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Detached console retains whole UTF8 lines within stdout quota",Run);
    }
    private static async Task Run()
    {
        string root=Path.Combine(Program.Work,"bounded-console");
        const int quota=1024;string path=Path.Combine(root,"runtime/local-server.stdout.log");
        using(var writer=new BoundedConsoleTextWriter(root,"stdout",quota))
        {
            writer.Write("中文");writer.Write("分段");writer.WriteLine("第一行");
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(input,new UTF8Encoding(false,true)))
                Check.Equal("中文分段第一行\n",reader.ReadToEnd());
            await Task.WhenAll(Enumerable.Range(0,4).Select(id=>Task.Run(()=>
            {
                for(int row=0;row<20;row++)writer.WriteLine($"完整{id}:{row}:中文行");
            })));
            writer.Write("最后的尾行");
        }
        var files=Directory.GetFiles(Path.GetDirectoryName(path)!,"local-server.stdout.log*");
        Check.True(files.Length<=2,"Current console plus at most one retained generation");
        Check.True(files.Sum(file=>new FileInfo(file).Length)<=quota,"Console byte limit includes its archive");
        foreach(var file in files)
        {
            var bytes=File.ReadAllBytes(file);Check.True(bytes.Length==0||bytes[^1]==10,"Retained console line ends at LF");
            var text=new UTF8Encoding(false,true).GetString(bytes);
            foreach(var line in text.Split('\n',StringSplitOptions.RemoveEmptyEntries))
                Check.True(line=="最后的尾行"||line=="中文分段第一行"||line.StartsWith("完整",StringComparison.Ordinal)&&line.EndsWith("中文行",StringComparison.Ordinal),"A rotated record was not fragmented");
        }
        Check.True(File.ReadAllText(path,Encoding.UTF8).EndsWith("最后的尾行\n",StringComparison.Ordinal),"Dispose drains a partial final line");
        var failingWriter=new BoundedConsoleTextWriter(root,"stderr",quota);
        {
            Check.Throws<IOException>(()=>failingWriter.WriteLine(new string('中',quota/2)));
            Check.Equal(0L,new FileInfo(Path.Combine(root,"runtime/local-server.stderr.log")).Length);
            Check.Throws<IOException>(()=>failingWriter.Dispose());
        }
        // JsonConsole catches background TextWriter failures. The owner must still
        // observe the original error when its writer closes.
        var previous=Console.Out;var backgroundWriter=new BoundedConsoleTextWriter(root,"stdout",quota);
        try
        {
            Console.SetOut(backgroundWriter);
            using(var factory=LoggerFactory.Create(builder=>builder.AddJsonConsole()))
            {
                factory.CreateLogger("bounded-console").LogInformation("{Payload}",new string('x',quota*2));
                await Check.Eventually(()=>backgroundWriter.Failure is not null,"JsonConsole background failure was not retained");
            }
        }
        finally{Console.SetOut(previous);}
        var original=backgroundWriter.Failure;
        try{backgroundWriter.Dispose();throw new InvalidOperationException("Expected saved console failure on dispose");}
        catch(IOException error){Check.True(ReferenceEquals(original,error),"Dispose changed the first background console failure");}
    }
}
