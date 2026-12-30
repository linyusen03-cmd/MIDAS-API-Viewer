using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class MonitorWindow
{
    private readonly Button filterAnalysis=FilterButton("分析");
    private readonly Button filterDesign=FilterButton("验算");
    private readonly Label channelStatus=new Label {Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,
        AutoEllipsis=true,ForeColor=Muted};
    private readonly Timer heartbeat=new Timer{Interval=500};
    private readonly Timer painting=new Timer{Interval=35};
    private readonly ConcurrentQueue<WatchUpdate> delivered=new ConcurrentQueue<WatchUpdate>();

    private Control HealthBar()
    {
        var strip=new Panel {Dock=DockStyle.Top,Height=36,BackColor=Color.White,
            Padding=new Padding(16,3,16,4)};
        var more=WatchButton("监听详情",104);
        more.Dock=DockStyle.Right;
        more.Click+=(s,e)=> MessageBox.Show(this, watch.Pulse()+"\r\n\r\n"+watch.Details()+
            "\r\n本机只读接口    "+(readToken==null?"未启动":"/viewer/v1/  ·  已启用")+
            "\r\n\r\nWinEvent 使用系统毫秒时钟，0 ms 可能低于计时分辨率。UIA 不提供发生时间。空白指标表示暂无样本。数据库回读耗时单列。"+
            "\r\n结果时效按观测顺序提示，未确认执行前后模型相同时需独立检查。","监听详情",MessageBoxButtons.OK,MessageBoxIcon.Information);
        strip.Controls.Add(channelStatus);
        strip.Controls.Add(more);
        heartbeat.Tick+=(s,e)=>RefreshHealth();
        painting.Tick+=(s,e)=>FlushNative();
        heartbeat.Start();painting.Start();
        RefreshHealth();
        return strip;
    }

    private void RefreshHealth()
    {
        channelStatus.Text=watch.Pulse();
        channelStatus.ForeColor=!watch.Enabled ? Muted : watch.Metrics.Errors>0 || watch.Metrics.Dropped>0
            ? AccentAmber : Ink;
    }

    private void DispatchUpdate(WatchUpdate update)
    {
        if (closing) return;
        if (update.Notices.Count==1 && update.Notices[0].Native!=null)
        {
            if(delivered.Count>=8192)
            {
                System.Threading.Interlocked.Increment(ref watch.Metrics.Dropped);
                return;
            }
            delivered.Enqueue(update);
        }
        else Publish(()=>ApplyWatch(update));
    }

    private void FlushNative()
    {
        WatchUpdate u;
        var pendingRows=new List<ApiCall>();
        int session=watch.Session;
        while(delivered.TryDequeue(out u))
            if(u.Session==session)pendingRows.AddRange(u.Notices);
        if(pendingRows.Count==0)return;
        var selected=calls.CurrentRow;
        bool follow=selected==null || selected.Index==0;
        insertingCall=true;
        calls.SuspendLayout();
        try
        {
            foreach(var c in pendingRows)
            {
                int index=0;
                while(index<allCalls.Count && allCalls[index].Time>c.Time)index++;
                c.Sequence=++changeSequence;
                allCalls.Insert(index,c);
                if (c.EditTargets!=null) pendingEdits.Add(c);
                c.DisplayMs=EventNumber.Elapsed(c.Native.Entered);
                if(!MatchesFilter(c))continue;
                calls.Rows.Insert(index==0?0:allCalls.Take(index).Count(MatchesFilter), CreateGridRow(c));
            }
            if(calls.Rows.Count>0 && follow)
            {
                calls.CurrentCell=calls.Rows[0].Cells[0];
                calls.FirstDisplayedScrollingRowIndex=0;
            }
            else if(selected!=null && calls.CurrentRow!=selected)calls.CurrentCell=selected.Cells[0];
        }
        finally {insertingCall=false;calls.ResumeLayout();}
        if(follow && SelectedCall!=shownCall)ShowSelectedCall(true);
        foreach(var c in pendingRows)
        {
            c.DisplayMs=EventNumber.Elapsed(c.Native.Entered);
            if(MatchesFilter(c))watch.Metrics.Display.Add(c.DisplayMs.Value);
        }
    }

    private static string NativeInfo(ApiCall call)
    {
        var ev=call.Native;
        string lines="事件编号    "+call.EventId+"     "+(call.Model??"未绑定")+"   V"+call.Revision+
            "\r\n来源        "+ev.Source+"    "+call.Path+
            "\r\n发生        "+(ev.SourceMs.HasValue?call.Time.ToString("HH:mm:ss.fff"):"未提供原始时钟")+
            "\r\n接收        "+ev.Received.ToString("HH:mm:ss.fff")+
            "\r\n处理        "+call.ProcessedAt.ToString("HH:mm:ss.fff");
        int control;
        if((ev.Kind=="command"||ev.Kind=="apply") && Int32.TryParse(ev.Control,out control) && control>0)
            lines+="\r\n控件编号    "+control;
        if(ev.SourceMs.HasValue)lines+="\r\n通知延迟    "+ev.SourceMs.Value.ToString("0.0")+" ms";
        if(ev.CaptureMs.HasValue)lines+="\r\n控件采集    "+ev.CaptureMs.Value.ToString("0.0")+" ms";
        if(ev.SnapshotAge.HasValue)lines+="\r\n快照间隔    "+ev.SnapshotAge.Value.ToString("0.0")+" ms";
        if(call.DisplayMs.HasValue)lines+="\r\n列表刷新    "+call.DisplayMs.Value.ToString("0.0")+" ms";
        return lines;
    }
}
