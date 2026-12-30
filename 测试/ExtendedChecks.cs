using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Collections.Generic;
using Json=System.Collections.Generic.Dictionary<string,object>;

internal static class ExtendedChecks
{
    private static int n;
    internal static void Check(bool pass,string note)
    {
        if(!pass)throw new Exception(note);
        Console.WriteLine("PASS "+(++n)+" "+note);
    }
    internal static Json Parse(string s){return MonitorWindow.ReadJsonObject(s.Replace('\'','"'));}
    internal static byte[] Mgt(string pressure,string ratio,string level,string value)
    {
        return Encoding.UTF8.GetBytes("*VERSION\n9.8\n*UNIT\nKN,M,KJ,C\n*DGN-STEEL\n"+
            "; [GB50017-17] : bSPECIAL, iCLASS, SafeLevel,EqGrade,BendingEnvelope,NetGrossAreaRatio ; line 2\n"+
            "CODE=GB50017-17,NO,NO,0\nNO,1,"+level+",2,1,"+ratio+"\n"+
            "*USE-STLD, L\n*PRESSURE\n11to12,PRES,PLATE,FACE,GZ,0,0,0,NO,"+pressure+",0,0,0,0,,0\n"+
            "*OTHER-EXT,case-a\n1,"+value+"\n*OTHER-EXT,case-b\n2,value\n*ENDDATA\n");
    }
    private static ModelScan Fixture(double force,string ratio,string level,string other)
    {
        var scan=new ModelScan{Key="instance",Name="demo",End=DateTime.Now,Full=true};
        var unit=Parse("{'1':{'FORCE':'KN','DIST':'M','HEAT':'KJ','TEMPER':'C'}}");
        var forces=new object[]{force,0,0,0,0};
        var item=new Json{{"ID",1},{"FORCES",forces},{"LCNAME","L"},{"GROUP_NAME",""},{"DIRECTION","GZ"},
            {"CMD","PRES"},{"FACE_EDGE_TYPE","FACE"},{"ELEM_TYPE","PLATE"}};
        var row=new Json{{"ITEMS",new object[]{item}}};
        var table=new Json{{"11",row},{"12",row}};
        scan.Tables["UNIT"]=new TableFrame(unit,scan.End);
        scan.Tables["PRES"]=new TableFrame(table,scan.End);
        scan.Tables["DSTL"]=new TableFrame(Parse("{'1':{'DGNCODE':'GB50017-17'}}"),scan.End);
        MgtSnapshot.Parse(Mgt(force.ToString("G6",System.Globalization.CultureInfo.InvariantCulture),ratio,level,other)).AddTo(scan);
        return scan;
    }
    private static void Coverage()
    {
        var a=Fixture(-4.06522518837,"0.95","1","before");
        var b=Fixture(-3.0,"0.85","2","after");
        var mgt=Mgt("-4.06523","0.95","1","before");
        var test=MgtCheck.Evaluate(mgt,a);
        Check(test.Checked.Any(x=>x.StartsWith("PRES")),"six significant digits and element ranges");
        foreach(string text in new[]{Encoding.UTF8.GetString(mgt).Replace("-4.06523","-4.06524"),
            Encoding.UTF8.GetString(mgt).Replace("GZ","GX"),Encoding.UTF8.GetString(mgt).Replace("STLD, L","STLD, D"),
            Encoding.UTF8.GetString(mgt).Replace("11to12","11")})
        {
            bool blocked=false;
            try{MgtCheck.Evaluate(Encoding.UTF8.GetBytes(text),a);}
            catch(InvalidOperationException){blocked=true;}
            Check(blocked,"block mismatching pressure input");
        }
        bool invalid=false;
        try{MgtSnapshot.Parse(Encoding.UTF8.GetBytes("*VERSION\n9.8\n*UNIT\nKN,M,KJ,C"));}
        catch(FormatException){invalid=true;}
        Check(invalid,"partial MGT cannot delete previously observed records");
        var first=WatchResult.Merge(null,a,1,new List<WriteIntent>(),new Dictionary<string,string>());
        var next=WatchResult.Merge(first.View,b,1,new List<WriteIntent>(),new Dictionary<string,string>());
        var changes=next.Notices.Where(c=>c.Delta!=null).Select(c=>c.Delta).ToList();
        var steel=changes.Single(x=>x.Table==CoveragePlan.Steel);
        Check(steel.Fields==2 && steel.Before.ContainsKey("MGT-STEEL/1/SafeLevel") &&
            steel.After.ContainsKey("MGT-STEEL/1/NetGrossAreaRatio"),"steel old and new option values");
        var raw=changes.Single(c=>c.Table==CoveragePlan.Raw);
        Check(raw.Keys.Contains("OTHER-EXT") && ModelData.Encode(raw.Before).Contains("before") &&
            ModelData.Encode(raw.After).Contains("after"),"unknown and repeated MGT sections preserved");
        var pres=changes.Single(x=>x.Table=="PRES");
        Check(pres.Fields==2 && pres.After.Keys.All(k=>k.Contains("L")&&k.EndsWith("FORCES[0]")),"pressure case and force updates");
        Check(steel.Summary(steel.Table).Contains("净毛比 0.95 → 0.85") && steel.Summary(steel.Table).Contains("结构安全等级原码 1 → 2")
            && pres.Summary("PRES").Contains("→ -3"),"verified design and load summaries");
        var review=new ReviewLedger(first.View,next.View,next.Notices);
        Check(review.Conflicts.Count==0&&review.Matched.Contains("PRES")&&review.Matched.Contains(CoveragePlan.Raw),"replay supplementary changes");
        string reason;
        var counter=new Dictionary<string,int>{{"压力荷载",2}};
        string json="{'PRES':{'8':{'ITEMS':[{'ID':1,'LCNAME':'A','DIRECTION':'GX','FORCES':[1,0,0,0,0]},{'ID':2,'LCNAME':'B','DIRECTION':'GZ','FORCES':[2,0,0,0,0]}]}}}";
        Check(ModelData.Table("PRES",Parse(json),counter,out reason)!=null,"two loads on one element counted separately");
        counter["压力荷载"]=1;
        Check(ModelData.Table("PRES",Parse(json),counter,out reason)==null,"reject incorrect subitem count");
        var probes=new HashSet<string>();
        ModelSnapshot prev=null;
        for(int i=0;i<55;i++)
        {
            var scan=new ModelScan{Full=true};
            probes.UnionWith(CoveragePlan.Plan(scan,prev,new Dictionary<string,int>(),ModelData.Names.Keys,false));
            prev=new ModelSnapshot{Rotation=scan.Rotation};
        }
        Check(CoveragePlan.Codes.All(probes.Contains),"rotating probes cover entire catalogue");
        var sweep=new ModelScan{Full=true,Sweep=true};
        Check(CoveragePlan.Plan(sweep,null,counter,ModelData.Names.Keys,false).Count()==CoveragePlan.Codes.Length,"deep scan includes every known key");
        Check(GenWindow.Topic("设计规范选项")!="" && GenWindow.Priority("压力荷载").Contains("PRES"),"dialog priority for design and pressure");
        Check(WriteIntent.Begin(new ApiCall{Method="PUT",Request="{}"},"/GEN/DB/SPLC").Table=="SPLC","extended writes route to immediate readback");
    }
    private static void Segments()
    {
        var frame=Fixture(-2,"0.95","1","old");
        var end=WatchResult.Merge(null,frame,3,new List<WriteIntent>(),new Dictionary<string,string>()).View;
        var t=DateTime.Now;
        var capture=new ReviewCapture{Initial=end,Prior=end,Final=end,Started=t,Finished=t.AddMinutes(1),
            Check=new MgtCheck(),Mgt=Mgt("-2","0.95","1","old"),Update=new WatchUpdate()};
        capture.Segments["#1 demo"]=new SegmentEvidence("a",@"D:\one\demo.mgbx");
        capture.Segments["#2 demo"]=new SegmentEvidence("b",@"D:\two\demo.mgbx");
        capture.Segments["#3 demo"]=new SegmentEvidence("c",@"d:\ONE\demo.mgbx");
        var items=Enumerable.Range(0,94).Select(i=>new ApiCall{Time=t.AddMilliseconds(i),Model=i<77?"#1 demo":"#3 demo",
            Binding=i<77?"a":"c",IsObservation=true,IsView=true,Method="查看",Purpose="STEP_"+i,Status="已观测"}).ToList();
        items.Add(new ApiCall{Model="#2 demo",Binding="b",Purpose="foreign_project",Method="GET"});
        items.Add(new ApiCall{Model="#1 demo",Binding="wrong",Purpose="foreign_instance",Method="GET"});
        items.Add(new ApiCall{Purpose="unbound_data",Method="GET"});
        var pkg=new ReviewPackage(capture,items);
        using(var zip=new ZipArchive(new MemoryStream(pkg.Zip()),ZipArchiveMode.Read))
        {
            Func<string,string> read=name=>{using(var file=new StreamReader(zip.GetEntry(name).Open()))return file.ReadToEnd();};
            string timeline=read("02_完整操作时间线.md"),prior=read("14_同工程历史分段.json");
            Check(timeline.Split(new[]{"STEP_"},StringSplitOptions.None).Length==95 &&
                prior.Split(new[]{"STEP_"},StringSplitOptions.None).Length==78,"94 linked events = 77 history + 17 current");
            Check(!timeline.Contains("foreign")&&!timeline.Contains("unbound_data")&&!prior.Contains("foreign"),"exclude other paths, unresolved identities and unbound data");
            Check(!read("05_人工查看记录.md").Contains("STEP_0") && read("05_人工查看记录.md").Contains("STEP_93"),"current segment remains isolated");
            Check(read("15_全量覆盖清单.json").Contains("OTHER-EXT")&&read("16_补充数据核对.md").Contains("净毛比"),"supplemental export files");
        }
    }
    [STAThread]public static int Main()
    {
        Console.OutputEncoding=new UTF8Encoding(false);
        try{Coverage();Segments();using(var app=new MonitorWindow())app.EditChecks();using(var app=new MonitorWindow())app.ReaderChecks();Console.WriteLine(n+" extended checks passed");return 0;}
        catch(Exception e){Console.WriteLine("FAIL "+e);return 1;}
    }
}

internal sealed partial class MonitorWindow
{
    internal void EditChecks()
    {
        var h=Handle;
        var tracker=new ModelEditTracker();
        var reducer=new EventReducer(new NativeMetrics(), c=>{
            c.Model="#1 demo";
            tracker.Observe(c,"");
            delivered.Enqueue(new WatchUpdate{Session=watch.Session,Notices=new List<ApiCall>{c}});
        });
        Action<string,string> emit=(kind,text)=>reducer.Accept(new NativeSignal("fixture",kind,text));
        var before=new ModelSnapshot{Key="same",Label="#1 demo"};
        before.Tables["MATL"]=new TableFrame(ExtendedChecks.Parse("{'1':{'NAME':'Q235','PARAM':[{'DB':'Q235'}]}}"),DateTime.Now);
        snapshot=before;
        for(int i=0;i<40;i++)emit("choice","B "+(20+i)+"x2");
        emit("command","取消");emit("command","确认");FlushNative();
        ExtendedChecks.Check(calls.RowCount==0 && allCalls.Count==42,"scroll, cancel and unrelated OK remain in the full history");
        emit("choice","Q355");emit("command","确认");FlushNative();
        var hint=SelectedCall;
        ExtendedChecks.Check(calls.RowCount==1 && hint.Path=="材料" && hint.Purpose.Contains("Q355") &&
            hint.Status=="待回读" && hint.EditTargets.Contains("MATL") && !hint.IsChange &&
            (bool)ReadItem(hint,false)["key"],"material submission visible on home before API recovery");
        long cursor=hint.Sequence;
        ApplyWatch(new WatchUpdate{Session=watch.Session,View=before,Status="HTTP 502"});
        SetFilter(3);
        ExtendedChecks.Check(calls.RowCount==0 && hint.Sequence==cursor,"sampling failure never turns a UI hint into a change");
        SetFilter(KeyFilter);
        var after=new ModelSnapshot{Key=before.Key,Label=before.Label};
        after.Tables["MATL"]=new TableFrame(ExtendedChecks.Parse("{'1':{'NAME':'Q355','PARAM':[{'DB':'Q355'}]}}"),DateTime.Now);
        after.Updated=DateTime.Now;
        var update=new WatchUpdate{Session=watch.Session,View=after,Status="fixture"};
        Attribution.Compare("MATL",before.Tables["MATL"],after.Tables["MATL"],null,before.Label,"KN / M",
            "采样中断",new List<WriteIntent>(),update.Notices,update.Audits);
        ApplyWatch(update);
        ExtendedChecks.Check(calls.RowCount==1 && SelectedCall.IsChange && SelectedCall.WatchIssue &&
            SelectedCall.Purpose.Contains("Q235 → Q355") && SelectedCall.Delta.Fields==2 &&
            hint.Sequence>cursor && !(bool)ReadItem(hint,false)["key"] && !hint.IsChange,
            "gap recovery replaces home hint with the verified pair, leaving attribution open");
        SetFilter(0);
        ExtendedChecks.Check(allCalls.Count==45 && calls.RowCount==45 && hint.Native.Text=="确认" && hint.Status=="已回读",
            "original choices, click and diff remain in all");
        SetFilter(KeyFilter);
        emit("choice","B 25x1.5");emit("choice","B 20x2");emit("command","确认");
        emit("dialog","设计规范选项");emit("command","确定");emit("hide","");
        emit("tab","压力荷载");emit("command","应用");emit("tab","梁单元内力");emit("command","确定");FlushNative();
        var edits=allCalls.Where(c=>c.EditTargets!=null && MatchesFilter(c)).ToList();
        ExtendedChecks.Check(edits.Count==3 && edits.Any(c=>c.EditTargets.Contains("SECT") && c.Purpose.Contains("20x2"))
            && edits.Any(c=>c.EditTargets.Contains("DSTL")) && edits.Any(c=>c.EditTargets.Contains("PRES")),
            "last confirmed section, design and pressure visible, result OK excluded");
        watch.Dispose();heartbeat.Stop();painting.Stop();
    }

    internal void ReaderChecks()
    {
        var h=Handle;
        listener.Prefixes.Add("http://127.0.0.1:29212/");
        listener.Start();OpenReadApi();
        if(readToken==null)throw new Exception("reader initialization");
        Task.Run((Func<Task>)Listen);
        try{
            var one=new ApiCall{Method="PUT",Path="/gen/db/PRES?token=private1",Purpose="edit",Request="private2",Response="private3",
                Model="#1 demo",StatusCode=200,Time=DateTime.Now.AddSeconds(-2)};
            AddCall(one);
            AddCall(new ApiCall{Method="查看",Path="选项切换",IsObservation=true,IsView=true,Model="#1 demo",Purpose="钢截面",Status="已选择"});
            using(var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}))
            {
                Func<string,string,bool,int,Json> read=(method,path,auth,code)=>{
                    using(var req=new HttpRequestMessage(new HttpMethod(method),"http://127.0.0.1:29212/viewer/v1/"+path))
                    {
                        if(auth)req.Headers.Add("X-Viewer-Token",readToken);
                        var task=client.SendAsync(req);
                        var start=DateTime.UtcNow;
                        while(!task.IsCompleted && (DateTime.UtcNow-start).TotalSeconds<9){Application.DoEvents();Thread.Sleep(3);}
                        if(!task.IsCompleted)throw new Exception("query stalled");
                        using(var reply=task.GetAwaiter().GetResult())
                        {
                            var body=reply.Content.ReadAsStringAsync().Result;
                            if(body.Contains("private")||body.Contains(readToken))throw new Exception("secrets returned");
                            ExtendedChecks.Check((int)reply.StatusCode==code,method+" "+path.Split('?')[0]+" "+code);
                            return ReadJsonObject(body);
                        }
                    }
                };
                read("GET","status",false,403);read("POST","events",true,405);
                read("DELETE","status",true,405);read("GET","events?limit=0",true,400);
                var page=read("GET","events?limit=1&detail=1",true,200);
                ExtendedChecks.Check((bool)page["more"]&&Convert.ToInt64(page["next"])==1,"cursor pagination");
                string sess=(string)page["session"];
                var next=read("GET","events?session="+sess+"&after=1",true,200);
                ExtendedChecks.Check(((object[])next["events"]).Length==1,"incremental page");
                var delta=new Changes();
                delta.Include("PRES","1",new Json{{"P",1},{"access_token","private4"}},new Json{{"P",2},{"access_token","private5"}});
                var update=new WatchUpdate{Session=watch.Session,Status="fixture"};
                update.Audits.Add(new AuditResult{Call=one,Delta=delta,HasChange=true,Verdict="回读相符"});
                ApplyWatch(update);
                var change=read("GET","changes?after=2&detail=1",true,200);
                ExtendedChecks.Check(((object[])change["events"]).Length==1 && ModelData.Encode(change).Contains("PRES/1/P"),"late audit updates cursor and includes changes");
                read("GET","events/"+one.EventId,true,200);read("GET","events/999999",true,404);
                read("GET","results",true,200);read("GET","coverage",true,200);
                read("GET","events?from=invalid",true,400);
                read("GET","tables/PRES",true,409);
                snapshot=new ModelSnapshot{Label="#1 demo",Revision=1};
                snapshot.Tables["PRES"]=new TableFrame(ExtendedChecks.Parse("{'8':{'Name':'sample','password':'private6'},'9':{'Weight':3}}"),DateTime.Now);
                var tab=read("GET","tables/PRES?id=8",true,200);
                ExtendedChecks.Check(((Json)tab["rows"]).Count==1&&((Json)tab["rows"]).ContainsKey("8"),"one cached row, no GEN call");
                read("GET","tables/PRES?segment=wrong",true,409);
                read("GET","tables/NODE",true,404);
                snapshot.Issues["PRES"]="stale";
                read("GET","tables/PRES",true,409);
                client.DefaultRequestHeaders.Add("Origin","http://example.invalid");
                read("GET","events",true,403);
                client.DefaultRequestHeaders.Remove("Origin");
                ExtendedChecks.Check(allCalls.Count==2,"reader does not create relay events");
                ClearCalls();read("GET","events?session="+sess,true,409);
            }
        }finally{closing=true;listener.Close();heartbeat.Stop();painting.Stop();watch.Dispose();}
    }
}
