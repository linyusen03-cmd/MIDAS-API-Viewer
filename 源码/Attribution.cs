using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Json = System.Collections.Generic.Dictionary<string, object>;

// Capture the actual relay call, including failures, until a fresh read is available.
internal sealed class WriteIntent
{
    public readonly ApiCall Call;
    public readonly string Table;
    public readonly Json Assign;
    public readonly bool Reset;
    public bool Accepted;
    public int Generation;

    private WriteIntent(ApiCall call, string path, bool parse)
    {
        Call = call;
        Reset = new[] { "OPEN", "NEW", "CLOSE", "SAVEAS" }.Any(n => path == "/GEN/DOC/" + n);
        if (!parse || !path.StartsWith("/GEN/DB/", StringComparison.Ordinal)) return;
        string[] parts = path.Substring(8).Split('/');
        if (!ModelData.Names.ContainsKey(parts[0])) return;
        Table = parts[0];
        if (call.Method == "DELETE")
        {
            string raw = parts.Length == 2 ? parts[1] : "";
            int id;
            if (Int32.TryParse(raw, out id))
                Assign = new Json { { id.ToString(CultureInfo.InvariantCulture), null } };
            return;
        }
        var values = ModelData.Get(MonitorWindow.ReadJsonObject(call.Request), "Assign") as Json;
        if (values != null && values.Count > 0 && values.Values.All(v => v is Json && ((Json)v).Count > 0))
            Assign = values;
    }

    public static WriteIntent Begin(ApiCall call, string path, bool parse = true)
    {
        if (call.Method == "GET" || call.Method == "HEAD" || call.Method == "OPTIONS" ||
            path == "/GEN/POST/TABLE" || path == "/GEN/DOC/EXPORTMXT" ||
            path.StartsWith("/GEN/VIEW/", StringComparison.Ordinal)) return null;
        return new WriteIntent(call, path, parse);
    }

    public void Finish(int status, string response)
    {
        Json obj = MonitorWindow.ReadJsonObject(response);
        string message = Convert.ToString(ModelData.Get(obj, "message"));
        Accepted = status >= 200 && status < 300 && (status == 204 || obj != null) &&
            (obj == null || !obj.ContainsKey("error")) &&
            !new[] { "error", "fail", "错误", "失败" }.Any(s => message.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    // Beam endpoints may come back as an eight-slot node list padded with zeros.
    public bool Matches(string id, object actual)
    {
        var expected = Assign[id] as Json;
        if (Table != "ELEM" || expected == null) return Contains(actual, Assign[id]);
        var nodes = ModelData.Get(expected, "NODE") as object[];
        var stored = ModelData.Get(actual as Json, "NODE") as object[];
        if (nodes == null || stored == null || nodes.Length >= stored.Length ||
            !stored.Skip(nodes.Length).All(x => ModelData.SameScalar(x, 0))) return Contains(actual, expected);
        var padded = new Json(expected);
        padded["NODE"] = nodes.Concat(stored.Skip(nodes.Length)).ToArray();
        return Contains(actual, padded);
    }

    // MIDAS fills in omitted properties. Only explicitly requested values are checked.
    public static bool Contains(object actual, object wanted)
    {
        if (wanted is Json)
        {
            var row = actual as Json;
            return row != null && ((Json)wanted).All(kv => row.ContainsKey(kv.Key) && Contains(row[kv.Key], kv.Value));
        }
        if (wanted is object[])
        {
            var a = actual as object[];
            var b = (object[])wanted;
            if (a == null) return false;
            if (b.Length > 0 && b.All(v => ModelData.Get(v as Json, "ID") != null))
                return b.All(v => a.Count(item => Contains(item, v)) == 1);
            return a.Length == b.Length && b.Select((v, i) => Contains(a[i], v)).All(ok => ok);
        }
        return ModelData.SameScalar(actual, wanted);
    }
}

internal sealed class AuditResult
{
    public ApiCall Call;
    public string Verdict;
    public string Detail;
    public bool Warning, HasChange;
    public int Revision;
    public Changes Delta;
}

// A change is linked to an API call only if the target, the result and all changed
// properties agree. A nearby timestamp by itself is never proof of authorship.
internal static class Attribution
{
    public static void Compare(string name, TableFrame oldFrame, TableFrame frame,
        Json elements, string model, string units, string gap, IList<WriteIntent> writes,
        List<ApiCall> notices, List<AuditResult> audits)
    {
        var candidates = new Dictionary<string, List<WriteIntent>>();
        var matched = new Dictionary<WriteIntent, Changes>();
        var problems = new Dictionary<WriteIntent, List<string>>();
        var readbacks = new Dictionary<WriteIntent, Json>();
        bool unknown = writes.Any(w => w.Assign == null);
        foreach (var w in writes)
        {
            matched[w] = new Changes();
            problems[w] = new List<string>();
            readbacks[w] = new Json();
            if (w.Assign == null)
            {
                problems[w].Add("无法从请求中确定唯一的对象和目标值");
                continue;
            }
            foreach (string id in w.Assign.Keys)
            {
                if (!candidates.ContainsKey(id)) candidates[id] = new List<WriteIntent>();
                candidates[id].Add(w);
            }
        }
        string period = model + " · " + units + " · " +
            (oldFrame == null ? "首次读取" : oldFrame.At.ToString("yyyy-MM-dd HH:mm:ss.fff")) +
            " → " + frame.At.ToString(oldFrame != null && oldFrame.At.Date == frame.At.Date ?
                "HH:mm:ss.fff" : "yyyy-MM-dd HH:mm:ss.fff");
        foreach (var entry in candidates)
        {
            string id = entry.Key;
            object actual = ModelData.Get(frame.Rows, id);
            foreach (WriteIntent w in entry.Value)
            {
                string reason = null;
                if (!w.Accepted) reason = "响应未确认成功";
                else if (entry.Value.Count != 1 || unknown) reason = "同一采样区间有多条可能相关的请求";
                else if (!w.Matches(id, actual))
                {
                    reason = "回读不符";
                    readbacks[w][id] = actual;
                }
                else if (oldFrame == null) reason = "目标值相符，缺少写入前基线";
                else if (gap != null) reason = "目标值相符，采样不连续";
                if (reason != null) problems[w].Add(id + " 号 · " + reason);
            }
        }

        var external = new Changes();
        var uncertain = new Changes();
        if (oldFrame != null)
        {
            foreach (string id in oldFrame.Rows.Keys.Union(frame.Rows.Keys))
            {
                var before = ModelData.Get(oldFrame.Rows, id) as Json;
                var after = ModelData.Get(frame.Rows, id) as Json;
                List<WriteIntent> same;
                if (!candidates.TryGetValue(id, out same))
                {
                    (gap != null || unknown ? uncertain : external).Include(name, id, before, after);
                    continue;
                }
                var w = same[0];
                if (same.Count != 1 || unknown || gap != null || !w.Accepted || !w.Matches(id, after))
                {
                    uncertain.Include(name, id, before, after);
                    continue;
                }
                // Reject attributing a mixed edit to a relay write even when its
                // explicit target matches. For a newly created row allow DB defaults.
                if (before != null && after != null && !OnlySubmittedFields(before, after, w.Assign[id] as Json))
                {
                    problems[w].Add(id + " 号 · 同时有请求范围外的字段变化");
                    uncertain.Include(name, id, before, after);
                    continue;
                }
                matched[w].Include(name, id, before, after);
            }
        }

        foreach (var w in writes)
        {
            var change = matched[w];
            var issues = problems[w];
            bool bad = issues.Count != 0;
            string verdict = bad ? (issues.Any(p => p.EndsWith("回读不符")) ? "回读不符" : "待确认")
                : change.Keys.Count == 0 ? "值相符，无净变化" : "回读相符";
            string detail = period + Environment.NewLine + verdict;
            if (bad) detail += Environment.NewLine + String.Join(Environment.NewLine, issues);
            if (readbacks[w].Count != 0)
                detail += Environment.NewLine + "实际回读（null 表示不存在）" + Environment.NewLine +
                    MidasLineNotes.FormatJson(ModelData.Encode(readbacks[w]));
            if (change.Keys.Count != 0)
                detail += Environment.NewLine + change.Summary(name) + change.Related(name, elements) +
                    Environment.NewLine + "变化前 " + ModelData.Encode(change.Before) +
                    Environment.NewLine + "变化后 " + ModelData.Encode(change.After);
            change.ObservedAt = frame.At;
            audits.Add(new AuditResult { Call = w.Call, Delta = change.Keys.Count == 0 ? null : change, Verdict = verdict, Detail = detail, Warning = bad, HasChange = change.Keys.Count != 0 });
        }

        foreach (var group in new[] { external, uncertain })
        {
            if (group.Keys.Count == 0) continue;
            group.ObservedAt = frame.At;
            bool ambiguous = group == uncertain;
            string reason = ambiguous ? (gap ?? "有可能相关的 API 操作，无法唯一归属") : "未匹配到转发写入";
            notices.Add(new ApiCall {
                Method = ambiguous ? "待定" : "外部", Path = name + " / " + String.Join("、", group.Keys.Take(6)) +
                    (group.Keys.Count > 6 ? " …" : ""),
                Purpose = group.Summary(name) + group.Related(name, elements),
                Context = period + " · " + reason, Model = model, Status = ambiguous ? "待确认" : "已观测",
                Request = ModelData.Encode(group.Before), Response = ModelData.Encode(group.After),
                IsObservation = true, IsChange = true, WatchIssue = ambiguous, Delta = group
            });
        }
    }

    private static bool OnlySubmittedFields(Json before, Json after, Json wanted)
    {
        if (wanted == null) return false;
        foreach (string field in before.Keys.Union(after.Keys))
        {
            object a = ModelData.Get(before, field), b = ModelData.Get(after, field);
            object intent = ModelData.Get(wanted, field);
            if (a is Json && b is Json && intent is Json)
            {
                if (!OnlySubmittedFields((Json)a, (Json)b, (Json)intent)) return false;
                continue;
            }
            if (before.ContainsKey(field) == after.ContainsKey(field) &&
                WriteIntent.Contains(a, b) && WriteIntent.Contains(b, a)) continue;
            if (!wanted.ContainsKey(field)) return false;
            if (a is object[] && b is object[] && intent is object[] &&
                !WriteIntent.Contains(intent, b))
            {
                if (field == "ITEMS")
                {
                    var oldItems = Changes.IndexItems((object[])a);
                    var newItems = Changes.IndexItems((object[])b);
                    var requested = Changes.IndexItems((object[])intent);
                    if (oldItems == null || newItems == null || requested == null ||
                        !OnlySubmittedFields(oldItems, newItems, requested)) return false;
                    continue;
                }
                if (field != "NODE") return false;
                var actualNodes = (object[])b;
                int supplied = ((object[])intent).Length;
                if (actualNodes.Skip(supplied).Any(n => !ModelData.SameScalar(n, 0))) return false;
            }
        }
        return true;
    }
}
