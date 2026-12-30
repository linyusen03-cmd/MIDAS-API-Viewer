using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// Control IDs are hints verified on GEN NX 2027 CH. Reconfirm PID, class,
// current panel and visibility on each read; never retain handles across files.
internal static class GenControls
{
    public const int Panel = 4133, Apply = 3056, BeamCase = 3894, DesignCase = 4304;
    public static readonly Dictionary<int,string> Component = new Dictionary<int,string> {
        {3964,"Fx"},{3965,"Fy"},{3966,"Fz"},{3967,"Mt"},{3968,"Mw"},{3969,"Mx"},
        {3970,"My"},{3971,"Mz"},{3972,"Mb"},{4301,"强度"},{4302,"剪切-y"},
        {4303,"剪切-z"},{4298,"稳定-y"},{4299,"稳定-z"},{4300,"组合"},{4311,"长细比"},
        {4312,"板件宽厚比"},{4313,"截面等级"},{4314,"组合(all)"}
    };
    public static readonly int[] Options={3901,3904,3906,3909,3911,3912,3975,3977,3978,3979,
        3980,3981,4305,4307,4309,4252,4253,4254,6628};
    public static bool Result(string name)
    {
        return Regex.IsMatch(name ?? "","内力|设计结果|验算|位移|反力|应力|变形|弯矩|梁单元细部|结果表|屈曲|振型");
    }
    public static bool Option(string s)
    {
        return ModelEditTracker.ValueTopic(s)!="" || Regex.IsMatch(s ?? "",@"^(?:[A-Za-z]{1,7}\s*[:：]|[A-Za-z]{1,5}\s*\d+[xX×]|Q\d{3}|sLCB\d)|组合|荷载|力矩|位移|应力|验算|内力|反力|钢构件|梁单元|边界|支承|支座|材料|截面|节点|约束|分析|设计|规范|净毛比|安全等级|特性|释放|等值线|数值|轴力|弯矩|剪力|变形|^[FM][xyzbtw]$");
    }
}

internal sealed class PanelReader
{
    private readonly GenWindow target;
    private readonly NativeMetrics metrics;
    private readonly MessageFeed feed;
    private readonly Action<NativeSignal> send;
    private volatile Dictionary<int,IntPtr> lookup=new Dictionary<int,IntPtr>();
    private string lastPanel, lastSelection;
    private int missingPanel;
    // A timed-out title read is unknown. Only sustained absence of the
    // control means that closing and reopening the same panel is possible.
    internal void TrackPanel(string panel, bool present, bool baseline=false)
    {
        if(present)missingPanel=0;
        if(String.IsNullOrEmpty(panel))
        {
            if(!present && ++missingPanel==2){lastPanel="";previous.Clear();}
            return;
        }
        if(panel==lastPanel)return;
        if(!baseline && (GenControls.Result(panel)||GenControls.Option(panel)))
            send(new NativeSignal("原生面板","tab",panel,"4133"));
        lastPanel=panel;
        previous.Clear();
    }
    public IntPtr Ribbon { get; private set; }
    private readonly Dictionary<int,string> previous=new Dictionary<int,string>();
    private readonly Dictionary<int,string> messages=new Dictionary<int,string>();
    private bool initial=true;
    [DllImport("user32.dll")] internal static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr w,StringBuilder s,int n);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr w,StringBuilder s,int n);
    private delegate bool Child(IntPtr w,IntPtr p);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr w,Child cb,IntPtr p);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageTimeoutW",ExactSpelling=true)]
    private static extern IntPtr Query(IntPtr w,uint message,IntPtr param,IntPtr val,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageTimeoutW",ExactSpelling=true)]
    private static extern IntPtr ReadText(IntPtr w,uint message,IntPtr param,StringBuilder val,uint flags,uint timeout,out IntPtr result);

    public PanelReader(GenWindow window, NativeMetrics counters, Action<NativeSignal> publish)
    {
        target=window;metrics=counters;send=publish;feed=new MessageFeed(send);
    }
    public static string Class(IntPtr h)
    {
        var s=new StringBuilder(70);
        GetClassName(h,s,s.Capacity);
        return s.ToString().Split(':')[0];
    }
    public static string Caption(IntPtr h)
    {
        var s=new StringBuilder(2048);
        GetWindowText(h,s,s.Capacity);
        return s.ToString();
    }
    private bool Mine(IntPtr w)
    {
        uint p;
        return w!=IntPtr.Zero && GetWindowThreadProcessId(w,out p)!=0 && p==target.Pid;
    }
    private int QueryInt(IntPtr w,uint message)
    {
        IntPtr result;
        if (!Mine(w) || Query(w,message,IntPtr.Zero,IntPtr.Zero,2,22,out result)==IntPtr.Zero)
        { System.Threading.Interlocked.Increment(ref metrics.Timeouts); return -1; }
        return result.ToInt32();
    }
    private string Text(IntPtr w,int size=250)
    {
        if(!Mine(w))return null;
        IntPtr result;
        var buffer=new StringBuilder(size);
        if (ReadText(w,13,(IntPtr)size,buffer,2,30,out result)==IntPtr.Zero)
        {System.Threading.Interlocked.Increment(ref metrics.Timeouts);return null;}
        return result.ToInt64()>=size-1 ? null : buffer.ToString().Trim();
    }
    internal static string JoinSelection(string nodes,string elems)
    {
        if(nodes==null || elems==null || !Regex.IsMatch(nodes+" "+elems,@"\A(?:[0-9 ,~;\-]|to|by)*\z",RegexOptions.IgnoreCase))return null;
        return String.Join(" · ",new[]{nodes.Length>0?"节点 "+nodes:"",elems.Length>0?"单元 "+elems:""}.Where(s=>s!=""));
    }
    private string Read(Dictionary<int,IntPtr> map,int id)
    {
        IntPtr h;
        if(!map.TryGetValue(id,out h)||!IsWindowVisible(h)||GetDlgCtrlID(h)!=id)return null;
        return Text(h,id==35622||id==35624?4096:250);
    }
    private string Selected(Dictionary<int,IntPtr> map)
    {
        return JoinSelection(Read(map,35622),Read(map,35624));
    }
    public PanelState Capture()
    {
        var map=lookup;
        var result=new PanelState { Name=MonitorText.Safe(Read(map,GenControls.Panel)) };
        if(result.Name=="" || !GenControls.Result(result.Name))return result;
        var watch=Stopwatch.StartNew();
        int combo=result.Name.Contains("钢构件设计")?GenControls.DesignCase:GenControls.BeamCase;
        result.Case=MonitorText.Safe(Read(map,combo));
        if(result.Case=="" && combo==GenControls.BeamCase)
        {
            // Other result panels use different IDs. Only accept a unique
            // recognisable load-case value; do not guess from arbitrary text.
            var choices=map.Where(k=>Class(k.Value)=="ComboBox").Select(k=>MonitorText.Safe(Read(map,k.Key)))
                .Where(s=>Regex.IsMatch(s,@"^(ST|CB[A-Z]*|RS|CS|MV)\s*[:：]")).Distinct().ToArray();
            if(choices.Length==1)result.Case=choices[0];
        }
        string sel=Selected(map);
        result.Selection=sel??"选择集未读到";
        var components=new List<string>();
        var options=new List<string>();
        foreach(var entry in map)
        {
            if(watch.ElapsedMilliseconds>85){result.Incomplete=true;break;}
            int id=entry.Key;
            if(Class(entry.Value)!="Button" || !IsWindowVisible(entry.Value) || GetDlgCtrlID(entry.Value)!=id)continue;
            // Disabled checkboxes keep their previous value. A read-only load
            // case, on the other hand, is still part of the result context.
            if(!IsWindowEnabled(entry.Value))continue;
            int state=QueryInt(entry.Value,0xF0);
            if(state<0){result.Incomplete=true;break;}
            if(state!=1)continue;
            string name=MonitorText.Safe(Text(entry.Value));
            if(name=="")continue;
            if(GenControls.Component.ContainsKey(id) || Regex.IsMatch(name,@"^([FMDUR][xyzwtbXYZ]|轴力|剪力|弯矩|位移|反力|应力|强度|组合\(all\)|稳定.*)$"))
                components.Add(name);
            else if(GenControls.Options.Contains(id) || GenControls.Option(name)) options.Add(name);
        }
        result.Component=String.Join("、",components.Distinct());
        result.Options=String.Join("、",options.Distinct());
        result.Incomplete |= sel==null || result.Case=="" || result.Component=="" ||
            result.Name!=MonitorText.Safe(Read(map,GenControls.Panel));
        return result;
    }
    public void ReadMessage(int id)
    {
        IntPtr h;
        if (!lookup.TryGetValue(id,out h)||GetDlgCtrlID(h)!=id||Class(h)!="RICHEDIT50W")return;
        int len=QueryInt(h,14);
        if (len<0)return;
        if (len>524288){metrics.Panel="消息过长";return;}
        string value=Text(h,len+32),old;
        if(value==null || (messages.TryGetValue(id,out old)&&old==value)) return;
        messages[id]=value;
        feed.Read(id.ToString(),value);
    }
    public void Refresh()
    {
        var map=new Dictionary<int,IntPtr>();
        IntPtr ribbon=IntPtr.Zero;
        EnumChildWindows(target.Handle,delegate(IntPtr h,IntPtr p){
            int id=GetDlgCtrlID(h);
            if(id==59398){ribbon=h;return true;}
            if(id==0 || id<0)return true;
            bool message=id==1024 || id==1536;
            if(!message&&!IsWindowVisible(h))return true;
            string cl=Class(h);
            if((message||id==35622||id==35624) && cl=="RICHEDIT50W") map[id]=h;
            else if(cl=="ComboBox" || (cl=="Button" && id!=1024&&id!=1536))map[id]=h;
            return true;
        },IntPtr.Zero);
        Ribbon=ribbon;
        lookup=map;
        metrics.Panel=map.ContainsKey(1536)?"就绪":"部分可用";
        ReadMessage(1024);
        ReadMessage(1536);
        var panel=MonitorText.Safe(Read(map,GenControls.Panel));
        TrackPanel(panel,map.ContainsKey(GenControls.Panel),initial);
        foreach(int id in new[]{3894,4304,5084})
        {
            string value=MonitorText.Safe(Read(map,id)),old;
            if (value!=""&&GenControls.Result(panel)&&previous.TryGetValue(id,out old)&&old!=value)
                send(new NativeSignal("控件回读","choice",value,id.ToString()));
            if(value!="")previous[id]=value;
        }
        var selected=Selected(map);
        if(selected!=null && selected!=lastSelection)
        {
            if(!initial || selected!="")send(new NativeSignal("原生选择框","selection",selected));
            lastSelection=selected;
        }
        initial=false;
    }
}
