using System.Text;
using System.Runtime.ExceptionServices;
using Serve100.Infrastructure.Diagnostics;

namespace Serve100.Host;

/// <summary>Detached runs write console lines directly to the shared runtime quota,
/// without an unbounded shell redirection holding a file open across rotations.</summary>
internal sealed class BoundedConsoleTextWriter : TextWriter
{
    private readonly BoundedLogFile _file;
    private readonly StringBuilder _pending=new();
    private readonly object _gate=new();
    private bool _disposed;
    private ExceptionDispatchInfo? _failure;
    internal Exception? Failure { get { lock(_gate)return _failure?.SourceException; } }
    public override Encoding Encoding { get; }=new UTF8Encoding(false,true);
    internal BoundedConsoleTextWriter(string root,string pool,long quota=0)
    {
        var path=Path.Combine(root,"runtime","local-server."+pool+".log");
        _file=quota==0?new(root,path,pool):new(root,path,pool,quota);
    }
    public override void Write(char value)=>Write(value.ToString());
    public override void Write(char[] buffer,int index,int count)=>Write(new string(buffer,index,count));
    public override void Write(string? value)
    {
        if(value is null)return;
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            _failure?.Throw();
            try
            {
            int start=0;
            while(start<value.Length)
            {
                int end=value.IndexOf('\n',start);int count=(end<0?value.Length:end)-start;
                if(_pending.Length+(long)count>_file.LimitBytes)
                    throw new IOException("Console line exceeds its runtime log quota");
                _pending.Append(value,start,count);
                if(end<0)break;
                WritePending();start=end+1;
            }
            }
            catch(Exception error){_failure??=ExceptionDispatchInfo.Capture(error);throw;}
        }
    }
    public override void WriteLine(string? value)=>Write((value??"")+"\n");
    public override void WriteLine()=>Write("\n");
    private void WritePending()
    {
        var bytes=Encoding.GetBytes(_pending.ToString()+"\n");
        if(bytes.LongLength>_file.LimitBytes){_pending.Clear();throw new IOException("Console line exceeds its runtime log quota");}
        _file.AppendRecord(bytes);_pending.Clear();_file.Flush();
    }
    public override void Flush(){lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);_failure?.Throw();try{_file.Flush();}catch(Exception error){_failure??=ExceptionDispatchInfo.Capture(error);throw;}}}
    protected override void Dispose(bool disposing)
    {
        if(!disposing)return;
        lock(_gate)
        {
            if(_disposed)return;
            try{if(_failure is null&&_pending.Length>0)WritePending();}
            catch(Exception error){_failure??=ExceptionDispatchInfo.Capture(error);}
            finally
            {
                _disposed=true;
                try{_file.Dispose();}catch(Exception error){_failure??=ExceptionDispatchInfo.Capture(error);}
            }
            _failure?.Throw();
        }
        base.Dispose(disposing);
    }
}
