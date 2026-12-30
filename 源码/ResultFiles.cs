using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

internal sealed class ResultFiles : IDisposable
{
    private static readonly string[] Extensions = { ".mgbx",".mgb",".xout",".gax1",".geigx",".gdx1",".stl" };
    private readonly string directory, stem;
    private readonly Action<NativeSignal> publish;
    private readonly NativeMetrics metrics;
    private readonly ConcurrentQueue<FileEvent> events=new ConcurrentQueue<FileEvent>();
    private readonly Dictionary<string,DateTime> settling=new Dictionary<string,DateTime>();
    private readonly Dictionary<string,ResultStamp> last=new Dictionary<string,ResultStamp>();
    private readonly HashSet<string> removed=new HashSet<string>();
    private FileSystemWatcher watch;
    private volatile bool writing;
    public bool Settled { get { return !writing && events.IsEmpty; } }
    private sealed class FileEvent { public string Extension; public bool Missing; public DateTime When; }

    public ResultFiles(string path,NativeMetrics stats,Action<NativeSignal> send)
    {
        directory=Path.GetDirectoryName(path);
        stem=GenWindow.Stem(Path.GetFileName(path));
        metrics=stats;publish=send;
    }

    private void Notify(string name,bool deleted)
    {
        if(String.IsNullOrEmpty(name))return;
        string ext=Path.GetExtension(name).ToLowerInvariant();
        if(!Extensions.Contains(ext)||!name.Equals(stem+ext,StringComparison.OrdinalIgnoreCase))return;
        events.Enqueue(new FileEvent{ Extension=ext,Missing=deleted,When=DateTime.UtcNow });
    }

    internal static ResultStamp Fingerprint(string file)
    {
        var info=new FileInfo(file);
        if(!info.Exists || info.Length<=0 || (info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
        var s=new ResultStamp {Extension=info.Extension.ToUpperInvariant(),Length=info.Length,ModifiedUtc=info.LastWriteTimeUtc};
        // Do not deny re-open by GEN. Recheck metadata after the streaming hash.
        using(var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var hash=SHA256.Create())
            s.Hash=BitConverter.ToString(hash.ComputeHash(input)).Replace("-","");
        info.Refresh();
        return info.Exists && info.Length==s.Length && info.LastWriteTimeUtc==s.ModifiedUtc ? s : null;
    }

    private void Settle(string ext)
    {
        DateTime began=settling[ext];
        if ((DateTime.UtcNow-began).TotalMilliseconds<450) return;
        ResultStamp stamp=null;
        try { stamp=Fingerprint(Path.Combine(directory,stem+ext)); }
        catch (IOException) {}
        catch (UnauthorizedAccessException) {}
        if(stamp==null)
        {
            if((DateTime.UtcNow-began).TotalSeconds<12)return;
            settling.Remove(ext);
            Interlocked.Increment(ref metrics.Errors);
            publish(new NativeSignal("文件监听","warning",ext+" 文件未稳定或不可读，未确认更新"));
            return;
        }
        settling.Remove(ext);
        // A temporary file created and deleted during a rebuild is not a
        // second invalidated result. Rearm only after a stable replacement.
        removed.Remove(ext);
        ResultStamp old;
        if(last.TryGetValue(ext,out old)&&stamp.Hash==old.Hash&&stamp.ModifiedUtc==old.ModifiedUtc)return;
        last[ext]=stamp;
        publish(new NativeSignal("文件监听","file",stamp.Extension){File=stamp});
    }

    public void Run(ManualResetEvent stop)
    {
        watch=new FileSystemWatcher(directory,stem+".*");
        watch.NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size;
        watch.InternalBufferSize=32768;
        watch.Created+=(s,e)=>Notify(e.Name,false);
        watch.Changed+=(s,e)=>Notify(e.Name,false);
        watch.Deleted+=(s,e)=>Notify(e.Name,true);
        watch.Renamed+=(s,e)=>{Notify(e.OldName,true);Notify(e.Name,false);};
        watch.Error+=(s,e)=>{
            metrics.Files="有空档";Interlocked.Increment(ref metrics.Errors);
            publish(new NativeSignal("文件监听","warning","文件通知中断，结果文件版本待核实"));};
        watch.EnableRaisingEvents=true;
        metrics.Files="就绪";
        while(!stop.WaitOne(100))
        {
            FileEvent change;
            writing=true;
            while(events.TryDequeue(out change))
            {
                var ext=change.Extension;
                if(change.Missing)
                {
                    settling.Remove(ext);
                    last.Remove(ext);
                    if(removed.Add(ext))publish(new NativeSignal("文件监听","lost",ext.ToUpperInvariant()));
                }
                else
                {
                    settling[ext]=change.When;
                }
            }
            foreach(string ext in settling.Keys.ToArray())Settle(ext);
            writing=settling.Count>0;
        }
    }

    public void Dispose(){ if(watch!=null)watch.Dispose();metrics.Files="已停止"; }
}
