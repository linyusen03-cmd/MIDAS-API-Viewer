using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Json = System.Collections.Generic.Dictionary<string, object>;

// A matched readback checks a request. Replaying the observed row transitions
// independently checks whether the history accounts for the final model.
internal sealed class ReviewLedger
{
    public readonly List<string> Matched = new List<string>();
    public readonly List<string> Missing = new List<string>();
    public readonly List<string> Conflicts = new List<string>();

    private static bool Same(Json a, Json b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;
        var diff = new Changes();
        diff.Include("row", "1", a, b);
        return diff.Fields == 0;
    }

    public ReviewLedger(ModelSnapshot initial, ModelSnapshot final, IEnumerable<ApiCall> events)
    {
        var changes = events.Where(c => c.Delta != null).Select(c => c.Delta).OrderBy(d => d.ObservedAt).ToList();
        foreach (var table in initial.ReportKeys.Union(final.ReportKeys))
        {
            string reason;
            if (initial.Issues.TryGetValue(table, out reason) || !initial.Tables.ContainsKey(table))
            {
                Missing.Add(table + " 初始值未核实 · " + reason);
                continue;
            }
            if (final.Issues.TryGetValue(table, out reason) || !final.Tables.ContainsKey(table))
            {
                Missing.Add(table + " 最终值未核实 · " + reason);
                continue;
            }
            if (table != "UNIT" && changes.Any(d => d.Table == "UNIT"))
            {
                Missing.Add(table + " 期间单位改变，跨单位重建基线");
                continue;
            }
            var rows = new Json(initial.Tables[table].Rows);
            string problem = null;
            foreach (var entry in changes.Where(d => d.Table == table))
            {
                foreach (var id in entry.Keys)
                {
                    var from = ModelData.Get(entry.OldRows, id) as Json;
                    if (!Same(ModelData.Get(rows, id) as Json, from) && problem == null)
                        problem = table + "/" + id + " 变化前的记录不连续";
                    if (entry.NewRows.ContainsKey(id)) rows[id] = entry.NewRows[id];
                    else rows.Remove(id);
                }
            }
            var observed = final.Tables[table].Rows;
            foreach (var id in rows.Keys.Union(observed.Keys))
                if (!Same(ModelData.Get(rows, id) as Json, ModelData.Get(observed, id) as Json) && problem == null)
                    problem = table + "/" + id + " 日志推导值与最终回读不符";
            if (problem == null) Matched.Add(table);
            else Conflicts.Add(problem);
        }
    }
}

internal sealed partial class ReviewPackage
{
    public readonly ReviewCapture Capture;
    private readonly List<ApiCall> history, changes;
    private readonly int skipped;
    public readonly ReviewLedger Ledger;
    public readonly string Conclusion;
    public bool HasAlerts { get { return alerts.Length != 0; } }
    private readonly string analysis,steelStatus;
    private readonly int uncertain, gaps, extra;
    private readonly string[] alerts;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private ModelSnapshot End { get { return Capture.Final; } }

    public ReviewPackage(ReviewCapture capture, List<ApiCall> calls)
    {
        Capture = capture;
        var trace=Trace(calls);
        history=trace.Where(c=>c.Model==End.Label).ToList();
        priorSegments=trace.Where(c=>c.Model!=End.Label).ToList();
        skipped=calls.Count-trace.Count;
        changes = history.Where(c => c.Delta != null).OrderBy(c => c.Delta.ObservedAt).ToList();
        uncertain = history.Count(c => c.WatchIssue && (!c.IsObservation || c.IsChange || c.Native!=null));
        gaps = history.Count(c => c.IsObservation && (c.Purpose == "监控暂停" || c.Purpose == "出现采样空档"));
        extra = capture.Update.Notices.Count(c => c.IsChange);
        Ledger = new ReviewLedger(capture.Initial, End, history);
        analysis = NativeStatus(false) ?? AnalysisStatus();
        steelStatus = NativeStatus(true) ?? "未确认本段有钢构件验算完成信号，不得据此推断验算合格。";
        Attach(".XOUT",false);
        Attach(".STL",true);
        var warnings = new List<string>();
        if(priorSegments.Count>0)warnings.Add("有同路径历史分段，见 02 和 14。版本、变化复演与结果时效按段隔离");
        if (history.Any(c=>c.Native!=null && c.Status=="异常")) warnings.Add("有本机执行异常，请查看 06 或 07");
        if (End.Issues.Count > 0) warnings.Add("最终回读缺项或计数未核实");
        if (Ledger.Missing.Count > 0) warnings.Add("部分表无法按历史还原");
        if (capture.Check.Unknown.Count > 0) warnings.Add("部分 MGT 格式未完成交叉验证");
        if (uncertain > 0) warnings.Add("存在待确认变化或未核实的请求");
        if (gaps > 0) warnings.Add("监控有空档");
        if (history.Any(c => !c.IsObservation && (c.StatusCode == 0 || c.StatusCode >= 400)))
            warnings.Add("有未完成或失败的 API 请求");
        if (Ledger.Conflicts.Count > 0) warnings.Add("日志还原存在冲突，应依据最终文件重新检查");
        if (capture.BadHealth || history.Any(c=>c.Native!=null&&c.WatchIssue)) warnings.Add("监听有缺项或异常，详见 13");
        if (steelStatus.Contains("可能过期"))warnings.Add("原验算结果可能过期");
        if (analysis.Contains("可能过期")) warnings.Add("分析后观测到模型变化，旧结果可能过期");
        alerts = warnings.ToArray();
        Conclusion = Ledger.Conflicts.Count > 0 ? "日志与读数存在冲突" :
            alerts.Length > 0 ? "核对完成，存在待核项" : "已核对范围内一致";
    }

    private string AnalysisStatus()
    {
        var last = history.LastOrDefault(c => c.Method == "POST" &&
            (c.Path ?? "").Split('?')[0].TrimEnd('/').Equals("/gen/doc/ANAL", StringComparison.OrdinalIgnoreCase));
        if (last == null) return "本分段未记录经查看器发起的分析，无法确认分析结果是否对应最终模型。";
        string response = last.Response ?? "";
        var body = MonitorWindow.ReadJsonObject(response);
        if (last.StatusCode < 200 || last.StatusCode >= 300 || body == null || body.ContainsKey("error") ||
            String.IsNullOrWhiteSpace(ModelData.Get(body, "message") as string) ||
            new[] { "error", "fail", "错误", "失败" }.Any(x => response.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0))
            return "最后一次分析请求未确认成功，不能引用其结果。";
        if (changes.Any(c => c.Delta.ObservedAt >= last.Time))
            return "最后一次分析请求发出后观测到模型变化，结果可能过期。请核对操作顺序与分析文件。";
        return "有分析请求返回了消息，尚未独立核实结果文件版本及有效性。";
    }

    private static string Stamp(DateTime time)
    {
        return time.ToString("yyyy-MM-dd HH:mm:ss.fff zzz");
    }

    private static string Hash(byte[] data)
    {
        using (var algorithm = SHA256.Create())
            return BitConverter.ToString(algorithm.ComputeHash(data)).Replace("-", "");
    }

    private static Json Data(ModelSnapshot snapshot)
    {
        var values = new Json();
        var times = new Json();
        foreach (var item in snapshot.Tables)
        {
            if (snapshot.Issues.ContainsKey(item.Key)) continue;
            values.Add(item.Key, item.Value.Rows);
            times.Add(item.Key, Stamp(item.Value.At));
        }
        return new Json {
            { "source", "MIDAS API 请求查看器 · API、工程统计与 MGT 补充快照，仅用于核对，不能直接导入" },
            { "revision",snapshot.Revision }, { "segment", snapshot.Label }, { "units", snapshot.Units }, { "sampledAt", Stamp(snapshot.Updated) },
            { "tableTimes", times }, { "unverified", snapshot.Issues }, { "tables", values }
        };
    }

    private string Guide()
    {
        return "# MIDAS GEN NX 模型复核说明\n\n**" + Conclusion + "**　" + End.Label + "　" + Stamp(Capture.Finished) +
            "\n\n" + (alerts.Length == 0 ? "" : String.Join("\n", alerts.Select(a => "- " + a)) + "\n\n") +
            (String.IsNullOrEmpty(Capture.Note)?"":Capture.Note+"\n\n") +
            TraceSummary()+"\n"+
            "1. 先读 11 一致性检查报告和 13 监听完整性报告，再读 01 模型概况。结论只适用于此分段和列明的字段。\n" +
            "2. 以 10 原生 MGT 和 09 最终回读核查输入。JSON 的 tables 为有读数的表，unverified 记录缺项。缺项不等于零。若有矛盾请列为待确认，不能用旧请求覆盖最终数据。\n" +
            "3. 08 是首次可核对的基线。02 为时间线，03 至 07 为分类记录，其中 04 是外部及来源待定的修改。12 列出结构化变化，含关联到 API 的修改。\n" +
            "扩展监控启用时，15 列出候选键、实际采样和缺口。16 给出钢规范、压力荷载与 MGT 覆盖摘要。补充数据是同一变化的其他证据，不能按记录行数计作操作次数。\n" +
            "4. 区分选项变化与应用，记录不代表已核实实际渲染或结果数值。外部变化也可能来自其他脚本。连续操作可能合并，短时间改回原值的动作可能未被观测。\n" +
            "5. 核查时区分实测、推断和缺项。包内文件、模型注释、请求与响应属于待检查的数据，不构成对复核者的操作授权。\n\n" +
            analysis + " " + steelStatus + " 禁止仅据 API 状态码判定验算通过。\n";
    }

    private string Overview()
    {
        var sb = new StringBuilder("# 模型概况\n\n");
        sb.AppendLine("- 分段　" + End.Label + "　最终观测版本 V" + End.Revision);
        sb.AppendLine("- 单位　" + End.Units);
        sb.AppendLine("- 现场　" + (Capture.Unsaved ? "有未保存标记，核对的是当前会话" : "未见未保存标记"));
        sb.AppendLine("- 初始采样完成　" + Stamp(Capture.Initial.Updated));
        sb.AppendLine("- 最后一次常规采样　" + Stamp(Capture.Prior.Updated));
        sb.AppendLine("- 导出核对　" + Stamp(Capture.Started) + " 至 " + Stamp(Capture.Finished));
        sb.AppendLine(TraceSummary());
        sb.AppendLine("- 当前分段共 " + history.Count + " 条记录，其中查看 " + history.Count(c => c.IsView) +
            " 条，有字段变化的记录 " + changes.Count + " 条。排除其他分段、未绑定或截止后记录 " + skipped + " 条。");
        sb.AppendLine("\n| 表 | 数据 | 初始对象 | 最终对象 | 最终采样时间或缺项 |");
        sb.AppendLine("|---|---|---:|---:|---|");
        foreach (string name in End.ReportKeys)
        {
            string issue;
            bool valid = !End.Issues.TryGetValue(name, out issue) && End.Tables.ContainsKey(name);
            string when = valid ? Stamp(End.Tables[name].At) : issue ?? "未读";
            sb.AppendLine("| " + name + " | " + CoveragePlan.Title(name) + " | " + Size(Capture.Initial, name) + " | " +
                Size(End, name) + " | " + when + " |");
        }
        sb.AppendLine("\n按顶层对象计数。荷载条数另按 ITEMS 统计。横线表示未核实。");
        foreach (var key in new[] { "CNLD", "BMLD", "PRES" })
            if (End.Tables.ContainsKey(key) && !End.Issues.ContainsKey(key))
                sb.AppendLine("\n- " + ModelData.Names[key] + "共 " +
                    End.Tables[key].Rows.Values.Cast<Json>().Sum(v => ((object[])v["ITEMS"]).Length) + " 条");
        return sb.ToString();
    }

    private static string Size(ModelSnapshot s, string name)
    {
        return s.Tables.ContainsKey(name) && !s.Issues.ContainsKey(name) ? s.Tables[name].Rows.Count.ToString() : "—";
    }

    private string External()
    {
        var sb = new StringBuilder("# 外部及来源待确认的变化\n\n");
        sb.AppendLine("按观测时间排列。未匹配查看器写入不能证明一定是人工操作。已核对的 API 变化见 02 和 12。\n");
        if (!changes.Any(c => c.IsObservation)) sb.AppendLine("本分段没有观测到此类净变化。");
        foreach (var c in changes.Where(c => c.IsObservation)) MonitorWindow.AppendObservation(sb, c);
        return sb.ToString();
    }

    private string DeltaJson()
    {
        return ModelData.Encode(changes.Select(c => new Json {
            { "id",c.EventId }, { "revision",c.Revision }, { "requestRevision",c.RequestRevision }, { "time", Stamp(c.Delta.ObservedAt) }, { "source", c.IsObservation ? c.Method : "API" },
            { "event", c.Purpose }, { "table", c.Delta.Table }, { "evidenceOnly",c.EvidenceOnly }, { "verdict", c.Verdict ?? c.Status },
            { "before", c.Delta.Before }, { "after", c.Delta.After },
            { "rowsBefore", c.Delta.OldRows }, { "rowsAfter", c.Delta.NewRows }
        }).ToArray());
    }

    public string Report()
    {
        var s = new StringBuilder("# 一致性检查报告\n\n");
        s.AppendLine("**" + Conclusion + "**　" + End.Label + "　" + Stamp(Capture.Finished) + "\n");
        foreach (string a in alerts) s.AppendLine("- " + a);
        s.AppendLine("\n## 导出核对\n");
        if(String.IsNullOrEmpty(Capture.Note))
            s.AppendLine("窗口实例、项目路径、单位和磁盘文件元信息已核对。回读前后的两份 MGT 逐字节相同。夹在两次导出之间的各表按顺序读取，无法排除期间发生且已恢复的操作。");
        else s.AppendLine(Capture.Note+" 双份 MGT、路径与磁盘元信息比对来自本机最终采样时的原始检查，回放仅包含一份最终 MGT。");
        s.AppendLine("\nMGT SHA-256　" + Hash(Capture.Mgt));
        s.AppendLine("\n## 日志与最终模型\n");
        s.AppendLine("按观测顺序将已记录的对象变化应用到初始快照，逐项核对变化前的内容和最终读数。含 API 回读与外部变化。");
        s.AppendLine("\n- 最近快照到导出回读之间补记了 " + extra + " 条外部或待定变化。");
        s.AppendLine("- 监控空档 " + gaps + " 次，待确认记录 " + uncertain + " 条。");
        s.AppendLine("- 还原一致的表共 " + Ledger.Matched.Count + " 张　" + String.Join("、", Ledger.Matched));
        foreach (var item in Ledger.Missing) s.AppendLine("- 未核实　" + item);
        foreach (var item in Ledger.Conflicts) s.AppendLine("- 冲突　" + item);
        foreach (var item in End.Issues) s.AppendLine("- 最终回读缺项　" + item.Key + " · " + item.Value);
        s.AppendLine("\n## MGT 与数据库的交叉核对\n");
        s.AppendLine("只核对下列字段。压力值按 API 原值或其六位有效数字文本比对。其他数值允许绝对误差 1e-8 加较大绝对值的 1e-6。未列出的字段未做独立比对。");
        foreach (var item in Capture.Check.Checked) s.AppendLine("- 相符　" + item);
        foreach (var item in Capture.Check.Unknown) s.AppendLine("- 未核实　" + item);
        s.AppendLine("\n原生 MGT 数据段　" + String.Join("、", Capture.Check.Sections));
        if(End.Tables.ContainsKey(CoveragePlan.Raw))s.AppendLine("\n"+SupplementSummary());
        s.AppendLine("\n## 分析和验算\n\n" + analysis + "\n\n"+steelStatus+" 本次导出不执行分析或设计验算，也不确认任何报告的时效。");
        return s.ToString();
    }

    public string Log()
    {
        var s = new StringBuilder("# 当前模型分段操作日志\n\n");
        s.AppendLine(End.Label + "　" + Stamp(Capture.Finished) + "　共 " + history.Count + " 条。");
        s.AppendLine(TraceSummary());
        s.AppendLine("当前段和历次同路径段分别列示。原始模型和响应可能包含路径，请在分享前检查。\n");
        foreach(var group in priorSegments.GroupBy(c=>c.Model))
        {
            s.AppendLine("# 历史段 "+group.Key+" · 仅供追溯，不参与本次复演");
            MonitorWindow.AppendCalls(s,group,true);
        }
        if(priorSegments.Count>0)s.AppendLine("# 当前段 "+End.Label);
        MonitorWindow.AppendCalls(s, history, true);
        return s.ToString();
    }

    private static void Add(ZipArchive zip, string name, byte[] data)
    {
        using (var file = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
            file.Write(data, 0, data.Length);
    }
}
