using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Self-contained Windows event test. All controls are created in this test
// process, off screen, without activation. No input is injected into GEN NX.
internal sealed partial class MonitorWindow
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern IntPtr CreateWindowEx(int ex,string type,string text,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr id,IntPtr instance,IntPtr data);
    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint ev,IntPtr hwnd,int obj,int child);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr w);
    [DllImport("user32.dll",EntryPoint="SendMessageW",CharSet=CharSet.Unicode)]
    private static extern IntPtr LocalMessage(IntPtr own,uint msg,IntPtr value,string s);

    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr h,bool enabled);
    private static void Pump(int milliseconds)
    {
        var t=Stopwatch.StartNew();
        do {Application.DoEvents();Thread.Sleep(2);} while(t.ElapsedMilliseconds<milliseconds);
    }

    private static IntPtr ControlForTest(IntPtr own,string cl,string text,int id,int mode)
    {
        var c=CreateWindowEx(0,cl,text,0x50000000|(uint)mode,0,0,140,35,own,(IntPtr)id,IntPtr.Zero,IntPtr.Zero);
        if(c==IntPtr.Zero)throw new Exception("control error "+id);
        if(cl=="ComboBox")
        {
            LocalMessage(c,0x0143,IntPtr.Zero,text);LocalMessage(c,0x014e,IntPtr.Zero,null);
        }
        if(cl=="Button" && mode!=0)LocalMessage(c,0xf1,(IntPtr)1,null);
        return c;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr LoadLibrary(string path);

    // A separate message pump avoids self-instrumentation and keeps UIA
    // outside the instrumented process, just as in a GEN NX session.
    internal static int Source(string file)
    {
        var h=CreateWindowEx(0x08000080,"Static","TestHost - ["+file+"] - [Test]",0x90000000,-32000,-32000,310,250,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if(h==IntPtr.Zero)throw new Exception("No fixture");
        try
        {
            var apply=ControlForTest(h,"Button","应用",3056,0);
            ControlForTest(h,"ComboBox","梁单元内力",4133,3);
            ControlForTest(h,"ComboBox","CBS: sLCB3",3894,3);
            ControlForTest(h,"Button","My",3970,3);
            ControlForTest(h,"Button","绝对最大",3980,3);
            ControlForTest(h,"Button","数值",3912,3);
            // Checked but disabled, as in GEN's design results panel.
            var disabled=ControlForTest(h,"Button","挠度",6628,3);
            EnableWindow(disabled,false);
            LoadLibrary(Path.Combine(Environment.SystemDirectory,"Msftedit.dll"));
            ControlForTest(h,"RICHEDIT50W","",35622,0);
            ControlForTest(h,"RICHEDIT50W","13to27",35624,0);
            Console.WriteLine(h.ToInt64());
            var command=System.Threading.Tasks.Task.Factory.StartNew(()=>Console.ReadLine());
            int sent=0;
            var sw=Stopwatch.StartNew();
            using(var timer=new System.Windows.Forms.Timer{Interval=25})
            {
                timer.Tick+=(s,e)=>{
                    if(sw.Elapsed.TotalSeconds>25){Application.ExitThread();return;}
                    if(!command.IsCompleted)return;
                    if(command.Result=="end"||command.Result==null){Application.ExitThread();return;}
                    if(sent<100){NotifyWinEvent(0x8013,apply,-4,0);sent++;}
                    if(sent==100)
                    {
                        sent++;
                        Console.WriteLine("sent=100");
                        command=System.Threading.Tasks.Task.Factory.StartNew(()=>Console.ReadLine());
                    }
                };
                timer.Start();
                Application.Run();
            }
            return sent==101?0:2;
        }
        finally{DestroyWindow(h);}
    }

    private GenWindow fixture;
    private readonly System.Threading.Tasks.TaskCompletionSource<System.Collections.Generic.Dictionary<string,object>> delayed =
        new System.Threading.Tasks.TaskCompletionSource<System.Collections.Generic.Dictionary<string,object>>();
    internal MonitorWindow(bool test) : this()
    {
        watch.Dispose();
        watch=new ModelWatch((path,token)=>delayed.Task,()=>fixture,DispatchUpdate);
    }

    internal int Bench()
    {
        var handle=Handle;
        var host=new Panel{Size=ClientSize,Font=Font,BackColor=BackColor};
        host.Controls.AddRange(Controls.Cast<Control>().ToArray());host.CreateControl();
        string file=Path.GetFullPath(Path.Combine("work","v2","isolated"));
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var info=new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,"source \""+file+"\"") {
            UseShellExecute=false, RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true
        };
        var source=Process.Start(info);
        try
        {
            var h=(IntPtr)Int64.Parse(source.StandardOutput.ReadLine().Trim('\uFEFF'));
            var target=new GenWindow{Instance="fixture",Pid=source.Id,Handle=h,File=file,Native=true};
            var stats=watch.Metrics;
            fixture=target;
            {
                watch.Enable(true);
                // Do not race subscription startup on a busy desktop.
                var startup=Stopwatch.StartNew();
                while((stats.Win!="7/7" || stats.Uia!="4/4") && startup.ElapsedMilliseconds<6500)Pump(50);
                Pump(300);
                Console.WriteLine("HOOKS "+stats.Win+" "+stats.Uia);
                // 100 distinct invocations. Each is an actual out-of-context
                // WinEvent generated by the test process on its own button.
                var sw=Stopwatch.StartNew();
                source.StandardInput.WriteLine("begin");
                var response=source.StandardOutput.ReadLineAsync();
                while(!response.IsCompleted && sw.ElapsedMilliseconds<12000)
                {
                    if(sw.ElapsedMilliseconds>=1400 && !delayed.Task.IsCompleted)
                        delayed.SetException(new InvalidOperationException("模拟连接中断"));
                    Pump(3);
                }
                if(!response.IsCompleted||response.Result!="sent=100")throw new Exception("fixture timeout");
                Console.WriteLine("source 100 in "+sw.ElapsedMilliseconds+"ms");
                Pump(1300);
                var applied=allCalls.Where(c=>c.Native!=null&&c.Native.Kind=="apply").OrderBy(c=>c.Time).ToArray();
                Console.WriteLine("applied="+applied.Length+" WinTime="+applied.Count(c=>c.Native.SourceMs.HasValue)+" UI="+calls.RowCount);
                Console.WriteLine(watch.Details());
                var outage=allCalls.FirstOrDefault(c=>c.Purpose=="出现采样空档");
                if(outage==null)throw new Exception("Expected simulated outage");
                Console.WriteLine("waiting="+applied.Count(c=>c.Time<outage.Time)+" offline="+applied.Count(c=>c.Time>=outage.Time));
                if(!applied.Any(c=>c.Time<outage.Time)||!applied.Any(c=>c.Time>=outage.Time))return 4;
                if(applied.Length>0)Console.WriteLine("first "+applied[0].Purpose+" / "+applied[0].Native.Source);
                int ok=applied.Count(c=>c.Native.Panel!=null&&c.Native.Panel.Component=="My"&&c.Native.Panel.Case=="CBS: sLCB3");
                Console.WriteLine("matched panel "+ok+" unique "+applied.Select(c=>c.EventId).Distinct().Count());
                if(applied.Any(c=>c.Native.Panel.Options.Contains("挠度")||!c.Native.Panel.Options.Contains("数值")))return 5;
            if(ok!=100||applied.Length!=100||applied.Any(c=>c.Native.Panel.Selection!="单元 13to27")||stats.Dropped!=0||stats.Errors!=0||stats.Received!=stats.Processed)return 3;
            }
            return 0;
        }
        finally
        {
            if(!source.HasExited){ source.StandardInput.WriteLine("end");source.WaitForExit(1500); }
            source.Dispose();
            heartbeat.Stop();painting.Stop();
            host.Dispose();
            watch.Dispose();listener.Close();upstream.Dispose();selfProbe.Dispose();
        }
    }
}

internal static class WindowsChecks
{
    [STAThread] public static int Main(string[] args)
    {
        Console.OutputEncoding=new UTF8Encoding(false);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try { if(args.Length==2 && args[0]=="source")return MonitorWindow.Source(args[1]); using(var w=new MonitorWindow(true))return w.Bench(); }
        catch(Exception e){Console.WriteLine(e);return 1;}
    }
}
