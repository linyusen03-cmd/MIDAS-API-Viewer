using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

internal sealed class PanelState
{
    public string Name = "", Case = "", Component = "", Selection = "", Options = "", Groups = "";
    public bool Incomplete;
    public PanelState Copy(){return (PanelState)MemberwiseClone();}
    public string Summary()
    {
        return String.Join(" · ", new[] { Name, Case, Component, Selection, Groups, Options }
            .Where(s => !String.IsNullOrWhiteSpace(s)));
    }
    public string Details()
    {
        return "面板    " + Name + "\r\n工况 / 组合    " + (Case == "" ? "未读到" : Case) +
            "\r\n分量 / 验算项    " + (Component == "" ? "未读到" : Component) +
            "\r\n选择框    " + (Selection == "" ? "未指定" : Selection) +
            (Groups == "" ? "" : "\r\n关联组    " + Groups) + "\r\n显示选项    " + Options +
            (Incomplete ? "\r\n部分选项未读到，需核实。" : "") +
            "\r\n选择框反映观测时的选择集，不能单独证明图形只显示这些对象。";
    }
}

internal sealed class ResultStamp
{
    public string Extension, Hash;
    public long Length;
    public DateTime ModifiedUtc;
    public string Summary()
    {
        return Extension + "  " + Length + " B  ·  " + ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff") +
            "\r\nSHA-256  " + (Hash ?? "未核实");
    }
}

internal static class MonitorText
{
    private static readonly Regex sensitive = new Regex(@"(?i)密码|登录|密钥|MAPI|access.?key|token|passw|账户|账号|https?:|[a-z]:\\|[a-z0-9_=]{26,}");
    public static string Safe(string value)
    {
        if (String.IsNullOrWhiteSpace(value) || value.Length > 200 || sensitive.IsMatch(value)) return "";
        return value.Trim().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
    }
    public static bool IsCommand(string text)
    {
        return Regex.IsMatch(text, @"确认|确定|适用|应用|取消|验算|分析|设计|撤销|撤消|重做|生成|编辑|更新|修改|删除|添加|新增|关闭|导入|保存|计算|内力|截面|荷载|位移|反力|应力|强度|稳定|剪切|弯矩|组合|数值|变形|镜像|长细比|刚度|^([MF][xyzwtb]|OK|Apply|Cancel)$",RegexOptions.IgnoreCase);
    }
}

internal sealed class EventReducer
{
    private readonly NativeMetrics stats;
    private readonly Action<ApiCall> emit;
    private readonly Dictionary<string, string> open = new Dictionary<string, string>();
    private readonly Dictionary<string, DateTime> once = new Dictionary<string, DateTime>();
    private string lastChoice, lastPage;
    private bool solving, designing;
    private int analysis, design;
    public EventReducer(NativeMetrics metrics, Action<ApiCall> sink)
    {
        stats = metrics;
        emit = sink;
    }

    private bool Repeat(NativeSignal s, string key, int ms)
    {
        DateTime prior;
        if (once.TryGetValue(key, out prior) && Math.Abs((s.Received-prior).TotalMilliseconds) < ms)
        {
            Interlocked.Increment(ref stats.Duplicates);
            return true;
        }
        once[key] = s.Received;
        return false;
    }

    private void Send(NativeSignal s, string method, string action, string title, string status, string note,
        bool uncertain = false)
    {
        if (uncertain) Interlocked.Increment(ref stats.Uncertain);
        var c = new ApiCall {
            Time = s.Occurred, EventId = s.Id, Native = s, ProcessedAt=DateTime.Now, IsObservation = true,
            IsView = method == "查看", Method = method, Path = action, Purpose = title,
            Status = status, WatchIssue = uncertain, Request = s.Source + " · " + action,
            Response = note, Context = s.Source + " · " + note
        };
        Interlocked.Increment(ref stats.Emitted);
        emit(c);
    }

    public void Accept(NativeSignal s)
    {
        var text = s.Text;
        if (s.Kind=="command" || s.Kind=="dialog" || s.Kind=="hide" || s.Kind=="apply" || s.Kind=="mode")
            lastChoice="";
        switch(s.Kind)
        {
            case "apply":
                var panel = s.Panel;
                if (panel == null || panel.Name.Length == 0)
                    Send(s, "查看", "应用", "应用 · 未识别面板", "待确认", "已收到调用，未取得有效面板快照。", true);
                else Send(s, "查看", "应用", panel.Summary(), "已应用", panel.Details(), panel.Incomplete);
                return;
            case "choice":
                if (text == "" || text == lastChoice) return;
                lastChoice = text;
                Send(s, "查看", "选项切换", text, "已选择", "选项改变，尚不能证明已应用。");
                return;
            case "tab":
                if (text == "" || text == lastPage) return;
                lastPage = text; lastChoice = "";
                Send(s, "查看", "页签", text, "已切换", "页签或功能区已显示。");
                return;
            case "mode":
                Send(s, "查看", "处理模式", text, "已观测", s.Context);
                return;
            case "selection":
                Send(s, "查看", "选择集", text == "" ? "清空选择" : "选中 · " + text, "已观测", "选择状态变化，不推断操作目的。");
                return;
            case "dialog":
                if (text == "" || open.Values.Contains(text)) return;
                open[s.Control] = text;
                Send(s, "查看", "对话框", "打开 · " + text, "已观测", "仅表示窗口出现。");
                return;
            case "hide":
                string old;
                if (open.TryGetValue(s.Control, out old))
                {
                    open.Remove(s.Control);
                    Send(s,"查看","对话框","关闭 · "+old,"已观测","窗口关闭不能证明修改已生效。");
                }
                return;
            case "command":
                if (text.Length == 0) return;
                Send(s, "操作", "控件调用", text, "已触发", (s.Context ?? "") + " · 需依据回读、消息或输出确认执行结果。");
                return;
            case "save":
                Send(s,"文件","保存状态",text,"已观测","标记变化可能来自保存或撤销，仅作为线索。");
                return;
            case "lost":
                if(Repeat(s,"removed/"+text,250))return;
                Send(s,"文件",text,"原文件已移除 · "+text,"失效","原有结果不能继续作为当前模型的证据。",true);
                return;
            case "file":
                if (s.File == null) return;
                Send(s,"文件",s.File.Extension,"文件已稳定 · "+s.File.Extension,
                    s.File.Hash==null ? "待确认" : "已更新",s.File.Summary(),s.File.Hash==null);
                return;
            case "warning":
                Send(s,"监控","监听异常",text,"需留意",s.Context ?? text,true);
                return;
            case "analysis-start":
                if (solving) return;
                solving = true; analysis++;
                Send(s,"分析","A"+analysis,"检测到结构分析开始","执行中",text);
                return;
            case "design-start":
                if (designing) return;
                designing = true; design++;
                Send(s,"验算","D"+design,"检测到钢构件验算开始","执行中",text);
                return;
            case "analysis-done":
                if (!solving && Repeat(s,"analysis-end",3000)) return;
                if (!solving) analysis++;
                once["analysis-end"]=s.Received;
                solving = false;
                Send(s,"分析","A"+analysis,"求解完成","已完成",text+" · 仍需核对模型和结果文件。");
                return;
            case "design-done":
                if (!designing && Repeat(s,"design-end",3000)) return;
                if (!designing) design++;
                once["design-end"]=s.Received;
                designing=false;
                Send(s,"验算","D"+design,"钢构件设计计算结束","已完成",text+" · 不代表验算合格。");
                return;
            case "design-table":
                if (!Repeat(s,"design-table",1500)) Send(s,"验算",design>0?"D"+design:"结果表","验算结果表生成结束","已生成",text);
                return;
            case "fault":
                string role = designing || Regex.IsMatch(text,"钢构件|钢结构|验算|设计") ? "验算" : "分析";
                bool warning = Regex.IsMatch(text,@"WARNING|警告",RegexOptions.IgnoreCase);
                if (!warning) {if (role=="分析") solving=false; else designing=false;}
                Send(s,role,"程序消息",text,warning?"警告":"异常",text,true);
                return;
            case "progress":
                if(!Repeat(s,"progress/"+text,1000)) Send(s,"分析","程序消息",text,"已观测",text);
                return;
        }
    }
}

// The existing text is a baseline, not a new solve. A clear, truncation or
// message repaint must not turn old lines into another completion event.
internal sealed class MessageFeed
{
    private readonly Dictionary<string,string[]> prior = new Dictionary<string,string[]>();
    private readonly Action<NativeSignal> put;
    public MessageFeed(Action<NativeSignal> publish){ put=publish; }
    public void Read(string id, string text)
    {
        if (text==null) return;
        var lines=text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
            .Select(MonitorText.Safe).Where(l=>l!="").TakeLastLines(80);
        string[] old;
        if (!prior.TryGetValue(id,out old)){prior[id]=lines;return;}
        if (old.SequenceEqual(lines))return;
        prior[id]=lines;
        int keep=Math.Min(old.Length,lines.Length);
        while (keep>0 && !old.Skip(old.Length-keep).SequenceEqual(lines.Take(keep))) keep--;
        // GEN rewrites the last progress line in place (ELEM. : n OF 51).
        // Suffix/prefix overlap alone would replay the entire solve each time.
        int prefix=0;
        while(prefix<old.Length && prefix<lines.Length && old[prefix]==lines[prefix])prefix++;
        foreach(string line in lines.Skip(Math.Max(keep,prefix)))
        {
            string kind=null;
            if (Regex.IsMatch(line,@"^(?:\*+\s*)?(?:ERROR|WARNING|FATAL|错误|警告)|分析失败|验算失败|分析已取消|分析已中止|未能完成|验算已取消",RegexOptions.IgnoreCase))
                kind="fault";
            else if (Regex.IsMatch(line,"生成分析用数据|ENTRY STATIC ANALYSIS|开始结构分析|ENTRY SOLUTION PHASE"))kind="analysis-start";
            else if (Regex.IsMatch(line,"SOLUTION HAS BEEN COMPLETED|求解已完成|分析计算完成"))kind="analysis-done";
            else if (Regex.IsMatch(line,@"设计结束.*钢构件设计|钢构件验算完成"))kind="design-done";
            else if (Regex.IsMatch(line,"设计开始.*钢构件设计|开始钢构件验算"))kind="design-start";
            else if (line.Contains("验算的结果写成表格形式结束"))kind="design-table";
            else if (Regex.IsMatch(line,@"TOTAL SOLUTION TIME|TOTAL NUMBER OF VALID DOFS|正在读取分析结果|分析结束"))kind="progress";
            if (kind!=null) put(new NativeSignal("消息区 "+id,kind,line,id));
        }
    }
}

internal static class FeedExtensions
{
    public static string[] TakeLastLines(this IEnumerable<string> input,int count)
    {
        var all=input.ToArray();
        return all.Length<=count ? all : all.Skip(all.Length-count).ToArray();
    }
}

// Windows can report the same control through two accessibility providers.
// Emit every WinEvent invocation. Hold only UIA-only candidates while waiting
// for the matching WinEvent, preserving repeated clicks from the same source.
internal sealed class InvocationMerger
{
    private readonly List<NativeSignal> primary=new List<NativeSignal>();
    private readonly List<NativeSignal> waiting=new List<NativeSignal>();
    private readonly NativeMetrics metrics;
    private readonly Action<NativeSignal> deliver;
    private volatile int pending;
    public int Pending { get {return pending;} }

    public InvocationMerger(NativeMetrics stats,Action<NativeSignal> emit)
    {
        metrics=stats;deliver=emit;
    }

    // Some GEN builds clear the selected elements while redrawing the plot.
    // Pair a late UIA callback with the original WinEvent only across that
    // particular transition. Never collapse two primary invocations.
    private const int RedrawMs=600;
    private long cleared;
    public void ObserveSelection(NativeSignal s)
    {
        cleared=s.Text=="" ? s.Entered : 0;
    }
    private bool Pair(NativeSignal a,NativeSignal b)
    {
        if(a.Kind!=b.Kind || a.Identity!=b.Identity)return false;
        double gap=(b.Entered-a.Entered)*1000.0/Stopwatch.Frequency;
        if(gap < -155 || gap>RedrawMs)return false;
        if(a.Window!=IntPtr.Zero && b.Window!=IntPtr.Zero && a.Window!=b.Window)return false;
        if(a.Kind=="command")
        {
            // A single button may publish several UIA invocations. Only a
            // WinEvent on the same control can absorb them, never another UIA.
            if(a.Text!=b.Text)return false;
            if(a.Window!=IntPtr.Zero && a.Window==b.Window)return true;
            return a.Control==b.Control && (a.Control!="" || gap<=155);
        }
        if(a.Control!=b.Control)return false;
        if(a.Panel==null || b.Panel==null)return gap<=155;
        var x=a.Panel;
        var y=b.Panel;
        // While GEN is repainting it may only answer the title and case
        // queries. Missing fields in that UIA snapshot are not new choices.
        bool clear=cleared>=a.Entered && (cleared-b.Entered)*1000.0/Stopwatch.Frequency<=165;
        if((y.Incomplete || y.Name=="") && !x.Incomplete && x.Name!="" && x.Case!="" && x.Component!="" &&
            (y.Name=="" || x.Name==y.Name) && (y.Case=="" || x.Case==y.Case) &&
            (y.Component=="" || x.Component==y.Component) &&
            (y.Options=="" || !y.Options.Split('、').Except(x.Options.Split('、')).Any()) &&
            (x.Selection==y.Selection || y.Selection=="选择集未读到" || (y.Selection=="" && clear)))
            return true;
        if(x.Name!=y.Name || x.Case!=y.Case || x.Component!=y.Component || x.Options!=y.Options)return false;
        // A slow redraw also occurs with an empty, unchanged selection.
        // Permit a late secondary only with an identified result context.
        if(x.Selection==y.Selection)
            return gap<=155 || (x.Name!="" && x.Case!="" && x.Component!="" &&
                x.Selection!="选择集未读到" && GenControls.Result(x.Name));
        return x.Name=="梁单元内力" && x.Case!="" && x.Component!="" &&
            x.Selection.StartsWith("单元 ") && y.Selection=="" && gap>=0 &&
            (gap<=155 || clear);
    }
    public void Receive(NativeSignal s)
    {
        if(s.Source=="WinEvent")
        {
            primary.Add(s);
            int removed=waiting.RemoveAll(x=>Pair(s,x));
            pending=waiting.Count;
            Interlocked.Add(ref metrics.Duplicates,removed);
            deliver(s);
        }
        else if(primary.Any(x=>Pair(x,s))) Interlocked.Increment(ref metrics.Duplicates);
        else {waiting.Add(s);pending=waiting.Count;}
    }
    public void Flush()
    {
        if(primary.Count>0)primary.RemoveAll(s=>EventNumber.Elapsed(s.Entered)>RedrawMs+50);
        while(waiting.Count>0 && EventNumber.Elapsed(waiting[0].Entered)>165)
        {
            var s=waiting[0];waiting.RemoveAt(0);
            if(primary.Any(x=>Pair(x,s)))Interlocked.Increment(ref metrics.Duplicates);
            else deliver(s);
            pending=waiting.Count;
        }
    }
}
