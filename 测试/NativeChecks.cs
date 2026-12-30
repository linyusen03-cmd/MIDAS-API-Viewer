using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Json = System.Collections.Generic.Dictionary<string, object>;

internal static class NativeChecks
{
    private static int n;
    private static void Assert(bool ok,string label)
    {
        if(!ok)throw new Exception(label);
        Console.WriteLine("PASS "+(++n)+" "+label);
    }
    private static Json Parse(string text){return MonitorWindow.ReadJsonObject(text.Replace('\'','"'));}
    static NativeSignal Signal(string channel,string kind,string value)
    {
        return new NativeSignal(channel,kind,value,"3056");
    }
    static void Queue()
    {
        var hold=new ManualResetEventSlim();
        var active=new ManualResetEventSlim();
        var metrics=new NativeMetrics();
        var queue=new SignalBus(mark=>{active.Set();hold.Wait();},metrics,4);
        queue.Push(Signal("Fixture","choice","first"));
        Assert(active.Wait(1800),"consumer separate thread");
        for(int i=0;i<10;i++)queue.Push(Signal("Fixture","choice",i.ToString()));
        Assert(metrics.Dropped==6 && queue.Pending==5,"bounded backlog and explicit loss counter");
        hold.Set();
        Assert(SpinWait.SpinUntil(()=>queue.Pending==0,2000)&&metrics.Processed==5,"drains retained items");
        queue.Dispose();
        var list=new List<long>();
        var q=new SignalBus(mark=>list.Add(mark.Id),new NativeMetrics(),2000);
        for(int i=0;i<1000;i++)q.Push(Signal("Fixture","choice","step "+i));
        Assert(SpinWait.SpinUntil(()=>q.Pending==0,2400)&&list.Count==1000&&list.Distinct().Count()==1000&&
            list.SequenceEqual(list.OrderBy(x=>x)),"1000 events FIFO, no duplicates");
        q.Dispose();
    }
    static void Native()
    {
        var rows=new List<ApiCall>();
        var stats=new NativeMetrics();
        var reducer=new EventReducer(stats,rows.Add);
        var feed=new MessageFeed(reducer.Accept);
        feed.Read("1536","设计结束- 钢构件设计");
        feed.Read("1536",null);
        feed.Read("1536","设计结束- 钢构件设计");
        Assert(rows.Count==0,"existing design log not treated as a new run");
        feed.Read("1536","");
        feed.Read("1536","ENTRY SOLUTION PHASE\nENTRY STATIC ANALYSIS\nMULTI-FRONTAL SOLUTION HAS BEEN COMPLETED.");
        Assert(rows.Count==2 && rows.Last().Native.Kind=="analysis-done","one solve despite two start messages");
        feed.Read("1024","上次的旧消息");
        feed.Read("1024","正在读取梁单元分析结果 - 静力分析");
        Assert(rows.Count==2,"background reads do not count as manual views");
        feed.Read("1536","设计结束- 钢构件设计..: 0.20 [sec]\n按照钢结构设计标准验算的结果写成表格形式结束\n设计结束- 钢构件设计..: 0.08 [sec]");
        Assert(rows.Count(r=>r.Native.Kind=="design-done")==1 && rows.Count(r=>r.Native.Kind=="design-table")==1,"table generation not a second design");
        feed.Read("1536","ERROR: invalid model");
        Assert(rows.Last().WatchIssue&&rows.Last().Status=="异常","failure is not success");
        feed.Read("1536","分析已取消");
        Assert(rows.Last().WatchIssue&&rows.Last().Response.Contains("取消"),"cancellation recognised");
        var calls=new InvocationMerger(stats,reducer.Accept);
        for(int i=0;i<100;i++)
        {
            reducer.Accept(new NativeSignal("UIA","choice","sLCB"+i));
            foreach(var source in i%2==0?new[]{"WinEvent","UIA"}:new[]{"UIA","WinEvent"})
                calls.Receive(new NativeSignal(source,"apply","应用","3056"){Panel=new PanelState{Name="梁单元内力",Case="sLCB"+i,Component="My"}});
        }
        Assert(rows.Count(r=>r.Native.Kind=="choice")==100 && rows.Count(r=>r.Native.Kind=="apply")==100 && stats.Duplicates>=100,"rapid selection / dual notifications paired per call");
        var vals=rows.Where(r=>r.Native.Kind=="apply").Select(r=>r.Native.Panel.Case);
        Assert(vals.SequenceEqual(Enumerable.Range(0,100).Select(i=>"sLCB"+i)),"100 distinct captured values");
        calls.Receive(new NativeSignal("WinEvent","apply","应用","3056"));
        Assert(rows.Last().WatchIssue,"unreadable application remains uncertain");
        var paired=new List<NativeSignal>();
        var mux=new InvocationMerger(stats,paired.Add);
        for(int i=0;i<100;i++)
        {
            if(i%2==0)mux.Receive(Signal("UIA","apply","应用"));
            mux.Receive(Signal("WinEvent","apply","应用"));
            mux.Receive(Signal("UIA","apply","应用"));
            if(i%2==1)mux.Receive(Signal("UIA","apply","应用"));
        }
        Assert(paired.Count==100 && mux.Pending==0,"300 notifications, 100 primary invocations");
        mux.Receive(new NativeSignal("UIA","apply","应用","other"));
        mux.Receive(new NativeSignal("UIA","apply","应用","other"));
        Thread.Sleep(190);mux.Flush();
        Assert(paired.Count==102 && mux.Pending==0,"preserve consecutive UIA-only invocations");
        Assert(MonitorText.Safe("MAPI-Key: test")==""&&MonitorText.Safe(@"C:\Users\private\data")=="","exclude arbitrary entry fields and tokens");
    }
    static void Redraw()
    {
        const string solve="ENTRY SOLUTION PHASE\r\nENTRY LOAD_BLOCK\r\nTOTAL NUMBER OF VALID DOFS IN MODEL : 192\r\nENTRY STATIC ANALYSIS\r\nMULTI-FRONTAL SOLUTION HAS BEEN COMPLETED.";
        var rows=new List<ApiCall>();
        var stats=new NativeMetrics();
        var reducer=new EventReducer(stats,rows.Add);
        var feed=new MessageFeed(reducer.Accept);
        feed.Read("1536","");
        reducer.Accept(Signal("WinEvent","analysis-start","progress"));
        foreach(int n in new[]{1,25,51})
            feed.Read("1536",solve+"\r\nDISPLACEMENT/FORCE/STRESS OUTPUT.\r\nELEM. : "+n+" OF 51");
        Assert(rows.Count(x=>x.Native.Kind=="analysis-done")==1 && rows.All(x=>x.Path!="A2"),"GEN changing progress tail must not start A2 or A3");
        feed.Read("1536","");
        reducer.Accept(Signal("WinEvent","analysis-start","progress"));
        feed.Read("1536",solve);
        Assert(rows.Count(x=>x.Native.Kind=="analysis-done")==2 && rows.Last().Path=="A2","second progress window and fresh solve are preserved");

        rows.Clear();
        var buttons=new InvocationMerger(stats,reducer.Accept);
        buttons.Receive(new NativeSignal("WinEvent","command","组合(all)","4314"){Window=(IntPtr)52});
        buttons.Receive(new NativeSignal("UIA","command","组合(all)","4314"){Window=(IntPtr)52});
        Thread.Sleep(377);
        buttons.Receive(new NativeSignal("UIA","command","组合(all)","4314"){Window=(IntPtr)52});
        buttons.Receive(new NativeSignal("WinEvent","command","组合(all)","4314"){Window=(IntPtr)52});
        Assert(rows.Count==2 && buttons.Pending==0,"multiple UIA callbacks including a delayed one paired, second WinEvent retained");
        buttons.Receive(new NativeSignal("UIA","command","组合(all)","4314"){Window=(IntPtr)53});
        buttons.Receive(new NativeSignal("UIA","command","组合(all)","4314"){Window=(IntPtr)53});
        Thread.Sleep(190);buttons.Flush();
        Assert(rows.Count==4 && buttons.Pending==0,"independent UIA-only calls on another native button survive");
        rows.Clear();
        var panels=new List<NativeSignal>();
        var reader=new PanelReader(new GenWindow(),stats,panels.Add);
        reader.TrackPanel("梁单元内力",true);
        reader.TrackPanel("",true);
        reader.TrackPanel("",false);
        reader.TrackPanel("梁单元内力",true);
        Assert(panels.Count==1,"unavailable panel title does not imply another page switch");
        reader.TrackPanel("",false);reader.TrackPanel("",false);
        reader.TrackPanel("梁单元内力",true);
        Assert(panels.Count==2 && MonitorText.IsCommand("镜像"),"panel reopen and mirror command recognised");
        var mode=new GenMode(stats,reducer.Accept);
        foreach(bool? value in new bool?[]{false,false,null,false,true,false,false,true,true,true,null,true,true,false,false})
            mode.Observe(value);
        Assert(rows.Count==2 && rows[0].Purpose.Contains("解锁") && rows[1].Purpose.Contains("锁定"),"no mode event on attach, transient state or modal window");

        var paired=new List<NativeSignal>();
        var mux=new InvocationMerger(stats,paired.Add);
        Func<string,string,string,NativeSignal> hit=(source,selection,component)=>new NativeSignal(source,"apply","应用","3056"){
            Window=(IntPtr)123,Panel=new PanelState{Name="梁单元内力",Case="ST: 恒荷载",Selection=selection,Component=component,Options="数值"}};
        foreach(int lag in new[]{182,216})
        {
            mux.Receive(hit("WinEvent","单元 13to27","My"));
            mux.ObserveSelection(Signal("GEN","selection",""));
            Thread.Sleep(lag);
            mux.Receive(hit("UIA","","My"));
            mux.ObserveSelection(Signal("GEN","selection","单元 13to27"));
        }
        Assert(mux.Pending==0 && paired.Count==2 && paired.All(x=>x.Panel.Selection=="单元 13to27"),"182/216ms redraw preserves the selected beams once per invocation");
        mux.Receive(hit("WinEvent","","My"));
        mux.Receive(hit("WinEvent","","My"));
        mux.Receive(hit("UIA","","My"));
        mux.Receive(hit("UIA","","My"));
        mux.Receive(hit("UIA","","Fz"));
        Thread.Sleep(190);mux.Flush();
        Assert(paired.Count==5 && paired.Last().Panel.Component=="Fz","two real primaries and a new secondary-only component survive");
        Func<string,NativeSignal> design=source=>new NativeSignal(source,"apply","应用","3056"){
            Window=(IntPtr)201,Panel=new PanelState{Name="钢构件设计结果",Case="全部荷载组合",Component="组合(all)",Options="等值线"}};
        mux.Receive(design("WinEvent"));
        Thread.Sleep(180);
        mux.Receive(design("UIA"));
        mux.Receive(design("WinEvent"));
        mux.Receive(design("UIA"));
        Assert(paired.Count==7 && mux.Pending==0,"late design UIA with unchanged selection does not duplicate either of two clicks");
        var other=design("UIA");other.Panel.Options="等值线、数值";
        mux.Receive(other);Thread.Sleep(190);mux.Flush();
        Assert(paired.Count==8 && paired.Last()==other,"changed display options remain separate");
        mux.Receive(hit("WinEvent","单元 13to27","My"));
        mux.ObserveSelection(Signal("GEN","selection",""));
        var partial=hit("UIA","","");partial.Panel.Incomplete=true;partial.Panel.Options="";
        mux.Receive(partial);
        Assert(mux.Pending==0 && paired.Count==9 && paired.Last().Panel.Component=="My","incomplete UIA after deselection retains the complete primary");
        var distinct=hit("UIA","","Fz");distinct.Panel.Incomplete=true;
        mux.Receive(distinct);Thread.Sleep(190);mux.Flush();
        Assert(paired.Count==10 && paired.Last()==distinct,"incomplete secondary with contradicting component stays independent");
    }
    static void Data()
    {
        Assert(GenWindow.Matches(@"MIDAS GEN NX 2027 - [C:\Demo\case *] - [梁单元细部分析]",@"C:\Demo\case.mgbx") &&
            GenWindow.Matches(@"MIDAS GEN NX 2027 - [C:\Demo\case]",@"C:\Demo\case") &&
            !GenWindow.Matches(@"MIDAS GEN NX 2027 - [D:\Demo\case] - [视图]",@"C:\Demo\case"),"model caption variants and different directories");
        Assert(ModelData.ExpandList("1 4 11 14 21 24").Count()==6 &&
            ModelData.ExpandList("1to5by2 6 8to9").SequenceEqual(new[]{"1","3","5","6","8","9"}),"ranges, discrete supports and steps");
        var gr=Parse("{'1':{'NAME':'斜梁','E_LIST':[13,14,15]}}");
        var view=new ModelSnapshot();
        view.Tables["GRUP"]=new TableFrame(gr,DateTime.Now);
        Assert(ModelWatch.GroupText("单元 13to15",view).Contains("斜梁"),"view associated with structural group");
        var sorted=new Changes();
        sorted.Include("GRUP","1",(Json)gr["1"],Parse("{'E_LIST':[15,13,14],'NAME':'斜梁'}"));
        Assert(sorted.Fields==0,"group order does not change membership");
        var loads=new Changes();
        loads.Include("BMLD","34",Parse("{'ITEMS':[{'ID':1,'LCNAME':'风','P':[0.3,0.3]}]}"),
            Parse("{'ITEMS':[{'ID':1,'LCNAME':'恒','P':[-0.5,-0.5]},{'ID':2,'LCNAME':'风','P':[-0.3,-0.3]}]}"));
        Assert(!loads.After.Keys.Any(k=>k.EndsWith("/LCNAME")) &&
            loads.After.Keys.Any(k=>k.Contains("风/P[0]")) && loads.After.Keys.Any(k=>k.EndsWith("/恒")),"load renumbering not mistaken for renaming");
        var dup=new Changes();
        dup.Include("BMLD","2",Parse("{'ITEMS':[{'ID':1,'LCNAME':'G'},{'ID':2,'LCNAME':'G'}]}"),
            Parse("{'ITEMS':[{'ID':3,'LCNAME':'G'},{'ID':1,'LCNAME':'G'}]}"));
        Assert(dup.After.Keys.Any(k=>k.Contains("整组")),"ambiguous duplicate loads reported as group");
        var text=MonitorWindow.ShareText(@"{""DIR"": ""C:\\Users\\private\\a"", ""path"":""C:\\Users\\private\\b.mgt""}");
        Assert(!text.Contains("private") && Parse(text)!=null && text.Contains("b.mgt"), "shareable JSON has no local directory");
    }
    static void Files()
    {
        string temp=Path.Combine(Path.GetTempPath(),"watch-v2-"+Guid.NewGuid().ToString("N")+".xout");
        // The system temporary file is private to this test.
        using(var stop=new ManualResetEvent(false))
        {
            var metrics=new NativeMetrics();
            var hits=new System.Collections.Concurrent.ConcurrentQueue<NativeSignal>();
            using(var watcher=new ResultFiles(Path.ChangeExtension(temp,"mgbx"),metrics,hits.Enqueue))
            {
                var worker=Task.Run(()=>watcher.Run(stop));
                try{
                    Assert(SpinWait.SpinUntil(()=>metrics.Files=="就绪",3000),"file observer running");
                    File.WriteAllText(temp,"AAAA");
                    Assert(SpinWait.SpinUntil(()=>hits.Count==1,3500),"file creation stabilised");
                    File.WriteAllText(temp,"BBBB");
                    Assert(SpinWait.SpinUntil(()=>hits.Count==2,3500) &&
                        hits.First().File.Length==hits.Last().File.Length && hits.First().File.Hash!=hits.Last().File.Hash,
                        "same size new hash");
                    File.Delete(temp);
                    Assert(SpinWait.SpinUntil(()=>hits.Count==3,1500),"old result invalidated");
                    File.WriteAllText(temp,"partial");
                    Thread.Sleep(300);
                    File.Delete(temp);
                    File.WriteAllText(temp,"complete");
                    Assert(SpinWait.SpinUntil(()=>hits.Count>=4 && hits.Last().Kind=="file",3000) &&
                        hits.Count(s=>s.Kind=="lost")==1,"one invalidation until regenerated output is stable");
                }
                finally{
                    stop.Set();worker.Wait(1500);
                    if(File.Exists(temp))using(new FileStream(temp,FileMode.Open,FileAccess.Read,FileShare.None,1024,FileOptions.DeleteOnClose)){}
                }
            }
        }
    }
    private static void SessionBoundaries()
    {
        var target=new GenWindow{Instance="one",File=@"C:\test\case"};
        bool hidden=false, offline=false, empty=false;
        object gate=new object();
        var records=new List<ApiCall>();
        ModelSnapshot latest=null;
        int reads=0;
        var batch=new AutoResetEvent(false);
        Func<string,CancellationToken,Task<Json>> reader=(path,token)=>{
            if(offline)throw new InvalidOperationException("测试连接中断");
            if(path=="db/PJCF")
            {
                if(empty)return Task.FromResult(Parse("{'message':''}"));
                Interlocked.Increment(ref reads);
                return Task.FromResult(Parse(@"{'PJCF':{'1':{'DIR':'C:\\test','FILE_NAME':'case'}}}"));
            }
            if(path=="db/UNIT")return Task.FromResult(Parse("{'UNIT':{'1':{'DIST':'M','FORCE':'KN','TEMPER':'C','HEAT':'KJ'}}}"));
            if(path=="ope/PROJECTSTATUS")return Task.FromResult(Parse("{'PROJECTSTATUS':{'DATA':[['节点',0],['组',0]]}}"));
            return Task.FromResult(Parse("{'message':''}"));
        };
        using(var watch=new ModelWatch(reader,()=>{
            if(hidden)throw new InvalidOperationException("等待可核对路径的模型");
            return target;
        },u=>{
            lock(gate)
            {
                records.AddRange(u.Notices);latest=u.View;
                if(u.Status.StartsWith("监控中")||u.Status.Contains("暂挂")||u.Status.Contains("重试")||u.Status.Contains("暂缺路径"))batch.Set();
            }
        }))
        {
            Func<string,bool> any=s=>{lock(gate)return records.Any(c=>c.Purpose.Contains(s));};
            watch.Enable(true);
            Assert(batch.WaitOne(3500)&&latest!=null,"initial session");
            string original=latest.Label;
            hidden=true;
            Assert(batch.WaitOne(1800)&&latest!=null&&latest.Label==original,"transient child title suspends without resetting");
            Assert(SpinWait.SpinUntil(()=>any("出现采样空档"),8000) && !any("结束模型分段"),"long title loss flags a gap without discarding baseline");
            hidden=false;
            Assert(SpinWait.SpinUntil(()=>any("窗口身份恢复") && reads>=4,3000)&&!any("结束模型分段"),"title recovery with one segment");
            target=new GenWindow{Instance="one",File=@"C:\test\case",Dirty=true};
            Assert(SpinWait.SpinUntil(()=>any("出现未保存标记"),1800),"dirty hint");
            target=new GenWindow{Instance="one",File=@"C:\test\case",Dirty=false};
            Assert(SpinWait.SpinUntil(()=>any("标记消失"),1800)&&!any("结束模型分段"),"auto-save retained model");
            offline=true;watch.Sync();
            Assert(SpinWait.SpinUntil(()=>{lock(gate)return records.Count(x=>x.Purpose=="出现采样空档")>=2;},3000),"database offline");
            target=new GenWindow{Instance="one",File=@"C:\test\case",Dialog="编辑节点"};
            Assert(SpinWait.SpinUntil(()=>any("打开 · 编辑节点"),2000),"local view survives offline API");
            offline=false;empty=true;
            watch.Sync();
            Assert(SpinWait.SpinUntil(()=>any("等候路径确认"),3000)&&!any("结束模型分段"),"PJCF missing path remains unverified");
            empty=false;watch.Sync();
            Assert(SpinWait.SpinUntil(()=>any("已恢复读取"),3000),"recovered after identity confirmation");
            target=new GenWindow{Instance="two",File=@"C:\test\case"};
            Assert(SpinWait.SpinUntil(()=>any("结束模型分段")&&latest!=null&&latest.Label!=original,3500),"real instance change makes new segment");
        }
    }
    private static void Attachments()
    {
        string stem=Path.Combine(Path.GetTempPath(),"report-"+Guid.NewGuid().ToString("N"));
        var paths=new[]{stem+".XOUT",stem+".STL"};
        try
        {
            var time=DateTime.Now;
            var view=new ModelSnapshot{Key="example",Label="#1 sample",Updated=time};
            var capture=new ReviewCapture{Initial=view,Prior=view,Final=view,BoundFile=stem,Check=new MgtCheck(),
                Mgt=System.Text.Encoding.UTF8.GetBytes("*ENDDATA"),Update=new WatchUpdate(),Started=time};
            var list=new List<ApiCall>();
            var reducer=new EventReducer(new NativeMetrics(),c=>{c.Model=view.Label;list.Add(c);});
            reducer.Accept(Signal("synthetic","analysis-done","solver completed"));
            reducer.Accept(Signal("synthetic","design-done","design ended"));
            foreach(var file in paths)
            {
                File.WriteAllText(file,"sample "+Path.GetExtension(file));
                reducer.Accept(new NativeSignal("fixture","file",Path.GetExtension(file)){File=ResultFiles.Fingerprint(file)});
            }
            capture.Finished=DateTime.Now.AddSeconds(1);
            using(var zip=new System.IO.Compression.ZipArchive(new MemoryStream(new ReviewPackage(capture,list).Zip()),System.IO.Compression.ZipArchiveMode.Read))
                Assert(zip.Entries.Count==16 && zip.GetEntry("原生结果文件/分析输出.XOUT")!=null &&
                    zip.GetEntry("原生结果文件/钢结构验算报告.STL")!=null,"include matching stable outputs");
            File.WriteAllText(paths[0],"wrong .XOUT!");
            File.SetLastWriteTimeUtc(paths[0],list[2].Native.File.ModifiedUtc);
            using(var zip=new System.IO.Compression.ZipArchive(new MemoryStream(new ReviewPackage(capture,list).Zip()),System.IO.Compression.ZipArchiveMode.Read))
                Assert(zip.Entries.Count==15 && zip.GetEntry("原生结果文件/分析输出.XOUT")==null,"wrong hash with same timestamp and size rejected");
            list.Add(new ApiCall{Model=view.Label,Time=DateTime.Now,Method="监控",IsObservation=true,Purpose="监控暂停"});
            using(var zip=new System.IO.Compression.ZipArchive(new MemoryStream(new ReviewPackage(capture,list).Zip()),System.IO.Compression.ZipArchiveMode.Read))
                Assert(zip.Entries.Count==14,"no silent reuse across monitoring gap");
        }
        finally
        {
            foreach(string path in paths)if(File.Exists(path))
                using(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None,1024,FileOptions.DeleteOnClose)){}
        }
    }

    public static int Main()
    {
        Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        try{Queue();Native();Redraw();Data();Files();Attachments();SessionBoundaries();Console.WriteLine(n+" checks passed");return 0;}
        catch(Exception e){Console.WriteLine("FAIL "+e);return 1;}
    }
}
