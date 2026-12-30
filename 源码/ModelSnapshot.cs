using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Json = System.Collections.Generic.Dictionary<string, object>;

// Committed frames are immutable. A scoped read updates only the requested tables.
internal sealed partial class ModelSnapshot
{
    public readonly Dictionary<string, TableFrame> Tables = new Dictionary<string, TableFrame>();
    public readonly Dictionary<string, string> Issues = new Dictionary<string, string>();
    public string Key, Label, Units;
    public int Revision;
    public DateTime Updated, LastRound;

    public string Summary
    {
        get
        {
            int ok = Tables.Keys.Count(n => !Issues.ContainsKey(n));
            return Label + "   ·   " + Units + "   ·   " + ok + "/" + ReportKeys.Count() +
                " 表可用   ·   " + Updated.ToString("HH:mm:ss");
        }
    }

    public string Coverage()
    {
        var lines = new StringBuilder();
        lines.AppendLine(Summary);
        lines.AppendLine("最近整轮采样  " + (LastRound == default(DateTime) ? "尚未完成" : LastRound.ToString("yyyy-MM-dd HH:mm:ss")));
        foreach (string name in ReportKeys)
        {
            TableFrame frame;
            string issue;
            string info = Tables.TryGetValue(name, out frame)
                ? frame.At.ToString("HH:mm:ss") + "  " + frame.Rows.Count + " 个对象" : "无有效数据";
            if (Issues.TryGetValue(name, out issue)) info = issue + "（" + info + "）";
            lines.AppendLine(name + "  " + CoveragePlan.Title(name) + "    " + info);
        }
        if (Issues.ContainsKey("PROJECTSTATUS")) lines.AppendLine(Issues["PROJECTSTATUS"]);
        lines.AppendLine("MGT 数据段 "+Blocks.Count+" · 扩展探测 "+Probes.Count+" · 候选数据库键 "+CoveragePlan.Codes.Length);
        lines.AppendLine("探测不代表回读成功。覆盖明细见只读接口 coverage 或复核包 15。");
        return lines.ToString().TrimEnd();
    }

    public void AppendLog(StringBuilder log, string status, bool checkedExport = false)
    {
        log.AppendLine("## 最近观测的模型快照");
        log.AppendLine();
        log.AppendLine(status);
        log.AppendLine();
        log.AppendLine(checkedExport ? "只含当前分段有读数的表。各表时间不同，缺失或失效表不作为空表。" :
            "仅含当前分段已读取的表。各表时间不同，未做导出时一致性核对。缺失或失效表不作为空表。");
        log.AppendLine();
        log.AppendLine("~~~text").AppendLine(Coverage()).AppendLine("~~~");
        log.AppendLine();
        log.AppendLine("~~~json");
        var data = new Json();
        foreach (var entry in Tables)
            if (!Issues.ContainsKey(entry.Key)) data.Add(entry.Key, entry.Value.Rows);
        log.AppendLine(ModelData.Encode(data)).AppendLine("~~~").AppendLine();
    }
}

internal sealed class WatchResult
{
    public readonly ModelSnapshot View = new ModelSnapshot();
    public readonly List<ApiCall> Notices = new List<ApiCall>();
    public readonly List<AuditResult> Audits = new List<AuditResult>();
    public bool UnitsChanged;

    public static ApiCall Notice(string label, string text, string detail, bool warning)
    {
        return new ApiCall { Method = "监控", Path = label, Purpose = text, Status = warning ? "需留意" : "已记录",
            IsObservation = true, Model = label, WatchIssue = warning, Context = detail,
            Request = "", Response = detail };
    }

    public static WatchResult Merge(ModelSnapshot previous, ModelScan scan, int segment,
        List<WriteIntent> writes, Dictionary<string, string> gaps)
    {
        var result = new WatchResult();
        var view = result.View;
        bool switched = previous != null && scan.Key != previous.Key;
        if (switched) previous = null;
        if (previous != null)
        {
            var old = previous.Tables["UNIT"].Rows;
            var current = scan.Tables["UNIT"].Rows;
            result.UnitsChanged = !WriteIntent.Contains(old, current) || !WriteIntent.Contains(current, old);
            if (!result.UnitsChanged)
            {
                foreach (var pair in previous.Tables) view.Tables.Add(pair.Key, pair.Value);
                foreach (var pair in previous.Issues) view.Issues.Add(pair.Key, pair.Value);
                view.LastRound = previous.LastRound;
            }
        }
        view.Label = previous != null ? previous.Label : "#" + segment + " " + scan.Name;
        view.Key = scan.Key;
        view.Units = scan.Units;
        view.Updated = scan.End;
        if (scan.Full) view.LastRound = scan.End;
        view.Issues.Remove("PROJECTSTATUS");
        foreach (var pair in scan.Tables)
        {
            view.Tables[pair.Key] = pair.Value;
            view.Issues.Remove(pair.Key);
        }
        foreach (var pair in scan.Issues) view.Issues[pair.Key] = pair.Value;

        view.Rotation=scan.Rotation;
        foreach(var p in scan.Probes)view.Probes[p.Key]=p.Value;
        view.Blocks.AddRange(scan.Blocks);
        foreach(var p in scan.ProjectCounts)view.ProjectCounts[p.Key]=p.Value;
        TableFrame elems;
        view.Tables.TryGetValue("ELEM", out elems);
        foreach (var pair in scan.Tables)
        {
            string name = pair.Key, reason;
            TableFrame old = null;
            if (previous != null && (!result.UnitsChanged || name == "UNIT")) previous.Tables.TryGetValue(name, out old);
            gaps.TryGetValue(name, out reason);
            var related = writes.Where(w => w.Table == name).ToList();
            if (old == null && related.Count == 0)
            {
                if(previous!=null && !result.UnitsChanged && pair.Value.Rows.Count>0 &&
                    !ModelData.Names.ContainsKey(name) && CoveragePlan.IsDb(name))
                    result.Notices.Add(Notice(view.Label,"首次读到扩展表 "+name,
                        CoveragePlan.Title(name)+" 共 "+pair.Value.Rows.Count+" 个对象。此前没有有效快照，不能据此判定为新增。",true));
                continue;
            }
            Attribution.Compare(name, old, pair.Value, elems == null || view.Issues.ContainsKey("ELEM") ? null : elems.Rows,
                view.Label, name == "UNIT" && previous != null ? previous.Units + " → " + view.Units : view.Units,
                reason, related, result.Notices, result.Audits);
        }
        var changed=new HashSet<string>(result.Notices.Where(x=>x.Delta!=null).Select(x=>x.Delta.Table)
            .Concat(result.Audits.Where(x=>x.Delta!=null).Select(x=>x.Delta.Table)));
        foreach(var c in result.Notices.Where(x=>x.Delta!=null))
        {
            string t=c.Delta.Table;
            if(t==CoveragePlan.Raw || t==CoveragePlan.Counts || t==CoveragePlan.Steel)
            {
                c.Method=c.WatchIssue?"待定":"补充";
                if(!c.WatchIssue && t==CoveragePlan.Raw)
                    c.EvidenceOnly=c.Delta.Keys.All(section=>{
                        string key;
                        if(section=="DGN-STEEL")return changed.Contains(CoveragePlan.Steel);
                        if(section=="LOADCOMB")return changed.Any(n=>n.StartsWith("LCOM-"));
                        return CoveragePlan.Blocks.TryGetValue(section,out key)&&changed.Contains(key);
                    });
                if(!c.WatchIssue && t==CoveragePlan.Counts)
                    c.EvidenceOnly=c.Delta.Keys.All(count=>CoveragePlan.Hints.Any(h=>h.Value==count&&changed.Contains(h.Key)));
                c.Context= (t==CoveragePlan.Counts?"工程统计":"原生 MGT")+" · 快照证据，同一变化可能另有 API 记录。"+c.Context;
            }
        }
        if (previous == null || result.UnitsChanged)
        {
            string title = result.UnitsChanged ? "单位已切换，重建其他表基线" :
                switched ? "已切换模型，独立建档" : "已建立模型基线";
            result.Notices.Insert(0, Notice(view.Label, title, view.Coverage(), result.UnitsChanged));
        }
        else if (view.Issues.Count != previous.Issues.Count ||
            view.Issues.Any(i => !previous.Issues.ContainsKey(i.Key) || previous.Issues[i.Key] != i.Value))
        {
            result.Notices.Add(Notice(view.Label, "监控覆盖范围变化", view.Coverage(), view.Issues.Count != 0));
        }
        return result;
    }
}
