using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Json = System.Collections.Generic.Dictionary<string, object>;

// In-memory GEN stub plus a private, empty temporary file for identity checks.
// No listener, connection, UI input or external credentials.
internal static class ReviewChecks
{
    private static int count;
    private static void Check(bool ok, string title)
    {
        if (!ok) throw new Exception(title);
        Console.WriteLine("PASS " + (++count) + " " + title);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidOperationException e)
        {
            if (!e.Message.Contains(reason)) throw new Exception("Expected " + reason + ", got " + e.Message);
            Check(true, "rejected " + reason);
            return;
        }
        throw new Exception("Expected rejection: " + reason);
    }

    private static string Read(ZipArchive zip, string name)
    {
        using (var r = new StreamReader(zip.GetEntry(name).Open(), Encoding.UTF8)) return r.ReadToEnd();
    }

    private static byte[] Mgt(int x)
    {
        return Encoding.UTF8.GetBytes("*VERSION\n9.8.0\n*UNIT\nKN, M, KJ, C\n*NODE\n  1, " + x + ", 0, 0\n*ENDDATA\n");
    }

    private static int Main()
    {
        try { Run(); return 0; }
        catch (Exception error) { Console.WriteLine(error.GetBaseException().Message); return 1; }
    }

    private static void CheckReleases()
    {
        var sample = new ModelScan();
        sample.Tables["UNIT"] = new TableFrame(MonitorWindow.ReadJsonObject(
            "{\"1\":{\"FORCE\":\"KN\",\"DIST\":\"M\",\"HEAT\":\"KJ\",\"TEMPER\":\"C\"}}"), DateTime.Now);
        sample.Tables["FRLS"] = new TableFrame(MonitorWindow.ReadJsonObject(
            "{\"10\":{\"ITEMS\":[{\"ID\":1,\"GROUP_NAME\":\"\",\"bVALUE\":false,\"FLAG_I\":\"0000110\"," +
            "\"VALUE_I\":[0,0,0,0,0,0,0],\"FLAG_J\":\"0000110\",\"VALUE_J\":[0,0,0,0,0,0,0]}]}}"), DateTime.Now);
        string text = "*VERSION\n9.8.0\n*UNIT\nKN,M,KJ,C\n*FRAME-RLS\n10, NO, 000011, 0,0,0,0,0,0\n000011, 0,0,0,0,0,0,\n*ENDDATA\n";
        var report = MgtCheck.Evaluate(Encoding.UTF8.GetBytes(text), sample);
        Check(report.Checked.Any(t => t.StartsWith("FRLS")) && report.Unknown.Any(t => t.Contains("第七项")),
            "FRLS six components checked, seventh not assumed");
        Reject(() => MgtCheck.Evaluate(Encoding.UTF8.GetBytes(text.Replace("NO, 000011", "NO, 000010")), sample), "FRLS/10/FLAG_I");
        Reject(() => MgtCheck.Evaluate(Encoding.UTF8.GetBytes(text.Replace("\n000011", "\n000000")), sample), "FRLS/10/FLAG_J");
        Reject(() => MgtCheck.Evaluate(Encoding.UTF8.GetBytes(text.Replace("\n000011, 0", "\n000011, 0.2")), sample), "FRLS/10/VALUE_J");
    }

    private static void Run()
    {
        CheckReleases();
        Console.OutputEncoding = Encoding.UTF8;
        var views = new ViewHistory();
        var site = new GenWindow { Selection = "" };
        Check(views.Observe(site, "#1").Count == 0, "quiet initial state");
        site.Selection = "单元 10 12 14";
        Check(views.Observe(site, "#1").Single().IsView && !views.Observe(site, "#1").Any(), "selection transition and debounce");
        site.Selection = null;
        Check(!views.Observe(site, "#1").Any(), "missing data is not a deselection");
        site.Selection = "";
        Check(views.Observe(site, "#1").Single().Purpose == "清空选择", "confirmed deselection");
        site.Dialog = GenWindow.Topic("材料和截面");
        var opened = views.Observe(site, "#1").Single();
        Check(!opened.IsChange && opened.Purpose.Contains("打开"), "dialog is not an edit");
        site.Dialog = "";
        Check(views.Observe(site, "#1").Single().Purpose.Contains("关闭"), "close dialog");
        Check(GenWindow.Topic("用户登录") == "", "unrelated title ignored");
        Check(GenWindow.ParseSelection(MonitorWindow.ReadJsonObject("{\"SELECT\":{\"NODE_LIST\":[2,1],\"ELEM_LIST\":[10]}}"))
            == "节点 1 2 · 单元 10", "selection API");
        Check(GenWindow.ParseSelection(new Json()) == null, "invalid selection reply");

        string file = Path.Combine(Path.GetTempPath(), "AI-review-fixture-" + Guid.NewGuid().ToString("N") + ".mgbx");
        using (new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.DeleteOnClose))
        using (var ready = new AutoResetEvent(false))
        {
            site.File = file;
            site.Instance = "fixture";
            int x = 0;
            var unit = new Json { { "FORCE", "KN" }, { "DIST", "M" }, { "HEAT", "KJ" }, { "TEMPER", "C" } };
            Func<string, CancellationToken, Task<Json>> get = (route, token) =>
            {
                Json value = new Json();
                if (route == "db/PJCF") value = new Json { { "DIR", Path.GetDirectoryName(file) },
                    { "FILE_NAME", Path.GetFileNameWithoutExtension(file) } };
                else if (route == "db/UNIT") value = unit;
                else if (route == "db/NODE") value = new Json { { "X", x }, { "Y", 0 }, { "Z", 0 } };
                else if (route == "ope/PROJECTSTATUS")
                    return Task.FromResult(MonitorWindow.ReadJsonObject("{\"PROJECTSTATUS\":{\"DATA\":[[\"节点\",1]]}}"));
                else return Task.FromResult(new Json { { "message", "" } });
                return Task.FromResult(new Json { { route.Substring(3), new Json { { "1", value } } } });
            };
            WatchUpdate first = null;
            using (var service = new ModelWatch(get, () => site, u =>
            {
                if (u.View != null && first == null) { first = u; ready.Set(); }
            }))
            {
                service.Enable(true);
                Check(ready.WaitOne(4000), "baseline ready");
                Func<CancellationToken,Task<byte[]>> export = ct => Task.FromResult(Mgt(x));
                Func<Func<CancellationToken,Task<byte[]>>,ReviewCapture> capture =
                    fn => service.CaptureAsync(fn, msg => {}, CancellationToken.None).GetAwaiter().GetResult();

                var analysis = new ApiCall { Method = "POST", Path = "/gen/doc/ANAL", StatusCode = 200,
                    Response = "{\"message\":\"command complete\"}", Model = first.View.Label };
                x = 1;
                var actual = capture(export);
                Check(actual.Update.Notices.Single(c => c.IsChange).Context.Contains("补记"), "final read catches an unobserved edit");
                var calls = new List<ApiCall>(first.Notices) { analysis,
                    new ApiCall { Model = "another file", Purpose = "PRIVATE OTHER MODEL" } };
                var incomplete = new ReviewPackage(actual, calls);
                Check(incomplete.Ledger.Conflicts.Any(c => c.Contains("NODE/1")), "missing transition found");
                calls.AddRange(actual.Update.Notices);
                var result = new ReviewPackage(actual, calls);
                Check(result.Ledger.Matched.Contains("NODE") && result.Ledger.Conflicts.Count == 0, "applied transition restores final value");
                Check(result.Report().Contains("可能过期"), "analysis freshness warning");
                analysis.Response = "{\"message\":\"Unknown Error\"}";
                Check(new ReviewPackage(actual, calls).Report().Contains("未确认成功"), "HTTP 200 with analysis error");
                using (var zip = new ZipArchive(new MemoryStream(result.Zip()), ZipArchiveMode.Read))
                {
                    Check(zip.Entries.Count == 14, "fourteen core files");
                    Check(!Read(zip, "02_完整操作时间线.md").Contains("PRIVATE OTHER MODEL"), "other segment excluded");
                    Check(Read(zip, "04_人工修改记录.md").Contains("NODE/1/X"), "external change is visible");
                    Check(Read(zip, "08_初始模型.json").Contains("\"X\":0") && Read(zip, "09_最终模型.json").Contains("\"X\":1"), "baseline and final JSON");
                    Check(Read(zip, "12_变化明细.json").Contains("rowsBefore"), "machine-readable rows");
                }
                var w = new ApiCall { Method = "PUT", Path = "/gen/db/NODE", Request = "{\"Assign\":{\"1\":{\"X\":2}}}" };
                var write = service.BeforeRequest(w, "/GEN/DB/NODE");
                var waiting = service.CaptureAsync(export, msg => {}, CancellationToken.None);
                Check(!waiting.IsCompleted, "waits for pending relay write");
                x = 2;
                service.AfterRequest(write, 200, "{}");
                var linked = waiting.GetAwaiter().GetResult();
                var audit = linked.Update.Audits.Single();
                Check(audit.HasChange && !linked.Update.Notices.Any(n => n.IsChange), "linked API not duplicated");
                w.Delta = audit.Delta; w.IsChange = true; w.Verdict = audit.Verdict; w.StatusCode = 200;
                calls.Add(w);
                Check(new ReviewPackage(linked, calls).Ledger.Matched.Contains("NODE"), "replay external then API change");
                int reads = 0;
                Reject(() => capture(ct => Task.FromResult(Mgt(++reads))), "两次 MGT");
                Reject(() => capture(ct => Task.FromResult(Mgt(5))), "NODE/1/X");
                Reject(() => capture(ct => Task.FromResult(Encoding.UTF8.GetBytes("*VERSION\n9"))), "MGT 缺失");
                Reject(() => capture(ct =>
                {
                    var other = service.BeforeRequest(Put(), "/GEN/DB/NODE");
                    service.AfterRequest(other, 200, "{}");
                    return Task.FromResult(Mgt(2));
                }), "核对期间");
                Check(capture(export).Final.Key == actual.Final.Key, "can recover after a blocked review");
                Reject(() => capture(ct =>
                {
                    site = new GenWindow { File = file, Instance = "different" };
                    return Task.FromResult(Mgt(x));
                }), "不一致");
            }
        }
        Console.WriteLine(count + " review checks passed");
    }

    private static ApiCall Put()
    {
        return new ApiCall { Method = "PUT", Path = "/gen/db/NODE", Request = "{\"Assign\":{\"1\":{\"X\":2}}}" };
    }
}
