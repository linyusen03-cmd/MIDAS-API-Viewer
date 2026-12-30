using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Json = System.Collections.Generic.Dictionary<string, object>;

// Build with /main:WatchChecks. Only in-memory replies are used. No MIDAS connection.
internal static class WatchChecks
{
    static int count;
    static void Verify(bool test, string name)
    {
        if (!test) throw new Exception(name);
        Console.WriteLine("OK " + (++count) + " " + name);
    }

    static Json Parse(string s)
    {
        return MonitorWindow.ReadJsonObject(s.Replace('\'', '"'));
    }

    static ModelScan Sample(int x, string key = "one", string unit = "M")
    {
        var scan = new ModelScan { Key = key, Name = "sample", End = DateTime.Now, Full = true };
        scan.Tables["UNIT"] = new TableFrame(Parse("{'1':{'FORCE':'KN','DIST':'" + unit + "'}}"), DateTime.Now);
        scan.Tables["NODE"] = new TableFrame(Parse("{'1':{'X':" + x + ",'Y':0,'Z':0},'10':{'X':0,'Y':0,'Z':3.6}}"), DateTime.Now);
        scan.Tables["ELEM"] = new TableFrame(Parse("{'1':{'TYPE':'BEAM','NODE':[1,10,0,0,0,0,0,0]}}"), DateTime.Now);
        return scan;
    }

    static WriteIntent Put(int x, int status = 200, string reply = "{}")
    {
        var call = new ApiCall { Method = "PUT", Request = ModelData.Encode(Parse("{'Assign':{'1':{'X':" + x + "}}}")) };
        var w = WriteIntent.Begin(call, "/GEN/DB/NODE");
        w.Finish(status, reply);
        return w;
    }

    static WatchResult Apply(ModelSnapshot first, ModelScan second, params WriteIntent[] writes)
    {
        return WatchResult.Merge(first, second, 2, writes.ToList(), new Dictionary<string, string>());
    }

    private static void Main()
    {
        var start = Apply(null, Sample(0));
        var old = start.View;
        Verify(start.Notices.Count == 1 && !start.Notices[0].IsChange, "baseline has no fake additions");
        Verify(Apply(old, Sample(0)).Notices.Count == 0, "unchanged frame is quiet");
        var manual = Sample(1);
        manual.Tables["NODE"].Rows["1"] = Parse("{'Z':3,'X':1,'Y':1}");
        var row = Apply(old, manual).Notices.Single();
        Verify(row.Method == "外部" && row.Purpose.Contains("关联单元 1") &&
            Parse(row.Request).Count == 3 && (int)Parse(row.Response)["NODE/1/Z"] == 3, "manual edit and related element");
        var batch = Sample(0);
        batch.Tables["NODE"].Rows.Remove("1");
        batch.Tables["NODE"].Rows["2"] = Parse("{'X':1,'Y':0,'Z':0}");
        row = Apply(old, batch).Notices.Single();
        Verify(Parse(row.Request).ContainsKey("NODE/1") && Parse(row.Response).ContainsKey("NODE/2"), "add and remove");
        var api = Apply(old, Sample(1), Put(1));
        Verify(!api.Notices.Any() && api.Audits.Single().Verdict == "回读相符", "relay linked once");
        Verify(Apply(old, Sample(0), Put(1)).Audits.Single().Verdict == "回读不符", "HTTP success without change");
        Verify(Apply(old, Sample(0), Put(0)).Audits.Single().Verdict.Contains("无净变化"), "idempotent write");
        Verify(Apply(old, manual, Put(1)).Notices.Single().Method == "待定", "same object mixed write");
        Verify(Apply(old, Sample(1), Put(1), Put(1)).Notices.Single().Method == "待定", "same object twice");
        Verify(Apply(old, Sample(1), Put(1, 502)).Notices.Single().Method == "待定", "failed relay");
        Verify(Apply(old, Sample(1), Put(1, 200, "{\"error\":\"unknown\"}")).Audits.Single().Warning, "HTTP 200 with error body");
        var del = WriteIntent.Begin(new ApiCall { Method = "DELETE" }, "/GEN/DB/NODE/1");
        del.Finish(204, "");
        var deleted = Apply(old, batch, del);
        Verify(!deleted.Audits.Single().Warning && deleted.Notices.Single().Path == "NODE / 2", "mixed objects, DELETE linked");
        Verify(!Apply(old, Sample(50, "other")).Notices.Any(n => n.IsChange), "separate files with same name");
        var converted = Apply(old, Sample(1000, "one", "MM"));
        Verify(converted.UnitsChanged && converted.Notices.Count(n => n.IsChange) == 1 &&
            converted.Notices.Single(n => n.IsChange).Path.StartsWith("UNIT"), "unit conversion boundary");
        var bad = Sample(1);
        bad.Tables.Remove("NODE");
        bad.Issues["NODE"] = "no data";
        var preserved = Apply(old, bad);
        Verify(!preserved.Notices.Any(n => n.IsChange) && preserved.View.Tables["NODE"] == old.Tables["NODE"], "retain last good frame on missing table");
        var blind = WatchResult.Merge(old, Sample(1), 2, new List<WriteIntent>(), new Dictionary<string,string>{{"NODE","gap"}});
        Verify(blind.Notices.Single().Method == "待定", "gap prevents attribution");
        var loads = new Changes();
        var first = Parse("{'ITEMS':[{'ID':1,'P':[1,2]},{'ID':2,'P':[5,0]}]}");
        loads.Include("BMLD", "2", first, Parse("{'ITEMS':[{'ID':2,'P':[5,0]},{'ID':1,'P':[1.0,2]}]}"));
        Verify(loads.Fields == 0, "reordered items and numeric representation");
        loads.Include("BMLD", "2", first, Parse("{'ITEMS':[{'ID':2,'P':[5,0]},{'ID':1,'P':[1,3]}]}"));
        Verify(loads.Fields == 1 && loads.After.ContainsKey("BMLD/2/ITEMS[ID]/1/P[1]"), "load vector field");
        Json empty = Parse("{'message':''}");
        string issue;
        var counts = new Dictionary<string,int>();
        Verify(ModelData.Table("NODE", empty, counts, out issue) == null, "empty message alone is not deletion");
        counts["节点"] = 0;
        Verify(ModelData.Table("NODE", empty, counts, out issue).Count == 0, "zero with independent count");
        counts["节点"] = 2;
        Verify(ModelData.Table("NODE", Parse("{'NODE':{}}"), counts, out issue) == null, "reject contradictory row count");
        Verify(WriteIntent.Begin(new ApiCall { Method = "POST" }, "/GEN/POST/TABLE") == null, "query is not a write");
        var mismatch = Apply(old, Sample(0), Put(7)).Audits.Single();
        Verify(mismatch.Detail.Contains("实际回读") && mismatch.Detail.Contains("\"X\": 0"), "unmet target includes readback");
        var beam = WriteIntent.Begin(new ApiCall { Method="POST", Request="{\"Assign\":{\"1\":{\"NODE\":[1,10]}}}" }, "/GEN/DB/ELEM");
        Verify(beam.Matches("1",old.Tables["ELEM"].Rows["1"]) &&
            !beam.Matches("1",Parse("{'NODE':[1,10,11,0]}")), "beam node padding, do not ignore extra nodes");
        var priorLoads = Sample(0);
        priorLoads.Tables["BMLD"] = new TableFrame(new Json { { "2", first } }, DateTime.Now);
        var nextLoads = Sample(0);
        nextLoads.Tables["BMLD"] = new TableFrame(new Json { { "2",
            Parse("{'ITEMS':[{'ID':2,'P':[5,0]},{'ID':1,'P':[1,3]}]}") } }, DateTime.Now);
        var patch = WriteIntent.Begin(new ApiCall { Method="PUT", Request=ModelData.Encode(
            Parse("{'Assign':{'2':{'ITEMS':[{'ID':1,'P':[1,3]}]}}}")) }, "/GEN/DB/BMLD");
        patch.Finish(200,"{}");
        var loadsView = Apply(null, priorLoads).View;
        Verify(Apply(loadsView, nextLoads, patch).Audits.Single().Verdict == "回读相符", "partial load edit by ID");
        nextLoads.Tables["BMLD"].Rows["2"] = Parse("{'ITEMS':[{'ID':2,'P':[8,0]},{'ID':1,'P':[1,3]}]}");
        Verify(Apply(loadsView, nextLoads, patch).Notices.Single().WatchIssue, "mixed edit on a different load at same element");
        CheckLoop();
        Console.WriteLine(count + " checks passed");
    }

    private static void CheckLoop()
    {
        // The same worker and notification path as the form, on a deterministic model.
        var window = new GenWindow { Instance = "pid1", File = @"C:\test\frame" };
        var changed = Sample(0);
        var committed = new AutoResetEvent(false);
        var suspended = new AutoResetEvent(false);
        var fail = new AutoResetEvent(false);
        var readStarted = new AutoResetEvent(false);
        var reply = new TaskCompletionSource<Json>();
        bool hold = false, disconnect = false;
        WatchUpdate received = null;
        Func<string, CancellationToken, Task<Json>> reader = (path, token) =>
        {
            if (path == "db/PJCF")
            {
                if (disconnect) throw new InvalidOperationException("未连接");
                return Task.FromResult(Parse(@"{'PJCF':{'1':{'FILE_NAME':'frame','DIR':'C:\\test'}}}"));
            }
            if (path == "db/NODE" && hold)
            {
                readStarted.Set();
                return reply.Task;
            }
            if (path == "ope/PROJECTSTATUS") return Task.FromResult(Parse("{'PROJECTSTATUS':{'DATA':[['节点',2],['单元',1]]}}"));
            string table = path.Substring(3);
            return Task.FromResult(changed.Tables.ContainsKey(table) ?
                new Json { { table, changed.Tables[table].Rows } } : Parse("{'message':''}"));
        };
        using (var service = new ModelWatch(reader, () => window, u => {
            if (u.Status.Contains("重试")) fail.Set();
            if (u.Status.Contains("暂缓")) suspended.Set();
            if (u.Status.StartsWith("监控中")) { received = u; committed.Set(); }
        }))
        {
            service.Enable(true);
            Verify(committed.WaitOne(5000) && received.Notices.Single().Method == "监控", "worker creates first frame");
            hold = true;
            service.Sync();
            Verify(readStarted.WaitOne(3000), "on-demand sync");
            var target = Put(2).Call;
            var intent = service.BeforeRequest(target, "/GEN/DB/NODE");
            changed = Sample(2);
            hold = false;
            reply.SetResult(Parse("{'NODE':{}}"));
            service.AfterRequest(intent, 200, "{}");
            Verify(committed.WaitOne(4000) && received.Notices.Count == 0 && received.Audits.Single().Verdict == "回读相符",
                "discard interrupted scan, read back write once");
            window = new GenWindow { Instance = "pid1", File = @"C:\test\frame", Busy = true, Dialog = "编辑节点" };
            Verify(suspended.WaitOne(3000), "suspend during modal edit");
            var lastRound=received.View.LastRound;
            service.Sync();
            changed = Sample(3);
            window = new GenWindow { Instance = "pid1", File = @"C:\test\frame", Dirty = true };
            Verify(committed.WaitOne(5000) && received.Notices.Single().Method == "外部" &&
                received.View.LastRound==lastRound, "edit dialog close takes priority over a queued full round");
            Verify(committed.WaitOne(3500) && received.View.LastRound>lastRound && received.Notices.Count==0,
                "full round resumes without a duplicate change");
            service.Enable(false);
            changed = Sample(4);
            service.Enable(true);
            Verify(committed.WaitOne(4000) && received.Notices.Single().Method == "待定", "pause and resume with a gap");
            disconnect = true;
            service.Sync();
            Verify(fail.WaitOne(4000), "offline notification");
            disconnect = false;
            changed = Sample(5);
            service.Sync();
            Verify(committed.WaitOne(4000) && received.Notices.Any(n => n.Method == "待定"), "reconnected comparison");
            service.Clear();
            Verify(committed.WaitOne(4000) && received.Notices.Count == 1 && !received.Notices[0].IsChange,
                "clear resets model baseline");
        }
    }
}
