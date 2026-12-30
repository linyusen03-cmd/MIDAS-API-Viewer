using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Json = System.Collections.Generic.Dictionary<string, object>;

internal sealed class WatchUpdate
{
    public int Session;
    public string Status;
    public bool Warning;
    public ModelSnapshot View;
    public List<ApiCall> Notices = new List<ApiCall>();
    public List<AuditResult> Audits = new List<AuditResult>();
}

// One background reader, no outstanding scan queue. Version checks at every GET
// and again at publication keep a relay write from racing the baseline.
internal sealed partial class ModelWatch : IDisposable
{
    private readonly object gate = new object();
    private readonly Func<string, CancellationToken, Task<Json>> get;
    private readonly Func<GenWindow> observe;
    private readonly Action<WatchUpdate> publish;
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private readonly List<WriteIntent> pending = new List<WriteIntent>();
    private readonly HashSet<string> priority = new HashSet<string>();
    private readonly Dictionary<string, string> gaps = new Dictionary<string, string>();
    private int active, version, generation, segment, session;
    private bool enabled, started, offline, full;
    private DateTime nextFull, earliest;
    private GenWindow window;
    private ModelSnapshot current;
    private string lastStatus;
    private string Label { get { return current == null ? "模型监控" : current.Label; } }

    public ModelWatch(Func<string, CancellationToken, Task<Json>> get, Func<GenWindow> observe,
        Action<WatchUpdate> publish)
    {
        this.get = get;
        this.observe = observe;
        this.publish = publish;
    }

    public int Session { get { lock (gate) return session; } }
    public bool Enabled { get { lock (gate) return enabled; } }

    private void Send(string status, bool warning, ApiCall notice = null, List<AuditResult> audits = null)
    {
        if (status == lastStatus && notice == null && audits == null) return;
        lastStatus = status;
        var update = new WatchUpdate { Status = status, Warning = warning, View = current, Session = session };
        if (notice != null) update.Notices.Add(notice);
        if (audits != null) update.Audits = audits;
        publish(update);
    }

    private void Gap(string text)
    {
        foreach (string name in ModelData.Names.Keys) gaps[name] = text;
    }

    private static AuditResult Unverified(WriteIntent w, string why)
    {
        return new AuditResult { Call = w.Call, Verdict = "未核实", Detail = why, Warning = true };
    }

    // Close pending links before crossing a model or pause boundary.
    private List<AuditResult> BreakLinks(string reason)
    {
        version++;
        generation++;
        var results = pending.Select(w => Unverified(w, reason)).ToList();
        pending.Clear();
        views = new ViewHistory();
        priority.Clear();
        full = true;
        earliest = DateTime.MinValue;
        return results;
    }

    public void Enable(bool on)
    {
        lock (gate)
        {
            if (on == enabled) return;
            enabled = on;
            if (!on)
            {
                const string reason = "监控暂停，空档内的操作可能合并或遗漏";
                Gap(reason);
                Send("已暂停，保留上次快照", true, WatchResult.Notice(Label, "监控暂停", reason, true), BreakLinks(reason));
                return;
            }
            full = true;
            earliest = DateTime.MinValue;
            offline = false;
            Send("正在确认模型…", false);
            if (!started)
            {
                started = true;
                Task.Run(() => ObserveLoop(lifetime.Token));
                Task.Run(() => ScanLoop(lifetime.Token));
            }
        }
    }

    public void Sync()
    {
        lock (gate)
        {
            if (!enabled) return;
            full = true;
            earliest = DateTime.MinValue;
            Send("已安排整轮读取", false);
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            session++;
            initial = current = null;
            BreakLinks("清空");
            gaps.Clear();
            offline = false;
            if (enabled) Send("重新建立基线…", false);
        }
    }

    public void Dispose()
    {
        lock (gate) { enabled = false; version++; }
        lifetime.Cancel();
    }

    public WriteIntent BeforeRequest(ApiCall call, string path)
    {
        var write = WriteIntent.Begin(call, path, Enabled);
        lock (gate)
        {
            if (enabled && current != null) call.Model = current.Label;
            if (write == null) return null;
            version++;
            active++;
            write.Generation = enabled ? generation : -1;
            if (enabled)
            {
                call.Verdict = "等待核对";
                Send("正在转发操作，等候写入结束…", false);
            }
            return write;
        }
    }

    public void AfterRequest(WriteIntent write, int status, string response)
    {
        if (write == null) return;
        if (write.Generation >= 0 && write.Table != null) write.Finish(status, response);
        lock (gate)
        {
            active--;
            version++;
            if (!enabled || write.Generation != generation)
            {
                if (write.Generation >= 0)
                    Send(lastStatus, true, null, new List<AuditResult> { Unverified(write, "操作期间模型或监控状态发生变化") });
                return;
            }
            if (write.Reset)
            {
                ResetModel("打开、新建、关闭或另存命令触发模型重新绑定");
                Send("等待核对新模型…", true, null, new List<AuditResult> { Unverified(write, "模型分段边界") });
            }
            else if (write.Table == null)
            {
                const string why = "该操作没有可逐项关联的目标表，区间变化需确认来源";
                full = true;
                Gap(why);
                Send("将核对模型状态", true, null, new List<AuditResult> { Unverified(write, why) });
            }
            else
            {
                pending.Add(write);
                priority.Add(write.Table);
                if (write.Table == "UNIT") full = true;
                Send("等待回读 " + write.Table, false);
            }
            earliest = DateTime.UtcNow.AddMilliseconds(650);
        }
    }

    private void ResetModel(string reason)
    {
        var notice = current == null ? null : WatchResult.Notice(Label, "结束模型分段", reason, true);
        initial = current = null;
        gaps.Clear();
        Send(reason, true, notice, BreakLinks(reason));
    }

    private async Task ObserveLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (Enabled)
            {
                try
                {
                    GenWindow now = observe();
                    lock (gate)
                    {
                        if (!enabled) continue;
                        if (window != null && window.Instance != now.Instance)
                            ResetModel("当前模型已切换，正在重新绑定");
                        else if (window != null)
                        {
                            bool closingDialog = window.Dialog.Length > 0 && window.Dialog != now.Dialog;
                            bool dirty = !window.Dirty && now.Dirty;
                            if (closingDialog || dirty)
                            {
                                version++;
                                if (closingDialog) priority.UnionWith(GenWindow.Priority(window.Dialog));
                                else if (active == 0 && pending.Count == 0)
                                    priority.UnionWith(new[] { "NODE", "ELEM" });
                                earliest = DateTime.UtcNow.AddMilliseconds(700);
                            }
                        }
                        if ((window == null || !window.Busy) && now.Busy)
                        {
                            version++;
                            Send("GEN NX 对话框打开，暂缓采样", false);
                        }
                        else if (window != null && window.Busy && !now.Busy && priority.Count == 0)
                            full = true;
                        window = now;
                        if (current != null && !offline) PostViews(views.Observe(now, Label));
                    }
                }
                catch (Exception ex)
                {
                    lock (gate)
                    {
                        if (enabled)
                        {
                            string message = ex is InvalidOperationException ? ex.Message : "无法确认 GEN NX 窗口";
                            if (window != null) ResetModel(message);
                            else Send(message, true);
                            window = null;
                        }
                    }
                }
            }
            await Task.Delay(850, token);
        }
    }

    private bool Valid(int stamp)
    {
        return !reviewing && enabled && active == 0 && version == stamp && window != null && !window.Busy;
    }

    private async Task ScanLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(350, token);
            await ReadSelectionIfNeeded(token);
            int stamp;
            bool all;
            string[] names;
            ModelSnapshot baseline;
            GenWindow target;
            List<WriteIntent> writes;
            Dictionary<string, string> missing;
            lock (gate)
            {
                if (!Valid(version) || DateTime.UtcNow < earliest) continue;
                all = current == null || full || (priority.Count == 0 && DateTime.UtcNow >= nextFull);
                if (!all && priority.Count == 0) continue;
                names = (all ? priority.Concat(ModelData.Names.Keys) : priority).Distinct().ToArray();
                baseline = current;
                target = window;
                writes = pending.ToList();
                missing = new Dictionary<string, string>(gaps);
                stamp = version;
                if (all)
                {
                    full = false;
                    // If this read is interrupted, a later scoped read must not
                    // consume an outstanding full synchronization.
                    nextFull = DateTime.MinValue;
                }
                Send(all ? "核对当前模型与单位…" : "优先核对 " + String.Join("、", names), false);
            }
            try
            {
                int n = 1;
                var scan = await ModelScan.Read(target, names, all, async (path, ct) =>
                {
                    lock (gate) if (!Valid(stamp)) throw new OperationCanceledException();
                    var reply = await SerialRead(path, ct);
                    lock (gate) if (!Valid(stamp)) throw new OperationCanceledException();
                    return reply;
                }, token, name =>
                {
                    lock (gate)
                    {
                        if (Valid(stamp)) Send((baseline == null ? "建立基线" : "同步中") + "  " + (++n) +
                            "/" + (names.Contains("UNIT") ? names.Length : names.Length + 1) + "  ·  " + ModelData.Names[name], false);
                    }
                });
                var last = observe();
                if (last.Instance != target.Instance || last.Busy || last.Dirty != target.Dirty)
                    throw new InvalidOperationException("采样结束时无法确认原窗口");
                var result = WatchResult.Merge(baseline, scan, segment + 1, writes, missing);
                lock (gate)
                {
                    if (!Valid(stamp)) continue;
                    publish(Commit(result, scan, writes));
                }
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    if (!Valid(stamp)) continue;
                    string message = ex is InvalidOperationException ? ex.Message :
                        ex is OperationCanceledException ? "采样超时" : "读取中断（" + ex.GetType().Name + "）";
                    string text = message + "，稍后重试";
                    Gap("采样中断，操作来源待确认");
                    var notice = offline ? null : WatchResult.Notice(Label, "出现采样空档", message, true);
                    offline = true;
                    full = true;
                    earliest = DateTime.UtcNow.AddSeconds(12);
                    Send(text, true, notice);
                }
            }
        }
    }
}
