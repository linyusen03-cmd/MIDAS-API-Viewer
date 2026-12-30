using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

// These are the tables understood by the monitor, not an inventory of all GEN data.
internal static class ModelData
{
    public static readonly Dictionary<string, string> Names = new Dictionary<string, string>
    {
        { "UNIT", "单位" }, { "NODE", "节点" }, { "ELEM", "单元" },
        { "MATL", "材料" }, { "SECT", "截面" }, { "CONS", "一般支承" },
        { "FRLS", "梁端释放" }, { "ELNK", "弹性连接" }, { "NSPR", "节点弹性支承" },
        { "STLD", "静力工况" }, { "BODF", "自重" }, { "BMLD", "梁荷载" },
        { "CNLD", "节点荷载" }, { "LCOM-GEN", "一般组合" }, { "LCOM-STEEL", "钢设计组合" },
        { "DSTL", "钢设计规范" }, { "LENG", "无支撑长度" }, { "MEMB", "构件定义" },
        { "STYP", "结构设置" }, { "ACTL", "分析控制" }
    };

    // Only counters whose meaning matches the table are used. A silent response
    // for an unmapped table cannot establish that the last row was deleted.
    private static readonly Dictionary<string, string> Counters = new Dictionary<string, string>
    {
        { "NODE", "节点" }, { "ELEM", "单元" }, { "MATL", "材料" }, { "SECT", "截面" },
        { "CONS", "一般支承" }, { "FRLS", "释放梁单元约束" }, { "ELNK", "弹性连接" },
        { "NSPR", "节点弹性支承" }, { "STLD", "静力荷载工况" }, { "BODF", "自重" },
        { "BMLD", "梁单元荷载" }, { "CNLD", "节点荷载" }, { "LCOM-GEN", "荷载组合" },
        { "LCOM-STEEL", "荷载组合(钢结构)" }, { "STYP", "结构类型" }, { "ACTL", "主控数据" }
    };

    public static string Encode(object value)
    {
        return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.Serialize(value);
    }

    public static object Get(Json value, string key)
    {
        object result;
        return value != null && value.TryGetValue(key, out result) ? result : null;
    }

    public static Json First(Json response, string key)
    {
        return Get(Get(response, key) as Json, "1") as Json;
    }

    public static Dictionary<string, int> Counts(Json response)
    {
        var result = new Dictionary<string, int>();
        var status = Get(response, "PROJECTSTATUS") as Json;
        foreach (var group in new[] { "DATA", "DATA_LOAD" })
        {
            var rows = Get(status, group) as object[];
            if (rows == null) continue;
            foreach (object[] row in rows.OfType<object[]>())
            {
                int count;
                if (row.Length >= 2 && row[0] is string &&
                    Int32.TryParse(Convert.ToString(row[1]), out count) && count >= 0)
                    result[(string)row[0]] = count;
            }
        }
        return result;
    }

    public static Json Table(string name, Json reply, Dictionary<string, int> counts, out string problem)
    {
        problem = null;
        string counter;
        int expected = -1, number;
        if (Counters.TryGetValue(name, out counter) && counts.TryGetValue(counter, out number))
            expected = number;
        if (reply == null || reply.ContainsKey("error"))
            problem = "没有有效响应";
        else if (!reply.ContainsKey(name))
        {
            if (reply.Count == 1 && (Get(reply, "message") as string) == "")
            {
                if (expected == 0) return new Json();
                problem = expected < 0 ? "空消息，无独立数量佐证" : "空消息与数量不符";
            }
            else problem = "缺少预期数据键";
        }
        else
        {
            var rows = reply[name] as Json;
            if (rows == null || rows.Any(kv => !(kv.Value is Json) || ((Json)kv.Value).Count == 0))
                problem = "数据结构异常";
            else if (name == "UNIT" && (String.IsNullOrEmpty(Get(First(reply, name), "DIST") as string)
                || String.IsNullOrEmpty(Get(First(reply, name), "FORCE") as string)))
                problem = "单位不完整";
            else if (name == "NODE" && rows.Values.Cast<Json>().Any(v =>
                !Number(Get(v, "X")) || !Number(Get(v, "Y")) || !Number(Get(v, "Z"))))
                problem = "节点坐标不完整";
            else
            {
                int count = rows.Count;
                if (name == "BMLD" || name == "CNLD")
                {
                    count = 0;
                    foreach (var row in rows.Values.Cast<Json>())
                    {
                        var items = Get(row, "ITEMS") as object[];
                        if (items == null || items.Length == 0 || items.Any(item => !(item is Json)))
                        {
                            problem = "荷载子项不完整";
                            return null;
                        }
                        count += items.Length;
                    }
                }
                if (expected >= 0 && count != expected)
                    problem = "记录数 " + count + "，项目统计 " + expected;
                else return rows;
            }
        }
        return null;
    }

    private static bool Number(object value)
    {
        return value is int || value is long || value is double || value is decimal || value is float;
    }

    public static bool SameScalar(object a, object b)
    {
        if (Object.Equals(a, b)) return true;
        if (!Number(a) || !Number(b)) return false;
        // Compare the round-trip value, never a rounded display string.
        decimal x, y;
        return Decimal.TryParse(Encode(a), NumberStyles.Float, CultureInfo.InvariantCulture, out x)
            && Decimal.TryParse(Encode(b), NumberStyles.Float, CultureInfo.InvariantCulture, out y)
            && x == y && (x != 0 || Convert.ToDouble(a) == Convert.ToDouble(b));
    }

    public static string Units(Json unitTable)
    {
        var row = Get(unitTable, "1") as Json;
        return Convert.ToString(Get(row, "FORCE")) + " / " + Convert.ToString(Get(row, "DIST"));
    }
}

internal sealed class TableFrame
{
    public readonly Json Rows;
    public readonly DateTime At;

    public TableFrame(Json rows, DateTime at)
    {
        Rows = rows;
        At = at;
    }
}

// Keep the JSON values themselves. Formatting and Chinese comments never participate in comparison.
internal sealed class Changes
{
    public string Table;
    public DateTime ObservedAt;
    // Row references point to immutable sampled objects. The package verifier
    // can replay them without parsing display text or guessing API defaults.
    public readonly Json OldRows = new Json();
    public readonly Json NewRows = new Json();
    public readonly Json Before = new Json();
    public readonly Json After = new Json();
    public readonly HashSet<string> Keys = new HashSet<string>();
    public readonly List<string> Actions = new List<string>();
    public int Fields;
    public int Added, Removed, Edited;

    public void Include(string table, string id, Json prior, Json next)
    {
        int start = Fields;
        string path = table + "/" + id;
        if (prior == null) { Added++; After.Add(path, next); Fields++; }
        else if (next == null) { Removed++; Before.Add(path, prior); Fields++; }
        else
        {
            Diff(path, prior, next);
            if (start == Fields) return;
            Edited++;
        }
        Table = table;
        if (prior != null) OldRows.Add(id, prior);
        if (next != null) NewRows.Add(id, next);
        Keys.Add(id);
        Actions.Add((prior == null ? "新增 " : next == null ? "删除 " : "修改 ") + id);
    }

    // ITEMS arrays are sets keyed by ID. Arrays such as ELEM.NODE, section dimensions
    // and load vectors must retain their positional meaning.
    internal static Json IndexItems(object[] array)
    {
        var map = new Json();
        foreach (var value in array)
        {
            string id = Convert.ToString(ModelData.Get(value as Json, "ID"));
            if (id.Length == 0 || map.ContainsKey(id)) return null;
            map.Add(id, value);
        }
        return map;
    }

    private void Diff(string path, object a, object b)
    {
        if (ModelData.SameScalar(a, b)) return;
        var left = a as Json;
        var right = b as Json;
        var oldList = a as object[];
        var newList = b as object[];
        if (oldList != null && newList != null && path.EndsWith("/ITEMS", StringComparison.Ordinal))
        {
            left = IndexItems(oldList);
            right = IndexItems(newList);
            path += "[ID]";
        }
        if (left != null && right != null)
        {
            foreach (string key in left.Keys.Union(right.Keys))
            {
                string child = path + "/" + key.Replace("~", "~0").Replace("/", "~1");
                if (!left.ContainsKey(key)) { After.Add(child, right[key]); Fields++; }
                else if (!right.ContainsKey(key)) { Before.Add(child, left[key]); Fields++; }
                else Diff(child, left[key], right[key]);
            }
            return;
        }
        if (oldList != null && newList != null && oldList.Length == newList.Length)
        {
            for (int i = 0; i < oldList.Length; i++) Diff(path + "[" + i + "]", oldList[i], newList[i]);
            return;
        }
        Before[path] = a;
        After[path] = b;
        Fields++;
    }

    public string Summary(string table)
    {
        string text = ModelData.Names[table] + " · ";
        if (Actions.Count == 1)
        {
            return text + Actions[0] + " 号" + (Edited == 1 ? "，" + Fields + " 个字段" : "");
        }
        return text + String.Join("，", new[] { "新增 " + Added, "修改 " + Edited, "删除 " + Removed }
            .Where(n => !n.EndsWith(" 0", StringComparison.Ordinal)));
    }

    public string Related(string table, Json elements)
    {
        if (elements == null || (table != "NODE" && table != "MATL" && table != "SECT")) return "";
        var ids = new List<string>();
        foreach (var item in elements)
        {
            object value = ModelData.Get(item.Value as Json, table);
            var nodes = value as object[];
            if (table == "NODE" ? nodes != null && nodes.Any(n => Keys.Contains(Convert.ToString(n)))
                                 : Keys.Contains(Convert.ToString(value)))
                ids.Add(item.Key);
        }
        if (ids.Count == 0) return "";
        return " · 关联单元 " + String.Join("、", ids.Take(15)) +
               (ids.Count > 15 ? " 等 " + ids.Count + " 个" : "");
    }
}
