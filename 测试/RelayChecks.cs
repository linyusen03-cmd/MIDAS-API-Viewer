using System;
using System.Linq;
using System.Text;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http;
using System.Windows.Forms;
using System.Collections.Generic;

// Test-only in-memory registry binding. The production binary does not contain this class.
internal static class Registry {
    public static object GetValue(string unused,string name, object def) {
        if(name=="Key") return "unit-local-test";
        if(name=="URI")return "http://127.0.0.1:29188";
        if(name=="PORT")return 29188;
        throw new Exception("Unexpected setting");
    }
}
internal sealed partial class MonitorWindow
{
    private static volatile string model="base";
    private static readonly string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fixture-"+Guid.NewGuid().ToString("N"));
    private const string original="{\"NODE\":{\"1\":{\"X\":0,\"Y\":0,\"Z\":0}}}";
    private static string ResponseFor(string stem){
        switch(stem){
            case "db_PJCF":return ModelData.Encode(new Dictionary<string,object>{
                {"PJCF",new Dictionary<string,object>{{"1",new {DIR=folder,FILE_NAME="frame"}}}}});
            case "db_UNIT":return "{\"UNIT\":{\"1\":{\"FORCE\":\"KN\",\"DIST\":\"M\",\"HEAT\":\"KJ\",\"TEMPER\":\"C\"}}}";
            case "db_NODE":return model=="base"?original:"{\"NODE\":{\"1\":{\"X\":1,\"Y\":1,\"Z\":3}}}";
            case "ope_PROJECTSTATUS":return "{\"PROJECTSTATUS\":{\"DATA\":[[\"节点\",1]]}}";
            default:return "{\"message\":\"\"}";
        }
    }
    private static int puts, mgtCalls;
    private static bool invalid;
    private static async Task FakeGen(HttpListener stub){
        while(stub.IsListening){
            var c=await stub.GetContextAsync();
            using(var r=c.Response)
            {
                string path=c.Request.Url.AbsolutePath;
                if(!path.StartsWith("/gen/")||c.Request.Headers["MAPI-Key"]!="unit-local-test")invalid=true;
                string stem=path.Substring(5).Replace('/','_');
                string response;
                if(c.Request.HttpMethod=="GET"){
                    if(!(path.StartsWith("/gen/db/")||path=="/gen/ope/PROJECTSTATUS"))invalid=true;
                    response=ResponseFor(stem);
                }else if(stem=="doc_EXPORTMXT" && c.Request.HttpMethod=="POST"){
                    string dest=(string)ReadJsonObject(new StreamReader(c.Request.InputStream).ReadToEnd())["Argument"];
                    if(!dest.StartsWith(Path.Combine(Path.GetTempPath(),"midas-review-")) || File.Exists(dest))throw new Exception("Not a test path");
                    if(Path.GetDirectoryName(Path.GetFullPath(dest))!=Path.GetTempPath().TrimEnd('\\') || Path.GetExtension(dest)!=".mgt")
                        throw new InvalidOperationException("file scope");
                    using(var file=new FileStream(dest, FileMode.CreateNew,FileAccess.Write))
                    using(var writer=new StreamWriter(file))
                        writer.Write("*VERSION\n9.8.0\n*UNIT\nKN,M,KJ,C\n*NODE\n1,"+(model=="base"?"0,0,0":"1,1,3")+"\n*ENDDATA\n");
                    response="{\"message\":\"OK\"}";
                    mgtCalls++;
                }else{
                    if(c.Request.HttpMethod!="PUT" || stem!="db_NODE")invalid=true;
                    string body=new StreamReader(c.Request.InputStream).ReadToEnd();
                    if(body.Contains("\"Z\":3"))model="manual";
                    response="{\"message\":\"OK\"}";
                    puts++;
                }
                byte[] b=Encoding.UTF8.GetBytes(response);
                r.ContentLength64=b.Length;r.ContentType="application/json";
                await r.OutputStream.WriteAsync(b,0,b.Length);
            }
        }
    }

    static void WaitFor(Func<bool> ok){
        var start=DateTime.Now;
        while(!ok() && (DateTime.Now-start).TotalSeconds<10){Application.DoEvents();Thread.Sleep(20);}
        if(!ok())throw new Exception("timeout");
        Application.DoEvents();
    }
    private static void Assert(bool pass,string name){if(!pass)throw new Exception(name);Console.WriteLine("PASS "+name);}
    void TestRelay(){
        var events=new List<ApiCall>();
        var reducer=new EventReducer(new NativeMetrics(),events.Add);
        reducer.Accept(new NativeSignal("UIA","choice","B 25x1.5"));
        reducer.Accept(new NativeSignal("UIA","choice","B 20x2"));
        reducer.Accept(new NativeSignal("WinEvent","command","确认"));
        reducer.Accept(new NativeSignal("WinEvent","apply","应用"){
            Panel=new PanelState{Name="梁单元内力",Case="ST: 恒荷载",Component="My"}});
        events.Add(new ApiCall {Method="外部",IsObservation=true,IsChange=true,Path="SECT / 2"});
        events.Add(new ApiCall {Method="GET",StatusCode=502});
        Assert(events.Where(MatchesFilter).Select(c=>c.Method).SequenceEqual(new[]{"查看","外部","GET"}) &&
            MatchesFilter(events[3]),"summary hides scrolling and generic confirmation, retains result, model edit and failure");
        Assert(BuildUpstreamUri("/gen/db/NODE","").AbsoluteUri=="http://127.0.0.1:29188/gen/db/NODE","isolated loopback binding");
        var handle=Handle;
        using(var upstreamTest=new HttpListener())
        using(var client=new HttpClient(new HttpClientHandler{UseProxy=false}))
        {
            upstreamTest.Prefixes.Add("http://127.0.0.1:29188/");upstreamTest.Start();
            listener.Prefixes.Add("http://127.0.0.1:29189/");listener.Start();
            var fake=Task.Run(()=>FakeGen(upstreamTest));
            var relay=Task.Run((Func<Task>)Listen);
            Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"frame.mgbx"),"Fixture");
            var fakeWindow=new GenWindow { File=Path.Combine(folder,"frame"), Instance="local fixture" };
            watch.Dispose();var localWatch=new ModelWatch(ReadForWatch,()=>fakeWindow,DispatchUpdate);
            typeof(MonitorWindow).GetField("watch",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).SetValue(this,localWatch);
            ToggleMonitoring();WaitFor(()=>snapshot!=null);
            Assert(allCalls.Count==1 && allCalls[0].Method=="监控","single baseline, no GET noise");
            const string url="http://127.0.0.1:29189/gen/db/NODE";
            var rejected=client.GetAsync(url).Result;
            Assert((int)rejected.StatusCode==403,"required monitor header");
            client.DefaultRequestHeaders.Add("X-MIDAS-Monitor","1");
            var get=client.GetAsync(url).Result;
            WaitFor(()=>allCalls.Count==2 && allCalls[0].StatusCode==200);
            Assert(get.Content.ReadAsStringAsync().Result==original,"GET response preserved");
            Assert(activeFilter==KeyFilter && calls.RowCount==1 && !calls.Columns["elapsed"].Visible,
                "default summary hides ordinary GET while the full log retains it");
            SetFilter(0);
            Assert(calls.RowCount==2 && calls.Columns["elapsed"].Visible,"all restores GET and timing");
            SetFilter(3);
            var put=client.PutAsync(url,new StringContent("{\"Assign\":{\"1\":{\"X\":1,\"Y\":1,\"Z\":3}}}",Encoding.UTF8,"application/json")).Result;
            WaitFor(()=>allCalls.Count==3 && allCalls[0].Verification!=null);
            Assert(put.IsSuccessStatusCode && allCalls[0].Verdict=="回读相符" && calls.RowCount==1 && allCalls[0].IsChange && allCalls[0].Verification.Contains("NODE/1/Z"),"PUT, linked diff with no duplicate, filter refresh");
            SetFilter(1);
            var put2=client.PutAsync(url,new StringContent("{\"Assign\":{\"1\":{\"X\":9}}}",Encoding.UTF8,"application/json")).Result;
            WaitFor(()=>allCalls.Count==4 && allCalls[0].Verification!=null);
            Assert(put2.IsSuccessStatusCode && allCalls[0].Verdict=="回读不符" && calls.RowCount==1 && allCalls[0].Verification.Contains("实际回读"),"ignored PUT detected and error filter refreshed");
            model="base";watch.Sync();SetFilter(0);
            WaitFor(()=>allCalls.Count>=5);
            Assert(allCalls[0].Method=="外部" && allCalls[0].Response.Contains("NODE/1/Z") && requestBody.Text.Contains("NODE/1/Y") && responseBody.Text.Contains("NODE/1/Y"), "independent edit and both panes populated");
            WriteSessionLog(Path.Combine(folder,"simulated3.md"));
            string log=File.ReadAllText(Path.Combine(folder,"simulated3.md"));
            Assert(!log.Contains("unit-local-test") && log.Contains("实际回读") && log.Contains("变化前"),"clean local log with mismatch and external change");
            Assert(puts==2 && !invalid, "only the 2 test client writes, sampler GET only");
            model="manual";
            var zip=ExportChecked(Path.Combine(folder,"mixed.zip"),true,CancellationToken.None,s=>{});
            WaitFor(()=>zip.IsCompleted);
            var package=zip.GetAwaiter().GetResult();
            Assert(package.Ledger.Conflicts.Count==0 && package.Ledger.Matched.Count==2,"replay all observed transitions");
            Assert(package.Report().Contains("补记了 1 条") && package.Log().Contains("导出前回读补记"),"ZIP captures last external edit");
            Assert(allCalls.Count==6 && allCalls[0].IsChange && allCalls[0].Response.Contains("NODE/1/Z"),"UI receives appended change");
            model="base";
            var plain=ExportChecked(Path.Combine(folder,"regular.md"),false,CancellationToken.None,s=>{});
            WaitFor(()=>plain.IsCompleted);
            var checkedPlain=plain.GetAwaiter().GetResult();
            string content=File.ReadAllText(Path.Combine(folder,"regular.md"));
            Assert(checkedPlain.Ledger.Conflicts.Count==0 && content.Contains("补记了 1 条") && content.Contains("一致性检查报告") &&
                content.Contains("NODE/1/Z") && !content.Contains("未做导出时一致性核对"),"plain log re-reads and catches last change");
            Assert(mgtCalls==4 && puts==2 && !invalid, "two MGTs per export, no JSON or model writes");
            ToggleMonitoring();closing=true;watch.Dispose();listener.Close();upstream.Dispose();selfProbe.Dispose();upstreamTest.Close();
        }
    }
    internal static void CheckHttp() {using(var f=new MonitorWindow()) f.TestRelay();}
}
internal class RelayChecks {
    [STAThread] static int Main(){
        Console.OutputEncoding=new UTF8Encoding(false);Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        try {MonitorWindow.CheckHttp();return 0;}catch(Exception e){Console.WriteLine(e);return 2;}
    }
}
