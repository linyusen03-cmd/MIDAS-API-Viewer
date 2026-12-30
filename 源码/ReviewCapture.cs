using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Json = System.Collections.Generic.Dictionary<string, object>;

internal sealed class ReviewCapture
{
    public ModelSnapshot Initial, Prior, Final;
    public WatchUpdate Update;
    public DateTime Started, Finished;
    public bool Unsaved;
    public byte[] Mgt;
    public MgtCheck Check;
    public int Stamp, ResultVersion;
    public string Integrity, BoundFile;
    public string Note = "";
    public Dictionary<string,SegmentEvidence> Segments=new Dictionary<string,SegmentEvidence>();
    public bool BadHealth;
}

internal sealed partial class ModelWatch
{
    private ModelSnapshot initial;
    private bool reviewing;

    private sealed class BusyDuringReview : InvalidOperationException
    {
        public BusyDuringReview():base("核对期间 GEN NX 暂忙，已作废本轮读数。"){}
    }
    private void CheckReview(int stamp, string key)
    {
        lock (gate)
        {
            if(enabled && !suspended && active==0 && current!=null && current.Key==key &&
                version==stamp+1 && version==lastBusyVersion)throw new BusyDuringReview();
            if (!enabled || suspended || active != 0 || version != stamp || current == null || current.Key != key ||
                window == null || window.Busy)
                throw new InvalidOperationException("核对期间出现写入、切换模型或编辑窗口，已作废本轮读数。");
        }
    }

    private static string FileStamp(string path)
    {
        string source = path.EndsWith(".mgbx", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mgb", StringComparison.OrdinalIgnoreCase) ? path :
            File.Exists(path + ".mgbx") ? path + ".mgbx" : path + ".mgb";
        var info = new FileInfo(source);
        if (!info.Exists) throw new InvalidOperationException("无法核实本机模型文件，请检查实际路径。");
        return info.Length + "/" + info.LastWriteTimeUtc.Ticks;
    }

    private static void SameInstance(GenWindow window, string path, ModelSnapshot baseline)
    {
        if (window.Busy || window.Instance + "|" + (SegmentEvidence.Resolve(path)??GenWindow.Stem(path)).ToUpperInvariant() != baseline.Key)
            throw new InvalidOperationException("模型与当前分段不一致。");
    }

    // Keep the ordinary sampler out of the final read. Never hold the relay
    // lock across I/O, and never queue or retry a writer on behalf of a client.
    public async Task<ReviewCapture> CaptureAsync(Func<CancellationToken, Task<byte[]>> export,
        Action<string> progress, CancellationToken cancel)
    {
        int binding;
        lock(gate)binding=generation;
        for(int attempt=0;;attempt++)
        {
            try{return await CaptureOnce(export,progress,cancel,binding);}
            catch(BusyDuringReview)
            {
                // Discard the entire sample, never resubmit a model command.
                if(attempt>=1)throw;
                progress("GEN NX 暂忙，本次读数作废，重新核对…");
            }
            await Task.Delay(800,cancel);
        }
    }

    private async Task<ReviewCapture> CaptureOnce(Func<CancellationToken,Task<byte[]>> export,
        Action<string> progress,CancellationToken cancel,int binding)
    {
        bool exclusive = false, complete = false;
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancel))
        {
            var token = linked.Token;
            int expected;
            lock (gate)
            {
                if (generation!=binding || reviewing || !enabled || current == null || initial == null)
                    throw new InvalidOperationException("请开启监控，等待模型基线建立后再导出。");
                expected = generation;
                reviewing = true;
                version++;
            }
            try
            {
                progress("等候当前请求结束…");
                await reader.WaitAsync(token);
                exclusive = true;
                var deadline = DateTime.UtcNow.AddMinutes(2);
                var capture = new ReviewCapture();
                List<WriteIntent> writes;
                Dictionary<string, string> missing;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    lock (gate)
                    {
                        if (generation != expected || !enabled || current == null)
                            throw new InvalidOperationException("等候期间监控分段已变化。");
                        if (active == 0 && window != null && !window.Busy && DateTime.UtcNow >= earliest)
                        {
                            capture.Stamp = version;
                            capture.ResultVersion = resultVersion;
                            capture.Prior = current;
                            capture.Initial = initial;
                            capture.Started = DateTime.Now;
                            writes = pending.ToList();
                            missing = new Dictionary<string, string>(gaps);
                            break;
                        }
                    }
                    if (DateTime.UtcNow >= deadline) throw new InvalidOperationException("仍有写入或编辑窗口，未生成复核文件。");
                    await Task.Delay(250, token);
                }
                Action check = () => { token.ThrowIfCancellationRequested(); CheckReview(capture.Stamp, capture.Prior.Key); };
                var start = observe();
                capture.Unsaved = start.Dirty;
                string path = start.CheckProject(await get("db/PJCF", token));
                SameInstance(start, path, capture.Prior);
                string stamp = FileStamp(path);
                capture.BoundFile=path;
                check();
                progress("1/3  读取核对前的 MGT…");
                byte[] before = await export(token);
                check();
                int index = 1;
                progress("2/3  核对模型及单位…");
                Func<CancellationToken,Task<byte[]>> supplied=supplement==null?null:
                    (Func<CancellationToken,Task<byte[]>>)(ct=>Task.FromResult(before));
                var scan = await ModelScan.Read(start, ModelData.Names.Keys.Concat(writes.Select(w=>w.Table))
                    .Where(x=>x!=null).Distinct().ToArray(), true,
                    async (route, ct) =>
                    {
                        check();
                        var value = await get(route, ct);
                        check();
                        return value;
                    }, token, name => progress("2/3  回读 " + (++index) +
                        "  ·  " + CoveragePlan.Title(name)),capture.Prior,supplied,true);
                if (scan.Key != capture.Prior.Key) throw new InvalidOperationException("模型身份已变化。");
                check();
                progress("3/3  比对两次 MGT 及模型字段…");
                byte[] after = await export(token);
                check();
                var end = observe();
                SameInstance(end, end.CheckProject(await get("db/PJCF", token)), capture.Prior);
                if (start.Dirty != end.Dirty || stamp != FileStamp(path))
                    throw new InvalidOperationException("核对时模型的保存状态或磁盘文件发生变化。");
                if (!before.SequenceEqual(after))
                    throw new InvalidOperationException("两次 MGT 的内容不同，请结束修改后重新导出。");
                capture.Mgt = after;
                capture.Check = MgtCheck.Evaluate(after, scan);
                check();
                var result = WatchResult.Merge(capture.Prior, scan, segment + 1, writes, missing);
                var until=DateTime.UtcNow.AddSeconds(4);
                while(true)
                {
                    lock(gate)
                    {
                        if(live==null || (live.Pending==0 && live.FilesSettled))break;
                    }
                    if(DateTime.UtcNow>until)throw new InvalidOperationException("仍有原生事件或结果文件尚未稳定，请稍后导出。");
                    await Task.Delay(70,token);
                }
                foreach (var notice in result.Notices.Where(n => n.IsChange))
                    notice.Context += " · 导出前回读补记";
                lock (gate)
                {
                    check();
                    if(resultVersion!=capture.ResultVersion)
                        throw new InvalidOperationException("核对期间出现新的分析或验算事件，请待完成后再导出。");
                    capture.Update = Commit(result, scan, writes);
                    capture.Integrity=Details();
                    capture.BadHealth=counters.Dropped>0||counters.Errors>0||counters.Uncertain>0||counters.Timeouts>0;
                    capture.Final = current;
                    capture.Segments=new Dictionary<string,SegmentEvidence>(verified);
                    capture.Finished = DateTime.Now;
                    complete = true;
                }
                return capture;
            }
            finally
            {
                if (exclusive) reader.Release();
                lock (gate)
                {
                    reviewing = false;
                    if (!complete) full = true;
                }
            }
        }
    }

    public void VerifyCutoff(ReviewCapture data)
    {
        CheckReview(data.Stamp, data.Final.Key);
    }

    private WatchUpdate Commit(WatchResult result, ModelScan scan, List<WriteIntent> writes)
    {
        if (current == null || current.Key != scan.Key)
        {
            segment++;
            initial = result.View;
            verified[result.View.Label]=new SegmentEvidence(scan.Instance,scan.Project);
            views = new ViewHistory();
        }
        Revise(result,scan);
        current = result.View;
        priority.Clear();
        foreach (string name in scan.Tables.Keys) gaps.Remove(name);
        foreach (var issue in scan.Issues) gaps[issue.Key] = "曾有读数缺口 · " + issue.Value;
        foreach (var w in writes)
            if (!scan.Tables.ContainsKey(w.Table))
                result.Audits.Add(Unverified(w, "没有读到可核实的 " + w.Table + " 表"));
        pending.Clear();
        if (offline) result.Notices.Insert(0, WatchResult.Notice(Label, "已恢复读取", "空档期间只能核对净变化", false));
        offline = false;
        pathMissing=false;
        if (scan.Full) nextFull = DateTime.UtcNow.AddSeconds(30);
        else if (result.UnitsChanged || initial == current) full = true;
        lastStatus = "监控中   ·   " + current.Summary;
        return new WatchUpdate { Session = session, View = current, Notices = result.Notices,
            Audits = result.Audits, Status = lastStatus, Warning = current.Issues.Count > 0 };
    }
}

internal sealed partial class MonitorWindow
{
    // doc/EXPORT can save the current MGBX in GEN NX 2027. Never use it here.
    private async Task<byte[]> ReviewMgt(CancellationToken token)
    {
        string key = Registry.GetValue(RegistryPath, "Key", null) as string;
        if (String.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("未配置连接密钥。");
        string file = Path.Combine(Path.GetTempPath(), "midas-review-" + Guid.NewGuid().ToString("N") + ".mgt");
        if (File.Exists(file)) throw new IOException("临时路径已占用。");
        using (var request = new HttpRequestMessage(HttpMethod.Post, BuildUpstreamUri("/gen/doc/EXPORTMXT", "")))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            request.Headers.Add("MAPI-Key", key);
            request.Content = new StringContent(ModelData.Encode(new Json { { "Argument", file } }), Encoding.UTF8, "application/json");
            using (var reply = await upstream.SendAsync(request, timeout.Token))
            {
                var body = ReadJsonObject(await reply.Content.ReadAsStringAsync());
                if (!reply.IsSuccessStatusCode || body == null || body.ContainsKey("error") || !File.Exists(file))
                    throw new InvalidOperationException("GEN NX 没有生成可读取的新 MGT。");
            }
        }
        using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None, 65536,
            FileOptions.DeleteOnClose | FileOptions.SequentialScan))
        using (var bytes = new MemoryStream())
        {
            await input.CopyToAsync(bytes, 65536, token);
            var data = bytes.ToArray();
            if (Encoding.UTF8.GetString(data).Contains(key))
                throw new InvalidOperationException("模型文本中出现当前连接密钥，已停止导出。");
            return data;
        }
    }
}
