using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Json = System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class ModelWatch
{
    private NativeSession live;
    private ModelEditTracker edits=new ModelEditTracker();
    private NativeMetrics counters=new NativeMetrics();
    private bool suspended;
    private DateTime lostAt;
    private int revision;
    private long notifiedLoss;
    private DateTime latestAnalysis, latestDesign;
    private string analysisTag, designTag;
    private bool staleAnalysis, staleDesign;

    private string Scope
    {
        get
        {
            if(current!=null)return current.Label;
            if(window!=null&&!String.IsNullOrEmpty(window.File))
                return "#"+(segment+1)+" "+Path.GetFileName(GenWindow.Stem(window.File));
            return null;
        }
    }

    private void CloseNative()
    {
        edits=new ModelEditTracker();
        var prior=live;
        live=null;
        if(prior!=null)prior.Dispose();
    }

    private void BindNative(GenWindow host)
    {
        if(!host.Native || host.Handle==IntPtr.Zero || host.Pid<=0)return;
        if(live!=null&&live.Identity==host.Instance)return;
        CloseNative();
        NativeSession bound=null;
        bound=new NativeSession(host,counters,c=>Receive(bound,c));
        live=bound;
        bound.Start();
    }

    // Called on the dedicated consumer thread. The only operation under the
    // shared lock is assigning a binding and posting a message to WinForms.
    private void Receive(NativeSession sender,ApiCall c)
    {
        lock(gate)
        {
            if(!enabled || sender!=live || window==null || c.Native.Identity!=window.Instance)return;
            c.Binding=sender.Identity;
            if(suspended)
            {
                c.Model="身份待核";c.WatchIssue=true;
                c.Context="路径暂不可核对。"+c.Context;
                Interlocked.Increment(ref counters.Uncertain);
            }
            else c.Model=Scope;
            c.Revision=revision;
            if(current==null || offline)
            {
                c.Context="数据库基线待核，来自本机事件。"+c.Context;
                c.WatchIssue=true;
            }
            if(c.Native.Panel!=null&&current!=null)
            {
                string group=GroupText(c.Native.Panel.Selection,current);
                if(group!="")
                {
                    c.Native.Panel.Groups=group;
                    c.Purpose=c.Native.Panel.Summary();
                    c.Response=c.Native.Panel.Details();
                    c.Context=c.Native.Source+" · "+c.Response;
                }
            }
            switch(c.Native.Kind)
            {
                case "analysis-start": case "design-start": case "analysis-done": case "design-done":
                case "lost": case "fault":
                    resultVersion++;break;
            }
            if(c.Native.Kind=="fault")
            {
                if(c.Method=="分析")staleAnalysis=true;
                staleDesign=true;
            }
            if (c.Native.Kind=="analysis-start")
            {
                if(latestAnalysis!=default(DateTime))staleAnalysis=true;
                if(latestDesign!=default(DateTime))staleDesign=true;
            }
            if (c.Native.Kind=="design-start" && latestDesign!=default(DateTime)) staleDesign=true;
            if(c.Native.Kind=="analysis-done")
            {
                latestAnalysis=c.Time;staleAnalysis=false;staleDesign=latestDesign!=default(DateTime);
                analysisTag="分析完成信号 #"+c.EventId+"（V"+revision+"）";
            }
            if(c.Native.Kind=="design-done")
            {
                latestDesign=c.Time;staleDesign=false;
                designTag="验算完成信号 #"+c.EventId+"（V"+revision+"）";
            }
            if(c.Native.Kind=="apply" && c.Native.Panel!=null)
            {
                bool design=c.Native.Panel.Name.Contains("设计")||c.Native.Panel.Name.Contains("验算");
                string tag=design?designTag:analysisTag;
                c.Response+="\r\n最近证据    "+(tag??"当前分段未见对应完成信号")+
                    ((design?staleDesign||staleAnalysis:staleAnalysis)?" · 时效待核实":"");
            }
            if(c.Native.Kind=="lost")
            {
                if(c.Native.Text==".GAX1"||c.Native.Text==".XOUT"||c.Native.Text==".GEIGX")staleAnalysis=staleDesign=true;
                if(c.Native.Text==".GDX1"||c.Native.Text==".STL")staleDesign=true;
            }
            if (!suspended) edits.Observe(c,window.Dialog);
            if(c.Native.Kind=="command" && (c.EditTargets!=null || Regex.IsMatch(c.Native.Text,"确认|确定|应用|适用|重做|撤销|撤消|更新|修改|删除|添加")))
            {
                var hints=c.EditTargets??GenWindow.Priority((c.Native.Context??"")+" "+window.Dialog);
                if(hints.Length>0 || Regex.IsMatch(c.Native.Text,"重做|撤销|撤消|确认|确定|更新|删除|添加"))
                {
                    if(hints.Length>0)priority.UnionWith(hints);
                    else if(Regex.IsMatch(c.Native.Text,"重做|撤销|撤消"))full=true;
                    else if(supplement!=null)
                    {
                        // An unlabeled OK may be a design option dialog. Check the MGT
                        // and code first, then cover inputs that have no window hint.
                        priority.Add("DSTL");
                        nextFull=DateTime.MinValue;
                    }
                    if(current!=null && !reviewing)version++;
                    earliest=DateTime.UtcNow.AddMilliseconds(300);
                }
            }
            PostViews(new List<ApiCall>{c});
        }
    }

    private int resultVersion;
    internal static string GroupText(string selection,ModelSnapshot state)
    {
        TableFrame groups;
        if(state.Issues.ContainsKey("GRUP")||!state.Tables.TryGetValue("GRUP",out groups))return "";
        var part=Regex.Match(selection??"", @"单元 ([\d\s,tobyTOBY]+)$");
        if(!part.Success)return "";
        try
        {
            var ids=new HashSet<string>(ModelData.ExpandList(part.Groups[1].Value.Replace(',',' ')));
            if(ids.Count==0)return "";
            var names=new List<string>();
            foreach(var value in groups.Rows.Values.Cast<Json>())
            {
                var list=ModelData.Get(value,"E_LIST") as object[];
                if(list==null)continue;
                int n=list.Count(x=>ids.Contains(Convert.ToString(x)));
                if(n>0)names.Add(Convert.ToString(ModelData.Get(value,"NAME"))+(n<ids.Count?" ("+n+")":""));
            }
            return names.Count>0?"上次回读组 "+String.Join("、",names):"";
        }
        catch(FormatException){return "";}
    }

    private void ResetVersion()
    {
        revision=0;analysisTag=designTag=null;latestDesign=latestAnalysis=default(DateTime);
        staleAnalysis=staleDesign=false;
        resultVersion++;
    }

    private void Revise(WatchResult result,ModelScan scan)
    {
        var edited=result.Notices.Where(n=>n.IsChange).Select(n=>n.Delta)
            .Concat(result.Audits.Where(a=>a.HasChange).Select(a=>a.Delta)).Where(d=>d!=null).ToList();
        if(edited.Count>0)
        {
            revision++;
            DateTime at=edited.Max(d=>d.ObservedAt);
            if(latestAnalysis!=default(DateTime)&&at>=latestAnalysis)staleAnalysis=true;
            if(latestDesign!=default(DateTime)&&at>=latestDesign)staleDesign=true;
        }
        foreach(var call in result.Notices)call.Revision=revision;
        foreach(var audit in result.Audits)audit.Revision=revision;
        result.View.Revision=revision;
    }

    public NativeMetrics Metrics { get { return counters; } }
    public string Details()
    {
        lock(gate) return counters.Summary(live==null?0:live.Pending);
    }
    private string Fresh(DateTime time,bool stale)
    {
        return time==default(DateTime)?"未观测":time.ToString("HH:mm:ss")+(stale?" 待复核":"");
    }
    public string Pulse()
    {
        lock(gate)
        {
            if(!enabled)return "本机监听未运行";
            var m=counters;
            return (live==null?"等待本机绑定":"Win "+m.Win+"   UIA "+m.Uia+"   文件 "+m.Files+"   "+m.Mode) +
                "    |    队列 "+(live==null?0:live.Pending)+"   丢弃 "+m.Dropped+
                "   列表 P95 "+m.Display.Read().Split('/')[0].Trim()+"    |    V"+revision+"   分析 "+Fresh(latestAnalysis,staleAnalysis)+
                "   验算 "+Fresh(latestDesign,staleDesign);
        }
    }
}
