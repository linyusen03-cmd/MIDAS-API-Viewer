using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using Accessibility;
using Forms = System.Windows.Forms;

// Scoped to the bound GenNX process. No keyboard or mouse hooks, no code
// loaded into GEN, no inspection of other applications.
internal sealed class NativeSession : IDisposable
{
    private readonly GenWindow target;
    private readonly SignalBus bus;
    private readonly EventReducer reducer;
    private readonly InvocationMerger join;
    private readonly PanelReader controls;
    private readonly Action<ApiCall> output;
    private readonly AutoResetEvent refresh = new AutoResetEvent(false);
    private readonly ManualResetEvent quit = new ManualResetEvent(false);
    private readonly List<IntPtr> registered = new List<IntPtr>();
    private readonly Hook callback;
    private readonly NativeMetrics stats;
    private ResultFiles results;
    private volatile bool closing;
    private volatile bool bound;
    private int optionsVersion;
    private sealed class Preview
    {
        public PanelState State;
        public long Sampled;
        public int Version;
        public double Duration;
    }
    private volatile Preview preview;
    public int Pending { get { return bus.Pending + join.Pending; } }
    public string Identity { get { return target.Instance; } }

    private delegate void Hook(IntPtr hook,uint ev,IntPtr w,int obj,int child,uint thread,uint tick);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint start,uint end,IntPtr module,Hook fn,uint pid,uint thread,uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromEvent(IntPtr hwnd,int obj,int child,
        out IAccessible acc,[MarshalAs(UnmanagedType.Struct)] out object variant);

    public NativeSession(GenWindow binding, NativeMetrics metrics, Action<ApiCall> sink)
    {
        target=binding;stats=metrics;output=sink;
        reducer=new EventReducer(stats,c=>{ if(!closing)output(c); });
        join=new InvocationMerger(stats,reducer.Accept);
        bus=new SignalBus(Consume,stats,8192,join.Flush);
        controls=new PanelReader(binding,stats,Push);
        callback=OnWin;
    }

    private void StartThread(ThreadStart run,ApartmentState apartment)
    {
        var t=new Thread(run){IsBackground=true};
        t.SetApartmentState(apartment);t.Start();
    }

    public void Start()
    {
        StartThread(ObserveControls,ApartmentState.MTA);
        StartThread(Events,ApartmentState.STA);
        StartThread(AutomationEvents,ApartmentState.MTA);
        StartThread(ObserveFiles,ApartmentState.MTA);
    }

    private void ObserveFiles()
    {
        try
        {
            using (var service = new ResultFiles(target.File,stats,Push))
            {
                results=service;
                service.Run(quit);
            }
        }
        catch(Exception){stats.Files="不可用";Fail("无法读取结果文件目录");}
    }

    public bool FilesSettled { get { var x=results;return x==null||x.Settled; } }

    private bool Bound()
    {
        if(closing)return false;
        uint pid;
        return PanelReader.GetWindowThreadProcessId(target.Handle,out pid)!=0 && pid==target.Pid &&
            GenWindow.Matches(PanelReader.Caption(target.Handle),target.File);
    }

    private void Fail(string reason)
    {
        if(closing)return;
        Interlocked.Increment(ref stats.Errors);
        Push(new NativeSignal("原生监听","warning",reason));
    }

    private void Push(NativeSignal s)
    {
        if(closing)return;
        s.Identity=target.Instance;
        bus.Push(s);
    }

    private void Consume(NativeSignal s)
    {
        if (s.Kind=="apply")
        {
            // Use the last completed snapshot if no value event invalidated it.
            // Never re-read a slider or combo box on the hook/message-pump thread.
            if(s.Panel==null)
            {
                long t=Stopwatch.GetTimestamp();
                s.Panel=controls.Capture();
                s.CaptureMs=EventNumber.Elapsed(t);
                s.SnapshotAge=EventNumber.Elapsed(s.Entered);
                if(s.SnapshotAge>100 || s.OptionsVersion!=Volatile.Read(ref optionsVersion))
                    s.Panel.Incomplete=true;
            }
            stats.Capture.Add(s.CaptureMs.Value);
            if(s.Panel.Name!="" && !GenControls.Result(s.Panel.Name))
            {
                s.Kind="command";s.Text="应用 · "+s.Panel.Name;s.Context=s.Panel.Name;
            }
        }
        if (s.Kind=="callback")
        {
            string label=s.Text;
            if (label=="" && s.Window!=IntPtr.Zero)
            {
                uint p;
                if (PanelReader.GetWindowThreadProcessId(s.Window,out p)!=0 && p==target.Pid)
                {
                    IAccessible a=null;object child;
                    try
                    {
                        if (AccessibleObjectFromEvent(s.Window,s.ObjectId,s.ChildId,out a,out child)==0 && a!=null)
                            label=MonitorText.Safe(a.get_accName(child));
                    }
                    catch(COMException) { }
                    finally {if(a!=null && Marshal.IsComObject(a))Marshal.ReleaseComObject(a);}
                }
            }
            if(!MonitorText.IsCommand(label))return;
            s.Text=label;s.Kind="command";
        }
        if(s.Kind=="selection")join.ObserveSelection(s);
        if(s.Kind=="apply" || s.Kind=="command")join.Receive(s);
        else reducer.Accept(s);
    }

    private void ObserveControls()
    {
        var signals=new WaitHandle[]{quit,refresh};
        DateTime nextFull=DateTime.MinValue;
        while(!closing)
        {
            bound=Bound();
            if(bound)
            {
                try
                {
                    if(DateTime.UtcNow>=nextFull){controls.Refresh();nextFull=DateTime.UtcNow.AddMilliseconds(175);}
                    else {controls.ReadMessage(1024);controls.ReadMessage(1536);}
                    int v=Volatile.Read(ref optionsVersion);
                    long t=Stopwatch.GetTimestamp();
                    var value=controls.Capture();
                    if(v==Volatile.Read(ref optionsVersion))
                        preview=new Preview{State=value,Sampled=t,Duration=EventNumber.Elapsed(t),Version=v};
                }
                catch(Exception){stats.Panel="暂时不可读";Interlocked.Increment(ref stats.Errors);}
            }
            else preview=null;
            // Coalesce refresh requests, never the command stream.
            int what=WaitHandle.WaitAny(signals,55);
            if(what==0)break;
            if(what==1)nextFull=DateTime.MinValue;
            if(quit.WaitOne(6))break;
        }
        stats.Panel="已停止";
    }

    private void Events()
    {
        try
        {
            foreach(uint code in new uint[]{0x8002,0x8003,0x8006,0x800a,0x800c,0x800e,0x8013})
            {
                var token=SetWinEventHook(code,code,IntPtr.Zero,callback,(uint)target.Pid,0,0);
                if(token!=IntPtr.Zero)registered.Add(token);
            }
            stats.Win=registered.Count+"/7";
            if(registered.Count!=7)Fail("部分 WinEvent 订阅不可用");
            using(var timer=new Forms.Timer{Interval=150})
            {
                timer.Tick+=(s,e)=>{if(closing) Forms.Application.ExitThread();};
                timer.Start();
                if(!closing)Forms.Application.Run();
            }
        }
        catch(Exception){Fail("WinEvent 监听中断");}
        finally
        {
            foreach(var token in registered)UnhookWinEvent(token);
            stats.Win="已停止";
        }
    }

    private void Apply(NativeSignal s)
    {
        var prior=preview;
        s.OptionsVersion=Volatile.Read(ref optionsVersion);
        if(prior!=null && prior.Version==s.OptionsVersion && prior.State.Name!="" &&
            EventNumber.Elapsed(prior.Sampled)<100)
        {
            s.Panel=prior.State.Copy();
            s.CaptureMs=prior.Duration;
            s.SnapshotAge=EventNumber.Elapsed(prior.Sampled);
        }
        Push(s);
    }

    private void OnWin(IntPtr hook,uint ev,IntPtr w,int obj,int child,uint thread,uint tick)
    {
        try
        {
            if (closing || w==IntPtr.Zero) return;
            var mark=new NativeSignal("WinEvent","", "");
            mark.Stamp(tick);
            uint p;
            if(PanelReader.GetWindowThreadProcessId(w,out p)==0||p!=target.Pid)return;
            string cl=PanelReader.Class(w);
            int id=PanelReader.GetDlgCtrlID(w);
            if (ev==0x800e || ev==0x8006 || ev==0x800a)
            {
                if ((cl=="RICHEDIT50W" && (id==1024||id==1536||id==35622||id==35624)) ||
                    cl=="ComboBox" || cl=="Button" && ev==0x800a && id!=3056)
                {
                    if(id!=1024 && id!=1536) Interlocked.Increment(ref optionsVersion);
                    refresh.Set();
                }
                return;
            }
            if(ev==0x8013)
            {
                if(cl!="Button"&&!cl.Contains("Ribbon")&&!cl.Contains("Menu")&&cl!="#32768")return;
                if(cl=="Button" && obj!=-4)return;
                if(!bound)return;
                mark.Control=id.ToString();mark.Window=w;mark.ObjectId=obj;mark.ChildId=child;
                if(id==GenControls.Apply && cl=="Button")
                {
                    mark.Kind="apply";mark.Text="应用";Apply(mark);
                }
                else
                {
                    mark.Kind="callback";mark.Text=MonitorText.Safe(PanelReader.Caption(w));
                    Push(mark);
                }
                refresh.Set();
                return;
            }
            if(cl!="#32770"||!Bound())return;
            string name=MonitorText.Safe(PanelReader.Caption(w));
            mark.Control=w.ToInt64().ToString();
            if(ev==0x8003)
            {
                mark.Kind="hide";Push(mark);return;
            }
            if(Regex.IsMatch(name,"分析中，请稍等|正在进行分析|正在分析模型"))
            {
                mark.Kind="analysis-start";mark.Text="检测到进度窗口 · "+name;Push(mark);
            }
            else if(name.Contains("终止钢结构构件验算"))
            {
                // Caption of a progress window, not an abort signal.
                mark.Kind="design-start";mark.Text="钢构件验算进度窗口出现";Push(mark);
            }
            else if(ev==0x8002 && GenWindow.Topic(name)!="")
            { mark.Kind="dialog";mark.Text=name;Push(mark); }
        }
        catch(Exception){Interlocked.Increment(ref stats.Errors);}
    }

    private void OnAutomation(object sender,AutomationEventArgs args)
    {
        if(closing)return;
        var mark=new NativeSignal("UIA","","");
        try
        {
            var el=sender as AutomationElement;
            if(el==null)return;
            var info=el.Cached;
            if(info.ProcessId!=target.Pid || !bound)return;
            var type=info.ControlType;
            if(type==ControlType.Edit || type==ControlType.Document)return;
            string name=MonitorText.Safe(info.Name);
            if(name.Length==0)return;
            mark.Text=name;
            mark.Control=MonitorText.Safe(info.AutomationId);
            mark.Window=(IntPtr)info.NativeWindowHandle;
            if(args.EventId==InvokePattern.InvokedEvent)
            {
                if(name=="应用"&&mark.Control=="3056")
                { mark.Kind="apply";Apply(mark);return; }
                if(!MonitorText.IsCommand(name) || (name=="关闭" && mark.Control==""))return;
                mark.Kind="command";
            }
            else if(args.EventId==SelectionItemPattern.ElementSelectedEvent || args.EventId==AutomationElement.MenuOpenedEvent)
            {
                if(!GenControls.Option(name) && !GenControls.Component.Values.Contains(name))return;
                mark.Kind=type==ControlType.TabItem ? "tab":"choice";
                Interlocked.Increment(ref optionsVersion);refresh.Set();
            }
            else if(args.EventId==WindowPattern.WindowOpenedEvent && GenWindow.Topic(name)!="")
            {
                if (type==ControlType.Window && mark.Window!=IntPtr.Zero && PanelReader.Class(mark.Window)=="#32770")
                { mark.Kind="dialog";mark.Control=mark.Window.ToInt64().ToString(); }
                else mark.Kind="tab";
            }
            if(mark.Kind!="")Push(mark);
        }
        catch(ElementNotAvailableException){Interlocked.Increment(ref stats.Timeouts);}
        catch(Exception){Interlocked.Increment(ref stats.Errors);}
    }

    private void AutomationEvents()
    {
        AutomationElement root=null;
        var subscribed=new List<AutomationEvent>();
        AutomationEventHandler handler=OnAutomation;
        try
        {
            root=AutomationElement.FromHandle(target.Handle);
            var cache=new CacheRequest();
            foreach(var prop in new[]{AutomationElement.NameProperty,AutomationElement.ProcessIdProperty,
                AutomationElement.AutomationIdProperty,AutomationElement.ControlTypeProperty,
                AutomationElement.NativeWindowHandleProperty})cache.Add(prop);
            using(cache.Activate())
            {
                foreach(var kind in new[]{InvokePattern.InvokedEvent,SelectionItemPattern.ElementSelectedEvent,
                    AutomationElement.MenuOpenedEvent,WindowPattern.WindowOpenedEvent})
                {
                    try{Automation.AddAutomationEventHandler(kind,root,TreeScope.Subtree,handler);subscribed.Add(kind);}
                    catch(Exception){Fail("部分 UIA 事件未订阅");}
                }
            }
            stats.Uia=subscribed.Count+"/4";
            var mode=new GenMode(stats,Push);
            while(!closing)
            {
                if(bound && Bound())mode.Poll(controls.Ribbon,target.Handle);
                else mode.Observe(null);
                if(quit.WaitOne(stats.Mode.StartsWith("模式")?900:120))break;
            }
        }
        catch(Exception){Fail("UIA 通道中断");}
        finally
        {
            foreach(var kind in subscribed)
                try{Automation.RemoveAutomationEventHandler(kind,root,handler);}catch(Exception){ }
            stats.Uia="已停止";
        }
    }

    public void Dispose()
    {
        if(closing)return;
        closing=true;
        if(Pending!=0) Interlocked.Add(ref stats.Dropped,Pending);
        quit.Set();refresh.Set();
        bus.Dispose();
    }
}
