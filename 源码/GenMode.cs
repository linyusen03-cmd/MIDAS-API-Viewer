using System;
using System.Runtime.InteropServices;
using Accessibility;

// GEN NX 2027 exposes the quick-access strip as an MSAA child of the
// ribbon. Use its named buttons, independent of the active ribbon tab.
internal sealed class GenMode
{
    private readonly NativeMetrics stats;
    private readonly Action<NativeSignal> send;
    private bool? known, candidate;
    private IntPtr ribbon;
    private IAccessible quick;
    private int pre, post, run;

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(IntPtr hwnd,uint objectId,
        ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IAccessible result);

    public GenMode(NativeMetrics metrics, Action<NativeSignal> publish)
    {
        stats=metrics;
        send=publish;
    }

    private static string Name(IAccessible bar,int id)
    {
        string name=bar.get_accName(id);
        return (name??"").Replace("&","").Trim();
    }

    private bool Bind(IntPtr handle)
    {
        var iid=typeof(IAccessible).GUID;
        IAccessible root;
        if(AccessibleObjectFromWindow(handle,0xfffffffc,ref iid,out root)!=0 || root==null)
        {stats.Mode="模式工具栏未就绪";return false;}
        int count=root.accChildCount;
        for(int i=1;i<=count;i++)
        {
            var child=root.get_accChild(i) as IAccessible;
            if(child==null)continue;
            string title=Name(child,0);
            if(!title.Contains("Quick Access") && !title.Contains("快速访问"))continue;
            int size=child.accChildCount;
            run=pre=post=0;
            for(int k=1;k<=size;k++)
            {
                string name=Name(child,k);
                if(name.StartsWith("前处理模式"))pre=k;
                if(name.StartsWith("后处理模式"))post=k;
                if(name.StartsWith("运行分析"))run=k;
            }
            if(pre==0||post==0||run==0){stats.Mode="模式按钮未识别";return false;}
            quick=child;
            ribbon=handle;
            return true;
        }
        stats.Mode="模式工具栏未识别";
        return false;
    }

    public void Poll(IntPtr handle,IntPtr main)
    {
        if(handle==IntPtr.Zero){candidate=null;stats.Mode="模式功能区未就绪";return;}
        if(!PanelReader.IsWindowEnabled(main)){Observe(null);return;}
        try
        {
            if((quick==null || ribbon!=handle) && !Bind(handle))return;
            if(!Name(quick,run).StartsWith("运行分析") || !Name(quick,pre).StartsWith("前处理模式") ||
                !Name(quick,post).StartsWith("后处理模式")){Reset();return;}
            int a=Convert.ToInt32(quick.get_accState(pre));
            int b=Convert.ToInt32(quick.get_accState(post));
            int r=Convert.ToInt32(quick.get_accState(run));
            if(!PanelReader.IsWindowEnabled(main) || ((a&b)&1)!=0){Observe(null);return;}
            // STATE_SYSTEM_PRESSED/CHECKED. Some providers expose only
            // STATE_SYSTEM_UNAVAILABLE on Run Analysis.
            bool left=(a&24)!=0,right=(b&24)!=0;
            Observe(left!=right ? left : (r&1)==0);
        }
        catch(COMException){Reset();}
        catch(ArgumentException){Reset();}
        catch(InvalidCastException){Reset();}
    }

    private void Reset()
    {
        quick=null;
        candidate=null;
        stats.Mode="模式待核";
    }

    public void Observe(bool? canRun)
    {
        if(!canRun.HasValue){candidate=null;return;}
        if(candidate!=canRun){candidate=canRun;return;}
        bool changed=known.HasValue && known!=canRun;
        known=canRun;
        stats.Mode=canRun.Value?"前处理":"后处理";
        if(!changed)return;
        send(new NativeSignal("GEN NX 快速访问工具栏","mode",
            canRun.Value?"切换到前处理模式 · 解锁":"切换到后处理模式 · 锁定","处理模式"){
            Context="连续两次读取前后处理与运行分析按钮的状态。仅记录模式变化，结果清除和求解另行核对。"
        });
    }
}
